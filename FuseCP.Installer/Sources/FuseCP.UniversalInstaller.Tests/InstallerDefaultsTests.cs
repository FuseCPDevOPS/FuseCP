// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class InstallerDefaultsTests
{
	[TestMethod]
	public void WindowsComponentDefaultsUseSystemDriveAndPreserveCustomPaths()
	{
		if (!OperatingSystem.IsWindows()) Assert.Inconclusive("Windows defaults require Windows.");
		var root = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory), "FuseCP");
		var server = new ServerSettings();
		Assert.AreEqual(Path.Combine(root, "Server"), server.InstallPath);
		Assert.AreEqual(Path.Combine(root, "EnterpriseServer"), new EnterpriseServerSettings().InstallPath);
		Assert.AreEqual(Path.Combine(root, "Portal"), new WebPortalSettings().InstallPath);
		server.InstallPath = Path.Combine(root, "Custom");
		Assert.AreEqual(Path.Combine(root, "Custom"), server.InstallPath);
	}

	[TestMethod]
	public void WindowsAccountDefaultsFitLocalAccountLimit()
	{
		Assert.AreEqual("FCPServer-host", Installer.DefaultWindowsUsername(new ServerSettings(), "host"));
		Assert.AreEqual("FCPServer-1234567890", Installer.DefaultWindowsUsername(new ServerSettings(), "123456789012345"));
		Assert.AreEqual("FCPEnterprise", Installer.DefaultWindowsUsername(new EnterpriseServerSettings(), "host"));
		Assert.AreEqual("FCPPortal", Installer.DefaultWindowsUsername(new WebPortalSettings(), "host"));
		Assert.ThrowsExactly<ArgumentException>(() => Installer.DefaultWindowsUsername(new ServerSettings(), ""));
	}

	[TestMethod]
	public void FreshWindowsServerInstallDefaultsToSelfSignedHttps()
	{
		var server = new ServerSettings();
		Installer.SetServerCertificateDefault(server, useSelfSigned: true);
		Assert.AreEqual("https://localhost:9003", server.Urls);
		Assert.IsTrue(server.CreateSelfSignedCertificate);
		Assert.IsFalse(server.UseNoCertificate);
	}

	[TestMethod]
	public void ServerInstallWithoutWindowsIisDefaultsToHttp()
	{
		var server = new ServerSettings();
		Installer.SetServerCertificateDefault(server, useSelfSigned: false);
		Assert.AreEqual("http://localhost:9003", server.Urls);
		Assert.IsFalse(server.CreateSelfSignedCertificate);
	}

	[TestMethod]
	public void NoCertificateChoiceOverridesHttpsDefault()
	{
		var server = new ServerSettings { Urls = "https://server.example.test:9003", UseNoCertificate = true };
		Installer.SetServerCertificateDefault(server, useSelfSigned: true);
		Assert.AreEqual("http://server.example.test:9003", server.Urls);
		Assert.IsFalse(server.CreateSelfSignedCertificate);
	}

	[TestMethod]
	public void ExistingManualCertificateSettingsArePreserved()
	{
		var server = new ServerSettings
		{
			Urls = "https://server.example.test:9003",
			CertificateFile = "server.pfx",
			CertificatePassword = "not-a-real-password"
		};
		Installer.SetServerCertificateDefault(server, useSelfSigned: true);
		Assert.AreEqual("https://server.example.test:9003", server.Urls);
		Assert.IsFalse(server.CreateSelfSignedCertificate);
		Assert.AreEqual("server.pfx", server.CertificateFile);
	}

	[TestMethod]
	public void PortalAcmeRequiresExplicitTermsAndMatchingDnsHost()
	{
		var portal = new WebPortalSettings
		{
			WebSiteDomain = "portal.example.test",
			WebSitePort = 443,
			LetsEncryptCertificateDomains = "portal.example.test",
			LetsEncryptCertificateEmail = "operator@example.test",
			AcceptLetsEncryptTerms = true
		};
		WindowsInstaller.ValidatePortalAcmeSettings(portal);

		portal.AcceptLetsEncryptTerms = false;
		Assert.ThrowsExactly<InvalidOperationException>(() => WindowsInstaller.ValidatePortalAcmeSettings(portal));
		portal.AcceptLetsEncryptTerms = true;
		portal.LetsEncryptCertificateDomains = "other.example.test";
		Assert.ThrowsExactly<InvalidOperationException>(() => WindowsInstaller.ValidatePortalAcmeSettings(portal));
		portal.LetsEncryptCertificateDomains = "portal.example.test";
		portal.LetsEncryptCertificateEmail = "bad-email";
		Assert.ThrowsExactly<InvalidOperationException>(() => WindowsInstaller.ValidatePortalAcmeSettings(portal));
	}

	[TestMethod]
	public void PortalInstalledCertificateRequiresMatchingHostnameAndPrivateKey()
	{
		using var certificate = WindowsInstaller.CreateSelfSignedCertificate("portal.example.test");
		WindowsInstaller.ValidatePortalCertificate(certificate, "portal.example.test");
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			WindowsInstaller.ValidatePortalCertificate(certificate, "other.example.test"));
		using var publicOnly = X509CertificateLoader.LoadCertificate(certificate.Export(X509ContentType.Cert));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			WindowsInstaller.ValidatePortalCertificate(publicOnly, "portal.example.test"));
	}

	[TestMethod]
	public void PortalInstalledCertificateRejectsClientOnlyKeyUsage()
	{
		using var key = RSA.Create(2048);
		var request = new CertificateRequest("CN=portal.example.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		var names = new SubjectAlternativeNameBuilder();
		names.AddDnsName("portal.example.test");
		request.CertificateExtensions.Add(names.Build());
		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
			new OidCollection { new Oid("1.3.6.1.5.5.7.3.2") }, false));
		using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			WindowsInstaller.ValidatePortalCertificate(certificate, "portal.example.test"));
	}

	[TestMethod]
	public void CertificateChoiceCanSwitchAllHttpBindingsWithoutChangingOtherSchemes()
	{
		const string urls = "https://server.example.test:9003;http://192.0.2.5:9003,net.tcp://server.example.test:9004";
		Assert.AreEqual(
			"http://server.example.test:9003;http://192.0.2.5:9003,net.tcp://server.example.test:9004",
			Installer.SetHttpScheme(urls, false));
		Assert.AreEqual(
			"https://server.example.test:9003;https://192.0.2.5:9003,net.tcp://server.example.test:9004",
			Installer.SetHttpScheme(urls, true));
	}

	[TestMethod]
	public void ClearingCertificateSelectionRemovesEarlierChoices()
	{
		var settings = new ServerSettings
		{
			CertificateFile = "server.pfx",
			CertificatePassword = "not-a-real-password",
			CertificateStoreName = "My",
			CertificateStoreLocation = "LocalMachine",
			CertificateFindType = "FindByThumbprint",
			CertificateFindValue = "thumbprint",
			LetsEncryptCertificateEmail = "operator@example.test",
			LetsEncryptCertificateDomains = "server.example.test",
			AcceptLetsEncryptTerms = true,
			ConfigureCertificateManually = true,
			CreateSelfSignedCertificate = true,
			UseNoCertificate = true
		};

		Installer.ClearCertificateSettings(settings);

		Assert.IsNull(settings.CertificateFile);
		Assert.IsNull(settings.CertificatePassword);
		Assert.IsNull(settings.CertificateStoreName);
		Assert.IsNull(settings.CertificateStoreLocation);
		Assert.IsNull(settings.CertificateFindType);
		Assert.IsNull(settings.CertificateFindValue);
		Assert.IsNull(settings.LetsEncryptCertificateEmail);
		Assert.IsNull(settings.LetsEncryptCertificateDomains);
		Assert.IsFalse(settings.AcceptLetsEncryptTerms);
		Assert.IsFalse(settings.ConfigureCertificateManually);
		Assert.IsFalse(settings.CreateSelfSignedCertificate);
		Assert.IsFalse(settings.UseNoCertificate);
	}

	[TestMethod]
	[DataRow("server.example.test")]
	[DataRow("192.0.2.42")]
	public void SelfSignedCertificateContainsWebsiteAddressAndPrivateKey(string host)
	{
		using var certificate = WindowsInstaller.CreateSelfSignedCertificate(host);
		Assert.IsTrue(certificate.HasPrivateKey);
		Assert.AreEqual(certificate.Subject, certificate.Issuer);
		Assert.IsTrue(certificate.MatchesHostname(host, false, false));
		Assert.IsFalse(certificate.MatchesHostname("other.example.test", false, false));
		Assert.IsNotNull(certificate.Extensions["2.5.29.37"]);
	}

	[TestMethod]
	public void SelfSignedCertificateRejectsInvalidHost()
	{
		Assert.ThrowsExactly<ArgumentException>(() => WindowsInstaller.CreateSelfSignedCertificate("not a hostname"));
	}

	[TestMethod]
	public void FingerprintFileContainsSha256AndOverwritesPreviousValue()
	{
		var dir = Path.Combine(Path.GetTempPath(), $"fusecp-fingerprint-{Guid.NewGuid():N}");
		Directory.CreateDirectory(dir);
		try
		{
			using var first = WindowsInstaller.CreateSelfSignedCertificate("server.example.test");
			using var second = WindowsInstaller.CreateSelfSignedCertificate("server.example.test");

			var path = WindowsInstaller.WriteServerCertificateFingerprintFile(dir, "server.example.test", first);
			Assert.AreEqual(Path.Combine(dir, WindowsInstaller.ServerCertificateFingerprintFileName), path);
			var content = File.ReadAllText(path);
			Assert.Contains(first.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256), content);
			Assert.Contains("server.example.test", content);

			WindowsInstaller.WriteServerCertificateFingerprintFile(dir, "server.example.test", second);
			content = File.ReadAllText(path);
			Assert.Contains(second.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256), content);
			Assert.DoesNotContain(first.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256), content);
		}
		finally
		{
			Directory.Delete(dir, true);
		}
	}

	[TestMethod]
	public void SelfSignedSelectionUsesHttpsForTheConfiguredAddress()
	{
		if (!OperatingSystem.IsWindows()) Assert.Inconclusive("IIS bindings require Windows.");
		var installer = new WindowsInstaller();
		var settings = new ServerSettings
		{
			Urls = null, WebSiteIp = "192.0.2.42", WebSitePort = 9003, CreateSelfSignedCertificate = true
		};
		Assert.AreEqual("https://192.0.2.42:9003", installer.GetUrls(settings));
		Assert.AreEqual("https", installer.Bindings(settings)[0].Protocol);
		settings.CreateSelfSignedCertificate = false;
		settings.Urls = "http://192.0.2.42:9003";
		Assert.AreEqual("http", installer.Bindings(settings)[0].Protocol);
	}

	[TestMethod]
	public void UninstallRetriesFilesUntilLockIsReleased()
	{
		if (!OperatingSystem.IsWindows()) Assert.Inconclusive("Windows file locking is required.");
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-uninstall-lock-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var locked = new FileStream(Path.Combine(root, "locked.dll"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
		var release = Task.Run(async () => { await Task.Delay(1000); locked.Dispose(); });
		try
		{
			var installer = new WindowsInstaller();
			installer.Settings.Installer.Action = SetupActions.Uninstall;
			installer.RemoveComponentFolder(root);
			Assert.IsFalse(Directory.Exists(root));
		}
		finally
		{
			release.GetAwaiter().GetResult();
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}
}
