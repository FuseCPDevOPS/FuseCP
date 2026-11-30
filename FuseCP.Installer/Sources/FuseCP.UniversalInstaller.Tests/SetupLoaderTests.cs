// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.UniversalInstaller;
using FuseCP.UniversalInstaller.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class SetupLoaderTests
{
	[TestMethod]
	public void ExtractsNestedZipEntriesWithoutDirectoryRecords()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-zip-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			var archive = Path.Combine(root, "package.zip");
			using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
			using (var writer = new StreamWriter(zip.CreateEntry("bin/nested/file.txt").Open()))
				writer.Write("verified");

			Unzip.UnzipFile(archive, Path.Combine(root, "extracted"));

			Assert.AreEqual("verified", File.ReadAllText(Path.Combine(root, "extracted", "bin", "nested", "file.txt")));
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public void RejectsZipEntriesOutsideDestination()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-zip-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try
		{
			var archive = Path.Combine(root, "package.zip");
			using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
			using (var writer = new StreamWriter(zip.CreateEntry("../escaped.txt").Open()))
				writer.Write("invalid");

			Assert.ThrowsExactly<InvalidDataException>(() => Unzip.UnzipFile(archive, Path.Combine(root, "extracted")));
			Assert.IsFalse(File.Exists(Path.Combine(root, "escaped.txt")));
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public void LoadedSetupCanBeReplacedBeforeItsLoadContextIsUnloaded()
	{
		if (!OperatingSystem.IsWindows())
			Assert.Inconclusive("Windows file locking is required for this test.");

		var root = Path.Combine(Path.GetTempPath(), $"fusecp-setup-lock-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		bool replaced;
		try
		{
			replaced = ReplaceLoadedSetup(root);
		}
		finally
		{
			GC.Collect();
			GC.WaitForPendingFinalizers();
			Directory.Delete(root, true);
		}
		Assert.IsTrue(replaced, "The loaded setup DLL could not be replaced.");
	}

	private static bool ReplaceLoadedSetup(string root)
	{
		var source = typeof(SetupLoadProbe).Assembly.Location;
		var path = Path.Combine(root, "SetupLockProbe.dll");
		var context = new AssemblyLoadContext("SetupLockProbe", isCollectible: true);
		try
		{
			File.Copy(source, path);
			var loader = new LoadContextImplementation { AssemblyLoadContext = context };
			Assert.AreEqual("first", loader.RemoteRun(path, typeof(SetupLoadProbe).FullName, nameof(SetupLoadProbe.Run), new object[] { "first" }));
			try
			{
				File.Copy(source, path, overwrite: true);
				return true;
			}
			catch (IOException)
			{
				return false;
			}
			catch (UnauthorizedAccessException)
			{
				return false;
			}
		}
		finally
		{
			context.Unload();
		}
	}

	[TestMethod]
	public void FindsDesktopRuntimeForCurrentDotNetVersion()
	{
		if (!OperatingSystem.IsWindows())
			Assert.Inconclusive("Windows Desktop Runtime is only available on Windows.");

		var runtimeRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
			"dotnet", "shared", "Microsoft.WindowsDesktop.App");
		if (!Directory.Exists(runtimeRoot) ||
			!Array.Exists(Directory.GetDirectories(runtimeRoot), dir =>
				Version.TryParse(Path.GetFileName(dir), out var version) && version.Major == Environment.Version.Major))
			Assert.Inconclusive("The current Windows Desktop Runtime is not installed.");

		var path = new AssemblyLoader().DesktopRuntimePath;
		Assert.IsNotNull(path);
		Assert.AreEqual(Environment.Version.Major, Version.Parse(Path.GetFileName(path)).Major);
	}

	public class SetupLoadProbe
	{
		public string Run(string value) => value;
	}

	private sealed class ControlledLoader : SetupLoader
	{
		public readonly TaskCompletionSource<bool> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public readonly TaskCompletionSource<bool> Download = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public ControlledLoader() : base(null) { }

		public bool CheckLocalSetup(bool enabled, string installerPath, string exeFolder)
		{
			UseLocalSetupForTesting = enabled;
			return UseLocalSetup(installerPath, exeFolder);
		}

		public Task RunDownload(RemoteFile file, string path) =>
			GetDownloadFileTask(file, path, Path.GetTempPath(), null, CancellationToken.None);

		protected override Task DownloadFileAsync(RemoteFile sourceFile, string tmpFile, string destPath,
			Func<string, bool> filter, Action<long, long> progress, CancellationToken cancellationToken)
		{
			progress(5, 0);
			Started.SetResult(true);
			return Download.Task;
		}
	}

	[TestMethod]
	public void LocalTestSetupRequiresExplicitOptInAndExistingSetup2()
	{
		var root = Path.Combine(Path.GetTempPath(), $"fusecp-local-setup-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var path = Path.Combine(root, "Setup2.dll");
		try
		{
			var loader = new ControlledLoader();
			Assert.IsFalse(loader.CheckLocalSetup(false, "Setup2.dll", root));
			Assert.Throws<FileNotFoundException>(() => loader.CheckLocalSetup(true, "Setup2.dll", root));
			File.WriteAllText(path, "test");
			Assert.Throws<InvalidOperationException>(() => loader.CheckLocalSetup(true, "setup.dll", root));
			Assert.IsTrue(loader.CheckLocalSetup(true, Path.Combine("Setup", "Setup2.dll"), root));
			Assert.IsFalse(loader.CheckLocalSetup(false, "Setup2.dll", root));
		}
		finally
		{
			File.Delete(path);
			Directory.Delete(root);
		}
	}

	[TestMethod]
	public async Task WaitsForDownloadBeforeTaskCompletes()
	{
		var loader = new ControlledLoader();
		var completed = 0;
		loader.OperationCompleted += (_, _) => completed++;
		var file = new RemoteFile(new ComponentUpdateInfo { FullFilePath = "package.zip" }, true);
		var task = loader.RunDownload(file, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));

		await loader.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
		Assert.IsFalse(task.IsCompleted);
		Assert.AreEqual(0, completed);

		loader.Download.SetResult(true);
		await task;
		Assert.AreEqual(0, completed);
	}

	[TestMethod]
	public async Task PropagatesDownloadFailureWithoutReportingCompletion()
	{
		var loader = new ControlledLoader();
		var completed = 0;
		loader.OperationCompleted += (_, _) => completed++;
		var file = new RemoteFile(new ComponentUpdateInfo { FullFilePath = "package.zip" }, true);
		var task = loader.RunDownload(file, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));

		await loader.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
		loader.Download.SetException(new IOException("Download failed."));

		await Assert.ThrowsAsync<IOException>(() => task);
		Assert.AreEqual(0, completed);
	}

	[TestMethod]
	public async Task DoesNotTrustAnExistingDownloadFile()
	{
		var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
		try
		{
			File.WriteAllText(path, "incomplete");
			var loader = new ControlledLoader();
			var file = new RemoteFile(new ComponentUpdateInfo { FullFilePath = "package.zip" }, true);
			var task = loader.RunDownload(file, path);

			await loader.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
			Assert.IsFalse(task.IsCompleted);
			loader.Download.SetResult(true);
			await task;
		}
		finally
		{
			File.Delete(path);
		}
	}
}
