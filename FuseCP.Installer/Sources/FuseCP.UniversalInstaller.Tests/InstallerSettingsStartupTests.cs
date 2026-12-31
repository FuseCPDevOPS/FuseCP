// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class InstallerSettingsStartupTests
{
	[TestMethod]
	public void LinuxDefaultsToConsoleUi()
	{
		if (!OperatingSystem.IsLinux())
			Assert.Inconclusive("This test requires Linux.");

		var previousUi = UI.Current;
		try
		{
			UI.Current = null;
			Assert.AreEqual(nameof(UI.ConsoleUI), UI.Current.GetType().Name);
			Assert.IsTrue(UI.Current.IsAvailable);
		}
		finally
		{
			UI.Current = previousUi;
		}
	}

	[TestMethod]
	[DataRow(nameof(UI.AvaloniaUI))]
	[DataRow(nameof(UI.WinFormsUI))]
	public void LinuxRejectsGraphicalUiSelection(string uiName)
	{
		if (!OperatingSystem.IsLinux())
			Assert.Inconclusive("This test requires Linux.");

		Assert.ThrowsExactly<PlatformNotSupportedException>(() => UI.SetCurrent(uiName));
	}

	[TestMethod]
	public void SaveSettingsDoesNotPersistServerAdminPassword()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-settings-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var settingsFile = Path.Combine(root, "installer.settings.json");
		var previousUi = UI.Current;
		const string serverAdminPassword = "test-server-admin-password";
		try
		{
			UI.Current = new TestUI();
			var installer = new TestInstaller(root);
			installer.Settings.EnterpriseServer.ServerAdminPassword = serverAdminPassword;
			installer.Settings.EnterpriseServer.UpdateServerAdminPassword = true;

			installer.SaveSettings();

			var persisted = JsonConvert.DeserializeObject<InstallerSettings>(File.ReadAllText(settingsFile));
			Assert.IsNull(persisted.EnterpriseServer.ServerAdminPassword);
			Assert.IsFalse(persisted.EnterpriseServer.UpdateServerAdminPassword);
			Assert.AreEqual(serverAdminPassword, installer.Settings.EnterpriseServer.ServerAdminPassword);
			Assert.IsTrue(installer.Settings.EnterpriseServer.UpdateServerAdminPassword);
		}
		finally
		{
			UI.Current = previousUi;
			File.Delete(settingsFile);
			Directory.Delete(root);
		}
	}

	private sealed class TestInstaller : WindowsInstaller
	{
		private readonly string root;
		public TestInstaller(string root) => this.root = root;
		public override string InstallerSettingsFile => Path.Combine(root, "installer.settings.json");
		protected override string LegacySettingsFile => Path.Combine(root, "legacy.config");
		public override Version Version => new Version(1, 0);
		public override void SetAppDomainUnhandledException() { }
		public override bool CheckSecurity() => false;
		public override void RestartAsAdmin() { }
	}

	private sealed class TestUI : NotAvailableUI
	{
		public override bool CheckForInstallerUpdate(bool appStartup = false) => false;
	}

	private sealed class SharedDirectoryInstaller : WindowsInstaller
	{
		private readonly string sharedDirectory;
		private readonly string legacyDirectory;
		public SharedDirectoryInstaller(string sharedDirectory, string legacyDirectory)
		{
			this.sharedDirectory = sharedDirectory;
			this.legacyDirectory = legacyDirectory;
		}
		protected override string InstallerSettingsDirectory => sharedDirectory;
		protected override string LegacyInstallerSettingsPath => Path.Combine(legacyDirectory, "installer.settings.json");
		public override Version Version => new Version(1, 0);
		public override void SetAppDomainUnhandledException() { }
		public override bool CheckSecurity() => false;
		public override void RestartAsAdmin() { }
	}

	private sealed class DefaultDirectoryInstaller : WindowsInstaller
	{
		public override Version Version => new Version(1, 0);
		public override void SetAppDomainUnhandledException() { }
		public override bool CheckSecurity() => false;
		public override void RestartAsAdmin() { }
	}

	[TestMethod]
	public void LoadSettingsMigratesLegacySettingsToSharedDirectory()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-settings-migrate-{Guid.NewGuid():N}");
		var shared = Path.Combine(root, "ProgramData");
		var legacyDir = Path.Combine(root, "Base");
		Directory.CreateDirectory(shared);
		Directory.CreateDirectory(legacyDir);
		var legacyFile = Path.Combine(legacyDir, "installer.settings.json");
		var migratedFile = Path.Combine(shared, "installer.settings.json");
		var previousUi = UI.Current;
		try
		{
			UI.Current = new TestUI();
			var seed = new TestInstaller(legacyDir);
			seed.Settings.Installer.IncludePrereleases = true;
			seed.SaveSettings();
			var expected = File.ReadAllText(legacyFile);

			var installer = new SharedDirectoryInstaller(shared, legacyDir);
			installer.LoadSettings();

			Assert.IsTrue(File.Exists(migratedFile));
			Assert.IsFalse(File.Exists(legacyFile));
			Assert.AreEqual(expected, File.ReadAllText(migratedFile));
		}
		finally
		{
			UI.Current = previousUi;
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public void LoadSettingsPrefersSharedSettingsAndKeepsLegacyFile()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-settings-prefer-{Guid.NewGuid():N}");
		var shared = Path.Combine(root, "ProgramData");
		var legacyDir = Path.Combine(root, "Base");
		Directory.CreateDirectory(shared);
		Directory.CreateDirectory(legacyDir);
		var legacyFile = Path.Combine(legacyDir, "installer.settings.json");
		var sharedFile = Path.Combine(shared, "installer.settings.json");
		var previousUi = UI.Current;
		try
		{
			UI.Current = new TestUI();
			new TestInstaller(legacyDir).SaveSettings();
			var seedShared = new TestInstaller(shared);
			seedShared.Settings.Installer.IncludePrereleases = true;
			seedShared.SaveSettings();
			var legacyBefore = File.ReadAllText(legacyFile);
			var sharedBefore = File.ReadAllText(sharedFile);

			var installer = new SharedDirectoryInstaller(shared, legacyDir);
			installer.LoadSettings();

			Assert.AreEqual(sharedBefore, File.ReadAllText(sharedFile));
			Assert.AreEqual(legacyBefore, File.ReadAllText(legacyFile));
		}
		finally
		{
			UI.Current = previousUi;
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public void InstallerSettingsPathUsesCommonApplicationDataOnWindows()
	{
		if (!OperatingSystem.IsWindows())
			Assert.Inconclusive("This test requires Windows.");

		var installer = new DefaultDirectoryInstaller();
		var expectedPrefix = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FuseCP");
		Assert.IsTrue(installer.InstallerSettingsPath.StartsWith(expectedPrefix, StringComparison.Ordinal));
		Assert.AreEqual("installer.settings.json", Path.GetFileName(installer.InstallerSettingsPath));
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void StartupPreservesSavedPrereleasePreferenceDuringLegacyImport(bool alreadyImported)
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-settings-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var settingsFile = Path.Combine(root, "installer.settings.json");
		var legacyFile = Path.Combine(root, "legacy.config");
		var previousUi = UI.Current;
		try
		{
			UI.Current = new TestUI();
			File.WriteAllText(legacyFile, "<installer><settings><add key=\"Web.AutoCheck\" value=\"true\" /></settings></installer>");
			var installer = new TestInstaller(root);
			installer.Settings.Installer.IncludePrereleases = true;
			installer.Settings.Installer.OldConfigImported = alreadyImported;
			installer.SaveSettings();

			var restarted = new TestInstaller(root);
			restarted.StartMain();

			Assert.AreEqual(FileUtils.GetTempDirectory(), restarted.TempPath);
			Assert.IsTrue(restarted.Settings.Installer.IncludePrereleases);
			Assert.IsTrue(restarted.Settings.Installer.OldConfigImported);
			Assert.AreEqual(!alreadyImported, restarted.Settings.Installer.CheckForUpdate);
			var persisted = JsonConvert.DeserializeObject<InstallerSettings>(File.ReadAllText(settingsFile));
			Assert.IsTrue(persisted.Installer.IncludePrereleases);
			Assert.IsTrue(persisted.Installer.OldConfigImported);
			Assert.AreEqual(!alreadyImported, persisted.Installer.CheckForUpdate);
		}
		finally
		{
			UI.Current = previousUi;
			File.Delete(settingsFile);
			File.Delete(legacyFile);
			Directory.Delete(root);
		}
	}

	[TestMethod]
	public void StartupImportsLegacySettingsWhenSettingsFileDoesNotExist()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-settings-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var settingsFile = Path.Combine(root, "installer.settings.json");
		var legacyFile = Path.Combine(root, "legacy.config");
		var previousUi = UI.Current;
		try
		{
			UI.Current = new TestUI();
			File.WriteAllText(legacyFile, "<installer><settings><add key=\"Web.AutoCheck\" value=\"true\" /></settings></installer>");
			var installer = new TestInstaller(root);
			installer.StartMain();

			Assert.AreEqual(FileUtils.GetTempDirectory(), installer.TempPath);
			Assert.AreEqual(Path.Combine(FileUtils.GetTempDirectory(), "Component"), installer.ComponentTempPath);
			var persisted = JsonConvert.DeserializeObject<InstallerSettings>(File.ReadAllText(settingsFile));
			Assert.IsNull(persisted.Installer.TempPath);
			Assert.IsTrue(persisted.Installer.OldConfigImported);
			Assert.IsTrue(persisted.Installer.CheckForUpdate);
			Assert.IsFalse(persisted.Installer.IncludePrereleases);
		}
		finally
		{
			UI.Current = previousUi;
			File.Delete(settingsFile);
			File.Delete(legacyFile);
			Directory.Delete(root);
		}
	}

	[TestMethod]
	public void FirstStartupInitializesTemporaryPathWithoutLegacySettings()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-settings-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var settingsFile = Path.Combine(root, "installer.settings.json");
		var previousUi = UI.Current;
		try
		{
			UI.Current = new TestUI();
			var installer = new TestInstaller(root);
			installer.StartMain();

			Assert.AreEqual(FileUtils.GetTempDirectory(), installer.TempPath);
			Assert.AreEqual(Path.Combine(FileUtils.GetTempDirectory(), "Component"), installer.ComponentTempPath);
			var persisted = JsonConvert.DeserializeObject<InstallerSettings>(File.ReadAllText(settingsFile));
			Assert.IsNull(persisted.Installer.TempPath);
		}
		finally
		{
			UI.Current = previousUi;
			File.Delete(settingsFile);
			Directory.Delete(root);
		}
	}
}
