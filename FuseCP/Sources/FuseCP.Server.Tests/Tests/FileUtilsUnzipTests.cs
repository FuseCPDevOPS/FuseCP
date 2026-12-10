// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

namespace FuseCP.Server.Tests;

using System.IO.Compression;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using FileUtils = FuseCP.Providers.Utils.FileUtils;

/// <summary>
/// Regression tests for GHSA-7xf6-qr5g-m4m8 (Zip Slip in FileUtils.UnzipFiles).
/// </summary>
[TestClass]
public class FileUtilsUnzipTests
{
	private static string CreateZip(string root, params (string Name, string? Content)[] entries)
	{
		string zipPath = Path.Combine(root, Guid.NewGuid().ToString("N") + ".zip");
		using (ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
		{
			foreach (var (name, content) in entries)
			{
				ZipArchiveEntry entry = archive.CreateEntry(name);
				if (content != null)
				{
					using StreamWriter writer = new StreamWriter(entry.Open());
					writer.Write(content);
				}
			}
		}
		return zipPath;
	}

	[TestMethod]
	public void UnzipFiles_TraversalEntry_IsRejectedAndNotExtracted()
	{
		string root = Path.Combine(Path.GetTempPath(), "fusecp-zipslip-" + Guid.NewGuid().ToString("N"));
		string dest = Path.Combine(root, "dest");
		Directory.CreateDirectory(dest);
		try
		{
			string zipPath = CreateZip(root,
				("../evil.aspx", "payload"),
				(@"..\..\evil2.aspx", "payload"));

			Assert.ThrowsExactly<InvalidDataException>(() => FileUtils.UnzipFiles(zipPath, dest));
			Assert.IsFalse(File.Exists(Path.Combine(root, "evil.aspx")));
			Assert.IsFalse(File.Exists(Path.Combine(Path.GetDirectoryName(root)!, "evil2.aspx")));
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	[DataRow("../Dest/file.txt")]
	[DataRow("/file.txt")]
	public void UnzipFiles_RejectsPathsThatAreNotRelativeToTheExactDestination(string entryName)
	{
		string root = Path.Combine(Path.GetTempPath(), "fusecp-zipslip-" + Guid.NewGuid().ToString("N"));
		string dest = Path.Combine(root, "dest");
		Directory.CreateDirectory(dest);
		try
		{
			string relativeOrRootedName = entryName.StartsWith('/') ? Path.Combine(dest, entryName[1..]) : entryName;
			string zipPath = CreateZip(root, (relativeOrRootedName, "test"));

			Assert.ThrowsExactly<InvalidDataException>(() => FileUtils.UnzipFiles(zipPath, dest));
			Assert.IsFalse(File.Exists(Path.Combine(root, "Dest", "file.txt")));
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}

	[TestMethod]
	public void UnzipFiles_SafeEntries_AreExtractedInsideDestination()
	{
		string root = Path.Combine(Path.GetTempPath(), "fusecp-zipslip-" + Guid.NewGuid().ToString("N"));
		string dest = Path.Combine(root, "dest");
		Directory.CreateDirectory(dest);
		try
		{
			string zipPath = CreateZip(root,
				("readme.txt", "hello"),
				("sub/", null),
				("sub/nested.txt", "nested"));

			string[] files = FileUtils.UnzipFiles(zipPath, dest);

			Assert.AreEqual("hello", File.ReadAllText(Path.Combine(dest, "readme.txt")));
			Assert.AreEqual("nested", File.ReadAllText(Path.Combine(dest, "sub", "nested.txt")));
			Assert.IsTrue(files.Length > 0);
		}
		finally
		{
			Directory.Delete(root, true);
		}
	}
}
