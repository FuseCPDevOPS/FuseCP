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
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.EnterpriseServer;
using FuseCP.EnterpriseServer.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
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
		public async Task FingerprintProbeReadsPeerCertificateWithoutSendingApplicationData()
		{
			using RSA key = RSA.Create(2048);
			var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256,
				RSASignaturePadding.Pkcs1);
			var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
			subjectAlternativeNames.AddIpAddress(IPAddress.Loopback);
			request.CertificateExtensions.Add(subjectAlternativeNames.Build());
			request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
			request.CertificateExtensions.Add(new X509KeyUsageExtension(
				X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
			request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
				new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
			using X509Certificate2 generatedCertificate = request.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
			X509KeyStorageFlags keyStorageFlags = OperatingSystem.IsWindows()
				? X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet
				: X509KeyStorageFlags.EphemeralKeySet;
			using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(
				generatedCertificate.Export(X509ContentType.Pfx), null, keyStorageFlags);
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			int port = ((IPEndPoint)listener.LocalEndpoint).Port;
			try
			{
				var serverRead = Task.Run<(int Read, Exception Error)>(async () =>
				{
					using TcpClient peer = await listener.AcceptTcpClientAsync();
					using var tls = new SslStream(peer.GetStream());
					using var timeout = new CancellationTokenSource();
					try
					{
						await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
						byte[] buffer = new byte[1];
						timeout.CancelAfter(TimeSpan.FromSeconds(5));
						return (await tls.ReadAsync(buffer.AsMemory(), timeout.Token), null);
					}
					catch (AuthenticationException exception)
					{
						return (-1, exception);
					}
					catch (IOException exception)
					{
						return (-1, exception);
					}
					catch (OperationCanceledException exception) when (
						timeout.IsCancellationRequested && exception.CancellationToken == timeout.Token)
					{
						return (-1, exception);
					}
				});

				Type probe = typeof(ServerCertificateEnrollmentStore).Assembly.GetType(
					"FuseCP.EnterpriseServer.ServerCertificateFingerprintProbe", throwOnError: true);
				MethodInfo read = probe.GetMethod("Read", BindingFlags.Static | BindingFlags.NonPublic);
				string observed = null;
				Exception probeError = null;
				try
				{
					observed = await Task.Run(() =>
						(string)read.Invoke(null, new object[] { $"https://127.0.0.1:{port}/" }));
				}
				catch (TargetInvocationException exception)
				{
					probeError = exception;
				}

				(int received, Exception serverError) = await serverRead.WaitAsync(TimeSpan.FromSeconds(10));
				if (probeError != null)
					Assert.Fail($"Fingerprint probe failed: {probeError.GetBaseException().Message}; " +
						$"TLS server failed: {serverError?.GetBaseException().Message ?? "none"}.");
				Assert.IsNull(serverError);
				Assert.AreEqual(certificate.GetCertHashString(HashAlgorithmName.SHA256), observed);
				Assert.AreEqual(0, received);
			}
			finally
			{
				listener.Stop();
				if (OperatingSystem.IsWindows())
				{
					using RSA privateKey = certificate.GetRSAPrivateKey();
					if (privateKey is RSACng cngKey)
						cngKey.Key.Delete();
				}
			}
		}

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
		public void FindReusableCanRequireValidityBeyondRenewalWindow()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			var expiring = CreateEnrollment(9, Guid.NewGuid(), "https://server.example.test",
				now.AddHours(-1), now.AddDays(30));
			database.Set<ServerCertificateEnrollment>().Add(expiring);
			database.SaveChanges();
			var serverUrl = new Uri(expiring.ServerUrl);

			Assert.IsNotNull(ServerCertificateEnrollmentStore.FindReusable(database, 9, serverUrl, now));
			Assert.IsNull(ServerCertificateEnrollmentStore.FindReusable(
				database, 9, serverUrl, now, minimumValidUntilUtc: now.AddDays(30)));

			var replacement = CreateEnrollment(9, Guid.NewGuid(), serverUrl.AbsoluteUri, now, now.AddDays(90));
			replacement.CertificateThumbprint = new string('C', 64);
			database.Set<ServerCertificateEnrollment>().Add(replacement);
			database.SaveChanges();
			Assert.AreEqual(replacement.KeyId, ServerCertificateEnrollmentStore.FindReusable(
				database, 9, serverUrl, now, minimumValidUntilUtc: now.AddDays(30)).KeyId);
		}

		[TestMethod]
		public void RenewalSelectsEnrolledPinnedWindowsAndLinuxServersAtTheDeadline()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			database.Set<FuseCP.EnterpriseServer.Data.Entities.Server>().AddRange(
				new() { ServerId = 9, ServerName = "Due", OSPlatform = FuseCP.Providers.OS.OSPlatform.Windows, CertificateFingerprint = new string('a', 64) },
				new() { ServerId = 10, ServerName = "Not due", OSPlatform = FuseCP.Providers.OS.OSPlatform.Windows, CertificateFingerprint = new string('B', 64) },
				new() { ServerId = 11, ServerName = "Unmanaged", OSPlatform = FuseCP.Providers.OS.OSPlatform.Windows, CertificateFingerprint = new string('C', 64) },
				new() { ServerId = 12, ServerName = "Linux", OSPlatform = FuseCP.Providers.OS.OSPlatform.Linux, CertificateFingerprint = new string('A', 64) });
			var due = CreateEnrollment(9, Guid.NewGuid(), "https://one.example.test", now, now.AddDays(30));
			var future = CreateEnrollment(10, Guid.NewGuid(), "https://two.example.test", now, now.AddDays(31));
			future.CertificateThumbprint = new string('B', 64);
			var unmanaged = CreateEnrollment(11, Guid.NewGuid(), "https://three.example.test", now, now.AddDays(1));
			var linux = CreateEnrollment(12, Guid.NewGuid(), "https://four.example.test", now, now.AddDays(1));
			database.Set<ServerCertificateEnrollment>().AddRange(due, future, unmanaged, linux);
			database.SaveChanges();

			var method = typeof(ServerCertificateEnrollmentStore).GetMethod(
				"GetServersDueForRenewal", BindingFlags.Static | BindingFlags.NonPublic);
			var selected = (int[])method.Invoke(null, new object[] { database, now.AddDays(30) });
			CollectionAssert.AreEquivalent(new[] { 9, 12 }, selected);
		}

		[TestMethod]
		[DoNotParallelize]
		public void LinuxCertificateActionsPassPlatformGate()
		{
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-LinuxGate-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			try
			{
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
					database.Set<FuseCP.EnterpriseServer.Data.Entities.Server>().Add(new()
					{
						ServerId = 9, ServerName = "Linux", ServerUrl = "https://server.example.test",
						OSPlatform = FuseCP.Providers.OS.OSPlatform.Linux, CertificateFingerprint = new string('A', 64)
					});
					database.SaveChanges();
				}
				new SecurityContext().SetThreadPrincipal(new UserInfo
				{
					UserId = 7, Role = UserRole.Administrator, Status = UserStatus.Active
				});
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);
				StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(
					() => controller.IssueServerCertificate(9)).Message, "no registered operating-system service");
				StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(
					() => controller.ActivateServerCertificate(9)).Message, "no valid issued certificate");
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		[TestMethod]
		public void RenewalScheduleIsCreatedOnceAndPreservesAdministratorChanges()
		{
			using var database = new DataContext("Data Source=:memory:", FuseCP.EnterpriseServer.Data.DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			if (!database.Set<Package>().Any(item => item.PackageId == 1))
			{
				database.Set<User>().Add(new User { UserId = 1, Username = "test-admin", RoleId = 1, StatusId = 1 });
				database.Set<Package>().Add(new Package { PackageId = 1, UserId = 1, PackageName = "System", StatusId = 1 });
				database.SaveChanges();
			}
			Type scheduleType = typeof(ServerController).Assembly.GetType(
				"FuseCP.EnterpriseServer.ServerCertificateRenewalSchedule", true);
			MethodInfo ensure = scheduleType.GetMethod("EnsureCreated", BindingFlags.Static | BindingFlags.NonPublic);
			DateTime now = new DateTime(2026, 12, 4, 10, 0, 0);
			ensure.Invoke(null, new object[] { database, now });

			const string taskId = "SCHEDULE_TASK_RENEW_SERVER_CERTIFICATES";
			var schedule = database.Set<FuseCP.EnterpriseServer.Data.Entities.Schedule>().Single(item => item.TaskId == taskId);
			Assert.IsTrue(schedule.Enabled);
			Assert.AreEqual("Daily", schedule.ScheduleTypeId);
			Assert.AreEqual<DateTime?>(new DateTime(2026, 12, 5, 2, 0, 0), schedule.NextRun);
			schedule.StartTime = new DateTime(2026, 12, 4, 4, 0, 0, DateTimeKind.Utc);
			schedule.Enabled = false;
			database.SaveChanges();
			ensure.Invoke(null, new object[] { database, now });
			Assert.AreEqual(1, database.Set<FuseCP.EnterpriseServer.Data.Entities.Schedule>().Count(item => item.TaskId == taskId));
			Assert.IsTrue(database.Set<FuseCP.EnterpriseServer.Data.Entities.Schedule>().Single(item => item.TaskId == taskId).Enabled);
			Assert.AreEqual<int?>(4, database.Set<FuseCP.EnterpriseServer.Data.Entities.Schedule>()
				.Single(item => item.TaskId == taskId).StartTime?.Hour);

			database.Set<FuseCP.EnterpriseServer.Data.Entities.Schedule>().Add(
				new FuseCP.EnterpriseServer.Data.Entities.Schedule
				{
					TaskId = taskId,
					PackageId = 1,
					ScheduleName = "Duplicate",
					ScheduleTypeId = "Daily",
					Enabled = true
				});
			database.SaveChanges();
			TargetInvocationException error = Assert.ThrowsExactly<TargetInvocationException>(
				() => ensure.Invoke(null, new object[] { database, now }));
			Assert.IsInstanceOfType<InvalidOperationException>(error.InnerException);
		}

		[TestMethod]
		public void RenewalScheduleRejectsUnexpectedTaskMetadata()
		{
			using var database = new DataContext("Data Source=:memory:", FuseCP.EnterpriseServer.Data.DbType.Sqlite);
			database.Database.OpenConnection();
			database.Database.EnsureCreated();
			const string taskId = "SCHEDULE_TASK_RENEW_SERVER_CERTIFICATES";
			database.Set<ScheduleTask>().Add(new ScheduleTask
			{
				TaskId = taskId,
				TaskType = "Unexpected.Task, Unexpected.Assembly",
				RoleId = 1
			});
			database.SaveChanges();

			Type scheduleType = typeof(ServerController).Assembly.GetType(
				"FuseCP.EnterpriseServer.ServerCertificateRenewalSchedule", true);
			MethodInfo ensure = scheduleType.GetMethod("EnsureCreated", BindingFlags.Static | BindingFlags.NonPublic);
			TargetInvocationException error = Assert.ThrowsExactly<TargetInvocationException>(
				() => ensure.Invoke(null, new object[] { database, DateTime.Now }));

			Assert.IsInstanceOfType<InvalidOperationException>(error.InnerException);
			Assert.AreEqual(0, database.Set<FuseCP.EnterpriseServer.Data.Entities.Schedule>()
				.Count(item => item.TaskId == taskId));
		}

		[TestMethod]
		public void RenewalSchedulePreservesWallClockTimesForDatabaseUpdates()
		{
			DateTime wallTime = new DateTime(2026, 12, 4, 2, 0, 0, DateTimeKind.Local);
			var schedule = new ScheduleInfo
			{
				FromTime = wallTime,
				ToTime = wallTime,
				StartTime = wallTime,
				LastRun = wallTime,
				NextRun = wallTime.AddDays(1)
			};
			Type scheduleType = typeof(ServerController).Assembly.GetType(
				"FuseCP.EnterpriseServer.ServerCertificateRenewalSchedule", true);
			scheduleType.GetMethod("NormalizeSchedulerTimes", BindingFlags.Static | BindingFlags.NonPublic)
				.Invoke(null, new object[] { schedule });

			foreach (DateTime time in new[] { schedule.FromTime, schedule.ToTime, schedule.StartTime, schedule.LastRun })
			{
				Assert.AreEqual(wallTime.Ticks, time.Ticks);
				Assert.AreEqual(DateTimeKind.Utc, time.Kind);
			}
			Assert.AreEqual(wallTime.AddDays(1).Ticks, schedule.NextRun.Ticks);
			Assert.AreEqual(DateTimeKind.Utc, schedule.NextRun.Kind);
		}

		[TestMethod]
		[DoNotParallelize]
		public void PortalNotificationsFilterAudiencesAndPersistUntilCleared()
		{
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-Notifications-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			try
			{
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
					database.Set<User>().AddRange(
						new User { UserId = 71, Username = "banner-admin", RoleId = 1, StatusId = 1 },
						new User { UserId = 72, Username = "banner-reseller", RoleId = 2, StatusId = 1 },
							new User { UserId = 73, Username = "banner-user", RoleId = 3, StatusId = 1 },
							new User { UserId = 74, Username = "banner-peer", RoleId = 1, StatusId = 1 });
					database.SaveChanges();
					PortalNotificationStore.Set(database, "all", PortalNotificationAudience.Everyone, null, "all", null, "All", 0);
					PortalNotificationStore.Set(database, "admin", PortalNotificationAudience.Role, 1, "admin", null, "Admin", 2);
					PortalNotificationStore.Set(database, "user", PortalNotificationAudience.User, 73, "user", null, "User", 1);
				}

				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new SystemController(root);
				foreach (var pair in new[]
				{
					(UserId: 71, Role: UserRole.Administrator, Expected: new[] { "admin", "all" }),
					(UserId: 72, Role: UserRole.Reseller, Expected: new[] { "all" }),
					(UserId: 73, Role: UserRole.User, Expected: new[] { "all", "user" }),
					(UserId: 74, Role: UserRole.Administrator, Expected: new[] { "admin", "all" })
				})
				{
					new SecurityContext().SetThreadPrincipal(new UserInfo
					{
						UserId = pair.UserId, Role = pair.Role, Status = UserStatus.Active
					});
					CollectionAssert.AreEquivalent(pair.Expected, controller.GetPortalNotifications().Select(item => item.Id).ToArray());
				}
				new SecurityContext().SetThreadPrincipal(new UserInfo
				{
					UserId = 72, Role = UserRole.Administrator, Status = UserStatus.Active
				});
				CollectionAssert.AreEquivalent(new[] { "all" }, controller.GetPortalNotifications().Select(item => item.Id).ToArray());
				using (var database = new DataProvider(connectionString))
					PortalNotificationStore.Clear(database, "admin");
				new SecurityContext().SetThreadPrincipal(new UserInfo
				{
					UserId = 71, Role = UserRole.Administrator, Status = UserStatus.Active
				});
				CollectionAssert.AreEquivalent(new[] { "all" }, controller.GetPortalNotifications().Select(item => item.Id).ToArray());
				new SecurityContext().SetThreadSupervisorPrincipal();
				Assert.ThrowsExactly<UnauthorizedAccessException>(() => controller.GetPortalNotifications());
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		[TestMethod]
		[DoNotParallelize]
		public void CertificateBannerIsAdministratorOnlyAndDeduplicatesFailure()
		{
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-CertificateBanner-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			try
			{
				DateTime now = DateTime.UtcNow;
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
					database.Set<User>().AddRange(
						new User { UserId = 71, Username = "banner-admin", RoleId = 1, StatusId = 1 },
						new User { UserId = 72, Username = "banner-reseller", RoleId = 2, StatusId = 1 });
					database.Set<FuseCP.EnterpriseServer.Data.Entities.Server>().Add(
						new() { ServerId = 9, ServerName = "Due", OSPlatform = FuseCP.Providers.OS.OSPlatform.Windows, CertificateFingerprint = new string('A', 64) });
					database.Set<ServerCertificateEnrollment>().Add(CreateEnrollment(
						9, Guid.NewGuid(), "https://server.example.test", now, now.AddDays(1)));
					database.SaveChanges();
				}
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new SystemController(root);
				new SecurityContext().SetThreadPrincipal(new UserInfo { UserId = 71, Role = UserRole.Administrator, Status = UserStatus.Active });
				var alert = controller.GetPortalNotifications().Single();
				Assert.AreEqual("Notification.ServerCertificateExpiring", alert.MessageKey);
				Assert.AreEqual("9", alert.MessageArgument);
				using (var database = new DataProvider(connectionString))
					PortalNotificationStore.Set(database, "ServerCertificateRenewal:9", PortalNotificationAudience.Role, 1,
						"Notification.ServerCertificateRenewalFailed", "9", "Failed", 2);
				alert = controller.GetPortalNotifications().Single();
				Assert.AreEqual("Notification.ServerCertificateRenewalFailed", alert.MessageKey);
				new SecurityContext().SetThreadPrincipal(new UserInfo { UserId = 72, Role = UserRole.Reseller, Status = UserStatus.Active });
				Assert.AreEqual(0, controller.GetPortalNotifications().Length);
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		[TestMethod]
		public void CertificateAlertsClearOnlyAfterAValidReplacementIsPinned()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			database.Set<FuseCP.EnterpriseServer.Data.Entities.Server>().AddRange(
				new() { ServerId = 9, ServerName = "Resolved", OSPlatform = FuseCP.Providers.OS.OSPlatform.Windows, CertificateFingerprint = new string('A', 64) },
				new() { ServerId = 10, ServerName = "Unresolved", OSPlatform = FuseCP.Providers.OS.OSPlatform.Windows, CertificateFingerprint = new string('B', 64) },
				new() { ServerId = 12, ServerName = "Linux", OSPlatform = FuseCP.Providers.OS.OSPlatform.Linux, CertificateFingerprint = new string('C', 64) });
			var valid = CreateEnrollment(9, Guid.NewGuid(), "https://one.example.test", now, now.AddDays(90));
			var expired = CreateEnrollment(10, Guid.NewGuid(), "https://two.example.test", now.AddDays(-40), now.AddDays(1));
			expired.CertificateThumbprint = new string('B', 64);
			var linux = CreateEnrollment(12, Guid.NewGuid(), "https://linux.example.test", now, now.AddDays(90));
			linux.CertificateThumbprint = new string('C', 64);
			database.Set<ServerCertificateEnrollment>().AddRange(valid, expired, linux);
			database.SaveChanges();
			PortalNotificationStore.Set(database, "ServerCertificateRenewal:9", PortalNotificationAudience.Role, 1, "failed", "9", "Failed", 2);
			PortalNotificationStore.Set(database, "ServerCertificateRenewal:10", PortalNotificationAudience.Role, 1, "failed", "10", "Failed", 2);
			PortalNotificationStore.Set(database, "ServerCertificateRenewal:12", PortalNotificationAudience.Role, 1, "failed", "12", "Failed", 2);

			Type helper = typeof(ServerController).Assembly.GetType(
				"FuseCP.EnterpriseServer.ServerCertificateRenewalNotifications", true);
			helper.GetMethod("ClearResolved", BindingFlags.Static | BindingFlags.NonPublic)
				.Invoke(null, new object[] { database, now.AddDays(30) });
			CollectionAssert.AreEquivalent(new[] { "ServerCertificateRenewal:10" },
				database.Set<PortalNotification>().AsNoTracking().Select(item => item.Id).ToArray());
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
			Assert.IsTrue(revoked.RevokedUtc is DateTime revokedUtc && revokedUtc >= now,
				"Revocation must record a timestamp no earlier than the request.");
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
		public void FindReusableRejectsFingerprintRevokedOnAnotherEnrollment()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			var revoked = CreateEnrollment(1, Guid.NewGuid(), "https://one.example.test", now.AddHours(-2), now.AddDays(1));
			revoked.RevokedUtc = now.AddHours(-1);
			revoked.RevokedByUserId = 1;
			var duplicate = CreateEnrollment(9, Guid.NewGuid(), "https://server.example.test", now, now.AddDays(1));
			duplicate.CertificateThumbprint = duplicate.CertificateThumbprint.ToLowerInvariant();
			database.Set<ServerCertificateEnrollment>().AddRange(revoked, duplicate);
			database.SaveChanges();

			Assert.IsTrue(ServerCertificateEnrollmentStore.IsRevoked(database, duplicate.CertificateThumbprint));
			Assert.IsNull(ServerCertificateEnrollmentStore.FindReusable(
				database, 9, new Uri(duplicate.ServerUrl), now));
		}

		[TestMethod]
		public void FindReusableCanSelectDifferentFingerprintAfterDuplicateIsRevoked()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			var revoked = CreateEnrollment(1, Guid.NewGuid(), "https://one.example.test", now.AddHours(-3), now.AddDays(1));
			revoked.RevokedUtc = now.AddHours(-1);
			revoked.RevokedByUserId = 1;
			var duplicate = CreateEnrollment(9, Guid.NewGuid(), "https://server.example.test", now, now.AddDays(1));
			var valid = CreateEnrollment(9, Guid.NewGuid(), duplicate.ServerUrl, now.AddHours(-2), now.AddDays(1));
			valid.CertificateThumbprint = new string('C', 64);
			database.Set<ServerCertificateEnrollment>().AddRange(revoked, duplicate, valid);
			database.SaveChanges();

			ServerCertificateEnrollmentResult result = ServerCertificateEnrollmentStore.FindReusable(
				database, 9, new Uri(duplicate.ServerUrl), now);
			Assert.IsNotNull(result);
			Assert.AreEqual(valid.KeyId, result.KeyId);
		}

		[TestMethod]
		[DoNotParallelize]
		[DataRow("unconfirmed")]
		[DataRow("unauthenticated")]
		[DataRow("non-admin")]
		[DataRow("demo")]
		[DataRow("suspended")]
		[DataRow("unknown-status")]
		[DataRow("supervisor")]
		public void RevocationRejectsMissingAuthorizationOrConfirmation(string failure)
		{
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-TestRevocation-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			try
			{
				DateTime now = DateTime.UtcNow;
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
					database.Set<ServerCertificateEnrollment>().Add(
						CreateEnrollment(9, Guid.NewGuid(), "https://server.example.test", now, now.AddDays(1)));
					database.SaveChanges();
				}
				new SecurityContext().SetThreadPrincipal(new UserInfo
				{
					UserId = failure == "supervisor" ? -1 : 7,
					Role = failure == "non-admin" ? UserRole.User : UserRole.Administrator,
					Status = failure == "suspended" ? UserStatus.Suspended :
						failure == "unknown-status" ? (UserStatus)0 : UserStatus.Active,
					IsDemo = failure == "demo"
				});
				if (failure == "unauthenticated")
				{
					SecurityContext.ResetThreadPrincipal();
					Thread.CurrentPrincipal = new GenericPrincipal(new GenericIdentity(string.Empty), Array.Empty<string>());
				}
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);
				if (failure == "unconfirmed")
					Assert.ThrowsExactly<InvalidOperationException>(() =>
						controller.SetServerCertificateRevoked(new string('A', 64), false));
				else
					Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
						controller.SetServerCertificateRevoked(new string('A', 64), true));
				using var verify = new DataProvider(connectionString);
				Assert.IsFalse(ServerCertificateEnrollmentStore.IsRevoked(verify, new string('A', 64)));
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		[TestMethod]
		[DoNotParallelize]
		public void RevocationRecordsConfirmedAdministrator()
		{
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-TestRevocation-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			try
			{
				DateTime now = DateTime.UtcNow;
				using (var database = new DataProvider(connectionString))
				{
					database.Database.EnsureCreated();
					database.Set<ServerCertificateEnrollment>().AddRange(
						CreateEnrollment(9, Guid.NewGuid(), "https://server.example.test", now, now.AddDays(1)),
						CreateEnrollment(10, Guid.NewGuid(), "https://other.example.test", now, now.AddDays(1)));
					database.SaveChanges();
				}
				new SecurityContext().SetThreadPrincipal(new UserInfo
				{
					UserId = 7, Role = UserRole.Administrator, Status = UserStatus.Active
				});
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);
				Assert.IsTrue(controller.SetServerCertificateRevoked(new string('a', 64), true));
				Assert.IsFalse(controller.SetServerCertificateRevoked(new string('A', 64), true));
				using var verify = new DataProvider(connectionString);
				var records = verify.Set<ServerCertificateEnrollment>().AsNoTracking().ToArray();
				Assert.AreEqual(2, records.Length);
				foreach (ServerCertificateEnrollment record in records)
				{
					Assert.AreEqual(7, record.RevokedByUserId);
					Assert.IsNotNull(record.RevokedUtc);
				}
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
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
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-Revocation-{Guid.NewGuid():N}.sqlite");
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
		public void RenewalFailureEmailIsSentOnceOnlyWhenThereAreErrors()
		{
			var method = typeof(RenewServerCertificatesTask).GetMethod(
				"SendFailureSummary", BindingFlags.Static | BindingFlags.NonPublic);
			int sends = 0;
			string sentBody = null;
			Func<string, string, int> send = (subject, body) =>
			{
				sends++;
				sentBody = body;
				return 0;
			};

			method.Invoke(null, new object[] { Array.Empty<string>(), send });
			Assert.AreEqual(0, sends);
			method.Invoke(null, new object[]
			{
				new[] { "Server ID 9: certificate renewal failed.", "Server ID 10: certificate renewal failed." }, send
			});
			Assert.AreEqual(1, sends);
			StringAssert.Contains(sentBody, "Server ID 9");
			StringAssert.Contains(sentBody, "Server ID 10");
		}

		[TestMethod]
		public void RenewalFailureEmailSurfacesSmtpErrors()
		{
			var method = typeof(RenewServerCertificatesTask).GetMethod(
				"SendFailureSummary", BindingFlags.Static | BindingFlags.NonPublic);
			Func<string, string, int> send = (subject, body) => -1921;
			var exception = Assert.ThrowsExactly<TargetInvocationException>(() =>
				method.Invoke(null, new object[] { new[] { "Server ID 9: certificate renewal failed." }, send }));
			Assert.IsInstanceOfType<InvalidOperationException>(exception.InnerException);
			StringAssert.Contains(exception.InnerException.Message, "-1921");
		}

		[TestMethod]
		public void RenewalFailureEmailUsesOnlyServerAdministratorAndConfiguredSender()
		{
			using DataContext database = CreateDatabase();
			var admin = new User
			{
				UserId = 1, Username = "serveradmin", RoleId = 1, StatusId = 1, Email = "serveradmin@example.test"
			};
			database.Set<User>().AddRange(admin, new User
			{
				UserId = 72, Username = "reseller", RoleId = 2, StatusId = 1, Email = "reseller@example.test"
			});
			database.SaveChanges();
			var settings = new SystemSettings();
			settings["SmtpUsername"] = "sender@example.test";
			string from = null;
			string to = null;
			Func<string, string, string, string, bool, int> send = (sender, recipient, subject, body, isHtml) =>
			{
				from = sender;
				to = recipient;
				Assert.IsFalse(isHtml);
				return 0;
			};
			var method = typeof(RenewServerCertificatesTask).GetMethod(
				"SendFailureEmail", BindingFlags.Static | BindingFlags.NonPublic);
			object[] args = { database, settings, "subject", "body", send };

			method.Invoke(null, args);
			Assert.AreEqual("sender@example.test", from);
			Assert.AreEqual("serveradmin@example.test", to);

			admin.Email = "";
			database.SaveChanges();
			var missingRecipient = Assert.ThrowsExactly<TargetInvocationException>(() => method.Invoke(null, args));
			StringAssert.Contains(missingRecipient.InnerException.Message, "no email address");
			admin.Email = "serveradmin@example.test";
			database.SaveChanges();
			settings["SmtpUsername"] = "";
			var missingSender = Assert.ThrowsExactly<TargetInvocationException>(() => method.Invoke(null, args));
			StringAssert.Contains(missingSender.InnerException.Message, "SMTP username");
		}

		[TestMethod]
		public void SqliteAdminSeedMatchesMigrationTimestamp()
		{
			using var database = new FuseCP.EnterpriseServer.Data.SqliteDbContext("Data Source=:memory:", true);
			var model = database.GetService<IDesignTimeModel>().Model;
			var admin = model.FindEntityType(typeof(User)).GetSeedData()
				.Single(seed => (int)seed["UserId"] == 1);
			var changed = (DateTime)admin["Changed"];
			Assert.AreEqual(new DateTime(2010, 7, 16, 10, 53, 2, 453, DateTimeKind.Utc), changed);
			Assert.AreEqual(DateTimeKind.Utc, changed.Kind);
		}

		[TestMethod]
		public void SqliteNotificationMigrationPreservesExistingEnrollments()
		{
			using var database = new FuseCP.EnterpriseServer.Data.SqliteDbContext("Data Source=:memory:", true);
			database.Database.OpenConnection();
			var migrator = database.GetService<IMigrator>();
			migrator.Migrate("20261204120558_AddServerCertificateOperationTarget");
			DateTime now = DateTime.UtcNow;
			database.Set<ServerCertificateEnrollment>().Add(CreateEnrollment(
				9, Guid.NewGuid(), "https://server.example.test", now, now.AddDays(90)));
			database.SaveChanges();

			migrator.Migrate();

			Assert.AreEqual(9, database.Set<ServerCertificateEnrollment>().Single().ServerId);
			database.Set<PortalNotification>().Add(new PortalNotification
			{
				Id = "upgrade", AudienceType = 0, MessageKey = "upgrade",
				FallbackMessage = "Upgrade verified", Severity = 0
			});
			database.SaveChanges();
			Assert.AreEqual("Upgrade verified", database.Set<PortalNotification>().Single().FallbackMessage);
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
		public void GetIssuedByAuthorityReportsRevocationAcrossMatchingFingerprints()
		{
			using DataContext database = CreateDatabase();
			DateTime now = DateTime.UtcNow;
			var duplicate = CreateEnrollment(1, Guid.NewGuid(), "https://one.example.test", now, now.AddDays(1));
			duplicate.CertificateThumbprint = duplicate.CertificateThumbprint.ToLowerInvariant();
			var valid = CreateEnrollment(2, Guid.NewGuid(), "https://two.example.test", now, now.AddDays(1));
			valid.CertificateThumbprint = new string('C', 64);
			var revoked = CreateEnrollment(3, Guid.NewGuid(), "https://three.example.test", now, now.AddDays(1));
			revoked.AuthorityThumbprint = new string('D', 40);
			revoked.RevokedUtc = now;
			revoked.RevokedByUserId = 1;
			database.Set<ServerCertificateEnrollment>().AddRange(duplicate, valid, revoked);
			database.SaveChanges();

			ServerCertificateIssuedInfo[] results =
				ServerCertificateEnrollmentStore.GetIssuedByAuthority(database, new string('B', 40));

			Assert.AreEqual(2, results.Length);
			Assert.IsTrue(results.Single(result => result.ServerId == 1).IsRevoked);
			Assert.IsFalse(results.Single(result => result.ServerId == 2).IsRevoked);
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
