// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using FuseCP.Providers.OS;
using static FuseCP.Server.LinuxServerFileSecurity;
using static FuseCP.Server.ServerCertificateActivationValidation;

namespace FuseCP.Server
{
	[SupportedOSPlatform("linux")]
	internal sealed class LinuxServerCertificateTransaction
	{
		private const int MaximumPfxBytes = 4 * 1024 * 1024;
		private const int MaximumJournalBytes = 12 * 1024 * 1024;
		private readonly string directory;
		private readonly string certificatePath;
		private readonly string journalPath;
		private readonly string password;
		private readonly Uri serverUrl;
		private readonly LinuxServerCertificateOperationFence fence;
		private readonly Action<string, bool> probe;

		internal LinuxServerCertificateTransaction(
			string directory, string certificatePath, string password, Uri serverUrl,
			Action<string, bool> probe = null)
		{
			ArgumentException.ThrowIfNullOrWhiteSpace(directory);
			ArgumentException.ThrowIfNullOrWhiteSpace(certificatePath);
			ArgumentException.ThrowIfNullOrEmpty(password);
			ArgumentNullException.ThrowIfNull(serverUrl);
			if (!Path.IsPathFullyQualified(directory) || Path.GetFullPath(directory) != directory ||
				!Path.IsPathFullyQualified(certificatePath) || Path.GetFullPath(certificatePath) != certificatePath ||
				Path.GetDirectoryName(certificatePath) != directory ||
				Path.GetFileName(certificatePath).StartsWith("server-certificate-", StringComparison.Ordinal))
				throw new InvalidOperationException("The Server PFX must be a direct child of the private configuration directory.");
			if (!serverUrl.IsAbsoluteUri || serverUrl.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(serverUrl.UserInfo))
				throw new InvalidDataException("An absolute HTTPS Server URL without user information is required.");
			this.directory = directory;
			this.certificatePath = certificatePath;
			this.password = password;
			this.serverUrl = serverUrl;
			fence = new LinuxServerCertificateOperationFence(directory);
			this.probe = probe ?? ProbeEndpoint;
			journalPath = Path.Combine(directory, "server-certificate-activation.json");
		}

		internal ServerCertificateActivationResult Activate(Guid identity, Guid operationId, ServerCertificateActivationRequest request) =>
			fence.ExecuteForHelper(identity, operationId, () => ActivateCore(request));

		internal ServerCertificateRollbackResult Rollback(Guid identity, Guid operationId, string expectedFingerprint) =>
			fence.ExecuteForHelper(identity, operationId, () => RollbackCore(expectedFingerprint));

		internal ServerCertificateActivationStatus GetStatus(Guid identity) =>
			fence.ReadForHelper(identity, GetStatusCore);

		private ServerCertificateActivationResult ActivateCore(ServerCertificateActivationRequest request)
		{
			byte[] currentBytes = ReadPrivate(certificatePath, MaximumPfxBytes);
			try
			{
				using X509Certificate2 current = LoadPfx(currentBytes);
				string currentFingerprint = GetSha256Fingerprint(current);
				Journal previous = ReadJournal();
				if (previous != null && previous.NewFingerprint != currentFingerprint)
					throw new InvalidOperationException("The active certificate does not match the retained activation; recover it before issuing another certificate.");

				using X509Certificate2 next = LinuxServerCertificateActivation.Prepare(directory, serverUrl, request, current);
				string nextFingerprint = GetSha256Fingerprint(next);
				if (nextFingerprint == currentFingerprint)
					throw new InvalidOperationException("The issued certificate is already active.");
				byte[] nextBytes = next.Export(X509ContentType.Pkcs12, password);
				try
				{
					if (nextBytes.Length > MaximumPfxBytes)
						throw new InvalidDataException("The issued Server PFX exceeds the permitted size.");
					var journal = new Journal
					{
						Version = 1,
						ServerUrl = serverUrl.AbsoluteUri,
						CertificateFile = Path.GetFileName(certificatePath),
						PreviousFingerprint = currentFingerprint,
						NewFingerprint = nextFingerprint,
						PreviousPfx = currentBytes,
						NewPfx = nextBytes
					};
					WriteJournal(journal);
					try
					{
						WriteAtomic(certificatePath, nextBytes, currentFingerprint);
						probe(nextFingerprint, true);
					}
					catch (Exception activationException) when (!IsFatal(activationException))
					{
						try
						{
							RestorePrevious(journal);
							DeleteJournal();
						}
						catch (Exception rollbackException) when (!IsFatal(rollbackException))
						{
							throw new AggregateException("Certificate activation failed and the previous certificate could not be restored.",
								activationException, rollbackException);
						}
						throw new InvalidOperationException("Certificate activation failed; the previous certificate was restored.", activationException);
					}
					return new ServerCertificateActivationResult
					{
						CertificateFingerprint = nextFingerprint,
						PreviousCertificateFingerprint = currentFingerprint
					};
				}
				finally { CryptographicOperations.ZeroMemory(nextBytes); }
			}
			finally { CryptographicOperations.ZeroMemory(currentBytes); }
		}

		private ServerCertificateRollbackResult RollbackCore(string expectedFingerprint)
		{
			string expected = NormalizeSha256(expectedFingerprint);
			Journal journal = ReadJournal() ?? throw new InvalidOperationException("There is no retained Server certificate activation.");
			if (journal.NewFingerprint != expected)
				throw new CryptographicException("The requested rollback fingerprint does not match the retained activation.");
			RestorePrevious(journal);
			DeleteJournal();
			return new ServerCertificateRollbackResult
			{
				RestoredCertificateFingerprint = journal.PreviousFingerprint,
				ReplacedCertificateFingerprint = journal.NewFingerprint
			};
		}

		private void RestorePrevious(Journal journal)
		{
			string current = ReadActiveFingerprint();
			if (current != journal.PreviousFingerprint && current != journal.NewFingerprint)
				throw new InvalidOperationException("The active certificate matches neither the retained previous nor issued certificate.");
			if (current == journal.PreviousFingerprint)
			{
				probe(journal.PreviousFingerprint, false);
				return;
			}
			try
			{
				WriteAtomic(certificatePath, journal.PreviousPfx, journal.NewFingerprint);
				probe(journal.PreviousFingerprint, false);
			}
			catch (Exception rollbackException) when (!IsFatal(rollbackException))
			{
				try
				{
					current = ReadActiveFingerprint();
					if (current == journal.PreviousFingerprint)
						WriteAtomic(certificatePath, journal.NewPfx, journal.PreviousFingerprint);
					else if (current != journal.NewFingerprint)
						throw new InvalidOperationException("The active certificate changed during rollback.");
					probe(journal.NewFingerprint, true);
				}
				catch (Exception restoreException) when (!IsFatal(restoreException))
				{
					throw new AggregateException("Certificate rollback failed and the issued certificate could not be restored.",
						rollbackException, restoreException);
				}
				throw new InvalidOperationException("Certificate rollback failed; the issued certificate was restored.", rollbackException);
			}
		}

		private ServerCertificateActivationStatus GetStatusCore()
		{
			string current = ReadActiveFingerprint();
			Journal journal = ReadJournal();
			if (journal != null && current != journal.PreviousFingerprint && current != journal.NewFingerprint)
				throw new InvalidOperationException("The active certificate does not match the retained activation.");
			bool canRollback = journal != null && current == journal.NewFingerprint;
			probe(current, canRollback);
			return new ServerCertificateActivationStatus
			{
				CurrentCertificateFingerprint = current,
				PreviousCertificateFingerprint = canRollback ? journal.PreviousFingerprint : null,
				CanRollback = canRollback
			};
		}

		private string ReadActiveFingerprint()
		{
			byte[] bytes = ReadPrivate(certificatePath, MaximumPfxBytes);
			try
			{
				using X509Certificate2 certificate = LoadPfx(bytes);
				return GetSha256Fingerprint(certificate);
			}
			finally { CryptographicOperations.ZeroMemory(bytes); }
		}

		private X509Certificate2 LoadPfx(byte[] bytes)
		{
			X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(bytes, password);
			if (!certificate.HasPrivateKey)
			{
				certificate.Dispose();
				throw new CryptographicException("The retained Server certificate has no private key.");
			}
			return certificate;
		}

		private Journal ReadJournal()
		{
			if (!Exists(journalPath))
				return null;
			byte[] bytes = ReadPrivate(journalPath, MaximumJournalBytes);
			try
			{
				Journal journal;
				try { journal = JsonSerializer.Deserialize<Journal>(bytes); }
				catch (JsonException ex) { throw new InvalidDataException("The Server certificate activation journal is invalid.", ex); }
				if (journal == null || journal.Version != 1 || journal.ServerUrl != serverUrl.AbsoluteUri ||
					journal.CertificateFile != Path.GetFileName(certificatePath) ||
					journal.PreviousPfx == null || journal.PreviousPfx.Length == 0 || journal.PreviousPfx.Length > MaximumPfxBytes ||
					journal.NewPfx == null || journal.NewPfx.Length == 0 || journal.NewPfx.Length > MaximumPfxBytes)
					throw new InvalidDataException("The Server certificate activation journal is incomplete.");
				using X509Certificate2 previous = LoadPfx(journal.PreviousPfx);
				using X509Certificate2 next = LoadPfx(journal.NewPfx);
				if (journal.PreviousFingerprint != GetSha256Fingerprint(previous) ||
					journal.NewFingerprint != GetSha256Fingerprint(next) ||
					journal.PreviousFingerprint == journal.NewFingerprint)
					throw new InvalidDataException("The retained Server certificate fingerprints are inconsistent.");
				return journal;
			}
			finally { CryptographicOperations.ZeroMemory(bytes); }
		}

		private void WriteJournal(Journal journal)
		{
			byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(journal);
			try
			{
				if (bytes.Length > MaximumJournalBytes)
					throw new InvalidDataException("The Server certificate activation journal exceeds the permitted size.");
				WriteAtomic(journalPath, bytes);
			}
			finally { CryptographicOperations.ZeroMemory(bytes); }
		}

		private void DeleteJournal()
		{
			ValidatePrivateFile(journalPath);
			File.Delete(journalPath);
			FlushDirectory(directory);
		}

		private static byte[] ReadPrivate(string path, int maximum)
		{
			ValidatePrivateFile(path);
			using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			if (file.Length < 1 || file.Length > maximum)
				throw new InvalidDataException("The Server certificate file has an invalid size.");
			byte[] bytes = new byte[checked((int)file.Length)];
			file.ReadExactly(bytes);
			return bytes;
		}

		private void WriteAtomic(string path, byte[] bytes, string expectedActiveFingerprint = null)
		{
			bool isCertificate = path == certificatePath;
			string temporary = Path.Combine(directory, isCertificate
				? "server-certificate-activation.pfx.tmp"
				: "server-certificate-activation.json.tmp");
			if (Exists(temporary))
			{
				ValidatePrivateFile(temporary);
				File.Delete(temporary);
				FlushDirectory(directory);
			}
			if (isCertificate || Exists(path))
				ValidatePrivateFile(path);
			using (var file = new FileStream(temporary, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				Share = FileShare.None,
				UnixCreateMode = System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite
			}))
			{
				file.Write(bytes);
				file.Flush(flushToDisk: true);
			}
			if (isCertificate && ReadActiveFingerprint() != expectedActiveFingerprint)
				throw new InvalidOperationException("The active certificate changed during the operation.");
			File.Move(temporary, path, overwrite: true);
			FlushDirectory(directory);
		}

		private void ProbeEndpoint(string fingerprint, bool requireHostname)
		{
			Uri url = new($"{serverUrl.GetLeftPart(UriPartial.Authority).TrimEnd('/')}/AutoDiscovery?wsdl");
			Exception last = null;
			for (int attempt = 0; attempt < 5; attempt++)
			{
				try
				{
					using var handler = new HttpClientHandler
					{
						AllowAutoRedirect = false,
						UseProxy = false,
						ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
							certificate != null && GetSha256Fingerprint(certificate) == fingerprint &&
							(!requireHostname || certificate.MatchesHostname(serverUrl.IdnHost.Trim('[', ']'),
								allowWildcards: false, allowCommonName: false))
					};
					using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
					using HttpResponseMessage response = client.GetAsync(url).GetAwaiter().GetResult();
					string content = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
					if (!response.IsSuccessStatusCode || !content.Contains("definitions", StringComparison.OrdinalIgnoreCase))
						throw new HttpRequestException("The Server endpoint did not return a WSDL document.");
					return;
				}
				catch (Exception ex) when (!IsFatal(ex))
				{
					last = ex;
					if (attempt < 4)
						Thread.Sleep(500);
				}
			}
			throw new InvalidOperationException("The FuseCP Server HTTPS endpoint did not pass certificate and WSDL verification.", last);
		}

		private static bool IsFatal(Exception exception) =>
			exception is OutOfMemoryException or StackOverflowException or AccessViolationException;

		private sealed class Journal
		{
			public int Version { get; set; }
			public string ServerUrl { get; set; }
			public string CertificateFile { get; set; }
			public string PreviousFingerprint { get; set; }
			public string NewFingerprint { get; set; }
			public byte[] PreviousPfx { get; set; }
			public byte[] NewPfx { get; set; }
		}
	}
}
