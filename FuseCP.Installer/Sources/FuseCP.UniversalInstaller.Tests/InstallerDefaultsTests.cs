// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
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
