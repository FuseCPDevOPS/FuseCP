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
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.ServiceModel;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.Web.Clients;

namespace FuseCP.Tests
{
	[ServiceContract(Namespace = "urn:FuseCP.Tests.CertificateFingerprint")]
	[HasPolicy(HasPolicyAttribute.ServerAuthenticated)]
	public interface ICertificateFingerprintProbe
	{
		[OperationContract]
		string Probe();
	}

	public class CertificateFingerprintProbeAssemblyClient : ClientAssemblyBase, ICertificateFingerprintProbe
	{
		public string Probe() => throw new NotSupportedException();
	}

	public class CertificateFingerprintProbeClient :
		ClientBase<ICertificateFingerprintProbe, CertificateFingerprintProbeAssemblyClient>,
		ICertificateFingerprintProbe
	{
		public string Probe() => base.Client.Probe();
	}

	[TestClass]
	public class CertificateFingerprint
	{
		static X509Certificate2 CreateTestCertificate(string subject = "CN=fingerprint.test", bool useEcdsa = false)
		{
			using AsymmetricAlgorithm key = useEcdsa
				? ECDsa.Create(ECCurve.NamedCurves.nistP256)
				: RSA.Create(2048);
			var request = key switch
			{
				ECDsa ecdsa => new CertificateRequest(subject, ecdsa, HashAlgorithmName.SHA256),
				RSA rsa => new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
				_ => throw new InvalidOperationException("Unsupported test certificate key type.")
			};
			var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
			subjectAlternativeNames.AddIpAddress(IPAddress.Loopback);
			request.CertificateExtensions.Add(subjectAlternativeNames.Build());
			using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
			var encoded = generated.Export(X509ContentType.Pfx);
			return X509CertificateLoader.LoadPkcs12(encoded, null, X509KeyStorageFlags.UserKeySet);
		}

		static async Task<string> ReadHttpRequestAsync(SslStream stream)
		{
			using var request = new MemoryStream();
			var buffer = new byte[4096];
			var headerEnd = -1;
			var contentLength = -1;

			while (true)
			{
				var read = await stream.ReadAsync(buffer.AsMemory());
				if (read == 0) break;
				request.Write(buffer, 0, read);

				var requestBytes = request.ToArray();
				var requestText = Encoding.ASCII.GetString(requestBytes);
				if (headerEnd < 0)
				{
					headerEnd = requestText.IndexOf("\r\n\r\n", StringComparison.Ordinal);
					if (headerEnd >= 0)
					{
						var headers = requestText.Substring(0, headerEnd).Split("\r\n");
						var contentLengthHeader = Array.Find(headers,
							header => header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
						if (contentLengthHeader == null ||
							!int.TryParse(contentLengthHeader.Substring(contentLengthHeader.IndexOf(':') + 1).Trim(), out contentLength))
							throw new InvalidDataException("The WCF request did not include a valid Content-Length header.");
					}
				}

				if (headerEnd >= 0 && contentLength >= 0 && request.Length >= headerEnd + 4 + contentLength)
					return Encoding.UTF8.GetString(requestBytes);
			}

			return Encoding.UTF8.GetString(request.ToArray());
		}

		static async Task WriteProbeResponseAsync(SslStream stream, bool close)
		{
			var body = Encoding.UTF8.GetBytes(
				"<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
				"<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\">" +
				"<s:Body><ProbeResponse xmlns=\"urn:FuseCP.Tests.CertificateFingerprint\">" +
				"<ProbeResult>certificate-pinned</ProbeResult>" +
				"</ProbeResponse></s:Body></s:Envelope>");
			var headers = Encoding.ASCII.GetBytes(
				$"HTTP/1.1 200 OK\r\nContent-Type: text/xml; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: {(close ? "close" : "keep-alive")}\r\n\r\n");
			await stream.WriteAsync(headers.AsMemory());
			await stream.WriteAsync(body.AsMemory());
			await stream.FlushAsync();
		}

		[TestMethod]
		public void NormalizeAcceptsSeparatorsAndCase()
		{
			var expected = new string('A', 32) + new string('B', 32);
			var withColons = string.Join(":", System.Linq.Enumerable.Range(0, 32)
				.Select(i => expected.Substring(i * 2, 2).ToLowerInvariant()));

			Assert.AreEqual(expected, ClientBase.NormalizeCertificateFingerprint(expected.ToLowerInvariant()));
			Assert.AreEqual(expected, ClientBase.NormalizeCertificateFingerprint(withColons));
			Assert.AreEqual(expected, ClientBase.NormalizeCertificateFingerprint(" " + expected.Replace("AB", "A-B") + " "));
		}

		[TestMethod]
		public void NormalizeReturnsNullForEmptyInput()
		{
			Assert.IsNull(ClientBase.NormalizeCertificateFingerprint(null));
			Assert.IsNull(ClientBase.NormalizeCertificateFingerprint(""));
			Assert.IsNull(ClientBase.NormalizeCertificateFingerprint("   "));
		}

		[TestMethod]
		public void NormalizeRejectsMalformedInput()
		{
			// too short (SHA-1 length), non-hex characters, and wrong length
			Assert.ThrowsExactly<ArgumentException>(() => ClientBase.NormalizeCertificateFingerprint(new string('A', 40)));
			Assert.ThrowsExactly<ArgumentException>(() => ClientBase.NormalizeCertificateFingerprint(new string('G', 64)));
			Assert.ThrowsExactly<ArgumentException>(() => ClientBase.NormalizeCertificateFingerprint(new string('A', 63)));
		}

		[TestMethod]
		public void MatchesCertificateFingerprintComparesSha256()
		{
			using var certificate = CreateTestCertificate();
			var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);

			Assert.IsTrue(ClientBase.MatchesCertificateFingerprint(certificate, fingerprint));
			Assert.IsTrue(ClientBase.MatchesCertificateFingerprint(certificate, fingerprint.ToLowerInvariant()));
			Assert.IsFalse(ClientBase.MatchesCertificateFingerprint(certificate, new string('A', 64)));
			Assert.IsFalse(ClientBase.MatchesCertificateFingerprint(null, fingerprint));
			Assert.IsFalse(ClientBase.MatchesCertificateFingerprint(certificate, null));
		}

		[TestMethod]
		public void PinnedAuthenticationUsesCustomCertificateValidator()
		{
			var fingerprint = new string('A', 64);
			var authentication = PinnedCertificateValidator.CreateAuthentication(fingerprint);

			Assert.AreEqual(System.ServiceModel.Security.X509CertificateValidationMode.Custom,
				authentication.CertificateValidationMode);
			Assert.IsInstanceOfType<PinnedCertificateValidator>(authentication.CustomCertificateValidator);
		}

		[TestMethod]
		public void PinnedValidatorAcceptsOnlyFingerprintsInTheTransitionSet()
		{
			using var firstCertificate = CreateTestCertificate("CN=first.test");
			using var secondCertificate = CreateTestCertificate("CN=second.test");
			using var unexpectedCertificate = CreateTestCertificate("CN=unexpected.test");
			string firstFingerprint = firstCertificate.GetCertHashString(HashAlgorithmName.SHA256);
			string secondFingerprint = secondCertificate.GetCertHashString(HashAlgorithmName.SHA256);
			var validator = new PinnedCertificateValidator(new[] { firstFingerprint, secondFingerprint });

			validator.Validate(firstCertificate);
			validator.Validate(secondCertificate);
			Assert.ThrowsExactly<System.IdentityModel.Tokens.SecurityTokenValidationException>(
				() => validator.Validate(unexpectedCertificate));
		}

		[TestMethod]
		public void CertificateFingerprintRequiresHttpsUrl()
		{
			Assert.IsTrue(ClientBase.IsHttpsUrl("https://server.example.test:9003"));
			Assert.IsTrue(ClientBase.IsHttpsUrl("HTTPS://server.example.test:9003"));
			Assert.IsFalse(ClientBase.IsHttpsUrl("http://server.example.test:9003"));
			Assert.IsFalse(ClientBase.IsHttpsUrl("not a url"));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public async Task PinnedHttpsAcceptsMatchingCertificateAndSendsCredentialsOverTls(bool useEcdsa)
		{
			using var serverCertificate = CreateTestCertificate("CN=127.0.0.1", useEcdsa);
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			var port = ((IPEndPoint)listener.LocalEndpoint).Port;

			var serverTask = Task.Run(async () =>
			{
				using var connection = await listener.AcceptTcpClientAsync();
				using var tls = new SslStream(connection.GetStream(), leaveInnerStreamOpen: false);
				try
				{
					try
					{
						await tls.AuthenticateAsServerAsync(serverCertificate, false, SslProtocols.Tls12, false);
					}
					catch (AuthenticationException ex)
					{
						return $"TLS handshake failed: {ex}";
					}
					catch (IOException ex)
					{
						return $"TLS handshake failed: {ex}";
					}

					var request = await ReadHttpRequestAsync(tls);
					var body = Encoding.UTF8.GetBytes(
						"<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
						"<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\">" +
						"<s:Body><ProbeResponse xmlns=\"urn:FuseCP.Tests.CertificateFingerprint\">" +
						"<ProbeResult>certificate-pinned</ProbeResult>" +
						"</ProbeResponse></s:Body></s:Envelope>");
					var headers = Encoding.ASCII.GetBytes(
						$"HTTP/1.1 200 OK\r\nContent-Type: text/xml; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
					await tls.WriteAsync(headers.AsMemory());
					await tls.WriteAsync(body.AsMemory());
					await tls.FlushAsync();
					return request;
				}
				finally
				{
					listener.Stop();
				}
			});

			try
			{
				using var client = new CertificateFingerprintProbeClient
				{
					Url = $"https://127.0.0.1:{port}",
					ServerCertificateFingerprints = new[]
					{
						new string('A', 64),
						serverCertificate.GetCertHashString(HashAlgorithmName.SHA256)
					}
				};
				client.Credentials.Password = "test-server-secret";

				Exception clientException = null;
				string result = null;
				try
				{
					result = client.Probe();
				}
				catch (CommunicationException ex)
				{
					clientException = ex;
				}
				catch (TimeoutException ex)
				{
					clientException = ex;
				}

				var request = await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
				Assert.IsNull(clientException, $"Client failed: {clientException}{Environment.NewLine}Server: {request}");
				Assert.AreEqual("certificate-pinned", result);
				StringAssert.Contains(request, "test-server-secret");
			}
			finally
			{
				listener.Stop();
			}
		}

		[TestMethod]
		public async Task PinnedHttpsRejectsMismatchBeforeSendingCredentials()
		{
			using var serverCertificate = CreateTestCertificate("CN=127.0.0.1");
			using var otherCertificate = CreateTestCertificate("CN=other.test");
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			var port = ((IPEndPoint)listener.LocalEndpoint).Port;

			var serverTask = Task.Run(async () =>
			{
				TcpClient connection;
				try
				{
					connection = await listener.AcceptTcpClientAsync();
				}
				catch (ObjectDisposedException)
				{
					return 0;
				}

				using (connection)
				{
					using var tls = new SslStream(connection.GetStream(), leaveInnerStreamOpen: false);
					try
					{
						await tls.AuthenticateAsServerAsync(serverCertificate, false, SslProtocols.Tls12, false);
						var buffer = new byte[4096];
						return await tls.ReadAsync(buffer.AsMemory());
					}
					catch (AuthenticationException)
					{
						return 0;
					}
					catch (IOException)
					{
						return 0;
					}
					catch (ObjectDisposedException)
					{
						return 0;
					}
					finally
					{
						listener.Stop();
					}
				}
			});

			try
			{
				using var client = new CertificateFingerprintProbeClient
				{
					Url = $"https://127.0.0.1:{port}",
					ServerCertificateFingerprint = otherCertificate.GetCertHashString(HashAlgorithmName.SHA256)
				};
				client.Credentials.Password = "test-server-secret";

				var validationException = Assert.ThrowsExactly<System.ServiceModel.Security.SecurityNegotiationException>(
					() => client.Probe());
				StringAssert.Contains(validationException.ToString(), "remote certificate was rejected");
				Assert.AreEqual(0, await serverTask.WaitAsync(TimeSpan.FromSeconds(10)),
					"The HTTPS peer received application data before the pinned certificate was accepted.");
			}
			finally
			{
				listener.Stop();
			}
		}

		[TestMethod]
		[DoNotParallelize]
		[DataRow(false, false)]
		[DataRow(true, false)]
		[DataRow(false, true)]
		[DataRow(true, true)]
		public async Task RevocationIsRecheckedForAnOpenChannel(bool lookupFails, bool unpinned)
		{
			bool originalTrustAll = ClientBase.TrustAllCertificates;
			ClientBase.TrustAllCertificates = unpinned;
			using var certificate = CreateTestCertificate("CN=127.0.0.1");
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			int port = ((IPEndPoint)listener.LocalEndpoint).Port;
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			int revoked = 0;
			int checks = 0;

			var serverTask = Task.Run(async () =>
			{
				using (var first = await listener.AcceptTcpClientAsync())
				using (var tls = new SslStream(first.GetStream(), false))
				{
					await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
					string request = await ReadHttpRequestAsync(tls);
					await WriteProbeResponseAsync(tls, false);
					int afterResponse;
					try
					{
						afterResponse = await tls.ReadAsync(new byte[4096].AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
					}
					catch (TimeoutException) { afterResponse = 0; }
					catch (IOException) { afterResponse = 0; }
					return (request, afterResponse);
				}
			});

			try
			{
				using var client = new CertificateFingerprintProbeClient
				{
					Url = $"https://127.0.0.1:{port}",
					ServerCertificateFingerprint = unpinned ? null : fingerprint,
					Timeout = TimeSpan.FromSeconds(15),
					ServerCertificateRevocationCheck = actual =>
					{
						Interlocked.Increment(ref checks);
						if (Volatile.Read(ref revoked) != 0 && lookupFails)
							throw new InvalidOperationException("The revocation store is unavailable.");
						return actual == fingerprint && Volatile.Read(ref revoked) != 0;
					}
				};
				client.Credentials.Password = "test-server-secret";

				Assert.AreEqual("certificate-pinned", client.Probe());
				Assert.AreEqual(1, checks, "The first TLS handshake must run the revocation check.");
				Volatile.Write(ref revoked, 1);
				if (lookupFails)
					Assert.ThrowsExactly<InvalidOperationException>(() => client.Probe());
				else
					Assert.ThrowsExactly<AuthenticationException>(() => client.Probe());

				var result = await serverTask.WaitAsync(TimeSpan.FromSeconds(20));
				Assert.AreEqual(0, result.afterResponse);
				Assert.AreEqual(2, checks);
				Assert.ThrowsExactly<InvalidOperationException>(() => client.ServerCertificateRevocationCheck = _ => false);
			}
			finally
			{
				listener.Stop();
				ClientBase.TrustAllCertificates = originalTrustAll;
			}
		}

		[TestMethod]
		public async Task RevocationFailsClosedWhenAClientObservedMultiplePeers()
		{
			using var firstCertificate = CreateTestCertificate("CN=127.0.0.1");
			using var secondCertificate = CreateTestCertificate("CN=127.0.0.1");
			string firstFingerprint = firstCertificate.GetCertHashString(HashAlgorithmName.SHA256);
			string secondFingerprint = secondCertificate.GetCertHashString(HashAlgorithmName.SHA256);
			int revoked = 0;
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			int port = ((IPEndPoint)listener.LocalEndpoint).Port;
			var serverTask = Task.Run(async () =>
			{
				using (var first = await listener.AcceptTcpClientAsync())
				using (var tls = new SslStream(first.GetStream(), false))
				{
					await tls.AuthenticateAsServerAsync(firstCertificate, false, SslProtocols.Tls12, false);
					await ReadHttpRequestAsync(tls);
					await WriteProbeResponseAsync(tls, true);
				}

				using var second = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
				using var secondTls = new SslStream(second.GetStream(), false);
				await secondTls.AuthenticateAsServerAsync(secondCertificate, false, SslProtocols.Tls12, false);
				await ReadHttpRequestAsync(secondTls);
				await WriteProbeResponseAsync(secondTls, false);
				try
				{
					return await secondTls.ReadAsync(new byte[4096].AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
				}
				catch (TimeoutException) { return 0; }
				catch (IOException) { return 0; }
			});

			try
			{
				using var client = new CertificateFingerprintProbeClient
				{
					Url = $"https://127.0.0.1:{port}",
					Timeout = TimeSpan.FromSeconds(15),
					ServerCertificateFingerprints = new[] { firstFingerprint, secondFingerprint },
					ServerCertificateRevocationCheck = actual =>
						actual == firstFingerprint && Volatile.Read(ref revoked) != 0
				};
				client.Credentials.Password = "test-server-secret";
				Assert.AreEqual("certificate-pinned", client.Probe());
				Assert.AreEqual("certificate-pinned", client.Probe());
				Volatile.Write(ref revoked, 1);
				Assert.ThrowsExactly<AuthenticationException>(() => client.Probe());
				Assert.AreEqual(0, await serverTask.WaitAsync(TimeSpan.FromSeconds(20)));
			}
			finally
			{
				listener.Stop();
			}
		}

		[TestMethod]
		[DoNotParallelize]
		[DataRow("/basic")]
		[DataRow("/net")]
		[DataRow("/ws")]
		public async Task RevocationCheckDoesNotTrustAnUnpinnedUntrustedCertificate(string protocol)
		{
			bool originalTrustAll = ClientBase.TrustAllCertificates;
			ClientBase.TrustAllCertificates = false;
			using var certificate = CreateTestCertificate("CN=127.0.0.1");
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			int port = ((IPEndPoint)listener.LocalEndpoint).Port;
			int checks = 0;
			var serverTask = Task.Run(async () =>
			{
				using var connection = await listener.AcceptTcpClientAsync();
				using var tls = new SslStream(connection.GetStream(), false);
				try
				{
					await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
					return await tls.ReadAsync(new byte[4096].AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
				}
				catch (AuthenticationException) { return 0; }
				catch (IOException) { return 0; }
			});

			try
			{
				using var client = new CertificateFingerprintProbeClient
				{
					Url = $"https://127.0.0.1:{port}{protocol}",
					Timeout = TimeSpan.FromSeconds(15),
					ServerCertificateRevocationCheck = _ => { Interlocked.Increment(ref checks); return false; }
				};
				client.Credentials.Password = "test-server-secret";
				Assert.ThrowsExactly<System.ServiceModel.Security.SecurityNegotiationException>(() => client.Probe());
				Assert.AreEqual(0, await serverTask.WaitAsync(TimeSpan.FromSeconds(10)));
				Assert.AreEqual(0, checks);
			}
			finally
			{
				listener.Stop();
				ClientBase.TrustAllCertificates = originalTrustAll;
			}
		}

		[TestMethod]
		[DataRow("/basic", false)]
		[DataRow("/net", false)]
		[DataRow("/ws", false)]
		[DataRow("/basic", true)]
		public async Task RevokedOrUnavailableCertificateIsRejectedBeforeSendingCredentials(string protocol, bool lookupFails)
		{
			using var certificate = CreateTestCertificate("CN=127.0.0.1");
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			int port = ((IPEndPoint)listener.LocalEndpoint).Port;
			string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			int checks = 0;
			var serverTask = Task.Run(async () =>
			{
				using var connection = await listener.AcceptTcpClientAsync();
				using var tls = new SslStream(connection.GetStream(), false);
				try
				{
					await tls.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
					return await tls.ReadAsync(new byte[4096].AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
				}
				catch (AuthenticationException) { return 0; }
				catch (IOException) { return 0; }
			});

			try
			{
				using var client = new CertificateFingerprintProbeClient
				{
					Url = $"https://127.0.0.1:{port}{protocol}",
					Timeout = TimeSpan.FromSeconds(15),
					ServerCertificateFingerprints = new[] { new string('A', 64), fingerprint },
					ServerCertificateRevocationCheck = actual =>
					{
						Interlocked.Increment(ref checks);
						if (lookupFails)
							throw new InvalidOperationException("The revocation store is unavailable.");
						return actual == fingerprint;
					}
				};
				client.Credentials.Password = "test-server-secret";
				if (lookupFails)
				{
					var failure = Assert.ThrowsExactly<System.ServiceModel.CommunicationException>(() => client.Probe());
					StringAssert.Contains(failure.ToString(), "The revocation store is unavailable.");
				}
				else
					Assert.ThrowsExactly<System.ServiceModel.Security.SecurityNegotiationException>(() => client.Probe());
				Assert.AreEqual(0, await serverTask.WaitAsync(TimeSpan.FromSeconds(10)));
				Assert.AreEqual(1, checks);
			}
			finally
			{
				listener.Stop();
			}
		}

		[TestMethod]
		public void PinnedValidatorFailsClosedOnMismatch()
		{
			using var pinned = CreateTestCertificate();
			using var other = CreateTestCertificate("CN=other.test");
			var validator = new PinnedCertificateValidator(pinned.GetCertHashString(HashAlgorithmName.SHA256));

			validator.Validate(pinned); // must not throw
			Assert.ThrowsExactly<System.IdentityModel.Tokens.SecurityTokenValidationException>(() => validator.Validate(other));
		}
	}
}
