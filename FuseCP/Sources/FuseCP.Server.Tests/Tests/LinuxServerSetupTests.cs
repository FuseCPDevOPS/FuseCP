// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using FuseCP.Providers;
using FuseCP.Server;
using FuseCP.UniversalInstaller;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace FuseCP.Server.Tests;

[TestClass]
public class LinuxServerSetupTests
{
	private const string Password = "test-server-password-123";

	[TestMethod]
	public void SelfSignedSetupCreatesPrivateConfigurationAndPreservesExistingFiles()
	{
		if (!System.OperatingSystem.IsLinux()) { Assert.Inconclusive("Linux-only provisioning test."); return; }
		RequireLinuxRoot();
		string root = CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		try
		{
			var options = Options(LinuxServerCertificateMode.SelfSigned);
			string fingerprint = LinuxServerSetup.Provision(directory, options);
			string settingsPath = Path.Combine(directory, "appsettings.json");
			string settingsText = File.ReadAllText(settingsPath);
			var settings = JObject.Parse(settingsText);
			Assert.AreEqual("https://server.example.test:9003/", (string)settings["applicationUrls"]);
			Assert.AreEqual(Cryptor.SHA256(Password), (string)settings["Server"]["Password"]);
			Assert.IsFalse((bool)settings["LinuxServer"]["LiveCertificateReload"]);
			Assert.IsFalse(settingsText.Contains(Password));
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(directory));
			foreach (string name in new[] { "appsettings.json", "appsettings.hardened.json", "server.pfx", "server.crt" })
				Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(directory, name)));
			using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
				Path.Combine(directory, "server.pfx"), (string)settings["ServerCertificate"]["Password"]);
			Assert.IsTrue(certificate.MatchesHostname("server.example.test", true, false));
			Assert.AreEqual(fingerprint, certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256));

			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerSetup.Provision(directory, options));
			Assert.AreEqual(settingsText, File.ReadAllText(settingsPath));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void ExistingCertificateMustMatchAndHttpRequiresExplicitConsent()
	{
		if (!System.OperatingSystem.IsLinux()) { Assert.Inconclusive("Linux-only provisioning test."); return; }
		RequireLinuxRoot();
		string root = CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		try
		{
			using var certificate = ServerSelfSignedCertificate.Create("different.example.test");
			var options = Options(LinuxServerCertificateMode.Existing);
			options.CertificatePassword = "fixture-pfx-password";
			options.CertificateBytes = certificate.Export(X509ContentType.Pkcs12, options.CertificatePassword);
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerSetup.Provision(directory, options));
			Assert.IsFalse(Directory.Exists(directory));

			options.Host = "different.example.test";
			LinuxServerSetup.Provision(directory, options);
			CollectionAssert.AreEqual(options.CertificateBytes, File.ReadAllBytes(Path.Combine(directory, "server.pfx")));

			string httpDirectory = Path.Combine(root, "http", "server");
			var http = Options(LinuxServerCertificateMode.Http);
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerSetup.Provision(httpDirectory, http));
			Assert.IsFalse(Directory.Exists(httpDirectory));
			http.AllowInsecureHttp = true;
			http.EnableExperimentalCertificateActivator = true;
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerSetup.Provision(httpDirectory, http));
			Assert.IsFalse(Directory.Exists(httpDirectory));
			http.EnableExperimentalCertificateActivator = false;
			Assert.IsNull(LinuxServerSetup.Provision(httpDirectory, http));
			var settings = JObject.Parse(File.ReadAllText(Path.Combine(httpDirectory, "appsettings.json")));
			Assert.AreEqual("http://server.example.test:9003/", (string)settings["applicationUrls"]);
			Assert.IsTrue((bool)settings["LinuxServer"]["AllowInsecureHttp"]);
			Assert.IsFalse(File.Exists(Path.Combine(httpDirectory, "server.pfx")));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task ExperimentalSetupProducesUsableActivatorConfigurationWithoutOverwriting()
	{
		if (!System.OperatingSystem.IsLinux()) { Assert.Inconclusive("Linux-only provisioning test."); return; }
		RequireLinuxRoot();
		string root = CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		IHost host = null;
		try
		{
			var options = Options(LinuxServerCertificateMode.SelfSigned);
			options.EnableExperimentalCertificateActivator = true;
			LinuxServerSetup.Provision(directory, options);
			string settingsPath = Path.Combine(directory, "appsettings.json");
			string settings = File.ReadAllText(settingsPath);
			Assert.IsTrue((bool)JObject.Parse(settings)["LinuxServer"]["LiveCertificateReload"]);
			string socket = Path.Combine(directory, "activator.sock");
			host = LinuxServerCertificateActivatorService.BuildHost(directory, socket);
			await host.StartAsync();
			for (int attempt = 0; attempt < 100 && !LinuxServerFileSecurity.Exists(socket); attempt++)
				await Task.Delay(50);
			Assert.IsTrue(LinuxServerFileSecurity.Exists(socket), "Activator failed to create its socket.");
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(socket));
			await host.StopAsync();
			host.Dispose();
			host = null;
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerSetup.Provision(directory, options));
			Assert.AreEqual(settings, File.ReadAllText(settingsPath));
		}
		finally
		{
			if (host != null) { await host.StopAsync(); host.Dispose(); }
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void ServiceStartReloadsDaemonThenEnablesUnitInOrder()
	{
		var calls = new List<string[]>();
		LinuxServerSetup.StartStatus status = LinuxServerSetup.StartFuseCPService(true, arguments =>
		{
			calls.Add(arguments.ToArray());
			return string.Empty;
		});
		Assert.AreEqual(LinuxServerSetup.StartStatus.Started, status);
		Assert.AreEqual(2, calls.Count);
		CollectionAssert.AreEqual(new[] { "daemon-reload" }, calls[0]);
		CollectionAssert.AreEqual(new[] { "enable", "--now", "fusecp-server.service" }, calls[1]);
	}

	[TestMethod]
	public void ServiceStartFailureOnEitherCommandMapsToFailed()
	{
		foreach (int failingCall in new[] { 1, 2 })
		{
			int call = 0;
			LinuxServerSetup.StartStatus status = LinuxServerSetup.StartFuseCPService(true, arguments =>
				++call == failingCall ? throw new InvalidOperationException("systemctl failed") : string.Empty);
			Assert.AreEqual(LinuxServerSetup.StartStatus.Failed, status, $"Failure at systemctl call {failingCall} must map to Failed.");
		}
	}

	[TestMethod]
	public void ServiceStartSkipsSystemctlWhenSystemdNotRunning()
	{
		bool invoked = false;
		LinuxServerSetup.StartStatus status = LinuxServerSetup.StartFuseCPService(false, arguments =>
		{
			invoked = true;
			return string.Empty;
		});
		Assert.AreEqual(LinuxServerSetup.StartStatus.SkippedNoSystemd, status);
		Assert.IsFalse(invoked, "No systemctl command may run when systemd is not active.");
	}

	private static LinuxServerSetupOptions Options(LinuxServerCertificateMode mode) => new()
	{
		Host = "server.example.test",
		ServerPassword = Password,
		CertificateMode = mode
	};

	private static void RequireLinuxRoot()
	{
		if (!System.OperatingSystem.IsLinux() || Mono.Unix.Native.Syscall.geteuid() != 0)
			Assert.Inconclusive("Linux Server provisioning tests require a disposable Linux root environment.");
	}

	private static string CreateFixture()
	{
		string root = $"/root/fusecp-setup-test-{Guid.NewGuid():N}";
		Directory.CreateDirectory(root);
		return root;
	}
}