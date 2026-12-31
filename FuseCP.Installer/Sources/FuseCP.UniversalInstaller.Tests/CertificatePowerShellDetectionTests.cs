// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class CertificatePowerShellDetectionTests
{
	[TestMethod]
	public void SearchRootsCoverMachineAndPerUserInstallLocations()
	{
		var roots = WindowsInstaller.PowerShell7SearchRoots().ToList();
		CollectionAssert.Contains(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7"));
		CollectionAssert.Contains(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PowerShell", "7"));
		string programW6432 = Environment.GetEnvironmentVariable("ProgramW6432");
		if (!string.IsNullOrWhiteSpace(programW6432))
			CollectionAssert.Contains(roots, Path.Combine(programW6432, "PowerShell", "7"));
		Assert.IsTrue(roots.All(root => root.EndsWith(Path.Combine("PowerShell", "7"), StringComparison.Ordinal)));
	}

	[TestMethod]
	public void ScriptHostCandidatesPreferPowerShell7AndIncludeWindowsPowerShell()
	{
		var candidates = WindowsInstaller.ScriptHostCandidates().ToList();
		Assert.IsTrue(candidates.Count > 0);
		Assert.IsTrue(candidates.All(candidate =>
			candidate.EndsWith("pwsh.exe", StringComparison.Ordinal) ||
			candidate.EndsWith("powershell.exe", StringComparison.Ordinal)));
		int lastPwsh = candidates.FindLastIndex(candidate => candidate.EndsWith("pwsh.exe", StringComparison.Ordinal));
		int firstWindowsPowerShell = candidates.FindIndex(candidate => candidate.EndsWith("powershell.exe", StringComparison.Ordinal));
		if (OperatingSystem.IsWindows() && firstWindowsPowerShell >= 0)
		{
			Assert.IsTrue(lastPwsh < firstWindowsPowerShell);
			CollectionAssert.Contains(candidates, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe"));
			CollectionAssert.Contains(candidates, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SysWOW64", "WindowsPowerShell", "v1.0", "powershell.exe"));
		}
	}

	[TestMethod]
	public void CandidatesIncludePathEntriesAndFixedRoots()
	{
		var candidates = WindowsInstaller.PowerShell7Candidates().ToList();
		Assert.IsTrue(candidates.Count > 0);
		Assert.IsTrue(candidates.All(candidate => candidate.EndsWith("pwsh.exe", StringComparison.Ordinal)));
		CollectionAssert.Contains(candidates, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"));
		CollectionAssert.Contains(candidates, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PowerShell", "7", "pwsh.exe"));
		string pathEnvironment = Environment.GetEnvironmentVariable("PATH");
		if (!string.IsNullOrWhiteSpace(pathEnvironment))
		{
			string firstDirectory = pathEnvironment.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)[0].Trim('"');
			CollectionAssert.Contains(candidates, Path.Combine(firstDirectory, "pwsh.exe"));
		}
	}
}