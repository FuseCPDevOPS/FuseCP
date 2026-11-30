// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.Security.Principal;
using System.Threading;
using FuseCP.Providers.OS;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class SchedulerInstallationTests
{
	private sealed class FakeServices : ServiceController
	{
		public List<string> Operations { get; } = new();
		public OSService Existing { get; set; }
		public bool FailStop { get; set; }
		public IPrincipal PrincipalAtStop { get; private set; }
		public bool PrincipalWasAdministrator { get; private set; }
		public override bool IsInstalled => true;
		public override IEnumerable<OSService> All()
		{
			Operations.Add("inspect");
			return Existing == null ? Array.Empty<OSService>() : new[] { Existing };
		}
		public override OSService Info(string serviceId) => Existing;
		public override ServiceManager Install(ServiceDescription service) => throw new AssertFailedException("No service must be installed.");
		public override void SystemReboot() => throw new AssertFailedException("No reboot is permitted.");
		public override void ChangeStatus(string serviceId, OSServiceStatus status)
		{
			Operations.Add("stop");
			PrincipalAtStop = Thread.CurrentPrincipal;
			if (OperatingSystem.IsWindows() && PrincipalAtStop is WindowsPrincipal windowsPrincipal)
				PrincipalWasAdministrator = windowsPrincipal.IsInRole(WindowsBuiltInRole.Administrator);
			if (FailStop) throw new InvalidOperationException("Stop failed.");
		}
		public override void Disable(string serviceId) => Operations.Add("disable");
		public override void Remove(string serviceId) => Operations.Add("remove");
	}

	private sealed class TestInstaller : WindowsInstaller
	{
		public FakeServices Services { get; } = new();
		public List<string> InstallSteps { get; } = new();
		public override ServiceController ServiceController => Services;
		public override bool IsWindows => true;
		public override void CountInstallDatabaseStatements() => InstallSteps.Add("count");
		public override void InstallEnterpriseServerPrerequisites() => InstallSteps.Add("prerequisites");
		public override void CopyEnterpriseServer(bool clearDestination = false, Func<string, string> filter = null) => InstallSteps.Add("copy");
		public override void CreateEnterpriseServerUser() => InstallSteps.Add("user");
		public override void InstallDatabase() => InstallSteps.Add("database");
		public override void ConfigureEnterpriseServer() => InstallSteps.Add("configuration");
		public override void SetEnterpriseServerFilePermissions() => InstallSteps.Add("permissions");
		public override void SetEnterpriseServerFileOwner() => InstallSteps.Add("owner");
		public override void InstallEnterpriseServerWebsite() => InstallSteps.Add("website");
	}

	[TestMethod]
	public void FreshModernEnterpriseDoesNotManageAnAbsentScheduler()
	{
		var installer = new TestInstaller();
		installer.Settings.EnterpriseServer.RunOnNetCore = true;
		installer.InstallEnterpriseServer();
		CollectionAssert.AreEqual(new[] { "inspect" }, installer.Services.Operations);
		Assert.IsTrue(installer.InstallSteps.Contains("website"));
	}

	[TestMethod]
	public void FreshModernEnterpriseRejectsExistingSchedulerBeforeInstallation()
	{
		var installer = new TestInstaller();
		installer.Settings.EnterpriseServer.RunOnNetCore = true;
		installer.Services.Existing = new OSService { Id = "fusecp.schedulerservice" };
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.InstallEnterpriseServer());
		Assert.AreEqual(0, installer.InstallSteps.Count);
		CollectionAssert.AreEqual(new[] { "inspect" }, installer.Services.Operations);
	}

	[TestMethod]
	public void RemovingAbsentLegacySchedulerDoesNotChangeServiceStatus()
	{
		var installer = new TestInstaller();
		installer.RemoveSchedulerService();
		CollectionAssert.AreEqual(new[] { "inspect" }, installer.Services.Operations);
	}

	[TestMethod]
	public void LegacyRemovalStopsAndRemovesOnlyTheScheduler()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Windows identity is required.");
			return;
		}
		using var identity = WindowsIdentity.GetCurrent();
		if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
			Assert.Inconclusive("An elevated process is required to exercise the authorized installer path.");
		var installer = new TestInstaller();
		installer.Services.Existing = new OSService { Id = "FuseCP.SchedulerService" };
		var previous = Thread.CurrentPrincipal;
		var original = new GenericPrincipal(new GenericIdentity("test"), Array.Empty<string>());
		try
		{
			Thread.CurrentPrincipal = original;
			installer.RemoveSchedulerService();
			Assert.IsTrue(installer.Services.PrincipalWasAdministrator);
			Assert.AreSame(original, Thread.CurrentPrincipal);
			CollectionAssert.AreEqual(new[] { "inspect", "stop", "disable", "remove" }, installer.Services.Operations);
		}
		finally
		{
			Thread.CurrentPrincipal = previous;
		}
	}

	[TestMethod]
	public void LegacyRemovalUsesElevatedWindowsIdentityAndRestoresPrincipalOnFailure()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Windows identity is required.");
			return;
		}
		using var identity = WindowsIdentity.GetCurrent();
		if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
			Assert.Inconclusive("An elevated process is required to exercise the authorized installer path.");
		var installer = new TestInstaller();
		installer.Services.Existing = new OSService { Id = "FuseCP.SchedulerService" };
		installer.Services.FailStop = true;
		var previous = Thread.CurrentPrincipal;
		var original = new GenericPrincipal(new GenericIdentity("test"), Array.Empty<string>());
		try
		{
			Thread.CurrentPrincipal = original;
			Assert.ThrowsExactly<InvalidOperationException>(() => installer.RemoveSchedulerService());
			Assert.IsInstanceOfType<WindowsPrincipal>(installer.Services.PrincipalAtStop);
			Assert.IsTrue(installer.Services.PrincipalWasAdministrator);
			Assert.AreSame(original, Thread.CurrentPrincipal);
			CollectionAssert.AreEqual(new[] { "inspect", "stop" }, installer.Services.Operations);
		}
		finally
		{
			Thread.CurrentPrincipal = previous;
		}
	}
}
