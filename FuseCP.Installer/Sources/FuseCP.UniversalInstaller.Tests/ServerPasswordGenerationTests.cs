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
public class ServerPasswordGenerationTests
{
	[TestMethod]
	public void GeneratedPasswordsUseDefaultLengthAndUnambiguousAlphabet()
	{
		var password = Utils.GenerateServerPassword();
		Assert.AreEqual(24, password.Length);
		Assert.IsTrue(password.All(character => Utils.ServerPasswordAlphabet.Contains(character)));
	}

	[TestMethod]
	public void GeneratedPasswordsAreRandomizedAndRespectRequestedLength()
	{
		var first = Utils.GenerateServerPassword();
		var second = Utils.GenerateServerPassword();
		Assert.AreNotEqual(first, second);
		Assert.AreEqual(40, Utils.GenerateServerPassword(40).Length);
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Utils.GenerateServerPassword(0));
	}

	[TestMethod]
	public void DisplayValuesAreMarkedJsonIgnoreSoTheyNeverPersist()
	{
		Assert.IsNotNull(typeof(ServerSettings).GetProperty("ServerPasswordDisplay")
			?.GetCustomAttribute<JsonIgnoreAttribute>());
		Assert.IsNotNull(typeof(ServerSettings).GetProperty("CertificateFingerprintDisplay")
			?.GetCustomAttribute<JsonIgnoreAttribute>());
	}
}