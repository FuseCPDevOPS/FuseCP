// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Linq;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Octokit;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class GitHubReleaseSelectionTests
{
	private static Release Release(string tag, bool prerelease = false, bool draft = false, params ReleaseAsset[] assets) =>
		new Release(null, null, null, null, 0, null, tag, null, null, null,
			draft, prerelease, DateTimeOffset.UtcNow, null, null, null, null,
			assets);

	[TestMethod]
	public void StableSelectionExcludesDraftsAndPrereleases()
	{
		var stable = Release("v1.9.0");
		var releases = new[]
		{
			Release("v2.0.0-beta.1", prerelease: true),
			Release("v3.0.0-rc.1"),
			Release("v4.0.0", prerelease: true),
			Release("v5.0.0", draft: true),
			Release("not-a-version"),
			stable
		};

		Assert.AreSame(stable, GitHubReleases.SelectLatest(releases, false));
	}

	[TestMethod]
	public void PrereleaseSelectionUsesSemanticOrdering()
	{
		var beta10 = Release("v2.0.0-beta.10", prerelease: true);
		var releases = new[] { Release("v2.0.0-beta.2", true), beta10, Release("v1.9.9") };
		Assert.AreSame(beta10, GitHubReleases.SelectLatest(releases, true));

		var stable = Release("v2.0.0");
		Assert.AreSame(stable, GitHubReleases.SelectLatest(new[] { beta10, stable }, true));
	}

	[TestMethod]
	public void FindsExactPrereleaseRatherThanItsStableVersion()
	{
		var stable = Release("v2.0.0");
		var beta1 = Release("v2.0.0-beta.1", prerelease: true);
		var beta2 = Release("v2.0.0-beta.2", prerelease: true);

		Assert.AreSame(beta2, GitHubReleases.FindRelease(new[] { stable, beta1, beta2 }, "2.0.0-beta.2"));
		Assert.AreSame(stable, GitHubReleases.FindRelease(new[] { beta1, stable }, "v2.0.0"));
		Assert.IsNull(GitHubReleases.FindRelease(new[] { stable }, "v2.0.0-beta.1"));
	}

	[TestMethod]
	public void FindsUpdatesWithoutTreatingStableAsOlderThanBeta()
	{
		Assert.IsTrue(GitHubReleases.IsUpdateAvailable("v2.0.0-beta.2", "v2.0.0-beta.10"));
		Assert.IsTrue(GitHubReleases.IsUpdateAvailable("v2.0.0-beta.10", "v2.0.0"));
		Assert.IsFalse(GitHubReleases.IsUpdateAvailable("v2.0.0", "v2.0.0-beta.10"));
		Assert.IsFalse(GitHubReleases.IsUpdateAvailable("v2.0.0", "v2.0.0"));
		Assert.IsTrue(GitHubReleases.IsUpdateAvailable("FuseCP 1.5.1", "v2.0.0"));
	}

	[TestMethod]
	public void HidesSetupAssetAndDoesNotOfferMissingUpdate()
	{
		var release = Release("v2.0.0");
		var components = new[]
		{
			new GitHubReleases.ComponentWithRelease(new ComponentInfo { ComponentCode = "setup2" }, release),
			new GitHubReleases.ComponentWithRelease(new ComponentInfo { ComponentCode = "portal" }, release)
		};

		CollectionAssert.AreEqual(new[] { "portal" },
			GitHubReleases.SelectAvailableComponents(components).Select(component => component.ComponentCode).ToArray());
		Assert.IsNull(GitHubReleases.SelectComponentUpdate(components, "portal"));

		components[1].Component.UpgradeFilePath = "portal-update.7z";
		Assert.IsNotNull(GitHubReleases.SelectComponentUpdate(components, "portal"));
	}

	[TestMethod]
	public void SelectsPlatformVariantAndHidesAssetOnlyEntries()
	{
		var release = Release("v2.0.0-beta.1", prerelease: true);
		var components = new[]
		{
			new GitHubReleases.ComponentWithRelease(new ComponentInfo
			{
				ComponentCode = "portal-embedded",
				Platforms = Platforms.Windows,
				FullFilePath = "portal-windows.7z"
			}, release),
			new GitHubReleases.ComponentWithRelease(new ComponentInfo
			{
				ComponentCode = "portal-embedded",
				Platforms = Platforms.Unix,
				FullFilePath = "portal-linux.zip"
			}, release),
			new GitHubReleases.ComponentWithRelease(new ComponentInfo
			{
				ComponentCode = "server-deb",
				Platforms = Platforms.Unix,
				FullFilePath = "server.deb",
				AssetOnly = true
			}, release)
		};

		Assert.AreEqual("portal-windows.7z",
			GitHubReleases.SelectComponentByPlatform(components, "portal-embedded", Platforms.Windows).FullFilePath);
		Assert.AreEqual("portal-linux.zip",
			GitHubReleases.SelectComponentByPlatform(components, "portal-embedded", Platforms.Unix).FullFilePath);
		Assert.AreEqual("server.deb",
			GitHubReleases.SelectComponentByPlatform(components, "server-deb", Platforms.Unix).FullFilePath);
		Assert.AreEqual(0, GitHubReleases.SelectAvailableComponents(components, Platforms.Windows)
			.Count(component => component.AssetOnly));
		Assert.AreEqual(0, GitHubReleases.SelectAvailableComponents(components, Platforms.Unix)
			.Count(component => component.AssetOnly));
		Assert.AreEqual("portal-linux.zip",
			GitHubReleases.SelectAvailableComponents(components, Platforms.Unix).Single().FullFilePath);
	}

	[TestMethod]
	public void FindsExactAssetAndUsesItsDownloadUrl()
	{
		var asset = new ReleaseAsset("https://api.example/asset", 1, null, "portal.7z", null,
			null, null, 0, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
			"https://downloads.example/portal.7z", null);
		var release = Release("v2.0.0", assets: new[] { asset });

		Assert.AreEqual("https://downloads.example/portal.7z",
			GitHubReleases.GetAssetDownloadUrl(release, @"packages\portal.7z"));
		Assert.Throws<InvalidDataException>(() => GitHubReleases.GetAssetDownloadUrl(release, "other-portal.7z"));
	}
}
