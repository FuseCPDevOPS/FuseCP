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

namespace FuseCP.Providers.Common
{
	/// <summary>
	/// Read-only install descriptor reported by a Server (Agent) or resolved locally for the
	/// Enterprise-hosted Core and Portal components: assembly version, OS platform token, and
	/// the OS package type when the installation is managed by dpkg or rpm.
	/// </summary>
	[Serializable]
	public class ServerInstallInfo
	{
		/// <summary>Installed assembly file version, e.g. "2.0.0.0". Empty when it could not be read.</summary>
		public string Version { get; set; }
		/// <summary>Lowercase OS platform token: "windows", "linux", "mac", "other", or empty when unknown.</summary>
		public string OsPlatform { get; set; }
		/// <summary>"deb" or "rpm" when the install is owned by an OS package; empty otherwise or when unknown.</summary>
		public string PackageType { get; set; }
	}
}