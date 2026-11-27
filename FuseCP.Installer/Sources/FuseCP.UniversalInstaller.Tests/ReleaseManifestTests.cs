// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class ReleaseManifestTests
{
	[TestMethod]
	public void ReadsPackageNamesFromReleaseManifest()
	{
		var json = JsonConvert.DeserializeObject<ElementJson>(
			"{\"fullFile\":\"portal.7z\",\"updateFile\":\"portal-update.7z\"}");

		var component = new ElementInfo(json);

		Assert.AreEqual("portal.7z", component.FullFilePath);
		Assert.AreEqual("portal-update.7z", component.UpgradeFilePath);
	}

	[TestMethod]
	public void PreservesExistingPackagePathFields()
	{
		var json = JsonConvert.DeserializeObject<ElementJson>(
			"{\"fullFilePath\":\"current.7z\",\"upgradeFilePath\":\"current-update.7z\"," +
			"\"fullFile\":\"other.7z\",\"updateFile\":\"other-update.7z\"}");

		var component = new ElementInfo(json);

		Assert.AreEqual("current.7z", component.FullFilePath);
		Assert.AreEqual("current-update.7z", component.UpgradeFilePath);
	}

	[TestMethod]
	public void PreservesChecksumsWhenComponentsAreCopied()
	{
		var json = JsonConvert.DeserializeObject<ElementJson>(
			"{\"version\":\"2.0.0\",\"fullSha256\":\"full-hash\",\"updateSha256\":\"update-hash\"}");
		var component = new ComponentInfo(new ElementInfo(json));
		component.Mirror = true;
		var update = new ComponentUpdateInfo(component);
		var selected = new ComponentInfo(component, update);
		var release = new ComponentUpdateInfo((ReleaseFileInfo)selected, "v2.0.0");

		Assert.AreEqual("full-hash", new RemoteFile(release, true).Sha256);
		Assert.AreEqual("update-hash", new RemoteFile(release, false).Sha256);
		Assert.IsTrue(release.Mirror);
	}

	[TestMethod]
	public void ReadsCaseInsensitivePlatformsFromManifest()
	{
		var json = JsonConvert.DeserializeObject<ElementJson>(
			"{\"version\":\"2.0.0\",\"platforms\":\"windows, unix\"}");

		var component = new ComponentInfo(new ElementInfo(json));

		Assert.AreEqual(Platforms.All, component.Platforms);
	}

	[TestMethod]
	public void RejectsUnknownPlatforms()
	{
		var json = JsonConvert.DeserializeObject<ElementJson>(
			"{\"version\":\"2.0.0\",\"platforms\":\"windows,unknown\"}");

		Assert.Throws<FormatException>(() => new ComponentInfo(new ElementInfo(json)));
	}
}
