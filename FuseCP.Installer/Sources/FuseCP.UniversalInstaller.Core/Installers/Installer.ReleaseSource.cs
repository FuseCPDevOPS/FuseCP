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
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using ReleaseCore = FuseCP.UniversalInstaller.Releases;
using InstallerLog = FuseCP.UniversalInstaller.Log;

namespace FuseCP.UniversalInstaller
{
	public partial class Installer
	{
		static Installer()
		{
			UpdateLog.Wire(message => InstallerLog.WriteInfo(message), message => InstallerLog.WriteStart(message),
				message => InstallerLog.WriteEnd(message), message => InstallerLog.Write(message));
		}

		public static bool IsComponentInstalled(ComponentInfo component)
		{
			var componentCode = component.ComponentCode;
			bool ret = false;
			var installedComponents = new HashSet<string>();
			foreach (var installed in Current.Settings.Installer.InstalledComponents)
			{
				string code = installed.ComponentCode;
				installedComponents.Add(code);
				if (code == componentCode || AreEquivalentComponentCodes(code, componentCode))
				{
					ret = true;
					break;
				}
			}
			if (componentCode == "standalone")
			{
				// Transitional: standalone detection accepts both the pre-rename and
				// post-rename component codes. Remove the legacy vocabulary after one
				// release cycle.
				if (((installedComponents.Contains("server") || installedComponents.Contains("serverunix") ||
						installedComponents.Contains(Global.Server.ComponentCode)) &&
					installedComponents.Contains("enterprise server") &&
					installedComponents.Contains("portal")) ||
					(installedComponents.Contains(Global.Server.ComponentCode) &&
						installedComponents.Contains(Global.EntServer.ComponentCode) &&
						installedComponents.Contains("portal")))
					ret = true;
			}
			return ret;
		}

		// Transitional: pre-rename installations record "enterprise server"/"server"
		// while renamed releases use "core"/"agent". Treat them as the same component
		// during the transition window. Remove after one release cycle.
		static bool AreEquivalentComponentCodes(string a, string b)
		{
			if (a == null || b == null || a == b) return false;
			return (a == Global.EntServer.LegacyComponentCode && b == Global.EntServer.ComponentCode) ||
				   (a == Global.EntServer.ComponentCode && b == Global.EntServer.LegacyComponentCode) ||
				   (a == Global.Server.LegacyComponentCode && b == Global.Server.ComponentCode) ||
				   (a == Global.Server.ComponentCode && b == Global.Server.LegacyComponentCode);
		}

		public static string OfflineBundleDirectory => ReleaseCore.GetOfflineBundleDirectory(
			Environment.GetCommandLineArgs(), Path.GetDirectoryName(Current.GetEntryAssembly().Location));

		public static bool OfflineBundleActive => !ReleaseCore.LocalPackageTest && OfflineBundleDirectory != null;

		internal static IReleaseSource CreateReleaseSource(ReleaseSource source) => ReleaseCore.LocalPackageTest
			? LocalTestReleases.Create(Path.Combine(Path.GetDirectoryName(Current.GetEntryAssembly().Location), "TestRelease"))
			: source switch
			{
				ReleaseSource.GitHub => new GitHubThenMirrorReleases(Current.GitHub, () => new StableMirrorReleases(new Uri(ReleaseCore.StableMirrorUrl),
					new HttpClient(ReleaseCore.CreateHttpHandler(Current.Settings.Installer.Proxy, false)), ownsClient: true)),
				ReleaseSource.StableMirror => new StableMirrorReleases(new Uri(ReleaseCore.StableMirrorUrl),
					new HttpClient(ReleaseCore.CreateHttpHandler(Current.Settings.Installer.Proxy, false)), ownsClient: true),
				ReleaseSource.OfflineBundle => new OfflineBundleReleases(OfflineBundleDirectory ?? Path.GetDirectoryName(Current.GetEntryAssembly().Location)),
				_ => throw new InvalidOperationException($"Unknown release source: {source}.")
			};
	}
}