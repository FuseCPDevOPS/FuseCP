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
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.Versioning;
using FuseCP.Providers.OS;
using Mono.Unix.Native;
using UnixFileMode = System.IO.UnixFileMode;

namespace FuseCP.UniversalInstaller;

public static class LinuxEnterpriseCertificateSignerService
{
	private const string ManagedMarker = "# Managed by the FuseCP Enterprise installer.";
	// Bootstrap stub created by the enterprise provisioning script at SetupCommand so
	// the CA entry point exists before the installer stages managed assets. Install()
	// replaces it with the marker-managed command; accepting only this exact content
	// keeps package/provisioning-created files replaceable and removable without a
	// marker, while every other foreign file is still rejected. The provisioning
	// script heredoc must stay byte-identical (drift-guarded by a unit test).
	internal const string PackageSetupCommandStub =
		"#!/bin/sh\n" +
		"set -eu\n" +
		"exec /usr/lib/fusecp/installer/FuseCP.Installer --certificate-signer-setup\n";
	public const string ServiceId = "fusecp-certificate-signer";
	public const string SetupCommand = "/usr/local/sbin/fusecp-certificate-signer-setup";
	public const string RecoveryServiceId = "fusecp-certificate-signer-recovery";
	public const string RecoveryCommand = "/usr/local/sbin/fusecp-certificate-signer-recovery";
	public const string UnitDirectory = "/etc/systemd/system";

	[SupportedOSPlatform("linux")]
	public sealed class SystemdSignerControl : LinuxEnterpriseCertificateSignerRuntime.ISignerServiceControl
	{
		private readonly string systemctl;
		private readonly string unit;

		public SystemdSignerControl(string systemctl = "/usr/bin/systemctl", string serviceId = ServiceId)
		{
			if (!Path.IsPathFullyQualified(systemctl))
				throw new ArgumentException("The systemctl executable must have an absolute path.", nameof(systemctl));
			if (string.IsNullOrEmpty(serviceId) ||
				!Regex.IsMatch(serviceId, @"\A[a-zA-Z0-9][a-zA-Z0-9_.@-]*\z", RegexOptions.CultureInvariant))
				throw new ArgumentException("The systemd service identifier is invalid.", nameof(serviceId));
			this.systemctl = systemctl;
			unit = serviceId + ".service";
		}

		public bool IsRunning
		{
			get
			{
				string result = Run("show", "--property=LoadState", "--property=ActiveState", unit);
				string loadState = null;
				string activeState = null;
				foreach (string value in result.Split('\n', StringSplitOptions.RemoveEmptyEntries)
					.Select(line => line.TrimEnd('\r'))
					.Where(property => property.StartsWith("LoadState=", StringComparison.Ordinal) ||
						property.StartsWith("ActiveState=", StringComparison.Ordinal)))
				{
					if (value.StartsWith("LoadState=", StringComparison.Ordinal))
						loadState = value.Substring("LoadState=".Length);
					else if (value.StartsWith("ActiveState=", StringComparison.Ordinal))
						activeState = value.Substring("ActiveState=".Length);
				}
				if (loadState != "loaded")
					throw new InvalidOperationException($"Signer systemd unit is not loaded: {loadState ?? "unknown"}.");
				return activeState switch
				{
					"active" or "reloading" or "refreshing" => true,
					"inactive" or "failed" => false,
					_ => throw new InvalidOperationException($"Unexpected signer systemd state: {activeState ?? "unknown"}.")
				};
			}
		}

		public void Stop() => Run("stop", unit);
		public void Start() => Run("start", unit);

		private string Run(params string[] arguments)
		{
			var start = new ProcessStartInfo(systemctl)
			{
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			foreach (string argument in arguments)
				start.ArgumentList.Add(argument);
			using var process = Process.Start(start)
				?? throw new InvalidOperationException("Could not start systemctl for signer recovery.");
			var stdout = process.StandardOutput.ReadToEndAsync();
			var stderr = process.StandardError.ReadToEndAsync();
			process.WaitForExit();
			string output = stdout.GetAwaiter().GetResult();
			string error = stderr.GetAwaiter().GetResult();
			if (process.ExitCode != 0)
				throw new InvalidOperationException($"systemctl {arguments[0]} failed for the signer (exit {process.ExitCode}): {error.Trim()}");
			return output;
		}
	}

	public static string NormalizeEnterpriseUser(string username)
	{
		if (string.IsNullOrWhiteSpace(username) ||
			string.Equals(username, "root", StringComparison.OrdinalIgnoreCase))
			return "fusecp-core";
		if (!Regex.IsMatch(username, @"\A[a-z_][a-z0-9_-]*\z", RegexOptions.CultureInvariant))
			throw new InvalidOperationException("Enterprise must use a valid non-root Linux service account.");
		return username;
	}

	public static SystemdServiceDescription CreateEnterpriseServiceDescription(
		string serviceId, string assemblyPath, string dotnetExecutable, string username, string group)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(serviceId);
		ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
		ArgumentException.ThrowIfNullOrWhiteSpace(dotnetExecutable);
		return new SystemdServiceDescription()
		{
			ServiceId = serviceId,
			Description = "FuseCP Enterprise service",
			Executable = $"{EscapeExecArgument(Path.GetFullPath(dotnetExecutable))} {EscapeExecArgument(Path.GetFullPath(assemblyPath))}",
			Directory = EscapeUnitPath(Path.GetDirectoryName(Path.GetFullPath(assemblyPath))
				?? throw new InvalidOperationException("The Enterprise assembly path has no parent directory.")),
			DependsOn = new List<string>() { "network-online.target" },
			Environment = new Dictionary<string, string>()
			{
				{ "ASPNETCORE_ENVIRONMENT", "Production" },
				{ "DOTNET_ENVIRONMENT", "Production" }
			},
			Restart = "on-failure",
			RestartSec = "5s",
			StartLimitBurst = "5",
			StartLimitIntervalSec = "500",
			User = NormalizeEnterpriseUser(username),
			Group = group,
			SyslogIdentifier = serviceId
		};
	}

	public static string UnitPath(string unitDirectory = UnitDirectory) =>
		Path.Join(unitDirectory, ServiceId + ".service");

	// True when the signer unit exists AND the setup command is a managed-marker file
	// (the bootstrap stub or a missing/foreign command does not count). A false result
	// with the unit present means EnsureSignerAssets should repair the assets.
	internal static bool AreSignerServiceAssetsInPlace(string unitDirectory = UnitDirectory, string setupCommand = SetupCommand) =>
		File.Exists(UnitPath(unitDirectory)) && File.Exists(setupCommand) && HasManagedMarker(File.ReadAllLines(setupCommand));

	public static void Install(
		string enterpriseAssembly,
		string dotnetExecutable,
		string unitDirectory = UnitDirectory,
		string setupCommand = SetupCommand,
		string recoveryCommand = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(enterpriseAssembly);
		ArgumentException.ThrowIfNullOrWhiteSpace(dotnetExecutable);
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The Linux certificate signer service can only be installed on Linux.");

		string assemblyPath = Path.GetFullPath(enterpriseAssembly);
		string dotnetPath = Path.GetFullPath(dotnetExecutable);
		string service = BuildServiceUnit(assemblyPath, dotnetPath, Path.GetFullPath(setupCommand),
			recoveryCommand == null ? null : Path.GetFullPath(recoveryCommand));
		string command = BuildSetupCommand(assemblyPath, dotnetPath);
		ValidateInstallation(unitDirectory, setupCommand);
		WriteManagedFile(UnitPath(unitDirectory), service, UnixFileMode.UserRead | UnixFileMode.UserWrite |
			UnixFileMode.GroupRead | UnixFileMode.OtherRead);
		WriteManagedFile(setupCommand, command, UnixFileMode.UserRead | UnixFileMode.UserWrite |
			UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
			UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
	}

	public static void ValidateInstallation(string unitDirectory = UnitDirectory, string setupCommand = SetupCommand)
	{
		ValidateManagedFile(UnitPath(unitDirectory), "overwrite");
		ValidateManagedFile(setupCommand, "overwrite");
	}

	public static void Remove(string unitDirectory = UnitDirectory, string setupCommand = SetupCommand)
	{
		ValidateRemoval(unitDirectory, setupCommand);
		RemoveManagedFile(UnitPath(unitDirectory));
		RemoveManagedFile(setupCommand);
	}

	public static void ValidateRemoval(string unitDirectory = UnitDirectory, string setupCommand = SetupCommand)
	{
		ValidateManagedFile(UnitPath(unitDirectory), "remove");
		ValidateManagedFile(setupCommand, "remove");
	}

	public static string RecoveryUnitPath(string unitDirectory = UnitDirectory) =>
		Path.Join(unitDirectory, RecoveryServiceId + ".service");

	public static void ValidateRecoveryInstallation(string unitDirectory = UnitDirectory, string recoveryCommand = RecoveryCommand)
	{
		ValidateManagedFile(RecoveryUnitPath(unitDirectory), "overwrite");
		ValidateManagedFile(recoveryCommand, "overwrite");
	}

	public static void InstallRecovery(string recoveryAssembly, string dotnetExecutable,
		string unitDirectory = UnitDirectory, string recoveryCommand = RecoveryCommand)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(recoveryAssembly);
		ArgumentException.ThrowIfNullOrWhiteSpace(dotnetExecutable);
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The Linux signer recovery service can only be installed on Linux.");
		string commandPath = Path.GetFullPath(recoveryCommand);
		string assemblyPath = Path.GetFullPath(recoveryAssembly);
		string dotnetPath = Path.GetFullPath(dotnetExecutable);
		ValidateRecoveryInstallation(unitDirectory, recoveryCommand);
		WriteManagedFile(RecoveryUnitPath(unitDirectory), BuildRecoveryUnit(commandPath),
			UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
		WriteManagedFile(commandPath, BuildRecoveryCommand(assemblyPath, dotnetPath),
			UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
			UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
	}

	public static void ValidateRecoveryRemoval(string unitDirectory = UnitDirectory, string recoveryCommand = RecoveryCommand)
	{
		ValidateManagedFile(RecoveryUnitPath(unitDirectory), "remove");
		ValidateManagedFile(recoveryCommand, "remove");
	}

	public static void RemoveRecovery(string unitDirectory = UnitDirectory, string recoveryCommand = RecoveryCommand)
	{
		ValidateRecoveryRemoval(unitDirectory, recoveryCommand);
		RemoveManagedFile(RecoveryUnitPath(unitDirectory));
		RemoveManagedFile(recoveryCommand);
	}

	public static void ReloadSystemd(string systemctl = "/usr/bin/systemctl") =>
		RunSystemctl(systemctl, "daemon-reload");

	public static void EnableRecoveryService(string systemctl = "/usr/bin/systemctl") =>
		RunSystemctl(systemctl, "enable", "--now", RecoveryServiceId + ".service");

	public static void RestartRecoveryService(string systemctl = "/usr/bin/systemctl") =>
		RunSystemctl(systemctl, "restart", RecoveryServiceId + ".service");

	public static void DisableRecoveryService(string systemctl = "/usr/bin/systemctl") =>
		RunSystemctl(systemctl, "disable", "--now", RecoveryServiceId + ".service");

	private static void RunSystemctl(string systemctl, params string[] arguments)
	{
		if (!Path.IsPathFullyQualified(systemctl))
			throw new ArgumentException("The systemctl executable must have an absolute path.", nameof(systemctl));
		var start = new ProcessStartInfo(systemctl)
		{
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};
		foreach (string argument in arguments)
			start.ArgumentList.Add(argument);
		using var process = Process.Start(start)
			?? throw new InvalidOperationException("Could not start systemctl for signer runtime lifecycle.");
		var stdout = process.StandardOutput.ReadToEndAsync();
		var stderr = process.StandardError.ReadToEndAsync();
		process.WaitForExit();
		string output = stdout.GetAwaiter().GetResult();
		string error = stderr.GetAwaiter().GetResult();
		if (process.ExitCode != 0)
			throw new InvalidOperationException($"systemctl {arguments[0]} failed for signer runtime lifecycle (exit {process.ExitCode}): {(error + output).Trim()}");
	}

	[SupportedOSPlatform("linux")]
	private static string BuildRecoveryUnit(string recoveryCommand) =>
		$$"""
		{{ManagedMarker}}
		[Unit]
		Description=FuseCP Enterprise certificate signer runtime recovery
		StartLimitIntervalSec=0

		[Service]
		Type=exec
		User=root
		ExecStart={{EscapeExecArgument(recoveryCommand)}} --linux-signer-runtime-watch
		UMask=0077
		LimitCORE=0
		NoNewPrivileges=true
		ProtectSystem=strict
		ReadWritePaths={{LinuxEnterpriseCertificateSignerRuntime.RuntimeRoot}}
		ProtectHome=true
		PrivateTmp=true
		PrivateDevices=true
		RestrictAddressFamilies=AF_UNIX
		Restart=always
		RestartSec=5s

		[Install]
		WantedBy=multi-user.target
		""" + Environment.NewLine;

	private static string BuildRecoveryCommand(string recoveryAssembly, string dotnetExecutable) =>
		BuildRuntimeGuard(recoveryAssembly, dotnetExecutable) + """
		case "${1-}" in
			--linux-signer-runtime-watch|--linux-signer-runtime-check) [ "$#" -eq 1 ] || exit 2 ;;
			*) echo "Invalid signer recovery operation." >&2; exit 2 ;;
		esac
		exec /usr/bin/env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin "$dotnet" "$assembly" "$1"
		""";

	private static string BuildServiceUnit(string enterpriseAssembly, string dotnetExecutable, string setupCommand,
		string recoveryCommand) =>
		$$"""
		{{ManagedMarker}}
		[Unit]
		Description=FuseCP Enterprise certificate signer

		[Service]
		Type=exec
		User=fusecp-certificate-signer
		Group=fusecp-certificate-enterprise
		RuntimeDirectory=fusecp-certificate-signer
		RuntimeDirectoryMode=0750
		EnvironmentFile=/etc/fusecp/certificate-signer.conf
		ExecStartPre={{EscapeExecArgument(setupCommand)}} --validate-signer-runtime
		{{(recoveryCommand == null ? "" : $"ExecStartPre=+{EscapeExecArgument(recoveryCommand)} --linux-signer-runtime-check")}}
		ExecStart={{EscapeExecArgument(dotnetExecutable)}} {{EscapeExecArgument(enterpriseAssembly)}} --linux-certificate-signer-service --enterprise-uid ${FUSECP_ENTERPRISE_UID}
		LoadCredential=ca-certificate:/etc/fusecp/certificate-authority/authority.crt
		LoadCredential=ca-private-key:/etc/fusecp/certificate-authority/authority.pk8
		LoadCredentialEncrypted=ca-password:/etc/fusecp/certificate-authority/password.cred
		UMask=0077
		LimitCORE=0
		NoNewPrivileges=true
		ProtectSystem=strict
		ProtectHome=true
		PrivateTmp=true
		PrivateDevices=true
		RestrictAddressFamilies=AF_UNIX
		Restart=on-failure
		RestartSec=5s

		[Install]
		WantedBy=multi-user.target
		""" + Environment.NewLine;

	private static string BuildSetupCommand(string enterpriseAssembly, string dotnetExecutable) =>
		BuildRuntimeGuard(enterpriseAssembly, dotnetExecutable) + """
		if [ "$#" -eq 1 ] && [ "$1" = --validate-signer-runtime ]; then
			exit 0
		fi
		exec "$dotnet" "$assembly" --linux-certificate-signer-setup "$@"
		""";

	private static string BuildRuntimeGuard(string enterpriseAssembly, string dotnetExecutable) =>
		$$"""
		#!/bin/sh
		set -eu
		{{ManagedMarker}}
		cd /
		fail() {
			echo "Signer setup requires root-owned, non-writable runtime files and parent directories; install a trusted isolated signer runtime first." >&2
			exit 1
		}
		check_path() {
			path=$1
			while :; do
				[ -e "$path" ] && [ ! -L "$path" ] || fail
				unsafe=$(/usr/bin/find "$path" -maxdepth 0 \( ! -uid 0 -o -perm /7022 \) -print -quit) || fail
				[ -z "$unsafe" ] || fail
				[ "$path" = / ] && break
				path=$(/usr/bin/dirname -- "$path")
			done
		}
		check_tree() {
			[ -d "$1" ] && [ ! -L "$1" ] || fail
			unsafe=$(/usr/bin/find "$1" \
				\( ! -type d ! -type f -o ! -uid 0 -o -perm /7022 -o \( -type f -links +1 \) \) -print -quit) || fail
			[ -z "$unsafe" ] || fail
		}
		assembly={{EscapeShellArgument(enterpriseAssembly)}}
		dotnet={{EscapeShellArgument(dotnetExecutable)}}
		check_path "$(/usr/bin/dirname -- "$assembly")"
		check_path "$(/usr/bin/dirname -- "$dotnet")"
		[ -e "$dotnet" ] || fail
		unsafe=$(/usr/bin/find "$dotnet" -maxdepth 0 ! -uid 0 -print -quit) || fail
		[ -z "$unsafe" ] || fail
		resolved_dotnet=$(/usr/bin/realpath -e -- "$dotnet") || fail
		check_path "$resolved_dotnet"
		dotnet_root=$(/usr/bin/dirname -- "$resolved_dotnet")
		check_tree "$dotnet_root/host"
		check_tree "$dotnet_root/shared"
		check_tree "$(/usr/bin/dirname -- "$assembly")"
		[ -f "$assembly" ] || fail
		""" + Environment.NewLine;

	internal static string EscapeExecArgument(string value) =>
		"\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal)
			.Replace("\"", "\\\"", StringComparison.Ordinal)
			.Replace("%", "%%", StringComparison.Ordinal)
			.Replace("$", "$$", StringComparison.Ordinal) + "\"";

	internal static string EscapeUnitPath(string value) =>
		value.Replace("\\", "\\\\", StringComparison.Ordinal)
			.Replace("\"", "\\\"", StringComparison.Ordinal)
			.Replace("%", "%%", StringComparison.Ordinal)
			.Replace(" ", "\\x20", StringComparison.Ordinal)
			.Replace("\t", "\\t", StringComparison.Ordinal);

	private static string EscapeShellArgument(string value) =>
		"'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

	[SupportedOSPlatform("linux")]
	private static void WriteManagedFile(string path, string content, UnixFileMode mode)
	{
		string fullPath = Path.GetFullPath(path);
		string directory = Path.GetDirectoryName(fullPath)
			?? throw new InvalidOperationException($"Could not determine parent directory for {fullPath}.");
		ValidateManagedFile(fullPath, "overwrite");
		Directory.CreateDirectory(directory);

		string temporaryPath = Path.Join(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
		try
		{
			File.WriteAllText(temporaryPath, content.Replace("\r\n", "\n", StringComparison.Ordinal));
			File.SetUnixFileMode(temporaryPath, mode);
			File.Move(temporaryPath, fullPath, overwrite: true);
		}
		finally
		{
			if (File.Exists(temporaryPath))
				File.Delete(temporaryPath);
		}
	}

	private static void RemoveManagedFile(string path)
	{
		string fullPath = Path.GetFullPath(path);
		if (ValidateManagedFile(fullPath, "remove"))
			File.Delete(fullPath);
	}

	private static bool ValidateManagedFile(string path, string operation)
	{
		string fullPath = Path.GetFullPath(path);
		if (OperatingSystem.IsLinux())
		{
			if (Syscall.lstat(fullPath, out Stat stat) != 0)
			{
				Errno error = Stdlib.GetLastError();
				if (error == Errno.ENOENT)
					return false;
				throw new IOException($"Could not inspect signer service file '{fullPath}': {error}.");
			}
			if ((stat.st_mode & FilePermissions.S_IFMT) != FilePermissions.S_IFREG || !IsManagedFile(fullPath))
				throw new InvalidOperationException($"Refusing to {operation} an unmanaged signer service file: {fullPath}");
			return true;
		}

		FileAttributes attributes;
		try
		{
			attributes = File.GetAttributes(fullPath);
		}
		catch (FileNotFoundException)
		{
			return false;
		}
		catch (DirectoryNotFoundException)
		{
			return false;
		}
		if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 || !IsManagedFile(fullPath))
			throw new InvalidOperationException($"Refusing to {operation} an unmanaged signer service file: {fullPath}");
		return true;
	}

	private static bool IsManagedFile(string path)
	{
		string[] lines = File.ReadAllLines(path);
		return HasManagedMarker(lines) || IsKnownBootstrapStub(lines);
	}

	private static bool HasManagedMarker(string[] lines) =>
		lines.Length > 0 && (lines[0] == ManagedMarker ||
			(lines.Length > 2 && lines[0] == "#!/bin/sh" && lines[1] == "set -eu" && lines[2] == ManagedMarker));

	private static bool IsKnownBootstrapStub(string[] lines) =>
		lines.Length == 3 && string.Equals(
			string.Join("\n", lines) + "\n", PackageSetupCommandStub, StringComparison.Ordinal);
}
