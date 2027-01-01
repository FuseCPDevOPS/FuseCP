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
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace FuseCP.Providers.Common
{
	/// <summary>OS package ownership result for one filesystem path.</summary>
	public sealed class PackageOwnershipInfo
	{
		/// <summary>Owning package name, e.g. "fusecp-agent".</summary>
		public string Owner { get; set; }
		/// <summary>Reporting package manager: <see cref="OsPackageProbe.DpkgManager"/> or <see cref="OsPackageProbe.RpmManager"/>.</summary>
		public string Manager { get; set; }
	}

	/// <summary>
	/// Best-effort resolver of OS package ownership on Linux hosts: dpkg -S first, then rpm -qf.
	/// Returns null whenever ownership cannot be determined (missing tools, non-Linux hosts,
	/// failing probes) so callers can degrade gracefully; never throws for environmental failures.
	/// </summary>
	public static class OsPackageProbe
	{
		public const string DpkgManager = "dpkg";
		public const string RpmManager = "rpm";
		public const string DebPackageType = "deb";
		public const string RpmPackageType = "rpm";

		private static readonly Regex DpkgOwnerRegex = new Regex(@"^\s*(?<owner>[^:]+):", RegexOptions.Compiled);

		/// <summary>Resolves the owning package and reporting manager for <paramref name="path"/>, or null.</summary>
		public static PackageOwnershipInfo ProbeOwnership(string path)
		{
			if (string.IsNullOrWhiteSpace(path))
				return null;
			if (System.OperatingSystem.IsWindows())
				return null;

			var ownership = RunAndParseOwner("dpkg", $"-S {QuoteIfNeeded(path)}", parseColonPrefixed: true);
			if (ownership == null)
				ownership = RunAndParseOwner("rpm", $"-qf {QuoteIfNeeded(path)}", parseColonPrefixed: false);
			return ownership;
		}

		/// <summary>
		/// Maps the first owned candidate path to its package type token ("deb"/"rpm"), or an
		/// empty string when no candidate is owned by a known package manager.
		/// </summary>
		public static string GetPackageType(IEnumerable<string> candidatePaths)
		{
			if (candidatePaths == null)
				return string.Empty;

			return candidatePaths
				.Select(path => ResolvePackageTypeForProbe(path))
				.FirstOrDefault(packageType => !string.IsNullOrEmpty(packageType)) ?? string.Empty;
		}

		private static string ResolvePackageTypeForProbe(string path)
		{
			var ownership = ProbeOwnership(path);
			if (ownership == null || string.IsNullOrWhiteSpace(ownership.Owner))
				return null;
			if (string.Equals(ownership.Manager, RpmManager, StringComparison.Ordinal))
				return RpmPackageType;
			if (string.Equals(ownership.Manager, DpkgManager, StringComparison.Ordinal))
				return DebPackageType;
			return null;
		}

		private static string QuoteIfNeeded(string value) =>
			value.IndexOf(' ') >= 0 ? "\"" + value.Replace("\"", "\\\"") + "\"" : value;

		private static PackageOwnershipInfo RunAndParseOwner(string program, string arguments, bool parseColonPrefixed)
		{
			try
			{
				var startInfo = new ProcessStartInfo(program, arguments)
				{
					UseShellExecute = false,
					CreateNoWindow = true,
					RedirectStandardOutput = true,
					RedirectStandardError = true
				};
				using var process = Process.Start(startInfo);
				if (process == null)
					return null;
				if (!process.WaitForExit(15000))
				{
					try { process.Kill(true); } catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) { /* best effort */ }
					return null;
				}

				var output = process.StandardOutput.ReadToEnd();
				// dpkg -S exits 1 and rpm -qf exits 1 when the path is not owned by any package.
				if (process.ExitCode != 0)
					return null;

				if (parseColonPrefixed)
				{
					var match = DpkgOwnerRegex.Match(output);
					return match.Success
						? new PackageOwnershipInfo { Owner = match.Groups["owner"].Value.Trim(), Manager = DpkgManager }
						: null;
				}

				var firstLine = output.Split('\n')[0].Trim();
				return firstLine.Length == 0
					? null
					: new PackageOwnershipInfo { Owner = firstLine, Manager = RpmManager };
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// A missing dpkg/rpm binary or a failing probe must resolve to "unknown", never throw.
				return null;
			}
		}
	}
}