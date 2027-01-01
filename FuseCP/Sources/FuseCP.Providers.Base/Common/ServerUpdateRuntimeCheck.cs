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
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FuseCP.Providers.Common
{
	/// <summary>
	/// One shared-framework version floor derived from a staged update payload's
	/// <c>*.runtimeconfig.json</c>: the payload requires at least
	/// <paramref name="MinimumVersion"/> of <see cref="Name"/> on the destination host.
	/// </summary>
	public sealed class FrameworkRequirement
	{
		public FrameworkRequirement(string name, Version minimumVersion)
		{
			Name = name ?? throw new ArgumentNullException(nameof(name));
			MinimumVersion = minimumVersion ?? throw new ArgumentNullException(nameof(minimumVersion));
		}

		public string Name { get; }
		public Version MinimumVersion { get; }

		public override string ToString() => Name + " " + MinimumVersion.ToString(3);
	}

	/// <summary>How a staged update payload relates to the .NET runtimes installed on the host.</summary>
	public enum StagedRuntimeKind
	{
		/// <summary>
		/// No parsable runtime configuration was found, so the payload declares no runtime
		/// requirement delta. Differential update packages omit unchanged runtime configurations,
		/// and the already-running instance proves baseline host compatibility, so this kind never
		/// blocks an update by itself.
		/// </summary>
		Undeclared,
		/// <summary>The payload runs on a shared framework; the host must provide every declared framework.</summary>
		FrameworkDependent,
		/// <summary>The payload bundles its runtimes (includedFrameworks); no host runtime is needed.</summary>
		SelfContained
	}

	/// <summary>Result of inspecting a staged update payload's runtime requirements.</summary>
	public sealed class StagedRuntimeInspection
	{
		public StagedRuntimeInspection(StagedRuntimeKind kind, IReadOnlyList<FrameworkRequirement> requirements, string detail)
		{
			Kind = kind;
			Requirements = requirements ?? new List<FrameworkRequirement>();
			Detail = detail ?? string.Empty;
		}

		public StagedRuntimeKind Kind { get; }
		public IReadOnlyList<FrameworkRequirement> Requirements { get; }
		public string Detail { get; }
	}

	/// <summary>
	/// Shared runtime-prerequisite checker for the control-panel-driven update engines
	/// (Agent self-update and Enterprise localhost updates). The requirement source is the staged
	/// payload's own <c>*.runtimeconfig.json</c> files, so a future target-framework bump is caught
	/// generically without release-feed schema changes: the running (older) updater cannot know new
	/// requirements otherwise. Host-side detection scans the standard dotnet roots for installed
	/// shared frameworks, mirroring the warn_if_runtime_missing logic in the Linux provisioning
	/// scripts. Comparison follows the default (Minor) roll-forward semantics: the major version
	/// must match and the installed version must be at least the required one.
	/// </summary>
	public static class ServerUpdateRuntimeCheck
	{
		public const string NetCoreAppFrameworkName = "Microsoft.NETCore.App";
		public const string AspNetCoreAppFrameworkName = "Microsoft.AspNetCore.App";

		/// <summary>
		/// Optional environment variable listing extra dotnet root directories to scan, separated
		/// by semicolons or commas. Mirrors the FUSECP_SERVER_UPDATE_ROOT / FUSECP_LOCALHOST_UPDATE_ROOT
		/// override convention used by the update engines.
		/// </summary>
		public const string DotnetRootsEnvironmentVariable = "FUSECP_DOTNET_ROOTS";

		private const int MaxConfigurationSearchDepth = 6;
		private const int MaxConfigurationFiles = 4096;
		private const long MaxConfigurationFileSize = 1024 * 1024;
		private const int MaxInstalledVersionsListed = 5;

		private static readonly Regex TfmRegex = new Regex(@"\Anet(\d+)\.(\d+)", RegexOptions.Compiled);
		private static readonly Regex VersionPrefixRegex = new Regex(@"^[0-9]+(?:\.[0-9]+){0,3}", RegexOptions.Compiled);

		/// <summary>
		/// Parses every <c>*.runtimeconfig.json</c> below <paramref name="stagedDirectory"/> (bounded
		/// search) and combines their shared-framework declarations. Unparsable or missing
		/// configurations degrade to <see cref="StagedRuntimeKind.Undeclared"/> rather than failing:
		/// differential packages legitimately omit unchanged runtime configurations.
		/// </summary>
		public static StagedRuntimeInspection InspectStagedDirectory(string stagedDirectory)
		{
			if (string.IsNullOrWhiteSpace(stagedDirectory) || !Directory.Exists(stagedDirectory))
				return new StagedRuntimeInspection(StagedRuntimeKind.Undeclared, null,
					"The staged directory does not exist.");

			var requirements = new Dictionary<string, FrameworkRequirement>(StringComparer.OrdinalIgnoreCase);
			var notes = new List<string>();
			bool sawIncludedFrameworks = false;
			string tfm = null;
			int parsedCount = 0;

			foreach (var configFile in EnumerateRuntimeConfigs(stagedDirectory))
			{
				List<FrameworkRequirement> parsed;
				bool included;
				string configTfm;
				try
				{
					if (!TryReadRuntimeConfig(configFile, out var text))
					{
						notes.Add(Path.GetFileName(configFile) + ": unreadable");
						continue;
					}
					included = false;
					configTfm = null;
					if (!TryParseRuntimeConfig(text, out parsed, out included, out configTfm, out var parseError))
					{
						notes.Add(Path.GetFileName(configFile) + ": " + (parseError ?? "unparsable"));
						continue;
					}
					parsedCount++;
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					notes.Add(Path.GetFileName(configFile) + ": " + ex.Message);
					continue;
				}

				sawIncludedFrameworks |= included;
				if (!string.IsNullOrEmpty(configTfm))
					tfm ??= configTfm;
				foreach (var requirement in parsed)
				{
					if (!requirements.TryGetValue(requirement.Name, out var existing) ||
						requirement.MinimumVersion > existing.MinimumVersion)
						requirements[requirement.Name] = requirement;
				}
			}

			if (parsedCount == 0)
				return new StagedRuntimeInspection(StagedRuntimeKind.Undeclared, null,
					notes.Count == 0
						? "No *.runtimeconfig.json files were found in the staged payload."
						: "No parsable runtime configuration: " + string.Join("; ", notes));

			if (requirements.Count > 0)
				return new StagedRuntimeInspection(StagedRuntimeKind.FrameworkDependent,
					requirements.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList(),
					string.Join("; ", notes));

			if (sawIncludedFrameworks)
				return new StagedRuntimeInspection(StagedRuntimeKind.SelfContained, null,
					"The payload bundles its .NET runtimes (includedFrameworks).");

			var derived = DeriveRequirementFromTfm(tfm);
			if (derived != null)
				return new StagedRuntimeInspection(StagedRuntimeKind.FrameworkDependent,
					new[] { derived }, string.Join("; ", notes));

			return new StagedRuntimeInspection(StagedRuntimeKind.Undeclared, null,
				"The runtime configurations declare no shared frameworks. " + string.Join("; ", notes));
		}

		/// <summary>
		/// Scans the standard dotnet installation roots (plus DOTNET_ROOT and the
		/// <see cref="DotnetRootsEnvironmentVariable"/> override) for installed shared framework
		/// versions, keyed by framework name.
		/// </summary>
		public static Dictionary<string, List<Version>> DetectInstalledFrameworks() => DetectInstalledFrameworks(null);

		public static Dictionary<string, List<Version>> DetectInstalledFrameworks(IEnumerable<string> additionalRoots)
		{
			var installed = new Dictionary<string, List<Version>>(StringComparer.OrdinalIgnoreCase);
			foreach (var root in GetDotnetRoots(additionalRoots))
			{
				string sharedDirectory;
				try
				{
					sharedDirectory = Path.Join(root, "shared");
					if (!Directory.Exists(sharedDirectory)) continue;
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					continue;
				}

				foreach (var frameworkDirectory in SafeEnumerateDirectories(sharedDirectory))
				{
					List<Version> versions = null;
					foreach (var versionDirectory in SafeEnumerateDirectories(frameworkDirectory))
					{
						if (!TryParseFrameworkVersion(Path.GetFileName(versionDirectory), out var version))
							continue;
						versions ??= new List<Version>();
						if (!versions.Contains(version))
							versions.Add(version);
					}
					if (versions == null) continue;

					var key = Path.GetFileName(frameworkDirectory.TrimEnd(Path.DirectorySeparatorChar));
					if (!installed.TryGetValue(key, out var existing))
					{
						existing = new List<Version>();
						installed[key] = existing;
					}
					foreach (var version in versions)
						if (!existing.Contains(version))
							existing.Add(version);
				}
			}
			return installed;
		}

		/// <summary>
		/// Returns a description of every requirement the installed frameworks do not satisfy, or
		/// null when all requirements are met. Roll-forward semantics: the installed major version
		/// must equal the required major version and be at least the required version.
		/// </summary>
		public static string DescribeUnmetFrameworks(IReadOnlyList<FrameworkRequirement> requirements,
			IDictionary<string, List<Version>> installedFrameworks)
		{
			if (requirements == null || requirements.Count == 0)
				return null;

			var unmet = new List<string>();
			foreach (var requirement in requirements)
			{
				List<Version> installed = null;
				installedFrameworks?.TryGetValue(requirement.Name, out installed);
				if (installed != null && installed.Any(version =>
					version.Major == requirement.MinimumVersion.Major &&
					version.CompareTo(requirement.MinimumVersion) >= 0))
					continue;

				unmet.Add(installed == null || installed.Count == 0
					? requirement + " (none installed)"
					: requirement + " (installed: " + DescribeVersions(installed) + ")");
			}
			return unmet.Count == 0 ? null : string.Join("; ", unmet);
		}

		/// <summary>
		/// Evaluates a staged swap-payload tree against the runtimes detected on this host. Returns
		/// the refusal reason when the payload declares framework requirements this host cannot meet,
		/// otherwise null. Self-contained and undeclared payloads never refuse here.
		/// </summary>
		public static string EvaluateStagedSwapTree(string stagedDirectory) =>
			EvaluateStagedSwapTree(stagedDirectory, DetectInstalledFrameworks());

		public static string EvaluateStagedSwapTree(string stagedDirectory,
			IDictionary<string, List<Version>> installedFrameworks)
		{
			var inspection = InspectStagedDirectory(stagedDirectory);
			if (inspection.Kind != StagedRuntimeKind.FrameworkDependent)
				return null;

			var unmet = DescribeUnmetFrameworks(inspection.Requirements, installedFrameworks);
			if (unmet == null)
				return null;

			return "The staged update requires .NET runtime(s) that are not installed on this host: " + unmet +
				". Install the required .NET runtime and retry: on Windows install the matching ASP.NET Core " +
				"Hosting Bundle; on Linux install the dotnet-runtime and aspnetcore-runtime packages for the " +
				"required major version (via apt/dnf or the dotnet install script at https://dot.net/v1/dotnet-install.sh).";
		}

		/// <summary>
		/// Refuses package-managed Core/Portal updates on hosts with no Microsoft.AspNetCore.App
		/// shared framework at all, so the failure carries an actionable message instead of a raw
		/// package-manager dependency error. Exact version requirements are enforced by the package
		/// metadata (deb Depends / rpm Requires) during installation, not here. The hint lines mirror
		/// the warn_if_runtime_missing guidance in provision-core.sh and provision-portal.sh.
		/// </summary>
		public static string RequireAspNetCoreRuntimeOnHost() =>
			RequireAspNetCoreRuntimeOnHost(DetectInstalledFrameworks());

		public static string RequireAspNetCoreRuntimeOnHost(IDictionary<string, List<Version>> installedFrameworks)
		{
			List<Version> installed = null;
			installedFrameworks?.TryGetValue(AspNetCoreAppFrameworkName, out installed);
			if (installed != null && installed.Count > 0)
				return null;

			return "No " + AspNetCoreAppFrameworkName + " shared framework was found on this host, so the " +
				"framework-dependent update cannot run. Install the ASP.NET Core Runtime first: " +
				"Debian/Ubuntu: apt-get install -y aspnetcore-runtime-10.0; RHEL/Fedora: dnf install -y " +
				"aspnetcore-runtime-10.0; or anywhere: curl -sSL https://dot.net/v1/dotnet-install.sh | bash " +
				"-s -- --runtime aspnetcore --channel 10.0. The exact required version is enforced by the " +
				"package metadata during installation.";
		}

		private static bool TryReadRuntimeConfig(string path, out string text)
		{
			text = null;
			try
			{
				var fileInfo = new FileInfo(path);
				if (!fileInfo.Exists || fileInfo.Length == 0 || fileInfo.Length > MaxConfigurationFileSize)
					return false;
				text = File.ReadAllText(path);
				return !string.IsNullOrWhiteSpace(text);
			}
			catch (IOException)
			{
				return false;
			}
			catch (UnauthorizedAccessException)
			{
				return false;
			}
		}

		private static bool TryParseRuntimeConfig(string text, out List<FrameworkRequirement> requirements,
			out bool sawIncludedFrameworks, out string tfm, out string error)
		{
			requirements = new List<FrameworkRequirement>();
			sawIncludedFrameworks = false;
			tfm = null;
			error = null;

			using var document = JsonDocument.Parse(text);
			if (document.RootElement.ValueKind != JsonValueKind.Object ||
				!document.RootElement.TryGetProperty("runtimeOptions", out var runtimeOptions) ||
				runtimeOptions.ValueKind != JsonValueKind.Object)
			{
				error = "missing runtimeOptions";
				return false;
			}

			if (runtimeOptions.TryGetProperty("includedFrameworks", out var included) &&
				included.ValueKind == JsonValueKind.Array)
				sawIncludedFrameworks = true;

			if (runtimeOptions.TryGetProperty("frameworks", out var frameworks) && frameworks.ValueKind == JsonValueKind.Array)
			{
				foreach (var entry in frameworks.EnumerateArray())
					AddFrameworkRequirement(entry, requirements, ref error);
			}
			else if (runtimeOptions.TryGetProperty("framework", out var framework) && framework.ValueKind == JsonValueKind.Object)
			{
				AddFrameworkRequirement(framework, requirements, ref error);
			}

			if (runtimeOptions.TryGetProperty("tfm", out var tfmElement) && tfmElement.ValueKind == JsonValueKind.String)
				tfm = tfmElement.GetString();

			return true;
		}

		private static void AddFrameworkRequirement(JsonElement entry, List<FrameworkRequirement> requirements, ref string error)
		{
			if (entry.ValueKind != JsonValueKind.Object ||
				!entry.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String)
			{
				error ??= "framework entry without a name";
				return;
			}

			var name = nameElement.GetString();
			if (string.IsNullOrWhiteSpace(name))
			{
				error ??= "framework entry with an empty name";
				return;
			}

			Version minimum = null;
			if (entry.TryGetProperty("version", out var versionElement) && versionElement.ValueKind == JsonValueKind.String)
			{
				if (!TryParseFrameworkVersion(versionElement.GetString(), out minimum))
				{
					error ??= "framework '" + name + "' declares an unparsable version";
					return;
				}
			}
			minimum ??= new Version(0, 0);

			requirements.Add(new FrameworkRequirement(name.Trim(), minimum));
		}

		private static FrameworkRequirement DeriveRequirementFromTfm(string tfm)
		{
			if (string.IsNullOrWhiteSpace(tfm))
				return null;
			var match = TfmRegex.Match(tfm);
			if (!match.Success)
				return null;
			if (!int.TryParse(match.Groups[1].Value, out var major) || !int.TryParse(match.Groups[2].Value, out var minor))
				return null;
			return new FrameworkRequirement(NetCoreAppFrameworkName, new Version(major, minor, 0));
		}

		private static IEnumerable<string> EnumerateRuntimeConfigs(string root)
		{
			var results = new List<string>();
			var pending = new Stack<(string Directory, int Depth)>();
			pending.Push((root, 0));
			while (pending.Count > 0 && results.Count < MaxConfigurationFiles)
			{
				var (directory, depth) = pending.Pop();
				string[] files;
				try
				{
					files = Directory.GetFiles(directory);
				}
				catch (Exception ex) when (!(ex is UnauthorizedAccessException) &&
					!(ex is IOException) && !(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					continue;
				}
				catch (UnauthorizedAccessException)
				{
					continue;
				}
				catch (IOException)
				{
					continue;
				}

				foreach (var file in files)
				{
					if (file.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
						results.Add(file);
				}

				if (depth >= MaxConfigurationSearchDepth)
					continue;

				foreach (var subDirectory in SafeEnumerateDirectories(directory))
					pending.Push((subDirectory, depth + 1));
			}
			return results;
		}

		private static IEnumerable<string> SafeEnumerateDirectories(string path)
		{
			try
			{
				return Directory.EnumerateDirectories(path).ToList();
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return Enumerable.Empty<string>();
			}
		}

		private static IEnumerable<string> GetDotnetRoots(IEnumerable<string> additionalRoots)
		{
			var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
			foreach (var candidate in EnumerateRootCandidates(additionalRoots))
			{
				if (string.IsNullOrWhiteSpace(candidate)) continue;
				string fullPath;
				try
				{
					fullPath = Path.GetFullPath(candidate.Trim());
				}
				catch (Exception ex) when (!(ex is ArgumentException) && !(ex is NotSupportedException) &&
					!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					continue;
				}
				if (seen.Add(fullPath))
					yield return fullPath;
			}
		}

		private static IEnumerable<string> EnumerateRootCandidates(IEnumerable<string> additionalRoots)
		{
			var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
			if (!string.IsNullOrWhiteSpace(dotnetRoot))
				yield return dotnetRoot;

			var overrideRoots = Environment.GetEnvironmentVariable(DotnetRootsEnvironmentVariable);
			if (!string.IsNullOrWhiteSpace(overrideRoots))
			{
				foreach (var entry in overrideRoots.Split(';', ',', StringSplitOptions.RemoveEmptyEntries))
					yield return entry;
			}

			if (additionalRoots != null)
			{
				foreach (var entry in additionalRoots)
					yield return entry;
			}

			if (OperatingSystem.IsWindows())
			{
				var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
				if (!string.IsNullOrEmpty(programFiles))
					yield return Path.Join(programFiles, "dotnet");
				var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
				if (!string.IsNullOrEmpty(programFilesX86))
					yield return Path.Join(programFilesX86, "dotnet");
			}
			else
			{
				yield return "/usr/share/dotnet";
				yield return "/usr/lib/dotnet";
				yield return "/usr/local/share/dotnet";
				var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
				if (!string.IsNullOrEmpty(userProfile))
					yield return Path.Join(userProfile, ".dotnet");
			}
		}

		private static bool TryParseFrameworkVersion(string value, out Version version)
		{
			version = null;
			if (string.IsNullOrWhiteSpace(value))
				return false;
			var match = VersionPrefixRegex.Match(value.Trim());
			if (!match.Success)
				return false;
			return Version.TryParse(match.Value, out version) && version.Major > 0;
		}

		private static string DescribeVersions(List<Version> versions)
		{
			var listed = versions.OrderByDescending(v => v).Take(MaxInstalledVersionsListed)
				.Select(v => v.ToString(3));
			var remaining = versions.Count - MaxInstalledVersionsListed;
			return remaining > 0
				? string.Join(", ", listed) + ", +" + remaining + " more"
				: string.Join(", ", listed);
		}
	}
}