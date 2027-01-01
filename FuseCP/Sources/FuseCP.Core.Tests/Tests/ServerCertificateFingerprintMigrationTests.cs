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
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ServerEntity = FuseCP.Core.Data.Entities.Server;
using EnrollmentEntity = FuseCP.Core.Data.Entities.ServerCertificateEnrollment;
using ConfigurationStateEntity = FuseCP.Core.Data.Entities.ServerCertificateConfigurationState;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerCertificateFingerprintMigrationTests
	{
		static X509Certificate2 CreateTestCertificate()
		{
			using RSA key = RSA.Create(2048);
			var request = new CertificateRequest("CN=fingerprint-migration.test", key,
				HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
			subjectAlternativeNames.AddIpAddress(System.Net.IPAddress.Loopback);
			request.CertificateExtensions.Add(subjectAlternativeNames.Build());
			using var generated = request.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
			var encoded = generated.Export(X509ContentType.Pfx);
			return X509CertificateLoader.LoadPkcs12(encoded, null, X509KeyStorageFlags.UserKeySet);
		}

		static void UseAdministratorPrincipal(int userId = 7)
		{
			new SecurityContext().SetThreadPrincipal(new UserInfo
			{
				UserId = userId, Role = UserRole.Administrator, Status = UserStatus.Active
			});
		}

		static void SeedConfigurationIdentity(DataProvider database, int serverId)
		{
			// install.sqlite.sql creates identity rows through a trigger that EnsureCreated() does not emit.
			database.Set<ConfigurationStateEntity>().Add(new()
			{
				ServerId = serverId, ConfigurationIdentity = Guid.NewGuid()
			});
			database.SaveChanges();
		}

		static ServerInfo CreateUpdatePayload(int serverId, string serverUrl)
		{
			return new ServerInfo
			{
				ServerId = serverId,
				ServerName = "migration test",
				ServerUrl = serverUrl,
				Comments = string.Empty
			};
		}

		[TestMethod]
		[DoNotParallelize]
		public void ProbeRejectsNonHttpsMalformedAndCredentialedTargets()
		{
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-ProbeGuards-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			try
			{
				using (var database = new DataProvider(connectionString))
					database.Database.EnsureCreated();
				UseAdministratorPrincipal();
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);

				Assert.ThrowsExactly<ArgumentException>(
					() => controller.ProbeServerCertificateFingerprint("not-a-url"));
				Assert.ThrowsExactly<ArgumentException>(
					() => controller.ProbeServerCertificateFingerprint("http://127.0.0.1/"));
				Assert.ThrowsExactly<ArgumentException>(
					() => controller.ProbeServerCertificateFingerprint("ftp://127.0.0.1/"));
				Assert.ThrowsExactly<ArgumentException>(
					() => controller.ProbeServerCertificateFingerprint("https://user:password@127.0.0.1/"));
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		[TestMethod]
		[DoNotParallelize]
		public void ProbeReturnsNullForNonAdministrator()
		{
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-ProbeDenied-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			try
			{
				using (var database = new DataProvider(connectionString))
					database.Database.EnsureCreated();
				new SecurityContext().SetThreadPrincipal(new UserInfo
				{
					UserId = 8, Role = UserRole.User, Status = UserStatus.Active
				});
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);

				Assert.IsNull(controller.ProbeServerCertificateFingerprint("https://127.0.0.1/"));
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		[TestMethod]
		[DoNotParallelize]
		public void ProbeReturnsSha256OfLiveSelfSignedCertificate()
		{
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-ProbeLive-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			listener.Start();
			int port = ((IPEndPoint)listener.LocalEndpoint).Port;
			using var certificate = CreateTestCertificate();
			var serving = Task.Run(() =>
			{
				using var connection = listener.AcceptTcpClient();
				using var tls = new SslStream(connection.GetStream(), leaveInnerStreamOpen: false);
				tls.AuthenticateAsServerAsync(certificate).GetAwaiter().GetResult();
				Thread.Sleep(250);
			});
			try
			{
				using (var database = new DataProvider(connectionString))
					database.Database.EnsureCreated();
				UseAdministratorPrincipal();
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);

				string fingerprint = controller.ProbeServerCertificateFingerprint($"https://127.0.0.1:{port}/");

				Assert.AreEqual(certificate.GetCertHashString(HashAlgorithmName.SHA256), fingerprint);
				Assert.IsTrue(serving.Wait(5000));
			}
			finally
			{
				listener.Stop();
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		[TestMethod]
		[DoNotParallelize]
		public void UpdateRemovesStoredFingerprintOnlyForNonHttpsTarget()
		{
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-MigrateClear-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			try
			{
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
					database.Set<ServerEntity>().Add(new()
					{
						ServerId = 9, ServerName = "migrate", ServerUrl = "https://old.example.test",
						VirtualServer = true, CertificateFingerprint = new string('A', 64)
					});
					database.SaveChanges();
					SeedConfigurationIdentity(database, 9);
				}
				UseAdministratorPrincipal();
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);

				var invalidTarget = CreateUpdatePayload(9, "https://new.example.test");
				invalidTarget.ClearCertificateFingerprint = true;
				Assert.ThrowsExactly<ArgumentException>(
					() => controller.UpdateServer(invalidTarget));

				var combined = CreateUpdatePayload(9, "http://new.example.test");
				combined.ClearCertificateFingerprint = true;
				combined.CertificateFingerprint = new string('B', 64);
				Assert.ThrowsExactly<ArgumentException>(
					() => controller.UpdateServer(combined));

				var removal = CreateUpdatePayload(9, "http://new.example.test");
				removal.ClearCertificateFingerprint = true;
				Assert.AreEqual(0, controller.UpdateServer(removal));

				using var verification = new DataProvider(connectionString);
				Assert.IsNull(verification.Set<ServerEntity>().Single(item => item.ServerId == 9).CertificateFingerprint);
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		[TestMethod]
		[DoNotParallelize]
		public void UpdateReplacesFingerprintAndPreservesItWhenUnchanged()
		{
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-MigrateReplace-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			try
			{
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
					database.Set<ServerEntity>().Add(new()
					{
						ServerId = 9, ServerName = "migrate", ServerUrl = "http://old.example.test",
						VirtualServer = true, CertificateFingerprint = new string('A', 64)
					});
					database.SaveChanges();
					SeedConfigurationIdentity(database, 9);
				}
				UseAdministratorPrincipal();
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);

				var unchanged = CreateUpdatePayload(9, "https://new.example.test");
				unchanged.CertificateFingerprint = new string('a', 64);
				Assert.AreEqual(0, controller.UpdateServer(unchanged));
				using (var verification = new DataProvider(connectionString))
					Assert.AreEqual(new string('A', 64),
						verification.Set<ServerEntity>().Single(item => item.ServerId == 9).CertificateFingerprint);

				var replacement = CreateUpdatePayload(9, "https://new.example.test");
				replacement.CertificateFingerprint = new string('C', 64);
				Assert.AreEqual(0, controller.UpdateServer(replacement));
				using var finalVerification = new DataProvider(connectionString);
				Assert.AreEqual(new string('C', 64),
					finalVerification.Set<ServerEntity>().Single(item => item.ServerId == 9).CertificateFingerprint);
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		[TestMethod]
		[DoNotParallelize]
		public void UpdateRejectsRevokedFingerprintReplacement()
		{
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-MigrateRevoked-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			try
			{
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
					database.Set<ServerEntity>().Add(new()
					{
						ServerId = 9, ServerName = "migrate", ServerUrl = "http://old.example.test",
						VirtualServer = true, CertificateFingerprint = new string('A', 64)
					});
					database.Set<EnrollmentEntity>().Add(new()
					{
						ServerId = 9, ServerName = "migrate", ServerUrl = "https://old.example.test",
						KeyId = Guid.NewGuid(),
						Certificate = new byte[] { 0x30 }, AuthorityCertificate = new byte[] { 0x30 },
						CertificateThumbprint = new string('D', 64), AuthorityThumbprint = new string('E', 40),
						IssuedUtc = DateTime.UtcNow, NotBeforeUtc = DateTime.UtcNow.AddDays(-1),
						NotAfterUtc = DateTime.UtcNow.AddDays(90)
					});
					database.SaveChanges();
					SeedConfigurationIdentity(database, 9);
					Assert.IsTrue(FuseCP.Core.ServerCertificateEnrollmentStore.RecordRevocation(
						database, new string('D', 64), 7));
				}
				UseAdministratorPrincipal();
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);

				var update = CreateUpdatePayload(9, "https://new.example.test");
				update.CertificateFingerprint = new string('D', 64);
				StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(
					() => controller.UpdateServer(update)).Message, "revoked");

				using var verification = new DataProvider(connectionString);
				Assert.AreEqual(new string('A', 64),
					verification.Set<ServerEntity>().Single(item => item.ServerId == 9).CertificateFingerprint);
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}
	}
}