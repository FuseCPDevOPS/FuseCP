// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Linq;
using FuseCP.EnterpriseServer.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class FreshSqlServerInstallTests
{
	[TestMethod]
	[TestCategory("SqlServerIntegration")]
	public void FreshInstallAppliesTheCompleteMigrationChain()
	{
		var nativeConnectionString = Environment.GetEnvironmentVariable("FUSECP_TEST_SQLSERVER_CONNECTION");
		if (string.IsNullOrWhiteSpace(nativeConnectionString))
			Assert.Inconclusive("Set FUSECP_TEST_SQLSERVER_CONNECTION to a disposable SQL Server master connection string to run this integration test.");

		var databaseName = "FuseCPInstallerTest_" + Guid.NewGuid().ToString("N");
		var created = false;
		try
		{
			DatabaseUtils.InstallFreshDatabase(
				"DbType=SqlServer;" + nativeConnectionString, databaseName, "", "",
				null, null, null, "", false, () => created = true, null);

			var databaseConnectionString = new SqlConnectionStringBuilder(nativeConnectionString)
			{
				InitialCatalog = databaseName
			}.ConnectionString;
			using var context = new SqlServerDbContext(databaseConnectionString, true);
			CollectionAssert.AreEqual(
				context.Database.GetMigrations().ToArray(),
				context.Database.GetAppliedMigrations().ToArray());

			using var connection = new SqlConnection(databaseConnectionString);
			connection.Open();
			using var command = connection.CreateCommand();
			command.CommandText = "SELECT CASE WHEN OBJECT_ID(N'[dbo].[WebAuthnCredentials]', N'U') IS NULL THEN 0 ELSE 1 END";
			Assert.AreEqual(1, Convert.ToInt32(command.ExecuteScalar()));
			command.CommandText = "SELECT dbo.CalculatePackageBandwidth(-1)";
			Assert.AreEqual(0, Convert.ToInt32(command.ExecuteScalar()));
		}
		finally
		{
			if (created)
			{
				using var connection = new SqlConnection(nativeConnectionString);
				connection.Open();
				using var command = connection.CreateCommand();
				command.CommandText = $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];";
				command.ExecuteNonQuery();
			}
		}
	}
}
