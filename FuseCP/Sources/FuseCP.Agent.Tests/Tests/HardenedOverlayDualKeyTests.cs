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

using FuseCP.Agent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace FuseCP.Agent.Tests;

[TestClass]
public class HardenedOverlayDualKeyTests
{
	[TestMethod]
	public void WrittenOverlayMirrorsSecretUnderBothAgentAndServerKeys()
	{
		string directory = Path.Combine(Path.GetTempPath(), $"fusecp-overlay-{Guid.NewGuid():N}");
		string target = Path.Combine(directory, "appsettings.hardened.json");
		try
		{
			ServerAuthenticationOverlayWriter.Write("SHA256:testdigest", false, target);

			JObject overlay = JObject.Parse(File.ReadAllText(target));
			Assert.AreEqual("SHA256:testdigest", (string?)overlay["Agent"]?["Password"]);
			Assert.AreEqual("SHA256:testdigest", (string?)overlay["Server"]?["Password"]);
			Assert.IsFalse((bool?)overlay["Agent"]!["AllowLegacyPasswordAuthentication"]!);
			Assert.IsFalse((bool?)overlay["Server"]!["AllowLegacyPasswordAuthentication"]!);
		}
		finally
		{
			if (File.Exists(target)) File.Delete(target);
			if (Directory.Exists(directory)) Directory.Delete(directory);
		}
	}
}