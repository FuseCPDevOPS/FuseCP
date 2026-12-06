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
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.EnterpriseServer.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FuseCP.EnterpriseServer
{
	public static class ServerCertificateEnrollmentStore
	{
		// Keep disabled until Linux writer, recovery and upgrade safeguards are validated.
		internal static bool LinuxLifecycleEnabled => false;

		public static List<ServerCertificateEnrollmentResult> GetEnrollments(
			FuseCP.EnterpriseServer.Data.DbContext database,
			int serverId)
		{
			return database.Set<ServerCertificateEnrollment>()
				.Where(enrollment => enrollment.ServerId == serverId)
				.OrderByDescending(enrollment => enrollment.IssuedUtc)
				.Select(enrollment => ToResult(enrollment, false))
				.ToList();
		}

		public static ServerCertificateIssuedInfo[] GetIssuedByAuthority(
			FuseCP.EnterpriseServer.Data.DbContext database,
			string authorityThumbprint)
		{
			ArgumentException.ThrowIfNullOrWhiteSpace(authorityThumbprint);
			string normalizedThumbprint = authorityThumbprint.ToUpperInvariant();
			var revokedEnrollments = database.Set<ServerCertificateEnrollment>()
				.Where(enrollment => enrollment.RevokedUtc != null);
			var certificates = database.Set<ServerCertificateEnrollment>()
				.Where(enrollment => enrollment.AuthorityThumbprint.ToUpper() == normalizedThumbprint)
				.OrderByDescending(enrollment => enrollment.IssuedUtc)
				.Select(enrollment => new ServerCertificateIssuedInfo
				{
					ServerId = enrollment.ServerId,
					ServerName = enrollment.ServerName,
					ServerUrl = enrollment.ServerUrl,
					CertificateFingerprint = enrollment.CertificateThumbprint,
					IsRevoked = revokedEnrollments.Any(revoked =>
						revoked.CertificateThumbprint.ToUpper() == enrollment.CertificateThumbprint.ToUpper()),
					IssuedUtc = enrollment.IssuedUtc,
					NotBeforeUtc = enrollment.NotBeforeUtc,
					NotAfterUtc = enrollment.NotAfterUtc
				})
				.ToArray();
			foreach (ServerCertificateIssuedInfo certificate in certificates)
			{
				certificate.IssuedUtc = AsUtc(certificate.IssuedUtc);
				certificate.NotBeforeUtc = AsUtc(certificate.NotBeforeUtc);
				certificate.NotAfterUtc = AsUtc(certificate.NotAfterUtc);
			}
			return certificates;
		}

		public static ServerCertificateEnrollmentResult FindReusable(
			FuseCP.EnterpriseServer.Data.DbContext database,
			int serverId,
			Uri serverUrl,
			DateTime utcNow,
			string[] discoveredAddresses = null,
			DateTime? minimumValidUntilUtc = null)
		{
			DateTime validUntil = minimumValidUntilUtc > utcNow ? minimumValidUntilUtc.Value : utcNow;
			var revokedEnrollments = database.Set<ServerCertificateEnrollment>()
				.Where(enrollment => enrollment.RevokedUtc != null);
			List<ServerCertificateEnrollment> enrollments = database.Set<ServerCertificateEnrollment>()
				.Where(enrollment => enrollment.ServerId == serverId && enrollment.NotAfterUtc > validUntil &&
					!revokedEnrollments.Any(revoked =>
						revoked.CertificateThumbprint.ToUpper() == enrollment.CertificateThumbprint.ToUpper()))
				.OrderByDescending(enrollment => enrollment.IssuedUtc)
				.ToList();

			foreach (ServerCertificateEnrollment enrollment in enrollments)
			{
				if (Uri.TryCreate(enrollment.ServerUrl, UriKind.Absolute, out Uri issuedUrl) &&
					string.Equals(issuedUrl.Host, serverUrl.Host, StringComparison.OrdinalIgnoreCase))
				{
					if (discoveredAddresses != null)
					{
						using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(enrollment.Certificate);
						if (!ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(certificate, serverUrl, discoveredAddresses))
							return null;
					}

					return ToResult(enrollment, true);
				}
			}

			return null;
		}

		internal static int[] GetServersDueForRenewal(
			FuseCP.EnterpriseServer.Data.DbContext database,
			DateTime renewalDeadlineUtc) =>
			GetServersDueForRenewalCore(database, renewalDeadlineUtc, LinuxLifecycleEnabled);

		internal static int[] GetServersDueForRenewalCore(
			FuseCP.EnterpriseServer.Data.DbContext database,
			DateTime renewalDeadlineUtc, bool includeLinux)
		{
			return (from server in database.Set<FuseCP.EnterpriseServer.Data.Entities.Server>()
				join enrollment in database.Set<ServerCertificateEnrollment>()
					on server.ServerId equals enrollment.ServerId
				where !server.VirtualServer &&
					(server.OSPlatform == FuseCP.Providers.OS.OSPlatform.Windows ||
						(includeLinux && server.OSPlatform == FuseCP.Providers.OS.OSPlatform.Linux)) &&
					server.CertificateFingerprint != null &&
					server.CertificateFingerprint.ToUpper() == enrollment.CertificateThumbprint.ToUpper() &&
					enrollment.NotAfterUtc <= renewalDeadlineUtc
				select server.ServerId)
				.Distinct()
				.ToArray();
		}

		public static bool RecordRevocation(
			FuseCP.EnterpriseServer.Data.DbContext database,
			string certificateFingerprint,
			int userId)
		{
			ArgumentNullException.ThrowIfNull(database);
			string fingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(certificateFingerprint)
				?? throw new ArgumentException("A certificate fingerprint is required.", nameof(certificateFingerprint));
			if (userId <= 0)
				throw new ArgumentOutOfRangeException(nameof(userId));

			var matching = database.Set<ServerCertificateEnrollment>()
				.Where(enrollment => enrollment.CertificateThumbprint.ToUpper() == fingerprint);
			DateTime revokedUtc = DateTime.UtcNow;
			int updated = matching.Where(enrollment => enrollment.RevokedUtc == null)
				.ExecuteUpdate(setters => setters
					.SetProperty(enrollment => enrollment.RevokedUtc, revokedUtc)
					.SetProperty(enrollment => enrollment.RevokedByUserId, userId));

			if (updated == 0 && !matching.Any())
				throw new InvalidOperationException("The certificate enrollment was not found.");

			return updated > 0;
		}

		public static bool IsRevoked(
			FuseCP.EnterpriseServer.Data.DbContext database,
			string certificateFingerprint)
		{
			ArgumentNullException.ThrowIfNull(database);
			string fingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(certificateFingerprint)
				?? throw new ArgumentException("A certificate fingerprint is required.", nameof(certificateFingerprint));
			return database.Set<ServerCertificateEnrollment>()
				.Any(enrollment => enrollment.CertificateThumbprint.ToUpper() == fingerprint &&
					enrollment.RevokedUtc != null);
		}

		public static void EnsureNotRevoked(
			FuseCP.EnterpriseServer.Data.DbContext database,
			string certificateFingerprint)
		{
			if (IsRevoked(database, certificateFingerprint))
				throw new InvalidOperationException("A revoked Server certificate cannot be activated or restored.");
		}

		public static ServerCertificateEnrollment CreateRecord(
			int serverId,
			ServerInfo server,
			ServerCertificateEnrollmentResult result,
			DateTime issuedUtc)
		{
			if (result.Certificate == null || result.Certificate.Length == 0 ||
				result.AuthorityCertificate == null || result.AuthorityCertificate.Length == 0)
				throw new InvalidOperationException("The certificate enrollment result does not contain public certificate material.");

			using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(result.Certificate);

			result.ServerName = server.ServerName;
			result.ServerUrl = server.ServerUrl;
			result.IssuedUtc = AsUtc(issuedUtc);
			result.NotBeforeUtc = certificate.NotBefore.ToUniversalTime();
			result.NotAfterUtc = certificate.NotAfter.ToUniversalTime();
			result.CertificateFingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);

			return new ServerCertificateEnrollment
			{
				ServerId = serverId,
				ServerName = server.ServerName,
				ServerUrl = server.ServerUrl,
				KeyId = result.KeyId,
				Certificate = result.Certificate,
				AuthorityCertificate = result.AuthorityCertificate,
				CertificateThumbprint = result.CertificateFingerprint,
				AuthorityThumbprint = result.AuthorityThumbprint,
				IssuedUtc = result.IssuedUtc,
				NotBeforeUtc = result.NotBeforeUtc,
				NotAfterUtc = result.NotAfterUtc
			};
		}

		private static ServerCertificateEnrollmentResult ToResult(
			ServerCertificateEnrollment enrollment,
			bool wasReused)
		{
			return new ServerCertificateEnrollmentResult
			{
				KeyId = enrollment.KeyId,
				Certificate = enrollment.Certificate,
				AuthorityCertificate = enrollment.AuthorityCertificate,
				AuthorityThumbprint = enrollment.AuthorityThumbprint,
				CertificateFingerprint = enrollment.CertificateThumbprint,
				ServerName = enrollment.ServerName,
				ServerUrl = enrollment.ServerUrl,
				IssuedUtc = AsUtc(enrollment.IssuedUtc),
				NotBeforeUtc = AsUtc(enrollment.NotBeforeUtc),
				NotAfterUtc = AsUtc(enrollment.NotAfterUtc),
				WasReused = wasReused
			};
		}

		private static DateTime AsUtc(DateTime value)
		{
			return value.Kind switch
			{
				DateTimeKind.Utc => value,
				DateTimeKind.Local => value.ToUniversalTime(),
				_ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
			};
		}
	}
}
