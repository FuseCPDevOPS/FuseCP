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
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace FuseCP.UniversalInstaller;

/// <summary>
/// Installs from a local folder holding the published release assets of one release:
/// the release.json manifest next to the component packages it describes. Every package
/// is verified against the manifest's SHA-256 checksums before use. The manifest itself
/// is authenticated only by how the bundle was obtained; download the assets from the
/// official release and verify them against the published SHA256SUMS when transferring.
/// </summary>
public sealed class OfflineBundleReleases : IReleaseSource
{
	public const string ManifestFileName = "release.json";

	private readonly string directory;

	public OfflineBundleReleases(string directory)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(directory);
		this.directory = Path.GetFullPath(directory);
	}

	public void Dispose() { }

	public static bool IsBundleDirectory(string directory) =>
		!string.IsNullOrWhiteSpace(directory) && File.Exists(Path.Combine(directory, ManifestFileName));

	private static string ValidateVersion(string version)
	{
		if (string.IsNullOrEmpty(version) ||
			!Regex.IsMatch(version, @"\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z]+(\.[0-9A-Za-z]+)*)?\z"))
			throw new InvalidDataException("The offline bundle manifest must identify a release with a vMAJOR.MINOR.PATCH tag.");
		return version;
	}

	private static string ValidateFilename(string filename)
	{
		if (string.IsNullOrEmpty(filename) || filename == "." || filename == ".." ||
			!Regex.IsMatch(filename, @"\A[A-Za-z0-9._-]+\z"))
			throw new InvalidDataException("The offline bundle manifest contains an invalid package filename.");
		return filename;
	}

	private static void ValidateHash(string hash)
	{
		if (string.IsNullOrEmpty(hash) || !Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z"))
			throw new InvalidDataException("The offline bundle manifest must include a SHA-256 checksum for each package.");
	}

	private async Task<List<ComponentInfo>> GetComponentsAsync()
	{
		var manifest = Path.Combine(directory, ManifestFileName);
		if (!File.Exists(manifest))
			throw new FileNotFoundException($"The offline bundle manifest was not found: {manifest}. " +
				"Place the release's release.json and its packages in the bundle folder.", manifest);
		var json = await File.ReadAllTextAsync(manifest);
		var entries = JsonConvert.DeserializeObject<ElementJson[]>(json)
			?? throw new InvalidDataException("The offline bundle manifest is empty.");
		if (entries.Length == 0) throw new InvalidDataException("The offline bundle manifest has no components.");

		string version = null;
		var codePlatforms = new Dictionary<string, Platforms>(StringComparer.OrdinalIgnoreCase);
		var components = new List<ComponentInfo>();
		foreach (var entry in entries)
		{
			if (entry == null || string.IsNullOrWhiteSpace(entry.code))
				throw new InvalidDataException("The offline bundle manifest contains an invalid component.");
			version ??= ValidateVersion(entry.version);
			if (!string.Equals(entry.version, version, StringComparison.Ordinal))
				throw new InvalidDataException("The offline bundle manifest must describe a single release.");
			var component = new ComponentInfo(new ElementInfo(entry)) { Offline = true };
			if (codePlatforms.TryGetValue(component.ComponentCode, out var existingPlatforms) &&
				(existingPlatforms & component.Platforms) != 0)
				throw new InvalidDataException("The offline bundle manifest contains duplicate components for a platform.");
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
		var components = await GetComponentsAsync();
		return components.Where(component => !component.AssetOnly &&
			!string.Equals(component.ComponentCode, "setup2", StringComparison.OrdinalIgnoreCase) &&
			component.SupportsPlatform(ComponentInfo.CurrentPlatform)).ToList();
	}

	public async Task<ComponentUpdateInfo> GetLatestComponentUpdateAsync(string componentCode)
	{
		var components = await GetComponentsAsync();
		return components.FirstOrDefault(component =>
			string.Equals(component.ComponentCode, componentCode, StringComparison.OrdinalIgnoreCase) &&
			component.SupportsPlatform(ComponentInfo.CurrentPlatform));
	}

	public async Task<ComponentUpdateInfo> GetComponentUpdateAsync(string componentCode, string version)
	{
		var components = await GetComponentsAsync();
		if (!GitHubReleases.IsUpdateAvailable(version, components[0].VersionName)) return null;
		return components.FirstOrDefault(component =>
			string.Equals(component.ComponentCode, componentCode, StringComparison.OrdinalIgnoreCase) &&
			component.SupportsPlatform(ComponentInfo.CurrentPlatform) &&
			!string.IsNullOrWhiteSpace(component.UpgradeFilePath));
	}

	public async Task<ComponentUpdateInfo> GetReleaseFileInfoAsync(string componentCode, string version)
	{
		if (!string.IsNullOrEmpty(version) && version[0] != 'v') version = "v" + version;
		var components = await GetComponentsAsync();
		if (!string.Equals(components[0].VersionName, version, StringComparison.Ordinal))
			throw new InvalidDataException($"The offline bundle contains release {components[0].VersionName}, not {version}.");
		return components.FirstOrDefault(component =>
			string.Equals(component.ComponentCode, componentCode, StringComparison.OrdinalIgnoreCase) &&
			component.SupportsPlatform(ComponentInfo.CurrentPlatform));
	}

	public Task DownloadAsync(RemoteFile file, string destination, Action<long, long> progress, CancellationToken cancellationToken)
	{
		if (file?.Release?.Offline != true || file.Release.GitHub || file.Release.Mirror || !string.IsNullOrEmpty(file.DownloadUrl))
			throw new ArgumentException("An offline bundle package is required.", nameof(file));
		ValidateHash(file.Sha256);
		var source = Path.Combine(directory, ValidateFilename(file.File));
		return Releases.DownloadVerifiedFileAsync(destination, file.Sha256,
			temporaryFile => CopyToTemporaryFileAsync(source, temporaryFile, progress, cancellationToken), cancellationToken);
	}

	private static async Task CopyToTemporaryFileAsync(string source, string destination, Action<long, long> progress,
		CancellationToken cancellationToken)
	{
		if (!File.Exists(source))
			throw new FileNotFoundException($"The package was not found in the offline bundle: {source}", source);
		await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
		await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
		var size = input.Length;
		var buffer = new byte[81920];
		long total = 0;
		int read;
		while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
		{
			await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
			total += read;
			progress?.Invoke(total, size);
		}
		cancellationToken.ThrowIfCancellationRequested();
	}
}
