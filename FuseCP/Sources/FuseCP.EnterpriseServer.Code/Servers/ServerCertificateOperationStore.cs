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
using System.Data;
using System.Linq;
using FuseCP.EnterpriseServer.Data.Entities;
using FuseCP.Providers.OS;
using FuseCP.Web.Clients;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MySqlConnector;
using Npgsql;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;
using ServerEntity = FuseCP.EnterpriseServer.Data.Entities.Server;

namespace FuseCP.EnterpriseServer
{
	public enum ServerCertificateOperationKind
	{
		Issuance,
		Activation,
		Rollback,
		Revocation,
		Recovery
	}

	public sealed class ServerCertificatePinSnapshot
	{
		internal ServerCertificatePinSnapshot(ServerEntity server, Guid configurationIdentity)
		{
			ServerId = server.ServerId;
			ServerUrl = server.ServerUrl;
			Password = server.Password;
			VirtualServer = server.VirtualServer;
			OSPlatform = server.OSPlatform;
			IsCore = server.IsCore;
			PasswordIsSHA256 = server.PasswordIsSHA256;
			CertificateFingerprint = server.CertificateFingerprint;
			ConfigurationIdentity = configurationIdentity;
		}

		internal int ServerId { get; }
		internal string ServerUrl { get; }
		internal string Password { get; }
		internal bool VirtualServer { get; }
		internal OSPlatform OSPlatform { get; }
		internal bool? IsCore { get; }
		internal bool PasswordIsSHA256 { get; }
		internal string CertificateFingerprint { get; }
		internal Guid ConfigurationIdentity { get; }

		internal bool Matches(ServerEntity server) =>
			server != null &&
			server.ServerId == ServerId &&
			string.Equals(server.ServerUrl, ServerUrl, StringComparison.Ordinal) &&
			string.Equals(server.Password, Password, StringComparison.Ordinal) &&
			server.VirtualServer == VirtualServer &&
			server.OSPlatform == OSPlatform &&
			server.IsCore == IsCore &&
			server.PasswordIsSHA256 == PasswordIsSHA256;

		internal bool Matches(ServerCertificatePinSnapshot other) =>
			other != null &&
			other.ServerId == ServerId &&
			string.Equals(other.ServerUrl, ServerUrl, StringComparison.Ordinal) &&
			string.Equals(other.Password, Password, StringComparison.Ordinal) &&
			other.VirtualServer == VirtualServer &&
			other.OSPlatform == OSPlatform &&
			other.IsCore == IsCore &&
			other.PasswordIsSHA256 == PasswordIsSHA256 &&
			other.ConfigurationIdentity == ConfigurationIdentity &&
			string.Equals(other.CertificateFingerprint, CertificateFingerprint, StringComparison.Ordinal);
	}

	public static class ServerCertificateOperationStore
	{
		private const string ActivationPreflight = "Activation:Preflight";
		private const string ConfigurationWriting = "Configuration:Writing";

		public static ConfigurationWrite BeginConfigurationWrite(DataContext database, int serverId)
		{
			ArgumentNullException.ThrowIfNull(database);
			if (serverId <= 0)
				throw new ArgumentOutOfRangeException(nameof(serverId));
			RequireCleanContext(database);
			return BeginConfigurationWrite(database, serverId, null);
		}

		public static ConfigurationWrite BeginServiceConfigurationWrite(DataContext database, int serviceId)
		{
			ArgumentNullException.ThrowIfNull(database);
			if (serviceId <= 0)
				throw new ArgumentOutOfRangeException(nameof(serviceId));
			RequireCleanContext(database);
			return BeginConfigurationWrite(database, null, serviceId);
		}

		private static ConfigurationWrite BeginConfigurationWrite(DataContext database, int? serverId, int? serviceId)
		{
			// Insert and remove the coordination row in the writer transaction: certificate acquisition must wait for commit or rollback.
			var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			try
			{
				int targetServer;
				if (serverId is int configuredServerId)
				{
					targetServer = configuredServerId;
				}
				else
				{
					int targetServiceId = serviceId ?? throw new InvalidOperationException("A service ID is required for a service configuration write.");
					targetServer = database.Set<Service>().AsNoTracking()
						.Where(service => service.ServiceId == targetServiceId)
						.Select(service => (int?)service.ServerId).SingleOrDefault()
						?? throw new InvalidOperationException("The service no longer exists.");
				}
				Guid owner = Guid.NewGuid();
				if (!TryBegin(database, targetServer, owner, ConfigurationWriting, allowTransaction: true))
					throw new InvalidOperationException(
						"A Server certificate operation is in progress or requires recovery. Resolve it before changing the Server or its services.");
				return new ConfigurationWrite(database, transaction, targetServer, owner);
			}
			catch (Exception exception) when (!(exception is OutOfMemoryException) &&
				!(exception is StackOverflowException) && !(exception is AccessViolationException))
			{
				transaction.Dispose();
				throw;
			}
		}

		public sealed class ConfigurationWrite : IDisposable
		{
			private readonly DataContext database;
			private readonly IDbContextTransaction transaction;
			private readonly int serverId;
			private readonly Guid owner;
			private bool committed;

			internal ConfigurationWrite(DataContext database, IDbContextTransaction transaction, int serverId, Guid owner)
			{
				this.database = database;
				this.transaction = transaction;
				this.serverId = serverId;
				this.owner = owner;
			}

			internal SqlTransaction SqlServerTransaction =>
				transaction.GetDbTransaction() is SqlTransaction sqlTransaction
					? sqlTransaction
					: throw new InvalidOperationException("A SQL Server transaction is required for configuration stored procedures.");

			internal void EnsureTarget(DataContext targetDatabase, int targetServerId)
			{
				if (committed || !ReferenceEquals(database, targetDatabase) || serverId != targetServerId ||
					!ReferenceEquals(database.Database.CurrentTransaction, transaction))
					throw new InvalidOperationException("The configuration write does not own this Server and database transaction.");
			}

			public void Commit()
			{
				if (committed)
					throw new InvalidOperationException("The configuration write has already committed.");
				if (!ReferenceEquals(database.Database.CurrentTransaction, transaction))
					throw new InvalidOperationException("The configuration write transaction is no longer active.");
				RequireCleanContext(database, allowTransaction: true);
				int deleted = database.Set<ServerCertificateOperation>()
					.Where(operation => operation.ServerId == serverId && operation.OperationId == owner &&
						operation.Kind == ConfigurationWriting)
					.ExecuteDelete();
				if (deleted != 1)
					throw new InvalidOperationException("The configuration write no longer owns its Server coordination record.");
				transaction.Commit();
				committed = true;
			}

			public void Dispose() => transaction.Dispose();
		}

		// The caller must commit this record before making any external request.
		public static bool TryBegin(DataContext database, int serverId, Guid operationId, ServerCertificateOperationKind kind)
		{
			if (!Enum.IsDefined(kind))
				throw new ArgumentOutOfRangeException(nameof(kind));
			return TryBegin(database, serverId, operationId, kind.ToString());
		}

		public static bool TryBeginActivationPreflight(DataContext database, int serverId, Guid operationId) =>
			TryBegin(database, serverId, operationId, ActivationPreflight);

		private static bool TryBegin(DataContext database, int serverId, Guid operationId, string kind, bool allowTransaction = false)
		{
			ArgumentNullException.ThrowIfNull(database);
			ValidateIdentity(serverId, operationId);
			RequireCleanContext(database, allowTransaction);

			using IDbContextTransaction ownedTransaction = allowTransaction
				? null
				: database.Database.BeginTransaction(IsolationLevel.Serializable);
			Guid configurationIdentity = LockConfigurationIdentity(database, serverId);
			var operation = new ServerCertificateOperation
			{
				ServerId = serverId,
				OperationId = operationId,
				Kind = kind,
				StartedUtc = DateTime.UtcNow,
				TargetConfigurationIdentity = configurationIdentity
			};
			database.Set<ServerCertificateOperation>().Add(operation);
			try
			{
				database.SaveChanges();
			}
			catch (DbUpdateException exception) when (IsDuplicateKey(exception.InnerException))
			{
				database.Context.Entry(operation).State = EntityState.Detached;
				return false;
			}
			database.Context.Entry(operation).State = EntityState.Detached;
			ownedTransaction?.Commit();
			return true;
		}

		// Commit this transition before sending any helper request.
		public static void StartActivationRemoteWork(DataContext database, int serverId, Guid operationId)
		{
			ArgumentNullException.ThrowIfNull(database);
			ValidateIdentity(serverId, operationId);
			RequireCleanContext(database);
			int updated = database.Set<ServerCertificateOperation>()
				.Where(operation => operation.ServerId == serverId && operation.OperationId == operationId &&
					operation.Kind == ActivationPreflight)
				.ExecuteUpdate(set => set.SetProperty(operation => operation.Kind, nameof(ServerCertificateOperationKind.Activation)));
			if (updated != 1)
				throw new InvalidOperationException("The activation preflight is no longer owned by this operation identifier.");
		}

		// A preflight record can be released without contacting the helper only while this state is still owned.
		public static void ReleaseActivationPreflight(DataContext database, int serverId, Guid operationId)
		{
			ArgumentNullException.ThrowIfNull(database);
			ValidateIdentity(serverId, operationId);
			RequireCleanContext(database);
			int deleted = database.Set<ServerCertificateOperation>()
				.Where(operation => operation.ServerId == serverId && operation.OperationId == operationId &&
					operation.Kind == ActivationPreflight)
				.ExecuteDelete();
			if (deleted != 1)
				throw new InvalidOperationException("The activation preflight is no longer owned by this operation identifier.");
		}

		// Only call after the entire operation, including any remote rollback, is known to have finished.
		public static void Complete(DataContext database, int serverId, Guid operationId)
		{
			ArgumentNullException.ThrowIfNull(database);
			ValidateIdentity(serverId, operationId);
			if (database.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null)
				throw new InvalidOperationException("Certificate coordination requires a context without an existing transaction.");

			int deleted = database.Set<ServerCertificateOperation>()
				.Where(operation => operation.ServerId == serverId && operation.OperationId == operationId &&
					(operation.Kind == nameof(ServerCertificateOperationKind.Issuance) ||
					 operation.Kind == nameof(ServerCertificateOperationKind.Activation) ||
					 operation.Kind == nameof(ServerCertificateOperationKind.Rollback) ||
					 operation.Kind == nameof(ServerCertificateOperationKind.Revocation) ||
					 operation.Kind == nameof(ServerCertificateOperationKind.Recovery) ||
					 operation.Kind == ActivationPreflight))
				.ExecuteDelete();
			if (deleted != 1)
				throw new InvalidOperationException("The certificate operation is no longer owned by this operation identifier or requires coordinated completion.");
		}

		public static ServerCertificatePinSnapshot ReadPinSnapshot(DataContext database, int serverId)
		{
			ArgumentNullException.ThrowIfNull(database);
			if (serverId <= 0)
				throw new ArgumentOutOfRangeException(nameof(serverId));
			RequireCleanContext(database);
			Guid configurationIdentity = ReadConfigurationIdentity(database, serverId);
			ServerEntity server = database.Set<ServerEntity>().AsNoTracking().SingleOrDefault(item => item.ServerId == serverId)
				?? throw new InvalidOperationException("The Server no longer exists.");
			if (ReadConfigurationIdentity(database, serverId) != configurationIdentity)
				throw new InvalidOperationException("The Server configuration changed while its certificate target was read.");
			if (ClientBase.NormalizeCertificateFingerprint(server.CertificateFingerprint) == null)
				throw new InvalidOperationException("The Server does not have a certificate pin.");
			return new ServerCertificatePinSnapshot(server, configurationIdentity);
		}

		internal static Guid ReadConfigurationIdentity(DataContext database, int serverId) =>
			database.Set<ServerCertificateConfigurationState>().AsNoTracking()
				.Where(state => state.ServerId == serverId)
				.Select(state => (Guid?)state.ConfigurationIdentity)
				.SingleOrDefault()
				?? throw new InvalidOperationException(
					"The Server configuration identity is unavailable. Apply the certificate writer-protection migration before continuing.");

		internal static Guid LockConfigurationIdentity(DataContext database, int serverId)
		{
			if (database.Database.CurrentTransaction == null)
				throw new InvalidOperationException("Server configuration identity locking requires an active transaction.");

			string lockSql = database.Context.Database.ProviderName switch
			{
				"Microsoft.EntityFrameworkCore.SqlServer" =>
					"UPDATE [ServerCertificateConfigurationStates] WITH (UPDLOCK, HOLDLOCK) " +
					"SET [ConfigurationIdentity] = [ConfigurationIdentity] WHERE [ServerID] = {0}",
				"Microsoft.EntityFrameworkCore.Sqlite" =>
					"UPDATE \"ServerCertificateConfigurationStates\" SET \"ConfigurationIdentity\" = \"ConfigurationIdentity\" WHERE \"ServerID\" = {0}",
				"Pomelo.EntityFrameworkCore.MySql" =>
					"UPDATE `ServerCertificateConfigurationStates` SET `ConfigurationIdentity` = `ConfigurationIdentity` WHERE `ServerID` = {0}",
				"Npgsql.EntityFrameworkCore.PostgreSQL" =>
					"UPDATE \"ServerCertificateConfigurationStates\" SET \"ConfigurationIdentity\" = \"ConfigurationIdentity\" WHERE \"ServerID\" = {0}",
				_ => throw new NotSupportedException(
					$"Server configuration identity locking is not supported by database provider '{database.Context.Database.ProviderName}'.")
			};
			database.Context.Database.ExecuteSqlRaw(lockSql, serverId);
			return ReadConfigurationIdentity(database, serverId);
		}

		public static void UpdatePin(
			DataContext database,
			ServerCertificatePinSnapshot snapshot,
			Guid operationId,
			ServerCertificateOperationKind kind,
			string fingerprint)
		{
			ArgumentNullException.ThrowIfNull(database);
			ArgumentNullException.ThrowIfNull(snapshot);
			ValidateIdentity(snapshot.ServerId, operationId);
			if (!CanMutatePin(kind))
				throw new ArgumentOutOfRangeException(nameof(kind));
			string newPin = ClientBase.NormalizeCertificateFingerprint(fingerprint)
				?? throw new ArgumentException("A certificate fingerprint is required.", nameof(fingerprint));
			RequireCleanContext(database);

			string originalKind = kind.ToString();
			string updatingKind = originalKind + ":PinUpdate";
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			if (LockConfigurationIdentity(database, snapshot.ServerId) != snapshot.ConfigurationIdentity)
				throw new InvalidOperationException("The Server configuration changed during the certificate operation.");

			// A real row update holds ownership against concurrent completion until the pin transaction commits.
			int owned = database.Set<ServerCertificateOperation>()
				.Where(operation => operation.ServerId == snapshot.ServerId &&
					operation.OperationId == operationId && operation.Kind == originalKind &&
					operation.TargetConfigurationIdentity == snapshot.ConfigurationIdentity)
				.ExecuteUpdate(set => set.SetProperty(operation => operation.Kind, updatingKind));
			if (owned != 1)
				throw new InvalidOperationException("The certificate operation is no longer owned by this operation identifier.");

			ServerEntity current = database.Set<ServerEntity>().AsNoTracking()
				.SingleOrDefault(server => server.ServerId == snapshot.ServerId);
			if (!snapshot.Matches(current) ||
				!string.Equals(current.CertificateFingerprint, snapshot.CertificateFingerprint, StringComparison.Ordinal))
				throw new InvalidOperationException("The Server connection or certificate pin changed during the certificate operation.");

			ServerCertificateEnrollmentStore.EnsureNotRevoked(database, newPin);

			int updated = database.Set<ServerEntity>()
				.Where(server => server.ServerId == snapshot.ServerId &&
					server.CertificateFingerprint == snapshot.CertificateFingerprint)
				.ExecuteUpdate(set => set.SetProperty(server => server.CertificateFingerprint, newPin));
			if (updated != 1)
				throw new InvalidOperationException("The Server connection or certificate pin changed during the certificate operation.");

			ServerEntity afterUpdate = database.Set<ServerEntity>().AsNoTracking()
				.SingleOrDefault(server => server.ServerId == snapshot.ServerId);
			if (!snapshot.Matches(afterUpdate) ||
				!string.Equals(afterUpdate.CertificateFingerprint, newPin, StringComparison.Ordinal))
				throw new InvalidOperationException("The Server connection or certificate pin changed during the certificate operation.");

			int restored = database.Set<ServerCertificateOperation>()
				.Where(operation => operation.ServerId == snapshot.ServerId &&
					operation.OperationId == operationId && operation.Kind == updatingKind)
				.ExecuteUpdate(set => set.SetProperty(operation => operation.Kind, originalKind));
			if (restored != 1)
				throw new InvalidOperationException("The certificate operation ownership record could not be restored.");
			transaction.Commit();
		}

		// Call only after the remote operation and any automatic rollback have been fenced and verified.
		public static void CompleteWithPin(
			DataContext database,
			ServerCertificatePinSnapshot snapshot,
			Guid operationId,
			ServerCertificateOperationKind kind,
			string expectedFingerprint)
		{
			ArgumentNullException.ThrowIfNull(database);
			ArgumentNullException.ThrowIfNull(snapshot);
			ValidateIdentity(snapshot.ServerId, operationId);
			if (!CanMutatePin(kind))
				throw new ArgumentOutOfRangeException(nameof(kind));
			string expectedPin = ClientBase.NormalizeCertificateFingerprint(expectedFingerprint)
				?? throw new ArgumentException("A certificate fingerprint is required.", nameof(expectedFingerprint));
			RequireCleanContext(database);

			string originalKind = kind.ToString();
			string completingKind = originalKind + ":Completing";
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			if (LockConfigurationIdentity(database, snapshot.ServerId) != snapshot.ConfigurationIdentity)
				throw new InvalidOperationException("The Server configuration changed before certificate completion.");
			int owned = database.Set<ServerCertificateOperation>()
				.Where(operation => operation.ServerId == snapshot.ServerId &&
					operation.OperationId == operationId && operation.Kind == originalKind &&
					operation.TargetConfigurationIdentity == snapshot.ConfigurationIdentity)
				.ExecuteUpdate(set => set.SetProperty(operation => operation.Kind, completingKind));
			if (owned != 1)
				throw new InvalidOperationException("The certificate operation is no longer owned by this operation identifier.");

			ServerEntity current = database.Set<ServerEntity>().AsNoTracking()
				.SingleOrDefault(server => server.ServerId == snapshot.ServerId);
			if (!snapshot.Matches(current) ||
				!string.Equals(ClientBase.NormalizeCertificateFingerprint(current.CertificateFingerprint), expectedPin, StringComparison.Ordinal))
				throw new InvalidOperationException("The Server connection or certificate pin changed before completion.");

			ServerCertificateEnrollmentStore.EnsureNotRevoked(database, expectedPin);

			int deleted = database.Set<ServerCertificateOperation>()
				.Where(operation => operation.ServerId == snapshot.ServerId &&
					operation.OperationId == operationId && operation.Kind == completingKind)
				.ExecuteDelete();
			if (deleted != 1)
				throw new InvalidOperationException("The certificate operation ownership record could not be completed.");
			transaction.Commit();
		}

		// The original helper operation must have been fenced before ownership can be handed off.
		public static void HandoffToRecovery(
			DataContext database,
			ServerCertificatePinSnapshot snapshot,
			Guid originalOperationId,
			ServerCertificateOperationKind originalKind,
			Guid recoveryOperationId)
		{
			ArgumentNullException.ThrowIfNull(database);
			ArgumentNullException.ThrowIfNull(snapshot);
			ValidateIdentity(snapshot.ServerId, originalOperationId);
			ValidateIdentity(snapshot.ServerId, recoveryOperationId);
			if (!CanMutatePin(originalKind))
				throw new ArgumentOutOfRangeException(nameof(originalKind));
			if (originalOperationId == recoveryOperationId)
				throw new ArgumentException("Recovery requires a new certificate operation identifier.", nameof(recoveryOperationId));
			RequireCleanContext(database);

			string originalKindName = originalKind.ToString();
			string handoffKind = originalKindName + ":RecoveryLock";
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			if (LockConfigurationIdentity(database, snapshot.ServerId) != snapshot.ConfigurationIdentity)
				throw new InvalidOperationException("The Server configuration changed before recovery ownership was acquired.");
			int owned = database.Set<ServerCertificateOperation>()
				.Where(operation => operation.ServerId == snapshot.ServerId &&
					operation.OperationId == originalOperationId && operation.Kind == originalKindName &&
					operation.TargetConfigurationIdentity == snapshot.ConfigurationIdentity)
				.ExecuteUpdate(set => set.SetProperty(operation => operation.Kind, handoffKind));
			if (owned != 1)
				throw new InvalidOperationException("The certificate operation is no longer owned by this operation identifier.");

			ServerEntity current = database.Set<ServerEntity>().AsNoTracking()
				.SingleOrDefault(server => server.ServerId == snapshot.ServerId);
			if (!snapshot.Matches(current) ||
				!string.Equals(current.CertificateFingerprint, snapshot.CertificateFingerprint, StringComparison.Ordinal))
				throw new InvalidOperationException("The Server connection or certificate pin changed before recovery ownership was acquired.");

			int handedOff = database.Set<ServerCertificateOperation>()
				.Where(operation => operation.ServerId == snapshot.ServerId &&
					operation.OperationId == originalOperationId && operation.Kind == handoffKind)
				.ExecuteUpdate(set => set
					.SetProperty(operation => operation.OperationId, recoveryOperationId)
					.SetProperty(operation => operation.Kind, nameof(ServerCertificateOperationKind.Recovery)));
			if (handedOff != 1)
				throw new InvalidOperationException("The certificate operation could not be handed off to recovery.");
			transaction.Commit();
		}

		private static bool CanMutatePin(ServerCertificateOperationKind kind) =>
			kind == ServerCertificateOperationKind.Activation ||
			kind == ServerCertificateOperationKind.Rollback ||
			kind == ServerCertificateOperationKind.Recovery;

		private static void ValidateIdentity(int serverId, Guid operationId)
		{
			if (serverId <= 0)
				throw new ArgumentOutOfRangeException(nameof(serverId));
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
		}

		internal static void RequireCleanContext(DataContext database, bool allowTransaction = false)
		{
			if ((!allowTransaction && database.Database.CurrentTransaction != null) || System.Transactions.Transaction.Current != null ||
				database.Context.ChangeTracker.HasChanges())
				throw new InvalidOperationException("Certificate coordination requires a clean context without an existing transaction.");
		}

		internal static bool IsDuplicateKey(Exception exception)
		{
			return exception switch
			{
				SqliteException sqlite => sqlite.SqliteExtendedErrorCode == 1555 || sqlite.SqliteExtendedErrorCode == 2067,
				SqlException sqlServer => sqlServer.Number == 2601 || sqlServer.Number == 2627,
				MySqlException mySql => mySql.Number == 1062,
				PostgresException postgres => postgres.SqlState == PostgresErrorCodes.UniqueViolation,
				_ => false
			};
		}
	}
}
