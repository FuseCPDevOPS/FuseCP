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
using FuseCP.EnterpriseServer;
using FuseCP.EnterpriseServer.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;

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
