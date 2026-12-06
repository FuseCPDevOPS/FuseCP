// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using FuseCP.EnterpriseServer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	[TestClass]
	public class LinuxServerCertificateSignerConfigurationTests
	{
		[TestMethod]
		[DoNotParallelize]
		public void LinuxSignerRequiresExplicitIndependentUidAndAuthorityPin()
		{
			WithSettings("1234", new string('a', 40), () =>
			{
				LinuxServerCertificateSignerConfiguration configuration =
					LinuxServerCertificateSignerConfiguration.LoadFromEnvironment();
				Assert.AreEqual(1234u, configuration.SignerUid);
				Assert.AreEqual(new string('A', 40), configuration.AuthorityThumbprint);
			});
		}

		[TestMethod]
		[DoNotParallelize]
		[DataRow(null, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
		[DataRow("", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
		[DataRow("0", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
		[DataRow("-1", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
		[DataRow("1234", null)]
		[DataRow("1234", "")]
		[DataRow("1234", "not-a-thumbprint")]
		[DataRow("1234", "012345678901234567890123456789012345678g")]
		[DataRow("1234", "012345678901234567890123456789012345678901")]
		public void MissingOrInvalidLinuxSignerSettingsFailClosed(string signerUid, string authorityThumbprint)
		{
			WithSettings(signerUid, authorityThumbprint, () =>
				Assert.ThrowsExactly<InvalidOperationException>(
					() => LinuxServerCertificateSignerConfiguration.LoadFromEnvironment()));
		}

		private static void WithSettings(string signerUid, string authorityThumbprint, Action action)
		{
			string previousUid = Environment.GetEnvironmentVariable(
				LinuxServerCertificateSignerConfiguration.SignerUidSetting);
			string previousThumbprint = Environment.GetEnvironmentVariable(
				LinuxServerCertificateSignerConfiguration.AuthorityThumbprintSetting);
			try
			{
				Environment.SetEnvironmentVariable(
					LinuxServerCertificateSignerConfiguration.SignerUidSetting, signerUid);
				Environment.SetEnvironmentVariable(
					LinuxServerCertificateSignerConfiguration.AuthorityThumbprintSetting, authorityThumbprint);
				action();
			}
			finally
			{
				Environment.SetEnvironmentVariable(
					LinuxServerCertificateSignerConfiguration.SignerUidSetting, previousUid);
				Environment.SetEnvironmentVariable(
					LinuxServerCertificateSignerConfiguration.AuthorityThumbprintSetting, previousThumbprint);
			}
		}
	}
}
