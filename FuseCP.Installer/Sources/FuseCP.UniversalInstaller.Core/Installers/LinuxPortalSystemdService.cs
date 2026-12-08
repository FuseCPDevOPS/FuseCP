// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using FuseCP.Providers.OS;

namespace FuseCP.UniversalInstaller;

public static class LinuxPortalSystemdService
{
	public const string ServiceId = "fusecp-portal";

	public static string NormalizePortalUser(string username)
	{
		if (string.IsNullOrWhiteSpace(username) ||
			string.Equals(username, "root", StringComparison.OrdinalIgnoreCase))
			return "fusecp-portal";
		if (!Regex.IsMatch(username, @"\A[a-z_][a-z0-9_-]*\z", RegexOptions.CultureInvariant))
			throw new InvalidOperationException("Portal must use a valid non-root Linux service account.");
		return username;
	}

	public static SystemdServiceDescription CreateServiceDescription(
		string assemblyPath, string dotnetExecutable, string username, string group, bool embeddedEnterprise)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
		ArgumentException.ThrowIfNullOrWhiteSpace(dotnetExecutable);
		return new SystemdServiceDescription()
		{
			ServiceId = ServiceId,
			Description = embeddedEnterprise
				? "FuseCP Portal with embedded Enterprise"
				: "FuseCP Portal",
			Executable = $"{LinuxEnterpriseCertificateSignerService.EscapeExecArgument(dotnetExecutable)} " +
				$"{LinuxEnterpriseCertificateSignerService.EscapeExecArgument(assemblyPath)}",
			Directory = LinuxEnterpriseCertificateSignerService.EscapeUnitPath(GetLinuxDirectoryName(assemblyPath)),
			DependsOn = new List<string>() { "network-online.target" },
			Environment = new Dictionary<string, string>()
			{
				{ "ASPNETCORE_ENVIRONMENT", "Production" },
				{ "DOTNET_ENVIRONMENT", "Production" },
				{ "XDG_RUNTIME_DIR", "/run/fusecp-portal" }
			},
			Restart = "on-failure",
			RestartSec = "5s",
			StartLimitBurst = "5",
			StartLimitIntervalSec = "500",
			User = NormalizePortalUser(username),
			Group = group,
			RuntimeDirectory = ServiceId,
			RuntimeDirectoryMode = "0700",
			SyslogIdentifier = ServiceId
		};
	}

	private static string GetLinuxDirectoryName(string path)
	{
		int separator = path.LastIndexOf('/');
		if (separator < 0)
			throw new InvalidOperationException("The Portal assembly path has no Linux parent directory.");
		return separator == 0 ? "/" : path[..separator];
	}
}
