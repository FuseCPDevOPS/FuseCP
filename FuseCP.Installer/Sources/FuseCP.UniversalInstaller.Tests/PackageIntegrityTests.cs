// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using FuseCP.UniversalInstaller;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class PackageIntegrityTests
{
	[TestMethod]
	public async Task PublishesOnlyTheVerifiedDownload()
	{
		var directory = Path.Combine(Path.GetTempPath(), "fusecp-integrity-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		var destination = Path.Combine(directory, "package.zip");
		try
		{
			File.WriteAllText(destination, "previous");
			var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("package")));
			await Releases.DownloadVerifiedFileAsync(destination, hash,
				path => File.WriteAllTextAsync(path, "package"));

			Assert.AreEqual("package", File.ReadAllText(destination));
			Assert.AreEqual(1, Directory.GetFiles(directory).Length);
		}
		finally
		{
			File.Delete(destination);
			Directory.Delete(directory);
		}
	}

	[TestMethod]
	public async Task RejectsCorruptionWithoutReplacingExistingFile()
	{
		var directory = Path.Combine(Path.GetTempPath(), "fusecp-integrity-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		var destination = Path.Combine(directory, "package.zip");
		try
		{
			File.WriteAllText(destination, "previous");
			var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("expected")));
			await Assert.ThrowsAsync<InvalidDataException>(() =>
				Releases.DownloadVerifiedFileAsync(destination, hash,
					path => File.WriteAllTextAsync(path, "corrupt")));

			Assert.AreEqual("previous", File.ReadAllText(destination));
			Assert.AreEqual(1, Directory.GetFiles(directory).Length);
		}
		finally
		{
			File.Delete(destination);
			Directory.Delete(directory);
		}
	}

	[TestMethod]
	public async Task CleansUpAnInterruptedDownload()
	{
		var directory = Path.Combine(Path.GetTempPath(), "fusecp-integrity-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		var destination = Path.Combine(directory, "package.zip");
		try
		{
			File.WriteAllText(destination, "previous");
			var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("expected")));
			await Assert.ThrowsAsync<IOException>(() =>
				Releases.DownloadVerifiedFileAsync(destination, hash, async path =>
				{
					await File.WriteAllTextAsync(path, "partial");
					throw new IOException("Download interrupted.");
				}));

			Assert.AreEqual("previous", File.ReadAllText(destination));
			Assert.AreEqual(1, Directory.GetFiles(directory).Length);
		}
		finally
		{
			File.Delete(destination);
			Directory.Delete(directory);
		}
	}

	[TestMethod]
	public async Task RejectsMissingOrInvalidChecksumBeforeDownloading()
	{
		var called = false;
		foreach (var hash in new[] { null, "", "not-a-sha256" })
		{
			await Assert.ThrowsAsync<InvalidDataException>(() =>
				Releases.DownloadVerifiedFileAsync(Path.Combine(Path.GetTempPath(), "unused-package"), hash, path =>
				{
					called = true;
					return Task.CompletedTask;
				}));
		}
		Assert.IsFalse(called);
	}

	[TestMethod]
	public async Task ExtractsOnlyAfterArchiveChecksumMatches()
	{
		byte[] archive;
		using (var buffer = new MemoryStream())
		{
			using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
			using (var writer = new StreamWriter(zip.CreateEntry("content.txt").Open()))
				writer.Write("verified");
			archive = buffer.ToArray();
		}

		var directory = Path.Combine(Path.GetTempPath(), "fusecp-integrity-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		var destination = Path.Combine(directory, "package.zip");
		var extracted = Path.Combine(directory, "extracted");
		var content = Path.Combine(extracted, "content.txt");
		try
		{
			var wrongHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("wrong")));
			await Assert.ThrowsAsync<InvalidDataException>(() =>
				Releases.DownloadVerifiedArchiveAsync(destination, extracted, wrongHash,
					path => File.WriteAllBytesAsync(path, archive)));
			Assert.IsFalse(Directory.Exists(extracted));
			Assert.IsFalse(File.Exists(destination));

			var hash = Convert.ToHexString(SHA256.HashData(archive));
			await Releases.DownloadVerifiedArchiveAsync(destination, extracted, hash,
				path => File.WriteAllBytesAsync(path, archive));
			Assert.AreEqual("verified", File.ReadAllText(content));
		}
		finally
		{
			File.Delete(content);
			if (Directory.Exists(extracted)) Directory.Delete(extracted);
			File.Delete(destination);
			Directory.Delete(directory);
		}
	}
}
