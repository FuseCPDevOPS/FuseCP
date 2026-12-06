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

namespace FuseCP.EnterpriseServer
{
	public sealed class ServerCertificateRecoveryConnection : IDisposable
	{
		private const string IdentifiedPreflight = "Identified:Preflight";
		private const string IdentifiedBinding = "Identified:Binding";
		private const string IdentifiedStarting = "Identified:Starting";
		private const string IdentifiedActivation = "Identified:Activation";
		private readonly ServerCertificatePinSnapshot snapshot;
		private readonly RegisteredOsService registeredOsService;
		private readonly RemoteOperatingSystem operatingSystem;
		private readonly ServerCertificateCoordinatedClient coordinatedClient;
		private readonly ServerCertificateIdentifiedClient identifiedClient;
		internal Func<DataContext> OpenDatabase { get; }
		internal ServerCertificatePinSnapshot Snapshot => snapshot;

		private ServerCertificateRecoveryConnection(
			Func<DataContext> openDatabase, ServerCertificatePinSnapshot snapshot,
			RegisteredOsService registeredOsService, RemoteOperatingSystem operatingSystem)
		{
			OpenDatabase = openDatabase;
			this.snapshot = snapshot;
			this.registeredOsService = registeredOsService;
			this.operatingSystem = operatingSystem;
			coordinatedClient = new ServerCertificateCoordinatedClient(operatingSystem);
			identifiedClient = new ServerCertificateIdentifiedClient(operatingSystem);
		}

		public static ServerCertificateRecoveryConnection Open(
			Func<DataContext> openDatabase,
			int serverId,
			ServerProxyConfigurator registeredService)
		{
			ArgumentNullException.ThrowIfNull(openDatabase);
			ArgumentNullException.ThrowIfNull(registeredService);
			string suppliedSecret = registeredService.ServerPassword;
			bool suppliedPasswordIsSha256 = registeredService.PasswordIsSHA256;
			bool useServerRequestAuthentication = registeredService.UseServerRequestAuthentication;
			ServerCertificatePinSnapshot snapshot;
			RegisteredOsService osService;
			RemoteServerSettings serverSettings;
			using (DataContext database = openDatabase())
			{
				snapshot = ServerCertificateOperationStore.ReadPinSnapshot(database, serverId);
				osService = ReadRegisteredOsService(database, serverId);
				ServerEntity server = database.Set<ServerEntity>().AsNoTracking().Single(item => item.ServerId == serverId);
				if (!snapshot.Matches(server) ||
					!string.Equals(snapshot.CertificateFingerprint, server.CertificateFingerprint, StringComparison.Ordinal))
					throw new InvalidOperationException("The Server connection changed while preparing certificate recovery.");
				serverSettings = CreateServerSettings(server);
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
				ProviderSettings = osService.CreateProviderSettings(),
				ServerSettings = serverSettings,
				Timeout = registeredService.Timeout,
				IsCore = snapshot.IsCore
			};
			var client = new RemoteOperatingSystem();
			try
			{
				client.ServerCertificateRevocationCheck = fingerprint =>
				{
					using DataContext database = openDatabase();
					return ServerCertificateEnrollmentStore.IsRevoked(database, fingerprint);
				};
				settings.Configure(client);
				if (!client.IsHttps || !client.IsAuthenticated || client.SoapHeader == null ||
					string.IsNullOrEmpty(client.Credentials.Password) ||
					!string.IsNullOrEmpty(client.Credentials.UserName))
					throw new InvalidOperationException("The recovery client could not be configured for authenticated HTTPS.");
				return new ServerCertificateRecoveryConnection(openDatabase, snapshot, osService, client);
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
			ServerEntity currentServer = database.Set<ServerEntity>().AsNoTracking()
				.SingleOrDefault(server => server.ServerId == snapshot.ServerId);
			if (!snapshot.Matches(currentServer) ||
				!string.Equals(snapshot.CertificateFingerprint, currentServer.CertificateFingerprint, StringComparison.Ordinal))
				throw new InvalidOperationException("The registered Server connection changed during certificate recovery.");
			RegisteredOsService current = ReadRegisteredOsService(database, snapshot.ServerId);
			if (!registeredOsService.Matches(current))
				throw new InvalidOperationException("The registered OS service changed during certificate recovery.");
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
			EnsureCurrentTarget(database);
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
					TargetProviderType = registeredOsService.ProviderType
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
			string.Equals(operation.TargetServerUrl, snapshot.ServerUrl, StringComparison.Ordinal) &&
			string.Equals(operation.TargetServerFingerprint,
				ClientBase.NormalizeCertificateFingerprint(snapshot.CertificateFingerprint), StringComparison.Ordinal) &&
			operation.TargetServiceId == registeredOsService.ServiceId &&
			operation.TargetProviderId == registeredOsService.ProviderId &&
			string.Equals(operation.TargetProviderType, registeredOsService.ProviderType, StringComparison.Ordinal);

		// Staged only: the recorded identity is not yet sufficient to authorize remote mutation.
		private void StartIdentifiedActivation(Guid operationId, Guid helperIdentity)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
			if (helperIdentity == Guid.Empty)
				throw new ArgumentException("A certificate helper identifier is required.", nameof(helperIdentity));

			using DataContext database = OpenDatabase();
			ServerCertificateOperationStore.RequireCleanContext(database);
			using var transaction = database.Database.BeginTransaction(IsolationLevel.Serializable);
			int owned = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == operationId && item.Kind == IdentifiedPreflight)
				.ExecuteUpdate(set => set.SetProperty(item => item.Kind, IdentifiedStarting));
			if (owned != 1)
				throw new InvalidOperationException("The identified certificate preflight is no longer owned by this operation.");

			EnsureCurrentTarget(database);
			var operation = database.Set<ServerCertificateOperationEntity>().AsNoTracking()
				.Single(item => item.ServerId == snapshot.ServerId);
			if (!MatchesRecordedTarget(operation) || operation.TargetHelperIdentity != helperIdentity)
				throw new InvalidOperationException("The recorded certificate operation target or helper does not match.");

			int started = database.Set<ServerCertificateOperationEntity>()
				.Where(item => item.ServerId == snapshot.ServerId &&
					item.OperationId == operationId && item.Kind == IdentifiedStarting)
				.ExecuteUpdate(set => set.SetProperty(item => item.Kind, IdentifiedActivation));
			if (started != 1)
				throw new InvalidOperationException("The identified certificate activation could not be started.");
			transaction.Commit();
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
