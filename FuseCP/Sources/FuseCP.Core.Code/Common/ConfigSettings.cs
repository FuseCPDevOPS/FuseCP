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
using System.Configuration;
using Microsoft.Win32;
using FuseCP.Providers.OS;
using FuseCP.Web.Services;

namespace FuseCP.Core
{
	/// <summary>
	/// Summary description for ConfigSettings.
	/// </summary>
	public class ConfigSettings
	{

		const string EnterpriseServerRegistryPath = "SOFTWARE\\FuseCP\\EnterpriseServer";

		private static string GetKeyFromRegistry(string Key)
		{
			if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return string.Empty;

			string value = string.Empty;

			if (!string.IsNullOrEmpty(Key))
			{
				RegistryKey root = Registry.LocalMachine;
				RegistryKey rk = root.OpenSubKey(EnterpriseServerRegistryPath);
				if (rk != null)
				{
					value = (string)rk.GetValue(Key, null);
					rk.Close();
				}
			}
			return value;
		}

		public static string ConnectionString => Data.DbSettings.ConnectionString;
		public static string NativeConnectionString => Data.DbSettings.NativeConnectionString;

		static string cryptoKey = null;
		public static string CryptoKey
		{
			get
			{
				if (cryptoKey == null)
				{
					string key = OSInfo.IsNetFX ? ConfigurationManager.AppSettings["FuseCP.AltCryptoKey"] : Web.Services.Configuration.AltCryptoKey;








					string value = OSInfo.IsWindows ? GetKeyFromRegistry(key) : string.Empty;

					cryptoKey = !string.IsNullOrEmpty(value)
						? value
						: (OSInfo.IsNetFX ? ConfigurationManager.AppSettings["FuseCP.CryptoKey"] : Web.Services.Configuration.CryptoKey);
				}
				return cryptoKey;
			}
		}


		static bool? encryptionEnabled = null;
		public static bool EncryptionEnabled
		{
			get
			{
				if (encryptionEnabled == null)
				{
					encryptionEnabled = OSInfo.IsNetFX
						? ConfigurationManager.AppSettings["FuseCP.EncryptionEnabled"] == null
							|| bool.Parse(ConfigurationManager.AppSettings["FuseCP.EncryptionEnabled"])
						: Web.Services.Configuration.EncryptionEnabled;
				}
				return encryptionEnabled.Value;
			}
		}

		static string webApplicationPath = null;
		public static string WebApplicationsPath
		{
			get
			{
				if (webApplicationPath == null)
				{
					// Transitional fallback: deployed configs may still carry the
					// pre-rename appSettings key. Remove after one release cycle.
					webApplicationPath = OSInfo.IsNetFX
						? ConfigurationManager.AppSettings["FuseCP.Core.WebApplicationsPath"]
							?? ConfigurationManager.AppSettings["FuseCP.EnterpriseServer.WebApplicationsPath"]
						: Web.Services.Configuration.WebApplicationsPath;







				}
				if (webApplicationPath.StartsWith("~")) webApplicationPath = Web.Services.Server.MapPath(webApplicationPath);

				return webApplicationPath;
			}
		}

		public static string BackupsPath
		{
			get
			{
				SystemSettings settings = new SystemController().GetSystemSettingsInternal(
					SystemSettings.BACKUP_SETTINGS,
					false
				);

				return settings["BackupsPath"];
			}
		}

		#region Communication
		static int? serverRequestTimeout = null;
		public static int ServerRequestTimeout
		{
			get
			{
				if (serverRequestTimeout == null)
				{
					// Transitional fallback: deployed configs may still carry the
					// pre-rename appSettings key. Remove after one release cycle.
					string timeoutValue = null;
					if (OSInfo.IsNetFX)
					{
						timeoutValue = ConfigurationManager.AppSettings["FuseCP.Core.ServerRequestTimeout"]
							?? ConfigurationManager.AppSettings["FuseCP.EnterpriseServer.ServerRequestTimeout"];
					}
					serverRequestTimeout = OSInfo.IsNetFX
						? Utils.ParseInt(timeoutValue, -1)
						: Web.Services.Configuration.ServerRequestTimeout ?? -1;
				}
				return serverRequestTimeout.Value;
			}
		}
		#endregion

		#region Server update feed
		/// <summary>
		/// GitHub repository URL used as the primary Server update release source.
		/// Defaults to the official FuseCP repository when not configured.
		/// </summary>
		public static string ServerUpdateGitHubUrl
		{
			get
			{
				string value = OSInfo.IsNetFX
					? ConfigurationManager.AppSettings["FuseCP.Core.ServerUpdateGitHubUrl"]
					: Web.Services.Configuration.ServerUpdateGitHubUrl;
				return string.IsNullOrWhiteSpace(value) ? "https://github.com/FuseCP/FuseCP" : value.Trim();
			}
		}

		/// <summary>
		/// Stable mirror directory URL (HTTPS, trailing slash) used as the fallback Server update
		/// release source when the GitHub leg is unavailable or yields no versions. Defaults to
		/// the official mirror; set the value to "none" to disable the fallback leg.
		/// </summary>
		public static string ServerUpdateMirrorUrl
		{
			get
			{
				string value = OSInfo.IsNetFX
					? ConfigurationManager.AppSettings["FuseCP.Core.ServerUpdateMirrorUrl"]
					: Web.Services.Configuration.ServerUpdateMirrorUrl;
				if (string.IsNullOrWhiteSpace(value))
					return FuseCP.UniversalInstaller.Releases.StableMirrorUrl;
				value = value.Trim();
				return string.Equals(value, "none", StringComparison.OrdinalIgnoreCase) ? null : value;
			}
		}
		#endregion
	}
}
