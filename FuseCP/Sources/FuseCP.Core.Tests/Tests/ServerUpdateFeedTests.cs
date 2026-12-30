// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

		using System;
		using System.Collections.Generic;
		using System.IO;
		using System.Linq;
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

			public TestFeed(string gitHubUrl, string mirrorUrl, bool includePrereleases) : base(gitHubUrl, mirrorUrl, includePrereleases) { }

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
			string updateFile = null, string hash = Hash, string platforms = "windows,unix", string released = null) =>
			$@"{{""application"":""FuseCP"",""name"":""Agent"",""code"":""{code}"",""version"":""{version}"",""platforms"":""{platforms}"",""fullFile"":""{fullFile}"",""updateFile"":""{updateFile ?? string.Empty}"",""fullSha256"":""{hash}"",""updateSha256"":""{(string.IsNullOrEmpty(updateFile) ? string.Empty : hash)}""{(released == null ? string.Empty : $",\"released\":\"{released}\"")}}}";

		private static List<ServerUpdateVersionInfo> GitHubEntries(string version, string source = ServerUpdateFeed.GitHubSource) =>
			new List<ServerUpdateVersionInfo>
			{
				new ServerUpdateVersionInfo { Version = version, Source = source, FileName = "FuseCP-Agent.zip", DownloadUrl = "https://example.invalid/x.zip", Sha256 = Hash }
			};

		[TestInitialize]
		public void ClearCache()
		{
			ServerUpdateFeed.InvalidateCache();
			var cacheDirectory = Path.Combine(Path.GetTempPath(), "fusecp-server-update-feed-cache-tests");
			if (Directory.Exists(cacheDirectory))
				Directory.Delete(cacheDirectory, recursive: true);
			ServerUpdateFeed.FeedCacheDirectoryOverride = cacheDirectory;
		}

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
			// "standalone" is not an updatable server component; macos platforms are unsupported.
			var json = "[" + ElementJson(code: "standalone") + "," + ElementJson(platforms: "macos") + "]";
			var release = Manifest();

			Assert.IsEmpty(ServerUpdateFeed.ParseServerArtifacts(json, release));
		}

		[TestMethod]
		public void ParseRejectsLegacyServerComponentCode()
		{
			// Strict contract: the feed matches only the renamed "agent" code. Old
			// beta-era manifests carrying "server" are prereleases and are skipped
			// before code matching regardless.
			var json = "[{\"code\":\"server\",\"version\":\"v1.2.3\",\"platforms\":\"windows\",\"fullFile\":\"FuseCP-Agent.zip\",\"fullSha256\":\"" + Hash + "\"}]";
			var release = Manifest(assets: Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip"));

			Assert.IsEmpty(ServerUpdateFeed.ParseServerArtifacts(json, release));
		}

		[TestMethod]
		public void ParseRejectsMissingChecksum()
		{
			var json = "[{\"code\":\"agent\",\"version\":\"v1.2.3\",\"platforms\":\"windows\",\"fullFile\":\"FuseCP-Agent.zip\",\"fullSha256\":\"\"}]";
			var release = Manifest(assets: Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip"));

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

		[TestMethod]
		public void ParseIncludesPrereleasesWhenEnabled()
		{
			var json = "[" + ElementJson(version: "v2.0.0-beta.1") + "]";
			var release = Manifest(tagName: "v2.0.0-beta.1", prerelease: true,
				assets: new[] { Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip") });

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release, includePrereleases: true);

			Assert.HasCount(1, results);
			Assert.IsTrue(results[0].IsPreRelease);
			Assert.AreEqual("v2.0.0-beta.1", results[0].Version);

			// Drafts stay excluded even when prereleases are enabled.
			Assert.IsEmpty(ServerUpdateFeed.ParseServerArtifacts(json, Manifest(tagName: "v2.0.0-beta.1", prerelease: true, draft: true), true));
		}

		[TestMethod]
		public void ParseMarksStableReleasesAsNonPrerelease()
		{
			var json = "[" + ElementJson() + "]";
			var release = Manifest(assets: new[] { Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip") });

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release);

			Assert.IsFalse(results[0].IsPreRelease);
		}

		[TestMethod]
		public void ParseCarriesPublishedDateWhenProvided()
		{
			var json = "[" + ElementJson() + "]";
			var release = Manifest(assets: new[] { Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip") });
			release.PublishedUtc = new DateTime(2026, 12, 29, 10, 30, 0, DateTimeKind.Utc);

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release);

			Assert.HasCount(1, results);
			Assert.AreEqual(release.PublishedUtc, results[0].ReleasedUtc);

			// Sources without a publish date (e.g. the stable mirror) leave the field null.
			var undated = Manifest(assets: new[] { Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip") });
			Assert.IsNull(ServerUpdateFeed.ParseServerArtifacts(json, undated)[0].ReleasedUtc);
		}

		[TestMethod]
		public void ParseFallsBackToElementReleasedDateWhenGitHubDateAbsent()
		{
			var json = "[" + ElementJson(released: "2026-12-29T10:30:00Z") + "]";
			var release = Manifest(assets: new[] { Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip") });

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release);

			Assert.HasCount(1, results);
			Assert.AreEqual(new DateTime(2026, 12, 29, 10, 30, 0, DateTimeKind.Utc), results[0].ReleasedUtc);
		}

		[TestMethod]
		public void ParseConvertsOffsetElementReleasedDateToUtc()
		{
			var json = "[" + ElementJson(released: "2026-12-29T12:00:00+02:00") + "]";
			var release = Manifest(assets: new[] { Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip") });

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release);

			Assert.AreEqual(new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc), results[0].ReleasedUtc);
		}

		[TestMethod]
		public void ParsePrefersGitHubPublishedDateOverElementReleasedDate()
		{
			var json = "[" + ElementJson(released: "2020-01-01T00:00:00Z") + "]";
			var release = Manifest(assets: new[] { Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip") });
			release.PublishedUtc = new DateTime(2026, 12, 29, 10, 30, 0, DateTimeKind.Utc);

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release);

			Assert.AreEqual(release.PublishedUtc, results[0].ReleasedUtc);
		}

		[TestMethod]
		public void ParseIgnoresMalformedElementReleasedDate()
		{
			var json = "[" + ElementJson(released: "not-a-date") + "]";
			var release = Manifest(assets: new[] { Asset("FuseCP-Agent.zip", "https://example.invalid/full.zip") });

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release);

			Assert.HasCount(1, results);
			Assert.IsNull(results[0].ReleasedUtc);
		}

		[TestMethod]
		public void ParseTagsComponentsAndRejectsUnknownCodes()
		{
			var json = "[{\"application\":\"FuseCP\",\"code\":\"agent\",\"version\":\"v2.0.0\",\"platforms\":\"windows\",\"fullFile\":\"FuseCP-Agent-Windows-x64.7z\",\"fullSha256\":\"" + Hash + "\"}," +
				"{\"application\":\"FuseCP\",\"code\":\"core\",\"version\":\"v2.0.0\",\"platforms\":\"windows\",\"fullFile\":\"FuseCP-Core-Update.zip\",\"updateFile\":\"FuseCP-Core-Update.zip\",\"updateSha256\":\"" + Hash + "\",\"fullSha256\":\"" + Hash + "\"}," +
				"{\"application\":\"FuseCP\",\"code\":\"portal\",\"version\":\"v2.0.0\",\"platforms\":\"windows\",\"fullFile\":\"FuseCP-Portal-Windows-x64.7z\",\"fullSha256\":\"" + Hash + "\"}," +
				"{\"application\":\"FuseCP\",\"code\":\"standalone\",\"version\":\"v2.0.0\",\"platforms\":\"windows\",\"fullFile\":\"FuseCP-Standalone.7z\",\"fullSha256\":\"" + Hash + "\"}]";
			var release = Manifest(assets: new[] {
				Asset("FuseCP-Agent-Windows-x64.7z", "https://example.invalid/agent.7z"),
				Asset("FuseCP-Core-Update.zip", "https://example.invalid/core.zip"),
				Asset("FuseCP-Portal-Windows-x64.7z", "https://example.invalid/portal.7z"),
				Asset("FuseCP-Standalone.7z", "https://example.invalid/standalone.7z") });

			var results = ServerUpdateFeed.ParseServerArtifacts(json, release);

			Assert.HasCount(3, results);
			Assert.AreEqual("agent", results[0].Component);
			Assert.AreEqual("core", results[1].Component);
			Assert.IsTrue(results[1].IsUpdateArtifact);
			Assert.AreEqual("portal", results[2].Component);
		}

		[TestMethod]
		public async Task LegacyAgentListExcludesCoreAndPortalComponents()
		{
			var mixed = new List<ServerUpdateVersionInfo>
			{
				new ServerUpdateVersionInfo { Version = "v2.0.0", Component = "agent", FileName = "a.zip", DownloadUrl = "https://example.invalid/a.zip", Sha256 = Hash },
				new ServerUpdateVersionInfo { Version = "v2.0.0", Component = "core", FileName = "c.zip", DownloadUrl = "https://example.invalid/c.zip", Sha256 = Hash },
				new ServerUpdateVersionInfo { Version = "v2.0.0", Component = "portal", FileName = "p.zip", DownloadUrl = "https://example.invalid/p.zip", Sha256 = Hash }
			};
			var feed = new TestFeed("https://github.test/repo", null)
			{
				GitHub = () => Task.FromResult(mixed)
			};

			var agents = await feed.GetAvailableVersionsAsync(true);
			var all = await feed.GetAllComponentVersionsAsync(true);

			Assert.HasCount(1, agents);
			Assert.AreEqual("agent", agents[0].Component);
			Assert.HasCount(3, all);
		}

		#endregion

		#region Localhost artifact selection and guards

		[TestMethod]
		public void SelectArtifactPrefersZipUpdatePackagesOnWindows()
		{
			if (!OperatingSystem.IsWindows())
				return; // selection is platform-specific by design

			var spec = LocalhostUpdates.Components.First(c => c.Code == "core");
			var candidates = new List<ServerUpdateVersionInfo>
			{
				new ServerUpdateVersionInfo { Version = "v2.0.0-beta.21", Component = "core", FileName = "FuseCP-Core-Windows-x64.7z",
					DownloadUrl = "https://example.invalid/core.7z", Sha256 = Hash, IsUpdateArtifact = false },
				new ServerUpdateVersionInfo { Version = "v2.0.0-beta.20", Component = "core", FileName = "FuseCP-Core-Update.zip",
					DownloadUrl = "https://example.invalid/core-update.zip", Sha256 = Hash, IsUpdateArtifact = true },
				new ServerUpdateVersionInfo { Version = "v2.0.0-beta.19", Component = "core", FileName = "fusecp-core_2.0.0-beta.19_amd64.deb",
					DownloadUrl = "https://example.invalid/core.deb", Sha256 = Hash },
				new ServerUpdateVersionInfo { Version = "v9.9.9", Component = "portal", FileName = "FuseCP-Portal-Update.zip",
					DownloadUrl = "https://example.invalid/portal-update.zip", Sha256 = Hash, IsUpdateArtifact = true }
			};

			var selected = LocalhostUpdates.SelectArtifact(candidates, spec);

			Assert.IsNotNull(selected);
			Assert.AreEqual("FuseCP-Core-Update.zip", selected.FileName);
			Assert.IsNull(LocalhostUpdates.SelectArtifact(candidates.Where(c => !c.IsUpdateArtifact), spec));
		}

		[TestMethod]
		public void SourceTreeGuardRejectsCheckoutDirectories()
		{
			// The repository working directory must never be accepted as a packaged install tree.
			var repoRoot = FindRepositoryRoot();
			Assert.IsNotNull(repoRoot, "Could not locate the repository root for the guard test.");

			Assert.IsNotNull(LocalhostUpdates.GetSourceTreeViolation(repoRoot));
			Assert.IsNotNull(LocalhostUpdates.GetSourceTreeViolation(Path.Combine(repoRoot, "FuseCP", "Sources", "FuseCP.WebPortal")));
		}

		private static string FindRepositoryRoot()
		{
			var directory = new DirectoryInfo(AppContext.BaseDirectory);
			while (directory != null)
			{
				if (Directory.Exists(Path.Combine(directory.FullName, ".git")))
					return directory.FullName;
				directory = directory.Parent;
			}
			return null;
		}

		[TestMethod]
		public void ExcludedUpdatePathsProtectLocalConfiguration()
		{
			Assert.IsTrue(LocalhostUpdates.IsExcludedUpdatePath("Web.config"));
			Assert.IsTrue(LocalhostUpdates.IsExcludedUpdatePath("bin/appsettings.json"));
			Assert.IsTrue(LocalhostUpdates.IsExcludedUpdatePath("appsettings.hardened.json"));
			Assert.IsTrue(LocalhostUpdates.IsExcludedUpdatePath("cert/server.pfx"));
			Assert.IsTrue(LocalhostUpdates.IsExcludedUpdatePath(@"Setup\Setup2.dll"));
			Assert.IsTrue(LocalhostUpdates.IsExcludedUpdatePath(".fusecp-updates/pending.json"));
			Assert.IsFalse(LocalhostUpdates.IsExcludedUpdatePath("bin/FuseCP.Core.dll"));
			Assert.IsFalse(LocalhostUpdates.IsExcludedUpdatePath("Providers/FuseCP.Providers.Web.Iis100.dll"));
		}

		#endregion

		#region Prerelease opt-in

		[TestMethod]
		public async Task SharedSupersetCacheServesFilteredViewsPerFlag()
		{
			var mixedEntries = new List<ServerUpdateVersionInfo>(GitHubEntries("v1.0.0"))
			{
				new ServerUpdateVersionInfo { Version = "v2.0.0-beta.1", Source = ServerUpdateFeed.GitHubSource,
					FileName = "FuseCP-Agent.zip", DownloadUrl = "https://example.invalid/x.zip", Sha256 = Hash, IsPreRelease = true }
			};

			// One crawl populates the shared superset cache for these source URLs...
			var prereleaseFeed = new TestFeed("https://github.test/repo", null, includePrereleases: true)
			{
				GitHub = () => Task.FromResult(mixedEntries)
			};

			var prereleaseVersions = await prereleaseFeed.GetAvailableVersionsAsync(false);
			Assert.HasCount(2, prereleaseVersions);
			Assert.AreEqual("v2.0.0-beta.1", prereleaseVersions[0].Version);

			// ...and a stable-only instance on the same URLs serves the filtered subset from the
			// warm cache without triggering a second enumeration.
			var stableFeed = new TestFeed("https://github.test/repo", null)
			{
				GitHub = () => throw new InvalidOperationException("the shared superset cache must be reused")
			};

			var stableVersions = await stableFeed.GetAvailableVersionsAsync(false);
			Assert.HasCount(1, stableVersions);
			Assert.AreEqual("v1.0.0", stableVersions[0].Version);
			Assert.AreEqual(0, stableFeed.GitHubCalls);

			var cachedMixedAgain = await prereleaseFeed.GetAvailableVersionsAsync(false);
			Assert.HasCount(2, cachedMixedAgain);
			Assert.AreEqual(1, prereleaseFeed.GitHubCalls);
		}

		[TestMethod]
		public async Task PersistedSupersetSurvivesMemoryCacheLossWithoutRecrawl()
		{
			var seedFeed = new TestFeed("https://github.test/repo", null, includePrereleases: true)
			{
				GitHub = () => Task.FromResult(GitHubEntries("v1.0.0"))
			};
			await seedFeed.GetAvailableVersionsAsync(true);   // warm memory and disk

			ServerUpdateFeed.InvalidateCache();               // simulate a worker recycle

			var stableFeed = new TestFeed("https://github.test/repo", null)
			{
				GitHub = () => throw new InvalidOperationException("the persisted cache must be reused")
			};

			var versions = await stableFeed.GetAvailableVersionsAsync(false);

			Assert.HasCount(1, versions);
			Assert.AreEqual("v1.0.0", versions[0].Version);
			Assert.AreEqual(0, stableFeed.GitHubCalls);
		}

		[TestMethod]
		public async Task StalePersistedSupersetIsServedInstantlyInsteadOfBlockingOnACrawl()
		{
			var seedFeed = new TestFeed("https://github.test/repo", null, includePrereleases: true)
			{
				GitHub = () => Task.FromResult(GitHubEntries("v1.0.0"))
			};
			await seedFeed.GetAvailableVersionsAsync(true);

			// Simulate a worker recycle plus an aged persisted entry.
			ServerUpdateFeed.InvalidateCache();
			var path = ServerUpdateFeed.GetDiskCacheFilePath("https://github.test/repo|");
			var payload = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(path));
			payload["CachedUtc"] = DateTime.UtcNow.AddMinutes(-30).ToString("O");
			File.WriteAllText(path, payload.ToString());

			var servingFeed = new TestFeed("https://github.test/repo", null)
			{
				// The stale-while-revalidate background refresh may run against this failing
				// source; its failure is logged and must never surface to the caller or evict
				// the cached data.
				GitHub = () => throw new HttpRequestException("feed unreachable")
			};

			var versions = await servingFeed.GetAvailableVersionsAsync(false);

			Assert.HasCount(1, versions);
			Assert.AreEqual("v1.0.0", versions[0].Version);
		}

		[TestMethod]
		public async Task ForcedRefreshReplacesCachedSupersetAndPersistsIt()
		{
			var feed = new TestFeed("https://github.test/repo", null, includePrereleases: true)
			{
				GitHub = () => Task.FromResult(GitHubEntries("v1.0.0"))
			};
			await feed.GetAvailableVersionsAsync(false);

			feed.GitHub = () => Task.FromResult(GitHubEntries("v2.0.0"));
			var refreshed = await feed.GetAvailableVersionsAsync(true);

			Assert.HasCount(1, refreshed);
			Assert.AreEqual("v2.0.0", refreshed[0].Version);

			ServerUpdateFeed.InvalidateCache();
			var cachedReader = new TestFeed("https://github.test/repo", null, includePrereleases: true)
			{
				GitHub = () => throw new InvalidOperationException("the refreshed cache must be reused")
			};
			var fromCache = await cachedReader.GetAvailableVersionsAsync(false);

			Assert.HasCount(1, fromCache);
			Assert.AreEqual("v2.0.0", fromCache[0].Version);
			Assert.AreEqual(0, cachedReader.GitHubCalls);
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
		public void VersionsMatchRequiresExactIdentityForPrereleases()
		{
			Assert.IsTrue(ServerUpdateFeed.VersionsMatch("2.0.0-beta.21", "v2.0.0-beta.21"));
			Assert.IsTrue(ServerUpdateFeed.VersionsMatch("V2.0.0-BETA.21", "2.0.0-beta.21"));
			Assert.IsFalse(ServerUpdateFeed.VersionsMatch("2.0.0-beta.21", "v2.0.0-beta.22"));
			Assert.IsFalse(ServerUpdateFeed.VersionsMatch("2.0.0-beta.21", "v2.0.0"));
			Assert.IsFalse(ServerUpdateFeed.VersionsMatch("2.0.0.0", "v2.0.0-beta.21"));
			Assert.IsFalse(ServerUpdateFeed.VersionsMatch("2.0.0", "v2.0.1-beta.3"));
		}

		[TestMethod]
		public void GetPreReleaseChannelIdentifiesBetaAndRcChannels()
		{
			Assert.AreEqual("beta", ServerVersionCompare.GetPreReleaseChannel("v2.0.0-beta.21"));
			Assert.AreEqual("rc", ServerVersionCompare.GetPreReleaseChannel("2.0.0-rc.1"));
			Assert.AreEqual("rc", ServerVersionCompare.GetPreReleaseChannel("V2.0.0-RC2"));
			Assert.AreEqual("preview", ServerVersionCompare.GetPreReleaseChannel("2.0.0-Preview.2"));
			Assert.IsNull(ServerVersionCompare.GetPreReleaseChannel("2.0.0"));
			Assert.IsNull(ServerVersionCompare.GetPreReleaseChannel("v2.0.0"));
			Assert.IsNull(ServerVersionCompare.GetPreReleaseChannel(null));
			Assert.IsNull(ServerVersionCompare.GetPreReleaseChannel("2.0.0-"));
		}

		[TestMethod]
		public void SelectArtifactForPlatformMatchesProbedTargetOSAndPackageManager()
		{
			var artifacts = new[] {
				new ServerUpdateVersionInfo { Version = "v2.0.0", FileName = "FuseCP-Agent-win-x64-2.0.0-Update.zip", IsUpdateArtifact = true, Source = ServerUpdateFeed.GitHubSource },
				new ServerUpdateVersionInfo { Version = "v2.0.0", FileName = "FuseCP-Agent-win-x64-2.0.0.zip", Source = ServerUpdateFeed.GitHubSource },
				new ServerUpdateVersionInfo { Version = "v2.0.0", FileName = "fusecp-agent_2.0.0_amd64.deb", Source = ServerUpdateFeed.GitHubSource },
				new ServerUpdateVersionInfo { Version = "v2.0.0", FileName = "fusecp-agent-2.0.0.x86_64.rpm", Source = ServerUpdateFeed.GitHubSource } };

			Assert.AreEqual("FuseCP-Agent-win-x64-2.0.0-Update.zip",
				ServerUpdateFeed.SelectArtifactForPlatform(artifacts, "windows", null).FileName);
			Assert.AreEqual("fusecp-agent_2.0.0_amd64.deb",
				ServerUpdateFeed.SelectArtifactForPlatform(artifacts, "linux", "deb").FileName);
			Assert.AreEqual("fusecp-agent-2.0.0.x86_64.rpm",
				ServerUpdateFeed.SelectArtifactForPlatform(artifacts, "linux", "rpm").FileName);
			Assert.AreEqual("fusecp-agent_2.0.0_amd64.deb",
				ServerUpdateFeed.SelectArtifactForPlatform(artifacts, "linux", null).FileName,
				"Deb is preferred when the package manager is unknown.");

			var linuxOnly = artifacts.Where(a => a.FileName.EndsWith(".deb") || a.FileName.EndsWith(".rpm")).ToArray();
			Assert.IsNull(ServerUpdateFeed.SelectArtifactForPlatform(linuxOnly, "windows", null),
				"A Windows host must never receive Linux packages.");

			var windowsOnly = artifacts.Where(a => !a.FileName.EndsWith(".deb") && !a.FileName.EndsWith(".rpm")).ToArray();
			Assert.IsNull(ServerUpdateFeed.SelectArtifactForPlatform(windowsOnly, "linux", "deb"),
				"A deb-managed Linux host must never receive Windows packages.");

			Assert.IsNull(ServerUpdateFeed.SelectArtifactForPlatform(artifacts, "mac", null));
			Assert.IsNull(ServerUpdateFeed.SelectArtifactForPlatform(artifacts, null, null));
			Assert.IsNull(ServerUpdateFeed.SelectArtifactForPlatform(new ServerUpdateVersionInfo[0], "linux", "deb"));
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