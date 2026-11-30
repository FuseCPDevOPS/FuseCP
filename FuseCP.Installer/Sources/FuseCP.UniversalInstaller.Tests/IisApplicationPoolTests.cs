// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Web.Administration;
using RuntimeWebUtils = FuseCP.UniversalInstaller.Runtime.WebUtils;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class IisApplicationPoolTests
{
	[TestMethod]
	public void CertificateBindingUsesSelectedPortAndHost()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("IIS configuration is available only on Windows.");
			return;
		}
		AssertCertificateBinding();
	}

	[SupportedOSPlatform("windows")]
	private static void AssertCertificateBinding()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-iis-binding-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var config = Path.Combine(root, "applicationHost.config");
		try
		{
			File.WriteAllText(config, """
				<configuration>
				  <configSections>
				    <sectionGroup name="system.applicationHost">
				      <section name="sites" allowDefinition="AppHostOnly" overrideModeDefault="Deny" />
				    </sectionGroup>
				  </configSections>
				  <system.applicationHost><sites>
				    <site name="test" id="1"><bindings>
				      <binding protocol="https" bindingInformation="192.0.2.42:9003:server.example.test" />
				      <binding protocol="https" bindingInformation="192.0.2.42:9004:" />
				    </bindings></site>
				  </sites></system.applicationHost>
				</configuration>
				""");
			var hash = new byte[20];
			hash[0] = 42;
			using var manager = new ServerManager(false, config);
			var site = manager.Sites["test"];
			var oldNamedBinding = site.Bindings[0];
			RuntimeWebUtils.ConfigureCertificateBinding(site, "192.0.2.42", "9003", "server.example.test", hash, "My");
			var binding = site.Bindings.Single(b => b.BindingInformation == "192.0.2.42:9003:server.example.test");
			Assert.AreNotSame(oldNamedBinding, binding);
			CollectionAssert.AreEqual(hash, binding.CertificateHash);
			Assert.AreEqual("My", binding.CertificateStoreName);
			Assert.AreEqual("192.0.2.42:9003:server.example.test", binding.BindingInformation);
			Assert.IsTrue(binding.SslFlags.HasFlag(SslFlags.Sni));
			var oldIpBinding = site.Bindings.Single(b => b.BindingInformation == "192.0.2.42:9004:");
			RuntimeWebUtils.ConfigureCertificateBinding(site, "192.0.2.42", "9004", "", hash, "My");
			var ipBinding = site.Bindings.Single(b => b.BindingInformation == "192.0.2.42:9004:");
			Assert.AreNotSame(oldIpBinding, ipBinding);
			CollectionAssert.AreEqual(hash, ipBinding.CertificateHash);
			Assert.AreEqual("My", ipBinding.CertificateStoreName);
			Assert.IsFalse(ipBinding.SslFlags.HasFlag(SslFlags.Sni));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				RuntimeWebUtils.ConfigureCertificateBinding(site, "192.0.2.42", "9004", "", new byte[20], "My"));
			Assert.AreSame(ipBinding, site.Bindings.Single(b => b.BindingInformation == "192.0.2.42:9004:"));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				RuntimeWebUtils.ConfigureCertificateBinding(site, "192.0.2.42", "443", "server.example.test", hash, "My"));
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[SupportedOSPlatform("windows")]
	private sealed class FakeWebUtils : RuntimeWebUtils
	{
		public FakeWebUtils() : base(true, () => throw new AssertFailedException("Live IIS must not be opened.")) { }
		public bool UpdatedAsNet10 { get; private set; }
		public bool Deleted { get; private set; }
		public override bool ApplicationPoolExists(string name) => true;
		public override string GetWebIdentity(CommonSettings settings) => settings.Username;
		public override void DeleteApplicationPool(string name) => Deleted = true;
		public override void UpdateApplicationPool(string name, string username, string password, bool noManagedCode)
		{
			UpdatedAsNet10 = noManagedCode;
			throw new InvalidOperationException("Application pool update failed.");
		}
	}

	private sealed class TestInstaller : WindowsInstaller
	{
		private readonly WebUtils webUtils;
		public TestInstaller(WebUtils webUtils) => this.webUtils = webUtils;
		public override WebUtils WebUtils => webUtils;
	}

	[TestMethod]
	public void Net10PoolUsesNoManagedCodeWhileLegacyPoolRemainsUnchanged()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("IIS configuration is available only on Windows.");
			return;
		}
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-iis-pools-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var config = Path.Combine(root, "applicationHost.config");
		try
		{
			File.WriteAllText(config, """
				<configuration>
				  <configSections>
				    <sectionGroup name="system.applicationHost">
				      <section name="applicationPools" allowDefinition="AppHostOnly" overrideModeDefault="Deny" />
				    </sectionGroup>
				  </configSections>
				  <system.applicationHost><applicationPools /></system.applicationHost>
				</configuration>
				""");
			var webUtils = new RuntimeWebUtils(true, () => new ServerManager(false, config));

			webUtils.CreateApplicationPool("modern", "", "", true);
			webUtils.CreateApplicationPool("legacy", "", "");
			using (var manager = new ServerManager(false, config))
			{
				Assert.AreEqual("", manager.ApplicationPools["modern"].ManagedRuntimeVersion);
				Assert.AreEqual(!Environment.Is64BitProcess, manager.ApplicationPools["modern"].Enable32BitAppOnWin64);
				Assert.AreEqual("v4.0", manager.ApplicationPools["legacy"].ManagedRuntimeVersion);
				manager.ApplicationPools["legacy"].Enable32BitAppOnWin64 = Environment.Is64BitProcess;
				manager.CommitChanges();
			}

			webUtils.UpdateApplicationPool("legacy", "", "", true);
			webUtils.UpdateApplicationPool("modern", "", "");
			using (var manager = new ServerManager(false, config))
			{
				Assert.AreEqual("", manager.ApplicationPools["legacy"].ManagedRuntimeVersion);
				Assert.AreEqual(!Environment.Is64BitProcess, manager.ApplicationPools["legacy"].Enable32BitAppOnWin64);
				Assert.AreEqual("", manager.ApplicationPools["modern"].ManagedRuntimeVersion);
			}
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public void Net10PoolRejectsUnsupportedIis()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("IIS configuration is available only on Windows.");
			return;
		}
		var webUtils = new RuntimeWebUtils(false, () => throw new AssertFailedException("IIS configuration must not be opened."));

		AssertUnsupportedIis(webUtils);
	}

	[SupportedOSPlatform("windows")]
	private static void AssertUnsupportedIis(RuntimeWebUtils webUtils)
	{
		Assert.ThrowsExactly<NotSupportedException>(() => webUtils.CreateApplicationPool("test", "", "", true));
		Assert.ThrowsExactly<NotSupportedException>(() => webUtils.UpdateApplicationPool("test", "", "", true));
	}

	[TestMethod]
	public void FailedNet10PoolUpdateDoesNotDeleteExistingPool()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("IIS configuration is available only on Windows.");
			return;
		}
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-iis-pool-failure-{Guid.NewGuid():N}");
		Directory.CreateDirectory(Path.Combine(root, "bin"));
		try
		{
			File.WriteAllText(Path.Combine(root, "bin", "FuseCP.Server.dll"), "fixture");
			File.WriteAllText(Path.Combine(root, "bin", "FuseCP.Server.runtimeconfig.json"), "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
			File.WriteAllText(Path.Combine(root, "Web.config"),
				"<configuration><system.webServer><handlers><add modules=\"AspNetCoreModuleV2\" /></handlers>" +
				"<aspNetCore processPath=\"dotnet\" arguments=\".\\bin\\FuseCP.Server.dll\" /></system.webServer></configuration>");
			var webUtils = new FakeWebUtils();
			var installer = new TestInstaller(webUtils);
			installer.Settings.Server.InstallPath = root;
			installer.Settings.Server.RunOnNetCore = true;
			installer.Settings.Server.Username = "test-user";

			Assert.ThrowsExactly<InvalidOperationException>(() =>
				installer.InstallWebsite("test", root, installer.Settings.Server, "", "", "", ""));

			Assert.IsTrue(webUtils.UpdatedAsNet10);
			Assert.IsFalse(webUtils.Deleted);
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public void SharedPoolIsNotStoppedDuringUninstall()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("IIS configuration is available only on Windows.");
			return;
		}
		AssertSharedPoolIsProtected();
	}

	[SupportedOSPlatform("windows")]
	private static void AssertSharedPoolIsProtected()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-iis-shared-pool-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var config = Path.Combine(root, "applicationHost.config");
		try
		{
			File.WriteAllText(config, """
				<configuration><configSections>
				  <sectionGroup name="system.applicationHost">
				    <section name="sites" allowDefinition="AppHostOnly" overrideModeDefault="Deny" />
				    <section name="applicationPools" allowDefinition="AppHostOnly" overrideModeDefault="Deny" />
				  </sectionGroup>
				</configSections><system.applicationHost>
				  <applicationPools><add name="FuseCP Server Pool" /></applicationPools>
				  <sites>
				    <site name="FuseCP-Server" id="1"><application path="/" applicationPool="FuseCP Server Pool" /></site>
				    <site name="Other" id="2"><application path="/" applicationPool="FuseCP Server Pool" /></site>
				  </sites>
				</system.applicationHost></configuration>
				""");
			var webUtils = new RuntimeWebUtils(true, () => new ServerManager(false, config));
			var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
				webUtils.StopApplicationPoolForRemoval("FuseCP Server Pool", "FuseCP-Server"));
			StringAssert.Contains(ex.Message, "Other");
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}
}
