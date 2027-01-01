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
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.Providers.Common;
using Newtonsoft.Json;

namespace FuseCP.Agent.Code
{
	/// <summary>
	/// Server-side engine of the control-panel-driven self-update flow: staging (pull or pushed),
	/// detached swap-helper launch, and file-based status reporting that survives the Server restart.
	/// All mutable state lives in marker files under the staging root so a restarted Server can
	/// still answer <see cref="GetUpdateStatus"/> for the Enterprise orchestrator.
	/// </summary>
	public static class ServerUpdateManager
	{
		public const string LinuxServiceUnit = "fusecp-agent";

		public const string PhaseNone = "none";
		public const string PhaseStaged = "staged";
		public const string PhaseApplying = "applying";
		public const string PhaseApplyLaunched = "apply-launched";
		public const string ModePull = "pull";
		public const string ModePush = "push";

		internal static TimeSpan PushIdleTimeout { get; set; } = TimeSpan.FromMinutes(30);

		private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
		private static PushSession pushSession;
		private static string resolvedStagingRoot;
		private static IPackageOwnershipProbe packageProbe = new NativePackageOwnershipProbe();

		internal static IPackageOwnershipProbe PackageProbe
		{
			get => packageProbe;
			set => packageProbe = value ?? new NativePackageOwnershipProbe();
		}

		internal sealed class PushSession
		{
			public string Version;
			public string DeclaredSha256;
			public long ExpectedSize;
			public long ReceivedBytes;
			public DateTime StartedUtc;
			public DateTime LastActivityUtc;
			public string ArchivePath;
			public FileStream Stream;
		}

		internal enum ArchiveKind
		{
			Unknown,
			Zip,
			Deb,
			Rpm
		}

		/// <summary>Sniffs an archive's leading magic bytes so payloads are classified by content, never by name.</summary>
		internal static ArchiveKind DetectArchiveKind(string path)
		{
			try
			{
				if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
					return ArchiveKind.Unknown;
				var header = new byte[16];
				using var stream = File.OpenRead(path);
				int read = stream.Read(header, 0, header.Length);
				if (read < 4)
					return ArchiveKind.Unknown;
				if (header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04)
					return ArchiveKind.Zip;                                  // "PK\u0003\u0004"
				// ar archive: "!<arch>\n" followed by a member named "deb/".
				if (read >= 11 &&
					header[0] == 0x21 && header[1] == 0x3C && header[2] == 0x61 && header[3] == 0x72 &&
					header[4] == 0x63 && header[5] == 0x68 && header[6] == 0x3E && header[7] == 0x0A &&
					header[8] == (byte)'d' && header[9] == (byte)'e' && header[10] == (byte)'b')
					return ArchiveKind.Deb;
				if (header[0] == 0xED && header[1] == 0xAB && header[2] == 0xEE && header[3] == 0xDB)
					return ArchiveKind.Rpm;
				return ArchiveKind.Unknown;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return ArchiveKind.Unknown;
			}
		}

		internal static bool IsPackageFileName(string fileName)
		{
			var extension = System.IO.Path.GetExtension(fileName ?? string.Empty);
			return string.Equals(extension, ".deb", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(extension, ".rpm", StringComparison.OrdinalIgnoreCase);
		}

		private static string PackageExtensionFor(ArchiveKind kind) =>
			kind == ArchiveKind.Deb ? ".deb" : kind == ArchiveKind.Rpm ? ".rpm" : null;

		/// <summary>Stages a native package payload verbatim; the package manager replaces ownership at apply time.</summary>
		private static void StagePackageFile(string archivePath, string stagedDirectory, ArchiveKind kind)
		{
			Directory.CreateDirectory(stagedDirectory);
			File.Copy(archivePath, Path.Join(stagedDirectory, "fusecp-agent" + PackageExtensionFor(kind)), overwrite: true);
		}

		/// <summary>True when the staged payload is a native DEB/RPM package rather than an extracted swap tree.</summary>
		internal static bool IsPackageStaged(PendingUpdateMarker marker)
		{
			if (marker == null)
				return false;
			try
			{
				if (!string.IsNullOrWhiteSpace(marker.StagedPath) && Directory.Exists(marker.StagedPath))
				{
					foreach (var file in Directory.EnumerateFiles(marker.StagedPath))
					{
						if (IsPackageFileName(file))
							return true;
					}
				}
				return IsPackageFileName(marker.ArchivePath);
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return false;
			}
		}

		private static string SafeDownloadExtension(string url)
		{
			try
			{
				var absolutePath = new Uri(url.Split('#')[0]).AbsolutePath;
				var extension = System.IO.Path.GetExtension(absolutePath);
				if (string.Equals(extension, ".deb", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(extension, ".rpm", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(extension, ".7z", StringComparison.OrdinalIgnoreCase))
					return extension.ToLowerInvariant();
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Fall through to the generic extension below.
			}
			return ".zip";
		}

		internal class PendingUpdateMarker
		{
			public string Phase { get; set; }
			public string Version { get; set; }
			public string Sha256 { get; set; }
			public string Mode { get; set; }
			public string StagedPath { get; set; }
			public string ArchivePath { get; set; }
			public DateTime PreparedUtc { get; set; }
		}

		internal class HelperResult
		{
			public string Status { get; set; }
			public string Message { get; set; }
			public string Version { get; set; }
			public DateTime TimestampUtc { get; set; }
		}

		#region Paths

		public static string GetInstallDirectory() =>
			System.OperatingSystem.IsWindows()
				? new DirectoryInfo(Path.Join(AppDomain.CurrentDomain.BaseDirectory, "..")).FullName
				: AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

		public static string ResolveStagingRoot()
		{
			if (!string.IsNullOrEmpty(resolvedStagingRoot) && Directory.Exists(resolvedStagingRoot))
				return resolvedStagingRoot;

			foreach (var candidate in GetStagingRootCandidates())
			{
				try
				{
					Directory.CreateDirectory(candidate);
					var probe = Path.Join(candidate, ".write-probe");
					File.WriteAllText(probe, DateTime.UtcNow.ToString("O"));
					File.Delete(probe);
					resolvedStagingRoot = candidate;
					return candidate;
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					// Try the next candidate root.
				}
			}
			throw new UnauthorizedAccessException("No writable Server update staging root could be resolved.");
		}

		private static IEnumerable<string> GetStagingRootCandidates()
		{
			var overrideRoot = Environment.GetEnvironmentVariable("FUSECP_SERVER_UPDATE_ROOT");
			if (!string.IsNullOrWhiteSpace(overrideRoot))
				yield return Path.GetFullPath(overrideRoot.Trim());

			if (System.OperatingSystem.IsWindows())
			{
				var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
				if (!string.IsNullOrEmpty(programData))
					yield return Path.Join(programData, "FuseCP", "ServerUpdates");
			}
			else if (System.OperatingSystem.IsLinux())
			{
				yield return "/var/lib/fusecp/updates";
			}

			yield return Path.Join(GetInstallDirectory(), ".fusecp-updates");
		}

		internal static string GetPendingFilePath() => Path.Join(ResolveStagingRoot(), "pending.json");
		internal static string GetResultFilePath() => Path.Join(ResolveStagingRoot(), "result.json");
		public static string GetHelperLogPath() => Path.Join(ResolveStagingRoot(), "helper.log");

		private static string GetDownloadsDirectory() => Path.Join(ResolveStagingRoot(), "downloads");
		private static string GetStagedDirectory(string version) => Path.Join(ResolveStagingRoot(), "staged", version);
		private static string GetPreviousDirectory() => Path.Join(ResolveStagingRoot(), "previous");
		private static string GetWorkDirectory() => ResolveStagingRoot();
		private static string GetHelperDirectory() => Path.Join(ResolveStagingRoot(), "helper");

		internal static string GetMainAssemblyPath()
		{
			if (System.OperatingSystem.IsWindows())
			{
				var installDirectory = GetInstallDirectory();
				foreach (var subDirectory in new[] { string.Empty, "bin_dotnet", "bin" })
				{
					var candidate = Path.Join(installDirectory, subDirectory, "FuseCP.Agent.dll");
					if (File.Exists(candidate)) return candidate;
				}
			}
			return Path.Join(AppContext.BaseDirectory, "FuseCP.Agent.dll");
		}

		#endregion

		#region Marker files

		internal static PendingUpdateMarker ReadPendingMarker()
		{
			try
			{
				var path = GetPendingFilePath();
				if (!File.Exists(path)) return null;
				return JsonConvert.DeserializeObject<PendingUpdateMarker>(File.ReadAllText(path));
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return null;
			}
		}

		internal static void WritePendingMarker(PendingUpdateMarker marker)
		{
			var path = GetPendingFilePath();
			var temporary = path + ".tmp";
			File.WriteAllText(temporary, JsonConvert.SerializeObject(marker, Formatting.Indented));
			File.Move(temporary, path, true);
		}

		internal static HelperResult ReadHelperResult()
		{
			try
			{
				var path = GetResultFilePath();
				if (!File.Exists(path)) return null;
				return JsonConvert.DeserializeObject<HelperResult>(File.ReadAllText(path));
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return null;
			}
		}

		#endregion

		#region Pull path

		public static ServerUpdatePrepareResult PrepareServerUpdate(string version, string url, string sha256)
		{
			try
			{
				ServerUpdateTransfer.ValidateVersion(version);
				ServerUpdateTransfer.ValidateDownloadUrl(url);
				ServerUpdateTransfer.ValidateSha256(sha256);
			}
			catch (InvalidDataException ex)
			{
				return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.ValidationError, ex.Message, version);
			}

			if (!Gate.Wait(0))
				return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.Busy, "Another Server update operation is in progress.", version);
			try
			{
				// Early refusal only when the URL clearly signals a swap payload; native package URLs
				// stay permitted because the package manager legitimately replaces ownership at apply time.
				var downloadExtension = SafeDownloadExtension(url);
				if (!IsPackageFileName("payload" + downloadExtension))
				{
					var packageRefusal = ServerUpdatePackageGuard.CheckInstallDirectory(GetInstallDirectory(), PackageProbe);
					if (packageRefusal != null)
						return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.PackageManaged, packageRefusal, version);
				}

				string stagingRoot;
				try
				{
					stagingRoot = ResolveStagingRoot();
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.StorageError, ex.Message, version);
				}

				CleanupStaleStaging(stagingRoot);

				var archivePath = Path.Join(GetDownloadsDirectory(), "FuseCP-Server-" + Guid.NewGuid().ToString("N") + downloadExtension);
				try
				{
					ServerUpdateTransfer.DownloadVerifiedAsync(url, archivePath, sha256).GetAwaiter().GetResult();
				}
				catch (ServerUpdateChecksumException ex)
				{
					TryDeleteFile(archivePath);
					return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.ChecksumMismatch, ex.Message, version);
				}
				catch (ServerUpdateSizeException ex)
				{
					TryDeleteFile(archivePath);
					return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.ValidationError, ex.Message, version);
				}
				catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException ||
					ex is TimeoutException || ex is System.Net.Sockets.SocketException)
				{
					TryDeleteFile(archivePath);
					return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.FeedUnreachable,
						$"The update package could not be downloaded from the feed: {ex.Message}", version);
				}
				catch (IOException ex)
				{
					TryDeleteFile(archivePath);
					return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.StorageError, ex.Message, version);
				}

				var stagedDirectory = GetStagedDirectory(version);

				// Classify by content so a mislabeled URL can never smuggle the wrong apply mode.
				var kind = DetectArchiveKind(archivePath);
				if (kind == ArchiveKind.Deb || kind == ArchiveKind.Rpm)
				{
					StagePackageFile(archivePath, stagedDirectory, kind);
				}
				else
				{
					// Swap payloads on package-managed installs are still refused even when the URL
					// hinted at a package: the content wins.
					var swapRefusal = ServerUpdatePackageGuard.CheckInstallDirectory(GetInstallDirectory(), PackageProbe);
					if (swapRefusal != null)
					{
						TryDeleteDirectory(stagedDirectory);
						TryDeleteFile(archivePath);
						return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.PackageManaged, swapRefusal, version);
					}
					try
					{
						var extracted = ServerUpdateTransfer.ExtractZipSafely(archivePath, stagedDirectory, ServerUpdateTransfer.IsExcludedUpdatePath);
						if (extracted == 0)
							return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.ValidationError,
								"The update archive did not contain any installable files.", version);
					}
					catch (ServerUpdateUnsafeArchiveException ex)
					{
						TryDeleteFile(archivePath);
						return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.UnsafeArchive, ex.Message, version);
					}
					catch (ServerUpdateSizeException ex)
					{
						TryDeleteDirectory(stagedDirectory);
						TryDeleteFile(archivePath);
						return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.ValidationError, ex.Message, version);
					}
				}

				WritePendingMarker(new PendingUpdateMarker
				{
					Phase = PhaseStaged,
					Version = version,
					Sha256 = sha256,
					Mode = ModePull,
					StagedPath = stagedDirectory,
					ArchivePath = archivePath,
					PreparedUtc = DateTime.UtcNow
				});

				return new ServerUpdatePrepareResult
				{
					IsSuccess = true,
					Version = version,
					Message = "The update package was downloaded, verified, and staged.",
					StagedPath = stagedDirectory
				};
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return Failure<ServerUpdatePrepareResult>(ServerUpdateErrorCodes.StorageError, ex.Message, version);
			}
			finally
			{
				Gate.Release();
			}
		}

		#endregion

		#region Push path

		public static ServerUpdatePushBeginResult BeginPushedUpdate(string version, string sha256, long size)
		{
			try
			{
				ServerUpdateTransfer.ValidateVersion(version);
				ServerUpdateTransfer.ValidateSha256(sha256);
			}
			catch (InvalidDataException ex)
			{
				return Failure<ServerUpdatePushBeginResult>(ServerUpdateErrorCodes.ValidationError, ex.Message, version);
			}

			if (size <= 0 || size > ServerUpdateTransfer.MaxArchiveSize)
				return Failure<ServerUpdatePushBeginResult>(ServerUpdateErrorCodes.ValidationError,
					$"The declared archive size must be between 1 and {ServerUpdateTransfer.MaxArchiveSize} bytes.", version);

			if (!Gate.Wait(0))
				return Failure<ServerUpdatePushBeginResult>(ServerUpdateErrorCodes.Busy, "Another Server update operation is in progress.", version);
			try
			{
				var packageRefusal = ServerUpdatePackageGuard.CheckInstallDirectory(GetInstallDirectory(), PackageProbe);
				if (packageRefusal != null)
					return Failure<ServerUpdatePushBeginResult>(ServerUpdateErrorCodes.PackageManaged, packageRefusal, version);

				ResolveStagingRoot();
				CleanupStaleStaging(ResolveStagingRoot());
				DisposePushSession();

				var archivePath = Path.Join(GetDownloadsDirectory(), "FuseCP-Server-pushed-" + Guid.NewGuid().ToString("N") + ".zip");
				Directory.CreateDirectory(Path.GetDirectoryName(archivePath));
				FileStream stream;
				try
				{
					stream = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					return Failure<ServerUpdatePushBeginResult>(ServerUpdateErrorCodes.StorageError, ex.Message, version);
				}

				pushSession = new PushSession
				{
					Version = version,
					DeclaredSha256 = sha256,
					ExpectedSize = size,
					ReceivedBytes = 0,
					StartedUtc = DateTime.UtcNow,
					LastActivityUtc = DateTime.UtcNow,
					ArchivePath = archivePath,
					Stream = stream
				};

				return new ServerUpdatePushBeginResult
				{
					IsSuccess = true,
					Version = version,
					ChunkSize = ServerUpdateTransfer.ChunkSize,
					ExpectedSize = size,
					Message = "Pushed update session started."
				};
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return Failure<ServerUpdatePushBeginResult>(ServerUpdateErrorCodes.StorageError, ex.Message, version);
			}
			finally
			{
				Gate.Release();
			}
		}

		public static ServerUpdatePushResult UploadUpdateChunk(long offset, byte[] data)
		{
			if (!Gate.Wait(0))
				return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.Busy, "Another Server update operation is in progress.", null);
			try
			{
				var session = pushSession;
				if (session == null)
					return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.NoPendingUpdate,
						"No pushed update session is active.", null);

				if (DateTime.UtcNow - session.LastActivityUtc > PushIdleTimeout)
				{
					DisposePushSession();
					return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.NoPendingUpdate,
						"The pushed update session expired due to inactivity.", null);
				}

				if (data == null || data.Length == 0)
					return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.ValidationError, "The update chunk is empty.", session.Version);

				if (offset != session.ReceivedBytes)
					return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.ValidationError,
						$"The update chunk offset {offset} does not match the expected offset {session.ReceivedBytes}.", session.Version);

				if (session.ReceivedBytes + data.Length > session.ExpectedSize)
					return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.ValidationError,
						"The update chunk exceeds the declared archive size.", session.Version);

				try
				{
					session.Stream.Seek(offset, SeekOrigin.Begin);
					session.Stream.Write(data, 0, data.Length);
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.StorageError, ex.Message, session.Version);
				}

				session.ReceivedBytes += data.Length;
				session.LastActivityUtc = DateTime.UtcNow;
				return new ServerUpdatePushResult
				{
					IsSuccess = true,
					Version = session.Version,
					ReceivedBytes = session.ReceivedBytes,
					Message = "Chunk received."
				};
			}
			finally
			{
				Gate.Release();
			}
		}

		public static ServerUpdatePushResult CompletePushedUpdate(string sha256)
		{
			if (!Gate.Wait(0))
				return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.Busy, "Another Server update operation is in progress.", null);
			try
			{
				var session = pushSession;
				if (session == null)
					return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.NoPendingUpdate,
						"No pushed update session is active.", null);

				if (DateTime.UtcNow - session.LastActivityUtc > PushIdleTimeout)
				{
					DisposePushSession();
					return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.NoPendingUpdate,
						"The pushed update session expired due to inactivity.", null);
				}

				try
				{
					ServerUpdateTransfer.ValidateSha256(sha256);
					if (!string.Equals(session.DeclaredSha256, sha256?.Trim(), StringComparison.OrdinalIgnoreCase))
						return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.ValidationError,
							"The completion checksum does not match the checksum declared at session start.", session.Version);

					session.Stream.Flush();
					session.Stream.Close();
					session.Stream = null;

					var fileInfo = new FileInfo(session.ArchivePath);
					if (fileInfo.Length != session.ExpectedSize)
						return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.ValidationError,
							$"The uploaded archive size {fileInfo.Length} does not match the declared size {session.ExpectedSize}.", session.Version);

					ServerUpdateTransfer.VerifySha256Async(session.ArchivePath, sha256).GetAwaiter().GetResult();
				}
				catch (ServerUpdateChecksumException ex)
				{
					var version = session.Version;
					DisposePushSession();
					return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.ChecksumMismatch, ex.Message, version);
				}
				catch (InvalidDataException ex)
				{
					var version = session.Version;
					DisposePushSession();
					return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.ValidationError, ex.Message, version);
				}

				var stagingRoot = ResolveStagingRoot();
				CleanupStaleStaging(stagingRoot, keepArchive: session.ArchivePath);
				var stagedDirectory = GetStagedDirectory(session.Version);

				// Same content-based classification as the pull path: native packages stage verbatim.
				var kind = DetectArchiveKind(session.ArchivePath);
				if (kind == ArchiveKind.Deb || kind == ArchiveKind.Rpm)
				{
					StagePackageFile(session.ArchivePath, stagedDirectory, kind);
				}
				else
				{
					try
					{
						var extracted = ServerUpdateTransfer.ExtractZipSafely(session.ArchivePath, stagedDirectory, ServerUpdateTransfer.IsExcludedUpdatePath);
						if (extracted == 0)
							throw new InvalidDataException("The update archive did not contain any installable files.");
					}
					catch (ServerUpdateUnsafeArchiveException ex)
					{
						DisposePushSession();
						return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.UnsafeArchive, ex.Message, session.Version);
					}
					catch (InvalidDataException ex)
					{
						TryDeleteDirectory(stagedDirectory);
						DisposePushSession();
						return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.ValidationError, ex.Message, session.Version);
					}
				}

				var version2 = session.Version;
				var archivePath = session.ArchivePath;
				WritePendingMarker(new PendingUpdateMarker
				{
					Phase = PhaseStaged,
					Version = version2,
					Sha256 = sha256,
					Mode = ModePush,
					StagedPath = stagedDirectory,
					ArchivePath = archivePath,
					PreparedUtc = DateTime.UtcNow
				});
				DisposePushSession();

				return new ServerUpdatePushResult
				{
					IsSuccess = true,
					Version = version2,
					ReceivedBytes = session.ExpectedSize,
					StagedPath = stagedDirectory,
					Message = "The pushed update package was verified and staged."
				};
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				DisposePushSession();
				return Failure<ServerUpdatePushResult>(ServerUpdateErrorCodes.StorageError, ex.Message, null);
			}
			finally
			{
				Gate.Release();
			}
		}

		private static void DisposePushSession()
		{
			var session = pushSession;
			pushSession = null;
			if (session == null) return;
			try { session.Stream?.Dispose(); } catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) { /* best effort */ }
			TryDeleteFile(session.ArchivePath);
		}

		#endregion

		#region Apply / status

		public static ServerUpdateApplyResult ApplyServerUpdate()
		{
			if (!Gate.Wait(0))
				return Failure<ServerUpdateApplyResult>(ServerUpdateErrorCodes.Busy, "Another Server update operation is in progress.", null);
			try
			{
				var marker = ReadPendingMarker();
				if (marker == null)
					return Failure<ServerUpdateApplyResult>(ServerUpdateErrorCodes.NoPendingUpdate,
						"No staged update is pending.", null);
				if (!string.Equals(marker.Phase, PhaseStaged, StringComparison.Ordinal))
					return Failure<ServerUpdateApplyResult>(ServerUpdateErrorCodes.Busy,
						$"The staged update cannot be applied in phase '{marker.Phase}'.", marker.Version);

				// Native package payloads are allowed on package-managed installs (the manager replaces
				// ownership); swap trees still refuse there to protect managed file layouts.
				if (!IsPackageStaged(marker))
				{
					var packageRefusal = ServerUpdatePackageGuard.CheckInstallDirectory(GetInstallDirectory(), PackageProbe);
					if (packageRefusal != null)
						return Failure<ServerUpdateApplyResult>(ServerUpdateErrorCodes.PackageManaged, packageRefusal, marker.Version);
				}

				if (!Directory.Exists(marker.StagedPath))
					return Failure<ServerUpdateApplyResult>(ServerUpdateErrorCodes.NoPendingUpdate,
						"The staged update directory is missing; stage the update again.", marker.Version);

				// Swap payloads must be runnable on this host before the irreversible file swap:
				// verify the payload's declared shared-framework requirements (parsed from its own
				// runtimeconfig.json files) against the runtimes installed here. Native packages
				// need no gate: Linux Agent payloads ship self-contained, and package managers
				// resolve Core/Portal runtime dependencies at install time.
				if (!IsPackageStaged(marker))
				{
					var runtimeRefusal = ServerUpdateRuntimeCheck.EvaluateStagedSwapTree(marker.StagedPath);
					if (runtimeRefusal != null)
						return Failure<ServerUpdateApplyResult>(ServerUpdateErrorCodes.RuntimePrerequisite, runtimeRefusal, marker.Version);
				}

				var stagingRoot = ResolveStagingRoot();
				marker.Phase = PhaseApplying;
				WritePendingMarker(marker);

				try
				{
					LaunchHelper(stagingRoot, marker);
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					marker.Phase = PhaseStaged;
					WritePendingMarker(marker);
					return Failure<ServerUpdateApplyResult>(ServerUpdateErrorCodes.ApplyFailed,
						$"The update helper could not be launched: {ex.Message}", marker.Version);
				}

				marker.Phase = PhaseApplyLaunched;
				WritePendingMarker(marker);

				return new ServerUpdateApplyResult
				{
					IsSuccess = true,
					Version = marker.Version,
					Phase = PhaseApplyLaunched,
					HelperLogPath = GetHelperLogPath(),
					Message = "The update helper was launched; the Server will restart itself."
				};
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return Failure<ServerUpdateApplyResult>(ServerUpdateErrorCodes.ApplyFailed, ex.Message, null);
			}
			finally
			{
				Gate.Release();
			}
		}

		private static void LaunchHelper(string stagingRoot, PendingUpdateMarker marker)
		{
			var helperDirectory = GetHelperDirectory();
			Directory.CreateDirectory(helperDirectory);
			var logPath = GetHelperLogPath();
			var resultPath = GetResultFilePath();
			TryDeleteFile(resultPath);

			var installDirectory = GetInstallDirectory();
			var mainAssembly = GetMainAssemblyPath();
			var previousDirectory = GetPreviousDirectory();

			if (System.OperatingSystem.IsWindows())
			{
				var scriptPath = Path.Join(helperDirectory, ServerUpdateHelperScripts.WindowsScriptFileName);
				File.WriteAllText(scriptPath, ServerUpdateHelperScripts.GetWindowsScript());

				var hostingMode = FuseCP.Web.Services.StartupCore.IsIIS ? "iis" : "service";
				var startInfo = new ProcessStartInfo("powershell.exe")
				{
					UseShellExecute = false,
					CreateNoWindow = true,
					RedirectStandardInput = false,
					RedirectStandardOutput = false,
					RedirectStandardError = false,
					WorkingDirectory = helperDirectory
				};
				startInfo.ArgumentList.Add("-NoProfile");
				startInfo.ArgumentList.Add("-ExecutionPolicy");
				startInfo.ArgumentList.Add("Bypass");
				startInfo.ArgumentList.Add("-File");
				startInfo.ArgumentList.Add(scriptPath);
				startInfo.ArgumentList.Add("-InstallDir");
				startInfo.ArgumentList.Add(installDirectory);
				startInfo.ArgumentList.Add("-StagedDir");
				startInfo.ArgumentList.Add(marker.StagedPath);
				startInfo.ArgumentList.Add("-PreviousDir");
				startInfo.ArgumentList.Add(previousDirectory);
				startInfo.ArgumentList.Add("-WorkDir");
				startInfo.ArgumentList.Add(stagingRoot);
				startInfo.ArgumentList.Add("-LogFile");
				startInfo.ArgumentList.Add(logPath);
				startInfo.ArgumentList.Add("-ResultFile");
				startInfo.ArgumentList.Add(resultPath);
				startInfo.ArgumentList.Add("-Version");
				startInfo.ArgumentList.Add(marker.Version);
				startInfo.ArgumentList.Add("-HostingMode");
				startInfo.ArgumentList.Add(hostingMode);
				startInfo.ArgumentList.Add("-MainAssembly");
				startInfo.ArgumentList.Add(mainAssembly);
				startInfo.ArgumentList.Add("-ServerPid");
				startInfo.ArgumentList.Add(Environment.ProcessId.ToString());

				using var process = Process.Start(startInfo)
					?? throw new InvalidOperationException("The Windows update helper could not be started.");
			}
			else
			{
				var scriptPath = Path.Join(helperDirectory, ServerUpdateHelperScripts.LinuxScriptFileName);
				File.WriteAllText(scriptPath, ServerUpdateHelperScripts.GetLinuxScript());
				try
				{
					File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
						| UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
				}
				catch (Exception ex) when (ex is PlatformNotSupportedException || ex is UnauthorizedAccessException || ex is IOException)
				{
					// The helper is invoked through /bin/bash, so the executable bit is optional.
				}

				var arguments = new List<string>
				{
					scriptPath, installDirectory, marker.StagedPath, previousDirectory, stagingRoot, logPath, resultPath,
					marker.Version, LinuxServiceUnit,
					IsPackageStaged(marker) ? "package" : "swap"
				};

				if (TryStartWithSystemdRun(arguments))
					return;

				// Fallback: fully detached nohup so the helper survives the Server restart.
				var command = "nohup /bin/bash " + string.Join(" ", arguments.Select(QuoteForBash)) + " >> " + QuoteForBash(logPath) + " 2>&1 &";
				var fallbackInfo = new ProcessStartInfo("/bin/bash", "-c " + QuoteForBash(command))
				{
					UseShellExecute = false,
					CreateNoWindow = true,
					WorkingDirectory = helperDirectory
				};
				using var process = Process.Start(fallbackInfo)
					?? throw new InvalidOperationException("The Linux update helper could not be started.");
			}
		}

		private static bool TryStartWithSystemdRun(List<string> arguments)
		{
			try
			{
				var unitName = "fusecp-agent-update-" + Guid.NewGuid().ToString("N");
				var startInfo = new ProcessStartInfo("systemd-run")
				{
					UseShellExecute = false,
					CreateNoWindow = true,
					RedirectStandardOutput = false,
					RedirectStandardError = false
				};
				startInfo.ArgumentList.Add("--collect");
				startInfo.ArgumentList.Add("--unit=" + unitName);
				foreach (var argument in arguments)
					startInfo.ArgumentList.Add(argument);
				using var process = Process.Start(startInfo);
				if (process == null) return false;

				// systemd-run fails fast on permission/unit errors; a still-running or exited-zero
				// launch means the transient unit was accepted.
				if (!process.WaitForExit(5000)) return true;
				return process.ExitCode == 0;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return false;
			}
		}

		private static string QuoteForBash(string value) => "'" + (value ?? string.Empty).Replace("'", "'\\''") + "'";

		public static ServerUpdateStatusResult GetUpdateStatus()
		{
			var pending = ReadPendingMarker();
			var result = ReadHelperResult();

			if (result != null && (pending == null || result.TimestampUtc > pending.PreparedUtc))
			{
				return new ServerUpdateStatusResult
				{
					HasUpdate = true,
					Phase = result.Status ?? PhaseNone,
					Version = result.Version ?? pending?.Version,
					Message = result.Message,
					TimestampUtc = result.TimestampUtc,
					HelperLogPath = SafeGetHelperLogPath()
				};
			}

			if (pending != null)
			{
				return new ServerUpdateStatusResult
				{
					HasUpdate = true,
					Phase = pending.Phase ?? PhaseNone,
					Version = pending.Version,
					Message = pending.Phase == PhaseStaged ? "The update package is staged and waiting to be applied." : null,
					TimestampUtc = pending.PreparedUtc,
					HelperLogPath = SafeGetHelperLogPath()
				};
			}

			return new ServerUpdateStatusResult { HasUpdate = false, Phase = PhaseNone };
		}

		private static string SafeGetHelperLogPath()
		{
			try { return GetHelperLogPath(); }
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return null;
			}
		}

		#endregion

		#region Helpers

		private static void CleanupStaleStaging(string stagingRoot, string keepArchive = null)
		{
			try
			{
				var stagedRoot = Path.Join(stagingRoot, "staged");
				if (Directory.Exists(stagedRoot))
					foreach (var directory in Directory.EnumerateDirectories(stagedRoot))
						TryDeleteDirectory(directory);

				var downloads = Path.Join(stagingRoot, "downloads");
				if (Directory.Exists(downloads))
					foreach (var file in Directory.EnumerateFiles(downloads)
						.Where(candidate => !string.Equals(candidate, keepArchive, StringComparison.OrdinalIgnoreCase)))
					{
						TryDeleteFile(file);
					}

				var oldResult = Path.Join(stagingRoot, "result.json");
				if (File.Exists(oldResult)) TryDeleteFile(oldResult);
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Stale-state cleanup is best effort.
			}
		}

		private static void TryDeleteFile(string path)
		{
			try { if (File.Exists(path)) File.Delete(path); }
			catch (IOException ex) { Trace.TraceWarning("Could not delete update staging file '{0}'. Reason: {1}", path, ex.Message); }
		}

		private static void TryDeleteDirectory(string path)
		{
			try { if (Directory.Exists(path)) Directory.Delete(path, true); }
			catch (IOException ex) { Trace.TraceWarning("Could not delete update staging directory '{0}'. Reason: {1}", path, ex.Message); }
		}

		private static T Failure<T>(string errorCode, string message, string version) where T : IServerUpdateResult, new()
		{
			return new T { IsSuccess = false, ErrorCode = errorCode, Message = message, Version = version };
		}

		#endregion
	}
}