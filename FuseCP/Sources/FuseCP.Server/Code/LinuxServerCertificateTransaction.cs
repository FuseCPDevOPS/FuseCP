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
			journalPath = Path.Join(directory, "server-certificate-activation.json");
		}

		internal ServerCertificateActivationResult Activate(Guid identity, Guid operationId, ServerCertificateActivationRequest request) =>
			fence.ExecuteAfterFencedActivationForHelper(identity, operationId,
				requireFencedActivation => ActivateCore(identity, operationId, request, requireFencedActivation));

		internal ServerCertificateRollbackResult Rollback(
			Guid identity, Guid operationId, string expectedFingerprint, string expectedPreviousFingerprint = null,
			bool restoreActiveCertificate = false) =>
			fence.ExecuteRollbackForHelper(identity, operationId, (fenced, requireFencedActivation) =>
			{
				if (restoreActiveCertificate && expectedPreviousFingerprint == null)
					throw new InvalidOperationException("The previous certificate fingerprint is required for fenced rollback.");
				if (expectedPreviousFingerprint != null)
				{
					if (!fenced)
						throw new InvalidOperationException("The aborted activation must be fenced before it can be settled.");
					return SettleAbortedActivation(identity, operationId, expectedFingerprint, expectedPreviousFingerprint,
						restoreActiveCertificate);
				}
				if (fenced)
					throw new InvalidOperationException("A fenced operation cannot roll back a certificate.");
				return RollbackCore(identity, expectedFingerprint, requireFencedActivation);
			});

		internal ServerCertificateActivationStatus GetStatus(Guid identity) =>
			fence.ReadForHelper(identity, () => GetStatusCore(identity));

		private ServerCertificateActivationResult ActivateCore(
			Guid identity, Guid operationId, ServerCertificateActivationRequest request, Action<Guid> requireFencedActivation)
		{
			byte[] currentBytes = ReadPrivate(certificatePath, MaximumPfxBytes);
			try
			{
				using X509Certificate2 current = LoadPfx(currentBytes);
				string currentFingerprint = GetSha256Fingerprint(current);
				Journal previous = ReadJournal(identity);
				if (previous != null && previous.NewFingerprint != currentFingerprint)
					throw new InvalidOperationException("The active certificate does not match the retained activation; recover it before issuing another certificate.");
				if (previous != null)
					requireFencedActivation(previous.ActivationOperationId);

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
						Version = 2,
						HelperIdentity = identity,
						ActivationOperationId = operationId,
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

		private ServerCertificateRollbackResult RollbackCore(
			Guid identity, string expectedFingerprint, Action<Guid> requireFencedActivation)
		{
			string expected = NormalizeSha256(expectedFingerprint);
			Journal journal = ReadJournal(identity) ?? throw new InvalidOperationException("There is no retained Server certificate activation.");
			if (journal.NewFingerprint != expected)
				throw new CryptographicException("The requested rollback fingerprint does not match the retained activation.");
			requireFencedActivation(journal.ActivationOperationId);
			RestorePrevious(journal);
			DeleteJournal();
			return new ServerCertificateRollbackResult
			{
				RestoredCertificateFingerprint = journal.PreviousFingerprint,
				ReplacedCertificateFingerprint = journal.NewFingerprint
			};
		}

		private ServerCertificateRollbackResult SettleAbortedActivation(
			Guid identity, Guid operationId, string expectedFingerprint, string expectedPreviousFingerprint,
			bool restoreActiveCertificate)
		{
			string expected = NormalizeSha256(expectedFingerprint);
			string previous = NormalizeSha256(expectedPreviousFingerprint);
			if (expected == previous)
				throw new InvalidOperationException("The issued and previous certificate fingerprints must differ.");
			string active = ReadActiveFingerprint();
			Journal journal = ReadJournal(identity);
			if (journal != null &&
				(journal.ActivationOperationId != operationId || journal.PreviousFingerprint != previous ||
				 journal.NewFingerprint != expected))
				throw new InvalidOperationException("The retained activation does not match the fenced certificate operation.");
			if (active == expected && restoreActiveCertificate && journal != null)
				RestorePrevious(journal);
			else if (active == previous)
				probe(previous, false);
			else
				throw new InvalidOperationException("The previous Server certificate is not active or cannot be restored.");
			if (journal != null)
				DeleteJournal();
			return new ServerCertificateRollbackResult
			{
				RestoredCertificateFingerprint = previous,
				ReplacedCertificateFingerprint = expected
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

		internal void ValidatePersistedState() =>
			fence.ValidatePersistedState((identity, coordinationEnabled) =>
			{
				if (!Exists(journalPath))
					return;
				Journal journal = ReadJournal(identity ?? Guid.Empty);
				if ((journal.Version == 2) != coordinationEnabled)
					throw new InvalidDataException("The retained certificate journal and coordination state are incompatible.");
				string currentFingerprint = ReadActiveFingerprint();
				if (currentFingerprint != journal.PreviousFingerprint && currentFingerprint != journal.NewFingerprint)
					throw new InvalidDataException("The active certificate does not match the retained activation.");
			});

		private ServerCertificateActivationStatus GetStatusCore(Guid identity)
		{
			string current = ReadActiveFingerprint();
			Journal journal = ReadJournal(identity);
			if (journal != null && current != journal.PreviousFingerprint && current != journal.NewFingerprint)
				throw new InvalidOperationException("The active certificate does not match the retained activation.");
			bool retainedActivationIsActive = journal != null && current == journal.NewFingerprint;
			bool canRollback = retainedActivationIsActive && journal.ActivationOperationId != Guid.Empty;
			probe(current, retainedActivationIsActive);
			return new ServerCertificateActivationStatus
			{
				CurrentCertificateFingerprint = current,
				PreviousCertificateFingerprint = retainedActivationIsActive ? journal.PreviousFingerprint : null,
				CanRollback = canRollback,
				ActivationOperationId = journal?.ActivationOperationId ?? Guid.Empty,
				RetainedJournalVersion = journal?.Version ?? 0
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

		private Journal ReadJournal(Guid identity)
		{
			if (!Exists(journalPath))
				return null;
			byte[] bytes = ReadPrivate(journalPath, MaximumJournalBytes);
			try
			{
				Journal journal;
				try { journal = JsonSerializer.Deserialize<Journal>(bytes); }
				catch (JsonException ex) { throw new InvalidDataException("The Server certificate activation journal is invalid.", ex); }
				if (journal == null || !HasValidJournalIdentity(journal, identity) || !HasValidJournalPayload(journal))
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

		private static bool HasValidJournalIdentity(Journal journal, Guid identity) => journal.Version switch
		{
			1 => journal.HelperIdentity == Guid.Empty && journal.ActivationOperationId == Guid.Empty,
			2 => journal.HelperIdentity == identity && journal.ActivationOperationId != Guid.Empty,
			_ => false
		};

		private bool HasValidJournalPayload(Journal journal) =>
			journal.ServerUrl == serverUrl.AbsoluteUri &&
			journal.CertificateFile == Path.GetFileName(certificatePath) &&
			journal.PreviousPfx is { Length: > 0 and <= MaximumPfxBytes } &&
			journal.NewPfx is { Length: > 0 and <= MaximumPfxBytes };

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
			string temporary = Path.Join(directory, isCertificate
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
			public Guid HelperIdentity { get; set; }
			public Guid ActivationOperationId { get; set; }
			public string ServerUrl { get; set; }
			public string CertificateFile { get; set; }
			public string PreviousFingerprint { get; set; }
			public string NewFingerprint { get; set; }
			public byte[] PreviousPfx { get; set; }
			public byte[] NewPfx { get; set; }
		}
	}
}
