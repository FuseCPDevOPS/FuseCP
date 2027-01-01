// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System.IO.Compression;
using System.Security.Cryptography;
using FuseCP.Providers.Common;
using FuseCP.Agent.Code;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace FuseCP.Agent.Tests;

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
		var root = Path.Join(Path.GetTempPath(), $"fusecp-agent-update-{Guid.NewGuid():N}");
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
		var (bytes, sha256) = BuildArchive(("bin/FuseCP.Agent.dll", new byte[] { 1, 2, 3 }), ("appsettings.json", "{}"u8.ToArray()));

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
		Assert.IsTrue(File.Exists(Path.Join(complete.StagedPath!, "bin", "FuseCP.Agent.dll")));

		var status = ServerUpdateManager.GetUpdateStatus();
		Assert.IsTrue(status.HasUpdate);
		Assert.AreEqual(ServerUpdateManager.PhaseStaged, status.Phase);
		Assert.AreEqual("v1.0.0", status.Version);
	}

	[TestMethod]
	public void CompleteRejectsWrongChecksum()
	{
		var (uploadedBytes, _) = BuildArchive(("bin/FuseCP.Agent.dll", new byte[] { 9 }));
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
		var (bytes, sha256) = BuildArchive(("bin/FuseCP.Agent.dll", new byte[] { 9 }));
		ServerUpdateManager.BeginPushedUpdate("v1.0.0", Hash, bytes.Length);
		UploadAll(bytes, ServerUpdateTransfer.ChunkSize);

		var complete = ServerUpdateManager.CompletePushedUpdate(sha256);

		Assert.IsFalse(complete.IsSuccess);
		Assert.AreEqual(ServerUpdateErrorCodes.ValidationError, complete.ErrorCode);
	}

	[TestMethod]
	public void ChunkOffsetsMustBeSequential()
	{
		var (bytes, sha256) = BuildArchive(("bin/FuseCP.Agent.dll", new byte[] { 1, 2, 3, 4 }));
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
		var (bytes, sha256) = BuildArchive(("bin/FuseCP.Agent.dll", new byte[] { 1, 2, 3, 4 }));
		ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length - 1);

		var upload = ServerUpdateManager.UploadUpdateChunk(0, bytes);

		Assert.IsFalse(upload.IsSuccess);
		Assert.AreEqual(ServerUpdateErrorCodes.ValidationError, upload.ErrorCode);
	}

	[TestMethod]
	public void UploadWithoutActiveSessionFails()
	{
		var (bytes, sha256) = BuildArchive(("bin/FuseCP.Agent.dll", new byte[] { 1 }));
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
			var (bytes, sha256) = BuildArchive(("bin/FuseCP.Agent.dll", new byte[] { 1 }));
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
			("bin/FuseCP.Agent.dll", new byte[] { 1 }));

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
			("bin/FuseCP.Agent.dll", new byte[] { 1 }));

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
			("bin/FuseCP.Agent.dll", new byte[] { 2 }));

		ServerUpdateManager.BeginPushedUpdate("v1.0.0", sha256, bytes.Length);
		UploadAll(bytes, ServerUpdateTransfer.ChunkSize);

		var complete = ServerUpdateManager.CompletePushedUpdate(sha256);
		Assert.IsTrue(complete.IsSuccess, complete.Message);

		foreach (var excluded in new[] { "Web.config", "cert.pfx", "Setup/setup.txt" })
			Assert.IsFalse(File.Exists(Path.Join(complete.StagedPath!, excluded.Replace('/', Path.DirectorySeparatorChar))), excluded);
		Assert.IsTrue(File.Exists(Path.Join(complete.StagedPath!, "bin", "FuseCP.Agent.dll")));
	}

	#endregion

	#region Guards, validation, and status

	[TestMethod]
	public void PackageManagedInstallIsRefusedBeforeStaging()
	{
		ServerUpdateManager.PackageProbe = new FakeProbe { Owner = "fusecp-agent" };

		var begin = ServerUpdateManager.BeginPushedUpdate("v1.0.0", Hash, 10);
		Assert.AreEqual(ServerUpdateErrorCodes.PackageManaged, begin.ErrorCode);
		StringAssert.Contains(begin.Message, "package manager");

		var prepare = ServerUpdateManager.PrepareServerUpdate("v1.0.0", "https://example.invalid/x.zip", Hash);
		Assert.AreEqual(ServerUpdateErrorCodes.PackageManaged, prepare.ErrorCode);
	}

	[TestMethod]
	public void PackageManagedInstallIsRefusedBeforeApplyLaunchesTheHelper()
	{
		ServerUpdateManager.PackageProbe = new FakeProbe { Owner = "fusecp-agent" };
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
		Assert.IsFalse(ServerUpdateTransfer.IsExcludedUpdatePath("bin/FuseCP.Agent.dll"));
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
		StringAssert.Contains(linux, "dpkg -i");
		StringAssert.Contains(linux, "rpm -Uvh");
		StringAssert.Contains(linux, "MODE=\"${9:-swap}\"");
	}

	[TestMethod]
	public void ArchiveKindIsSniffedByMagicBytesNotFileName()
	{
		var directory = Path.Combine(Path.GetTempPath(), "fusecp-archive-kind-" + Guid.NewGuid().ToString("N"));
		try
		{
			Directory.CreateDirectory(directory);
			string WriteFixture(string name, byte[] header)
			{
				var path = Path.Join(directory, name);
				File.WriteAllBytes(path, header);
				return path;
			}

			Assert.AreEqual(ServerUpdateManager.ArchiveKind.Zip,
				ServerUpdateManager.DetectArchiveKind(WriteFixture("payload.zip", new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14, 0, 0, 0 })),
				"A zip named .deb must still classify as a zip.");
			Assert.AreEqual(ServerUpdateManager.ArchiveKind.Deb,
				ServerUpdateManager.DetectArchiveKind(WriteFixture("mislabeled.zip",
					new byte[] { 0x21, 0x3C, 0x61, 0x72, 0x63, 0x68, 0x3E, 0x0A, (byte)'d', (byte)'e', (byte)'b', (byte)'/', 0, 0, 0, 0 })),
				"An ar archive with a deb member must classify as deb.");
			Assert.AreEqual(ServerUpdateManager.ArchiveKind.Rpm,
				ServerUpdateManager.DetectArchiveKind(WriteFixture("mislabeled.zip",
					new byte[] { 0xED, 0xAB, 0xEE, 0xDB, 5, 0, 0, 0 })));
			Assert.AreEqual(ServerUpdateManager.ArchiveKind.Unknown,
				ServerUpdateManager.DetectArchiveKind(WriteFixture("junk.bin", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })));
			Assert.AreEqual(ServerUpdateManager.ArchiveKind.Unknown, ServerUpdateManager.DetectArchiveKind(null));
		}
		finally
		{
			try { Directory.Delete(directory, true); } catch (IOException) { }
		}
	}

	[TestMethod]
	public void PackageStagingDetectionUsesExtensionAndStagedContents()
	{
		Assert.IsTrue(ServerUpdateManager.IsPackageFileName("fusecp-agent_2.0.0_amd64.deb"));
		Assert.IsTrue(ServerUpdateManager.IsPackageFileName("FUSECP-AGENT-2.0.0.X86_64.RPM"));
		Assert.IsFalse(ServerUpdateManager.IsPackageFileName("FuseCP-Agent-Update.zip"));
		Assert.IsFalse(ServerUpdateManager.IsPackageFileName(null));

		var marker = new ServerUpdateManager.PendingUpdateMarker { Version = "v2.0.0" };
		Assert.IsFalse(ServerUpdateManager.IsPackageStaged(marker), "Empty markers are swap-mode by default.");

		marker.ArchivePath = "FuseCP-Server-x.rpm";
		Assert.IsTrue(ServerUpdateManager.IsPackageStaged(marker));
	}

	#endregion

	#region Runtime prerequisite gate

	[TestMethod]
	public void ApplyRefusesStagedSwapTreeWhenTheRequiredFrameworkIsMissing()
	{
		// Demanding a major version no host can have keeps the assertion deterministic
		// regardless of which .NET runtimes are installed on the test machine.
		var runtimeConfig = @"{ ""runtimeOptions"": { ""tfm"": ""net99.0"", ""frameworks"": [
			{ ""name"": ""Microsoft.NETCore.App"", ""version"": ""99.0.0"" },
			{ ""name"": ""Microsoft.AspNetCore.App"", ""version"": ""99.0.0"" } ] } }";
		var (bytes, sha256) = BuildArchive(
			("bin/FuseCP.Agent.dll", new byte[] { 1, 2, 3 }),
			("bin/FuseCP.Agent.runtimeconfig.json", System.Text.Encoding.UTF8.GetBytes(runtimeConfig)));

		Assert.IsTrue(ServerUpdateManager.BeginPushedUpdate("v99.0.0", sha256, bytes.Length).IsSuccess);
		UploadAll(bytes, ServerUpdateTransfer.ChunkSize);
		var complete = ServerUpdateManager.CompletePushedUpdate(sha256);
		Assert.IsTrue(complete.IsSuccess, complete.Message);

		var apply = ServerUpdateManager.ApplyServerUpdate();

		Assert.IsFalse(apply.IsSuccess);
		Assert.AreEqual(ServerUpdateErrorCodes.RuntimePrerequisite, apply.ErrorCode);
		StringAssert.Contains(apply.Message, "Microsoft.AspNetCore.App");
		StringAssert.Contains(apply.Message, "99.0.0");

		// The refusal precedes the helper launch; the staged update stays available for retry
		// after the administrator installs the required runtime.
		var status = ServerUpdateManager.GetUpdateStatus();
		Assert.AreEqual(ServerUpdateManager.PhaseStaged, status.Phase);
		Assert.AreEqual("v99.0.0", status.Version);
	}

	[TestMethod]
	public void SelfContainedPayloadsBypassTheRuntimeGateEvaluation()
	{
		// Linux Agent packages ship self-contained; their runtime configurations declare
		// includedFrameworks and must never refuse even on hosts without any shared framework.
		var directory = Path.Join(Path.GetTempPath(), "fusecp-selfcontained-" + Guid.NewGuid().ToString("N"));
		try
		{
			Directory.CreateDirectory(directory);
			File.WriteAllText(Path.Join(directory, "FuseCP.Agent.runtimeconfig.json"),
				@"{ ""runtimeOptions"": { ""tfm"": ""net10.0"", ""includedFrameworks"": [ { ""name"": ""Microsoft.NETCore.App"", ""version"": ""10.0.11"" } ] } }");

			Assert.IsNull(FuseCP.Providers.Common.ServerUpdateRuntimeCheck.EvaluateStagedSwapTree(directory,
				new System.Collections.Generic.Dictionary<string, List<Version>>()));
		}
		finally
		{
			try { Directory.Delete(directory, true); } catch (IOException) { }
		}
	}

	#endregion
}