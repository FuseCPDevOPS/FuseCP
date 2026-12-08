// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UnixFileMode = System.IO.UnixFileMode;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxEnterpriseCertificateSignerServiceTests
{
	[TestMethod]
	public void EnterpriseSystemdServiceUsesDedicatedNonRootIdentity()
	{
		string username = LinuxEnterpriseCertificateSignerService.NormalizeEnterpriseUser("root");
		var service = LinuxEnterpriseCertificateSignerService.CreateEnterpriseServiceDescription(
			"fusecp-enterpriseserver",
			Path.Combine(Path.GetTempPath(), "Enterprise Install", "FuseCP.EnterpriseServer.dll"),
			Path.Combine(Path.GetTempPath(), "dotnet"),
			username,
			"fusecp");

		Assert.AreEqual("fusecp-enterprise", service.User);
		Assert.AreNotEqual("root", service.User);
		Assert.AreEqual("fusecp", service.Group);
		Assert.AreEqual("on-failure", service.Restart);
		StringAssert.Contains(service.Executable, "FuseCP.EnterpriseServer.dll");
		Assert.IsFalse(service.Executable.Contains("--linux-certificate-signer-service", StringComparison.Ordinal));
	}

	[TestMethod]
	public void EnterpriseServiceUserRejectsShellMetacharacters()
	{
		Assert.Throws<InvalidOperationException>(() =>
			LinuxEnterpriseCertificateSignerService.NormalizeEnterpriseUser("fusecp;touch /tmp/unexpected"));
	}

	[TestMethod]
	public void InstallsEnterpriseOwnedSignerUnitAndSetupCommandWithoutProvisioningCa()
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required to validate systemd assets and Unix file modes.");
			return;
		}

		string root = Path.Combine(Path.GetTempPath(), $"fusecp-enterprise-signer-{Guid.NewGuid():N}");
		string unitDirectory = Path.Combine(root, "etc", "systemd", "system");
		string commandPath = Path.Combine(root, "usr", "local", "sbin", "fusecp-certificate-signer-setup");
		string assembly = Path.Combine(root, "Enterprise Install", "FuseCP.EnterpriseServer.dll");
		string dotnet = Path.Combine(root, "runtime", "dotnet");
		try
		{
			LinuxEnterpriseCertificateSignerService.Install(assembly, dotnet, unitDirectory, commandPath);
			string unitPath = LinuxEnterpriseCertificateSignerService.UnitPath(unitDirectory);
			string unit = File.ReadAllText(unitPath);
			string command = File.ReadAllText(commandPath);

			StringAssert.Contains(unit, "Description=FuseCP Enterprise certificate signer");
			StringAssert.Contains(unit, "User=fusecp-certificate-signer");
			StringAssert.Contains(unit, "Group=fusecp-certificate-enterprise");
			StringAssert.Contains(unit, "ProtectSystem=strict");
			StringAssert.Contains(unit, "RestrictAddressFamilies=AF_UNIX");
			StringAssert.Contains(unit, assembly);
			Assert.IsFalse(unit.Contains("User=root", StringComparison.Ordinal));
			StringAssert.Contains(command, "--linux-certificate-signer-setup");
			StringAssert.Contains(command, assembly);
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite |
				UnixFileMode.GroupRead | UnixFileMode.OtherRead, File.GetUnixFileMode(unitPath));
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
				UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
				UnixFileMode.OtherRead | UnixFileMode.OtherExecute, File.GetUnixFileMode(commandPath));
			Assert.IsFalse(Directory.Exists(Path.Combine(root, "etc", "fusecp")),
				"Installing unit assets must not create CA provisioning state.");

			string updatedAssembly = assembly + ".updated";
			LinuxEnterpriseCertificateSignerService.Install(updatedAssembly, dotnet, unitDirectory, commandPath);
			StringAssert.Contains(File.ReadAllText(unitPath), updatedAssembly);
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void RefusesToOverwriteUnmanagedSignerUnit()
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required to validate systemd asset installation.");
			return;
		}

		string root = Path.Combine(Path.GetTempPath(), $"fusecp-enterprise-signer-{Guid.NewGuid():N}");
		string unitDirectory = Path.Combine(root, "etc", "systemd", "system");
		string unitPath = LinuxEnterpriseCertificateSignerService.UnitPath(unitDirectory);
		string commandPath = Path.Combine(root, "usr", "local", "sbin", "fusecp-certificate-signer-setup");
		try
		{
			Directory.CreateDirectory(unitDirectory);
			File.WriteAllText(unitPath, "[Service]\nExecStart=/custom/signer\n");
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.Install(
					Path.Combine(root, "FuseCP.EnterpriseServer.dll"),
					"/usr/bin/dotnet", unitDirectory, commandPath));
			Assert.AreEqual("[Service]\nExecStart=/custom/signer\n", File.ReadAllText(unitPath));
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}
}
