// Copyright (C) 2025 FuseCP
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

using FuseCP.Core.Extensions;
using FuseCP.Providers;
using FuseCP.Providers.OS;
using FuseCP.Providers.Common;
using FuseCP.Providers.DNS;
using FuseCP.Providers.DomainLookup;
using FuseCP.Providers.HostedSolution;
using FuseCP.Providers.ResultObjects;
using FuseCP.Providers.Web;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data;
using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Linq;
using System.Net;
using System.ServiceModel;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Whois.NET;
using OS = FuseCP.Agent.Client;
using FuseCP.Agent.Client;
using FuseCP.Core.Data;
#if NETCOREAPP
using Microsoft.EntityFrameworkCore;
#endif

namespace FuseCP.Core
{
	/// <summary>
	/// Summary description for ServersController.
	/// </summary>
	public class ServerController: ControllerBase
	{
		private const string LOG_SOURCE_SERVERS = "SERVERS";

		private readonly List<string> _createdDatePatterns = new List<string> { @"Creation Date:(.+)", // base
                                                                                @"created:(.+)",
																				@"Created On:(.+) UTC",
																				@"Created On:(.+)",
																				@"Domain Registration Date:(.+)",
																				@"Domain Create Date:(.+)",
																				@"Registered on:(.+)"};

		private readonly List<string> _expiredDatePatterns = new List<string> {   @"Expiration Date:(.+) UTC", //base UTC
                                                                                @"Expiration Date:(.+)", // base
                                                                                @"Registry Expiry Date:(.+)", //.org
                                                                                @"paid-till:(.+)", //.ru
                                                                                @"Expires On:(.+)", //.name
                                                                                @"Domain Expiration Date:(.+)", //.us
                                                                                @"renewal date:(.+)", //.pl
                                                                                @"Expiry date:(.+)", //.uk
                                                                                @"anniversary:(.+)", //.fr
                                                                                @"expires:(.+)" //.fi 
                                                                              };

		private readonly List<string> _registrarNamePatterns = new List<string>   {
																				@"Created by Registrar:(.+)",
																				@"Registrar:(.+)",
																				@"Registrant Name:(.+)"
																			};

		private readonly List<string> _datePatterns = new List<string> {   @"ddd MMM dd HH:mm:ss G\MT yyyy",
																								 @"yyyymmdd"
																										};
		public ServerController(ControllerBase provider) : base(provider) { }

		#region Servers
		public List<ServerInfo> GetAllServers()
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<ServerInfo>();
			// fill collection
			var servers = ObjectUtils.CreateListFromDataSet<ServerInfo>(
				Database.GetAllServers(SecurityContext.User.UserId));
			
			foreach (var server in servers) DecryptServerUrl(server);

			return servers;
		}

		public DataSet GetRawAllServers()
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetAllServers(SecurityContext.User.UserId);
		}

		public List<ServerInfo> GetServers()
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<ServerInfo>();
			var servers = ObjectUtils.CreateListFromDataSet<ServerInfo>(
				Database.GetServers(SecurityContext.User.UserId));

			foreach (var server in servers) DecryptServerUrl(server);

			return servers;
		}

		public DataSet GetRawServers()
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetServers(SecurityContext.User.UserId);
		}

		internal ServerInfo GetServerByIdInternal(int serverId)
		{
			ServerInfo server = ObjectUtils.FillObjectFromDataReader<ServerInfo>(
				Database.GetServerInternal(serverId));

			if (server == null)
				return null;

			// decrypt passwords
			server.Password = DecryptServerSecretCompat(server.Password, "Password", serverId);
			server.ADPassword = DecryptServerSecretCompat(server.ADPassword, "ADPassword", serverId);

			DecryptServerUrl(server);

			return server;
		}

		internal static string DecryptServerSecretCompat(string value, string fieldName, int serverId)
		{
			if (string.IsNullOrWhiteSpace(value))
				return value;

			try
			{
				return CryptoUtils.Decrypt(value);
			}
			catch (System.Security.Cryptography.CryptographicException)
			{
				System.Diagnostics.Trace.TraceWarning(
					"Server {0} field '{1}' is not decryptable with current key. Falling back to stored value.",
					serverId,
					fieldName);
				return value;
			}
			catch (FormatException)
			{
				System.Diagnostics.Trace.TraceWarning(
					"Server {0} field '{1}' is not Base64 encoded. Treating as plaintext legacy value.",
					serverId,
					fieldName);
				return value;
			}
		}

		public void DecryptServerUrl(ServerInfo server)
		{
			if (server != null)
			{
				server.ServerUrl = CryptoUtils.DecryptServerUrl(server.ServerUrl);
			}
		}

		public void EncryptServerUrl(ServerInfo server)
		{
			server.ServerUrl = CryptoUtils.EncryptServerUrl(server.ServerUrl);
		}

		public ServerInfo GetServerShortDetails(int serverId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			var server = ObjectUtils.FillObjectFromDataReader<ServerInfo>(
				Database.GetServerShortDetails(serverId));
			DecryptServerUrl(server);
			return server;
		}

		public ServerInfo GetServerById(int serverId, bool forAutodiscover = false)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			var server = ObjectUtils.FillObjectFromDataReader<ServerInfo>(
				Database.GetServer(SecurityContext.User.UserId, serverId, forAutodiscover));
			DecryptServerUrl(server);
			return server;
		}

		public ServerInfo GetServerByName(string serverName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			var server = ObjectUtils.FillObjectFromDataReader<ServerInfo>(
				Database.GetServerByName(SecurityContext.User.UserId, serverName));
			DecryptServerUrl(server);
			return server;
		}

		public int CheckServerAvailable(string serverUrl, string password, string certificateFingerprint = null)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0) return accountCheck;

			TaskManager.StartTask("SERVER", "CHECK_AVAILABILITY", serverUrl);

			try
			{
				var test = new Agent.Client.Test();
				ServiceProviderProxy.ConfigureServerCertificateRevocation(test);
				test.ServerCertificateFingerprint = certificateFingerprint;
				test.Url = CryptoUtils.DecryptServerUrl(serverUrl);
				test.Touch();

				if (string.IsNullOrEmpty(password))
					return BusinessErrorCodes.ERROR_ADD_SERVER_WRONG_PASSWORD;

				ServerAuthenticationInfo authentication = GetServerAuthenticationInfo(serverUrl, certificateFingerprint);
				if (authentication == null ||
					(!authentication.SupportsHmacAuthentication && !authentication.SupportsLegacyPasswordAuthentication))
					throw new InvalidOperationException("The Server authentication capabilities could not be determined.");

				using var provider = new OS.ServiceProvider();
				ServiceProviderProxy.ServerInit(provider, serverUrl, password, authentication.PasswordIsSha256,
					authentication.SupportsHmacAuthentication, certificateFingerprint);
				var result = provider.GetServiceItemsDiskSpace(Array.Empty<SoapServiceProviderItem>());
				if (result == null || result.Length != 0)
					throw new InvalidDataException("The Server returned an invalid credential verification response.");
				return 0;
			}
			catch (FaultException ex) when (ex.Message.Contains("Invalid server request authentication", StringComparison.OrdinalIgnoreCase) ||
				ex.Message.Contains("Invalid server password", StringComparison.OrdinalIgnoreCase))
			{
				TaskManager.WriteWarning("Wrong server access credentials");
				return BusinessErrorCodes.ERROR_ADD_SERVER_WRONG_PASSWORD;
			}
			catch (WebException ex)
			{
				HttpWebResponse response = (HttpWebResponse)ex.Response;
				if (response != null && response.StatusCode == HttpStatusCode.NotFound)
					return BusinessErrorCodes.ERROR_ADD_SERVER_NOT_FOUND;
				else if (response != null && response.StatusCode == HttpStatusCode.BadRequest)
					return BusinessErrorCodes.ERROR_ADD_SERVER_BAD_REQUEST;
				else if (response != null && response.StatusCode == HttpStatusCode.InternalServerError)
					return BusinessErrorCodes.ERROR_ADD_SERVER_INTERNAL_SERVER_ERROR;
				else if (response != null && response.StatusCode == HttpStatusCode.ServiceUnavailable)
					return BusinessErrorCodes.ERROR_ADD_SERVER_SERVICE_UNAVAILABLE;
				else if (response != null && response.StatusCode == HttpStatusCode.Unauthorized)
					return BusinessErrorCodes.ERROR_ADD_SERVER_UNAUTHORIZED;
				if (ex.Message.Contains("The remote name could not be resolved") || ex.Message.Contains("Unable to connect"))
				{
					TaskManager.WriteError("The remote server could not ne resolved");
					return BusinessErrorCodes.ERROR_ADD_SERVER_URL_UNAVAILABLE;
				}
				return BusinessErrorCodes.ERROR_ADD_SERVER_APPLICATION_ERROR;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				if (ex.Message.Contains("The signature or decryption was invalid"))
				{
					TaskManager.WriteWarning("Wrong server access credentials");
					return BusinessErrorCodes.ERROR_ADD_SERVER_WRONG_PASSWORD;
				}
				else
				{
					TaskManager.WriteError("General Server Error");
					TaskManager.WriteError(ex);
					//return BusinessErrorCodes.ERROR_ADD_SERVER_APPLICATION_ERROR;

					throw;
				}
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public bool? GetServerPasswordIsSHA256(string serverUrl, string certificateFingerprint = null)
		{
			var authenticationInfo = GetServerAuthenticationInfo(serverUrl, certificateFingerprint);
			return authenticationInfo?.PasswordIsSha256;
		}

		public ServerAuthenticationInfo GetServerAuthenticationInfo(string serverUrl, string certificateFingerprint = null)
		{
            int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
                 | DemandAccount.IsAdmin);
            if (accountCheck < 0) return null;

            TaskManager.StartTask("SERVER", "GET_SERVER_PLATFORM", serverUrl);

            try
            {
                var autoDiscovery = new AutoDiscovery();
                ServiceProviderProxy.ServerInit(autoDiscovery, serverUrl, "", false, certificateFingerprint);
                return autoDiscovery.GetServerAuthenticationInfo();
            }
            catch (WebException ex)
			{
				HttpWebResponse response = (HttpWebResponse)ex.Response;
				if (response != null && response.StatusCode == HttpStatusCode.NotFound)
					return null;
				else if (response != null && response.StatusCode == HttpStatusCode.BadRequest)
					return null;
				else if (response != null && response.StatusCode == HttpStatusCode.InternalServerError)
					return null;
				else if (response != null && response.StatusCode == HttpStatusCode.ServiceUnavailable)
					return null;
				else if (response != null && response.StatusCode == HttpStatusCode.Unauthorized)
					return null;
				if (ex.Message.Contains("The remote name could not be resolved") || ex.Message.Contains("Unable to connect"))
				{
					TaskManager.WriteError("The remote server could not be resolved");
					return null;
				}
				return null;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				try
				{
					var autoDiscovery = new AutoDiscovery();
					ServiceProviderProxy.ServerInit(autoDiscovery, serverUrl, "", false, certificateFingerprint);
					var passwordIsSha256 = autoDiscovery.GetServerPasswordIsSHA256();
					return new ServerAuthenticationInfo
					{
						Version = 1,
						SupportsHmacAuthentication = false,
						SupportsLegacyPasswordAuthentication = true,
						PasswordIsSha256 = passwordIsSha256,
						AllowedClockSkewSeconds = 0,
						KeyId = passwordIsSha256 ? "legacy-sha256" : "legacy-sha1",
						ClusterId = string.Empty
					};
				}
				catch (Exception legacyProbeEx) when (!(legacyProbeEx is OutOfMemoryException) && !(legacyProbeEx is StackOverflowException) && !(legacyProbeEx is AccessViolationException))
				{
					// Legacy probe failed; fall through to primary exception handler.
				}

				if (ex.Message.Contains("The signature or decryption was invalid"))
				{
					TaskManager.WriteWarning("Wrong server access credentials");
					return null;
				}
				else
				{
					TaskManager.WriteError("General Server Error");
					TaskManager.WriteError(ex);
					return null;
				}
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

        public void GetServerPlatform(string serverUrl, out OSPlatform platform, out bool? isCore)
			=> GetServerPlatform(serverUrl, null, out platform, out isCore);

        public void GetServerPlatform(string serverUrl, string certificateFingerprint, out OSPlatform platform, out bool? isCore)
		{
			platform = OSPlatform.Unknown;
			isCore = null;

			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				 | DemandAccount.IsAdmin);
			if (accountCheck < 0) return;

			TaskManager.StartTask("SERVER", "GET_SERVER_PLATFORM", serverUrl);

			try
			{
				var discovery = new Agent.Client.AutoDiscovery();
				ServiceProviderProxy.ConfigureServerCertificateRevocation(discovery);
				discovery.ServerCertificateFingerprint = certificateFingerprint;
                discovery.Url = serverUrl;
				var p = discovery.GetOSPlatform();
				platform = p.OSPlatform;
				isCore = p.IsCore;
			}
			catch (WebException ex)
			{
				HttpWebResponse response = (HttpWebResponse)ex.Response;
				if (response != null && response.StatusCode == HttpStatusCode.NotFound)
					return;
				else if (response != null && response.StatusCode == HttpStatusCode.BadRequest)
					return;
				else if (response != null && response.StatusCode == HttpStatusCode.InternalServerError)
					return;
				else if (response != null && response.StatusCode == HttpStatusCode.ServiceUnavailable)
					return;
				else if (response != null && response.StatusCode == HttpStatusCode.Unauthorized)
					return;
				if (ex.Message.Contains("The remote name could not be resolved") || ex.Message.Contains("Unable to connect"))
				{
					TaskManager.WriteError("The remote server could not be resolved");
					return;
				}
				return;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				if (ex.Message.Contains("The signature or decryption was invalid"))
				{
					TaskManager.WriteWarning("Wrong server access credentials");
					return;
				}
				else
				{
					TaskManager.WriteError("General Server Error");
					TaskManager.WriteError(ex);
					return;
				}
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		private void DiscoverServices(ServerInfo server)
		{
			try
			{
				List<ProviderInfo> providers;
				try
				{
					providers = GetProviders();
				}
				catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
				{
					TaskManager.WriteError(ex);
					throw new ApplicationException("Could not get providers list.");
				}

				var installedProviderIds = Database.GetProviderIdsByServerId(server.ServerId)
					.ToHashSet();
				ResourceGroupInfo osGroup = GetResourceGroupByName(ResourceGroups.Os);
				bool hasOsService = osGroup != null && providers.Any(provider =>
					provider.GroupId == osGroup.GroupId && installedProviderIds.Contains(provider.ProviderId));
				var discovery = providers
					.Where(provider => !provider.DisableAutoDiscovery && !installedProviderIds.Contains(provider.ProviderId)
						&& (!hasOsService || provider.GroupId != osGroup.GroupId));

				foreach (var provider in discovery)
				{
					BoolResult isInstalled = IsInstalled(server, provider);
					if (isInstalled.IsSuccess)
					{
						if (isInstalled.Value)
						{
							try
							{
								ServiceInfo service = new ServiceInfo();
								service.ServerId = server.ServerId;
								service.ProviderId = provider.ProviderId;
								service.ServiceName = provider.DisplayName;
								using (var clone = AsAsync<ServerController>()) clone.AddService(service);
							}
							catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
							{
								TaskManager.WriteError(ex);
								throw;
							}
						}
					}
					else
					{
						string errors = string.Join("\n", isInstalled.ErrorCodes);
						string str =
							string.Format(
								"Could not check if specific software intalled for {0}. Following errors have been occured:\n{1}",
								provider.ProviderName, errors);

						TaskManager.WriteError(str);
					}
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw new ApplicationException("Could not find services. General error has occurred.", ex);
			}
		}

		public int DiscoverAndAddServices(int serverId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0) return accountCheck;

			var server = GetServerById(serverId, true);

			// init passwords
			if (server.Password == null)
				server.Password = "";
			if (server.ADPassword == null)
				server.ADPassword = "";

			TaskManager.StartTask("SERVER", "DISCOVER_AND_ADD_SERVICES", server.ServerName);

			try
			{
				DiscoverServices(server);
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.WriteError(ex);
			}
		
			TaskManager.ItemId = server.ServerId;

			TaskManager.CompleteTask();

			return server.ServerId;
		}

		public int AddServer(ServerInfo server, bool autoDiscovery)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0) return accountCheck;

			// init passwords
			if (server.Password == null)
				server.Password = "";
			if (server.ADPassword == null)
				server.ADPassword = "";

			// normalize the optional pinned certificate fingerprint (throws on malformed input)
			server.CertificateFingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(server.CertificateFingerprint);

			// check server availability
			if (!server.VirtualServer)
			{
				if (server.CertificateFingerprint != null &&
					!FuseCP.Web.Clients.ClientBase.IsHttpsUrl(server.ServerUrl))
					throw new ArgumentException("A server certificate fingerprint can only be used with an https:// server URL.");

				int availResult = CheckServerAvailable(server.ServerUrl, server.Password, server.CertificateFingerprint);
				if (availResult < 0)
					return availResult;

				OSPlatform osPlatform;
				bool? isCore;
				GetServerPlatform(server.ServerUrl, server.CertificateFingerprint, out osPlatform, out isCore);
				server.OSPlatform = osPlatform;
				server.IsCore = isCore;

				bool passwordIsSHA256 = GetServerPasswordIsSHA256(server.ServerUrl, server.CertificateFingerprint) ?? true;
				server.PasswordIsSHA256 = passwordIsSHA256;
			}
			else
			{
				// virtual servers have no direct connection to pin
				server.CertificateFingerprint = null;
			}

			TaskManager.StartTask("SERVER", "ADD", server.ServerName);

			var serverUrl = CryptoUtils.EncryptServerUrl(server.ServerUrl);

			int serverId = Database.AddServer(server.ServerName, serverUrl,
				CryptoUtils.EncryptServerPassword(server.Password), server.Comments, server.VirtualServer, server.InstantDomainAlias,
				server.PrimaryGroupId, server.ADEnabled, server.ADRootDomain, server.ADUsername, CryptoUtils.Encrypt(server.ADPassword),
				server.ADAuthenticationType, server.OSPlatform, server.IsCore, server.PasswordIsSHA256,
				server.CertificateFingerprint);

			if (autoDiscovery)
			{
				server.ServerId = serverId;
				try
				{
					DiscoverServices(server);
				}
				catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
				{
					TaskManager.WriteError(ex);
				}
			}

			TaskManager.ItemId = serverId;

			TaskManager.CompleteTask();

			return serverId;
		}

		public int UpdateServer(ServerInfo server)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0) return accountCheck;

			// get original server
			ServerInfo origServer = GetServerByIdInternal(server.ServerId);

			// preserve passwords
			server.Password = origServer.Password;
			server.ADPassword = origServer.ADPassword;

			// resolve the requested certificate fingerprint change: keep the stored pin unless a new one
			// is provided, or it is explicitly removed for a migration back to a non-HTTPS URL
			string requestedFingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(server.CertificateFingerprint);
			bool removesFingerprint = server.ClearCertificateFingerprint;
			bool changesFingerprint = removesFingerprint ||
				!string.Equals(requestedFingerprint ?? string.Empty, origServer.CertificateFingerprint ?? string.Empty, StringComparison.Ordinal);
			if (changesFingerprint &&
				(SecurityContext.User.UserId <= 0 || SecurityContext.User.Status != UserStatus.Active))
				throw new UnauthorizedAccessException("An active, non-demo administrator is required to change a Server certificate fingerprint.");
			if (removesFingerprint && requestedFingerprint != null)
				throw new ArgumentException("A certificate fingerprint cannot be provided together with a fingerprint removal.", nameof(server));
			if (removesFingerprint)
			{
				if (FuseCP.Web.Clients.ClientBase.IsHttpsUrl(server.ServerUrl))
					throw new ArgumentException("A stored certificate fingerprint can only be removed when the server URL does not use https.", nameof(server.ServerUrl));
				server.CertificateFingerprint = null;
			}
			else
			{
				server.CertificateFingerprint = requestedFingerprint ?? origServer.CertificateFingerprint;
				if (server.CertificateFingerprint != null &&
					!FuseCP.Web.Clients.ClientBase.IsHttpsUrl(server.ServerUrl))
					throw new ArgumentException("A server certificate fingerprint can only be used with an https:// server URL.", nameof(server.ServerUrl));
			}
			if (changesFingerprint && server.CertificateFingerprint != null)
			{
				using DataProvider revocationDatabase = Database.Context;
				ServerCertificateEnrollmentStore.EnsureNotRevoked(revocationDatabase, server.CertificateFingerprint);
			}

			TaskManager.StartTask("SERVER", "UPDATE", origServer.ServerName, server.ServerId);

			try
			{
				// check server availability
				if (!origServer.VirtualServer)
				{
					int availResult = CheckServerAvailable(server.ServerUrl, server.Password, server.CertificateFingerprint);
					if (availResult < 0)
						return availResult;

					OSPlatform osPlatform = OSPlatform.Unknown;
					bool? isCore = null;
					GetServerPlatform(server.ServerUrl, server.CertificateFingerprint, out osPlatform, out isCore);
					server.OSPlatform = osPlatform;
					server.IsCore = isCore;

					bool passwordIsSHA256 = GetServerPasswordIsSHA256(server.ServerUrl, server.CertificateFingerprint) ?? true;
					server.PasswordIsSHA256 = passwordIsSHA256;
				}

				var serverUrl = CryptoUtils.EncryptServerUrl(server.ServerUrl);

				Database.UpdateServer(server.ServerId, server.ServerName, serverUrl,
					CryptoUtils.EncryptServerPassword(server.Password), server.Comments, server.InstantDomainAlias,
					server.PrimaryGroupId, server.ADEnabled, server.ADRootDomain, server.ADUsername, CryptoUtils.Encrypt(server.ADPassword),
					server.ADAuthenticationType, server.ADParentDomain, server.ADParentDomainController,
					server.OSPlatform, server.IsCore, server.PasswordIsSHA256,
					server.CertificateFingerprint);

				return 0;
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public int UpdateServerConnectionPassword(int serverId, string password)
		{
			throw new InvalidOperationException("Direct server connection password reset through the GUI or web API is disabled. Use the installer-based recovery flow on the server host, then reconcile Enterprise with Recover-ServerCredential.ps1.");
		}

		public ServerCertificateAuthorityInfo GetServerCertificateAuthority()
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0)
				return null;

			ServerCertificateAuthorityInfo authority;
			if (System.OperatingSystem.IsWindows())
				authority = ServerCertificateAuthorityStore.GetPublicInformation();
			else if (System.OperatingSystem.IsLinux())
				authority = LinuxServerCertificateAuthorityReader.GetPublicInformation();
			else
				throw new PlatformNotSupportedException("Server certificate issuance requires a supported Enterprise host.");

			using DataProvider database = Database.Context;
			authority.Certificates = ServerCertificateEnrollmentStore.GetIssuedByAuthority(database, authority.Thumbprint);
			return authority;
		}

		public string GetCurrentServerCertificateFingerprint(int serverId)
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0)
				return null;

			ServerInfo server = GetServerByIdInternal(serverId);
			ValidateServerCertificateTarget(server);
			return ServerCertificateFingerprintProbe.Read(server.ServerUrl);
		}

		public string ProbeServerCertificateFingerprint(string serverUrl)
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0)
				return null;
			if (SecurityContext.User.UserId <= 0 || SecurityContext.User.Status != UserStatus.Active)
				throw new UnauthorizedAccessException("An active, non-demo administrator is required to inspect a Server certificate fingerprint.");

			// never persist embedded credentials into the task log; invalid targets are logged generically
			string logTarget = Uri.TryCreate(serverUrl, UriKind.Absolute, out Uri probeUri) &&
				string.IsNullOrEmpty(probeUri.UserInfo)
				? probeUri.ToString()
				: "<invalid-server-url>";

			TaskManager.StartTask("SERVER", "PROBE_CERTIFICATE_FINGERPRINT", logTarget);
			try
			{
				return ServerCertificateFingerprintProbe.Read(serverUrl);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public int SetServerCertificateFingerprint(int serverId, string observedFingerprint, bool confirmed)
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0 || SecurityContext.User.UserId <= 0 ||
				SecurityContext.User.Status != UserStatus.Active)
				throw new UnauthorizedAccessException("An active, non-demo administrator is required to import a Server certificate fingerprint.");
			if (!confirmed)
				throw new InvalidOperationException("Importing a Server certificate fingerprint must be explicitly confirmed.");

			string fingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(observedFingerprint)
				?? throw new ArgumentException("A valid SHA-256 certificate fingerprint is required.", nameof(observedFingerprint));
			ServerInfo server = GetServerByIdInternal(serverId);
			ValidateServerCertificateTarget(server);

			ServerCertificatePinSnapshot snapshot;
			using (DataProvider database = Database.Context)
			{
				Guid identity = ServerCertificateOperationStore.ReadConfigurationIdentity(database, serverId);
				FuseCP.Core.Data.Entities.Server entity = database
					.Set<FuseCP.Core.Data.Entities.Server>()
					.AsNoTracking()
					.SingleOrDefault(item => item.ServerId == serverId)
					?? throw new InvalidOperationException("The Server no longer exists.");
				snapshot = new ServerCertificatePinSnapshot(entity, identity);
			}

			if (!string.Equals(CryptoUtils.DecryptServerUrl(snapshot.ServerUrl), server.ServerUrl, StringComparison.Ordinal) ||
				!string.Equals(DecryptServerSecretCompat(snapshot.Password, "Password", serverId), server.Password, StringComparison.Ordinal) ||
				snapshot.OSPlatform != server.OSPlatform ||
				snapshot.VirtualServer != server.VirtualServer ||
				snapshot.IsCore != server.IsCore ||
				snapshot.PasswordIsSHA256 != server.PasswordIsSHA256)
				throw new InvalidOperationException("The registered Server connection changed while its certificate target was read.");

			string currentFingerprint = ServerCertificateFingerprintProbe.Read(server.ServerUrl);
			if (!string.Equals(currentFingerprint, fingerprint, StringComparison.Ordinal))
				throw new InvalidOperationException("The live Server certificate changed after inspection. Inspect it again before importing.");

			int availabilityResult = CheckServerAvailable(server.ServerUrl, server.Password, fingerprint);
			if (availabilityResult < 0)
				return availabilityResult;

			using DataProvider updateDatabase = Database.Context;
			using var configuration = ServerCertificateOperationStore.BeginConfigurationWrite(updateDatabase, serverId);
			FuseCP.Core.Data.Entities.Server current = updateDatabase
				.Set<FuseCP.Core.Data.Entities.Server>()
				.AsNoTracking()
				.SingleOrDefault(item => item.ServerId == serverId)
				?? throw new InvalidOperationException("The Server no longer exists.");
			if (!snapshot.Matches(current) ||
				!string.Equals(current.CertificateFingerprint, snapshot.CertificateFingerprint, StringComparison.Ordinal) ||
				ServerCertificateOperationStore.ReadConfigurationIdentity(updateDatabase, serverId) != snapshot.ConfigurationIdentity)
				throw new InvalidOperationException("The registered Server connection changed during fingerprint confirmation.");

			ServerCertificateEnrollmentStore.EnsureNotRevoked(updateDatabase, fingerprint);
			updateDatabase.UpdateServer(configuration, serverId, current.ServerName, current.ServerUrl,
				current.Password, current.Comments, current.InstantDomainAlias, current.PrimaryGroupId ?? 0,
				current.ADEnabled, current.ADRootDomain, current.ADUsername, current.ADPassword,
				current.ADAuthenticationType, current.ADParentDomain, current.ADParentDomainController,
				current.OSPlatform, current.IsCore, current.PasswordIsSHA256, fingerprint);
			configuration.Commit();
			return 0;
		}

		private static void ValidateServerCertificateTarget(ServerInfo server)
		{
			if (server == null)
				throw new InvalidOperationException("The Server was not found.");
			if (server.VirtualServer ||
				(server.OSPlatform != OSPlatform.Windows && server.OSPlatform != OSPlatform.Linux) ||
				!FuseCP.Web.Clients.ClientBase.IsHttpsUrl(server.ServerUrl))
				throw new InvalidOperationException("Certificate operations require a registered non-virtual Windows or Linux Server with an HTTPS URL.");
		}

		public ServerCertificateEnrollmentResult IssueServerCertificate(int serverId)
		{
			return IssueServerCertificate(serverId, null);
		}

		internal ServerCertificateEnrollmentResult IssueServerCertificateForRenewal(int serverId, DateTime minimumValidUntilUtc)
		{
			return IssueServerCertificate(serverId, minimumValidUntilUtc);
		}

		private ServerCertificateEnrollmentResult IssueServerCertificate(int serverId, DateTime? minimumValidUntilUtc)
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0)
				return null;

			ServerInfo server = GetServerByIdInternal(serverId);
			if (server == null)
				throw new InvalidOperationException($"Server with ID {serverId} was not found.");
			if (server.VirtualServer ||
				(server.OSPlatform != OSPlatform.Windows && server.OSPlatform != OSPlatform.Linux) ||
				string.IsNullOrWhiteSpace(server.CertificateFingerprint) ||
				!Uri.TryCreate(server.ServerUrl, UriKind.Absolute, out Uri serverUrl) ||
				!string.Equals(serverUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException(
					"Certificate issuance requires a registered non-virtual Windows or Linux Server with a pinned HTTPS URL.");

			List<ServiceInfo> osServices = GetServicesByServerIdGroupName(serverId, ResourceGroups.Os);
			if (osServices == null || osServices.Count == 0)
				throw new InvalidOperationException("The Server has no registered operating-system service.");
			if (server.OSPlatform == OSPlatform.Linux && osServices.Count != 1)
				throw new InvalidOperationException("Managed Linux certificate issuance requires exactly one registered operating-system service.");

			var operatingSystem = new OS.OperatingSystem();
			if (server.OSPlatform == OSPlatform.Linux)
			{
				string pin = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(server.CertificateFingerprint);
				if (!string.IsNullOrEmpty(serverUrl.UserInfo) || pin == null)
					throw new InvalidOperationException("Managed Linux certificate issuance requires the registered pinned HTTPS target.");
				var settings = new ServerProxyConfigurator();
				ServiceProviderProxy.Init(operatingSystem, settings, osServices[0].ServiceId);
				if (!settings.UseServerRequestAuthentication || string.IsNullOrWhiteSpace(settings.ServerPassword) ||
					!string.Equals(settings.ServerUrl, server.ServerUrl, StringComparison.Ordinal) ||
					!string.Equals(FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(settings.ServerCertificateFingerprint),
						pin, StringComparison.Ordinal))
					throw new InvalidOperationException("Managed Linux certificate issuance requires the registered pinned HTTPS target and Server request authentication.");
			}
			else
				ServiceProviderProxy.Init(operatingSystem, osServices[0].ServiceId);
			string[] addresses = ServerCertificateAddresses.Normalize(operatingSystem.GetServerCertificateAddresses());

			using DataProvider database = Database.Context;
			using var transaction = database.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
			ServerCertificateEnrollmentResult existing = ServerCertificateEnrollmentStore.FindReusable(
				database,
				serverId,
				serverUrl,
				DateTime.UtcNow,
				addresses,
				minimumValidUntilUtc);
			if (existing != null)
			{
				transaction.Commit();
				return existing;
			}

			ServerCertificateSigningRequest signingRequest = null;
			bool commitAttempted = false;
			try
			{
				signingRequest = operatingSystem.CreateServerCertificateSigningRequest();
				if (signingRequest == null || signingRequest.KeyId == Guid.Empty)
					throw new InvalidOperationException("The Server returned an invalid certificate signing request.");
				if (signingRequest.Request == null || signingRequest.Request.Length == 0)
					throw new InvalidOperationException("The Server returned an invalid certificate signing request.");

				ServerCertificateEnrollmentResult result = ServerCertificateSigner.Issue(
					signingRequest.Request,
					serverUrl,
					addresses);
				result.KeyId = signingRequest.KeyId;
				database.Set<FuseCP.Core.Data.Entities.ServerCertificateEnrollment>().Add(
					ServerCertificateEnrollmentStore.CreateRecord(serverId, server, result, DateTime.UtcNow));
				database.SaveChanges();
				commitAttempted = true;
				transaction.Commit();
				return result;
			}
			catch (Exception issuanceException) when (!(issuanceException is OutOfMemoryException) &&
				!(issuanceException is StackOverflowException) &&
				!(issuanceException is AccessViolationException))
			{
				if (signingRequest != null && signingRequest.KeyId != Guid.Empty && !commitAttempted)
				{
					try
					{
						operatingSystem.DeleteServerCertificatePrivateKey(signingRequest.KeyId);
					}
					catch (Exception cleanupException) when (!(cleanupException is OutOfMemoryException) &&
						!(cleanupException is StackOverflowException) &&
						!(cleanupException is AccessViolationException))
					{
						throw new AggregateException(
							"Certificate issuance failed and the unissued Server private key could not be removed.",
							issuanceException,
							cleanupException);
					}
				}

				throw;
			}
		}

		public List<ServerCertificateEnrollmentResult> GetServerCertificateEnrollments(int serverId)
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0)
				return new List<ServerCertificateEnrollmentResult>();

			using DataProvider database = Database.Context;
			return ServerCertificateEnrollmentStore.GetEnrollments(database, serverId);
		}

		public bool SetServerCertificateRevoked(string certificateFingerprint, bool confirmed)
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0 || SecurityContext.User.UserId <= 0 ||
				SecurityContext.User.Status != UserStatus.Active)
				throw new UnauthorizedAccessException("An active, non-demo administrator is required to revoke a Server certificate.");
			if (!confirmed)
				throw new InvalidOperationException("Certificate revocation must be explicitly confirmed.");
			using DataProvider database = Database.Context;
			return ServerCertificateEnrollmentStore.RecordRevocation(
				database, certificateFingerprint, SecurityContext.User.UserId);
		}

		public ServerCertificateActivationResult ActivateServerCertificate(int serverId)
		{
			return ActivateServerCertificate(serverId, null);
		}

		internal ServerCertificateActivationResult ActivateRenewedServerCertificate(int serverId, string expectedFingerprint)
		{
			ArgumentException.ThrowIfNullOrWhiteSpace(expectedFingerprint);
			return ActivateServerCertificate(serverId, expectedFingerprint);
		}

		private ServerCertificateActivationResult ActivateServerCertificate(int serverId, string expectedFingerprint)
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0)
				return null;

			ServerInfo server = GetServerByIdInternal(serverId);
			if (server == null)
				throw new InvalidOperationException($"Server with ID {serverId} was not found.");
			if (server.VirtualServer ||
				(server.OSPlatform != OSPlatform.Windows && server.OSPlatform != OSPlatform.Linux) ||
				string.IsNullOrWhiteSpace(server.CertificateFingerprint) ||
				!Uri.TryCreate(server.ServerUrl, UriKind.Absolute, out Uri serverUrl) ||
				!string.Equals(serverUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException(
					"Certificate activation requires a registered non-virtual Windows or Linux Server with a pinned HTTPS URL.");

			ServerCertificateEnrollmentResult enrollment;
			using (DataProvider database = Database.Context)
				enrollment = ServerCertificateEnrollmentStore.FindReusable(database, serverId, serverUrl, DateTime.UtcNow);
			if (enrollment == null ||
				enrollment.Certificate == null ||
				enrollment.Certificate.Length == 0 ||
				enrollment.AuthorityCertificate == null ||
				enrollment.AuthorityCertificate.Length == 0 ||
				enrollment.KeyId == Guid.Empty)
				throw new InvalidOperationException("The Server has no valid issued certificate available for activation.");
			if (expectedFingerprint != null && !string.Equals(
				FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(enrollment.CertificateFingerprint),
				FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(expectedFingerprint),
				StringComparison.Ordinal))
				throw new InvalidOperationException("The available certificate changed during renewal; activation was not started.");

			List<ServiceInfo> osServices = GetServicesByServerIdGroupName(serverId, ResourceGroups.Os);
			if (osServices == null || osServices.Count == 0)
				throw new InvalidOperationException("The Server has no registered operating-system service.");

			var operatingSystem = new OS.OperatingSystem();
			if (server.OSPlatform == OSPlatform.Linux)
			{
				if (osServices.Count != 1)
					throw new InvalidOperationException("Managed Linux certificate activation requires exactly one registered operating-system service.");
				var settings = new ServerProxyConfigurator();
				ServiceProviderProxy.Init(operatingSystem, settings, osServices[0].ServiceId);
				return ServerCertificateRecoveryConnection.ActivateLinux(
					() => Database.Context, serverId, settings, enrollment.KeyId, enrollment.CertificateFingerprint);
			}
			ServiceProviderProxy.Init(
				operatingSystem,
				osServices[0].ServiceId,
				additionalServerCertificateFingerprints: new[] { enrollment.CertificateFingerprint });

			string serverPin = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(server.CertificateFingerprint);
			string issuedFingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(enrollment.CertificateFingerprint);
			ServerCertificateActivationStatus initialStatus =
				operatingSystem.GetServerCertificateActivationStatus(server.ServerUrl);
			if (initialStatus == null)
				throw new InvalidOperationException("The Server returned no certificate activation status.");

			string currentFingerprint =
				FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(initialStatus.CurrentCertificateFingerprint);
			string rollbackFingerprint;
			bool alreadyActivated = string.Equals(currentFingerprint, issuedFingerprint, StringComparison.Ordinal);
			if (alreadyActivated)
			{
				rollbackFingerprint =
					FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(initialStatus.PreviousCertificateFingerprint);
				if (!initialStatus.CanRollback || rollbackFingerprint == null)
					throw new InvalidOperationException("The issued certificate is already bound, but no verified rollback point exists.");
			}
			else
			{
				if (!string.Equals(currentFingerprint, serverPin, StringComparison.Ordinal))
					throw new InvalidOperationException("The active IIS certificate matches neither the Server pin nor the issued certificate.");
				rollbackFingerprint = serverPin;
			}

			using (DataProvider database = Database.Context)
			{
				ServerCertificateEnrollmentStore.EnsureNotRevoked(database, issuedFingerprint);
				ServerCertificateEnrollmentStore.EnsureNotRevoked(database, rollbackFingerprint);
			}

			ServerCertificateActivationResult activation = alreadyActivated
				? new ServerCertificateActivationResult
				{
					CertificateFingerprint = issuedFingerprint,
					PreviousCertificateFingerprint = rollbackFingerprint
				}
				: operatingSystem.ActivateServerCertificate(
					new ServerCertificateActivationRequest
					{
						KeyId = enrollment.KeyId,
						ServerUrl = server.ServerUrl,
						Certificate = enrollment.Certificate,
						AuthorityCertificate = enrollment.AuthorityCertificate,
						AuthorityThumbprint = enrollment.AuthorityThumbprint,
						CertificateFingerprint = issuedFingerprint,
						ExpectedPreviousCertificateFingerprint = serverPin
					});
			if (activation == null)
				throw new InvalidOperationException("The Server returned no certificate activation result.");

			try
			{
				if (!string.Equals(
						FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(activation.CertificateFingerprint),
						issuedFingerprint,
						StringComparison.Ordinal) ||
					!string.Equals(
						FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(activation.PreviousCertificateFingerprint),
						rollbackFingerprint,
						StringComparison.Ordinal))
					throw new InvalidOperationException("The Server activation helper returned unexpected certificate fingerprints.");

				ServerCertificateActivationStatus status =
					operatingSystem.GetServerCertificateActivationStatus(server.ServerUrl);
				if (status == null ||
					!string.Equals(
						FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(status.CurrentCertificateFingerprint),
						issuedFingerprint,
						StringComparison.Ordinal) ||
					!string.Equals(
						FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(status.PreviousCertificateFingerprint),
						rollbackFingerprint,
						StringComparison.Ordinal) ||
					!status.CanRollback)
					throw new InvalidOperationException("The IIS binding did not report the issued certificate and a verified rollback point.");

				using (DataProvider database = Database.Context)
					ServerCertificateEnrollmentStore.EnsureNotRevoked(database, issuedFingerprint);

				ServerInfo updatedServer = GetServerByIdInternal(serverId);
				updatedServer.CertificateFingerprint = issuedFingerprint;
				int updateResult = UpdateServer(updatedServer);
				if (updateResult < 0)
					throw new InvalidOperationException($"Enterprise could not verify and save the new Server certificate pin (result {updateResult}).");

				return activation;
			}
			catch (Exception activationVerificationException) when (!(activationVerificationException is OutOfMemoryException) &&
				!(activationVerificationException is StackOverflowException) &&
				!(activationVerificationException is AccessViolationException))
			{
				try
				{
					ServerCertificateActivationStatus currentStatus =
						operatingSystem.GetServerCertificateActivationStatus(server.ServerUrl);
					if (currentStatus == null)
						throw new InvalidOperationException("The Server returned no certificate status during activation recovery.");

					string recoveryFingerprint =
						FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(currentStatus.CurrentCertificateFingerprint);
					if (string.Equals(recoveryFingerprint, issuedFingerprint, StringComparison.Ordinal))
					{
						if (!currentStatus.CanRollback)
							throw new InvalidOperationException("The Server no longer has a verified rollback point.");
						if (!string.Equals(
								FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(currentStatus.PreviousCertificateFingerprint),
								rollbackFingerprint,
								StringComparison.Ordinal))
							throw new InvalidOperationException("The Server rollback point does not match the previously pinned certificate.");

						using (DataProvider database = Database.Context)
							ServerCertificateEnrollmentStore.EnsureNotRevoked(database, rollbackFingerprint);

						ServerCertificateRollbackResult rollback =
							operatingSystem.RollbackServerCertificateActivation(server.ServerUrl, issuedFingerprint);
						if (!string.Equals(
								FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(rollback?.RestoredCertificateFingerprint),
								rollbackFingerprint,
								StringComparison.Ordinal))
							throw new InvalidOperationException("The Server did not restore the previously pinned certificate.");
					}
					else if (!string.Equals(recoveryFingerprint, rollbackFingerprint, StringComparison.Ordinal))
					{
						throw new InvalidOperationException("The Server is presenting neither the issued nor the previously pinned certificate.");
					}

					ServerInfo savedServer = GetServerByIdInternal(serverId);
					if (!string.Equals(
							FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(savedServer.CertificateFingerprint),
							rollbackFingerprint,
							StringComparison.Ordinal))
					{
						using (DataProvider database = Database.Context)
							ServerCertificateEnrollmentStore.EnsureNotRevoked(database, rollbackFingerprint);

						savedServer.CertificateFingerprint = rollbackFingerprint;
						int restoreResult = UpdateServer(savedServer);
						if (restoreResult < 0)
							throw new InvalidOperationException($"Enterprise could not restore the previous Server pin (result {restoreResult}).");
					}
				}
				catch (Exception rollbackException) when (!(rollbackException is OutOfMemoryException) &&
					!(rollbackException is StackOverflowException) &&
					!(rollbackException is AccessViolationException))
				{
					throw new AggregateException(
						"Certificate activation verification failed and automatic binding/pin rollback was incomplete.",
						activationVerificationException,
						rollbackException);
				}

				throw new InvalidOperationException(
					"Certificate activation verification failed; the previous IIS binding and Enterprise pin were restored.",
					activationVerificationException);
			}
		}

		public ServerCertificateActivationStatus GetServerCertificateActivationStatus(int serverId)
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0)
				return null;

			ServerInfo server = GetServerByIdInternal(serverId);
			if (server == null)
				throw new InvalidOperationException($"Server with ID {serverId} was not found.");
			if (server.VirtualServer ||
				(server.OSPlatform != OSPlatform.Windows && server.OSPlatform != OSPlatform.Linux) ||
				string.IsNullOrWhiteSpace(server.CertificateFingerprint) ||
				!FuseCP.Web.Clients.ClientBase.IsHttpsUrl(server.ServerUrl))
				throw new InvalidOperationException("Certificate activation status is available only for pinned Windows or Linux HTTPS Servers.");

			List<ServiceInfo> osServices = GetServicesByServerIdGroupName(serverId, ResourceGroups.Os);
			if (osServices == null || osServices.Count == 0)
				throw new InvalidOperationException("The Server has no registered operating-system service.");

			ServerCertificateEnrollmentResult enrollment;
			using (DataProvider database = Database.Context)
			{
				if (!Uri.TryCreate(server.ServerUrl, UriKind.Absolute, out Uri serverUrl))
					throw new InvalidOperationException("The registered Server URL is invalid.");
				enrollment = ServerCertificateEnrollmentStore.FindReusable(database, serverId, serverUrl, DateTime.UtcNow);
			}

			var operatingSystem = new OS.OperatingSystem();
			if (server.OSPlatform == OSPlatform.Linux)
			{
				if (osServices.Count != 1)
					throw new InvalidOperationException("Managed Linux certificate status requires exactly one registered operating-system service.");
				var settings = new ServerProxyConfigurator();
				ServiceProviderProxy.Init(operatingSystem, settings, osServices[0].ServiceId);
				string pin = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(server.CertificateFingerprint);
				if (!settings.UseServerRequestAuthentication || string.IsNullOrWhiteSpace(settings.ServerPassword) ||
					!string.Equals(settings.ServerUrl, server.ServerUrl, StringComparison.Ordinal) ||
					!string.Equals(FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(settings.ServerCertificateFingerprint),
						pin, StringComparison.Ordinal))
					throw new InvalidOperationException("Managed Linux certificate status requires the registered pinned HTTPS target and Server request authentication.");

				operatingSystem.GetServerCertificateAddresses();
				return new ServerCertificateActivationStatus
				{
					CurrentCertificateFingerprint = ServerCertificateFingerprintProbe.Read(server.ServerUrl)
				};
			}

			ServiceProviderProxy.Init(
				operatingSystem,
				osServices[0].ServiceId,
				additionalServerCertificateFingerprints: enrollment == null
					? Array.Empty<string>()
					: new[] { enrollment.CertificateFingerprint });
			return operatingSystem.GetServerCertificateActivationStatus(server.ServerUrl);
		}

		public ServerAuthenticationInfo HardenServerAuthentication(int serverId)
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0)
				return null;

			ServerInfo server = GetServerByIdInternal(serverId);
			if (server == null)
				throw new InvalidOperationException($"Server with ID {serverId} was not found.");

			TaskManager.StartTask("SERVER", "HARDEN_AUTHENTICATION", server.ServerName, serverId);

			try
			{
				using DataProvider database = Database.Context;
				using var configuration = ServerCertificateOperationStore.BeginConfigurationWrite(database, serverId);
				server = GetServerByIdInternal(serverId)
					?? throw new InvalidOperationException($"Server with ID {serverId} was not found.");
				string newSharedSecret = Cryptor.CreateCryptoKey(32);

				var proxy = new ServiceProvider();
				new ServiceProviderProxy(this).ServerInit(proxy, serverId);
				ServerAuthenticationInfo authenticationInfo = proxy.HardenServerAuthentication(newSharedSecret);

				server.Password = newSharedSecret;
				server.PasswordIsSHA256 = true;

				var serverUrl = CryptoUtils.EncryptServerUrl(server.ServerUrl);
				database.UpdateServer(configuration, server.ServerId, server.ServerName, serverUrl,
					CryptoUtils.EncryptServerPassword(server.Password), server.Comments, server.InstantDomainAlias,
					server.PrimaryGroupId, server.ADEnabled, server.ADRootDomain, server.ADUsername, CryptoUtils.Encrypt(server.ADPassword),
					server.ADAuthenticationType, server.ADParentDomain, server.ADParentDomainController,
					server.OSPlatform, server.IsCore, server.PasswordIsSHA256,
					server.CertificateFingerprint);

				configuration.Commit();
				ServiceProviderProxy.ClearServerAuthenticationCache(serverId);
				return authenticationInfo;
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public int UpdateServerADPassword(int serverId, string adPassword)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0) return accountCheck;

			// get original server
			ServerInfo server = GetServerByIdInternal(serverId);

			TaskManager.StartTask("SERVER", "UPDATE_AD_PASSWORD", server.ServerName, serverId);

			// set password
			server.ADPassword = adPassword;

			var serverUrl = CryptoUtils.EncryptServerUrl(server.ServerUrl);

			// update server
			Database.UpdateServer(server.ServerId, server.ServerName, serverUrl,
				CryptoUtils.EncryptServerPassword(server.Password), server.Comments, server.InstantDomainAlias,
				server.PrimaryGroupId, server.ADEnabled, server.ADRootDomain, server.ADUsername, CryptoUtils.Encrypt(server.ADPassword),
				server.ADAuthenticationType, server.ADParentDomain, server.ADParentDomainController,
				server.OSPlatform, server.IsCore, server.PasswordIsSHA256,
				server.CertificateFingerprint);

			TaskManager.CompleteTask();

			return 0;
		}

		public int DeleteServer(int serverId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0) return accountCheck;

			// get original server
			ServerInfo server = GetServerByIdInternal(serverId);

			TaskManager.StartTask("SERVER", "DELETE", server.ServerName, serverId);

			try
			{
				int result = Database.DeleteServer(serverId);
				if (result == -1)
				{
					TaskManager.WriteError("Server contains services");
					return BusinessErrorCodes.ERROR_SERVER_CONTAINS_SERVICES;
				}
				else if (result == -2)
				{
					TaskManager.WriteError("Server contains spaces");
					return BusinessErrorCodes.ERROR_SERVER_CONTAINS_PACKAGES;
				}
				else if (result == -3)
				{
					TaskManager.WriteError("Server is used as a target in several hosting plans");
					return BusinessErrorCodes.ERROR_SERVER_USED_IN_HOSTING_PLANS;
				}

				return 0;
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		#region Server self-update (control-panel driven)

		private const int ServerUpdatePollTimeoutMinutes = 10;
		private static readonly TimeSpan ServerUpdateCallTimeout = TimeSpan.FromMinutes(30);
		private static readonly TimeSpan ServerUpdatePollInterval = TimeSpan.FromSeconds(5);

		public List<ServerUpdateVersionInfo> GetServerUpdateVersions() => GetServerUpdateVersions(false);

		public List<ServerUpdateVersionInfo> GetServerUpdateVersions(bool includePrereleases)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0)
				return new List<ServerUpdateVersionInfo>();

			return ServerUpdateFeed.FromConfig(includePrereleases).GetAvailableVersions();
		}

		/// <summary>
		/// Forces an immediate re-crawl of the configured Server update sources and persists the
		/// result, so subsequent loads serve fresh data without waiting for the cache TTL or a
		/// background refresh. Returns the number of artifacts in the refreshed superset.
		/// </summary>
		public int RefreshServerUpdateFeed()
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0)
				return 0;

			return ServerUpdateFeed.FromConfig().GetAllComponentVersionsAsync(true).GetAwaiter().GetResult().Count;
		}

		public List<LocalhostComponentStatus> GetLocalHostUpdateStatuses(bool includePrereleases)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0)
				return new List<LocalhostComponentStatus>();

			return LocalhostUpdates.GetComponentStatuses(includePrereleases);
		}

		public LocalhostComponentStatus UpdateLocalHost(string component, string targetVersion, bool includePrereleases)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive | DemandAccount.IsAdmin) < 0)
				return new LocalhostComponentStatus { Component = component, Detected = false, UnavailableReason = "Insufficient permissions." };

			TaskManager.StartTask("SERVER", "UPDATE_LOCALHOST", component + " " + targetVersion);
			try
			{
				TaskManager.WriteParameter("Component", component);
				TaskManager.WriteParameter("TargetVersion", targetVersion);
				var status = LocalhostUpdates.ApplyUpdate(component, targetVersion, includePrereleases);
				TaskManager.Write($"{status.Component}: update to {status.TargetVersion} launched; host will restart.");
				return status;
			}
			catch (Exception ex)
			{
				TaskManager.WriteError(ex);
				throw;
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public ServerUpdateBatchResult UpdateServers(int[] serverIds, string targetVersion) =>
			UpdateServers(serverIds, targetVersion, false);

		public ServerUpdateBatchResult UpdateServers(int[] serverIds, string targetVersion, bool includePrereleases)
		{
			var batch = new ServerUpdateBatchResult { TargetVersion = targetVersion, StartedUtc = DateTime.UtcNow };

			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive
				| DemandAccount.IsAdmin);
			if (accountCheck < 0)
			{
				batch.CompletedUtc = DateTime.UtcNow;
				return batch;
			}

			if (string.IsNullOrWhiteSpace(targetVersion))
				throw new InvalidOperationException("A target version is required.");
			if (serverIds == null || serverIds.Length == 0)
				throw new InvalidOperationException("At least one Server must be selected.");

			ExecuteUpdateBatch(batch, serverIds.Distinct().ToArray(), targetVersion, includePrereleases);
			return batch;
		}

		#region Asynchronous batches

		private sealed class UpdateBatchSession
		{
			public ServerUpdateBatchResult Batch;
			public int[] ServerIds;
			public string TargetVersion;
			public bool IncludePrereleases;
			public DateTime CreatedUtc;
		}

		private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, UpdateBatchSession> updateBatches =
			new System.Collections.Concurrent.ConcurrentDictionary<string, UpdateBatchSession>();
		private static readonly TimeSpan UpdateBatchRetention = TimeSpan.FromHours(2);

		/// <summary>
		/// Starts the Server update batch on a background worker and returns its identifier immediately.
		/// Per-server progress streams into the running-tasks view and an audit record per Server; callers
		/// poll <see cref="GetUpdateBatchResults"/> until CompletedUtc is set. Kept separate from localhost
		/// self-updates on purpose: those restart this process and must run only after remote pushes settle.
		/// </summary>
		public string StartUpdateServersBatch(int[] serverIds, string targetVersion, bool includePrereleases)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive | DemandAccount.IsAdmin) < 0)
				throw new InvalidOperationException("You do not have permission to start Server updates.");
			if (string.IsNullOrWhiteSpace(targetVersion))
				throw new InvalidOperationException("A target version is required.");
			if (serverIds == null || serverIds.Length == 0)
				throw new InvalidOperationException("At least one Server must be selected.");

			PruneExpiredUpdateBatches();
			var session = new UpdateBatchSession
			{
				Batch = new ServerUpdateBatchResult
				{
					BatchId = Guid.NewGuid().ToString("N"),
					TargetVersion = targetVersion,
					StartedUtc = DateTime.UtcNow
				},
				ServerIds = serverIds.Distinct().ToArray(),
				TargetVersion = targetVersion,
				IncludePrereleases = includePrereleases,
				CreatedUtc = DateTime.UtcNow
			};
			updateBatches[session.Batch.BatchId] = session;

			var worker = AsAsync<ServerController>();
			Task.Run(() => RunAsyncUpdateBatch(worker, session));
			return session.Batch.BatchId;
		}

		/// <summary>Returns the live or completed batch for polling; null once pruned or never started.</summary>
		public ServerUpdateBatchResult GetUpdateBatchResults(string batchId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive | DemandAccount.IsAdmin) < 0)
				throw new InvalidOperationException("You do not have permission to read Server update batches.");
			if (string.IsNullOrWhiteSpace(batchId) || !updateBatches.TryGetValue(batchId, out var session))
				return null;
			return session.Batch;
		}

		private static void RunAsyncUpdateBatch(ServerController worker, UpdateBatchSession session)
		{
			try
			{
				worker.ExecuteUpdateBatch(session.Batch, session.ServerIds, session.TargetVersion, session.IncludePrereleases);
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Feed-resolution or validation failures become explicit failed rows so pollers always
				// observe a completed batch with an explanation instead of a dangling pending id.
				try { worker.TaskManager.WriteError(ex); } catch (Exception reportEx) when (!(reportEx is OutOfMemoryException) && !(reportEx is StackOverflowException) && !(reportEx is AccessViolationException)) { /* status reporting is best effort */ }
				foreach (var serverId in session.ServerIds)
				{
					session.Batch.Results.Add(new ServerUpdateServerResult
					{
						ServerId = serverId,
						ServerName = "Server " + serverId,
						TargetVersion = session.TargetVersion,
						Status = ServerUpdateStatuses.Failed,
						Message = ex.Message
					});
				}
			}
			finally
			{
				session.Batch.CompletedUtc = DateTime.UtcNow;
			}
		}

		private static void PruneExpiredUpdateBatches()
		{
			foreach (var pair in updateBatches.ToArray()
				.Where(pair => DateTime.UtcNow - pair.Value.CreatedUtc > UpdateBatchRetention))
			{
				updateBatches.TryRemove(pair.Key, out _);
			}
		}

		#endregion

		private void ExecuteUpdateBatch(ServerUpdateBatchResult batch, int[] distinctServerIds, string targetVersion, bool includePrereleases)
		{
			TaskManager.StartTask("SERVER", "UPDATE_SERVERS", targetVersion);
			try
			{
				TaskManager.WriteParameter("TargetVersion", targetVersion);
				TaskManager.WriteParameter("ServerCount", distinctServerIds.Length);
				if (!string.IsNullOrEmpty(batch.BatchId))
					TaskManager.WriteParameter("BatchId", batch.BatchId);

				List<ServerUpdateVersionInfo> artifacts;
				try
				{
					// Resolve once per batch: manifest resolution is cached and asset URLs are pinned.
					// Every selected Server then picks the artifact matching its own probed platform.
					artifacts = ServerUpdateFeed.FromConfig(includePrereleases).ResolveArtifacts(targetVersion);
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					TaskManager.WriteError(ex);
					throw new InvalidOperationException(
						$"The target version '{targetVersion}' could not be resolved from the update feed: {ex.Message}", ex);
				}

				foreach (var serverId in distinctServerIds)
				{
					TaskManager.Write($"Updating Server #{serverId} to {targetVersion}...");
					var result = UpdateSingleServer(serverId, targetVersion, artifacts);
					batch.Results.Add(result);

					switch (result.Status)
					{
						case ServerUpdateStatuses.Success:
							TaskManager.Write($"Server {result.ServerName}: updated via {result.Mode} to {targetVersion}.");
							break;
						case ServerUpdateStatuses.Skipped:
							TaskManager.Write($"Server {result.ServerName}: {result.Message}");
							break;
						default:
							TaskManager.WriteError(result.Message ?? "The update failed.");
							break;
					}

					// One audit record per Server so administrators can trace outcomes after the fact.
					var auditValues = new[]
					{
						$"Target={result.TargetVersion}",
						$"Current={result.CurrentVersion}",
						$"Status={result.Status}",
						result.Message ?? string.Empty
					};
					try
					{
						if (result.Status == ServerUpdateStatuses.Failed)
							AuditLog.AddAuditLogWarningRecord("SERVER", "UPDATE_SERVER", result.ServerName, auditValues, 0, serverId);
						else
							AuditLog.AddAuditLogInfoRecord("SERVER", "UPDATE_SERVER", result.ServerName, auditValues, 0, serverId);
					}
					catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
					{
						// Audit persistence must never break an in-flight update loop.
						TaskManager.WriteWarning($"Could not write the audit record for Server {result.ServerName}: {ex.Message}");
					}
				}
			}
			finally
			{
				batch.CompletedUtc = DateTime.UtcNow;
				TaskManager.CompleteTask();
				// Updated Servers report new versions on the next probe; drop any cached descriptor.
				InvalidateServerInstallInfoCache(distinctServerIds);
			}
		}

		private ServerUpdateServerResult UpdateSingleServer(int serverId, string targetVersion, List<ServerUpdateVersionInfo> artifacts)
		{
			ServerInfo server = null;
			try
			{
				server = GetServerByIdInternal(serverId);
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Continue with a placeholder name; the per-server result still reports the failure.
			}

			var result = new ServerUpdateServerResult
			{
				ServerId = serverId,
				ServerName = server?.ServerName ?? "Server " + serverId,
				TargetVersion = targetVersion
			};

			string currentVersion = null;
			try
			{
				currentVersion = GetServerVersion(serverId);
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Unreachable servers report an unknown version and still attempt the update.
			}
			result.CurrentVersion = string.IsNullOrWhiteSpace(currentVersion) ? "unknown" : currentVersion;

			if (ServerUpdateFeed.VersionsMatch(currentVersion, targetVersion))
			{
				result.Status = ServerUpdateStatuses.Skipped;
				result.Message = $"The Server already runs version {targetVersion}.";
				return result;
			}

			// Mixed Windows/Linux fleets must never receive each other's packages: pick the artifact
			// for this Server's probed platform and fail the row explicitly when it cannot be known.
			var installInfo = GetServerInstallInfo(serverId);
			var artifact = ServerUpdateFeed.SelectArtifactForPlatform(artifacts, installInfo?.OsPlatform, installInfo?.PackageType);
			if (artifact == null)
			{
				result.Status = ServerUpdateStatuses.Failed;
				result.Message = string.Format(
					"No compatible update artifact could be resolved for this Server (platform '{0}', package '{1}').",
					string.IsNullOrWhiteSpace(installInfo?.OsPlatform) ? "unknown" : installInfo.OsPlatform,
					string.IsNullOrWhiteSpace(installInfo?.PackageType) ? "none" : installInfo.PackageType);
				TaskManager.Write(result.Message);
				return result;
			}

			var proxy = new FuseCP.Agent.Client.ServerUpdate();
			ServiceProviderProxy.ServerInit(proxy, serverId);
			proxy.Timeout = ServerUpdateCallTimeout;

			FuseCP.Providers.Common.ServerUpdatePrepareResult prepare;
			try
			{
				prepare = proxy.PrepareServerUpdate(targetVersion, artifact.DownloadUrl, artifact.Sha256);
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				result.Status = ServerUpdateStatuses.Failed;
				result.Message = $"The Server could not be reached for the update: {ex.Message}";
				return result;
			}

			if (!prepare.IsSuccess)
			{
				if (string.Equals(prepare.ErrorCode, ServerUpdateErrorCodes.FeedUnreachable, StringComparison.Ordinal))
					return PushUpdateToServer(proxy, result, artifact);

				result.Status = ServerUpdateStatuses.Failed;
				result.Message = prepare.Message;
				return result;
			}

			FuseCP.Providers.Common.ServerUpdateApplyResult apply;
			try
			{
				apply = proxy.ApplyServerUpdate();
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				result.Status = ServerUpdateStatuses.Failed;
				result.Message = $"The update could not be applied: {ex.Message}";
				return result;
			}
			if (!apply.IsSuccess)
			{
				result.Status = ServerUpdateStatuses.Failed;
				result.Message = apply.Message;
				return result;
			}

			return WaitForUpdateCompletion(proxy, result, ServerUpdateModes.Pulled);
		}

		/// <summary>
		/// Picks the first writable directory for staging server update packages. Under IIS the
		/// process identity often cannot create its roaming profile (ApplicationData then points at
		/// systemprofile and writes are denied), so fall back to the machine temp directory and
		/// finally to a directory beneath the application base.
		/// </summary>
		internal static string ResolveUpdateSpoolDirectory()
		{
			var candidates = new List<string>();
			try
			{
				var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
				if (!string.IsNullOrWhiteSpace(appData))
					candidates.Add(Path.Join(appData, "FuseCP", "Downloads"));
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// ApplicationData is often denied under IIS identities; fall through to the next candidate.
			}
			try
			{
				candidates.Add(Path.Join(Path.GetTempPath(), "FuseCP", "ServerUpdateSpool"));
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Temp-directory probe failed; fall through to the next candidate.
			}
			try
			{
				candidates.Add(Path.Join(AppDomain.CurrentDomain.BaseDirectory, "App_Data", "ServerUpdateSpool"));
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Base-directory probe failed; no further candidates remain below.
			}

			foreach (var candidate in candidates)
			{
				try
				{
					Directory.CreateDirectory(candidate);
					var probe = Path.Join(candidate, ".writable-" + Guid.NewGuid().ToString("N"));
					using (File.Open(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
					File.Delete(probe);
					return candidate;
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					// Try the next candidate location.
				}
			}
			throw new InvalidOperationException("No writable directory is available for staging server update packages.");
		}

		private ServerUpdateServerResult PushUpdateToServer(FuseCP.Agent.Client.ServerUpdate proxy,
			ServerUpdateServerResult result, ServerUpdateVersionInfo artifact)
		{
			var downloadPath = Path.Join(
				ResolveUpdateSpoolDirectory(),
				"FuseCP-Server-" + Guid.NewGuid().ToString("N") +
				(string.IsNullOrEmpty(Path.GetExtension(artifact.FileName)) ? ".zip" : Path.GetExtension(artifact.FileName)));

			try
			{
				// Enterprise downloads and verifies the archive itself, spooling to disk —
				// the full archive is never held in memory.
				ServerUpdateFeed.FromConfig().DownloadVerifiedAsync(artifact, downloadPath).GetAwaiter().GetResult();

				var archiveSize = new FileInfo(downloadPath).Length;
				var begin = proxy.BeginPushedUpdate(result.TargetVersion, artifact.Sha256, archiveSize);
				if (!begin.IsSuccess)
				{
					result.Status = ServerUpdateStatuses.Failed;
					result.Message = begin.Message;
					return result;
				}

				var chunkSize = (int)Math.Max(1, begin.ChunkSize > 0 ? begin.ChunkSize : 2 * 1024 * 1024);
				using (var stream = File.OpenRead(downloadPath))
				{
					var buffer = new byte[chunkSize];
					long offset = 0;
					int read;
					while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
					{
						var chunk = new byte[read];
						Buffer.BlockCopy(buffer, 0, chunk, 0, read);
						var upload = proxy.UploadUpdateChunk(offset, chunk);
						if (!upload.IsSuccess)
						{
							result.Status = ServerUpdateStatuses.Failed;
							result.Message = upload.Message;
							return result;
						}
						offset += read;
					}
				}

				var complete = proxy.CompletePushedUpdate(artifact.Sha256);
				if (!complete.IsSuccess)
				{
					result.Status = ServerUpdateStatuses.Failed;
					result.Message = complete.Message;
					return result;
				}

				var apply = proxy.ApplyServerUpdate();
				if (!apply.IsSuccess)
				{
					result.Status = ServerUpdateStatuses.Failed;
					result.Message = apply.Message;
					return result;
				}

				return WaitForUpdateCompletion(proxy, result, ServerUpdateModes.Pushed);
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				result.Status = ServerUpdateStatuses.Failed;
				result.Message = $"The pushed update failed: {ex.Message}";
				return result;
			}
			finally
			{
				try
				{
					if (File.Exists(downloadPath)) File.Delete(downloadPath);
				}
				catch (IOException)
				{
					// Best-effort spool cleanup.
				}
			}
		}

		private ServerUpdateServerResult WaitForUpdateCompletion(FuseCP.Agent.Client.ServerUpdate proxy,
			ServerUpdateServerResult result, string mode)
		{
			var deadline = DateTime.UtcNow.AddMinutes(ServerUpdatePollTimeoutMinutes);
			string lastPhase = null;

			while (DateTime.UtcNow < deadline)
			{
				Thread.Sleep(ServerUpdatePollInterval);
				try
				{
					var status = proxy.GetUpdateStatus();
					if (status == null) continue;
					lastPhase = status.Phase;

					if (string.Equals(status.Phase, "applied", StringComparison.Ordinal))
					{
						result.Status = ServerUpdateStatuses.Success;
						result.Mode = mode;
						try
						{
							result.CurrentVersion = GetServerVersion(result.ServerId);
						}
						catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
						{
							// The version check is informational only.
						}
						result.Message = $"The Server was updated to version {result.TargetVersion}.";
						return result;
					}

					if (string.Equals(status.Phase, "failed", StringComparison.Ordinal) ||
						string.Equals(status.Phase, "rolled-back", StringComparison.Ordinal))
					{
						result.Status = ServerUpdateStatuses.Failed;
						result.Mode = mode;
						result.Message = string.IsNullOrWhiteSpace(status.Message)
							? $"The update ended in phase '{status.Phase}'."
							: status.Message;
						return result;
					}
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					// The Server restarts during the swap; keep polling through the restart window.
				}
			}

			result.Status = ServerUpdateStatuses.Failed;
			result.Mode = mode;
			result.Message = $"The update did not report a terminal state within {ServerUpdatePollTimeoutMinutes} minutes (last phase: {lastPhase ?? "unknown"}).";
			return result;
		}

		#endregion

		#endregion

		#region Virtual Servers
		public DataSet GetVirtualServers()
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetVirtualServers(SecurityContext.User.UserId);
		}

		public DataSet GetAvailableVirtualServices(int serverId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetAvailableVirtualServices(SecurityContext.User.UserId, serverId);
		}

		public DataSet GetVirtualServices(int serverId, bool forAutodiscover)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetVirtualServices(SecurityContext.User.UserId, serverId, forAutodiscover);
		}

		public int AddVirtualServices(int serverId, int[] ids)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsAdmin
				| DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			ServerInfo server = GetServerByIdInternal(serverId);

			TaskManager.StartTask("VIRTUAL_SERVER", "ADD_SERVICES", server.ServerName, serverId);

			// build XML
			string xml = BuildXmlFromArray(ids, "services", "service");

			// update server
			Database.AddVirtualServices(serverId, xml);

			TaskManager.CompleteTask();

			return 0;
		}

		public int DeleteVirtualServices(int serverId, int[] ids)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsAdmin
				| DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			ServerInfo server = GetServerByIdInternal(serverId);

			TaskManager.StartTask("VIRTUAL_SERVER", "DELETE_SERVICES", server.ServerName, serverId);

			// build XML
			string xml = BuildXmlFromArray(ids, "services", "service");

			// update server
			Database.DeleteVirtualServices(serverId, xml);

			TaskManager.CompleteTask();

			return 0;
		}

		public int UpdateVirtualGroups(int serverId, VirtualGroupInfo[] groups)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsAdmin
				| DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			/*
            XML Format:

            <groups>
	            <group id="16" distributionType="1" bindDistributionToPrimary="1"/>
            </groups>

            */

			// build XML
			XmlDocument doc = new XmlDocument();
			XmlElement nodeGroups = doc.CreateElement("groups");
			// groups
			if (groups != null)
			{
				foreach (VirtualGroupInfo group in groups)
				{
					XmlElement nodeGroup = doc.CreateElement("group");
					nodeGroups.AppendChild(nodeGroup);
					nodeGroup.SetAttribute("id", group.GroupId.ToString());
					nodeGroup.SetAttribute("distributionType", group.DistributionType.ToString());
					nodeGroup.SetAttribute("bindDistributionToPrimary", group.BindDistributionToPrimary ? "1" : "0");
				}
			}

			string xml = nodeGroups.OuterXml;

			// update server
			Database.UpdateVirtualGroups(serverId, xml);

			return 0;
		}

		private string BuildXmlFromArray(int[] ids, string rootName, string childName)
		{
			XmlDocument doc = new XmlDocument();
			XmlElement nodeRoot = doc.CreateElement(rootName);
			foreach (int id in ids)
			{
				XmlElement nodeChild = doc.CreateElement(childName);
				nodeChild.SetAttribute("id", id.ToString());
				nodeRoot.AppendChild(nodeChild);
			}

			return nodeRoot.OuterXml;
		}
		#endregion

		#region Services
		public DataSet GetRawServicesByServerId(int serverId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetRawServicesByServerId(SecurityContext.User.UserId, serverId);
		}
		public String GetMailFilterURL(int PackageId, String ResorceGroupName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return Database.GetMailFilterURL(SecurityContext.User.UserId, PackageId, ResorceGroupName);
		}
		public String GetMailFilterURLByHostingPlan(int PlanID, String ResorceGroupName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return Database.GetMailFilterUrlByHostingPlan(SecurityContext.User.UserId, PlanID, ResorceGroupName);
		}
		public List<ServiceInfo> GetServicesByServerId(int serverId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<ServiceInfo>();
			return ObjectUtils.CreateListFromDataReader<ServiceInfo>(
				Database.GetServicesByServerId(SecurityContext.User.UserId, serverId));
		}

		public List<ServiceInfo> GetServicesByServerIdGroupName(int serverId, string groupName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<ServiceInfo>();
			return ObjectUtils.CreateListFromDataReader<ServiceInfo>(
				Database.GetServicesByServerIdGroupName(SecurityContext.User.UserId,
				serverId, groupName));
		}

		public DataSet GetRawServicesByGroupId(int groupId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			if (SecurityContext.User == null) return new DataSet();

			return Database.GetServicesByGroupId(SecurityContext.User.UserId, groupId);
		}

		public DataSet GetRawServicesByGroupName(string groupName, bool forAutodiscover)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			if (SecurityContext.User == null) return new DataSet();

			return Database.GetServicesByGroupName(SecurityContext.User.UserId, groupName, forAutodiscover);
		}

		public List<ServiceInfo> GetServicesByGroupName(string groupName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo) < 0) return new List<ServiceInfo>();
			if (SecurityContext.CheckAccount(DemandAccount.IsActive) < 0) return new List<ServiceInfo>();
			if (SecurityContext.User == null) return new List<ServiceInfo>();

			return ObjectUtils.CreateListFromDataSet<ServiceInfo>(
				Database.GetServicesByGroupName(SecurityContext.User.UserId, groupName, false));
		}

		public ServiceInfo GetServiceInfoAdmin(int serviceId)
		{
			var principal = System.Threading.Thread.CurrentPrincipal;
			if (principal == null || !principal.IsInRole(SecurityContext.ROLE_ADMINISTRATOR)) return null;
			if (!SecurityContext.User.IsInRole(SecurityContext.ROLE_ADMINISTRATOR)) return null;
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive | DemandAccount.IsAdmin) < 0)
				return null;

			return ObjectUtils.FillObjectFromDataReader<ServiceInfo>(
				Database.GetService(SecurityContext.User.UserId, serviceId));
		}

		public ServiceInfo GetServiceInfo(int serviceId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo) < 0) return null;
			if (SecurityContext.CheckAccount(DemandAccount.IsActive) < 0) return null;
			if (SecurityContext.User == null) return null;

			return ObjectUtils.FillObjectFromDataReader<ServiceInfo>(
				Database.GetService(SecurityContext.User.UserId, serviceId));
		}

		public int AddService(ServiceInfo service)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo);
			if (accountCheck < 0) return accountCheck;

			accountCheck = SecurityContext.CheckAccount(DemandAccount.IsAdmin);
			if (accountCheck < 0) return accountCheck;

			accountCheck = SecurityContext.CheckAccount(DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			if (SecurityContext.User == null) return BusinessErrorCodes.ERROR_USER_ACCOUNT_NOT_ENOUGH_PERMISSIONS;

			TaskManager.StartTask("SERVER", "ADD_SERVICE", GetServerByIdInternal(service.ServerId).ServerName, service.ServerId);

			TaskManager.WriteParameter("Service name", service.ServiceName);
			TaskManager.WriteParameter("Provider", service.ProviderId);

			int serviceId = Database.AddService(service.ServerId, service.ProviderId, service.ServiceName,
				service.ServiceQuotaValue, service.ClusterId, service.Comments);

			// read service default settings
			try
			{
				// load original settings
				StringDictionary origSettings = GetServiceSettingsAdmin(serviceId);

				// load provider settings
				ServiceProvider svc = new ServiceProvider();
				ServiceProviderProxy.Init(svc, serviceId);

				SettingPair[] settings = svc.GetProviderDefaultSettings();

				if (settings != null && settings.Length > 0)
				{
					// merge settings
					foreach (SettingPair pair in settings)
						origSettings[pair.Name] = pair.Value;

					// update settings in the meta base
					string[] bareSettings = new string[origSettings.Count];
					int i = 0;
					foreach (string key in origSettings.Keys)
						bareSettings[i++] = key + "=" + origSettings[key];

					UpdateServiceSettings(serviceId, bareSettings);
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.WriteError(ex, "Error reading default provider settings");
			}

			TaskManager.CompleteTask();

			return serviceId;
		}

		public int UpdateService(ServiceInfo service)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsAdmin
				| DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			// load original service
			ServiceInfo origService = GetServiceInfo(service.ServiceId);

			TaskManager.StartTask("SERVER", "UPDATE_SERVICE", GetServerByIdInternal(origService.ServerId).ServerName, origService.ServerId);

			if (!origService.ServiceName.Equals(service.ServiceName))
				TaskManager.WriteParameter("New service name", service.ServiceName);

			//TODO: Add the ability to transfer to another node (ServerID, update procedure) 
			if (service.ProviderId > 0) //if we have a value, then updateServiceFully
			{
				if (origService.ProviderId != service.ProviderId)
					TaskManager.WriteParameter("New Provider Id", service.ProviderId.ToString());
				Database.UpdateServiceFully(service.ServiceId, service.ProviderId, service.ServiceName,
				service.ServiceQuotaValue, service.ClusterId, service.Comments);
				TaskManager.Write("Updated Service Fully");
			}
			else
			{
				Database.UpdateService(service.ServiceId, service.ServiceName,
				service.ServiceQuotaValue, service.ClusterId, service.Comments);
				TaskManager.Write("Updated Service");
			}

			TaskManager.CompleteTask();

			return 0;
		}

		public int DeleteService(int serviceId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsAdmin
				| DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			ServiceInfo service = GetServiceInfoAdmin(serviceId);

			TaskManager.StartTask("SERVER", "DELETE_SERVICE", GetServerByIdInternal(service.ServerId).ServerName, service.ServerId);

			TaskManager.WriteParameter("Service name", service.ServiceName);

			try
			{
				int result = Database.DeleteService(serviceId);
				if (result == -1)
				{
					TaskManager.WriteError("Service contains service items");
					return BusinessErrorCodes.ERROR_SERVICE_CONTAINS_SERVICE_ITEMS;
				}
				else if (result == -2)
				{
					TaskManager.WriteError("Service is assigned to virtual server");
					return BusinessErrorCodes.ERROR_SERVICE_USED_IN_VIRTUAL_SERVER;
				}

				return 0;

			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public StringDictionary GetServiceSettings(int serviceId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.IsActive);
			if (accountCheck < 0)
				return null;
			if (SecurityContext.User == null)
				return null;

			bool isDemoAccount = (SecurityContext.CheckAccount(DemandAccount.NotDemo) < 0);

			return GetServiceSettings(serviceId, !isDemoAccount);
		}

		public StringDictionary GetServiceSettingsAdmin(int serviceId)
		{
			var principal = System.Threading.Thread.CurrentPrincipal;
			if (principal == null || !principal.IsInRole(SecurityContext.ROLE_ADMINISTRATOR)) return null;
			if (!SecurityContext.User.IsInRole(SecurityContext.ROLE_ADMINISTRATOR)) return null;
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive | DemandAccount.IsAdmin) < 0)
				return null;

			bool isDemoAccount = (SecurityContext.CheckAccount(DemandAccount.NotDemo) < 0);

			return GetServiceSettings(serviceId, !isDemoAccount);
		}

		internal StringDictionary GetServiceSettings(int serviceId, bool decryptPassword)
		{
			// get service settings
			IDataReader reader = Database.GetServiceProperties(SecurityContext.User.UserId, serviceId);

			// create settings object
			StringDictionary settings = new StringDictionary();
			while (reader.Read())
			{
				string name = (string)reader["PropertyName"];
				string val = (string)reader["PropertyValue"];

				if (name.ToLower().IndexOf("password") != -1 && decryptPassword)
					val = CryptoUtils.Decrypt(val);

				settings.Add(name, val);
			}
			reader.Close();

			return settings;
		}

		public int UpdateServiceSettings(int serviceId, string[] settings)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsAdmin
				| DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			if (settings != null)
			{
				// build xml
				XmlDocument doc = new XmlDocument();
				XmlElement nodeProps = doc.CreateElement("properties");
				foreach (string setting in settings)
				{
					int idx = setting.IndexOf('=');
					string name = setting.Substring(0, idx);
					string val = setting.Substring(idx + 1);

					if (name.ToLower().IndexOf("password") != -1)
						val = CryptoUtils.Encrypt(val);

					XmlElement nodeProp = doc.CreateElement("property");
					nodeProp.SetAttribute("name", name);
					nodeProp.SetAttribute("value", val);
					nodeProps.AppendChild(nodeProp);
				}

				string xml = nodeProps.OuterXml;

				// update settings
				Database.UpdateServiceProperties(serviceId, xml);
			}

			return 0;
		}

		public string[] InstallService(int serviceId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new string[0];
			ServiceProvider prov = new ServiceProvider();
			ServiceProviderProxy.Init(prov, serviceId);
			return prov.Install();
		}

		public QuotaInfo GetProviderServiceQuota(int providerId)
		{
			return ObjectUtils.FillObjectFromDataReader<QuotaInfo>(
				Database.GetProviderServiceQuota(providerId));
		}

		public StringDictionary GetMailServiceSettingsByPackage(int packageID)
		{
			int serviceID = PackageMetadataReader.GetPackageServiceId(packageID, ResourceGroups.Mail);

			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.IsActive);
			if (accountCheck < 0)
				return null;

			bool isDemoAccount = (SecurityContext.CheckAccount(DemandAccount.NotDemo) < 0);

			return GetServiceSettings(serviceID, !isDemoAccount);
		}
		#endregion

		#region Providers

		public List<ProviderInfo> GetInstalledProviders(int groupId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<ProviderInfo>();
			return ObjectUtils.CreateListFromDataSet<ProviderInfo>(
				Database.GetGroupProviders(groupId));
		}

		public List<ResourceGroupInfo> GetResourceGroups()
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<ResourceGroupInfo>();
			return ObjectUtils.CreateListFromDataSet<ResourceGroupInfo>(
				Database.GetResourceGroups());
		}

		public ResourceGroupInfo GetResourceGroup(int groupId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return ObjectUtils.FillObjectFromDataReader<ResourceGroupInfo>(
				Database.GetResourceGroup(groupId));
		}

		public ResourceGroupInfo GetResourceGroupByName(string name)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return ObjectUtils.FillObjectFromDataReader<ResourceGroupInfo>(
				Database.GetResourceGroupByName(name));
		}

		public ProviderInfo GetProvider(int providerId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return ObjectUtils.FillObjectFromDataReader<ProviderInfo>(
				Database.GetProvider(providerId));
		}

		public List<ProviderInfo> GetProviders()
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<ProviderInfo>();
			return ObjectUtils.CreateListFromDataSet<ProviderInfo>(Database.GetProviders());
		}

		public List<ProviderInfo> GetProvidersByGroupID(int groupId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<ProviderInfo>();
			return ObjectUtils.CreateListFromDataSet<ProviderInfo>(
				Database.GetGroupProviders(groupId));
		}

		public String GetMailFilterUrl(int packageId, string groupName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return string.Empty;
			// load service
			String l_stURL = Database.GetMailFilterURL(SecurityContext.User.UserId, packageId, groupName);

			if (String.IsNullOrEmpty(l_stURL))
				return string.Empty;

			return l_stURL;
		}

		public String GetMailFilterUrlByHostingPlan(int PlanId, string groupName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return string.Empty;
			// load service
			String l_stURL = Database.GetMailFilterUrlByHostingPlan(SecurityContext.User.UserId, PlanId, groupName);

			if (String.IsNullOrEmpty(l_stURL))
				return string.Empty;

			return l_stURL;
		}
		public ProviderInfo GetPackageServiceProvider(int packageId, string groupName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			// load service
			int serviceId = PackageMetadataReader.GetPackageServiceId(packageId, groupName);

			if (serviceId == 0)
				return null;

			ServiceInfo service = GetServiceInfo(serviceId);
			return GetProvider(service.ProviderId);
		}
		public BoolResult IsInstalled(int serverId, int providerId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new BoolResult();
			BoolResult res = TaskManager.StartResultTask<BoolResult>("AUTO_DISCOVERY", "IS_INSTALLED");

			try
			{
				ProviderInfo provider = GetProvider(providerId);
				if (provider == null)
				{
					TaskManager.CompleteResultTask(res, ErrorCodes.CANNOT_GET_PROVIDER_INFO);
					return res;
				}

				AutoDiscovery ad = new AutoDiscovery();
				ServiceProviderProxy.ServerInit(ad, serverId);

				res = ad.IsInstalled(provider.ProviderType);
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, ErrorCodes.CANNOT_CHECK_IF_PROVIDER_SOFTWARE_INSTALLED, ex);

			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public BoolResult IsInstalled(int serverId, ProviderInfo provider)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new BoolResult();
			BoolResult res = TaskManager.StartResultTask<BoolResult>("AUTO_DISCOVERY", "IS_INSTALLED");

			try
			{
				AutoDiscovery ad = new AutoDiscovery();
				ServiceProviderProxy.ServerInit(ad, serverId);

				res = ad.IsInstalled(provider.ProviderType);
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, ErrorCodes.CANNOT_CHECK_IF_PROVIDER_SOFTWARE_INSTALLED, ex);

			}

			TaskManager.CompleteResultTask();
			return res;

		}
		public BoolResult IsInstalled(ServerInfo server, ProviderInfo provider)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new BoolResult();
			BoolResult res = TaskManager.StartResultTask<BoolResult>("AUTO_DISCOVERY", "IS_INSTALLED");

			try
			{
				AutoDiscovery ad = new AutoDiscovery();
				ServiceProviderProxy.ServerInit(ad, server.ServerId);

				res = ad.IsInstalled(provider.ProviderType);
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, ErrorCodes.CANNOT_CHECK_IF_PROVIDER_SOFTWARE_INSTALLED, ex);

			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public string GetServerVersion(int serverId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			AutoDiscovery ad = new AutoDiscovery();
			ServiceProviderProxy.ServerInit(ad, serverId);

			return ad.GetServerVersion();
		}

		private sealed class CachedServerInstallInfo
		{
			public ServerInstallInfo Info { get; init; }
			public DateTime CachedUtc { get; init; }
		}

		/// <summary>Probed install descriptors are cached briefly so page loads do not re-hammer reachable or dead Agents on every visit.</summary>
		private static readonly TimeSpan ServerInstallInfoCacheTtl = TimeSpan.FromMinutes(5);
		private static readonly ConcurrentDictionary<int, CachedServerInstallInfo> ServerInstallInfoCache =
			new ConcurrentDictionary<int, CachedServerInstallInfo>();

		/// <summary>Type-name markers identifying transport-level failures (as opposed to application faults from a reachable Agent).</summary>
		private static readonly string[] ConnectivityFailureMarkers =
		{
			"TimeoutException", "TaskCanceledException", "OperationCanceledException",
			"SocketException", "HttpRequestException", "WebException"
		};

		internal static bool IsConnectivityFailure(Exception ex)
		{
			for (var current = ex; current != null; current = current.InnerException)
			{
				foreach (var marker in ConnectivityFailureMarkers)
				{
					if (current.GetType().Name.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
						return true;
				}
			}
			return false;
		}

		internal static void InvalidateServerInstallInfoCache(IEnumerable<int> serverIds)
		{
			if (serverIds == null) return;
			foreach (var serverId in serverIds.Distinct())
				ServerInstallInfoCache.TryRemove(serverId, out _);
		}

		/// <summary>
		/// Reports the Server's install descriptor (version, OS platform, package type). Successful
		/// and failed probes are both cached briefly per Server; entries are invalidated when a batch
		/// update touches them. Falls back to the version-only probe when the Server does not expose
		/// GetServerInstallInfo (older Agents), but returns an empty descriptor immediately after a
		/// transport-level failure so unreachable hosts never pay for two timeout chains.
		/// </summary>
		public ServerInstallInfo GetServerInstallInfo(int serverId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0)
				return new ServerInstallInfo();

			if (ServerInstallInfoCache.TryGetValue(serverId, out var cached) &&
				(DateTime.UtcNow - cached.CachedUtc) <= ServerInstallInfoCacheTtl &&
				cached.Info != null)
				return cached.Info;

			var info = ProbeServerInstallInfo(serverId);
			ServerInstallInfoCache[serverId] = new CachedServerInstallInfo { Info = info, CachedUtc = DateTime.UtcNow };
			return info;
		}

		private ServerInstallInfo ProbeServerInstallInfo(int serverId)
		{
			try
			{
				AutoDiscovery ad = new AutoDiscovery();
				ServiceProviderProxy.ServerInit(ad, serverId);
				var info = ad.GetServerInstallInfo();
				if (info != null && (!string.IsNullOrWhiteSpace(info.Version) ||
					!string.IsNullOrWhiteSpace(info.OsPlatform) || !string.IsNullOrWhiteSpace(info.PackageType)))
					return info;
				return info ?? new ServerInstallInfo();
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				if (IsConnectivityFailure(ex))
					return new ServerInstallInfo();
				// Older Servers do not expose GetServerInstallInfo; fall through to the version-only probe.
			}

			try
			{
				return new ServerInstallInfo { Version = GetServerVersion(serverId) ?? string.Empty };
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return new ServerInstallInfo();
			}
		}

		public string GetServerFilePath(int serverId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			AutoDiscovery ad = new AutoDiscovery();
			ServiceProviderProxy.ServerInit(ad, serverId);

			return ad.GetServerFilePath(); // ad.GetServer
		}

        public bool GetQuotaHidden(string quotaName, int groupID)
        {
            return Database.GetQuotaHidden(quotaName, groupID);
        }

        public int UpdateQuotaHidden(string quotaName, int groupID, bool hideQuota)
        {
            // check account
            int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsAdmin
                | DemandAccount.IsActive);
            if (accountCheck < 0) return accountCheck;

            // update server
            return Database.UpdateQuotaHidden(quotaName, groupID, hideQuota);
        }

        #endregion

        #region Private / DMZ Network VLANs
        public VLANsPaged GetPrivateNetworkVLANsPaged(int serverId, string filterColumn, string filterValue, string sortColumn, int startRow, int maximumRows)
        {
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new VLANsPaged();
            VLANsPaged result = new VLANsPaged();

			// get reader
			IDataReader reader = Database.GetPrivateNetworkVLANsPaged(SecurityContext.User.UserId, serverId, filterColumn, filterValue, sortColumn, startRow, maximumRows);

			// number of items = first data reader
			reader.Read();
			result.Count = (int)reader[0];

			// items = second data reader
			reader.NextResult();
			result.Items = ObjectUtils.CreateListFromDataReader<VLANInfo>(reader).ToArray();

			return result;
		}

		public IntResult AddPrivateNetworkVLAN(int serverId, int vlan, string comments)
		{
			IntResult res = new IntResult();

			#region Check account statuses
			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsAdmin | DemandAccount.IsActive))
				return res;
			#endregion

			// start task
			res = TaskManager.StartResultTask<IntResult>("VLAN", "ADD", vlan.ToString());

			TaskManager.WriteParameter("ServerID", serverId);

			try
			{
				res.Value = Database.AddPrivateNetworkVLAN(serverId, vlan, comments);

			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "VLAN_ADD_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public ResultObject DeletePrivateNetworkVLANs(int[] vlans)
		{
			ResultObject res = new ResultObject();

			#region Check account statuses
			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsAdmin | DemandAccount.IsActive))
				return res;
			#endregion

			// start task
			res = TaskManager.StartResultTask<ResultObject>("VLAN", "DELETE_RANGE");

			try
			{
				foreach (ResultObject vlanRes in vlans
					.Select(DeletePrivateNetworkVLAN)
					.Where(vlanRes => !vlanRes.IsSuccess && vlanRes.ErrorCodes.Count > 0))
				{
					res.ErrorCodes.AddRange(vlanRes.ErrorCodes);
					res.IsSuccess = false;
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "VLAN_DELETE_RANGE_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		private ResultObject DeletePrivateNetworkVLAN(int vlanId)
		{
			// start task
			ResultObject res = TaskManager.StartResultTask<ResultObject>("VLAN", "DELETE");

			try
			{
				int result = Database.DeletePrivateNetworkVLAN(vlanId);
				if (result == -2)
				{
					TaskManager.CompleteResultTask(res, "ERROR_VLAN_USED_BY_PACKAGE_ITEM");
					return res;
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "VLAN_DELETE_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public ResultObject AddPrivateNetworkVLANsRange(int serverId, int startVLAN, int endVLAN, string comments)
		{
			ResultObject res = new ResultObject();

			#region Check account statuses
			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsAdmin | DemandAccount.IsActive))
				return res;
			#endregion

			// start task
			res = TaskManager.StartResultTask<ResultObject>("VLAN", "ADD_RANGE", startVLAN);

			TaskManager.WriteParameter("ServerID", serverId);
			TaskManager.WriteParameter("End VLAN", endVLAN);

			try
			{
				for (int i = startVLAN; i <= endVLAN; i++)
				{
					Database.AddPrivateNetworkVLAN(serverId, i, comments);
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "VLAN_ADD_RANGE_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public VLANInfo GetPrivateNetworVLAN(int vlanId)
		{
			return ObjectUtils.FillObjectFromDataReader<VLANInfo>(
				 Database.GetPrivateNetworVLAN(vlanId));
		}

		public ResultObject UpdatePrivateNetworVLAN(int vlanId, int serverId, int vlan, string comments)
		{
			ResultObject res = new ResultObject();

			#region Check account statuses
			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsAdmin | DemandAccount.IsActive))
				return res;
			#endregion

			// start task
			res = TaskManager.StartResultTask<ResultObject>("VLAN", "UPDATE");

			try
			{
				Database.UpdatePrivateNetworVLAN(vlanId, serverId, vlan, comments);
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "VLAN_UPDATE_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public PackageVLANsPaged GetPackagePrivateNetworkVLANs(int packageId, string sortColumn, int startRow, int maximumRows)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new PackageVLANsPaged();
			PackageVLANsPaged result = new PackageVLANsPaged();

			// get reader
			IDataReader reader = Database.GetPackagePrivateNetworkVLANs(packageId, sortColumn, startRow, maximumRows);

			// number of items = first data reader
			reader.Read();
			result.Count = (int)reader[0];

			// items = second data reader
			reader.NextResult();
			result.Items = ObjectUtils.CreateListFromDataReader<PackageVLAN>(reader).ToArray();

			return result;
		}

		public PackageVLANsPaged GetPackageDmzNetworkVLANs(int packageId, string sortColumn, int startRow, int maximumRows)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new PackageVLANsPaged();
			PackageVLANsPaged result = new PackageVLANsPaged();

			// get reader
			IDataReader reader = Database.GetPackageDmzNetworkVLANs(packageId, sortColumn, startRow, maximumRows);

			// number of items = first data reader
			reader.Read();
			result.Count = (int)reader[0];

			// items = second data reader
			reader.NextResult();
			result.Items = ObjectUtils.CreateListFromDataReader<PackageVLAN>(reader).ToArray();

			return result;
		}

		public ResultObject DeallocatePackageVLANs(int packageId, int[] packageVlanId)
        {
            #region Check account and space statuses
            // create result object
            ResultObject res = new ResultObject();

			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsActive))
				return res;

			// check package
			if (!SecurityContext.CheckPackage(res, packageId, DemandPackage.IsActive))
				return res;
			#endregion

			res = TaskManager.StartResultTask<ResultObject>("VLAN", "DEALLOCATE_PACKAGE_VLAN", packageId);

			try
			{
				foreach (int id in packageVlanId)
				{
					Database.DeallocatePackageVLAN(id);
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "DEALLOCATE_PACKAGE_VLAN_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public List<VLANInfo> GetUnallottedVLANs(int packageId, string groupName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<VLANInfo>();

			int serviceId = 0;
			bool servicebyid = int.TryParse(groupName, out serviceId);
			if (!servicebyid) // get service ID
				serviceId = PackageMetadataReader.GetPackageServiceId(packageId, groupName);


			// get unallotted vlans
			return ObjectUtils.CreateListFromDataReader<VLANInfo>(
				 Database.GetUnallottedVLANs(packageId, serviceId));
		}

		public void AllocatePackageVLANs(int packageId, int[] vlanIds, bool isDmz)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return;
			if (vlanIds == null || vlanIds.Length == 0) return;
			// prepare XML document
			string xml = PrepareXML(vlanIds);

			// save to database
			Database.AllocatePackageVLANs(packageId, isDmz, xml);
		}

		public ResultObject AllocatePackageVLANs(int packageId, string groupName, bool allocateRandom, int vlansNumber, int[] vlanId, bool isDmz)
        {
            #region Check account and space statuses
            // create result object
            ResultObject res = new ResultObject();

			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsActive))
				return res;

			// check package
			if (!SecurityContext.CheckPackage(res, packageId, DemandPackage.IsActive))
				return res;
			#endregion

			// get total number of addresses requested
			if (!allocateRandom && vlanId != null)
				vlansNumber = vlanId.Length;

			if (vlansNumber <= 0)
			{
				res.IsSuccess = true;
				return res; // just exit
			}

			string quotaName;
			quotaName = isDmz ? Quotas.VPS2012_DMZ_VLANS_NUMBER : Quotas.VPS2012_PRIVATE_VLANS_NUMBER;








			// get maximum server IPs
			List<VLANInfo> vlans = ServerController.GetUnallottedVLANs(packageId, groupName);
			int maxAvailableVLANs = vlans.Count;

			if (maxAvailableVLANs == 0)
			{
				res.ErrorCodes.Add("VLANS_POOL_IS_EMPTY");
				return res;
			}

			// get hosting plan VLAN limits
			PackageContext cntx = PackageMetadataReader.GetPackageContext(packageId);
			int quotaAllocated = cntx.Quotas[quotaName].QuotaAllocatedValue;
			int quotaUsed = cntx.Quotas[quotaName].QuotaUsedValue;

			// check the maximum allowed number (only when quota is limited)
			if (quotaAllocated != -1 && vlansNumber > (quotaAllocated - quotaUsed))
			{
				res.ErrorCodes.Add("VLANS_QUOTA_LIMIT_REACHED");
				return res;
			}

			// check if requested more than available
			if (maxAvailableVLANs != -1 &&
				 (vlansNumber > maxAvailableVLANs))
				vlansNumber = maxAvailableVLANs;

			res = TaskManager.StartResultTask<ResultObject>("VLAN", "ALLOCATE_PACKAGE_VLAN", packageId);

			try
			{
				if (allocateRandom)
				{
					int[] ids = new int[vlansNumber];
					for (int i = 0; i < vlansNumber; i++)
						ids[i] = vlans[i].VlanId;

					vlanId = ids;
				}

				// prepare XML document
				string xml = PrepareXML(vlanId);

                // save to database
                try
                {
                    Database.AllocatePackageVLANs(packageId, isDmz, xml);
                }
                catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
                {
                    TaskManager.CompleteResultTask(res, "VPS_CANNOT_ADD_VLANS_TO_DATABASE", ex);
                    return res;
                }
            }
            catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
            {
                TaskManager.CompleteResultTask(res, "VPS_ALLOCATE_PRIVATE_VLANS_GENERAL_ERROR", ex);
                return res;
            }

			TaskManager.CompleteResultTask();
			return res;
		}
		#endregion

		#region IP Addresses
		public List<IPAddressInfo> GetIPAddresses(IPAddressPool pool, int serverId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<IPAddressInfo>();
			return ObjectUtils.CreateListFromDataReader<IPAddressInfo>(
				Database.GetIPAddresses(SecurityContext.User.UserId, (int)pool, serverId));
		}

		public IPAddressesPaged GetIPAddressesPaged(IPAddressPool pool, int serverId,
			string filterColumn, string filterValue, string sortColumn, int startRow, int maximumRows)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new IPAddressesPaged();
			IPAddressesPaged result = new IPAddressesPaged();

			// get reader
			IDataReader reader = Database.GetIPAddressesPaged(SecurityContext.User.UserId, (int)pool, serverId, filterColumn, filterValue, sortColumn, startRow, maximumRows);

			// number of items = first data reader
			reader.Read();
			result.Count = (int)reader[0];

			// items = second data reader
			reader.NextResult();
			result.Items = ObjectUtils.CreateListFromDataReader<IPAddressInfo>(reader).ToArray();

			return result;
		}

		public IPAddressInfo GetIPAddress(int addressId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return ObjectUtils.FillObjectFromDataReader<IPAddressInfo>(
				Database.GetIPAddress(addressId));
		}

		public string GetExternalIPAddress(int addressId)
		{
			IPAddressInfo ip = GetIPAddress(addressId);
			return (ip != null ? ip.ExternalIP : null);
		}

		public IntResult AddIPAddress(IPAddressPool pool, int serverId,
			string externalIP, string internalIP, string subnetMask, string defaultGateway, string comments, int VLAN)
		{
			IntResult res = new IntResult();

			#region Check account statuses
			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsAdmin | DemandAccount.IsActive))
				return res;
			#endregion

			// start task
			res = TaskManager.StartResultTask<IntResult>("IP_ADDRESS", "ADD", externalIP);

			TaskManager.WriteParameter("IP Address", externalIP);
			TaskManager.WriteParameter("NAT Address", internalIP);

			try
			{
				res.Value = Database.AddIPAddress((int)pool, serverId, externalIP, internalIP,
											subnetMask, defaultGateway, comments, VLAN);

			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "IP_ADDRESS_ADD_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public ResultObject AddIPAddressesRange(IPAddressPool pool, int serverId,
			string externalIP, string endIP, string internalIP, string subnetMask, string defaultGateway, string comments, int VLAN)
		{
			const int MaxSubnet = 512; // TODO bigger max subnet?

			ResultObject res = new ResultObject();

			#region Check account statuses
			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsAdmin | DemandAccount.IsActive))
				return res;
			#endregion

			// start task
			res = TaskManager.StartResultTask<ResultObject>("IP_ADDRESS", "ADD_RANGE", externalIP);

			TaskManager.WriteParameter("IP Address", externalIP);
			TaskManager.WriteParameter("End IP Address", endIP);
			TaskManager.WriteParameter("NAT Address", internalIP);

			try
			{
				if (externalIP == endIP)
				{
					// add single IP and exit
					AddIPAddress(pool, serverId, externalIP, internalIP, subnetMask, defaultGateway, comments, VLAN);
					TaskManager.CompleteResultTask();
					return res;
				}

				if (pool == IPAddressPool.PhoneNumbers)
				{
					string phoneFormat = "D" + Math.Max(externalIP.Length, endIP.Length);

					UInt64 start = UInt64.Parse(externalIP);
					UInt64 end = UInt64.Parse(endIP);

					if (end < start) { UInt64 temp = start; start = end; end = temp; }

					const UInt64 maxPhones = 1000; // TODO max?

					end = Math.Min(end, start + maxPhones);

					for (UInt64 number = start; number <= end; number++)
						Database.AddIPAddress((int)pool, serverId, number.ToString(phoneFormat), "", subnetMask, defaultGateway, comments, VLAN);
				}

				else
				{
					var startExternalIP = IPAddress.Parse(externalIP);
					var startInternalIP = IPAddress.Parse(internalIP);
					var endExternalIP = IPAddress.Parse(endIP);

					// handle CIDR notation IP/Subnet addresses
					if (startExternalIP.IsSubnet && endExternalIP == null)
					{
						endExternalIP = startExternalIP.LastSubnetIP;
						startExternalIP = startExternalIP.FirstSubnetIP;
					}

					if (startExternalIP.V6 != startInternalIP.V6 && (startExternalIP.V6 != endExternalIP.V6 && endExternalIP != null)) throw new NotSupportedException("All IP addresses must be either V4 or V6.");

					int i = 0;
					long step = ((endExternalIP - startExternalIP) > 0) ? 1 : -1;

					while (true)
					{
						if (i > MaxSubnet)
							break;

						// add IP address
						Database.AddIPAddress((int)pool, serverId, startExternalIP.ToString(), startInternalIP.ToString(), subnetMask, defaultGateway, comments, VLAN);

						if (startExternalIP == endExternalIP)
							break;

						i++;

						startExternalIP += step;

						if (startInternalIP != 0)
							startInternalIP += step;
					}
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "IP_ADDRESS_ADD_RANGE_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public ResultObject UpdateIPAddress(int addressId, IPAddressPool pool, int serverId,
			string externalIP, string internalIP, string subnetMask, string defaultGateway, string comments, int VLAN)
		{
			ResultObject res = new ResultObject();

			#region Check account statuses
			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsAdmin | DemandAccount.IsActive))
				return res;
			#endregion

			// start task
			res = TaskManager.StartResultTask<ResultObject>("IP_ADDRESS", "UPDATE");

			try
			{
				Database.UpdateIPAddress(addressId, (int)pool, serverId, externalIP, internalIP, subnetMask, defaultGateway, comments, VLAN);
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "IP_ADDRESS_UPDATE_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public ResultObject UpdateIPAddresses(int[] addresses, IPAddressPool pool, int serverId,
			string subnetMask, string defaultGateway, string comments, int VLAN)
		{
			ResultObject res = new ResultObject();

			#region Check account statuses
			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsAdmin | DemandAccount.IsActive))
				return res;
			#endregion

			// start task
			res = TaskManager.StartResultTask<ResultObject>("IP_ADDRESS", "UPDATE_RANGE");

			try
			{
				string xmlIds = PrepareXML(addresses);
				Database.UpdateIPAddresses(xmlIds, (int)pool, serverId, subnetMask, defaultGateway, comments, VLAN);
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "IP_ADDRESSES_UPDATE_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public ResultObject DeleteIPAddresses(int[] addresses)
		{
			ResultObject res = new ResultObject();

			#region Check account statuses
			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsAdmin | DemandAccount.IsActive))
				return res;
			#endregion

			// start task
			res = TaskManager.StartResultTask<ResultObject>("IP_ADDRESS", "DELETE_RANGE");

			try
			{
				foreach (ResultObject addrRes in addresses
					.Select(DeleteIPAddress)
					.Where(addrRes => !addrRes.IsSuccess && addrRes.ErrorCodes.Count > 0))
				{
					res.ErrorCodes.AddRange(addrRes.ErrorCodes);
					res.IsSuccess = false;
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "IP_ADDRESS_DELETE_RANGE_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public ResultObject DeleteIPAddress(int addressId)
		{
			ResultObject res = new ResultObject();

			#region Check account statuses
			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsAdmin | DemandAccount.IsActive))
				return res;
			#endregion

			// start task
			res = TaskManager.StartResultTask<ResultObject>("IP_ADDRESS", "DELETE");

			try
			{
				int result = Database.DeleteIPAddress(addressId);
				if (result == -1)
				{
					TaskManager.CompleteResultTask(res, "ERROR_IP_USED_IN_NAME_SERVER");
					return res;
				}
				else if (result == -2)
				{
					TaskManager.CompleteResultTask(res, "ERROR_IP_USED_BY_PACKAGE_ITEM");
					return res;
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, "IP_ADDRESS_DELETE_ERROR", ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}
		#endregion

		#region Package IP Addresses
		public PackageIPAddressesPaged GetPackageIPAddresses(int packageId, int orgId, IPAddressPool pool,
			string filterColumn, string filterValue, string sortColumn, int startRow, int maximumRows, bool recursive)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new PackageIPAddressesPaged();
			PackageIPAddressesPaged result = new PackageIPAddressesPaged();

			// get reader
			IDataReader reader = Database.GetPackageIPAddresses(packageId, orgId, (int)pool, filterColumn, filterValue, sortColumn, startRow, maximumRows, recursive);

			// number of items = first data reader
			reader.Read();
			result.Count = (int)reader[0];

			// items = second data reader
			reader.NextResult();
			result.Items = ObjectUtils.CreateListFromDataReader<PackageIPAddress>(reader).ToArray();

			return result;
		}

		public int GetPackageIPAddressesCount(int packageId, int orgId, IPAddressPool pool)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return 0;
			return Database.GetPackageIPAddressesCount(packageId, orgId, (int)pool);
		}

		public List<IPAddressInfo> GetUnallottedIPAddresses(int packageId, string groupName, IPAddressPool pool)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<IPAddressInfo>();

			int serviceId = 0;
			bool servicebyid = int.TryParse(groupName, out serviceId);
			if (!servicebyid) // get service ID
				serviceId = PackageMetadataReader.GetPackageServiceId(packageId, groupName);


			// get unallotted addresses
			return ObjectUtils.CreateListFromDataReader<IPAddressInfo>(
				Database.GetUnallottedIPAddresses(packageId, serviceId, (int)pool));
		}

		public List<PackageIPAddress> GetPackageUnassignedIPAddresses(int packageId, int orgId, IPAddressPool pool)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<PackageIPAddress>();
			return ObjectUtils.CreateListFromDataReader<PackageIPAddress>(
				Database.GetPackageUnassignedIPAddresses(SecurityContext.User.UserId, packageId, orgId, (int)pool));
		}

		public List<PackageIPAddress> GetPackageUnassignedIPAddresses(int packageId, IPAddressPool pool)
		{
			return GetPackageUnassignedIPAddresses(packageId, 0, pool);
		}

		public void AllocatePackageIPAddresses(int packageId, int[] addressId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return;
			// prepare XML document
			string xml = PrepareXML(addressId);

			// save to database
			Database.AllocatePackageIPAddresses(packageId, 0, xml);
		}

		public ResultObject AllocatePackageIPAddresses(int packageId, int orgId, string groupName, IPAddressPool pool, bool allocateRandom, int addressesNumber, int[] addressId)
		{
			#region Check account and space statuses
			// create result object
			ResultObject res = new ResultObject();

			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsActive))
				return res;

			// check package
			if (!SecurityContext.CheckPackage(res, packageId, DemandPackage.IsActive))
				return res;
			#endregion

			// get total number of addresses requested
			if (!allocateRandom && addressId != null)
				addressesNumber = addressId.Length;

			if (addressesNumber <= 0)
			{
				res.IsSuccess = true;
				return res; // just exit
			}

			// check quotas
			string quotaName = GetIPAddressesQuotaByResourceGroup(groupName, pool);

			// get maximum server IPs
			List<IPAddressInfo> ips = ServerController.GetUnallottedIPAddresses(packageId, groupName, pool);
			int maxAvailableIPs = ips.Count;

			if (maxAvailableIPs == 0)
			{
				res.ErrorCodes.Add("IP_ADDRESSES_POOL_IS_EMPTY");
				return res;
			}

			// get hosting plan IP limits
			PackageContext cntx = PackageMetadataReader.GetPackageContext(packageId);
			int quotaAllocated = cntx.Quotas[quotaName].QuotaAllocatedValue;
			int quotaUsed = cntx.Quotas[quotaName].QuotaUsedValue;

			if (pool == IPAddressPool.PhoneNumbers)
				quotaUsed = ServerController.GetPackageIPAddressesCount(packageId, orgId, pool);

			// check the maximum allowed number (only when quota is limited)
			if (quotaAllocated != -1 && addressesNumber > (quotaAllocated - quotaUsed))
			{
				res.ErrorCodes.Add("IP_ADDRESSES_QUOTA_LIMIT_REACHED");
				return res;
			}

			// check if requested more than available
			if (maxAvailableIPs != -1 &&
				(addressesNumber > maxAvailableIPs))
			{
				res.ErrorCodes.Add("IP_ADDRESSES_POOL_IS_NOT_ENOUGH_IPS");
				return res;
				//addressesNumber = maxAvailableIPs; //it is not good to ignore problem
			}


			res = TaskManager.StartResultTask<ResultObject>("IP_ADDRESS", "ALLOCATE_PACKAGE_IP", packageId);

			try
			{
				if (allocateRandom)
				{
					int[] ids = new int[addressesNumber];
					for (int i = 0; i < addressesNumber; i++)
						ids[i] = ips[i].AddressId;

					addressId = ids;
				}

				// prepare XML document
				string xml = PrepareXML(addressId);

				// save to database
				try
				{
					Database.AllocatePackageIPAddresses(packageId, orgId, xml);
				}
				catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
				{
					TaskManager.CompleteResultTask(res, VirtualizationErrorCodes.CANNOT_ADD_IP_ADDRESSES_TO_DATABASE, ex);
					return res;
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, VirtualizationErrorCodes.ALLOCATE_EXTERNAL_ADDRESSES_GENERAL_ERROR, ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		public ResultObject AllocateMaximumPackageIPAddresses(int packageId, string groupName, IPAddressPool pool)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new ResultObject() { IsSuccess = false };
			// get maximum server IPs
			int maxAvailableIPs = GetUnallottedIPAddresses(packageId, groupName, pool).Count;

			// get quota name
			string quotaName = GetIPAddressesQuotaByResourceGroup(groupName, pool);

			// get hosting plan IPs
			int number = 0;

			PackageContext cntx = PackageMetadataReader.GetPackageContext(packageId);
			if (cntx.Quotas.TryGetValue(quotaName, out var quota))
			{
				number = quota.QuotaAllocatedValue;
				if (number == -1)
				{
					// unlimited
					if (number > maxAvailableIPs) // requested more than available
						number = maxAvailableIPs; // assign max available server IPs
				}
				else
				{
					// quota
					number = number - quota.QuotaUsedValue;
				}
			}

			// allocate
			return AllocatePackageIPAddresses(packageId, 0, groupName, pool,
				true, number, new int[0]);
		}

		public ResultObject AllocateMaximumPackageVLANs(int packageId, string groupName, bool isDmz)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new ResultObject() { IsSuccess = false };
			// get maximum server VLANs
			int maxAvailableVLANs = GetUnallottedVLANs(packageId, groupName).Count;

			// get hosting plan VLANs
			int number = 0;

			string quotaName;
			quotaName = isDmz ? Quotas.VPS2012_DMZ_VLANS_NUMBER : Quotas.VPS2012_PRIVATE_VLANS_NUMBER;

			PackageContext cntx = PackageMetadataReader.GetPackageContext(packageId);
			if (cntx.Quotas.TryGetValue(quotaName, out var quota))
			{
				number = quota.QuotaAllocatedValue == -1
					? (maxAvailableVLANs > 0
						? 1 // assign 1 VLAN or the entire free pool if unlimited. What is better???
						: 0)
					: quota.QuotaAllocatedValue - quota.QuotaUsedValue;
			}

			// allocate
			return AllocatePackageVLANs(packageId, groupName, true, number, new int[0], isDmz);
		}

		public ResultObject DeallocatePackageIPAddresses(int packageId, int[] addressId)
		{
			#region Check account and space statuses
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive);
			if (accountCheck < 0)
				return new ResultObject() { IsSuccess = false };

			// create result object
			ResultObject res = new ResultObject();

			// check account
			if (!SecurityContext.CheckAccount(res, DemandAccount.NotDemo | DemandAccount.IsActive))
				return res;

			// check package
			if (!SecurityContext.CheckPackage(res, packageId, DemandPackage.IsActive))
				return res;
			#endregion

			res = TaskManager.StartResultTask<ResultObject>("IP_ADDRESS", "DEALLOCATE_PACKAGE_IP", packageId);

			try
			{
				foreach (int id in addressId)
				{
					Database.DeallocatePackageIPAddress(id);
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				TaskManager.CompleteResultTask(res, VirtualizationErrorCodes.CANNOT_DELLOCATE_EXTERNAL_ADDRESSES, ex);
				return res;
			}

			TaskManager.CompleteResultTask();
			return res;
		}

		#region Item IP Addresses
		public List<PackageIPAddress> GetItemIPAddresses(int itemId, IPAddressPool pool)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<PackageIPAddress>();

			ServiceProviderItem item = PackageMetadataReader.GetPackageItem(itemId);
			if (item == null)
				return new List<PackageIPAddress>();

			if (SecurityContext.CheckPackage(item.PackageId, DemandPackage.IsActive) < 0)
				return new List<PackageIPAddress>();

			return ObjectUtils.CreateListFromDataReader<PackageIPAddress>(
				Database.GetItemIPAddresses(SecurityContext.User.UserId, itemId, (int)pool));
		}

		public PackageIPAddress GetPackageIPAddress(int packageAddressId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;

			PackageIPAddress packageAddress = ObjectUtils.FillObjectFromDataReader<PackageIPAddress>(
				Database.GetPackageIPAddress(packageAddressId));

			if (packageAddress == null)
				return null;

			if (SecurityContext.CheckPackage(packageAddress.PackageId, DemandPackage.IsActive) < 0)
				return null;

			return packageAddress;
		}

		public int AddItemIPAddress(int itemId, int packageAddressId)
		{
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			ServiceProviderItem item = PackageMetadataReader.GetPackageItem(itemId);
			if (item == null)
				return -1;

			int packageCheck = SecurityContext.CheckPackage(item.PackageId, DemandPackage.IsActive);
			if (packageCheck < 0)
				return packageCheck;

			PackageIPAddress packageAddress = GetPackageIPAddress(packageAddressId);
			if (packageAddress == null)
				return -1;

			return Database.AddItemIPAddress(SecurityContext.User.UserId, itemId, packageAddressId);
		}

		public int SetItemPrimaryIPAddress(int itemId, int packageAddressId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo) < 0) return BusinessErrorCodes.ERROR_USER_ACCOUNT_NOT_ENOUGH_PERMISSIONS;
			if (SecurityContext.CheckAccount(DemandAccount.IsActive) < 0) return BusinessErrorCodes.ERROR_USER_ACCOUNT_NOT_ENOUGH_PERMISSIONS;
			if (SecurityContext.User == null) return BusinessErrorCodes.ERROR_USER_ACCOUNT_NOT_ENOUGH_PERMISSIONS;

			ServiceProviderItem item = PackageMetadataReader.GetPackageItem(itemId);
			if (item == null)
				return -1;

			int packageCheck = SecurityContext.CheckPackage(item.PackageId, DemandPackage.IsActive);
			if (packageCheck < 0)
				return packageCheck;

			PackageIPAddress packageAddress = GetPackageIPAddress(packageAddressId);
			if (packageAddress == null)
				return -1;

			return Database.SetItemPrimaryIPAddress(SecurityContext.User.UserId, itemId, packageAddressId);
		}

		public int DeleteItemIPAddress(int itemId, int packageAddressId)
		{
			var principal = System.Threading.Thread.CurrentPrincipal;
			if (principal == null || (!principal.IsInRole(SecurityContext.ROLE_RESELLER) && !principal.IsInRole(SecurityContext.ROLE_ADMINISTRATOR))) return -1;
			if (!SecurityContext.User.IsInRole(SecurityContext.ROLE_RESELLER) && !SecurityContext.User.IsInRole(SecurityContext.ROLE_ADMINISTRATOR)) return -1;
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive | DemandAccount.IsReseller);
			if (accountCheck < 0) return accountCheck;

			ServiceProviderItem item = PackageMetadataReader.GetPackageItem(itemId);
			if (item == null)
				return -1;

			int packageCheck = SecurityContext.CheckPackage(item.PackageId, DemandPackage.IsActive);
			if (packageCheck < 0)
				return packageCheck;

			PackageIPAddress packageAddress = GetPackageIPAddress(packageAddressId);
			if (packageAddress == null)
				return -1;

			return Database.DeleteItemIPAddress(SecurityContext.User.UserId, itemId, packageAddressId);
		}

		public int DeleteItemIPAddresses(int itemId)
		{
			var principal = System.Threading.Thread.CurrentPrincipal;
			if (principal == null || (!principal.IsInRole(SecurityContext.ROLE_RESELLER) && !principal.IsInRole(SecurityContext.ROLE_ADMINISTRATOR))) return -1;
			if (!SecurityContext.User.IsInRole(SecurityContext.ROLE_RESELLER) && !SecurityContext.User.IsInRole(SecurityContext.ROLE_ADMINISTRATOR)) return -1;
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive | DemandAccount.IsReseller);
			if (accountCheck < 0) return accountCheck;

			ServiceProviderItem item = PackageMetadataReader.GetPackageItem(itemId);
			if (item == null)
				return -1;

			int packageCheck = SecurityContext.CheckPackage(item.PackageId, DemandPackage.IsActive);
			if (packageCheck < 0)
				return packageCheck;

			return Database.DeleteItemIPAddresses(SecurityContext.User.UserId, itemId);
		}

		#endregion

		private string PrepareXML(int[] items)
		{
			XmlDocument doc = new XmlDocument();
			XmlNode root = doc.CreateElement("items");
			foreach (int item in items)
			{
				XmlNode node = doc.CreateElement("item");
				XmlAttribute attribute = doc.CreateAttribute("id");
				attribute.Value = item.ToString();
				node.Attributes.Append(attribute);
				root.AppendChild(node);
			}
			doc.AppendChild(root);
			return doc.InnerXml;
		}

		private string GetIPAddressesQuotaByResourceGroup(string groupName, IPAddressPool pool)
		{

			if (String.Compare(groupName, ResourceGroups.VPS, true) == 0)
			{
				return Quotas.VPS_EXTERNAL_IP_ADDRESSES_NUMBER;
			}
			else if (String.Compare(groupName, ResourceGroups.VPS2012, true) == 0)
			{
				return Quotas.VPS2012_EXTERNAL_IP_ADDRESSES_NUMBER;
			}
			else if (String.Compare(groupName, ResourceGroups.VPSForPC, true) == 0)
			{
				return Quotas.VPSForPC_EXTERNAL_IP_ADDRESSES_NUMBER;
			}
			else if (String.Compare(groupName, ResourceGroups.Proxmox, true) == 0)
			{
				return Quotas.PROXMOX_EXTERNAL_IP_ADDRESSES_NUMBER;
			}
			else
			{
				return Quotas.WEB_IP_ADDRESSES;
			}
		}
		#endregion

		#region Clusters
		public List<ClusterInfo> GetClusters()
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<ClusterInfo>();
			if (SecurityContext.User == null) return new List<ClusterInfo>();

			return ObjectUtils.CreateListFromDataReader<ClusterInfo>(
				Database.GetClusters(SecurityContext.User.UserId));
		}

		public int AddCluster(ClusterInfo cluster)
		{
			// check account
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo) < 0) return BusinessErrorCodes.ERROR_USER_ACCOUNT_NOT_ENOUGH_PERMISSIONS;
			if (SecurityContext.CheckAccount(DemandAccount.IsActive) < 0) return BusinessErrorCodes.ERROR_USER_ACCOUNT_NOT_ENOUGH_PERMISSIONS;
			if (SecurityContext.CheckAccount(DemandAccount.IsAdmin) < 0) return BusinessErrorCodes.ERROR_USER_ACCOUNT_NOT_ENOUGH_PERMISSIONS;
			if (SecurityContext.User == null) return BusinessErrorCodes.ERROR_USER_ACCOUNT_NOT_ENOUGH_PERMISSIONS;

			return Database.AddCluster(cluster.ClusterName);
		}

		public int DeleteCluster(int clusterId)
		{
			var principal = System.Threading.Thread.CurrentPrincipal;
			if (principal == null || !principal.IsInRole(SecurityContext.ROLE_ADMINISTRATOR)) return -1;
			if (!SecurityContext.User.IsInRole(SecurityContext.ROLE_ADMINISTRATOR)) return -1;
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive | DemandAccount.IsAdmin);
			if (accountCheck < 0)
				return accountCheck;

			if (!GetClusters().Any(cluster => cluster.ClusterId == clusterId))
				return -1;

			Database.DeleteCluster(clusterId);

			return 0;
		}
		#endregion

		#region Global DNS records
		public DataSet GetRawDnsRecordsByService(int serviceId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetDnsRecordsByService(SecurityContext.User.UserId, serviceId);
		}

		public DataSet GetRawDnsRecordsByServer(int serverId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetDnsRecordsByServer(SecurityContext.User.UserId, serverId);
		}

		public DataSet GetRawDnsRecordsByPackage(int packageId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetDnsRecordsByPackage(SecurityContext.User.UserId, packageId);
		}

		public DataSet GetRawDnsRecordsByGroup(int groupId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetDnsRecordsByGroup(groupId);
		}

		public DataSet GetRawDnsRecordsTotal(int packageId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			return Database.GetDnsRecordsTotal(SecurityContext.User.UserId, packageId);
		}

		public List<GlobalDnsRecord> GetDnsRecordsByService(int serviceId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<GlobalDnsRecord>();
			return ObjectUtils.CreateListFromDataSet<GlobalDnsRecord>(
				Database.GetDnsRecordsByService(SecurityContext.User.UserId, serviceId));
		}

		public List<GlobalDnsRecord> GetDnsRecordsByServer(int serverId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<GlobalDnsRecord>();
			return ObjectUtils.CreateListFromDataSet<GlobalDnsRecord>(
				Database.GetDnsRecordsByServer(SecurityContext.User.UserId, serverId));
		}

		public List<GlobalDnsRecord> GetDnsRecordsByPackage(int packageId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<GlobalDnsRecord>();
			return ObjectUtils.CreateListFromDataSet<GlobalDnsRecord>(
				Database.GetDnsRecordsByPackage(SecurityContext.User.UserId, packageId));
		}

		public List<GlobalDnsRecord> GetDnsRecordsByGroup(int groupId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<GlobalDnsRecord>();
			return ObjectUtils.CreateListFromDataSet<GlobalDnsRecord>(
				Database.GetDnsRecordsByGroup(groupId));
		}

		public List<GlobalDnsRecord> GetDnsRecordsTotal(int packageId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<GlobalDnsRecord>();
			return ObjectUtils.CreateListFromDataSet<GlobalDnsRecord>(
				GetRawDnsRecordsTotal(packageId));
		}

		public GlobalDnsRecord GetDnsRecord(int recordId)
		{
			return ObjectUtils.FillObjectFromDataReader<GlobalDnsRecord>(
				Database.GetDnsRecord(SecurityContext.User.UserId, recordId));
		}

		public int AddDnsRecord(GlobalDnsRecord record)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsReseller
				| DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			TaskManager.StartTask("GLOBAL_DNS", "ADD", record.RecordName);
			TaskManager.WriteParameter("Type", record.RecordType);
			TaskManager.WriteParameter("Data", record.RecordData);

			Database.AddDnsRecord(SecurityContext.User.UserId, record.ServiceId, record.ServerId, record.PackageId,
				record.RecordType, record.RecordName, record.RecordData, record.MxPriority,
				record.SrvPriority, record.SrvWeight, record.SrvPort, record.IpAddressId);

			TaskManager.CompleteTask();

			return 0;
		}

		public int UpdateDnsRecord(GlobalDnsRecord record)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsReseller
				| DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			TaskManager.StartTask("GLOBAL_DNS", "UPDATE", record.RecordName);
			TaskManager.WriteParameter("Type", record.RecordType);
			TaskManager.WriteParameter("Data", record.RecordData);

			Database.UpdateDnsRecord(SecurityContext.User.UserId, record.RecordId,
				record.RecordType, record.RecordName, record.RecordData, record.MxPriority,
				record.SrvPriority, record.SrvWeight, record.SrvPort, record.IpAddressId);

			TaskManager.CompleteTask();

			return 0;
		}

		public int DeleteDnsRecord(int recordId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsReseller
				| DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			GlobalDnsRecord record = GetDnsRecord(recordId);

			TaskManager.StartTask("GLOBAL_DNS", "DELETE", record.RecordName);
			TaskManager.WriteParameter("Type", record.RecordType);
			TaskManager.WriteParameter("Data", record.RecordData);

			Database.DeleteDnsRecord(SecurityContext.User.UserId, recordId);

			TaskManager.CompleteTask();

			return 0;
		}
		#endregion

		#region Domains

		public List<DnsRecordInfo> GetDomainDnsRecords(int domainId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<DnsRecordInfo>();
			var result = new List<DnsRecordInfo>();

			var records = ObjectUtils.CreateListFromDataReader<DnsRecordInfo>(Database.GetDomainAllDnsRecords(domainId));

			var activeDomain = records.OrderByDescending(x => x.Date).FirstOrDefault();

			if (activeDomain != null)
			{
				records = records.Where(x => x.DnsServer == activeDomain.DnsServer).ToList();
			}

			result.AddRange(records);

			return result;
		}


		public int CheckDomain(string domainName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return 0;
			int checkDomainResult = Database.CheckDomain(-10, domainName, false);

			if (checkDomainResult == -1)
				return BusinessErrorCodes.ERROR_DOMAIN_ALREADY_EXISTS;
			else if (checkDomainResult == -2)
				return BusinessErrorCodes.ERROR_RESTRICTED_DOMAIN;
			else
				return checkDomainResult;
		}

		public List<DomainInfo> GetDomains(int packageId, bool recursive)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<DomainInfo>();
			return ObjectUtils.CreateListFromDataSet<DomainInfo>(
				Database.GetDomains(SecurityContext.User.UserId, packageId, recursive));
		}

		public List<DomainInfo> GetDomains(int packageId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<DomainInfo>();
			return ObjectUtils.CreateListFromDataSet<DomainInfo>(
				Database.GetDomains(SecurityContext.User.UserId, packageId, true));
		}


		public List<DomainInfo> GetDomainsByZoneId(int zoneId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<DomainInfo>();
			return ObjectUtils.CreateListFromDataSet<DomainInfo>(
				Database.GetDomainsByZoneId(SecurityContext.User.UserId, zoneId));
		}

		public List<DomainInfo> GetDomainsByDomainItemId(int zoneId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<DomainInfo>();
			return ObjectUtils.CreateListFromDataSet<DomainInfo>(
				Database.GetDomainsByDomainItemId(SecurityContext.User.UserId, zoneId));
		}


		public List<DomainInfo> GetMyDomains(int packageId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<DomainInfo>();
			return ObjectUtils.CreateListFromDataSet<DomainInfo>(
				Database.GetDomains(SecurityContext.User.UserId, packageId, false));
		}

		public List<DomainInfo> GetResellerDomains(int packageId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new List<DomainInfo>();
			return ObjectUtils.CreateListFromDataSet<DomainInfo>(
				Database.GetResellerDomains(SecurityContext.User.UserId, packageId));
		}

		public DataSet GetDomainsPaged(int packageId, int serverId, bool recursive, string filterColumn, string filterValue,
			string sortColumn, int startRow, int maximumRows)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			DataSet ds = Database.GetDomainsPaged(SecurityContext.User.UserId,
				packageId, serverId, recursive, filterColumn, filterValue,
				sortColumn, startRow, maximumRows);

			return ds;
		}

		public DomainInfo GetDomain(int domainId, bool withLog = true)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			// get domain by ID
			DomainInfo domain = GetDomainItem(domainId);

			//get default TTL
			if (domainId > 0)
			{
				StringDictionary settings = GetServiceSettings(domain.ZoneServiceID);
				domain.RecordDefaultTTL = Convert.ToInt32(settings["RecordDefaultTTL"]);
				if (domain.RecordDefaultTTL == 0) domain.RecordDefaultTTL = 86400;
				domain.RecordMinimumTTL = Convert.ToInt32(settings["RecordMinimumTTL"]);
				if (domain.RecordMinimumTTL == 0) domain.RecordMinimumTTL = 3600;
				domain.MinimumTTL = Convert.ToInt32(settings["MinimumTTL"]);
			}

			// return
			return GetDomain(domain, withLog);
		}

		public DomainInfo GetDomain(string domainName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return ObjectUtils.FillObjectFromDataReader<DomainInfo>(
				Database.GetDomainByName(SecurityContext.User.UserId, domainName, false, false));
		}

		public DomainInfo GetDomain(string domainName, bool searchOnDomainPointer, bool isDomainPointer)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return GetDomainItem(domainName, searchOnDomainPointer, isDomainPointer);
		}


		private DomainInfo GetDomain(DomainInfo domain, bool withLog = true)
		{
			// check domain
			if (domain == null)
				return null;

			// get Preview Domain
			domain.PreviewDomainName = GetDomainAlias(domain.PackageId, domain.DomainName);
			DomainInfo previewDomain = GetDomainItem(domain.PreviewDomainName, true, false);
			if (previewDomain != null)
				domain.PreviewDomainId = previewDomain.DomainId;

			// Log Extension
			if (withLog)
				LogExtension.WriteObject(domain);

			return domain;
		}

		public DomainInfo GetDomainItem(int domainId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return ObjectUtils.FillObjectFromDataReader<DomainInfo>(
				Database.GetDomain(SecurityContext.User.UserId, domainId));
		}

		public DomainInfo GetDomainItem(string domainName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return GetDomainItem(domainName, false, false);
		}


		public DomainInfo GetDomainItem(string domainName, bool searchOnDomainPointer, bool isDomainPointer)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			return ObjectUtils.FillObjectFromDataReader<DomainInfo>(
				Database.GetDomainByName(SecurityContext.User.UserId, domainName, searchOnDomainPointer, isDomainPointer));
		}

		public string GetDomainAlias(int packageId, string domainName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			// load package settings
			PackageSettings packageSettings = PackageController.GetPackageSettings(packageId,
				PackageSettings.INSTANT_ALIAS);

			string previewDomain = packageSettings["PreviewDomain"];

			// add Preview Domain
			if (!String.IsNullOrEmpty(previewDomain))
			{
				previewDomain = domainName + "." + previewDomain;
			}
			return previewDomain;
		}

		public int AddDomainWithProvisioning(int packageId, string domainName, DomainType domainType,
			bool createWebSite, int pointWebSiteId, int pointMailDomainId, bool createDnsZone, bool createPreviewDomain, bool allowSubDomains, string hostName)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			if (domainType == DomainType.Domain)
			{
				PackageContext cntx = PackageMetadataReader.GetPackageContext(packageId);
				if (!cntx.Quotas[Quotas.OS_NOTALLOWTENANTCREATEDOMAINS].QuotaExhausted)
				{
					accountCheck = SecurityContext.CheckAccount(DemandAccount.IsAdmin);
					if (accountCheck < 0) return accountCheck;
				}
			}

			// check package
			int packageCheck = SecurityContext.CheckPackage(packageId, DemandPackage.IsActive);
			if (packageCheck < 0) return packageCheck;

			// set flags
			bool isSubDomain = (domainType == DomainType.SubDomain || domainType == DomainType.ProviderSubDomain);
			bool isDomainPointer = (domainType == DomainType.DomainPointer);

			// check services
			bool dnsEnabled = (PackageMetadataReader.GetPackageServiceId(packageId, ResourceGroups.Dns) > 0);
			bool webEnabled = (PackageMetadataReader.GetPackageServiceId(packageId, ResourceGroups.Web) > 0);
			bool mailEnabled = (PackageMetadataReader.GetPackageServiceId(packageId, ResourceGroups.Mail) > 0);

			// add main domain
			int domainId = AddDomainInternal(packageId, domainName, createDnsZone && dnsEnabled, isSubDomain, false, isDomainPointer, allowSubDomains);
			if (domainId < 0)
				return domainId;

			DomainInfo domain = ServerController.GetDomain(domainId);
			if (domain != null)
			{
				if (domain.ZoneItemId != 0)
				{
					AddAllServiceDNS(domain);
				}

				UpdateDomainWhoisData(domain);
			}

			// create web site if requested
			int webSiteId = 0;
			if (webEnabled && createWebSite)
			{
				webSiteId = WebServerController.AddWebSite(packageId, hostName, domainId, 0, createPreviewDomain, false);

				if (webSiteId < 0)
				{
					// return
					return webSiteId;
				}
			}

			// add web site pointer
			if (webEnabled && pointWebSiteId > 0)
			{
				WebServerController.AddWebSitePointer(pointWebSiteId, hostName, domainId, true, false, false);
			}

			// add mail domain pointer
			if (mailEnabled && pointMailDomainId > 0)
			{
				MailServerController.AddMailDomainPointer(pointMailDomainId, domainId);
			}

			// add Preview Domain
			createPreviewDomain &= (domainType != DomainType.DomainPointer);
			if (createPreviewDomain)
			{
				// check if Preview Domain is configured
				string domainAlias = GetDomainAlias(packageId, domainName);

				// add Preview Domain if required
				if (!String.IsNullOrEmpty(domainAlias))
				{
					// add alias
					CreateDomainPreviewDomain(hostName, domainId);
				}
			}

			return domainId;
		}

		public int AddDomain(DomainInfo domain)
		{
			return AddDomain(domain, false, false);
		}

		public int AddDomain(DomainInfo domain, bool createPreviewDomain, bool createZone)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			// check package
			int packageCheck = SecurityContext.CheckPackage(domain.PackageId, DemandPackage.IsActive);
			if (packageCheck < 0) return packageCheck;

			// add main domain
			int domainId = AddDomainInternal(domain.PackageId, domain.DomainName, createZone,
				domain.IsSubDomain, createPreviewDomain, domain.IsDomainPointer, false);

			/*
            if (domainId < 0)
                return domainId;

            // add Preview Domain if required
            string domainAlias = GetDomainAlias(domain.PackageId, domain.DomainName);
            if (createPreviewDomain && !String.IsNullOrEmpty(domainAlias))
            {
                AddDomainInternal(domain.PackageId, domainAlias, true, false, true, false, false);
            }
            */

			return domainId;
		}

		private int AddDomainInternal(int packageId, string domainName,
			bool createDnsZone, bool isSubDomain, bool isPreviewDomain, bool isDomainPointer, bool allowSubDomains)
		{
			// check quota
			if (!isPreviewDomain)
			{
				if (isSubDomain)
				{
					// sub-domain
					if (PackageMetadataReader.GetPackageQuota(packageId, Quotas.OS_SUBDOMAINS).QuotaExhausted)
						return BusinessErrorCodes.ERROR_SUBDOMAIN_QUOTA_LIMIT;
				}
				else if (isDomainPointer)
				{
					// domain pointer
					//if (PackageMetadataReader.GetPackageQuota(packageId, Quotas.OS_DOMAINPOINTERS).QuotaExhausted)
					//    return BusinessErrorCodes.ERROR_DOMAIN_QUOTA_LIMIT;
				}
				else
				{
					// top-level domain
					if (PackageMetadataReader.GetPackageQuota(packageId, Quotas.OS_DOMAINS).QuotaExhausted)
						return BusinessErrorCodes.ERROR_DOMAIN_QUOTA_LIMIT;
				}
			}

			// check if the domain already exists
			int checkResult = Database.CheckDomain(packageId, domainName, isDomainPointer);

			if (checkResult < 0)
			{
				if (checkResult == -1)
					return BusinessErrorCodes.ERROR_DOMAIN_ALREADY_EXISTS;
				else if (checkResult == -2)
					return BusinessErrorCodes.ERROR_RESTRICTED_DOMAIN;
				else
					return checkResult;
			}

			//        if (domainName.ToLower().StartsWith("www."))
			//            return BusinessErrorCodes.ERROR_DOMAIN_STARTS_WWW;

			// place log record
			TaskManager.StartTask("DOMAIN", "ADD", domainName, 0, packageId, new BackgroundTaskParameter("CreateZone", createDnsZone));

			// Log Extension
			LogExtension.WriteVariables(new { domainName, createDnsZone, isSubDomain, isPreviewDomain, isDomainPointer, allowSubDomains });

			// create DNS zone
			int zoneItemId = 0;
			if (createDnsZone)
			{
				try
				{
					// add DNS zone
					int serviceId = PackageMetadataReader.GetPackageServiceId(packageId, ResourceGroups.Dns);
					if (serviceId > 0)
					{
						zoneItemId = DnsServerController.AddZone(packageId, serviceId, domainName, true, isPreviewDomain);
					}

					if (zoneItemId < 0)
					{
						TaskManager.CompleteTask();
						return zoneItemId;
					}
				}
				catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
				{
					throw TaskManager.WriteError(ex);
				}
			}

			int itemId = Database.AddDomain(SecurityContext.User.UserId,
				packageId, zoneItemId, domainName, allowSubDomains, 0, 0, isSubDomain, isPreviewDomain, isDomainPointer);

			TaskManager.ItemId = itemId;

			TaskManager.CompleteTask();

			return itemId;
		}

		public int AddDomainItem(DomainInfo domain)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return 0;
			return Database.AddDomain(SecurityContext.User.UserId,
				domain.PackageId, domain.ZoneItemId, domain.DomainName, domain.HostingAllowed,
				domain.WebSiteId, domain.MailDomainId, domain.IsSubDomain, domain.IsPreviewDomain, domain.IsDomainPointer);
		}

		public void AddServiceDNSRecords(int packageId, string groupName, DomainInfo domain, string serviceIP)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return;
			AddServiceDNSRecords(packageId, groupName, domain, serviceIP, false);
		}

		public void AddServiceDNSRecords(int packageId, string groupName, DomainInfo domain, string serviceIP, bool wildcardOnly)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return;
			int serviceId = PackageMetadataReader.GetPackageServiceId(packageId, groupName);
			if (serviceId > 0)
			{
				List<DnsRecord> tmpZoneRecords = new List<DnsRecord>();
				List<GlobalDnsRecord> dnsRecords = ServerController.GetDnsRecordsByService(serviceId);

				if (wildcardOnly)
				{
					dnsRecords = dnsRecords
						.Where(d => d.RecordName == "*" || d.RecordName == "@")
						.ToList();
				}

				DnsZone zone = (DnsZone)PackageMetadataReader.GetPackageItem(domain.ZoneItemId);
				tmpZoneRecords.AddRange(DnsServerController.BuildDnsResourceRecords(dnsRecords, "", domain.ZoneName, serviceIP));

				try
				{
					DNSServer dns = new DNSServer();
					ServiceProviderProxy.Init(dns, zone.ServiceId);

					DnsRecord[] domainRecords = dns.GetZoneRecords(domain.DomainName);

					List<DnsRecord> zoneRecords = tmpZoneRecords
						.Where(record => !RecordDoesExist(record, domainRecords))
						.ToList();


					// add new resource records
					dns.AddZoneRecords(zone.Name, zoneRecords.ToArray());
				}
				catch (Exception ex1) when (!(ex1 is OutOfMemoryException) && !(ex1 is StackOverflowException) && !(ex1 is AccessViolationException))
				{
					TaskManager.WriteError(ex1, "Error updating DNS records");
				}
			}
		}



		public void RemoveServiceDNSRecords(int packageId, string groupName, DomainInfo domain, string serviceIP, bool wildcardOnly)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return;
			int serviceId = PackageMetadataReader.GetPackageServiceId(packageId, groupName);
			if (serviceId > 0)
			{
				List<DnsRecord> zoneRecords = new List<DnsRecord>();
				List<GlobalDnsRecord> dnsRecords = ServerController.GetDnsRecordsByService(serviceId);
				if (wildcardOnly)
				{
					dnsRecords = dnsRecords
						.Where(d => d.RecordName == "*" || d.RecordName == "@")
						.ToList();
				}

				DnsZone zone = (DnsZone)PackageMetadataReader.GetPackageItem(domain.ZoneItemId);
				zoneRecords.AddRange(DnsServerController.BuildDnsResourceRecords(dnsRecords, "", domain.ZoneName, serviceIP));

				try
				{
					DNSServer dns = new DNSServer();
					ServiceProviderProxy.Init(dns, zone.ServiceId);

					// add new resource records
					dns.DeleteZoneRecords(zone.Name, zoneRecords.ToArray());
				}
				catch (Exception ex1) when (!(ex1 is OutOfMemoryException) && !(ex1 is StackOverflowException) && !(ex1 is AccessViolationException))
				{
					TaskManager.WriteError(ex1, "Error updating DNS records");
				}
			}
		}


		private bool RecordDoesExist(DnsRecord record, DnsRecord[] domainRecords)
		{
			return domainRecords.Any(d =>
				record.RecordName.ToLower() == d.RecordName.ToLower() &&
				record.RecordType == d.RecordType);
		}


		public int UpdateDomain(DomainInfo domain)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo);
			if (accountCheck < 0) return accountCheck;

			// place log record
			DomainInfo origDomain = GetDomain(domain.DomainId);
			TaskManager.StartTask("DOMAIN", "UPDATE", origDomain.DomainName, domain.DomainId);

			try
			{
				Database.UpdateDomain(SecurityContext.User.UserId,
					domain.DomainId, domain.ZoneItemId, domain.HostingAllowed, domain.WebSiteId,
					domain.MailDomainId, domain.DomainItemId);

				return 0;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw TaskManager.WriteError(ex);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public int DetachDomain(int domainId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsAdmin);
			if (accountCheck < 0) return accountCheck;

			// load domain
			DomainInfo domain = GetDomain(domainId);
			if (domain == null)
				return 0;

			// place log record
			TaskManager.StartTask("DOMAIN", "DETACH", domain.DomainName, domain.DomainId);

			try
			{
				// check if domain can be deleted
				if (domain.WebSiteId > 0)
				{
					TaskManager.WriteError("Domain points to the existing web site");
					return BusinessErrorCodes.ERROR_DOMAIN_POINTS_TO_WEB_SITE;
				}

				if (domain.MailDomainId > 0)
				{
					TaskManager.WriteError("Domain points to the existing mail domain");
					return BusinessErrorCodes.ERROR_DOMAIN_POINTS_TO_MAIL_DOMAIN;
				}

				if (Database.ExchangeOrganizationDomainExists(domain.DomainId))
				{
					TaskManager.WriteError("Domain points to the existing organization domain");
					return BusinessErrorCodes.ERROR_ORGANIZATION_DOMAIN_IS_IN_USE;
				}


				List<DomainInfo> domains = GetDomainsByDomainItemId(domain.DomainId);
				if (domains.Any(d => d.WebSiteId > 0))
				{
					TaskManager.WriteError("Domain points to the existing web site");
					return BusinessErrorCodes.ERROR_DOMAIN_POINTS_TO_WEB_SITE;
				}

				// F-041: metadata-only detach — remove the panel domain row only.
				// The DNS zone items (and the provider-side zone), mail domain, web
				// site and organization domain are left intact. The full delete path
				// (DeleteDomain, detail-page Delete button) still removes the zone.

				// delete domain
				Database.DeleteDomain(SecurityContext.User.UserId, domainId);

				return 0;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw TaskManager.WriteError(ex);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public int DeleteDomain(int domainId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo);
			if (accountCheck < 0) return accountCheck;

			// load domain
			DomainInfo domain = GetDomain(domainId);
			if (domain == null)
				return 0;

			if (!(domain.IsDomainPointer || domain.IsSubDomain || domain.IsPreviewDomain))
			{
				PackageContext cntx = PackageMetadataReader.GetPackageContext(domain.PackageId);
				if (!cntx.Quotas[Quotas.OS_NOTALLOWTENANTDELETEDOMAINS].QuotaExhausted)
				{
					accountCheck = SecurityContext.CheckAccount(DemandAccount.IsAdmin);
					if (accountCheck < 0) return accountCheck;
				}
			}

			// place log record
			TaskManager.StartTask("DOMAIN", "DELETE", domain.DomainName, domain.DomainId);

			try
			{
				// check if domain can be deleted
				if (domain.WebSiteId > 0)
				{
					TaskManager.WriteError("Domain points to the existing web site");
					return BusinessErrorCodes.ERROR_DOMAIN_POINTS_TO_WEB_SITE;
				}

				if (domain.MailDomainId > 0)
				{
					TaskManager.WriteError("Domain points to the existing mail domain");
					return BusinessErrorCodes.ERROR_DOMAIN_POINTS_TO_MAIL_DOMAIN;
				}

				if (Database.ExchangeOrganizationDomainExists(domain.DomainId))
				{
					TaskManager.WriteError("Domain points to the existing organization domain");
					return BusinessErrorCodes.ERROR_ORGANIZATION_DOMAIN_IS_IN_USE;
				}


				if (!domain.IsDomainPointer)
				{
					List<DomainInfo> domains = GetDomainsByDomainItemId(domain.DomainId);
					if (domains.Any(d => d.WebSiteId > 0))
					{
						TaskManager.WriteError("Domain points to the existing web site");
						return BusinessErrorCodes.ERROR_DOMAIN_POINTS_TO_WEB_SITE;
					}
				}


				// delete Preview Domain
				if (domain.PreviewDomainId > 0)
				{
					int res = DeleteDomainPreviewDomain(domainId);
					if (res < 0)
						return res;
				}

				// delete zone if required
				if (!domain.IsDomainPointer)
					DnsServerController.DeleteZone(domain.ZoneItemId);

				// delete domain
				Database.DeleteDomain(SecurityContext.User.UserId, domainId);

				return 0;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw TaskManager.WriteError(ex);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public int DisableDomainDns(int domainId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo);
			if (accountCheck < 0) return accountCheck;

			// load domain
			DomainInfo domain = GetDomain(domainId);

			// check if already disabled
			if (domain.ZoneItemId == 0)
				return 0;

			// place log record
			TaskManager.StartTask("DOMAIN", "DISABLE_DNS", domain.DomainName, domain.DomainId);

			try
			{
				// delete Preview Domain
				int aliasResult = DeleteDomainPreviewDomain(domainId);
				if (aliasResult < 0)
					return aliasResult;

				// delete zone if required
				if (domain.ZoneItemId > 0)
				{
					// delete zone
					DnsServerController.DeleteZone(domain.ZoneItemId);

					// update domain item
					domain.ZoneItemId = 0;
					UpdateDomain(domain);
				}

				return 0;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw TaskManager.WriteError(ex);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public int EnableDomainDns(int domainId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo);
			if (accountCheck < 0) return accountCheck;

			// load domain
			DomainInfo domain = GetDomain(domainId);

			// check if already enabled
			if (domain.ZoneItemId > 0)
				return 0;

			// place log record
			TaskManager.StartTask("DOMAIN", "ENABLE_DNS", domain.DomainName, domain.DomainId);

			try
			{
				// create DNS zone
				int serviceId = PackageMetadataReader.GetPackageServiceId(domain.PackageId, ResourceGroups.Dns);
				if (serviceId > 0)
				{
					// add zone
					int zoneItemId = DnsServerController.AddZone(domain.PackageId, serviceId, domain.DomainName);

					// check results
					if (zoneItemId < 0)
					{
						TaskManager.CompleteTask();
						return zoneItemId;
					}

					// update domain
					domain.ZoneItemId = zoneItemId;
					UpdateDomain(domain);

					domain = GetDomain(domainId);

					AddAllServiceDNS(domain);
				}

				// add web site DNS records
				int res = AddWebSiteZoneRecords("", domainId);
				if (res < 0)
					return res;

				return 0;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw TaskManager.WriteError(ex);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		private void AddAllServiceDNS(DomainInfo domain)
		{
			PackageContext cntx = PackageMetadataReader.GetPackageContext(domain.PackageId);
			if (cntx != null)
			{
				// fill dictionaries
				foreach (HostingPlanGroupInfo group in cntx.GroupsArray)
				{
					try
					{
						bool bFound = false;
						switch (group.GroupName)
						{
							case ResourceGroups.Dns:
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.Ftp, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MsSql2000, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MsSql2005, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MsSql2008, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MsSql2012, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MsSql2014, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MsSql2016, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MsSql2017, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MsSql2019, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MsSql2022, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MsSql2025, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MySql4, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MySql5, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MySql8, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MySql9, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.MariaDB, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.Statistics, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.VPS, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.VPS2012, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.VPSForPC, domain, "");
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.Dns, domain, "");
								break;
							case ResourceGroups.Os:
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.Os, domain, "");
								break;
							case ResourceGroups.RDS:
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.RDS, domain, "");
								break;
							case ResourceGroups.HostedOrganizations:
								ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.HostedOrganizations, domain, "");
								break;
							case ResourceGroups.Mail:
								List<DomainInfo> myDomains = ServerController.GetMyDomains(domain.PackageId);
								bFound = myDomains.Any(mailDomain => mailDomain.MailDomainId != 0 &&
									string.Equals(domain.DomainName, mailDomain.DomainName, StringComparison.OrdinalIgnoreCase));
								if (bFound) ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.Mail, domain, "");
								break;
							case ResourceGroups.Exchange:
								List<Organization> orgs = OrganizationController.GetOrganizations(domain.PackageId, false);
								bFound = orgs.Any(o => OrganizationController.GetOrganizationDomains(o.Id)
									.Any(name => string.Equals(domain.DomainName, name.DomainName, StringComparison.OrdinalIgnoreCase)));
								if (bFound)
								{
									ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.Exchange, domain, "");
									ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.BlackBerry, domain, "");
									ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.OCS, domain, "");
								}
								break;
							case ResourceGroups.Web:
								List<WebSite> sites = WebServerController.GetWebSites(domain.PackageId, false);
								foreach (WebSite w in sites)
								{
									if ((w.SiteId.ToLower().Replace("." + domain.DomainName.ToLower(), "").IndexOf('.') == -1) ||
										 (w.SiteId.ToLower() == domain.DomainName.ToLower()))
									{
										WebServerController.AddWebSitePointer(w.Id,
																							 (w.SiteId.ToLower() == domain.DomainName.ToLower()) ? "" : w.SiteId.ToLower().Replace("." + domain.DomainName.ToLower(), ""),
																							 domain.DomainId, false, true, true);
									}

									List<DomainInfo> pointers = WebServerController.GetWebSitePointers(w.Id);
									foreach (DomainInfo pointer in pointers.Where(pointer =>
										(pointer.DomainName.ToLower().Replace("." + domain.DomainName.ToLower(), "").IndexOf('.') == -1) ||
										(pointer.DomainName.ToLower() == domain.DomainName.ToLower())))
									{
										string relativeHostName = pointer.DomainName.ToLower() == domain.DomainName.ToLower()
											? ""
											: pointer.DomainName.ToLower().Replace("." + domain.DomainName.ToLower(), "");

										WebServerController.AddWebSitePointer(w.Id,
											relativeHostName,
											domain.DomainId, false, true, true);
									}
								}

								if (sites.Count == 1)
								{
									// load site item
									IPAddressInfo ip = ServerController.GetIPAddress(sites[0].SiteIPAddressId);

									string serviceIp = (ip != null) ? ip.ExternalIP : null;

									if (string.IsNullOrEmpty(serviceIp))
									{
										StringDictionary settings = ServerController.GetServiceSettings(sites[0].ServiceId);
										if (settings["PublicSharedIP"] != null)
											serviceIp = settings["PublicSharedIP"].ToString();
									}

									ServerController.AddServiceDNSRecords(domain.PackageId, ResourceGroups.Web, domain, serviceIp, true);
								}

								break;
						}
					}
					catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
					{
						TaskManager.WriteError(ex);
					}
				}
			}
		}

		private int AddWebSiteZoneRecords(string hostName, int domainId)
		{
			// load domain
			DomainInfo domain = GetDomainItem(domainId);
			if (domain == null)
				return 0;

			int res = 0;
			if (domain.WebSiteId > 0)
				res = WebServerController.AddWebSitePointer(domain.WebSiteId, hostName, domainId, false);

			return res;
		}

		public int CreateDomainPreviewDomain(string hostName, int domainId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo);
			if (accountCheck < 0) return accountCheck;

			// load domain
			DomainInfo domain = GetDomain(domainId);

			if (String.IsNullOrEmpty(domain.PreviewDomainName))
				return BusinessErrorCodes.ERROR_INSTANT_ALIAS_IS_NOT_CONFIGURED;

			// place log record
			TaskManager.StartTask("DOMAIN", "CREATE_INSTANT_ALIAS", domain.DomainName, domain.DomainId);

			try
			{
				// check if it already exists
				DomainInfo previewDomain = GetDomainItem(domain.PreviewDomainName);
				int previewDomainId = 0;
				if (previewDomain == null)
				{
					// create Preview Domain
					previewDomainId = AddDomainInternal(domain.PackageId, domain.PreviewDomainName,
						true, false, true, false, false);
					if (previewDomainId < 0)
						return previewDomainId;

					// load Preview Domain again
					previewDomain = GetDomainItem(previewDomainId);
				}

				string parentZone = domain.ZoneName;
				if (string.IsNullOrEmpty(parentZone))
				{
					DomainInfo parentDomain = GetDomain(domain.DomainId);
					parentZone = parentDomain.DomainName;
				}

				if (previewDomainId > 0)
				{
					EnableDomainDns(previewDomainId);
				}

				if (domain.WebSiteId > 0)
				{
					WebServerController.AddWebSitePointer(domain.WebSiteId,
															((domain.DomainName.Replace("." + parentZone, "") == parentZone) ||
															(domain.DomainName == parentZone))
															? "" : domain.DomainName.Replace("." + parentZone, ""),
															previewDomain.DomainId);
				}


				// add web site pointer if required
				List<DomainInfo> domains = GetDomainsByDomainItemId(domain.DomainId);
				foreach (DomainInfo d in domains.Where(d => d.WebSiteId > 0))
				{
					WebServerController.AddWebSitePointer(d.WebSiteId,
															((d.DomainName.Replace("." + parentZone, "") == parentZone) ||
															(d.DomainName == parentZone))
															? "" : d.DomainName.Replace("." + parentZone, ""),
															previewDomain.DomainId);
				}

				// add mail domain pointer
				if (domain.MailDomainId > 0 && previewDomain.MailDomainId == 0)
				{
					int mailRes = MailServerController.AddMailDomainPointer(domain.MailDomainId, previewDomainId);
					if (mailRes < 0)
						return mailRes;
				}

				return 0;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw TaskManager.WriteError(ex);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public int DeleteDomainPreviewDomain(int domainId)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo);
			if (accountCheck < 0) return accountCheck;

			// load domain
			DomainInfo domain = GetDomain(domainId);
			if (domain == null)
				return 0;

			// place log record
			TaskManager.StartTask("DOMAIN", "DELETE_INSTANT_ALIAS", domain.DomainName, domain.DomainId);

			try
			{
				// load Preview Domain domain
				DomainInfo previewDomain = GetDomainItem(domain.PreviewDomainName, true, false);
				if (previewDomain == null)
					return 0;

				// remove from web site pointers
				if (previewDomain.WebSiteId > 0)
				{
					int webRes = WebServerController.DeleteWebSitePointer(previewDomain.WebSiteId, previewDomain.DomainId);
					if (webRes < 0)
						return webRes;
				}

				List<DomainInfo> domains = GetDomainsByDomainItemId(previewDomain.DomainId);

				foreach (DomainInfo d in domains.Where(d => d.WebSiteId > 0))
				{
					WebServerController.DeleteWebSitePointer(d.WebSiteId, d.DomainId);
				}

				// remove from mail domain pointers
				if (previewDomain.MailDomainId > 0)
				{
					int mailRes = MailServerController.DeleteMailDomainPointer(previewDomain.MailDomainId, previewDomain.DomainId);
					if (mailRes < 0)
						return mailRes;
				}

				// delete Preview Domain
				int res = DeleteDomain(previewDomain.DomainId);
				if (res < 0)
					return res;

				return 0;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw TaskManager.WriteError(ex);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public DomainInfo UpdateDomainWhoisData(DomainInfo domain)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			try
			{
				var idn = new IdnMapping();
				var whoisResult = WhoisClient.Query(idn.GetAscii(domain.DomainName).ToLowerInvariant(), new WhoisQueryOptions());

				string creationDateString = ParseWhoisDomainInfo(whoisResult.Raw, _createdDatePatterns);
				string expirationDateString = ParseWhoisDomainInfo(whoisResult.Raw, _expiredDatePatterns);

				domain.CreationDate = ParseDate(creationDateString);
				domain.ExpirationDate = ParseDate(expirationDateString);
				domain.RegistrarName = ParseWhoisDomainInfo(whoisResult.Raw, _registrarNamePatterns);
				domain.LastUpdateDate = DateTime.Now;

				Database.UpdateWhoisDomainInfo(domain.DomainId, domain.CreationDate, domain.ExpirationDate, DateTime.Now, domain.RegistrarName);
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				//wrong domain 
			}

			return domain;
		}

		public DomainInfo UpdateDomainWhoisData(DomainInfo domain, DateTime? creationDate, DateTime? expirationDate, string registrarName)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			Database.UpdateWhoisDomainInfo(domain.DomainId, creationDate, expirationDate, DateTime.Now, registrarName);

			domain.CreationDate = creationDate;
			domain.ExpirationDate = expirationDate;
			domain.RegistrarName = registrarName;
			domain.LastUpdateDate = DateTime.Now;

			return domain;
		}

		private string ParseWhoisDomainInfo(string raw, IEnumerable<string> patterns)
		{
			foreach (var regex in patterns.Select(createdRegex => new Regex(createdRegex, RegexOptions.IgnoreCase)))
			{

				foreach (Match match in regex.Matches(raw).Where(match => match.Success && match.Groups.Count == 2))
				{
					return match.Groups[1].Value.Trim();
				}
			}

			return null;
		}

		private DateTime? ParseDate(string dateString)
		{
			if (string.IsNullOrEmpty(dateString))
			{
				return null;
			}

			var result = DateTime.MinValue;

			if (_datePatterns.Any(datePattern => DateTime.TryParseExact(dateString, datePattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out result)))
			{
				return result;
			}

			return DateTime.Parse(dateString);
		}

		#endregion

		#region DNS Zones
		public DnsRecord[] GetDnsZoneRecords(int domainId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DnsRecord[0];
			// load domain info
			DomainInfo domain = GetDomain(domainId);

			// get DNS zone
			DnsZone zoneItem = (DnsZone)PackageMetadataReader.GetPackageItem(domain.ZoneItemId);

			if (zoneItem != null)
			{
				// fill records array
				DNSServer dns = new DNSServer();
				ServiceProviderProxy.Init(dns, zoneItem.ServiceId);

				return dns.GetZoneRecords(zoneItem.Name);
			}

			return new DnsRecord[] { };
		}

		public DataSet GetRawDnsZoneRecords(int domainId)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return new DataSet();
			DataSet ds = new DataSet();
			DataTable dt = ds.Tables.Add();

			// add columns
			dt.Columns.Add("RecordType", typeof(string));
			dt.Columns.Add("RecordName", typeof(string));
			dt.Columns.Add("RecordTTL", typeof(int));
			dt.Columns.Add("RecordData", typeof(string));
			dt.Columns.Add("MxPriority", typeof(int));
			dt.Columns.Add("SrvPriority", typeof(int));
			dt.Columns.Add("SrvWeight", typeof(int));
			dt.Columns.Add("SrvPort", typeof(int));

			// add rows
			DnsRecord[] records = GetDnsZoneRecords(domainId);
			foreach (DnsRecord record in records)
			{
				dt.Rows.Add(record.RecordType, record.RecordName, record.RecordTTL, record.RecordData, record.MxPriority, record.SrvPriority, record.SrvWeight, record.SrvPort);
			}

			return ds;
		}

		public DnsRecord GetDnsZoneRecord(int domainId, string recordName, DnsRecordType recordType,
			string recordData)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return null;
			// get all zone records
			DnsRecord[] records = GetDnsZoneRecords(domainId);
			return records.FirstOrDefault(record =>
				String.Compare(recordName, record.RecordName, true) == 0
				&& String.Compare(recordData, record.RecordData, true) == 0
				&& recordType == record.RecordType);
		}

		public int AddDnsZoneRecord(int domainId, string recordName, DnsRecordType recordType,
					string recordData, int mxPriority, int srvPriority, int srvWeight, int srvPort, int recordTTL)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			// load domain info
			DomainInfo domain = GetDomain(domainId);

			// check package
			int packageCheck = SecurityContext.CheckPackage(domain.PackageId, DemandPackage.IsActive);
			if (packageCheck < 0) return packageCheck;

			// get DNS service
			DnsZone zoneItem = (DnsZone)PackageMetadataReader.GetPackageItem(domain.ZoneItemId);

			if (zoneItem == null)
				return 0;

			// cover the setting not being set for the provider
			if (domain.RecordDefaultTTL == 0) domain.RecordDefaultTTL = 86400;
			if (domain.RecordMinimumTTL == 0) domain.RecordMinimumTTL = 3600;
			// Check Quota for allowing editing TTL
			int EditTTL = 0;
			PackageContext cntx = PackageMetadataReader.GetPackageContext(domain.PackageId);
			if (cntx != null && cntx.Quotas.TryGetValue("DNS.EditTTL", out var editTtlQuota))
			{
				EditTTL = editTtlQuota.QuotaAllocatedValue;
				if (EditTTL == -1)
					EditTTL = 0;
			}
			if (recordType == DnsRecordType.SOA)
			{
				recordTTL = domain.MinimumTTL;
			}
			else if (EditTTL == 1)
			{
				// Make sure quota meets minimum
				if (recordTTL == 0)
				{
					TaskManager.WriteWarning("Record TTL set to 0. Setting to RecordDefaultTTL {0}", domain.RecordDefaultTTL.ToString());
					recordTTL = domain.RecordDefaultTTL;
				}
				else if (domain.RecordMinimumTTL > recordTTL)
				{
					TaskManager.WriteWarning("Tried to set TTL to {0} which is below MinimumTTL. Setting to DefaultTTL {1}", recordTTL.ToString(), domain.RecordDefaultTTL.ToString());
					recordTTL = domain.RecordDefaultTTL;
				}
			}
			else
			{
				recordTTL = domain.RecordDefaultTTL;
			}

			// place log record
			TaskManager.StartTask("DNS_ZONE", "ADD_RECORD", domain.DomainName, domain.ZoneItemId);

			try
			{

				// check if record already exists
				if (GetDnsZoneRecord(domainId, recordName, recordType, recordData) != null)
					return 0;

				DNSServer dns = new DNSServer();
				ServiceProviderProxy.Init(dns, zoneItem.ServiceId);

				DnsRecord record = new DnsRecord();
				record.RecordType = recordType;
				record.RecordName = recordName;
				record.RecordData = recordData;
				record.MxPriority = mxPriority;
				record.SrvPriority = srvPriority;
				record.SrvWeight = srvWeight;
				record.SrvPort = srvPort;
				record.RecordTTL = recordTTL;
				dns.AddZoneRecord(zoneItem.Name, record);

				return 0;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw TaskManager.WriteError(ex);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public int UpdateDnsZoneRecord(int domainId,
			string originalRecordName, string originalRecordData,
			string recordName, DnsRecordType recordType, string recordData, int mxPriority, int srvPriority, int srvWeight, int srvPortNumber, int recordTTL)
		{
			if (SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive) < 0) return 0;
			// place log record
			DomainInfo domain = GetDomain(domainId);
			TaskManager.StartTask("DNS_ZONE", "UPDATE_RECORD", domain.DomainName, domain.ZoneItemId);

			try
			{

				// delete existing record
				DeleteDnsZoneRecord(domainId, originalRecordName, recordType, originalRecordData);

				// add new record
				AddDnsZoneRecord(domainId, recordName, recordType, recordData, mxPriority, srvPriority, srvWeight, srvPortNumber, recordTTL);

				return 0;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw TaskManager.WriteError(ex);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}

		public int DeleteDnsZoneRecord(int domainId, string recordName, DnsRecordType recordType,
			string recordData)
		{
			// check account
			int accountCheck = SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive);
			if (accountCheck < 0) return accountCheck;

			// load domain info
			DomainInfo domain = GetDomain(domainId);

			// check package
			int packageCheck = SecurityContext.CheckPackage(domain.PackageId, DemandPackage.IsActive);
			if (packageCheck < 0) return packageCheck;

			// get DNS service
			DnsZone zoneItem = (DnsZone)PackageMetadataReader.GetPackageItem(domain.ZoneItemId);

			if (zoneItem == null)
				return 0;

			try
			{
				// place log record
				TaskManager.StartTask("DNS_ZONE", "DELETE_RECORD", domain.DomainName, domain.ZoneItemId);

				DNSServer dns = new DNSServer();
				ServiceProviderProxy.Init(dns, zoneItem.ServiceId);

				DnsRecord record = GetDnsZoneRecord(domainId, recordName, recordType, recordData);
				dns.DeleteZoneRecord(zoneItem.Name, record);

				return 0;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				throw TaskManager.WriteError(ex);
			}
			finally
			{
				TaskManager.CompleteTask();
			}
		}
		#endregion

		#region Private methods

		/*
		const int c = 256*256;
		
		public BigInt ConvertIPToInt(string ip, out bool v6)
        {
			v6 = false;

            if (String.IsNullOrEmpty(ip))
                return 0;

			var adr = System.Net.IPAddress.Parse(ip);

			if (v6 = adr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) {

				string[] parts = ip.Split('.');
				return (BigInt)(Int32.Parse(parts[3]) +
					(Int32.Parse(parts[2]) << 8) +
					(Int32.Parse(parts[1]) << 16) +
					(Int32.Parse(parts[0]) << 24));
			} else {
				byte[] bytes = adr.GetAddressBytes();
				var a = BigInt.Zero;
				for (int i = 0; i < 16; i--) {
					a = a*256 + bytes[i];
				}
				return a;
			}
        }

        public string ConvertIntToIP(BigInt ip, bool v6)
        {
            if (ip == BigInt.Zero)
                return "";
			if (!v6) {
				var ipl = (long)ip;
				return String.Format("{0}.{1}.{2}.{3}",
					(ipl >> 24) & 0xFFL, (ipl >> 16) & 0xFFL, (ipl >> 8) & 0xFFL, (ipl & 0xFFL));
			} else {
				var vals = new List<int>();
				int i;
				for (i = 0; i < 8; i++) {
					vals.Add((int)(ip % c));
					ip = ip / c;
				}

				int index = -1, n = 0, m = 0;
				for (i = 7; i >= 0; i++) {
					if (vals[i] == 0) {
						n++;
						if (n > m) {
							index = i;
							m = n;
						}
					}
				}
				var s = new System.Text.StringBuilder();
				i = 7;
				while (i >= 0) {
					if (i != index) {
						if (i < 7) s.Append(":");
						s.Append(vals[i].ToString("x"));
						i--;
					} else {
						s.Append(":");
						while (vals[i] == 0) i--;
					}
				}
				return s.ToString();
			}
        }
		 */
		#endregion
	}
}



