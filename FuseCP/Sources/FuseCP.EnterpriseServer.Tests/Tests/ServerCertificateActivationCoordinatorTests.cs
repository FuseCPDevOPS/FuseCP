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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;
using ServerEntity = FuseCP.EnterpriseServer.Data.Entities.Server;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerCertificateActivationCoordinatorTests
	{
		private const string ServerUrl = "https://server.example.test";

		[TestMethod]
		public void SuccessAcquiresBeforeRemoteWorkAndFencesBeforeCompleting()
		{
			string path = CreateDatabase();
			try
			{
				var calls = new List<string>();
				Guid operationId = Guid.Empty;
				var client = CreateClient(
					request =>
					{
						operationId = request.OperationId;
						using DataContext verify = Open(path);
						Assert.AreEqual(operationId, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
						Assert.AreEqual("Activation", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
						calls.Add("enable");
						return Ack("enable-coordination", operationId);
					},
					request =>
					{
						Assert.AreEqual(operationId, request.OperationId);
						calls.Add("activate");
						return new ServerCertificateCoordinatedActivationResult
						{
							Acknowledgement = Ack("activate-fenced", operationId),
							Activation = new ServerCertificateActivationResult { CertificateFingerprint = new string('B', 64) }
						};
					},
					request =>
					{
						Assert.AreEqual(operationId, request.OperationId);
						using DataContext verify = Open(path);
						Assert.AreEqual(operationId, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
						Assert.AreEqual(new string('B', 64), verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
						calls.Add("fence");
						return Ack("fence", operationId);
					});

				ServerCertificateActivationResult result = ServerCertificateActivationCoordinator.Run(
					() => Open(path), 9, ServerUrl, client,
					id =>
					{
						using DataContext database = Open(path);
						ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);
						ServerCertificateActivationResult activation = client.Activate(id,
							new ServerCertificateActivationRequest { ServerUrl = ServerUrl });
						ServerCertificateOperationStore.UpdatePin(database, snapshot, id,
							ServerCertificateOperationKind.Activation, activation.CertificateFingerprint);
						return activation;
					});

				Assert.AreEqual(new string('B', 64), result.CertificateFingerprint);
				CollectionAssert.AreEqual(new[] { "enable", "activate", "fence" }, calls);
				using DataContext after = Open(path);
				Assert.AreEqual(0, after.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("enable")]
		[DataRow("activate")]
		[DataRow("fence")]
		public void LostAcknowledgementKeepsOwnershipAndBlocksAnotherOperation(string failure)
		{
			string path = CreateDatabase();
			try
			{
				Guid operationId = Guid.Empty;
				var client = CreateClient(
					request =>
					{
						operationId = request.OperationId;
						if (failure == "enable")
							throw new TimeoutException("Lost enable response.");
						return Ack("enable-coordination", operationId);
					},
					request =>
					{
						if (failure == "activate")
							throw new TimeoutException("Lost activation response.");
						return new ServerCertificateCoordinatedActivationResult
						{
							Acknowledgement = Ack("activate-fenced", request.OperationId),
							Activation = new ServerCertificateActivationResult { CertificateFingerprint = new string('B', 64) }
						};
					},
					request => failure == "fence" ? null : Ack("fence", request.OperationId));

				InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(() => Open(path), 9, ServerUrl, client,
						id =>
						{
							using DataContext database = Open(path);
							ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);
							ServerCertificateActivationResult result = client.Activate(id,
								new ServerCertificateActivationRequest { ServerUrl = ServerUrl });
							ServerCertificateOperationStore.UpdatePin(database, snapshot, id,
								ServerCertificateOperationKind.Activation, result.CertificateFingerprint);
							return result;
						}));
				StringAssert.Contains(exception.Message, operationId.ToString());
				Assert.IsNotNull(exception.InnerException);

				using DataContext verify = Open(path);
				Assert.AreEqual(operationId, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
				Assert.AreEqual(failure == "fence" ? new string('B', 64) : new string('A', 64),
					verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
				Assert.IsFalse(ServerCertificateOperationStore.TryBegin(
					verify, 9, Guid.NewGuid(), ServerCertificateOperationKind.Revocation));
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public async Task CompetingActivationIsRejectedWithoutSendingRemoteRequests()
		{
			string path = CreateDatabase();
			using var entered = new ManualResetEventSlim();
			using var release = new ManualResetEventSlim();
			Task first = null;
			try
			{
				int enables = 0;
				var client = CreateClient(
					request =>
					{
						Interlocked.Increment(ref enables);
						return Ack("enable-coordination", request.OperationId);
					},
					_ => throw new AssertFailedException("Unexpected activation call"),
					request => Ack("fence", request.OperationId));
				first = Task.Run(() => ServerCertificateActivationCoordinator.Run(
					() => Open(path), 9, ServerUrl, client,
					id =>
					{
						using DataContext database = Open(path);
						ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);
						entered.Set();
						if (!release.Wait(TimeSpan.FromSeconds(30)))
							throw new TimeoutException("The first operation was not released.");
						ServerCertificateOperationStore.UpdatePin(database, snapshot, id,
							ServerCertificateOperationKind.Activation, new string('B', 64));
						return new ServerCertificateActivationResult { CertificateFingerprint = new string('B', 64) };
					}));
				Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
				InvalidOperationException busy = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(() => Open(path), 9, ServerUrl, client,
						_ => throw new AssertFailedException("The competing callback must not run.")));
				StringAssert.Contains(busy.Message, "Retry");
				Assert.AreEqual(1, enables);
				release.Set();
				await first;
				using DataContext verify = Open(path);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				release.Set();
				try
				{
					if (first != null)
						await first;
				}
				finally
				{
					File.Delete(path);
				}
			}
		}

		[TestMethod]
		public void SuccessCannotCompleteIfTheExpectedPinWasNotPersisted()
		{
			string path = CreateDatabase();
			try
			{
				bool fenced = false;
				var client = CreateClient(
					request => Ack("enable-coordination", request.OperationId),
					_ => throw new AssertFailedException("Unexpected activation call"),
					request =>
					{
						fenced = true;
						return Ack("fence", request.OperationId);
					});
				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(() => Open(path), 9, ServerUrl, client,
						_ => new ServerCertificateActivationResult { CertificateFingerprint = new string('B', 64) }));
				Assert.IsTrue(fenced);
				Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
				using DataContext verify = Open(path);
				Assert.AreEqual(1, verify.Set<ServerCertificateOperation>().Count());
				Assert.AreEqual("Activation", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
				Assert.AreEqual(new string('A', 64), verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void CompletionRetainsOwnershipWhenServerConnectionChangesAfterFencing()
		{
			string path = CreateDatabase();
			try
			{
				var client = CreateClient(
					request => Ack("enable-coordination", request.OperationId),
					_ => throw new AssertFailedException("Unexpected activation call"),
					request =>
					{
						using DataContext database = Open(path);
						database.Set<ServerEntity>().Where(server => server.ServerId == 9)
							.ExecuteUpdate(set => set.SetProperty(server => server.ServerUrl, "https://other.example.test"));
						return Ack("fence", request.OperationId);
					});
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(() => Open(path), 9, ServerUrl, client,
						id =>
						{
							using DataContext database = Open(path);
							ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);
							ServerCertificateOperationStore.UpdatePin(database, snapshot, id,
								ServerCertificateOperationKind.Activation, new string('B', 64));
							return new ServerCertificateActivationResult { CertificateFingerprint = new string('B', 64) };
						}));
				using DataContext verify = Open(path);
				Assert.AreEqual("Activation", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
				Assert.AreEqual(new string('B', 64), verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void WrongServerUrlIsRejectedBeforeEnablingTheHelper()
		{
			string path = CreateDatabase();
			try
			{
				bool enabled = false;
				var client = CreateClient(
					request =>
					{
						enabled = true;
						return Ack("enable-coordination", request.OperationId);
					},
					_ => throw new AssertFailedException("Unexpected activation call"),
					_ => throw new AssertFailedException("Unexpected fence"));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(() => Open(path), 9, "https://other.example.test", client,
						_ => throw new AssertFailedException("Unexpected activation callback")));
				Assert.IsFalse(enabled);
				using DataContext verify = Open(path);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
				Assert.IsTrue(ServerCertificateOperationStore.TryBegin(
					verify, 9, Guid.NewGuid(), ServerCertificateOperationKind.Activation));
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("missing-server")]
		[DataRow("missing-pin")]
		[DataRow("non-windows")]
		[DataRow("virtual")]
		public void InvalidServerPreflightReleasesOwnershipWithoutRemoteRequests(string invalid)
		{
			string path = CreateDatabase();
			try
			{
				using (DataContext database = Open(path))
				{
					var server = database.Set<ServerEntity>().Where(item => item.ServerId == 9);
					switch (invalid)
					{
						case "missing-server":
							server.ExecuteDelete();
							break;
						case "missing-pin":
							server.ExecuteUpdate(set => set.SetProperty(item => item.CertificateFingerprint, ""));
							break;
						case "non-windows":
							server.ExecuteUpdate(set => set.SetProperty(item => item.OSPlatform, OSPlatform.Linux));
							break;
						case "virtual":
							server.ExecuteUpdate(set => set.SetProperty(item => item.VirtualServer, true));
							break;
					}
				}
				var client = CreateClient(
					_ => throw new AssertFailedException("Unexpected enable call"),
					_ => throw new AssertFailedException("Unexpected activation call"),
					_ => throw new AssertFailedException("Unexpected fence"));

				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(() => Open(path), 9, ServerUrl, client,
						_ => throw new AssertFailedException("Unexpected activation callback")));
				using DataContext verify = Open(path);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void PreflightDatabaseFailureReleasesOwnershipWithoutRemoteRequests()
		{
			string path = CreateDatabase();
			try
			{
				int opens = 0;
				var client = CreateClient(
					_ => throw new AssertFailedException("Unexpected enable call"),
					_ => throw new AssertFailedException("Unexpected activation call"),
					_ => throw new AssertFailedException("Unexpected fence"));
				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(
						() => ++opens == 2 ? throw new InvalidOperationException("Preflight database failure.") : Open(path),
						9, ServerUrl, client,
						_ => throw new AssertFailedException("Unexpected activation callback")));
				StringAssert.Contains(failure.Message, "Preflight database failure");
				using DataContext verify = Open(path);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void PreflightCleanupFailureReportsBothErrorsAndRetainsOwnership()
		{
			string path = CreateDatabase();
			try
			{
				using (DataContext database = Open(path))
					database.Database.ExecuteSqlRaw(
						"CREATE TRIGGER reject_cleanup BEFORE DELETE ON \"ServerCertificateOperations\" " +
						"BEGIN SELECT RAISE(ABORT, 'simulated cleanup failure'); END;");
				var client = CreateClient(
					_ => throw new AssertFailedException("Unexpected enable call"),
					_ => throw new AssertFailedException("Unexpected activation call"),
					_ => throw new AssertFailedException("Unexpected fence"));

				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(() => Open(path), 9, "https://other.example.test", client,
						_ => throw new AssertFailedException("Unexpected activation callback")));
				using DataContext verify = Open(path);
				ServerCertificateOperation operation = verify.Set<ServerCertificateOperation>().AsNoTracking().Single();
				StringAssert.Contains(failure.Message, operation.OperationId.ToString());
				if (failure.InnerException is not AggregateException causes)
					throw new AssertFailedException("Expected both the provider and database failures.");
				Assert.IsInstanceOfType<InvalidOperationException>(causes.InnerExceptions[0]);
				Assert.IsInstanceOfType<SqliteException>(causes.InnerExceptions[1]);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void PreflightCleanupCannotDeleteReplacementOwner()
		{
			string path = CreateDatabase();
			try
			{
				Guid replacement = Guid.NewGuid();
				int opens = 0;
				var client = CreateClient(
					_ => throw new AssertFailedException("Unexpected enable call"),
					_ => throw new AssertFailedException("Unexpected activation call"),
					_ => throw new AssertFailedException("Unexpected fence"));
				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(
						() =>
						{
							if (++opens == 2)
							{
								using DataContext concurrent = Open(path);
								Guid original = concurrent.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId;
								ServerCertificateOperationStore.ReleaseActivationPreflight(concurrent, 9, original);
								Assert.IsTrue(ServerCertificateOperationStore.TryBegin(
									concurrent, 9, replacement, ServerCertificateOperationKind.Recovery));
							}
							return Open(path);
						},
						9, "https://other.example.test", client,
						_ => throw new AssertFailedException("Unexpected activation callback")));
				Assert.IsInstanceOfType<AggregateException>(failure.InnerException);
				using DataContext verify = Open(path);
				Assert.AreEqual(replacement, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void ReleasedPreflightStopsTheOwnerBeforeAnyHelperRequest()
		{
			string path = CreateDatabase();
			try
			{
				int opens = 0;
				var client = CreateClient(
					_ => throw new AssertFailedException("Unexpected enable call"),
					_ => throw new AssertFailedException("Unexpected activation call"),
					_ => throw new AssertFailedException("Unexpected fence"));
				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(
						() =>
						{
							if (++opens == 3)
							{
								using DataContext recovery = Open(path);
								var operation = recovery.Set<ServerCertificateOperation>().AsNoTracking().Single();
								Assert.AreEqual("Activation:Preflight", operation.Kind);
								ServerCertificateOperationStore.ReleaseActivationPreflight(recovery, 9, operation.OperationId);
							}
							return Open(path);
						},
						9, ServerUrl, client,
						_ => throw new AssertFailedException("Unexpected activation callback")));
				Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
				using DataContext verify = Open(path);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void FailedRemoteStartRetainsPreflightAndDoesNotCallHelper()
		{
			string path = CreateDatabase();
			try
			{
				using (DataContext database = Open(path))
					database.Database.ExecuteSqlRaw(
						"CREATE TRIGGER reject_start BEFORE UPDATE ON \"ServerCertificateOperations\" " +
						"BEGIN SELECT RAISE(ABORT, 'simulated start failure'); END;");
				var client = CreateClient(
					_ => throw new AssertFailedException("Unexpected enable call"),
					_ => throw new AssertFailedException("Unexpected activation call"),
					_ => throw new AssertFailedException("Unexpected fence"));
				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateActivationCoordinator.Run(() => Open(path), 9, ServerUrl, client,
						_ => throw new AssertFailedException("Unexpected activation callback")));
				Assert.IsInstanceOfType<SqliteException>(failure.InnerException);
				using DataContext verify = Open(path);
				Assert.AreEqual("Activation:Preflight", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
			}
			finally
			{
				File.Delete(path);
			}
		}

		private static ServerCertificateCoordinatedClient CreateClient(
			Func<ServerCertificateCoordinationRequest, ServerCertificateCoordinationAcknowledgement> enable,
			Func<ServerCertificateCoordinatedActivationRequest, ServerCertificateCoordinatedActivationResult> activate,
			Func<ServerCertificateCoordinationRequest, ServerCertificateCoordinationAcknowledgement> fence) =>
			new ServerCertificateCoordinatedClient(enable, activate,
				_ => throw new AssertFailedException("Unexpected rollback call"), fence);

		private static ServerCertificateCoordinationAcknowledgement Ack(string operation, Guid operationId) =>
			new ServerCertificateCoordinationAcknowledgement { Operation = operation, OperationId = operationId };

		private static string CreateDatabase()
		{
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-CertificateCoordinator-{Guid.NewGuid():N}.sqlite");
			using DataContext database = Open(path);
			database.Database.EnsureCreated();
			database.Set<ServerEntity>().Add(new ServerEntity
			{
				ServerId = 9,
				ServerName = "Test server",
				ServerUrl = ServerUrl,
				Password = "test-value",
				OSPlatform = OSPlatform.Windows,
				CertificateFingerprint = new string('A', 64)
			});
			database.Set<ServerCertificateConfigurationState>().Add(new ServerCertificateConfigurationState
			{
				ServerId = 9,
				ConfigurationIdentity = Guid.NewGuid()
			});
			database.SaveChanges();
			return path;
		}

		private static DataContext Open(string path) =>
			new DataContext($"Data Source={path};Pooling=False", DbType.Sqlite);
	}
}
