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
using FuseCP.Providers.Common;

namespace FuseCP.Agent.Code
{
	/// <summary>
	/// Resolves the Agent's own install descriptor for Enterprise reporting: assembly version,
	/// OS platform token, and the OS package type ("deb"/"rpm") when the install is owned by an
	/// OS package manager. The ownership probe is injected so the mapping stays unit-testable.
	/// </summary>
	public static class ServerInstallDescriptor
	{
		public static ServerInstallInfo Collect(string version, Func<string, PackageOwnershipInfo> ownershipProbe)
		{
			return new ServerInstallInfo
			{
				Version = version ?? string.Empty,
				OsPlatform = GetOsPlatformToken(),
				PackageType = ResolvePackageType(ownershipProbe, GetProbePaths())
			};
		}

		internal static string GetOsPlatformToken()
		{
			if (System.OperatingSystem.IsWindows())
				return "windows";
			if (System.OperatingSystem.IsLinux())
				return "linux";
			if (System.OperatingSystem.IsMacOS())
				return "mac";
			return "other";
		}

		/// <summary>Maps the first owned candidate path to its package type token via the injected probe.</summary>
		internal static string ResolvePackageType(Func<string, PackageOwnershipInfo> ownershipProbe, IEnumerable<string> candidatePaths)
		{
			if (ownershipProbe == null || candidatePaths == null)
				return string.Empty;

			foreach (var path in candidatePaths)
			{
				PackageOwnershipInfo ownership;
				try
				{
					ownership = ownershipProbe(path);
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					continue;
				}

				if (ownership == null || string.IsNullOrWhiteSpace(ownership.Owner))
					continue;

				if (string.Equals(ownership.Manager, OsPackageProbe.RpmManager, StringComparison.Ordinal))
					return OsPackageProbe.RpmPackageType;
				if (string.Equals(ownership.Manager, OsPackageProbe.DpkgManager, StringComparison.Ordinal))
					return OsPackageProbe.DebPackageType;
			}
			return string.Empty;
		}

		/// <summary>Well-known paths whose package ownership identifies a packaged Agent install.</summary>
		internal static IEnumerable<string> GetProbePaths()
		{
			yield return Path.Join(AppContext.BaseDirectory, "FuseCP.Agent.dll");
			yield return "/usr/bin/fusecp-agent-setup";
			yield return "/usr/lib/systemd/system/fusecp-agent.service";
		}
	}
}