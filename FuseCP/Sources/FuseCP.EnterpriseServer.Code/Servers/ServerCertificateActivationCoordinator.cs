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
using FuseCP.Providers.OS;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;

namespace FuseCP.EnterpriseServer
{
	public static class ServerCertificateActivationCoordinator
	{
		// The callback must verify the binding and use the owner-guarded pin update before returning.
		public static ServerCertificateActivationResult Run(
			Func<DataContext> openDatabase,
			int serverId,
			string serverUrl,
			ServerCertificateCoordinatedClient client,
			Func<Guid, ServerCertificateActivationResult> activateAndVerify)
		{
			ArgumentNullException.ThrowIfNull(openDatabase);
			ArgumentNullException.ThrowIfNull(client);
			ArgumentNullException.ThrowIfNull(activateAndVerify);
			if (serverId <= 0)
				throw new ArgumentOutOfRangeException(nameof(serverId));
			if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out Uri uri) ||
				!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(uri.UserInfo))
				throw new ArgumentException("An absolute HTTPS Server URL without user information is required.", nameof(serverUrl));

			Guid operationId = Guid.NewGuid();
			using (DataContext database = openDatabase())
			{
				if (!ServerCertificateOperationStore.TryBeginActivationPreflight(database, serverId, operationId))
					throw new InvalidOperationException(
						"Another Server certificate operation is in progress or requires recovery. Retry after it is resolved.");
			}

			ServerCertificatePinSnapshot snapshot;
			try
			{
				using (DataContext database = openDatabase())
					snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, serverId);
				if (snapshot.VirtualServer || snapshot.OSPlatform != OSPlatform.Windows ||
					!string.Equals(snapshot.ServerUrl, serverUrl, StringComparison.Ordinal))
					throw new InvalidOperationException("The Server connection changed before certificate coordination began.");
			}
			catch (Exception exception) when (!(exception is OutOfMemoryException) &&
				!(exception is StackOverflowException) && !(exception is AccessViolationException))
			{
				try
				{
					using DataContext database = openDatabase();
					ServerCertificateOperationStore.ReleaseActivationPreflight(database, serverId, operationId);
				}
				catch (Exception cleanupException) when (!(cleanupException is OutOfMemoryException) &&
					!(cleanupException is StackOverflowException) && !(cleanupException is AccessViolationException))
				{
					throw new InvalidOperationException(
						$"The Server certificate operation {operationId} failed before any helper request, " +
						"but its ownership could not be released or confirmed. Check its durable record before retrying.",
						new AggregateException(exception, cleanupException));
				}
				throw;
			}

			try
			{
				using (DataContext database = openDatabase())
					ServerCertificateOperationStore.StartActivationRemoteWork(database, serverId, operationId);
				client.Enable(operationId, serverUrl);
				ServerCertificateActivationResult result = activateAndVerify(operationId)
					?? throw new InvalidOperationException("The coordinated activation returned no verified result.");
				client.Fence(operationId, serverUrl);
				using (DataContext database = openDatabase())
					ServerCertificateOperationStore.CompleteWithPin(database, snapshot, operationId,
						ServerCertificateOperationKind.Activation, result.CertificateFingerprint);
				return result;
			}
			catch (Exception exception) when (!(exception is OutOfMemoryException) &&
				!(exception is StackOverflowException) && !(exception is AccessViolationException))
			{
				throw new InvalidOperationException(
					$"The Server certificate operation {operationId} has an uncertain outcome. " +
					"Check its durable record and recover it safely before retrying; do not clear it based on a timeout.",
					exception);
			}
		}
	}
}
