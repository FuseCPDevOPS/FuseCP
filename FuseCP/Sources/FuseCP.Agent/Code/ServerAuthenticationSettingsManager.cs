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
using System.IO;
using FuseCP.Providers;
using FuseCP.Agent.Code;

namespace FuseCP.Agent
{
	public class ServerAuthenticationSettingsManager
	{
		internal static string HardenedConfigPathOverride { get; set; }

		public ServerAuthenticationInfo HardenServerAuthentication(string sharedSecret)
		{
			if (string.IsNullOrWhiteSpace(sharedSecret))
				throw new ArgumentException("Shared secret is required.", nameof(sharedSecret));

			string hashedSharedSecret = Cryptor.SHA256(sharedSecret);
			PersistSettings(hashedSharedSecret, allowLegacyPasswordAuthentication: false);
			Settings.ApplyAuthenticationSettings(hashedSharedSecret, allowLegacyPasswordAuthentication: false);

			return AutoDiscoveryHelper.GetServerAuthenticationInfo();
		}

		private static void PersistSettings(string hashedSharedSecret, bool allowLegacyPasswordAuthentication)
		{
			// Write only the two hardened values to a dedicated overlay file that:
			//   - is registered in Startup.Core with optional:true, reloadOnChange:true
			//   - is NOT overwritten by builds or deployments
			//   - requires write access only on this one file (not appsettings.json / bin)
			ServerAuthenticationOverlayWriter.Write(hashedSharedSecret, allowLegacyPasswordAuthentication, ResolveHardenedConfigPath());
		}

		private static string ResolveHardenedConfigPath()
		{
			// Prefer the server content root (parent of bin), fall back to the running directory.
			string[] candidateDirs = new[]
			{
				AutoDiscoveryHelper.GetServerFilePath(),
				Directory.GetCurrentDirectory(),
				AppContext.BaseDirectory
			};
			return ServerAuthenticationSettingsPath.Resolve(HardenedConfigPathOverride, candidateDirs);
		}
	}
}