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
using System.Globalization;
using System.Linq;
using FuseCP.EnterpriseServer.Data.Entities;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;

namespace FuseCP.EnterpriseServer
{
	internal static class ServerCertificateRenewalNotifications
	{
		private const string IdPrefix = "ServerCertificateRenewal:";

		internal static string GetId(int serverId) => IdPrefix + serverId.ToString(CultureInfo.InvariantCulture);

		internal static PortalNotificationInfo CreateExpiring(int serverId)
		{
			string server = serverId.ToString(CultureInfo.InvariantCulture);
			return new PortalNotificationInfo
			{
				Id = GetId(serverId),
				MessageKey = "Notification.ServerCertificateExpiring",
				MessageArgument = server,
				FallbackMessage = $"The certificate for Server ID {server} expires within 30 days.",
				Severity = 1
			};
		}

		internal static void SetFailure(DataContext database, int serverId)
		{
			string server = serverId.ToString(CultureInfo.InvariantCulture);
			PortalNotificationStore.Set(database, GetId(serverId), PortalNotificationAudience.Role,
				(int)UserRole.Administrator, "Notification.ServerCertificateRenewalFailed", server,
				$"Server certificate renewal failed for Server ID {server}. Check the scheduled task log.", 2);
		}

		internal static void ClearResolved(DataContext database, DateTime deadline) =>
			ClearResolvedCore(database, deadline, ServerCertificateEnrollmentStore.LinuxLifecycleEnabled);

		internal static void ClearResolvedCore(DataContext database, DateTime deadline, bool includeLinux)
		{
			var revoked = database.Set<ServerCertificateEnrollment>().Where(item => item.RevokedUtc != null);
			int[] resolvedIds = (from server in database.Set<Data.Entities.Server>()
				join enrollment in database.Set<ServerCertificateEnrollment>() on server.ServerId equals enrollment.ServerId
				where !server.VirtualServer &&
					(server.OSPlatform == FuseCP.Providers.OS.OSPlatform.Windows ||
						(includeLinux && server.OSPlatform == FuseCP.Providers.OS.OSPlatform.Linux)) &&
					server.CertificateFingerprint != null &&
					server.CertificateFingerprint.ToUpper() == enrollment.CertificateThumbprint.ToUpper() &&
					enrollment.NotAfterUtc > deadline &&
					!revoked.Any(item => item.CertificateThumbprint.ToUpper() == enrollment.CertificateThumbprint.ToUpper())
				select server.ServerId).Distinct().ToArray();

			foreach (int serverId in resolvedIds)
				PortalNotificationStore.Clear(database, GetId(serverId));
		}
	}
}
