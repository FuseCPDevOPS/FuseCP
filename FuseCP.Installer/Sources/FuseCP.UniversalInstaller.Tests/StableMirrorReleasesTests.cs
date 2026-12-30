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
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class StableMirrorReleasesTests
{
	private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
	private static readonly Uri BaseUri = new("https://download.fusecp.com/releases/");

	private sealed class Handler : HttpMessageHandler
	{
		public Dictionary<string, string> Responses { get; } = new();
		public List<string> Requests { get; } = new();

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var path = request.RequestUri.AbsolutePath;
			Requests.Add(path);
			return Task.FromResult(Responses.TryGetValue(path, out var body)
				? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
				: new HttpResponseMessage(HttpStatusCode.NotFound));
		}
	}

	private static string Entry(string version = "v2.0.0", string filename = "FuseCP-Portal.7z", string hash = Hash,
		bool beta = false, string code = "portal") =>
		$"{{\"code\":\"{code}\",\"version\":\"{version}\",\"beta\":{beta.ToString().ToLowerInvariant()}," +
		$"\"fullFile\":\"{filename}\",\"fullSha256\":\"{hash}\",\"platforms\":\"windows\"}}";

	[TestMethod]
	public async Task ResolvesLatestToAnImmutableVersionDirectory()
	{
		var handler = new Handler();
		handler.Responses["/releases/latest.json"] = "{\"version\":\"v2.0.0\"}";
		handler.Responses["/releases/v2.0.0/release.json"] = $"[{Entry()},{Entry(code: "setup2")}]";
		using var client = new HttpClient(handler);
		var mirror = new StableMirrorReleases(BaseUri, client);

		var components = await mirror.GetAvailableComponentsAsync();

		Assert.HasCount(1, components);
		Assert.IsTrue(components[0].Mirror);
		Assert.AreEqual("v2.0.0", components[0].VersionName);
		Assert.AreEqual("https://download.fusecp.com/releases/v2.0.0/FuseCP-Portal.7z",
			mirror.GetDownloadUri(new RemoteFile(new ComponentUpdateInfo(components[0]), true)).AbsoluteUri);
		CollectionAssert.AreEqual(new[] { "/releases/latest.json", "/releases/v2.0.0/release.json" }, handler.Requests);
	}

	[TestMethod]
	public async Task SurfacesOptionalReleasedDateFromManifest()
	{
		var dated = new Handler();
		dated.Responses["/releases/v2.0.0/release.json"] =
			"[" + Entry().Replace("}", ",\"released\":\"2026-12-29T10:30:00Z\"}") + "]";
		using (var client = new HttpClient(dated))
		{
			var components = await new StableMirrorReleases(BaseUri, client).GetComponentsAsync("v2.0.0");

			Assert.HasCount(1, components);
			Assert.AreEqual(new DateTime(2026, 12, 29, 10, 30, 0, DateTimeKind.Utc), components[0].ReleasedUtc);
		}

		var undated = new Handler();
		undated.Responses["/releases/v2.0.0/release.json"] = "[" + Entry() + "]";
		using (var client = new HttpClient(undated))
		{
			var components = await new StableMirrorReleases(BaseUri, client).GetComponentsAsync("v2.0.0");

			Assert.HasCount(1, components);
			Assert.IsNull(components[0].ReleasedUtc);
		}
	}

	[TestMethod]
	[DataRow("v2.0.0-beta.1")]
	[DataRow("../v2.0.0")]
	[DataRow("2.0.0")]
	[DataRow("v02.0.0")]
	[DataRow("v65535.0.0")]
	public async Task RejectsInvalidOrPrereleaseIndexVersions(string version)
	{
		var handler = new Handler();
		handler.Responses["/releases/latest.json"] = $"{{\"version\":\"{version}\"}}";
		using var client = new HttpClient(handler);

		await Assert.ThrowsAsync<InvalidDataException>(() => new StableMirrorReleases(BaseUri, client).GetAvailableComponentsAsync());
		Assert.HasCount(1, handler.Requests);
	}

	[TestMethod]
	public async Task RejectsMismatchedManifestUnsafePathsAndMissingChecksums()
	{
		var invalidEntries = new[]
		{
			Entry(version: "v2.0.1"),
			Entry(beta: true),
			Entry(filename: "../outside.7z"),
			Entry(hash: ""),
			Entry().Replace("}", ",\"updateFile\":\"update.7z\"}"),
			Entry() + "," + Entry()
		};
		foreach (var entry in invalidEntries)
		{
			var handler = new Handler();
			handler.Responses["/releases/v2.0.0/release.json"] = $"[{entry}]";
			using var client = new HttpClient(handler);
			var mirror = new StableMirrorReleases(BaseUri, client);

			await Assert.ThrowsAsync<InvalidDataException>(() => mirror.GetComponentsAsync("v2.0.0"));
		}
	}

	[TestMethod]
	public void RejectsNonHttpsMirror()
	{
		using var client = new HttpClient(new Handler());
		Assert.Throws<ArgumentException>(() => new StableMirrorReleases(new Uri("http://download.fusecp.com/releases/"), client));
	}

	[TestMethod]
	public async Task HttpFailureIsReportedWithoutTryingAnotherSource()
	{
		var handler = new Handler();
		using var client = new HttpClient(handler);
		var mirror = new StableMirrorReleases(BaseUri, client);

		await Assert.ThrowsAsync<HttpRequestException>(() => mirror.GetAvailableComponentsAsync());
		CollectionAssert.AreEqual(new[] { "/releases/latest.json" }, handler.Requests);
	}

	[TestMethod]
	public async Task DownloadChecksHashBeforeReplacingExistingFile()
	{
		var handler = new Handler();
		handler.Responses["/releases/v2.0.0/FuseCP-Portal.7z"] = "complete";
		using var client = new HttpClient(handler);
		var mirror = new StableMirrorReleases(BaseUri, client);
		var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("complete")));
		var file = new RemoteFile(new ComponentUpdateInfo
		{
			Mirror = true, VersionName = "v2.0.0", FullFilePath = "FuseCP-Portal.7z", FullSha256 = checksum
		}, true);
		var destination = Path.Combine(Path.GetTempPath(), $"fusecp-mirror-test-{Guid.NewGuid():N}");
		try
		{
			await mirror.DownloadAsync(file, destination, null, CancellationToken.None);
			Assert.AreEqual("complete", await File.ReadAllTextAsync(destination));

			handler.Responses["/releases/v2.0.0/FuseCP-Portal.7z"] = "corrupted";
			await Assert.ThrowsAsync<InvalidDataException>(() => mirror.DownloadAsync(file, destination, null, CancellationToken.None));
			Assert.AreEqual("complete", await File.ReadAllTextAsync(destination));
		}
		finally
		{
			if (File.Exists(destination)) File.Delete(destination);
		}
	}
}
