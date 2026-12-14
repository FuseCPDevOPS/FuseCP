// Copyright (C) 2025 FuseCP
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
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using NuGet.Versioning;
using Octokit;

namespace FuseCP.UniversalInstaller
{
	public class GitHubReleases: Octokit.GitHubClient, IReleaseSource
	{
		public class ComponentWithRelease
		{
			public ComponentInfo Component { get; set; }
			public Release Release { get; set; }
		
			public ComponentWithRelease(ComponentInfo component, Release release)
			{
				Component = component;
				Release = release;
			}
		}

		const string ApplicationId = "FuseCPInstaller";
		private readonly Func<HttpClient> createAssetClient;
		private readonly bool includePrereleases;
		private readonly IDisposable ownedConnectionClient;
		public string Url { get; set; } 
		public string Owner => new Uri(Url).AbsolutePath.Split('/').Skip(1).FirstOrDefault();
		public string Repo => new Uri(Url).AbsolutePath.Split('/').Skip(2).FirstOrDefault();
		private static Platforms CurrentPlatform => ComponentInfo.CurrentPlatform;
		public GitHubReleases(string url) : this(url, () => Releases.CreateHttpHandler(null, true), false) { }

		public GitHubReleases(string url, Func<HttpClientHandler> createHandler, bool includePrereleases) : this(url,
			new Octokit.Internal.HttpClientAdapter(createHandler),
			() => new HttpClient(createHandler()), includePrereleases) { }

		private GitHubReleases(string url, Octokit.Internal.HttpClientAdapter adapter, Func<HttpClient> createAssetClient,
			bool includePrereleases) : this(url, new Connection(new ProductHeaderValue(ApplicationId), adapter),
			createAssetClient, includePrereleases)
		{
			ownedConnectionClient = adapter;
		}

		public GitHubReleases(string url, IConnection connection, Func<HttpClient> createAssetClient,
			bool includePrereleases = false) : base(connection)
		{
			Url = url;
			this.createAssetClient = createAssetClient ?? throw new ArgumentNullException(nameof(createAssetClient));
			this.includePrereleases = includePrereleases;
		}
		public void Dispose() => ownedConnectionClient?.Dispose();

		private async Task<IEnumerable<ComponentWithRelease>> ReleaseComponentsAsync(Release release)
		{
			if (release == null) return Enumerable.Empty<ComponentWithRelease>();

			var releaseJsonAsset = release.Assets.FirstOrDefault(asset => asset.Name.Equals("release.json", StringComparison.OrdinalIgnoreCase));

			if (releaseJsonAsset == null)
				throw new InvalidDataException($"Release {release.TagName} has no release.json asset.");

			using (var httpClient = createAssetClient())
			{
				httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(ApplicationId);
				var json = await httpClient.GetStringAsync(releaseJsonAsset.BrowserDownloadUrl);
				var elements = JsonConvert.DeserializeObject<ElementJson[]>(json, new VersionConverter(), new StringEnumConverter())
					?? throw new InvalidDataException($"Release {release.TagName} has an empty release.json manifest.");
				return elements.Select(e =>
				{
					e.version = release.TagName;
					e.beta = release.Prerelease || IsPrerelease(release.TagName);
					var component = new ComponentInfo(new ElementInfo(e));
					component.GitHub = true;
					return new ComponentWithRelease(component, release);
				}).ToArray();
			}
		}

		public async Task<IEnumerable<Release>> GetAllAsync()
		{
			return (await Repository.Release.GetAll(Owner, Repo))
				.Where(release => !release.Draft && release.Assets.Any(asset => asset.Name.Equals("release.json", StringComparison.OrdinalIgnoreCase)));
		}

		private static string VersionText(string tag) =>
			!string.IsNullOrEmpty(tag) && (tag[0] == 'v' || tag[0] == 'V') ? tag.Substring(1) : tag;

		private static bool IsPrerelease(string tag) =>
			NuGetVersion.TryParse(VersionText(tag), out var version) && version.IsPrerelease;

		public static Release SelectLatest(IEnumerable<Release> releases, bool includePrereleases)
		{
			return releases
				.Where(release => !release.Draft)
				.Select(release => new
				{
					Release = release,
					Version = NuGetVersion.TryParse(VersionText(release.TagName), out var version) ? version : null
				})
				.Where(item => item.Version != null &&
					(includePrereleases || (!item.Release.Prerelease && !item.Version.IsPrerelease)))
				.OrderByDescending(item => item.Version)
				.Select(item => item.Release)
				.FirstOrDefault();
		}

		public async Task<Release> GetLatestAsync()
		{
			return SelectLatest(await GetAllAsync(), includePrereleases);
		}
		public async Task<Release> GetReleaseAsync(string release)
		{
			if (string.IsNullOrEmpty(release)) return null;
			return FindRelease(await GetAllAsync(), release);
		}

		public static Release FindRelease(IEnumerable<Release> releases, string release)
		{
			if (string.IsNullOrWhiteSpace(release))
				throw new ArgumentException("A release tag is required.", nameof(release));

			var candidates = releases.Where(candidate => !candidate.Draft).ToArray();
			var tagged = candidates.FirstOrDefault(candidate =>
				string.Equals(VersionText(candidate.TagName), VersionText(release), StringComparison.Ordinal));
			if (tagged != null) return tagged;

			var named = candidates.Where(candidate => string.Equals(candidate.Name, release, StringComparison.Ordinal)).ToArray();
			if (named.Length > 1)
				throw new InvalidDataException($"Release name {release} is ambiguous.");
			return named.FirstOrDefault();
		}

		public async Task<List<ComponentInfo>> GetAvailableComponentsAsync()
		{
			var latest = await GetLatestAsync();
					
			if (latest != null)
			{
				return SelectAvailableComponents(await ReleaseComponentsAsync(latest));
			}
			return new List<ComponentInfo>();
		}

		public async Task<ComponentUpdateInfo> GetComponentUpdateAsync(string componentCode, string version)
		{
			var release = await GetLatestAsync();

			if (release != null && IsUpdateAvailable(version, release.TagName))
			{
				return SelectComponentUpdate(await ReleaseComponentsAsync(release), componentCode, CurrentPlatform);
			}
			else return null;
		}

		public static List<ComponentInfo> SelectAvailableComponents(IEnumerable<ComponentWithRelease> components) =>
			SelectAvailableComponents(components, CurrentPlatform);

		public static List<ComponentInfo> SelectAvailableComponents(
			IEnumerable<ComponentWithRelease> components, Platforms platform) =>
			components.Select(item => item.Component)
				.Where(component => !component.AssetOnly &&
					!string.Equals(component.ComponentCode, "setup2", StringComparison.OrdinalIgnoreCase) &&
					component.SupportsPlatform(platform))
				.ToList();

		public static ComponentUpdateInfo SelectComponentUpdate(
			IEnumerable<ComponentWithRelease> components, string componentCode) =>
			SelectComponentUpdate(components, componentCode, CurrentPlatform);

		public static ComponentUpdateInfo SelectComponentUpdate(
			IEnumerable<ComponentWithRelease> components, string componentCode, Platforms platform)
		{
			var component = SelectComponentByPlatform(components, componentCode, platform, includeAssetOnly: false);
			return component != null && !string.IsNullOrWhiteSpace(component.UpgradeFilePath)
				? new ComponentUpdateInfo(component)
				: null;
		}

		public static ComponentInfo SelectComponentByPlatform(
			IEnumerable<ComponentWithRelease> components, string componentCode, Platforms platform,
			bool includeAssetOnly = true) =>
			components.Select(item => item.Component)
				.FirstOrDefault(component =>
					string.Equals(component.ComponentCode, componentCode, StringComparison.OrdinalIgnoreCase) &&
					component.SupportsPlatform(platform) &&
					(includeAssetOnly || !component.AssetOnly));

		public static bool IsUpdateAvailable(string installedVersion, string candidateVersion)
		{
			var installedText = VersionText(installedVersion);
			if (!NuGetVersion.TryParse(installedText, out var installed))
			{
				var legacyVersion = Regex.Match(installedVersion ?? string.Empty,
					@"\d+\.\d+(?:\.\d+)?(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?");
				if (!legacyVersion.Success || !NuGetVersion.TryParse(legacyVersion.Value, out installed))
					throw new InvalidDataException($"Invalid installed version: {installedVersion}.");
			}
			if (!NuGetVersion.TryParse(VersionText(candidateVersion), out var candidate))
				throw new InvalidDataException($"Invalid release version: {candidateVersion}.");
			return candidate > installed;
		}

		public async Task<ComponentUpdateInfo> GetLatestComponentUpdateAsync(string componentCode)
		{
			var release = await GetLatestAsync();

			if (release != null)
			{
				var component = (await ReleaseComponentsAsync(release))
					.ToArray();
				var selected = SelectComponentByPlatform(component, componentCode, CurrentPlatform);
				return selected == null ? null : new ComponentUpdateInfo(selected);
			}
			return null;
		}

		public async Task<ComponentUpdateInfo> GetReleaseFileInfoAsync(string componentCode, string release)
		{
			var ghrelease = await GetReleaseAsync(release);
			return SelectComponentByPlatform(
				await ReleaseComponentsAsync(ghrelease), componentCode, CurrentPlatform);
		}

		public async Task<string> GetDownloadUrl(RemoteFile file)
		{
			var release = await GetReleaseAsync(file.Release.VersionName)
				?? throw new InvalidDataException($"GitHub release {file.Release.VersionName} was not found.");
			return GetAssetDownloadUrl(release, file.File);
		}

		public static string GetAssetDownloadUrl(Release release, string packagePath)
		{
			var filename = Path.GetFileName(packagePath?.Replace('\\', '/'));
			if (string.IsNullOrEmpty(filename))
				throw new InvalidDataException($"No package is specified for release {release.TagName}.");
			var asset = release.Assets.FirstOrDefault(item => item.Name.Equals(filename, StringComparison.Ordinal));
			return asset?.BrowserDownloadUrl
				?? throw new InvalidDataException($"Package {filename} was not found in release {release.TagName}.");
		}
		public Task DownloadAsync(RemoteFile file, string destination, Action<long, long> progress, CancellationToken cancellationToken)
		{
			if (file?.Release?.GitHub != true || file.Release.Mirror || !string.IsNullOrEmpty(file.DownloadUrl))
				throw new ArgumentException("A GitHub release package is required.", nameof(file));
			return Releases.DownloadVerifiedFileAsync(destination, file.Sha256,
				temporaryFile => GetFileAsync(file, temporaryFile, progress, cancellationToken), cancellationToken);
		}

        public async Task GetFileAsync(RemoteFile file, string destinationFile, Action<long, long> progress = null,
			CancellationToken cancellationToken = default)
		{
			var destinationPath = Path.GetDirectoryName(destinationFile);
			if (!Directory.Exists(destinationPath)) Directory.CreateDirectory(destinationPath);

			var url = await GetDownloadUrl(file);

			const int BufferSize = 8 * 1024;

			using (var httpClient = createAssetClient())
			using (var dest = new FileStream(destinationFile, System.IO.FileMode.Create, FileAccess.Write, FileShare.None, BufferSize))
			{
				httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(ApplicationId);
				using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
				response.EnsureSuccessStatusCode();
				var sizestr = response.Content.Headers.FirstOrDefault(h => h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault() ?? "0";
				long size = 0, read = 0;
				long.TryParse(sizestr, out size);
				var buff = new byte[BufferSize];
				using (var src = await response.Content.ReadAsStreamAsync())
				{
					var n = await src.ReadAsync(buff, 0, BufferSize, cancellationToken);
					while (n > 0)
					{
						await dest.WriteAsync(buff, 0, n, cancellationToken);
						read += n;
						if (size > 0) progress?.Invoke(read, size);
						
						cancellationToken.ThrowIfCancellationRequested();

						n = await src.ReadAsync(buff, 0, BufferSize, cancellationToken);
					}
					cancellationToken.ThrowIfCancellationRequested();
				}
				if (size <= 0) progress?.Invoke(read, read);
			}
		}
	}
}
