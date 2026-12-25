// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using FuseCP.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	[TestClass]
	[DoNotParallelize]
	public class ServerUpdateFeedTests
	{
		private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

		private class TestFeed : ServerUpdateFeed
		{
			public Func<Task<List<ServerUpdateVersionInfo>>> GitHub { get; set; }
			public Func<Task<List<ServerUpdateVersionInfo>>> Mirror { get; set; }
			public int GitHubCalls { get; private set; }
			public int MirrorCalls { get; private set; }

			public TestFeed(string gitHubUrl, string mirrorUrl) : base(gitHubUrl, mirrorUrl) { }

			internal override Task<List<ServerUpdateVersionInfo>> EnumerateGitHubCoreAsync()
			{
				GitHubCalls++;
				return GitHub == null ? Task.FromResult(new List<ServerUpdateVersionInfo>()) : GitHub();
			}

			internal override Task<List<ServerUpdateVersionInfo>> EnumerateMirrorCoreAsync()
			{
				MirrorCalls++;
				return Mirror == null ? Task.FromResult(new List<ServerUpdateVersionInfo>()) : Mirror();
			}
		}

		private static ServerUpdateFeed.ServerReleaseManifest Manifest(string tagName = "v1.2.3", bool prerelease = false, bool draft = false,
			params ServerUpdateFeed.ServerReleaseAsset[] assets) =>
			new ServerUpdateFeed.ServerReleaseManifest { TagName = tagName, Prerelease = prerelease, Draft = draft, Assets = new List<ServerUpdateFeed.ServerReleaseAsset>(assets) };

		private static ServerUpdateFeed.ServerReleaseAsset Asset(string name, string url) =>
			new ServerUpdateFeed.ServerReleaseAsset { Name = name, BrowserDownloadUrl = url };

		private static string ElementJson(string code = "agent", string version = "v1.2.3", string fullFile = "FuseCP-Agent.zip",
			string updateFile = null, string hash = Hash, string platforms = "windows,unix") =>
			$@"{{""application"":""FuseCP"",""name"":""Agent"",""code"":""{code}"",""version"":""{version}"",""platforms"":""{platforms}"",""fullFile"":""{fullFile}"",""updateFile"":""{updateFile ?? string.Empty}"",""fullSha256"":""{hash}"",""updateSha256"":""{(string.IsNullOrEmpty(updateFile) ? string.Empty : hash)}""}}";

		private static List<ServerUpdateVersionInfo> GitHubEntries(string version, string source = ServerUpdateFeed.GitHubSource) =>
			new List<ServerUpdateVersionInfo>
			{
				new ServerUpdateVersionInfo { Version = version, Source = source, FileName = "FuseCP-Agent.zip", DownloadUrl = "https://example.invalid/x.zip", Sha256 = Hash }
			};

		[TestInitialize]
		public void ClearCache() => ServerUpdateFeed.InvalidateCache();

		#region Manifest parsing

		[TestMethod]
		public void ParseSelectsUpdateArtifactWhenChecksummed()
		{
			var json = "[" + ElementJson(updateFile: "FuseCP-Agent-Update.zip") + "]";
			var release = Manifest(assets: new[] {
				Asset("release.json", "https://example.invalid/release.json"),
				Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip"),
				Asset("FuseCP-Agent-Update.zip", "https://example.invalid/update.zip") });

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release);

			Assert.HasCount(1, results);
			Assert.IsTrue(results[0].IsUpdateArtifact);
			Assert.AreEqual("FuseCP-Agent-Update.zip", results[0].FileName);
			Assert.AreEqual("https://example.invalid/update.zip", results[0].DownloadUrl);
			Assert.AreEqual(Hash, results[0].Sha256);
			Assert.AreEqual(ServerUpdateFeed.GitHubSource, results[0].Source);
		}

		[TestMethod]
		public void ParseFallsBackToFullArtifactWhenNoUpdateFile()
		{
			var json = "[" + ElementJson() + "]";
			var release = Manifest(assets: new[] { Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip") });

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release);

			Assert.HasCount(1, results);
			Assert.IsFalse(results[0].IsUpdateArtifact);
			Assert.AreEqual("FuseCP-Agent.zip", results[0].FileName);
		}

		[TestMethod]
		public void ParseIgnoresNonServerComponentsAndUnsupportedPlatforms()
		{
			var json = "[" + ElementJson(code: "portal") + "," + ElementJson(platforms: "macos") + "]";
			var release = Manifest();

			Assert.IsEmpty(ServerUpdateFeed.ParseServerArtifacts(json, release));
		}

		[TestMethod]
		public void ParseAcceptsLegacyServerComponentCode()
		{
			// Transitional: manifests published before the component rename label the
			// Agent package with code "server"; both vocabularies must resolve.
			var json = "[{\"code\":\"server\",\"version\":\"v1.2.3\",\"platforms\":\"windows\",\"fullFile\":\"FuseCP-Agent.zip\",\"fullSha256\":\"" + Hash + "\"}]";
			var release = Manifest(assets: Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip"));

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release);

			Assert.HasCount(1, results);
			Assert.IsFalse(results[0].IsUpdateArtifact);
			Assert.AreEqual("FuseCP-Agent.zip", results[0].FileName);
		}

		[TestMethod]
		public void ParseRejectsMissingChecksum()
		{
			var json = "[{\"code\":\"server\",\"version\":\"v1.2.3\",\"platforms\":\"windows\",\"fullFile\":\"FuseCP-Server.zip\",\"fullSha256\":\"\"}]";
			var release = Manifest(assets: Asset("FuseCP-Server.zip", "https://example.invalid/full.zip"));

			Assert.Throws<InvalidDataException>(() => ServerUpdateFeed.ParseServerArtifacts(json, release));
		}

		[TestMethod]
		public void ParseRejectsUnsafeFileNames()
		{
			var json = "[" + ElementJson(fullFile: "../evil.zip") + "]";
			var release = Manifest(assets: new[] { Asset("evil.zip", "https://example.invalid/evil.zip") });

			Assert.Throws<InvalidDataException>(() => ServerUpdateFeed.ParseServerArtifacts(json, release));
		}

		[TestMethod]
		public void ParseRejectsNonHttpsDownloadUrls()
		{
			var json = "[" + ElementJson() + "]";
			var release = Manifest(assets: new[] { Asset("FuseCP-Agent.zip", "http://example.invalid/full.zip") });

			Assert.Throws<InvalidDataException>(() => ServerUpdateFeed.ParseServerArtifacts(json, release));
		}

		[TestMethod]
		public void ParseRejectsManifestWithoutArtifactAsset()
		{
			var json = "[" + ElementJson() + "]";
			var release = Manifest(assets: new[] { Asset("something-else.zip", "https://example.invalid/x.zip") });

			Assert.Throws<InvalidDataException>(() => ServerUpdateFeed.ParseServerArtifacts(json, release));
		}

		[TestMethod]
		public void ParseSkipsDraftAndPrereleases()
		{
			var json = "[" + ElementJson() + "]";

			Assert.IsEmpty(ServerUpdateFeed.ParseServerArtifacts(json, Manifest(draft: true)));
			Assert.IsEmpty(ServerUpdateFeed.ParseServerArtifacts(json, Manifest(prerelease: true)));
		}

		#endregion

		#region Source chain composition

		[TestMethod]
		public async Task GitHubOnlyFeedWorksWithoutMirrorConfigured()
		{
			var feed = new TestFeed("https://github.test/repo", null)
			{
				GitHub = () => Task.FromResult(GitHubEntries("v1.0.0"))
			};

			var versions = await feed.GetAvailableVersionsAsync(true);

			Assert.HasCount(1, versions);
			Assert.AreEqual("v1.0.0", versions[0].Version);
			Assert.AreEqual(0, feed.MirrorCalls);
		}

		[TestMethod]
		public async Task HealthyGitHubSourceSkipsMirrorFallback()
		{
			var feed = new TestFeed("https://github.test/repo", "https://mirror.test/releases/")
			{
				GitHub = () => Task.FromResult(GitHubEntries("v1.0.0")),
				Mirror = () => Task.FromResult(new List<ServerUpdateVersionInfo>
				{
					new ServerUpdateVersionInfo { Version = "v9.9.9", Source = ServerUpdateFeed.MirrorSource }
				})
			};

			var versions = await feed.GetAvailableVersionsAsync(true);

			Assert.HasCount(1, versions);
			Assert.AreEqual("v1.0.0", versions[0].Version);
			Assert.AreEqual(ServerUpdateFeed.GitHubSource, versions[0].Source);
			Assert.AreEqual(0, feed.MirrorCalls);
		}

		[TestMethod]
		public async Task MirrorTakesOverWhenGitHubFails()
		{
			var feed = new TestFeed("https://github.test/repo", "https://mirror.test/releases/")
			{
				GitHub = () => throw new HttpRequestException("github unreachable"),
				Mirror = () => Task.FromResult(GitHubEntries("v2.0.0", ServerUpdateFeed.MirrorSource))
			};

			var versions = await feed.GetAvailableVersionsAsync(true);

			Assert.HasCount(1, versions);
			Assert.AreEqual("v2.0.0", versions[0].Version);
			Assert.AreEqual(ServerUpdateFeed.MirrorSource, versions[0].Source);
		}

		[TestMethod]
		public async Task FeedFailsOnlyWhenAllSourcesFail()
		{
			var feed = new TestFeed("https://github.test/repo", "https://mirror.test/releases/")
			{
				GitHub = () => throw new HttpRequestException("github unreachable"),
				Mirror = () => throw new HttpRequestException("mirror unreachable")
			};

			await Assert.ThrowsAsync<InvalidDataException>(() => feed.GetAvailableVersionsAsync(true));
		}

		[TestMethod]
		public async Task MirrorFallbackIsUsedWhenGitHubYieldsNoVersions()
		{
			var feed = new TestFeed("https://github.test/repo", "https://mirror.test/releases/")
			{
				GitHub = () => Task.FromResult(new List<ServerUpdateVersionInfo>()),
				Mirror = () => Task.FromResult(GitHubEntries("v9.9.9", ServerUpdateFeed.MirrorSource))
			};

			var versions = await feed.GetAvailableVersionsAsync(true);

			Assert.HasCount(1, versions);
			Assert.AreEqual("v9.9.9", versions[0].Version);
			Assert.AreEqual(ServerUpdateFeed.MirrorSource, versions[0].Source);
			Assert.AreEqual(1, feed.MirrorCalls);
		}

		[TestMethod]
		public async Task EmptyGitHubWithUnreachableMirrorReturnsNoVersionsWithoutFailing()
		{
			var feed = new TestFeed("https://github.test/repo", "https://mirror.test/releases/")
			{
				GitHub = () => Task.FromResult(new List<ServerUpdateVersionInfo>()),
				Mirror = () => throw new HttpRequestException("mirror unreachable")
			};

			var versions = await feed.GetAvailableVersionsAsync(true);

			Assert.IsEmpty(versions);
			Assert.AreEqual(1, feed.MirrorCalls);
		}

		[TestMethod]
		public async Task VersionsSortDescending()
		{
			var feed = new TestFeed("https://github.test/repo", null)
			{
				GitHub = () => Task.FromResult(new List<ServerUpdateVersionInfo>
				{
					new ServerUpdateVersionInfo { Version = "v1.2.3" },
					new ServerUpdateVersionInfo { Version = "v1.10.0" },
					new ServerUpdateVersionInfo { Version = "v1.9.0" }
				})
			};

			var versions = await feed.GetAvailableVersionsAsync(true);

			CollectionAssert.AreEqual(new[] { "v1.10.0", "v1.9.0", "v1.2.3" },
				new[] { versions[0].Version, versions[1].Version, versions[2].Version });
		}

		#endregion

		#region Resolution and comparison

		[TestMethod]
		public void ResolveArtifactMatchesWithAndWithoutVersionPrefix()
		{
			var feed = new TestFeed("https://github.test/repo", null)
			{
				GitHub = () => Task.FromResult(GitHubEntries("v1.2.3"))
			};

			Assert.AreEqual("v1.2.3", feed.ResolveArtifact("1.2.3").Version);
			Assert.AreEqual("v1.2.3", feed.ResolveArtifact("V1.2.3").Version);
			Assert.Throws<InvalidDataException>(() => feed.ResolveArtifact("v9.9.9"));
		}

		[TestMethod]
		public void VersionsMatchHandlesFileVersionsAndReleaseTags()
		{
			Assert.IsTrue(ServerUpdateFeed.VersionsMatch("2.0.0.0", "v2.0.0"));
			Assert.IsTrue(ServerUpdateFeed.VersionsMatch("2.0.0", "2.0.0.0"));
			Assert.IsFalse(ServerUpdateFeed.VersionsMatch("2.0.1.0", "v2.0.0"));
			Assert.IsFalse(ServerUpdateFeed.VersionsMatch("unknown", "v2.0.0"));
			Assert.IsFalse(ServerUpdateFeed.VersionsMatch(null, "v2.0.0"));
		}

		[TestMethod]
		public void ValidateDownloadUrlRequiresHttpsWithoutUserInfo()
		{
			ServerUpdateFeed.ValidateDownloadUrl("https://github.test/repo/releases/download/v1/file.zip");

			Assert.Throws<InvalidDataException>(() => ServerUpdateFeed.ValidateDownloadUrl("http://github.test/file.zip"));
			Assert.Throws<InvalidDataException>(() => ServerUpdateFeed.ValidateDownloadUrl("https://user:pass@github.test/file.zip"));
			Assert.Throws<InvalidDataException>(() => ServerUpdateFeed.ValidateDownloadUrl("file:///c:/x.zip"));
			Assert.Throws<InvalidDataException>(() => ServerUpdateFeed.ValidateDownloadUrl(""));
		}

		#endregion
	}
}