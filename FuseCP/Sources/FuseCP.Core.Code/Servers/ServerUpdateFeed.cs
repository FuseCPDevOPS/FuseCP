// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.UniversalInstaller;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using NuGet.Versioning;

namespace FuseCP.Core
{
	/// <summary>
	/// Resolves Agent update artifacts with GitHub Releases as the primary source and the
	/// stable mirror as a fallback: the mirror is consulted only when the GitHub leg fails
	/// or yields no versions, and it defaults to the official
	/// https://download.fusecp.com/releases/ directory. An unreachable fallback degrades
	/// gracefully to whatever the primary source produced. Every returned artifact carries
	/// a mandatory SHA-256 checksum and a pinned HTTPS download URL.
	/// </summary>
	public class ServerUpdateFeed
	{
		public const string GitHubSource = "github";
		public const string MirrorSource = "mirror";
		public const string ComponentCode = "agent";
		public const string CoreComponentCode = "core";
		public const string PortalComponentCode = "portal";

		/// <summary>Maps a release.json element code to its base component ("agent"/"core"/"portal"), or null when unsupported.</summary>
		internal static string NormalizeComponentCode(string code)
		{
			if (string.IsNullOrWhiteSpace(code))
				return null;
			var trimmed = code.Trim();
			if (string.Equals(trimmed, ComponentCode, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(trimmed, CoreComponentCode, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(trimmed, PortalComponentCode, StringComparison.OrdinalIgnoreCase))
				return trimmed.ToLowerInvariant();
			foreach (var packageSuffix in new[] { "-deb", "-rpm" })
			{
				if (trimmed.Length > packageSuffix.Length &&
					trimmed.EndsWith(packageSuffix, StringComparison.OrdinalIgnoreCase))
				{
					var baseCode = trimmed.Substring(0, trimmed.Length - packageSuffix.Length);
					if (string.Equals(baseCode, CoreComponentCode, StringComparison.OrdinalIgnoreCase) ||
						string.Equals(baseCode, PortalComponentCode, StringComparison.OrdinalIgnoreCase))
						return baseCode.ToLowerInvariant();
				}
			}
			return null;
		}

		private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
		private const int ManifestConcurrency = 4;
		private static readonly Regex Sha256Regex = new Regex(@"\A[0-9a-fA-F]{64}\z", RegexOptions.Compiled);
		private static readonly Regex FilenameRegex = new Regex(@"\A[A-Za-z0-9._-]+\z", RegexOptions.Compiled);

		private static readonly ConcurrentDictionary<string, CacheEntry> Cache =
			new ConcurrentDictionary<string, CacheEntry>(StringComparer.Ordinal);

		private sealed class CacheEntry
		{
			public DateTime CachedUtc { get; set; }
			public List<ServerUpdateVersionInfo> Versions { get; set; }
		}

		public ServerUpdateFeed(string gitHubUrl, string mirrorUrl) : this(gitHubUrl, mirrorUrl, false) { }

		public ServerUpdateFeed(string gitHubUrl, string mirrorUrl, bool includePrereleases)
		{
			GitHubUrl = string.IsNullOrWhiteSpace(gitHubUrl) ? null : gitHubUrl.Trim();
			MirrorUrl = string.IsNullOrWhiteSpace(mirrorUrl) ? null : mirrorUrl.Trim();
			IncludePrereleases = includePrereleases;
		}

		public string GitHubUrl { get; }
		public string MirrorUrl { get; }
		public bool IncludePrereleases { get; }

		public static ServerUpdateFeed FromConfig() => FromConfig(false);

		public static ServerUpdateFeed FromConfig(bool includePrereleases) =>
			new ServerUpdateFeed(ConfigSettings.ServerUpdateGitHubUrl, ConfigSettings.ServerUpdateMirrorUrl, includePrereleases);

		public static void InvalidateCache() => Cache.Clear();

		public List<ServerUpdateVersionInfo> GetAvailableVersions() =>
			Task.Run(() => GetAvailableVersionsAsync(false)).GetAwaiter().GetResult();

		public async Task<List<ServerUpdateVersionInfo>> GetAvailableVersionsAsync(bool refresh)
		{
			var all = await GetAllComponentVersionsAsync(refresh);
			var agents = all
				.Where(v => string.Equals(v.Component ?? ComponentCode, ComponentCode, StringComparison.OrdinalIgnoreCase))
				.GroupBy(v => v.Version, StringComparer.OrdinalIgnoreCase)
				.Select(g => g.First())
				.ToList();
			return SortByDescendingVersion(agents);
		}

		/// <summary>All parsed artifacts including the local Core and Portal components (and their Linux package variants).</summary>
		public async Task<List<ServerUpdateVersionInfo>> GetAllComponentVersionsAsync(bool refresh)
		{
			string cacheKey = (GitHubUrl ?? string.Empty) + "|" + (MirrorUrl ?? string.Empty) + "|" + IncludePrereleases;
			if (!refresh && Cache.TryGetValue(cacheKey, out var cached) &&
				(DateTime.UtcNow - cached.CachedUtc) <= CacheTtl)
				return new List<ServerUpdateVersionInfo>(cached.Versions);

			var versions = await ComposeVersionsAsync();
			Cache[cacheKey] = new CacheEntry { CachedUtc = DateTime.UtcNow, Versions = versions };
			return new List<ServerUpdateVersionInfo>(versions);
		}

		private async Task<List<ServerUpdateVersionInfo>> ComposeVersionsAsync()
		{
			var versions = new List<ServerUpdateVersionInfo>();
			bool gitHubSucceeded = false;
			Exception gitHubError = null;

			if (!string.IsNullOrEmpty(GitHubUrl))
			{
				try
				{
					versions.AddRange(await EnumerateGitHubCoreAsync());
					gitHubSucceeded = true;
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					gitHubError = ex;
					Trace.TraceWarning($"Server update feed: GitHub source {GitHubUrl} failed: {ex.Message}");
				}
			}

			// The mirror is a fallback, not a merge partner: it runs only when the primary
			// source produced nothing (failed or published no usable versions).
			Exception mirrorError = null;
			if (versions.Count == 0 && !string.IsNullOrEmpty(MirrorUrl))
			{
				try
				{
					var mirrorVersions = await EnumerateMirrorCoreAsync();
					foreach (var mirrorVersion in mirrorVersions
						.Where(mirrorVersion => !versions.Any(v => VersionEquals(v.Version, mirrorVersion.Version))))
					{
						versions.Add(mirrorVersion);
					}
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					mirrorError = ex;
					// The fallback leg never fails the feed by itself: degrade to the primary source's result.
					Trace.TraceWarning($"Server update feed: mirror fallback source {MirrorUrl} failed: {ex.Message}");
				}
			}

			if (versions.Count == 0 && !gitHubSucceeded && !string.IsNullOrEmpty(GitHubUrl))
				throw new InvalidDataException(
					$"The Server update feed could not be resolved from any configured source.{(gitHubError != null ? " GitHub error: " + gitHubError.Message : string.Empty)}{(mirrorError != null ? " Mirror error: " + mirrorError.Message : string.Empty)}",
					gitHubError);

			return SortByDescendingVersion(versions);
		}

		public ServerUpdateVersionInfo ResolveArtifact(string version)
		{
			if (string.IsNullOrWhiteSpace(version))
				throw new ArgumentException("A target version is required.", nameof(version));

			var match = GetAvailableVersions()
				.FirstOrDefault(v => VersionEquals(v.Version, version));
			if (match == null)
				throw new InvalidDataException($"Version {version} was not found in the Server update feed.");
			return match;
		}

		/// <summary>
		/// Downloads the artifact to <paramref name="destinationFile"/> and verifies it against
		/// the manifest SHA-256 before the file is published at the destination (atomic temp + move).
		/// </summary>
		public Task DownloadVerifiedAsync(ServerUpdateVersionInfo artifact, string destinationFile,
			Action<long, long> progress = null, CancellationToken cancellationToken = default)
		{
			ArgumentNullException.ThrowIfNull(artifact);
			ValidateDownloadUrl(artifact.DownloadUrl);
			if (!Sha256Regex.IsMatch(artifact.Sha256 ?? string.Empty))
				throw new InvalidDataException("The release manifest must include a SHA-256 checksum for the Agent package.");

			return Releases.DownloadVerifiedFileAsync(destinationFile, artifact.Sha256,
				temporaryFile => CopyToTemporaryFileAsync(artifact.DownloadUrl, temporaryFile, progress, cancellationToken),
				cancellationToken);
		}

		internal virtual async Task<List<ServerUpdateVersionInfo>> EnumerateGitHubCoreAsync()
		{
			using var gitHub = new GitHubReleases(GitHubUrl, () => Releases.CreateHttpHandler(null, true), IncludePrereleases);
			var releases = await gitHub.GetAllAsync();

			using var throttle = new SemaphoreSlim(ManifestConcurrency);
			var tasks = releases.Select(async release =>
			{
				await throttle.WaitAsync();
				try
				{
					return await ExtractServerArtifactsAsync(release);
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					Trace.TraceWarning($"Server update feed: skipping GitHub release {release.TagName}: {ex.Message}");
					return new List<ServerUpdateVersionInfo>();
				}
				finally
				{
					throttle.Release();
				}
			});
			var perRelease = await Task.WhenAll(tasks);
			return perRelease.SelectMany(list => list).ToList();
		}

		internal virtual async Task<List<ServerUpdateVersionInfo>> EnumerateMirrorCoreAsync()
		{
			if (!TryCreateMirror(out var mirror))
				throw new InvalidDataException($"The configured Server update mirror {MirrorUrl} is not a valid HTTPS directory URL.");

			using (mirror)
			{
				var version = await mirror.GetLatestVersionAsync();
				var components = await mirror.GetComponentsAsync(version);
				var component = components.FirstOrDefault(c =>
					string.Equals(c.ComponentCode, ComponentCode, StringComparison.OrdinalIgnoreCase));
				if (component == null)
					return new List<ServerUpdateVersionInfo>();

				var useUpdate = !string.IsNullOrWhiteSpace(component.UpgradeFilePath) &&
					Sha256Regex.IsMatch(component.UpgradeSha256 ?? string.Empty);
				var file = useUpdate ? component.UpgradeFilePath : component.FullFilePath;
				var sha256 = useUpdate ? component.UpgradeSha256 : component.FullSha256;
				if (string.IsNullOrWhiteSpace(file) || !Sha256Regex.IsMatch(sha256 ?? string.Empty))
					throw new InvalidDataException($"The mirror manifest for {version} does not provide a checksummed Agent package.");

				var downloadUri = mirror.GetDownloadUri(new RemoteFile(new ComponentUpdateInfo(component), !useUpdate));
				var result = new List<ServerUpdateVersionInfo>();
				result.Add(new ServerUpdateVersionInfo
				{
					Version = component.VersionName,
					Source = MirrorSource,
					FileName = Path.GetFileName(file.Replace('\\', '/')),
					DownloadUrl = downloadUri.AbsoluteUri,
					Sha256 = sha256,
					IsUpdateArtifact = useUpdate
				});
				return result;
			}
		}

		private bool TryCreateMirror(out StableMirrorReleases mirror)
		{
			mirror = null;
			if (!Uri.TryCreate(MirrorUrl, UriKind.Absolute, out var uri) ||
				!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
				!uri.AbsolutePath.EndsWith("/", StringComparison.Ordinal))
				return false;

			var client = new HttpClient(Releases.CreateHttpHandler(null, true));
			try
			{
				mirror = new StableMirrorReleases(uri, client, true);
				return true;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				client.Dispose();
				return false;
			}
		}

		/// <summary>Plain release metadata used by the manifest parser (decoupled from Octokit models).</summary>
		internal class ServerReleaseManifest
		{
			public string TagName { get; set; }
			public bool Prerelease { get; set; }
			public bool Draft { get; set; }
			public List<ServerReleaseAsset> Assets { get; set; } = new List<ServerReleaseAsset>();
		}

		internal class ServerReleaseAsset
		{
			public string Name { get; set; }
			public string BrowserDownloadUrl { get; set; }
		}

		private async Task<List<ServerUpdateVersionInfo>> ExtractServerArtifactsAsync(Octokit.Release release)
		{
			if (release == null || release.Draft)
				return new List<ServerUpdateVersionInfo>();

			var manifestAsset = release.Assets?.FirstOrDefault(asset =>
				string.Equals(asset.Name, "release.json", StringComparison.OrdinalIgnoreCase));
			if (manifestAsset == null)
				throw new InvalidDataException($"Release {release.TagName} has no release.json asset.");

			string json;
			using (var httpClient = new HttpClient(Releases.CreateHttpHandler(null, true)))
			{
				httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("FuseCPInstaller");
				json = await httpClient.GetStringAsync(manifestAsset.BrowserDownloadUrl);
			}

			var manifest = new ServerReleaseManifest
			{
				TagName = release.TagName,
				Prerelease = release.Prerelease || IsPrereleaseTag(release.TagName),
				Draft = release.Draft,
				Assets = release.Assets?.Select(asset => new ServerReleaseAsset
				{
					Name = asset.Name,
					BrowserDownloadUrl = asset.BrowserDownloadUrl
				}).ToList() ?? new List<ServerReleaseAsset>()
			};
			return ParseServerArtifacts(json, manifest, IncludePrereleases);
		}

		internal static List<ServerUpdateVersionInfo> ParseServerArtifacts(string json, ServerReleaseManifest release) =>
			ParseServerArtifacts(json, release, false);

		internal static List<ServerUpdateVersionInfo> ParseServerArtifacts(string json, ServerReleaseManifest release, bool includePrereleases)
		{
			if (release == null || release.Draft)
				return new List<ServerUpdateVersionInfo>();
			if (release.Prerelease && !includePrereleases)
				return new List<ServerUpdateVersionInfo>();

			var elements = JsonConvert.DeserializeObject<ElementJson[]>(json, new VersionConverter(), new StringEnumConverter())
				?? throw new InvalidDataException($"Release {release.TagName} has an empty release.json manifest.");

			var results = new List<ServerUpdateVersionInfo>();
			foreach (var element in elements
				.Where(element => element != null &&
					NormalizeComponentCode(element.code) != null &&
					SupportsAnyServerPlatform(element.platforms)))
			{
				var component = NormalizeComponentCode(element.code);
				var useUpdate = !string.IsNullOrWhiteSpace(element.updateFile) &&
					Sha256Regex.IsMatch(element.updateSha256 ?? string.Empty);
				var file = useUpdate ? element.updateFile : element.fullFile;
				var sha256 = useUpdate ? element.updateSha256 : element.fullSha256;
				if (string.IsNullOrWhiteSpace(file) || !FilenameRegex.IsMatch(Path.GetFileName(file.Replace('\\', '/'))))
					throw new InvalidDataException($"Release {release.TagName} declares a {component} package with an invalid file name.");
				if (file.Contains('/') || file.Contains('\\'))
					throw new InvalidDataException($"Release {release.TagName} declares a path-qualified {component} package file name.");
				if (!Sha256Regex.IsMatch(sha256 ?? string.Empty))
					throw new InvalidDataException($"Release {release.TagName} does not provide a SHA-256 checksum for the {component} package.");

				var asset = release.Assets?.FirstOrDefault(item =>
					string.Equals(item.Name, Path.GetFileName(file.Replace('\\', '/')), StringComparison.Ordinal));
				if (asset == null)
					throw new InvalidDataException($"Package {file} was not found in release {release.TagName}.");

				ValidateDownloadUrl(asset.BrowserDownloadUrl);
				results.Add(new ServerUpdateVersionInfo
				{
					Version = release.TagName,
					Source = GitHubSource,
					FileName = Path.GetFileName(file.Replace('\\', '/')),
					DownloadUrl = asset.BrowserDownloadUrl,
					Sha256 = sha256,
					IsUpdateArtifact = useUpdate,
					IsPreRelease = release.Prerelease,
					Component = component
				});
			}
			return results;
		}

		private static bool IsPrereleaseTag(string tag) =>
			NuGetVersion.TryParse(StripVersionPrefix(tag), out var version) && version.IsPrerelease;

		private static string StripVersionPrefix(string tag) =>
			!string.IsNullOrEmpty(tag) && (tag[0] == 'v' || tag[0] == 'V') ? tag.Substring(1) : tag ?? string.Empty;

		private static bool SupportsAnyServerPlatform(string platforms)
		{
			if (string.IsNullOrWhiteSpace(platforms))
				return true;
			var tokens = platforms.Split(',').Select(t => t.Trim()).ToArray();
			return tokens.Any(t => string.Equals(t, "windows", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(t, "unix", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(t, "all", StringComparison.OrdinalIgnoreCase));
		}

		internal static void ValidateDownloadUrl(string url)
		{
			if (string.IsNullOrWhiteSpace(url) ||
				!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
				!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(uri.UserInfo))
				throw new InvalidDataException("The Agent update package must be downloaded over HTTPS from an absolute URL without user information.");
		}

		internal static bool VersionEquals(string left, string right) =>
			string.Equals(StripVersionPrefix(left?.Trim()), StripVersionPrefix(right?.Trim()), StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// Compares a Server-reported assembly file version (e.g. "2.0.0.0") with a feed release
		/// tag (e.g. "v2.0.0") on the first three numeric components. Returns false when either
		/// side cannot be parsed so the orchestrator never skips on an unverified match.
		/// </summary>
		public static bool VersionsMatch(string installedVersion, string targetVersion)
		{
			if (!TryParseComparableVersion(installedVersion, out var installed) ||
				!TryParseComparableVersion(targetVersion, out var target))
				return false;
			return installed.Major == target.Major && installed.Minor == target.Minor && installed.Build == target.Build;
		}

		private static bool TryParseComparableVersion(string value, out Version version)
		{
			version = null;
			if (string.IsNullOrWhiteSpace(value)) return false;
			var text = StripVersionPrefix(value.Trim());
			var match = Regex.Match(text, @"^[0-9]+(\.[0-9]+){0,2}");
			return match.Success && Version.TryParse(match.Value, out version);
		}

		private static List<ServerUpdateVersionInfo> SortByDescendingVersion(List<ServerUpdateVersionInfo> versions)
		{
			return versions
				.OrderByDescending(v => ParseSortKey(v.Version))
				.ThenByDescending(v => v.Source == GitHubSource ? 1 : 0)
				.ToList();

			static Version ParseSortKey(string version)
			{
				var text = StripVersionPrefix(version);
				var match = Regex.Match(text ?? string.Empty, @"^[0-9]+(\.[0-9]+){0,3}");
				return match.Success && Version.TryParse(match.Value, out var parsed) ? parsed : new Version(0, 0, 0, 0);
			}
		}

		private static async Task CopyToTemporaryFileAsync(string url, string destinationFile,
			Action<long, long> progress, CancellationToken cancellationToken)
		{
			const int bufferSize = 81920;
			using var httpClient = new HttpClient(Releases.CreateHttpHandler(null, true));
			httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("FuseCPInstaller");
			using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			response.EnsureSuccessStatusCode();
			var size = response.Content.Headers.ContentLength ?? 0;
			await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
			await using var target = new FileStream(destinationFile, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, true);
			var buffer = new byte[bufferSize];
			long total = 0;
			int read;
			while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
			{
				await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
				total += read;
				progress?.Invoke(total, size);
			}
			cancellationToken.ThrowIfCancellationRequested();
		}
	}
}