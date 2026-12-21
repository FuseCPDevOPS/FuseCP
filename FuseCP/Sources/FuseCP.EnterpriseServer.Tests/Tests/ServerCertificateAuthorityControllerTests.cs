// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Security.Principal;
using System.Threading;
using FuseCP.EnterpriseServer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerCertificateAuthorityControllerTests
	{
		[TestMethod]
		[DoNotParallelize]
		public void LinuxBranchWithoutSignerConfigurationThrowsTheMarkedNotProvisionedException()
		{
			if (!OperatingSystem.IsLinux())
			{
				Assert.Inconclusive("The Linux certificate signer configuration path is only exercised on Linux.");
				return;
			}

			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			string previousUid = Environment.GetEnvironmentVariable(
				LinuxServerCertificateSignerConfiguration.SignerUidSetting);
			string previousThumbprint = Environment.GetEnvironmentVariable(
				LinuxServerCertificateSignerConfiguration.AuthorityThumbprintSetting);
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-TestCaAuthority-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			try
			{
				Environment.SetEnvironmentVariable(
					LinuxServerCertificateSignerConfiguration.SignerUidSetting, null);
				Environment.SetEnvironmentVariable(
					LinuxServerCertificateSignerConfiguration.AuthorityThumbprintSetting, null);
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
				}
				new SecurityContext().SetThreadPrincipal(new UserInfo
				{
					UserId = 7, Role = UserRole.Administrator, Status = UserStatus.Active
				});
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);
				ServerCertificateAuthorityNotProvisionedException error = Assert.ThrowsExactly<ServerCertificateAuthorityNotProvisionedException>(
					() => controller.GetServerCertificateAuthority());
				StringAssert.StartsWith(error.Message, ServerCertificateAuthorityErrorMarkers.NotProvisioned);
			}
			finally
			{
				Environment.SetEnvironmentVariable(
					LinuxServerCertificateSignerConfiguration.SignerUidSetting, previousUid);
				Environment.SetEnvironmentVariable(
					LinuxServerCertificateSignerConfiguration.AuthorityThumbprintSetting, previousThumbprint);
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}
	}
}