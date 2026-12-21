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
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.EnterpriseServer;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Unix.Native;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxServerCertificateSignerSetupTests
{
	[TestMethod]
	public void ProvisionsProtectedSignerWithoutStartingOrRestartingServices()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated signer provisioning tests.");
			return;
		}
		VerifyProvisioning();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyProvisioning()
	{
		string root = CreateFixture();
		string fuseCp = Path.Combine(root, "etc", "fusecp");
		string systemd = Path.Combine(root, "etc", "systemd", "system");
		string processUnit = "fusecp-portal.service";
		string processUnitFile = Path.Combine(systemd, processUnit);
		string signerUnit = Path.Combine(root, "usr", "lib", "systemd", "system", "fusecp-certificate-signer.service");
		Directory.CreateDirectory(systemd, UnixFileMode.UserRead | UnixFileMode.UserWrite |
			UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
			UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
		Directory.CreateDirectory(Path.GetDirectoryName(signerUnit));
		File.WriteAllText(processUnitFile, "[Service]\nUser=fusecp-portal\n");
		File.WriteAllText(signerUnit, "[Service]\n");
		File.SetUnixFileMode(processUnitFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		File.SetUnixFileMode(signerUnit, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		var paths = new LinuxServerCertificateSignerSetupPaths(fuseCp, systemd, signerUnit);
		var commands = new FakeCommandRunner(processUnitFile);
		byte[] password = RandomNumberGenerator.GetBytes(32);
		byte[] verificationPassword = (byte[])password.Clone();
		try
		{
			string thumbprint = LinuxServerCertificateSignerSetup.Provision(
				processUnit, password, paths, commands);
			string authorityDirectory = Path.Combine(fuseCp, "certificate-authority");
			byte[] certificateBytes = File.ReadAllBytes(Path.Combine(authorityDirectory, "authority.crt"));
			byte[] encryptedKey = File.ReadAllBytes(Path.Combine(authorityDirectory, "authority.pk8"));
			using X509Certificate2 authority = LinuxServerCertificateAuthority.Open(
				certificateBytes, encryptedKey, verificationPassword);
			Assert.AreEqual(authority.Thumbprint, thumbprint);
			Assert.AreEqual($"FUSECP_ENTERPRISE_UID=1001{Environment.NewLine}",
				File.ReadAllText(Path.Combine(fuseCp, "certificate-signer.conf")));

			string dropIn = Path.Combine(systemd, processUnit + ".d", "50-fusecp-certificate-signer.conf");
			string settings = File.ReadAllText(dropIn);
			StringAssert.Contains(settings, "SupplementaryGroups=fusecp-certificate-enterprise");
			StringAssert.Contains(settings, $"FUSECP_LINUX_CERTIFICATE_SIGNER_UID=1002");
			StringAssert.Contains(settings, $"FUSECP_LINUX_CERTIFICATE_AUTHORITY_THUMBPRINT={thumbprint}");

			foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
			{
				Assert.IsFalse(ContainsBytes(File.ReadAllBytes(file), verificationPassword),
					$"Plaintext CA passphrase was written to {file}");
			}
			foreach (string file in new[]
			{
				Path.Combine(authorityDirectory, "authority.crt"),
				Path.Combine(authorityDirectory, "authority.pk8"),
				Path.Combine(authorityDirectory, "password.cred"),
				Path.Combine(fuseCp, "certificate-signer.conf")
			})
				Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file),
					$"Unexpected private-file permissions for {file}");
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite |
				UnixFileMode.GroupRead | UnixFileMode.OtherRead, File.GetUnixFileMode(dropIn));
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
				File.GetUnixFileMode(Path.Combine(fuseCp, "certificate-authority")));
			Assert.IsFalse(commands.Calls.Any(call => call[0] == "systemctl" &&
				(call.Contains("start") || call.Contains("enable") || call.Contains("restart"))));
			CollectionAssert.Contains(commands.Calls.Select(call => call[0] + " " + string.Join(" ", call.Skip(1))).ToArray(),
				"systemctl daemon-reload");
		}
		finally
		{
			CryptographicOperations.ZeroMemory(password);
			CryptographicOperations.ZeroMemory(verificationPassword);
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void RefusesExistingPartialStateBeforeCreatingIdentities()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated signer provisioning tests.");
			return;
		}
		VerifyExistingPartialStateIsRejected();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyExistingPartialStateIsRejected()
	{
		string root = CreateFixture();
		string fuseCp = Path.Combine(root, "etc", "fusecp");
		string systemd = Path.Combine(root, "etc", "systemd", "system");
		string enterpriseUnit = "fusecp-enterprise.service";
		string enterpriseUnitFile = Path.Combine(systemd, enterpriseUnit);
		string signerUnit = Path.Combine(root, "usr", "lib", "systemd", "system", "fusecp-certificate-signer.service");
		Directory.CreateDirectory(systemd);
		Directory.CreateDirectory(Path.GetDirectoryName(signerUnit));
		Directory.CreateDirectory(Path.Combine(fuseCp, "certificate-authority"));
		File.WriteAllText(enterpriseUnitFile, "[Service]\nUser=fusecp-enterprise\n");
		File.WriteAllText(signerUnit, "[Service]\n");
		var paths = new LinuxServerCertificateSignerSetupPaths(fuseCp, systemd, signerUnit);
		var commands = new FakeCommandRunner(enterpriseUnitFile);
		byte[] password = RandomNumberGenerator.GetBytes(32);
		try
		{
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.Provision(enterpriseUnit, password, paths, commands));
			Assert.IsFalse(commands.Calls.Any(call => call[0] == "groupadd" || call[0] == "useradd"));
			Assert.IsFalse(File.Exists(Path.Combine(fuseCp, "certificate-signer.conf")));
		}
		finally
		{
			CryptographicOperations.ZeroMemory(password);
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	[SupportedOSPlatform("linux")]
	public void ParseProvisionRequestAcceptsValidContract()
	{
		byte[] password = RandomNumberGenerator.GetBytes(48);
		string request = $"{{\"processUnit\":\"fusecp-enterpriseserver.service\",\"passphraseBase64\":\"{Convert.ToBase64String(password)}\"}}";
		try
		{
			(string processUnit, byte[] parsed) = LinuxServerCertificateSignerSetup.ParseProvisionRequest(request);
			Assert.AreEqual("fusecp-enterpriseserver.service", processUnit);
			CollectionAssert.AreEqual(password, parsed);
			CryptographicOperations.ZeroMemory(parsed);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(password);
		}
	}

	[TestMethod]
	[SupportedOSPlatform("linux")]
	public void ParseProvisionRequestRejectsMalformedRequests()
	{
		byte[] password = RandomNumberGenerator.GetBytes(32);
		string base64 = Convert.ToBase64String(password);
		try
		{
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.ParseProvisionRequest("not json"));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.ParseProvisionRequest(string.Empty));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.ParseProvisionRequest("[1,2]"));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.ParseProvisionRequest(
					$@"{{""processUnit"":""a.service"",""passphraseBase64"":""{base64}"",""extra"":1}}"));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.ParseProvisionRequest(
					$@"{{""processUnit"":""a.service"",""processUnit"":""b.service"",""passphraseBase64"":""{base64}""}}"));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.ParseProvisionRequest("{\"processUnit\":\"a.service\"}"));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.ParseProvisionRequest($"{{\"passphraseBase64\":\"{base64}\"}}"));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.ParseProvisionRequest(
					"{\"processUnit\":\"a.service\",\"passphraseBase64\":\"not-base64!!\"}"));
			string shortBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.ParseProvisionRequest(
					$@"{{""processUnit"":""a.service"",""passphraseBase64"":""{shortBase64}""}}"));
			string longBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(1025));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSignerSetup.ParseProvisionRequest(
					$@"{{""processUnit"":""a.service"",""passphraseBase64"":""{longBase64}""}}"));
		}
		finally
		{
			CryptographicOperations.ZeroMemory(password);
		}
	}

	[TestMethod]
	[SupportedOSPlatform("linux")]
	public void GuidedSignerStartConfirmedRestartsEnterpriseAndEnablesSigner()
	{
		var commands = new RecordingSystemctl();
		var prompts = new List<string>();
		var output = new List<string>();
		LinuxCertificateSignerSetup.OfferGuidedSignerStart(
			"fusecp-enterpriseserver.service",
			runSystemctl: commands.Run,
			queryActiveState: unit => "active",
			delay: _ => { },
			confirm: prompt =>
			{
				prompts.Add(prompt);
				return true;
			},
			writeLine: message => output.Add(message));

		CollectionAssert.AreEqual(new[]
		{
			"restart fusecp-enterpriseserver.service",
			"enable --now fusecp-certificate-signer.service"
		}, commands.Calls.Select(call => string.Join(" ", call)).ToArray());
		StringAssert.Contains(prompts.Single(), "fusecp-enterpriseserver.service");
		StringAssert.Contains(prompts.Single(), "fusecp-certificate-signer.service");
		Assert.IsTrue(output.Any(line => line.StartsWith(
			"Restarted 'fusecp-enterpriseserver.service' and enabled+started 'fusecp-certificate-signer.service'.",
			StringComparison.Ordinal)));
		Assert.IsFalse(output.Any(line => line.Contains("warning", StringComparison.OrdinalIgnoreCase)),
			"No warning is expected when every guided-start step succeeds.");
	}

	[TestMethod]
	[SupportedOSPlatform("linux")]
	public void GuidedSignerStartDeclinedLeavesServicesUntouched()
	{
		var commands = new RecordingSystemctl();
		var output = new List<string>();
		LinuxCertificateSignerSetup.OfferGuidedSignerStart(
			"fusecp-enterpriseserver.service",
			runSystemctl: commands.Run,
			queryActiveState: unit => throw new InvalidOperationException("Declined guidance must not poll units."),
			delay: _ => { },
			confirm: _ => false,
			writeLine: message => output.Add(message));

		Assert.AreEqual(0, commands.Calls.Count);
		string transcript = string.Join(Environment.NewLine, output);
		StringAssert.Contains(transcript, "systemctl restart fusecp-enterpriseserver.service");
		StringAssert.Contains(transcript, "systemctl enable --now fusecp-certificate-signer.service");
	}

	[TestMethod]
	[SupportedOSPlatform("linux")]
	public void GuidedSignerStartRestartFailureDoesNotBlockSignerStart()
	{
		var commands = new RecordingSystemctl();
		commands.Failures["restart fusecp-enterpriseserver.service"] =
			new InvalidOperationException("transaction was not allowed");
		var output = new List<string>();
		LinuxCertificateSignerSetup.OfferGuidedSignerStart(
			"fusecp-enterpriseserver.service",
			runSystemctl: commands.Run,
			queryActiveState: unit => "active",
			delay: _ => { },
			confirm: _ => true,
			writeLine: message => output.Add(message));

		CollectionAssert.Contains(commands.Calls.Select(call => string.Join(" ", call)).ToArray(),
			"enable --now fusecp-certificate-signer.service");
		string transcript = string.Join(Environment.NewLine, output);
		StringAssert.Contains(transcript, "warning: restarting 'fusecp-enterpriseserver.service' failed");
		StringAssert.Contains(transcript,
			"The signer 'fusecp-certificate-signer.service' is enabled and running, but 'fusecp-enterpriseserver.service' still needs the restart above to use it.");
		Assert.IsFalse(output.Any(line => line.StartsWith("Restarted ", StringComparison.Ordinal)),
			"A failed Enterprise restart must not be reported as success.");
	}

	[TestMethod]
	[SupportedOSPlatform("linux")]
	public void GuidedSignerStartWarnsWhenSignerDoesNotBecomeActive()
	{
		var commands = new RecordingSystemctl();
		var output = new List<string>();
		LinuxCertificateSignerSetup.OfferGuidedSignerStart(
			"fusecp-enterpriseserver.service",
			runSystemctl: commands.Run,
			queryActiveState: unit => unit == "fusecp-certificate-signer.service" ? "failed" : "active",
			delay: _ => { },
			confirm: _ => true,
			writeLine: message => output.Add(message));

		string transcript = string.Join(Environment.NewLine, output);
		StringAssert.Contains(transcript,
			"warning: 'fusecp-certificate-signer.service' did not stay running after start; inspect with: journalctl -u fusecp-certificate-signer.service -n 50");
		Assert.IsFalse(output.Any(line => line.Contains("enabled+started", StringComparison.Ordinal)),
			"A dead unit must never be reported as started.");
	}

	private sealed class RecordingSystemctl
	{
		internal List<string[]> Calls { get; } = new();
		internal Dictionary<string, Exception> Failures { get; } = new(StringComparer.Ordinal);

		internal string Run(string[] arguments)
		{
			Calls.Add(arguments);
			if (Failures.TryGetValue(string.Join(" ", arguments), out Exception failure))
				throw failure;
			return string.Empty;
		}
	}

	private static string CreateFixture()
	{
		string root = Path.Combine(Path.GetTempPath(), $"fusecp-signer-setup-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		return root;
	}

	private static bool ContainsBytes(byte[] source, byte[] value)
	{
		if (value.Length == 0 || source.Length < value.Length)
			return false;
		for (int start = 0; start <= source.Length - value.Length; start++)
		{
			if (source.AsSpan(start, value.Length).SequenceEqual(value))
				return true;
		}
		return false;
	}

	private sealed class FakeCommandRunner : ILinuxServerCertificateSignerSetupCommandRunner
	{
		private readonly string _enterpriseUnitFile;
		private readonly LinuxServerCertificateSignerSetupCommandRunner _systemCommands = new();
		private byte[] _passwordCredential;

		internal FakeCommandRunner(string enterpriseUnitFile) => _enterpriseUnitFile = enterpriseUnitFile;

		internal List<string[]> Calls { get; } = new();

		public LinuxServerCertificateSignerSetupCommandResult Run(
			string executable, byte[] standardInput, params string[] arguments)
		{
			Calls.Add(new[] { executable }.Concat(arguments).ToArray());
			if (executable == "stat")
				return _systemCommands.Run(executable, standardInput, arguments);
			if (executable == "systemd-creds" && arguments.Length == 1 && arguments[0] == "--version")
				return Success("systemd 255");
			if (executable == "systemd-creds" && arguments.Contains("encrypt"))
			{
				_passwordCredential = (byte[])standardInput.Clone();
				File.WriteAllBytes(arguments[^1], RandomNumberGenerator.GetBytes(48));
				return Success();
			}
			if (executable == "systemd-creds" && arguments.Contains("decrypt"))
				return new LinuxServerCertificateSignerSetupCommandResult(
					0, (byte[])_passwordCredential.Clone(), string.Empty);
			if (executable == "systemctl" && arguments.Contains("--property=LoadState"))
				return Success("loaded");
			if (executable == "systemctl" && arguments.Contains("--property=FragmentPath"))
				return Success(_enterpriseUnitFile);
			if (executable == "systemctl" && arguments.Contains("--property=User"))
				return Success("fusecp-enterprise");
			if (executable == "id" && arguments.Contains("fusecp-enterprise"))
				return Success("1001");
			if (executable == "id" && arguments.Contains("fusecp-certificate-signer"))
				return Success("1002");
			if (executable == "getent")
				return new LinuxServerCertificateSignerSetupCommandResult(2, Array.Empty<byte>(), string.Empty);
			return Success();
		}

		private static LinuxServerCertificateSignerSetupCommandResult Success(string output = "") =>
			new(0, System.Text.Encoding.UTF8.GetBytes(output), string.Empty);
	}
}
