// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

		using System;
		using System.IO;
using FuseCP.Providers.Common;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	[TestClass]
	public class ReleaseVersionMarkerTests
	{
		[TestMethod]
		public void RoundTripsPrereleaseTagsAndFallsBackWhenAbsent()
		{
			var directory = Path.Join(Path.GetTempPath(), "fusecp-marker-" + Guid.NewGuid().ToString("N"));
			try
			{
				Assert.IsNull(ReleaseVersionMarker.Read(directory, "core"), "A missing marker must read as null so callers fall back.");

				Assert.IsTrue(ReleaseVersionMarker.Write(directory, "Core", " v2.0.0-beta.21 "));
				Assert.AreEqual(".fusecp-core.version", ReleaseVersionMarker.GetFileName("Core"));
				Assert.AreEqual("v2.0.0-beta.21", ReleaseVersionMarker.Read(directory, "core"));

				File.WriteAllText(Path.Join(directory, ".fusecp-portal.version"), "   ");
				Assert.IsNull(ReleaseVersionMarker.Read(directory, "portal"), "Blank markers must read as null.");

				Assert.IsFalse(ReleaseVersionMarker.Write(directory, "agent", null));
			}
			finally
			{
				try { Directory.Delete(directory, true); } catch (IOException) { /* Best-effort cleanup; a locked temp directory must not fail the test. */ }
			}
		}
	}
}