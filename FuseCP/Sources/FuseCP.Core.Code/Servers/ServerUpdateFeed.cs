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
using System.Security.Cryptography;
using System.Text;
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
					if (string.Equals(baseCode, ComponentCode, StringComparison.OrdinalIgnoreCase) ||
						string.Equals(baseCode, CoreComponentCode, StringComparison.OrdinalIgnoreCase) ||
						string.Equals(baseCode, PortalComponentCode, StringComparison.OrdinalIgnoreCase))
						return baseCode.ToLowerInvariant();
				}
			}
			return null;
		}

		private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
		private const int ManifestConcurrency = 8;
		private static readonly Regex Sha256Regex = new Regex(@"\A[0-9a-fA-F]{64}\z", RegexOptions.Compiled);
		private static readonly Regex FilenameRegex = new Regex(@"\A[A-Za-z0-9._-]+\z", RegexOptions.Compiled);

		private static readonly ConcurrentDictionary<string, CacheEntry> Cache =
			new ConcurrentDictionary<string, CacheEntry>(StringComparer.Ordinal);

		/// <summary>One in-flight composition per cache key so concurrent cold requests share a single crawl.</summary>
		private static readonly ConcurrentDictionary<string, Lazy<Task<List<ServerUpdateVersionInfo>>>> InFlightCompositions =
			new ConcurrentDictionary<string, Lazy<Task<List<ServerUpdateVersionInfo>>>>(StringComparer.Ordinal);

		/// <summary>Test seam overriding the persisted feed-cache directory; null uses the production resolution.</summary>
		internal static string FeedCacheDirectoryOverride { get; set; }

		private sealed class CacheEntry
		{
			public DateTime CachedUtc { get; set; }
			public List<ServerUpdateVersionInfo> Versions { get; set; }
		}

		/// <summary>Persisted shape of a cached superset (Newtonsoft round-trips it verbatim).</summary>
		private sealed class DiskCachePayload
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
		/// <remarks>
		/// The cache always stores the full stable+prerelease superset keyed by the configured
		/// source URLs only, so toggling the prerelease preference reuses one warm crawl instead
		/// of triggering another multi-minute enumeration. Supersets persist to disk under the
		/// host state directory (see <see cref="GetFeedCacheDirectory"/>) and survive worker
		/// recycles; any cached entry is served immediately regardless of age, entries past
		/// <see cref="CacheTtl"/> are refreshed in the background, and concurrent cold requests
		/// share a single in-flight composition. Per-instance <see cref="IncludePrereleases"/>
		/// filtering is applied when results are returned.
		/// </remarks>
		public async Task<List<ServerUpdateVersionInfo>> GetAllComponentVersionsAsync(bool refresh)
		{
			string cacheKey = (GitHubUrl ?? string.Empty) + "|" + (MirrorUrl ?? string.Empty);

			if (!refresh && TryGetServeableCache(cacheKey, out var servedVersions))
				return FilterPrereleases(servedVersions);

			var versions = await ComposeSingleFlightAsync(cacheKey);
			return FilterPrereleases(versions);
		}

		/// <summary>
		/// Serves the newest cached superset (memory first, then the disk-persisted copy) regardless of
		/// age so page loads never block on a crawl. Entries older than <see cref="CacheTtl"/> trigger a
		/// single-flight background refresh that replaces the cache when it completes
		/// (stale-while-revalidate). Returns false when nothing usable is cached and the caller must
		/// compose synchronously.
		/// </summary>
		private bool TryGetServeableCache(string cacheKey, out List<ServerUpdateVersionInfo> versions)
		{
			versions = null;
			DateTime cachedUtc;
			if (Cache.TryGetValue(cacheKey, out var entry))
			{
				cachedUtc = entry.CachedUtc;
				versions = entry.Versions;
			}
			else if (TryReadDiskCache(cacheKey, out cachedUtc, out var persistedVersions))
			{
				// Promote the persisted superset into this process's memory cache.
				Cache[cacheKey] = new CacheEntry { CachedUtc = cachedUtc, Versions = persistedVersions };
				versions = persistedVersions;
			}
			else
				return false;

			if ((DateTime.UtcNow - cachedUtc) > CacheTtl)
				ScheduleBackgroundRefresh(cacheKey);
			return true;
		}

		private async Task<List<ServerUpdateVersionInfo>> ComposeSingleFlightAsync(string cacheKey)
		{
			var composition = InFlightCompositions.GetOrAdd(cacheKey, key => new Lazy<Task<List<ServerUpdateVersionInfo>>>(
				() => ComposeAndPersistAsync(key), LazyThreadSafetyMode.ExecutionAndPublication));
			try
			{
				return await composition.Value;
			}
			catch
			{
				// Never pin a failed composition; the next request retries the crawl.
				InFlightCompositions.TryRemove(new KeyValuePair<string, Lazy<Task<List<ServerUpdateVersionInfo>>>>(cacheKey, composition));
				throw;
			}
			finally
			{
				if (composition.IsValueCreated)
					InFlightCompositions.TryRemove(new KeyValuePair<string, Lazy<Task<List<ServerUpdateVersionInfo>>>>(cacheKey, composition));
			}
		}

		/// <summary>Kicks off a detached re-crawl for a stale entry; failures are logged, never surfaced to callers.</summary>
		private void ScheduleBackgroundRefresh(string cacheKey)
		{
			try
			{
				var composition = InFlightCompositions.GetOrAdd(cacheKey, key => new Lazy<Task<List<ServerUpdateVersionInfo>>>(
					() => ComposeAndPersistAsync(key), LazyThreadSafetyMode.ExecutionAndPublication));
				_ = Task.Run(async () =>
				{
					try
					{
						await composition.Value;
					}
					catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
					{
						Trace.TraceWarning($"Server update feed: background refresh failed: {ex.Message}");
					}
					finally
					{
						InFlightCompositions.TryRemove(new KeyValuePair<string, Lazy<Task<List<ServerUpdateVersionInfo>>>>(cacheKey, composition));
					}
				});
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				Trace.TraceWarning($"Server update feed: could not schedule background refresh: {ex.Message}");
			}
		}

		private async Task<List<ServerUpdateVersionInfo>> ComposeAndPersistAsync(string cacheKey)
		{
			var versions = await ComposeVersionsAsync();
			Cache[cacheKey] = new CacheEntry { CachedUtc = DateTime.UtcNow, Versions = versions };
			WriteDiskCache(cacheKey, versions);
			return versions;
		}

		private List<ServerUpdateVersionInfo> FilterPrereleases(List<ServerUpdateVersionInfo> versions) =>
			IncludePrereleases
				? new List<ServerUpdateVersionInfo>(versions)
				: versions.Where(v => !v.IsPreRelease).ToList();

		/// <summary>
		/// Host state directory for persisted feed caches, mirroring the localhost update staging
		/// conventions: an environment override, then ProgramData on Windows, /var/lib/fusecp on
		/// Linux, and a dot-directory beside the application base as the last resort.
		/// </summary>
		internal static string GetFeedCacheDirectory()
		{
			if (!string.IsNullOrWhiteSpace(FeedCacheDirectoryOverride))
				return FeedCacheDirectoryOverride;

			var overrideRoot = Environment.GetEnvironmentVariable("FUSECP_SERVER_UPDATE_FEED_CACHE");
			if (!string.IsNullOrWhiteSpace(overrideRoot))
				return Path.GetFullPath(overrideRoot.Trim());

			if (System.OperatingSystem.IsWindows())
			{
				var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
				if (!string.IsNullOrEmpty(programData))
					return Path.Join(programData, "FuseCP", "ServerUpdateFeedCache");
			}
			else if (System.OperatingSystem.IsLinux())
				return "/var/lib/fusecp/server-update-feed-cache";

			return Path.Join(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), ".fusecp-server-update-feed-cache");
		}

		internal static string GetDiskCacheFilePath(string cacheKey)
		{
			var hash = SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey));
			return Path.Combine(GetFeedCacheDirectory(), Convert.ToHexString(hash, 0, 12) + ".json");
		}

		private static bool TryReadDiskCache(string cacheKey, out DateTime cachedUtc, out List<ServerUpdateVersionInfo> versions)
		{
			cachedUtc = default;
			versions = null;
			try
			{
				var path = GetDiskCacheFilePath(cacheKey);
				if (!File.Exists(path))
					return false;

				var payload = JsonConvert.DeserializeObject<DiskCachePayload>(File.ReadAllText(path));
				// Age is not rejected here: stale-while-revalidate serves old supersets instantly
				// and refreshes them in the background (see TryGetServeableCache).
				if (payload?.Versions == null)
					return false;

				cachedUtc = payload.CachedUtc;
				versions = payload.Versions;
				return true;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// A corrupt or unreadable cache file degrades to a fresh crawl, never to a failure.
				Trace.TraceWarning($"Server update feed: ignoring unreadable persisted cache '{cacheKey}': {ex.Message}");
				return false;
			}
		}

		private static void WriteDiskCache(string cacheKey, List<ServerUpdateVersionInfo> versions)
		{
			try
			{
				Directory.CreateDirectory(GetFeedCacheDirectory());
				var payload = new DiskCachePayload { CachedUtc = DateTime.UtcNow, Versions = versions };
				File.WriteAllText(GetDiskCacheFilePath(cacheKey), JsonConvert.SerializeObject(payload, Formatting.Indented));
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Persistence is best-effort; the in-memory cache still serves this process.
				Trace.TraceWarning($"Server update feed: persisting the version cache failed: {ex.Message}");
			}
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
		/// All artifacts published for one version of this component (Windows and Linux variants
		/// included), ordered deterministically so callers can pick per target platform instead of
		/// collapsing to a single arbitrary entry.
		/// </summary>
		public List<ServerUpdateVersionInfo> ResolveArtifacts(string version)
		{
			if (string.IsNullOrWhiteSpace(version))
				throw new ArgumentException("A target version is required.", nameof(version));

			var matches = GetAllComponentVersionsAsync(false).GetAwaiter().GetResult()
				.Where(v => v != null &&
					string.Equals(v.Component ?? ComponentCode, ComponentCode, StringComparison.OrdinalIgnoreCase) &&
					VersionEquals(v.Version, version))
				.OrderBy(v => v.Source == GitHubSource ? 0 : 1)
				.ThenBy(v => v.FileName, StringComparer.Ordinal)
				.ToList();

			if (matches.Count == 0)
				throw new InvalidDataException($"Version {version} was not found in the Server update feed.");
			return matches;
		}

		/// <summary>
		/// Chooses the artifact matching a probed target platform: Windows hosts prefer the
		/// differential update package, then other non-Linux artifacts; Linux hosts match the
		/// reported package manager (".deb"/".rpm", the same tokens OsPackageProbe reports) first
		/// and fall back to either native package or a non-package swap zip. Returns null when the
		/// platform is unknown or nothing compatible exists so callers fail the row explicitly
		/// instead of pushing a wrong-platform package.
		/// </summary>
		public static ServerUpdateVersionInfo SelectArtifactForPlatform(
			IEnumerable<ServerUpdateVersionInfo> artifacts, string osPlatform, string packageType)
		{
			var list = (artifacts ?? Enumerable.Empty<ServerUpdateVersionInfo>()).Where(a => a != null).ToList();
			if (list.Count == 0)
				return null;

			if (string.Equals(osPlatform, "windows", StringComparison.OrdinalIgnoreCase))
				return list.FirstOrDefault(a => a.IsUpdateArtifact && !IsLinuxPackageFile(a.FileName)) ??
					list.FirstOrDefault(a => !IsLinuxPackageFile(a.FileName));

			if (string.Equals(osPlatform, "linux", StringComparison.OrdinalIgnoreCase))
			{
				var pkg = (packageType ?? string.Empty).Trim().ToLowerInvariant();
				var extension = pkg == "deb" ? ".deb" : pkg == "rpm" ? ".rpm" : null;
				if (extension != null)
					// A host whose package manager is known must receive only its native format;
					// falling back to a swap zip here would target an install the agent guard refuses.
					return list.FirstOrDefault(a => EndsWithIgnoreCase(a.FileName, extension));

				// Unknown manager: prefer native packages (deb first), then a non-package swap zip.
				return list.FirstOrDefault(a => EndsWithIgnoreCase(a.FileName, ".deb")) ??
					list.FirstOrDefault(a => EndsWithIgnoreCase(a.FileName, ".rpm")) ??
					list.FirstOrDefault(a => a.IsUpdateArtifact && !IsLinuxPackageFile(a.FileName));
			}

			return null;
		}

		private static bool IsLinuxPackageFile(string fileName) =>
			EndsWithIgnoreCase(fileName, ".deb") || EndsWithIgnoreCase(fileName, ".rpm");

		private static bool EndsWithIgnoreCase(string value, string suffix) =>
			!string.IsNullOrEmpty(value) && value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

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
			// Enumeration always covers the full release set; GetAllComponentVersionsAsync applies
			// the per-instance prerelease filter when returning cached or fresh results.
			using var gitHub = new GitHubReleases(GitHubUrl, () => Releases.CreateHttpHandler(null, true), includePrereleases: true);
			var releases = await gitHub.GetAllAsync();

			// One pooled client serves every manifest download so TLS connections are reused
			// across the crawl instead of rebuilt per release.
			using var manifestClient = new HttpClient(Releases.CreateHttpHandler(null, true));
			manifestClient.DefaultRequestHeaders.UserAgent.ParseAdd("FuseCPInstaller");

			using var throttle = new SemaphoreSlim(ManifestConcurrency);
			var tasks = releases.Select(async release =>
			{
				await throttle.WaitAsync();
				try
				{
					return await ExtractServerArtifactsAsync(release, manifestClient);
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
					IsUpdateArtifact = useUpdate,
					// The mirror serves no GitHub metadata; the manifest "released" field is the
					// only date source for fallback-fed versions.
					ReleasedUtc = component.ReleasedUtc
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
			/// <summary>Publish date of the release, or null when the source provides none.</summary>
			public DateTime? PublishedUtc { get; set; }
			public List<ServerReleaseAsset> Assets { get; set; } = new List<ServerReleaseAsset>();
		}

		internal class ServerReleaseAsset
		{
			public string Name { get; set; }
			public string BrowserDownloadUrl { get; set; }
		}

		private async Task<List<ServerUpdateVersionInfo>> ExtractServerArtifactsAsync(Octokit.Release release, HttpClient manifestClient)
		{
			if (release == null || release.Draft)
				return new List<ServerUpdateVersionInfo>();

			var manifestAsset = release.Assets?.FirstOrDefault(asset =>
				string.Equals(asset.Name, "release.json", StringComparison.OrdinalIgnoreCase));
			if (manifestAsset == null)
				throw new InvalidDataException($"Release {release.TagName} has no release.json asset.");

			string json = await manifestClient.GetStringAsync(manifestAsset.BrowserDownloadUrl);

			var manifest = new ServerReleaseManifest
			{
				TagName = release.TagName,
				Prerelease = release.Prerelease || IsPrereleaseTag(release.TagName),
				Draft = release.Draft,
				PublishedUtc = release.PublishedAt?.UtcDateTime,
				Assets = release.Assets?.Select(asset => new ServerReleaseAsset
				{
					Name = asset.Name,
					BrowserDownloadUrl = asset.BrowserDownloadUrl
				}).ToList() ?? new List<ServerReleaseAsset>()
			};
			// Parse the superset: prerelease artifacts are marked via IsPreRelease and filtered
			// per instance in GetAllComponentVersionsAsync, never dropped during enumeration.
			return ParseServerArtifacts(json, manifest, includePrereleases: true);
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
					// GitHub publish metadata stays authoritative; the manifest "released" field
					// covers sources (or records) without it.
					ReleasedUtc = release.PublishedUtc ?? ElementInfo.ParseReleasedUtc(element.released),
					Component = component
				});
			}
			return results;
		}

		private static bool IsPrereleaseTag(string tag) =>
			NuGetVersion.TryParse(StripVersionPrefix(tag), out var version) && version.IsPrerelease;

		private static string StripVersionPrefix(string tag) =>
			ServerVersionCompare.StripVersionPrefix(tag);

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
		public static bool VersionsMatch(string installedVersion, string targetVersion) =>
			ServerVersionCompare.VersionsMatch(installedVersion, targetVersion);

		private static List<ServerUpdateVersionInfo> SortByDescendingVersion(List<ServerUpdateVersionInfo> versions)
		{
			// Newest published release first; entries without a stamped date sink below dated ones and
			// fall back to descending SemVer so legacy cached payloads still order deterministically.
			return versions
				.OrderByDescending(v => v.ReleasedUtc ?? DateTime.MinValue)
				.ThenByDescending(v => ParseSortKey(v.Version))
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