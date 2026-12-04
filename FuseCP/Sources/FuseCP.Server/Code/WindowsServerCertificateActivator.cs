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
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.Providers.OS;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

#nullable disable

namespace FuseCP.Server
{
	[SupportedOSPlatform("windows")]
	public static class WindowsServerCertificateActivator
	{
		public const string ServiceName = "FuseCP.ServerCertificateActivator";
		private const int MaximumMessageBytes = 128 * 1024;
		private const int ConnectionTimeoutMilliseconds = 5000;
		private const string JournalSubKey = @"SOFTWARE\FuseCP\ServerCertificateActivation";
		private const string JournalValueName = "PreviousBinding";
		private static readonly Lazy<WindowsServerCertificateOperationFence> OperationFence =
			new(() => new WindowsServerCertificateOperationFence(Registry.LocalMachine, JournalSubKey + @"\OperationFences"));

		public static void RunAsService(string[] args)
		{
			if (!System.OperatingSystem.IsWindows())
				throw new PlatformNotSupportedException("The Server certificate activation helper can only run on Windows.");

			string serverSidValue = GetArgumentValue(args, "--server-sid");
			var serverSid = new SecurityIdentifier(serverSidValue);
			using IHost host = Host.CreateDefaultBuilder(Array.Empty<string>())
				.UseContentRoot(Path.GetDirectoryName(typeof(WindowsServerCertificateActivator).Assembly.Location))
				.UseWindowsService(options => options.ServiceName = ServiceName)
				.ConfigureServices(services =>
				{
					services.AddSingleton(serverSid);
					services.AddHostedService<WindowsServerCertificateActivatorWorker>();
				})
				.Build();
			host.Run();
		}

		private static string GetArgumentValue(string[] args, string name)
		{
			for (int index = 0; index < args.Length - 1; index++)
			{
				if (string.Equals(args[index], name, StringComparison.OrdinalIgnoreCase))
					return args[index + 1];
			}

			throw new ArgumentException($"The required '{name}' service argument is missing.");
		}

		private static ServerCertificateActivationPipeResponse HandleRequest(
			ServerCertificateActivationPipeRequest request) =>
			HandleRequest(request, OperationFence.Value);

		internal static ServerCertificateActivationPipeResponse HandleRequest(
			ServerCertificateActivationPipeRequest request, WindowsServerCertificateOperationFence operationFence)
		{
			if (request == null)
				throw new InvalidDataException("The Server certificate activation request was empty.");
			ArgumentNullException.ThrowIfNull(operationFence);
			if (!Uri.TryCreate(request.ServerUrl ?? request.Activation?.ServerUrl, UriKind.Absolute, out Uri serverUrl))
				throw new InvalidDataException("The Server certificate activation request has an invalid URL.");
			ValidateServerUrl(serverUrl);

			return request.Operation?.ToLowerInvariant() switch
			{
				"activate" => operationFence.ExecuteLegacy(() => Activate(request.Activation, serverUrl)),
				"activate-fenced" => Acknowledge(
					operationFence.Execute(request.OperationId, () => Activate(request.Activation, serverUrl)),
					"activate-fenced", request.OperationId),
				"status" => GetStatus(serverUrl),
				"rollback" => operationFence.ExecuteLegacy(() => Rollback(serverUrl, request.ExpectedCertificateFingerprint)),
				"rollback-fenced" => Acknowledge(
					operationFence.Execute(request.OperationId, () => Rollback(serverUrl, request.ExpectedCertificateFingerprint)),
					"rollback-fenced", request.OperationId),
				"enable-coordination" => EnableCoordination(operationFence),
				"fence" => FenceOperation(operationFence, request.OperationId),
				"prepare-helper-identity" => PrepareHelperIdentity(operationFence, request.OperationId),
				"enable-coordination-identified" => EnableIdentifiedCoordination(operationFence, request.HelperIdentity, request.OperationId),
				"activate-identified" => AcknowledgeIdentified(
					operationFence.ExecuteForHelper(request.HelperIdentity, request.OperationId,
						() => Activate(request.Activation, serverUrl)),
					"activate-identified", request.OperationId, request.HelperIdentity),
				"rollback-identified" => AcknowledgeIdentified(
					operationFence.ExecuteForHelper(request.HelperIdentity, request.OperationId,
						() => Rollback(serverUrl, request.ExpectedCertificateFingerprint)),
					"rollback-identified", request.OperationId, request.HelperIdentity),
				"fence-identified" => FenceIdentified(operationFence, request.HelperIdentity, request.OperationId),
				"status-identified" => GetIdentifiedStatus(operationFence, request.HelperIdentity, request.OperationId, serverUrl),
				_ => throw new InvalidDataException("The Server certificate activation operation is not supported.")
			};
		}

		private static ServerCertificateActivationPipeResponse PrepareHelperIdentity(
			WindowsServerCertificateOperationFence operationFence, Guid operationId)
		{
			ValidateIdentifiedOperationId(operationId);
			Guid identity = operationFence.PrepareIdentity();
			return AcknowledgeIdentified(new ServerCertificateActivationPipeResponse(),
				"prepare-helper-identity", operationId, identity);
		}

		private static ServerCertificateActivationPipeResponse EnableIdentifiedCoordination(
			WindowsServerCertificateOperationFence operationFence, Guid identity, Guid operationId)
		{
			ValidateIdentifiedOperationId(operationId);
			operationFence.EnableWithIdentity(identity);
			return AcknowledgeIdentified(new ServerCertificateActivationPipeResponse(),
				"enable-coordination-identified", operationId, identity);
		}

		private static ServerCertificateActivationPipeResponse FenceIdentified(
			WindowsServerCertificateOperationFence operationFence, Guid identity, Guid operationId)
		{
			operationFence.FenceForHelper(identity, operationId);
			return AcknowledgeIdentified(new ServerCertificateActivationPipeResponse(), "fence-identified", operationId, identity);
		}

		private static ServerCertificateActivationPipeResponse GetIdentifiedStatus(
			WindowsServerCertificateOperationFence operationFence, Guid identity, Guid operationId, Uri serverUrl)
		{
			ValidateIdentifiedOperationId(operationId);
			return AcknowledgeIdentified(
				operationFence.ReadForHelper(identity, () => GetStatus(serverUrl)),
				"status-identified", operationId, identity);
		}

		private static void ValidateIdentifiedOperationId(Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new InvalidDataException("A certificate operation identifier is required.");
		}

		private static ServerCertificateActivationPipeResponse AcknowledgeIdentified(
			ServerCertificateActivationPipeResponse response, string operation, Guid operationId, Guid identity)
		{
			response.HelperIdentity = identity;
			return Acknowledge(response, operation, operationId);
		}

		private static ServerCertificateActivationPipeResponse EnableCoordination(WindowsServerCertificateOperationFence operationFence)
		{
			operationFence.Enable();
			return Acknowledge(new ServerCertificateActivationPipeResponse(), "enable-coordination", Guid.Empty);
		}

		private static ServerCertificateActivationPipeResponse FenceOperation(
			WindowsServerCertificateOperationFence operationFence, Guid operationId)
		{
			operationFence.Fence(operationId);
			return Acknowledge(new ServerCertificateActivationPipeResponse(), "fence", operationId);
		}

		private static ServerCertificateActivationPipeResponse Acknowledge(
			ServerCertificateActivationPipeResponse response, string operation, Guid operationId)
		{
			response.AcknowledgedOperation = operation;
			response.AcknowledgedOperationId = operationId;
			return response;
		}

		private static ServerCertificateActivationPipeResponse Activate(
			ServerCertificateActivationRequest request,
			Uri serverUrl)
		{
			ValidateActivationRequest(request, serverUrl);
			using X509Certificate2 authority = X509CertificateLoader.LoadCertificate(request.AuthorityCertificate);
			using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(request.Certificate);
			ValidateCertificates(request, serverUrl, authority, certificate);

			using CngKey key = CngKey.Open(
				ServerCertificatePrivateKeyNames.GetName(request.KeyId),
				CngProvider.MicrosoftSoftwareKeyStorageProvider,
				CngKeyOpenOptions.MachineKey);
			if (!IsSupportedServerKeyAlgorithm(key.Algorithm))
				throw new CryptographicException("The Server certificate private key is not ECDSA P-256 or P-384.");

			using var keyAlgorithm = new ECDsaCng(key);
			using ECDsa certificatePublicKey = certificate.GetECDsaPublicKey()
				?? throw new CryptographicException("The issued Server certificate does not contain an ECDSA public key.");
			if (!PublicKeysMatch(keyAlgorithm, certificatePublicKey))
				throw new CryptographicException("The issued Server certificate does not match the retained Server private key.");

			using X509Certificate2 certificateWithPrivateKey = certificate.CopyWithPrivateKey(keyAlgorithm);

			var bindingManager = new WindowsServerCertificateBindingManager();
			WindowsServerCertificateBindingSnapshot previous = bindingManager.GetBinding(serverUrl);
			if (previous.CertificateHash == null || previous.CertificateHash.Length != 20 ||
				string.IsNullOrWhiteSpace(previous.CertificateStoreName))
				throw new InvalidOperationException("The current FuseCP Server HTTPS binding has no recoverable certificate.");

			using X509Certificate2 previousCertificate = FindCertificate(
				previous.CertificateStoreName,
				previous.CertificateHash);
			if (!previousCertificate.HasPrivateKey)
				throw new CryptographicException("The active IIS certificate does not have a recoverable private key.");
			string previousFingerprint = GetSha256Fingerprint(previousCertificate);
			string expectedPreviousFingerprint = NormalizeSha256(request.ExpectedPreviousCertificateFingerprint);
			if (!string.Equals(previousFingerprint, expectedPreviousFingerprint, StringComparison.Ordinal))
				throw new CryptographicException("The active IIS certificate does not match the Server's currently pinned certificate.");

			EnsureCertificateInstalled(certificateWithPrivateKey);

			byte[] newHash = certificate.GetCertHash(HashAlgorithmName.SHA1);
			string newFingerprint = GetSha256Fingerprint(certificate);
			ActivationJournal journal = ReadJournal();
			if (HashesEqual(previous.CertificateHash, newHash))
			{
				if (journal == null ||
					!string.Equals(journal.NewFingerprint, newFingerprint, StringComparison.Ordinal) ||
					!JournalMatchesBinding(journal, previous))
					throw new InvalidOperationException("The issued certificate is already bound, but no verified rollback record exists.");

				try
				{
					ProbeEndpoint(serverUrl, newFingerprint, requireHostname: true);
					return new ServerCertificateActivationPipeResponse
					{
						CertificateFingerprint = newFingerprint,
						PreviousCertificateFingerprint = journal.PreviousFingerprint
					};
				}
				catch (Exception probeException) when (!IsFatal(probeException))
				{
					RollbackAfterFailure(serverUrl, bindingManager, journal, newHash, probeException);
					throw;
				}
			}

			SaveJournal(new ActivationJournal
			{
				SiteName = previous.SiteName,
				BindingInformation = previous.BindingInformation,
				PreviousHash = Convert.ToBase64String(previous.CertificateHash),
				PreviousStoreName = previous.CertificateStoreName,
				PreviousFingerprint = previousFingerprint,
				NewHash = Convert.ToBase64String(newHash),
				NewStoreName = StoreName.My.ToString(),
				NewFingerprint = newFingerprint
			});

			try
			{
				bindingManager.SetCertificate(
					serverUrl,
					previous.SiteName,
					previous.BindingInformation,
					previous.CertificateHash,
					previous.CertificateStoreName,
					newHash,
					StoreName.My.ToString());
				ProbeEndpoint(serverUrl, newFingerprint, requireHostname: true);
				return new ServerCertificateActivationPipeResponse
				{
					CertificateFingerprint = newFingerprint,
					PreviousCertificateFingerprint = previousFingerprint
				};
			}
			catch (Exception activationException) when (!IsFatal(activationException))
			{
				RollbackAfterFailure(serverUrl, bindingManager, ReadJournal(), newHash, activationException);
				throw;
			}
		}

		internal static bool IsSupportedServerKeyAlgorithm(CngAlgorithm algorithm)
		{
			return string.Equals(algorithm?.Algorithm, CngAlgorithm.ECDsaP256.Algorithm, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(algorithm?.Algorithm, CngAlgorithm.ECDsaP384.Algorithm, StringComparison.OrdinalIgnoreCase);
		}

		private static ServerCertificateActivationPipeResponse GetStatus(Uri serverUrl)
		{
			var bindingManager = new WindowsServerCertificateBindingManager();
			WindowsServerCertificateBindingSnapshot binding = bindingManager.GetBinding(serverUrl);
			if (binding.CertificateHash == null || string.IsNullOrWhiteSpace(binding.CertificateStoreName))
				throw new InvalidOperationException("The FuseCP Server HTTPS binding has no certificate.");

			using X509Certificate2 certificate = FindCertificate(binding.CertificateStoreName, binding.CertificateHash);
			string fingerprint = GetSha256Fingerprint(certificate);
			ActivationJournal journal = ReadJournal();
			bool canRollback = journal != null &&
				string.Equals(journal.NewFingerprint, fingerprint, StringComparison.Ordinal) &&
				JournalMatchesBinding(journal, binding);
			return new ServerCertificateActivationPipeResponse
			{
				CertificateFingerprint = fingerprint,
				PreviousCertificateFingerprint = canRollback ? journal.PreviousFingerprint : null,
				CanRollback = canRollback
			};
		}

		private static ServerCertificateActivationPipeResponse Rollback(Uri serverUrl, string expectedFingerprint)
		{
			string expected = NormalizeSha256(expectedFingerprint);
			ActivationJournal journal = ReadJournal()
				?? throw new InvalidOperationException("There is no retained Server certificate binding to roll back.");
			if (!string.Equals(journal.NewFingerprint, expected, StringComparison.Ordinal))
				throw new CryptographicException("The requested rollback fingerprint does not match the retained activation.");

			var bindingManager = new WindowsServerCertificateBindingManager();
			WindowsServerCertificateBindingSnapshot current = bindingManager.GetBinding(serverUrl);
			if (!JournalMatchesBinding(journal, current))
				throw new InvalidOperationException("The active IIS binding does not match the retained certificate activation.");

			byte[] oldHash = Convert.FromBase64String(journal.PreviousHash);
			byte[] newHash = Convert.FromBase64String(journal.NewHash);
			if (HashesEqual(current.CertificateHash, oldHash))
			{
				DeleteJournal();
				return new ServerCertificateActivationPipeResponse
				{
					CertificateFingerprint = journal.NewFingerprint,
					PreviousCertificateFingerprint = journal.PreviousFingerprint
				};
			}
			if (!HashesEqual(current.CertificateHash, newHash))
				throw new InvalidOperationException("The active IIS certificate differs from the retained activation.");

			ApplyRollback(serverUrl, bindingManager, journal, current, oldHash, newHash);
			DeleteJournal();
			return new ServerCertificateActivationPipeResponse
			{
				CertificateFingerprint = journal.NewFingerprint,
				PreviousCertificateFingerprint = journal.PreviousFingerprint
			};
		}

		private static void ApplyRollback(
			Uri serverUrl,
			WindowsServerCertificateBindingManager bindingManager,
			ActivationJournal journal,
			WindowsServerCertificateBindingSnapshot current,
			byte[] oldHash,
			byte[] newHash)
		{
			using X509Certificate2 oldCertificate = FindCertificate(journal.PreviousStoreName, oldHash);
			using X509Certificate2 newCertificate = FindCertificate(journal.NewStoreName, newHash);
			try
			{
				bindingManager.SetCertificate(
					serverUrl,
					current.SiteName,
					current.BindingInformation,
					newHash,
					journal.NewStoreName,
					oldHash,
					journal.PreviousStoreName);
				ProbeEndpoint(serverUrl, journal.PreviousFingerprint, requireHostname: false);
			}
			catch (Exception rollbackException) when (!IsFatal(rollbackException))
			{
				try
				{
					WindowsServerCertificateBindingSnapshot rolledBack = bindingManager.GetBinding(serverUrl);
					if (HashesEqual(rolledBack.CertificateHash, oldHash))
					{
						bindingManager.SetCertificate(
							serverUrl,
							current.SiteName,
							current.BindingInformation,
							oldHash,
							journal.PreviousStoreName,
							newHash,
							journal.NewStoreName);
					}

					ProbeEndpoint(serverUrl, journal.NewFingerprint, requireHostname: true);
				}
				catch (Exception restoreException) when (!IsFatal(restoreException))
				{
					throw new AggregateException(
						"Certificate rollback failed and restoring the issued certificate also failed.",
						rollbackException,
						restoreException);
				}

				throw new InvalidOperationException(
					"Certificate rollback failed; the issued certificate binding was restored.",
					rollbackException);
			}
		}

		private static void RollbackAfterFailure(
			Uri serverUrl,
			WindowsServerCertificateBindingManager bindingManager,
			ActivationJournal journal,
			byte[] newHash,
			Exception activationException)
		{
			if (journal == null)
				throw new AggregateException(
					"Certificate activation failed and its previous binding could not be recovered.",
					activationException);

			try
			{
				WindowsServerCertificateBindingSnapshot current = bindingManager.GetBinding(serverUrl);
				byte[] oldHash = Convert.FromBase64String(journal.PreviousHash);
				if (HashesEqual(current.CertificateHash, newHash))
					ApplyRollback(serverUrl, bindingManager, journal, current, oldHash, newHash);
				else if (!HashesEqual(current.CertificateHash, oldHash))
					throw new InvalidOperationException("The current IIS binding matches neither the issued nor the previous certificate.");

				DeleteJournal();
			}
			catch (Exception rollbackException) when (!IsFatal(rollbackException))
			{
				throw new AggregateException(
					"Certificate activation failed and the previous IIS binding could not be restored.",
					activationException,
					rollbackException);
			}

			throw new InvalidOperationException(
				"The issued certificate did not pass the local HTTPS verification; the previous IIS binding was restored.",
				activationException);
		}

		private static void ValidateActivationRequest(ServerCertificateActivationRequest request, Uri serverUrl)
		{
			if (request == null ||
				request.KeyId == Guid.Empty ||
				request.Certificate == null ||
				request.Certificate.Length == 0 ||
				request.Certificate.Length > 32 * 1024 ||
				request.AuthorityCertificate == null ||
				request.AuthorityCertificate.Length == 0 ||
				request.AuthorityCertificate.Length > 32 * 1024 ||
				string.IsNullOrWhiteSpace(request.CertificateFingerprint) ||
				string.IsNullOrWhiteSpace(request.ExpectedPreviousCertificateFingerprint))
				throw new InvalidDataException("The Server certificate activation request is incomplete.");

			if (!Uri.TryCreate(request.ServerUrl, UriKind.Absolute, out Uri requestUrl) ||
				!string.Equals(requestUrl.AbsoluteUri, serverUrl.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
				throw new InvalidDataException("The Server certificate activation URL is inconsistent.");
		}

		private static void ValidateCertificates(
			ServerCertificateActivationRequest request,
			Uri serverUrl,
			X509Certificate2 authority,
			X509Certificate2 certificate)
		{
			if (!string.Equals(
					NormalizeThumbprint(authority.Thumbprint),
					NormalizeThumbprint(request.AuthorityThumbprint),
					StringComparison.Ordinal))
				throw new CryptographicException("The supplied certificate authority does not match the recorded authority fingerprint.");

			if (!string.Equals(
					GetSha256Fingerprint(certificate),
					NormalizeSha256(request.CertificateFingerprint),
					StringComparison.Ordinal))
				throw new CryptographicException("The issued certificate does not match its recorded SHA-256 fingerprint.");

			if (certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow ||
				certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow ||
				!certificate.MatchesHostname(serverUrl.IdnHost.Trim('[', ']'), allowWildcards: false, allowCommonName: false))
				throw new CryptographicException("The issued certificate is expired, not yet valid, or does not match the Server URL.");

			X509BasicConstraintsExtension constraints = certificate.Extensions
				.OfType<X509BasicConstraintsExtension>()
				.SingleOrDefault();
			if (constraints == null || constraints.CertificateAuthority)
				throw new CryptographicException("The issued Server certificate must be an end-entity certificate.");

			X509EnhancedKeyUsageExtension enhancedKeyUsage = certificate.Extensions
				.OfType<X509EnhancedKeyUsageExtension>()
				.SingleOrDefault();
			if (enhancedKeyUsage == null ||
				!enhancedKeyUsage.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1"))
				throw new CryptographicException("The issued Server certificate is missing the TLS server-authentication usage.");

			X509BasicConstraintsExtension authorityConstraints = authority.Extensions
				.OfType<X509BasicConstraintsExtension>()
				.SingleOrDefault();
			if (authorityConstraints == null || !authorityConstraints.CertificateAuthority)
				throw new CryptographicException("The supplied certificate authority is not marked as a CA.");

			using var chain = new X509Chain();
			chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
			chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
			chain.ChainPolicy.CustomTrustStore.Add(authority);
			if (!chain.Build(certificate))
				throw new CryptographicException("The issued Server certificate does not chain to the recorded certificate authority.");
		}

		private static bool PublicKeysMatch(ECDsa first, ECDsa second)
		{
			ECParameters firstParameters = first.ExportParameters(includePrivateParameters: false);
			ECParameters secondParameters = second.ExportParameters(includePrivateParameters: false);
			return firstParameters.Q.X.AsSpan().SequenceEqual(secondParameters.Q.X) &&
				firstParameters.Q.Y.AsSpan().SequenceEqual(secondParameters.Q.Y);
		}

		private static void EnsureCertificateInstalled(X509Certificate2 certificateWithPrivateKey)
		{
			using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
			store.Open(OpenFlags.ReadWrite);
			X509Certificate2Collection existing = store.Certificates.Find(
				X509FindType.FindByThumbprint,
				certificateWithPrivateKey.Thumbprint,
				validOnly: false);
			if (existing.Count > 0)
			{
				using X509Certificate2 installed = existing[0];
				if (!installed.HasPrivateKey)
					throw new CryptographicException("The issued certificate already exists in the machine store without its Server private key.");
				return;
			}

			store.Add(certificateWithPrivateKey);
		}

		private static X509Certificate2 FindCertificate(string storeName, byte[] certificateHash)
		{
			if (string.IsNullOrWhiteSpace(storeName) || certificateHash == null || certificateHash.Length != 20)
				throw new InvalidDataException("The retained IIS certificate store information is invalid.");

			using var store = new X509Store(storeName, StoreLocation.LocalMachine);
			store.Open(OpenFlags.ReadOnly);
			foreach (X509Certificate2 certificate in store.Certificates)
			{
				if (CryptographicOperations.FixedTimeEquals(
					certificate.GetCertHash(HashAlgorithmName.SHA1),
					certificateHash))
					return new X509Certificate2(certificate);
			}

			throw new CryptographicException($"The IIS certificate with SHA-1 hash {Convert.ToHexString(certificateHash)} was not found in the LocalMachine\\{storeName} store.");
		}

		private static void ProbeEndpoint(Uri serverUrl, string expectedFingerprint, bool requireHostname)
		{
			Uri probeUrl = new($"{serverUrl.GetLeftPart(UriPartial.Authority).TrimEnd('/')}/AutoDiscovery?wsdl");
			Exception lastException = null;
			for (int attempt = 0; attempt < 5; attempt++)
			{
				try
				{
					using var handler = new HttpClientHandler
					{
						AllowAutoRedirect = false,
						UseProxy = false,
						ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
						{
							if (certificate == null)
								return false;

							using var presented = new X509Certificate2(certificate);
							return string.Equals(
									GetSha256Fingerprint(presented),
									expectedFingerprint,
									StringComparison.Ordinal) &&
								(!requireHostname || presented.MatchesHostname(
									serverUrl.IdnHost.Trim('[', ']'),
									allowWildcards: false,
									allowCommonName: false));
						}
					};
					using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
					using HttpResponseMessage response = client.GetAsync(probeUrl).GetAwaiter().GetResult();
					string content = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
					if (!response.IsSuccessStatusCode ||
						!content.Contains("definitions", StringComparison.OrdinalIgnoreCase))
						throw new HttpRequestException(
							$"The Server WSDL probe returned {(int)response.StatusCode} or did not return a WSDL document.");

					return;
				}
				catch (Exception ex) when (!IsFatal(ex))
				{
					lastException = ex;
					if (attempt < 4)
						Thread.Sleep(500);
				}
			}

			throw new InvalidOperationException("The FuseCP Server HTTPS endpoint did not pass certificate and WSDL verification.", lastException);
		}

		private static ActivationJournal ReadJournal()
		{
			using RegistryKey key = Registry.LocalMachine.OpenSubKey(JournalSubKey, writable: false);
			string value = key?.GetValue(JournalValueName) as string;
			return string.IsNullOrWhiteSpace(value)
				? null
				: JsonSerializer.Deserialize<ActivationJournal>(value);
		}

		private static void SaveJournal(ActivationJournal journal)
		{
			using RegistryKey key = Registry.LocalMachine.CreateSubKey(JournalSubKey, writable: true)
				?? throw new InvalidOperationException("The Server certificate rollback registry key could not be created.");
			key.SetValue(JournalValueName, JsonSerializer.Serialize(journal), RegistryValueKind.String);
		}

		private static void DeleteJournal()
		{
			using RegistryKey key = Registry.LocalMachine.OpenSubKey(JournalSubKey, writable: true);
			key?.DeleteValue(JournalValueName, throwOnMissingValue: false);
		}

		private static bool JournalMatchesBinding(
			ActivationJournal journal,
			WindowsServerCertificateBindingSnapshot binding)
		{
			return journal != null &&
				string.Equals(journal.SiteName, binding.SiteName, StringComparison.OrdinalIgnoreCase) &&
				string.Equals(journal.BindingInformation, binding.BindingInformation, StringComparison.OrdinalIgnoreCase);
		}

		private static string GetSha256Fingerprint(X509Certificate2 certificate)
		{
			return Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
		}

		private static string NormalizeSha256(string fingerprint)
		{
			if (string.IsNullOrWhiteSpace(fingerprint))
				throw new ArgumentException("A SHA-256 certificate fingerprint is required.", nameof(fingerprint));

			string normalized = new string(fingerprint
				.Where(character => !char.IsWhiteSpace(character) && character != ':' && character != '-')
				.ToArray())
				.ToUpperInvariant();
			if (normalized.Length != 64 || normalized.Any(character => !Uri.IsHexDigit(character)))
				throw new ArgumentException("A SHA-256 certificate fingerprint must contain 64 hexadecimal digits.", nameof(fingerprint));
			return normalized;
		}

		private static string NormalizeThumbprint(string thumbprint)
		{
			string normalized = new string((thumbprint ?? string.Empty)
				.Where(character => !char.IsWhiteSpace(character) && character != ':' && character != '-')
				.ToArray())
				.ToUpperInvariant();
			if (normalized.Length != 40 || normalized.Any(character => !Uri.IsHexDigit(character)))
				throw new CryptographicException("A valid SHA-1 certificate authority thumbprint is required.");
			return normalized;
		}

		private static bool HashesEqual(byte[] first, byte[] second)
		{
			return first != null && second != null &&
				first.Length == second.Length &&
				CryptographicOperations.FixedTimeEquals(first, second);
		}

		private static void ValidateServerUrl(Uri serverUrl)
		{
			if (!serverUrl.IsAbsoluteUri ||
				!string.Equals(serverUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(serverUrl.UserInfo))
				throw new InvalidDataException("An absolute HTTPS Server URL without user information is required.");
		}

		private static bool IsFatal(Exception exception)
		{
			return exception is OutOfMemoryException or StackOverflowException or AccessViolationException;
		}

		private sealed class ActivationJournal
		{
			public string SiteName { get; set; }
			public string BindingInformation { get; set; }
			public string PreviousHash { get; set; }
			public string PreviousStoreName { get; set; }
			public string PreviousFingerprint { get; set; }
			public string NewHash { get; set; }
			public string NewStoreName { get; set; }
			public string NewFingerprint { get; set; }
		}

		private sealed class WindowsServerCertificateActivatorWorker : BackgroundService
		{
			private readonly SecurityIdentifier _serverSid;
			private readonly ILogger<WindowsServerCertificateActivatorWorker> _logger;

			public WindowsServerCertificateActivatorWorker(
				SecurityIdentifier serverSid,
				ILogger<WindowsServerCertificateActivatorWorker> logger)
			{
				_serverSid = serverSid ?? throw new ArgumentNullException(nameof(serverSid));
				_logger = logger ?? throw new ArgumentNullException(nameof(logger));
			}

			protected override async Task ExecuteAsync(CancellationToken stoppingToken)
			{
				using NamedPipeServerStream pipe = CreatePipe();
				while (!stoppingToken.IsCancellationRequested)
				{
					bool connectionAccepted = false;
					try
					{
						await pipe.WaitForConnectionAsync(stoppingToken);
						connectionAccepted = true;
						byte[] message = ReadMessage(pipe);
						VerifyCaller(pipe);
						ServerCertificateActivationPipeRequest request =
							JsonSerializer.Deserialize<ServerCertificateActivationPipeRequest>(message)
							?? throw new InvalidDataException("The Server certificate activation request was empty.");
						ServerCertificateActivationPipeResponse response = HandleRequest(request);
						WriteMessage(pipe, JsonSerializer.SerializeToUtf8Bytes(response));
						pipe.WaitForPipeDrain();
					}
					catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
					{
						break;
					}
					catch (Exception ex) when (!IsFatal(ex))
					{
						_logger.LogError(ex, "Server certificate activation request failed.");
						if (pipe.IsConnected)
							TryWriteError(pipe, ex.Message);
					}
					finally
					{
						if (connectionAccepted)
							pipe.Disconnect();
					}
				}
			}

			private NamedPipeServerStream CreatePipe()
			{
				var security = new PipeSecurity();
				security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
				security.AddAccessRule(new PipeAccessRule(
					new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
					PipeAccessRights.FullControl,
					AccessControlType.Allow));
				security.AddAccessRule(new PipeAccessRule(
					new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
					PipeAccessRights.FullControl,
					AccessControlType.Allow));
				security.AddAccessRule(new PipeAccessRule(
					_serverSid,
					PipeAccessRights.ReadWrite,
					AccessControlType.Allow));

				return NamedPipeServerStreamAcl.Create(
					ServerCertificateActivationClient.PipeName,
					PipeDirection.InOut,
					maxNumberOfServerInstances: 1,
					PipeTransmissionMode.Byte,
					PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
					inBufferSize: 4096,
					outBufferSize: 4096,
					security);
			}

			private void VerifyCaller(NamedPipeServerStream pipe)
			{
				bool authorized = false;
				pipe.RunAsClient(() =>
				{
					using WindowsIdentity identity = WindowsIdentity.GetCurrent();
					authorized = identity.User?.Equals(_serverSid) == true ||
						identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true ||
						identity.Groups?.Contains(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)) == true;
				});
				if (!authorized)
					throw new UnauthorizedAccessException("The caller is not authorized to use the Server certificate activation helper.");
			}

			private void TryWriteError(NamedPipeServerStream pipe, string message)
			{
				try
				{
					WriteMessage(pipe, JsonSerializer.SerializeToUtf8Bytes(new ServerCertificateActivationPipeResponse
					{
						Error = string.IsNullOrEmpty(message)
							? "The Server certificate activation request failed."
							: message[..Math.Min(message.Length, 2048)]
					}));
					pipe.WaitForPipeDrain();
				}
				catch (Exception ex) when (!IsFatal(ex))
				{
					_logger.LogWarning(ex, "Could not return the Server certificate activation error to the local caller.");
				}
			}
		}

		private static void WriteMessage(Stream stream, byte[] message)
		{
			if (message.Length == 0 || message.Length > MaximumMessageBytes)
				throw new InvalidDataException("The Server certificate activation message is outside the permitted size.");

			Span<byte> header = stackalloc byte[sizeof(int)];
			BinaryPrimitives.WriteInt32LittleEndian(header, message.Length);
			stream.Write(header);
			stream.Write(message);
			stream.Flush();
		}

		private static byte[] ReadMessage(Stream stream)
		{
			Span<byte> header = stackalloc byte[sizeof(int)];
			ReadExactly(stream, header);
			int length = BinaryPrimitives.ReadInt32LittleEndian(header);
			if (length <= 0 || length > MaximumMessageBytes)
				throw new InvalidDataException("The Server certificate activation message is outside the permitted size.");

			byte[] message = new byte[length];
			ReadExactly(stream, message);
			return message;
		}

		private static void ReadExactly(Stream stream, Span<byte> buffer)
		{
			while (!buffer.IsEmpty)
			{
				int bytesRead = stream.Read(buffer);
				if (bytesRead == 0)
					throw new EndOfStreamException("The Server certificate activation connection ended before the full message was received.");

				buffer = buffer[bytesRead..];
			}
		}
	}
}
