// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Text;
using FuseCP.EnterpriseServer.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public sealed class DatabaseUtilsScriptTests
{
	[TestMethod]
	public void ReadNextStatementKeepsSqliteTriggerBodyTogether()
	{
		const string sql = """
			CREATE TABLE sample (Id INTEGER PRIMARY KEY);
			CREATE TRIGGER sample_after_insert
			AFTER INSERT ON sample
			BEGIN
				UPDATE sample SET Id = NEW.Id WHERE Id = NEW.Id;
				INSERT INTO sample (Id) VALUES (NEW.Id + 1);
			END;
			INSERT INTO sample (Id) VALUES (2);
			""";

		using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sql));
		using var script = new DatabaseUtils.Script(stream, "DbType=Sqlite;Data Source=:memory:");

		Assert.AreEqual(3, script.StatementCount);
		Assert.IsNotNull(script.ReadNextStatement());

		var trigger = script.ReadNextStatement();
		Assert.IsNotNull(trigger);
		Assert.IsTrue(trigger.Contains("UPDATE sample", StringComparison.Ordinal));
		Assert.IsTrue(trigger.Contains("INSERT INTO sample", StringComparison.Ordinal));
		Assert.IsTrue(trigger.TrimEnd().EndsWith("END;", StringComparison.Ordinal));

		Assert.AreEqual("INSERT INTO sample (Id) VALUES (2);", script.ReadNextStatement()?.Trim());
		Assert.IsNull(script.ReadNextStatement());
	}

	[TestMethod]
	public void RunSqliteFreshInstallScriptCreatesTriggers()
	{
		var databasePath = Path.Combine(Path.GetTempPath(), $"fusecp-sqlite-install-{Guid.NewGuid():N}.db");
		var connectionString = $"DbType=Sqlite;Data Source={databasePath};Pooling=False";

		try
		{
			using var stream = new MemoryStream(Encoding.UTF8.GetBytes(DatabaseUtils.InstallScriptSqlite()));
			using var script = new DatabaseUtils.Script(stream, connectionString);
			DatabaseUtils.RunSqlScript(connectionString, script, script.StatementCount);

			var trigger = DatabaseUtils.ExecuteQuery(connectionString,
				"SELECT COUNT(*) AS Count FROM sqlite_master WHERE type = 'trigger' AND name = 'TR_ServerCertificate_Servers_Insert'");
			Assert.AreEqual(1, Convert.ToInt32(trigger.Tables[0].Rows[0]["Count"]));
		}
		finally
		{
			if (File.Exists(databasePath)) File.Delete(databasePath);
		}
	}
}
