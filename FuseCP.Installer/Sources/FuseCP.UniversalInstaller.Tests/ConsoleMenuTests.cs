// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System.Collections.Generic;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class ConsoleMenuTests
{
	[TestMethod]
	public void ButtonOnlyMenuDisplaysNumbersWithoutChangingButtonNames()
	{
		const string template = "Choose:\n[  Install  ]  [*  Back  ]";

		var result = ConsoleForm.FormatNumberedMenu(template, 80, out var numbered);

		Assert.IsTrue(numbered);
		Assert.AreEqual("Choose:\n1. [  Install  ]  2. [*  Back  ]", result);
	}

	[TestMethod]
	public void NumberActivatesOnlyTheCorrespondingButton()
	{
		var first = new Button();
		var second = new Button();
		var clicks = 0;
		second.Click = () => clicks++;
		var buttons = new List<Button> { first, second };

		Assert.IsFalse(ConsoleForm.ActivateNumberedButton(buttons, '3'));
		Assert.IsFalse(ConsoleForm.ActivateNumberedButton(buttons, '0'));
		Assert.IsTrue(ConsoleForm.ActivateNumberedButton(buttons, '2'));
		Assert.IsFalse(first.Clicked);
		Assert.IsTrue(second.Clicked);
		Assert.AreEqual(1, clicks);
	}

	[TestMethod]
	public void EnterInTextFormDefaultsToNextRatherThanBack()
	{
		var next = new Button { Name = "Next" };
		var back = new Button { Name = "Back" };
		var fields = new FieldList { new TextField { Name = "Path" }, next, back };

		ConsoleForm.SetImplicitDefaultButton(fields);

		Assert.IsTrue(next.Default);
		Assert.IsFalse(back.Default);
	}

	[TestMethod]
	public void ExplicitDefaultAndButtonOnlyMenuKeepExistingBehavior()
	{
		var next = new Button { Name = "Next" };
		var back = new Button { Name = "Back", Default = true };
		ConsoleForm.SetImplicitDefaultButton(new FieldList { new TextField { Name = "Path" }, next, back });
		Assert.IsFalse(next.Default);
		Assert.IsTrue(back.Default);

		next = new Button { Name = "Next" };
		back = new Button { Name = "Back" };
		ConsoleForm.SetImplicitDefaultButton(new FieldList { next, back });
		Assert.IsFalse(next.Default);
		Assert.IsTrue(back.Default);
	}

	[TestMethod]
	[DataRow("Database: [?DatabaseName   ]\n[ Next ] [ Back ]", 80)]
	[DataRow("[xEnabled] Enabled\n[ Save ] [ Cancel ]", 80)]
	[DataRow("[ One ] [ Two ]", 16)]
	[DataRow("[1] [2] [3] [4] [5] [6] [7] [8] [9] [10]", 120)]
	public void MixedOrOversizedFormsKeepExistingNavigation(string template, int width)
	{
		var result = ConsoleForm.FormatNumberedMenu(template, width, out var numbered);

		Assert.IsFalse(numbered);
		Assert.AreEqual(template, result);
	}
}
