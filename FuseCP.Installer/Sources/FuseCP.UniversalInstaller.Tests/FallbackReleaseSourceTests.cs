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
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class FallbackReleaseSourceTests
{
	private sealed class FakeSource : IReleaseSource
	{
		public List<ComponentInfo> Components = new List<ComponentInfo>();
		public ComponentUpdateInfo Info;
		public Exception Failure;
		public Exception DownloadFailure;
		public int Calls;
		public int Downloads;
		public void Dispose() { }
		public Task<List<ComponentInfo>> GetAvailableComponentsAsync()
		{
			Calls++;
			return Failure != null ? Task.FromException<List<ComponentInfo>>(Failure) : Task.FromResult(Components);
		}
		public Task<ComponentUpdateInfo> GetComponentUpdateAsync(string componentCode, string version)
		{
			Calls++;
			return Failure != null ? Task.FromException<ComponentUpdateInfo>(Failure) : Task.FromResult(Info);
		}
		public Task<ComponentUpdateInfo> GetLatestComponentUpdateAsync(string componentCode)
		{
			Calls++;
			return Failure != null ? Task.FromException<ComponentUpdateInfo>(Failure) : Task.FromResult(Info);
		}
		public Task<ComponentUpdateInfo> GetReleaseFileInfoAsync(string componentCode, string version)
		{
			Calls++;
			return Failure != null ? Task.FromException<ComponentUpdateInfo>(Failure) : Task.FromResult(Info);
		}
		public Task DownloadAsync(RemoteFile file, string destination, Action<long, long> progress, CancellationToken cancellationToken)
		{
			Downloads++;
			return DownloadFailure != null ? Task.FromException(DownloadFailure) : Task.CompletedTask;
		}
	}

	private static ComponentInfo Component(string code) => new ComponentInfo { ComponentCode = code };

	private static ComponentUpdateInfo MirrorInfo() => new ComponentUpdateInfo { Version = new Version(1, 0, 0), Mirror = true };

	[TestMethod]
	public async Task FallsBackToMirrorWhenGitHubListingFails()
	{
		var github = new FakeSource { Failure = new HttpRequestException("github unreachable") };
		var mirror = new FakeSource { Components = { Component("portal") } };
		int mirrorCreations = 0;
		var source = new GitHubThenMirrorReleases(github, () => { mirrorCreations++; return mirror; });
		var components = await source.GetAvailableComponentsAsync();
		Assert.AreEqual(1, components.Count);
		Assert.AreEqual("portal", components[0].ComponentCode);
		Assert.AreEqual(1, github.Calls);
		Assert.AreEqual(1, mirrorCreations);
		Assert.AreEqual(1, mirror.Calls);
	}

	[TestMethod]
	public async Task FallsBackToMirrorWhenGitHubYieldsNoComponents()
	{
		var github = new FakeSource();
		var mirror = new FakeSource { Components = { Component("agent") } };
		var source = new GitHubThenMirrorReleases(github, () => mirror);
		var components = await source.GetAvailableComponentsAsync();
		Assert.AreEqual("agent", components[0].ComponentCode);
		Assert.AreEqual(1, mirror.Calls);
	}

	[TestMethod]
	public async Task KeepsGitHubResultsWhenGitHubSucceeds()
	{
		var github = new FakeSource
		{
			Components = { Component("portal") },
			Info = new ComponentUpdateInfo { Version = new Version(2, 0, 0), GitHub = true }
		};
		int mirrorCreations = 0;
		var source = new GitHubThenMirrorReleases(github, () => { mirrorCreations++; return new FakeSource(); });
		var components = await source.GetAvailableComponentsAsync();
		var info = await source.GetLatestComponentUpdateAsync("portal");
		Assert.AreEqual(1, components.Count);
		Assert.IsNotNull(info);
		Assert.IsTrue(info.GitHub);
		Assert.AreEqual(0, mirrorCreations);
	}

	[TestMethod]
	public async Task FallsBackForMissingComponentUpdateInfo()
	{
		var github = new FakeSource();
		var mirror = new FakeSource { Info = MirrorInfo() };
		var source = new GitHubThenMirrorReleases(github, () => mirror);
		var info = await source.GetComponentUpdateAsync("core", "v1.0.0");
		Assert.IsNotNull(info);
		Assert.IsTrue(info.Mirror);
	}

	[TestMethod]
	public async Task DownloadFailuresNeverSwitchSource()
	{
		var github = new FakeSource { DownloadFailure = new HttpRequestException("download broken") };
		var mirror = new FakeSource();
		var source = new GitHubThenMirrorReleases(github, () => mirror);
		await Assert.ThrowsAsync<HttpRequestException>(() =>
			source.DownloadAsync(new RemoteFile(MirrorInfo(), true), "dest", null, CancellationToken.None));
		Assert.AreEqual(0, mirror.Downloads);
	}

	[TestMethod]
	public void OriginGuardsAcceptMirrorFallbackUnderGitHubAndStayStrictElsewhere()
	{
		var gitHubSelection = new Releases(new InstallerSpecificSettings { ReleaseSource = ReleaseSource.GitHub }, _ => new FakeSource());
		gitHubSelection.EnsureSelectedSource(new RemoteFile(MirrorInfo(), true));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			gitHubSelection.EnsureSelectedSource(new RemoteFile(new ComponentUpdateInfo { Version = new Version(1, 0, 0), Offline = true }, true)));

		var mirrorSelection = new Releases(new InstallerSpecificSettings { ReleaseSource = ReleaseSource.StableMirror }, _ => new FakeSource());
		mirrorSelection.EnsureSelectedSource(new RemoteFile(MirrorInfo(), true));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			mirrorSelection.EnsureSelectedSource(new RemoteFile(new ComponentUpdateInfo { Version = new Version(2, 0, 0), GitHub = true }, true)));
	}
}