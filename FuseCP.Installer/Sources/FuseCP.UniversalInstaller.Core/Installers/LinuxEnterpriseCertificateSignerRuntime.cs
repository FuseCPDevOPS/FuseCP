// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Mono.Unix.Native;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Readers;
using UnixFileMode = System.IO.UnixFileMode;

namespace FuseCP.UniversalInstaller;

[SupportedOSPlatform("linux")]
public static class LinuxEnterpriseCertificateSignerRuntime
{
	public const string RuntimeRoot = "/var/lib/fusecp/certificate-signer-runtime";
	public const string RecoveryRuntimeRoot = "/var/lib/fusecp/certificate-signer-recovery";
	private const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
		UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
		UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
	private const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
		UnixFileMode.GroupRead | UnixFileMode.OtherRead;
	private const FilePermissions UnsafeWrite = FilePermissions.S_IWGRP | FilePermissions.S_IWOTH;
	private const FilePermissions SpecialBits = FilePermissions.S_ISUID | FilePermissions.S_ISGID | FilePermissions.S_ISVTX;
	private const string ManifestName = ".fusecp-signer-manifest.json";
	private const string SignerKind = "signer";
	private const string RecoveryKind = "recovery";
	private const int CurrentWorkingDirectory = -100;
	private const uint RenameNoReplace = 1;
	private const uint RenameExchange = 2;

	[DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
	private static extern int RenameAt2(int oldDirectory, string oldPath, int newDirectory, string newPath, uint flags);

	[DllImport("libc", EntryPoint = "flock", SetLastError = true)]
	private static extern int Flock(int descriptor, int operation);

	private sealed class RuntimeManifest
	{
		public RuntimeManifest() { }
		public string PackageSha256 { get; set; }
		public string Kind { get; set; }
		public Dictionary<string, string> Files { get; set; }
	}

	private sealed class UpgradeJournal
	{
		public UpgradeJournal() { }
		public string PreviousSha256 { get; set; }
		public string CandidateSha256 { get; set; }
		public string StageName { get; set; }
		public bool? SignerWasRunning { get; set; }
		public bool CandidateReady { get; set; }
		public bool RollbackReady { get; set; }
	}

	public enum RecoveryState
	{
		Clean,
		Pending,
		CandidateReady,
		RollbackReady,
		Committed
	}

	public interface ISignerServiceControl
	{
		bool IsRunning { get; }
		void Stop();
		void Start();
	}

	public sealed class DownloadedFullPackage : IDisposable
	{
		private readonly string directory;
		private readonly string runtimeRoot;
		private bool disposed;
		internal DownloadedFullPackage(string directory, string runtimeRoot, string archive, string sha256)
		{
			this.directory = directory;
			this.runtimeRoot = runtimeRoot;
			Archive = archive;
			Sha256 = sha256;
		}

		public string Archive { get; }
		public string Sha256 { get; }

		public void Dispose()
		{
			if (disposed)
				return;
			ValidatePath(directory, isDirectory: true, allowSticky: false);
			Directory.Delete(directory, recursive: true);
			FlushDirectory(runtimeRoot);
			disposed = true;
		}
	}

	public sealed class RuntimeLockBusyException : IOException
	{
		internal RuntimeLockBusyException(string description)
			: base($"The signer {description} lock is held by another process.") { }
	}

	public static string CurrentAssembly(string runtimeRoot = RuntimeRoot) =>
		Path.Combine(Normalize(runtimeRoot), "current", "FuseCP.EnterpriseServer.dll");

	public static string CurrentRecoveryAssembly(string runtimeRoot = RecoveryRuntimeRoot) =>
		Path.Combine(Normalize(runtimeRoot), "current", "FuseCP.Installer.dll");

	public static bool HasPublishedRuntime(string runtimeRoot = RuntimeRoot)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer runtime must be inspected as root.");
		return EntryExists(Path.Combine(Normalize(runtimeRoot), "current"));
	}

	public static bool HasPublishedRecoveryRuntime(string runtimeRoot = RecoveryRuntimeRoot)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer recovery runtime must be inspected as root.");
		return EntryExists(Path.Combine(Normalize(runtimeRoot), "current"));
	}

	public static async Task<DownloadedFullPackage> DownloadSelectedFullPackageAsync(
		Releases releases, ComponentInfo component, string runtimeRoot = RuntimeRoot,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(releases);
		ArgumentNullException.ThrowIfNull(component);
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer runtime must be installed as root.");
		if (string.IsNullOrWhiteSpace(component.ComponentCode) || string.IsNullOrWhiteSpace(component.VersionName) ||
			string.IsNullOrWhiteSpace(component.FullFilePath) || !IsSha256(component.FullSha256) ||
			(component.Platforms & Platforms.Unix) == 0)
			throw new InvalidDataException("A selected Linux release with a full package and SHA-256 checksum is required.");
		bool sevenZip = IsSevenZip(component.FullFilePath);
		string componentCode = component.ComponentCode;
		var selected = new ComponentUpdateInfo(component);
		var originatingFile = new RemoteFile(selected, true);
		releases.EnsureSelectedSource(originatingFile);
		cancellationToken.ThrowIfCancellationRequested();
		ComponentUpdateInfo matching = await releases.GetReleaseFileInfoAsync(
			componentCode, selected.VersionName, originatingFile);
		if (matching == null || !string.Equals(matching.VersionName, selected.VersionName, StringComparison.Ordinal) ||
			!string.Equals(matching.FullFilePath, selected.FullFilePath, StringComparison.Ordinal) ||
			!string.Equals(matching.FullSha256, selected.FullSha256, StringComparison.OrdinalIgnoreCase) ||
			(matching.Platforms & Platforms.Unix) == 0)
			throw new InvalidDataException("The selected release no longer matches its full package metadata.");
		var fullPackage = new RemoteFile(matching, true);
		releases.EnsureSelectedSource(fullPackage);
		cancellationToken.ThrowIfCancellationRequested();
		runtimeRoot = Normalize(runtimeRoot);
		EnsureRuntimeRoot(runtimeRoot);
		string directory = Path.Combine(runtimeRoot, ".download-" + Guid.NewGuid().ToString("N"));
		if (Syscall.mkdir(directory, FilePermissions.S_IRWXU) != 0)
			throw new IOException($"Could not create the private signer download directory: {Stdlib.GetLastError()}.");
		bool complete = false;
		try
		{
			string archive = Path.Combine(directory, sevenZip ? "package.7z" : "package.zip");
			await releases.GetFileAsync(fullPackage, archive, cancellationToken: cancellationToken);
			File.SetUnixFileMode(archive, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			using (var file = File.OpenRead(archive))
			{
				byte[] actual = await SHA256.HashDataAsync(file, cancellationToken);
				if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(selected.FullSha256)))
					throw new InvalidDataException("The full signer package SHA-256 checksum does not match.");
			}
			cancellationToken.ThrowIfCancellationRequested();
			complete = true;
			return new DownloadedFullPackage(directory, runtimeRoot, archive, selected.FullSha256);
		}
		finally
		{
			if (!complete)
				Directory.Delete(directory, recursive: true);
		}
	}

	public static void EnsureFresh(string runtimeRoot = RuntimeRoot)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer runtime must be installed as root.");
		runtimeRoot = Normalize(runtimeRoot);
		EnsureRuntimeRoot(runtimeRoot);
		using var lease = AcquireUpgradeLease(runtimeRoot);
		RejectUpgradeState(runtimeRoot);
		string current = Path.Combine(runtimeRoot, "current");
		if (Syscall.lstat(current, out _) == 0)
			throw new InvalidOperationException("An isolated signer runtime already exists; automated upgrade is not yet available.");
		if (Stdlib.GetLastError() != Errno.ENOENT)
			throw new IOException($"Could not inspect the current signer runtime: {Stdlib.GetLastError()}.");
	}

	public static string Stage(string source, string runtimeRoot = RuntimeRoot)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer runtime must be installed as root.");
		source = Normalize(source);
		runtimeRoot = Normalize(runtimeRoot);
		ValidatePath(source, isDirectory: true, allowSticky: false);
		EnsureRuntimeRoot(runtimeRoot);

		string stage = Path.Combine(runtimeRoot, ".stage-" + Guid.NewGuid().ToString("N"));
		if (Syscall.mkdir(stage, FilePermissions.S_IRWXU) != 0)
			throw new IOException($"Could not create the isolated signer staging directory: {Stdlib.GetLastError()}.");
		bool complete = false;
		try
		{
			CopyCodeTree(source, stage);
			RequireRuntimeFiles(stage);
			File.SetUnixFileMode(stage, DirectoryMode);
			FlushDirectory(stage);
			complete = true;
			return stage;
		}
		finally
		{
			if (!complete)
				Directory.Delete(stage, recursive: true);
		}
	}

	public static string StageVerifiedZip(string archive, string sha256, string sourcePrefix, string runtimeRoot = RuntimeRoot)
		=> StageVerifiedArchive(archive, sha256, sourcePrefix, runtimeRoot, SignerKind, sevenZip: false);

	public static string StageVerifiedRecoveryZip(string archive, string sha256, string sourcePrefix, string runtimeRoot)
		=> StageVerifiedArchive(archive, sha256, sourcePrefix, runtimeRoot, RecoveryKind, sevenZip: false);

	public static string StageVerifiedArchive(string archive, string sha256, string sourcePrefix, string runtimeRoot = RuntimeRoot)
		=> StageVerifiedArchive(archive, sha256, sourcePrefix, runtimeRoot, SignerKind, IsSevenZip(archive));

	public static string StageVerifiedRecoveryArchive(string archive, string sha256, string sourcePrefix, string runtimeRoot)
		=> StageVerifiedArchive(archive, sha256, sourcePrefix, runtimeRoot, RecoveryKind, IsSevenZip(archive));

	private static bool IsSevenZip(string archive)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(archive);
		string extension = Path.GetExtension(archive);
		if (extension.Equals(".7z", StringComparison.OrdinalIgnoreCase))
			return true;
		if (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
			return false;
		throw new InvalidDataException("The signer package must be a ZIP or 7z archive.");
	}

	private static string StageVerifiedArchive(string archive, string sha256, string sourcePrefix, string runtimeRoot,
		string kind, bool sevenZip)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer runtime must be installed as root.");
		archive = Normalize(archive);
		runtimeRoot = Normalize(runtimeRoot);
		if (sha256 == null || sha256.Length != 64 || !System.Text.RegularExpressions.Regex.IsMatch(sha256, @"\A[0-9a-fA-F]{64}\z"))
			throw new InvalidDataException("A valid SHA-256 checksum is required for the signer package.");
		if (string.IsNullOrEmpty(sourcePrefix) || sourcePrefix.StartsWith('/') ||
			sourcePrefix.EndsWith('/') || sourcePrefix.Contains('\\'))
			throw new InvalidDataException("The signer package source prefix is invalid.");
		foreach (string part in sourcePrefix.Split('/'))
			if (part.Length == 0 || part == "." || part == "..")
				throw new InvalidDataException("The signer package source prefix is invalid.");

		EnsureRuntimeRoot(runtimeRoot);
		string stage = Path.Combine(runtimeRoot, ".stage-" + Guid.NewGuid().ToString("N"));
		if (Syscall.mkdir(stage, FilePermissions.S_IRWXU) != 0)
			throw new IOException($"Could not create the isolated signer staging directory: {Stdlib.GetLastError()}.");
		string privateArchive = Path.Combine(stage, ".package");
		bool complete = false;
		try
		{
			int descriptor = Syscall.open(archive, OpenFlags.O_RDONLY | OpenFlags.O_CLOEXEC |
				OpenFlags.O_NOFOLLOW | OpenFlags.O_NONBLOCK);
			if (descriptor < 0)
				throw new IOException($"Could not open signer package: {Stdlib.GetLastError()}.");
			using (var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true))
			{
				if (Syscall.fstat(descriptor, out Stat stat) != 0)
					throw new IOException($"Could not inspect signer package: {Stdlib.GetLastError()}.");
				if ((stat.st_mode & FilePermissions.S_IFMT) != FilePermissions.S_IFREG)
					throw new InvalidDataException("The signer package must be a regular file.");
				using var input = new FileStream(handle, FileAccess.Read);
				using var output = new FileStream(privateArchive, System.IO.FileMode.CreateNew, FileAccess.Write, FileShare.None);
				input.CopyTo(output);
				output.Flush(flushToDisk: true);
			}

			using (var package = new FileStream(privateArchive, System.IO.FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(package), Convert.FromHexString(sha256)))
					throw new InvalidDataException("The signer package SHA-256 checksum does not match.");
				package.Position = 0;
				var files = new Dictionary<string, string>(StringComparer.Ordinal);
				string prefix = sourcePrefix + "/";
				if (sevenZip)
				{
					using var archiveFile = SevenZipArchive.OpenArchive(package, new ReaderOptions { LeaveStreamOpen = true });
					using var reader = archiveFile.ExtractAllEntries();
					while (reader.MoveToNextEntry())
					{
						var entry = reader.Entry;
						if (entry is not SevenZipArchiveEntry sevenEntry || !sevenEntry.IsComplete ||
							sevenEntry.IsAnti || sevenEntry.IsEncrypted || sevenEntry.IsSplitAfter)
							throw new InvalidDataException("The signer package contains an incomplete or unsupported 7z entry.");
						// Attrib omits Unix file-type bits; ExtendedAttrib retains them.
						int attributes = sevenEntry.ExtendedAttrib ?? entry.Attrib ?? 0;
						int type = (attributes >> 16) & 0xF000;
						StageArchiveEntry(stage, prefix, entry.Key?.Replace('\\', '/'), entry.IsDirectory,
							!string.IsNullOrEmpty(entry.LinkTarget) || (type != 0 && type != (entry.IsDirectory ? 0x4000 : 0x8000)),
							kind, files, reader.OpenEntryStream);
					}
				}
				else
				{
					using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
					foreach (ZipArchiveEntry entry in zip.Entries)
					{
						bool directory = entry.FullName.EndsWith('/');
						int type = (entry.ExternalAttributes >> 16) & 0xF000;
						StageArchiveEntry(stage, prefix, entry.FullName, directory,
							type != 0 && type != (directory ? 0x4000 : 0x8000), kind, files, entry.Open);
					}
				}
				string manifestPath = Path.Combine(stage, ManifestName);
				using var manifestFile = new FileStream(manifestPath, System.IO.FileMode.CreateNew, FileAccess.Write, FileShare.None);
				JsonSerializer.Serialize(manifestFile, new RuntimeManifest
				{
					PackageSha256 = sha256.ToUpperInvariant(),
					Kind = kind,
					Files = files
				});
				File.SetUnixFileMode(manifestPath, FileMode);
				manifestFile.Flush(flushToDisk: true);
			}
			File.Delete(privateArchive);
			RequireRuntimeFiles(stage, kind);
			FlushCodeDirectories(stage);
			File.SetUnixFileMode(stage, DirectoryMode);
			FlushDirectory(stage);
			VerifyRuntimeAndGetPackageHash(stage, sha256, kind);
			complete = true;
			return stage;
		}
		finally
		{
			if (!complete)
				Directory.Delete(stage, recursive: true);
		}
	}

	private static void StageArchiveEntry(string stage, string prefix, string name, bool directory, bool special,
		string kind, Dictionary<string, string> files, Func<Stream> open)
	{
		if (name == null)
			throw new InvalidDataException("The signer package contains an entry without a name.");
		if (!name.StartsWith(prefix, StringComparison.Ordinal))
			return;
		string relative = name.Substring(prefix.Length);
		if (relative.Length == 0)
			return;
		if (directory && relative.EndsWith('/'))
			relative = relative.Substring(0, relative.Length - 1);
		if (relative.Length == 0 || relative.Contains('\\'))
			throw new InvalidDataException("The signer package contains an invalid entry path.");
		foreach (string part in relative.Split('/'))
			if (part.Length == 0 || part == "." || part == "..")
				throw new InvalidDataException("The signer package contains an invalid entry path.");
		if (special)
			throw new InvalidDataException("The signer package contains a linked or special entry.");
		if (directory || !IsRuntimeFile(relative, kind))
			return;
		if (files.ContainsKey(relative))
			throw new InvalidDataException($"The signer package contains a duplicate runtime file '{relative}'.");
		string destination = Path.Combine(stage, relative.Replace('/', Path.DirectorySeparatorChar));
		string parent = Path.GetDirectoryName(destination)
			?? throw new InvalidDataException("The signer package entry has no parent.");
		Directory.CreateDirectory(parent, DirectoryMode);
		using (var input = open())
		using (var output = new FileStream(destination, System.IO.FileMode.CreateNew, FileAccess.Write, FileShare.None))
		{
			input.CopyTo(output);
			File.SetUnixFileMode(destination, FileMode);
			output.Flush(flushToDisk: true);
		}
		using var stagedFile = File.OpenRead(destination);
		files.Add(relative, Convert.ToHexString(SHA256.HashData(stagedFile)));
	}

	public static void VerifyVerifiedRuntime(string directory, string expectedPackageSha256 = null)
		=> VerifyRuntimeAndGetPackageHash(directory, expectedPackageSha256);

	public static void VerifyVerifiedRecoveryRuntime(string directory, string expectedPackageSha256 = null)
		=> VerifyRuntimeAndGetPackageHash(directory, expectedPackageSha256, RecoveryKind);

	public static string GetVerifiedRecoveryPackageSha256(string directory) =>
		VerifyRuntimeAndGetPackageHash(directory, kind: RecoveryKind);

	private static string VerifyRuntimeAndGetPackageHash(string directory, string expectedPackageSha256 = null, string kind = SignerKind)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer runtime must be verified as root.");
		directory = Normalize(directory);
		ValidatePath(directory, isDirectory: true, allowSticky: false);
		string manifestPath = Path.Combine(directory, ManifestName);
		ValidatePath(manifestPath, isDirectory: false, allowSticky: false);
		RuntimeManifest manifest;
		try
		{
			using var file = File.OpenRead(manifestPath);
			manifest = JsonSerializer.Deserialize<RuntimeManifest>(file);
		}
		catch (JsonException ex)
		{
			throw new InvalidDataException("The signer runtime integrity manifest is invalid.", ex);
		}
		if (manifest?.Files == null || !IsSha256(manifest.PackageSha256) ||
			!string.Equals(manifest.Kind ?? SignerKind, kind, StringComparison.Ordinal) ||
			(expectedPackageSha256 != null &&
			 (!IsSha256(expectedPackageSha256) ||
			  !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(manifest.PackageSha256),
				  Convert.FromHexString(expectedPackageSha256)))))
			throw new InvalidDataException("The signer runtime package checksum is invalid or does not match.");
		var remaining = new Dictionary<string, string>(manifest.Files, StringComparer.Ordinal);
		VerifyRuntimeTree(directory, directory, remaining, kind);
		if (remaining.Count != 0)
			throw new InvalidDataException("The signer runtime is missing files listed in its integrity manifest.");
		RequireRuntimeFiles(directory, kind);
		return manifest.PackageSha256;
	}

	private static void VerifyRuntimeTree(string root, string directory, Dictionary<string, string> remaining, string kind)
	{
		foreach (string path in Directory.EnumerateFileSystemEntries(directory))
		{
			if (Syscall.lstat(path, out Stat stat) != 0)
				throw new IOException($"Could not inspect signer runtime entry '{path}': {Stdlib.GetLastError()}.");
			FilePermissions type = stat.st_mode & FilePermissions.S_IFMT;
			if (type == FilePermissions.S_IFDIR)
			{
				ValidateEntry(path, stat, isDirectory: true, allowSticky: false);
				VerifyRuntimeTree(root, path, remaining, kind);
				continue;
			}
			ValidateEntry(path, stat, isDirectory: false, allowSticky: false);
			string relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
			if (relative == ManifestName)
				continue;
			if (!IsRuntimeFile(relative, kind) || !remaining.Remove(relative, out string hash) || !IsSha256(hash))
				throw new InvalidDataException($"The signer runtime contains an unlisted or invalid file '{relative}'.");
			using var file = File.OpenRead(path);
			if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), Convert.FromHexString(hash)))
				throw new InvalidDataException($"The signer runtime file '{relative}' does not match its integrity manifest.");
		}
	}

	private static bool IsSha256(string value) =>
		value != null && value.Length == 64 &&
		System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[0-9a-fA-F]{64}\z");

	public static void PublishVerifiedFresh(string stage, string packageSha256, string runtimeRoot = RuntimeRoot)
	{
		if (!IsSha256(packageSha256))
			throw new InvalidDataException("A valid signer package SHA-256 checksum is required.");
		VerifyVerifiedRuntime(stage, packageSha256);
		PublishFresh(stage, runtimeRoot);
	}

	public static void PublishVerifiedRecoveryFresh(string stage, string packageSha256, string runtimeRoot)
	{
		if (!IsSha256(packageSha256))
			throw new InvalidDataException("A valid recovery package SHA-256 checksum is required.");
		VerifyVerifiedRecoveryRuntime(stage, packageSha256);
		PublishFresh(stage, runtimeRoot);
	}

	public static void ReplaceVerifiedRecovery(string stage, string packageSha256, string runtimeRoot)
	{
		if (!IsSha256(packageSha256))
			throw new InvalidDataException("A valid recovery package SHA-256 checksum is required.");
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer runtime must be installed as root.");
		stage = Normalize(stage);
		runtimeRoot = Normalize(runtimeRoot);
		using var updateLock = AcquireExclusiveLock(runtimeRoot, ".recovery-runtime-lock", "recovery runtime update");
		if (!string.Equals(Path.GetDirectoryName(stage), runtimeRoot, StringComparison.Ordinal) ||
			!IsStageName(Path.GetFileName(stage)))
			throw new InvalidOperationException("The signer recovery staging directory is invalid.");
		ValidatePath(runtimeRoot, isDirectory: true, allowSticky: false);
		ValidatePath(stage, isDirectory: true, allowSticky: false);
		string current = Path.Combine(runtimeRoot, "current");
		string previousSha256 = GetVerifiedRecoveryPackageSha256(current);
		VerifyVerifiedRecoveryRuntime(stage, packageSha256);

		int result;
		try
		{
			result = RenameAt2(CurrentWorkingDirectory, stage, CurrentWorkingDirectory, current, RenameExchange);
		}
		catch (EntryPointNotFoundException ex)
		{
			throw new PlatformNotSupportedException("Atomic recovery runtime exchange is unavailable on this Linux system.", ex);
		}
		if (result != 0)
			throw new IOException($"Could not atomically update the signer recovery runtime: errno {Marshal.GetLastPInvokeError()}.");

		FlushDirectory(runtimeRoot);
		VerifyVerifiedRecoveryRuntime(current, packageSha256);
		VerifyVerifiedRecoveryRuntime(stage, previousSha256);
		Directory.Delete(stage, recursive: true);
		FlushDirectory(runtimeRoot);
	}

	public static UpgradeLease AcquireUpgradeLease(string runtimeRoot = RuntimeRoot)
	{
		runtimeRoot = Normalize(runtimeRoot);
		return new UpgradeLease(runtimeRoot, AcquireExclusiveLock(runtimeRoot, ".upgrade-lock", "upgrade"));
	}

	// Hold across the entire upgrade, including any unlocked signer start.
	public static IDisposable AcquireUpgradeLifetime(string runtimeRoot = RuntimeRoot) =>
		AcquireExclusiveLock(runtimeRoot, ".lifetime-lock", "upgrade lifetime");

	private static SafeFileHandle AcquireExclusiveLock(string runtimeRoot, string lockName, string description)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer runtime must be managed as root.");
		runtimeRoot = Normalize(runtimeRoot);
		EnsureRuntimeRoot(runtimeRoot);
		string path = Path.Combine(runtimeRoot, lockName);
		int descriptor = Syscall.open(path, OpenFlags.O_CREAT | OpenFlags.O_RDWR | OpenFlags.O_CLOEXEC |
			OpenFlags.O_NOFOLLOW | OpenFlags.O_NONBLOCK, FilePermissions.S_IRUSR | FilePermissions.S_IWUSR);
		if (descriptor < 0)
			throw new IOException($"Could not open the signer {description} lock: {Stdlib.GetLastError()}.");
		var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
		try
		{
			if (Syscall.fstat(descriptor, out Stat stat) != 0)
				throw new IOException($"Could not inspect the signer {description} lock: {Stdlib.GetLastError()}.");
			ValidateEntry(path, stat, isDirectory: false, allowSticky: false);
			if (Flock(descriptor, 2 | 4) != 0)
			{
				int error = Marshal.GetLastPInvokeError();
				if (error == (int)Errno.EAGAIN)
					throw new RuntimeLockBusyException(description);
				throw new IOException($"Could not acquire the signer {description} lock: errno {error}.");
			}
			return handle;
		}
		catch
		{
			handle.Dispose();
			throw;
		}
	}

	public static void RecoverInterruptedUpgrade(ISignerServiceControl service, string runtimeRoot = RuntimeRoot)
	{
		ArgumentNullException.ThrowIfNull(service);
		runtimeRoot = Normalize(runtimeRoot);
		using var recoveryLock = AcquireExclusiveLock(runtimeRoot, ".recovery-lock", "recovery");
		using var lifetime = AcquireUpgradeLifetime(runtimeRoot);
		RecoveryState state;
		bool wasRunning;
		using (var lease = AcquireUpgradeLease(runtimeRoot))
		{
			state = lease.GetRecoveryState();
			if (state == RecoveryState.Clean)
				return;
			wasRunning = lease.WasSignerRunningBeforeUpgrade();
			if (state == RecoveryState.Pending || state == RecoveryState.CandidateReady)
			{
				service.Stop();
				lease.RestorePrevious();
				state = RecoveryState.RollbackReady;
			}
			else if (state == RecoveryState.RollbackReady && !wasRunning)
				service.Stop();
		}

		if (wasRunning && !service.IsRunning)
			service.Start();

		using (var lease = AcquireUpgradeLease(runtimeRoot))
		{
			if (lease.GetRecoveryState() != state ||
				lease.WasSignerRunningBeforeUpgrade() != wasRunning)
				throw new InvalidOperationException("The signer runtime recovery state changed while restoring the service.");
			if (wasRunning && !service.IsRunning)
				throw new InvalidOperationException("The signer service did not resume after runtime recovery.");
			if (state == RecoveryState.RollbackReady)
				lease.FinishRollback();
			else
				lease.FinishCommitted();
		}
	}

	public static void EnsureSignerMayStart(string runtimeRoot = RuntimeRoot)
	{
		using var lease = AcquireUpgradeLease(runtimeRoot);
		if (!lease.CanStartSigner())
			throw new InvalidOperationException("The signer runtime upgrade is awaiting recovery; signer startup is blocked.");
	}

	public static void WatchForInterruptedUpgrades(ISignerServiceControl service, CancellationToken cancellation,
		string runtimeRoot = RuntimeRoot)
	{
		ArgumentNullException.ThrowIfNull(service);
		while (!cancellation.IsCancellationRequested)
		{
			try
			{
				RecoverInterruptedUpgrade(service, runtimeRoot);
			}
			catch (RuntimeLockBusyException)
			{
				// A live upgrade or another recovery owns the lock; retry without disturbing it.
			}
			if (cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
				break;
		}
	}

	public sealed class UpgradeLease : IDisposable
	{
		private readonly string root;
		private readonly SafeFileHandle handle;
		private string Current => Path.Combine(root, "current");
		private string Previous => Path.Combine(root, ".upgrade-previous");
		private string Failed => Path.Combine(root, ".upgrade-failed");
		private string Pending => Path.Combine(root, ".upgrade-pending");
		private string Committed => Path.Combine(root, ".upgrade-committed");

		internal UpgradeLease(string root, SafeFileHandle handle)
		{
			this.root = root;
			this.handle = handle;
		}

		public RecoveryState GetRecoveryState()
		{
			CheckOpen();
			bool pending = EntryExists(Pending);
			bool committed = EntryExists(Committed);
			bool previous = EntryExists(Previous);
			bool failed = EntryExists(Failed);
			if (pending && !committed)
			{
				bool current = EntryExists(Current);
				if ((!current && !previous) || (current && previous && failed))
					throw new InvalidOperationException("The signer runtime upgrade contains conflicting or orphaned recovery state.");
				UpgradeJournal journal = ReadJournal(Pending);
				if (journal.RollbackReady && journal.CandidateReady)
					throw new InvalidOperationException("The signer runtime upgrade journal contains conflicting states.");
				if (journal.RollbackReady)
				{
					if (!current || previous || failed || EntryExists(Path.Combine(root, journal.StageName)))
						throw new InvalidOperationException("The signer runtime rollback-ready state is inconsistent.");
					VerifyVerifiedRuntime(Current, journal.PreviousSha256);
					return RecoveryState.RollbackReady;
				}
				if (journal.CandidateReady && current && previous && !failed)
				{
					if (EntryExists(Path.Combine(root, journal.StageName)))
						throw new InvalidOperationException("The signer runtime candidate-ready state is inconsistent.");
					return RecoveryState.CandidateReady;
				}
				return RecoveryState.Pending;
			}
			if (committed && !pending && !failed)
			{
				UpgradeJournal journal = ReadJournal(Committed);
				if (journal.RollbackReady || !journal.CandidateReady)
					throw new InvalidOperationException("The committed signer upgrade has invalid rollback state.");
				VerifyVerifiedRuntime(Current, journal.CandidateSha256);
				return RecoveryState.Committed;
			}
			if (!pending && !committed && !previous && !failed)
				return RecoveryState.Clean;
			throw new InvalidOperationException("The signer runtime upgrade contains conflicting or orphaned recovery state.");
		}

		public bool CanStartSigner()
		{
			RecoveryState state = GetRecoveryState();
			if (state == RecoveryState.Pending)
				return false;
			if (state == RecoveryState.CandidateReady)
			{
				UpgradeJournal journal = ReadJournal(Pending);
				VerifyVerifiedRuntime(Current, journal.CandidateSha256);
				VerifyVerifiedRuntime(Previous, journal.PreviousSha256);
				return journal.SignerWasRunning.Value;
			}
			if (state == RecoveryState.RollbackReady)
				return ReadJournal(Pending).SignerWasRunning.Value;
			if (state == RecoveryState.Clean)
				VerifyVerifiedRuntime(Current);
			return true;
		}

		public bool WasSignerRunningBeforeUpgrade()
		{
			RecoveryState state = GetRecoveryState();
			if (state == RecoveryState.Clean)
				throw new InvalidOperationException("No signer runtime upgrade is awaiting recovery.");
			return ReadJournal(state == RecoveryState.Committed ? Committed : Pending).SignerWasRunning.Value;
		}

		public void Prepare(string stage, string candidateSha256, bool signerWasRunning)
		{
			CheckOpen();
			stage = Normalize(stage);
			string stageName = Path.GetFileName(stage);
			if (!string.Equals(Path.GetDirectoryName(stage), root, StringComparison.Ordinal) ||
				!IsStageName(stageName) || !IsSha256(candidateSha256))
				throw new InvalidOperationException("The signer upgrade candidate is invalid.");
			foreach (string path in new[] { Pending, Committed, Previous, Failed })
				if (EntryExists(path))
					throw new InvalidOperationException("A previous signer runtime upgrade needs recovery.");
			string previousSha256 = VerifyRuntimeAndGetPackageHash(Current);
			VerifyVerifiedRuntime(stage, candidateSha256);
			var journal = new UpgradeJournal
			{
				PreviousSha256 = previousSha256,
				CandidateSha256 = candidateSha256,
				StageName = stageName,
				SignerWasRunning = signerWasRunning
			};
			WritePendingJournal(journal, replace: false);
		}

		public bool PrepareAndStopSigner(string stage, string candidateSha256, ISignerServiceControl service)
		{
			CheckOpen();
			ArgumentNullException.ThrowIfNull(service);
			bool signerWasRunning = service.IsRunning;
			Prepare(stage, candidateSha256, signerWasRunning);
			service.Stop();
			return signerWasRunning;
		}

		public void SwitchToCandidate()
		{
			CheckOpen();
			UpgradeJournal journal = ReadJournal(Pending);
			if (journal.RollbackReady || journal.CandidateReady || EntryExists(Committed) ||
				EntryExists(Previous) || EntryExists(Failed))
				throw new InvalidOperationException("The signer upgrade requires recovery before switching.");
			string stage = Path.Combine(root, journal.StageName);
			VerifyVerifiedRuntime(Current, journal.PreviousSha256);
			VerifyVerifiedRuntime(stage, journal.CandidateSha256);
			RenameExclusive(Current, Previous);
			FlushDirectory(root);
			RenameExclusive(stage, Current);
			FlushDirectory(root);
			journal.CandidateReady = true;
			WritePendingJournal(journal, replace: true);
		}

		public bool RestorePrevious()
		{
			CheckOpen();
			if (EntryExists(Committed))
				throw new InvalidOperationException("The signer upgrade has already committed.");
			UpgradeJournal journal = ReadJournal(Pending);
			if (journal.RollbackReady)
			{
				if (GetRecoveryState() != RecoveryState.RollbackReady)
					throw new InvalidOperationException("The signer runtime rollback-ready state is inconsistent.");
				return journal.SignerWasRunning.Value;
			}
			if (EntryExists(Previous))
			{
				VerifyVerifiedRuntime(Previous, journal.PreviousSha256);
				if (EntryExists(Current))
				{
					if (EntryExists(Failed))
						throw new InvalidOperationException("The signer upgrade contains conflicting runtime directories.");
					ValidatePath(Current, isDirectory: true, allowSticky: false);
					RenameExclusive(Current, Failed);
					FlushDirectory(root);
				}
				RenameExclusive(Previous, Current);
				FlushDirectory(root);
			}
			VerifyVerifiedRuntime(Current, journal.PreviousSha256);
			DeleteRuntimeDirectory(Failed);
			DeleteRuntimeDirectory(Path.Combine(root, journal.StageName));
			if (!journal.RollbackReady)
			{
				journal.CandidateReady = false;
				journal.RollbackReady = true;
				WritePendingJournal(journal, replace: true);
			}
			return journal.SignerWasRunning.Value;
		}

		public void FinishRollback()
		{
			CheckOpen();
			UpgradeJournal journal = ReadJournal(Pending);
			if (!journal.RollbackReady || EntryExists(Committed) || EntryExists(Previous) || EntryExists(Failed) ||
				EntryExists(Path.Combine(root, journal.StageName)))
				throw new InvalidOperationException("The signer runtime rollback is not complete.");
			VerifyVerifiedRuntime(Current, journal.PreviousSha256);
			File.Delete(Pending);
			FlushDirectory(root);
		}

		public void Commit()
		{
			CheckOpen();
			UpgradeJournal journal = ReadJournal(Pending);
			if (journal.RollbackReady || !journal.CandidateReady || EntryExists(Committed) || EntryExists(Failed))
				throw new InvalidOperationException("The signer upgrade cannot be committed in its current state.");
			if (GetRecoveryState() != RecoveryState.CandidateReady)
				throw new InvalidOperationException("The signer runtime candidate is not ready to commit.");
			VerifyVerifiedRuntime(Current, journal.CandidateSha256);
			VerifyVerifiedRuntime(Previous, journal.PreviousSha256);
			RenameExclusive(Pending, Committed);
			FlushDirectory(root);
			FinishCommitted();
		}

		public void FinishCommitted()
		{
			CheckOpen();
			if (EntryExists(Pending) || EntryExists(Failed))
				throw new InvalidOperationException("The committed signer upgrade has conflicting state.");
			UpgradeJournal journal = ReadJournal(Committed);
			VerifyVerifiedRuntime(Current, journal.CandidateSha256);
			DeleteRuntimeDirectory(Previous);
			File.Delete(Committed);
			FlushDirectory(root);
		}

		private UpgradeJournal ReadJournal(string path)
		{
			ValidatePath(path, isDirectory: false, allowSticky: false);
			UpgradeJournal journal;
			try
			{
				using var file = File.OpenRead(path);
				journal = JsonSerializer.Deserialize<UpgradeJournal>(file);
			}
			catch (JsonException ex)
			{
				throw new InvalidDataException("The signer upgrade journal is invalid.", ex);
			}
			if (journal == null || !IsSha256(journal.PreviousSha256) ||
				!IsSha256(journal.CandidateSha256) || !IsStageName(journal.StageName) ||
				!journal.SignerWasRunning.HasValue)
				throw new InvalidDataException("The signer upgrade journal is invalid.");
			return journal;
		}

		private void WritePendingJournal(UpgradeJournal journal, bool replace)
		{
			string temporary = Path.Combine(root, ".upgrade-journal-" + Guid.NewGuid().ToString("N"));
			try
			{
				using (var file = new FileStream(temporary, System.IO.FileMode.CreateNew, FileAccess.Write, FileShare.None))
				{
					File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
					JsonSerializer.Serialize(file, journal);
					file.Flush(flushToDisk: true);
				}
				if (replace)
				{
					ValidatePath(Pending, isDirectory: false, allowSticky: false);
					if (Syscall.rename(temporary, Pending) != 0)
						throw new IOException($"Could not update the signer upgrade journal: {Stdlib.GetLastError()}.");
				}
				else
					RenameExclusive(temporary, Pending);
				FlushDirectory(root);
			}
			finally
			{
				if (File.Exists(temporary))
					File.Delete(temporary);
			}
		}

		private void DeleteRuntimeDirectory(string path)
		{
			if (!EntryExists(path))
				return;
			ValidatePath(path, isDirectory: true, allowSticky: false);
			Directory.Delete(path, recursive: true);
			FlushDirectory(root);
		}

		private void CheckOpen() => ObjectDisposedException.ThrowIf(handle.IsClosed, this);
		public void Dispose() => handle.Dispose();
	}

	private static bool IsStageName(string name) =>
		name != null && name.StartsWith(".stage-", StringComparison.Ordinal) &&
		Guid.TryParseExact(name.Substring(".stage-".Length), "N", out _);

	private static bool EntryExists(string path)
	{
		if (Syscall.lstat(path, out _) == 0)
			return true;
		Errno error = Stdlib.GetLastError();
		if (error == Errno.ENOENT)
			return false;
		throw new IOException($"Could not inspect signer runtime path '{path}': {error}.");
	}

	private static void RejectUpgradeState(string root)
	{
		foreach (string name in new[] { ".upgrade-pending", ".upgrade-committed", ".upgrade-previous", ".upgrade-failed" })
			if (EntryExists(Path.Combine(root, name)))
				throw new InvalidOperationException("A previous signer runtime upgrade needs recovery.");
	}

	private static void RenameExclusive(string source, string destination)
	{
		int result;
		try
		{
			result = RenameAt2(CurrentWorkingDirectory, source, CurrentWorkingDirectory, destination, RenameNoReplace);
		}
		catch (EntryPointNotFoundException ex)
		{
			throw new PlatformNotSupportedException("Atomic no-replace publication is unavailable on this Linux system.", ex);
		}
		if (result != 0)
			throw new IOException($"Could not atomically rename signer runtime path '{source}': errno {Marshal.GetLastPInvokeError()}.");
	}

	private static void FlushCodeDirectories(string directory)
	{
		foreach (string child in Directory.EnumerateDirectories(directory))
		{
			File.SetUnixFileMode(child, DirectoryMode);
			FlushCodeDirectories(child);
		}
		FlushDirectory(directory);
	}

	private static void RequireRuntimeFiles(string stage, string kind = SignerKind)
	{
		string[] names = kind == RecoveryKind
			? new[] { "FuseCP.Installer.dll", "FuseCP.Installer.deps.json",
				"FuseCP.Installer.runtimeconfig.json", "FuseCP.UniversalInstaller.Core.dll",
				"Mono.Posix.dll", "Mono.Unix.dll", "libMono.Unix.so" }
			: new[]
		{
			"FuseCP.EnterpriseServer.dll",
			"FuseCP.EnterpriseServer.Code.dll",
			"FuseCP.EnterpriseServer.deps.json",
			"FuseCP.EnterpriseServer.runtimeconfig.json"
		};
		foreach (string name in names)
			if (!File.Exists(Path.Combine(stage, name)))
				throw new InvalidDataException($"The trusted package is missing {kind} runtime file '{name}'.");
	}

	public static void PublishFresh(string stage, string runtimeRoot = RuntimeRoot)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer runtime must be installed as root.");
		stage = Normalize(stage);
		runtimeRoot = Normalize(runtimeRoot);
		using var lease = AcquireUpgradeLease(runtimeRoot);
		RejectUpgradeState(runtimeRoot);
		if (!string.Equals(Path.GetDirectoryName(stage), runtimeRoot, StringComparison.Ordinal) ||
			!Path.GetFileName(stage).StartsWith(".stage-", StringComparison.Ordinal))
			throw new InvalidOperationException("The signer runtime staging directory is invalid.");
		ValidatePath(runtimeRoot, isDirectory: true, allowSticky: false);
		ValidatePath(stage, isDirectory: true, allowSticky: false);
		string current = Path.Combine(runtimeRoot, "current");
		if (Syscall.lstat(current, out _) == 0)
			throw new InvalidOperationException("An isolated signer runtime already exists; automated upgrade is not yet available.");
		if (Stdlib.GetLastError() != Errno.ENOENT)
			throw new IOException($"Could not inspect the current signer runtime: {Stdlib.GetLastError()}.");
		int result;
		try
		{
			result = RenameAt2(CurrentWorkingDirectory, stage, CurrentWorkingDirectory, current, RenameNoReplace);
		}
		catch (EntryPointNotFoundException ex)
		{
			throw new PlatformNotSupportedException("Atomic no-replace publication is unavailable on this Linux system.", ex);
		}
		if (result != 0)
		{
			int error = Marshal.GetLastPInvokeError();
			if (error == (int)Errno.EEXIST || error == (int)Errno.ENOTEMPTY)
				throw new InvalidOperationException("An isolated signer runtime already exists; automated upgrade is not yet available.");
			throw new IOException($"Could not atomically publish the isolated signer runtime: errno {error}.");
		}
		FlushDirectory(runtimeRoot);
	}

	public static void DiscardStage(string stage, string runtimeRoot = RuntimeRoot)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		if (Syscall.geteuid() != 0)
			throw new InvalidOperationException("The isolated signer runtime must be installed as root.");
		stage = Normalize(stage);
		runtimeRoot = Normalize(runtimeRoot);
		using var lease = AcquireUpgradeLease(runtimeRoot);
		RejectUpgradeState(runtimeRoot);
		if (!string.Equals(Path.GetDirectoryName(stage), runtimeRoot, StringComparison.Ordinal) ||
			!Path.GetFileName(stage).StartsWith(".stage-", StringComparison.Ordinal))
			throw new InvalidOperationException("The signer runtime staging directory is invalid.");
		ValidatePath(stage, isDirectory: true, allowSticky: false);
		Directory.Delete(stage, recursive: true);
		FlushDirectory(runtimeRoot);
	}

	private static void EnsureRuntimeRoot(string root)
	{
		string parent = Path.GetDirectoryName(root)
			?? throw new InvalidOperationException("The signer runtime directory requires a parent.");
		if (!Directory.Exists(parent))
			EnsureRuntimeRoot(parent);
		else
			ValidatePath(parent, isDirectory: true);

		int result = Syscall.mkdir(root, FilePermissions.S_IRWXU | FilePermissions.S_IRGRP |
			FilePermissions.S_IXGRP | FilePermissions.S_IROTH | FilePermissions.S_IXOTH);
		if (result != 0 && Stdlib.GetLastError() != Errno.EEXIST)
			throw new IOException($"Could not create the signer runtime directory '{root}': {Stdlib.GetLastError()}.");
		ValidatePath(root, isDirectory: true, allowSticky: false);
		if (result == 0)
			FlushDirectory(parent);
	}

	private static void CopyCodeTree(string source, string destination)
	{
		foreach (string path in Directory.EnumerateFileSystemEntries(source))
		{
			if (Syscall.lstat(path, out Stat stat) != 0)
				throw new IOException($"Could not inspect signer package entry '{path}': {Stdlib.GetLastError()}.");
			FilePermissions type = stat.st_mode & FilePermissions.S_IFMT;
			if (type == FilePermissions.S_IFDIR)
			{
				ValidateEntry(path, stat, isDirectory: true, allowSticky: false);
				string child = Path.Combine(destination, Path.GetFileName(path));
				Directory.CreateDirectory(child, DirectoryMode);
				File.SetUnixFileMode(child, DirectoryMode);
				CopyCodeTree(path, child);
			}
			else if (type == FilePermissions.S_IFREG)
			{
				ValidateEntry(path, stat, isDirectory: false, allowSticky: false);
				if (IsRuntimeFile(Path.GetFileName(path)))
					CopyFile(path, Path.Combine(destination, Path.GetFileName(path)), stat);
			}
			else
			{
				throw new InvalidOperationException($"Signer package entry '{path}' is not a regular file or directory.");
			}
		}
		FlushDirectory(destination);
	}

	private static bool IsRuntimeFile(string relative, string kind)
	{
		string name = Path.GetFileName(relative);
		if (kind == RecoveryKind)
			return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
				name.EndsWith(".so", StringComparison.Ordinal) || IsVersionedSharedObject(name) ||
				relative == "FuseCP.Installer.deps.json" ||
				relative == "FuseCP.Installer.runtimeconfig.json";
		return IsRuntimeFile(name);
	}

	private static bool IsRuntimeFile(string name) =>
		name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
		name.EndsWith(".so", StringComparison.Ordinal) ||
		IsVersionedSharedObject(name) ||
		name.Equals("FuseCP.EnterpriseServer.deps.json", StringComparison.Ordinal) ||
		name.Equals("FuseCP.EnterpriseServer.runtimeconfig.json", StringComparison.Ordinal);

	private static bool IsVersionedSharedObject(string name)
	{
		int separator = name.LastIndexOf(".so.", StringComparison.Ordinal);
		if (separator < 0 || separator + 4 >= name.Length || !char.IsAsciiDigit(name[separator + 4]))
			return false;
		foreach (char character in name.AsSpan(separator + 4))
			if (!char.IsAsciiDigit(character) && character != '.')
				return false;
		return true;
	}

	private static void CopyFile(string source, string destination, Stat expected)
	{
		int descriptor = Syscall.open(source, OpenFlags.O_RDONLY | OpenFlags.O_CLOEXEC | OpenFlags.O_NOFOLLOW);
		if (descriptor < 0)
			throw new IOException($"Could not open signer package file '{source}': {Stdlib.GetLastError()}.");
		using var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
		if (Syscall.fstat(descriptor, out Stat actual) != 0)
			throw new IOException($"Could not inspect opened signer package file '{source}': {Stdlib.GetLastError()}.");
		ValidateEntry(source, actual, isDirectory: false, allowSticky: false);
		if (actual.st_dev != expected.st_dev || actual.st_ino != expected.st_ino)
			throw new IOException($"Signer package file '{source}' changed while being opened.");
		using var input = new FileStream(handle, FileAccess.Read);
		using var output = new FileStream(destination, System.IO.FileMode.CreateNew, FileAccess.Write, FileShare.None);
		input.CopyTo(output);
		File.SetUnixFileMode(destination, FileMode);
		output.Flush(flushToDisk: true);
	}

	private static void FlushDirectory(string path)
	{
		int descriptor = Syscall.open(path, OpenFlags.O_RDONLY | OpenFlags.O_DIRECTORY |
			OpenFlags.O_CLOEXEC | OpenFlags.O_NOFOLLOW);
		if (descriptor < 0)
			throw new IOException($"Could not open signer runtime directory '{path}': {Stdlib.GetLastError()}.");
		using var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
		if (Syscall.fsync(descriptor) != 0)
			throw new IOException($"Could not synchronize signer runtime directory '{path}': {Stdlib.GetLastError()}.");
	}

	private static string Normalize(string path)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);
		if (!Path.IsPathFullyQualified(path) ||
			!string.Equals(Path.TrimEndingDirectorySeparator(path),
				Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), StringComparison.Ordinal))
			throw new InvalidOperationException("Signer runtime paths must be absolute and normalized.");
		return Path.TrimEndingDirectorySeparator(path);
	}

	private static void ValidatePath(string path, bool isDirectory, bool allowSticky = true)
	{
		string parent = Path.GetDirectoryName(path);
		if (parent != null && parent != path)
			ValidatePath(parent, isDirectory: true);
		if (Syscall.lstat(path, out Stat stat) != 0)
			throw new IOException($"Could not inspect signer runtime path '{path}': {Stdlib.GetLastError()}.");
		ValidateEntry(path, stat, isDirectory, allowSticky: allowSticky && isDirectory);
	}

	private static void ValidateEntry(string path, Stat stat, bool isDirectory, bool allowSticky)
	{
		FilePermissions expectedType = isDirectory ? FilePermissions.S_IFDIR : FilePermissions.S_IFREG;
		bool stickyRootDirectory = allowSticky && isDirectory &&
			(stat.st_mode & FilePermissions.S_ISVTX) != 0;
		FilePermissions unsafeMode = stickyRootDirectory ?
			FilePermissions.S_ISUID | FilePermissions.S_ISGID : UnsafeWrite | SpecialBits;
		if ((stat.st_mode & FilePermissions.S_IFMT) != expectedType || stat.st_uid != 0 ||
			(stat.st_mode & unsafeMode) != 0 || (!isDirectory && stat.st_nlink != 1))
			throw new InvalidOperationException($"Signer runtime path '{path}' is not a protected root-owned {(isDirectory ? "directory" : "regular file")}.");
	}
}
