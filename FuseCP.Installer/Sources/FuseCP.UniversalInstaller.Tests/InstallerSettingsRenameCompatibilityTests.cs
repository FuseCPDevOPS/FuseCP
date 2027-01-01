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

using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace FuseCP.UniversalInstaller.Tests;

/// <summary>
/// Guards the Enterprise→Core identifier rename against persisted-state breakage: installer.settings.json
/// and appsettings.hardened.json written by older builds carry the legacy "EnterpriseServer" keys, and
/// renamed members must keep reading and writing those exact keys ([JsonProperty] pins). Upgrades from
/// SolidCP-era and pre-rename FuseCP installations depend on this contract.
/// </summary>
[TestClass]
public class InstallerSettingsRenameCompatibilityTests
{
	[TestMethod]
	public void LegacyInstallerSettingsJsonLoadsIntoRenamedMembers()
	{
		const string legacyJson = @"{
  ""Server"": { ""Urls"": ""http://localhost:9003"" },
  ""EnterpriseServer"": { ""DatabaseName"": ""FuseCP"", ""Urls"": ""http://localhost:9002"" },
  ""WebPortal"": {
    ""EnterpriseServerUrl"": ""assembly://FuseCP.Core"",
    ""EnterpriseServerPath"": ""..\\EnterpriseServer"",
    ""EmbedEnterpriseServer"": true,
    ""ExposeEnterpriseServerWebServices"": false
  }
}";
		var settings = JsonConvert.DeserializeObject<InstallerSettings>(legacyJson);
		Assert.IsNotNull(settings.Core);
		Assert.AreEqual("FuseCP", settings.Core.DatabaseName);
		Assert.AreEqual("assembly://FuseCP.Core", settings.WebPortal.CoreUrl);
		Assert.AreEqual(Path.Combine("..", "EnterpriseServer"), settings.WebPortal.CorePath);
		Assert.IsTrue(settings.WebPortal.EmbedCore);
		Assert.IsFalse(settings.WebPortal.ExposeCoreWebServices);
	}

	[TestMethod]
	public void SerializedSettingsKeepLegacyWireKeys()
	{
		var settings = new InstallerSettings
		{
			Core = new CoreSettings { DatabaseName = "FuseCP" },
			WebPortal = new WebPortalSettings(),
		};
		string json = JsonConvert.SerializeObject(settings);
		StringAssert.Contains(json, "\"EnterpriseServer\"", "The Core component section must keep its legacy wire key.");
		Assert.IsFalse(json.Contains("\"Core\":"), "No new wire key may be introduced by the rename.");
		StringAssert.Contains(json, "\"EnterpriseServerUrl\"", "Embedded-Core URL must keep its legacy wire key.");
		StringAssert.Contains(json, "\"EmbedEnterpriseServer\"", "Embed flag must keep its legacy wire key.");
		Assert.IsFalse(json.Contains("\"EmbedCore\""), "No new wire key may be introduced by the rename.");
	}

	[TestMethod]
	public void HardenedAppSettingsCoreSectionKeepsLegacyKey()
	{
		var model = new AppSettings();
		model.Core = new AppSettings.CoreSetting { CryptoKey = "k" };
		string json = JsonConvert.SerializeObject(model);
		StringAssert.Contains(json, "\"EnterpriseServer\"", "FuseCP.Agent reads the EnterpriseServer section name from appsettings.hardened.json.");
		Assert.IsFalse(json.Contains("\"Core\":"), "The hardened settings section key must not change during upgrades.");
	}
}