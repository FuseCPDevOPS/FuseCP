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

﻿using System;
using System.IO;
//using System.Configuration;
using FuseCP.Providers;
using FuseCP.Providers.Common;
using FuseCP.Providers.OS;
using FuseCP.Agent.Utils;
using System.Linq;
using System.Reflection;

namespace FuseCP.Agent.Code
{
    public class AutoDiscoveryHelper
    {
        public const string DisableAutoDiscovery = "DisableAutoDiscovery";
        public static BoolResult IsInstalled(string name)
        {
            
            Log.WriteStart("IsInstalled started. Name:{0}", name);
            BoolResult res = new BoolResult {IsSuccess = true};

            try
            {
                bool disableAutoDiscovery;

                if (!bool.TryParse(System.Configuration.ConfigurationManager.AppSettings[DisableAutoDiscovery], out disableAutoDiscovery))
                    disableAutoDiscovery = false;
                
                if (disableAutoDiscovery)
                {
                    res.Value = true;
                    
                }
                else
                {
                    if (string.IsNullOrEmpty(name))
                    {
                        res.IsSuccess = false;
                        res.ErrorCodes.Add(ErrorCodes.PROVIDER_NAME_IS_NOT_SPECIFIED);
                        return res;
                    }

                    Type providerType = HostingServiceProviderWebService.ResolveProviderType(name);
                    if (providerType == null)
                    {
                        res.IsSuccess = false;
                        res.ErrorCodes.Add(ErrorCodes.CANNOT_CREATE_PROVIDER_INSTANCE);
                        Log.WriteWarning("Could not resolve provider type '{0}' during auto-discovery.", name);
                        return res;
                    }
                    IHostingServiceProvider provider = (IHostingServiceProvider)Activator.CreateInstance(providerType);
                    res.Value = provider.IsInstalled();
                }
            }
            catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
            {
                res.IsSuccess = false;
                res.ErrorCodes.Add(ErrorCodes.CANNOT_CREATE_PROVIDER_INSTANCE);
                Log.WriteError(ex);
            }
            finally
            {
                Log.WriteEnd("IsInstalled ended. Name:{0}", name);
            }

            return res;
        }

        public static string GetServerFilePath() {
#if NETFRAMEWORK
            return System.Web.HttpContext.Current.Server.MapPath("~/");
#else
            return new DirectoryInfo(Path.Join(AppDomain.CurrentDomain.BaseDirectory, "..")).FullName;
#endif
        }

        public static string GetServerVersion()
        {
            // The update helper stamps the exact release tag (pre-release suffixes included) after a
            // successful apply; readers then fall back to assembly metadata, preferring the
            // informational version because release builds stamp the full identity there.
            var marked = ReleaseVersionMarker.Read(
                ServerUpdateManager.GetInstallDirectory(), "agent");
            if (!string.IsNullOrWhiteSpace(marked))
                return marked.Trim();

            var informational = Assembly.GetExecutingAssembly()
                .GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
                .Cast<AssemblyInformationalVersionAttribute>()
                .FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.InformationalVersion))?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
                return informational.Trim();

            object[] attrs = Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(AssemblyFileVersionAttribute), true);
            return attrs.Length > 0 ? ((AssemblyFileVersionAttribute)attrs[0]).Version : typeof(AutoDiscoveryHelper).Assembly.GetName().Version.ToString(3);



        }

        public static ServerInstallInfo GetServerInstallInfo() =>
            ServerInstallDescriptor.Collect(GetServerVersion(), OsPackageProbe.ProbeOwnership);
        public static string OS => OSInfo.IsWindows ? "Windows" :
			(OSInfo.IsMac ? "Mac" :
			(OSInfo.IsLinux ? "Linux" : "Unix"));
		public static bool IsServerPasswordSHA256 => !string.IsNullOrEmpty(Settings.Password) && Cryptor.IsSHA256(Settings.Password);

        public static ServerAuthenticationInfo GetServerAuthenticationInfo()
        {
            if (string.IsNullOrEmpty(Settings.Password))
                Log.WriteWarning("Server shared secret is empty; Enterprise cannot authenticate against this Agent until a server password is configured.");
            return new ServerAuthenticationInfo
            {
                Version = 2,
                SupportsHmacAuthentication = true,
                SupportsLegacyPasswordAuthentication = Settings.AllowLegacyPasswordAuthentication,
                PasswordIsSha256 = IsServerPasswordSHA256,
                AllowedClockSkewSeconds = ServerRequestAuthentication.DefaultAllowedClockSkewSeconds,
                KeyId = ServerRequestAuthentication.BuildKeyId(Settings.Password),
                ClusterId = string.Empty
            };
        }
	}
}


