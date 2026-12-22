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

// Engine-only release-package staging for the isolated signer runtime: download
// selection plus verified archive publication. Kept in a separate partial file
// so the standalone Enterprise setup can link the dependency-free core of
// LinuxEnterpriseCertificateSignerRuntime without dragging the engine's
// update-flow types (Releases/ComponentInfo) or the 7z reader into its closure.
public static partial class LinuxEnterpriseCertificateSignerRuntime
{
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
}