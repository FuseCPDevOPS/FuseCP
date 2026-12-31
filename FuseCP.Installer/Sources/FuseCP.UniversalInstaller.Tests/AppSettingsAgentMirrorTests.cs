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

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class AppSettingsAgentMirrorTests
{
	[TestMethod]
	public void SerializedSettingsCarryIdenticalAgentAndPasswordValues()
	{
		var settings = new AppSettings
		{
			Server = new AppSettings.ServerSetting { Password = "SHA256:mirror" },
			Agent = new AppSettings.AgentSetting { Password = "SHA256:mirror" }
		};

		string json = JsonConvert.SerializeObject(settings, new JsonSerializerSettings
		{
			ContractResolver = new AppSettings.IgnoreAllowedHostsResolver()
		});
		JObject parsed = JObject.Parse(json);

		Assert.AreEqual("SHA256:mirror", (string?)parsed["Server"]?["Password"]);
		Assert.AreEqual("SHA256:mirror", (string?)parsed["Agent"]?["Password"]);
	}

	[TestMethod]
	public void EmptyAgentSectionIsOmittedFromSerializedSettings()
	{
		var settings = new AppSettings
		{
			Server = new AppSettings.ServerSetting { Password = "SHA256:mirror" }
		};

		string json = JsonConvert.SerializeObject(settings, new JsonSerializerSettings
		{
			ContractResolver = new AppSettings.IgnoreAllowedHostsResolver()
		});

		Assert.IsNull(JObject.Parse(json)["Agent"]);
		Assert.IsNotNull(JObject.Parse(json)["Server"]);
	}

	[TestMethod]
	public void LegacyTemplateAgentSectionSurvivesDeserializationRoundTrip()
	{
		const string legacy = @"{ ""Agent"": { ""Password"": ""legacy-value"" } }";

		AppSettings parsed = JsonConvert.DeserializeObject<AppSettings>(legacy)!;
		string json = JsonConvert.SerializeObject(parsed, new JsonSerializerSettings
		{
			ContractResolver = new AppSettings.IgnoreAllowedHostsResolver()
		});

		Assert.AreEqual("legacy-value", (string?)JObject.Parse(json)["Agent"]?["Password"]);
	}
}