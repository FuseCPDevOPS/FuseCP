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
using FuseCP.EnterpriseServer.Data;
using FuseCP.UniversalInstaller;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class EnterpriseDatabaseRollbackTests
{
	private sealed class RecordingLog : LogWriter
	{
		public List<string> Lines { get; } = new();
		public override void WriteLine(string message = null) => Lines.Add(message ?? "");
	}

	private sealed class TestInstaller : WindowsInstaller
	{
		public readonly List<string> Removed = new();
		public readonly RecordingLog RecordingLog = new();
		public Action<Action, Action> Create { get; set; }
		public override LogWriter Log => RecordingLog;
		protected override bool CheckDatabaseInstallConnection(string connectionString) => true;
		protected override void CreateFreshDatabase(string connectionString, string database, string user, string password,
			Action onDatabaseCreated, Action onSqlServerLoginCreated) => Create(onDatabaseCreated, onSqlServerLoginCreated);
		protected override void SetFreshDatabaseAdminPassword(string connectionString, string database, string password) { }
		protected override void DeleteCreatedDatabase(string connectionString, string database) => Removed.Add("database");
		protected override void DeleteCreatedSqlServerLogin(string connectionString, string user) => Removed.Add("login");
	}

	private static TestInstaller NewInstaller(Action<Action, Action> create)
	{
		var installer = new TestInstaller { Create = create };
		installer.Settings.EnterpriseServer.DbInstallConnectionString = "DbType=SqlServer;Password=test-connection-secret";
		installer.Settings.EnterpriseServer.DatabaseName = "disposable";
		installer.Settings.EnterpriseServer.DatabaseUser = "disposable_user";
		installer.Settings.EnterpriseServer.DatabasePassword = "test-login-secret";
		installer.Settings.EnterpriseServer.ServerAdminPassword = "test-admin-secret";
		installer.Settings.EnterpriseServer.CryptoKey = "test-cryptographic-key";
		return installer;
	}

	[TestMethod]
	public void ExistingDatabaseFailureDoesNotDeleteAnythingOrLogCredentials()
	{
		var installer = NewInstaller((database, login) => throw new InvalidOperationException("Database already exists."));
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.InstallDatabase());
		Assert.AreEqual(0, installer.Removed.Count);
		var log = string.Join("\n", installer.RecordingLog.Lines);
		Assert.IsFalse(log.Contains("test-connection-secret", StringComparison.Ordinal));
		Assert.IsFalse(log.Contains("test-login-secret", StringComparison.Ordinal));
	}

	[TestMethod]
	public void FailureAfterDatabaseCreationDeletesOnlyTheCreatedDatabase()
	{
		var installer = NewInstaller((database, login) =>
		{
			database();
			throw new InvalidOperationException("Login already exists.");
		});
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.InstallDatabase());
		CollectionAssert.AreEqual(new[] { "database" }, installer.Removed);
	}

	[TestMethod]
	public void LaterFailureDeletesConfirmedDatabaseAndLoginInOrder()
	{
		var installer = NewInstaller((database, login) => { database(); login(); });
		installer.InstallDatabase();
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			installer.Transaction(() => throw new InvalidOperationException("Later installation failed.")).WithRollback());
		CollectionAssert.AreEqual(new[] { "database", "login" }, installer.Removed);
	}

	[TestMethod]
	public void FailureAfterLoginCreationDeletesBothConfirmedResources()
	{
		var installer = NewInstaller((database, login) =>
		{
			database();
			login();
			throw new InvalidOperationException("Database user setup failed.");
		});
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.InstallDatabase());
		CollectionAssert.AreEqual(new[] { "database", "login" }, installer.Removed);
	}

	[TestMethod]
	public void MissingInstallationScriptFailsInsteadOfReportingSuccess()
	{
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			DatabaseUtils.InstallFreshDatabase("DbType=Unknown", "disposable", "user", "password"));
	}

	[TestMethod]
	public void CombinedMigrationSqlResourceRemainsReadable()
	{
		using var stream = DatabaseUtils.InstallScriptStream(@"!\.SqlServer\.v2\.0\.0\.StoredProcedures\..*\.sql$");
		using var reader = new StreamReader(stream);
		var script = reader.ReadToEnd();
		StringAssert.Contains(script, "GetThemes");
		StringAssert.Contains(script, "GetUserById");
	}

	[TestMethod]
	public void SqlServerInstallScriptMustRecordAContiguousMigrationPrefix()
	{
		const string script = "INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])\nVALUES (N'first', N'9.0.9');";
		Assert.AreEqual("first", DatabaseUtils.ValidateSqlServerInstallScriptMigrationPrefix(script, new[] { "first", "second" }));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			DatabaseUtils.ValidateSqlServerInstallScriptMigrationPrefix(script, new[] { "second", "first" }));
	}

	[TestMethod]
	public void EmbeddedSqlServerScriptIsAContiguousPrefixOfTheCurrentMigrationChain()
	{
		using var context = new SqlServerDbContext(
			"DbType=SqlServer;Server=invalid.example.test;Initial Catalog=master;User ID=synthetic;Password=synthetic", true);
		var migrations = context.Database.GetMigrations().ToArray();
		var lastBaselineMigration = DatabaseUtils.ValidateSqlServerInstallScriptMigrationPrefix(
			DatabaseUtils.InstallScriptSqlServer(), migrations);
		Assert.IsTrue(Array.IndexOf(migrations, lastBaselineMigration) >= 0);
	}

	[TestMethod]
	public void OlderSqlServerMigrationPrefixProducesPendingMigrationScript()
	{
		using var context = new SqlServerDbContext(
			"DbType=SqlServer;Server=invalid.example.test;Initial Catalog=master;User ID=synthetic;Password=synthetic", true);
		var migrations = context.Database.GetMigrations().ToArray();
		var webAuthnIndex = Array.IndexOf(migrations, "20261007142730_AddWebAuthnCredentials");
		Assert.IsTrue(webAuthnIndex > 0);
		var baselineScript = string.Join("\n", migrations.Take(webAuthnIndex).Select(migration =>
			$"INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES (N'{migration}', N'10.0.0');"));
		var lastBaselineMigration = DatabaseUtils.ValidateSqlServerInstallScriptMigrationPrefix(baselineScript, migrations);
		var pendingMigrationScript = context.GetService<IMigrator>().GenerateScript(lastBaselineMigration);
		StringAssert.Contains(pendingMigrationScript, "CREATE TABLE [WebAuthnCredentials]");
	}
}
