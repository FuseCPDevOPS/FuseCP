// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FuseCP.Providers.Common;
using FuseCP.Providers.OS;
using FuseCP.Web.Services;
using Newtonsoft.Json;
using NuGet.Versioning;
using SharpCompress.Readers;

namespace FuseCP.Core
{
	/// <summary>
	/// Enterprise-side engine for updating the locally installed Core and Portal components.
	/// Mirrors the Agent self-update architecture in a reduced form: a verified download into a
	/// staging root, a marker file that survives the host restart, and a detached helper script
	/// that stops the hosting process, replaces files (Windows overlay) or installs the native
	/// package (Linux dpkg/rpm), restarts, and reports through a result file.
	/// </summary>
	public static class LocalhostUpdates
	{
		public const string CoreComponent = ServerUpdateFeed.CoreComponentCode;
		public const string PortalComponent = ServerUpdateFeed.PortalComponentCode;

		private static readonly Regex FilenameRegex = new Regex(@"\A[A-Za-z0-9._-]+\z", RegexOptions.Compiled);

		internal sealed class ComponentSpec
		{
			public string Code { get; init; }
			public string DisplayName { get; init; }
			public string AssemblyFileName { get; init; }
			public string LinuxUnit { get; init; }
			public string LinuxPackageStem { get; init; }
		}

		internal static readonly ComponentSpec[] Components =
		{
			new ComponentSpec { Code = CoreComponent, DisplayName = "Core", AssemblyFileName = "FuseCP.Core.dll", LinuxUnit = "fusecp-core", LinuxPackageStem = "fusecp-core_" },
			new ComponentSpec { Code = PortalComponent, DisplayName = "Portal", AssemblyFileName = "FuseCP.WebPortal.dll", LinuxUnit = "fusecp-portal", LinuxPackageStem = "fusecp-portal_" }
		};

		internal sealed class Marker
		{
			public string Component { get; set; }
			public string Version { get; set; }
			public string Phase { get; set; }
			public DateTime UpdatedUtc { get; set; }
		}

		internal sealed class HelperResult
		{
			public string status { get; set; }
			public string message { get; set; }
			public string version { get; set; }
			public string timestampUtc { get; set; }
		}

		#region Paths and detection

		public static string ResolveStagingRoot()
		{
			var overrideRoot = Environment.GetEnvironmentVariable("FUSECP_LOCALHOST_UPDATE_ROOT");
			if (!string.IsNullOrWhiteSpace(overrideRoot))
				return Path.GetFullPath(overrideRoot.Trim());

			if (OSInfo.IsWindows)
			{
				var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
				if (!string.IsNullOrEmpty(programData))
					return Path.Join(programData, "FuseCP", "LocalUpdates");
			}
			else if (OSInfo.IsLinux)
				return "/var/lib/fusecp/local-updates";

			return Path.Join(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), ".fusecp-local-updates");
		}

		/// <summary>Base directory of the running host assembly stack; the install root is its parent (bin layout).</summary>
	 internal static string GetInstallDirectory() =>
			Path.GetFullPath(Path.Join(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), ".."));

		internal static string GetAssemblyPath(ComponentSpec spec)
		{
			// Prefer the assembly actually loaded in this process: on co-located hosts it may live
			// outside the web root (e.g. Enterprise assemblies probed from ..\FuseCP.Core\bin).
			try
			{
				var loaded = AppDomain.CurrentDomain.GetAssemblies()
					.FirstOrDefault(a =>
						string.Equals(System.IO.Path.GetFileNameWithoutExtension(a.ManifestModule?.Name ?? a.GetName().Name),
							System.IO.Path.GetFileNameWithoutExtension(spec.AssemblyFileName), StringComparison.OrdinalIgnoreCase) &&
						!string.IsNullOrEmpty(assemblyLocation(a)));
				if (loaded != null)
				{
					var location = assemblyLocation(loaded);
					if (!string.IsNullOrEmpty(location) && File.Exists(location))
						return location;
				}
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Fall through to path probing below.
			}

			var candidate = Path.Join(GetInstallDirectory(), "bin", spec.AssemblyFileName);
			if (File.Exists(candidate))
				return candidate;
			candidate = Path.Join(AppDomain.CurrentDomain.BaseDirectory, spec.AssemblyFileName);
			return File.Exists(candidate) ? candidate : null;
		}

		private static string assemblyLocation(Assembly assembly)
		{
			try
			{
				return assembly.IsDynamic ? null : assembly.Location;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return null;
			}
		}

		/// <summary>
		/// Refuses updates when the resolved install tree lives inside a source checkout: walking
		/// up from the install directory, a .git folder or solution/build-root file means this is a
		/// development tree whose layout does not match release packages.
		/// </summary>
		internal static string GetSourceTreeViolation(string installDirectory)
		{
			try
			{
				var directory = new DirectoryInfo(installDirectory);
				while (directory != null)
				{
					if (Directory.Exists(Path.Join(directory.FullName, ".git")) ||
						File.Exists(Path.Join(directory.FullName, "Directory.Build.props")))
						return "The detected install directory is part of a source checkout; in-place self-update is only supported on packaged installations.";
					directory = directory.Parent;
				}
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return "The install directory could not be validated for source-checkout safety: " + ex.Message;
			}
			return null;
		}

		internal static string GetHostingMode()
		{
			if (OSInfo.IsWindows)
				return StartupCore.IsIIS ? "iis" : "service";
			if (OSInfo.IsLinux)
				return "systemd";
			return string.Empty;
		}

		internal static string GetFileVersion(string assemblyPath)
		{
			// Release builds stamp the exact release identity (including pre-release suffixes) into
			// AssemblyInformationalVersion via the orchestrated build's FuseCPVersion property; the
			// numeric FileVersion cannot carry those, so it is only a last-resort fallback.
			try
			{
				var informational = System.Reflection.Assembly.LoadFrom(assemblyPath)
					.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
					.Cast<System.Reflection.AssemblyInformationalVersionAttribute>()
					.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.InformationalVersion))?.InformationalVersion;
				if (!string.IsNullOrWhiteSpace(informational))
					return informational.Trim();
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Fall through to the Win32 file-version resource below.
			}
			try
			{
				var version = FileVersionInfo.GetVersionInfo(assemblyPath).FileVersion;
				return string.IsNullOrWhiteSpace(version) ? null : version;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return null;
			}
		}

		internal static bool IsDebianFamily() =>
			OSInfo.IsLinux && (File.Exists("/etc/debian_version") || File.Exists("/usr/bin/dpkg"));

		/// <summary>
		/// Resolves the install-system token for display: "windows" on Windows hosts, the owning
		/// package type ("deb"/"rpm") when the component files are OS-package managed on Linux,
		/// and empty otherwise.
		/// </summary>
		internal static string GetInstallType(ComponentSpec spec, string assemblyPath)
		{
			if (OSInfo.IsWindows)
				return "windows";
			if (!OSInfo.IsLinux)
				return string.Empty;

			var candidates = new List<string>();
			if (!string.IsNullOrWhiteSpace(assemblyPath))
				candidates.Add(assemblyPath);
			candidates.Add("/usr/lib/systemd/system/" + spec.LinuxUnit + ".service");
			return OsPackageProbe.GetPackageType(candidates);
		}

		#endregion

		#region Artifact selection

		/// <summary>Chooses the artifact appropriate for this OS family: Windows ZIP updates, or the matching Linux deb/rpm package.</summary>
		internal static ServerUpdateVersionInfo SelectArtifact(IEnumerable<ServerUpdateVersionInfo> candidates, ComponentSpec spec)
		{
			if (candidates == null)
				return null;

			IEnumerable<ServerUpdateVersionInfo> query = candidates.Where(v => v != null &&
				string.Equals(v.Component ?? ServerUpdateFeed.ComponentCode, spec.Code, StringComparison.OrdinalIgnoreCase));

			IEnumerable<ServerUpdateVersionInfo> osMatches;
			if (OSInfo.IsWindows)
			{
				// Release assets moved from .zip to .7z on Windows; accept both so older and newer
				// releases keep working while the extraction layer supports either container.
				osMatches = query.Where(v => v.IsUpdateArtifact &&
					(v.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
					 v.FileName.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)) &&
					FilenameRegex.IsMatch(v.FileName));
			}
			else if (OSInfo.IsLinux)
			{
				var debian = IsDebianFamily();
				var extension = debian ? ".deb" : ".rpm";
				osMatches = query.Where(v => v.FileName.StartsWith(spec.LinuxPackageStem, StringComparison.OrdinalIgnoreCase) &&
					v.FileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase) &&
					FilenameRegex.IsMatch(v.FileName));
			}
			else
				return null;

			return osMatches
				.OrderByDescending(v => ParseSortKey(v.Version))
				.FirstOrDefault();
		}

		private static NuGetVersion ParseSortKey(string version)
		{
			var stripped = version ?? string.Empty;
			if (stripped.StartsWith("v", StringComparison.OrdinalIgnoreCase))
				stripped = stripped.Substring(1);
			return NuGetVersion.TryParse(stripped, out var parsed) ? parsed : new NuGetVersion("0.0.0");
		}

		#endregion

		#region Status

		public static List<LocalhostComponentStatus> GetComponentStatuses(bool includePrereleases)
		{
			List<ServerUpdateVersionInfo> feedVersions;
			string feedError = null;
			try
			{
				feedVersions = ServerUpdateFeed.FromConfig(includePrereleases)
					.GetAllComponentVersionsAsync(false).GetAwaiter().GetResult();
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				feedVersions = new List<ServerUpdateVersionInfo>();
				feedError = ex.Message;
			}

			var statuses = new List<LocalhostComponentStatus>();
			foreach (var spec in Components)
			{
				var status = new LocalhostComponentStatus
				{
					Component = spec.Code,
					DisplayName = spec.DisplayName,
					HostingMode = GetHostingMode()
				};

				var assemblyPath = GetAssemblyPath(spec);
				if (assemblyPath == null)
				{
					status.Detected = false;
					status.UnavailableReason = "Not installed on this machine.";
					statuses.Add(status);
					continue;
				}

				status.Detected = true;
				status.ResolvedInstallDirectory = GetInstallDirectory();
				// The update helper stamps the exact release tag (pre-release suffixes included);
				// assembly file versions cannot carry those, so they are only a fallback.
				status.CurrentVersion = ReleaseVersionMarker.Read(status.ResolvedInstallDirectory, spec.Code)
					?? GetFileVersion(assemblyPath);
				status.InstallType = GetInstallType(spec, assemblyPath);

				var violation = GetSourceTreeViolation(status.ResolvedInstallDirectory);
				if (violation != null)
				{
					status.UnavailableReason = violation;
					statuses.Add(status);
					continue;
				}

				var pending = ReadPendingMarker(spec.Code);
				if (pending != null)
				{
					status.UpdatePhase = pending.Phase;
					var result = ReadHelperResult(spec.Code);
					if (result != null)
					{
						status.UpdatePhase = result.status ?? pending.Phase;
						status.UpdateMessage = result.message;
					}
					else
						status.UpdateMessage = "An update operation is in progress.";
				}

				var target = SelectArtifact(feedVersions, spec);
				if (target == null)
				{
					status.UnavailableReason = feedError != null
						? "The release feed could not be loaded: " + feedError
						: OSInfo.IsWindows
							? "No ZIP update artifact is published for this platform."
							: "No matching Linux package is published for this platform.";
				}
				else if (ServerUpdateFeed.VersionsMatch(status.CurrentVersion ?? string.Empty, target.Version))
				{
					status.TargetVersion = null; // already current
				}
				else
				{
					status.TargetVersion = target.Version;
					status.TargetFileName = target.FileName;
					status.TargetIsPreRelease = target.IsPreRelease;
				}

				statuses.Add(status);
			}
			return statuses;
		}

		internal static Marker ReadPendingMarker(string component)
		{
			try
			{
				var path = Path.Join(ResolveStagingRoot(), "pending-" + component + ".json");
				if (!File.Exists(path))
					return null;
				return JsonConvert.DeserializeObject<Marker>(File.ReadAllText(path));
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return null;
			}
		}

		internal static HelperResult ReadHelperResult(string component)
		{
			try
			{
				var path = Path.Join(ResolveStagingRoot(), "result-" + component + ".json");
				if (!File.Exists(path))
					return null;
				return JsonConvert.DeserializeObject<HelperResult>(File.ReadAllText(path));
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return null;
			}
		}

		#endregion

		#region Apply

		public static LocalhostComponentStatus ApplyUpdate(string component, string targetVersion, bool includePrereleases)
		{
			var spec = Components.FirstOrDefault(c => string.Equals(c.Code, component, StringComparison.OrdinalIgnoreCase))
				?? throw new ArgumentException("Unknown local component.", nameof(component));

			var installDirectory = GetInstallDirectory();
			var assemblyPath = GetAssemblyPath(spec)
				?? throw new InvalidOperationException($"{spec.DisplayName} assemblies were not detected on this machine.");

			var violation = GetSourceTreeViolation(installDirectory);
			if (violation != null)
				throw new InvalidOperationException(violation);

			var feed = ServerUpdateFeed.FromConfig(includePrereleases);
			var candidates = feed.GetAllComponentVersionsAsync(false).GetAwaiter().GetResult();
			var artifact = candidates
				.Where(v => v != null && string.Equals(v.Component ?? ServerUpdateFeed.ComponentCode, spec.Code, StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(v => ParseSortKey(v.Version))
				.FirstOrDefault(v => ServerUpdateFeed.VersionEquals(v.Version, targetVersion))
				?? throw new InvalidDataException($"Version {targetVersion} was not found in the release feed for {spec.Code}.");

			var selected = SelectArtifact(new[] { artifact }, spec)
				?? throw new InvalidDataException($"No applicable {spec.Code} update artifact for {targetVersion} on this platform.");

			var stagingRoot = ResolveStagingRoot();
			Directory.CreateDirectory(stagingRoot);
			var workDirectory = Path.Join(stagingRoot, spec.Code, selected.Version);
			if (Directory.Exists(workDirectory))
				Directory.Delete(workDirectory, true);
			Directory.CreateDirectory(workDirectory);

			var archivePath = Path.Join(workDirectory, selected.FileName);
			feed.DownloadVerifiedAsync(selected, archivePath).GetAwaiter().GetResult();

			string applyTarget;
			if (OSInfo.IsWindows)
			{
				var stagedDirectory = Path.Join(workDirectory, "tree");
				ExtractUpdateZip(archivePath, stagedDirectory);

				// Verify the payload's declared shared-framework requirements before the helper
				// swaps files: a swapped-in build that the host runtime cannot start would leave
				// the component down until manual repair.
				var runtimeRefusal = ServerUpdateRuntimeCheck.EvaluateStagedSwapTree(stagedDirectory);
				if (runtimeRefusal != null)
					throw new InvalidOperationException(runtimeRefusal);

				applyTarget = stagedDirectory;
			}
			else
			{
				// Core and Portal packages are framework-dependent; their metadata declares the
				// exact runtime dependencies and dpkg/rpm enforce them at install time. Refuse
				// early when the host has no ASP.NET Core shared framework at all so the failure
				// carries an actionable message instead of a raw package-manager error.
				var runtimeRefusal = ServerUpdateRuntimeCheck.RequireAspNetCoreRuntimeOnHost();
				if (runtimeRefusal != null)
					throw new InvalidOperationException(runtimeRefusal);

				applyTarget = archivePath;
			}

			var logFile = Path.Join(workDirectory, "helper.log");
			var resultFile = Path.Join(stagingRoot, "result-" + spec.Code + ".json");
			if (File.Exists(resultFile))
				File.Delete(resultFile);

			var marker = new Marker
			{
				Component = spec.Code,
				Version = selected.Version,
				Phase = "staged",
				UpdatedUtc = DateTime.UtcNow
			};
			File.WriteAllText(Path.Join(stagingRoot, "pending-" + spec.Code + ".json"), JsonConvert.SerializeObject(marker));

			LaunchHelper(spec, installDirectory, applyTarget, workDirectory, logFile, resultFile, selected.Version, Path.Join(stagingRoot, "previous-" + spec.Code));

			marker.Phase = "apply-launched";
			File.WriteAllText(Path.Join(stagingRoot, "pending-" + spec.Code + ".json"), JsonConvert.SerializeObject(marker));

			return new LocalhostComponentStatus
			{
				Component = spec.Code,
				DisplayName = spec.DisplayName,
				Detected = true,
				CurrentVersion = GetFileVersion(assemblyPath),
				HostingMode = GetHostingMode(),
				ResolvedInstallDirectory = installDirectory,
				TargetVersion = selected.Version,
				UpdatePhase = "apply-launched",
				UpdateMessage = "The update was downloaded and verified; the host will restart itself. Reload this page after the service returns to check the result."
			};
		}

		private static void LaunchHelper(ComponentSpec spec, string installDirectory, string applyTarget,
			string workDirectory, string logFile, string resultFile, string version, string previousDirectory)
		{
			if (OSInfo.IsWindows)
			{
				var helperDirectory = Path.Join(workDirectory, "helper");
				Directory.CreateDirectory(helperDirectory);
				var scriptPath = Path.Join(helperDirectory, "fusecp-localhost-update.ps1");
				File.WriteAllText(scriptPath, LocalhostHelperScripts.GetWindowsScript());

				var startInfo = new ProcessStartInfo("powershell.exe")
				{
					UseShellExecute = false,
					CreateNoWindow = true,
					WorkingDirectory = helperDirectory
				};
				startInfo.ArgumentList.Add("-NoProfile");
				startInfo.ArgumentList.Add("-ExecutionPolicy");
				startInfo.ArgumentList.Add("Bypass");
				startInfo.ArgumentList.Add("-File");
				startInfo.ArgumentList.Add(scriptPath);
				startInfo.ArgumentList.Add(installDirectory);
				startInfo.ArgumentList.Add(applyTarget);
				startInfo.ArgumentList.Add(previousDirectory);
				startInfo.ArgumentList.Add(workDirectory);
				startInfo.ArgumentList.Add(logFile);
				startInfo.ArgumentList.Add(resultFile);
				startInfo.ArgumentList.Add(version);
				startInfo.ArgumentList.Add(GetHostingMode());
				startInfo.ArgumentList.Add(Path.Join(GetInstallDirectory(), "bin", spec.AssemblyFileName));
				startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
				startInfo.ArgumentList.Add(spec.Code);

				using var process = Process.Start(startInfo)
					?? throw new InvalidOperationException("The update helper could not be started.");
				return;
			}

			if (OSInfo.IsLinux)
			{
				var helperDirectory = Path.Join(workDirectory, "helper");
				Directory.CreateDirectory(helperDirectory);
				var scriptPath = Path.Join(helperDirectory, "fusecp-localhost-update.sh");
				File.WriteAllText(scriptPath, LocalhostHelperScripts.GetLinuxScript());
				File.SetUnixFileMode(scriptPath,
					System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite | System.IO.UnixFileMode.UserExecute |
					System.IO.UnixFileMode.GroupRead | System.IO.UnixFileMode.GroupExecute |
					System.IO.UnixFileMode.OtherRead | System.IO.UnixFileMode.OtherExecute);

				var command = $"/bin/bash {QuoteForShell(scriptPath)} {QuoteForShell(installDirectory)} {QuoteForShell(applyTarget)} " +
					$"{QuoteForShell(previousDirectory)} {QuoteForShell(workDirectory)} {QuoteForShell(logFile)} {QuoteForShell(resultFile)} " +
					$"{QuoteForShell(version)} {QuoteForShell(spec.LinuxUnit)} {QuoteForShell(spec.Code)}";

				ProcessStartInfo startInfo;
				if (OSInfo.IsSystemd && File.Exists("/usr/bin/systemd-run"))
				{
					startInfo = new ProcessStartInfo("/usr/bin/systemd-run")
					{
						UseShellExecute = false,
						CreateNoWindow = true
					};
					startInfo.ArgumentList.Add("--unit");
					startInfo.ArgumentList.Add("fusecp-localhost-" + spec.Code);
					startInfo.ArgumentList.Add("--");
					startInfo.ArgumentList.Add("/bin/bash");
					startInfo.ArgumentList.Add(scriptPath);
					startInfo.ArgumentList.Add(installDirectory);
					startInfo.ArgumentList.Add(applyTarget);
					startInfo.ArgumentList.Add(previousDirectory);
					startInfo.ArgumentList.Add(workDirectory);
					startInfo.ArgumentList.Add(logFile);
					startInfo.ArgumentList.Add(resultFile);
					startInfo.ArgumentList.Add(version);
					startInfo.ArgumentList.Add(spec.LinuxUnit);
					startInfo.ArgumentList.Add(spec.Code);
				}
				else
				{
					startInfo = new ProcessStartInfo("/bin/bash")
					{
						UseShellExecute = false,
						CreateNoWindow = true
					};
					startInfo.ArgumentList.Add("-c");
					startInfo.ArgumentList.Add("nohup " + command + " >/dev/null 2>&1 &");
				}

				using var process = Process.Start(startInfo)
					?? throw new InvalidOperationException("The update helper could not be started.");
				return;
			}

			throw new PlatformNotSupportedException("Localhost self-update is only supported on Windows and Linux.");
		}

		private static string QuoteForShell(string value) => "'" + (value ?? string.Empty).Replace("'", "'\\''") + "'";

		#endregion

		#region Safe extraction

		internal static readonly string[] ExcludedRelativePrefixes = { "Setup" };
		internal static readonly string[] ExcludedFileNames = { "Web.config", "WsePolicyCache.Config" };

		internal static bool IsExcludedUpdatePath(string relativePath)
		{
			var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
			if (segments.Length == 0)
				return false;
			foreach (var segment in segments)
			{
				if (segment.StartsWith(".fusecp-update", StringComparison.OrdinalIgnoreCase))
					return true;
			}
			var fileName = segments[segments.Length - 1];
			if (ExcludedFileNames.Any(name => string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase)) ||
				Regex.IsMatch(fileName, @"\Aappsettings.*\.json\z", RegexOptions.IgnoreCase) ||
				fileName.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))
				return true;
			return segments.Length > 1 && string.Equals(segments[0], "Setup", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>Extracts a ZIP or 7z update package with traversal, absolute-path, and exclusion guards.</summary>
	 internal static void ExtractUpdateZip(string archivePath, string destinationDirectory)
		{
			if (LooksLikeSevenZip(archivePath))
			{
				ExtractUpdateSevenZip(archivePath, destinationDirectory);
				return;
			}

			using var archive = ZipFile.OpenRead(archivePath);
			foreach (var entry in archive.Entries)
			{
				var fullDestination = Path.GetFullPath(Path.Join(destinationDirectory, entry.FullName));
				var root = Path.GetFullPath(destinationDirectory);
				if (!fullDestination.StartsWith(root.EndsWith(Path.DirectorySeparatorChar.ToString()) ? root : root + Path.DirectorySeparatorChar,
					StringComparison.Ordinal))
					throw new InvalidDataException($"The update archive contains an unsafe entry: {entry.FullName}");
				if (string.IsNullOrEmpty(entry.Name))
				{
					Directory.CreateDirectory(fullDestination);
					continue;
				}
				if (IsExcludedUpdatePath(entry.FullName))
					continue;
				var directory = Path.GetDirectoryName(fullDestination);
				if (!string.IsNullOrEmpty(directory))
					Directory.CreateDirectory(directory);
				entry.ExtractToFile(fullDestination, true);
			}
		}

		private static bool LooksLikeSevenZip(string archivePath)
		{
			if (string.IsNullOrEmpty(archivePath))
				return false;
			try
			{
				var header = new byte[6];
				using var stream = File.OpenRead(archivePath);
				int read = 0;
				while (read < header.Length)
				{
					int got = stream.Read(header, read, header.Length - read);
					if (got <= 0) break;
					read += got;
				}
				return read == header.Length &&
					header[0] == 0x37 && header[1] == 0x7A && header[2] == 0xBC &&
					header[3] == 0xAF && header[4] == 0x27 && header[5] == 0x1C;
			}
			catch (IOException)
			{
				return false;
			}
		}

		private static void ExtractUpdateSevenZip(string archivePath, string destinationDirectory)
		{
			using var stream = File.Open(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
			using var archive = SharpCompress.Archives.SevenZip.SevenZipArchive.OpenArchive(stream, new SharpCompress.Readers.ReaderOptions { LeaveStreamOpen = false });
			var reader = archive.ExtractAllEntries();
			while (reader.MoveToNextEntry())
			{
				var key = (reader.Entry.Key ?? string.Empty).Replace('\\', '/').TrimStart('/');
				if (key.Length == 0) continue;
				var fullDestination = Path.GetFullPath(Path.Join(destinationDirectory, key));
				var root = Path.GetFullPath(destinationDirectory);
				if (!fullDestination.StartsWith(root.EndsWith(Path.DirectorySeparatorChar.ToString()) ? root : root + Path.DirectorySeparatorChar,
					StringComparison.Ordinal))
					throw new InvalidDataException($"The update archive contains an unsafe entry: {reader.Entry.Key}");
				if (reader.Entry.IsDirectory)
				{
					Directory.CreateDirectory(fullDestination);
					continue;
				}
				if (IsExcludedUpdatePath(key))
					continue;
				reader.WriteEntryToDirectory(destinationDirectory, new SharpCompress.Common.ExtractionOptions { ExtractFullPath = true, Overwrite = true });
			}
		}

		#endregion
	}
}