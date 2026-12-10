// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Unix.Native;
using UnixFileMode = System.IO.UnixFileMode;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxEnterpriseCertificateSignerRuntimeTests
{
	[TestMethod]
	public void StagesOnlyCodeFromProtectedPackage()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated signer runtime staging.");
			return;
		}
		VerifyStaging();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyStaging()
	{
		string root = CreateFixture();
		try
		{
			string source = Path.Combine(root, "package");
			string destination = Path.Combine(root, "protected", "runtime");
			Directory.CreateDirectory(Path.Combine(source, "runtimes", "linux-x64", "native"));
			WriteFile(Path.Combine(source, "runtimes", "linux-x64", "native", "library.so.1"), "native");
			WriteFile(Path.Combine(source, "appsettings.json"), "private");
			WriteFile(Path.Combine(source, "private.so.json"), "private");
			LinuxEnterpriseCertificateSignerRuntime.EnsureFresh(destination);
			string staged = LinuxEnterpriseCertificateSignerRuntime.Stage(source, destination);
			Assert.IsTrue(File.Exists(Path.Combine(staged, "FuseCP.EnterpriseServer.Code.dll")));
			Assert.IsTrue(File.Exists(Path.Combine(staged, "runtimes", "linux-x64", "native", "library.so.1")));
			Assert.IsFalse(File.Exists(Path.Combine(staged, "appsettings.json")));
			Assert.IsFalse(File.Exists(Path.Combine(staged, "private.so.json")));
			Assert.AreEqual(0, Syscall.lstat(staged, out Stat stat));
			Assert.AreEqual((uint)0, stat.st_uid);
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
				UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead |
				UnixFileMode.OtherExecute, File.GetUnixFileMode(staged));
			LinuxEnterpriseCertificateSignerRuntime.PublishFresh(staged, destination);
			string assembly = LinuxEnterpriseCertificateSignerRuntime.CurrentAssembly(destination);
			Assert.IsTrue(File.Exists(assembly));
			Assert.IsFalse(Directory.Exists(staged));
			Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.EnsureFresh(destination));
			string second = LinuxEnterpriseCertificateSignerRuntime.Stage(source, destination);
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.PublishFresh(second, destination));
			Assert.IsTrue(File.Exists(assembly), "A failed publish must preserve the current runtime.");
			LinuxEnterpriseCertificateSignerRuntime.DiscardStage(second, destination);
			Assert.IsFalse(Directory.Exists(second));
			Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.DiscardStage(source, destination));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void ConcurrentFreshPublicationDoesNotReplaceTheWinner()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated signer runtime publication.");
			return;
		}
		VerifyConcurrentPublication();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyConcurrentPublication()
	{
		string root = CreateFixture();
		try
		{
			string source = Path.Combine(root, "package");
			string destination = Path.Combine(root, "protected", "runtime");
			string first = LinuxEnterpriseCertificateSignerRuntime.Stage(source, destination);
			string second = LinuxEnterpriseCertificateSignerRuntime.Stage(source, destination);
			File.WriteAllText(Path.Combine(first, "FuseCP.EnterpriseServer.Code.dll"), "first");
			File.WriteAllText(Path.Combine(second, "FuseCP.EnterpriseServer.Code.dll"), "second");
			using var barrier = new Barrier(2);
			Task<bool> Publish(string stage) => Task.Run(() =>
			{
				barrier.SignalAndWait();
				try
				{
					LinuxEnterpriseCertificateSignerRuntime.PublishFresh(stage, destination);
					return true;
				}
				catch (InvalidOperationException)
				{
					return false;
				}
				catch (LinuxEnterpriseCertificateSignerRuntime.RuntimeLockBusyException)
				{
					return false;
				}
			});
			Task<bool> a = Publish(first);
			Task<bool> b = Publish(second);
			Task.WaitAll(a, b);
			Assert.AreNotEqual(a.Result, b.Result, "Exactly one publisher must succeed.");
			Assert.AreEqual(a.Result ? "first" : "second",
				File.ReadAllText(Path.Combine(destination, "current", "FuseCP.EnterpriseServer.Code.dll")));
			Assert.IsTrue(Directory.Exists(a.Result ? second : first));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void RejectsWritableOrLinkedPackageFiles()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated signer runtime staging.");
			return;
		}
		VerifyUnsafePackageRejected();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyUnsafePackageRejected()
	{
		string root = CreateFixture();
		try
		{
			string source = Path.Combine(root, "package");
			string destination = Path.Combine(root, "protected", "runtime");
			string assembly = Path.Combine(source, "FuseCP.EnterpriseServer.Code.dll");
			File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite |
				UnixFileMode.UserExecute | UnixFileMode.GroupWrite);
			Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.Stage(source, destination));
			File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			File.SetUnixFileMode(assembly, UnixFileMode.UserRead | UnixFileMode.UserWrite |
				UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
			Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.Stage(source, destination));
			File.SetUnixFileMode(assembly, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
			Assert.AreEqual(0, Syscall.chown(assembly, 65534, 0));
			Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.Stage(source, destination));
			Assert.AreEqual(0, Syscall.chown(assembly, 0, 0));
			string link = Path.Combine(source, "link.dll");
			File.CreateSymbolicLink(link, assembly);
			Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.Stage(source, destination));
			File.Delete(link);
			Assert.AreEqual(0, Syscall.link(assembly, link));
			Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.Stage(source, destination));
			File.Delete(link);
			Assert.AreEqual(0, Directory.GetFileSystemEntries(destination).Length);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void MissingRuntimeFilesDoNotLeaveAStagedVersion()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated signer runtime staging.");
			return;
		}
		VerifyMissingRuntimeRejected();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyMissingRuntimeRejected()
	{
		string root = CreateFixture();
		try
		{
			string source = Path.Combine(root, "package");
			string destination = Path.Combine(root, "protected", "runtime");
			File.Delete(Path.Combine(source, "FuseCP.EnterpriseServer.deps.json"));
			Assert.Throws<InvalidDataException>(() => LinuxEnterpriseCertificateSignerRuntime.Stage(source, destination));
			Assert.AreEqual(0, Directory.GetFileSystemEntries(destination).Length);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void StagesOnlyVerifiedArchiveCodeAndRejectsUnsafeEntries()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for verified signer package staging.");
			return;
		}
		VerifyArchiveStaging();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyArchiveStaging()
	{
		string root = CreateFixture();
		try
		{
			string archive = Path.Combine(root, "package.zip");
			string destination = Path.Combine(root, "protected", "runtime");
			CreateArchive(archive, null);
			string checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			Assert.AreEqual(0, Syscall.chown(archive, 65534, 0));
			File.SetUnixFileMode(archive, UnixFileMode.UserRead | UnixFileMode.UserWrite |
				UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite);
			string stage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			Assert.IsTrue(File.Exists(Path.Combine(stage, "FuseCP.EnterpriseServer.Code.dll")));
			Assert.IsTrue(File.Exists(Path.Combine(stage, "runtimes", "linux-x64", "native", "library.so.1")));
			Assert.IsFalse(File.Exists(Path.Combine(stage, "appsettings.json")));
			LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage, checksum);
			Assert.Throws<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage, new string('0', 64)));
			string assembly = Path.Combine(stage, "FuseCP.EnterpriseServer.Code.dll");
			File.WriteAllText(assembly, "modified");
			Assert.Throws<InvalidDataException>(() => LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage));
			File.WriteAllText(assembly, "fixture");
			File.SetUnixFileMode(assembly, File.GetUnixFileMode(assembly) | UnixFileMode.GroupWrite);
			Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage));
			File.SetUnixFileMode(assembly, File.GetUnixFileMode(assembly) & ~UnixFileMode.GroupWrite);
			string extra = Path.Combine(stage, "extra.dll");
			WriteFile(extra, "unexpected");
			Assert.Throws<InvalidDataException>(() => LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage));
			File.Delete(extra);
			File.CreateSymbolicLink(extra, assembly);
			Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage));
			File.Delete(extra);
			File.Delete(assembly);
			Assert.Throws<InvalidDataException>(() => LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage));
			WriteFile(assembly, "fixture");
			string manifest = Path.Combine(stage, ".fusecp-signer-manifest.json");
			string manifestContents = File.ReadAllText(manifest);
			File.WriteAllText(manifest, "{");
			Assert.Throws<InvalidDataException>(() => LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage));
			File.WriteAllText(manifest, manifestContents);
			LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage, checksum);
			Assert.Throws<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(stage, new string('0', 64), destination));
			Assert.IsTrue(Directory.Exists(stage));
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(stage, checksum, destination);
			LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(Path.Combine(destination, "current"), checksum);
			Directory.Delete(Path.Combine(destination, "current"), recursive: true);
			Assert.Throws<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(archive, new string('0', 64), "EmbeddedEnterprise/bin_dotnet", destination));
			AssertNoStagedEntries(destination);

			foreach (string badEntry in new[] { "../escape.dll", "duplicate", "link" })
			{
				File.Delete(archive);
				CreateArchive(archive, badEntry);
				checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
				Assert.Throws<InvalidDataException>(() =>
					LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination));
				AssertNoStagedEntries(destination);
			}
			string link = Path.Combine(root, "archive-link.zip");
			File.CreateSymbolicLink(link, archive);
			Assert.Throws<IOException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(link, checksum, "EmbeddedEnterprise/bin_dotnet", destination));
			AssertNoStagedEntries(destination);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void StagesVerifiedSevenZipSignerAndRecoveryRuntimes()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated signer runtime staging.");
			return;
		}
		VerifySevenZipStaging();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifySevenZipStaging()
	{
		// Minimal 7z archives generated with libarchive; payload files contain fixture data only.
		const string signerArchive = "N3q8ryccAAO9Vp9rJwEAAAAAAAAiAAAAAAAAAPiPyvMAOByJVzKoRjVga52n88d9+sLtItE7t6q08rlsIEhkJ68fxxWLvaTSUbxAjM+79jCYMjlm4H//vuwAAAAAgTMHrg/Rp0+UoJCgd7D+k4fhqh8nai1TPLnqpzwQDiNymSMXCuaOpFoFyvyeMzAwZe+Su9GqtYEruDNrX3IJpuAGVxXK6m8MrB1WJ0S6xSx3LO09xbQe0ce2jOdVweTex/IfPGub/+iMjax9DJRfy5xTpLNjHZ7FYoSu4t8K5k9TCFmQq8ZJCHyDmLH4SuZoRNkr9bZfS/x708ZbSZ2fZe1pjDs0vssP8IEZNqPgTbyDWETfuuOY1DL++MA34S8MRbbmUVytVoOO5D9WTYm8vd36A1iRdMECf8If0AZxaPMwgWuc5f/1ST6eFwY7AQmA7AAHCwEAASMDAQEFXQAAgAAMgrcKAXqRT0EAAA==";
		const string recoveryArchive = "N3q8ryccAAMd1EUwbgEAAAAAAAAiAAAAAAAAAECMy0QAMxpLeBPqtRacH30CYFYH+hWFnd3sJHssp3Prc/SMq6udCaTKFgj4N9bqx1+G8pDmuhFcP7SVsv//hG/AAAAAgTMHrg/R1LcIoJCgd7D+k4fhqh8nai1YR7p+HtUyZUVSpQK+AC+M8sONnMpZCYaArsbx1DiENQXGKBmdAzpxs+/PC1VoCNpYHQZyWcSSMclLPe4FCVx5DeO32gSIBsY5vZxlmoeh+66sx3K2zP4CrZPAH1M8dmu0EWTMokFon2yNEENsfsF7tWPjoFvPrE8JAjmNajqHLmN5/NUmXf0ZKsQx6++Y6TgMHJMc0JZZ29SWGRxCZyjJ2rKTtWkbnPUPOPaIupQffsb+aGKFxCpUD7yrLnHuhYZvQR9GrYZMDWRAYpis+xpvhCbUbsOoiz7zPwpMkbubsYFqlVaeSWHaLr5ngbIgUUMw3LQv+1+Hc9iZZk7vZbJEyi+B21unjElgfTDDIhYlEMa5/P1csXkXBj4BCYEwAAcLAQABIwMBAQVdAACAAAyD5woBZSJvFQAA";
		const string duplicateArchive = "N3q8ryccAANcUxLaqwAAAAAAAAAiAAAAAAAAAA++kj8AMxpLeBPqtRacH1kuMAkv//4raAAAAIEzB64Pz0tvjAfIQ4CDgVv/rHbPeD8OeW9zraz9xbtvTQZALfMhZ4K9xIrHcRHHlIBQt/lVazHm3NXbzFEU/mjcIKMPOKDCD5tvKwjKYvZAHdc+gBqBzXnnk1TNGwJblwJCdMoZtwHJpbtTXMDS/bVfJI/wh6HTDu3gPbR6Z5KhjsxKde43CN2n67GKyTWs//NclAAXBhUBCYCWAAcLAQABIwMBAQVdAACAAAyBKwoB4iCz8QAA";
		const string linkedArchive = "N3q8ryccAAOQ5/1uKgAAAAAAAAB+AAAAAAAAAKCIB8sAIx1KZmXFnBstbWn5nPRifnj3++b2RWDm/Q0DNTTOw4/u3er///LvTAABBAYAAQkqAAcLAQABIwMBAQVdAACAAAwgAAgKAdeS0GgAAAUBESkAYgBpAG4AXwBkAG8AdABuAGUAdAAvAGwAaQBuAGsALgBkAGwAbAAAABQKAQA0tP55BIjdARIKAQACBx12BIjdARMKAQA0tP55BIjdARUGAQAggLahAAA=";
		string root = CreateFixture();
		try
		{
			string archive = Path.Combine(root, "package.7z");
			string destination = Path.Combine(root, "protected", "runtime");
			File.WriteAllBytes(archive, Convert.FromBase64String(signerArchive));
			string checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			Assert.Throws<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.StageVerifiedArchive(archive, new string('0', 64), "bin_dotnet", destination));
			AssertNoStagedEntries(destination);
			string stage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedArchive(archive, checksum, "bin_dotnet", destination);
			Assert.IsFalse(File.Exists(Path.Combine(stage, "appsettings.json")));
			LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage, checksum);
			Assert.Throws<InvalidDataException>(() => LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRecoveryRuntime(stage));
			File.WriteAllText(Path.Combine(stage, "FuseCP.EnterpriseServer.Code.dll"), "tampered");
			Assert.Throws<InvalidDataException>(() => LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage));
			LinuxEnterpriseCertificateSignerRuntime.DiscardStage(stage, destination);

			File.WriteAllBytes(archive, Convert.FromBase64String(recoveryArchive));
			checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			stage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedRecoveryArchive(archive, checksum, "SignerRecovery", destination);
			Assert.IsFalse(File.Exists(Path.Combine(stage, "installer.settings.json")));
			LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRecoveryRuntime(stage, checksum);
			LinuxEnterpriseCertificateSignerRuntime.DiscardStage(stage, destination);
			foreach (string invalidArchive in new[] { duplicateArchive, linkedArchive })
			{
				File.WriteAllBytes(archive, Convert.FromBase64String(invalidArchive));
				checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
				Assert.Throws<InvalidDataException>(() =>
					LinuxEnterpriseCertificateSignerRuntime.StageVerifiedArchive(archive, checksum, "bin_dotnet", destination));
				AssertNoStagedEntries(destination);
			}
			Assert.Throws<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.StageVerifiedArchive(Path.Combine(root, "package.rar"), checksum, "bin_dotnet", destination));
			AssertNoStagedEntries(destination);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task DownloadsOnlyTheSelectedVerifiedFullPackage()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated signer package downloads.");
			return;
		}
		await VerifyFullPackageDownload();
	}

	[SupportedOSPlatform("linux")]
	private static async Task VerifyFullPackageDownload()
	{
		string root = CreateFixture();
		try
		{
			string bundle = Path.Combine(root, "bundle");
			string destination = Path.Combine(root, "protected", "runtime");
			Directory.CreateDirectory(bundle);
			string full = Path.Combine(bundle, "full.zip");
			string update = Path.Combine(bundle, "update.zip");
			CreateArchive(full, null);
			File.WriteAllText(update, "delta is not a full runtime");
			string fullHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(full)));
			string updateHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(update)));
			File.WriteAllText(Path.Combine(bundle, OfflineBundleReleases.ManifestFileName),
				$"[{{\"code\":\"enterprise server\",\"platforms\":\"unix\",\"version\":\"v2.0.0\"," +
				$"\"fullFile\":\"full.zip\",\"fullSha256\":\"{fullHash}\"," +
				$"\"updateFile\":\"update.zip\",\"updateSha256\":\"{updateHash}\"}}]");
			var releases = new Releases(new InstallerSpecificSettings { ReleaseSource = ReleaseSource.GitHub },
				source => source == ReleaseSource.OfflineBundle ? new OfflineBundleReleases(bundle) :
					throw new AssertFailedException("A different release source must not be used."), offlineBundle: bundle);
			ComponentInfo selected = (await releases.GetAvailableComponentsAsync())[0];
			string archive;
			using (var package = await LinuxEnterpriseCertificateSignerRuntime.DownloadSelectedFullPackageAsync(
				releases, selected, destination))
			{
				archive = package.Archive;
				Assert.AreEqual(fullHash, package.Sha256);
				CollectionAssert.AreEqual(File.ReadAllBytes(full), File.ReadAllBytes(archive));
				Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
					File.GetUnixFileMode(Path.GetDirectoryName(archive)));
				Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(archive));
				string stage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedArchive(
					archive, package.Sha256, "EmbeddedEnterprise/bin_dotnet", destination);
				LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage, fullHash);
				LinuxEnterpriseCertificateSignerRuntime.DiscardStage(stage, destination);
			}
			Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(archive)));

			selected.FullFilePath = "update.zip";
			await Assert.ThrowsAsync<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.DownloadSelectedFullPackageAsync(releases, selected, destination));
			selected.FullFilePath = "full.zip";
			selected.FullSha256 = updateHash;
			await Assert.ThrowsAsync<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.DownloadSelectedFullPackageAsync(releases, selected, destination));
			selected.FullSha256 = fullHash;
			selected.VersionName = "v2.0.1";
			await Assert.ThrowsAsync<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.DownloadSelectedFullPackageAsync(releases, selected, destination));
			selected.VersionName = "v2.0.0";
			selected.Offline = false;
			selected.GitHub = true;
			await Assert.ThrowsAsync<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.DownloadSelectedFullPackageAsync(releases, selected, destination));
			selected.GitHub = false;
			selected.Offline = true;
			using (var cancellation = new CancellationTokenSource())
			{
				cancellation.Cancel();
				await Assert.ThrowsAsync<OperationCanceledException>(() =>
					LinuxEnterpriseCertificateSignerRuntime.DownloadSelectedFullPackageAsync(
						releases, selected, destination, cancellation.Token));
			}
			File.WriteAllText(full, "tampered");
			await Assert.ThrowsAsync<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.DownloadSelectedFullPackageAsync(releases, selected, destination));
			AssertNoStagedEntries(destination);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void VerifiedRuntimeCanBackGeneratedSignerAssets()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated signer runtime publication.");
			return;
		}
		VerifyPublishedRuntimeGuard();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyPublishedRuntimeGuard()
	{
		string root = Path.Combine("/usr/local", $"fusecp-signer-published-{Guid.NewGuid():N}");
		string runtime = Path.Combine(root, "runtime");
		string archive = Path.Combine(root, "package.zip");
		string dotnet = Path.Combine(root, "dotnet");
		string command = Path.Combine(root, "setup");
		const UnixFileMode directoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
			UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
			UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
		try
		{
			Directory.CreateDirectory(root, directoryMode);
			File.SetUnixFileMode(root, directoryMode);
			Directory.CreateDirectory(Path.Combine(root, "host"), directoryMode);
			Directory.CreateDirectory(Path.Combine(root, "shared"), directoryMode);
			File.WriteAllText(dotnet, "#!/bin/sh\nprintf executed\n");
			File.SetUnixFileMode(dotnet, directoryMode);
			CreateArchive(archive, null);
			string checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string stage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", runtime);
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(stage, checksum, runtime);
			string assembly = LinuxEnterpriseCertificateSignerRuntime.CurrentAssembly(runtime);
			LinuxEnterpriseCertificateSignerService.Install(assembly, dotnet, Path.Combine(root, "units"), command);
			var start = new ProcessStartInfo(command)
			{
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			start.ArgumentList.Add("--validate-signer-runtime");
			using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start signer guard.");
			string output = process.StandardOutput.ReadToEnd();
			string error = process.StandardError.ReadToEnd();
			process.WaitForExit();
			Assert.AreEqual(0, process.ExitCode, error);
			Assert.AreEqual("", output);
			Assert.IsFalse(File.Exists(Path.Combine(runtime, "current", "appsettings.json")));
			StringAssert.Contains(File.ReadAllText(command), assembly);
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void StagesVerifiedIndependentRecoveryRuntime()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated recovery runtime staging.");
			return;
		}
		VerifyRecoveryRuntimeStaging();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyRecoveryRuntimeStaging()
	{
		string root = CreateFixture();
		try
		{
			string archive = Path.Combine(root, "recovery.zip");
			string destination = Path.Combine(root, "protected", "recovery");
			void CreateRecoveryArchive(bool includeNative, string contents = "fixture")
			{
				using var file = new FileStream(archive, System.IO.FileMode.CreateNew, FileAccess.Write);
				using var zip = new ZipArchive(file, ZipArchiveMode.Create);
				foreach (string name in new[] { "FuseCP.Installer.dll", "FuseCP.Installer.deps.json",
					"FuseCP.Installer.runtimeconfig.json", "FuseCP.UniversalInstaller.Core.dll",
					"Mono.Posix.dll", "Mono.Unix.dll", "libMono.Unix.so", "installer.settings.json" })
				{
					if (!includeNative && name == "libMono.Unix.so")
						continue;
					using var writer = new StreamWriter(zip.CreateEntry("SignerRecovery/" + name).Open());
					writer.Write(contents);
				}
			}
			CreateRecoveryArchive(false);
			string checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			Assert.Throws<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.StageVerifiedRecoveryZip(archive, checksum, "SignerRecovery", destination));
			File.Delete(archive);
			CreateRecoveryArchive(true);
			checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string stage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedRecoveryZip(
				archive, checksum, "SignerRecovery", destination);
			Assert.IsFalse(File.Exists(Path.Combine(stage, "installer.settings.json")));
			Assert.Throws<InvalidDataException>(() => LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(stage, checksum));
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedRecoveryFresh(stage, checksum, destination);
			string current = Path.Combine(destination, "current");
			LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRecoveryRuntime(current, checksum);

			string previousChecksum = checksum;
			File.Delete(archive);
			CreateRecoveryArchive(true, "updated");
			checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			stage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedRecoveryZip(
				archive, checksum, "SignerRecovery", destination);
			Assert.AreEqual(previousChecksum,
				LinuxEnterpriseCertificateSignerRuntime.GetVerifiedRecoveryPackageSha256(current));
			LinuxEnterpriseCertificateSignerRuntime.ReplaceVerifiedRecovery(stage, checksum, destination);
			Assert.IsFalse(Directory.Exists(stage));
			LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRecoveryRuntime(current, checksum);
			Assert.AreEqual(checksum,
				LinuxEnterpriseCertificateSignerRuntime.GetVerifiedRecoveryPackageSha256(current));

			File.Delete(archive);
			CreateRecoveryArchive(true, "newer");
			string invalidStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedRecoveryZip(
				archive, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive))),
				"SignerRecovery", destination);
			File.WriteAllText(Path.Combine(current, "FuseCP.UniversalInstaller.Core.dll"), "tampered");
			Assert.Throws<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.ReplaceVerifiedRecovery(
					invalidStage, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive))), destination));
			LinuxEnterpriseCertificateSignerRuntime.DiscardStage(invalidStage, destination);
			Assert.Throws<InvalidDataException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRecoveryRuntime(current, checksum));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	[DataRow(0, false)]
	[DataRow(1, true)]
	[DataRow(2, false)]
	[DataRow(3, true)]
	public void InterruptedUpgradeRestoresPreviousRuntime(int interruption, bool wasRunning)
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for signer upgrade recovery.");
			return;
		}
		VerifyInterruptedUpgrade(interruption, wasRunning);
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyInterruptedUpgrade(int interruption, bool wasRunning)
	{
		string root = CreateFixture();
		try
		{
			string archive = Path.Combine(root, "package.zip");
			string destination = Path.Combine(root, "protected", "runtime");
			CreateArchive(archive, null);
			string checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string oldStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(oldStage, checksum, destination);
			string previousChecksum = checksum;
			File.Delete(archive);
			CreateArchive(archive, null, "candidate");
			checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string newStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
			{
				Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Clean, lease.GetRecoveryState());
				Assert.IsTrue(lease.CanStartSigner());
				Assert.Throws<InvalidOperationException>(() => lease.WasSignerRunningBeforeUpgrade());
				lease.Prepare(newStage, checksum, wasRunning);
				Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Pending, lease.GetRecoveryState());
				Assert.AreEqual(wasRunning, lease.WasSignerRunningBeforeUpgrade());
				Assert.IsFalse(lease.CanStartSigner());
				if (interruption == 1)
					Directory.Move(Path.Combine(destination, "current"), Path.Combine(destination, ".upgrade-previous"));
				if (interruption >= 2)
					lease.SwitchToCandidate();
				if (interruption == 3)
					Directory.Move(Path.Combine(destination, "current"), Path.Combine(destination, ".upgrade-failed"));
			}
			if (interruption == 1)
			{
				Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.EnsureFresh(destination));
				Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.PublishFresh(newStage, destination));
				Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.DiscardStage(newStage, destination));
			}
			if (interruption == 2 && wasRunning)
				LinuxEnterpriseCertificateSignerRuntime.EnsureSignerMayStart(destination);
			else
				Assert.Throws<InvalidOperationException>(() => LinuxEnterpriseCertificateSignerRuntime.EnsureSignerMayStart(destination));
			using (var recovery = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
			{
				Assert.Throws<LinuxEnterpriseCertificateSignerRuntime.RuntimeLockBusyException>(() => LinuxEnterpriseCertificateSignerRuntime.EnsureSignerMayStart(destination));
				Assert.AreEqual(interruption == 2 ? LinuxEnterpriseCertificateSignerRuntime.RecoveryState.CandidateReady :
					LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Pending, recovery.GetRecoveryState());
				if (interruption == 2)
				{
					Assert.AreEqual(wasRunning, recovery.CanStartSigner());
					string conflicting = Path.Combine(destination, ".upgrade-failed");
					Directory.CreateDirectory(conflicting);
					Assert.Throws<InvalidOperationException>(() => recovery.GetRecoveryState());
					Directory.Delete(conflicting);
				}
				if (interruption == 0)
					Assert.Throws<InvalidOperationException>(() => recovery.FinishRollback());
				Assert.AreEqual(wasRunning, recovery.RestorePrevious());
				Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.RollbackReady, recovery.GetRecoveryState());
				Assert.AreEqual(wasRunning, recovery.CanStartSigner());
				Assert.AreEqual(wasRunning, recovery.WasSignerRunningBeforeUpgrade());
				Assert.Throws<InvalidOperationException>(() => recovery.SwitchToCandidate());
				Assert.Throws<InvalidOperationException>(() => recovery.Commit());
				if (interruption == 0)
				{
					string assembly = Path.Combine(destination, "current", "FuseCP.EnterpriseServer.Code.dll");
					File.WriteAllText(assembly, "corrupt");
					Assert.Throws<InvalidDataException>(() => recovery.GetRecoveryState());
					File.WriteAllText(assembly, "fixture");
				}
				Assert.AreEqual(wasRunning, recovery.RestorePrevious());
				LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(Path.Combine(destination, "current"), previousChecksum);
				Assert.IsFalse(Directory.Exists(newStage));
				Assert.IsTrue(File.Exists(Path.Combine(destination, ".upgrade-pending")));
				recovery.FinishRollback();
				Assert.IsFalse(File.Exists(Path.Combine(destination, ".upgrade-pending")));
				Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Clean, recovery.GetRecoveryState());
			}
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void SignerUpgradeLockRejectsConcurrentOwner()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for signer upgrade locking.");
			return;
		}
		VerifyUpgradeLock();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyUpgradeLock()
	{
		string root = CreateFixture();
		try
		{
			string destination = Path.Combine(root, "protected", "runtime");
			using (LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
				Assert.Throws<LinuxEnterpriseCertificateSignerRuntime.RuntimeLockBusyException>(() => LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination));
			using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
			{
				Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Clean, lease.GetRecoveryState());
				Directory.CreateDirectory(Path.Combine(destination, ".upgrade-previous"));
				Assert.Throws<InvalidOperationException>(() => lease.GetRecoveryState());
			}
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void UpgradeStopsSignerThatStartsAfterInactiveStateProbe()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for isolated signer runtime transactions.");
			return;
		}
		VerifyConcurrentSignerStart();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyConcurrentSignerStart()
	{
		string root = CreateFixture();
		try
		{
			string archive = Path.Combine(root, "package.zip");
			string runtime = Path.Combine(root, "protected", "runtime");
			CreateArchive(archive, null);
			string initialHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string initial = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, initialHash, "EmbeddedEnterprise/bin_dotnet", runtime);
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(initial, initialHash, runtime);

			File.Delete(archive);
			CreateArchive(archive, null, "candidate");
			string candidateHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string candidate = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, candidateHash, "EmbeddedEnterprise/bin_dotnet", runtime);
			var service = new StartAfterInactiveProbeSignerService();
			bool wasRunning;
			using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(runtime))
			{
				wasRunning = lease.PrepareAndStopSigner(candidate, candidateHash, service);
				Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Pending, lease.GetRecoveryState());
				Assert.IsFalse(lease.WasSignerRunningBeforeUpgrade());
			}

			Assert.IsFalse(wasRunning);
			Assert.IsFalse(service.IsRunning);
			Assert.AreEqual(1, service.Stops);
			Assert.Throws<InvalidOperationException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.EnsureSignerMayStart(runtime));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void CommittedUpgradeRetainsCandidate(bool interrupted)
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for signer upgrade commit.");
			return;
		}
		VerifyCommittedUpgrade(interrupted);
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyCommittedUpgrade(bool interrupted)
	{
		string root = CreateFixture();
		try
		{
			string archive = Path.Combine(root, "package.zip");
			string destination = Path.Combine(root, "protected", "runtime");
			CreateArchive(archive, null);
			string checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string oldStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(oldStage, checksum, destination);
			File.Delete(archive);
			CreateArchive(archive, null, "candidate");
			checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string newStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			using var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination);
			lease.Prepare(newStage, checksum, true);
			lease.SwitchToCandidate();
			if (interrupted)
			{
				File.Move(Path.Combine(destination, ".upgrade-pending"), Path.Combine(destination, ".upgrade-committed"));
				Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Committed, lease.GetRecoveryState());
				Assert.IsTrue(lease.CanStartSigner());
				Assert.IsTrue(lease.WasSignerRunningBeforeUpgrade());
				Assert.Throws<InvalidOperationException>(() => lease.RestorePrevious());
				File.Delete(Path.Combine(destination, ".upgrade-previous", "FuseCP.EnterpriseServer.Code.dll"));
				lease.FinishCommitted();
			}
			else
				lease.Commit();
			LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(Path.Combine(destination, "current"), checksum);
			Assert.IsFalse(Directory.Exists(Path.Combine(destination, ".upgrade-previous")));
			Assert.IsFalse(File.Exists(Path.Combine(destination, ".upgrade-committed")));
			Assert.IsFalse(File.Exists(Path.Combine(destination, ".upgrade-pending")));
			Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Clean, lease.GetRecoveryState());
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void TamperedCandidateDoesNotPreventPreviousRuntimeRecovery()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for signer upgrade recovery.");
			return;
		}
		VerifyTamperedCandidate();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyTamperedCandidate()
	{
		string root = CreateFixture();
		try
		{
			string archive = Path.Combine(root, "package.zip");
			string destination = Path.Combine(root, "protected", "runtime");
			CreateArchive(archive, null);
			string checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string oldStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(oldStage, checksum, destination);
			string newStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			using var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination);
			lease.Prepare(newStage, checksum, true);
			lease.SwitchToCandidate();
			File.WriteAllText(Path.Combine(destination, "current", "FuseCP.EnterpriseServer.Code.dll"), "tampered");
			Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.CandidateReady, lease.GetRecoveryState());
			Assert.Throws<InvalidDataException>(() => lease.CanStartSigner());
			Assert.IsTrue(lease.RestorePrevious());
			Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.RollbackReady, lease.GetRecoveryState());
			Assert.IsTrue(File.Exists(Path.Combine(destination, ".upgrade-pending")));
			LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(
				Path.Combine(destination, "current"), checksum);
			lease.FinishRollback();
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void RecoveryRestoresSignerRunningStateAndRetriesFailedStart(bool wasRunning)
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for signer upgrade recovery.");
			return;
		}
		VerifyServiceRecovery(wasRunning);
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyServiceRecovery(bool wasRunning)
	{
		string root = CreateFixture();
		try
		{
			string archive = Path.Combine(root, "package.zip");
			string destination = Path.Combine(root, "protected", "runtime");
			CreateArchive(archive, null);
			string checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string oldStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(oldStage, checksum, destination);
			string newStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
			{
				lease.Prepare(newStage, checksum, wasRunning);
				lease.SwitchToCandidate();
			}
			var service = new FakeSignerService { IsRunning = true, FailStart = wasRunning, FailStop = true };
			service.OnStart = () =>
			{
				using var guard = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination);
				Assert.IsTrue(guard.CanStartSigner());
				Assert.Throws<LinuxEnterpriseCertificateSignerRuntime.RuntimeLockBusyException>(() =>
					LinuxEnterpriseCertificateSignerRuntime.RecoverInterruptedUpgrade(service, destination));
			};
			using (LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLifetime(destination))
			{
				Assert.Throws<LinuxEnterpriseCertificateSignerRuntime.RuntimeLockBusyException>(() =>
					LinuxEnterpriseCertificateSignerRuntime.RecoverInterruptedUpgrade(service, destination));
				Assert.AreEqual(0, service.Stops);
				Assert.AreEqual(0, service.Starts);
			}
			if (wasRunning)
			{
				var start = new ProcessStartInfo("/usr/bin/flock")
				{
					UseShellExecute = false,
					RedirectStandardOutput = true,
					RedirectStandardError = true
				};
				foreach (string argument in new[] { "-x", "-F", Path.Combine(destination, ".lifetime-lock"),
					"/bin/sh", "-c", "printf 'ready\\n'; exec /bin/sleep 120" })
					start.ArgumentList.Add(argument);
				using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start lock fixture.");
				try
				{
					Task<string> ready = process.StandardOutput.ReadLineAsync();
					Assert.IsTrue(ready.Wait(TimeSpan.FromSeconds(10)), "The lock fixture did not start.");
					Assert.AreEqual("ready", ready.Result);
					Assert.Throws<LinuxEnterpriseCertificateSignerRuntime.RuntimeLockBusyException>(() =>
						LinuxEnterpriseCertificateSignerRuntime.RecoverInterruptedUpgrade(service, destination));
					process.Kill();
					Assert.IsTrue(process.WaitForExit(10000), "The lock fixture did not exit.");
					using var lifetime = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLifetime(destination);
				}
				finally
				{
					if (!process.HasExited)
					{
						process.Kill();
						process.WaitForExit();
					}
				}
			}
			Assert.Throws<IOException>(() =>
				LinuxEnterpriseCertificateSignerRuntime.RecoverInterruptedUpgrade(service, destination));
			using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
				Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.CandidateReady, lease.GetRecoveryState());
			service.FailStop = false;
			if (wasRunning)
			{
				Assert.Throws<IOException>(() =>
					LinuxEnterpriseCertificateSignerRuntime.RecoverInterruptedUpgrade(service, destination));
				using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
					Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.RollbackReady, lease.GetRecoveryState());
				service.FailStart = false;
			}
			LinuxEnterpriseCertificateSignerRuntime.RecoverInterruptedUpgrade(service, destination);
			Assert.AreEqual(wasRunning, service.IsRunning);
			Assert.AreEqual(wasRunning ? 2 : 0, service.Starts);
			Assert.AreEqual(2, service.Stops);
			using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
				Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Clean, lease.GetRecoveryState());
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void RecoveryWatcherRetriesAfterLiveUpgradeReleasesLifetimeLock()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for signer upgrade recovery.");
			return;
		}
		VerifyRecoveryWatcher();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyRecoveryWatcher()
	{
		string root = CreateFixture();
		using var cancellation = new CancellationTokenSource();
		Task watcher = null;
		try
		{
			string archive = Path.Combine(root, "package.zip");
			string destination = Path.Combine(root, "protected", "runtime");
			CreateArchive(archive, null);
			string checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string oldStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(oldStage, checksum, destination);
			string newStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
			{
				lease.Prepare(newStage, checksum, true);
				lease.SwitchToCandidate();
			}
			using var started = new ManualResetEventSlim();
			var service = new FakeSignerService { IsRunning = true, OnStart = () => started.Set() };
			using (LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLifetime(destination))
			{
				watcher = Task.Run(() =>
					LinuxEnterpriseCertificateSignerRuntime.WatchForInterruptedUpgrades(service, cancellation.Token, destination));
				Assert.IsFalse(started.Wait(TimeSpan.FromSeconds(1)), "Recovery ran while the upgrade was active.");
			}
			Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(12)), "Recovery did not retry after the upgrade ended.");
			cancellation.Cancel();
			Assert.IsTrue(watcher.Wait(TimeSpan.FromSeconds(10)), "The recovery watcher did not exit.");
			using var guard = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination);
			Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Clean, guard.GetRecoveryState());
			Assert.IsTrue(service.IsRunning);
		}
		finally
		{
			cancellation.Cancel();
			if (watcher != null)
				watcher.Wait(TimeSpan.FromSeconds(10));
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void CommittedRecoveryFinishesCleanupAndResumesSigner(bool wasRunning)
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for signer upgrade recovery.");
			return;
		}
		VerifyCommittedServiceRecovery(wasRunning);
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyCommittedServiceRecovery(bool wasRunning)
	{
		string root = CreateFixture();
		try
		{
			string archive = Path.Combine(root, "package.zip");
			string destination = Path.Combine(root, "protected", "runtime");
			CreateArchive(archive, null);
			string checksum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
			string oldStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(oldStage, checksum, destination);
			string newStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedZip(
				archive, checksum, "EmbeddedEnterprise/bin_dotnet", destination);
			using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
			{
				lease.Prepare(newStage, checksum, wasRunning);
				lease.SwitchToCandidate();
				File.Move(Path.Combine(destination, ".upgrade-pending"), Path.Combine(destination, ".upgrade-committed"));
				File.Delete(Path.Combine(destination, ".upgrade-previous", "FuseCP.EnterpriseServer.Code.dll"));
			}
			var service = new FakeSignerService();
			service.OnStart = () =>
			{
				using var guard = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination);
				Assert.IsTrue(guard.CanStartSigner());
			};
			LinuxEnterpriseCertificateSignerRuntime.RecoverInterruptedUpgrade(service, destination);
			Assert.AreEqual(wasRunning, service.IsRunning);
			Assert.AreEqual(wasRunning ? 1 : 0, service.Starts);
			Assert.AreEqual(0, service.Stops);
			using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease(destination))
				Assert.AreEqual(LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Clean, lease.GetRecoveryState());
			Assert.IsFalse(Directory.Exists(Path.Combine(destination, ".upgrade-previous")));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("linux")]
	private sealed class FakeSignerService : LinuxEnterpriseCertificateSignerRuntime.ISignerServiceControl
	{
		public bool IsRunning { get; set; }
		public bool FailStart { get; set; }
		public bool FailStop { get; set; }
		public int Starts { get; private set; }
		public int Stops { get; private set; }
		public Action OnStart { get; set; }

		public void Stop()
		{
			Stops++;
			if (FailStop)
				throw new IOException("Simulated signer stop failure.");
			IsRunning = false;
		}

		public void Start()
		{
			Starts++;
			OnStart?.Invoke();
			if (FailStart)
				throw new IOException("Simulated signer start failure.");
			IsRunning = true;
		}
	}

	[SupportedOSPlatform("linux")]
	private sealed class StartAfterInactiveProbeSignerService : LinuxEnterpriseCertificateSignerRuntime.ISignerServiceControl
	{
		private bool isRunning;
		private bool probed;
		public int Stops { get; private set; }

		public bool IsRunning
		{
			get
			{
				if (!probed)
				{
					probed = true;
					isRunning = true;
					return false;
				}
				return isRunning;
			}
		}

		public void Stop()
		{
			Stops++;
			isRunning = false;
		}

		public void Start() => isRunning = true;
	}

	private static void CreateArchive(string archive, string badEntry, string contents = "fixture")
	{
		const string prefix = "EmbeddedEnterprise/bin_dotnet/";
		using var file = new FileStream(archive, System.IO.FileMode.CreateNew, FileAccess.Write);
		using var zip = new ZipArchive(file, ZipArchiveMode.Create);
		foreach (string name in new[]
		{
			"FuseCP.EnterpriseServer.dll",
			"FuseCP.EnterpriseServer.Code.dll",
			"FuseCP.EnterpriseServer.deps.json",
			"FuseCP.EnterpriseServer.runtimeconfig.json",
			"runtimes/linux-x64/native/library.so.1",
			"appsettings.json"
		})
		{
			using var writer = new StreamWriter(zip.CreateEntry(prefix + name).Open());
			writer.Write(contents);
		}
		if (badEntry != null)
		{
			string name = badEntry == "duplicate" ? "FuseCP.EnterpriseServer.dll" :
				badEntry == "link" ? "link.dll" : badEntry;
			ZipArchiveEntry entry = zip.CreateEntry(prefix + name);
			if (badEntry == "link")
				entry.ExternalAttributes = unchecked((int)0xA1FF0000);
			using var writer = new StreamWriter(entry.Open());
			writer.Write("fixture");
		}
	}

	private static void AssertNoStagedEntries(string directory)
	{
		foreach (string entry in Directory.GetFileSystemEntries(directory))
			Assert.AreEqual(".upgrade-lock", Path.GetFileName(entry));
	}

	[SupportedOSPlatform("linux")]
	private static string CreateFixture()
	{
		string root = Path.Combine(Path.GetTempPath(), $"fusecp-signer-runtime-{Guid.NewGuid():N}");
		string source = Path.Combine(root, "package");
		Directory.CreateDirectory(source);
		File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		foreach (string name in new[]
		{
			"FuseCP.EnterpriseServer.dll",
			"FuseCP.EnterpriseServer.Code.dll",
			"FuseCP.EnterpriseServer.deps.json",
			"FuseCP.EnterpriseServer.runtimeconfig.json"
		})
			WriteFile(Path.Combine(source, name), "fixture");
		return root;
	}

	[SupportedOSPlatform("linux")]
	private static void WriteFile(string path, string content)
	{
		File.WriteAllText(path, content);
		File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
			UnixFileMode.GroupRead | UnixFileMode.OtherRead);
	}
}
