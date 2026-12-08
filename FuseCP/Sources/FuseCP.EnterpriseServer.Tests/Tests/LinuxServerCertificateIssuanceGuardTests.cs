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
using FuseCP.Providers.OS;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ServerEntity = FuseCP.EnterpriseServer.Data.Entities.Server;

namespace FuseCP.Tests
{
	[TestClass]
	public class LinuxServerCertificateIssuanceGuardTests
	{
		[TestMethod]
		[DoNotParallelize]
		public void LinuxIssuancePassesPlatformGuardBeforeRequiringAnOsService()
		{
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			string path = Path.Combine(Path.GetTempPath(), $"FuseCP-TestLinuxIssuance-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			try
			{
				int serverId;
				int windowsServerId;
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
					var server = new ServerEntity
					{
						ServerName = "Linux issuance test",
						ServerUrl = "https://server.example.test:9003/",
						OSPlatform = OSPlatform.Linux,
						CertificateFingerprint = new string('A', 64)
					};
					var windowsServer = new ServerEntity
					{
						ServerName = "Windows issuance test",
						ServerUrl = "https://windows.example.test:9003/",
						OSPlatform = OSPlatform.Windows,
						CertificateFingerprint = new string('B', 64)
					};
					database.Set<ServerEntity>().AddRange(server, windowsServer);
					database.SaveChanges();
					serverId = server.ServerId;
					windowsServerId = windowsServer.ServerId;
				}
				new SecurityContext().SetThreadPrincipal(new UserInfo
				{
					UserId = 7, Role = UserRole.Administrator, Status = UserStatus.Active
				});
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);
				InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(
					() => controller.IssueServerCertificate(serverId));
				StringAssert.Contains(error.Message, "no registered operating-system service");
				InvalidOperationException windowsError = Assert.ThrowsExactly<InvalidOperationException>(
					() => controller.IssueServerCertificate(windowsServerId));
				StringAssert.Contains(windowsError.Message, "no registered operating-system service");
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}
	}
}
