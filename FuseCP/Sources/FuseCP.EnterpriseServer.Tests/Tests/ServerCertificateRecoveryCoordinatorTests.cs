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
		public void LinuxActivationProceedsPastFeatureGate()
		{
			bool opened = false;
			Func<DataContext> open = () => { opened = true; throw new InvalidOperationException("Unexpected database access."); };
			MethodInfo activate = typeof(ServerCertificateRecoveryConnection).GetMethod(
				"ActivateLinux", BindingFlags.Static | BindingFlags.NonPublic);
			TargetInvocationException failure = Assert.ThrowsExactly<TargetInvocationException>(() =>
				activate.Invoke(null, new object[] { open, 9, new ServerProxyConfigurator(), Guid.NewGuid(), Pin }));
			Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
			StringAssert.Contains(failure.InnerException.Message, "Unexpected database access");
			Assert.IsTrue(opened);
		}

		[TestMethod]
		public void LinuxRecoveryProceedsPastFeatureGate()
		{
			bool opened = false;
			Func<DataContext> open = () => { opened = true; throw new InvalidOperationException("Unexpected database access."); };
			MethodInfo recover = typeof(ServerCertificateRecoveryConnection).GetMethod(
				"RecoverLinux", BindingFlags.Static | BindingFlags.NonPublic);
			TargetInvocationException failure = Assert.ThrowsExactly<TargetInvocationException>(() =>
				recover.Invoke(null, new object[] { open, 9 }));
			Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
			StringAssert.Contains(failure.InnerException.Message, "Unexpected database access");
			Assert.IsTrue(opened);
		}

		[TestMethod]
		[DataRow("legacy")]
		[DataRow("missing-helper")]
		[DataRow("changed-service")]
		[DataRow("windows")]
		[DataRow("missing-secret")]
		public void RegisteredRecoveryRejectsUnprovenTargetsBeforeRemoteWork(string scenario)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				Guid? helper = scenario == "missing-helper" ? null : Guid.NewGuid();
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.OSPlatform, scenario == "windows" ? OSPlatform.Windows : OSPlatform.Linux)
						.SetProperty(item => item.Password, scenario == "missing-secret" ? "" : CryptoUtils.EncryptServerPassword("test-value")));
					database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
						.SetProperty(item => item.Kind, scenario == "legacy" ? "Activation" : "Identified:Activation")
						.SetProperty(item => item.TargetServerUrl, ServerUrl)
						.SetProperty(item => item.TargetServerFingerprint, Pin)
						.SetProperty(item => item.TargetIssuedFingerprint, new string('B', 64))
						.SetProperty(item => item.TargetServiceId, scenario == "changed-service" ? 99999 : 90001)
						.SetProperty(item => item.TargetProviderId, 90001)
						.SetProperty(item => item.TargetProviderType, "test-os-provider")
						.SetProperty(item => item.TargetHelperIdentity, helper));
				}
				MethodInfo run = typeof(ServerCertificateRecoveryConnection).GetMethod(
					"RunRegisteredIdentifiedRecovery", BindingFlags.Static | BindingFlags.NonPublic);
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					InvokeMethod(run, null, new object[] { (Func<DataContext>)(() => Open(path)), 9 }));
				using DataContext verify = Open(path);
				Assert.AreEqual(owner, verify.Set<ServerCertificateOperation>().AsNoTracking().Single().OperationId);
				Assert.AreEqual(Pin, verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				File.Delete(path);
			}
		}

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
					RotateConfigurationIdentity(database);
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
					RotateConfigurationIdentity(database);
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
		[DataRow("enabled")]
		[DataRow("root-domain")]
		[DataRow("username")]
		[DataRow("password")]
		[DataRow("parent-domain")]
		[DataRow("domain-controller")]
		public void RecoveryConnectionRejectsChangedRemoteServerSettings(string changed)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			try
			{
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using (DataContext database = Open(path))
				{
					var server = database.Set<ServerEntity>().Where(item => item.ServerId == 9);
					if (changed == "enabled")
						server.ExecuteUpdate(set => set.SetProperty(item => item.ADEnabled, true));
					else if (changed == "root-domain")
						server.ExecuteUpdate(set => set.SetProperty(item => item.ADRootDomain, "changed.test"));
					else if (changed == "username")
						server.ExecuteUpdate(set => set.SetProperty(item => item.ADUsername, "changed-test-user"));
					else if (changed == "password")
					{
						string password = CryptoUtils.Encrypt("changed-test-password");
						server.ExecuteUpdate(set => set.SetProperty(item => item.ADPassword, password));
					}
					else if (changed == "parent-domain")
						server.ExecuteUpdate(set => set.SetProperty(item => item.ADParentDomain, "changed.test"));
					else
						server.ExecuteUpdate(set => set.SetProperty(item => item.ADParentDomainController, "changed.test"));
					RotateConfigurationIdentity(database);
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
				var enrollment = SeedIdentifiedPreflight(path, helper);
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
					{
						database.Set<Provider>().Where(item => item.ProviderId == 90001).ExecuteUpdate(set =>
							set.SetProperty(item => item.ProviderType, "different-provider"));
						RotateConfigurationIdentity(database);
					}
				}
				Assert.ThrowsExactly<InvalidOperationException>(() => StartIdentifiedActivation(
					connection, failure == "stale-owner" ? Guid.NewGuid() : owner,
					failure == "wrong-helper" ? Guid.NewGuid() : helper, enrollment));
				using DataContext verify = Open(path);
				Assert.AreEqual("Identified:Preflight", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("missing")]
		[DataRow("different-fingerprint")]
		[DataRow("already-pinned")]
		[DataRow("wrong-host")]
		[DataRow("expired")]
		[DataRow("not-yet-valid")]
		[DataRow("revoked")]
		[DataRow("different-certificate")]
		public void IdentifiedStartRejectsUnverifiedIssuedCertificate(string failure)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			try
			{
				var enrollment = SeedIdentifiedPreflight(path, helper);
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using (DataContext database = Open(path))
				{
					if (failure == "missing")
						enrollment.KeyId = Guid.NewGuid();
					else if (failure == "different-fingerprint")
						enrollment.Fingerprint = new string('B', 64);
					else if (failure == "already-pinned")
						enrollment.Fingerprint = Pin;
					else if (failure == "wrong-host")
						database.Set<ServerCertificateEnrollment>().ExecuteUpdate(set =>
							set.SetProperty(item => item.ServerUrl, "https://other.example.test"));
					else if (failure == "expired")
						database.Set<ServerCertificateEnrollment>().ExecuteUpdate(set =>
							set.SetProperty(item => item.NotAfterUtc, DateTime.UtcNow.AddMinutes(-1)));
					else if (failure == "not-yet-valid")
						database.Set<ServerCertificateEnrollment>().ExecuteUpdate(set =>
							set.SetProperty(item => item.NotBeforeUtc, DateTime.UtcNow.AddMinutes(1)));
					else if (failure == "revoked")
						database.Set<ServerCertificateEnrollment>().ExecuteUpdate(set =>
							set.SetProperty(item => item.RevokedUtc, DateTime.UtcNow));
					else if (failure == "different-certificate")
					{
						using X509Certificate2 certificate = CreateTransportCertificate();
						byte[] bytes = certificate.Export(X509ContentType.Cert);
						database.Set<ServerCertificateEnrollment>().ExecuteUpdate(set =>
							set.SetProperty(item => item.Certificate, bytes));
					}
				}
				Assert.ThrowsExactly<InvalidOperationException>(() => StartIdentifiedActivation(connection, owner, helper, enrollment));
				using DataContext verify = Open(path);
				ServerCertificateOperation record = verify.Set<ServerCertificateOperation>().AsNoTracking().Single();
				Assert.AreEqual("Identified:Enabling", record.Kind);
				Assert.IsNull(record.TargetIssuedFingerprint);
				Assert.AreEqual(Pin, verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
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
				var enrollment = SeedIdentifiedPreflight(path, helper);
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				if (startFirst)
				{
					StartIdentifiedActivation(connection, owner, helper, enrollment);
					Assert.ThrowsExactly<InvalidOperationException>(() => connection.ReleaseActivationIdentityPreflight(owner));
				}
				else
				{
					connection.ReleaseActivationIdentityPreflight(owner);
					Assert.ThrowsExactly<InvalidOperationException>(() => StartIdentifiedActivation(connection, owner, helper, enrollment));
				}
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void IdentifiedStartDatabaseFailurePreservesEnablement()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			try
			{
				var enrollment = SeedIdentifiedPreflight(path, helper);
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using (DataContext database = Open(path))
					database.Database.ExecuteSqlRaw(
						"CREATE TRIGGER \"FailIdentifiedStart\" BEFORE UPDATE ON \"ServerCertificateOperations\" " +
						"WHEN NEW.\"Kind\" = 'Identified:Activation' " +
						"BEGIN SELECT RAISE(ABORT, 'simulated start failure'); END;");
				Assert.ThrowsExactly<Microsoft.Data.Sqlite.SqliteException>(() => StartIdentifiedActivation(connection, owner, helper, enrollment));
				using DataContext verify = Open(path);
				ServerCertificateOperation record = verify.Set<ServerCertificateOperation>().AsNoTracking().Single();
				Assert.AreEqual("Identified:Enabling", record.Kind);
				Assert.AreEqual(helper, record.TargetHelperIdentity);
				Assert.IsNull(record.TargetIssuedFingerprint);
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
				var enrollment = SeedIdentifiedPreflight(path, helper);
				using var starter = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using var releaser = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				using var barrier = new Barrier(2);
				Task<bool> start = Task.Run(() => AttemptIdentifiedTransition(
					barrier, () => StartIdentifiedActivation(starter, owner, helper, enrollment)));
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
					Assert.AreEqual(enrollment.Fingerprint, record.TargetIssuedFingerprint);
					Assert.ThrowsExactly<InvalidOperationException>(() => releaser.ReleaseActivationIdentityPreflight(owner));
				}
				else
				{
					Assert.IsNull(record);
					Assert.ThrowsExactly<InvalidOperationException>(() => StartIdentifiedActivation(starter, owner, helper, enrollment));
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

		private static (Guid KeyId, string Fingerprint) SeedIdentifiedPreflight(string path, Guid helper)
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
			using var key = RSA.Create(2048);
			var request = new CertificateRequest("CN=server.example.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			var names = new SubjectAlternativeNameBuilder();
			names.AddDnsName("server.example.test");
			request.CertificateExtensions.Add(names.Build());
			using X509Certificate2 certificate = request.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
			Guid keyId = Guid.NewGuid();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			database.Set<ServerCertificateEnrollment>().Add(new ServerCertificateEnrollment
			{
				ServerId = 9,
				ServerName = "Test server",
				ServerUrl = ServerUrl,
				KeyId = keyId,
				Certificate = certificate.Export(X509ContentType.Cert),
				AuthorityCertificate = certificate.Export(X509ContentType.Cert),
				CertificateThumbprint = fingerprint,
				AuthorityThumbprint = fingerprint,
				IssuedUtc = DateTime.UtcNow,
				NotBeforeUtc = DateTime.UtcNow.AddMinutes(-5),
				NotAfterUtc = DateTime.UtcNow.AddHours(1)
			});
			database.SaveChanges();
			return (keyId, fingerprint);
		}

		private static void StartIdentifiedActivation(
			ServerCertificateRecoveryConnection connection, Guid owner, Guid helper, (Guid KeyId, string Fingerprint) enrollment)
		{
			MethodInfo mark = typeof(ServerCertificateRecoveryConnection).GetMethod(
				"MarkIdentifiedCoordinationEnabling", BindingFlags.Instance | BindingFlags.NonPublic)
				?? throw new InvalidOperationException("The staged identified enablement transition was not found.");
			InvokeMethod(mark, connection, new object[] { owner, helper });
			MethodInfo method = typeof(ServerCertificateRecoveryConnection).GetMethod(
				"StartIdentifiedActivation", BindingFlags.Instance | BindingFlags.NonPublic)
				?? throw new InvalidOperationException("The staged identified transition was not found.");
			try
			{
				method.Invoke(connection, new object[] { owner, helper, enrollment.KeyId, enrollment.Fingerprint });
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
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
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
						using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
						using var tls = new SslStream(socket.GetStream(), false);
						await AuthenticateServer(tls, certificate, shutdown.Token);
						requests[index] = await ReadRequest(tls, shutdown.Token);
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
						await WriteResponse(shutdown.Token, tls, "PrepareServerCertificateHelperIdentity",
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
				await StopServerAsync(shutdown, server, path);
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
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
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
					using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
					using var tls = new SslStream(socket.GetStream(), false);
					await AuthenticateServer(tls, certificate, shutdown.Token);
					await ReadRequest(tls, shutdown.Token);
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
						if (failure != "database-error")
							RotateConfigurationIdentity(database);
					}
					await WriteResponse(shutdown.Token, tls, "PrepareServerCertificateHelperIdentity",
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
				await StopServerAsync(shutdown, server, path);
			}
		}

		[TestMethod]
		public async Task ReleasedIdentifiedPreflightCannotBindALateHelperResponse()
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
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
					using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
					using var tls = new SslStream(socket.GetStream(), false);
					await AuthenticateServer(tls, certificate, shutdown.Token);
					await ReadRequest(tls, shutdown.Token);
					entered.Set();
					if (!release.Wait(TimeSpan.FromSeconds(30)))
						throw new TimeoutException("The prepared identity response was not released.");
					await WriteResponse(shutdown.Token, tls, "PrepareServerCertificateHelperIdentity",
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
				await StopServerAsync(shutdown, server, path);
			}
		}

		[TestMethod]
		public async Task IdentifiedClientUsesPinnedAuthenticatedTransportAndPreservesAcknowledgements()
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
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
						using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
						using var tls = new SslStream(socket.GetStream(), false);
						await AuthenticateServer(tls, certificate, shutdown.Token);
						requests[index] = await ReadRequest(tls, shutdown.Token);
						if (index == 0)
							await WriteResponse(shutdown.Token, tls, "PrepareServerCertificateHelperIdentity", Ack("prepare-helper-identity"));
						else if (index == 1)
							await WriteResponse(shutdown.Token, tls, "FenceIdentifiedServerCertificateOperation", Ack("fence-identified"));
						else
							await WriteResponse(shutdown.Token, tls, "GetIdentifiedServerCertificateStatus", new ServerCertificateIdentifiedStatusResult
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
				await StopServerAsync(shutdown, server);
			}
		}

		[TestMethod]
		[DataRow("success")]
		[DataRow("bad-enable")]
		[DataRow("lost-enable")]
		[DataRow("retry-enable")]
		[DataRow("retry-wrong-helper")]
		[DataRow("retry-stale-owner")]
		[DataRow("revoked-before-start")]
		[DataRow("lost-activation")]
		[DataRow("wrong-result")]
		[DataRow("stale-owner")]
		[DataRow("wrong-status")]
		[DataRow("changed-ad-settings")]
		[DataRow("database-failure")]
		public async Task IdentifiedActivationRecordsEvidenceBeforeRemoteMutation(string scenario)
		{
			using X509Certificate2 previous = CreateTransportCertificate();
			using X509Certificate2 issued = CreateIpTransportCertificate();
			string previousPin = previous.GetCertHashString(HashAlgorithmName.SHA256);
			string issuedPin = issued.GetCertHashString(HashAlgorithmName.SHA256);
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid oldOwner);
			Guid operationId = Guid.NewGuid();
			Guid replacementOwner = Guid.NewGuid();
			Guid helper = Guid.NewGuid();
			Guid keyId = Guid.NewGuid();
			Task<string[]> server = null;
			try
			{
				using (DataContext database = Open(path))
				{
					ServerCertificateOperationStore.Complete(database, 9, oldOwner);
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.OSPlatform, OSPlatform.Linux)
						.SetProperty(item => item.CertificateFingerprint, previousPin));
					database.Set<ServerCertificateEnrollment>().Add(new ServerCertificateEnrollment
					{
						ServerId = 9,
						ServerName = "Test server",
						ServerUrl = url,
						KeyId = keyId,
						Certificate = issued.Export(X509ContentType.Cert),
						AuthorityCertificate = issued.Export(X509ContentType.Cert),
						CertificateThumbprint = issuedPin,
						AuthorityThumbprint = issuedPin,
						IssuedUtc = DateTime.UtcNow,
						NotBeforeUtc = DateTime.UtcNow.AddMinutes(-5),
						NotAfterUtc = DateTime.UtcNow.AddHours(1)
					});
					database.SaveChanges();
				}
				bool retry = scenario.StartsWith("retry-", StringComparison.Ordinal);
				int count = scenario == "retry-enable" ? 7 : retry ? 3 :
					scenario == "bad-enable" || scenario == "lost-enable" || scenario == "revoked-before-start" ? 2 :
					scenario == "lost-activation" || scenario == "wrong-result" || scenario == "stale-owner" ? 3 : 5;
				server = Task.Run(async () =>
				{
					var requests = new string[count];
					for (int index = 0; index < count; index++)
					{
						int step = retry && index >= 2 ? index - 2 : index;
						using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
						using var tls = new SslStream(socket.GetStream(), false);
						await AuthenticateServer(tls, step < 3 ? previous : issued, shutdown.Token);
						requests[index] = await ReadRequest(tls, shutdown.Token);
						using (DataContext database = Open(path))
						{
							ServerCertificateOperation operation = database.Set<ServerCertificateOperation>().AsNoTracking().Single();
							Assert.AreEqual(operationId, operation.OperationId);
							Assert.AreEqual(index == 0 ? "Identified:Preflight" :
								step < 2 ? "Identified:Enabling" : "Identified:Activation", operation.Kind);
							Assert.AreEqual(step < 2 ? null : issuedPin, operation.TargetIssuedFingerprint);
							if (step == 1 && scenario == "revoked-before-start")
								database.Set<ServerCertificateEnrollment>().ExecuteUpdate(set =>
									set.SetProperty(item => item.RevokedUtc, DateTime.UtcNow));
							if (step == 2 && scenario == "stale-owner")
								database.Set<ServerCertificateOperation>().ExecuteUpdate(set =>
									set.SetProperty(item => item.OperationId, replacementOwner));
							if (index == 2 && scenario == "retry-stale-owner")
								database.Set<ServerCertificateOperation>().ExecuteUpdate(set =>
									set.SetProperty(item => item.OperationId, replacementOwner));
							if (step == 4 && scenario == "database-failure")
								database.Database.ExecuteSqlRaw(
									"CREATE TRIGGER \"FailActivationPin\" BEFORE UPDATE OF \"CertificateFingerprint\" ON \"Servers\" " +
									"BEGIN SELECT RAISE(ABORT, 'simulated pin failure'); END;");
							if (step == 4 && scenario == "changed-ad-settings")
							{
								database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set =>
									set.SetProperty(item => item.ADUsername, "changed-test-user"));
								RotateConfigurationIdentity(database);
							}
						}
						var acknowledgement = new ServerCertificateIdentifiedAcknowledgement
						{
							Operation = step == 0 ? "prepare-helper-identity" : step == 1 ? "enable-coordination-identified" :
								step == 2 ? "activate-identified" : step == 3 ? "fence-identified" : "status-identified",
							OperationId = operationId,
							HelperIdentity = step == 1 && scenario == "bad-enable" ||
								index == 2 && scenario == "retry-wrong-helper" ? Guid.NewGuid() : helper
						};
						if (step == 0)
							await WriteResponse(shutdown.Token, tls, "PrepareServerCertificateHelperIdentity", acknowledgement);
						else if (step == 1 && (scenario == "lost-enable" || retry && index == 1))
						{
							if (scenario == "lost-enable")
								break;
						}
						else if (step == 1)
							await WriteResponse(shutdown.Token, tls, "EnableIdentifiedServerCertificateCoordination", acknowledgement);
						else if (step == 2)
						{
							if (scenario == "lost-activation")
								break;
							await WriteResponse(shutdown.Token, tls, "ActivateIdentifiedServerCertificate", new ServerCertificateIdentifiedActivationResult
							{
								Acknowledgement = acknowledgement,
								Activation = new ServerCertificateActivationResult
								{
									CertificateFingerprint = scenario == "wrong-result" ? Pin : issuedPin,
									PreviousCertificateFingerprint = previousPin
								}
							});
						}
						else if (step == 3)
							await WriteResponse(shutdown.Token, tls, "FenceIdentifiedServerCertificateOperation", acknowledgement);
						else
							await WriteResponse(shutdown.Token, tls, "GetIdentifiedServerCertificateStatus", new ServerCertificateIdentifiedStatusResult
							{
								Acknowledgement = acknowledgement,
								Status = new ServerCertificateActivationStatus
								{
									CurrentCertificateFingerprint = issuedPin,
									PreviousCertificateFingerprint = previousPin,
									CanRollback = true,
									ActivationOperationId = scenario == "wrong-status" ? Guid.NewGuid() : operationId,
									RetainedJournalVersion = 2
								}
							});
					}
					return requests;
				});
				var settings = RecoverySettings(url);
				MethodInfo run = typeof(ServerCertificateRecoveryConnection).GetMethod(
					"RunIdentifiedActivation", BindingFlags.Static | BindingFlags.NonPublic)
					?? throw new InvalidOperationException("The staged identified activation sequence was not found.");
				object[] args = { (Func<DataContext>)(() => Open(path)), 9, settings, operationId, keyId, issuedPin };
				if (scenario == "success")
				{
					var result = (ServerCertificateActivationResult)InvokeMethod(run, null, args);
					Assert.AreEqual(issuedPin, result.CertificateFingerprint);
					Assert.AreEqual(previousPin, result.PreviousCertificateFingerprint);
				}
				else
				{
					InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => InvokeMethod(run, null, args));
					StringAssert.Contains(failure.Message, operationId.ToString());
					if (retry)
					{
						using (DataContext pending = Open(path))
							Assert.AreEqual("Identified:Enabling", pending.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
						if (scenario == "retry-enable")
						{
							var result = (ServerCertificateActivationResult)InvokeMethod(run, null, args);
							Assert.AreEqual(issuedPin, result.CertificateFingerprint);
						}
						else
							Assert.ThrowsExactly<InvalidOperationException>(() => InvokeMethod(run, null, args));
					}
				}
				string[] received = await server.WaitAsync(TimeSpan.FromSeconds(15));
				foreach (string message in received)
				{
					AssertRequestSignature(message, settings.ServerPassword);
					StringAssert.Contains(message, operationId.ToString());
				}
				if (count >= 3 && (!retry || scenario == "retry-enable"))
				{
					string activationRequest = received[scenario == "retry-enable" ? 4 : 2];
					StringAssert.Contains(Header(activationRequest, "SOAPAction"), "ActivateIdentifiedServerCertificate");
					StringAssert.Contains(activationRequest, issuedPin);
					StringAssert.Contains(activationRequest, previousPin);
					StringAssert.Contains(activationRequest, keyId.ToString());
				}
				using DataContext verify = Open(path);
				ServerCertificateOperation remaining = verify.Set<ServerCertificateOperation>().AsNoTracking().SingleOrDefault();
				if (scenario == "success" || scenario == "retry-enable")
					Assert.IsNull(remaining);
				else
				{
					Assert.IsNotNull(remaining);
					Assert.AreEqual(scenario == "stale-owner" || scenario == "retry-stale-owner" ? replacementOwner : operationId, remaining.OperationId);
					bool stillEnabling = count == 2 || retry;
					Assert.AreEqual(stillEnabling ? "Identified:Enabling" : "Identified:Activation", remaining.Kind);
					Assert.AreEqual(stillEnabling ? null : issuedPin, remaining.TargetIssuedFingerprint);
					using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, settings);
					Assert.ThrowsExactly<InvalidOperationException>(() => connection.ReleaseActivationIdentityPreflight(operationId));
				}
				Assert.AreEqual(scenario == "success" || scenario == "retry-enable" ? issuedPin : previousPin,
					verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				await StopServerAsync(shutdown, server, path);
			}
		}

		[TestMethod]
		[DataRow("previous")]
		[DataRow("issued")]
		[DataRow("issued-current-pin")]
		[DataRow("unknown")]
		[DataRow("revoked")]
		[DataRow("changed-in-handshake")]
		[DataRow("wrong-operation")]
		[DataRow("wrong-rollback")]
		[DataRow("no-rollback")]
		[DataRow("unknown-status")]
		[DataRow("complete")]
		[DataRow("complete-already-pinned")]
		[DataRow("complete-stale-owner")]
		[DataRow("complete-revoked")]
		[DataRow("complete-pin-failure")]
		[DataRow("complete-evidence-race")]
		[DataRow("complete-bad-helper-ack")]
		[DataRow("complete-previous")]
		[DataRow("previous-only-issued")]
		public async Task IdentifiedRecoveryUsesOnlyRecordedPinsAndAuthenticatedRequests(string peer)
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string livePin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			bool previousActive = peer == "previous" || peer == "complete-previous";
			bool completing = peer.StartsWith("complete", StringComparison.Ordinal);
			bool previousOnlyCompletion = peer == "previous-only-issued";
			string previousPin = previousActive ? livePin : Pin;
			string issuedPin = previousActive || peer == "unknown" ? new string('B', 64) : livePin;
			string registeredPin = peer == "issued-current-pin" || peer == "complete-already-pinned" ? issuedPin : previousPin;
			bool blocked = peer == "unknown" || peer == "revoked" ||
				peer == "changed-in-handshake" || peer == "complete-previous" || previousOnlyCompletion;
			bool badHelperAck = peer == "complete-bad-helper-ack";
			bool invalidStatus = peer == "wrong-operation" || peer == "wrong-rollback" ||
				peer == "no-rollback" || peer == "unknown-status";
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			Task<string[]> server = null;
			try
			{
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.OSPlatform, OSPlatform.Linux)
						.SetProperty(item => item.CertificateFingerprint, registeredPin));
					database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
						.SetProperty(item => item.Kind, "Identified:Activation")
						.SetProperty(item => item.TargetServerUrl, url)
						.SetProperty(item => item.TargetServerFingerprint, previousPin)
						.SetProperty(item => item.TargetIssuedFingerprint, issuedPin)
						.SetProperty(item => item.TargetServiceId, 90001)
						.SetProperty(item => item.TargetProviderId, 90001)
						.SetProperty(item => item.TargetProviderType, "test-os-provider")
						.SetProperty(item => item.TargetHelperIdentity, helper));
					if (peer == "revoked")
					{
						ServerCertificateEnrollment revoked = RevokedEnrollment();
						revoked.CertificateThumbprint = livePin;
						database.Set<ServerCertificateEnrollment>().Add(revoked);
						database.SaveChanges();
					}
					if (peer == "complete-pin-failure")
						database.Database.ExecuteSqlRaw(
							"CREATE TRIGGER \"FailRecoveryPin\" BEFORE UPDATE OF \"CertificateFingerprint\" ON \"Servers\" " +
							"BEGIN SELECT RAISE(ABORT, 'simulated pin failure'); END;");
					if (peer == "complete-evidence-race")
						database.Database.ExecuteSqlRaw(
							"CREATE TRIGGER \"ChangeRecoveryTarget\" AFTER UPDATE OF \"Kind\" ON \"ServerCertificateOperations\" " +
							"WHEN NEW.\"Kind\" = 'Identified:Completing' BEGIN " +
							"UPDATE \"ServerCertificateOperations\" SET \"TargetProviderType\" = 'changed' WHERE \"ServerID\" = NEW.\"ServerID\"; END;");
				}
				server = Task.Run(async () =>
				{
					var requests = new string[blocked || badHelperAck ? 1 : 2];
					for (int index = 0; index < requests.Length; index++)
					{
						using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
						using var tls = new SslStream(socket.GetStream(), false);
						try
						{
							if (peer == "changed-in-handshake")
							{
								using DataContext database = Open(path);
								database.Set<ServerCertificateOperation>().ExecuteUpdate(set =>
									set.SetProperty(item => item.TargetIssuedFingerprint, new string('C', 64)));
							}
							await AuthenticateServer(tls, certificate, shutdown.Token);
							if (blocked)
							{
								int count = await tls.ReadAsync(new byte[4096].AsMemory(), shutdown.Token).AsTask()
									.WaitAsync(TimeSpan.FromSeconds(15));
								requests[index] = count.ToString();
								break;
							}
							requests[index] = await ReadRequest(tls, shutdown.Token);
							var acknowledgement = new ServerCertificateIdentifiedAcknowledgement
							{
								Operation = index == 0 ? "fence-identified" : "status-identified",
								OperationId = owner,
								HelperIdentity = badHelperAck ? Guid.NewGuid() : helper
							};
							if (index == 0)
								await WriteResponse(shutdown.Token, tls, "FenceIdentifiedServerCertificateOperation", acknowledgement);
							else
							{
								if (peer == "complete-stale-owner" || peer == "complete-revoked")
								{
									using DataContext database = Open(path);
									if (peer == "complete-stale-owner")
									{
										Guid replacement = Guid.NewGuid();
										database.Set<ServerCertificateOperation>().ExecuteUpdate(set =>
											set.SetProperty(item => item.OperationId, replacement));
									}
									else
									{
										ServerCertificateEnrollment revoked = RevokedEnrollment();
										revoked.CertificateThumbprint = livePin;
										database.Set<ServerCertificateEnrollment>().Add(revoked);
										database.SaveChanges();
									}
								}
								await WriteResponse(shutdown.Token, tls, "GetIdentifiedServerCertificateStatus", new ServerCertificateIdentifiedStatusResult
								{
									Acknowledgement = acknowledgement,
									Status = new ServerCertificateActivationStatus
									{
										CurrentCertificateFingerprint = peer == "unknown-status" ? new string('C', 64) : livePin,
										PreviousCertificateFingerprint = previousActive ? null : peer == "wrong-rollback" ? new string('C', 64) : previousPin,
										CanRollback = !previousActive && peer != "no-rollback",
										ActivationOperationId = peer == "wrong-operation" ? Guid.NewGuid() : owner,
										RetainedJournalVersion = 2
									}
								});
							}
						}
						catch (AuthenticationException) when (blocked) { requests[index] = "0"; }
						catch (IOException) when (blocked) { requests[index] = "0"; }
					}
					return requests;
				});
				var settings = RecoverySettings(url);
				using (var connection = previousOnlyCompletion
					? OpenIdentifiedPreviousRecovery(path, settings, owner)
					: OpenIdentifiedRecovery(path, settings, owner, completing))
				{
					if (blocked)
						Assert.Throws<System.ServiceModel.CommunicationException>(() => InvokeIdentifiedRecovery(connection,
							previousOnlyCompletion ? "CompleteIdentifiedPreviousRecovery" :
							completing ? "CompleteIdentifiedRecovery" : "InspectIdentifiedRecovery"));
					else if (invalidStatus)
						Assert.ThrowsExactly<InvalidOperationException>(() => InvokeIdentifiedRecovery(connection, "InspectIdentifiedRecovery"));
					else if (peer == "complete-pin-failure")
						Assert.ThrowsExactly<Microsoft.Data.Sqlite.SqliteException>(() => InvokeIdentifiedRecovery(connection, "CompleteIdentifiedRecovery"));
					else if (badHelperAck)
						Assert.ThrowsExactly<InvalidDataException>(() => InvokeIdentifiedRecovery(connection, "CompleteIdentifiedRecovery"));
					else if (peer == "complete-stale-owner" || peer == "complete-revoked" ||
						peer == "complete-evidence-race")
						Assert.ThrowsExactly<InvalidOperationException>(() => InvokeIdentifiedRecovery(connection, "CompleteIdentifiedRecovery"));
					else if (completing)
						InvokeIdentifiedRecovery(connection, "CompleteIdentifiedRecovery");
					else
					{
						var status = (ServerCertificateActivationStatus)InvokeIdentifiedRecovery(connection, "InspectIdentifiedRecovery");
						Assert.AreEqual(livePin, status.CurrentCertificateFingerprint);
						Assert.AreEqual(owner, status.ActivationOperationId);
					}
				}
				string[] received = await server.WaitAsync(TimeSpan.FromSeconds(15));
				if (blocked)
					Assert.AreEqual("0", received[0]);
				else
				{
					foreach (string message in received)
					{
						AssertRequestSignature(message, settings.ServerPassword);
						StringAssert.Contains(message, owner.ToString());
						StringAssert.Contains(message, helper.ToString());
					}
					StringAssert.Contains(Header(received[0], "SOAPAction"), "FenceIdentifiedServerCertificateOperation");
					if (received.Length > 1)
						StringAssert.Contains(Header(received[1], "SOAPAction"), "GetIdentifiedServerCertificateStatus");
				}
				if (completing || previousOnlyCompletion)
				{
					using DataContext verify = Open(path);
					bool completed = peer == "complete" || peer == "complete-already-pinned";
					Assert.AreEqual(completed ? 0 : 1, verify.Set<ServerCertificateOperation>().Count());
					Assert.AreEqual(completed ? livePin : registeredPin,
						verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
					if (!completed)
					{
						Assert.AreEqual("Identified:Activation", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
						Assert.AreEqual("test-os-provider", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().TargetProviderType);
					}
				}
			}
			finally
			{
				await StopServerAsync(shutdown, server, path);
			}
		}

		[TestMethod]
		[DataRow("preflight")]
		[DataRow("enabling")]
		public void PreactivationRecoveryClaimBlocksDelayedActivation(string state)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			try
			{
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9)
						.ExecuteUpdate(set => set.SetProperty(item => item.OSPlatform, OSPlatform.Linux));
					database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
						.SetProperty(item => item.Kind, state == "preflight" ? "Identified:Preflight" : "Identified:Enabling")
						.SetProperty(item => item.TargetServerUrl, ServerUrl)
						.SetProperty(item => item.TargetServerFingerprint, Pin)
						.SetProperty(item => item.TargetServiceId, 90001)
						.SetProperty(item => item.TargetProviderId, 90001)
						.SetProperty(item => item.TargetProviderType, "test-os-provider")
						.SetProperty(item => item.TargetHelperIdentity, helper));
				}
				using var connection = ServerCertificateRecoveryConnection.Open(() => Open(path), 9, RecoverySettings(ServerUrl));
				InvokeIdentifiedRecovery(connection, "ClaimPreactivationRecovery", owner);
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					InvokeIdentifiedRecovery(connection, "BindPreparedIdentity", owner, helper));
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					InvokeIdentifiedRecovery(connection, "StartIdentifiedActivation", owner, helper, Guid.NewGuid(), new string('B', 64)));
				Assert.ThrowsExactly<InvalidOperationException>(() => connection.ReleaseActivationIdentityPreflight(owner));
				using DataContext verify = Open(path);
				Assert.AreEqual("Identified:PreRecover", verify.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		[DataRow("preflight")]
		[DataRow("enabling")]
		[DataRow("lost-prepare")]
		[DataRow("lost-enable")]
		[DataRow("lost-fence")]
		[DataRow("lost-status")]
		[DataRow("wrong-helper")]
		[DataRow("stale-owner")]
		[DataRow("missing-journal-evidence")]
		[DataRow("legacy-journal")]
		[DataRow("retained-journal")]
		[DataRow("wrong-binding")]
		public async Task RegisteredPreactivationRecoveryFencesBeforeReleasingOwnership(string scenario)
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			Guid replacement = Guid.NewGuid();
			Task<string[]> server = null;
			try
			{
				bool preflight = scenario == "preflight" || scenario == "lost-prepare";
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.OSPlatform, OSPlatform.Linux)
						.SetProperty(item => item.CertificateFingerprint, pin));
					database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
						.SetProperty(item => item.Kind, preflight ? "Identified:Preflight" : "Identified:Enabling")
						.SetProperty(item => item.TargetServerUrl, url)
						.SetProperty(item => item.TargetServerFingerprint, pin)
						.SetProperty(item => item.TargetServiceId, 90001)
						.SetProperty(item => item.TargetProviderId, 90001)
						.SetProperty(item => item.TargetProviderType, "test-os-provider")
						.SetProperty(item => item.TargetHelperIdentity, preflight ? (Guid?)null : helper));
				}
				int lostStep = scenario == "lost-prepare" ? 0 : scenario == "lost-enable" ? 1 : scenario == "lost-fence" ? 2 :
					scenario == "lost-status" ? 3 : -1;
				int count = scenario == "wrong-helper" ? 1 : scenario == "stale-owner" ? 3 :
					lostStep >= 0 ? lostStep + 5 : 4;
				server = Task.Run(async () =>
				{
					var requests = new string[count];
					for (int index = 0; index < count; index++)
					{
						int step = lostStep >= 0 && index > lostStep ? index - lostStep - 1 : index;
						using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
						using var tls = new SslStream(socket.GetStream(), false);
						await AuthenticateServer(tls, certificate, shutdown.Token);
						requests[index] = await ReadRequest(tls, shutdown.Token);
						using (DataContext database = Open(path))
						{
							ServerCertificateOperation record = database.Set<ServerCertificateOperation>().AsNoTracking().Single();
							Assert.AreEqual(owner, record.OperationId);
							Assert.AreEqual("Identified:PreRecover", record.Kind);
							if (scenario == "stale-owner" && step == 2)
								database.Set<ServerCertificateOperation>().ExecuteUpdate(set =>
									set.SetProperty(item => item.OperationId, replacement));
						}
						var acknowledgement = new ServerCertificateIdentifiedAcknowledgement
						{
							Operation = step == 0 ? "prepare-helper-identity" : step == 1 ? "enable-coordination-identified" :
								step == 2 ? "fence-identified" : "status-identified",
							OperationId = owner,
							HelperIdentity = scenario == "wrong-helper" ? Guid.NewGuid() : helper
						};
						if (index == lostStep)
							continue;
						if (step == 0)
							await WriteResponse(shutdown.Token, tls, "PrepareServerCertificateHelperIdentity", acknowledgement);
						else if (step == 1)
							await WriteResponse(shutdown.Token, tls, "EnableIdentifiedServerCertificateCoordination", acknowledgement);
						else if (step == 2)
							await WriteResponse(shutdown.Token, tls, "FenceIdentifiedServerCertificateOperation", acknowledgement);
						else
							await WriteResponse(shutdown.Token, tls, "GetIdentifiedServerCertificateStatus", new ServerCertificateIdentifiedStatusResult
							{
								Acknowledgement = acknowledgement,
								Status = new ServerCertificateActivationStatus
								{
									CurrentCertificateFingerprint = scenario == "wrong-binding" ? Pin : pin,
									RetainedJournalVersion = scenario == "missing-journal-evidence" ? (int?)null :
										scenario == "legacy-journal" ? 1 : scenario == "retained-journal" ? 2 : 0
								}
							});
					}
					return requests;
				});
				MethodInfo run = typeof(ServerCertificateRecoveryConnection).GetMethod(
					"RunRegisteredIdentifiedRecovery", BindingFlags.Static | BindingFlags.NonPublic);
				object[] args = { (Func<DataContext>)(() => Open(path)), 9 };
				if (scenario == "preflight" || scenario == "enabling")
					InvokeMethod(run, null, args);
				else if (lostStep >= 0)
				{
					Assert.Throws<System.ServiceModel.CommunicationException>(() => InvokeMethod(run, null, args));
					using (DataContext pending = Open(path))
						Assert.AreEqual("Identified:PreRecover", pending.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
					InvokeMethod(run, null, args);
				}
				else
					Assert.ThrowsExactly<InvalidOperationException>(() => InvokeMethod(run, null, args));
				string[] received = await server.WaitAsync(TimeSpan.FromSeconds(15));
				foreach (string message in received)
					AssertRequestSignature(message, RecoverySettings(url).ServerPassword);
				using DataContext verify = Open(path);
				ServerCertificateOperation remaining = verify.Set<ServerCertificateOperation>().AsNoTracking().SingleOrDefault();
				if (scenario == "preflight" || scenario == "enabling" || lostStep >= 0)
					Assert.IsNull(remaining);
				else
				{
					Assert.IsNotNull(remaining);
					Assert.AreEqual(scenario == "stale-owner" ? replacement : owner, remaining.OperationId);
					Assert.AreEqual("Identified:PreRecover", remaining.Kind);
				}
				Assert.AreEqual(pin, verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				await StopServerAsync(shutdown, server, path);
			}
		}

		[TestMethod]
		[DataRow("issued")]
		[DataRow("previous")]
		[DataRow("wrong-status")]
		[DataRow("lost-settlement")]
		[DataRow("stale-owner")]
		[DataRow("missing-journal-evidence")]
		[DataRow("legacy-journal")]
		[DataRow("other-journal")]
		[DataRow("inconsistent-no-journal")]
		[DataRow("issued-registered")]
		[DataRow("previous-registered")]
		[DataRow("lost-settlement-registered")]
		public async Task IdentifiedRecoverySelectsAndConfirmsLiveCertificate(string scenario)
		{
			bool registered = scenario.EndsWith("-registered", StringComparison.Ordinal);
			if (registered)
				scenario = scenario.Substring(0, scenario.Length - "-registered".Length);
			using X509Certificate2 certificate = CreateTransportCertificate();
			string livePin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			bool previousActive = scenario == "previous" || scenario == "lost-settlement";
			string previous = previousActive ? livePin : Pin;
			string issued = previousActive ? new string('B', 64) : livePin;
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			Guid replacement = Guid.NewGuid();
			Task<string[]> server = null;
			try
			{
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.OSPlatform, OSPlatform.Linux)
						.SetProperty(item => item.CertificateFingerprint, previous));
					database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
						.SetProperty(item => item.Kind, "Identified:Activation")
						.SetProperty(item => item.TargetServerUrl, url)
						.SetProperty(item => item.TargetServerFingerprint, previous)
						.SetProperty(item => item.TargetIssuedFingerprint, issued)
						.SetProperty(item => item.TargetServiceId, 90001)
						.SetProperty(item => item.TargetProviderId, 90001)
						.SetProperty(item => item.TargetProviderType, "test-os-provider")
						.SetProperty(item => item.TargetHelperIdentity, helper));
				}
				int count = scenario == "wrong-status" || scenario == "stale-owner" ||
					scenario == "missing-journal-evidence" || scenario == "legacy-journal" ||
					scenario == "other-journal" || scenario == "inconsistent-no-journal" ? 2 :
					scenario == "lost-settlement" ? 5 : previousActive ? 6 : 4;
				server = Task.Run(async () =>
				{
					var requests = new string[count];
					for (int index = 0; index < count; index++)
					{
						using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
						using var tls = new SslStream(socket.GetStream(), false);
						await AuthenticateServer(tls, certificate, shutdown.Token);
						requests[index] = await ReadRequest(tls, shutdown.Token);
						bool fence = index == 0 || index == 2;
						bool settle = previousActive && index == 4;
						var acknowledgement = new ServerCertificateIdentifiedAcknowledgement
						{
							Operation = fence ? "fence-identified" : settle ? "rollback-identified" : "status-identified",
							OperationId = owner,
							HelperIdentity = helper
						};
						if (fence)
							await WriteResponse(shutdown.Token, tls, "FenceIdentifiedServerCertificateOperation", acknowledgement);
						else if (settle)
						{
							if (scenario == "lost-settlement")
								break;
							await WriteResponse(shutdown.Token, tls, "RollbackIdentifiedServerCertificate", new ServerCertificateIdentifiedRollbackResult
							{
								Acknowledgement = acknowledgement,
								Rollback = new ServerCertificateRollbackResult
								{
									RestoredCertificateFingerprint = previous,
									ReplacedCertificateFingerprint = issued
								}
							});
						}
						else
						{
							if (index == 1 && scenario == "stale-owner")
							{
								using DataContext database = Open(path);
								database.Set<ServerCertificateOperation>().ExecuteUpdate(set =>
									set.SetProperty(item => item.OperationId, replacement));
							}
							await WriteResponse(shutdown.Token, tls, "GetIdentifiedServerCertificateStatus", new ServerCertificateIdentifiedStatusResult
							{
								Acknowledgement = acknowledgement,
								Status = new ServerCertificateActivationStatus
								{
									CurrentCertificateFingerprint = livePin,
									PreviousCertificateFingerprint = previousActive ? null : previous,
									CanRollback = !previousActive,
									ActivationOperationId = index == 5 ? Guid.Empty :
										scenario == "wrong-status" || scenario == "other-journal" ? Guid.NewGuid() : owner,
									RetainedJournalVersion = index == 5 || scenario == "inconsistent-no-journal" ? 0 :
										scenario == "missing-journal-evidence" ? (int?)null : scenario == "legacy-journal" ? 1 : 2
								}
							});
						}
					}
					return requests;
				});
				var settings = RecoverySettings(url);
				MethodInfo run = typeof(ServerCertificateRecoveryConnection).GetMethod(
					registered ? "RunRegisteredIdentifiedRecovery" : "RunIdentifiedRecovery",
					BindingFlags.Static | BindingFlags.NonPublic)
					?? throw new InvalidOperationException("The staged identified recovery sequence was not found.");
				object[] args = registered
					? new object[] { (Func<DataContext>)(() => Open(path)), 9 }
					: new object[] { (Func<DataContext>)(() => Open(path)), 9, settings, owner };
				if (scenario == "issued" || scenario == "previous")
					InvokeMethod(run, null, args);
				else if (scenario == "lost-settlement")
					Assert.Throws<System.ServiceModel.CommunicationException>(() => InvokeMethod(run, null, args));
				else
					Assert.ThrowsExactly<InvalidOperationException>(() => InvokeMethod(run, null, args));

				string[] received = await server.WaitAsync(TimeSpan.FromSeconds(15));
				StringAssert.Contains(Header(received[0], "SOAPAction"), "FenceIdentifiedServerCertificateOperation");
				foreach (string message in received)
				{
					AssertRequestSignature(message, settings.ServerPassword);
					StringAssert.Contains(message, owner.ToString());
					StringAssert.Contains(message, helper.ToString());
				}
				if (previousActive)
				{
					StringAssert.Contains(Header(received[4], "SOAPAction"), "RollbackIdentifiedServerCertificate");
					StringAssert.Contains(received[4], previous);
					StringAssert.Contains(received[4], issued);
				}
				using DataContext verify = Open(path);
				ServerCertificateOperation remaining = verify.Set<ServerCertificateOperation>().AsNoTracking().SingleOrDefault();
				if (scenario == "issued" || scenario == "previous")
					Assert.IsNull(remaining);
				else
				{
					Assert.IsNotNull(remaining);
					Assert.AreEqual(scenario == "stale-owner" ? replacement : owner, remaining.OperationId);
					Assert.AreEqual("Identified:Activation", remaining.Kind);
				}
				Assert.AreEqual(scenario == "issued" ? issued : previous,
					verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				await StopServerAsync(shutdown, server, path);
			}
		}

		[TestMethod]
		public async Task IdentifiedRollbackClaimAndIssuedCompletionHaveExactlyOneWinner()
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			string issued = new string('B', 64);
			Guid helper = Guid.NewGuid();
			try
			{
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set =>
						set.SetProperty(item => item.OSPlatform, OSPlatform.Linux));
					database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
						.SetProperty(item => item.Kind, "Identified:Activation")
						.SetProperty(item => item.TargetServerUrl, ServerUrl)
						.SetProperty(item => item.TargetServerFingerprint, Pin)
						.SetProperty(item => item.TargetIssuedFingerprint, issued)
						.SetProperty(item => item.TargetServiceId, 90001)
						.SetProperty(item => item.TargetProviderId, 90001)
						.SetProperty(item => item.TargetProviderType, "test-os-provider")
						.SetProperty(item => item.TargetHelperIdentity, helper));
				}
				using var claimant = OpenIdentifiedRecovery(path, RecoverySettings(ServerUrl), owner);
				using var completion = OpenIdentifiedRecovery(path, RecoverySettings(ServerUrl), owner, issuedOnly: true);
				MethodInfo claim = typeof(ServerCertificateRecoveryConnection).GetMethod(
					"ClaimIdentifiedRollback", BindingFlags.Instance | BindingFlags.NonPublic);
				MethodInfo commit = typeof(ServerCertificateRecoveryConnection).GetMethod(
					"CommitIdentifiedRecovery", BindingFlags.Instance | BindingFlags.NonPublic);
				Assert.IsNotNull(claim);
				Assert.IsNotNull(commit);
				using var barrier = new Barrier(2);
				bool TryTransition(Action action)
				{
					if (!barrier.SignalAndWait(TimeSpan.FromSeconds(30)))
						throw new TimeoutException("The rollback and completion race did not start.");
					try { action(); return true; }
					catch (InvalidOperationException) { return false; }
				}
				Task<bool> claiming = Task.Run(() => TryTransition(() => InvokeMethod(claim, claimant, Array.Empty<object>())));
				Task<bool> completing = Task.Run(() => TryTransition(() => InvokeMethod(commit, completion, new object[] { issued })));
				bool[] outcomes = await Task.WhenAll(claiming, completing);
				Assert.AreEqual(1, outcomes.Count(result => result));
				using DataContext verify = Open(path);
				ServerCertificateOperation record = verify.Set<ServerCertificateOperation>().AsNoTracking().SingleOrDefault();
				if (outcomes[0])
				{
					Assert.IsNotNull(record);
					Assert.AreEqual("Identified:Rollback", record.Kind);
					Assert.AreEqual(Pin, verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
				}
				else
				{
					Assert.IsNull(record);
					Assert.AreEqual(issued, verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
				}
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void IdentifiedRollbackRequestAcceptsOlderMessagesWithoutRestoreFlag()
		{
			var request = new ServerCertificateIdentifiedCoordinationRequest
			{
				OperationId = Guid.NewGuid(),
				HelperIdentity = Guid.NewGuid(),
				ServerUrl = ServerUrl
			};
			var serializer = new DataContractSerializer(typeof(ServerCertificateIdentifiedCoordinationRequest));
			using var stream = new MemoryStream();
			serializer.WriteObject(stream, request);
			stream.Position = 0;
			var document = new XmlDocument();
			document.Load(stream);
			XmlElement restore = document.GetElementsByTagName("*").Cast<XmlElement>()
				.Single(element => element.LocalName.Contains("RestoreActiveCertificate", StringComparison.Ordinal));
			restore.ParentNode.RemoveChild(restore);
			using var reader = new XmlNodeReader(document);
			var decoded = (ServerCertificateIdentifiedCoordinationRequest)serializer.ReadObject(reader);
			Assert.IsFalse(decoded.RestoreActiveCertificate);
			Assert.AreEqual(request.OperationId, decoded.OperationId);
			Assert.AreEqual(request.HelperIdentity, decoded.HelperIdentity);
		}

		[TestMethod]
		public void IdentifiedStatusAcceptsOlderMessagesWithoutJournalEvidence()
		{
			var status = new ServerCertificateActivationStatus
			{
				CurrentCertificateFingerprint = Pin,
				RetainedJournalVersion = 0
			};
			var serializer = new DataContractSerializer(typeof(ServerCertificateActivationStatus));
			using var stream = new MemoryStream();
			serializer.WriteObject(stream, status);
			stream.Position = 0;
			var document = new XmlDocument();
			document.Load(stream);
			XmlElement evidence = document.GetElementsByTagName("*").Cast<XmlElement>()
				.Single(element => element.LocalName.Contains("RetainedJournalVersion", StringComparison.Ordinal));
			evidence.ParentNode.RemoveChild(evidence);
			using var reader = new XmlNodeReader(document);
			var decoded = (ServerCertificateActivationStatus)serializer.ReadObject(reader);
			Assert.IsNull(decoded.RetainedJournalVersion);
			Assert.AreEqual(Pin, decoded.CurrentCertificateFingerprint);
		}

		[TestMethod]
		[DataRow("success")]
		[DataRow("lost-rollback")]
		[DataRow("lost-rollback-registered")]
		[DataRow("bad-rollback-ack")]
		[DataRow("bad-rollback-result")]
		[DataRow("stale-owner")]
		[DataRow("claim-failure")]
		[DataRow("revoked-previous")]
		public async Task IdentifiedRollbackRetainsOwnershipUntilPreviousCertificateIsConfirmed(string scenario)
		{
			bool registeredRetry = scenario == "lost-rollback-registered";
			if (registeredRetry)
				scenario = "lost-rollback";
			using X509Certificate2 previousCertificate = CreateTransportCertificate();
			using X509Certificate2 issuedCertificate = CreateTransportCertificate();
			string previous = previousCertificate.GetCertHashString(HashAlgorithmName.SHA256);
			string issued = issuedCertificate.GetCertHashString(HashAlgorithmName.SHA256);
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			Guid replacement = Guid.NewGuid();
			Task<string[]> server = null;
			try
			{
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.OSPlatform, OSPlatform.Linux)
						.SetProperty(item => item.CertificateFingerprint, previous));
					database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
						.SetProperty(item => item.Kind, "Identified:Activation")
						.SetProperty(item => item.TargetServerUrl, url)
						.SetProperty(item => item.TargetServerFingerprint, previous)
						.SetProperty(item => item.TargetIssuedFingerprint, issued)
						.SetProperty(item => item.TargetServiceId, 90001)
						.SetProperty(item => item.TargetProviderId, 90001)
						.SetProperty(item => item.TargetProviderType, "test-os-provider")
						.SetProperty(item => item.TargetHelperIdentity, helper));
					if (scenario == "claim-failure")
						database.Database.ExecuteSqlRaw(
							"CREATE TRIGGER \"FailRollbackClaim\" BEFORE UPDATE ON \"ServerCertificateOperations\" " +
							"WHEN NEW.\"Kind\" = 'Identified:Rollback' " +
							"BEGIN SELECT RAISE(ABORT, 'simulated claim failure'); END;");
					if (scenario == "revoked-previous")
					{
						ServerCertificateEnrollment revoked = RevokedEnrollment();
						revoked.CertificateThumbprint = previous;
						database.Set<ServerCertificateEnrollment>().Add(revoked);
						database.SaveChanges();
					}
				}
				var settings = RecoverySettings(url);
				using var staleCompletion = OpenIdentifiedRecovery(path, settings, owner, issuedOnly: true);
				int count = scenario == "stale-owner" || scenario == "claim-failure" || scenario == "revoked-previous"
					? 2 : scenario == "lost-rollback" ? 13 :
					scenario == "bad-rollback-ack" || scenario == "bad-rollback-result" ? 7 : 11;
				server = Task.Run(async () =>
				{
					var requests = new string[count];
					for (int index = 0; index < count; index++)
					{
						bool retry = scenario == "lost-rollback" && index >= 7;
						int step = retry ? index - 7 : index;
						bool oldCertificate = retry || index >= 7;
						bool fence = retry ? step == 0 || step == 2 : step == 0 || step == 2 || step == 4 || step == 7;
						bool rollback = retry ? step == 4 : step == 6 || step == 9;
						using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
						using var tls = new SslStream(socket.GetStream(), false);
						await AuthenticateServer(tls, oldCertificate ? previousCertificate : issuedCertificate, shutdown.Token);
						requests[index] = await ReadRequest(tls, shutdown.Token);
						using (DataContext database = Open(path))
						{
							ServerCertificateOperation record = database.Set<ServerCertificateOperation>().AsNoTracking().Single();
							Assert.AreEqual(step < 2 && !retry ? "Identified:Activation" : "Identified:Rollback", record.Kind);
							if (index == 1 && scenario == "stale-owner")
								database.Set<ServerCertificateOperation>().ExecuteUpdate(set =>
									set.SetProperty(item => item.OperationId, replacement));
						}
						if (index == 2 && scenario == "success")
							Assert.ThrowsExactly<InvalidOperationException>(() =>
								InvokeIdentifiedRecovery(staleCompletion, "CompleteIdentifiedRecovery"));
						var acknowledgement = new ServerCertificateIdentifiedAcknowledgement
						{
							Operation = fence ? "fence-identified" : rollback ? "rollback-identified" : "status-identified",
							OperationId = owner,
							HelperIdentity = index == 6 && scenario == "bad-rollback-ack" ? Guid.NewGuid() : helper
						};
						if (fence)
							await WriteResponse(shutdown.Token, tls, "FenceIdentifiedServerCertificateOperation", acknowledgement);
						else if (rollback)
						{
							if (index == 6 && scenario == "lost-rollback")
								continue;
							await WriteResponse(shutdown.Token, tls, "RollbackIdentifiedServerCertificate", new ServerCertificateIdentifiedRollbackResult
							{
								Acknowledgement = acknowledgement,
								Rollback = new ServerCertificateRollbackResult
								{
									RestoredCertificateFingerprint = previous,
									ReplacedCertificateFingerprint = scenario == "bad-rollback-result" ? Pin : issued
								}
							});
						}
						else
							await WriteResponse(shutdown.Token, tls, "GetIdentifiedServerCertificateStatus", new ServerCertificateIdentifiedStatusResult
							{
								Acknowledgement = acknowledgement,
								Status = new ServerCertificateActivationStatus
								{
									CurrentCertificateFingerprint = oldCertificate ? previous : issued,
									PreviousCertificateFingerprint = oldCertificate ? null : previous,
									CanRollback = !oldCertificate,
									ActivationOperationId = oldCertificate && (retry ? step == 5 : step == 10) ? Guid.Empty : owner,
									RetainedJournalVersion = oldCertificate && (retry ? step == 5 : step == 10) ? 0 : 2
								}
							});
					}
					return requests;
				});
				MethodInfo run = typeof(ServerCertificateRecoveryConnection).GetMethod(
					"RunIdentifiedRollback", BindingFlags.Static | BindingFlags.NonPublic)
					?? throw new InvalidOperationException("The staged identified rollback sequence was not found.");
				object[] args = { (Func<DataContext>)(() => Open(path)), 9, settings, owner };
				if (scenario == "success")
					InvokeMethod(run, null, args);
				else if (scenario == "lost-rollback")
				{
					Assert.Throws<System.ServiceModel.CommunicationException>(() => InvokeMethod(run, null, args));
					using (DataContext pending = Open(path))
					{
						Assert.AreEqual("Identified:Rollback", pending.Set<ServerCertificateOperation>().AsNoTracking().Single().Kind);
						Assert.AreEqual(previous, pending.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
					}
					if (registeredRetry)
					{
						MethodInfo registered = typeof(ServerCertificateRecoveryConnection).GetMethod(
							"RunRegisteredIdentifiedRecovery", BindingFlags.Static | BindingFlags.NonPublic);
						InvokeMethod(registered, null, new object[] { (Func<DataContext>)(() => Open(path)), 9 });
					}
					else
						InvokeMethod(run, null, args);
				}
				else if (scenario == "claim-failure")
					Assert.ThrowsExactly<Microsoft.Data.Sqlite.SqliteException>(() => InvokeMethod(run, null, args));
				else if (scenario == "bad-rollback-ack")
					Assert.ThrowsExactly<InvalidDataException>(() => InvokeMethod(run, null, args));
				else
					Assert.ThrowsExactly<InvalidOperationException>(() => InvokeMethod(run, null, args));

				string[] received = await server.WaitAsync(TimeSpan.FromSeconds(15));
				foreach (string message in received)
					AssertRequestSignature(message, settings.ServerPassword);
				if (count > 2)
				{
					StringAssert.Contains(Header(received[6], "SOAPAction"), "RollbackIdentifiedServerCertificate");
					var document = new XmlDocument();
					document.LoadXml(received[6].Substring(received[6].IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4));
					XmlElement restore = document.GetElementsByTagName("*").Cast<XmlElement>()
						.Single(element => element.LocalName.Contains("RestoreActiveCertificate", StringComparison.Ordinal));
					Assert.AreEqual("true", restore.InnerText);
					StringAssert.Contains(received[6], previous);
					StringAssert.Contains(received[6], issued);
				}
				using DataContext verify = Open(path);
				ServerCertificateOperation remaining = verify.Set<ServerCertificateOperation>().AsNoTracking().SingleOrDefault();
				if (scenario == "success" || scenario == "lost-rollback")
					Assert.IsNull(remaining);
				else
				{
					Assert.IsNotNull(remaining);
					Assert.AreEqual(scenario == "stale-owner" ? replacement : owner, remaining.OperationId);
					Assert.AreEqual(count == 2 ? "Identified:Activation" : "Identified:Rollback", remaining.Kind);
				}
				Assert.AreEqual(previous, verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				await StopServerAsync(shutdown, server, path);
			}
		}

		[TestMethod]
		[DataRow("retained")]
		[DataRow("no-journal")]
		[DataRow("issued-pin")]
		[DataRow("bad-ack")]
		[DataRow("bad-result")]
		[DataRow("unsettled")]
		[DataRow("stale-owner")]
		public async Task PreviousCertificateCompletionSettlesFencedOperation(string scenario)
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string previous = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			string issued = new string('B', 64);
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
			listener.Start();
			string url = $"https://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/basic";
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			Task<string[]> server = null;
			try
			{
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9).ExecuteUpdate(set => set
						.SetProperty(item => item.ServerUrl, url)
						.SetProperty(item => item.OSPlatform, OSPlatform.Linux)
						.SetProperty(item => item.CertificateFingerprint, scenario == "issued-pin" ? issued : previous));
					database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
						.SetProperty(item => item.Kind, "Identified:Activation")
						.SetProperty(item => item.TargetServerUrl, url)
						.SetProperty(item => item.TargetServerFingerprint, previous)
						.SetProperty(item => item.TargetIssuedFingerprint, issued)
						.SetProperty(item => item.TargetServiceId, 90001)
						.SetProperty(item => item.TargetProviderId, 90001)
						.SetProperty(item => item.TargetProviderType, "test-os-provider")
						.SetProperty(item => item.TargetHelperIdentity, helper));
				}
				server = Task.Run(async () =>
				{
					var requests = new string[scenario == "bad-ack" || scenario == "bad-result" ? 3 : 4];
					for (int index = 0; index < requests.Length; index++)
					{
						using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
						using var tls = new SslStream(socket.GetStream(), false);
						await AuthenticateServer(tls, certificate, shutdown.Token);
						requests[index] = await ReadRequest(tls, shutdown.Token);
						var acknowledgement = new ServerCertificateIdentifiedAcknowledgement
						{
							Operation = index == 0 ? "fence-identified" : index == 2 ? "rollback-identified" : "status-identified",
							OperationId = owner,
							HelperIdentity = index == 2 && scenario == "bad-ack" ? Guid.NewGuid() : helper
						};
						if (index == 0)
							await WriteResponse(shutdown.Token, tls, "FenceIdentifiedServerCertificateOperation", acknowledgement);
						else if (index == 2)
							await WriteResponse(shutdown.Token, tls, "RollbackIdentifiedServerCertificate", new ServerCertificateIdentifiedRollbackResult
							{
								Acknowledgement = acknowledgement,
								Rollback = new ServerCertificateRollbackResult
								{
									RestoredCertificateFingerprint = previous,
									ReplacedCertificateFingerprint = scenario == "bad-result" ? Pin : issued
								}
							});
						else
						{
							if (index == 3 && scenario == "stale-owner")
							{
								using DataContext database = Open(path);
								Guid replacement = Guid.NewGuid();
								database.Set<ServerCertificateOperation>().ExecuteUpdate(set =>
									set.SetProperty(item => item.OperationId, replacement));
							}
							await WriteResponse(shutdown.Token, tls, "GetIdentifiedServerCertificateStatus", new ServerCertificateIdentifiedStatusResult
							{
								Acknowledgement = acknowledgement,
								Status = new ServerCertificateActivationStatus
								{
									CurrentCertificateFingerprint = previous,
									ActivationOperationId = index == 1 && scenario != "no-journal" || index == 3 && scenario == "unsettled"
										? owner : Guid.Empty,
									RetainedJournalVersion = index == 1 && scenario != "no-journal" || index == 3 && scenario == "unsettled" ? 2 : 0
								}
							});
						}
					}
					return requests;
				});
				var settings = RecoverySettings(url);
				using (var connection = OpenIdentifiedPreviousRecovery(path, settings, owner))
				{
					if (scenario == "bad-ack")
						Assert.ThrowsExactly<InvalidDataException>(() => InvokeIdentifiedRecovery(connection, "CompleteIdentifiedPreviousRecovery"));
					else if (scenario == "bad-result" || scenario == "unsettled" || scenario == "stale-owner")
						Assert.ThrowsExactly<InvalidOperationException>(() => InvokeIdentifiedRecovery(connection, "CompleteIdentifiedPreviousRecovery"));
					else
						InvokeIdentifiedRecovery(connection, "CompleteIdentifiedPreviousRecovery");
				}
				string[] received = await server.WaitAsync(TimeSpan.FromSeconds(15));
				foreach (string message in received)
					AssertRequestSignature(message, settings.ServerPassword);
				StringAssert.Contains(Header(received[2], "SOAPAction"), "RollbackIdentifiedServerCertificate");
				StringAssert.Contains(received[2], previous);
				StringAssert.Contains(received[2], issued);
				using DataContext verify = Open(path);
				bool success = scenario == "retained" || scenario == "no-journal" || scenario == "issued-pin";
				Assert.AreEqual(success ? 0 : 1, verify.Set<ServerCertificateOperation>().Count());
				Assert.AreEqual(previous, verify.Set<ServerEntity>().AsNoTracking().Single().CertificateFingerprint);
			}
			finally
			{
				await StopServerAsync(shutdown, server, path);
			}
		}

		[TestMethod]
		[DataRow("owner")]
		[DataRow("helper")]
		[DataRow("kind")]
		[DataRow("service")]
		[DataRow("issued")]
		[DataRow("registered-pin")]
		[DataRow("dual-completion")]
		[DataRow("dual-previous-completion")]
		public void IdentifiedRecoveryRejectsChangedOperationBeforeRemoteRequest(string changed)
		{
			string path = CreateDatabase(ServerCertificateOperationKind.Activation, out Guid owner);
			Guid helper = Guid.NewGuid();
			try
			{
				using (DataContext database = Open(path))
				{
					database.Set<ServerEntity>().Where(item => item.ServerId == 9)
						.ExecuteUpdate(set => set.SetProperty(item => item.OSPlatform, OSPlatform.Linux));
					database.Set<ServerCertificateOperation>().ExecuteUpdate(set => set
						.SetProperty(item => item.Kind, "Identified:Activation")
						.SetProperty(item => item.TargetServerUrl, ServerUrl)
						.SetProperty(item => item.TargetServerFingerprint, Pin)
						.SetProperty(item => item.TargetIssuedFingerprint, new string('B', 64))
						.SetProperty(item => item.TargetServiceId, 90001)
						.SetProperty(item => item.TargetProviderId, 90001)
						.SetProperty(item => item.TargetProviderType, "test-os-provider")
						.SetProperty(item => item.TargetHelperIdentity, helper));
				}
				using var connection = OpenIdentifiedRecovery(path, RecoverySettings(ServerUrl), owner);
				if (changed == "dual-completion")
				{
					Assert.ThrowsExactly<InvalidOperationException>(() => InvokeIdentifiedRecovery(connection, "CompleteIdentifiedRecovery"));
					return;
				}
				if (changed == "dual-previous-completion")
				{
					Assert.ThrowsExactly<InvalidOperationException>(() => InvokeIdentifiedRecovery(connection, "CompleteIdentifiedPreviousRecovery"));
					return;
				}
				using (DataContext database = Open(path))
				{
					var operations = database.Set<ServerCertificateOperation>();
					Guid replacement = Guid.NewGuid();
					if (changed == "owner")
						operations.ExecuteUpdate(set => set.SetProperty(item => item.OperationId, replacement));
					else if (changed == "helper")
						operations.ExecuteUpdate(set => set.SetProperty(item => item.TargetHelperIdentity, replacement));
					else if (changed == "kind")
						operations.ExecuteUpdate(set => set.SetProperty(item => item.Kind, "Identified:Preflight"));
					else if (changed == "service")
						operations.ExecuteUpdate(set => set.SetProperty(item => item.TargetServiceId, 2));
					else if (changed == "issued")
						operations.ExecuteUpdate(set => set.SetProperty(item => item.TargetIssuedFingerprint, new string('C', 64)));
					else
						database.Set<ServerEntity>().ExecuteUpdate(set => set.SetProperty(item => item.CertificateFingerprint, new string('C', 64)));
				}
				Assert.ThrowsExactly<InvalidOperationException>(() => InvokeIdentifiedRecovery(connection, "FenceIdentifiedRecovery"));
			}
			finally
			{
				File.Delete(path);
			}
		}

		private static ServerCertificateRecoveryConnection OpenIdentifiedRecovery(
			string path, ServerProxyConfigurator settings, Guid owner, bool issuedOnly = false)
		{
			MethodInfo method = typeof(ServerCertificateRecoveryConnection).GetMethod(
				issuedOnly ? "OpenIdentifiedCompletion" : "OpenIdentifiedRecovery",
				BindingFlags.Static | BindingFlags.NonPublic)
				?? throw new InvalidOperationException("The staged identified recovery connection was not found.");
			return (ServerCertificateRecoveryConnection)InvokeMethod(method, null, new object[] { (Func<DataContext>)(() => Open(path)), 9, settings, owner });
		}

		private static ServerCertificateRecoveryConnection OpenIdentifiedPreviousRecovery(
			string path, ServerProxyConfigurator settings, Guid owner)
		{
			MethodInfo method = typeof(ServerCertificateRecoveryConnection).GetMethod(
				"OpenIdentifiedPreviousCompletion", BindingFlags.Static | BindingFlags.NonPublic)
				?? throw new InvalidOperationException("The staged previous-certificate recovery connection was not found.");
			return (ServerCertificateRecoveryConnection)InvokeMethod(method, null, new object[] { (Func<DataContext>)(() => Open(path)), 9, settings, owner });
		}

		private static object InvokeIdentifiedRecovery(ServerCertificateRecoveryConnection connection, string name, params object[] arguments)
		{
			MethodInfo method = typeof(ServerCertificateRecoveryConnection).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
				?? throw new InvalidOperationException("The staged identified recovery method was not found.");
			return InvokeMethod(method, connection, arguments);
		}

		private static object InvokeMethod(MethodInfo method, object target, object[] arguments)
		{
			try { return method.Invoke(target, arguments); }
			catch (TargetInvocationException exception) when (exception.InnerException != null)
			{
				ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
				throw;
			}
		}

		[TestMethod]
		public async Task RecoveryConnectionPinsAndAuthenticatesFenceAndStatus()
		{
			using X509Certificate2 certificate = CreateTransportCertificate();
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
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
						using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
						using var tls = new SslStream(socket.GetStream(), false);
						await AuthenticateServer(tls, certificate, shutdown.Token);
						requests[index] = await ReadRequest(tls, shutdown.Token);
						if (index == 0)
							await WriteResponse(shutdown.Token, tls, "FenceServerCertificateOperation",
								new ServerCertificateCoordinationAcknowledgement { Operation = "fence", OperationId = owner });
						else
							await WriteResponse(shutdown.Token, tls, "GetCoordinatedServerCertificateStatus",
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
				await StopServerAsync(shutdown, server, path);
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
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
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
					using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
					using var tls = new SslStream(socket.GetStream(), false);
					try
					{
						await AuthenticateServer(tls, certificate, shutdown.Token);
						return await tls.ReadAsync(new byte[4096].AsMemory(), shutdown.Token).AsTask()
							.WaitAsync(TimeSpan.FromSeconds(15));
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
				await StopServerAsync(shutdown, server, path);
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
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var shutdown = new CancellationTokenSource();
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
						using TcpClient socket = await listener.AcceptTcpClientAsync(shutdown.Token);
						using var tls = new SslStream(socket.GetStream(), false);
						await AuthenticateServer(tls, certificate, shutdown.Token);
						requests[index] = await ReadRequest(tls, shutdown.Token);
						if (index == 0)
						{
							if (failure == "server-changed")
							{
								using DataContext database = Open(path);
								database.Set<ServerEntity>().Where(item => item.ServerId == 9)
									.ExecuteUpdate(set => set.SetProperty(item => item.Password, "changed-test-value"));
							}
							await WriteResponse(shutdown.Token, tls, "FenceServerCertificateOperation",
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
							await tls.WriteAsync(response.AsMemory(), shutdown.Token);
							await tls.FlushAsync(shutdown.Token);
						}
						else
							await WriteResponse(shutdown.Token, tls, "GetCoordinatedServerCertificateStatus",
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
							failure == "mismatch" ? "do not match" : "connection or certificate pin changed");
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
				await StopServerAsync(shutdown, server, path);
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
				StringAssert.Contains(failure.Message, "connection or certificate pin changed");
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

		private static X509Certificate2 CreateIpTransportCertificate()
		{
			using var key = RSA.Create(2048);
			var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			var names = new SubjectAlternativeNameBuilder();
			names.AddIpAddress(System.Net.IPAddress.Loopback);
			request.CertificateExtensions.Add(names.Build());
			using X509Certificate2 generated = request.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
			return X509CertificateLoader.LoadPkcs12(
				generated.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet);
		}

		private static async Task StopServerAsync(CancellationTokenSource shutdown, Task server, string path = null)
		{
			CancellationToken token = shutdown.Token;
			try
			{
				shutdown.Cancel();
				if (server != null)
					await server;
			}
			catch (OperationCanceledException exception) when (
				token.IsCancellationRequested && exception.CancellationToken == token)
			{
				return;
			}
			finally
			{
				if (path != null)
					File.Delete(path);
			}
		}

		private static Task AuthenticateServer(SslStream tls, X509Certificate2 certificate, CancellationToken cancellationToken) =>
			tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
			{
				ServerCertificate = certificate,
				EnabledSslProtocols = SslProtocols.Tls12
			}, cancellationToken);

		private static async Task<string> ReadRequest(SslStream tls, CancellationToken cancellationToken)
		{
			using var data = new MemoryStream();
			byte[] buffer = new byte[4096];
			int headerEnd = -1;
			int length = -1;
			while (true)
			{
				int count = await tls.ReadAsync(buffer.AsMemory(), cancellationToken);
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

		private static async Task WriteResponse<T>(CancellationToken cancellationToken, SslStream tls, string operation, T result)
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
			await tls.WriteAsync(headers.AsMemory(), cancellationToken);
			await tls.WriteAsync(body.AsMemory(), cancellationToken);
			await tls.FlushAsync(cancellationToken);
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
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-CertificateRecovery-{Guid.NewGuid():N}.sqlite");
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
				database.Set<ServerCertificateConfigurationState>().Add(new ServerCertificateConfigurationState
				{
					ServerId = 9,
					ConfigurationIdentity = Guid.NewGuid()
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

		private static void RotateConfigurationIdentity(DataContext database)
		{
			Guid identity = Guid.NewGuid();
			int updated = database.Set<ServerCertificateConfigurationState>()
				.Where(state => state.ServerId == 9)
				.ExecuteUpdate(set => set.SetProperty(state => state.ConfigurationIdentity, identity));
			Assert.AreEqual(1, updated);
		}
	}
}
