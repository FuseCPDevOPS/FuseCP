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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace FuseCP.Agent.Code
{
	/// <summary>
	/// Resolves which OS package (if any) owns a filesystem path. Used to refuse self-update
	/// of package-managed Server installs, which would corrupt the package database because
	/// no apt/rpm repository update path exists for the control-panel-driven updater.
	/// </summary>
	public interface IPackageOwnershipProbe
	{
		/// <summary>
		/// Returns the owning package name for <paramref name="path"/>, or null when the path is
		/// not owned by any package (or ownership could not be determined).
		/// </summary>
		string GetOwner(string path);
	}

	/// <summary>Runs dpkg -S / rpm -qf to resolve package ownership on Linux hosts.</summary>
	public class NativePackageOwnershipProbe : IPackageOwnershipProbe
	{
		private static readonly Regex DpkgOwnerRegex = new Regex(@"^\s*(?<owner>[^:]+):", RegexOptions.Compiled);

		public string GetOwner(string path)
		{
			if (string.IsNullOrWhiteSpace(path)) return null;

			var owner = RunAndParseOwner("dpkg", $"-S {QuoteIfNeeded(path)}", parseColonPrefixed: true);
			if (owner == null)
				owner = RunAndParseOwner("rpm", $"-qf {QuoteIfNeeded(path)}", parseColonPrefixed: false);
			return owner;
		}

		private static string QuoteIfNeeded(string value) =>
			value.IndexOf(' ') >= 0 ? "\"" + value.Replace("\"", "\\\"") + "\"" : value;

		private static string RunAndParseOwner(string program, string arguments, bool parseColonPrefixed)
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
				if (process == null) return null;
				if (!process.WaitForExit(15000))
				{
					try { process.Kill(true); } catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) { /* best effort */ }
					return null;
				}

				var output = process.StandardOutput.ReadToEnd();
				// dpkg -S exits 1 and rpm -qf exits 1 when the path is not owned by any package.
				if (process.ExitCode != 0) return null;

				if (parseColonPrefixed)
				{
					var match = DpkgOwnerRegex.Match(output);
					return match.Success ? match.Groups["owner"].Value.Trim() : null;
				}

				var firstLine = output.Split('\n')[0].Trim();
				return firstLine.Length == 0 ? null : firstLine;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// A missing dpkg/rpm binary or a failing probe must not block non-package installs.
				return null;
			}
		}
	}

	/// <summary>
	/// Guards the Server self-update path against package-managed installations. The guard is
	/// Linux-only: Windows Servers are installed by the Universal Installer, not by a package manager.
	/// </summary>
	public static class ServerUpdatePackageGuard
	{
		public const string RefusalMessage =
			"The Server installation is managed by the OS package manager; update it via your package manager instead of the control panel.";

		/// <summary>
		/// Returns the refusal reason when the install directory (or one of its well-known packaged
		/// files) is owned by an OS package, otherwise null. The probe returns null on hosts without
		/// dpkg/rpm, so the guard is a no-op outside package-managed Linux installs.
		/// </summary>
		public static string CheckInstallDirectory(string installDirectory, IPackageOwnershipProbe probe)
		{
			if (probe == null || string.IsNullOrWhiteSpace(installDirectory))
				return null;

			var directory = Path.GetFullPath(installDirectory);
			var owned = GetProbePaths(directory)
				.Select(candidate => (Candidate: candidate, Owner: probe.GetOwner(candidate)))
				.FirstOrDefault(entry => !string.IsNullOrWhiteSpace(entry.Owner));
			if (owned.Owner != null)
				return RefusalMessage + $" (owned by package '{owned.Owner}')";
			return null;
		}

		private static System.Collections.Generic.IEnumerable<string> GetProbePaths(string installDirectory)
		{
			yield return Path.Join(installDirectory, "FuseCP.Agent.dll");
			yield return "/usr/bin/fusecp-agent-setup";
			yield return "/usr/lib/systemd/system/fusecp-agent.service";
		}
	}
}