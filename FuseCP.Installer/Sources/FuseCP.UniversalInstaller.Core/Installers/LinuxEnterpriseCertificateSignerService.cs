// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Runtime.Versioning;
using FuseCP.Providers.OS;
using UnixFileMode = System.IO.UnixFileMode;

namespace FuseCP.UniversalInstaller;

public static class LinuxEnterpriseCertificateSignerService
{
	private const string ManagedMarker = "# Managed by the FuseCP Enterprise installer.";
	public const string ServiceId = "fusecp-certificate-signer";
	public const string SetupCommand = "/usr/local/sbin/fusecp-certificate-signer-setup";
	public const string UnitDirectory = "/etc/systemd/system";

	public static string NormalizeEnterpriseUser(string username)
	{
		if (string.IsNullOrWhiteSpace(username) ||
			string.Equals(username, "root", StringComparison.OrdinalIgnoreCase))
			return "fusecp-enterprise";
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
		Path.Combine(unitDirectory, ServiceId + ".service");

	public static void Install(
		string enterpriseAssembly,
		string dotnetExecutable,
		string unitDirectory = UnitDirectory,
		string setupCommand = SetupCommand)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(enterpriseAssembly);
		ArgumentException.ThrowIfNullOrWhiteSpace(dotnetExecutable);
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The Linux certificate signer service can only be installed on Linux.");

		string assemblyPath = Path.GetFullPath(enterpriseAssembly);
		string dotnetPath = Path.GetFullPath(dotnetExecutable);
		string service = BuildServiceUnit(assemblyPath, dotnetPath);
		string command = BuildSetupCommand(assemblyPath, dotnetPath);
		WriteManagedFile(UnitPath(unitDirectory), service, UnixFileMode.UserRead | UnixFileMode.UserWrite |
			UnixFileMode.GroupRead | UnixFileMode.OtherRead);
		WriteManagedFile(setupCommand, command, UnixFileMode.UserRead | UnixFileMode.UserWrite |
			UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
			UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
	}

	public static void Remove(string unitDirectory = UnitDirectory, string setupCommand = SetupCommand)
	{
		RemoveManagedFile(UnitPath(unitDirectory));
		RemoveManagedFile(setupCommand);
	}

	private static string BuildServiceUnit(string enterpriseAssembly, string dotnetExecutable) =>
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
		$"""
		#!/bin/sh
		set -eu
		{ManagedMarker}
		exec {EscapeShellArgument(dotnetExecutable)} {EscapeShellArgument(enterpriseAssembly)} --linux-certificate-signer-setup "$@"
		""";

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
		Directory.CreateDirectory(directory);
		if (File.Exists(fullPath))
		{
			FileAttributes attributes = File.GetAttributes(fullPath);
			if ((attributes & FileAttributes.ReparsePoint) != 0 || !IsManagedFile(fullPath))
				throw new InvalidOperationException($"Refusing to overwrite an unmanaged signer service file: {fullPath}");
		}

		string temporaryPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
		try
		{
			File.WriteAllText(temporaryPath, content);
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
		if (!File.Exists(fullPath))
			return;
		FileAttributes attributes = File.GetAttributes(fullPath);
		if ((attributes & FileAttributes.ReparsePoint) != 0 || !IsManagedFile(fullPath))
			throw new InvalidOperationException($"Refusing to remove an unmanaged signer service file: {fullPath}");
		File.Delete(fullPath);
	}

	private static bool IsManagedFile(string path)
	{
		string[] lines = File.ReadAllLines(path);
		return lines.Length > 0 && (lines[0] == ManagedMarker ||
			(lines.Length > 2 && lines[0] == "#!/bin/sh" && lines[1] == "set -eu" && lines[2] == ManagedMarker));
	}
}
