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

using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace FuseCP.Agent.Code
{
	/// <summary>Base class for Server update staging failures that carry a structured error code.</summary>
	public class ServerUpdateException : Exception
	{
		public ServerUpdateException(string message) : base(message) { }
	}

	/// <summary>The downloaded archive does not match the published SHA-256 checksum.</summary>
	public class ServerUpdateChecksumException : ServerUpdateException
	{
		public ServerUpdateChecksumException(string message) : base(message) { }
	}

	/// <summary>The archive contains an entry that is not safe to extract (zip-slip/path traversal).</summary>
	public class ServerUpdateUnsafeArchiveException : ServerUpdateException
	{
		public ServerUpdateUnsafeArchiveException(string message) : base(message) { }
	}

	/// <summary>The archive (or its extracted content) exceeds the supported size limits.</summary>
	public class ServerUpdateSizeException : ServerUpdateException
	{
		public ServerUpdateSizeException(string message) : base(message) { }
	}

	/// <summary>
	/// Download, checksum, and safe-extraction primitives for the Server self-update path.
	/// The SHA-256 checksum is mandatory before an archive is ever staged, download URLs are
	/// restricted to absolute HTTPS URLs, and extraction rejects zip-slip/path-traversal entries.
	/// </summary>
	public static class ServerUpdateTransfer
	{
		public const long ChunkSize = 2 * 1024 * 1024;
		public const long MaxArchiveSize = 2L * 1024 * 1024 * 1024;
		public const long MaxExtractedSize = 4L * 1024 * 1024 * 1024;

		private static readonly Regex Sha256Regex = new Regex(@"\A[0-9a-fA-F]{64}\z", RegexOptions.Compiled);
		private static readonly Regex VersionRegex = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z", RegexOptions.Compiled);

		public static void ValidateSha256(string sha256)
		{
			if (!Sha256Regex.IsMatch(sha256 ?? string.Empty))
				throw new InvalidDataException("A valid SHA-256 checksum (64 hexadecimal characters) is required for the update package.");
		}

		public static void ValidateVersion(string version)
		{
			if (!VersionRegex.IsMatch(version ?? string.Empty))
				throw new InvalidDataException("The update version must be a non-empty token of letters, digits, dots, underscores, and hyphens.");
		}

		public static void ValidateDownloadUrl(string url)
		{
			if (string.IsNullOrWhiteSpace(url) ||
				!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
				!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(uri.UserInfo))
				throw new InvalidDataException("The update package must be downloaded over HTTPS from an absolute URL without user information.");
		}

		public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken = default)
		{
			await using var stream = File.OpenRead(path);
			var hash = await SHA256.HashDataAsync(stream, cancellationToken);
			return Convert.ToHexString(hash).ToLowerInvariant();
		}

		public static async Task VerifySha256Async(string path, string expectedSha256, CancellationToken cancellationToken = default)
		{
			ValidateSha256(expectedSha256);
			var actual = await ComputeSha256Async(path, cancellationToken);
			if (!string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
				throw new ServerUpdateChecksumException("The update package SHA-256 checksum does not match the published manifest.");
		}

		/// <summary>
		/// Streams <paramref name="url"/> to a temporary file next to <paramref name="destinationFile"/>,
		/// verifies it against <paramref name="sha256"/>, and atomically publishes it at the destination.
		/// Network-class failures surface as <see cref="HttpRequestException"/> so the caller can distinguish
		/// an unreachable feed from a corrupt package.
		/// </summary>
		public static async Task DownloadVerifiedAsync(string url, string destinationFile, string sha256,
			Action<long, long> progress = null, CancellationToken cancellationToken = default)
		{
			ValidateDownloadUrl(url);
			ValidateSha256(sha256);

			var destination = Path.GetFullPath(destinationFile);
			var directory = Path.GetDirectoryName(destination);
			if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

			var temporaryFile = destination + "." + Guid.NewGuid().ToString("N") + ".download";
			try
			{
				await DownloadToFileAsync(url, temporaryFile, progress, cancellationToken);
				await VerifySha256Async(temporaryFile, sha256, cancellationToken);
				cancellationToken.ThrowIfCancellationRequested();
				File.Move(temporaryFile, destination, true);
			}
			finally
			{
				try { if (File.Exists(temporaryFile)) File.Delete(temporaryFile); }
				catch (IOException ex) { System.Diagnostics.Trace.TraceWarning("Could not delete the temporary update download file '{0}'. Reason: {1}", temporaryFile, ex.Message); }
			}
		}

		public static async Task DownloadToFileAsync(string url, string destinationFile,
			Action<long, long> progress = null, CancellationToken cancellationToken = default)
		{
			ValidateDownloadUrl(url);
			const int bufferSize = 81920;
			using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
			httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("FuseCP-Server-Update");
			using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			response.EnsureSuccessStatusCode();

			var declaredSize = response.Content.Headers.ContentLength ?? 0;
			if (declaredSize > MaxArchiveSize)
				throw new ServerUpdateSizeException($"The update package exceeds the maximum supported size of {MaxArchiveSize} bytes.");

			await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
			await using var target = new FileStream(destinationFile, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, true);
			var buffer = new byte[bufferSize];
			long total = 0;
			int read;
			while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
			{
				total += read;
				if (total > MaxArchiveSize)
					throw new ServerUpdateSizeException($"The update package exceeds the maximum supported size of {MaxArchiveSize} bytes.");
				await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
				progress?.Invoke(total, declaredSize);
			}
			cancellationToken.ThrowIfCancellationRequested();
		}

		/// <summary>
		/// Extracts a zip or 7z archive into <paramref name="destinationDirectory"/>, rejecting entries that
		/// escape the destination (zip-slip) or absolute/rooted paths, and skipping files matched by
		/// <paramref name="isExcluded"/> (relative, '/'-separated path). Extraction is capped at
		/// <see cref="MaxExtractedSize"/> total bytes. Windows update artifacts ship as .7z since the
		/// release pipeline switched formats; both containers carry identical guard semantics here.
		/// </summary>
		public static int ExtractZipSafely(string archivePath, string destinationDirectory, Func<string, bool> isExcluded = null)
		{
			if (LooksLikeSevenZip(archivePath))
				return ExtractSevenZipSafely(archivePath, destinationDirectory, isExcluded);

			var root = Path.GetFullPath(destinationDirectory);
			Directory.CreateDirectory(root);
			var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar.ToString()) ? root : root + Path.DirectorySeparatorChar;

			using var archive = ZipFile.OpenRead(archivePath);
			int extracted = 0;
			long totalBytes = 0;
			foreach (var entry in archive.Entries)
			{
				var fullEntryPath = entry.FullName ?? string.Empty;
				if (fullEntryPath.Length == 0) continue;

				var normalized = fullEntryPath.Replace('\\', '/').TrimStart('/');
				if (normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment == ".."))
					throw new ServerUpdateUnsafeArchiveException($"The update archive contains an unsafe entry path: {fullEntryPath}");
				if (normalized.Length > 0 && Path.IsPathRooted(normalized))
					throw new ServerUpdateUnsafeArchiveException($"The update archive contains an entry that escapes the destination directory: {fullEntryPath}");

				var targetPath = Path.GetFullPath(Path.Join(root, normalized));
				if (!targetPath.StartsWith(rootPrefix, PathComparison()))
					throw new ServerUpdateUnsafeArchiveException($"The update archive contains an entry that escapes the destination directory: {fullEntryPath}");

				var relativePath = MakeRelative(root, targetPath).Replace('\\', '/');
				if (isExcluded != null && isExcluded(relativePath))
					continue;

				if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || string.IsNullOrEmpty(entry.Name))
				{
					Directory.CreateDirectory(targetPath);
					continue;
				}

				var parentDirectory = Path.GetDirectoryName(targetPath);
				if (!string.IsNullOrEmpty(parentDirectory)) Directory.CreateDirectory(parentDirectory);

				totalBytes += entry.Length;
				if (totalBytes > MaxExtractedSize)
					throw new ServerUpdateSizeException($"The update archive exceeds the maximum supported extracted size of {MaxExtractedSize} bytes.");

				entry.ExtractToFile(targetPath, true);
				extracted++;
			}
			return extracted;
		}

		private static int ExtractSevenZipSafely(string archivePath, string destinationDirectory, Func<string, bool> isExcluded)
		{
			var root = Path.GetFullPath(destinationDirectory);
			Directory.CreateDirectory(root);
			var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar.ToString()) ? root : root + Path.DirectorySeparatorChar;

			using var stream = File.Open(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
			using var archive = SharpCompress.Archives.SevenZip.SevenZipArchive.OpenArchive(stream, new ReaderOptions { LeaveStreamOpen = false });
			int extracted = 0;
			long totalBytes = 0;
			var reader = archive.ExtractAllEntries();
			while (reader.MoveToNextEntry())
			{
				var fullEntryPath = reader.Entry.Key ?? string.Empty;
				if (fullEntryPath.Length == 0) continue;

				var normalized = fullEntryPath.Replace('\\', '/').TrimStart('/');
				if (normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment == ".."))
					throw new ServerUpdateUnsafeArchiveException($"The update archive contains an unsafe entry path: {fullEntryPath}");
				if (normalized.Length > 0 && Path.IsPathRooted(normalized))
					throw new ServerUpdateUnsafeArchiveException($"The update archive contains an entry that escapes the destination directory: {fullEntryPath}");

				var targetPath = Path.GetFullPath(Path.Join(root, normalized));
				if (!targetPath.StartsWith(rootPrefix, PathComparison()))
					throw new ServerUpdateUnsafeArchiveException($"The update archive contains an entry that escapes the destination directory: {fullEntryPath}");

				var relativePath = MakeRelative(root, targetPath).Replace('\\', '/');
				if (isExcluded != null && isExcluded(relativePath))
					continue;

				if (reader.Entry.IsDirectory)
				{
					Directory.CreateDirectory(targetPath);
					continue;
				}

				totalBytes += reader.Entry.Size;
				if (totalBytes > MaxExtractedSize)
					throw new ServerUpdateSizeException($"The update archive exceeds the maximum supported extracted size of {MaxExtractedSize} bytes.");

				reader.WriteEntryToDirectory(root, new ExtractionOptions { ExtractFullPath = true, Overwrite = true });
				extracted++;
			}
			return extracted;
		}

		private static StringComparison PathComparison() =>
			System.OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

		/// <summary>
		/// True when the file's leading bytes carry the 7z signature ("37 7A BC AF 27 1C"). Content sniffing
		/// keeps extraction correct even when a transport renamed the file (e.g. Enterprise spools pushed
		/// archives under a generic .zip name) or an old agent names downloads without extensions.
		/// </summary>
		private static bool LooksLikeSevenZip(string archivePath)
		{
			if (string.IsNullOrEmpty(archivePath))
				return false;
			try
			{
				var header = new byte[6];
				using var stream = File.OpenRead(archivePath);
				int read = 0;
				while (read < header.Length)
				{
					int got = stream.Read(header, read, header.Length - read);
					if (got <= 0) break;
					read += got;
				}
				return read == header.Length &&
					header[0] == 0x37 && header[1] == 0x7A && header[2] == 0xBC &&
					header[3] == 0xAF && header[4] == 0x27 && header[5] == 0x1C;
			}
			catch (IOException)
			{
				return false;
			}
		}

		public static string MakeRelative(string root, string path)
		{
			var fullRoot = EnsureTrailingSeparator(Path.GetFullPath(root));
			var fullPath = Path.GetFullPath(path);
			return fullPath.StartsWith(fullRoot, PathComparison())
				? fullPath.Substring(fullRoot.Length)
				: fullPath;
		}

		private static string EnsureTrailingSeparator(string path) =>
			path.EndsWith(Path.DirectorySeparatorChar.ToString()) ? path : path + Path.DirectorySeparatorChar;

		/// <summary>
		/// Update filter mirroring the installer's update semantics: local configuration, certificates,
		/// and setup payloads are never overwritten by a Server self-update.
		/// </summary>
		public static bool IsExcludedUpdatePath(string relativePath)
		{
			if (string.IsNullOrEmpty(relativePath)) return false;
			var normalized = relativePath.Replace('\\', '/');
			var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
			if (segments.Length == 0) return false;

			foreach (var segment in segments)
			{
				if (segment.StartsWith(".fusecp-update", StringComparison.OrdinalIgnoreCase))
					return true;
			}

			var fileName = segments[segments.Length - 1];
			if (fileName.Equals("Web.config", StringComparison.OrdinalIgnoreCase) ||
				fileName.Equals("WsePolicyCache.Config", StringComparison.OrdinalIgnoreCase) ||
				(fileName.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) &&
					fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) ||
				fileName.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))
				return true;

			// Setup payload folders are installation-time artifacts, never part of a server update.
			return string.Equals(segments[0], "Setup", StringComparison.OrdinalIgnoreCase);
		}
	}
}
