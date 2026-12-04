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

namespace FuseCP.EnterpriseServer
{
	public class RenewServerCertificatesTask : SchedulerTask
	{
		public override void DoWork()
		{
			DateTime deadline = DateTime.UtcNow.AddDays(30);
			int[] serverIds;
			using (DataProvider database = Database.Context)
			{
				serverIds = ServerCertificateEnrollmentStore.GetServersDueForRenewal(database, deadline);
				try
				{
					ServerCertificateRenewalNotifications.ClearResolved(database, deadline);
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) &&
					!(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					TaskManager.WriteError("Could not reconcile Server certificate alerts: {0}", ex.ToString());
				}
			}

			foreach (int serverId in serverIds)
			{
				bool renewed = false;
				try
				{
					ServerInfo server = ServerController.GetServerById(serverId, false);
					if (server == null || string.IsNullOrWhiteSpace(server.CertificateFingerprint))
						throw new InvalidOperationException("The Server or its pinned certificate was not found.");
					using (DataProvider database = Database.Context)
						ServerCertificateEnrollmentStore.EnsureNotRevoked(database, server.CertificateFingerprint);

					ServerCertificateEnrollmentResult enrollment =
						ServerController.IssueServerCertificateForRenewal(serverId, deadline);
					if (enrollment == null)
						throw new InvalidOperationException("Certificate renewal was not authorized.");
					if (ServerController.ActivateRenewedServerCertificate(serverId, enrollment.CertificateFingerprint) == null)
						throw new InvalidOperationException("Certificate activation was not authorized.");
					renewed = true;
					TaskManager.Write("Renewed the Server certificate for Server ID {0}.", serverId.ToString());
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) &&
					!(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					TaskManager.WriteError("Server certificate renewal failed for Server ID {0}: {1}",
						serverId.ToString(), ex.ToString());
					try
					{
						using DataProvider database = Database.Context;
						ServerCertificateRenewalNotifications.SetFailure(database, serverId);
					}
					catch (Exception notificationException) when (!(notificationException is OutOfMemoryException) &&
						!(notificationException is StackOverflowException) && !(notificationException is AccessViolationException))
					{
						TaskManager.WriteError("Could not save the renewal alert for Server ID {0}: {1}",
							serverId.ToString(), notificationException.ToString());
					}
				}
				if (!renewed)
					continue;
				try
				{
					using DataProvider database = Database.Context;
					PortalNotificationStore.Clear(database, ServerCertificateRenewalNotifications.GetId(serverId));
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) &&
					!(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					TaskManager.WriteError("Could not clear the renewal alert for Server ID {0}: {1}",
						serverId.ToString(), ex.ToString());
				}
			}
		}
	}
}
