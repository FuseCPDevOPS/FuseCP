// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Unix.Native;
using UnixFileMode = System.IO.UnixFileMode;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxEnterpriseCertificateSignerServiceTests
{
	[TestMethod]
	public void EnterpriseSystemdServiceUsesDedicatedNonRootIdentity()
	{
		string username = LinuxEnterpriseCertificateSignerService.NormalizeEnterpriseUser("root");
		var service = LinuxEnterpriseCertificateSignerService.CreateEnterpriseServiceDescription(
			"fusecp-core",
			Path.Combine(Path.GetTempPath(), "Enterprise Install", "FuseCP.Core.dll"),
			Path.Combine(Path.GetTempPath(), "dotnet"),
			username,
			"fusecp");

		Assert.AreEqual("fusecp-core", service.User);
		Assert.AreNotEqual("root", service.User);
		Assert.AreEqual("fusecp", service.Group);
		Assert.AreEqual("on-failure", service.Restart);
		StringAssert.Contains(service.Executable, "FuseCP.Core.dll");
		Assert.IsFalse(service.Executable.Contains("--linux-certificate-signer-service", StringComparison.Ordinal));
	}

	[TestMethod]
	public void EnterpriseServiceUserRejectsShellMetacharacters()
	{
		Assert.Throws<InvalidOperationException>(() =>
			LinuxEnterpriseCertificateSignerService.NormalizeEnterpriseUser("fusecp;touch /tmp/unexpected"));
	}

	[TestMethod]
	public void SystemdControlPreservesEnabledStateAndReportsErrors()
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required to exercise the systemd control fixture.");
			return;
		}
		VerifySystemdControl();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifySystemdControl()
	{
		string root = Path.Combine(Path.GetTempPath(), $"fusecp-signer-systemctl-{Guid.NewGuid():N}");
		string executable = Path.Combine(root, "systemctl");
		string state = Path.Combine(root, "state");
		string commands = Path.Combine(root, "commands");
		try
		{
			Directory.CreateDirectory(root);
			File.WriteAllText(state, "LoadState=loaded\nActiveState=inactive\n");
			File.WriteAllText(executable, "#!/bin/sh\n" +
				$"printf '%s\\n' \"$*\" >> '{commands}'\n" +
				"case \"$1\" in\n" +
				$"show) cat '{state}' ;;\n" +
				$"start) printf 'LoadState=loaded\\nActiveState=active\\n' > '{state}' ;;\n" +
				$"stop) printf 'LoadState=loaded\\nActiveState=inactive\\n' > '{state}' ;;\n" +
				"*) exit 7 ;;\nesac\n");
			File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			var service = new LinuxEnterpriseCertificateSignerService.SystemdSignerControl(executable, "fixture-signer");
			Assert.IsFalse(service.IsRunning);
			service.Start();
			Assert.IsTrue(service.IsRunning);
			service.Stop();
			Assert.IsFalse(service.IsRunning);
			string calls = File.ReadAllText(commands);
			StringAssert.Contains(calls, "start fixture-signer.service");
			StringAssert.Contains(calls, "stop fixture-signer.service");
			Assert.IsFalse(calls.Contains("enable", StringComparison.Ordinal));
			Assert.IsFalse(calls.Contains("disable", StringComparison.Ordinal));
			File.WriteAllText(state, "LoadState=not-found\nActiveState=inactive\n");
			Assert.Throws<InvalidOperationException>(() => service.IsRunning);
			File.WriteAllText(state, "LoadState=loaded\nActiveState=unknown\n");
			Assert.Throws<InvalidOperationException>(() => service.IsRunning);
			File.WriteAllText(state, "LoadState=loaded\nActiveState=activating\n");
			Assert.Throws<InvalidOperationException>(() => service.IsRunning);
			File.WriteAllText(state, "LoadState=loaded\nActiveState=deactivating\n");
			Assert.Throws<InvalidOperationException>(() => service.IsRunning);
			Assert.Throws<ArgumentException>(() =>
				new LinuxEnterpriseCertificateSignerService.SystemdSignerControl(executable, "../unsafe"));
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void RecoveryServiceActivationUsesExplicitSystemctlOperations()
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required to validate recovery service operations.");
			return;
		}
		VerifyRecoveryServiceOperations();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyRecoveryServiceOperations()
	{
		string root = Path.Combine(Path.GetTempPath(), $"fusecp-recovery-systemctl-{Guid.NewGuid():N}");
		string executable = Path.Combine(root, "systemctl");
		string commands = Path.Combine(root, "commands");
		try
		{
			Directory.CreateDirectory(root);
			File.WriteAllText(executable, "#!/bin/sh\nprintf '%s\\n' \"$*\" >> '" + commands + "'\n");
			File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

			LinuxEnterpriseCertificateSignerService.ReloadSystemd(executable);
			LinuxEnterpriseCertificateSignerService.EnableRecoveryService(executable);
			LinuxEnterpriseCertificateSignerService.RestartRecoveryService(executable);
			LinuxEnterpriseCertificateSignerService.DisableRecoveryService(executable);

			CollectionAssert.AreEqual(new[]
			{
				"daemon-reload",
				"enable --now fusecp-certificate-signer-recovery.service",
				"restart fusecp-certificate-signer-recovery.service",
				"disable --now fusecp-certificate-signer-recovery.service"
			}, File.ReadAllLines(commands));
			File.WriteAllText(executable, "#!/bin/sh\necho rejected >&2\nexit 7\n");
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.EnableRecoveryService(executable));
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void InstallsEnterpriseOwnedSignerUnitAndSetupCommandWithoutProvisioningCa()
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required to validate systemd assets and Unix file modes.");
			return;
		}

		string root = Path.Combine(Path.GetTempPath(), $"fusecp-core-signer-{Guid.NewGuid():N}");
		string unitDirectory = Path.Combine(root, "etc", "systemd", "system");
		string commandPath = Path.Combine(root, "usr", "local", "sbin", "fusecp-certificate-signer-setup");
		string assembly = Path.Combine(root, "Enterprise Install", "FuseCP.Core.dll");
		string dotnet = Path.Combine(root, "runtime", "dotnet");
		try
		{
			LinuxEnterpriseCertificateSignerService.Install(assembly, dotnet, unitDirectory, commandPath);
			string unitPath = LinuxEnterpriseCertificateSignerService.UnitPath(unitDirectory);
			string unit = File.ReadAllText(unitPath);
			string command = File.ReadAllText(commandPath);

			StringAssert.Contains(unit, "Description=FuseCP Enterprise certificate signer");
			StringAssert.Contains(unit, "User=fusecp-certificate-signer");
			StringAssert.Contains(unit, "Group=fusecp-certificate-enterprise");
			StringAssert.Contains(unit, "ProtectSystem=strict");
			StringAssert.Contains(unit, "RestrictAddressFamilies=AF_UNIX");
			StringAssert.Contains(unit, " --validate-signer-runtime");
			StringAssert.Contains(unit, assembly);
			Assert.IsFalse(unit.Contains("User=root", StringComparison.Ordinal));
			StringAssert.Contains(command, "--linux-certificate-signer-setup");
			StringAssert.Contains(command, assembly);
			Assert.IsTrue(command.StartsWith("#!/bin/sh\n", StringComparison.Ordinal));
			Assert.IsFalse(command.Contains('\r'));
			Assert.IsFalse(unit.Contains('\r'));
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite |
				UnixFileMode.GroupRead | UnixFileMode.OtherRead, File.GetUnixFileMode(unitPath));
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
				UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
				UnixFileMode.OtherRead | UnixFileMode.OtherExecute, File.GetUnixFileMode(commandPath));
			Assert.IsFalse(Directory.Exists(Path.Combine(root, "etc", "fusecp")),
				"Installing unit assets must not create CA provisioning state.");

			string updatedAssembly = assembly + ".updated";
			LinuxEnterpriseCertificateSignerService.Install(updatedAssembly, dotnet, unitDirectory, commandPath);
			StringAssert.Contains(File.ReadAllText(unitPath), updatedAssembly);
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void InstallReplacesPackageBootstrapStubWithManagedSetupCommand()
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required to validate systemd asset installation.");
			return;
		}

		string root = Path.Combine(Path.GetTempPath(), $"fusecp-enterprise-signer-{Guid.NewGuid():N}");
		string unitDirectory = Path.Combine(root, "etc", "systemd", "system");
		string commandPath = Path.Combine(root, "usr", "local", "sbin", "fusecp-certificate-signer-setup");
		string assembly = Path.Combine(root, "Enterprise Install", "FuseCP.EnterpriseServer.dll");
		string dotnet = Path.Combine(root, "runtime", "dotnet");
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(commandPath));
			File.WriteAllText(commandPath, LinuxEnterpriseCertificateSignerService.PackageSetupCommandStub);
			File.SetUnixFileMode(commandPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
				UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

			LinuxEnterpriseCertificateSignerService.Install(assembly, dotnet, unitDirectory, commandPath);
			string[] lines = File.ReadAllLines(commandPath);
			string command = File.ReadAllText(commandPath);
			Assert.AreEqual("#!/bin/sh", lines[0]);
			Assert.AreEqual("set -eu", lines[1]);
			Assert.AreEqual("# Managed by the FuseCP Enterprise installer.", lines[2]);
			StringAssert.Contains(command, "--linux-certificate-signer-setup");
			Assert.IsFalse(command.Contains('\r'));
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
				UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
				UnixFileMode.OtherRead | UnixFileMode.OtherExecute, File.GetUnixFileMode(commandPath));

			string updatedAssembly = assembly + ".updated";
			LinuxEnterpriseCertificateSignerService.Install(updatedAssembly, dotnet, unitDirectory, commandPath);
			StringAssert.Contains(File.ReadAllText(commandPath), updatedAssembly);

			LinuxEnterpriseCertificateSignerService.Remove(unitDirectory, commandPath);
			Assert.IsFalse(File.Exists(LinuxEnterpriseCertificateSignerService.UnitPath(unitDirectory)));
			Assert.IsFalse(File.Exists(commandPath));
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void NearMissBootstrapStubIsStillRejected()
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required to validate systemd asset installation.");
			return;
		}

		string root = Path.Combine(Path.GetTempPath(), $"fusecp-enterprise-signer-{Guid.NewGuid():N}");
		string unitDirectory = Path.Combine(root, "units");
		string commandPath = Path.Combine(root, "setup");
		try
		{
			string[] nearMisses =
			{
				LinuxEnterpriseCertificateSignerService.PackageSetupCommandStub + "echo extra\n",
				"#!/bin/sh\nset -eu\nexec /usr/lib/fusecp/installer/FuseCP.Installer --certificate-signer-setup-other\n"
			};
			foreach (string content in nearMisses)
			{
				Directory.CreateDirectory(unitDirectory);
				File.WriteAllText(commandPath, content);

				Assert.Throws<InvalidOperationException>(() =>
					LinuxEnterpriseCertificateSignerService.Install(
						Path.Combine(root, "FuseCP.EnterpriseServer.dll"), "/usr/bin/dotnet", unitDirectory, commandPath));
				Assert.Throws<InvalidOperationException>(() =>
					LinuxEnterpriseCertificateSignerService.ValidateRemoval(unitDirectory, commandPath));
				Assert.AreEqual(content, File.ReadAllText(commandPath));
				Assert.IsFalse(File.Exists(LinuxEnterpriseCertificateSignerService.UnitPath(unitDirectory)),
					"A rejected install must not create the signer unit.");
				File.Delete(commandPath);
			}
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void ProvisioningScriptCarriesTheExactBootstrapStub()
	{
		string repositoryRoot = FindRepositoryRoot();
		if (repositoryRoot == null)
		{
			Assert.Inconclusive("The repository checkout was not found; the provisioning script drift guard needs the source tree.");
			return;
		}
		string scriptPath = Path.Combine(repositoryRoot, "FuseCP.Installer", "Sources", "LinuxRelease", "provision-enterprise.sh");
		Assert.IsTrue(File.Exists(scriptPath), $"Expected the provisioning script at '{scriptPath}'.");
		string script = File.ReadAllText(scriptPath).Replace("\r\n", "\n", StringComparison.Ordinal);
		StringAssert.Contains(script, LinuxEnterpriseCertificateSignerService.PackageSetupCommandStub);
	}

	private static string FindRepositoryRoot()
	{
		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		for (; directory != null; directory = directory.Parent)
		{
			if (File.Exists(Path.Combine(directory.FullName, "FuseCP.sln")))
				return directory.FullName;
		}
		return null;
	}

	[TestMethod]
	public void SetupAndServiceGuardRejectApplicationWritableRuntime()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required to validate the signer runtime guard.");
			return;
		}
		VerifyRuntimeGuard();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyRuntimeGuard()
	{
		string root = Path.Combine("/usr/local", $"fusecp-signer-guard-{Guid.NewGuid():N}");
		string runtime = Path.Combine(root, "runtime");
		string unitDirectory = Path.Combine(root, "units");
		string command = Path.Combine(root, "setup");
		string assembly = Path.Combine(runtime, "FuseCP.Core.dll");
		string dotnet = Path.Combine(root, "dotnet");
		const UnixFileMode directoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
			UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
			UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
		const UnixFileMode fileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
			UnixFileMode.GroupRead | UnixFileMode.OtherRead;
		try
		{
			Directory.CreateDirectory(root, directoryMode);
			Directory.CreateDirectory(runtime, directoryMode);
			Directory.CreateDirectory(Path.Combine(root, "host"), directoryMode);
			Directory.CreateDirectory(Path.Combine(root, "shared"), directoryMode);
			File.SetUnixFileMode(root, directoryMode);
			File.SetUnixFileMode(runtime, directoryMode);
			string framework = Path.Combine(root, "shared", "framework.dll");
			File.WriteAllText(framework, "fixture");
			File.SetUnixFileMode(framework, fileMode);
			File.WriteAllText(assembly, "fixture");
			File.SetUnixFileMode(assembly, fileMode);
			File.WriteAllText(dotnet, "#!/bin/sh\nprintf executed\n");
			File.SetUnixFileMode(dotnet, fileMode | UnixFileMode.UserExecute |
				UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
			LinuxEnterpriseCertificateSignerService.Install(assembly, dotnet, unitDirectory, command);

			var check = RunGuard(command, "--validate-signer-runtime");
			Assert.AreEqual(0, check.ExitCode, check.Error);
			Assert.AreEqual("", check.Output);
			var setup = RunGuard(command);
			Assert.AreEqual(0, setup.ExitCode, setup.Error);
			Assert.AreEqual("executed", setup.Output);

			string recoveryAssembly = Path.Combine(runtime, "FuseCP.Installer.dll");
			string recoveryCommand = Path.Combine(root, "recovery");
			File.WriteAllText(recoveryAssembly, "fixture");
			File.SetUnixFileMode(recoveryAssembly, fileMode);
			File.WriteAllText(dotnet, "#!/bin/sh\nprintf '%s|%s' \"${DOTNET_STARTUP_HOOKS-unset}\" \"$2\"\n");
			LinuxEnterpriseCertificateSignerService.InstallRecovery(recoveryAssembly, dotnet, unitDirectory, recoveryCommand);
			LinuxEnterpriseCertificateSignerService.Install(assembly, dotnet, unitDirectory, command, recoveryCommand);
			string recoveryUnit = File.ReadAllText(LinuxEnterpriseCertificateSignerService.RecoveryUnitPath(unitDirectory));
			string signerUnit = File.ReadAllText(LinuxEnterpriseCertificateSignerService.UnitPath(unitDirectory));
			StringAssert.Contains(recoveryUnit, "User=root");
			StringAssert.Contains(recoveryUnit, "Restart=always");
			StringAssert.Contains(recoveryUnit, "WantedBy=multi-user.target");
			StringAssert.Contains(signerUnit, "ExecStartPre=+\"" + recoveryCommand + "\" --linux-signer-runtime-check");
			var recoveryCheck = RunGuard(recoveryCommand, "--linux-signer-runtime-check");
			Assert.AreEqual(0, recoveryCheck.ExitCode, recoveryCheck.Error);
			Assert.AreEqual("unset|--linux-signer-runtime-check", recoveryCheck.Output);
			Assert.AreNotEqual(0, RunGuard(recoveryCommand, "--unknown").ExitCode);
			File.SetUnixFileMode(recoveryAssembly, fileMode | UnixFileMode.OtherWrite);
			Assert.AreNotEqual(0, RunGuard(recoveryCommand, "--linux-signer-runtime-watch").ExitCode);
			File.SetUnixFileMode(recoveryAssembly, fileMode);
			File.WriteAllText(recoveryCommand, "#!/bin/sh\nexit 1\n");
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.InstallRecovery(recoveryAssembly, dotnet, unitDirectory, recoveryCommand));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.RemoveRecovery(unitDirectory, recoveryCommand));
			Assert.AreEqual(recoveryUnit, File.ReadAllText(LinuxEnterpriseCertificateSignerService.RecoveryUnitPath(unitDirectory)));

			File.SetUnixFileMode(framework, fileMode | UnixFileMode.OtherWrite);
			AssertGuardRejects(command);
			File.SetUnixFileMode(framework, fileMode);
			Assert.AreEqual(0, Syscall.chown(assembly, 65534, 0));
			AssertGuardRejects(command);
			Assert.AreEqual(0, Syscall.chown(assembly, 0, 0));
			File.SetUnixFileMode(assembly, fileMode | UnixFileMode.GroupWrite);
			AssertGuardRejects(command);
			File.SetUnixFileMode(assembly, fileMode);
			string link = Path.Combine(runtime, "link.dll");
			File.CreateSymbolicLink(link, assembly);
			AssertGuardRejects(command);
			File.Delete(link);
			Assert.AreEqual(0, Syscall.link(assembly, link));
			AssertGuardRejects(command);
			File.Delete(link);
			File.SetUnixFileMode(root, directoryMode | UnixFileMode.OtherWrite);
			AssertGuardRejects(command);
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}

	private static void AssertGuardRejects(string command)
	{
		var result = RunGuard(command);
		Assert.AreNotEqual(0, result.ExitCode);
		Assert.AreEqual("", result.Output);
		StringAssert.Contains(result.Error, "root-owned, non-writable");
	}

	private static (int ExitCode, string Output, string Error) RunGuard(string command, params string[] arguments)
	{
		var start = new ProcessStartInfo(command)
		{
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};
		start.Environment["DOTNET_STARTUP_HOOKS"] = "untrusted";
		foreach (string argument in arguments)
			start.ArgumentList.Add(argument);
		using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start signer runtime guard.");
		string output = process.StandardOutput.ReadToEnd();
		string error = process.StandardError.ReadToEnd();
		process.WaitForExit();
		return (process.ExitCode, output, error);
	}

	[TestMethod]
	public void RefusesToOverwriteUnmanagedSignerUnit()
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required to validate systemd asset installation.");
			return;
		}

		string root = Path.Combine(Path.GetTempPath(), $"fusecp-core-signer-{Guid.NewGuid():N}");
		string unitDirectory = Path.Combine(root, "etc", "systemd", "system");
		string unitPath = LinuxEnterpriseCertificateSignerService.UnitPath(unitDirectory);
		string commandPath = Path.Combine(root, "usr", "local", "sbin", "fusecp-certificate-signer-setup");
		try
		{
			Directory.CreateDirectory(unitDirectory);
			File.WriteAllText(unitPath, "[Service]\nExecStart=/custom/signer\n");
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.Install(
					Path.Combine(root, "FuseCP.Core.dll"),
					"/usr/bin/dotnet", unitDirectory, commandPath));
			Assert.AreEqual("[Service]\nExecStart=/custom/signer\n", File.ReadAllText(unitPath));
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void UnmanagedSetupCommandPreventsChangesToManagedUnit()
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required to validate systemd asset installation.");
			return;
		}

		string root = Path.Combine(Path.GetTempPath(), $"fusecp-core-signer-{Guid.NewGuid():N}");
		string unitDirectory = Path.Combine(root, "units");
		string unit = LinuxEnterpriseCertificateSignerService.UnitPath(unitDirectory);
		string command = Path.Combine(root, "setup");
		try
		{
			LinuxEnterpriseCertificateSignerService.Install(Path.Combine(root, "old.dll"), "/usr/bin/dotnet", unitDirectory, command);
			string originalUnit = File.ReadAllText(unit);
			File.WriteAllText(command, "#!/bin/sh\nexit 1\n");

			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.ValidateInstallation(unitDirectory, command));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.Install(Path.Combine(root, "new.dll"), "/usr/bin/dotnet", unitDirectory, command));
			Assert.AreEqual(originalUnit, File.ReadAllText(unit));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.Remove(unitDirectory, command));
			Assert.AreEqual(originalUnit, File.ReadAllText(unit));
			Assert.AreEqual("#!/bin/sh\nexit 1\n", File.ReadAllText(command));

			File.Delete(command);
			Assert.AreEqual(0, Syscall.mkfifo(command, FilePermissions.S_IRUSR | FilePermissions.S_IWUSR));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.Install(Path.Combine(root, "new.dll"), "/usr/bin/dotnet", unitDirectory, command));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.Remove(unitDirectory, command));
			Assert.AreEqual(originalUnit, File.ReadAllText(unit));
			File.Delete(command);
			File.CreateSymbolicLink(command, Path.Combine(root, "missing"));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.Install(Path.Combine(root, "new.dll"), "/usr/bin/dotnet", unitDirectory, command));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerService.Remove(unitDirectory, command));
			Assert.AreEqual(originalUnit, File.ReadAllText(unit));
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}
}
