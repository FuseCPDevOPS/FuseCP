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
using System.Collections;
using System.Collections.Specialized;
using System.Data;
using System.DirectoryServices;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.Providers;
using FuseCP.Providers.OS;
using FuseCP.Server.Client;
using FuseCP.Web.Clients;
using Microsoft.EntityFrameworkCore;
using DataContext = FuseCP.EnterpriseServer.Data.DbContext;
using RemoteOperatingSystem = FuseCP.Server.Client.OperatingSystem;
using ServerEntity = FuseCP.EnterpriseServer.Data.Entities.Server;
using ServiceEntity = FuseCP.EnterpriseServer.Data.Entities.Service;
using ProviderEntity = FuseCP.EnterpriseServer.Data.Entities.Provider;
using ResourceGroupEntity = FuseCP.EnterpriseServer.Data.Entities.ResourceGroup;
using ServicePropertyEntity = FuseCP.EnterpriseServer.Data.Entities.ServiceProperty;
using ServerCertificateOperationEntity = FuseCP.EnterpriseServer.Data.Entities.ServerCertificateOperation;
using ServerCertificateEnrollmentEntity = FuseCP.EnterpriseServer.Data.Entities.ServerCertificateEnrollment;

namespace FuseCP.EnterpriseServer
{
	public sealed class ServerCertificateRecoveryConnection : IDisposable
	{
		private const string IdentifiedPreflight = "Identified:Preflight";
		private const string IdentifiedBinding = "Identified:Binding";
		private const string IdentifiedEnabling = "Identified:Enabling";
		private const string IdentifiedPreRecover = "Identified:PreRecover";
		private const string IdentifiedStarting = "Identified:Starting";
		private const string IdentifiedActivation = "Identified:Activation";
		private const string IdentifiedRollback = "Identified:Rollback";
		private const string IdentifiedCompleting = "Identified:Completing";
		private readonly ServerCertificatePinSnapshot snapshot;
		private readonly RegisteredOsService registeredOsService;
		private readonly RemoteServerSettings serverSettings;
		private readonly RemoteOperatingSystem operatingSystem;
		private readonly ServerCertificateCoordinatedClient coordinatedClient;
		private readonly ServerCertificateIdentifiedClient identifiedClient;
		private readonly IdentifiedRecoveryEvidence identifiedRecovery;
		private readonly string identifiedRecoveryKind;
		private readonly RecoveryPinSelection recoveryPins;
		private enum RecoveryPinSelection { Both, Issued, Previous }
		internal Func<DataContext> OpenDatabase { get; }
		internal ServerCertificatePinSnapshot Snapshot => snapshot;

		private ServerCertificateRecoveryConnection(
			Func<DataContext> openDatabase, ServerCertificatePinSnapshot snapshot,
			RegisteredOsService registeredOsService, RemoteServerSettings serverSettings,
			RemoteOperatingSystem operatingSystem,
			IdentifiedRecoveryEvidence identifiedRecovery, RecoveryPinSelection recoveryPins,
			string identifiedRecoveryKind)
		{
			OpenDatabase = openDatabase;
			this.snapshot = snapshot;
			this.registeredOsService = registeredOsService;
			this.serverSettings = serverSettings;
			this.operatingSystem = operatingSystem;
			coordinatedClient = new ServerCertificateCoordinatedClient(operatingSystem);
			identifiedClient = new ServerCertificateIdentifiedClient(operatingSystem);
			this.identifiedRecovery = identifiedRecovery;
			this.recoveryPins = recoveryPins;
			this.identifiedRecoveryKind = identifiedRecoveryKind;
		}

		public static ServerCertificateRecoveryConnection Open(
			Func<DataContext> openDatabase,
			int serverId,
			ServerProxyConfigurator registeredService) =>
			OpenCore(openDatabase, serverId, registeredService, null, RecoveryPinSelection.Both);

		// Staged only: recovery must fence the original helper operation before changing the pin.
		private static ServerCertificateRecoveryConnection OpenIdentifiedRecovery(
			Func<DataContext> openDatabase, int serverId,
			ServerProxyConfigurator registeredService, Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
			return OpenCore(openDatabase, serverId, registeredService, operationId, RecoveryPinSelection.Both);
		}

		private static ServerCertificateRecoveryConnection OpenIdentifiedCompletion(
			Func<DataContext> openDatabase, int serverId,
			ServerProxyConfigurator registeredService, Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
			return OpenCore(openDatabase, serverId, registeredService, operationId, RecoveryPinSelection.Issued);
		}

		private static ServerCertificateRecoveryConnection OpenIdentifiedPreviousCompletion(
			Func<DataContext> openDatabase, int serverId,
			ServerProxyConfigurator registeredService, Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
			return OpenCore(openDatabase, serverId, registeredService, operationId, RecoveryPinSelection.Previous);
		}

		private static ServerCertificateRecoveryConnection OpenCore(
			Func<DataContext> openDatabase,
			int serverId,
			ServerProxyConfigurator registeredService,
			Guid? recoveryOperationId,
			RecoveryPinSelection recoveryPins,
			string recoveryKind = IdentifiedActivation)
		{
			ArgumentNullException.ThrowIfNull(openDatabase);
			ArgumentNullException.ThrowIfNull(registeredService);
			string suppliedSecret = registeredService.ServerPassword;
			bool suppliedPasswordIsSha256 = registeredService.PasswordIsSHA256;
			bool useServerRequestAuthentication = registeredService.UseServerRequestAuthentication;
			ServerCertificatePinSnapshot snapshot;
			RegisteredOsService osService;
			RemoteServerSettings serverSettings;
			IdentifiedRecoveryEvidence recovery = null;
			using (DataContext database = openDatabase())
			{
				snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, serverId);
				osService = ReadRegisteredOsService(database, serverId);
				ServerEntity server = database.Set<ServerEntity>().AsNoTracking().Single(item => item.ServerId == serverId);
				if (!snapshot.Matches(server) ||
					!string.Equals(snapshot.CertificateFingerprint, server.CertificateFingerprint, StringComparison.Ordinal))
					throw new InvalidOperationException("The Server connection changed while preparing certificate recovery.");
				serverSettings = CreateServerSettings(server);
				if (ServerCertificateOperationStore.ReadConfigurationIdentity(database, serverId) != snapshot.ConfigurationIdentity)
					throw new InvalidOperationException("The Server or service settings changed while preparing certificate recovery.");
				if (recoveryOperationId.HasValue)
					recovery = ReadIdentifiedRecoveryEvidence(database, snapshot, osService, recoveryOperationId.Value, recoveryKind);
			}

			if (snapshot.VirtualServer ||
				(snapshot.OSPlatform != OSPlatform.Windows && snapshot.OSPlatform != OSPlatform.Linux) ||
				!Uri.TryCreate(snapshot.ServerUrl, UriKind.Absolute, out Uri uri) ||
				!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(uri.UserInfo) ||
				!string.Equals(snapshot.ServerUrl, registeredService.ServerUrl, StringComparison.Ordinal))
				throw new InvalidOperationException("Recovery requires a registered Windows or Linux Server's pinned HTTPS URL.");
			if (!useServerRequestAuthentication || string.IsNullOrWhiteSpace(suppliedSecret))
				throw new InvalidOperationException("Recovery requires Server request authentication with a configured shared secret.");
			if (suppliedPasswordIsSha256 != snapshot.PasswordIsSHA256 ||
				!ServerRequestAuthentication.FixedTimeEquals(
					suppliedSecret,
					ServiceProviderProxy.NormalizeServerSharedSecret(
						ServerController.DecryptServerSecretCompat(snapshot.Password, "Password", snapshot.ServerId),
						snapshot.PasswordIsSHA256)))
				throw new InvalidOperationException("Recovery credentials do not match the registered Server.");
			if (!osService.Matches(registeredService.ProviderSettings))
				throw new InvalidOperationException("Recovery provider settings do not match the registered OS service.");

			string pin = ClientBase.NormalizeCertificateFingerprint(snapshot.CertificateFingerprint);
			string[] suppliedPins = ClientBase.NormalizeCertificateFingerprints(
				(registeredService.ServerCertificateFingerprints ?? Array.Empty<string>())
					.Concat(new[] { registeredService.ServerCertificateFingerprint }));
			if (suppliedPins.Any(candidate => !string.Equals(candidate, pin, StringComparison.Ordinal)))
				throw new InvalidOperationException("Recovery cannot accept a certificate outside the registered Server pin.");
			var settings = new ServerProxyConfigurator
			{
				ServerUrl = snapshot.ServerUrl,
				ServerPassword = suppliedSecret,
				PasswordIsSHA256 = suppliedPasswordIsSha256,
				UseServerRequestAuthentication = true,
				ServerCertificateFingerprint = pin,
				ServerCertificateFingerprints = recovery == null
					? Array.Empty<string>()
					: recoveryPins == RecoveryPinSelection.Issued ? new[] { recovery.IssuedFingerprint }
					: recoveryPins == RecoveryPinSelection.Previous ? new[] { recovery.PreviousFingerprint }
					: new[] { recovery.PreviousFingerprint, recovery.IssuedFingerprint },
				ProviderSettings = osService.CreateProviderSettings(),
				ServerSettings = serverSettings,
				Timeout = registeredService.Timeout,
				IsCore = snapshot.IsCore
			};
			var client = new RemoteOperatingSystem();
			var connection = new ServerCertificateRecoveryConnection(
				openDatabase, snapshot, osService, serverSettings, client, recovery, recoveryPins, recoveryKind);
			try
			{
				client.ServerCertificateRevocationCheck = fingerprint =>
				{
					using DataContext database = openDatabase();
					if (recovery != null)
						connection.EnsureIdentifiedRecoveryTarget(database);
					return ServerCertificateEnrollmentStore.IsRevoked(database, fingerprint);
				};
				settings.Configure(client);
				if (!client.IsHttps || !client.IsAuthenticated || client.SoapHeader == null ||
					string.IsNullOrEmpty(client.Credentials.Password) ||
					!string.IsNullOrEmpty(client.Credentials.UserName))
					throw new InvalidOperationException("The recovery client could not be configured for authenticated HTTPS.");
				return connection;
			}
			catch (Exception exception) when (!(exception is OutOfMemoryException) &&
				!(exception is StackOverflowException) && !(exception is AccessViolationException))
			{
				client.Dispose();
				throw;
			}
		}

		public void Fence(Guid operationId)
		{
			if (snapshot.OSPlatform != OSPlatform.Windows)
				throw new InvalidOperationException("Legacy certificate fencing is unavailable for Linux Servers.");
			EnsureCurrentTarget();
			coordinatedClient.Fence(operationId, snapshot.ServerUrl);
		}

		private void EnsureCurrentTarget()
		{
			using (DataContext database = OpenDatabase())
				EnsureCurrentTarget(database);
		}

		private void EnsureCurrentTarget(DataContext database)
		{
			if (ServerCertificateOperationStore.ReadConfigurationIdentity(database, snapshot.ServerId) !=
				snapshot.ConfigurationIdentity)
				throw new InvalidOperationException("The registered Server or service settings changed during certificate recovery.");
			ServerEntity server = database.Set<ServerEntity>().AsNoTracking()
				.SingleOrDefault(item => item.ServerId == snapshot.ServerId);
			if (!snapshot.Matches(server) ||
				!string.Equals(server.CertificateFingerprint, snapshot.CertificateFingerprint, StringComparison.Ordinal))
				throw new InvalidOperationException("The registered Server connection or certificate pin changed during certificate recovery.");
		}

		private void LockCurrentConfiguration(DataContext database)
		{
			if (ServerCertificateOperationStore.LockConfigurationIdentity(database, snapshot.ServerId) !=
				snapshot.ConfigurationIdentity)
				throw new InvalidOperationException("The registered Server or service settings changed during certificate recovery.");
		}

		private static IdentifiedRecoveryEvidence ReadIdentifiedRecoveryEvidence(
			DataContext database, ServerCertificatePinSnapshot snapshot, RegisteredOsService service,
			Guid operationId, string expectedKind = IdentifiedActivation)
		{
			var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
				.SingleOrDefault(item => item.ServerId == snapshot.ServerId);
			if (snapshot.VirtualServer || snapshot.OSPlatform != OSPlatform.Linux ||
				operation == null || operation.OperationId != operationId || operation.Kind != expectedKind ||
				!operation.TargetHelperIdentity.HasValue || operation.TargetHelperIdentity.Value == Guid.Empty ||
				!string.Equals(operation.TargetServerUrl, snapshot.ServerUrl, StringComparison.Ordinal) ||
				operation.TargetServiceId != service.ServiceId || operation.TargetProviderId != service.ProviderId ||
				!string.Equals(operation.TargetProviderType, service.ProviderType, StringComparison.Ordinal) ||
				operation.TargetConfigurationIdentity != snapshot.ConfigurationIdentity)
				throw new InvalidOperationException("The identified certificate operation does not match the registered Server and helper.");
			string previous = ClientBase.NormalizeCertificateFingerprint(operation.TargetServerFingerprint);
			string issued = ClientBase.NormalizeCertificateFingerprint(operation.TargetIssuedFingerprint);
			string current = ClientBase.NormalizeCertificateFingerprint(snapshot.CertificateFingerprint);
			if (previous == null || issued == null || string.Equals(previous, issued, StringComparison.Ordinal) ||
				(!string.Equals(current, previous, StringComparison.Ordinal) &&
				 !string.Equals(current, issued, StringComparison.Ordinal)))
				throw new InvalidOperationException("The identified certificate operation has incomplete or inconsistent pin evidence.");
			return new IdentifiedRecoveryEvidence(operationId, operation.TargetHelperIdentity.Value, previous, issued);
		}

		private void EnsureIdentifiedRecoveryTarget()
		{
			using DataContext database = OpenDatabase();
			EnsureIdentifiedRecoveryTarget(database);
		}

		private void EnsureIdentifiedRecoveryTarget(DataContext database)
		{
			if (identifiedRecovery == null)
				throw new InvalidOperationException("This connection was not prepared for identified certificate recovery.");
			EnsureCurrentTarget(database);
			if (ReadIdentifiedRecoveryEvidence(database, snapshot, registeredOsService,
				identifiedRecovery.OperationId, identifiedRecoveryKind) != identifiedRecovery)
				throw new InvalidOperationException("The identified certificate operation changed during recovery.");
		}

		private void FenceIdentifiedRecovery()
		{
			EnsureIdentifiedRecoveryTarget();
			identifiedClient.Fence(identifiedRecovery.HelperIdentity, identifiedRecovery.OperationId, snapshot.ServerUrl);
		}

		private ServerCertificateActivationStatus ReadIdentifiedRecoveryStatus()
		{
			EnsureIdentifiedRecoveryTarget();
			return identifiedClient.ReadStatus(identifiedRecovery.HelperIdentity, identifiedRecovery.OperationId, snapshot.ServerUrl);
		}

		private ServerCertificateActivationStatus InspectIdentifiedRecovery()
		{
			FenceIdentifiedRecovery();
			ServerCertificateActivationStatus status = ReadIdentifiedRecoveryStatus();
			string current = ClientBase.NormalizeCertificateFingerprint(status.CurrentCertificateFingerprint);
			if (status.RetainedJournalVersion != 0 && status.RetainedJournalVersion != 2)
				throw new InvalidOperationException("The Server did not prove a supported certificate journal state; the operation remains blocked.");
			if (status.RetainedJournalVersion == 0 &&
				(status.ActivationOperationId != Guid.Empty || status.CanRollback ||
					!string.IsNullOrEmpty(status.PreviousCertificateFingerprint)))
				throw new InvalidOperationException("The Server returned inconsistent certificate journal evidence.");
			if (status.RetainedJournalVersion == 2 && status.ActivationOperationId != identifiedRecovery.OperationId)
				throw new InvalidOperationException("The retained Server certificate journal belongs to another operation.");
			if (string.Equals(current, identifiedRecovery.PreviousFingerprint, StringComparison.Ordinal))
			{
				if (status.CanRollback || !string.IsNullOrEmpty(status.PreviousCertificateFingerprint))
					throw new InvalidOperationException("The previous Server certificate status is inconsistent.");
				return status;
			}
			if (!string.Equals(current, identifiedRecovery.IssuedFingerprint, StringComparison.Ordinal) ||
				status.RetainedJournalVersion != 2 ||
				status.ActivationOperationId != identifiedRecovery.OperationId || !status.CanRollback ||
				!string.Equals(ClientBase.NormalizeCertificateFingerprint(status.PreviousCertificateFingerprint),
					identifiedRecovery.PreviousFingerprint, StringComparison.Ordinal))
				throw new InvalidOperationException("The Server certificate status does not prove the recorded activation and rollback point.");
			return status;
		}

		private void CompleteIdentifiedRecovery()
		{
			if (identifiedRecoveryKind != IdentifiedActivation)
				throw new InvalidOperationException("An identified rollback cannot complete with the issued certificate.");
			if (recoveryPins != RecoveryPinSelection.Issued)
				throw new InvalidOperationException("Identified completion requires a connection pinned only to the issued certificate.");
			ServerCertificateActivationStatus status = InspectIdentifiedRecovery();
			string currentPin = ClientBase.NormalizeCertificateFingerprint(status.CurrentCertificateFingerprint);
			if (!string.Equals(currentPin, identifiedRecovery.IssuedFingerprint, StringComparison.Ordinal))
				throw new InvalidOperationException("The previous certificate is still active; the operation remains blocked for recovery.");
			CommitIdentifiedRecovery(currentPin);
		}

		private void CompleteIdentifiedPreviousRecovery()
		{
			if (recoveryPins != RecoveryPinSelection.Previous)
				throw new InvalidOperationException("Previous-certificate completion requires a connection pinned only to the previous certificate.");
			ServerCertificateActivationStatus status = InspectIdentifiedRecovery();
			if (!string.Equals(ClientBase.NormalizeCertificateFingerprint(status.CurrentCertificateFingerprint),
				identifiedRecovery.PreviousFingerprint, StringComparison.Ordinal))
				throw new InvalidOperationException("The previous Server certificate is not active.");
			EnsureIdentifiedRecoveryTarget();
			ServerCertificateRollbackResult result = identifiedClient.Rollback(
				identifiedRecovery.HelperIdentity, identifiedRecovery.OperationId, snapshot.ServerUrl,
				identifiedRecovery.IssuedFingerprint, identifiedRecovery.PreviousFingerprint);
			if (!string.Equals(ClientBase.NormalizeCertificateFingerprint(result.RestoredCertificateFingerprint),
					identifiedRecovery.PreviousFingerprint, StringComparison.Ordinal) ||
				!string.Equals(ClientBase.NormalizeCertificateFingerprint(result.ReplacedCertificateFingerprint),
					identifiedRecovery.IssuedFingerprint, StringComparison.Ordinal))
				throw new InvalidOperationException("The Server helper did not confirm the aborted activation.");
			status = ReadIdentifiedRecoveryStatus();
			if (!string.Equals(ClientBase.NormalizeCertificateFingerprint(status.CurrentCertificateFingerprint),
					identifiedRecovery.PreviousFingerprint, StringComparison.Ordinal) ||
				status.RetainedJournalVersion != 0 ||
				status.ActivationOperationId != Guid.Empty || status.CanRollback ||
				!string.IsNullOrEmpty(status.PreviousCertificateFingerprint))
				throw new InvalidOperationException("The Server helper has not settled the aborted activation.");
			CommitIdentifiedRecovery(identifiedRecovery.PreviousFingerprint);
		}

		private void CommitIdentifiedRecovery(string currentPin)
		{
			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			LockCurrentConfiguration(database);
			int owned = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == identifiedRecovery.OperationId && item.Kind == identifiedRecoveryKind &&
					item.TargetConfigurationIdentity == snapshot.ConfigurationIdentity)
				.ExecuteUpdate(set => set.SetProperty(item => item.Kind, IdentifiedCompleting));
			if (owned != 1)
				throw new InvalidOperationException("The identified certificate operation is no longer owned by this recovery.");
			EnsureCurrentTarget(database);
			if (ReadIdentifiedRecoveryEvidence(database, snapshot, registeredOsService,
				identifiedRecovery.OperationId, IdentifiedCompleting) != identifiedRecovery)
				throw new InvalidOperationException("The identified certificate operation changed during recovery.");
			ServerCertificateEnrollmentStore.EnsureNotRevoked(database, currentPin);

			var server = database.Set<ServerEntity>().Where(item => item.ServerId == snapshot.ServerId &&
				item.CertificateFingerprint == snapshot.CertificateFingerprint);
			int updated = server.ExecuteUpdate(set => set.SetProperty(item => item.CertificateFingerprint, currentPin));
			if (updated != 1 && !string.Equals(snapshot.CertificateFingerprint, currentPin, StringComparison.Ordinal))
				throw new InvalidOperationException("The Server certificate pin changed during recovery.");
			ServerEntity after = database.Set<ServerEntity>().AsNoTracking()
				.SingleOrDefault(item => item.ServerId == snapshot.ServerId);
			if (!string.Equals(after.CertificateFingerprint, currentPin, StringComparison.Ordinal) ||
				ServerCertificateOperationStore.ReadConfigurationIdentity(database, snapshot.ServerId) !=
					snapshot.ConfigurationIdentity)
				throw new InvalidOperationException("The registered Server connection changed during recovery.");
			int deleted = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == identifiedRecovery.OperationId && item.Kind == IdentifiedCompleting)
				.ExecuteDelete();
			if (deleted != 1)
				throw new InvalidOperationException("The identified certificate operation could not be completed.");
			transaction.Commit();
		}

		private sealed record IdentifiedRecoveryEvidence(
			Guid OperationId, Guid HelperIdentity, string PreviousFingerprint, string IssuedFingerprint);

		internal static void RecoverLinux(Func<DataContext> openDatabase, int serverId)
		{
			if (!ServerCertificateEnrollmentStore.LinuxLifecycleEnabled)
				throw new InvalidOperationException("Managed Linux Server certificate recovery is not enabled.");
			RunRegisteredIdentifiedRecovery(openDatabase, serverId);
		}

		// Avoid authentication autodiscovery against the old pin: the issued pin may already be live.
		private static void RunRegisteredIdentifiedRecovery(Func<DataContext> openDatabase, int serverId)
		{
			ArgumentNullException.ThrowIfNull(openDatabase);
			ServerProxyConfigurator settings;
			Guid operationId;
			string kind;
			using (DataContext database = openDatabase())
			{
				ServerCertificatePinSnapshot snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, serverId);
				RegisteredOsService service = ReadRegisteredOsService(database, serverId);
				var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
					.SingleOrDefault(item => item.ServerId == serverId)
					?? throw new InvalidOperationException("There is no pending Server certificate operation to recover.");
				operationId = operation.OperationId;
				kind = operation.Kind;
				if (operationId == Guid.Empty ||
					(kind != IdentifiedActivation && kind != IdentifiedRollback &&
					 kind != IdentifiedPreflight && kind != IdentifiedEnabling && kind != IdentifiedPreRecover))
					throw new InvalidOperationException("The pending Server certificate operation requires separate recovery; it remains blocked.");
				if (operation.TargetConfigurationIdentity != snapshot.ConfigurationIdentity)
					throw new InvalidOperationException("The original Server and service settings identity is unavailable or has changed; the operation remains blocked.");
				if (kind == IdentifiedActivation || kind == IdentifiedRollback)
					ReadIdentifiedRecoveryEvidence(database, snapshot, service, operationId, kind);
				string secret = ServerController.DecryptServerSecretCompat(snapshot.Password, "Password", serverId);
				settings = new ServerProxyConfigurator
				{
					ServerUrl = snapshot.ServerUrl,
					ServerPassword = ServiceProviderProxy.NormalizeServerSharedSecret(secret, snapshot.PasswordIsSHA256),
					PasswordIsSHA256 = snapshot.PasswordIsSHA256,
					UseServerRequestAuthentication = true,
					ServerCertificateFingerprint = snapshot.CertificateFingerprint,
					ProviderSettings = service.CreateProviderSettings(),
					Timeout = ConfigSettings.ServerRequestTimeout,
					IsCore = snapshot.IsCore
				};
			}

			if (kind == IdentifiedRollback)
				RunIdentifiedRollback(openDatabase, serverId, settings, operationId);
			else if (kind == IdentifiedActivation)
				RunIdentifiedRecovery(openDatabase, serverId, settings, operationId);
			else
				RunIdentifiedPreactivationRecovery(openDatabase, serverId, settings, operationId);
		}

		private static void RunIdentifiedPreactivationRecovery(
			Func<DataContext> openDatabase, int serverId,
			ServerProxyConfigurator registeredService, Guid operationId)
		{
			using var connection = Open(openDatabase, serverId, registeredService);
			if (connection.snapshot.OSPlatform != OSPlatform.Linux)
				throw new InvalidOperationException("Identified Linux certificate recovery requires a Linux Server.");

			connection.ClaimPreactivationRecovery(operationId);
			connection.EnsurePreactivationRecovery(operationId, null);
			Guid helper = connection.identifiedClient.Prepare(operationId, connection.snapshot.ServerUrl);
			connection.BindPreactivationRecovery(operationId, helper);
			connection.EnsurePreactivationRecovery(operationId, helper);
			connection.identifiedClient.Enable(helper, operationId, connection.snapshot.ServerUrl);
			connection.EnsurePreactivationRecovery(operationId, helper);
			connection.identifiedClient.Fence(helper, operationId, connection.snapshot.ServerUrl);
			connection.EnsurePreactivationRecovery(operationId, helper);
			ServerCertificateActivationStatus status =
				connection.identifiedClient.ReadStatus(helper, operationId, connection.snapshot.ServerUrl);
			if (status.RetainedJournalVersion != 0 || status.ActivationOperationId != Guid.Empty ||
				status.CanRollback || !string.IsNullOrEmpty(status.PreviousCertificateFingerprint) ||
				!string.Equals(ClientBase.NormalizeCertificateFingerprint(status.CurrentCertificateFingerprint),
					ClientBase.NormalizeCertificateFingerprint(connection.snapshot.CertificateFingerprint), StringComparison.Ordinal))
				throw new InvalidOperationException("The Server did not prove the previous certificate and an empty journal; the operation remains blocked.");
			connection.CompletePreactivationRecovery(operationId, helper);
		}

		private void ClaimPreactivationRecovery(Guid operationId)
		{
			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			LockCurrentConfiguration(database);
			var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
				.SingleOrDefault(item => item.ServerId == snapshot.ServerId);
			if (operation == null || operation.OperationId != operationId ||
				(operation.Kind != IdentifiedPreflight && operation.Kind != IdentifiedEnabling &&
				 operation.Kind != IdentifiedPreRecover) ||
				(operation.Kind == IdentifiedEnabling && (!operation.TargetHelperIdentity.HasValue ||
				 operation.TargetHelperIdentity == Guid.Empty)) ||
				!string.IsNullOrEmpty(operation.TargetIssuedFingerprint))
				throw new InvalidOperationException("The pending certificate operation cannot be recovered as preactivation.");
			EnsureCurrentTarget(database);
			if (!MatchesRecordedTarget(operation))
				throw new InvalidOperationException("The recorded certificate operation target changed.");
			int claimed = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId && item.OperationId == operationId && item.Kind == operation.Kind)
				.ExecuteUpdate(set => set.SetProperty(item => item.Kind, IdentifiedPreRecover));
			if (claimed != 1)
				throw new InvalidOperationException("The pending certificate operation could not be claimed for recovery.");
			transaction.Commit();
		}

		private void EnsurePreactivationRecovery(Guid operationId, Guid? helper)
		{
			using DataContext database = OpenDatabase();
			EnsureCurrentTarget(database);
			var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
				.SingleOrDefault(item => item.ServerId == snapshot.ServerId);
			if (operation == null || operation.OperationId != operationId || operation.Kind != IdentifiedPreRecover ||
				!MatchesRecordedTarget(operation) || !string.IsNullOrEmpty(operation.TargetIssuedFingerprint) ||
				(helper.HasValue && operation.TargetHelperIdentity != helper))
				throw new InvalidOperationException("The preactivation recovery target or ownership changed.");
		}

		private void BindPreactivationRecovery(Guid operationId, Guid helper)
		{
			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			LockCurrentConfiguration(database);
			int owned = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId && item.OperationId == operationId &&
					item.Kind == IdentifiedPreRecover &&
					(item.TargetHelperIdentity == null || item.TargetHelperIdentity == helper))
				.ExecuteUpdate(set => set.SetProperty(item => item.TargetHelperIdentity, helper));
			if (owned != 1)
				throw new InvalidOperationException("The prepared helper does not match the preactivation recovery.");
			EnsureCurrentTarget(database);
			var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
				.Single(item => item.ServerId == snapshot.ServerId);
			if (!MatchesRecordedTarget(operation) || !string.IsNullOrEmpty(operation.TargetIssuedFingerprint))
				throw new InvalidOperationException("The preactivation recovery target changed.");
			transaction.Commit();
		}

		private void CompletePreactivationRecovery(Guid operationId, Guid helper)
		{
			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			LockCurrentConfiguration(database);
			int owned = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId && item.OperationId == operationId &&
					item.Kind == IdentifiedPreRecover && item.TargetHelperIdentity == helper)
				.ExecuteUpdate(set => set.SetProperty(item => item.Kind, IdentifiedCompleting));
			if (owned != 1)
				throw new InvalidOperationException("The preactivation recovery is no longer owned.");
			EnsureCurrentTarget(database);
			var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
				.Single(item => item.ServerId == snapshot.ServerId);
			if (!MatchesRecordedTarget(operation) || !string.IsNullOrEmpty(operation.TargetIssuedFingerprint))
				throw new InvalidOperationException("The preactivation recovery target changed.");
			ServerCertificateEnrollmentStore.EnsureNotRevoked(database, snapshot.CertificateFingerprint);
			int deleted = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId && item.OperationId == operationId &&
					item.Kind == IdentifiedCompleting && item.TargetHelperIdentity == helper)
				.ExecuteDelete();
			if (deleted != 1)
				throw new InvalidOperationException("The preactivation recovery could not be completed.");
			transaction.Commit();
		}

		private void ClaimIdentifiedRollback()
		{
			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			LockCurrentConfiguration(database);
			int owned = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == identifiedRecovery.OperationId && item.Kind == IdentifiedActivation)
				.ExecuteUpdate(set => set.SetProperty(item => item.Kind, IdentifiedRollback));
			if (owned != 1)
				throw new InvalidOperationException("The identified certificate operation cannot be claimed for rollback.");
			EnsureCurrentTarget(database);
			if (ReadIdentifiedRecoveryEvidence(database, snapshot, registeredOsService,
				identifiedRecovery.OperationId, IdentifiedRollback) != identifiedRecovery)
				throw new InvalidOperationException("The identified certificate operation changed before rollback.");
			ServerCertificateEnrollmentStore.EnsureNotRevoked(database, identifiedRecovery.PreviousFingerprint);
			transaction.Commit();
		}

		// Staged only: do not expose until competing writers and downgrade safeguards are complete.
		private static void RunIdentifiedRollback(
			Func<DataContext> openDatabase, int serverId,
			ServerProxyConfigurator registeredService, Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
			string kind;
			using (DataContext database = openDatabase())
				kind = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
					.Where(item => item.ServerId == serverId && item.OperationId == operationId)
					.Select(item => item.Kind).SingleOrDefault();
			if (kind == IdentifiedActivation)
			{
				using var original = OpenIdentifiedRecovery(openDatabase, serverId, registeredService, operationId);
				original.InspectIdentifiedRecovery();
				original.ClaimIdentifiedRollback();
			}
			else if (kind != IdentifiedRollback)
				throw new InvalidOperationException("The identified certificate operation cannot be recovered by rollback.");

			using (var inspection = OpenCore(openDatabase, serverId, registeredService,
				operationId, RecoveryPinSelection.Both, IdentifiedRollback))
			{
				ServerCertificateActivationStatus status = inspection.InspectIdentifiedRecovery();
				if (string.Equals(ClientBase.NormalizeCertificateFingerprint(status.CurrentCertificateFingerprint),
					inspection.identifiedRecovery.IssuedFingerprint, StringComparison.Ordinal))
				{
					using var active = OpenCore(openDatabase, serverId, registeredService,
						operationId, RecoveryPinSelection.Issued, IdentifiedRollback);
					status = active.InspectIdentifiedRecovery();
					if (!string.Equals(ClientBase.NormalizeCertificateFingerprint(status.CurrentCertificateFingerprint),
						active.identifiedRecovery.IssuedFingerprint, StringComparison.Ordinal))
						throw new InvalidOperationException("The issued Server certificate is no longer active.");
					using (DataContext database = openDatabase())
					{
						active.EnsureIdentifiedRecoveryTarget(database);
						ServerCertificateEnrollmentStore.EnsureNotRevoked(database, active.identifiedRecovery.PreviousFingerprint);
					}
					ServerCertificateRollbackResult result = active.identifiedClient.Rollback(
						active.identifiedRecovery.HelperIdentity, operationId, active.snapshot.ServerUrl,
						active.identifiedRecovery.IssuedFingerprint, active.identifiedRecovery.PreviousFingerprint,
						restoreActiveCertificate: true);
					if (!string.Equals(ClientBase.NormalizeCertificateFingerprint(result.RestoredCertificateFingerprint),
							active.identifiedRecovery.PreviousFingerprint, StringComparison.Ordinal) ||
						!string.Equals(ClientBase.NormalizeCertificateFingerprint(result.ReplacedCertificateFingerprint),
							active.identifiedRecovery.IssuedFingerprint, StringComparison.Ordinal))
						throw new InvalidOperationException("The Server helper did not confirm the requested certificate rollback.");
				}
			}

			using var completion = OpenCore(openDatabase, serverId, registeredService,
				operationId, RecoveryPinSelection.Previous, IdentifiedRollback);
			completion.CompleteIdentifiedPreviousRecovery();
		}

		// Staged only: writers and downgrade safeguards must be completed before exposing recovery.
		private static void RunIdentifiedRecovery(
			Func<DataContext> openDatabase, int serverId,
			ServerProxyConfigurator registeredService, Guid operationId)
		{
			using var inspection = OpenIdentifiedRecovery(openDatabase, serverId, registeredService, operationId);
			ServerCertificateActivationStatus status = inspection.InspectIdentifiedRecovery();
			string current = ClientBase.NormalizeCertificateFingerprint(status.CurrentCertificateFingerprint);
			if (string.Equals(current, inspection.identifiedRecovery.IssuedFingerprint, StringComparison.Ordinal))
			{
				using var completion = OpenIdentifiedCompletion(openDatabase, serverId, registeredService, operationId);
				completion.CompleteIdentifiedRecovery();
			}
			else
			{
				using var completion = OpenIdentifiedPreviousCompletion(openDatabase, serverId, registeredService, operationId);
				completion.CompleteIdentifiedPreviousRecovery();
			}
		}

		// Staged only: competing writers and downgrade safeguards must be completed before enabling Linux.
		internal static ServerCertificateActivationResult ActivateLinux(
			Func<DataContext> openDatabase, int serverId, ServerProxyConfigurator registeredService,
			Guid enrollmentKeyId, string issuedFingerprint)
		{
			if (!ServerCertificateEnrollmentStore.LinuxLifecycleEnabled)
				throw new InvalidOperationException("Managed Linux Server certificate activation is not enabled.");
			return RunIdentifiedActivation(openDatabase, serverId, registeredService,
				Guid.NewGuid(), enrollmentKeyId, issuedFingerprint);
		}

		private static ServerCertificateActivationResult RunIdentifiedActivation(
			Func<DataContext> openDatabase, int serverId, ServerProxyConfigurator registeredService,
			Guid operationId, Guid enrollmentKeyId, string issuedFingerprint)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
			using var connection = Open(openDatabase, serverId, registeredService);
			if (connection.snapshot.OSPlatform != OSPlatform.Linux)
				throw new InvalidOperationException("Identified Linux certificate activation requires a Linux Server.");

			try
			{
				Guid helperIdentity = connection.PrepareOrResumeIdentifiedCoordination(operationId);
				connection.identifiedClient.Enable(helperIdentity, operationId, connection.snapshot.ServerUrl);
				ServerCertificateActivationRequest request = connection.StartIdentifiedActivation(
					operationId, helperIdentity, enrollmentKeyId, issuedFingerprint);
				ServerCertificateActivationResult result;
				using (var activation = OpenIdentifiedPreviousCompletion(openDatabase, serverId, registeredService, operationId))
				{
					using (DataContext database = openDatabase())
					{
						activation.EnsureIdentifiedRecoveryTarget(database);
						ServerCertificateEnrollmentStore.EnsureNotRevoked(database, request.CertificateFingerprint);
					}
					result = activation.identifiedClient.Activate(helperIdentity, operationId, request);
				}
				if (!string.Equals(ClientBase.NormalizeCertificateFingerprint(result.CertificateFingerprint),
						ClientBase.NormalizeCertificateFingerprint(request.CertificateFingerprint), StringComparison.Ordinal) ||
					!string.Equals(ClientBase.NormalizeCertificateFingerprint(result.PreviousCertificateFingerprint),
						ClientBase.NormalizeCertificateFingerprint(request.ExpectedPreviousCertificateFingerprint), StringComparison.Ordinal))
					throw new InvalidOperationException("The Server helper returned unexpected certificate fingerprints.");

				using (var completion = OpenIdentifiedCompletion(openDatabase, serverId, registeredService, operationId))
					completion.CompleteIdentifiedRecovery();
				return result;
			}
			catch (Exception exception) when (!(exception is OutOfMemoryException) &&
				!(exception is StackOverflowException) && !(exception is AccessViolationException))
			{
				throw new InvalidOperationException(
					$"The Server certificate operation {operationId} was not confirmed. " +
					"If its durable record exists, recover it safely before retrying; do not clear it based on a timeout.",
					exception);
			}
		}

		public Guid PrepareActivationIdentity(Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));

			AcquireIdentifiedPreflight(operationId);
			EnsureCurrentTarget();
			Guid helperIdentity = identifiedClient.Prepare(operationId, snapshot.ServerUrl);
			BindPreparedIdentity(operationId, helperIdentity);
			return helperIdentity;
		}

		private void AcquireIdentifiedPreflight(Guid operationId)
		{
			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			LockCurrentConfiguration(database);
			var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
				.SingleOrDefault(item => item.ServerId == snapshot.ServerId);
			if (operation != null)
			{
				if (operation.OperationId != operationId || operation.Kind != IdentifiedPreflight)
					throw new InvalidOperationException("Another Server certificate operation is in progress or requires recovery. Retry after it is resolved.");
				if (!MatchesRecordedTarget(operation))
					throw new InvalidOperationException("The recorded certificate operation target does not match this Server connection; the operation remains blocked.");
			}
			else
			{
				database.Set<ServerCertificateOperationEntity>().Add(new ServerCertificateOperationEntity
				{
					ServerId = snapshot.ServerId,
					OperationId = operationId,
					Kind = IdentifiedPreflight,
					StartedUtc = DateTime.UtcNow,
					TargetServerUrl = snapshot.ServerUrl,
					TargetServerFingerprint = ClientBase.NormalizeCertificateFingerprint(snapshot.CertificateFingerprint),
					TargetServiceId = registeredOsService.ServiceId,
					TargetProviderId = registeredOsService.ProviderId,
					TargetProviderType = registeredOsService.ProviderType,
					TargetConfigurationIdentity = snapshot.ConfigurationIdentity
				});
				try
				{
					database.SaveChanges();
				}
				catch (DbUpdateException exception) when (ServerCertificateOperationStore.IsDuplicateKey(exception.InnerException))
				{
					throw new InvalidOperationException(
						"Another Server certificate operation is in progress or requires recovery. Retry after it is resolved.", exception);
				}
			}
			transaction.Commit();
		}

		private void BindPreparedIdentity(Guid operationId, Guid helperIdentity)
		{
			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			LockCurrentConfiguration(database);
			int owned = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == operationId && item.Kind == IdentifiedPreflight)
				.ExecuteUpdate(set => set.SetProperty(item => item.Kind, IdentifiedBinding));
			if (owned != 1)
				throw new InvalidOperationException("The identified certificate preflight is no longer owned by this operation.");
			EnsureCurrentTarget(database);
			var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
				.Single(item => item.ServerId == snapshot.ServerId);
			if (!MatchesRecordedTarget(operation) ||
				(operation.TargetHelperIdentity.HasValue && operation.TargetHelperIdentity != helperIdentity))
				throw new InvalidOperationException("The prepared Server certificate helper does not match the recorded operation target.");
			int bound = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == operationId && item.Kind == IdentifiedBinding)
				.ExecuteUpdate(set => set
					.SetProperty(item => item.TargetHelperIdentity, helperIdentity)
					.SetProperty(item => item.Kind, IdentifiedPreflight));
			if (bound != 1)
				throw new InvalidOperationException("The identified certificate preflight could not be bound to the helper.");
			transaction.Commit();
		}

		private bool MatchesRecordedTarget(ServerCertificateOperationEntity operation) =>
			operation.TargetConfigurationIdentity == snapshot.ConfigurationIdentity &&
			string.Equals(operation.TargetServerUrl, snapshot.ServerUrl, StringComparison.Ordinal) &&
			string.Equals(operation.TargetServerFingerprint,
				ClientBase.NormalizeCertificateFingerprint(snapshot.CertificateFingerprint), StringComparison.Ordinal) &&
			operation.TargetServiceId == registeredOsService.ServiceId &&
			operation.TargetProviderId == registeredOsService.ProviderId &&
			string.Equals(operation.TargetProviderType, registeredOsService.ProviderType, StringComparison.Ordinal);

		private Guid PrepareOrResumeIdentifiedCoordination(Guid operationId)
		{
			Guid? recordedHelper = null;
			using (DataContext database = OpenDatabase())
			{
				EnsureCurrentTarget(database);
				var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
					.SingleOrDefault(item => item.ServerId == snapshot.ServerId);
				if (operation != null && operation.OperationId == operationId && operation.Kind == IdentifiedEnabling)
				{
					if (!MatchesRecordedTarget(operation) || !operation.TargetHelperIdentity.HasValue ||
						operation.TargetHelperIdentity == Guid.Empty)
						throw new InvalidOperationException("The recorded certificate enablement target or helper is invalid.");
					recordedHelper = operation.TargetHelperIdentity;
				}
			}
			if (!recordedHelper.HasValue)
			{
				Guid prepared = PrepareActivationIdentity(operationId);
				MarkIdentifiedCoordinationEnabling(operationId, prepared);
				return prepared;
			}

			Guid acknowledged = identifiedClient.Prepare(operationId, snapshot.ServerUrl);
			if (acknowledged != recordedHelper.Value)
				throw new InvalidOperationException("The prepared Server certificate helper does not match the recorded enablement.");
			using (DataContext database = OpenDatabase())
			{
				EnsureCurrentTarget(database);
				var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
					.SingleOrDefault(item => item.ServerId == snapshot.ServerId);
				if (operation == null || operation.OperationId != operationId || operation.Kind != IdentifiedEnabling ||
					operation.TargetHelperIdentity != recordedHelper || !MatchesRecordedTarget(operation))
					throw new InvalidOperationException("The identified certificate enablement changed while preparing the helper.");
			}
			return acknowledged;
		}

		private void MarkIdentifiedCoordinationEnabling(Guid operationId, Guid helperIdentity)
		{
			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			LockCurrentConfiguration(database);
			int owned = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == operationId && item.Kind == IdentifiedPreflight)
				.ExecuteUpdate(set => set.SetProperty(item => item.Kind, IdentifiedBinding));
			if (owned != 1)
				throw new InvalidOperationException("The identified certificate preflight is no longer owned by this operation.");
			EnsureCurrentTarget(database);
			var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
				.Single(item => item.ServerId == snapshot.ServerId);
			if (helperIdentity == Guid.Empty || !MatchesRecordedTarget(operation) || operation.TargetHelperIdentity != helperIdentity)
				throw new InvalidOperationException("The recorded certificate operation target or helper does not match.");
			int marked = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == operationId && item.Kind == IdentifiedBinding)
				.ExecuteUpdate(set => set.SetProperty(item => item.Kind, IdentifiedEnabling));
			if (marked != 1)
				throw new InvalidOperationException("The identified certificate coordination could not be marked for enablement.");
			transaction.Commit();
		}

		// Staged only: the recorded identity is not yet sufficient to authorize remote mutation.
		private ServerCertificateActivationRequest StartIdentifiedActivation(
			Guid operationId, Guid helperIdentity, Guid enrollmentKeyId, string issuedFingerprint)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
			if (helperIdentity == Guid.Empty)
				throw new ArgumentException("A certificate helper identifier is required.", nameof(helperIdentity));
			if (enrollmentKeyId == Guid.Empty)
				throw new ArgumentException("A certificate enrollment key identifier is required.", nameof(enrollmentKeyId));
			string issuedPin = ClientBase.NormalizeCertificateFingerprint(issuedFingerprint)
				?? throw new ArgumentException("An issued certificate fingerprint is required.", nameof(issuedFingerprint));

			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			LockCurrentConfiguration(database);
			int owned = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == operationId && item.Kind == IdentifiedEnabling)
				.ExecuteUpdate(set => set.SetProperty(item => item.Kind, IdentifiedStarting));
			if (owned != 1)
				throw new InvalidOperationException("The identified certificate enablement is no longer owned by this operation.");

			EnsureCurrentTarget(database);
			var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
				.Single(item => item.ServerId == snapshot.ServerId);
			if (!MatchesRecordedTarget(operation) || operation.TargetHelperIdentity != helperIdentity)
				throw new InvalidOperationException("The recorded certificate operation target or helper does not match.");
			if (string.Equals(issuedPin, operation.TargetServerFingerprint, StringComparison.Ordinal))
				throw new InvalidOperationException("The issued certificate is already pinned.");

			ServerCertificateEnrollmentEntity enrollment = database.Set<ServerCertificateEnrollmentEntity>().AsNoTracking()
				.SingleOrDefault(item => item.ServerId == snapshot.ServerId && item.KeyId == enrollmentKeyId);
			DateTime now = DateTime.UtcNow;
			if (enrollment == null || enrollment.Certificate == null ||
				enrollment.AuthorityCertificate == null || enrollment.AuthorityCertificate.Length == 0 ||
				string.IsNullOrWhiteSpace(enrollment.AuthorityThumbprint) ||
				enrollment.NotBeforeUtc > now || enrollment.NotAfterUtc <= now ||
				!Uri.TryCreate(enrollment.ServerUrl, UriKind.Absolute, out Uri issuedUrl) ||
				!Uri.TryCreate(snapshot.ServerUrl, UriKind.Absolute, out Uri targetUrl) ||
				!string.Equals(issuedUrl.Host, targetUrl.Host, StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(ClientBase.NormalizeCertificateFingerprint(enrollment.CertificateThumbprint), issuedPin, StringComparison.Ordinal))
				throw new InvalidOperationException("The issued certificate does not match the recorded Server enrollment.");
			using (X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(enrollment.Certificate))
			{
				if (!string.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256), issuedPin, StringComparison.Ordinal) ||
					certificate.NotBefore.ToUniversalTime() > now || certificate.NotAfter.ToUniversalTime() <= now ||
					!certificate.MatchesHostname(targetUrl.IdnHost.Trim('[', ']'), allowWildcards: false, allowCommonName: false))
					throw new InvalidOperationException("The issued certificate does not match the recorded Server enrollment.");
			}
			ServerCertificateEnrollmentStore.EnsureNotRevoked(database, issuedPin);

			int started = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == operationId && item.Kind == IdentifiedStarting)
				.ExecuteUpdate(set => set
					.SetProperty(item => item.TargetIssuedFingerprint, issuedPin)
					.SetProperty(item => item.Kind, IdentifiedActivation));
			if (started != 1)
				throw new InvalidOperationException("The identified certificate activation could not be started.");
			var request = new ServerCertificateActivationRequest
			{
				KeyId = enrollment.KeyId,
				ServerUrl = snapshot.ServerUrl,
				Certificate = enrollment.Certificate,
				AuthorityCertificate = enrollment.AuthorityCertificate,
				AuthorityThumbprint = enrollment.AuthorityThumbprint,
				CertificateFingerprint = issuedPin,
				ExpectedPreviousCertificateFingerprint = operation.TargetServerFingerprint
			};
			transaction.Commit();
			return request;
		}

		public void ReleaseActivationIdentityPreflight(Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			int deleted = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == operationId && item.Kind == IdentifiedPreflight)
				.ExecuteDelete();
			if (deleted != 1)
				throw new InvalidOperationException("The identified certificate preflight is no longer owned by this operation.");
		}

		public ServerCertificateActivationStatus ReadStatus(Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
			if (snapshot.OSPlatform != OSPlatform.Windows)
				throw new InvalidOperationException("Legacy certificate status is unavailable for Linux Servers.");
			EnsureCurrentTarget();
			return operatingSystem.GetCoordinatedServerCertificateStatus(new ServerCertificateCoordinationRequest
			{
				OperationId = operationId,
				ServerUrl = snapshot.ServerUrl
			});
		}

		public void Dispose() => operatingSystem.Dispose();

		private static bool ServerSettingsMatch(RemoteServerSettings expected, RemoteServerSettings current) =>
			expected.ADEnabled == current.ADEnabled &&
			expected.ADAuthenticationType == current.ADAuthenticationType &&
			string.Equals(expected.ADRootDomain, current.ADRootDomain, StringComparison.Ordinal) &&
			string.Equals(expected.ADUsername, current.ADUsername, StringComparison.Ordinal) &&
			ServerRequestAuthentication.FixedTimeEquals(expected.ADPassword, current.ADPassword) &&
			string.Equals(expected.ADParentDomain, current.ADParentDomain, StringComparison.Ordinal) &&
			string.Equals(expected.ADParentDomainController, current.ADParentDomainController, StringComparison.Ordinal);

		private static RemoteServerSettings CreateServerSettings(ServerEntity server)
		{
			var settings = new RemoteServerSettings
			{
				ADEnabled = server.ADEnabled.GetValueOrDefault(),
				ADRootDomain = server.ADRootDomain,
				ADUsername = server.ADUsername,
				ADPassword = ServerController.DecryptServerSecretCompat(server.ADPassword, "ADPassword", server.ServerId),
				ADParentDomain = server.ADParentDomain,
				ADParentDomainController = server.ADParentDomainController
			};
			if (System.OperatingSystem.IsWindows())
			{
				settings.ADAuthenticationType = AuthenticationTypes.Secure;
				if (Enum.TryParse(server.ADAuthenticationType, true, out AuthenticationTypes authenticationType))
					settings.ADAuthenticationType = authenticationType;
			}
			return settings;
		}

		private static RegisteredOsService ReadRegisteredOsService(DataContext database, int serverId)
		{
			var matches = (from service in database.Set<ServiceEntity>().AsNoTracking()
				join provider in database.Set<ProviderEntity>().AsNoTracking() on service.ProviderId equals provider.ProviderId
				join resourceGroup in database.Set<ResourceGroupEntity>().AsNoTracking() on provider.GroupId equals resourceGroup.GroupId
				where service.ServerId == serverId && resourceGroup.GroupName == ResourceGroups.Os
				select new { service.ServiceId, provider.ProviderId, provider.GroupId,
					provider.ProviderName, provider.DisplayName, provider.ProviderType }).Take(2).ToList();
			if (matches.Count != 1)
				throw new InvalidOperationException("Recovery requires exactly one registered OS service for the Server.");
			var selected = matches[0];
			if (selected.ServiceId <= 0 || selected.ProviderId <= 0 || selected.GroupId <= 0 ||
				string.IsNullOrWhiteSpace(selected.ProviderName) || string.IsNullOrWhiteSpace(selected.ProviderType))
				throw new InvalidOperationException("The registered OS service has invalid provider settings.");

			var properties = new StringDictionary();
			foreach (ServicePropertyEntity property in database.Set<ServicePropertyEntity>().AsNoTracking()
				.Where(item => item.ServiceId == selected.ServiceId).ToList())
			{
				if (string.IsNullOrWhiteSpace(property.PropertyName) || property.PropertyValue == null ||
					property.PropertyName.IndexOf('=') >= 0 ||
					property.PropertyName.StartsWith("Provider:", StringComparison.OrdinalIgnoreCase) ||
					property.PropertyName.StartsWith("Server:", StringComparison.OrdinalIgnoreCase) ||
					property.PropertyName.StartsWith("AD:", StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("The registered OS service has invalid property settings.");
				string value = property.PropertyName.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0
					? CryptoUtils.Decrypt(property.PropertyValue)
					: property.PropertyValue;
				properties.Add(property.PropertyName, value);
			}
			return new RegisteredOsService(selected.ServiceId, selected.ProviderId, selected.GroupId,
				selected.ProviderName, selected.DisplayName, selected.ProviderType, properties);
		}

		private sealed class RegisteredOsService
		{
			private readonly int serviceId;
			private readonly int providerId;
			private readonly int groupId;
			private readonly string providerName;
			private readonly string displayName;
			private readonly string providerType;
			private readonly StringDictionary properties;
			public int ServiceId => serviceId;
			public int ProviderId => providerId;
			public string ProviderType => providerType;

			public RegisteredOsService(int serviceId, int providerId, int groupId,
				string providerName, string displayName, string providerType, StringDictionary properties)
			{
				this.serviceId = serviceId;
				this.providerId = providerId;
				this.groupId = groupId;
				this.providerName = providerName;
				this.displayName = displayName;
				this.providerType = providerType;
				this.properties = properties;
			}

			public bool Matches(ServiceProviderSettings settings) =>
				settings != null && settings.ProviderGroupID == groupId &&
				string.Equals(settings.ProviderCode, providerName, StringComparison.Ordinal) &&
				string.Equals(settings.ProviderType, providerType, StringComparison.Ordinal) &&
				SettingsMatch(settings.Settings);

			public bool Matches(RegisteredOsService other) =>
				other != null && serviceId == other.serviceId && providerId == other.providerId &&
				groupId == other.groupId &&
				string.Equals(providerName, other.providerName, StringComparison.Ordinal) &&
				string.Equals(displayName, other.displayName, StringComparison.Ordinal) &&
				string.Equals(providerType, other.providerType, StringComparison.Ordinal) &&
				SettingsMatch(other.properties);

			private bool SettingsMatch(StringDictionary other)
			{
				if (other == null || properties.Count != other.Count)
					return false;
				foreach (DictionaryEntry item in properties)
				{
					string key = (string)item.Key;
					if (!other.ContainsKey(key) || other[key] == null ||
						!ServerRequestAuthentication.FixedTimeEquals((string)item.Value, other[key]))
						return false;
				}
				return true;
			}

			public ServiceProviderSettings CreateProviderSettings()
			{
				var copy = new ServiceProviderSettings
				{
					ProviderGroupID = groupId,
					ProviderCode = providerName,
					ProviderName = displayName,
					ProviderType = providerType
				};
				foreach (DictionaryEntry item in properties)
					copy.Settings.Add((string)item.Key, (string)item.Value);
				return copy;
			}
		}
	}
}
