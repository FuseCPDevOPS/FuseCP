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
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Octokit;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class ReleaseRoutingTests
{
	[TestMethod]
	public void SourceSettingDefaultsToGitHubAndRoundTripsAsText()
	{
		var defaults = JsonConvert.DeserializeObject<InstallerSpecificSettings>("{}");
		Assert.AreEqual(ReleaseSource.GitHub, defaults.ReleaseSource);
		Assert.AreEqual("https://github.com/FuseCP/FuseCP", Installer.GitHubUrl);
		var serialized = JsonConvert.SerializeObject(new InstallerSpecificSettings { ReleaseSource = ReleaseSource.StableMirror });
		StringAssert.Contains(serialized, "\"ReleaseSource\":\"StableMirror\"");
		Assert.AreEqual(ReleaseSource.StableMirror,
			JsonConvert.DeserializeObject<InstallerSpecificSettings>(serialized).ReleaseSource);
	}

	[TestMethod]
	public void LocalPackageModeRejectsUnverifiedSetupOverride()
	{
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			Releases.ValidateLocalTestOptions(true, new[] { "-LOCAL-SETUP-TEST" }));
		Releases.ValidateLocalTestOptions(false, new[] { "-local-setup-test" });
		Releases.ValidateLocalTestOptions(true, Array.Empty<string>());
	}

	[TestMethod]
	public void OfflineBundleDirectorySelectionAndOptionValidation()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-offline-args-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			Assert.IsNull(Releases.GetOfflineBundleDirectory(Array.Empty<string>(), root));
			Assert.IsNull(Releases.GetOfflineBundleDirectory(Array.Empty<string>(), null));
			Assert.AreEqual(Path.GetFullPath(root), Releases.GetOfflineBundleDirectory(new[] { "-OFFLINE" }, root));
			var bundle = Path.Combine(root, "bundle");
			Assert.AreEqual(Path.GetFullPath(bundle), Releases.GetOfflineBundleDirectory(new[] { $"-offline={bundle}" }, root));
			Assert.ThrowsExactly<InvalidOperationException>(() => Releases.GetOfflineBundleDirectory(new[] { "-offline=" }, root));
			Assert.ThrowsExactly<InvalidOperationException>(() => Releases.GetOfflineBundleDirectory(new[] { "-offline" }, null));

			File.WriteAllText(Path.Combine(root, OfflineBundleReleases.ManifestFileName), "[]");
			Assert.AreEqual(Path.GetFullPath(root), Releases.GetOfflineBundleDirectory(Array.Empty<string>(), root));

			Releases.ValidateOfflineBundleOptions(null, new[] { "-local-setup-test" });
			Releases.ValidateOfflineBundleOptions(root, new[] { "-offline" });
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				Releases.ValidateOfflineBundleOptions(root, new[] { "-local-setup-test" }));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				Releases.ValidateOfflineBundleOptions(null, new[] { "-offline", "-local-package-test" }));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				Releases.ValidateOfflineBundleOptions(null, new[] { "-offline=bundle", "-LOCAL-PACKAGE-TEST" }));
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public async Task OfflineBundleInstallsFromLocalFolderAndVerifiesChecksums()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-offline-release-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			byte[] data;
			using (var stream = new MemoryStream())
			{
				using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
				using (var writer = new StreamWriter(zip.CreateEntry("payload.txt").Open()))
					writer.Write("offline package");
				data = stream.ToArray();
			}
			var hash = Convert.ToHexString(SHA256.HashData(data));
			var serverPackage = OperatingSystem.IsWindows() ? "server.zip" : "server-linux.zip";
			var setupPackage = OperatingSystem.IsWindows() ? "setup.zip" : "setup-linux.zip";
			await File.WriteAllTextAsync(Path.Combine(root, OfflineBundleReleases.ManifestFileName),
				$"[{{\"code\":\"server\",\"platforms\":\"windows\",\"version\":\"v2.0.0\",\"fullFile\":\"server.zip\",\"fullSha256\":\"{hash}\"}}," +
				$"{{\"code\":\"server\",\"platforms\":\"unix\",\"version\":\"v2.0.0\",\"fullFile\":\"server-linux.zip\",\"fullSha256\":\"{hash}\"}}," +
				$"{{\"code\":\"setup2\",\"platforms\":\"windows\",\"version\":\"v2.0.0\",\"fullFile\":\"setup.zip\",\"fullSha256\":\"{hash}\"}}," +
				$"{{\"code\":\"setup2\",\"platforms\":\"unix\",\"version\":\"v2.0.0\",\"fullFile\":\"setup-linux.zip\",\"fullSha256\":\"{hash}\"}}," +
				$"{{\"code\":\"server-deb\",\"platforms\":\"unix\",\"version\":\"v2.0.0\",\"fullFile\":\"server.deb\",\"fullSha256\":\"{hash}\",\"assetOnly\":true}}]");
			await File.WriteAllBytesAsync(Path.Combine(root, "server.zip"), data);
			await File.WriteAllBytesAsync(Path.Combine(root, "server-linux.zip"), data);
			await File.WriteAllBytesAsync(Path.Combine(root, "setup.zip"), data);
			await File.WriteAllBytesAsync(Path.Combine(root, "setup-linux.zip"), data);
			await File.WriteAllBytesAsync(Path.Combine(root, "server.deb"), data);
			var router = new Releases(new InstallerSpecificSettings { ReleaseSource = ReleaseSource.GitHub },
				source => source == ReleaseSource.OfflineBundle ? new OfflineBundleReleases(root)
					: throw new AssertFailedException("A remote source must not be used."), offlineBundle: root);

			var component = (await router.GetAvailableComponentsAsync())[0];
			Assert.IsTrue(component.Offline);
			Assert.IsFalse(component.GitHub);
			Assert.IsFalse(component.Mirror);
			Assert.AreEqual("server", component.ComponentCode);
			Assert.AreEqual(serverPackage, component.FullFilePath);
			Assert.AreEqual(1, (await router.GetAvailableComponentsAsync()).Count);
			var package = new RemoteFile(component, true);
			var setup = await router.GetReleaseFileInfoAsync("setup2", component.VersionName, package);
			Assert.AreEqual("v2.0.0", setup.VersionName);
			Assert.AreEqual(setupPackage, setup.FullFilePath);
			if (!OperatingSystem.IsWindows())
			{
				var serverDeb = await router.GetReleaseFileInfoAsync("server-deb", component.VersionName, package);
				Assert.IsNotNull(serverDeb);
				Assert.IsTrue(serverDeb.AssetOnly);
			}
			await Assert.ThrowsAsync<InvalidDataException>(() => router.GetReleaseFileInfoAsync("setup2", "v2.0.1", package));
			var destination = Path.Combine(root, "downloaded");
			var extracted = Path.Combine(root, "extracted");
			await router.GetFileAndUnzipAsync(package, destination, extracted);
			CollectionAssert.AreEqual(data, await File.ReadAllBytesAsync(destination));
			Assert.AreEqual("offline package", await File.ReadAllTextAsync(Path.Combine(extracted, "payload.txt")));
			await router.GetFileAsync(new RemoteFile(setup, true), destination);
			CollectionAssert.AreEqual(data, await File.ReadAllBytesAsync(destination));

			await File.WriteAllTextAsync(Path.Combine(root, setupPackage), "corrupted");
			await Assert.ThrowsAsync<InvalidDataException>(() => router.GetFileAsync(new RemoteFile(setup, true), destination));
			CollectionAssert.AreEqual(data, await File.ReadAllBytesAsync(destination));
			File.Delete(Path.Combine(root, serverPackage));
			await Assert.ThrowsAsync<FileNotFoundException>(() => router.GetFileAsync(package, destination));
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public async Task OfflineBundleRejectsPackagesFromOtherSources()
	{
		var selected = new Source();
		var offlineRouter = new Releases(new InstallerSpecificSettings { ReleaseSource = ReleaseSource.GitHub },
			_ => selected, offlineBundle: Path.GetTempPath());
		var mirrorFile = new RemoteFile(new ComponentUpdateInfo { Mirror = true, VersionName = "v2.0.0", FullFilePath = "x.zip" }, true);
		await Assert.ThrowsAsync<InvalidOperationException>(() => offlineRouter.GetFileAsync(mirrorFile, "unused"));

		var onlineRouter = new Releases(new InstallerSpecificSettings { ReleaseSource = ReleaseSource.GitHub }, _ => selected);
		var offlineFile = new RemoteFile(new ComponentUpdateInfo { Offline = true, VersionName = "v2.0.0", FullFilePath = "x.zip" }, true);
		await Assert.ThrowsAsync<InvalidOperationException>(() => onlineRouter.GetFileAsync(offlineFile, "unused"));
		await Assert.ThrowsAsync<InvalidOperationException>(() => onlineRouter.GetReleaseFileInfoAsync("setup2", "v2.0.0", offlineFile));
		Assert.AreEqual(0, selected.Calls);
	}

	private sealed class Source : IReleaseSource
	{
		public bool Fail { get; set; }
		public int Calls { get; private set; }
		public void Dispose() { }
		private void Called()
		{
			Calls++;
			if (Fail) throw new IOException("Selected source failed.");
		}
		public Task<List<ComponentInfo>> GetAvailableComponentsAsync() { Called(); return Task.FromResult(new List<ComponentInfo>()); }
		public Task<ComponentUpdateInfo> GetComponentUpdateAsync(string code, string version) { Called(); return Task.FromResult<ComponentUpdateInfo>(null); }
		public Task<ComponentUpdateInfo> GetLatestComponentUpdateAsync(string code) { Called(); return Task.FromResult<ComponentUpdateInfo>(null); }
		public Task<ComponentUpdateInfo> GetReleaseFileInfoAsync(string code, string version) { Called(); return Task.FromResult<ComponentUpdateInfo>(null); }
		public Task DownloadAsync(RemoteFile file, string destination, Action<long, long> progress, CancellationToken token) { Called(); return Task.CompletedTask; }
	}

	private sealed class Handler : HttpMessageHandler
	{
		public Dictionary<string, byte[]> Responses { get; } = new();
		public List<string> Requests { get; } = new();
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Requests.Add(request.RequestUri.AbsoluteUri);
			if (!Responses.TryGetValue(request.RequestUri.AbsolutePath, out var body))
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
			var content = new ByteArrayContent(body);
			content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
				request.RequestUri.AbsolutePath.EndsWith(".zip", StringComparison.Ordinal) ? "application/octet-stream" : "application/json");
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
		}
		protected override void Dispose(bool disposing) { }
	}

	[TestMethod]
	[DataRow(ReleaseSource.GitHub)]
	[DataRow(ReleaseSource.StableMirror)]
	public async Task RoutesAllDiscoveryOperationsOnlyToSelectedSource(ReleaseSource selection)
	{
		var selected = new Source();
		var other = new Source();
		var settings = new InstallerSpecificSettings { ReleaseSource = selection };
		var router = new Releases(settings, source => source == selection ? selected : other);

		await router.GetAvailableComponentsAsync();
		await router.GetComponentUpdateAsync("portal", "v1.0.0");
		await router.GetLatestComponentUpdateAsync("portal");
		await router.GetReleaseFileInfoAsync("portal", "v2.0.0");
		Assert.AreEqual(4, selected.Calls);
		Assert.AreEqual(0, other.Calls);

		selected.Fail = true;
		await Assert.ThrowsAsync<IOException>(() => router.GetAvailableComponentsAsync());
		await Assert.ThrowsAsync<IOException>(() => router.GetComponentUpdateAsync("portal", "v1.0.0"));
		await Assert.ThrowsAsync<IOException>(() => router.GetLatestComponentUpdateAsync("portal"));
		await Assert.ThrowsAsync<IOException>(() => router.GetReleaseFileInfoAsync("portal", "v2.0.0"));
		Assert.AreEqual(0, other.Calls);
	}

	[TestMethod]
	public async Task RejectsPackagesFromAnotherOrUnknownSource()
	{
		var selected = new Source();
		var settings = new InstallerSpecificSettings { ReleaseSource = ReleaseSource.StableMirror };
		var router = new Releases(settings, _ => selected);
		var file = new RemoteFile(new ComponentUpdateInfo { GitHub = true, VersionName = "v2.0.0", FullFilePath = "x.zip" }, true);

		await Assert.ThrowsAsync<InvalidOperationException>(() => router.GetFileAsync(file, "unused"));
		await Assert.ThrowsAsync<InvalidOperationException>(() => router.GetFileAsync(new RemoteFile("https://example.com/x.zip"), "unused"));
		await Assert.ThrowsAsync<InvalidOperationException>(() => router.GetReleaseFileInfoAsync("setup2", "v2.0.0", file));
		Assert.AreEqual(0, selected.Calls);
		settings.ReleaseSource = (ReleaseSource)123;
		await Assert.ThrowsAsync<InvalidOperationException>(() => router.GetAvailableComponentsAsync());
		Assert.AreEqual(0, selected.Calls);
	}

	[TestMethod]
	public async Task MirrorRoutingPinsVersionAndVerifiesBeforeExtraction()
	{
		byte[] archive;
		using (var stream = new MemoryStream())
		{
			using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
			using (var writer = new StreamWriter(zip.CreateEntry("result.txt").Open()))
				writer.Write("verified");
			archive = stream.ToArray();
		}
		var hash = Convert.ToHexString(SHA256.HashData(archive));
		var handler = new Handler();
		handler.Responses["/releases/latest.json"] = Encoding.UTF8.GetBytes("{\"version\":\"v2.0.0\"}");
		handler.Responses["/releases/v2.0.0/release.json"] = Encoding.UTF8.GetBytes(
			$"[{{\"code\":\"portal\",\"version\":\"v2.0.0\",\"fullFile\":\"portal.zip\",\"fullSha256\":\"{hash}\"}}," +
			$"{{\"code\":\"setup2\",\"version\":\"v2.0.0\",\"fullFile\":\"portal.zip\",\"fullSha256\":\"{hash}\"}}]");
		handler.Responses["/releases/v2.0.0/portal.zip"] = archive;
		using var client = new HttpClient(handler);
		var settings = new InstallerSpecificSettings { ReleaseSource = ReleaseSource.StableMirror, IncludePrereleases = true };
		var router = new Releases(settings, source => source == ReleaseSource.StableMirror
			? new StableMirrorReleases(new Uri(Releases.StableMirrorUrl), client)
			: throw new AssertFailedException("Unexpected source contacted."));
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-routing-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			var component = (await router.GetAvailableComponentsAsync())[0];
			var package = new RemoteFile(component, true);
			handler.Responses["/releases/latest.json"] = Encoding.UTF8.GetBytes("{\"version\":\"v2.0.1\"}");
			var setup = await router.GetReleaseFileInfoAsync("setup2", component.VersionName, package);
			Assert.AreEqual("v2.0.0", setup.VersionName);
			var destination = Path.Combine(root, "portal.zip");
			var extracted = Path.Combine(root, "extracted");
			await router.GetFileAndUnzipAsync(package, destination, extracted);
			Assert.AreEqual("verified", await File.ReadAllTextAsync(Path.Combine(extracted, "result.txt")));

			handler.Responses["/releases/v2.0.0/portal.zip"] = Encoding.UTF8.GetBytes("corrupt");
			await Assert.ThrowsAsync<InvalidDataException>(() => router.GetFileAndUnzipAsync(package, destination, extracted));
			Assert.AreEqual("verified", await File.ReadAllTextAsync(Path.Combine(extracted, "result.txt")));
			using var cancellation = new CancellationTokenSource();
			cancellation.Cancel();
			var cancelled = false;
			try
			{
				await router.GetFileAndUnzipAsync(package, destination, extracted, cancellationToken: cancellation.Token);
			}
			catch (OperationCanceledException)
			{
				cancelled = true;
			}
			Assert.IsTrue(cancelled);
			Assert.AreEqual("verified", await File.ReadAllTextAsync(Path.Combine(extracted, "result.txt")));
			CollectionAssert.AreEqual(new[] {
				"https://download.fusecp.com/releases/latest.json",
				"https://download.fusecp.com/releases/v2.0.0/release.json",
				"https://download.fusecp.com/releases/v2.0.0/release.json",
				"https://download.fusecp.com/releases/v2.0.0/portal.zip",
				"https://download.fusecp.com/releases/v2.0.0/portal.zip"
			}, handler.Requests);
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public async Task LocalTestBundleUsesOnlyLocalManifestAndVerifiesBothPackages()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-local-release-{Guid.NewGuid():N}");
		var release = Path.Combine(root, "v2.0.0");
		Directory.CreateDirectory(release);
		try
		{
			byte[] data;
			using (var stream = new MemoryStream())
			{
				using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
				using (var writer = new StreamWriter(zip.CreateEntry("payload.txt").Open()))
					writer.Write("test package");
				data = stream.ToArray();
			}
			var hash = Convert.ToHexString(SHA256.HashData(data));
			await File.WriteAllTextAsync(Path.Combine(root, "latest.json"), "{\"version\":\"v2.0.0\"}");
			await File.WriteAllTextAsync(Path.Combine(release, "release.json"),
				$"[{{\"code\":\"server\",\"version\":\"v2.0.0\",\"fullFile\":\"server.zip\",\"fullSha256\":\"{hash}\"}}," +
				$"{{\"code\":\"setup2\",\"version\":\"v2.0.0\",\"fullFile\":\"setup.zip\",\"fullSha256\":\"{hash}\"}}]");
			await File.WriteAllBytesAsync(Path.Combine(release, "server.zip"), data);
			await File.WriteAllBytesAsync(Path.Combine(release, "setup.zip"), data);
			var router = new Releases(new InstallerSpecificSettings { ReleaseSource = ReleaseSource.GitHub },
				source => source == ReleaseSource.StableMirror ? LocalTestReleases.Create(root)
					: throw new AssertFailedException("A remote source must not be used."), localPackageTest: true);

			var component = (await router.GetAvailableComponentsAsync())[0];
			var package = new RemoteFile(component, true);
			await File.WriteAllTextAsync(Path.Combine(root, "latest.json"), "{\"version\":\"v2.0.1\"}");
			var setup = await router.GetReleaseFileInfoAsync("setup2", component.VersionName, package);
			Assert.AreEqual("v2.0.0", setup.VersionName);
			var destination = Path.Combine(root, "downloaded");
			var extracted = Path.Combine(root, "extracted");
			await router.GetFileAndUnzipAsync(package, destination, extracted);
			CollectionAssert.AreEqual(data, await File.ReadAllBytesAsync(destination));
			Assert.AreEqual("test package", await File.ReadAllTextAsync(Path.Combine(extracted, "payload.txt")));
			await router.GetFileAndUnzipAsync(new RemoteFile(setup, true), destination, extracted);
			CollectionAssert.AreEqual(data, await File.ReadAllBytesAsync(destination));

			await File.WriteAllTextAsync(Path.Combine(release, "setup.zip"), "corrupted");
			await Assert.ThrowsAsync<InvalidDataException>(() => router.GetFileAsync(new RemoteFile(setup, true), destination));
			CollectionAssert.AreEqual(data, await File.ReadAllBytesAsync(destination));
			File.Delete(Path.Combine(release, "server.zip"));
			await Assert.ThrowsAsync<FileNotFoundException>(() => router.GetFileAsync(package, destination));
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task GitHubRoutingDiscoversAndDownloadsTheSelectedRelease(bool includeLegacyId)
	{
		var data = Encoding.UTF8.GetBytes("github package");
		var hash = Convert.ToHexString(SHA256.HashData(data));
		var handler = new Handler();
		handler.Responses["/repos/FuseCP/FuseCP/releases"] = Encoding.UTF8.GetBytes(
			"[{\"id\":1,\"tag_name\":\"v2.0.0\",\"name\":\"v2.0.0\",\"draft\":false,\"prerelease\":false," +
			"\"assets\":[{\"name\":\"release.json\",\"browser_download_url\":\"https://github.com/assets/release.json\"}," +
			"{\"name\":\"portal.zip\",\"browser_download_url\":\"https://github.com/assets/portal.zip\"}]}]");
		var legacyId = includeLegacyId ? "\"id\":250," : "";
		handler.Responses["/assets/release.json"] = Encoding.UTF8.GetBytes(
			$"[{{{legacyId}\"code\":\"portal\",\"version\":\"v2.0.0\",\"fullFile\":\"portal.zip\",\"fullSha256\":\"{hash}\"}}," +
			$"{{\"code\":\"setup2\",\"version\":\"v2.0.0\",\"fullFile\":\"portal.zip\",\"fullSha256\":\"{hash}\"}}]");
		handler.Responses["/assets/portal.zip"] = data;
		var settings = new InstallerSpecificSettings { ReleaseSource = ReleaseSource.GitHub };
		var router = new Releases(settings, source =>
		{
			if (source != ReleaseSource.GitHub) throw new AssertFailedException("Unexpected source contacted.");
			var connection = new Connection(new ProductHeaderValue("FuseCPInstaller"),
				new Octokit.Internal.HttpClientAdapter(() => handler));
			return new GitHubReleases("https://github.com/FuseCP/FuseCP", connection,
				() => new HttpClient(handler, false));
		});
		var destination = Path.Combine(Path.GetTempPath(), $"fusecp-github-routing-{Guid.NewGuid():N}");
		try
		{
			var component = (await router.GetAvailableComponentsAsync())[0];
			Assert.IsTrue(component.GitHub);
			Assert.AreEqual("v2.0.0", component.VersionName);
			var setup = await router.GetReleaseFileInfoAsync("setup2", component.VersionName, new RemoteFile(component, true));
			Assert.AreEqual("portal.zip", setup.FullFilePath);
			Assert.AreEqual(hash, setup.FullSha256);
			await router.GetFileAsync(new RemoteFile(component, true), destination);
			CollectionAssert.AreEqual(data, await File.ReadAllBytesAsync(destination));
			handler.Responses["/assets/portal.zip"] = Encoding.UTF8.GetBytes("corrupted");
			await Assert.ThrowsAsync<InvalidDataException>(() => router.GetFileAsync(new RemoteFile(component, true), destination));
			CollectionAssert.AreEqual(data, await File.ReadAllBytesAsync(destination));
			Assert.IsTrue(handler.Requests.TrueForAll(uri =>
				uri.StartsWith("https://api.github.com/", StringComparison.Ordinal) ||
				uri.StartsWith("https://github.com/", StringComparison.Ordinal)));
		}
		finally
		{
			if (File.Exists(destination)) File.Delete(destination);
			handler.Dispose();
		}
	}

	[TestMethod]
	public void ProxyConfigurationIsAppliedAndMirrorRedirectsAreDisabled()
	{
		var settings = Installer.Current.Settings.Installer;
		var original = settings.Proxy;
		try
		{
			settings.Proxy = new ProxySettings { Address = "http://127.0.0.1:8123", Username = "user" };
			using var handler = Releases.CreateHttpHandler(settings.Proxy, false);
			Assert.IsFalse(handler.AllowAutoRedirect);
			Assert.IsTrue(handler.UseProxy);
			Assert.AreEqual("http://127.0.0.1:8123/", handler.Proxy.GetProxy(new Uri("https://download.fusecp.com/")).AbsoluteUri);
			Assert.IsNotNull(handler.Proxy.Credentials);
		}
		finally
		{
			settings.Proxy = original;
		}
	}
}
