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
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class EnterpriseAdminPasswordTests
{
	[TestMethod]
	public void PrepareGeneratesPasswordAndCapturesDisplayWhenEmpty()
	{
		var settings = new EnterpriseServerSettings();
		Assert.IsNull(settings.ServerAdminPassword);

		Installer.PrepareGeneratedServerAdminPassword(settings);

		Assert.AreEqual(24, settings.ServerAdminPassword.Length);
		Assert.IsTrue(settings.ServerAdminPassword.All(character => Utils.ServerPasswordAlphabet.Contains(character)));
		Assert.AreEqual(settings.ServerAdminPassword, settings.ServerAdminPasswordDisplay);

		var first = settings.ServerAdminPassword;
		Installer.PrepareGeneratedServerAdminPassword(settings);
		Assert.AreEqual(first, settings.ServerAdminPassword);
	}

	[TestMethod]
	public void PreparePreservesExistingPasswordAndRefreshesDisplay()
	{
		var settings = new EnterpriseServerSettings { ServerAdminPassword = "Existing#Admin-Value" };

		Installer.PrepareGeneratedServerAdminPassword(settings);

		Assert.AreEqual("Existing#Admin-Value", settings.ServerAdminPassword);
		Assert.AreEqual("Existing#Admin-Value", settings.ServerAdminPasswordDisplay);
	}

	[TestMethod]
	public void DisplayValueIsMarkedJsonIgnoreSoItNeverPersists()
	{
		Assert.IsNotNull(typeof(EnterpriseServerSettings).GetProperty("ServerAdminPasswordDisplay")
			?.GetCustomAttribute<JsonIgnoreAttribute>());
	}
}