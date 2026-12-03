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
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.EnterpriseServer;
using FuseCP.EnterpriseServer.Data;
using FuseCP.EnterpriseServer.Data.Entities;
using FuseCP.Providers.OS;
using FuseCP.Server;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;
using ServerEntity = FuseCP.EnterpriseServer.Data.Entities.Server;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerCertificateRecoveryCoordinatorTests
	{
		private const string ServerUrl = "https://server.example.test";
		private static readonly string Pin = new string('A', 64);

		[TestMethod]
		[DataRow(ServerCertificateOperationKind.Activation)]
		[DataRow(ServerCertificateOperationKind.Rollback)]
		[DataRow(ServerCertificateOperationKind.Recovery)]
		public void RecoveryFencesBeforeCheckingBindingAndRejectsLateOwner(ServerCertificateOperationKind kind)
		{
			string path = CreateDatabase(kind, out Guid owner);
			try
			{
				bool fenced = false;
				ServerCertificatePinSnapshot staleSnapshot;
				using (DataContext database = Open(path))
					staleSnapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);
				var client = CreateClient(request =>
				{
					Assert.AreEqual(owner, request.OperationId);
					using DataContext verify = Open(path);
					Assert.AreEqual(owner, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
					fenced = true;
					return Ack(request.OperationId);
				});

				ServerCertificateRecoveryCoordinator.Recover(() => Open(path), 9, ServerUrl, client,
					() =>
					{
						Assert.IsTrue(fenced);
						return new ServerCertificateActivationStatus { CurrentCertificateFingerprint = Pin.ToLowerInvariant() };
					});

				using DataContext after = Open(path);
				Assert.AreEqual(0, after.Set<ServerCertificateOperation>().Count());
				Assert.AreEqual(Pin, after.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateOperationStore.UpdatePin(after, staleSnapshot, owner, kind, new string('B', 64)));
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void LostFenceAcknowledgementNeverChecksStatusOrClearsOwnership()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				bool readStatus = false;
				var client = CreateClient(_ => null);
				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryCoordinator.Recover(() => Open(path), 9, ServerUrl, client,
						() => { readStatus = true; return new ServerCertificateActivationStatus(); }));
				Assert.IsInstanceOfType<InvalidDataException>(failure.InnerException);
				Assert.IsFalse(readStatus);
				using DataContext database = Open(path);
				Assert.AreEqual(owner, database.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("missing")]
		[DataRow("mismatch")]
		[DataRow("revoked")]
		[DataRow("database-error")]
		public void UnverifiedOrRevokedBindingKeepsOwnership(string failure)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				if (failure == "revoked")
				{
					using DataContext database = Open(path);
					database.Set<ServerCertificateEnrollment>().Add(RevokedEnrollment());
					database.SaveChanges();
				}
				var client = CreateClient(request => Ack(request.OperationId));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryCoordinator.Recover(() => Open(path), 9, ServerUrl, client,
						() =>
						{
							if (failure == "database-error")
							{
								using DataContext database = Open(path);
								database.Database.ExecuteSqlRaw("DROP TABLE \"ServerCertificateEnrollments\"");
							}
							return failure == "missing" ? null : new ServerCertificateActivationStatus
							{
								CurrentCertificateFingerprint = failure == "mismatch" ? new string('B', 64) : Pin
							};
						}));
				using DataContext after = Open(path);
				ServerCertificateOperation operation = after.Set<ServerCertificateOperation>().AsNoTracking().Single();
				Assert.AreEqual(owner, operation.OperationId);
				Assert.AreEqual("Activation", operation.Kind);
				Assert.AreEqual(Pin, after.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void ChangedPinAfterFencingPreventsRecoveryCompletion()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				ServerCertificatePinSnapshot staleSnapshot;
				using (DataContext database = Open(path))
					staleSnapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, 9);
				var client = CreateClient(request => Ack(request.OperationId));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryCoordinator.Recover(() => Open(path), 9, ServerUrl, client,
						() =>
						{
							using DataContext database = Open(path);
							ServerCertificateOperationStore.UpdatePin(database, staleSnapshot, owner,
								ServerCertificateOperationKind.Activation, new string('B', 64));
							return new ServerCertificateActivationStatus { CurrentCertificateFingerprint = Pin };
						}));
				using DataContext after = Open(path);
				Assert.AreEqual(owner, after.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
				Assert.AreEqual(new string('B', 64), after.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void ReplacementOwnerCannotBeClearedByStaleRecovery()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid replacement = Guid.NewGuid();
			try
			{
				var client = CreateClient(request => Ack(request.OperationId));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryCoordinator.Recover(() => Open(path), 9, ServerUrl, client,
						() =>
						{
							using DataContext database = Open(path);
							ServerCertificateOperationStore.Complete(database, 9, owner);
							Assert.IsTrue(ServerCertificateOperationStore.TryBegin(
								database, 9, replacement, ServerCertificateOperationKind.Activation));
							return new ServerCertificateActivationStatus { CurrentCertificateFingerprint = Pin };
						}));
				using DataContext after = Open(path);
				Assert.AreEqual(replacement, after.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public async Task CompetingRecoveryCannotClearAReplacementAfterTheFirstCompletes()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			using var entered = new ManualResetEventSlim();
			using var release = new ManualResetEventSlim();
			Task first = null;
			try
			{
				var client = CreateClient(request => Ack(request.OperationId));
				first = Task.Run(() => Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryCoordinator.Recover(() => Open(path), 9, ServerUrl, client,
						() =>
						{
							entered.Set();
							if (!release.Wait(TimeSpan.FromSeconds(30)))
								throw new TimeoutException("The first recovery was not released.");
							return new ServerCertificateActivationStatus { CurrentCertificateFingerprint = Pin };
						})));
				Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
				ServerCertificateRecoveryCoordinator.Recover(() => Open(path), 9, ServerUrl, client,
					() => new ServerCertificateActivationStatus { CurrentCertificateFingerprint = Pin });
				Guid replacement = Guid.NewGuid();
				using (DataContext database = Open(path))
					Assert.IsTrue(ServerCertificateOperationStore.TryBegin(
						database, 9, replacement, ServerCertificateOperationKind.Activation));
				release.Set();
				await first;
				using DataContext after = Open(path);
				Assert.AreEqual(replacement, after.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
				Assert.AreNotEqual(owner, replacement);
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
		public void RecoveryAcceptsEquivalentStoredFingerprintFormatting()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out _);
			try
			{
				using (DataContext database = Open(path))
					database.Set<ServerEntity>().Where(server => server.ServerId == 9)
						.ExecuteUpdate(set => set.SetProperty(server => server.CertificateFingerprint, Pin.ToLowerInvariant()));
				var client = CreateClient(request => Ack(request.OperationId));
				ServerCertificateRecoveryCoordinator.Recover(() => Open(path), 9, ServerUrl, client,
					() => new ServerCertificateActivationStatus { CurrentCertificateFingerprint = Pin });
				using DataContext after = Open(path);
				Assert.AreEqual(0, after.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void IssuanceCannotBeRecoveredByFencingActivation()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Issuance, out Guid owner);
			try
			{
				bool fenced = false;
				var client = CreateClient(request => { fenced = true; return Ack(request.OperationId); });
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryCoordinator.Recover(() => Open(path), 9, ServerUrl, client,
						() => throw new AssertFailedException("Unexpected status call")));
				Assert.IsFalse(fenced);
				using DataContext database = Open(path);
				Assert.AreEqual(owner, database.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public async Task RecoveryWaitsForInFlightHelperRollbackBeforeClearingOwnership()
		{
			if (!OperatingSystem.IsWindows())
			{
				Assert.Inconclusive("The Windows registry is required.");
				return;
			}
			await VerifyRecoveryWaitsForHelper();
		}

		[SupportedOSPlatform("windows")]
		private static async Task VerifyRecoveryWaitsForHelper()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			string registryPath = $@"Software\FuseCP-Recovery-Test-{Guid.NewGuid():N}";
			using var entered = new ManualResetEventSlim();
			using var release = new ManualResetEventSlim();
			using var fencing = new ManualResetEventSlim();
			Task helper = null;
			Task recovery = null;
			try
			{
				var fence = new WindowsServerCertificateOperationFence(Registry.CurrentUser, registryPath);
				fence.Enable();
				bool rollbackFinished = false;
				helper = Task.Run(() => fence.Execute(owner, () =>
				{
					entered.Set();
					if (!release.Wait(TimeSpan.FromSeconds(30)))
						throw new TimeoutException("The simulated helper operation was not released.");
					rollbackFinished = true;
					return true;
				}));
				Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
				var client = CreateClient(request =>
				{
					fencing.Set();
					fence.Fence(request.OperationId);
					return Ack(request.OperationId);
				});
				recovery = Task.Run(() => ServerCertificateRecoveryCoordinator.Recover(
					() => Open(path), 9, ServerUrl, client,
					() =>
					{
						Assert.IsTrue(rollbackFinished);
						return new ServerCertificateActivationStatus { CurrentCertificateFingerprint = Pin };
					}));
				Assert.IsTrue(fencing.Wait(TimeSpan.FromSeconds(30)));
				Assert.IsFalse(recovery.Wait(TimeSpan.FromMilliseconds(300)));
				using (DataContext before = Open(path))
					Assert.AreEqual(owner, before.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
				release.Set();
				await helper;
				await recovery;
				var afterHelperRestart = new WindowsServerCertificateOperationFence(Registry.CurrentUser, registryPath);
				Assert.ThrowsExactly<InvalidOperationException>(() => afterHelperRestart.Execute(owner, () => true));
				using DataContext after = Open(path);
				Assert.AreEqual(0, after.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				release.Set();
				try
				{
					await Task.WhenAll(helper ?? Task.CompletedTask, recovery ?? Task.CompletedTask);
				}
				finally
				{
					Registry.CurrentUser.DeleteSubKeyTree(registryPath, throwOnMissingSubKey: false);
					File.Delete(path);
				}
			}
		}

		private static ServerCertificateCoordinatedClient CreateClient(
			Func<ServerCertificateCoordinationRequest, ServerCertificateCoordinationAcknowledgement> fence) =>
			new ServerCertificateCoordinatedClient(
				_ => throw new AssertFailedException("Unexpected enable"),
				_ => throw new AssertFailedException("Unexpected activation"),
				_ => throw new AssertFailedException("Unexpected rollback"),
				fence);

		private static ServerCertificateCoordinationAcknowledgement Ack(Guid operationId) =>
			new ServerCertificateCoordinationAcknowledgement { Operation = "fence", OperationId = operationId };

		private static string CreateDatabase(ServerCertificateOperationKind kind, out Guid owner)
		{
			string path = Path.Combine(Path.GetTempPath(), $"FuseCP-CertificateRecovery-{Guid.NewGuid():N}.sqlite");
			using DataContext database = Open(path);
			database.Database.EnsureCreated();
			database.Set<ServerEntity>().Add(new ServerEntity
			{
				ServerId = 9,
				ServerName = "Test server",
				ServerUrl = ServerUrl,
				Password = "test-value",
				OSPlatform = OSPlatform.Windows,
				CertificateFingerprint = Pin
			});
			database.SaveChanges();
			database.Context.ChangeTracker.Clear();
			owner = Guid.NewGuid();
			Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, owner, kind));
			return path;
		}

		private static ServerCertificateEnrollment RevokedEnrollment() =>
			new ServerCertificateEnrollment
			{
				ServerId = 9,
				ServerName = "Test server",
				ServerUrl = ServerUrl,
				KeyId = Guid.NewGuid(),
				Certificate = new byte[] { 1 },
				AuthorityCertificate = new byte[] { 2 },
				CertificateThumbprint = Pin,
				AuthorityThumbprint = new string('B', 40),
				IssuedUtc = DateTime.UtcNow.AddDays(-1),
				NotBeforeUtc = DateTime.UtcNow.AddDays(-1),
				NotAfterUtc = DateTime.UtcNow.AddDays(1),
				RevokedUtc = DateTime.UtcNow,
				RevokedByUserId = 1
			};

		private static DataContext Open(string path) =>
			new DataContext($"Data Source={path};Pooling=False", DbType.Sqlite);
	}
}
