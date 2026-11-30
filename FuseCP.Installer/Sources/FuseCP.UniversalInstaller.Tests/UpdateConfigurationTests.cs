// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Runtime.ExceptionServices;
using FuseCP.EnterpriseServer.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
[DoNotParallelize]
public class UpdateConfigurationTests
{
	private sealed class TestInstaller : WindowsInstaller
	{
		public override bool IsUnix => false;
	}

	private string root;
	private string source;
	private string destination;
	private WindowsInstaller installer;

	[TestInitialize]
	public void Initialize()
	{
		root = Path.Combine(Path.GetTempPath(), $"fusecp-update-test-{Guid.NewGuid():N}");
		source = Path.Combine(root, "package");
		destination = Path.Combine(root, "installed");
		Directory.CreateDirectory(source);
		Directory.CreateDirectory(destination);
		installer = new TestInstaller();
		installer.Settings.Installer.TempPath = Path.Combine(root, "Tmp");
		installer.Settings.Installer.Action = SetupActions.Update;
		installer.Settings.Standalone.InstallPath = Path.Combine(root, "other-standalone");
	}

	[TestCleanup]
	public void Cleanup()
	{
		if (Directory.Exists(root)) Directory.Delete(root, true);
	}

	private static void WriteFile(string rootPath, string relativePath, string contents)
	{
		var path = FilePath(rootPath, relativePath);
		Directory.CreateDirectory(Path.GetDirectoryName(path));
		File.WriteAllText(path, contents);
	}

	private static string FilePath(string rootPath, string relativePath) =>
		Path.Combine(rootPath, relativePath.Replace('\\', Path.DirectorySeparatorChar));

	[TestMethod]
	public void UpdatePreservesExistingConfigurationAndUsesNewDefaultsWhenMissing()
	{
		WriteFile(destination, "Web.config", "old-web");
		WriteFile(destination, @"bin_dotnet\appsettings.json", "old-settings");
		WriteFile(destination, @"bin_dotnet\appsettings.hardened.json", "old-hardened");
		WriteFile(destination, @"App_Data\SiteSettings.config", "old-site");
		WriteFile(destination, @"App_Data\database\tenant.sqlite", "existing-database");
		WriteFile(destination, @"bin_dotnet\obsolete.dll", "obsolete");
		WriteFile(source, "Web.config", "new-web");
		WriteFile(source, @"bin_dotnet\appsettings.json", "new-settings");
		WriteFile(source, @"bin_dotnet\appsettings.hardened.json", "new-hardened");
		WriteFile(source, @"App_Data\SiteSettings.config", "new-site");
		WriteFile(source, @"App_Data\database\tenant.sqlite", "package-default");
		WriteFile(source, @"App_Data\database\new-default.txt", "new-data");
		WriteFile(source, @"bin_dotnet\appsettings.Development.json", "new-default");
		WriteFile(source, @"bin_dotnet\current.dll", "current");

		installer.CopyFiles(source, destination, true, installer.StandardUpdateFilter);

		Assert.AreEqual("old-web", File.ReadAllText(Path.Combine(destination, "Web.config")));
		Assert.AreEqual("old-settings", File.ReadAllText(FilePath(destination, @"bin_dotnet\appsettings.json")));
		Assert.AreEqual("old-hardened", File.ReadAllText(FilePath(destination, @"bin_dotnet\appsettings.hardened.json")));
		Assert.AreEqual("old-site", File.ReadAllText(FilePath(destination, @"App_Data\SiteSettings.config")));
		Assert.AreEqual("existing-database", File.ReadAllText(FilePath(destination, @"App_Data\database\tenant.sqlite")));
		Assert.AreEqual("new-data", File.ReadAllText(FilePath(destination, @"App_Data\database\new-default.txt")));
		Assert.AreEqual("new-default", File.ReadAllText(FilePath(destination, @"bin_dotnet\appsettings.Development.json")));
		Assert.AreEqual("current", File.ReadAllText(FilePath(destination, @"bin_dotnet\current.dll")));
		Assert.IsFalse(File.Exists(FilePath(destination, @"bin_dotnet\obsolete.dll")));
		var backup = installer.BackupPath;
		installer.Cleanup();
		Assert.AreEqual("old-web", File.ReadAllText(Path.Combine(backup, "Web.config")));
		Assert.AreEqual("obsolete", File.ReadAllText(FilePath(backup, @"bin_dotnet\obsolete.dll")));
	}

	[TestMethod]
	public void SuccessfulUpdatesRetainSeparateBackupsAcrossInstallerInstances()
	{
		WriteFile(destination, "version.txt", "first");
		WriteFile(source, "version.txt", "second");
		installer.CopyFiles(source, destination, true, installer.StandardUpdateFilter);
		var firstBackup = installer.BackupPath;
		installer.Cleanup();

		Directory.CreateDirectory(source);
		WriteFile(source, "version.txt", "third");
		var nextInstaller = new TestInstaller();
		nextInstaller.Settings.Installer.TempPath = installer.TempPath;
		nextInstaller.Settings.Installer.Action = SetupActions.Update;
		nextInstaller.Settings.Standalone.InstallPath = installer.Settings.Standalone.InstallPath;
		nextInstaller.CopyFiles(source, destination + Path.DirectorySeparatorChar, true, nextInstaller.StandardUpdateFilter);
		var secondBackup = nextInstaller.BackupPath;
		nextInstaller.Cleanup();

		Assert.AreNotEqual(firstBackup, secondBackup);
		Assert.AreEqual("first", File.ReadAllText(Path.Combine(firstBackup, "version.txt")));
		Assert.AreEqual("second", File.ReadAllText(Path.Combine(secondBackup, "version.txt")));
		Assert.AreEqual("third", File.ReadAllText(Path.Combine(destination, "version.txt")));
		Assert.IsFalse(File.Exists(Path.Combine(Path.GetDirectoryName(secondBackup), "pending.txt")));
	}

	[TestMethod]
	public void StandaloneUpdatePreservesEachComponentsConfiguration()
	{
		installer.Settings.Standalone.InstallPath = destination;
		installer.Settings.Server.InstallPath = Path.Combine(destination, "Server");
		installer.Settings.EnterpriseServer.InstallPath = Path.Combine(destination, "EnterpriseServer");
		installer.Settings.WebPortal.InstallPath = Path.Combine(destination, "Portal");
		installer.Settings.WebDavPortal.InstallPath = Path.Combine(destination, "WebDavPortal");
		WriteFile(destination, @"Server\Web.config", "server");
		WriteFile(destination, @"EnterpriseServer\bin_dotnet\appsettings.json", "enterprise");
		WriteFile(destination, @"Portal\App_Data\SiteSettings.config", "portal");
		WriteFile(destination, @"EnterpriseServer\App_Data\FuseCP.sqlite", "database");
		WriteFile(destination, @"Portal\App_Data\keys\secret.xml", "key");
		WriteFile(source, @"Server\Web.config", "new-server");
		WriteFile(source, @"EnterpriseServer\bin_dotnet\appsettings.json", "new-enterprise");
		WriteFile(source, @"Portal\App_Data\SiteSettings.config", "new-portal");

		installer.CopyFiles(source, destination, true, installer.StandaloneUpdateFiler);

		Assert.AreEqual("server", File.ReadAllText(FilePath(destination, @"Server\Web.config")));
		Assert.AreEqual("enterprise", File.ReadAllText(FilePath(destination, @"EnterpriseServer\bin_dotnet\appsettings.json")));
		Assert.AreEqual("portal", File.ReadAllText(FilePath(destination, @"Portal\App_Data\SiteSettings.config")));
		Assert.AreEqual("database", File.ReadAllText(FilePath(destination, @"EnterpriseServer\App_Data\FuseCP.sqlite")));
		Assert.AreEqual("key", File.ReadAllText(FilePath(destination, @"Portal\App_Data\keys\secret.xml")));
	}

	[TestMethod]
	public void UpdatePreservesNestedAppDataPermissions()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("This test verifies Windows NTFS permissions.");
			return;
		}
		WriteFile(destination, @"App_Data\database\tenant.sqlite", "existing-database");
		var directory = new DirectoryInfo(FilePath(destination, @"App_Data\database"));
		var originalDirectoryAcl = directory.GetAccessControl();
		originalDirectoryAcl.SetAccessRuleProtection(true, true);
		directory.SetAccessControl(originalDirectoryAcl);
		var file = new FileInfo(FilePath(destination, @"App_Data\database\tenant.sqlite"));
		var originalFileAcl = file.GetAccessControl();
		originalFileAcl.SetAccessRuleProtection(true, true);
		file.SetAccessControl(originalFileAcl);
		WriteFile(source, "new.dll", "new-binary");

		installer.CopyFiles(source, destination, true, installer.StandardUpdateFilter);

		Assert.IsTrue(new DirectoryInfo(directory.FullName).GetAccessControl().AreAccessRulesProtected);
		Assert.IsTrue(new FileInfo(file.FullName).GetAccessControl().AreAccessRulesProtected);
		Assert.IsTrue(new DirectoryInfo(FilePath(installer.BackupPath, @"App_Data\database")).GetAccessControl().AreAccessRulesProtected);
		Assert.IsTrue(new FileInfo(FilePath(installer.BackupPath, @"App_Data\database\tenant.sqlite")).GetAccessControl().AreAccessRulesProtected);
		Assert.AreEqual("existing-database", File.ReadAllText(file.FullName));
	}

	[TestMethod]
	public void FailedCopyRestoresOriginalInstallation()
	{
		WriteFile(destination, "Web.config", "original-config");
		WriteFile(destination, @"bin\original.dll", "original-binary");
		WriteFile(source, "new.dll", "new-binary");

		Assert.ThrowsExactly<InvalidOperationException>(() =>
			installer.CopyFiles(source, destination, true, path =>
				path == "new.dll" ? throw new InvalidOperationException("copy failed") : path));

		Assert.AreEqual("original-config", File.ReadAllText(Path.Combine(destination, "Web.config")));
		Assert.AreEqual("original-binary", File.ReadAllText(FilePath(destination, @"bin\original.dll")));
		Assert.IsFalse(File.Exists(Path.Combine(destination, "new.dll")));
		installer.Cleanup();
		installer.Cleanup();
		Assert.IsTrue(File.Exists(Path.Combine(installer.BackupPath, "Web.config")));

		Directory.CreateDirectory(source);
		var nextInstaller = new TestInstaller();
		nextInstaller.Settings.Installer.TempPath = installer.TempPath;
		nextInstaller.Settings.Installer.Action = SetupActions.Update;
		var error = Assert.ThrowsExactly<IOException>(() =>
			nextInstaller.CopyFiles(source, destination, true, nextInstaller.StandardUpdateFilter));
		StringAssert.Contains(error.Message, installer.BackupPath);
	}

	[TestMethod]
	public void PreviousTemporaryBackupBlocksUpdate()
	{
		WriteFile(destination, "Web.config", "current");
		var legacyBackup = Path.Combine(installer.TempPath, "Backup");
		WriteFile(legacyBackup, "Web.config", "previous");
		WriteFile(source, "new.dll", "new");

		var error = Assert.ThrowsExactly<IOException>(() =>
			installer.CopyFiles(source, destination, true, installer.StandardUpdateFilter));

		StringAssert.Contains(error.Message, legacyBackup);
		Assert.AreEqual("previous", File.ReadAllText(Path.Combine(legacyBackup, "Web.config")));
		Assert.AreEqual("current", File.ReadAllText(Path.Combine(destination, "Web.config")));
	}

	[TestMethod]
	public void RollbackFailureIsReportedAlongsideOriginalFailure()
	{
		WriteFile(destination, "Web.config", "original-config");
		WriteFile(source, "new.dll", "new-binary");
		installer.Undos = new Action[] { () => throw new IOException("rollback failed") };

		var error = Assert.ThrowsExactly<AggregateException>(() =>
			installer.CopyFiles(source, destination, true, path =>
				path == "new.dll" ? throw new InvalidOperationException("copy failed") : path));

		Assert.AreEqual(2, error.InnerExceptions.Count);
		StringAssert.Contains(error.InnerExceptions[0].Message, "copy failed");
		StringAssert.Contains(error.InnerExceptions[1].Message, "rollback failed");
		installer.Cleanup();
		Assert.IsTrue(File.Exists(Path.Combine(installer.BackupPath, "Web.config")));
	}

	[TestMethod]
	public void FailureAfterCopyRetainsBackupForRecovery()
	{
		WriteFile(destination, "Web.config", "original-config");
		WriteFile(source, "Web.config", "new-config");
		installer.CopyFiles(source, destination, true, installer.StandardUpdateFilter);

		installer.Error = ExceptionDispatchInfo.Capture(new InvalidOperationException("configuration failed"));
		installer.Cleanup();
		installer.Cleanup();

		Assert.AreEqual("original-config", File.ReadAllText(Path.Combine(installer.BackupPath, "Web.config")));
	}

	[TestMethod]
	public void UpdateRejectsBackupInsideInstallationDirectory()
	{
		WriteFile(destination, "Web.config", "original-config");
		installer.Settings.Installer.TempPath = Path.Combine(destination, "temp");

		Assert.ThrowsExactly<IOException>(() =>
			installer.CopyFiles(source, destination, true, installer.StandardUpdateFilter));

		Assert.AreEqual("original-config", File.ReadAllText(Path.Combine(destination, "Web.config")));
		Assert.IsFalse(Directory.Exists(installer.BackupPath));
	}

	[TestMethod]
	public void EnterpriseConfigurationKeepsExistingEncryptionKeys()
	{
		installer.Settings.EnterpriseServer.InstallPath = destination;
		installer.Settings.EnterpriseServer.DatabaseType = DbType.Sqlite;
		installer.Settings.EnterpriseServer.DatabaseName = "test.db";
		WriteFile(destination, @"bin_dotnet\appsettings.json",
			"{\"CustomSection\":{\"Enabled\":true},\"EnterpriseServer\":{\"CryptoKey\":\"existing-key\",\"AltCryptoKey\":\"alternate-key\",\"CustomOption\":\"keep\"}}");

		installer.ConfigureAppsettings(installer.Settings.EnterpriseServer);

		var settings = JsonConvert.DeserializeObject<AppSettings>(
			File.ReadAllText(FilePath(destination, @"bin_dotnet\appsettings.json")));
		Assert.AreEqual("existing-key", settings.EnterpriseServer.CryptoKey);
		Assert.AreEqual("alternate-key", settings.EnterpriseServer.AltCryptoKey);
		Assert.AreEqual("existing-key", installer.Settings.EnterpriseServer.CryptoKey);
		Assert.IsTrue((bool)settings.OtherSettings["CustomSection"]["Enabled"]);
		Assert.AreEqual("keep", (string)settings.EnterpriseServer.OtherSettings["CustomOption"]);
	}

	[TestMethod]
	public void EnterpriseUpdateUsesLegacyKeyOrFailsWithoutOne()
	{
		installer.Settings.EnterpriseServer.InstallPath = destination;
		installer.Settings.EnterpriseServer.DatabaseType = DbType.Sqlite;
		installer.Settings.EnterpriseServer.DatabaseName = "test.db";
		WriteFile(destination, "Web.config", "<configuration><appSettings><add key=\"FuseCP.CryptoKey\" value=\"legacy-key\" /></appSettings></configuration>");

		installer.ConfigureAppsettings(installer.Settings.EnterpriseServer);
		Assert.AreEqual("legacy-key", installer.Settings.EnterpriseServer.CryptoKey);

		installer.Settings.EnterpriseServer.CryptoKey = null;
		File.Delete(FilePath(destination, @"bin_dotnet\appsettings.json"));
		File.WriteAllText(Path.Combine(destination, "Web.config"), "<configuration />");
		Assert.ThrowsExactly<InvalidOperationException>(() => installer.ConfigureAppsettings(installer.Settings.EnterpriseServer));
		Assert.IsFalse(File.Exists(FilePath(destination, @"bin_dotnet\appsettings.json")));
	}

	[TestMethod]
	public void EnterpriseUpdateRejectsAConflictingEncryptionKey()
	{
		installer.Settings.EnterpriseServer.InstallPath = destination;
		installer.Settings.EnterpriseServer.DatabaseType = DbType.Sqlite;
		installer.Settings.EnterpriseServer.DatabaseName = "test.db";
		installer.Settings.EnterpriseServer.CryptoKey = "different-key";
		const string original = "{\"EnterpriseServer\":{\"CryptoKey\":\"existing-key\"}}";
		WriteFile(destination, @"bin_dotnet\appsettings.json", original);

		Assert.ThrowsExactly<InvalidOperationException>(() => installer.ConfigureAppsettings(installer.Settings.EnterpriseServer));
		Assert.AreEqual(original, File.ReadAllText(FilePath(destination, @"bin_dotnet\appsettings.json")));
	}

	[TestMethod]
	public void EnterpriseUpdateDoesNotUseNewPackageDefaultAsExistingKey()
	{
		installer.Settings.EnterpriseServer.InstallPath = destination;
		installer.Settings.EnterpriseServer.DatabaseType = DbType.Sqlite;
		installer.Settings.EnterpriseServer.DatabaseName = "test.db";
		WriteFile(destination, "Web.config", "<configuration><appSettings><add key=\"FuseCP.CryptoKey\" value=\"legacy-key\" /></appSettings></configuration>");
		WriteFile(source, @"bin_dotnet\appsettings.json", "{\"EnterpriseServer\":{\"CryptoKey\":\"package-default\"}}");

		installer.CopyFiles(source, destination, true, installer.StandardUpdateFilter);
		installer.ConfigureAppsettings(installer.Settings.EnterpriseServer);

		var settings = JsonConvert.DeserializeObject<AppSettings>(
			File.ReadAllText(FilePath(destination, @"bin_dotnet\appsettings.json")));
		Assert.AreEqual("legacy-key", settings.EnterpriseServer.CryptoKey);
	}

	[TestMethod]
	public void EnterpriseUpdateRejectsPackageDefaultWhenOriginalKeyIsMissing()
	{
		installer.Settings.EnterpriseServer.InstallPath = destination;
		installer.Settings.EnterpriseServer.DatabaseType = DbType.Sqlite;
		installer.Settings.EnterpriseServer.DatabaseName = "test.db";
		WriteFile(destination, "Web.config", "<configuration />");
		WriteFile(source, @"bin_dotnet\appsettings.json", "{\"EnterpriseServer\":{\"CryptoKey\":\"package-default\"}}");

		installer.CopyFiles(source, destination, true, installer.StandardUpdateFilter);

		Assert.ThrowsExactly<InvalidOperationException>(() => installer.ConfigureAppsettings(installer.Settings.EnterpriseServer));
	}
}
