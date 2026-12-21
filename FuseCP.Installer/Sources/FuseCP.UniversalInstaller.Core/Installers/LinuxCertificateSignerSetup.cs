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
using FuseCP.Server;

namespace FuseCP.UniversalInstaller;

// Standalone-host entry point behind /usr/local/sbin/fusecp-certificate-signer-setup.
// Stages the signer service assets from the locally installed Enterprise publish when
// they are missing (no download; the isolated runtime stays the execution root), then
// hands off to the established interactive provisioning tool, or — with an explicit
// opt-in backup path — provisions automatically through the assembly's non-interactive
// stdin entry point. Existing CA state is always preserved, never rotated.
[SupportedOSPlatform("linux")]
public static class LinuxCertificateSignerSetup
{
	// Conventional standalone Enterprise publish directory (build-enterprise-package.sh).
	private const string LocalEnterpriseDirectory = "/usr/lib/fusecp/enterprise/bin_dotnet";
	private const string AuthorityDirectory = "/etc/fusecp/certificate-authority";
	private const string SignerConfiguration = "/etc/fusecp/certificate-signer.conf";
	private const string Systemctl = "/usr/bin/systemctl";
	private static readonly string[] CandidateProcessUnits =
	{
		"fusecp-enterpriseserver.service",
		"fusecp-portal.service"
	};
	private const string PassphraseAlphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKMNPQRSTUVWXYZ23456789";

	public static void Run(string autoPassphraseFile)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("Linux certificate signer setup requires Linux.");
		LinuxServerFileSecurity.RequireRoot();

		if (Directory.Exists(AuthorityDirectory) || File.Exists(SignerConfiguration))
		{
			Console.WriteLine("The Enterprise certificate authority is already provisioned; leaving it as-is.");
			Console.WriteLine($"Inspect '{AuthorityDirectory}' and '{SignerConfiguration}'.");
			return;
		}

		EnsureSignerAssets();

		if (autoPassphraseFile != null)
			RunAutomaticProvisioning(autoPassphraseFile);
		else
			RunInteractiveHandoff();
	}

	private static void EnsureSignerAssets()
	{
		string unitPath = LinuxEnterpriseCertificateSignerService.UnitPath();
		bool runtimePublished = LinuxEnterpriseCertificateSignerRuntime.HasPublishedRuntime();
		if (File.Exists(unitPath))
		{
			if (!runtimePublished)
				throw new InvalidOperationException(
					$"The signer service unit '{unitPath}' is installed but the isolated signer runtime is missing; investigate before re-running.");
			Console.WriteLine("Signer service assets are already installed.");
			return;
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
		Console.WriteLine($"Installed the signer service unit and staged the isolated runtime from '{LocalEnterpriseDirectory}'.");
	}

	private static string FindDotnet()
	{
		string pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
		foreach (string directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			try
			{
				string candidate = Path.Combine(directory.Trim(), "dotnet");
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

	// Installer-flow entry point, called after the Enterprise unit and signer assets
	// are installed. Offers interactive provisioning on a terminal (passphrase is
	// collected masked here and handed to the assembly's non-interactive stdin entry
	// point), skips with guidance when unattended/non-interactive, or provisions
	// automatically when -linux-ca-provision=<absolute-backup-path> was given.
	public static void OfferProvisioningDuringInstall(string processUnit)
	{
		if (!OperatingSystem.IsLinux())
			return;
		if (Directory.Exists(AuthorityDirectory) || File.Exists(SignerConfiguration))
			return;

		string autoBackupPath = Installer.Current.Settings.Installer.LinuxCaProvisionBackupPath;
		if (!string.IsNullOrWhiteSpace(autoBackupPath))
		{
			RunAutomaticProvisioning(autoBackupPath, processUnit);
			return;
		}
		if (Installer.Current.Settings.Installer.IsUnattended || Console.IsInputRedirected)
		{
			Console.WriteLine("Enterprise certificate authority provisioning was skipped (unattended or non-interactive install).");
			Console.WriteLine($"Run {LinuxEnterpriseCertificateSignerService.SetupCommand} later, or re-run with -linux-ca-provision=<absolute-backup-path> for automatic provisioning.");
			return;
		}

		Console.WriteLine();
		Console.WriteLine("The Enterprise certificate authority is not provisioned yet. It signs the");
		Console.WriteLine("certificates used by managed servers, and its private key should be backed up offline.");
		if (!PromptYesNo($"Provision the Enterprise certificate authority for '{processUnit}' now?"))
		{
			Console.WriteLine($"Skipped. Run {LinuxEnterpriseCertificateSignerService.SetupCommand} to provision it later.");
			return;
		}

		byte[] passphrase = ReadConfirmedPassphraseFromConsole();
		try
		{
			string request = JsonSerializer.Serialize(new Dictionary<string, string>
			{
				["processUnit"] = processUnit,
				["passphraseBase64"] = Convert.ToBase64String(passphrase)
			});
			(int exitCode, string standardOutput, string standardError) =
				RunStagedAssembly("--linux-certificate-signer-provision", request);
			if (exitCode != 0)
				throw new InvalidOperationException(
					$"Certificate authority provisioning failed (exit {exitCode}): {standardError.Trim()}");
			Console.Write(standardOutput);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(passphrase);
		}

		OfferGuidedSignerStart(processUnit);
	}

	// Separate, human-confirmed follow-up to successful interactive provisioning:
	// restarts the Enterprise unit so it picks up the provisioned drop-in
	// (supplementary groups, signer UID and thumbprint), then enables and starts
	// the signer unit. Provisioning itself still never enables or starts anything;
	// the default answer is No, and every failure is reported without rollback.
	// The injected delegates keep the core testable off Linux and off root.
	internal static void OfferGuidedSignerStart(
		string processUnit,
		Func<string[], string> runSystemctl = null,
		Func<string, string> queryActiveState = null,
		Action<int> delay = null,
		Func<string, bool> confirm = null,
		Action<string> writeLine = null)
	{
		runSystemctl ??= arguments => RunSystemctl(arguments);
		queryActiveState ??= unit => RunSystemctl("show", "--property=ActiveState", "--value", unit).Trim();
		delay ??= milliseconds => Thread.Sleep(milliseconds);
		confirm ??= PromptYesNo;
		writeLine ??= message => Console.WriteLine(message);

		string signerUnit = LinuxEnterpriseCertificateSignerService.ServiceId + ".service";
		if (!confirm($"Restart '{processUnit}' and enable+start {signerUnit} now?"))
		{
			writeLine("Left the Enterprise certificate signer disabled and stopped.");
			writeLine($"To apply the provisioning later, restart Enterprise so it receives the new environment: systemctl restart {processUnit}");
			writeLine($"Then enable the signer when ready: systemctl enable --now {signerUnit}");
			return;
		}

		bool restarted = true;
		try
		{
			runSystemctl(new[] { "restart", processUnit });
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			restarted = false;
			writeLine($"warning: restarting '{processUnit}' failed: {ex.Message}");
			writeLine($"The signer configuration applies when '{processUnit}' starts; retry later with: systemctl restart {processUnit}");
		}

		bool started = true;
		try
		{
			runSystemctl(new[] { "enable", "--now", signerUnit });
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			started = false;
			writeLine($"warning: enabling/starting '{signerUnit}' failed: {ex.Message}");
			writeLine($"Inspect with: journalctl -u {signerUnit} -n 50");
			writeLine($"If the unit is blocked after repeated crashes ('start request repeated too quickly'), clear it with: systemctl reset-failed {signerUnit}");
			writeLine($"Then retry with: systemctl enable --now {signerUnit}");
		}

		bool processActive = !restarted || WaitForUnitActive(processUnit, queryActiveState, delay, writeLine);
		bool signerActive = !started || WaitForUnitActive(signerUnit, queryActiveState, delay, writeLine);
		if (restarted && started && processActive && signerActive)
			writeLine($"Restarted '{processUnit}' and enabled+started '{signerUnit}'.");
		else if (!restarted && started && signerActive)
			writeLine($"The signer '{signerUnit}' is enabled and running, but '{processUnit}' still needs the restart above to use it.");
	}

	private static bool WaitForUnitActive(
		string unit, Func<string, string> queryActiveState, Action<int> delay, Action<string> writeLine)
	{
		for (int attempt = 1; attempt <= 5; attempt++)
		{
			string state = null;
			try
			{
				state = queryActiveState(unit);
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Keep polling; a failing probe is not final proof of a dead unit.
			}
			if (state is "active" or "reloading" or "refreshing")
				return true;
			if (attempt < 5)
				delay(1000);
		}
		writeLine($"warning: '{unit}' did not stay running after start; inspect with: journalctl -u {unit} -n 50");
		return false;
	}

	private static bool PromptYesNo(string prompt)
	{
		Console.Write($"{prompt} [y/N]: ");
		string answer = Console.ReadLine();
		if (string.IsNullOrWhiteSpace(answer))
			return false;
		answer = answer.Trim();
		return answer.StartsWith("y", StringComparison.OrdinalIgnoreCase);
	}

	private static byte[] ReadConfirmedPassphraseFromConsole()
	{
		byte[] first = ReadSecretBytes("Offline CA passphrase (minimum 32 UTF-8 bytes): ");
		try
		{
			byte[] second = ReadSecretBytes("Confirm offline CA passphrase: ");
			try
			{
				if (first.Length < 32 || first.Length > 1024)
					throw new InvalidOperationException("The CA passphrase must contain 32 to 1024 UTF-8 bytes.");
				if (!CryptographicOperations.FixedTimeEquals(first, second))
					throw new InvalidOperationException("The CA passphrases do not match.");
				return (byte[])first.Clone();
			}
			finally
			{
				CryptographicOperations.ZeroMemory(second);
			}
		}
		finally
		{
			CryptographicOperations.ZeroMemory(first);
		}
	}

	private static byte[] ReadSecretBytes(string prompt)
	{
		Console.Write(prompt);
		var characters = new char[1024];
		int length = 0;
		try
		{
			while (true)
			{
				ConsoleKeyInfo key = Console.ReadKey(intercept: true);
				if (key.Key == ConsoleKey.Enter)
				{
					Console.WriteLine();
					return Encoding.UTF8.GetBytes(characters, 0, length);
				}
				if (key.Key == ConsoleKey.Backspace)
				{
					if (length > 0)
					{
						characters[--length] = '\0';
						Console.Write("\b \b");
					}
					continue;
				}
				if (key.Key == ConsoleKey.Escape || (key.Modifiers & ConsoleModifiers.Control) != 0 &&
					(key.KeyChar == 'c' || key.KeyChar == 'C'))
					throw new OperationCanceledException("Passphrase entry was cancelled.");
				if (!char.IsControl(key.KeyChar))
				{
					if (length == characters.Length)
						throw new InvalidOperationException("The passphrase exceeds the maximum supported length.");
					characters[length++] = key.KeyChar;
					Console.Write('*');
				}
			}
		}
		finally
		{
			Array.Clear(characters);
		}
	}
}