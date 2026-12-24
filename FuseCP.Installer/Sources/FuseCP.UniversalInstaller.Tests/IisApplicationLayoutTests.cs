// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Data.Common;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using FuseCP.Core.Data;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class IisApplicationLayoutTests
{
	private sealed class TestInstaller : WindowsInstaller
	{
		public override bool IsWindows => true;
		public override bool IsUnix => false;
	}

	private sealed class LegacyConfigurationInstaller : WindowsInstaller
	{
		public override bool IsWindows => true;
		public override bool IsUnix => false;
		public bool ServerFrameworkConfigured { get; private set; }
		public bool ServerCoreConfigured { get; private set; }
		public bool EnterpriseFrameworkConfigured { get; private set; }
		public bool EnterpriseCoreConfigured { get; private set; }
		public override void ConfigureServerNetFX() => ServerFrameworkConfigured = true;
		public override void ConfigureServerNetCore() => ServerCoreConfigured = true;
		public override void ConfigureEnterpriseServerNetFX(bool webPortalEmbedded = false) => EnterpriseFrameworkConfigured = true;
		public override void ConfigureEnterpriseServerNetCore() => EnterpriseCoreConfigured = true;
	}

	private sealed class FailingSetupInstaller : WindowsInstaller
	{
		public override bool IsWindows => true;
		public bool RemovedWebsite { get; private set; }
		public override void InstallNet10Runtime() => throw new InvalidOperationException("Hosting Bundle missing.");
		public override void RemoveServerWebsite() => RemovedWebsite = true;
		public override void RemoveEnterpriseServerWebsite() => RemovedWebsite = true;
		public override void RemoveWebPortalWebsite() => RemovedWebsite = true;
	}

	private string root;

	[TestInitialize]
	public void Initialize()
	{
		root = Path.Combine(Path.GetTempPath(), $"fusecp-iis-layout-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
	}

	[TestCleanup]
	public void Cleanup()
	{
		if (Directory.Exists(root)) Directory.Delete(root, true);
	}

	private void WriteFile(string relativePath, string content)
	{
		var path = Path.Combine(root, relativePath.Replace('\\', Path.DirectorySeparatorChar));
		Directory.CreateDirectory(Path.GetDirectoryName(path));
		File.WriteAllText(path, content);
	}

	private static string HostConfig(string assemblyPath) =>
		$"<configuration><location path=\".\"><system.webServer><handlers>" +
		"<add name=\"aspNetCore\" modules=\"AspNetCoreModuleV2\" />" +
		$"</handlers><aspNetCore processPath=\"dotnet\" arguments=\"{assemblyPath}\" />" +
		"</system.webServer></location></configuration>";

	[TestMethod]
	[DataRow("Server")]
	[DataRow("EnterpriseServer")]
	[DataRow("WebPortal")]
	public void FreshInstallSelectsVerifiedNet10Package(string component)
	{
		// Fixture assemblies carry the post-rename identities (FuseCP.Agent / FuseCP.Core);
		// the DataRow labels keep the historical settings-class names.
		string assemblyName = component switch
		{
			"Server" => "Agent",
			"EnterpriseServer" => "Core",
			_ => component
		};
		WriteFile($@"Tmp\Component\bin\FuseCP.{assemblyName}.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile($@"Tmp\Component\bin\FuseCP.{assemblyName}.dll", "fixture");
		WriteFile(@"Tmp\Component\Web.config", HostConfig($@".\bin\FuseCP.{assemblyName}.dll"));
		var installer = new TestInstaller();
		installer.Settings.Installer.TempPath = Path.Combine(root, "Tmp");
		CommonSettings settings = component switch
		{
			"Server" => installer.Settings.Server,
			"EnterpriseServer" => installer.Settings.EnterpriseServer,
			"WebPortal" => installer.Settings.WebPortal,
			_ => throw new ArgumentOutOfRangeException(nameof(component))
		};
		settings.RunOnNetCore = false;

		installer.SelectIisRuntimeForWizard(settings, SetupActions.Install);

		Assert.IsTrue(settings.RunOnNetCore);
		Assert.IsTrue(installer.VerifiedNet10IisHost);
	}

	[TestMethod]
	public void SetupSelectsInstalledHostRatherThanTemporaryPackage()
	{
		WriteFile(@"installed\bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"installed\bin\FuseCP.Agent.dll", "fixture");
		WriteFile(@"installed\Web.config", HostConfig(@".\bin\FuseCP.Agent.dll"));
		var installer = new TestInstaller();
		installer.Settings.Installer.TempPath = Path.Combine(root, "Tmp");
		installer.Settings.Server.InstallPath = Path.Combine(root, "installed");
		installer.Settings.Server.RunOnNetCore = false;

		installer.SelectIisRuntimeForWizard(installer.Settings.Server, SetupActions.Setup);

		Assert.IsTrue(installer.Settings.Server.RunOnNetCore);
		Assert.IsTrue(installer.VerifiedNet10IisHost);
	}

	[TestMethod]
	public void LegacyAndUnsupportedActionsDoNotSelectNet10()
	{
		WriteFile(@"Tmp\Component\bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net8.0\"}}");
		var installer = new TestInstaller();
		installer.Settings.Installer.TempPath = Path.Combine(root, "Tmp");
		installer.Settings.Server.InstallPath = Path.Combine(root, "installed");
		installer.Settings.Server.RunOnNetCore = false;
		installer.SelectIisRuntimeForWizard(installer.Settings.Server, SetupActions.Install);
		Assert.IsFalse(installer.VerifiedNet10IisHost);
		Assert.IsFalse(installer.Settings.Server.RunOnNetCore);

		WriteFile(@"Tmp\Component\bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"Tmp\Component\bin\FuseCP.Agent.dll", "fixture");
		WriteFile(@"Tmp\Component\Web.config", HostConfig(@".\bin\FuseCP.Agent.dll"));
		installer.SelectIisRuntimeForWizard(installer.Settings.Server, SetupActions.Install);
		Assert.IsTrue(installer.VerifiedNet10IisHost);
		installer.Settings.Server.RunOnNetCore = false;
		var error = Assert.ThrowsExactly<NotSupportedException>(() =>
			installer.SelectIisRuntimeForWizard(installer.Settings.Server, SetupActions.Update));
		StringAssert.Contains(error.Message, "not yet supported");
		Assert.IsFalse(installer.VerifiedNet10IisHost);
		Assert.IsFalse(installer.Settings.Server.RunOnNetCore);
		installer.SelectIisRuntimeForWizard(installer.Settings.WebDavPortal, SetupActions.Install);
		Assert.IsFalse(installer.VerifiedNet10IisHost);
		installer.SelectIisRuntimeForWizard(null, SetupActions.Install);
		Assert.IsFalse(installer.VerifiedNet10IisHost);
	}

	[TestMethod]
	[DataRow("Server")]
	[DataRow("EnterpriseServer")]
	[DataRow("WebPortal")]
	public void SetupChecksHostingBeforeRemovingExistingWebsite(string component)
	{
		// Fixture assemblies carry the post-rename identities (FuseCP.Agent / FuseCP.Core);
		// the DataRow labels keep the historical settings-class names.
		string hostAssembly = component switch
		{
			"Server" => "Agent",
			"EnterpriseServer" => "Core",
			_ => component
		};
		WriteFile($@"installed\bin\FuseCP.{hostAssembly}.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile($@"installed\bin\FuseCP.{hostAssembly}.dll", "fixture");
		WriteFile(@"installed\Web.config", HostConfig($@".\bin\FuseCP.{hostAssembly}.dll"));
		var installer = new FailingSetupInstaller();
		CommonSettings settings = component switch
		{
			"Server" => installer.Settings.Server,
			"EnterpriseServer" => installer.Settings.EnterpriseServer,
			"WebPortal" => installer.Settings.WebPortal,
			_ => throw new ArgumentOutOfRangeException(nameof(component))
		};
		settings.InstallPath = Path.Combine(root, "installed");
		settings.RunOnNetCore = true;

		Assert.ThrowsExactly<InvalidOperationException>(() =>
		{
			switch (component)
			{
				case "Server": installer.SetupServer(); break;
				case "EnterpriseServer": installer.SetupEnterpriseServer(); break;
				case "WebPortal": installer.SetupWebPortal(); break;
			}
		});
		Assert.IsFalse(installer.RemovedWebsite);
	}

	[TestMethod]
	public void InvalidNet10PackageFailsBeforeRuntimeSelection()
	{
		WriteFile(@"Tmp\Component\bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"Tmp\Component\bin\FuseCP.Agent.dll", "fixture");
		var installer = new TestInstaller();
		installer.Settings.Installer.TempPath = Path.Combine(root, "Tmp");
		installer.Settings.Server.RunOnNetCore = false;

		Assert.ThrowsExactly<InvalidDataException>(() =>
			installer.SelectIisRuntimeForWizard(installer.Settings.Server, SetupActions.Install));

		Assert.IsFalse(installer.VerifiedNet10IisHost);
		Assert.IsFalse(installer.Settings.Server.RunOnNetCore);
	}

	[TestMethod]
	public void UpdateOfInstalledNet10HostIsBlockedEvenWithPartialPackage()
	{
		WriteFile(@"installed\bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"installed\bin\FuseCP.Agent.dll", "fixture");
		WriteFile(@"installed\Web.config", HostConfig(@".\bin\FuseCP.Agent.dll"));
		WriteFile(@"Tmp\Component\bin\FuseCP.Agent.dll", "partial update");
		var installer = new TestInstaller();
		installer.Settings.Installer.TempPath = Path.Combine(root, "Tmp");
		installer.Settings.Server.InstallPath = Path.Combine(root, "installed");

		var error = Assert.ThrowsExactly<NotSupportedException>(() =>
			installer.SelectIisRuntimeForWizard(installer.Settings.Server, SetupActions.Update));

		StringAssert.Contains(error.Message, "not yet supported");
		Assert.IsFalse(installer.VerifiedNet10IisHost);
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("test-password")]
	public void Net10IisConfigurationDoesNotCopySelectedPfx(string password)
	{
		WriteFile(@"site\bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"site\bin\FuseCP.Agent.dll", "fixture");
		WriteFile(@"site\Web.config", HostConfig(@".\bin\FuseCP.Agent.dll"));
		WriteFile("selected.pfx", "fixture");
		var installer = new TestInstaller();
		installer.Settings.Server.InstallPath = Path.Combine(root, "site");
		installer.Settings.Server.RunOnNetCore = true;
		installer.Settings.Server.CertificateFile = Path.Combine(root, "selected.pfx");
		installer.Settings.Server.CertificatePassword = password;

		installer.ConfigureAppsettings(installer.Settings.Server);

		var settings = JObject.Parse(File.ReadAllText(Path.Combine(root, "site", "appsettings.json")));
		Assert.IsNull(settings["Certificate"]);
		Assert.IsFalse(Directory.Exists(Path.Combine(root, installer.CertificateFolder)));
	}

	[TestMethod]
	public void RootHostedServerUsesRootConfigurationAndBinaryDefaults()
	{
		WriteFile(@"bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin\FuseCP.Agent.dll", "fixture");
		WriteFile(@"bin\appsettings.json", "{\"CustomSection\":{\"Enabled\":true}}");
		WriteFile("Web.config", HostConfig(@".\bin\FuseCP.Agent.dll"));
		var installer = new TestInstaller();
		installer.Settings.Server.InstallPath = root;
		installer.Settings.Server.RunOnNetCore = true;
		installer.Settings.Server.ServerPasswordSHA = "existing-hash";

		var layout = IisApplicationLayout.FindNet10(root, installer.Settings.Server);
		Assert.AreEqual(root, layout.ContentRoot);
		Assert.AreEqual(Path.Combine(root, "bin", "FuseCP.Agent.dll"), layout.AssemblyPath);
		installer.ConfigureAppsettings(installer.Settings.Server);
		installer.PrepareServerHardenedConfig();

		var settings = JObject.Parse(File.ReadAllText(Path.Combine(root, "appsettings.json")));
		Assert.IsTrue((bool)settings["CustomSection"]["Enabled"]);
		Assert.AreEqual("existing-hash", (string)settings["Server"]["Password"]);
		Assert.IsTrue(File.Exists(Path.Combine(root, "appsettings.hardened.json")));
		Assert.IsFalse(Directory.Exists(Path.Combine(root, "bin_dotnet")));
	}

	[TestMethod]
	public void EnterpriseCanUseWebConfigInBinaryDirectory()
	{
		WriteFile(@"bin_dotnet\FuseCP.Core.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin_dotnet\FuseCP.Core.dll", "fixture");
		WriteFile(@"bin_dotnet\Web.config", HostConfig(".\\FuseCP.Core.dll"));

		var layout = IisApplicationLayout.FindNet10(root, new EnterpriseServerSettings());

		Assert.AreEqual(Path.Combine(root, "bin_dotnet"), layout.ContentRoot);
	}

	[TestMethod]
	public void EnterpriseCanKeepLegacyRootConfigBesideModernBinaryHost()
	{
		WriteFile("Web.config", "<configuration><system.webServer /></configuration>");
		WriteFile(@"bin\FuseCP.Core.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin\FuseCP.Core.dll", "fixture");
		WriteFile(@"bin\Web.config", HostConfig(".\\FuseCP.Core.dll"));

		var layout = IisApplicationLayout.FindNet10(root, new EnterpriseServerSettings());

		Assert.AreEqual(Path.Combine(root, "bin"), layout.ContentRoot);
	}

	[TestMethod]
	public void Net10PackageWithoutMatchingHostConfigFailsBeforeIisChanges()
	{
		WriteFile(@"bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin\FuseCP.Agent.dll", "fixture");
		WriteFile("Web.config", HostConfig(@".\bin\wrong.dll"));

		var installer = new TestInstaller();
		installer.Settings.Server.RunOnNetCore = true;
		Assert.ThrowsExactly<InvalidDataException>(() =>
			installer.InstallWebsite("test", root, installer.Settings.Server, "", "", "", ""));
	}

	[TestMethod]
	public void QuotedAssemblyArgumentResolvesToHostRoot()
	{
		WriteFile(@"bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin\FuseCP.Agent.dll", "fixture");
		WriteFile("Web.config", HostConfig("&quot;.\\bin\\FuseCP.Agent.dll&quot; --argument"));

		Assert.AreEqual(root, IisApplicationLayout.FindNet10(root, new ServerSettings()).ContentRoot);
	}

	[TestMethod]
	public void ExistingHostSettingsTakePrecedenceOverBinaryDefaults()
	{
		WriteFile(@"bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin\FuseCP.Agent.dll", "fixture");
		WriteFile(@"bin\appsettings.json", "{\"CustomSection\":{\"Value\":\"default\"}}");
		WriteFile("appsettings.json", "{\"CustomSection\":{\"Value\":\"existing\"}}");
		WriteFile("Web.config", HostConfig(@".\bin\FuseCP.Agent.dll"));
		var installer = new TestInstaller();
		installer.Settings.Server.InstallPath = root;
		installer.Settings.Server.RunOnNetCore = true;

		installer.ConfigureAppsettings(installer.Settings.Server);

		var settings = JObject.Parse(File.ReadAllText(Path.Combine(root, "appsettings.json")));
		Assert.AreEqual("existing", (string)settings["CustomSection"]["Value"]);
	}

	[TestMethod]
	public void Net10ServerConfigurationDoesNotRequireFrameworkXml()
	{
		WriteFile(@"bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin\FuseCP.Agent.dll", "fixture");
		var config = HostConfig(@".\bin\FuseCP.Agent.dll");
		WriteFile("Web.config", config);
		var installer = new TestInstaller();
		installer.Settings.Server.InstallPath = root;
		installer.Settings.Server.RunOnNetCore = true;
		installer.Settings.Server.ServerPasswordSHA = "existing-hash";

		installer.ConfigureServer();

		Assert.AreEqual(config, File.ReadAllText(Path.Combine(root, "Web.config")));
		var settings = JObject.Parse(File.ReadAllText(Path.Combine(root, "appsettings.json")));
		Assert.AreEqual("existing-hash", (string)settings["Server"]["Password"]);
	}

	[TestMethod]
	public void Net10EnterpriseConfigurationDoesNotRequireFrameworkXml()
	{
		WriteFile(@"bin\FuseCP.Core.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin\FuseCP.Core.dll", "fixture");
		var config = HostConfig(@".\bin\FuseCP.Core.dll");
		WriteFile("Web.config", config);
		var installer = new TestInstaller();
		installer.Settings.EnterpriseServer.InstallPath = root;
		installer.Settings.EnterpriseServer.RunOnNetCore = true;
		installer.Settings.EnterpriseServer.DatabaseType = DbType.Sqlite;
		installer.Settings.EnterpriseServer.DatabaseName = "test.db";
		installer.Settings.EnterpriseServer.CryptoKey = "existing-key";

		installer.ConfigureEnterpriseServer();

		Assert.AreEqual(config, File.ReadAllText(Path.Combine(root, "Web.config")));
		var settings = JObject.Parse(File.ReadAllText(Path.Combine(root, "appsettings.json")));
		Assert.AreEqual("existing-key", (string)settings["EnterpriseServer"]["CryptoKey"]);
	}

	[TestMethod]
	public void Net10PortalConfiguresEmbeddedEnterpriseUsingActualBinaryDirectories()
	{
		WriteFile(@"Portal\bin\FuseCP.WebPortal.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"Portal\bin\FuseCP.WebPortal.dll", "fixture");
		WriteFile(@"Portal\Web.config", HostConfig(@".\bin\FuseCP.WebPortal.dll"));
		WriteFile(@"Portal\App_Data\SiteSettings.config", "<Settings><EnterpriseServer>old</EnterpriseServer></Settings>");
		WriteFile(@"Enterprise\bin\FuseCP.Core.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"Enterprise\bin\FuseCP.Core.dll", "fixture");
		WriteFile(@"Enterprise\Web.config", HostConfig(@".\bin\FuseCP.Core.dll"));
		var esSettings = new JObject
		{
			["EnterpriseServer"] = new JObject
			{
				["CryptoKey"] = "existing-key",
				["ConnectionString"] = "DbType=Sqlite;Data Source=" + Path.Combine("..", "App_Data", "tenant.db")
			}
		};
		WriteFile(@"Enterprise\appsettings.json", esSettings.ToString());
		var installer = new TestInstaller();
		installer.Settings.WebPortal.InstallPath = Path.Combine(root, "Portal");
		installer.Settings.WebPortal.RunOnNetCore = true;
		installer.Settings.WebPortal.EnterpriseServerPath = Path.Combine("..", "Enterprise");
		installer.Settings.WebPortal.EmbedEnterpriseServer = true;
		installer.Settings.WebPortal.ExposeEnterpriseServerWebServices = false;

		installer.ConfigureWebPortal();

		var portalRoot = installer.Settings.WebPortal.InstallPath;
		var settings = JObject.Parse(File.ReadAllText(Path.Combine(portalRoot, "appsettings.json")));
		Assert.AreEqual("existing-key", (string)settings["EnterpriseServer"]["CryptoKey"]);
		Assert.AreEqual("false", (string)settings["exposeWebServices"]);
		var portalBin = Path.Combine(portalRoot, "bin");
		var esBin = Path.Combine(root, "Enterprise", "bin");
		CollectionAssert.Contains(((string)settings["probingPaths"]).Split(';'), Path.GetRelativePath(portalBin, esBin));
		var connection = new DbConnectionStringBuilder { ConnectionString = (string)settings["EnterpriseServer"]["ConnectionString"] };
		Assert.AreEqual(Path.GetFullPath(Path.Combine(root, "Enterprise", "App_Data", "tenant.db")),
			Path.GetFullPath((string)connection["Data Source"], portalBin));
		var site = XElement.Load(Path.Combine(portalRoot, "App_Data", "SiteSettings.config"));
		Assert.AreEqual("assembly://FuseCP.Core", site.Element("EnterpriseServer").Value);
		var host = XElement.Load(Path.Combine(portalRoot, "Web.config"));
		Assert.IsNull(host.Element("system.serviceModel"));
	}

	[TestMethod]
	public void Net10PortalConfiguresRemoteEnterpriseWithoutLegacyXml()
	{
		WriteFile(@"bin\FuseCP.WebPortal.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin\FuseCP.WebPortal.dll", "fixture");
		WriteFile("Web.config", HostConfig(@".\bin\FuseCP.WebPortal.dll"));
		WriteFile(@"App_Data\SiteSettings.config", "<Settings><EnterpriseServer>old</EnterpriseServer></Settings>");
		var installer = new TestInstaller();
		installer.Settings.WebPortal.InstallPath = root;
		installer.Settings.WebPortal.RunOnNetCore = true;
		installer.Settings.WebPortal.EmbedEnterpriseServer = false;
		installer.Settings.WebPortal.EnterpriseServerUrl = "http://localhost:9002";

		installer.ConfigureWebPortal();

		var site = XElement.Load(Path.Combine(root, "App_Data", "SiteSettings.config"));
		Assert.AreEqual("http://localhost:9002", site.Element("EnterpriseServer").Value);
		Assert.IsNull(XElement.Load(Path.Combine(root, "Web.config")).Element("system.serviceModel"));
		Assert.IsTrue(File.Exists(Path.Combine(root, "appsettings.json")));
	}

	[TestMethod]
	public void Net10PortalRejectsLegacyEmbeddedEnterprise()
	{
		WriteFile(@"Portal\bin\FuseCP.WebPortal.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"Portal\bin\FuseCP.WebPortal.dll", "fixture");
		WriteFile(@"Portal\Web.config", HostConfig(@".\bin\FuseCP.WebPortal.dll"));
		WriteFile(@"Enterprise\bin_dotnet\FuseCP.Core.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net8.0\"}}");
		var installer = new TestInstaller();
		installer.Settings.WebPortal.InstallPath = Path.Combine(root, "Portal");
		installer.Settings.WebPortal.RunOnNetCore = true;
		installer.Settings.WebPortal.EnterpriseServerPath = Path.Combine("..", "Enterprise");
		installer.Settings.WebPortal.EmbedEnterpriseServer = true;

		var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
			installer.ConfigureAppsettings(installer.Settings.WebPortal));

		StringAssert.Contains(error.Message, "embedded Enterprise Server must be a .NET 10 installation");
		Assert.IsFalse(File.Exists(Path.Combine(installer.Settings.WebPortal.InstallPath, "appsettings.json")));
	}

	[TestMethod]
	public void OlderRuntimeKeepsFrameworkConfiguration()
	{
		WriteFile(@"bin_dotnet\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net8.0\"}}");
		WriteFile(@"bin_dotnet\FuseCP.Core.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net8.0\"}}");
		var installer = new LegacyConfigurationInstaller();
		installer.Settings.Server.InstallPath = root;
		installer.Settings.Server.RunOnNetCore = true;
		installer.Settings.EnterpriseServer.InstallPath = root;
		installer.Settings.EnterpriseServer.RunOnNetCore = true;

		installer.ConfigureServer();
		installer.ConfigureEnterpriseServer();

		Assert.IsTrue(installer.ServerFrameworkConfigured);
		Assert.IsTrue(installer.ServerCoreConfigured);
		Assert.IsTrue(installer.EnterpriseFrameworkConfigured);
		Assert.IsTrue(installer.EnterpriseCoreConfigured);
	}

	[TestMethod]
	public void MalformedRuntimeConfigIsReported()
	{
		WriteFile(@"bin\FuseCP.Agent.runtimeconfig.json", "{");

		Assert.ThrowsExactly<JsonReaderException>(() => IisApplicationLayout.FindNet10(root, new ServerSettings()));
	}

	[TestMethod]
	public void MalformedIisConfigIsReported()
	{
		WriteFile(@"bin\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin\FuseCP.Agent.dll", "fixture");
		WriteFile("Web.config", "<configuration>");

		Assert.ThrowsExactly<XmlException>(() => IisApplicationLayout.FindNet10(root, new ServerSettings()));
	}

	[TestMethod]
	public void PortalDoesNotTreatBinaryDirectoryAsItsWebRoot()
	{
		WriteFile(@"bin\FuseCP.WebPortal.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
		WriteFile(@"bin\FuseCP.WebPortal.dll", "fixture");
		WriteFile(@"bin\Web.config", HostConfig(".\\FuseCP.WebPortal.dll"));

		Assert.ThrowsExactly<InvalidDataException>(() => IisApplicationLayout.FindNet10(root, new WebPortalSettings()));
	}

	[TestMethod]
	public void OlderRuntimeKeepsExistingLayoutBehavior()
	{
		WriteFile(@"bin_dotnet\FuseCP.Agent.runtimeconfig.json", "{\"runtimeOptions\":{\"tfm\":\"net8.0\"}}");

		Assert.IsNull(IisApplicationLayout.FindNet10(root, new ServerSettings()));
	}

	[TestMethod]
	public void MissingRuntimeConfigKeepsExistingLayoutBehavior()
	{
		WriteFile(@"bin\FuseCP.Agent.dll", "fixture");

		Assert.IsNull(IisApplicationLayout.FindNet10(root, new ServerSettings()));
	}
}
