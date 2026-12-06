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
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Serialization;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using FuseCP.EnterpriseServer;
using FuseCP.EnterpriseServer.Data;
using FuseCP.EnterpriseServer.Data.Entities;
using FuseCP.Providers;
using FuseCP.Providers.OS;
using FuseCP.Server;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;
using ServerEntity = FuseCP.EnterpriseServer.Data.Entities.Server;
using ServerProxyConfigurator = FuseCP.Server.Client.ServerProxyConfigurator;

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
		public void RecoveryWithoutOriginalTargetEvidenceFailsBeforeRemoteWork(ServerCertificateOperationKind kind)
		{
			string path = CreateDatabase(kind, out Guid owner);
			try
			{
				bool contacted = false;
				var client = CreateClient(request => { contacted = true; return Ack(request.OperationId); });
				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryCoordinator.Recover(() => Open(path), 9, ServerUrl, client,
						() => { contacted = true; return new ServerCertificateActivationStatus(); }));
				StringAssert.Contains(failure.Message, "original operation");
				Assert.IsFalse(contacted);
				using DataContext database = Open(path);
				Assert.AreEqual(owner, database.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
				Assert.AreEqual(Pin, database.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void PinnedRecoveryWithoutOriginalTargetEvidenceKeepsOwnership()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryCoordinator.Recover(connection));
				StringAssert.Contains(failure.Message, "original operation");
				using DataContext database = Open(path);
				Assert.AreEqual(owner, database.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
				Assert.AreEqual(Pin, database.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				File.Delete(path);
			}
		}

		// The production entry points are blocked until original target identity is proven.
		private static void RecoverUnverifiedSequence(ServerCertificateRecoveryConnection connection) =>
			InvokeUnverifiedSequence(new[] { typeof(ServerCertificateRecoveryConnection) }, new object[] { connection });

		private static void RecoverUnverifiedSequence(
			Func<DataContext> openDatabase, int serverId, string serverUrl,
			ServerCertificateCoordinatedClient client, Func<ServerCertificateActivationStatus> readStatus) =>
			InvokeUnverifiedSequence(
				new[] { typeof(Func<DataContext>), typeof(int), typeof(string),
					typeof(ServerCertificateCoordinatedClient), typeof(Func<ServerCertificateActivationStatus>) },
				new object[] { openDatabase, serverId, serverUrl, client, readStatus });

		private static void InvokeUnverifiedSequence(Type[] signature, object[] arguments)
		{
			MethodInfo method = typeof(ServerCertificateRecoveryCoordinator).GetMethod(
				"RecoverUnverified", BindingFlags.Static | BindingFlags.NonPublic, null, signature, null)
				?? throw new InvalidOperationException("The staged recovery sequence was not found.");
			try
			{
				method.Invoke(null, arguments);
			}
			catch (TargetInvocationException exception) when (exception.InnerException != null)
			{
				ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
				throw;
			}
		}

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

				RecoverUnverifiedSequence(() => Open(path), 9, ServerUrl, client,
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
					RecoverUnverifiedSequence(() => Open(path), 9, ServerUrl, client,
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
					RecoverUnverifiedSequence(() => Open(path), 9, ServerUrl, client,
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
					RecoverUnverifiedSequence(() => Open(path), 9, ServerUrl, client,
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
					RecoverUnverifiedSequence(() => Open(path), 9, ServerUrl, client,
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
					RecoverUnverifiedSequence(() => Open(path), 9, ServerUrl, client,
						() =>
						{
							entered.Set();
							if (!release.Wait(TimeSpan.FromSeconds(30)))
								throw new TimeoutException("The first recovery was not released.");
							return new ServerCertificateActivationStatus { CurrentCertificateFingerprint = Pin };
						})));
				Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
				RecoverUnverifiedSequence(() => Open(path), 9, ServerUrl, client,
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
				RecoverUnverifiedSequence(() => Open(path), 9, ServerUrl, client,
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
					RecoverUnverifiedSequence(() => Open(path), 9, ServerUrl, client,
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

		[TestMethod]
		[DataRow("legacy")]
		[DataRow("missing-secret")]
		[DataRow("wrong-secret")]
		[DataRow("wrong-password-mode")]
		[DataRow("other-url")]
		[DataRow("extra-pin")]
		[DataRow("missing-provider")]
		public void RecoveryConnectionRejectsUnsafeConfiguration(string invalid)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out _);
			try
			{
				var configuration = RecoverySettings(ServerUrl);
				if (invalid == "legacy")
					configuration.UseServerRequestAuthentication = false;
				else if (invalid == "missing-secret")
					configuration.ServerPassword = "";
				else if (invalid == "wrong-secret")
					configuration.ServerPassword = "different-test-secret";
				else if (invalid == "wrong-password-mode")
					configuration.PasswordIsSHA256 = true;
				else if (invalid == "other-url")
					configuration.ServerUrl = "https://other.example.test";
				else if (invalid == "extra-pin")
					configuration.ServerCertificateFingerprints = new[] { new string('B', 64) };
				else
					configuration.ProviderSettings.ProviderType = "";
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryConnection.Open(() => Open(path), 9, configuration));
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("provider-code")]
		[DataRow("provider-type")]
		[DataRow("provider-group")]
		[DataRow("extra-property")]
		[DataRow("missing-service")]
		[DataRow("ambiguous-service")]
		[DataRow("Provider:ProviderType")]
		[DataRow("AD:Enabled")]
		[DataRow("Server:ServerId")]
		[DataRow("key=value")]
		public void RecoveryConnectionRejectsUnregisteredOsSettings(string invalid)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				var configuration = RecoverySettings(ServerUrl);
				if (invalid == "provider-code")
					configuration.ProviderSettings.ProviderCode = "other-os";
				else if (invalid == "provider-type")
					configuration.ProviderSettings.ProviderType = "other-provider";
				else if (invalid == "provider-group")
					configuration.ProviderSettings.ProviderGroupID = 2;
				else if (invalid == "extra-property")
					configuration.ProviderSettings.Settings["extra"] = "unregistered";
				else if (invalid.Contains(':') || invalid.Contains('='))
				{
					using DataContext database = Open(path);
					database.Set<ServiceProperty>().Add(new ServiceProperty
					{
						ServiceId = 90001, PropertyName = invalid, PropertyValue = "untrusted"
					});
					database.SaveChanges();
					configuration.ProviderSettings.Settings[invalid] = "untrusted";
				}
				else
				{
					using DataContext database = Open(path);
					if (invalid == "missing-service")
						database.Set<Service>().Where(service => service.ServiceId == 90001).ExecuteDelete();
					else
					{
						database.Set<Service>().Add(new Service
						{
							ServiceId = 90002, ServerId = 9, ProviderId = 90001, ServiceName = "Second OS"
						});
						database.SaveChanges();
					}
				}
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryConnection.Open(() => Open(path), 9, configuration));
				using DataContext verify = Open(path);
				Assert.AreEqual(owner, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("removed")]
		[DataRow("provider")]
		[DataRow("property")]
		[DataRow("ambiguous")]
		public void RecoveryConnectionRejectsOsServiceChangesBeforeFencing(string changed)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using (DataContext database = Open(path))
				{
					if (changed == "removed")
						database.Set<Service>().Where(service => service.ServiceId == 90001).ExecuteDelete();
					else if (changed == "provider")
					{
						database.Set<Provider>().Add(new Provider
						{
							ProviderId = 90002, GroupId = 1, ProviderName = "test-os",
							DisplayName = "Test OS", ProviderType = "test-os-provider"
						});
						database.SaveChanges();
						database.Set<Service>().Where(service => service.ServiceId == 90001)
							.ExecuteUpdate(set => set.SetProperty(service => service.ProviderId, 90002));
					}
					else if (changed == "property")
					{
						database.Set<ServiceProperty>().Add(new ServiceProperty
						{
							ServiceId = 90001, PropertyName = "UsersHome", PropertyValue = "changed"
						});
						database.SaveChanges();
					}
					else
					{
						database.Set<Service>().Add(new Service
						{
							ServiceId = 90002, ServerId = 9, ProviderId = 90001, ServiceName = "Second OS"
						});
						database.SaveChanges();
					}
				}
				Assert.ThrowsExactly<InvalidOperationException>(() => connection.Fence(owner));
				Assert.ThrowsExactly<InvalidOperationException>(() => connection.ReadStatus(owner));
				using DataContext verify = Open(path);
				Assert.AreEqual(owner, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void RecoveryConnectionVerifiesEncryptedOsServiceProperties()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out _);
			try
			{
				using (DataContext database = Open(path))
				{
					database.Set<ServiceProperty>().Add(new ServiceProperty
					{
						ServiceId = 90001,
						PropertyName = "servicePassword",
						PropertyValue = CryptoUtils.Encrypt("property-test-value")
					});
					database.SaveChanges();
				}
				var configuration = RecoverySettings(ServerUrl);
				configuration.ProviderSettings.Settings["servicePassword"] = "wrong-test-value";
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryConnection.Open(() => Open(path), 9, configuration));
				configuration.ProviderSettings.Settings["servicePassword"] = "property-test-value";
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, configuration);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void RecoveryConnectionAcceptsRegisteredSha256Credentials(bool alreadyHashed)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out _);
			try
			{
				string secret = CryptoUtils.EncryptServerPassword(
					alreadyHashed ? Cryptor.SHA256("test-value") : "test-value");
				using (DataContext database = Open(path))
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.Password, secret)
						.SetProperty(item => item.PasswordIsSHA256, true));
				var configuration = RecoverySettings(ServerUrl);
				configuration.PasswordIsSHA256 = true;
				configuration.ServerPassword = Cryptor.SHA256("test-value");
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, configuration);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void LegacyOperationCannotBeClaimedAsIdentifiedPreflight()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				Assert.ThrowsExactly<InvalidOperationException>(() => connection.PrepareActivationIdentity(owner));
				Assert.ThrowsExactly<InvalidOperationException>(() => connection.ReleaseActivationIdentityPreflight(owner));
				using DataContext verify = Open(path);
				ServerCertificateOperation operation = verify.Set<ServerCertificateOperation>().AsNoTracking().Single();
				Assert.AreEqual(owner, operation.OperationId);
				Assert.AreEqual("Activation", operation.Kind);
				Assert.IsNull(operation.TargetHelperIdentity);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("missing-helper")]
		[DataRow("wrong-helper")]
		[DataRow("recorded-target")]
		[DataRow("current-service")]
		[DataRow("stale-owner")]
		[DataRow("unidentified")]
		public void IdentifiedStartRejectsUnprovenOrChangedIdentity(string failure)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			try
			{
				SeedIdentifiedPreflight(path, helper);
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using (DataContext database = Open(path))
				{
					if (failure == "missing-helper")
						database.Set<ServerCertificateOperation>().ExecuteUpdate(set =>
							set.SetProperty(item => item.TargetHelperIdentity, (Guid?)null));
					else if (failure == "recorded-target")
						database.Set<ServerCertificateOperation>().ExecuteUpdate(set =>
							set.SetProperty(item => item.TargetProviderType, "different-provider"));
					else if (failure == "unidentified")
						database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
							.SetProperty(item => item.TargetServerUrl, (string)null)
							.SetProperty(item => item.TargetHelperIdentity, (Guid?)null));
					else if (failure == "current-service")
						database.Set<Provider>().Where(item => item.ProviderId == 90001).ExecuteUpdate(set =>
							set.SetProperty(item => item.ProviderType, "different-provider"));
				}
				Assert.ThrowsExactly<InvalidOperationException>(() => StartIdentifiedActivation(
					connection, failure == "stale-owner" ? Guid.NewGuid() : owner,
					failure == "wrong-helper" ? Guid.NewGuid() : helper));
				using DataContext verify = Open(path);
				Assert.AreEqual("Identified:Preflight", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public void IdentifiedStartAndReleaseRejectTheSecondAction(bool startFirst)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			try
			{
				SeedIdentifiedPreflight(path, helper);
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				if (startFirst)
				{
					StartIdentifiedActivation(connection, owner, helper);
					Assert.ThrowsExactly<InvalidOperationException>(() => connection.ReleaseActivationIdentityPreflight(owner));
				}
				else
				{
					connection.ReleaseActivationIdentityPreflight(owner);
					Assert.ThrowsExactly<InvalidOperationException>(() => StartIdentifiedActivation(connection, owner, helper));
				}
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void IdentifiedStartDatabaseFailureRollsBackPreflight()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			try
			{
				SeedIdentifiedPreflight(path, helper);
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using (DataContext database = Open(path))
					database.Database.ExecuteSqlRaw(
						"CREATE TRIGGER \"FailIdentifiedStart\" BEFORE UPDATE ON \"ServerCertificateOperations\" " +
						"WHEN NEW.\"Kind\" = 'Identified:Activation' " +
						"BEGIN SELECT RAISE(ABORT, 'simulated start failure'); END;");
				Assert.ThrowsExactly<Microsoft.Data.Sqlite.SqliteException>(() => StartIdentifiedActivation(connection, owner, helper));
				using DataContext verify = Open(path);
				ServerCertificateOperation record = verify.Set<ServerCertificateOperation>().AsNoTracking().Single();
				Assert.AreEqual("Identified:Preflight", record.Kind);
				Assert.AreEqual(helper, record.TargetHelperIdentity);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public async Task IdentifiedStartAndPreflightReleaseHaveExactlyOneWinner()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			try
			{
				SeedIdentifiedPreflight(path, helper);
				using var starter = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using var releaser = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using var barrier = new Barrier(2);
				Task<bool> start = Task.Run(() => AttemptIdentifiedTransition(
					barrier, () => StartIdentifiedActivation(starter, owner, helper)));
				Task<bool> release = Task.Run(() => AttemptIdentifiedTransition(
					barrier, () => releaser.ReleaseActivationIdentityPreflight(owner)));
				bool[] outcomes = await Task.WhenAll(start, release);
				Assert.AreEqual(1, outcomes.Count(result => result));
				using DataContext verify = Open(path);
				ServerCertificateOperation record = verify.Set<ServerCertificateOperation>().AsNoTracking().SingleOrDefault();
				if (outcomes[0])
				{
					Assert.IsNotNull(record);
					Assert.AreEqual("Identified:Activation", record.Kind);
					Assert.AreEqual(helper, record.TargetHelperIdentity);
					Assert.ThrowsExactly<InvalidOperationException>(() => releaser.ReleaseActivationIdentityPreflight(owner));
				}
				else
				{
					Assert.IsNull(record);
					Assert.ThrowsExactly<InvalidOperationException>(() => StartIdentifiedActivation(starter, owner, helper));
				}
			}
			finally
			{
				File.Delete(path);
			}
		}

		private static bool AttemptIdentifiedTransition(Barrier barrier, Action action)
		{
			if (!barrier.SignalAndWait(TimeSpan.FromSeconds(30)))
				throw new TimeoutException("The identified preflight race did not start.");
			try
			{
				action();
				return true;
			}
			catch (InvalidOperationException exception)
			{
				StringAssert.Contains(exception.Message, "preflight is no longer owned");
				return false;
			}
		}

		private static void SeedIdentifiedPreflight(string path, Guid helper)
		{
			using DataContext database = Open(path);
			database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
				.SetProperty(item => item.Kind, "Identified:Preflight")
				.SetProperty(item => item.TargetServerUrl, ServerUrl)
				.SetProperty(item => item.TargetServerFingerprint, Pin)
				.SetProperty(item => item.TargetServiceId, 90001)
				.SetProperty(item => item.TargetProviderId, 90001)
				.SetProperty(item => item.TargetProviderType, "test-os-provider")
				.SetProperty(item => item.TargetHelperIdentity, helper));
		}

		private static void StartIdentifiedActivation(
			ServerCertificateRecoveryConnection connection, Guid owner, Guid helper)
		{
			MethodInfo method = typeof(ServerCertificateRecoveryConnection).GetMethod(
				"StartIdentifiedActivation", BindingFlags.Instance | BindingFlags.NonPublic)
				?? throw new InvalidOperationException("The staged identified transition was not found.");
			try
			{
				method.Invoke(connection, new object[] { owner, helper });
			}
			catch (TargetInvocationException exception) when (exception.InnerException != null)
			{
				ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
				throw;
			}
		}

		[TestMethod]
		[DataRow(OSPlatform.Windows)]
		[DataRow(OSPlatform.Linux)]
		public async Task PreparedIdentityIsBoundToRecordedTargetAndCannotBeReplaced(OSPlatform platform)
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid oldOwner);
			Guid owner = Guid.NewGuid();
			Guid helperIdentity = Guid.NewGuid();
			Task<string[]> server = null;
			try
			{
				using (DataContext database = Open(path))
				{
					ServerCertificateOperationStore.Complete(database, 9, oldOwner);
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.CertificateFingerprint, fingerprint)
						.SetProperty(item => item.OSPlatform, platform));
				}
				server = Task.Run(async () =>
				{
					var requests = new string[3];
					for (int index = 0; index < requests.Length; index++)
					{
						using TcpClient socket = await listener.AcceptTcpClientAsync();
						using var tls = new SslStream(socket.GetStream(), false);
						await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
						requests[index] = await ReadRequest(tls);
						using (DataContext database = Open(path))
						{
							ServerCertificateOperation operation = database.Set<ServerCertificateOperation>().AsNoTracking().Single();
							Assert.AreEqual(owner, operation.OperationId);
							Assert.AreEqual("Identified:Preflight", operation.Kind);
							Assert.AreEqual(url, operation.TargetServerUrl);
							Assert.AreEqual(fingerprint, operation.TargetServerFingerprint);
							Assert.AreEqual(90001, operation.TargetServiceId);
							Assert.AreEqual(90001, operation.TargetProviderId);
							Assert.AreEqual("test-os-provider", operation.TargetProviderType);
							Assert.AreEqual(index == 0 ? null : helperIdentity, operation.TargetHelperIdentity);
						}
						await WriteResponse(tls, "PrepareServerCertificateHelperIdentity",
							new ServerCertificateIdentifiedAcknowledgement
							{
								Operation = "prepare-helper-identity",
								OperationId = owner,
								HelperIdentity = index == 2 ? Guid.NewGuid() : helperIdentity
							});
					}
					return requests;
				});
				var settings = RecoverySettings(url);
				using (var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, settings))
				{
					Assert.AreEqual(helperIdentity, connection.PrepareActivationIdentity(owner));
					Assert.AreEqual(helperIdentity, connection.PrepareActivationIdentity(owner));
					Assert.ThrowsExactly<InvalidOperationException>(() => connection.PrepareActivationIdentity(owner));
					Assert.ThrowsExactly<InvalidOperationException>(() => connection.ReleaseActivationIdentityPreflight(Guid.NewGuid()));
				}
				string[] received = await server.WaitAsync(TimeSpan.FromSeconds(15));
				foreach (string request in received)
					AssertRequestSignature(request, settings.ServerPassword);
				const string changedUrl = "https://other.example.test";
				using (DataContext database = Open(path))
					database.Set<ServerEntity>().Where(item => item.ServerId == 9)
						.ExecuteUpdate(set => set.SetProperty(item => item.ServerUrl, changedUrl));
				using (var changedConnection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(changedUrl)))
				{
					InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
						changedConnection.PrepareActivationIdentity(owner));
					StringAssert.Contains(failure.Message, "recorded certificate operation target");
				}
				using DataContext verify = Open(path);
				ServerCertificateOperation stored = verify.Set<ServerCertificateOperation>().AsNoTracking().Single();
				Assert.AreEqual(helperIdentity, stored.TargetHelperIdentity);
				Assert.AreEqual("Identified:Preflight", stored.Kind);
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateOperationStore.StartActivationRemoteWork(verify, 9, owner));
			}
			finally
			{
				listener.Stop();
				if (server != null && !server.IsCompleted)
				{
					try { await server; }
					catch (SocketException) { }
				}
				File.Delete(path);
			}
		}

		[TestMethod]
		public void LinuxRecoveryConnectionRejectsUnsafeAndLegacyOperations()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				using (DataContext database = Open(path))
					database.Set<ServerEntity>().Where(item => item.ServerId == 9)
						.ExecuteUpdate(set => set.SetProperty(item => item.OSPlatform, OSPlatform.Linux));

				var invalid = RecoverySettings(ServerUrl);
				invalid.ServerPassword = "different-test-secret";
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryConnection.Open(() => Open(path), 9, invalid));
				invalid = RecoverySettings(ServerUrl);
				invalid.ServerCertificateFingerprints = new[] { new string('B', 64) };
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryConnection.Open(() => Open(path), 9, invalid));
				invalid = RecoverySettings(ServerUrl);
				invalid.UseServerRequestAuthentication = false;
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					ServerCertificateRecoveryConnection.Open(() => Open(path), 9, invalid));

				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				Assert.ThrowsExactly<InvalidOperationException>(() => connection.Fence(owner));
				Assert.ThrowsExactly<InvalidOperationException>(() => connection.ReadStatus(owner));
				Assert.ThrowsExactly<InvalidOperationException>(() => ServerCertificateRecoveryCoordinator.Recover(connection));
				using DataContext verify = Open(path);
				Assert.AreEqual(owner, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("password", OSPlatform.Windows)]
		[DataRow("core", OSPlatform.Windows)]
		[DataRow("provider", OSPlatform.Windows)]
		[DataRow("database-error", OSPlatform.Windows)]
		[DataRow("password", OSPlatform.Linux)]
		[DataRow("core", OSPlatform.Linux)]
		[DataRow("provider", OSPlatform.Linux)]
		[DataRow("database-error", OSPlatform.Linux)]
		public async Task PreparationFailureDoesNotBindHelperIdentity(string failure, OSPlatform platform)
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid oldOwner);
			Guid owner = Guid.NewGuid();
			Task server = null;
			try
			{
				using (DataContext database = Open(path))
				{
					ServerCertificateOperationStore.Complete(database, 9, oldOwner);
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.CertificateFingerprint, fingerprint)
						.SetProperty(item => item.OSPlatform, platform));
				}
				server = Task.Run(async () =>
				{
					using TcpClient socket = await listener.AcceptTcpClientAsync();
					using var tls = new SslStream(socket.GetStream(), false);
					await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
					await ReadRequest(tls);
					using (DataContext database = Open(path))
					{
						if (failure == "password")
							database.Set<ServerEntity>().Where(item => item.ServerId == 9)
								.ExecuteUpdate(set => set.SetProperty(item => item.Password, "changed-test-value"));
						else if (failure == "core")
							database.Set<ServerEntity>().Where(item => item.ServerId == 9)
								.ExecuteUpdate(set => set.SetProperty(item => item.IsCore, true));
						else if (failure == "provider")
							database.Set<Provider>().Where(item => item.ProviderId == 90001)
								.ExecuteUpdate(set => set.SetProperty(item => item.ProviderType, "changed-test-provider"));
						else
							database.Database.ExecuteSqlRaw(
								"CREATE TRIGGER \"FailIdentityBinding\" BEFORE UPDATE ON \"ServerCertificateOperations\" " +
								"BEGIN SELECT RAISE(ABORT, 'simulated binding failure'); END;");
					}
					await WriteResponse(tls, "PrepareServerCertificateHelperIdentity",
						new ServerCertificateIdentifiedAcknowledgement
						{
							Operation = "prepare-helper-identity", OperationId = owner, HelperIdentity = Guid.NewGuid()
						});
				});
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(url));
				if (failure == "database-error")
					Assert.ThrowsExactly<Microsoft.Data.Sqlite.SqliteException>(() => connection.PrepareActivationIdentity(owner));
				else
					Assert.ThrowsExactly<InvalidOperationException>(() => connection.PrepareActivationIdentity(owner));
				await server.WaitAsync(TimeSpan.FromSeconds(15));
				using DataContext verify = Open(path);
				ServerCertificateOperation operation = verify.Set<ServerCertificateOperation>().AsNoTracking().Single();
				Assert.AreEqual(owner, operation.OperationId);
				Assert.AreEqual("Identified:Preflight", operation.Kind);
				Assert.IsNull(operation.TargetHelperIdentity);
			}
			finally
			{
				listener.Stop();
				if (server != null && !server.IsCompleted)
				{
					try { await server; }
					catch (SocketException) { }
				}
				File.Delete(path);
			}
		}

		[TestMethod]
		public async Task ReleasedIdentifiedPreflightCannotBindALateHelperResponse()
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid oldOwner);
			Guid owner = Guid.NewGuid();
			using var entered = new ManualResetEventSlim();
			using var release = new ManualResetEventSlim();
			Task server = null;
			try
			{
				using (DataContext database = Open(path))
				{
					ServerCertificateOperationStore.Complete(database, 9, oldOwner);
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.CertificateFingerprint, fingerprint));
				}
				server = Task.Run(async () =>
				{
					using TcpClient socket = await listener.AcceptTcpClientAsync();
					using var tls = new SslStream(socket.GetStream(), false);
					await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
					await ReadRequest(tls);
					entered.Set();
					if (!release.Wait(TimeSpan.FromSeconds(30)))
						throw new TimeoutException("The prepared identity response was not released.");
					await WriteResponse(tls, "PrepareServerCertificateHelperIdentity",
						new ServerCertificateIdentifiedAcknowledgement
						{
							Operation = "prepare-helper-identity", OperationId = owner, HelperIdentity = Guid.NewGuid()
						});
				});
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(url));
				Task<Guid> pending = Task.Run(() => connection.PrepareActivationIdentity(owner));
				Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
				Assert.ThrowsExactly<InvalidOperationException>(() => connection.PrepareActivationIdentity(Guid.NewGuid()));
				connection.ReleaseActivationIdentityPreflight(owner);
				release.Set();
				await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await pending);
				await server.WaitAsync(TimeSpan.FromSeconds(15));
				using DataContext verify = Open(path);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
			}
			finally
			{
				release.Set();
				listener.Stop();
				if (server != null && !server.IsCompleted)
				{
					try { await server; }
					catch (SocketException) { }
				}
				File.Delete(path);
			}
		}

		[TestMethod]
		public async Task IdentifiedClientUsesPinnedAuthenticatedTransportAndPreservesAcknowledgements()
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			Guid operationId = Guid.NewGuid();
			Guid helperIdentity = Guid.NewGuid();
			Task<string[]> server = null;
			try
			{
				ServerCertificateIdentifiedAcknowledgement Ack(string operation) =>
					new ServerCertificateIdentifiedAcknowledgement
					{
						Operation = operation, OperationId = operationId, HelperIdentity = helperIdentity
					};
				server = Task.Run(async () =>
				{
					var requests = new string[3];
					for (int index = 0; index < requests.Length; index++)
					{
						using TcpClient socket = await listener.AcceptTcpClientAsync();
						using var tls = new SslStream(socket.GetStream(), false);
						await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
						requests[index] = await ReadRequest(tls);
						if (index == 0)
							await WriteResponse(tls, "PrepareServerCertificateHelperIdentity", Ack("prepare-helper-identity"));
						else if (index == 1)
							await WriteResponse(tls, "FenceIdentifiedServerCertificateOperation", Ack("fence-identified"));
						else
							await WriteResponse(tls, "GetIdentifiedServerCertificateStatus", new ServerCertificateIdentifiedStatusResult
							{
								Acknowledgement = Ack("status-identified"),
								Status = new ServerCertificateActivationStatus { CurrentCertificateFingerprint = fingerprint }
							});
					}
					return requests;
				});
				var settings = RecoverySettings(url);
				settings.ServerCertificateFingerprint = fingerprint;
				using var remote = new FuseCP.Server.Client.OperatingSystem();
				settings.Configure(remote);
				var client = new ServerCertificateIdentifiedClient(remote);
				Assert.AreEqual(helperIdentity, client.Prepare(operationId, url));
				client.Fence(helperIdentity, operationId, url);
				Assert.AreEqual(fingerprint, client.ReadStatus(helperIdentity, operationId, url).CurrentCertificateFingerprint);
				string[] received = await server.WaitAsync(TimeSpan.FromSeconds(15));
				foreach (string request in received)
				{
					AssertRequestSignature(request, settings.ServerPassword);
					StringAssert.Contains(request, operationId.ToString());
				}
				StringAssert.Contains(received[1], helperIdentity.ToString());
				StringAssert.Contains(received[2], helperIdentity.ToString());
				StringAssert.Contains(Header(received[0], "SOAPAction"), "PrepareServerCertificateHelperIdentity");
				StringAssert.Contains(Header(received[1], "SOAPAction"), "FenceIdentifiedServerCertificateOperation");
				StringAssert.Contains(Header(received[2], "SOAPAction"), "GetIdentifiedServerCertificateStatus");
			}
			finally
			{
				listener.Stop();
				if (server != null && !server.IsCompleted)
				{
					try { await server; }
					catch (SocketException) { }
				}
			}
		}

		[TestMethod]
		public async Task RecoveryConnectionPinsAndAuthenticatesFenceAndStatus()
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Task<string[]> server = null;
			try
			{
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.CertificateFingerprint, fingerprint));
					database.Set<ServiceProperty>().Add(new ServiceProperty
					{
						ServiceId = 90001, PropertyName = "UsersHome", PropertyValue = "registered-test-path"
					});
					database.SaveChanges();
				}

				server = Task.Run(async () =>
				{
					var requests = new string[2];
					for (int index = 0; index < requests.Length; index++)
					{
						using TcpClient socket = await listener.AcceptTcpClientAsync();
						using var tls = new SslStream(socket.GetStream(), false);
						await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
						requests[index] = await ReadRequest(tls);
						if (index == 0)
							await WriteResponse(tls, "FenceServerCertificateOperation",
								new ServerCertificateCoordinationAcknowledgement { Operation = "fence", OperationId = owner });
						else
							await WriteResponse(tls, "GetCoordinatedServerCertificateStatus",
								new ServerCertificateActivationStatus { CurrentCertificateFingerprint = fingerprint });
					}
					return requests;
				});
				var settings = RecoverySettings(url);
				settings.ProviderSettings.Settings["UsersHome"] = "registered-test-path";
				settings.ServerSettings.ADRootDomain = "unregistered-test-domain";
				using (var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, settings))
				{
					settings.ProviderSettings.Settings["UsersHome"] = "changed-after-opening";
					RecoverUnverifiedSequence(connection);
				}
				string[] received = await server.WaitAsync(TimeSpan.FromSeconds(15));
				foreach (string message in received)
				{
					AssertRequestSignature(message, settings.ServerPassword);
					StringAssert.Contains(message, "registered-test-path");
					Assert.IsFalse(message.Contains("changed-after-opening", StringComparison.Ordinal));
					Assert.IsFalse(message.Contains("unregistered-test-domain", StringComparison.Ordinal));
				}
				StringAssert.Contains(received[0], owner.ToString());
				StringAssert.Contains(received[1], owner.ToString());
				StringAssert.Contains(received[1], url);
				StringAssert.Contains(Header(received[1], "SOAPAction"), "GetCoordinatedServerCertificateStatus");
				using DataContext verify = Open(path);
				Assert.AreEqual(0, verify.Set<ServerCertificateOperation>().Count());
				Assert.AreEqual(fingerprint, verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				listener.Stop();
				if (server != null && !server.IsCompleted)
				{
					try { await server; }
					catch (SocketException) { }
				}
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("pin-mismatch")]
		[DataRow("revoked")]
		[DataRow("lookup-failure")]
		public async Task RecoveryConnectionRejectsUntrustedOrRevokedPeerBeforeSendingCredentials(string failure)
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Task<int> server = null;
			try
			{
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.CertificateFingerprint, failure == "pin-mismatch" ? Pin : fingerprint));
					if (failure == "revoked")
					{
						ServerCertificateEnrollment enrollment = RevokedEnrollment();
						enrollment.CertificateThumbprint = fingerprint;
						database.Set<ServerCertificateEnrollment>().Add(enrollment);
						database.SaveChanges();
					}
				}
				server = Task.Run(async () =>
				{
					using TcpClient socket = await listener.AcceptTcpClientAsync();
					using var tls = new SslStream(socket.GetStream(), false);
					try
					{
						await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
						return await tls.ReadAsync(new byte[4096].AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(15));
					}
					catch (AuthenticationException) { return 0; }
					catch (IOException) { return 0; }
				});
				var settings = RecoverySettings(url);
				using (var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, settings))
				{
					if (failure == "lookup-failure")
					{
						using DataContext database = Open(path);
						database.Database.ExecuteSqlRaw("DROP TABLE \"ServerCertificateEnrollments\"");
					}
					InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() =>
						RecoverUnverifiedSequence(connection));
					Assert.IsInstanceOfType<System.ServiceModel.CommunicationException>(error.InnerException);
				}
				Assert.AreEqual(0, await server.WaitAsync(TimeSpan.FromSeconds(15)));
				using DataContext verify = Open(path);
				Assert.AreEqual(owner, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				listener.Stop();
				if (server != null && !server.IsCompleted)
				{
					try { await server; }
					catch (SocketException) { }
				}
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("wrong-ack")]
		[DataRow("mismatch")]
		[DataRow("server-changed")]
		[DataRow("status-unavailable")]
		public async Task PinnedRecoveryKeepsOwnershipWhenRemoteVerificationFails(string failure)
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Task<string[]> server = null;
			try
			{
				using (DataContext database = Open(path))
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.CertificateFingerprint, fingerprint));
				server = Task.Run(async () =>
				{
					var requests = new string[failure == "wrong-ack" || failure == "server-changed" ? 1 : 2];
					for (int index = 0; index < requests.Length; index++)
					{
						using TcpClient socket = await listener.AcceptTcpClientAsync();
						using var tls = new SslStream(socket.GetStream(), false);
						await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
						requests[index] = await ReadRequest(tls);
						if (index == 0)
						{
							if (failure == "server-changed")
							{
								using DataContext database = Open(path);
								database.Set<ServerEntity>().Where(item => item.ServerId == 9)
									.ExecuteUpdate(set => set.SetProperty(item => item.Password, "changed-test-value"));
							}
							await WriteResponse(tls, "FenceServerCertificateOperation",
								new ServerCertificateCoordinationAcknowledgement
								{
									Operation = "fence",
									OperationId = failure == "wrong-ack" ? Guid.NewGuid() : owner
								});
						}
						else if (failure == "status-unavailable")
						{
							byte[] response = Encoding.ASCII.GetBytes(
								"HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
							await tls.WriteAsync(response.AsMemory());
							await tls.FlushAsync();
						}
						else
							await WriteResponse(tls, "GetCoordinatedServerCertificateStatus",
								new ServerCertificateActivationStatus
								{
									CurrentCertificateFingerprint = failure == "mismatch" ? new string('B', 64) : fingerprint
								});
					}
					return requests;
				});
				var settings = RecoverySettings(url);
				using (var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, settings))
				{
					InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() =>
						RecoverUnverifiedSequence(connection));
					if (failure == "wrong-ack")
						Assert.IsInstanceOfType<InvalidDataException>(error.InnerException);
					else if (failure == "status-unavailable")
						Assert.IsInstanceOfType<System.ServiceModel.CommunicationException>(error.InnerException);
					else
						StringAssert.Contains(error.InnerException.Message,
							failure == "mismatch" ? "do not match" : "Server connection changed");
				}
				string[] received = await server.WaitAsync(TimeSpan.FromSeconds(15));
				foreach (string message in received)
					AssertRequestSignature(message, settings.ServerPassword);
				using DataContext verify = Open(path);
				Assert.AreEqual(owner, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
				Assert.AreEqual(fingerprint, verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				listener.Stop();
				if (server != null && !server.IsCompleted)
				{
					try { await server; }
					catch (SocketException) { }
				}
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("url", false)]
		[DataRow("password", false)]
		[DataRow("pin", false)]
		[DataRow("core", false)]
		[DataRow("url", true)]
		[DataRow("password", true)]
		[DataRow("pin", true)]
		[DataRow("core", true)]
		public void RecoveryConnectionRechecksRegisteredServerBeforeEachRemoteCall(string changed, bool readStatus)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using (DataContext database = Open(path))
				{
					var server = database.Set<ServerEntity>().Where(item => item.ServerId == 9);
					if (changed == "url")
						server.ExecuteUpdate(set => set.SetProperty(item => item.ServerUrl, "https://other.example.test"));
					else if (changed == "password")
						server.ExecuteUpdate(set => set.SetProperty(item => item.Password, "changed-test-value"));
					else if (changed == "core")
						server.ExecuteUpdate(set => set.SetProperty(item => item.IsCore, true));
					else
						server.ExecuteUpdate(set => set.SetProperty(item => item.CertificateFingerprint, new string('B', 64)));
				}
				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
				{
					if (readStatus)
						connection.ReadStatus(owner);
					else
						connection.Fence(owner);
				});
				StringAssert.Contains(failure.Message, "Server connection changed");
				using DataContext verify = Open(path);
				Assert.AreEqual(owner, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("url")]
		[DataRow("password")]
		[DataRow("pin")]
		public void RecoveryConnectionRejectsAChangedRegisteredServerBeforeFencing(string changed)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using (DataContext database = Open(path))
				{
					var server = database.Set<ServerEntity>().Where(item => item.ServerId == 9);
					if (changed == "url")
						server.ExecuteUpdate(set => set.SetProperty(item => item.ServerUrl, "https://other.example.test"));
					else if (changed == "password")
						server.ExecuteUpdate(set => set.SetProperty(item => item.Password, "changed-test-value"));
					else
						server.ExecuteUpdate(set => set.SetProperty(item => item.CertificateFingerprint, new string('B', 64)));
				}
				InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
					RecoverUnverifiedSequence(connection));
				StringAssert.Contains(failure.InnerException.Message, "connection changed");
				using DataContext verify = Open(path);
				Assert.AreEqual(owner, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
			}
			finally
			{
				File.Delete(path);
			}
		}

		private static ServerProxyConfigurator RecoverySettings(string url) =>
			new ServerProxyConfigurator
			{
				ServerUrl = url,
				ServerPassword = Cryptor.SHA1("test-value"),
				UseServerRequestAuthentication = true,
				ProviderSettings = new ServiceProviderSettings
				{
					ProviderGroupID = 1,
					ProviderCode = "test-os",
					ProviderType = "test-os-provider"
				},
				Timeout = 10
			};

		private static X509Certificate2 CreateTransportCertificate()
		{
			using var key = RSA.Create(2048);
			var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			using X509Certificate2 generated = request.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
			return X509CertificateLoader.LoadPkcs12(
				generated.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet);
		}

		private static async Task<string> ReadRequest(SslStream tls)
		{
			using var data = new MemoryStream();
			byte[] buffer = new byte[4096];
			int headerEnd = -1;
			int length = -1;
			while (true)
			{
				int count = await tls.ReadAsync(buffer.AsMemory());
				if (count == 0)
					throw new EndOfStreamException("The recovery request was incomplete.");
				data.Write(buffer, 0, count);
				string text = Encoding.UTF8.GetString(data.ToArray());
				if (headerEnd < 0 && (headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal)) >= 0)
					length = int.Parse(Header(text, "Content-Length"));
				if (headerEnd >= 0 && data.Length >= headerEnd + 4 + length)
					return text;
			}
		}

		private static string Header(string request, string name) =>
			request.Split("\r\n").First(line => line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))
				.Substring(name.Length + 1).Trim();

		private static void AssertRequestSignature(string request, string secret)
		{
			string resource = request.Split("\r\n")[0].Split(' ')[1];
			string action = Header(request, "SOAPAction").Trim('"');
			string expected = ServerRequestAuthentication.ComputeSignature(secret, action, resource,
				Header(request, ServerRequestAuthentication.TimestampHeaderName),
				Header(request, ServerRequestAuthentication.NonceHeaderName),
				Header(request, ServerRequestAuthentication.KeyIdHeaderName), "");
			Assert.AreEqual(expected, Header(request, ServerRequestAuthentication.SignatureHeaderName));
		}

		private static async Task WriteResponse<T>(SslStream tls, string operation, T result)
		{
			const string ns = "http://smbsaas/fusecp/server/";
			using var bodyText = new StringWriter();
			using (XmlWriter writer = XmlWriter.Create(bodyText, new XmlWriterSettings { OmitXmlDeclaration = true }))
			{
				writer.WriteStartElement("s", "Envelope", "http://schemas.xmlsoap.org/soap/envelope/");
				writer.WriteStartElement("s", "Body", "http://schemas.xmlsoap.org/soap/envelope/");
				writer.WriteStartElement(operation + "Response", ns);
				new DataContractSerializer(typeof(T), operation + "Result", ns).WriteObject(writer, result);
				writer.WriteEndElement();
				writer.WriteEndElement();
				writer.WriteEndElement();
			}
			byte[] body = Encoding.UTF8.GetBytes(bodyText.ToString());
			byte[] headers = Encoding.ASCII.GetBytes(
				$"HTTP/1.1 200 OK\r\nContent-Type: text/xml; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
			await tls.WriteAsync(headers.AsMemory());
			await tls.WriteAsync(body.AsMemory());
			await tls.FlushAsync();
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
				recovery = Task.Run(() => RecoverUnverifiedSequence(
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
			bool complete = false;
			try
			{
				using DataContext database = Open(path);
				database.Database.EnsureCreated();
				if (!database.Set<ResourceGroup>().Any(group => group.GroupId == 1))
					database.Set<ResourceGroup>().Add(new ResourceGroup { GroupId = 1, GroupName = "OS", GroupOrder = 1 });
				database.Set<ServerEntity>().Add(new ServerEntity
				{
					ServerId = 9,
					ServerName = "Test server",
					ServerUrl = ServerUrl,
					Password = CryptoUtils.EncryptServerPassword("test-value"),
					OSPlatform = OSPlatform.Windows,
					CertificateFingerprint = Pin
				});
				database.Set<Provider>().Add(new Provider
				{
					ProviderId = 90001,
					GroupId = 1,
					ProviderName = "test-os",
					DisplayName = "Test OS",
					ProviderType = "test-os-provider"
				});
				database.Set<Service>().Add(new Service
				{
					ServiceId = 90001,
					ServerId = 9,
					ProviderId = 90001,
					ServiceName = "Test OS"
				});
				database.SaveChanges();
				database.Context.ChangeTracker.Clear();
				owner = Guid.NewGuid();
				Assert.IsTrue(ServerCertificateOperationStore.TryBegin(database, 9, owner, kind));
				complete = true;
				return path;
			}
			finally
			{
				if (!complete)
					File.Delete(path);
			}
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
