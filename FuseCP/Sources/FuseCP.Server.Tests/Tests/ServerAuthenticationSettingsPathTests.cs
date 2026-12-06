// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using FuseCP.Server;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Server.Tests;

[TestClass]
public class ServerAuthenticationSettingsPathTests
{
	[TestMethod]
	public void ServiceOverrideTakesPrecedenceOverExistingLegacyFile()
	{
		string legacyDirectory = Path.Combine(Path.GetTempPath(), $"fusecp-auth-path-{Guid.NewGuid():N}");
		Directory.CreateDirectory(legacyDirectory);
		string legacyPath = Path.Combine(legacyDirectory, "appsettings.hardened.json");
		string servicePath = Path.Combine(legacyDirectory, "service", "appsettings.hardened.json");
		try
		{
			File.WriteAllText(legacyPath, "{}");
			Assert.AreEqual(servicePath, ServerAuthenticationSettingsPath.Resolve(servicePath, new[] { legacyDirectory }));
			Assert.AreEqual(legacyPath, ServerAuthenticationSettingsPath.Resolve(null!, new[] { legacyDirectory }));
		}
		finally
		{
			File.Delete(legacyPath);
			Directory.Delete(legacyDirectory);
		}
	}
}
