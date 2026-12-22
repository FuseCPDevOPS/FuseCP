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
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.Agent;

namespace FuseCP.UniversalInstaller;

// Standalone-host entry point behind /usr/local/sbin/fusecp-certificate-signer-setup.
// Stages the signer service assets from the locally installed Enterprise publish when
// they are missing (no download; the isolated runtime stays the execution root), then
// hands off to the established interactive provisioning tool, or — with an explicit
// opt-in backup path — provisions automatically through the assembly's non-interactive
// stdin entry point. Existing CA state is always preserved, never rotated.
[SupportedOSPlatform("linux")]
public static partial class LinuxCertificateSignerSetup
{
	// Conventional standalone Enterprise publish directory (build-core-package.sh).
	private const string LocalEnterpriseDirectory = "/usr/lib/fusecp/core/bin_dotnet";
	private const string AuthorityDirectory = "/etc/fusecp/certificate-authority";
	private const string SignerConfiguration = "/etc/fusecp/certificate-signer.conf";
	private const string Systemctl = "/usr/bin/systemctl";
	private static readonly string[] CandidateProcessUnits =
	{
		"fusecp-core.service",
		"fusecp-portal.service"
	};
	private const string PassphraseAlphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKMNPQRSTUVWXYZ23456789";

	public static void Run(string autoPassphraseFile)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("Linux certificate signer setup requires Linux.");
		LinuxServerFileSecurity.RequireRoot();

		// Heal clobbered or removed signer assets first: a package upgrade may
		// have replaced the managed setup command with the bootstrap stub, and a
		// provisioned host must be able to repair that on the next run.
		EnsureSignerAssets();

		if (Directory.Exists(AuthorityDirectory) || File.Exists(SignerConfiguration))
		{
			Console.WriteLine("The Enterprise certificate authority is already provisioned; leaving it as-is.");
			Console.WriteLine($"Inspect '{AuthorityDirectory}' and '{SignerConfiguration}'.");
			return;
		}

		if (autoPassphraseFile != null)
			RunAutomaticProvisioning(autoPassphraseFile);
		else
			RunInteractiveHandoff();
	}

	private static void EnsureSignerAssets()
	{
		string unitPath = LinuxEnterpriseCertificateSignerService.UnitPath();
		bool runtimePublished = LinuxEnterpriseCertificateSignerRuntime.HasPublishedRuntime();
		bool repair = false;
		if (File.Exists(unitPath))
		{
			if (!runtimePublished)
				throw new InvalidOperationException(
					$"The signer service unit '{unitPath}' is installed but the isolated signer runtime is missing; investigate before re-running.");
			if (LinuxEnterpriseCertificateSignerService.AreSignerServiceAssetsInPlace())
			{
				Console.WriteLine("Signer service assets are already installed.");
				return;
			}
			// The unit exists but the setup command was clobbered or removed after
			// installation (for example a package upgrade restored the bootstrap
			// stub): reinstall both assets from the already-published runtime.
			repair = true;
		}
		string dotnet = FindDotnet();
		if (!runtimePublished)
		{
			if (!Directory.Exists(LocalEnterpriseDirectory))
				throw new DirectoryNotFoundException(
					$"The standalone Enterprise installation directory '{LocalEnterpriseDirectory}' was not found; install FuseCP Enterprise on this host first.");
			string stage = LinuxEnterpriseCertificateSignerRuntime.Stage(LocalEnterpriseDirectory);
			LinuxEnterpriseCertificateSignerRuntime.PublishFresh(stage);
		}
		LinuxEnterpriseCertificateSignerService.Install(
			LinuxEnterpriseCertificateSignerRuntime.CurrentAssembly(), dotnet);
		LinuxEnterpriseCertificateSignerService.ReloadSystemd();
		if (repair)
			Console.WriteLine("Repaired the signer service unit and setup command from the published isolated runtime.");
		else
			Console.WriteLine($"Installed the signer service unit and staged the isolated runtime from '{LocalEnterpriseDirectory}'.");
	}

	private static string FindDotnet()
	{
		string pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
		foreach (string directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			try
			{
				string candidate = Path.Join(directory.Trim(), "dotnet");
				if (File.Exists(candidate))
					return candidate;
			}
			catch (ArgumentException)
			{
				// Ignore malformed PATH entries.
			}
		}
		foreach (string candidate in new[] { "/usr/bin/dotnet", "/usr/local/bin/dotnet", "/usr/share/dotnet/dotnet" })
		{
			if (File.Exists(candidate))
				return candidate;
		}
		throw new FileNotFoundException(
			"The dotnet executable was not found; install the .NET 10 runtime or SDK first.");
	}

	private static void RunInteractiveHandoff()
	{
		Console.WriteLine("Starting the interactive certificate signer setup...");
		(int exitCode, _, _) = RunStagedAssembly("--linux-certificate-signer-setup", null);
		if (exitCode != 0)
			Environment.ExitCode = exitCode;
	}

	private static void RunAutomaticProvisioning(string backupPath, string processUnit = null)
	{
		if (!Path.IsPathFullyQualified(backupPath))
			throw new InvalidOperationException("The automatic passphrase backup path must be absolute.");
		if (File.Exists(backupPath))
			throw new InvalidOperationException($"The automatic passphrase backup file '{backupPath}' already exists; choose another path.");
		string directory = Path.GetDirectoryName(backupPath);
		if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
			throw new DirectoryNotFoundException($"The automatic passphrase backup directory '{directory}' does not exist.");

		if (string.IsNullOrWhiteSpace(processUnit))
			processUnit = DetectLoadedProcessUnit();
		if (string.IsNullOrWhiteSpace(processUnit))
			throw new InvalidOperationException(
				"No loaded Enterprise or Portal systemd unit was found; use the interactive certificate signer setup instead.");
		byte[] passphrase = GeneratePassphrase();
		try
		{
			string request = JsonSerializer.Serialize(new Dictionary<string, string>
			{
				["processUnit"] = processUnit,
				["passphraseBase64"] = Convert.ToBase64String(passphrase)
			});
			Console.WriteLine($"Provisioning the Enterprise certificate authority automatically for '{processUnit}'...");
			(int exitCode, string standardOutput, string standardError) =
				RunStagedAssembly("--linux-certificate-signer-provision", request);
			if (exitCode != 0)
				throw new InvalidOperationException(
					$"Certificate authority provisioning failed (exit {exitCode}): {standardError.Trim()}");
			Console.Write(standardOutput);
			WritePassphraseBackup(backupPath, passphrase);
			Console.WriteLine($"Wrote the offline passphrase backup to '{backupPath}' (mode 600). Store it securely: the host-key-encrypted password.cred alone is not a portable CA backup.");
		}
		finally
		{
			CryptographicOperations.ZeroMemory(passphrase);
		}
	}

	private static string DetectLoadedProcessUnit()
	{
		foreach (string unit in CandidateProcessUnits)
		{
			string state = RunSystemctl("show", "--property=LoadState", "--value", unit);
			if (string.Equals(state.Trim(), "loaded", StringComparison.Ordinal))
				return unit;
		}
		return null;
	}

	internal static byte[] GeneratePassphrase()
	{
		var characters = new char[64];
		for (int index = 0; index < characters.Length; index++)
			characters[index] = PassphraseAlphabet[RandomNumberGenerator.GetInt32(PassphraseAlphabet.Length)];
		return Encoding.UTF8.GetBytes(new string(characters));
	}

	private static void WritePassphraseBackup(string path, byte[] passphrase)
	{
		using var file = new FileStream(path, new FileStreamOptions
		{
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			Share = FileShare.None,
			UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
			Options = FileOptions.WriteThrough
		});
		file.Write(passphrase);
		file.WriteByte((byte)'\n');
		file.Flush(flushToDisk: true);
	}

	private static (int ExitCode, string StandardOutput, string StandardError) RunStagedAssembly(
		string flag, string standardInput)
	{
		string dotnet = FindDotnet();
		string assembly = LinuxEnterpriseCertificateSignerRuntime.CurrentAssembly();
		var start = new ProcessStartInfo(dotnet)
		{
			UseShellExecute = false,
			// Only the automation path captures output; the interactive path must
			// inherit the terminal so the staged tool can prompt for the passphrase.
			RedirectStandardInput = standardInput != null,
			RedirectStandardOutput = standardInput != null,
			RedirectStandardError = standardInput != null
		};
		start.ArgumentList.Add(assembly);
		start.ArgumentList.Add(flag);
		using Process process = Process.Start(start)
			?? throw new InvalidOperationException("Could not start the staged Enterprise assembly.");
		Task<string> stdout = start.RedirectStandardOutput
			? process.StandardOutput.ReadToEndAsync()
			: Task.FromResult(string.Empty);
		Task<string> stderr = start.RedirectStandardError
			? process.StandardError.ReadToEndAsync()
			: Task.FromResult(string.Empty);
		if (standardInput != null)
		{
			process.StandardInput.Write(standardInput);
			process.StandardInput.Close();
		}
		process.WaitForExit();
		Task.WaitAll(stdout, stderr);
		return (process.ExitCode, stdout.Result, stderr.Result);
	}

	private static string RunSystemctl(params string[] arguments)
	{
		var start = new ProcessStartInfo(Systemctl)
		{
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};
		foreach (string argument in arguments)
			start.ArgumentList.Add(argument);
		using Process process = Process.Start(start)
			?? throw new InvalidOperationException("Could not start systemctl.");
		string stdout = process.StandardOutput.ReadToEnd();
		string stderr = process.StandardError.ReadToEnd();
		process.WaitForExit();
		if (process.ExitCode != 0)
			throw new InvalidOperationException($"systemctl {string.Join(" ", arguments)} failed: {stderr.Trim()}");
		return stdout;
	}
}
