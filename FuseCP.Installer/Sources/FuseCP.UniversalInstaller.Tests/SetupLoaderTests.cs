// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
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

	private sealed class ControlledLoader : SetupLoader
	{
		public readonly TaskCompletionSource<bool> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public readonly TaskCompletionSource<bool> Download = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public ControlledLoader() : base(null) { }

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
