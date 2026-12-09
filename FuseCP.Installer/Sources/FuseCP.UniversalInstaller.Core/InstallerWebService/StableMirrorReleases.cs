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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace FuseCP.UniversalInstaller;

public sealed class StableMirrorReleases : IReleaseSource
{
	private sealed class MirrorIndex
	{
		public string Version { get; set; }
	}

	private readonly Uri baseUri;
	private readonly HttpClient client;
	private readonly bool ownsClient;

	public StableMirrorReleases(Uri baseUri, HttpClient client, bool ownsClient = false)
	{
		if (baseUri == null || !baseUri.IsAbsoluteUri || baseUri.Scheme != Uri.UriSchemeHttps ||
			!string.IsNullOrEmpty(baseUri.UserInfo) || !string.IsNullOrEmpty(baseUri.Query) ||
			!string.IsNullOrEmpty(baseUri.Fragment) || !baseUri.AbsolutePath.EndsWith("/", StringComparison.Ordinal))
			throw new ArgumentException("The mirror must be an HTTPS directory URL.", nameof(baseUri));
		this.baseUri = baseUri;
		this.client = client ?? throw new ArgumentNullException(nameof(client));
		this.ownsClient = ownsClient;
	}

	public void Dispose()
	{
		if (ownsClient) client.Dispose();
	}

	private static string ValidateVersion(string version)
	{
		if (string.IsNullOrEmpty(version) || !Regex.IsMatch(version, @"\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z") ||
			!Version.TryParse(version.Substring(1), out var parsed) ||
			parsed.Major > 65534 || parsed.Minor > 65534 || parsed.Build > 65534)
			throw new InvalidDataException("The stable mirror must identify a stable release with a vMAJOR.MINOR.PATCH tag.");
		return version;
	}

	private static string ValidateFilename(string filename)
	{
		if (string.IsNullOrEmpty(filename) || filename == "." || filename == ".." ||
			!Regex.IsMatch(filename, @"\A[A-Za-z0-9._-]+\z"))
			throw new InvalidDataException("The mirror manifest contains an invalid package filename.");
		return filename;
	}

	private static void ValidateHash(string hash)
	{
		if (string.IsNullOrEmpty(hash) || !Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z"))
			throw new InvalidDataException("The mirror manifest must include a SHA-256 checksum for each package.");
	}

	private Uri ReleaseUri(string version, string filename) =>
		new Uri(baseUri, $"{ValidateVersion(version)}/{ValidateFilename(filename)}");

	public async Task<string> GetLatestVersionAsync()
	{
		var json = await client.GetStringAsync(new Uri(baseUri, "latest.json"));
		var index = JsonConvert.DeserializeObject<MirrorIndex>(json)
			?? throw new InvalidDataException("The stable mirror index is empty.");
		return ValidateVersion(index.Version);
	}

	public async Task<List<ComponentInfo>> GetComponentsAsync(string version)
	{
		version = ValidateVersion(version);
		var json = await client.GetStringAsync(ReleaseUri(version, "release.json"));
		var entries = JsonConvert.DeserializeObject<ElementJson[]>(json)
			?? throw new InvalidDataException("The stable mirror manifest is empty.");
		if (entries.Length == 0) throw new InvalidDataException("The stable mirror manifest has no components.");

		var codePlatforms = new Dictionary<string, Platforms>(StringComparer.OrdinalIgnoreCase);
		var components = new List<ComponentInfo>();
		foreach (var entry in entries)
		{
			if (entry == null || string.IsNullOrWhiteSpace(entry.code))
				throw new InvalidDataException("The stable mirror manifest contains an invalid component.");
			if (!string.Equals(entry.version, version, StringComparison.Ordinal) || entry.beta)
				throw new InvalidDataException("The stable mirror manifest does not match the selected stable release.");
			var component = new ComponentInfo(new ElementInfo(entry)) { Mirror = true };
			if (codePlatforms.TryGetValue(component.ComponentCode, out var existingPlatforms) &&
				(existingPlatforms & component.Platforms) != 0)
				throw new InvalidDataException("The stable mirror manifest contains duplicate components for a platform.");
			codePlatforms[component.ComponentCode] = existingPlatforms | component.Platforms;
			ValidateFilename(component.FullFilePath);
			ValidateHash(component.FullSha256);
			if (!string.IsNullOrEmpty(component.UpgradeFilePath))
			{
				ValidateFilename(component.UpgradeFilePath);
				ValidateHash(component.UpgradeSha256);
			}
			components.Add(component);
		}
		return components;
	}

	public async Task<List<ComponentInfo>> GetAvailableComponentsAsync()
	{
		var components = await GetComponentsAsync(await GetLatestVersionAsync());
		return components.Where(component => !component.AssetOnly &&
			!string.Equals(component.ComponentCode, "setup2", StringComparison.OrdinalIgnoreCase) &&
			component.SupportsPlatform(ComponentInfo.CurrentPlatform)).ToList();
	}

	public async Task<ComponentUpdateInfo> GetLatestComponentUpdateAsync(string componentCode)
	{
		var components = await GetComponentsAsync(await GetLatestVersionAsync());
		return components.FirstOrDefault(component =>
			string.Equals(component.ComponentCode, componentCode, StringComparison.OrdinalIgnoreCase) &&
			component.SupportsPlatform(ComponentInfo.CurrentPlatform));
	}

	public async Task<ComponentUpdateInfo> GetComponentUpdateAsync(string componentCode, string version)
	{
		var latest = await GetLatestVersionAsync();
		if (!GitHubReleases.IsUpdateAvailable(version, latest)) return null;
		var components = await GetComponentsAsync(latest);
		return components.FirstOrDefault(component =>
			string.Equals(component.ComponentCode, componentCode, StringComparison.OrdinalIgnoreCase) &&
			component.SupportsPlatform(ComponentInfo.CurrentPlatform) &&
			!string.IsNullOrWhiteSpace(component.UpgradeFilePath));
	}

	public async Task<ComponentUpdateInfo> GetReleaseFileInfoAsync(string componentCode, string version)
	{
		if (!string.IsNullOrEmpty(version) && version[0] != 'v') version = "v" + version;
		var components = await GetComponentsAsync(version);
		return components.FirstOrDefault(component =>
			string.Equals(component.ComponentCode, componentCode, StringComparison.OrdinalIgnoreCase) &&
			component.SupportsPlatform(ComponentInfo.CurrentPlatform));
	}

	public Uri GetDownloadUri(RemoteFile file)
	{
		if (file?.Release?.Mirror != true || file.Release.GitHub || !string.IsNullOrEmpty(file.DownloadUrl))
			throw new ArgumentException("A mirror release package is required.", nameof(file));
		ValidateHash(file.Sha256);
		return ReleaseUri(file.Release.VersionName, file.File);
	}

	public Task DownloadAsync(RemoteFile file, string destination, Action<long, long> progress, CancellationToken cancellationToken)
	{
		var uri = GetDownloadUri(file);
		return Releases.DownloadVerifiedFileAsync(destination, file.Sha256,
			temporaryFile => DownloadToTemporaryFileAsync(uri, temporaryFile, progress, cancellationToken), cancellationToken);
	}

	private async Task DownloadToTemporaryFileAsync(Uri uri, string destination, Action<long, long> progress, CancellationToken cancellationToken)
	{
		using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
		response.EnsureSuccessStatusCode();
		var size = response.Content.Headers.ContentLength ?? 0;
		await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
		await using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
		var buffer = new byte[81920];
		long total = 0;
		int read;
		while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
		{
			await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
			total += read;
			progress?.Invoke(total, size);
		}
		cancellationToken.ThrowIfCancellationRequested();
	}
}
