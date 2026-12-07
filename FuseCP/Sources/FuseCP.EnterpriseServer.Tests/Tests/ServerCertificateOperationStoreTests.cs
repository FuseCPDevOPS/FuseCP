// Copyright (C) 2026 FuseCP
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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.EnterpriseServer;
using FuseCP.EnterpriseServer.Data;
using FuseCP.EnterpriseServer.Data.Entities;
using FuseCP.Providers.OS;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;
using ServerEntity = FuseCP.EnterpriseServer.Data.Entities.Server;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerCertificateOperationStoreTests
	{
		private static readonly HashSet<string> InitializedTestDatabases = new(StringComparer.OrdinalIgnoreCase);
		private static readonly object TestDatabaseInitializationLock = new();

		[TestMethod]
		public void SqlServerServerWritesDisableOutputClauseForDatabaseTriggers()
		{
			using var database = new SqlServerDbContext(
				"Server=(localdb)\\MSSQLLocalDB;Initial Catalog=FuseCP-Test;Integrated Security=true;TrustServerCertificate=true");
			var server = database.Model.FindEntityType(typeof(ServerEntity));

			Assert.IsNotNull(server);
			Assert.AreEqual(false, server.FindAnnotation("SqlServer:UseSqlOutputClause")?.Value);
		}

		[TestMethod]
		[DataRow("update-server")]
		[DataRow("delete-server")]
		[DataRow("add-service")]
		[DataRow("update-service")]
		[DataRow("replace-provider")]
		[DataRow("delete-service")]
		[DataRow("service-properties")]
		public void ConfigurationWritersRejectPendingCertificateOperation(string writer)
		{
			string path = NewDatabasePath();
			try
			{
				int serviceId = InitializeConfigurationDatabase(path);
				Guid owner = Guid.NewGuid();
				using (DataContext setup = Open(path))
				{
					setup.Set<ServerCertificateOperation>().Add(new ServerCertificateOperation
					{
						ServerId = 9, OperationId = owner, Kind = "Identified:Activation", StartedUtc = DateTime.UtcNow
					});
					setup.SaveChanges();
				}
				using var provider = OpenProvider(path);
				Assert.ThrowsExactly<InvalidOperationException>(() => ApplyConfigurationWrite(provider, serviceId, writer));
				using DataContext verify = Open(path);
				Assert.AreEqual(owner, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
				Assert.AreEqual("Test server", verify.Set<ServerEntity>().AsNoTracking().Single().ServerName);
				Assert.AreEqual("Test service", verify.Set<Service>().AsNoTracking().Single().ServiceName);
				Assert.AreEqual(0, verify.Set<ServiceProperty>().Count());
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("Identified:Preflight")]
		[DataRow("Identified:Enabling")]
		[DataRow("Identified:PreRecover")]
		[DataRow("Identified:Rollback")]
		[DataRow("Activation")]
		[DataRow("Unknown")]
		public void ConfigurationGuardFailsClosedForEveryPendingOwner(string kind)
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			EnsureConfigurationStates(database, 9, 10);
			database.Set<ServerCertificateOperation>().Add(new ServerCertificateOperation
			{
				ServerId = 9, OperationId = Guid.NewGuid(), Kind = kind, StartedUtc = DateTime.UtcNow
			});
			database.SaveChanges();
			database.Context.ChangeTracker.Clear();
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.BeginConfigurationWrite(database, 9));
			using var unrelated = ServerCertificateOperationStore.BeginConfigurationWrite(database, 10);
			unrelated.Commit();
			Assert.AreEqual(kind, database.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
		}

		[TestMethod]
		public void SqliteDatabaseTriggersTrackAndRejectDirectConfigurationWrites()
		{
			string path = NewDatabasePath();
			try
			{
				int serviceId = InitializeConfigurationDatabase(path);
				using DataContext database = Open(path);

				Guid identity = ReadConfigurationIdentity(database);
				database.Context.Database.ExecuteSqlRaw(
					"UPDATE \"Servers\" SET \"ServerName\" = 'Direct server update' WHERE \"ServerID\" = 9");
				identity = AssertConfigurationIdentityChanged(database, identity);

				database.Context.Database.ExecuteSqlRaw(
					"UPDATE \"Services\" SET \"ServiceName\" = 'Direct service update' WHERE \"ServiceID\" = {0}", serviceId);
				identity = AssertConfigurationIdentityChanged(database, identity);

				database.Context.Database.ExecuteSqlRaw(
					"INSERT INTO \"ServiceProperties\" (\"ServiceID\", \"PropertyName\", \"PropertyValue\") " +
					"VALUES ({0}, 'Direct', 'value')", serviceId);
				identity = AssertConfigurationIdentityChanged(database, identity);

				database.Context.Database.ExecuteSqlRaw(
					"INSERT INTO \"ServiceDefaultProperties\" (\"ProviderID\", \"PropertyName\", \"PropertyValue\") " +
					"VALUES (1, 'Direct', 'value')");
				identity = AssertConfigurationIdentityChanged(database, identity);

				database.Context.Database.ExecuteSqlRaw(
					"UPDATE \"Providers\" SET \"DisplayName\" = 'Direct provider update' WHERE \"ProviderID\" = 1");
				identity = AssertConfigurationIdentityChanged(database, identity);

				database.Context.Database.ExecuteSqlRaw(
					"UPDATE \"ResourceGroups\" SET \"GroupName\" = 'Direct group update' WHERE \"GroupID\" = 1");
				identity = AssertConfigurationIdentityChanged(database, identity);

				database.Set<ServerCertificateOperation>().Add(new ServerCertificateOperation
				{
					ServerId = 9,
					OperationId = Guid.NewGuid(),
					Kind = "Activation",
					StartedUtc = DateTime.UtcNow
				});
				database.SaveChanges();

				Assert.ThrowsExactly<SqliteException>(() => database.Context.Database.ExecuteSqlRaw(
					"UPDATE \"Servers\" SET \"ServerName\" = 'Blocked' WHERE \"ServerID\" = 9"));
				Assert.ThrowsExactly<SqliteException>(() => database.Context.Database.ExecuteSqlRaw(
					"UPDATE \"Services\" SET \"ServiceName\" = 'Blocked' WHERE \"ServiceID\" = {0}", serviceId));
				Assert.ThrowsExactly<SqliteException>(() => database.Context.Database.ExecuteSqlRaw(
					"UPDATE \"ServiceProperties\" SET \"PropertyValue\" = 'Blocked' WHERE \"ServiceID\" = {0}", serviceId));
				Assert.ThrowsExactly<SqliteException>(() => database.Context.Database.ExecuteSqlRaw(
					"UPDATE \"ServiceDefaultProperties\" SET \"PropertyValue\" = 'Blocked' WHERE \"ProviderID\" = 1"));
				Assert.ThrowsExactly<SqliteException>(() => database.Context.Database.ExecuteSqlRaw(
					"UPDATE \"Providers\" SET \"DisplayName\" = 'Blocked' WHERE \"ProviderID\" = 1"));
				Assert.ThrowsExactly<SqliteException>(() => database.Context.Database.ExecuteSqlRaw(
					"UPDATE \"ResourceGroups\" SET \"GroupName\" = 'Blocked' WHERE \"GroupID\" = 1"));
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void ConfigurationWritesCommitAndFailuresDoNotLeaveCoordinationRecords()
		{
			string path = NewDatabasePath();
			try
			{
				int serviceId = InitializeConfigurationDatabase(path);
				using (var provider = OpenProvider(path))
					ApplyConfigurationWrite(provider, serviceId, "update-server");
				using (var provider = OpenProvider(path))
					ApplyConfigurationWrite(provider, serviceId, "update-service");
				using (var provider = OpenProvider(path))
					ApplyConfigurationWrite(provider, serviceId, "service-properties");
				using (var provider = OpenProvider(path))
					Assert.ThrowsExactly<System.Xml.XmlException>(() => provider.UpdateServiceProperties(serviceId, "<"));
				using DataContext verify = Open(path);
				Assert.AreEqual("Changed server", verify.Set<ServerEntity>().AsNoTracking().Single().ServerName);
				Assert.AreEqual("Changed service", verify.Set<Service>().AsNoTracking().Single().ServiceName);
				Assert.AreEqual("test", verify.Set<ServiceProperty>().AsNoTracking().Single().PropertyValue);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public async Task ConfigurationWriteSerializesCompetingCertificateAcquisition()
		{
			string path = NewDatabasePath();
			using var attempted = new ManualResetEventSlim();
			Task<bool> acquisition = null;
			try
			{
				InitializeConfigurationDatabase(path);
				using (DataContext writer = Open(path))
				using (var configuration = ServerCertificateOperationStore.BeginConfigurationWrite(writer, 9))
				{
					writer.Set<ServerEntity>().Where(server => server.ServerId == 9)
						.ExecuteUpdate(set => set.SetProperty(server => server.ServerName, "Committed writer"));
					acquisition = Task.Run(() =>
					{
						using DataContext contender = Open(path);
						attempted.Set();
						return ServerCertificateOperationStore.TryBegin(contender, 9, Guid.NewGuid(),
							ServerCertificateOperationKind.Activation);
					});
					Assert.IsTrue(attempted.Wait(TimeSpan.FromSeconds(30)));
					Assert.IsFalse(acquisition.Wait(TimeSpan.FromMilliseconds(300)));
					configuration.Commit();
				}
				Assert.IsTrue(await acquisition);
				using DataContext verify = Open(path);
				Assert.AreEqual("Committed writer", verify.Set<ServerEntity>().AsNoTracking().Single().ServerName);
				Assert.AreEqual("Activation", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
			}
			finally
			{
				if (acquisition != null)
					await acquisition;
				File.Delete(path);
			}
		}

		[TestMethod]
		public void AbortedConfigurationWriteRollsBackMutationAndOwnership()
		{
			string path = NewDatabasePath();
			try
			{
				InitializeConfigurationDatabase(path);
				using (DataContext writer = Open(path))
				using (ServerCertificateOperationStore.BeginConfigurationWrite(writer, 9))
				{
					writer.Set<ServerEntity>().Where(server => server.ServerId == 9)
						.ExecuteUpdate(set => set.SetProperty(server => server.ServerName, "Uncommitted writer"));
					Assert.ThrowsExactly<InvalidOperationException>(() =>
						ServerCertificateOperationStore.Complete(writer, 9,
							writer.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId));
				}
				using DataContext verify = Open(path);
				Assert.AreEqual("Test server", verify.Set<ServerEntity>().AsNoTracking().Single().ServerName);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void ServiceLifecycleWritersPreserveSuccessfulChangesWithoutPendingOperations()
		{
			string path = NewDatabasePath();
			try
			{
				int serviceId = InitializeConfigurationDatabase(path);
				using (var provider = OpenProvider(path))
				{
					provider.UpdateServiceFully(serviceId, 1, "Updated service", 3, 0, "Updated comments");
					Assert.AreEqual(3, provider.Set<Service>().AsNoTracking().Single().ServiceQuotaValue);
				}
				int addedId;
				using (var provider = OpenProvider(path))
					addedId = provider.AddService(9, 1, "Added service", 0, 0, null);
				using (var provider = OpenProvider(path))
				{
					Assert.AreEqual(0, provider.DeleteService(addedId));
					Assert.AreEqual(0, provider.DeleteService(serviceId));
					Assert.AreEqual(0, provider.DeleteServer(9));
				}
				using DataContext verify = Open(path);
				Assert.AreEqual(0, verify.Set<ServerEntity>().Count());
				Assert.AreEqual(0, verify.Set<Service>().Count());
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void ConfigurationCommitRequiresItsOriginalCoordinationOwner()
		{
			string path = NewDatabasePath();
			try
			{
				InitializeConfigurationDatabase(path);
				using (DataContext writer = Open(path))
				using (var configuration = ServerCertificateOperationStore.BeginConfigurationWrite(writer, 9))
				{
					Guid replacement = Guid.NewGuid();
					writer.Set<ServerCertificateOperation>()
						.ExecuteUpdate(set => set.SetProperty(operation => operation.OperationId, replacement));
					writer.Set<ServerEntity>().Where(server => server.ServerId == 9)
						.ExecuteUpdate(set => set.SetProperty(server => server.ServerName, "Uncommitted writer"));
					Assert.ThrowsExactly<InvalidOperationException>(() => configuration.Commit());
				}
				using DataContext verify = Open(path);
				Assert.AreEqual("Test server", verify.Set<ServerEntity>().AsNoTracking().Single().ServerName);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				File.Delete(path);
			}
		}

		private static int InitializeConfigurationDatabase(string path)
		{
			using DataContext database = Open(path);
			database.Database.EnsureCreated();
			InsertServer(database);
			database.Set<ResourceGroup>().Add(new ResourceGroup { GroupId = 1, GroupName = "OS", GroupOrder = 1 });
			database.Set<Provider>().Add(new Provider
			{
				ProviderId = 1, GroupId = 1, ProviderName = "test-os", DisplayName = "Test OS",
				ProviderType = "test-os-provider"
			});
			var service = new Service
			{
				ServerId = 9, ProviderId = 1,
				ServiceName = "Test service"
			};
			database.Set<Service>().Add(service);
			database.SaveChanges();
			return service.ServiceId;
		}

		private static DataProvider OpenProvider(string path) =>
			new DataProvider($"DbType=Sqlite;Data Source={path};Pooling=False") { UseEntityFramework = true };

		private static void ApplySqliteWriterGuardMigration(DataContext database)
		{
			var assembly = typeof(DataContext).Assembly;
			string resource = assembly.GetManifestResourceNames().Single(name =>
				name.EndsWith("Migrations.WriterGuards.Sqlite.up.sql", StringComparison.Ordinal));
			using Stream stream = assembly.GetManifestResourceStream(resource)
				?? throw new InvalidOperationException($"Embedded SQLite writer-guard SQL '{resource}' is unavailable.");
			using var reader = new StreamReader(stream);
			foreach (string statement in reader.ReadToEnd()
				.Split("-- FUSECP:STATEMENT", StringSplitOptions.RemoveEmptyEntries)
				.Select(statement => statement.Trim())
				.Where(statement => statement.Length > 0))
				database.Context.Database.ExecuteSqlRaw(
					statement.StartsWith("CREATE TRIGGER ", StringComparison.OrdinalIgnoreCase)
						? statement.Replace("CREATE TRIGGER ", "CREATE TRIGGER IF NOT EXISTS ", StringComparison.OrdinalIgnoreCase)
						: statement);
		}

		private static void EnsureConfigurationStates(DataContext database, params int[] serverIds)
		{
			foreach (int serverId in serverIds)
			{
				if (!database.Set<ServerCertificateConfigurationState>().Any(state => state.ServerId == serverId))
					database.Set<ServerCertificateConfigurationState>().Add(new ServerCertificateConfigurationState
					{
						ServerId = serverId,
						ConfigurationIdentity = Guid.NewGuid()
					});
			}
			database.SaveChanges();
		}

		private static Guid AssertConfigurationIdentityChanged(DataContext database, Guid previous)
		{
			Guid current = ReadConfigurationIdentity(database);
			Assert.AreNotEqual(previous, current);
			return current;
		}

		private static Guid ReadConfigurationIdentity(DataContext database) =>
			database.Set<ServerCertificateConfigurationState>().AsNoTracking()
				.Where(state => state.ServerId == 9)
				.Select(state => state.ConfigurationIdentity)
				.Single();

		private static void ApplyConfigurationWrite(DataProvider provider, int serviceId, string writer)
		{
			switch (writer)
			{
				case "update-server":
					provider.UpdateServer(9, "Changed server", "https://server.example.test", "test-value", null, null,
						0, false, null, null, null, null, null, null, OSPlatform.Windows, null, false, new string('A', 64));
					break;
				case "delete-server":
					provider.DeleteServer(9);
					break;
				case "add-service":
					provider.AddService(9, 1, "Added service", 0, 0, null);
					break;
				case "update-service":
					provider.UpdateService(serviceId, "Changed service", 1, 0, null);
					break;
				case "replace-provider":
					provider.UpdateServiceFully(serviceId, 1, "Changed service", 1, 0, null);
					break;
				case "delete-service":
					provider.DeleteService(serviceId);
					break;
				case "service-properties":
					provider.UpdateServiceProperties(serviceId, "<properties><property name=\"Test\" value=\"test\" /></properties>");
					break;
				default:
					throw new ArgumentOutOfRangeException(nameof(writer));
			}
		}

		[TestMethod]
		public async Task CompetingOperationsHaveOneWinnerAndOtherServersRemainIndependent()
		{
			string path = NewDatabasePath();
			try
			{
				using (DataContext setup = Open(path))
					setup.Database.EnsureCreated();

				using var barrier = new Barrier(2);
				Guid firstId = Guid.NewGuid();
				Guid secondId = Guid.NewGuid();
				Task<bool> first = Task.Run(() => BeginAtBarrier(path, firstId, ServerCertificateOperationKind.Activation, barrier));
				Task<bool> second = Task.Run(() => BeginAtBarrier(path, secondId, ServerCertificateOperationKind.Revocation, barrier));
				bool[] results = await Task.WhenAll(first, second);
				Assert.AreEqual(1, results.Count(result => result));

				using DataContext verify = Open(path);
				Assert.AreEqual(1, verify.Set<ServerCertificateOperation>().Count());
				EnsureConfigurationStates(verify, 10);
				Assert.IsTrue(ServerCertificateOperationStore.TryBegin(
					verify, 10, Guid.NewGuid(), ServerCertificateOperationKind.Issuance));
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void UnfinishedOperationPersistsAndStaleOwnerCannotClearReplacement()
		{
			string path = NewDatabasePath();
			Guid original = Guid.NewGuid();
			Guid replacement = Guid.NewGuid();
			try
			{
				using (DataContext first = Open(path))
				{
					first.Database.EnsureCreated();
					Assert.IsTrue(ServerCertificateOperationStore.TryBegin(first, 9, original, ServerCertificateOperationKind.Activation));
				}

				using (DataContext afterFailure = Open(path))
				{
					Assert.IsFalse(ServerCertificateOperationStore.TryBegin(
						afterFailure, 9, replacement, ServerCertificateOperationKind.Revocation));
					Assert.ThrowsExactly<InvalidOperationException>(() =>
						ServerCertificateOperationStore.Complete(afterFailure, 9, replacement));
					Assert.AreEqual(original, afterFailure.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
					ServerCertificateOperationStore.Complete(afterFailure, 9, original);
					Assert.IsTrue(ServerCertificateOperationStore.TryBegin(
						afterFailure, 9, replacement, ServerCertificateOperationKind.Rollback));
				}

				using DataContext later = Open(path);
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateOperationStore.Complete(later, 9, original));
				Assert.AreEqual(replacement, later.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("Identified:Preflight")]
		[DataRow("Identified:Binding")]
		[DataRow("Identified:Starting")]
		[DataRow("Identified:Activation")]
		[DataRow("Unknown")]
		public void GenericCompletionCannotDeleteIdentifiedOrUnknownOperations(string kind)
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			EnsureConfigurationStates(database, 9);
			Guid owner = Guid.NewGuid();
			database.Set<ServerCertificateOperation>().Add(new ServerCertificateOperation
			{
				ServerId = 9,
				OperationId = owner,
				Kind = kind,
				StartedUtc = DateTime.UtcNow
			});
			database.SaveChanges();

			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.Complete(database, 9, owner));
			ServerCertificateOperation remaining = database.Set<ServerCertificateOperation>().AsNoTracking().Single();
			Assert.AreEqual(owner, remaining.OperationId);
			Assert.AreEqual(kind, remaining.Kind);
		}

		[TestMethod]
		[DataRow("Issuance")]
		[DataRow("Activation")]
		[DataRow("Rollback")]
		[DataRow("Revocation")]
		[DataRow("Recovery")]
		[DataRow("Activation:Preflight")]
		public void GenericCompletionPreservesLegacyKinds(string kind)
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			Guid owner = Guid.NewGuid();
			database.Set<ServerCertificateOperation>().Add(new ServerCertificateOperation
			{
				ServerId = 9,
				OperationId = owner,
				Kind = kind,
				StartedUtc = DateTime.UtcNow
			});
			database.SaveChanges();

			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.Complete(database, 9, Guid.NewGuid()));
			ServerCertificateOperationStore.Complete(database, 9, owner);
			Assert.AreEqual(0, database.Set<ServerCertificateOperation>().Count());
		}

		[TestMethod]
		public void PreflightReleaseRejectsStartedAndLegacyOperations()
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			EnsureConfigurationStates(database, 9);
			Guid owner = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBeginActivationPreflight(database, 9, owner));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.ReleaseActivationPreflight(database, 9, Guid.NewGuid()));
			ServerCertificateOperationStore.StartActivationRemoteWork(database, 9, owner);
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.ReleaseActivationPreflight(database, 9, owner));
			Assert.AreEqual("Activation", database.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);

			ServerCertificateOperationStore.Complete(database, 9, owner);
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, owner, ServerCertificateOperationKind.Activation));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.ReleaseActivationPreflight(database, 9, owner));
		}

		[TestMethod]
		public async Task PreflightReleaseAndRemoteStartHaveExactlyOneWinner()
		{
			string path = NewDatabasePath();
			try
			{
				using (DataContext setup = Open(path))
					setup.Database.EnsureCreated();
				for (int iteration = 0; iteration < 10; iteration++)
				{
					Guid owner = Guid.NewGuid();
					using (DataContext setup = Open(path))
						Assert.IsTrue(ServerCertificateOperationStore.TryBeginActivationPreflight(setup, 9, owner));
					using var barrier = new Barrier(2);
					Task<bool> start = Task.Run(() => AttemptPreflightChange(path, owner, barrier, true));
					Task<bool> release = Task.Run(() => AttemptPreflightChange(path, owner, barrier, false));
					bool[] outcomes = await Task.WhenAll(start, release);
					Assert.AreEqual(1, outcomes.Count(result => result));
					using DataContext verify = Open(path);
					if (outcomes[0])
					{
						Assert.AreEqual("Activation", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
						ServerCertificateOperationStore.Complete(verify, 9, owner);
					}
					else
						Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
				}
			}
			finally
			{
				File.Delete(path);
			}
		}

		private static bool AttemptPreflightChange(string path, Guid owner, Barrier barrier, bool start)
		{
			using DataContext database = Open(path);
			if (!barrier.SignalAndWait(TimeSpan.FromSeconds(30)))
				throw new TimeoutException("The preflight race did not start.");
			try
			{
				if (start)
					ServerCertificateOperationStore.StartActivationRemoteWork(database, 9, owner);
				else
					ServerCertificateOperationStore.ReleaseActivationPreflight(database, 9, owner);
				return true;
			}
			catch (InvalidOperationException exception)
			{
				StringAssert.Contains(exception.Message, "preflight is no longer owned");
				return false;
			}
		}

		[TestMethod]
		public void DatabaseErrorsAndUncommittedContextsFailClosed()
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			EnsureConfigurationStates(database, 9);
			Guid operationId = Guid.NewGuid();
			using (var transaction = database.Database.BeginTransaction())
			{
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateOperationStore.TryBegin(database, 9, operationId, ServerCertificateOperationKind.Activation));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateOperationStore.Complete(database, 9, operationId));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateOperationStore.TryBeginActivationPreflight(database, 9, operationId));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateOperationStore.StartActivationRemoteWork(database, 9, operationId));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateOperationStore.ReleaseActivationPreflight(database, 9, operationId));
			}
			database.Set<ServerCertificateOperation>().Add(new ServerCertificateOperation
			{
				ServerId = 10,
				OperationId = Guid.NewGuid(),
				Kind = "Issuance",
				StartedUtc = DateTime.UtcNow
			});
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.TryBegin(database, 9, operationId, ServerCertificateOperationKind.Activation));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.ReleaseActivationPreflight(database, 9, operationId));
			database.Context.ChangeTracker.Clear();
			database.Database.ExecuteSqlRaw("DROP TABLE \"ServerCertificateOperations\"");
			Assert.ThrowsExactly<DbUpdateException>(() =>
				ServerCertificateOperationStore.TryBegin(database, 9, operationId, ServerCertificateOperationKind.Activation));
			Assert.ThrowsExactly<Microsoft.Data.Sqlite.SqliteException>(() =>
				ServerCertificateOperationStore.Complete(database, 9, operationId));
		}

		[TestMethod]
		public void PinUpdateRequiresCurrentOwnershipAndPreservesOtherServerFields()
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			InsertServer(database);
			Guid owner = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, owner, ServerCertificateOperationKind.Activation));
			ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);

			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, Guid.NewGuid(),
					ServerCertificateOperationKind.Activation, new string('B', 64)));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
					ServerCertificateOperationKind.Rollback, new string('B', 64)));
			ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
				ServerCertificateOperationKind.Activation, new string('B', 64));

			ServerEntity saved = database.Set<ServerEntity>().AsNoTracking().Single();
			Assert.AreEqual(new string('B', 64), saved.CertificateFingerprint);
			Assert.AreEqual("Test server", saved.ServerName);
			Assert.AreEqual("https://server.example.test", saved.ServerUrl);
			Assert.AreEqual("Activation", database.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);

			ServerCertificateOperationStore.Complete(database, 9, owner);
			Guid replacement = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, replacement, ServerCertificateOperationKind.Activation));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
					ServerCertificateOperationKind.Activation, new string('C', 64)));
			Assert.AreEqual(new string('B', 64), database.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
		}

		[TestMethod]
		public void RecoveryPinUpdateRejectsRevokedCertificatesAndLookupFailure()
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			InsertServer(database);
			Guid owner = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, owner, ServerCertificateOperationKind.Recovery));
			ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);
			database.Set<ServerCertificateEnrollment>().Add(new ServerCertificateEnrollment
			{
				ServerId = 9,
				ServerName = "Test server",
				ServerUrl = "https://server.example.test",
				KeyId = Guid.NewGuid(),
				Certificate = new byte[] { 1 },
				AuthorityCertificate = new byte[] { 2 },
				CertificateThumbprint = new string('B', 64),
				AuthorityThumbprint = new string('C', 40),
				IssuedUtc = DateTime.UtcNow.AddDays(-1),
				NotBeforeUtc = DateTime.UtcNow.AddDays(-1),
				NotAfterUtc = DateTime.UtcNow.AddDays(1),
				RevokedUtc = DateTime.UtcNow,
				RevokedByUserId = 1
			});
			database.SaveChanges();

			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
					ServerCertificateOperationKind.Recovery, new string('B', 64)));
			database.Database.ExecuteSqlRaw("DROP TABLE \"ServerCertificateEnrollments\"");
			Assert.ThrowsExactly<SqliteException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
					ServerCertificateOperationKind.Recovery, new string('C', 64)));
			Assert.AreEqual(new string('A', 64), database.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			ServerCertificateOperation operation = database.Set<ServerCertificateOperation>().AsNoTracking().Single();
			Assert.AreEqual(owner, operation.OperationId);
			Assert.AreEqual("Recovery", operation.Kind);
		}

		[TestMethod]
		public void PinUpdateRollsBackWhenServerConnectionOrPinChanged()
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			InsertServer(database);
			Guid owner = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, owner, ServerCertificateOperationKind.Activation));
			ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);

			database.Set<ServerEntity>().Where(server => server.ServerId == 9)
				.ExecuteUpdate(set => set.SetProperty(server => server.ServerUrl, "https://other.example.test"));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
					ServerCertificateOperationKind.Activation, new string('B', 64)));
			Assert.AreEqual(new string('A', 64), database.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			Assert.AreEqual("Activation", database.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);

			database.Set<ServerEntity>().Where(server => server.ServerId == 9).ExecuteUpdate(set => set
				.SetProperty(server => server.ServerUrl, "https://server.example.test")
				.SetProperty(server => server.CertificateFingerprint, new string('C', 64)));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
					ServerCertificateOperationKind.Activation, new string('B', 64)));
			Assert.AreEqual(new string('C', 64), database.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			Assert.AreEqual("Activation", database.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
		}

		[TestMethod]
		public void PinUpdateRejectsUncommittedOrDirtyContexts()
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			InsertServer(database);
			Guid owner = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, owner, ServerCertificateOperationKind.Activation));
			ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);
			using (var transaction = database.Database.BeginTransaction())
			{
				Assert.ThrowsExactly<InvalidOperationException>(() => ServerCertificateOperationStore.ReadPinSnapshot(database, 9));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
						ServerCertificateOperationKind.Activation, new string('B', 64)));
			}

			database.Set<ServerEntity>().Single().ServerName = "Unsaved change";
			Assert.ThrowsExactly<InvalidOperationException>(() => ServerCertificateOperationStore.ReadPinSnapshot(database, 9));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
					ServerCertificateOperationKind.Activation, new string('B', 64)));
			database.Context.ChangeTracker.Clear();
			Assert.AreEqual(new string('A', 64), database.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
		}

		[TestMethod]
		public void PinUpdateRollsBackIfAConnectionFieldChangesDuringTheUpdate()
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			InsertServer(database);
			Guid owner = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, owner, ServerCertificateOperationKind.Activation));
			ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);
			database.Database.ExecuteSqlRaw(
				"CREATE TRIGGER change_server AFTER UPDATE OF \"CertificateFingerprint\" ON \"Servers\" " +
				"BEGIN UPDATE \"Servers\" SET \"ServerUrl\" = 'https://other.example.test' WHERE \"ServerID\" = NEW.\"ServerID\"; END;");

			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
					ServerCertificateOperationKind.Activation, new string('B', 64)));
			ServerEntity saved = database.Set<ServerEntity>().AsNoTracking().Single();
			Assert.AreEqual("https://server.example.test", saved.ServerUrl);
			Assert.AreEqual(new string('A', 64), saved.CertificateFingerprint);
			Assert.AreEqual("Activation", database.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
		}

		[TestMethod]
		public void PinUpdateDatabaseFailureRetainsTheOriginalOwnershipRecord()
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			InsertServer(database);
			Guid owner = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, owner, ServerCertificateOperationKind.Activation));
			ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);
			database.Database.ExecuteSqlRaw(
				"CREATE TRIGGER reject_pin BEFORE UPDATE OF \"CertificateFingerprint\" ON \"Servers\" " +
				"BEGIN SELECT RAISE(ABORT, 'simulated database failure'); END;");

			Assert.ThrowsExactly<SqliteException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
					ServerCertificateOperationKind.Activation, new string('B', 64)));
			Assert.AreEqual(new string('A', 64), database.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			ServerCertificateOperation operation = database.Set<ServerCertificateOperation>().AsNoTracking().Single();
			Assert.AreEqual(owner, operation.OperationId);
			Assert.AreEqual("Activation", operation.Kind);
		}

		[TestMethod]
		public async Task CompletionWaitsForOwnedPinUpdateAndStaleOwnerCannotWriteAfterwards()
		{
			string path = NewDatabasePath();
			Guid owner = Guid.NewGuid();
			Guid replacement = Guid.NewGuid();
			using var entered = new ManualResetEventSlim();
			using var release = new ManualResetEventSlim();
			using var completing = new ManualResetEventSlim();
			Task update = null;
			Task completion = null;
			try
			{
				ServerCertificatePinSnapshot snapshot;
				using (DataContext setup = Open(path))
				{
					setup.Database.EnsureCreated();
					InsertServer(setup);
					Assert.IsTrue(ServerCertificateOperationStore.TryBegin(setup, 9, owner, ServerCertificateOperationKind.Activation));
					snapshot = ServerCertificateOperationStore.ReadPinSnapshot(setup, 9);
					setup.Database.ExecuteSqlRaw(
						"CREATE TRIGGER pause_pin_update BEFORE UPDATE OF \"CertificateFingerprint\" ON \"Servers\" " +
						"BEGIN SELECT pause_pin_update(); END;");
				}

				update = Task.Run(() =>
				{
					using DataContext database = Open(path);
					database.Database.OpenConnection();
					var connection = (SqliteConnection)database.Database.GetDbConnection();
					connection.CreateFunction("pause_pin_update", () =>
					{
						entered.Set();
						if (!release.Wait(TimeSpan.FromSeconds(30)))
							throw new TimeoutException("The pin update was not released.");
						return 0;
					});
					ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
						ServerCertificateOperationKind.Activation, new string('B', 64));
				});
				Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
				completion = Task.Run(() =>
				{
					using DataContext database = Open(path);
					completing.Set();
					ServerCertificateOperationStore.Complete(database, 9, owner);
				});
				Assert.IsTrue(completing.Wait(TimeSpan.FromSeconds(30)));
				Assert.IsFalse(completion.Wait(TimeSpan.FromMilliseconds(300)));
				release.Set();
				await update;
				await completion;

				using DataContext verify = Open(path);
				Assert.IsTrue(ServerCertificateOperationStore.TryBegin(verify, 9, replacement, ServerCertificateOperationKind.Activation));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateOperationStore.UpdatePin(verify, snapshot, owner,
						ServerCertificateOperationKind.Activation, new string('C', 64)));
				Assert.AreEqual(new string('B', 64), verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				release.Set();
				try
				{
					await Task.WhenAll(update ?? Task.CompletedTask, completion ?? Task.CompletedTask);
				}
				finally
				{
					File.Delete(path);
				}
			}
		}

		[TestMethod]
		public async Task PinUpdateWaitingForCompletionRejectsTheFormerOwner()
		{
			string path = NewDatabasePath();
			Guid owner = Guid.NewGuid();
			using var entered = new ManualResetEventSlim();
			using var release = new ManualResetEventSlim();
			using var updating = new ManualResetEventSlim();
			Task completion = null;
			Task update = null;
			try
			{
				ServerCertificatePinSnapshot snapshot;
				using (DataContext setup = Open(path))
				{
					setup.Database.EnsureCreated();
					InsertServer(setup);
					Assert.IsTrue(ServerCertificateOperationStore.TryBegin(setup, 9, owner, ServerCertificateOperationKind.Activation));
					snapshot = ServerCertificateOperationStore.ReadPinSnapshot(setup, 9);
					setup.Database.ExecuteSqlRaw(
						"CREATE TRIGGER pause_completion BEFORE DELETE ON \"ServerCertificateOperations\" " +
						"BEGIN SELECT pause_completion(); END;");
				}

				completion = Task.Run(() =>
				{
					using DataContext database = Open(path);
					database.Database.OpenConnection();
					var connection = (SqliteConnection)database.Database.GetDbConnection();
					connection.CreateFunction("pause_completion", () =>
					{
						entered.Set();
						if (!release.Wait(TimeSpan.FromSeconds(30)))
							throw new TimeoutException("The completion was not released.");
						return 0;
					});
					ServerCertificateOperationStore.Complete(database, 9, owner);
				});
				Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
				update = Task.Run(() =>
				{
					using DataContext database = Open(path);
					updating.Set();
					Assert.ThrowsExactly<InvalidOperationException>(() =>
						ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
							ServerCertificateOperationKind.Activation, new string('B', 64)));
				});
				Assert.IsTrue(updating.Wait(TimeSpan.FromSeconds(30)));
				Assert.IsFalse(update.Wait(TimeSpan.FromMilliseconds(300)));
				release.Set();
				await completion;
				await update;

				using DataContext verify = Open(path);
				Assert.AreEqual(new string('A', 64), verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				release.Set();
				try
				{
					await Task.WhenAll(completion ?? Task.CompletedTask, update ?? Task.CompletedTask);
				}
				finally
				{
					File.Delete(path);
				}
			}
		}

		[TestMethod]
		public async Task PinVerifiedCompletionPreventsAWaitingStalePinUpdate()
		{
			string path = NewDatabasePath();
			Guid owner = Guid.NewGuid();
			using var entered = new ManualResetEventSlim();
			using var release = new ManualResetEventSlim();
			using var updating = new ManualResetEventSlim();
			Task completion = null;
			Task update = null;
			try
			{
				ServerCertificatePinSnapshot snapshot;
				using (DataContext setup = Open(path))
				{
					setup.Database.EnsureCreated();
					InsertServer(setup);
					Assert.IsTrue(ServerCertificateOperationStore.TryBegin(setup, 9, owner, ServerCertificateOperationKind.Activation));
					snapshot = ServerCertificateOperationStore.ReadPinSnapshot(setup, 9);
					setup.Database.ExecuteSqlRaw(
						"CREATE TRIGGER pause_pin_check BEFORE UPDATE OF \"Kind\" ON \"ServerCertificateOperations\" " +
						"BEGIN SELECT pause_pin_check(); END;");
				}

				completion = Task.Run(() =>
				{
					using DataContext database = Open(path);
					database.Database.OpenConnection();
					var connection = (SqliteConnection)database.Database.GetDbConnection();
					connection.CreateFunction("pause_pin_check", () =>
					{
						entered.Set();
						if (!release.Wait(TimeSpan.FromSeconds(30)))
							throw new TimeoutException("The pin-verified completion was not released.");
						return 0;
					});
					ServerCertificateOperationStore.CompleteWithPin(database, snapshot, owner,
						ServerCertificateOperationKind.Activation, new string('A', 64));
				});
				Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
				update = Task.Run(() =>
				{
					using DataContext database = Open(path);
					database.Database.OpenConnection();
					var connection = (SqliteConnection)database.Database.GetDbConnection();
					connection.CreateFunction("pause_pin_check", () => 0);
					using var command = connection.CreateCommand();
					command.CommandText = "SELECT pause_pin_check()";
					Assert.AreEqual(0L, command.ExecuteScalar());
					updating.Set();
					Assert.ThrowsExactly<InvalidOperationException>(() =>
						ServerCertificateOperationStore.UpdatePin(database, snapshot, owner,
							ServerCertificateOperationKind.Activation, new string('B', 64)));
				});
				Assert.IsTrue(updating.Wait(TimeSpan.FromSeconds(30)));
				Assert.IsFalse(update.Wait(TimeSpan.FromMilliseconds(300)));
				release.Set();
				await completion;
				await update;

				using DataContext verify = Open(path);
				Assert.AreEqual(new string('A', 64), verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				release.Set();
				try
				{
					await Task.WhenAll(completion ?? Task.CompletedTask, update ?? Task.CompletedTask);
				}
				finally
				{
					File.Delete(path);
				}
			}
		}

		[TestMethod]
		[DataRow(ServerCertificateOperationKind.Activation)]
		[DataRow(ServerCertificateOperationKind.Rollback)]
		[DataRow(ServerCertificateOperationKind.Recovery)]
		public void HandoffReplacesOwnershipAndRejectsStalePinUpdates(ServerCertificateOperationKind kind)
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			InsertServer(database);
			Guid original = Guid.NewGuid();
			Guid recovery = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, original, kind));
			ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);

			ServerCertificateOperationStore.HandoffToRecovery(database, snapshot, original, kind, recovery);
			ServerCertificateOperation operation = database.Set<ServerCertificateOperation>().AsNoTracking().Single();
			Assert.AreEqual(recovery, operation.OperationId);
			Assert.AreEqual("Recovery", operation.Kind);
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.UpdatePin(database, snapshot, original, kind, new string('B', 64)));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.Complete(database, 9, original));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.HandoffToRecovery(database, snapshot, original, kind, Guid.NewGuid()));

			ServerCertificateOperationStore.UpdatePin(database, snapshot, recovery,
				ServerCertificateOperationKind.Recovery, new string('B', 64));
			ServerCertificateOperationStore.CompleteWithPin(database, snapshot, recovery,
				ServerCertificateOperationKind.Recovery, new string('B', 64));
			Assert.AreEqual(0, database.Set<ServerCertificateOperation>().Count());
		}

		[TestMethod]
		public void HandoffRejectsChangedConnectionAndRollsBackOnDatabaseFailure()
		{
			using var database = new DataContext("Data Source=:memory:", DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			InsertServer(database);
			Guid original = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, original, ServerCertificateOperationKind.Activation));
			ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);

			Assert.ThrowsExactly<ArgumentException>(() =>
				ServerCertificateOperationStore.HandoffToRecovery(database, snapshot, original,
					ServerCertificateOperationKind.Activation, original));
			database.Set<ServerEntity>().Where(server => server.ServerId == 9)
				.ExecuteUpdate(set => set.SetProperty(server => server.ServerUrl, "https://other.example.test"));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.HandoffToRecovery(database, snapshot, original,
					ServerCertificateOperationKind.Activation, Guid.NewGuid()));
			Assert.AreEqual(original, database.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			Assert.AreEqual("Activation", database.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);

			database.Set<ServerEntity>().Where(server => server.ServerId == 9)
				.ExecuteUpdate(set => set.SetProperty(server => server.ServerUrl, "https://server.example.test"));
			database.Set<ServerEntity>().Where(server => server.ServerId == 9)
				.ExecuteUpdate(set => set.SetProperty(server => server.CertificateFingerprint, new string('C', 64)));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateOperationStore.HandoffToRecovery(database, snapshot, original,
					ServerCertificateOperationKind.Activation, Guid.NewGuid()));
			Assert.AreEqual(original, database.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			Assert.AreEqual("Activation", database.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
			database.Set<ServerEntity>().Where(server => server.ServerId == 9)
				.ExecuteUpdate(set => set.SetProperty(server => server.CertificateFingerprint, new string('A', 64)));
			database.Database.ExecuteSqlRaw(
				"CREATE TRIGGER reject_handoff BEFORE UPDATE OF \"Kind\" ON \"ServerCertificateOperations\" " +
				"BEGIN SELECT RAISE(ABORT, 'simulated database failure'); END;");
			Assert.ThrowsExactly<SqliteException>(() =>
				ServerCertificateOperationStore.HandoffToRecovery(database, snapshot, original,
					ServerCertificateOperationKind.Activation, Guid.NewGuid()));
			Assert.AreEqual(original, database.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			Assert.AreEqual("Activation", database.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
		}

		[TestMethod]
		public async Task HandoffBlocksAndRejectsAnInFlightStaleOwner()
		{
			string path = NewDatabasePath();
			Guid original = Guid.NewGuid();
			Guid recovery = Guid.NewGuid();
			using var entered = new ManualResetEventSlim();
			using var release = new ManualResetEventSlim();
			using var updating = new ManualResetEventSlim();
			Task handoff = null;
			Task update = null;
			try
			{
				ServerCertificatePinSnapshot snapshot;
				using (DataContext setup = Open(path))
				{
					setup.Database.EnsureCreated();
					InsertServer(setup);
					Assert.IsTrue(ServerCertificateOperationStore.TryBegin(setup, 9, original, ServerCertificateOperationKind.Activation));
					snapshot = ServerCertificateOperationStore.ReadPinSnapshot(setup, 9);
					setup.Database.ExecuteSqlRaw(
						"CREATE TRIGGER pause_handoff BEFORE UPDATE OF \"Kind\" ON \"ServerCertificateOperations\" " +
						"WHEN NEW.\"Kind\" = 'Activation:RecoveryLock' BEGIN SELECT pause_handoff(); END;");
				}

				handoff = Task.Run(() =>
				{
					using DataContext database = Open(path);
					database.Database.OpenConnection();
					var connection = (SqliteConnection)database.Database.GetDbConnection();
					connection.CreateFunction("pause_handoff", () =>
					{
						entered.Set();
						if (!release.Wait(TimeSpan.FromSeconds(30)))
							throw new TimeoutException("The recovery handoff was not released.");
						return 0;
					});
					ServerCertificateOperationStore.HandoffToRecovery(database, snapshot, original,
						ServerCertificateOperationKind.Activation, recovery);
				});
				Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
				update = Task.Run(() =>
				{
					using DataContext database = Open(path);
					database.Database.OpenConnection();
					((SqliteConnection)database.Database.GetDbConnection()).CreateFunction("pause_handoff", () => 0);
					updating.Set();
					Assert.ThrowsExactly<InvalidOperationException>(() =>
						ServerCertificateOperationStore.UpdatePin(database, snapshot, original,
							ServerCertificateOperationKind.Activation, new string('B', 64)));
				});
				Assert.IsTrue(updating.Wait(TimeSpan.FromSeconds(30)));
				Assert.IsFalse(update.Wait(TimeSpan.FromMilliseconds(300)));
				release.Set();
				await handoff;
				await update;

				using DataContext verify = Open(path);
				Assert.AreEqual(recovery, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
				Assert.AreEqual("Recovery", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
				Assert.AreEqual(new string('A', 64), verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				release.Set();
				try
				{
					await Task.WhenAll(handoff ?? Task.CompletedTask, update ?? Task.CompletedTask);
				}
				finally
				{
					File.Delete(path);
				}
			}
		}

		[TestMethod]
		public void SqliteMigrationAddsOperationTableWithoutRemovingEnrollments()
		{
			using var database = new SqliteDbContext("Data Source=:memory:", true);
			database.Database.OpenConnection();
			var migrator = database.GetService<IMigrator>();
			migrator.Migrate("20261203154235_AddServerCertificateRevocation");
			database.Database.ExecuteSqlRaw(
				"INSERT INTO \"ServerCertificateEnrollments\" " +
				"(\"ServerID\", \"ServerName\", \"ServerUrl\", \"KeyId\", \"Certificate\", \"AuthorityCertificate\", " +
				"\"CertificateThumbprint\", \"AuthorityThumbprint\", \"IssuedUtc\", \"NotBeforeUtc\", \"NotAfterUtc\") " +
				"VALUES (9, 'Test', 'https://server.example.test', '00000000-0000-0000-0000-000000000001', " +
				"X'01', X'02', {0}, {1}, '2026-01-01', '2026-01-01', '2027-01-01')",
				new string('A', 64), new string('B', 40));

			migrator.Migrate();
			Assert.AreEqual(9, database.Set<ServerCertificateEnrollment>().Single().ServerId);
			Assert.AreEqual(0, database.Set<ServerCertificateOperation>().Count());
		}

		[TestMethod]
		public void SqliteTargetMigrationPreservesLegacyOperationsWithoutInventingIdentity()
		{
			using var database = new SqliteDbContext("Data Source=:memory:", true);
			database.Database.OpenConnection();
			var migrator = database.GetService<IMigrator>();
			migrator.Migrate("20261203202854_AddServerCertificateOperations");
			Guid owner = Guid.NewGuid();
			database.Database.ExecuteSqlRaw(
				"INSERT INTO \"ServerCertificateOperations\" (\"ServerID\", \"OperationId\", \"Kind\", \"StartedUtc\") " +
				"VALUES (9, {0}, 'Activation', '2026-01-01')", owner);

			migrator.Migrate();
			ServerCertificateOperation operation = database.Set<ServerCertificateOperation>().Single();
			Assert.AreEqual(owner, operation.OperationId);
			Assert.AreEqual("Activation", operation.Kind);
			Assert.IsNull(operation.TargetServerUrl);
			Assert.IsNull(operation.TargetServerFingerprint);
			Assert.IsNull(operation.TargetIssuedFingerprint);
			Assert.IsNull(operation.TargetServiceId);
			Assert.IsNull(operation.TargetProviderId);
			Assert.IsNull(operation.TargetProviderType);
			Assert.IsNull(operation.TargetHelperIdentity);
		}

		[TestMethod]
		public void SqliteIssuedFingerprintMigrationPreservesPendingOperation()
		{
			using var database = new SqliteDbContext("Data Source=:memory:", true);
			database.Database.OpenConnection();
			var migrator = database.GetService<IMigrator>();
			migrator.Migrate("20261204171029_AddPortalNotifications");
			Guid owner = Guid.NewGuid();
			Guid helper = Guid.NewGuid();
			database.Database.ExecuteSqlRaw(
				"INSERT INTO \"ServerCertificateOperations\" " +
				"(\"ServerID\", \"OperationId\", \"Kind\", \"StartedUtc\", \"TargetServerFingerprint\", \"TargetHelperIdentity\") " +
				"VALUES (9, {0}, 'Identified:Preflight', '2026-01-01', {1}, {2})",
				owner, new string('A', 64), helper);

			migrator.Migrate();
			ServerCertificateOperation operation = database.Set<ServerCertificateOperation>().Single();
			Assert.AreEqual(owner, operation.OperationId);
			Assert.AreEqual(helper, operation.TargetHelperIdentity);
			Assert.AreEqual(new string('A', 64), operation.TargetServerFingerprint);
			Assert.IsNull(operation.TargetIssuedFingerprint);
		}

		private static bool BeginAtBarrier(string path, Guid operationId, ServerCertificateOperationKind kind, Barrier barrier)
		{
			using DataContext database = Open(path);
			if (!barrier.SignalAndWait(TimeSpan.FromSeconds(30)))
				throw new TimeoutException("The concurrent operation did not reach the barrier.");
			return ServerCertificateOperationStore.TryBegin(database, 9, operationId, kind);
		}

		private static string NewDatabasePath() =>
			Path.Combine(Path.GetTempPath(), $"FuseCP-CertificateOperation-{Guid.NewGuid():N}.sqlite");

		private static void InsertServer(DataContext database)
		{
			database.Set<ServerEntity>().Add(new ServerEntity
			{
				ServerId = 9,
				ServerName = "Test server",
				ServerUrl = "https://server.example.test",
				Password = "test-value",
				OSPlatform = OSPlatform.Windows,
				CertificateFingerprint = new string('A', 64)
			});
			if (!database.Set<ServerCertificateConfigurationState>().Any(state => state.ServerId == 9))
				database.Set<ServerCertificateConfigurationState>().Add(new ServerCertificateConfigurationState
				{
					ServerId = 9,
					ConfigurationIdentity = Guid.NewGuid()
				});
			database.SaveChanges();
			database.Context.ChangeTracker.Clear();
		}

		private static DataContext Open(string path)
		{
			var database = new DataContext($"Data Source={path};Pooling=False", DbType.Sqlite);
			lock (TestDatabaseInitializationLock)
			{
				if (!InitializedTestDatabases.Contains(path))
				{
					try
					{
						database.Database.EnsureCreated();
						EnsureConfigurationStates(database, 9);
						ApplySqliteWriterGuardMigration(database);
						InitializedTestDatabases.Add(path);
					}
					finally
					{
						if (!InitializedTestDatabases.Contains(path))
							database.Dispose();
					}
				}
			}
			return database;
		}
	}
}
