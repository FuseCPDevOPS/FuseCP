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
				if (code == componentCode)
				{
					ret = true;
					break;
				}
			}
			if (componentCode == "standalone")
			{
				if ((installedComponents.Contains("server") || installedComponents.Contains("serverunix")) &&
					installedComponents.Contains("enterprise server") &&
					installedComponents.Contains("portal"))
					ret = true;
			}
			return ret;
		}

		public static string OfflineBundleDirectory => ReleaseCore.GetOfflineBundleDirectory(
			Environment.GetCommandLineArgs(), Path.GetDirectoryName(Current.GetEntryAssembly().Location));

		public static bool OfflineBundleActive => !ReleaseCore.LocalPackageTest && OfflineBundleDirectory != null;

		internal static IReleaseSource CreateReleaseSource(ReleaseSource source) => ReleaseCore.LocalPackageTest
			? LocalTestReleases.Create(Path.Combine(Path.GetDirectoryName(Current.GetEntryAssembly().Location), "TestRelease"))
			: source switch
			{
				ReleaseSource.GitHub => Current.GitHub,
				ReleaseSource.StableMirror => new StableMirrorReleases(new Uri(ReleaseCore.StableMirrorUrl),
					new HttpClient(ReleaseCore.CreateHttpHandler(Current.Settings.Installer.Proxy, false)), ownsClient: true),
				ReleaseSource.OfflineBundle => new OfflineBundleReleases(OfflineBundleDirectory ?? Path.GetDirectoryName(Current.GetEntryAssembly().Location)),
				_ => throw new InvalidOperationException($"Unknown release source: {source}.")
			};
	}
}