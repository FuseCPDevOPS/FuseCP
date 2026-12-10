// Copyright (C) 2025 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Reflection;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Linq.Dynamic;
using System.Linq.Dynamic.Core;
#if NETFRAMEWORK
using System.Data.Entity;
#else
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
#endif
using FuseCP.EnterpriseServer.Code;
using FuseCP.EnterpriseServer;
using FuseCP.EnterpriseServer.Data;
using FuseCP.EnterpriseServer.Data.Entities;


namespace FuseCP.Tests
{
	[TestClass]
	public class Database
	{
		static void RequireSqlServer(DbType dbtype)
		{
			if (dbtype == DbType.SqlServer && !EnterpriseServer.IsLocalDbAvailable)
			{
				Assert.Inconclusive($"SqlServer test requires SqlLocalDB, which is unavailable: {EnterpriseServer.LocalDbUnavailableReason}");
			}
		}

		public string ConnectionString(DbType dbtype) => EnterpriseServer.ConnectionString(dbtype);

#if !NETFRAMEWORK
		[TestMethod]
		public void SqlServerMigrationSnapshotMatchesSeededModel()
		{
			const string connectionString = "Server=localhost;Database=master;Integrated Security=true;TrustServerCertificate=true";
			using var unseeded = new SqlServerDbContext(connectionString);
			var unseededModel = unseeded.Model;
			using var db = new SqlServerDbContext(connectionString, true);
			Assert.AreNotSame(unseededModel, db.Model);
			Assert.IsFalse(unseeded.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(AuditLogSource)).GetSeedData().Any());
			Assert.IsTrue(db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(AuditLogSource)).GetSeedData().Any());
			Assert.IsFalse(db.Database.HasPendingModelChanges());
		}

		[TestMethod]
		public void SqliteSeededAndUnseededModelsAreDistinct()
		{
			using var unseeded = new SqliteDbContext("Data Source=:memory:");
			var unseededModel = unseeded.Model;
			using var db = new SqliteDbContext("Data Source=:memory:", true);
			Assert.AreNotSame(unseededModel, db.Model);
			Assert.IsFalse(unseeded.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(AuditLogSource)).GetSeedData().Any());
			Assert.IsTrue(db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(AuditLogSource)).GetSeedData().Any());
			Assert.IsFalse(db.Database.HasPendingModelChanges());
		}
#endif

		[TestMethod]
		[DataRow(DbType.SqlServer)]
		[DataRow(DbType.Sqlite)]
		public void TestDbAccess(DbType dbtype)
		{
			RequireSqlServer(dbtype);
			using (var db = new FuseCP.EnterpriseServer.Data.DbContext(ConnectionString(dbtype)))
			{
				var providers = db.Providers.ToArray();
				Assert.IsNotEmpty(providers);
			}
		}

		[TestMethod]
		[DataRow(DbType.SqlServer)]
		[DataRow(DbType.Sqlite)]
		public void TestDynamicLike(DbType dbtype)
		{
			RequireSqlServer(dbtype);
			using (var db = new FuseCP.EnterpriseServer.Data.DbContext(ConnectionString(dbtype)))
			{
				var columnName = "ProviderName";
				var columnValue = "%S";
#if NETFRAMEWORK
				var providersStatic = db.Providers.Where(p => DbFunctions.Like(p.ProviderName, columnValue));
#else
				var providersStatic = db.Providers.Where(p => EF.Functions.Like(p.ProviderName, columnValue));
#endif
				var providersDynamic = db.Providers.Where(DynamicFunctions.ColumnLike(db.Providers, columnName, columnValue));
				var nstatic = providersStatic.Count();
				var ndynamic = providersDynamic.Count();
				Assert.AreEqual(nstatic, ndynamic);
			}
		}

		[TestMethod]
		[DataRow(DbType.SqlServer)]
		[DataRow(DbType.Sqlite)]
		public void TestGetSearchObjectEF(DbType dbtype)
		{
			RequireSqlServer(dbtype);
			using (var db = new DataProvider(ConnectionString(dbtype)))
			{
				db.AlwaysUseEntityFramework = true;
				db.GetSearchObject(1, 1, null, "%test%", 0, 0, "", 0, 15, null, null, false, true);
			}
		}

		[TestMethod]
		[DataRow(DbType.SqlServer, true, "%test%")]
		[DataRow(DbType.SqlServer, false, "%")]
		[DataRow(DbType.Sqlite, true, "%test%")]
		public void TestGetSearchObjectStoredProcedure(DbType dbtype, bool onlyFind, string filter)
		{
			RequireSqlServer(dbtype);
			using (var db = new DataProvider(ConnectionString(dbtype)))
			{
				db.AlwaysUseEntityFramework = false;
				var result = db.GetSearchObject(1, 1, null, filter, 0, 0, "", 0, 15, null, null, false, onlyFind);
				if (dbtype == DbType.SqlServer)
					Assert.AreEqual(3, result.Tables.Count);
			}
		}

	}
}
