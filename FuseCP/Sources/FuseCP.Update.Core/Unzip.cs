// Copyright (C) 2025 FuseCP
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

using System;
using System.Collections.Generic;
using System.Text;
using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace FuseCP.UniversalInstaller;

public class Unzip
{
	public static int UnzipFile(string zipFile, string destFolder, Func<string, bool> filter = null, Stream stream = null,
		Action<long, long> progress = null, CancellationToken cancellationToken = default)
	{
		if (zipFile.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
			return Unzip7zFile(zipFile, destFolder, filter, stream, progress, cancellationToken);
		return UnzipZipFile(zipFile, destFolder, filter, stream, progress, cancellationToken);
	}
	public static int Unzip7zFile(string zipFile, string destFolder, Func<string, bool> filter = null, Stream stream = null,
		Action<long, long> progress = null, CancellationToken cancellationToken = default)
	{
		try
		{
			if (filter == null) filter = name => true;

			UpdateLog.WriteStart("Unzipping file");
			UpdateLog.WriteInfo(string.Format("Unzipping file \"{0}\" to the folder \"{1}\"", zipFile, destFolder));

			using (var file = stream ?? new FileStream(zipFile, System.IO.FileMode.Open, FileAccess.Read))
			using (var zip = SevenZipArchive.OpenArchive(file, new ReaderOptions { LeaveStreamOpen = stream != null }))
			{
				long zipSize = zip.TotalUncompressedSize;
				long unzipped = 0;

				int files = 0;

				var reader = zip.ExtractAllEntries();
				while (reader.MoveToNextEntry())
				{
					if (cancellationToken.IsCancellationRequested) break;

					if (filter(reader.Entry.Key))
					{
						try
						{
							if (reader.Entry.IsDirectory) Directory.CreateDirectory(Path.Join(destFolder, reader.Entry.Key.Replace('/', Path.DirectorySeparatorChar)));
							else reader.WriteEntryToDirectory(destFolder, new ExtractionOptions() { ExtractFullPath = true, Overwrite = true });
						}
						catch (Exception)
						{
							throw;
						}
						
						files++;
						unzipped += reader.Entry.Size;

						if (zipSize != 0)
						{
							progress?.Invoke(unzipped, zipSize);
						}
					}
				}

				progress?.Invoke(zipSize, zipSize);
				UpdateLog.WriteEnd("Unzipped file");
				return files;
			}
		}
		catch (Exception ex)
		{
			if (ex is ThreadAbortException)
				return 0;

			throw;
		}
	}
	public static int UnzipZipFile(string zipFile, string destFolder, Func<string, bool> filter = null, Stream stream = null,
		Action<long, long> progress = null, CancellationToken cancellationToken = default)
	{
		try
		{
			if (filter == null) filter = name => true;

			UpdateLog.WriteStart("Unzipping file");
			UpdateLog.WriteInfo(string.Format("Unzipping file \"{0}\" to the folder \"{1}\"", zipFile, destFolder));

			using (var file = stream ?? new FileStream(zipFile, System.IO.FileMode.Open, FileAccess.Read))
			using (var zip = new ZipArchive(file))
			{
				long zipSize = file.Length;
				long unzipped = 0;
				var destination = Path.GetFullPath(destFolder);
				var destinationPrefix = Path.EndsInDirectorySeparator(destination) ? destination : destination + Path.DirectorySeparatorChar;
				var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

				int files = 0;

				foreach (var entry in zip.Entries)
				{
					if (cancellationToken.IsCancellationRequested) break;

					if (filter(entry.FullName))
					{
						var entryName = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
						if (entryName.Length > 0 && Path.IsPathRooted(entryName))
							throw new InvalidDataException($"Archive entry is outside the destination directory: {entry.FullName}");
						var entryPath = Path.GetFullPath(Path.Join(destination, entryName));
						if (!entryPath.StartsWith(destinationPrefix, comparison))
							throw new InvalidDataException($"Archive entry is outside the destination directory: {entry.FullName}");
						if (string.IsNullOrEmpty(entry.Name))
						{
							Directory.CreateDirectory(entryPath);
						}
						else
						{
							Directory.CreateDirectory(Path.GetDirectoryName(entryPath));
							entry.ExtractToFile(entryPath, true);
							files++;
						}
					}
					else if (!string.IsNullOrEmpty(entry.Name)) files++;

					unzipped += entry.CompressedLength;

					if (zipSize != 0) progress?.Invoke(unzipped, zipSize);
				}

				progress?.Invoke(zipSize, zipSize);

				UpdateLog.WriteEnd("Unzipped file");
				return files;
			}
		}
		catch (Exception ex)
		{
			if (ex is ThreadAbortException)
				return 0;
			throw;
		}
	}
}