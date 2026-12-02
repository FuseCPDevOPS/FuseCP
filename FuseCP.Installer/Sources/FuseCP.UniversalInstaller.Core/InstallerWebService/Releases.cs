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
using System.Diagnostics;
using System.IO;
using System.Buffers;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NeoSmart.AsyncLock;

namespace FuseCP.UniversalInstaller;

public class Releases
{
	public const string StableMirrorUrl = "https://download.fusecp.com/releases/";
	private readonly InstallerSpecificSettings settings;
	private readonly Func<ReleaseSource, IReleaseSource> sourceFactory;
	private readonly bool localPackageTest;
	private readonly string offlineBundle;
	private static bool offlineBundleAnnounced;

	public static bool LocalPackageTest =>
		Array.Exists(Environment.GetCommandLineArgs(), arg => arg.Equals("-local-package-test", StringComparison.OrdinalIgnoreCase));
	public const string LocalPackageTestWarning = "LOCAL TEST BUNDLE: package checksums do not authenticate the bundle. Use only on a disposable test machine, never in production.";

	public const string OfflineBundleSwitch = "-offline";
	public const string OfflineBundleNotice = "OFFLINE BUNDLE: packages are verified against the bundled release.json checksums only. " +
		"Obtain the bundle from the official release and verify it against the published SHA256SUMS through a trusted channel.";

	private static string InstallerDirectory => Path.GetDirectoryName(Installer.Current.GetEntryAssembly().Location);

	/// <summary>
	/// Returns the offline bundle folder selected with -offline[=&lt;path&gt;], the installer folder when
	/// a release.json manifest sits next to the installer, or null when offline mode is not active.
	/// </summary>
	public static string OfflineBundleDirectory => GetOfflineBundleDirectory(Environment.GetCommandLineArgs(), InstallerDirectory);

	public static bool OfflineBundleActive => !LocalPackageTest && OfflineBundleDirectory != null;

	public static string GetOfflineBundleDirectory(string[] arguments, string installerDirectory)
	{
		ArgumentNullException.ThrowIfNull(arguments);
		foreach (var argument in arguments)
		{
			if (argument == null) continue;
			if (argument.Equals(OfflineBundleSwitch, StringComparison.OrdinalIgnoreCase))
			{
				if (string.IsNullOrWhiteSpace(installerDirectory))
					throw new InvalidOperationException("The installer folder could not be determined; use -offline=<bundle folder> instead.");
				return Path.GetFullPath(installerDirectory);
			}
			if (argument.StartsWith(OfflineBundleSwitch + "=", StringComparison.OrdinalIgnoreCase))
			{
				var path = argument.Substring(OfflineBundleSwitch.Length + 1).Trim('"');
				if (string.IsNullOrWhiteSpace(path))
					throw new InvalidOperationException("The -offline option requires a bundle folder path.");
				return Path.GetFullPath(path);
			}
		}
		return OfflineBundleReleases.IsBundleDirectory(installerDirectory) ? Path.GetFullPath(installerDirectory) : null;
	}

	public Releases() : this(Installer.Current.Settings.Installer, CreateSource, LocalPackageTest,
		LocalPackageTest ? null : OfflineBundleDirectory)
	{
		ValidateLocalTestOptions(localPackageTest, Environment.GetCommandLineArgs());
		ValidateOfflineBundleOptions(offlineBundle, Environment.GetCommandLineArgs());
		if (offlineBundle != null && !offlineBundleAnnounced)
		{
			offlineBundleAnnounced = true;
			Log.WriteInfo($"Using offline release bundle: {offlineBundle}");
			Log.WriteInfo(OfflineBundleNotice);
		}
	}

	public static void ValidateLocalTestOptions(bool localPackageTest, string[] arguments)
	{
		ArgumentNullException.ThrowIfNull(arguments);
		if (localPackageTest && Array.Exists(arguments,
			arg => arg.Equals("-local-setup-test", StringComparison.OrdinalIgnoreCase)))
			throw new InvalidOperationException("The local package test cannot be combined with the unverified local setup option.");
	}

	public static void ValidateOfflineBundleOptions(string offlineBundle, string[] arguments)
	{
		ArgumentNullException.ThrowIfNull(arguments);
		var offlineRequested = Array.Exists(arguments, arg => arg != null &&
			(arg.Equals(OfflineBundleSwitch, StringComparison.OrdinalIgnoreCase) ||
			arg.StartsWith(OfflineBundleSwitch + "=", StringComparison.OrdinalIgnoreCase)));
		if (offlineRequested && Array.Exists(arguments,
			arg => arg.Equals("-local-package-test", StringComparison.OrdinalIgnoreCase)))
			throw new InvalidOperationException("The offline bundle cannot be combined with the local package test.");
		if ((offlineRequested || offlineBundle != null) && Array.Exists(arguments,
			arg => arg.Equals("-local-setup-test", StringComparison.OrdinalIgnoreCase)))
			throw new InvalidOperationException("The offline bundle cannot be combined with the unverified local setup option.");
	}

	public Releases(InstallerSpecificSettings settings, Func<ReleaseSource, IReleaseSource> sourceFactory,
		bool localPackageTest = false, string offlineBundle = null)
	{
		this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
		this.sourceFactory = sourceFactory ?? throw new ArgumentNullException(nameof(sourceFactory));
		this.localPackageTest = localPackageTest;
		this.offlineBundle = offlineBundle;
	}

	private static IReleaseSource CreateSource(ReleaseSource source) => LocalPackageTest
		? LocalTestReleases.Create(Path.Combine(Path.GetDirectoryName(Installer.Current.GetEntryAssembly().Location), "TestRelease"))
		: source switch
	{
		ReleaseSource.GitHub => Installer.Current.GitHub,
		ReleaseSource.StableMirror => new StableMirrorReleases(new Uri(StableMirrorUrl),
			new HttpClient(CreateHttpHandler(false)), ownsClient: true),
		ReleaseSource.OfflineBundle => new OfflineBundleReleases(OfflineBundleDirectory ?? InstallerDirectory),
		_ => throw new InvalidOperationException($"Unknown release source: {source}.")
	};

	private ReleaseSource SelectedReleaseSource =>
		localPackageTest ? ReleaseSource.StableMirror :
		offlineBundle != null ? ReleaseSource.OfflineBundle : settings.ReleaseSource;

	private IReleaseSource SelectedSource(ReleaseSource selected)
	{
		if (!Enum.IsDefined(selected))
			throw new InvalidOperationException($"Unknown release source: {selected}.");
		return sourceFactory(selected)
			?? throw new InvalidOperationException("The selected release source is unavailable.");
	}

	public void EnsureSelectedSource(RemoteFile file) => EnsureSelectedSource(file, SelectedReleaseSource);

	private static void EnsureSelectedSource(RemoteFile file, ReleaseSource selected)
	{
		if (file?.Release == null || !string.IsNullOrEmpty(file.DownloadUrl) ||
			(file.Release.GitHub ? 1 : 0) + (file.Release.Mirror ? 1 : 0) + (file.Release.Offline ? 1 : 0) != 1 ||
			(selected == ReleaseSource.GitHub && !file.Release.GitHub) ||
			(selected == ReleaseSource.StableMirror && !file.Release.Mirror) ||
			(selected == ReleaseSource.OfflineBundle && !file.Release.Offline) ||
			!Enum.IsDefined(selected))
			throw new InvalidOperationException("The package does not belong to the selected release source. Select it again before downloading.");
	}

	public const int MB = 1024 * 1024;
	public const long ChunkSize = 2 * MB;

	public CancellationTokenSource Cancel => Installer.Current.Cancel;

	public static AsyncLock Lock = new AsyncLock();
	public ComponentUpdateInfo GetComponentUpdate(string componentCode, string release)
		=> Task.Run(() => GetComponentUpdateAsync(componentCode, release)).GetAwaiter().GetResult();
	public async Task<ComponentUpdateInfo> GetComponentUpdateAsync(string componentCode, string release)
	{
		using (var alock = await Lock.LockAsync())
		{
			using var source = SelectedSource(SelectedReleaseSource);
			return await source.GetComponentUpdateAsync(componentCode, release);
		}
	}
	public List<ComponentInfo> GetAvailableComponents() => Task.Run(GetAvailableComponentsAsync).GetAwaiter().GetResult();
	public async Task<List<ComponentInfo>> GetAvailableComponentsAsync()
	{
		using (var alock = await Lock.LockAsync()) {
			using var source = SelectedSource(SelectedReleaseSource);
			return await source.GetAvailableComponentsAsync();
		}
	}
	public ComponentUpdateInfo GetLatestComponentUpdate(string componentCode) =>
		Task.Run(() => GetLatestComponentUpdateAsync(componentCode)).GetAwaiter().GetResult();
	public async Task<ComponentUpdateInfo> GetLatestComponentUpdateAsync(string componentCode)
	{
		using (var alock = await Lock.LockAsync())
		{
			using var source = SelectedSource(SelectedReleaseSource);
			return await source.GetLatestComponentUpdateAsync(componentCode);
		}
	}
	public ComponentUpdateInfo GetReleaseFileInfo(string componentCode, string version) =>
		Task.Run(() => GetReleaseFileInfoAsync(componentCode, version)).GetAwaiter().GetResult();

	public ComponentUpdateInfo GetReleaseFileInfo(string componentCode, string version, RemoteFile originatingFile) =>
		Task.Run(() => GetReleaseFileInfoAsync(componentCode, version, originatingFile)).GetAwaiter().GetResult();

	public async Task<ComponentUpdateInfo> GetReleaseFileInfoAsync(string componentCode, string version, RemoteFile originatingFile = null)
	{
		using (var alock = await Lock.LockAsync())
		{
			var selected = SelectedReleaseSource;
			if (originatingFile != null) EnsureSelectedSource(originatingFile, selected);
			using var source = SelectedSource(selected);
			return await source.GetReleaseFileInfoAsync(componentCode, version);
		}
	}
	public static HttpClientHandler CreateHttpHandler(bool allowRedirects)
	{
		var handler = new HttpClientHandler { AllowAutoRedirect = allowRedirects };
		var settings = Installer.Current.Settings.Installer.Proxy;
		if (settings != null && !string.IsNullOrEmpty(settings.Address))
		{
			var proxy = new WebProxy(settings.Address, false);
			if (!string.IsNullOrEmpty(settings.Username))
				proxy.Credentials = new NetworkCredential(settings.Username, settings.Password);
			handler.Proxy = proxy;
			handler.UseProxy = true;
		}
		return handler;
	}
	HttpClientHandler ProxyHandler() => CreateHttpHandler(true);
	public async Task<long> DownloadFileChunkAsync(string url, long offset, long length, byte[] buffer)
	{
		if (length <= 0) return 0;
		var handler = ProxyHandler();
		using var client = handler != null ? new HttpClient(handler) : new HttpClient();
		client.DefaultRequestHeaders.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, offset + length - 1);
		using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
		response.EnsureSuccessStatusCode();
		if (response.StatusCode != HttpStatusCode.PartialContent) throw new InvalidDataException("Request did not return a PartialContent status code.");
		using var stream = await response.Content.ReadAsStreamAsync();
		var size = response.Content.Headers.ContentLength ?? 0;
		int totalRead = 0;
		int read;
		while ((read = await stream.ReadAsync(buffer, totalRead, (int)size - totalRead)) > 0)
		{
			totalRead += read;
		}
		return size;
	}
	public async Task<long> DownloadFileChunkAsync(string url, long offset, long length, Stream stream)
	{
		if (length <= 0) return 0;
		var handler = ProxyHandler();
		using var client = handler != null ? new HttpClient(handler) : new HttpClient();
		client.DefaultRequestHeaders.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, offset + length - 1);
		using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
		response.EnsureSuccessStatusCode();
		if (response.StatusCode != HttpStatusCode.PartialContent) throw new InvalidDataException("Request did not return a PartialContent status code.");
		await response.Content.CopyToAsync(stream);
		return response.Content.Headers.ContentLength ?? 0;
	}
	public async Task<long> GetFileSizeAsync(string url)
	{
		var handler = ProxyHandler();
		using var client = handler != null ? new HttpClient(handler) : new HttpClient();
		var request = new HttpRequestMessage(HttpMethod.Head, url);
		using var response = await client.SendAsync(request);
		response.EnsureSuccessStatusCode();
		return response.Content.Headers.ContentLength ?? -1;
	}

	public void GetFile(RemoteFile file, string destinationFile, Action<long, long> progress = null) =>
		Task.Run(() => GetFileAsync(file, destinationFile, progress)).Wait();

	public static async Task DownloadVerifiedFileAsync(string destinationFile, string sha256, Func<string, Task> download,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrEmpty(sha256) || !Regex.IsMatch(sha256, @"\A[0-9a-fA-F]{64}\z"))
			throw new InvalidDataException("A valid SHA-256 checksum is required for the release package.");

		var destination = Path.GetFullPath(destinationFile);
		Directory.CreateDirectory(Path.GetDirectoryName(destination));
		var temporaryFile = destination + "." + Guid.NewGuid().ToString("N") + ".download";
		try
		{
			await download(temporaryFile);
			byte[] actual;
			using (var stream = File.OpenRead(temporaryFile))
				actual = await SHA256.HashDataAsync(stream, cancellationToken);

			if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(sha256)))
				throw new InvalidDataException("The release package SHA-256 checksum does not match.");

			cancellationToken.ThrowIfCancellationRequested();
			File.Move(temporaryFile, destination, true);
		}
		finally
		{
			if (File.Exists(temporaryFile)) File.Delete(temporaryFile);
		}
	}

	public static async Task DownloadVerifiedArchiveAsync(string destinationFile, string destinationPath, string sha256,
		Func<string, Task> download, Func<string, bool> filter = null, Action<long, long> progress = null)
	{
		await DownloadVerifiedFileAsync(destinationFile, sha256, download);
		if (string.IsNullOrEmpty(destinationPath)) destinationPath = Path.GetDirectoryName(Path.GetFullPath(destinationFile));
		Directory.CreateDirectory(destinationPath);
		Unzip.UnzipFile(destinationFile, destinationPath, filter, progress: progress);
		Installer.Current.Cancel.Token.ThrowIfCancellationRequested();
	}

	public async Task GetFileAsync(RemoteFile file, string destinationFile, Action<long, long> progress = null,
		CancellationToken cancellationToken = default)
	{
		using (var alock = await Lock.LockAsync())
		{
			using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Installer.Current.Cancel.Token, cancellationToken);
			cancellation.Token.ThrowIfCancellationRequested();
			var selected = SelectedReleaseSource;
			EnsureSelectedSource(file, selected);
			using var source = SelectedSource(selected);
			await source.DownloadAsync(file, destinationFile, progress, cancellation.Token);
		}
	}
	public async Task GetFileAndUnzipAsync(RemoteFile file, string destinationFile, string destinationPath, Func<string, bool> filter = null, 
		Action<long, long> progress = null, CancellationToken cancellationToken = default)
	{
		using (var alock = await Lock.LockAsync())
		{
			using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Installer.Current.Cancel.Token, cancellationToken);
			cancellation.Token.ThrowIfCancellationRequested();
			var selected = SelectedReleaseSource;
			EnsureSelectedSource(file, selected);
			using var source = SelectedSource(selected);
			await source.DownloadAsync(file, destinationFile, progress, cancellation.Token);
			cancellation.Token.ThrowIfCancellationRequested();
			if (file.File.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ||
				file.File.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
			{
				if (string.IsNullOrEmpty(destinationPath)) destinationPath = Path.GetDirectoryName(Path.GetFullPath(destinationFile));
				Directory.CreateDirectory(destinationPath);
				Unzip.UnzipFile(destinationFile, destinationPath, filter, progress: progress);
				cancellation.Token.ThrowIfCancellationRequested();
			}
		}
	}
}
