// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class InstallerStartupResolutionTests
{
	[TestMethod]
	public void GetTypeResolvesKnownTypeWithoutNullReference()
	{
		var type = Installer.Current.GetType("FuseCP.UniversalInstaller.Core.Program, FuseCP.UniversalInstaller.Core");
		Assert.IsNotNull(type);
	}

	[TestMethod]
	public void UiResolutionCompletesWithoutNullReference()
	{
		Assert.IsNotNull(UI.WinFormsUI);
		Assert.IsNotNull(UI.ConsoleUI);
		Assert.IsNotNull(UI.AvaloniaUI);
	}
}