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
using FuseCP.EnterpriseServer.Data.Entities;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;

namespace FuseCP.EnterpriseServer
{
	public class RenewServerCertificatesTask : SchedulerTask
	{
		public override void DoWork()
		{
			var failures = new List<string>();
			try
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
						failures.Add("Could not reconcile Server certificate alerts.");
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
						failures.Add($"Server ID {serverId}: certificate renewal failed.");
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
							failures.Add($"Server ID {serverId}: could not save the renewal alert.");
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
						failures.Add($"Server ID {serverId}: could not clear the renewal alert.");
						TaskManager.WriteError("Could not clear the renewal alert for Server ID {0}: {1}",
							serverId.ToString(), ex.ToString());
					}
				}
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) &&
				!(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				failures.Add("The Server certificate renewal task could not complete.");
				TaskManager.WriteError("Server certificate renewal task failed: {0}", ex.ToString());
				throw;
			}
			finally
			{
				try
				{
					SendFailureSummary(failures, SendFailureEmail);
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) &&
					!(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					TaskManager.WriteError("Could not send the Server certificate renewal failure email: {0}", ex.ToString());
				}
			}
		}

		internal static void SendFailureSummary(IReadOnlyCollection<string> failures, Func<string, string, int> send)
		{
			if (failures.Count == 0)
				return;

			string body = "The Server certificate renewal task reported the following problems:" +
				Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, failures) +
				Environment.NewLine + Environment.NewLine + "See the scheduled task log for details.";
			int result = send("FuseCP Server certificate renewal failures", body);
			if (result != 0)
				throw new InvalidOperationException($"SMTP returned error code {result}.");
		}

		private int SendFailureEmail(string subject, string body)
		{
			using DataProvider database = Database.Context;
			SystemSettings settings = SystemController.GetSystemSettingsInternal(SystemSettings.SMTP_SETTINGS, false);
			return SendFailureEmail(database, settings, subject, body, MailHelper.SendMessage);
		}

		internal static int SendFailureEmail(DataContext database, SystemSettings settings, string subject, string body,
			Func<string, string, string, string, bool, int> send)
		{
			string recipient = database.Set<User>()
				.Where(user => user.UserId == 1 && user.RoleId == (int)UserRole.Administrator)
				.Select(user => user.Email).SingleOrDefault();
			if (string.IsNullOrWhiteSpace(recipient))
				throw new InvalidOperationException("The server administrator account has no email address.");

			string sender = settings["SmtpUsername"];
			if (string.IsNullOrWhiteSpace(sender))
				throw new InvalidOperationException("The SMTP username must be configured as the sender email address.");
			return send(sender, recipient, subject, body, false);
		}
	}
}
