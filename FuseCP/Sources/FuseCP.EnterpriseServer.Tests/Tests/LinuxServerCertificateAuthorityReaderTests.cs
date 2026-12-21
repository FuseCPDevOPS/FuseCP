// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using FuseCP.EnterpriseServer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	[TestClass]
	public class LinuxServerCertificateAuthorityReaderTests
	{
		private static readonly Type ReaderType = typeof(LinuxServerCertificateSignerConfiguration).Assembly.GetType(
			"FuseCP.EnterpriseServer.LinuxServerCertificateAuthorityReader", throwOnError: true);

		[TestMethod]
		[DoNotParallelize]
		public void LoadRequiredConfigurationReturnsTheProvisionedSettings()
		{
			WithSettings("1234", new string('a', 40), () =>
			{
				LinuxServerCertificateSignerConfiguration configuration = LoadRequiredConfiguration();
				Assert.AreEqual(1234u, configuration.SignerUid);
				Assert.AreEqual(new string('A', 40), configuration.AuthorityThumbprint);
			});
		}

		[TestMethod]
		[DoNotParallelize]
		public void LoadRequiredConfigurationThrowsTheMarkedNotProvisionedException()
		{
			WithSettings(null, null, () =>
				Assert.ThrowsExactly<ServerCertificateAuthorityNotProvisionedException>(LoadRequiredConfiguration));
			WithSettings("not-a-uid", new string('a', 40), () =>
				Assert.ThrowsExactly<ServerCertificateAuthorityNotProvisionedException>(LoadRequiredConfiguration));
			WithSettings("1234", "not-a-thumbprint", () =>
				Assert.ThrowsExactly<ServerCertificateAuthorityNotProvisionedException>(LoadRequiredConfiguration));
		}

		[TestMethod]
		[DoNotParallelize]
		public void NotProvisionedExceptionCarriesTheStableMarkerAndActionableText()
		{
			WithSettings(null, null, () =>
			{
				ServerCertificateAuthorityNotProvisionedException exception =
					Assert.ThrowsExactly<ServerCertificateAuthorityNotProvisionedException>(LoadRequiredConfiguration);
				StringAssert.StartsWith(exception.Message, ServerCertificateAuthorityErrorMarkers.NotProvisioned);
				StringAssert.Contains(exception.Message, "certificate signer setup");
				Assert.IsInstanceOfType(exception.InnerException, typeof(InvalidOperationException));
			});
		}

		private static LinuxServerCertificateSignerConfiguration LoadRequiredConfiguration()
		{
			MethodInfo load = ReaderType.GetMethod("LoadRequiredConfiguration", BindingFlags.Static | BindingFlags.NonPublic);
			try
			{
				return (LinuxServerCertificateSignerConfiguration)load.Invoke(null, Array.Empty<object>());
			}
			catch (TargetInvocationException exception) when (exception.InnerException != null)
			{
				ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
				throw;
			}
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