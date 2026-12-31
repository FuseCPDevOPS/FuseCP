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
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class DirectoryDeletionRetryTests
{
	private sealed class ProbeInstaller : WindowsInstaller
	{
		public override Version Version => new Version(1, 0);
		public override void SetAppDomainUnhandledException() { }
		public override bool CheckSecurity() => false;
		public override void RestartAsAdmin() { }
	}

	[TestMethod]
	public void DeleteDirectoryWithRetryRemovesUnlockedTree()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-delete-{Guid.NewGuid():N}");
		try
		{
			Directory.CreateDirectory(Path.Combine(root, "sub"));
			File.WriteAllText(Path.Combine(root, "sub", "file.txt"), "payload");
			new ProbeInstaller().DeleteDirectoryWithRetry(root);
			Assert.IsFalse(Directory.Exists(root));
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public void DeleteDirectoryWithRetryReportsHoldingProcessAfterAttempts()
	{
		if (!OperatingSystem.IsWindows())
			Assert.Inconclusive("This test requires Windows file-lock semantics.");

		var root = Path.Combine(Path.GetTempPath(), $"fusecp-locked-{Guid.NewGuid():N}");
		try
		{
			Directory.CreateDirectory(root);
			using var locker = new FileStream(Path.Combine(root, "locked.bin"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
			IOException failure = null;
			try
			{
				new ProbeInstaller().DeleteDirectoryWithRetry(root, attempts: 2, delayMilliseconds: 10);
			}
			catch (IOException ex)
			{
				failure = ex;
			}
			Assert.IsNotNull(failure, "A persistently locked directory should surface an IOException.");
			StringAssert.Contains(failure.Message, "may be holding files");
			Assert.IsTrue(Directory.Exists(root));
		}
		finally
		{
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}
}