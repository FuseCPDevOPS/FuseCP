// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class StandaloneWebDavTests
{
	private sealed class TestInstaller : WindowsInstaller
	{
		public List<string> Steps { get; } = new();
		public bool SiteExists { get; set; }
		public bool WebDavCopied { get; private set; }
		public override bool StandaloneWebDavSiteExists() => SiteExists;
		public override void ResetEstimatedOutputLines(Func<int> calculateEstimatedOutputLines = null) { }
		public override void CountInstallDatabaseStatements() { }
		public override void InstallStandaloneServerPrerequisites() { }
		public override void CopyStandaloneServer(bool clearDestination = false, Func<string, string> filter = null)
		{
			Directory.CreateDirectory(Settings.Standalone.InstallPath);
			WebDavCopied = filter("WebDavPortal/bin/test.dll") != null;
		}
		public override void CreateServerUser() { }
		public override void CreateWebPortalUser() { }
		public override void CreateWebDavPortalUser() => Steps.Add("webdav user");
		public override void InstallDatabase() { }
		public override void RemoveSchedulerService() { }
		public override void ConfigureServer(bool standalone = false) { }
		public override void ConfigureEnterpriseServer() { }
		public override void ConfigureWebPortal() { }
		public override void ConfigureWebDavPortal() => Steps.Add("webdav configuration");
		public override void SetEnterpriseServerFilePermissions() { }
		public override void SetServerFilePermissions() { }
		public override void SetWebPortalFilePermissions() { }
		public override void SetWebDavPortalFilePermissions() => Steps.Add("webdav permissions");
		public override void SetEnterpriseServerFileOwner() { }
		public override void SetServerFileOwner() { }
		public override void SetWebPortalFileOwner() { }
		public override void SetWebDavPortalFileOwner() => Steps.Add("webdav owner");
		public override void InstallServerWebsite() => Steps.Add("server site");
		public override void InstallWebPortalWebsite() => Steps.Add("portal site");
		public override void InstallWebDavPortalWebsite() { Steps.Add("webdav site"); SiteExists = true; }
		public override void RemoveServerWebsite() { }
		public override void RemoveWebPortalWebsite() { }
		public override void RemoveWebDavPortalWebsite() => Steps.Add("remove webdav site");
	}

	private string root;
	private TestInstaller installer;

	[TestInitialize]
	public void Initialize()
	{
		if (!OperatingSystem.IsWindows()) Assert.Inconclusive("Standalone IIS setup requires Windows.");
		root = Path.Combine(Path.GetTempPath(), $"fusecp-standalone-webdav-{Guid.NewGuid():N}");
		installer = new TestInstaller();
		installer.Settings.Standalone.InstallPath = root;
		installer.Settings.WebDavPortal.InstallPath = Path.Combine(root, "WebDavPortal");
		installer.Settings.Installer.TempPath = Path.Combine(root, "Package");
		string webDavPackage = Path.Combine(installer.ComponentTempPath, "WebDavPortal");
		Directory.CreateDirectory(Path.Combine(webDavPackage, "bin"));
		File.WriteAllText(Path.Combine(webDavPackage, "Web.config"), "fixture");
		File.WriteAllText(Path.Combine(webDavPackage, "bin", "FuseCP.WebDavPortal.dll"), "fixture");
	}

	[TestCleanup]
	public void Cleanup()
	{
		if (root != null && Directory.Exists(root)) Directory.Delete(root, true);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void FreshStandaloneInstallIncludesOnlySelectedWebDav(bool includeWebDav)
	{
		installer.Settings.Standalone.IncludeWebDavPortal = includeWebDav;
		installer.InstallStandaloneServer();

		Assert.IsTrue(installer.Settings.WebPortal.EmbedEnterpriseServer);
		Assert.Contains("server site", installer.Steps);
		Assert.Contains("portal site", installer.Steps);
		Assert.AreEqual(includeWebDav, installer.WebDavCopied);
		Assert.AreEqual(includeWebDav, installer.Steps.Contains("webdav site"));
		Assert.AreEqual(includeWebDav, installer.Steps.Contains("webdav user"));
		Assert.AreEqual(includeWebDav ? "enabled" : "disabled", File.ReadAllText(Path.Combine(root, ".fusecp-standalone-webdav")));
	}

	[TestMethod]
	public void DisabledSelectionDoesNotAdoptAnExistingWebDavSiteDuringSetup()
	{
		installer.InstallStandaloneServer();
		installer.SiteExists = true;
		installer.Steps.Clear();
		installer.SetupStandaloneServer();
		Assert.DoesNotContain("remove webdav site", installer.Steps);
		Assert.DoesNotContain("webdav site", installer.Steps);
	}

	[TestMethod]
	public void LegacySelectionUsesExistingSiteAndInvalidMarkerFailsClosed()
	{
		Directory.CreateDirectory(root);
		installer.SiteExists = true;
		installer.ReadStandaloneWebDavSelection();
		Assert.IsTrue(installer.Settings.Standalone.IncludeWebDavPortal);
		File.WriteAllText(Path.Combine(root, ".fusecp-standalone-webdav"), "invalid");
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.ReadStandaloneWebDavSelection());
	}

	[TestMethod]
	public void LegacySetupRetainsItsWebDavSite()
	{
		installer.SiteExists = true;
		installer.SetupStandaloneServer();
		Assert.Contains("remove webdav site", installer.Steps);
		Assert.Contains("webdav site", installer.Steps);
	}

	[TestMethod]
	public void DisabledUpdateRefusesToAlterAnUnexpectedWebDavDirectory()
	{
		installer.InstallStandaloneServer();
		Directory.CreateDirectory(installer.Settings.WebDavPortal.InstallPath);
		Assert.ThrowsExactly<IOException>(() => installer.PrepareStandaloneWebDavUpdate());
		Assert.IsTrue(Directory.Exists(installer.Settings.WebDavPortal.InstallPath));
	}

	[TestMethod]
	public void EnabledSelectionRequiresItsSiteToStillExist()
	{
		installer.Settings.Standalone.IncludeWebDavPortal = true;
		installer.InstallStandaloneServer();
		installer.SiteExists = false;
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.ReadStandaloneWebDavSelection());
	}

	[TestMethod]
	public void SelectedWebDavRequiresACompletePackageBeforeInstallation()
	{
		installer.Settings.Standalone.IncludeWebDavPortal = true;
		File.Delete(Path.Combine(installer.ComponentTempPath, "WebDavPortal", "bin", "FuseCP.WebDavPortal.dll"));
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.InstallStandaloneServer());
		Assert.AreEqual(0, installer.Steps.Count);
	}

	[TestMethod]
	public void WizardSkipsWebDavOnlyForStandaloneWhenUnselected()
	{
		installer.Settings.Standalone.WebDavWizardActive = true;
		Assert.IsTrue(installer.SkipStandaloneWebDavPage(installer.Settings.WebDavPortal));
		Assert.IsFalse(installer.SkipStandaloneWebDavPage(installer.Settings.Server));
		installer.Settings.Standalone.IncludeWebDavPortal = true;
		Assert.IsFalse(installer.SkipStandaloneWebDavPage(installer.Settings.WebDavPortal));
		installer.Settings.Standalone.WebDavWizardActive = false;
		installer.Settings.Standalone.IncludeWebDavPortal = false;
		Assert.IsFalse(installer.SkipStandaloneWebDavPage(installer.Settings.WebDavPortal));
	}
}
