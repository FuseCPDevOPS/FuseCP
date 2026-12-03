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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.EnterpriseServer;
using FuseCP.EnterpriseServer.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;
using IPAddress = System.Net.IPAddress;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerCertificateEnrollmentStoreTests
	{
		[TestMethod]
		public void FindReusableReturnsLatestUnexpiredCertificateForSameHost()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			Guid expectedKeyId = Guid.NewGuid();

			database.Set<ServerCertificateEnrollment>().AddRange(
				CreateEnrollment(9, Guid.NewGuid(), "https://server.example.test:9003", now.AddHours(-3), now.AddDays(-1)),
				CreateEnrollment(9, Guid.NewGuid(), "https://other.example.test:9003", now.AddMinutes(-30), now.AddDays(60)),
				CreateEnrollment(9, expectedKeyId, "https://SERVER.EXAMPLE.TEST:9443", now.AddHours(-1), now.AddDays(60)));
			database.SaveChanges();

			ServerCertificateEnrollmentResult result = ServerCertificateEnrollmentStore.FindReusable(
				database,
				9,
				new Uri("https://server.example.test:9003"),
				now);

			Assert.IsNotNull(result);
			Assert.AreEqual(expectedKeyId, result.KeyId);
			Assert.IsTrue(result.WasReused);
		}

		[TestMethod]
		public void FindReusableReturnsNullWhenOnlyOtherHostsOrExpiredCertificatesExist()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;

			database.Set<ServerCertificateEnrollment>().AddRange(
				CreateEnrollment(9, Guid.NewGuid(), "https://other.example.test:9003", now.AddMinutes(-1), now.AddDays(60)),
				CreateEnrollment(9, Guid.NewGuid(), "https://server.example.test:9003", now.AddHours(-1), now.AddSeconds(-1)));
			database.SaveChanges();

			Assert.IsNull(ServerCertificateEnrollmentStore.FindReusable(
				database,
				9,
				new Uri("https://server.example.test:9003"),
				now));
		}

		[TestMethod]
		public void RecordRevocationPersistsAuditAndExcludesCertificateFromReuse()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			var enrollment = CreateEnrollment(9, Guid.NewGuid(), "https://server.example.test", now.AddHours(-1), now.AddDays(1));
			database.Set<ServerCertificateEnrollment>().Add(enrollment);
			database.SaveChanges();

			Assert.IsFalse(ServerCertificateEnrollmentStore.IsRevoked(database, enrollment.CertificateThumbprint));
			Assert.IsFalse(ServerCertificateEnrollmentStore.IsRevoked(database, new string('B', 64)));
			Assert.IsTrue(ServerCertificateEnrollmentStore.RecordRevocation(database, enrollment.CertificateThumbprint.ToLowerInvariant(), 1));
			Assert.IsTrue(ServerCertificateEnrollmentStore.IsRevoked(database, enrollment.CertificateThumbprint.ToLowerInvariant()));
			var revoked = database.Set<ServerCertificateEnrollment>().AsNoTracking().Single();
			Assert.IsNotNull(revoked.RevokedUtc);
			Assert.IsTrue(revoked.RevokedUtc.Value >= now);
			Assert.AreEqual(1, revoked.RevokedByUserId);
			Assert.IsNull(ServerCertificateEnrollmentStore.FindReusable(database, 9, new Uri(enrollment.ServerUrl), now));

			Assert.IsFalse(ServerCertificateEnrollmentStore.RecordRevocation(database, enrollment.CertificateThumbprint, 2));
			var unchanged = database.Set<ServerCertificateEnrollment>().AsNoTracking().Single();
			Assert.AreEqual(revoked.RevokedUtc, unchanged.RevokedUtc);
			Assert.AreEqual(1, unchanged.RevokedByUserId);
		}

		[TestMethod]
		public void RecordRevocationUpdatesAllMatchingEnrollmentsAndRejectsUnknownCertificate()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			var first = CreateEnrollment(1, Guid.NewGuid(), "https://one.example.test", now, now.AddDays(1));
			var second = CreateEnrollment(2, Guid.NewGuid(), "https://two.example.test", now, now.AddDays(1));
			second.CertificateThumbprint = second.CertificateThumbprint.ToLowerInvariant();
			database.Set<ServerCertificateEnrollment>().AddRange(first, second);
			database.SaveChanges();

			Assert.IsTrue(ServerCertificateEnrollmentStore.RecordRevocation(database, first.CertificateThumbprint, 3));
			Assert.AreEqual(2, database.Set<ServerCertificateEnrollment>()
				.Count(enrollment => enrollment.RevokedUtc != null && enrollment.RevokedByUserId == 3));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateEnrollmentStore.RecordRevocation(database, new string('B', 64), 3));
			Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
				ServerCertificateEnrollmentStore.RecordRevocation(database, first.CertificateThumbprint, 0));
		}

		[TestMethod]
		public void RevocationGuardRejectsRecordedRevocation()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			var enrollment = CreateEnrollment(9, Guid.NewGuid(), "https://server.example.test", now, now.AddDays(1));
			database.Set<ServerCertificateEnrollment>().Add(enrollment);
			database.SaveChanges();

			ServerCertificateEnrollmentStore.EnsureNotRevoked(database, enrollment.CertificateThumbprint);
			ServerCertificateEnrollmentStore.EnsureNotRevoked(database, new string('B', 64));
			ServerCertificateEnrollmentStore.RecordRevocation(database, enrollment.CertificateThumbprint, 1);
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				ServerCertificateEnrollmentStore.EnsureNotRevoked(database, enrollment.CertificateThumbprint.ToLowerInvariant()));
			Assert.ThrowsExactly<ArgumentException>(() =>
				ServerCertificateEnrollmentStore.EnsureNotRevoked(database, null));
			database.Database.ExecuteSqlRaw("DROP TABLE \"ServerCertificateEnrollments\"");
			Assert.ThrowsExactly<Microsoft.Data.Sqlite.SqliteException>(() =>
				ServerCertificateEnrollmentStore.EnsureNotRevoked(database, enrollment.CertificateThumbprint));
		}

		[TestMethod]
		public void EnterpriseProxyReadsCurrentRevocationStateFromDatabase()
		{
			string path = Path.Combine(Path.GetTempPath(), $"FuseCP-Revocation-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			DateTime now = DateTime.UtcNow;
			var enrollment = CreateEnrollment(9, Guid.NewGuid(), "https://server.example.test", now, now.AddDays(1));
			try
			{
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
					database.Set<ServerCertificateEnrollment>().Add(enrollment);
					database.SaveChanges();
				}

				using var client = new FuseCP.Web.Clients.ClientBase();
				using (var controller = new ControllerBase(new DataProvider(connectionString)))
					new ServiceProviderProxy(controller).ConfigureServerCertificateRevocation(client);

				Assert.IsFalse(client.ServerCertificateRevocationCheck(enrollment.CertificateThumbprint));
				using (var database = new DataProvider(connectionString))
					ServerCertificateEnrollmentStore.RecordRevocation(database, enrollment.CertificateThumbprint, 1);
				Assert.IsTrue(client.ServerCertificateRevocationCheck(enrollment.CertificateThumbprint));
			}
			finally
			{
				File.Delete(path);
			}
		}

		[TestMethod]
		public void SqliteRevocationMigrationPreservesExistingEnrollments()
		{
			using var database = new FuseCP.EnterpriseServer.Data.SqliteDbContext("Data Source=:memory:", true);
			database.Database.OpenConnection();
			var migrator = database.GetService<IMigrator>();
			migrator.Migrate("20261202144308_AddServerCertificateEnrollments");
			database.Database.ExecuteSqlRaw(
				"INSERT INTO \"ServerCertificateEnrollments\" " +
				"(\"ServerID\", \"ServerName\", \"ServerUrl\", \"KeyId\", \"Certificate\", \"AuthorityCertificate\", " +
				"\"CertificateThumbprint\", \"AuthorityThumbprint\", \"IssuedUtc\", \"NotBeforeUtc\", \"NotAfterUtc\") " +
				"VALUES (9, 'Test', 'https://server.example.test', '00000000-0000-0000-0000-000000000001', " +
				"X'01', X'02', {0}, {1}, '2026-01-01', '2026-01-01', '2027-01-01')",
				new string('A', 64), new string('B', 40));

			migrator.Migrate();

			var enrollment = database.Set<ServerCertificateEnrollment>().Single();
			Assert.AreEqual(9, enrollment.ServerId);
			Assert.IsNull(enrollment.RevokedUtc);
			Assert.IsNull(enrollment.RevokedByUserId);
		}

		[TestMethod]
		public void GetIssuedByAuthorityReturnsOnlyMatchingCertificatesAcrossServers()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			var older = CreateEnrollment(1, Guid.NewGuid(), "https://one.example.test", now.AddDays(-2), now.AddDays(10));
			var newer = CreateEnrollment(2, Guid.NewGuid(), "https://two.example.test", now.AddDays(-1), now.AddDays(20));
			var other = CreateEnrollment(3, Guid.NewGuid(), "https://other.example.test", now, now.AddDays(30));
			newer.AuthorityThumbprint = new string('b', 40);
			other.AuthorityThumbprint = new string('C', 40);
			database.Set<ServerCertificateEnrollment>().AddRange(older, newer, other);
			database.SaveChanges();

			ServerCertificateIssuedInfo[] results =
				ServerCertificateEnrollmentStore.GetIssuedByAuthority(database, new string('B', 40));

			Assert.AreEqual(2, results.Length);
			Assert.AreEqual(2, results[0].ServerId);
			Assert.AreEqual(1, results[1].ServerId);
			Assert.AreEqual(DateTimeKind.Utc, results[0].IssuedUtc.Kind);
			Assert.AreEqual("https://two.example.test", results[0].ServerUrl);
		}

		[TestMethod]
		public void FindReusableRequiresLatestEnrollmentToMatchCurrentAddressSet()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			var url = new Uri("https://server.example.test:9003");
			var older = CreateEnrollment(9, Guid.NewGuid(), url.AbsoluteUri, now.AddHours(-2), now.AddDays(60));
			var latest = CreateEnrollment(9, Guid.NewGuid(), url.AbsoluteUri, now.AddHours(-1), now.AddDays(60));
			older.Certificate = CreateCertificate("192.0.2.1");
			latest.Certificate = CreateCertificate("192.0.2.2");
			database.Set<ServerCertificateEnrollment>().AddRange(older, latest);
			database.SaveChanges();

			Assert.AreEqual(latest.KeyId, ServerCertificateEnrollmentStore.FindReusable(
				database, 9, url, now, new[] { "192.0.2.2" }).KeyId);
			Assert.IsNull(ServerCertificateEnrollmentStore.FindReusable(database, 9, url, now, new[] { "192.0.2.1" }));
			Assert.IsNull(ServerCertificateEnrollmentStore.FindReusable(database, 9, url, now, Array.Empty<string>()));
			Assert.IsNull(ServerCertificateEnrollmentStore.FindReusable(
				database, 9, url, now, new[] { "192.0.2.2", "2001:db8::1" }));
			Assert.AreEqual(latest.KeyId, ServerCertificateEnrollmentStore.FindReusable(database, 9, url, now).KeyId);
		}

		private static byte[] CreateCertificate(string address)
		{
			using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=server.example.test", key, HashAlgorithmName.SHA256);
			var names = new SubjectAlternativeNameBuilder();
			names.AddDnsName("server.example.test");
			names.AddIpAddress(IPAddress.Parse(address));
			request.CertificateExtensions.Add(names.Build());
			using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
			return certificate.RawData;
		}

		private static DataContext CreateDatabase()
		{
			var database = new DataContext("Data Source=:memory:", FuseCP.EnterpriseServer.Data.DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			return database;
		}

		private static ServerCertificateEnrollment CreateEnrollment(
			int serverId,
			Guid keyId,
			string serverUrl,
			DateTime issuedUtc,
			DateTime notAfterUtc)
		{
			return new ServerCertificateEnrollment
			{
				ServerId = serverId,
				ServerName = "Test Server",
				ServerUrl = serverUrl,
				KeyId = keyId,
				Certificate = new byte[] { 1 },
				AuthorityCertificate = new byte[] { 2 },
				CertificateThumbprint = new string('A', 64),
				AuthorityThumbprint = new string('B', 40),
				IssuedUtc = issuedUtc,
				NotBeforeUtc = issuedUtc,
				NotAfterUtc = notAfterUtc
			};
		}
	}
}
