// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using FuseCP.Providers.Common;
using FuseCP.Agent.Code;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Agent.Tests;

[TestClass]
public class ServerInstallDescriptorTests
{
	private static PackageOwnershipInfo Owned(string owner, string manager) =>
		new PackageOwnershipInfo { Owner = owner, Manager = manager };

	[TestMethod]
	public void ResolvePackageTypeMapsDpkgOwnerToDeb()
	{
		Func<string, PackageOwnershipInfo?> probe = path =>
			path == "/opt/fusecp/FuseCP.Agent.dll" ? Owned("fusecp-agent", OsPackageProbe.DpkgManager) : null;

		var type = ServerInstallDescriptor.ResolvePackageType(probe, new[] { "/opt/fusecp/FuseCP.Agent.dll" });

		Assert.AreEqual(OsPackageProbe.DebPackageType, type);
	}

	[TestMethod]
	public void ResolvePackageTypeMapsRpmOwnerToRpm()
	{
		Func<string, PackageOwnershipInfo?> probe = path =>
			path == "/usr/lib/systemd/system/fusecp-agent.service" ? Owned("fusecp-agent", OsPackageProbe.RpmManager) : null;

		var type = ServerInstallDescriptor.ResolvePackageType(probe, new[]
		{
			"/opt/fusecp/FuseCP.Agent.dll",
			"/usr/lib/systemd/system/fusecp-agent.service"
		});

		Assert.AreEqual(OsPackageProbe.RpmPackageType, type);
	}

	[TestMethod]
	public void ResolvePackageTypeReturnsEmptyWhenNoCandidateIsOwned()
	{
		Func<string, PackageOwnershipInfo?> probe = _ => null;

		var type = ServerInstallDescriptor.ResolvePackageType(probe,
			new[] { "/opt/fusecp/FuseCP.Agent.dll", "/usr/bin/fusecp-agent-setup" });

		Assert.AreEqual(string.Empty, type);
	}

	[TestMethod]
	public void ResolvePackageTypeSkipsUnownedCandidatesAndProbeFailures()
	{
		Func<string, PackageOwnershipInfo?> probe = path =>
		{
			if (path == "/broken")
				throw new InvalidOperationException("probe failed");
			return path == "/usr/lib/systemd/system/fusecp-agent.service"
				? Owned("fusecp-agent", OsPackageProbe.RpmManager)
				: null;
		};

		var type = ServerInstallDescriptor.ResolvePackageType(probe, new[]
		{
			"/broken",
			"/opt/fusecp/FuseCP.Agent.dll",
			"/usr/lib/systemd/system/fusecp-agent.service"
		});

		Assert.AreEqual(OsPackageProbe.RpmPackageType, type);
	}

	[TestMethod]
	public void ResolvePackageTypeHandlesMissingProbeOrCandidates()
	{
		Func<string, PackageOwnershipInfo?> owned = _ => Owned("fusecp-agent", OsPackageProbe.DpkgManager);

		Assert.AreEqual(string.Empty, ServerInstallDescriptor.ResolvePackageType(null, new[] { "/x" }));
		Assert.AreEqual(string.Empty, ServerInstallDescriptor.ResolvePackageType(owned, null));
	}

	[TestMethod]
	public void CollectPassesThroughVersionAndResolvesPlatformToken()
	{
		Func<string, PackageOwnershipInfo?> probe = _ => null;

		var info = ServerInstallDescriptor.Collect("2.0.0.0", probe);

		Assert.AreEqual("2.0.0.0", info.Version);
		if (System.OperatingSystem.IsWindows())
			Assert.AreEqual("windows", info.OsPlatform);
		else if (System.OperatingSystem.IsLinux())
			Assert.AreEqual("linux", info.OsPlatform);
		Assert.IsNotNull(info.PackageType);
	}

	[TestMethod]
	public void ProbePathsCoverAgentArtifacts()
	{
		var paths = ServerInstallDescriptor.GetProbePaths().ToList();

		Assert.IsTrue(paths.Any(p => p.EndsWith("FuseCP.Agent.dll", StringComparison.Ordinal)));
		Assert.Contains("/usr/bin/fusecp-agent-setup", paths);
		Assert.Contains("/usr/lib/systemd/system/fusecp-agent.service", paths);
	}
}