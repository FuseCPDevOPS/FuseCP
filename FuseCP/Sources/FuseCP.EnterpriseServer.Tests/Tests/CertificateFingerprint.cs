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
			var listener = new TcpListener(IPAddress.Loopback, 0);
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
					catch (Exception ex)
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
				catch (Exception ex)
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
			var listener = new TcpListener(IPAddress.Loopback, 0);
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
