// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;
using FuseCP.EnterpriseServer.Data;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class EmbeddedPortalInstallationTests
{
	private sealed class TestInstaller : WindowsInstaller
	{
		public List<string> Steps { get; } = new();
		public bool ExistingScheduler { get; set; }
		public bool ExistingPortalIisResource { get; set; }
		public bool ConfigureRealSettings { get; set; }
		public override bool IsWindows => true;
		public override void CheckFreshSchedulerService()
		{
			Steps.Add("scheduler check");
			if (ExistingScheduler) throw new InvalidOperationException("Existing scheduler.");
		}
		public override void CheckFreshEmbeddedPortalIisResources()
		{
			Steps.Add("IIS check");
			if (ExistingPortalIisResource) throw new InvalidOperationException("Existing IIS resource.");
		}
		public override void CountInstallDatabaseStatements() => Steps.Add("count database");
		public override void InstallWebPortalPrerequisites() => Steps.Add("prerequisites");
		public override void CreateWebPortalUser() => Steps.Add("user");
		public override void InstallDatabase() => Steps.Add("database");
		public override void ConfigureEnterpriseServer()
		{
			Steps.Add("enterprise configuration");
			if (ConfigureRealSettings) base.ConfigureEnterpriseServer();
		}
		public override void ConfigureWebPortal()
		{
			Steps.Add("portal configuration");
			if (ConfigureRealSettings) base.ConfigureWebPortal();
		}
		public override void EnableFreshEmbeddedPortalScheduler()
		{
			Steps.Add("scheduler configuration");
			if (ConfigureRealSettings) base.EnableFreshEmbeddedPortalScheduler();
		}
		public override void SetEnterpriseServerFilePermissions() => Steps.Add("enterprise permissions");
		public override void SetEnterpriseServerFileOwner() => Steps.Add("enterprise owner");
		public override void SetWebPortalFilePermissions() => Steps.Add("portal permissions");
		public override void SetWebPortalFileOwner() => Steps.Add("portal owner");
		public override void InstallWebPortalWebsite() => Steps.Add("portal website");
	}

	private string root;
	private TestInstaller installer;
	private string package => Path.Combine(root, "Temp", "Component");
	private string portal => Path.Combine(root, "Portal");
	private string enterprise => Path.Combine(root, "Portal.Enterprise");

	[TestInitialize]
	public void Initialize()
	{
		root = Path.Combine(Path.GetTempPath(), $"fusecp-embedded-portal-{Guid.NewGuid():N}");
		installer = new TestInstaller();
		installer.Settings.Installer.TempPath = Path.Combine(root, "Temp");
		installer.Settings.Installer.Action = SetupActions.Install;
		installer.Settings.WebPortal.InstallPath = portal;
		installer.Settings.EnterpriseServer.DatabaseType = DbType.SqlServer;
		WriteHost(package, "WebPortal");
		WriteHost(Path.Combine(package, "EmbeddedEnterprise"), "EnterpriseServer");
		Directory.CreateDirectory(Path.Combine(package, "App_Data"));
		File.WriteAllText(Path.Combine(package, "App_Data", "SiteSettings.config"),
			"<SiteSettings><EnterpriseServer>old</EnterpriseServer></SiteSettings>");
	}

	[TestCleanup]
	public void Cleanup()
	{
		if (Directory.Exists(root)) Directory.Delete(root, true);
	}

	private static void WriteHost(string directory, string name)
	{
		var bin = Path.Combine(directory, "bin");
		Directory.CreateDirectory(bin);
		File.WriteAllText(Path.Combine(bin, $"FuseCP.{name}.dll"), "fixture");
		File.WriteAllText(Path.Combine(bin, $"FuseCP.{name}.runtimeconfig.json"), "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		File.WriteAllText(Path.Combine(directory, "Web.config"),
			$"<configuration><system.webServer><handlers><add modules=\"AspNetCoreModuleV2\" /></handlers><aspNetCore processPath=\"dotnet\" arguments=\".\\bin\\FuseCP.{name}.dll\" /></system.webServer></configuration>");
	}

	[TestMethod]
	public void FreshInstallPlacesSeparateFilesAndConfiguresOnlyThePortalSite()
	{
		installer.InstallFreshEmbeddedWebPortal();

		Assert.IsTrue(File.Exists(Path.Combine(portal, "bin", "FuseCP.WebPortal.dll")));
		Assert.IsTrue(File.Exists(Path.Combine(enterprise, "bin", "FuseCP.EnterpriseServer.dll")));
		Assert.IsFalse(Directory.Exists(Path.Combine(portal, "EmbeddedEnterprise")));
		Assert.AreEqual(enterprise, installer.Settings.EnterpriseServer.InstallPath);
		Assert.AreEqual(enterprise, Path.GetFullPath(installer.Settings.WebPortal.EnterpriseServerPath, portal));
		Assert.IsTrue(installer.Settings.WebPortal.EmbedEnterpriseServer);
		Assert.IsFalse(installer.Settings.WebPortal.ExposeEnterpriseServerWebServices);
		Assert.IsTrue(installer.Settings.WebPortal.RunOnNetCore);
		Assert.IsTrue(installer.Settings.EnterpriseServer.RunOnNetCore);
		CollectionAssert.AreEqual(new[] { "scheduler check", "IIS check", "count database", "prerequisites", "user", "database",
			"enterprise configuration", "portal configuration", "scheduler configuration", "enterprise permissions", "enterprise owner",
			"portal permissions", "portal owner", "IIS check", "portal website" }, installer.Steps);
	}

	[TestMethod]
	public void FreshInstallConfiguresPortalWithNewEnterpriseDatabaseSettings()
	{
		var enterprisePackage = Path.Combine(package, "EmbeddedEnterprise");
		File.WriteAllText(Path.Combine(enterprisePackage, "Web.config"), "<configuration />");
		File.WriteAllText(Path.Combine(enterprisePackage, "bin", "Web.config"),
			"<configuration><system.webServer><handlers><add modules=\"AspNetCoreModuleV2\" /></handlers><aspNetCore processPath=\"dotnet\" arguments=\".\\FuseCP.EnterpriseServer.dll\" /></system.webServer></configuration>");
		File.WriteAllText(Path.Combine(enterprisePackage, "bin", "appsettings.json"), "{}");
		installer.ConfigureRealSettings = true;
		installer.Settings.EnterpriseServer.DatabaseType = DbType.SqlServer;
		installer.Settings.EnterpriseServer.DatabaseServer = "invalid.example.test";
		installer.Settings.EnterpriseServer.DatabaseName = "disposable";
		installer.Settings.EnterpriseServer.DatabaseUser = "test-user";
		installer.Settings.EnterpriseServer.DatabasePassword = "test-password";
		installer.Settings.EnterpriseServer.CryptoKey = "test-crypto-key";

		installer.InstallFreshEmbeddedWebPortal();

		var portalSettings = JObject.Parse(File.ReadAllText(Path.Combine(portal, "appsettings.json")));
		var enterpriseSettings = JObject.Parse(File.ReadAllText(Path.Combine(enterprise, "bin", "appsettings.json")));
		Assert.AreEqual((string)enterpriseSettings["EnterpriseServer"]["ConnectionString"],
			(string)portalSettings["EnterpriseServer"]["ConnectionString"]);
		Assert.AreEqual("test-crypto-key", (string)portalSettings["EnterpriseServer"]["CryptoKey"]);
		Assert.AreEqual("false", (string)portalSettings["exposeWebServices"]);
		Assert.AreEqual(true, (bool)portalSettings["Scheduler"]["Enabled"]);
		Assert.AreEqual(true, (bool)enterpriseSettings["Scheduler"]["Enabled"]);
		Assert.AreEqual("assembly://FuseCP.EnterpriseServer",
			XElement.Load(Path.Combine(portal, "App_Data", "SiteSettings.config")).Element("EnterpriseServer").Value);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void ExistingDestinationIsNotChanged(bool existingEnterprise)
	{
		var existing = existingEnterprise ? enterprise : portal;
		Directory.CreateDirectory(existing);
		var sentinel = Path.Combine(existing, "keep.txt");
		File.WriteAllText(sentinel, "existing");

		Assert.ThrowsExactly<IOException>(() => installer.InstallFreshEmbeddedWebPortal());

		Assert.AreEqual("existing", File.ReadAllText(sentinel));
		Assert.AreEqual(0, installer.Steps.Count);
		Assert.IsTrue(Directory.Exists(package));
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void ExistingEmptyDestinationIsNotClaimed(bool existingEnterprise)
	{
		var existing = existingEnterprise ? enterprise : portal;
		Directory.CreateDirectory(existing);

		Assert.ThrowsExactly<IOException>(() => installer.InstallFreshEmbeddedWebPortal());

		Assert.IsTrue(Directory.Exists(existing));
		Assert.AreEqual(0, installer.Steps.Count);
	}

	[TestMethod]
	public void FreshInstallCreatesMissingParentWithoutPrecreatingDestination()
	{
		var target = Path.Combine(root, "NewParent", "Portal");
		installer.Settings.WebPortal.InstallPath = target;

		installer.InstallFreshEmbeddedWebPortal();

		Assert.IsTrue(File.Exists(Path.Combine(target, "bin", "FuseCP.WebPortal.dll")));
		Assert.IsTrue(File.Exists(Path.Combine(root, "NewParent", "Portal.Enterprise", "bin", "FuseCP.EnterpriseServer.dll")));
	}

	[TestMethod]
	public void ExistingSchedulerStopsBeforeFilesOrDatabaseAreChanged()
	{
		installer.ExistingScheduler = true;
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.InstallFreshEmbeddedWebPortal());
		Assert.IsFalse(Directory.Exists(portal));
		Assert.IsFalse(Directory.Exists(enterprise));
		Assert.IsTrue(Directory.Exists(package));
		CollectionAssert.AreEqual(new[] { "scheduler check" }, installer.Steps);
	}

	[TestMethod]
	public void ExistingPortalIisResourcesStopBeforeFilesOrDatabaseAreChanged()
	{
		installer.ExistingPortalIisResource = true;
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.InstallFreshEmbeddedWebPortal());
		Assert.IsFalse(Directory.Exists(portal));
		Assert.IsFalse(Directory.Exists(enterprise));
		Assert.IsTrue(Directory.Exists(package));
		CollectionAssert.AreEqual(new[] { "scheduler check", "IIS check" }, installer.Steps);
	}

	[TestMethod]
	public void UnsupportedDatabaseStopsBeforeFilesOrDatabaseAreChanged()
	{
		installer.Settings.EnterpriseServer.DatabaseType = DbType.Sqlite;
		Assert.ThrowsExactly<NotSupportedException>(() => installer.InstallFreshEmbeddedWebPortal());
		Assert.IsFalse(Directory.Exists(portal));
		Assert.IsTrue(Directory.Exists(package));
		Assert.AreEqual(0, installer.Steps.Count);
	}

	[TestMethod]
	public void MissingEnterprisePayloadStopsBeforeFilesOrDatabaseAreChanged()
	{
		File.Delete(Path.Combine(package, "EmbeddedEnterprise", "bin", "FuseCP.EnterpriseServer.runtimeconfig.json"));
		Assert.ThrowsExactly<InvalidDataException>(() => installer.InstallFreshEmbeddedWebPortal());
		Assert.IsFalse(Directory.Exists(portal));
		Assert.IsFalse(Directory.Exists(enterprise));
		Assert.AreEqual(0, installer.Steps.Count);
	}
}

[TestClass]
[DoNotParallelize]
public class LinuxEmbeddedPortalInstallationTests
{
	private sealed class TestInstaller : DebianInstaller
	{
		public List<string> Steps { get; } = new();
		public bool ConfigureRealSettings { get; set; }
		public bool SignerConflict { get; set; }
		public bool StopAtPrerequisites { get; set; }
		public override bool IsWindows => false;
		public override bool IsLinux => true;
		public override bool IsUnix => true;
		public override bool IsSystemd => true;
		protected override bool IsLinuxSystemd => true;
		protected override void EnsureFreshLinuxSignerRuntime() { }
		protected override void RunLinuxSignerRuntimeUpgrade(Action installer) => installer();
		protected override void ValidateLinuxSignerInstallation()
		{
			if (SignerConflict) throw new InvalidOperationException("Signer asset conflict.");
		}
		public override void CheckFreshEmbeddedPortalIisResources() => Steps.Add("systemd check");
		public override void CountInstallDatabaseStatements() => Steps.Add("count database");
		public override void InstallWebPortalPrerequisites()
		{
			Steps.Add("prerequisites");
			if (StopAtPrerequisites) throw new InvalidOperationException("Reached prerequisites.");
		}
		public override void CreateWebPortalUser()
		{
			Settings.WebPortal.Username = LinuxPortalSystemdService.NormalizePortalUser(Settings.WebPortal.Username);
			Steps.Add("portal account");
		}
		public override void InstallDatabase() => Steps.Add("database");
		public override void ConfigureEnterpriseServer() => Steps.Add("enterprise configuration");
		public override void ConfigureWebPortal()
		{
			Steps.Add("portal configuration");
			if (ConfigureRealSettings) base.ConfigureWebPortal();
		}
		public override void EnableFreshEmbeddedPortalScheduler() => Steps.Add("scheduler configuration");
		public override void SetEnterpriseServerFilePermissions() => Steps.Add("enterprise permissions");
		public override void SetEnterpriseServerFileOwner() => Steps.Add("enterprise owner");
		public override void SetWebPortalFilePermissions() => Steps.Add("portal permissions");
		public override void SetWebPortalFileOwner() => Steps.Add("portal owner");
		public override void InstallWebPortalWebsite() => Steps.Add("portal service");
	}

	private string root;
	private TestInstaller installer;
	private string package => Path.Combine(root, "Temp", "Component");
	private string portal => Path.Combine(root, "Portal");
	private string enterprise => Path.Combine(root, "Portal.Enterprise");

	[TestInitialize]
	public void Initialize()
	{
		root = Path.Combine(Path.GetTempPath(), $"fusecp-linux-embedded-portal-{Guid.NewGuid():N}");
		installer = new TestInstaller();
		installer.Settings.Installer.TempPath = Path.Combine(root, "Temp");
		installer.Settings.Installer.Action = SetupActions.Install;
		installer.Settings.WebPortal.InstallPath = portal;
		installer.Settings.WebPortal.Username = "root";
		installer.Settings.EnterpriseServer.DatabaseType = DbType.MariaDb;
		WriteHost(package, "FuseCP.WebPortal");
		WriteHost(Path.Combine(package, "EmbeddedEnterprise"), "FuseCP.EnterpriseServer");
		string portalContent = Path.Combine(package, "bin_dotnet");
		Directory.CreateDirectory(Path.Combine(portalContent, "App_Data"));
		File.WriteAllText(Path.Combine(portalContent, "App_Data", "SiteSettings.config"),
			"<SiteSettings><EnterpriseServer>old</EnterpriseServer></SiteSettings>");
		File.WriteAllText(Path.Combine(portalContent, "Default.aspx"), "fixture");
		foreach (string file in new[]
		{
			"FuseCP.Portal.Modules.dll", "Web.config",
			Path.Combine("DesktopModules", "FuseCP", "Login.ascx"),
			Path.Combine("DesktopModules", "FuseCP", "App_LocalResources", "Login.ascx.resx"),
			Path.Combine("DesktopModules", "FuseCP", "SkinControls", "ThemeScripts.ascx")
		})
		{
			string path = Path.Combine(portalContent, file);
			Directory.CreateDirectory(Path.GetDirectoryName(path));
			File.WriteAllText(path, "fixture");
		}
	}

	[TestCleanup]
	public void Cleanup()
	{
		if (Directory.Exists(root)) Directory.Delete(root, true);
	}

	private static void WriteHost(string directory, string assemblyName)
	{
		string binaryDirectory = Path.Combine(directory, "bin_dotnet");
		Directory.CreateDirectory(binaryDirectory);
		File.WriteAllText(Path.Combine(binaryDirectory, assemblyName + ".dll"), "fixture");
		File.WriteAllText(Path.Combine(binaryDirectory, assemblyName + ".runtimeconfig.json"),
			"{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
	}

	[TestMethod]
	public void FreshInstallCreatesOnePortalHostForEmbeddedEnterpriseAndKeepsPortalUnprivileged()
	{
		installer.InstallFreshEmbeddedWebPortal();

		Assert.IsTrue(File.Exists(Path.Combine(portal, "bin_dotnet", "FuseCP.WebPortal.dll")));
		Assert.IsTrue(File.Exists(Path.Combine(portal, "bin_dotnet", "App_Data", "SiteSettings.config")));
		Assert.IsTrue(File.Exists(Path.Combine(enterprise, "bin_dotnet", "FuseCP.EnterpriseServer.dll")));
		Assert.AreEqual("fusecp-portal", installer.Settings.WebPortal.Username);
		Assert.AreEqual(installer.Settings.WebPortal.Username, installer.Settings.EnterpriseServer.Username);
		Assert.AreEqual(enterprise, installer.Settings.EnterpriseServer.InstallPath);
		Assert.AreEqual(Path.Combine("..", "Portal.Enterprise"), installer.Settings.WebPortal.EnterpriseServerPath);
		Assert.IsTrue(installer.Settings.WebPortal.EmbedEnterpriseServer);
		Assert.IsFalse(installer.Settings.WebPortal.ExposeEnterpriseServerWebServices);
		Assert.IsTrue(installer.Settings.WebPortal.RunOnNetCore);
		Assert.IsTrue(installer.Settings.EnterpriseServer.RunOnNetCore);
		CollectionAssert.AreEqual(new[]
		{
			"systemd check", "count database", "prerequisites", "portal account", "database",
			"enterprise configuration", "portal configuration", "scheduler configuration",
			"enterprise permissions", "enterprise owner", "portal permissions", "portal owner",
			"systemd check", "portal service"
		}, installer.Steps);
	}

	[TestMethod]
	[DataRow("App_Data/SiteSettings.config")]
	[DataRow("FuseCP.Portal.Modules.dll")]
	[DataRow("Web.config")]
	[DataRow("DesktopModules/FuseCP/Login.ascx")]
	[DataRow("DesktopModules/FuseCP/App_LocalResources/Login.ascx.resx")]
	[DataRow("DesktopModules/FuseCP/SkinControls/ThemeScripts.ascx")]
	public void MissingPublishedPortalContentStopsBeforeDatabaseOrFilesAreChanged(string relativePath)
	{
		File.Delete(Path.Combine(package, "bin_dotnet", relativePath.Replace('/', Path.DirectorySeparatorChar)));

		Assert.ThrowsExactly<InvalidDataException>(() => installer.InstallFreshEmbeddedWebPortal());

		Assert.IsFalse(Directory.Exists(portal));
		Assert.IsFalse(Directory.Exists(enterprise));
		Assert.AreEqual(0, installer.Steps.Count);
	}

	[TestMethod]
	public void ConfigurePortalUsesLinuxPublishedContentRootWithoutLegacyWebConfig()
	{
		string portalBin = Path.Combine(portal, "bin_dotnet");
		Directory.CreateDirectory(Path.Combine(portalBin, "App_Data"));
		File.WriteAllText(Path.Combine(portalBin, "App_Data", "SiteSettings.config"),
			"<SiteSettings><EnterpriseServer>old</EnterpriseServer></SiteSettings>");
		File.WriteAllText(Path.Combine(portalBin, "appsettings.json"), "{}");
		string enterpriseBin = Path.Combine(enterprise, "bin_dotnet");
		Directory.CreateDirectory(enterpriseBin);
		File.WriteAllText(Path.Combine(enterpriseBin, "appsettings.json"),
			"{\"EnterpriseServer\":{\"ConnectionString\":\"DbType=MariaDb;Server=localhost;Database=fusecp;\"}}");
		installer.Settings.WebPortal.InstallPath = portal;
		installer.Settings.WebPortal.EmbedEnterpriseServer = true;
		installer.Settings.WebPortal.EnterpriseServerPath = Path.Combine("..", "Portal.Enterprise");
		installer.Settings.WebPortal.Urls = "http://127.0.0.1:19002";
		installer.ConfigureRealSettings = true;

		installer.ConfigureWebPortal();

		Assert.AreEqual("assembly://FuseCP.EnterpriseServer",
			XElement.Load(Path.Combine(portalBin, "App_Data", "SiteSettings.config"))
				.Element("EnterpriseServer").Value);
		Assert.AreEqual("http://127.0.0.1:19002",
			(string)JObject.Parse(File.ReadAllText(Path.Combine(portalBin, "appsettings.json")))["applicationUrls"]);
		Assert.IsFalse(File.Exists(Path.Combine(portal, "Web.config")));
	}

	[TestMethod]
	[DataRow(DbType.SqlServer)]
	[DataRow(DbType.MySql)]
	[DataRow(DbType.MariaDb)]
	[DataRow(DbType.PostgreSql)]
	[DataRow(DbType.Sqlite)]
	[DataRow(DbType.SqliteFX)]
	public void FreshInstallAcceptsSupportedEnterpriseDatabaseProviders(DbType databaseType)
	{
		installer.Settings.EnterpriseServer.DatabaseType = databaseType;

		installer.InstallFreshEmbeddedWebPortal();

		Assert.IsTrue(Directory.Exists(portal));
		Assert.IsTrue(Directory.Exists(enterprise));
	}

	[TestMethod]
	public void UnknownDatabaseStopsBeforeChangingInstallPaths()
	{
		installer.Settings.EnterpriseServer.DatabaseType = DbType.Unknown;

		Assert.ThrowsExactly<NotSupportedException>(() => installer.InstallFreshEmbeddedWebPortal());

		Assert.IsFalse(Directory.Exists(portal));
		Assert.IsFalse(Directory.Exists(enterprise));
		Assert.AreEqual(0, installer.Steps.Count);
	}

	[TestMethod]
	public void MissingLinuxRuntimePayloadStopsBeforeDatabaseOrFilesAreChanged()
	{
		File.Delete(Path.Combine(package, "EmbeddedEnterprise", "bin_dotnet", "FuseCP.EnterpriseServer.dll"));

		Assert.ThrowsExactly<InvalidDataException>(() => installer.InstallFreshEmbeddedWebPortal());

		Assert.IsFalse(Directory.Exists(portal));
		Assert.IsFalse(Directory.Exists(enterprise));
		Assert.AreEqual(0, installer.Steps.Count);
	}

	[TestMethod]
	public void SignerConflictStopsFreshPortalBeforeFilesOrDatabaseAreChanged()
	{
		installer.SignerConflict = true;

		Assert.ThrowsExactly<InvalidOperationException>(() => installer.InstallFreshEmbeddedWebPortal());

		Assert.IsFalse(Directory.Exists(portal));
		Assert.IsFalse(Directory.Exists(enterprise));
		Assert.IsTrue(Directory.Exists(package));
		Assert.AreEqual(0, installer.Steps.Count);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void SignerConflictStopsEnterpriseBeforeInstallOrUpdate(bool update)
	{
		installer.SignerConflict = true;

		Assert.ThrowsExactly<InvalidOperationException>(() =>
		{
			if (update) installer.UpdateEnterpriseServer();
			else installer.InstallEnterpriseServer();
		});

		Assert.IsTrue(Directory.Exists(package));
		Assert.AreEqual(0, installer.Steps.Count);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void SignerConflictStopsEmbeddedPortalBeforeInstallOrUpdate(bool update)
	{
		installer.Settings.WebPortal.EmbedEnterpriseServer = true;
		installer.SignerConflict = true;

		Assert.ThrowsExactly<InvalidOperationException>(() =>
		{
			if (update) installer.UpdateWebPortal();
			else installer.InstallWebPortal();
		});

		Assert.IsFalse(Directory.Exists(portal));
		Assert.IsTrue(Directory.Exists(package));
		Assert.AreEqual(0, installer.Steps.Count);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void PortalWithoutEmbeddedEnterpriseDoesNotPreflightSigner(bool update)
	{
		installer.Settings.WebPortal.EmbedEnterpriseServer = false;
		installer.SignerConflict = true;
		installer.StopAtPrerequisites = true;

		var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
		{
			if (update) installer.UpdateWebPortal();
			else installer.InstallWebPortal();
		});

		Assert.AreEqual("Reached prerequisites.", error.Message);
		CollectionAssert.AreEqual(new[] { "prerequisites" }, installer.Steps);
	}

	[TestMethod]
	public void SignerConflictStopsEnterpriseSetupBeforeMutation()
	{
		installer.SignerConflict = true;

		Assert.ThrowsExactly<InvalidOperationException>(() => installer.SetupEnterpriseServer());

		Assert.AreEqual(0, installer.Steps.Count);
	}

	[TestMethod]
	public void SignerConflictStopsEmbeddedPortalSetupBeforeMutation()
	{
		installer.Settings.WebPortal.EmbedEnterpriseServer = true;
		installer.SignerConflict = true;

		Assert.ThrowsExactly<InvalidOperationException>(() => installer.SetupWebPortal());

		Assert.AreEqual(0, installer.Steps.Count);
	}
}
