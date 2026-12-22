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
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxCertificateSignerSetupTests
{
	private const string ExpectedAlphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKMNPQRSTUVWXYZ23456789";

	[TestMethod]
	[SupportedOSPlatform("linux")]
	public void GeneratePassphraseProducesPrintableAlphanumericWithinBounds()
	{
		byte[] passphrase = LinuxCertificateSignerSetup.GeneratePassphrase();
		try
		{
			string text = Encoding.UTF8.GetString(passphrase);
			Assert.IsFalse(Regex.IsMatch(text, @"[^a-zA-Z0-9]"));
			Assert.AreEqual(64, text.Length);
			Assert.IsTrue(text.All(character => ExpectedAlphabet.Contains(character)));
			Assert.IsTrue(passphrase.Length >= 32 && passphrase.Length <= 1024,
				"The generated passphrase must satisfy the provisioning length bounds.");
		}
		finally
		{
			CryptographicOperations.ZeroMemory(passphrase);
		}
	}

	[TestMethod]
	[SupportedOSPlatform("linux")]
	public void GeneratePassphraseIsRandomized()
	{
		byte[] first = LinuxCertificateSignerSetup.GeneratePassphrase();
		byte[] second = LinuxCertificateSignerSetup.GeneratePassphrase();
		try
		{
			Assert.IsFalse(CryptographicOperations.FixedTimeEquals(first, second));
		}
		finally
		{
			CryptographicOperations.ZeroMemory(first);
			CryptographicOperations.ZeroMemory(second);
		}
	}

	[TestMethod]
	public void SignerServiceAssetsInPlaceRequireUnitAndManagedSetupCommand()
	{
		string root = Path.Combine(Path.GetTempPath(), $"fusecp-signer-assets-{Guid.NewGuid():N}");
		try
		{
			string unitDirectory = Path.Combine(root, "units");
			string commandPath = Path.Combine(root, "sbin", "fusecp-certificate-signer-setup");
			string unitPath = LinuxEnterpriseCertificateSignerService.UnitPath(unitDirectory);

			Assert.IsFalse(LinuxEnterpriseCertificateSignerService.AreSignerServiceAssetsInPlace(unitDirectory, commandPath),
				"A missing signer unit means the assets are not in place.");

			Directory.CreateDirectory(unitDirectory);
			Directory.CreateDirectory(Path.GetDirectoryName(commandPath));
			File.WriteAllText(unitPath, "# Managed by the FuseCP Enterprise installer.\n[Unit]\n");

			Assert.IsFalse(LinuxEnterpriseCertificateSignerService.AreSignerServiceAssetsInPlace(unitDirectory, commandPath),
				"A missing setup command means the assets are not in place.");

			File.WriteAllText(commandPath, LinuxEnterpriseCertificateSignerService.PackageSetupCommandStub);
			Assert.IsFalse(LinuxEnterpriseCertificateSignerService.AreSignerServiceAssetsInPlace(unitDirectory, commandPath),
				"The package bootstrap stub still needs replacement by the managed command.");

			File.WriteAllText(commandPath, "#!/bin/sh\nexit 1\n");
			Assert.IsFalse(LinuxEnterpriseCertificateSignerService.AreSignerServiceAssetsInPlace(unitDirectory, commandPath),
				"A foreign setup command means the assets are not in place.");

			File.WriteAllText(commandPath,
				"#!/bin/sh\nset -eu\n# Managed by the FuseCP Enterprise installer.\nexec dotnet signer --linux-certificate-signer-setup\n");
			Assert.IsTrue(LinuxEnterpriseCertificateSignerService.AreSignerServiceAssetsInPlace(unitDirectory, commandPath),
				"A unit plus a marker-managed setup command is in place.");
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}
}