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
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class CertificateScriptRunnerTests
{
	private const string ProbeScriptName = "fusecp-capture-probe.ps1";

	private sealed class ProbeInstaller : WindowsInstaller
	{
		public override Version Version => new Version(1, 0);
		public override void SetAppDomainUnhandledException() { }
		public override bool CheckSecurity() => false;
		public override void RestartAsAdmin() { }
		public void RunCaptured(string scriptContents, out string scriptPath)
		{
			string toolsDirectory = Path.Combine(AppContext.BaseDirectory, "Tools");
			Directory.CreateDirectory(toolsDirectory);
			scriptPath = Path.Combine(toolsDirectory, ProbeScriptName);
			File.WriteAllText(scriptPath, scriptContents);
			RunCertificateIntegrationScript(ProbeScriptName, captureOutput: true, Array.Empty<string>());
		}
	}

	[TestMethod]
	public void CapturedScriptOutputIsLoggedAndSuccessReturnsSilently()
	{
		if (!OperatingSystem.IsWindows())
			Assert.Inconclusive("This test requires Windows PowerShell.");

		var installer = new ProbeInstaller();
		string scriptPath = null;
		try
		{
			installer.RunCaptured("[Console]::Out.WriteLine('probe-output-line'); exit 0;", out scriptPath);
			StringAssert.Contains(string.Join("\n", installer.InstallLogs), "[fusecp-capture-probe.ps1] probe-output-line");
		}
		finally
		{
			Cleanup(scriptPath);
		}
	}

	[TestMethod]
	public void FailedCapturedScriptCarriesExitCodeAndOutputTail()
	{
		if (!OperatingSystem.IsWindows())
			Assert.Inconclusive("This test requires Windows PowerShell.");

		var installer = new ProbeInstaller();
		string scriptPath = null;
		try
		{
			InvalidOperationException failure = null;
			try
			{
				installer.RunCaptured("[Console]::Error.WriteLine('probe-failure-detail'); exit 3;", out scriptPath);
			}
			catch (InvalidOperationException ex)
			{
				failure = ex;
			}
			Assert.IsNotNull(failure, "The failing probe script should surface an InvalidOperationException.");
			StringAssert.Contains(failure.Message, "exit code 3");
			StringAssert.Contains(failure.Message, "probe-failure-detail");
			StringAssert.Contains(failure.Message, "Command:");
			StringAssert.Contains(string.Join("\n", installer.InstallLogs), "[fusecp-capture-probe.ps1] probe-failure-detail");
		}
		finally
		{
			Cleanup(scriptPath);
		}
	}

	private static void Cleanup(string scriptPath)
	{
		if (scriptPath != null && File.Exists(scriptPath))
			File.Delete(scriptPath);
	}
}