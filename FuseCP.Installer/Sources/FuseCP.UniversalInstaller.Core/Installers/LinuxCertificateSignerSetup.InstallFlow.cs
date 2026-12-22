// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace FuseCP.UniversalInstaller;

// Engine installer-flow provisioning prompts for the Enterprise certificate
// authority. Kept in a separate partial file because it reads engine settings
// (Installer.Current); the standalone Enterprise setup links only the
// dependency-free core of LinuxCertificateSignerSetup.
public static partial class LinuxCertificateSignerSetup
{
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
