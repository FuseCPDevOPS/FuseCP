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

using System;
using System.Collections.Generic;
using System.Net;
using System.Text;

namespace FuseCP.Core
{
	/// <summary>
	/// Thrown when Core server connection security settings (HTTPS enforcement or certificate
	/// fingerprint pinning) are missing or malformed.
	/// </summary>
	public class EnterpriseServerConfigurationException : Exception
	{
		public EnterpriseServerConfigurationException(string message) : base(message)
		{
		}

		public EnterpriseServerConfigurationException(string message, Exception innerException) : base(message, innerException)
		{
		}
	}

	public class EnterpriseServerProxyConfigurator
	{
		public const bool UseNetHttpAsDefaultProtocol = true;
		public const bool UseMessageSecurityOverHttp = true;
		public const bool UseMessageSecurityOnCore = false;

		// Connection-security site-setting keys (App_Data/SiteSettings.config). The renamed
		// CoreServer* keys are preferred; the EnterpriseServer* keys are kept as legacy fallbacks.
		public const string RenamedRequireHttpsSettingKey = "CoreServerRequireHttps";
		public const string LegacyRequireHttpsSettingKey = "EnterpriseServerRequireHttps";
		public const string RenamedCertificateFingerprintSettingKey = "CoreServerCertificateFingerprint";
		public const string LegacyCertificateFingerprintSettingKey = "EnterpriseServerCertificateFingerprint";
		public const string RenamedCertificateFingerprintsSettingKey = "CoreServerCertificateFingerprints";
		public const string LegacyCertificateFingerprintsSettingKey = "EnterpriseServerCertificateFingerprints";

		private string enterpriseServerUrl;
		private string username;
		private string password;

		bool? isCore = null;
		public bool IsCore
		{
			get
			{
				if (isCore == null)
				{
					if (!string.IsNullOrEmpty(enterpriseServerUrl))
					{
						var test = new Client.esTest();
						test.Url = enterpriseServerUrl;
						isCore = test.OSPlatform().IsCore;
					}
					else throw new ArgumentNullException("EnterpriseServerUrl not set.");
				}
				return isCore.Value;
			}
		}
		public string EnterpriseServerUrl
		{
			get { return this.enterpriseServerUrl; }
			set { this.enterpriseServerUrl = value; }
		}

		public string Username
		{
			get { return this.username; }
			set { this.username = value; }
		}

		public string Password
		{
			get { return this.password; }
			set { this.password = value; }
		}

		/// <summary>
		/// Optional SHA-256 fingerprint pinning the Core server's TLS certificate for this connection.
		/// Null or empty disables pinning. Requires an https URL (enforced fail-closed by ClientBase).
		/// </summary>
		public string ServerCertificateFingerprint { get; set; } = string.Empty;

		/// <summary>
		/// Additional exact SHA-256 certificate fingerprints accepted during a controlled pin transition.
		/// </summary>
		public string[] ServerCertificateFingerprints { get; set; } = Array.Empty<string>();

		/// <summary>
		/// When true, non-loopback http:// Core server URLs are rejected at proxy configuration time.
		/// Defaults to false so existing installations keep working unchanged.
		/// </summary>
		public bool RequireHttps { get; set; }

		/// <summary>
		/// Returns the key of the renamed/legacy site-setting pair that is present with a
		/// non-whitespace value: the renamed key when present, otherwise the legacy key.
		/// </summary>
		public static string ResolveRenamedSiteSettingKey(Func<string, string> getSetting, string renamedKey, string legacyKey)
		{
			return !string.IsNullOrWhiteSpace(getSetting?.Invoke(renamedKey)) ? renamedKey : legacyKey;
		}

		/// <summary>
		/// Returns the effective value of a renamed/legacy site-setting pair: the renamed key's value
		/// when it is present with a non-whitespace value, otherwise the legacy key's value (possibly
		/// null). A malformed renamed value is returned as-is and must fail closed at validation —
		/// it never silently falls back to the legacy value.
		/// </summary>
		public static string ResolveRenamedSiteSetting(Func<string, string> getSetting, string renamedKey, string legacyKey)
		{
			return getSetting?.Invoke(ResolveRenamedSiteSettingKey(getSetting, renamedKey, legacyKey));
		}

		/// <summary>
		/// Parses an HTTPS-enforcement site-setting value. Empty or whitespace values mean false;
		/// any other unparseable value throws so a typo cannot silently disable enforcement.
		/// </summary>
		public static bool ParseRequireHttpsSiteSetting(string value, string settingKey)
		{
			if (string.IsNullOrWhiteSpace(value)) return false;
			if (!bool.TryParse(value, out bool requireHttps))
				throw new EnterpriseServerConfigurationException(
					$"The '{settingKey}' site setting must be 'true' or 'false'.");
			return requireHttps;
		}

		/// <summary>
		/// Returns true when the URL host is the literal hostname "localhost" or a loopback IP address.
		/// Hostnames that merely resolve to loopback addresses are not treated as loopback.
		/// </summary>
		public static bool IsLoopbackUrl(string url)
		{
			if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
			var host = uri.Host;
			if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
			return IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
		}

		private static string NormalizeFingerprint(string fingerprint, string propertyName)
		{
			try
			{
				return FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(fingerprint);
			}
			catch (ArgumentException ex)
			{
				throw new EnterpriseServerConfigurationException(
					$"The '{propertyName}' value is not a valid SHA-256 certificate fingerprint. {ex.Message}", ex);
			}
		}

		public void Configure(FuseCP.Web.Clients.ClientBase proxy)
		{
			// set proxy URL
			string serverUrl = enterpriseServerUrl.Trim();
			if (serverUrl.Length == 0)
				throw new Exception("Enterprise Server URL could not be empty");

			// enforce HTTPS for non-loopback hosts when requested (opt-in via site settings)
			if (RequireHttps && !FuseCP.Web.Clients.ClientBase.IsHttpsUrl(serverUrl) &&
				 serverUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !IsLoopbackUrl(serverUrl))
			{
				throw new EnterpriseServerConfigurationException(
					$"The Core server URL '{serverUrl}' uses unencrypted http while HTTPS enforcement is enabled " +
					$"(site setting 'CoreServerRequireHttps', formerly 'EnterpriseServerRequireHttps'). " +
					$"Configure the 'EnterpriseServer' URL with an https:// scheme, or disable the HTTPS enforcement setting. " +
					$"Loopback hosts remain allowed for embedded and development scenarios.");
			}

			proxy.Url = serverUrl;

			// set timeout
			proxy.Timeout = TimeSpan.FromMinutes(15); //15 minutes // System.Threading.Timeout.Infinite;

			if (proxy.IsDefaultApi)
			{
				if (UseMessageSecurityOverHttp && proxy.IsHttp && proxy.IsEncrypted && !proxy.IsLocal &&
					 (UseMessageSecurityOnCore || !IsCore))
				{
					proxy.Protocol = Web.Clients.Protocols.WSHttp;
				}
				else if (UseNetHttpAsDefaultProtocol)
				{
					// use NetHttp protocol as default
					if (proxy.IsHttp) proxy.Protocol = Web.Clients.Protocols.NetHttp;
					else if (proxy.IsHttps) proxy.Protocol = Web.Clients.Protocols.NetHttps;
				}
			} else if (proxy.IsSsh && proxy.Protocol == Web.Clients.Protocols.NetTcpSsl) proxy.Protocol = Web.Clients.Protocols.NetTcp;

			// pin the Enterprise TLS certificate when fingerprints are configured
			string primaryFingerprint = NormalizeFingerprint(ServerCertificateFingerprint, nameof(ServerCertificateFingerprint));
			if (!string.IsNullOrEmpty(primaryFingerprint))
				proxy.ServerCertificateFingerprint = primaryFingerprint;
			if (ServerCertificateFingerprints != null && ServerCertificateFingerprints.Length > 0)
			{
				string[] normalizedFingerprints;
				try
				{
					normalizedFingerprints = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprints(ServerCertificateFingerprints);
				}
				catch (ArgumentException ex)
				{
					throw new EnterpriseServerConfigurationException(
						$"One of the '{nameof(ServerCertificateFingerprints)}' values is not a valid SHA-256 certificate fingerprint. {ex.Message}", ex);
				}
				if (normalizedFingerprints.Length > 0)
					proxy.ServerCertificateFingerprints = normalizedFingerprints;
			}

			if (!String.IsNullOrEmpty(username) && proxy.IsAuthenticated)
			{
				proxy.Credentials.UserName = username;
				proxy.Credentials.Password = password;
			}
		}
	}
}
