// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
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
}