// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System.IO.Compression;
using System.Security.Cryptography;
using FuseCP.Providers.Common;
using FuseCP.Server.Code;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace FuseCP.Server.Tests;

[TestClass]
[DoNotParallelize]
public class ServerUpdateManagerTests
{
	private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

	private static string StagingRoot => Environment.GetEnvironmentVariable("FUSECP_SERVER_UPDATE_ROOT")!;

	private sealed class FakeProbe : IPackageOwnershipProbe
	{
		public string Owner { get; set; }
		public List<string> ProbedPaths { get; } = new();
		public string GetOwner(string path)
		{
			ProbedPaths.Add(path);
			return Owner;
		}
	}

	private static (byte[] Bytes, string Sha256) BuildArchive(params (string Name, byte[] Content)[] entries)
	{
		using var memory = new MemoryStream();
		using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
		{
			foreach (var (name, content) in entries)
			{
				var entry = archive.CreateEntry(name);
				using var stream = entry.Open();
				stream.Write(content, 0, content.Length);
			}
		}
		var bytes = memory.ToArray();
		return (bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
	}

	private static void UploadAll(byte[] bytes, long chunkSize)
	{
		long offset = 0;
		while (offset < bytes.Length)
		{
			var length = (int)Math.Min(chunkSize, bytes.Length - offset);
			var chunk = new byte[length];
			Array.Copy(bytes, offset, chunk, 0, length);
			var result = ServerUpdateManager.UploadUpdateChunk(offset, chunk);
			Assert.IsTrue(result.IsSuccess, result.Message);
			offset += length;
		}
	}

	private static void WipeStagingRoot()
	{
		if (!Directory.Exists(StagingRoot)) return;
		foreach (var path in Directory.EnumerateFileSystemEntries(StagingRoot))
		{
			try
			{
				if (Directory.Exists(path)) Directory.Delete(path, true);
				else File.Delete(path);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				// Best-effort cleanup between tests.
			}
		}
	}

	[TestInitialize]
	public void Initialize()
	{
		var root = Path.Join(Path.GetTempPath(), $"fusecp-server-update-{Guid.NewGuid():N}");
		Environment.SetEnvironmentVariable("FUSECP_SERVER_UPDATE_ROOT", root);
		WipeStagingRoot();
	}

	[TestCleanup]
	public void Cleanup()
	{
		ServerUpdateManager.PackageProbe = null;
		ServerUpdateManager.PushIdleTimeout = TimeSpan.FromMinutes(30);
		WipeStagingRoot();
	}

	#region Pushed update pipeline

	[TestMethod]
	public void PushedUpdateRoundTripVerifiesChecksumAndStagesArchive()
	{
		var (bytes, sha256) = BuildArchive(("bin/FuseCP.Server.dll", new byte[] { 1, 2, 3 }), ("appsettings.json", "{}"u8.ToArray()));

		var begin = ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length);
		Assert.IsTrue(begin.IsSuccess, begin.Message);
		Assert.AreEqual(bytes.Length, begin.ExpectedSize);
		Assert.IsTrue(begin.ChunkSize > 0);

		UploadAll(bytes, begin.ChunkSize);

		var complete = ServerUpdateManager.CompletePushedUpdate(sha256);
		Assert.IsTrue(complete.IsSuccess, complete.Message);
		Assert.AreEqual("v1.0.0", complete.Version);
		Assert.IsTrue(Directory.Exists(complete.StagedPath));

		// Local configuration is never staged (update-filter semantics).
		Assert.IsFalse(File.Exists(Path.Join(complete.StagedPath!, "appsettings.json")));
		Assert.IsTrue(File.Exists(Path.Join(complete.StagedPath!, "bin", "FuseCP.Server.dll")));

		var status = ServerUpdateManager.GetUpdateStatus();
		Assert.IsTrue(status.HasUpdate);
		Assert.AreEqual(ServerUpdateManager.PhaseStaged, status.Phase);
		Assert.AreEqual("v1.0.0", status.Version);
	}

	[TestMethod]
	public void CompleteRejectsWrongChecksum()
	{
		var (uploadedBytes, _) = BuildArchive(("bin/FuseCP.Server.dll", new byte[] { 9 }));
		var (_, declaredSha256) = BuildArchive(("other.bin", new byte[] { 8 }));

		ServerUpdateManager.BeginPushedUpdate("v1.0.0", declaredSha256, uploadedBytes.Length);
		UploadAll(uploadedBytes, ServerUpdateTransfer.ChunkSize);

		var complete = ServerUpdateManager.CompletePushedUpdate(declaredSha256);

		Assert.IsFalse(complete.IsSuccess);
		Assert.AreEqual(ServerUpdateErrorCodes.ChecksumMismatch, complete.ErrorCode);
		Assert.IsFalse(ServerUpdateManager.GetUpdateStatus().HasUpdate);
	}

	[TestMethod]
	public void CompleteRejectsChecksumDifferentFromDeclared()
	{
		var (bytes, sha256) = BuildArchive(("bin/FuseCP.Server.dll", new byte[] { 9 }));
		ServerUpdateManager.BeginPushedUpdate("v1.0.0", Hash, bytes.Length);
		UploadAll(bytes, ServerUpdateTransfer.ChunkSize);

		var complete = ServerUpdateManager.CompletePushedUpdate(sha256);

		Assert.IsFalse(complete.IsSuccess);
		Assert.AreEqual(ServerUpdateErrorCodes.ValidationError, complete.ErrorCode);
	}

	[TestMethod]
	public void ChunkOffsetsMustBeSequential()
	{
		var (bytes, sha256) = BuildArchive(("bin/FuseCP.Server.dll", new byte[] { 1, 2, 3, 4 }));
		ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length);

		var wrongOffset = ServerUpdateManager.UploadUpdateChunk(1, bytes);
		Assert.IsFalse(wrongOffset.IsSuccess);
		Assert.AreEqual(ServerUpdateErrorCodes.ValidationError, wrongOffset.ErrorCode);

		UploadAll(bytes, ServerUpdateTransfer.ChunkSize);
		var complete = ServerUpdateManager.CompletePushedUpdate(sha256);
		Assert.IsTrue(complete.IsSuccess, complete.Message);
	}

	[TestMethod]
	public void ChunkCannotExceedDeclaredSize()
	{
		var (bytes, sha256) = BuildArchive(("bin/FuseCP.Server.dll", new byte[] { 1, 2, 3, 4 }));
		ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length - 1);

		var upload = ServerUpdateManager.UploadUpdateChunk(0, bytes);

		Assert.IsFalse(upload.IsSuccess);
		Assert.AreEqual(ServerUpdateErrorCodes.ValidationError, upload.ErrorCode);
	}

	[TestMethod]
	public void UploadWithoutActiveSessionFails()
	{
		var (bytes, sha256) = BuildArchive(("bin/FuseCP.Server.dll", new byte[] { 1 }));
		ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length);
		UploadAll(bytes, ServerUpdateTransfer.ChunkSize);
		Assert.IsTrue(ServerUpdateManager.CompletePushedUpdate(sha256).IsSuccess);

		var upload = ServerUpdateManager.UploadUpdateChunk(0, new byte[] { 1 });
		Assert.IsFalse(upload.IsSuccess);
		Assert.AreEqual(ServerUpdateErrorCodes.NoPendingUpdate, upload.ErrorCode);
	}

	[TestMethod]
	public void BeginRejectsInvalidDeclaredSize()
	{
		var tooSmall = ServerUpdateManager.BeginPushedUpdate("v1.0.0", Hash, 0);
		Assert.AreEqual(ServerUpdateErrorCodes.ValidationError, tooSmall.ErrorCode);

		var tooLarge = ServerUpdateManager.BeginPushedUpdate("v1.0.0", Hash, ServerUpdateTransfer.MaxArchiveSize + 1);
		Assert.AreEqual(ServerUpdateErrorCodes.ValidationError, tooLarge.ErrorCode);
	}

	[TestMethod]
	public void IdleTimeoutExpiresThePushSession()
	{
		ServerUpdateManager.PushIdleTimeout = TimeSpan.FromSeconds(-1);
		try
		{
			var (bytes, sha256) = BuildArchive(("bin/FuseCP.Server.dll", new byte[] { 1 }));
			Assert.IsTrue(ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length).IsSuccess);

			var upload = ServerUpdateManager.UploadUpdateChunk(0, bytes);
			Assert.AreEqual(ServerUpdateErrorCodes.NoPendingUpdate, upload.ErrorCode);
		}
		finally
		{
			ServerUpdateManager.PushIdleTimeout = TimeSpan.FromMinutes(30);
		}
	}

	#endregion

	#region Archive safety

	[TestMethod]
	public void UnsafeZipSlipEntryIsRejected()
	{
		var (bytes, sha256) = BuildArchive(
			("../evil.txt", "pwned"u8.ToArray()),
			("bin/FuseCP.Server.dll", new byte[] { 1 }));

		ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length);
		UploadAll(bytes, ServerUpdateTransfer.ChunkSize);

		var complete = ServerUpdateManager.CompletePushedUpdate(sha256);

		Assert.IsFalse(complete.IsSuccess);
		Assert.AreEqual(ServerUpdateErrorCodes.UnsafeArchive, complete.ErrorCode);
		Assert.IsFalse(File.Exists(Path.Join(Path.GetTempPath(), "evil.txt")));
	}

	[TestMethod]
	public void RootedEntryIsConfinedToTheStagingDirectory()
	{
		var (bytes, sha256) = BuildArchive(
			("/etc/fusecp-evil.txt", "x"u8.ToArray()),
			("bin/FuseCP.Server.dll", new byte[] { 1 }));

		ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length);
		UploadAll(bytes, ServerUpdateTransfer.ChunkSize);

		var complete = ServerUpdateManager.CompletePushedUpdate(sha256);

		Assert.IsTrue(complete.IsSuccess, complete.Message);
		Assert.IsTrue(File.Exists(Path.Join(complete.StagedPath!, "etc", "fusecp-evil.txt")));
		Assert.IsFalse(File.Exists("/etc/fusecp-evil.txt"));
	}

	[TestMethod]
	public void ArchiveWithoutInstallableFilesIsRejected()
	{
		var (bytes, sha256) = BuildArchive(("appsettings.json", "{}"u8.ToArray()));

		ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length);
		UploadAll(bytes, ServerUpdateTransfer.ChunkSize);

		var complete = ServerUpdateManager.CompletePushedUpdate(sha256);

		Assert.IsFalse(complete.IsSuccess);
		Assert.AreEqual(ServerUpdateErrorCodes.ValidationError, complete.ErrorCode);
	}

	[TestMethod]
	public void ExcludedConfigurationIsNeverStaged()
	{
		var (bytes, sha256) = BuildArchive(
			("Web.config", "<x />"u8.ToArray()),
			("cert.pfx", new byte[] { 1 }),
			("Setup/setup.txt", "x"u8.ToArray()),
			(".fusecp-updates/stale.txt", "x"u8.ToArray()),
			("bin/FuseCP.Server.dll", new byte[] { 2 }));

		ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length);
		UploadAll(bytes, ServerUpdateTransfer.ChunkSize);

		var complete = ServerUpdateManager.CompletePushedUpdate(sha256);
		Assert.IsTrue(complete.IsSuccess, complete.Message);

		foreach (var excluded in new[] { "Web.config", "cert.pfx", "Setup/setup.txt" })
			Assert.IsFalse(File.Exists(Path.Join(complete.StagedPath!, excluded.Replace('/', Path.DirectorySeparatorChar))), excluded);
		Assert.IsTrue(File.Exists(Path.Join(complete.StagedPath!, "bin", "FuseCP.Server.dll")));
	}

	#endregion

	#region Guards, validation, and status

	[TestMethod]
	public void PackageManagedInstallIsRefusedBeforeStaging()
	{
		ServerUpdateManager.PackageProbe = new FakeProbe { Owner = "fusecp-server" };

		var begin = ServerUpdateManager.BeginPushedUpdate("v1.0.0", Hash, 10);
		Assert.AreEqual(ServerUpdateErrorCodes.PackageManaged, begin.ErrorCode);
		StringAssert.Contains(begin.Message, "package manager");

		var prepare = ServerUpdateManager.PrepareServerUpdate("v1.0.0", "https://example.invalid/x.zip", Hash);
		Assert.AreEqual(ServerUpdateErrorCodes.PackageManaged, prepare.ErrorCode);
	}

	[TestMethod]
	public void PackageManagedInstallIsRefusedBeforeApplyLaunchesTheHelper()
	{
		ServerUpdateManager.PackageProbe = new FakeProbe { Owner = "fusecp-server" };
		ServerUpdateManager.WritePendingMarker(new ServerUpdateManager.PendingUpdateMarker
		{
			Phase = ServerUpdateManager.PhaseStaged,
			Version = "v1.0.0",
			Sha256 = Hash,
			Mode = ServerUpdateManager.ModePush,
			StagedPath = StagingRoot,
			PreparedUtc = DateTime.UtcNow
		});

		var apply = ServerUpdateManager.ApplyServerUpdate();

		Assert.AreEqual(ServerUpdateErrorCodes.PackageManaged, apply.ErrorCode);
	}

	[TestMethod]
	public void ApplyWithoutStagedUpdateFails()
	{
		var apply = ServerUpdateManager.ApplyServerUpdate();
		Assert.AreEqual(ServerUpdateErrorCodes.NoPendingUpdate, apply.ErrorCode);
	}

	[TestMethod]
	public void ValidationRejectsWeakInputs()
	{
		Assert.Throws<InvalidDataException>(() => ServerUpdateTransfer.ValidateSha256("nothex"));
		Assert.Throws<InvalidDataException>(() => ServerUpdateTransfer.ValidateSha256(Hash.Substring(0, 63)));
		ServerUpdateTransfer.ValidateSha256(Hash);

		Assert.Throws<InvalidDataException>(() => ServerUpdateTransfer.ValidateVersion("../v1"));
		Assert.Throws<InvalidDataException>(() => ServerUpdateTransfer.ValidateVersion(""));
		ServerUpdateTransfer.ValidateVersion("v1.2.3-beta_1");

		Assert.Throws<InvalidDataException>(() => ServerUpdateTransfer.ValidateDownloadUrl("http://example.invalid/x.zip"));
		Assert.Throws<InvalidDataException>(() => ServerUpdateTransfer.ValidateDownloadUrl("https://user@example.invalid/x.zip"));
		Assert.Throws<InvalidDataException>(() => ServerUpdateTransfer.ValidateDownloadUrl("/relative/x.zip"));
		ServerUpdateTransfer.ValidateDownloadUrl("https://example.invalid/x.zip");
	}

	[TestMethod]
	public void ExclusionFilterMatchesUpdateSemantics()
	{
		Assert.IsTrue(ServerUpdateTransfer.IsExcludedUpdatePath("appsettings.json"));
		Assert.IsTrue(ServerUpdateTransfer.IsExcludedUpdatePath("appsettings.hardened.json"));
		Assert.IsTrue(ServerUpdateTransfer.IsExcludedUpdatePath("Web.config"));
		Assert.IsTrue(ServerUpdateTransfer.IsExcludedUpdatePath("server.pfx"));
		Assert.IsTrue(ServerUpdateTransfer.IsExcludedUpdatePath("Setup/setup.dll"));
		Assert.IsTrue(ServerUpdateTransfer.IsExcludedUpdatePath(".fusecp-updates/staged/x.zip"));
		Assert.IsFalse(ServerUpdateTransfer.IsExcludedUpdatePath("bin/FuseCP.Server.dll"));
		Assert.IsFalse(ServerUpdateTransfer.IsExcludedUpdatePath("wwwroot/index.html"));
	}

	[TestMethod]
	public void StatusReportsPendingAndHelperResultsWithRecencyOrdering()
	{
		var older = DateTime.UtcNow.AddMinutes(-5);
		var newer = DateTime.UtcNow;

		ServerUpdateManager.WritePendingMarker(new ServerUpdateManager.PendingUpdateMarker
		{
			Phase = ServerUpdateManager.PhaseStaged,
			Version = "v1.0.0",
			Sha256 = Hash,
			Mode = ServerUpdateManager.ModePull,
			PreparedUtc = newer
		});

		var staged = ServerUpdateManager.GetUpdateStatus();
		Assert.AreEqual(ServerUpdateManager.PhaseStaged, staged.Phase);
		Assert.IsTrue(staged.HasUpdate);

		File.WriteAllText(ServerUpdateManager.GetResultFilePath(), JsonConvert.SerializeObject(new ServerUpdateManager.HelperResult
		{
			Status = "applied",
			Message = "done",
			Version = "v1.0.0",
			TimestampUtc = newer.AddMinutes(1)
		}));

		var applied = ServerUpdateManager.GetUpdateStatus();
		Assert.AreEqual("applied", applied.Phase);
		Assert.AreEqual("done", applied.Message);

		File.WriteAllText(ServerUpdateManager.GetResultFilePath(), JsonConvert.SerializeObject(new ServerUpdateManager.HelperResult
		{
			Status = "applied",
			Version = "v0.9.0",
			TimestampUtc = older
		}));

		var staleResult = ServerUpdateManager.GetUpdateStatus();
		Assert.AreEqual(ServerUpdateManager.PhaseStaged, staleResult.Phase);
	}

	[TestMethod]
	public void HelperScriptsCoverBothPlatforms()
	{
		var windows = ServerUpdateHelperScripts.GetWindowsScript();
		StringAssert.Contains(windows, "app_offline.htm");
		StringAssert.Contains(windows, "Write-Result");
		StringAssert.Contains(windows, "rolled-back");
		StringAssert.Contains(windows, "Win32_Service");

		var linux = ServerUpdateHelperScripts.GetLinuxScript();
		StringAssert.Contains(linux, "systemctl stop");
		StringAssert.Contains(linux, "is-active");
		StringAssert.Contains(linux, "rolled-back");
		StringAssert.Contains(linux, "applied-version.txt");
	}

	#endregion
}