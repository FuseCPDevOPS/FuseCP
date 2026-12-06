// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using Mono.Unix.Native;

namespace FuseCP.Server
{
	internal static class LinuxServerFileSecurity
	{
		private const FilePermissions OtherAccess = FilePermissions.S_IRWXG | FilePermissions.S_IRWXO;
		private const FilePermissions OtherWrite = FilePermissions.S_IWGRP | FilePermissions.S_IWOTH;
		private const FilePermissions SpecialBits = FilePermissions.S_ISUID | FilePermissions.S_ISGID | FilePermissions.S_ISVTX;

		internal static void ValidateConfigurationDirectory(string directory)
		{
			RequireRoot();

			ValidatePath(directory, isDirectory: true, privateEntry: true);
			ValidatePath(Path.Combine(directory, "appsettings.json"), isDirectory: false, privateEntry: true);
			ValidatePath(Path.Combine(directory, "appsettings.hardened.json"), isDirectory: false, privateEntry: true);
			foreach (string settingsFile in Directory.EnumerateFileSystemEntries(directory, "appsettings*.json"))
				ValidatePath(settingsFile, isDirectory: false, privateEntry: true);
		}

		internal static void ValidatePrivateFile(string path)
		{
			ValidatePath(path, isDirectory: false, privateEntry: true);
		}

		internal static void ValidatePrivateDirectory(string path)
		{
			RequireRoot();
			ValidatePath(path, isDirectory: true, privateEntry: true);
		}

		internal static bool Exists(string path)
		{
			if (Syscall.lstat(path, out _) == 0)
				return true;
			Errno error = Stdlib.GetLastError();
			if (error == Errno.ENOENT)
				return false;
			throw new IOException($"Cannot inspect Linux Server path '{path}': {error}.");
		}

		internal static void FlushDirectory(string directory)
		{
			int descriptor = Syscall.open(directory, OpenFlags.O_RDONLY | OpenFlags.O_DIRECTORY | OpenFlags.O_CLOEXEC | OpenFlags.O_NOFOLLOW);
			if (descriptor < 0)
				throw new IOException($"Cannot open Linux Server directory '{directory}': {Stdlib.GetLastError()}.");
			int result = Syscall.fsync(descriptor);
			Errno syncError = result == 0 ? 0 : Stdlib.GetLastError();
			int closeResult = Syscall.close(descriptor);
			Errno closeError = closeResult == 0 ? 0 : Stdlib.GetLastError();
			if (result != 0 || closeResult != 0)
				throw new IOException($"Cannot synchronize Linux Server directory '{directory}' (fsync: {syncError}, close: {closeError}).");
		}

		internal static void RequireRoot()
		{
			if (Syscall.geteuid() != 0)
				throw new InvalidOperationException("Linux Server setup and service must run as root.");
		}

		internal static void CreateConfigurationDirectory(string directory)
		{
			RequireRoot();
			if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) ||
				!string.Equals(directory, Path.GetFullPath(directory), StringComparison.Ordinal))
				throw new InvalidOperationException("The configuration directory must be absolute and normalized.");

			string parent = Path.GetDirectoryName(directory);
			string ancestor = parent == null ? null : Path.GetDirectoryName(parent);
			if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(ancestor) || parent == ancestor)
				throw new InvalidOperationException("The configuration directory must have a dedicated parent directory.");

			ValidatePath(ancestor, isDirectory: true, privateEntry: false);
			const FilePermissions parentMode = FilePermissions.S_IRWXU | FilePermissions.S_IRGRP | FilePermissions.S_IXGRP |
				FilePermissions.S_IROTH | FilePermissions.S_IXOTH;
			int created = Syscall.mkdir(parent, parentMode);
			if (created != 0 && Stdlib.GetLastError() != Errno.EEXIST)
				throw new IOException($"Cannot create Linux Server parent directory '{parent}': {Stdlib.GetLastError()}.");
			ValidatePath(parent, isDirectory: true, privateEntry: false);
			if (created == 0 && Syscall.chmod(parent, parentMode) != 0)
				throw new IOException($"Cannot protect Linux Server parent directory '{parent}': {Stdlib.GetLastError()}.");

			if (Syscall.mkdir(directory, FilePermissions.S_IRWXU) != 0)
				throw new IOException($"Cannot create Linux Server configuration directory '{directory}': {Stdlib.GetLastError()}. Existing configurations are never overwritten.");
			if (Syscall.chmod(directory, FilePermissions.S_IRWXU) != 0)
				throw new IOException($"Cannot protect Linux Server configuration directory '{directory}': {Stdlib.GetLastError()}.");
			ValidatePath(directory, isDirectory: true, privateEntry: true);
		}

		private static void ValidatePath(string path, bool isDirectory, bool privateEntry)
		{
			if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
				!string.Equals(path, Path.GetFullPath(path), StringComparison.Ordinal))
				throw new InvalidOperationException("Linux Server security-sensitive paths must be absolute and normalized.");

			string parent = Path.GetDirectoryName(path);
			if (parent != null && parent != path)
				ValidateAncestors(parent);

			ValidateEntry(path, isDirectory, privateEntry);
		}

		private static void ValidateAncestors(string path)
		{
			string parent = Path.GetDirectoryName(path);
			if (parent != null && parent != path)
				ValidateAncestors(parent);

			ValidateEntry(path, isDirectory: true, privateEntry: false);
		}

		private static void ValidateEntry(string path, bool isDirectory, bool privateEntry)
		{
			if (Syscall.lstat(path, out Stat stat) != 0)
				throw new IOException($"Cannot inspect Linux Server path '{path}': {Stdlib.GetLastError()}.");

			FilePermissions expectedType = isDirectory ? FilePermissions.S_IFDIR : FilePermissions.S_IFREG;
			if ((stat.st_mode & FilePermissions.S_IFMT) != expectedType || stat.st_uid != 0)
				throw new InvalidOperationException($"Linux Server path '{path}' must be a root-owned {(isDirectory ? "directory" : "regular file")}, not a symbolic link.");

			FilePermissions forbidden = privateEntry ? OtherAccess | SpecialBits : OtherWrite;
			if (!isDirectory)
				forbidden |= FilePermissions.S_IXUSR;
			if ((stat.st_mode & forbidden) != 0 || (!isDirectory && stat.st_nlink != 1))
				throw new InvalidOperationException($"Linux Server path '{path}' has unsafe permissions or hard links.");
		}
	}
}
