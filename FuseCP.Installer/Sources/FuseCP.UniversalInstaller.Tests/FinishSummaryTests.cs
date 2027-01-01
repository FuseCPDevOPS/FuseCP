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
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class FinishSummaryTests
{
	[TestMethod]
	public void RecordValuesListOneTimePasswordsOnlyWithCoreNaming()
	{
		var settings = new InstallerSettings
		{
			Server = new ServerSettings { ServerPasswordDisplay = "test-server-password" },
			EnterpriseServer = new EnterpriseServerSettings { ServerAdminPasswordDisplay = "test-admin-password" }
		};
		var lines = FinishSummary.BuildRecordValues(settings);
		Assert.IsTrue(lines.Contains("Record these values now. They are shown only once:"));
		Assert.IsTrue(lines.Contains("- Server password: test-server-password"));
		Assert.IsTrue(lines.Contains("- Core administrator (serveradmin) password: test-admin-password"));
		Assert.IsFalse(lines.Any(line => line.Contains("fingerprint", StringComparison.OrdinalIgnoreCase)),
			"The fingerprint is persisted elsewhere and must not be duplicated in the record block.");
		Assert.IsFalse(lines.Any(line => line.Contains("Enterprise", StringComparison.Ordinal)),
			"The renamed component must be referenced as Core, never Enterprise.");
	}

	[TestMethod]
	public void RecordValuesEmptyWhenNoOneTimeSecretsExist()
	{
		var settings = new InstallerSettings
		{
			Server = new ServerSettings { CertificateFingerprintDisplay = "0643CA4FA8489D537B687BA04DB9524D8787EDB416F486D951DDE75DAD04461F" },
			EnterpriseServer = new EnterpriseServerSettings()
		};
		Assert.AreEqual(0, FinishSummary.BuildRecordValues(settings).Count);
	}
}