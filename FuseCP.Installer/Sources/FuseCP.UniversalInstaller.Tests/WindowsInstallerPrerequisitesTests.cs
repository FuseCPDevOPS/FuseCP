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

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class WindowsInstallerPrerequisitesTests
{
	private sealed class TestInstaller : WindowsInstaller
	{
		public override bool IsWindows => true;
		public int CoreChecks { get; private set; }
		public int FrameworkInstalls { get; private set; }
		public int AspNetPermissionChanges { get; private set; }
		public int FeatureInstalls { get; private set; }
		public override void InstallNet10Runtime() => CoreChecks++;
		public override void InstallNet48() => FrameworkInstalls++;
		public override void ConfigureAspNetTempFolderPermissions() => AspNetPermissionChanges++;
		public override void InstallWindowsFeatures() => FeatureInstalls++;
	}

	private string root;
	private TestInstaller installer;

	[TestInitialize]
	public void Initialize()
	{
		root = Path.Combine(Path.GetTempPath(), $"fusecp-prerequisites-{Guid.NewGuid():N}");
		installer = new TestInstaller();
		installer.Settings.Installer.TempPath = root;
		Directory.CreateDirectory(installer.ComponentTempPath);
	}

	[TestCleanup]
	public void Cleanup()
	{
		if (Directory.Exists(root)) Directory.Delete(root, true);
	}

	private CommonSettings SettingsFor(string component) => component switch
	{
		"Server" => installer.Settings.Server,
		"EnterpriseServer" => installer.Settings.EnterpriseServer,
		"WebPortal" => installer.Settings.WebPortal,
		_ => throw new ArgumentOutOfRangeException(nameof(component))
	};

	private void InstallPrerequisites(string component)
	{
		switch (component)
		{
			case "Server": installer.InstallServerPrerequisites(); break;
			case "EnterpriseServer": installer.InstallEnterpriseServerPrerequisites(); break;
			case "WebPortal": installer.InstallWebPortalPrerequisites(); break;
			default: throw new ArgumentOutOfRangeException(nameof(component));
		}
	}

	[TestMethod]
	[DataRow("Server")]
	[DataRow("EnterpriseServer")]
	[DataRow("WebPortal")]
	public void Net10PackageRequiresHostingWithoutInstallingFrameworkFeatures(string component)
	{
		var settings = SettingsFor(component);
		settings.RunOnNetCore = false;
		// Fixture assemblies carry the post-rename identities (FuseCP.Agent / FuseCP.Core);
		// the DataRow labels keep the historical settings-class names.
		string hostAssembly = component switch
		{
			"Server" => "Agent",
			"EnterpriseServer" => "Core",
			_ => component
		};
		var bin = Path.Combine(installer.ComponentTempPath, "bin");
		Directory.CreateDirectory(bin);
		File.WriteAllText(Path.Combine(bin, $"FuseCP.{hostAssembly}.runtimeconfig.json"), "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		File.WriteAllText(Path.Combine(bin, $"FuseCP.{hostAssembly}.dll"), "fixture");
		File.WriteAllText(Path.Combine(installer.ComponentTempPath, "Web.config"),
			$"<configuration><system.webServer><handlers><add modules=\"AspNetCoreModuleV2\" /></handlers>" +
			$"<aspNetCore processPath=\"dotnet\" arguments=\".\\bin\\FuseCP.{hostAssembly}.dll\" /></system.webServer></configuration>");

		installer.SelectIisRuntimeForWizard(settings, SetupActions.Install);
		InstallPrerequisites(component);

		Assert.IsTrue(installer.VerifiedNet10IisHost);
		Assert.AreEqual(1, installer.CoreChecks);
		Assert.AreEqual(0, installer.FrameworkInstalls);
		Assert.AreEqual(0, installer.AspNetPermissionChanges);
		Assert.AreEqual(0, installer.FeatureInstalls);
	}

	[TestMethod]
	[DataRow("Server", 0)]
	[DataRow("EnterpriseServer", 1)]
	[DataRow("WebPortal", 1)]
	public void LegacyPackagesKeepExistingPrerequisitePath(string component, int coreChecks)
	{
		SettingsFor(component).RunOnNetCore = true;

		InstallPrerequisites(component);

		Assert.AreEqual(coreChecks, installer.CoreChecks);
		Assert.AreEqual(1, installer.FrameworkInstalls);
		Assert.AreEqual(1, installer.AspNetPermissionChanges);
		Assert.AreEqual(1, installer.FeatureInstalls);
	}

	[TestMethod]
	public void InvalidNet10HostFailsBeforeChangingPrerequisites()
	{
		installer.Settings.Server.RunOnNetCore = true;
		var bin = Path.Combine(installer.ComponentTempPath, "bin");
		Directory.CreateDirectory(bin);
		File.WriteAllText(Path.Combine(bin, "FuseCP.Agent.runtimeconfig.json"), "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		File.WriteAllText(Path.Combine(bin, "FuseCP.Agent.dll"), "fixture");

		Assert.ThrowsExactly<InvalidDataException>(() => installer.InstallServerPrerequisites());
		Assert.AreEqual(0, installer.CoreChecks);
		Assert.AreEqual(0, installer.FrameworkInstalls);
		Assert.AreEqual(0, installer.AspNetPermissionChanges);
		Assert.AreEqual(0, installer.FeatureInstalls);
	}
}
