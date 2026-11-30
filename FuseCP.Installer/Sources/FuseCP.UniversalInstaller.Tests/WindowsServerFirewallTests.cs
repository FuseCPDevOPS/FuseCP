// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Runtime.Versioning;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class WindowsServerFirewallTests
{
	private sealed class FakeInstaller : WindowsInstaller
	{
		public int Saves { get; private set; }
		public string AddedName { get; private set; }
		public string DeletedName { get; private set; }
		public int AddedPort { get; private set; }
		public string AddedRemote { get; private set; }
		public bool AddedPublicProfile { get; private set; }
		public bool FailAdd { get; set; }
		protected override void PersistFirewallSettings() => Saves++;
		protected override void AddServerFirewallRule(string name, int port, string remote, bool includePublicProfile)
		{
			Assert.IsTrue(Saves > 0);
			AddedName = name;
			AddedPort = port;
			AddedRemote = remote;
			AddedPublicProfile = includePublicProfile;
			if (FailAdd) throw new InvalidOperationException("Firewall denied the rule.");
		}
		protected override void DeleteServerFirewallRule(string name) => DeletedName = name;
	}

	[TestMethod]
	[DataRow("192.0.2.10", true)]
	[DataRow("192.0.2.0/24", true)]
	[DataRow("2001:db8::/32", true)]
	[DataRow("0.0.0.0/0", false)]
	[DataRow("::/0", false)]
	[DataRow("0.0.0.0", false)]
	[DataRow("*", false)]
	[DataRow("LocalSubnet", false)]
	[DataRow("enterprise.local", false)]
	[DataRow("192.0.2.1,198.51.100.1", false)]
	public void OnlySpecificAddressesOrSubnetsAreAccepted(string value, bool expected)
	{
		Assert.AreEqual(expected, WindowsServerFirewall.TryNormalizeAddress(value, out _));
	}

	private static FakeInstaller CreateInstaller()
	{
		var installer = new FakeInstaller();
		installer.Settings.Server.Urls = "https://192.0.2.10:9003";
		installer.Settings.Server.WebSiteIp = "192.0.2.10";
		installer.Settings.Server.WebSiteDomain = "";
		installer.Settings.Server.WebSitePort = 9003;
		return installer;
	}

	[TestMethod]
	public void OptOutDoesNotCreateOrRemoveRule()
	{
		var installer = CreateInstaller();
		installer.ConfigureServerFirewall();
		installer.RemoveServerFirewall();
		Assert.AreEqual(0, installer.Saves);
		Assert.IsNull(installer.AddedName);
		Assert.IsNull(installer.DeletedName);
	}

	[TestMethod]
	public void RestrictedRuleUsesSelectedPortAndIsRemovedByItsRecordedName()
	{
		var installer = CreateInstaller();
		installer.Settings.Server.FirewallRemoteAddress = "192.0.2.0/24";
		installer.Settings.Server.WebSitePort = 9443;
		installer.ConfigureServerFirewall();
		Assert.AreEqual(installer.Settings.Server.FirewallRuleName, installer.AddedName);
		Assert.AreEqual(9443, installer.AddedPort);
		Assert.AreEqual("192.0.2.0/24", installer.AddedRemote);
		Assert.IsFalse(installer.AddedPublicProfile);
		var name = installer.AddedName;
		installer.RemoveServerFirewall();
		Assert.AreEqual(name, installer.DeletedName);
		Assert.IsNull(installer.Settings.Server.FirewallRuleName);
		Assert.AreEqual(2, installer.Saves);
	}

	[TestMethod]
	public void PublicProfileIsIncludedOnlyWhenSelectedAndClearedOnRemoval()
	{
		var installer = CreateInstaller();
		installer.Settings.Server.FirewallRemoteAddress = "192.0.2.5";
		installer.Settings.Server.FirewallIncludePublicProfile = true;
		installer.ConfigureServerFirewall();
		Assert.IsTrue(installer.AddedPublicProfile);
		Assert.AreEqual("192.0.2.5", installer.AddedRemote);
		installer.RemoveServerFirewall();
		Assert.IsFalse(installer.Settings.Server.FirewallIncludePublicProfile);
	}

	[TestMethod]
	public void FailedRuleCreationRetainsOwnershipForCleanup()
	{
		var installer = CreateInstaller();
		installer.Settings.Server.FirewallRemoteAddress = "192.0.2.5";
		installer.FailAdd = true;
		Assert.ThrowsExactly<InvalidOperationException>(installer.ConfigureServerFirewall);
		Assert.AreEqual(installer.AddedName, installer.Settings.Server.FirewallRuleName);
		Assert.AreEqual(1, installer.Saves);
	}

	[TestMethod]
	public void InvalidOrLoopbackConfigurationDoesNotCreateRule()
	{
		var installer = CreateInstaller();
		installer.Settings.Server.FirewallRemoteAddress = "0.0.0.0/0";
		Assert.ThrowsExactly<InvalidOperationException>(installer.ConfigureServerFirewall);
		installer.Settings.Server.FirewallRemoteAddress = "192.0.2.5";
		installer.Settings.Server.WebSiteIp = "127.0.0.1";
		Assert.ThrowsExactly<InvalidOperationException>(installer.ConfigureServerFirewall);
		Assert.AreEqual(0, installer.Saves);
		Assert.IsNull(installer.AddedName);
	}

	[TestMethod]
	public void RejectsUnownedRuleNamesAndUnrestrictedSourcesBeforeAccessingFirewall()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Windows Firewall is available only on Windows.");
			return;
		}
		AssertUnsafeRulesRejected();
	}

	[SupportedOSPlatform("windows")]
	private static void AssertUnsafeRulesRejected()
	{
		Assert.ThrowsExactly<InvalidOperationException>(() => WindowsServerFirewall.Remove("Other application"));
		Assert.ThrowsExactly<ArgumentException>(() => WindowsServerFirewall.Add(
			WindowsServerFirewall.NewRuleName(), 9003, "0.0.0.0/0", true));
	}
}
