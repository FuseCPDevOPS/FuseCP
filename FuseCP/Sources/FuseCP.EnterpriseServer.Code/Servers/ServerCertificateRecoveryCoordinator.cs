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
using System.Linq;
using FuseCP.EnterpriseServer.Data.Entities;
using FuseCP.Providers.OS;
using FuseCP.Web.Clients;
using Microsoft.EntityFrameworkCore;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;

namespace FuseCP.EnterpriseServer
{
	public static class ServerCertificateRecoveryCoordinator
	{
		// Both calls must use an authenticated connection pinned to the same registered Server.
		public static void Recover(
			Func<DataContext> openDatabase,
			int serverId,
			string serverUrl,
			ServerCertificateCoordinatedClient client,
			Func<ServerCertificateActivationStatus> readStatus)
		{
			ArgumentNullException.ThrowIfNull(openDatabase);
			ArgumentNullException.ThrowIfNull(client);
			ArgumentNullException.ThrowIfNull(readStatus);
			if (serverId <= 0)
				throw new ArgumentOutOfRangeException(nameof(serverId));
			if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out Uri uri) ||
				!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(uri.UserInfo))
				throw new ArgumentException("An absolute HTTPS Server URL without user information is required.", nameof(serverUrl));

			ServerCertificateOperation operation;
			ServerCertificatePinSnapshot snapshot;
			using (DataContext database = openDatabase())
			{
				operation = database.Set<ServerCertificateOperation>().AsNoTracking()
					.SingleOrDefault(item => item.ServerId == serverId)
					?? throw new InvalidOperationException("There is no pending Server certificate operation to recover.");
				if (operation.OperationId == Guid.Empty)
					throw new InvalidOperationException("The pending Server certificate operation has an invalid identifier.");
				snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, serverId);
			}

			ServerCertificateOperationKind kind;
			if (operation.Kind == nameof(ServerCertificateOperationKind.Activation))
				kind = ServerCertificateOperationKind.Activation;
			else if (operation.Kind == nameof(ServerCertificateOperationKind.Rollback))
				kind = ServerCertificateOperationKind.Rollback;
			else if (operation.Kind == nameof(ServerCertificateOperationKind.Recovery))
				kind = ServerCertificateOperationKind.Recovery;
			else
				throw new InvalidOperationException("This Server certificate operation cannot be recovered by fencing activation and rollback.");

			try
			{
				if (snapshot.VirtualServer || snapshot.OSPlatform != OSPlatform.Windows ||
					!string.Equals(snapshot.ServerUrl, serverUrl, StringComparison.Ordinal))
					throw new InvalidOperationException("The Server connection changed before certificate recovery began.");

				client.Fence(operation.OperationId, serverUrl);
				ServerCertificateActivationStatus status = readStatus()
					?? throw new InvalidOperationException("The Server returned no certificate activation status.");
				string pin = ClientBase.NormalizeCertificateFingerprint(snapshot.CertificateFingerprint);
				string binding = ClientBase.NormalizeCertificateFingerprint(status.CurrentCertificateFingerprint);
				if (pin == null || !string.Equals(binding, pin, StringComparison.Ordinal))
					throw new InvalidOperationException("The Server binding and Enterprise pin do not match; the operation remains blocked.");

				using (DataContext database = openDatabase())
					ServerCertificateOperationStore.CompleteWithPin(database, snapshot, operation.OperationId, kind, pin);
			}
			catch (Exception exception) when (!(exception is OutOfMemoryException) &&
				!(exception is StackOverflowException) && !(exception is AccessViolationException))
			{
				throw new InvalidOperationException(
					$"Recovery of Server certificate operation {operation.OperationId} was not confirmed. " +
					"Check its durable record; do not clear it based on a timeout or status alone.",
					exception);
			}
		}
	}
}
