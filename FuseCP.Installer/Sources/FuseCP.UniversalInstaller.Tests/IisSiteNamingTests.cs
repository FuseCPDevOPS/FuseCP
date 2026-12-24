// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using FuseCP.Providers.OS;
using FuseCP.UniversalInstaller.Web;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RuntimeWebUtils = FuseCP.UniversalInstaller.Runtime.WebUtils;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[SupportedOSPlatform("windows")]
public class IisSiteNamingTests
{
	private sealed class FakeWebUtils : RuntimeWebUtils
	{
		public FakeWebUtils() : base(true, () => throw new AssertFailedException("Live IIS must not be opened.")) { }
		public HashSet<string> Sites { get; } = new(StringComparer.OrdinalIgnoreCase);
		public List<string> DeletedSites { get; } = new();
		public List<string> CreatedSites { get; } = new();
		public List<string> Operations { get; } = new();
		public bool StopFails { get; set; }
		public int PoolChanges { get; private set; }
		public override bool SiteExists(string siteId) => Sites.Contains(siteId);
		public override string GetSiteIdByBinding(string ip, string port, string host) => null;
		public override string GetWebIdentity(CommonSettings settings) => settings.Username;
		public override bool ApplicationPoolExists(string name) => false;
		public override void CreateApplicationPool(string name, string username, string password, bool noManagedCode) => PoolChanges++;
		public override void DeleteApplicationPool(string name) => PoolChanges++;
		public override void StopApplicationPoolForRemoval(string name, string siteId)
		{
			Operations.Add("stop:" + name);
			if (StopFails) throw new InvalidOperationException("Pool shutdown failed.");
		}
		public override string CreateSite(WebSiteItem site)
		{
			CreatedSites.Add(site.Name);
			Sites.Add(site.Name);
			return site.Name;
		}
		public override void DeleteSite(string siteId)
		{
			Operations.Add("delete:" + siteId);
			DeletedSites.Add(siteId);
			Sites.Remove(siteId);
		}
	}

	private sealed class FakeServiceController : ServiceController
	{
		public override bool IsInstalled => true;
		public override IEnumerable<OSService> All() => Array.Empty<OSService>();
		public override OSService Info(string serviceId) => null;
		public override ServiceManager Install(ServiceDescription service) =>
			throw new AssertFailedException("No service must be installed.");
		public override void SystemReboot() =>
			throw new AssertFailedException("No reboot is permitted.");
		public override void ChangeStatus(string serviceId, OSServiceStatus status) =>
			throw new AssertFailedException("No service status must change.");
		public override void Remove(string serviceId) =>
			throw new AssertFailedException("No service must be removed.");
	}

	private sealed class TestInstaller : WindowsInstaller
	{
		private readonly WebUtils webUtils;
		private readonly FakeServiceController serviceController = new();
		public TestInstaller(WebUtils webUtils) => this.webUtils = webUtils;
		public override WebUtils WebUtils => webUtils;
		public override ServiceController ServiceController => serviceController;
		public int FirewallChanges { get; private set; }
		public override void RemoveFirewallRule(string urls) => FirewallChanges++;
	}

	private static (TestInstaller Installer, FakeWebUtils Web, CommonSettings Settings, string Legacy) Create(string component)
	{
		var web = new FakeWebUtils();
		var installer = new TestInstaller(web);
		(CommonSettings settings, string legacy) selected = component switch
		{
			"Server" => (installer.Settings.Server, installer.ServerSiteId),
			"EnterpriseServer" => (installer.Settings.EnterpriseServer, installer.EnterpriseServerSiteId),
			"Portal" => (installer.Settings.WebPortal, installer.WebPortalSiteId),
			"WebDavPortal" => (installer.Settings.WebDavPortal, installer.WebDavPortalSiteId),
			_ => throw new ArgumentOutOfRangeException(nameof(component))
		};
		selected.settings.InstallPath = Path.Combine(Path.GetTempPath(), "fusecp-site-naming-unused");
		selected.settings.Username = "test-user";
		selected.settings.WebSiteIp = "127.0.0.1";
		selected.settings.WebSiteDomain = "";
		return (installer, web, selected.settings, selected.legacy);
	}

	private static void Install(TestInstaller installer, string component)
	{
		switch (component)
		{
			case "Server": installer.InstallServerWebsite(); break;
			case "EnterpriseServer": installer.InstallEnterpriseServerWebsite(); break;
			case "Portal": installer.InstallWebPortalWebsite(); break;
			case "WebDavPortal": installer.InstallWebDavPortalWebsite(); break;
			default: throw new ArgumentOutOfRangeException(nameof(component));
		}
	}

	[TestInitialize]
	public void RequireWindows()
	{
		if (!OperatingSystem.IsWindows()) Assert.Inconclusive("The IIS installer is Windows-specific.");
	}

	[TestMethod]
	[DataRow("FuseCPWebDavPortal")]
	[DataRow("FuseCP-WebDavPortal")]
	public void StandaloneDetectionRecognizesExistingWebDavSite(string site)
	{
		var (installer, web, _, _) = Create("WebDavPortal");
		Assert.IsFalse(installer.StandaloneWebDavSiteExists());
		web.Sites.Add(site);
		Assert.IsTrue(installer.StandaloneWebDavSiteExists());
	}

	[TestMethod]
	public void StandaloneDetectionRejectsAmbiguousWebDavSites()
	{
		var (installer, web, _, _) = Create("WebDavPortal");
		web.Sites.Add("FuseCPWebDavPortal");
		web.Sites.Add("FuseCP-WebDavPortal");
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.StandaloneWebDavSiteExists());
	}

	[TestMethod]
	[DataRow("Server", "FuseCP-Agent")]
	[DataRow("EnterpriseServer", "FuseCP-Core")]
	[DataRow("Portal", "FuseCP-Portal")]
	[DataRow("WebDavPortal", "FuseCP-WebDavPortal")]
	public void FreshInstallationUsesModernSiteName(string component, string expected)
	{
		var (installer, web, _, _) = Create(component);
		installer.Settings.Installer.Action = SetupActions.Install;
		Install(installer, component);
		CollectionAssert.AreEqual(new[] { expected }, web.CreatedSites);
	}

	[TestMethod]
	[DataRow("Server", "FuseCPServer")]
	[DataRow("Server", "FuseCP-Server")]
	[DataRow("Server", "FuseCP-Agent")]
	[DataRow("EnterpriseServer", "FuseCPEnterpriseServer")]
	[DataRow("EnterpriseServer", "FuseCP-EnterpriseServer")]
	[DataRow("EnterpriseServer", "FuseCP-Core")]
	[DataRow("Portal", "FuseCPWebPortal")]
	[DataRow("Portal", "FuseCP-Portal")]
	[DataRow("WebDavPortal", "FuseCPWebDavPortal")]
	[DataRow("WebDavPortal", "FuseCP-WebDavPortal")]
	public void SetupRecreatesExistingSiteWithItsOriginalName(string component, string existing)
	{
		var (installer, web, settings, legacy) = Create(component);
		installer.Settings.Installer.Action = SetupActions.Setup;
		web.Sites.Add(existing);
		installer.RemoveWebsite(legacy, settings);
		Install(installer, component);
		CollectionAssert.AreEqual(new[] { existing }, web.DeletedSites);
		CollectionAssert.AreEqual(new[] { existing }, web.CreatedSites);
	}

	[TestMethod]
	[DataRow("FuseCPServer")]
	[DataRow("FuseCP-Server")]
	[DataRow("FuseCP-Agent")]
	public void RemovalFindsExistingSite(string existing)
	{
		var (installer, web, settings, legacy) = Create("Server");
		installer.Settings.Installer.Action = SetupActions.Uninstall;
		web.Sites.Add(existing);
		installer.RemoveWebsite(legacy, settings);
		CollectionAssert.AreEqual(new[] { existing }, web.DeletedSites);
		CollectionAssert.AreEqual(new[] { "stop:" + installer.AppPoolName(settings), "delete:" + existing }, web.Operations);
	}

	[TestMethod]
	public void FailedPoolShutdownDoesNotRemoveSiteOrFirewall()
	{
		var (installer, web, settings, legacy) = Create("Server");
		installer.Settings.Installer.Action = SetupActions.Uninstall;
		web.Sites.Add(legacy);
		web.StopFails = true;
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.RemoveWebsite(legacy, settings));
		Assert.AreEqual(0, web.DeletedSites.Count);
		Assert.AreEqual(0, web.PoolChanges);
		Assert.AreEqual(0, installer.FirewallChanges);
	}

	[TestMethod]
	public void AmbiguousExistingSitesFailBeforeRemoval()
	{
		var (installer, web, settings, legacy) = Create("Server");
		web.Sites.Add(legacy);
		web.Sites.Add("FuseCP-Server");
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.RemoveWebsite(legacy, settings));
		Assert.AreEqual(0, web.DeletedSites.Count);
		Assert.AreEqual(0, web.PoolChanges);
		Assert.AreEqual(0, installer.FirewallChanges);
	}

	[TestMethod]
	public void AmbiguousRenamedSitesFailBeforeRemoval()
	{
		var (installer, web, settings, legacy) = Create("Server");
		web.Sites.Add("FuseCP-Server");
		web.Sites.Add("FuseCP-Agent");
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.RemoveWebsite(legacy, settings));
		Assert.AreEqual(0, web.DeletedSites.Count);
		Assert.AreEqual(0, web.PoolChanges);
		Assert.AreEqual(0, installer.FirewallChanges);
	}

	[TestMethod]
	[DataRow("FuseCPServer")]
	[DataRow("FuseCP-Server")]
	[DataRow("FuseCP-Agent")]
	public void FreshInstallationDoesNotOverwriteExistingSite(string existing)
	{
		var (installer, web, _, _) = Create("Server");
		installer.Settings.Installer.Action = SetupActions.Install;
		web.Sites.Add(existing);
		Assert.ThrowsExactly<InvalidOperationException>(() => Install(installer, "Server"));
		Assert.AreEqual(0, web.CreatedSites.Count);
		Assert.AreEqual(0, web.PoolChanges);
	}

	[TestMethod]
	public void SetupDoesNotOverwriteSiteCreatedAfterRemoval()
	{
		var (installer, web, settings, legacy) = Create("Server");
		installer.Settings.Installer.Action = SetupActions.Setup;
		web.Sites.Add(legacy);
		installer.RemoveWebsite(legacy, settings);
		web.Sites.Add("FuseCP-Agent");
		Assert.ThrowsExactly<InvalidOperationException>(() => Install(installer, "Server"));
		Assert.AreEqual(0, web.CreatedSites.Count);
		Assert.AreEqual(0, web.PoolChanges);
	}

	[TestMethod]
	public void CustomSiteNameRemainsUnchanged()
	{
		var (installer, web, settings, _) = Create("Server");
		installer.Settings.Installer.Action = SetupActions.Install;
		installer.InstallWebsite("CustomSite", settings.InstallPath, settings, "", "", "", "");
		CollectionAssert.AreEqual(new[] { "CustomSite" }, web.CreatedSites);
	}
}
