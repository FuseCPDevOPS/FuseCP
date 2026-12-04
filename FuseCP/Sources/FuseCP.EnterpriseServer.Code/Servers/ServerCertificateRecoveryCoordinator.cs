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
		public static void Recover(ServerCertificateRecoveryConnection connection)
		{
			ArgumentNullException.ThrowIfNull(connection);
			throw RecoveryUnavailable();
		}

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
			throw RecoveryUnavailable();
		}

		private static InvalidOperationException RecoveryUnavailable() =>
			new InvalidOperationException(
				"Server certificate recovery is unavailable until the original operation's Server and helper identity can be verified. " +
				"The operation remains blocked.");

		// Staged sequencing only: do not call until original target identity is durably proven.
		private static void RecoverUnverified(ServerCertificateRecoveryConnection connection)
		{
			ArgumentNullException.ThrowIfNull(connection);
			RecoverCore(connection.OpenDatabase, connection.Snapshot.ServerId, connection.Snapshot.ServerUrl,
				connection.Fence, connection.ReadStatus, connection.Snapshot);
		}

		private static void RecoverUnverified(
			Func<DataContext> openDatabase,
			int serverId,
			string serverUrl,
			ServerCertificateCoordinatedClient client,
			Func<ServerCertificateActivationStatus> readStatus)
		{
			ArgumentNullException.ThrowIfNull(client);
			ArgumentNullException.ThrowIfNull(readStatus);
			RecoverCore(openDatabase, serverId, serverUrl, id => client.Fence(id, serverUrl), _ => readStatus(), null);
		}

		private static void RecoverCore(
			Func<DataContext> openDatabase,
			int serverId,
			string serverUrl,
			Action<Guid> fence,
			Func<Guid, ServerCertificateActivationStatus> readStatus,
			ServerCertificatePinSnapshot connectionSnapshot)
		{
			ArgumentNullException.ThrowIfNull(openDatabase);
			ArgumentNullException.ThrowIfNull(fence);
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
					!string.Equals(snapshot.ServerUrl, serverUrl, StringComparison.Ordinal) ||
					(connectionSnapshot != null && !snapshot.Matches(connectionSnapshot)))
					throw new InvalidOperationException("The Server connection changed before certificate recovery began.");

				fence(operation.OperationId);
				ServerCertificateActivationStatus status = readStatus(operation.OperationId)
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
