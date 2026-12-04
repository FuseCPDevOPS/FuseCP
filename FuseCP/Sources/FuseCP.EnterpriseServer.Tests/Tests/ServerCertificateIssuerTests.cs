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
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.EnterpriseServer;
using FuseCP.Providers.OS;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using IPAddress = System.Net.IPAddress;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerCertificateIssuerTests
	{
		private const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";

		private static X509Certificate2 CreateCertificateAuthority(AsymmetricAlgorithm key, DateTimeOffset? notAfter = null)
		{
			var request = key switch
			{
				RSA rsa => new CertificateRequest("CN=FuseCP Test CA", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
				ECDsa ecdsa => new CertificateRequest("CN=FuseCP Test CA", ecdsa, HashAlgorithmName.SHA256),
				_ => throw new InvalidOperationException("Unsupported test certificate authority key type.")
			};
			request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
			request.CertificateExtensions.Add(new X509KeyUsageExtension(
				X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
			request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
			return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), notAfter ?? DateTimeOffset.UtcNow.AddYears(2));
		}

		[TestMethod]
		public void IssueUsesRegisteredUrlAndIgnoresCsrIdentityExtensions()
		{
			using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			using var certificateAuthority = CreateCertificateAuthority(caKey);
			using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=attacker.example", serverKey, HashAlgorithmName.SHA256);
			var requestedNames = new SubjectAlternativeNameBuilder();
			requestedNames.AddDnsName("attacker.example");
			request.CertificateExtensions.Add(requestedNames.Build());

			using var certificate = ServerCertificateIssuer.Issue(
				certificateAuthority,
				request.CreateSigningRequest(),
				new Uri("https://server.example.test:9003"));

			Assert.IsTrue(certificate.MatchesHostname("server.example.test", false, false));
			Assert.IsFalse(certificate.MatchesHostname("attacker.example", false, false));
			using var issuedEcdsaKey = certificate.GetECDsaPublicKey();
			Assert.IsNotNull(issuedEcdsaKey);
			Assert.AreEqual(256, issuedEcdsaKey.KeySize);
			Assert.AreEqual("CN=server.example.test", certificate.Subject);
			Assert.IsFalse(certificate.Extensions.OfType<X509BasicConstraintsExtension>().Single().CertificateAuthority);
			Assert.AreEqual(X509KeyUsageFlags.DigitalSignature,
				certificate.Extensions.OfType<X509KeyUsageExtension>().Single().KeyUsages);
			Assert.IsTrue(certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single()
				.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == ServerAuthenticationOid));
			Assert.IsTrue(certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow.AddDays(90).AddMinutes(1));
			Assert.IsTrue(certificate.NotAfter.ToUniversalTime() > DateTime.UtcNow.AddDays(89));

			using var chain = new X509Chain();
			chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
			chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
			chain.ChainPolicy.CustomTrustStore.Add(certificateAuthority);
			Assert.IsTrue(chain.Build(certificate), string.Join("; ", chain.ChainStatus.Select(status => status.StatusInformation)));
		}

		[TestMethod]
		public void IssueSupportsIpAddressSubjectAlternativeNames()
		{
			using var caKey = RSA.Create(3072);
			using var certificateAuthority = CreateCertificateAuthority(caKey);
			using var serverKey = RSA.Create(2048);
			var request = new CertificateRequest("CN=ignored.example", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

			using var certificate = ServerCertificateIssuer.Issue(
				certificateAuthority,
				request.CreateSigningRequest(),
				new Uri("https://192.0.2.42:9003"));

			Assert.IsTrue(certificate.MatchesHostname("192.0.2.42", false, false));
			Assert.IsFalse(certificate.MatchesHostname("ignored.example", false, false));
			Assert.IsTrue(certificate.Extensions.OfType<X509KeyUsageExtension>().Single().KeyUsages.HasFlag(
				X509KeyUsageFlags.KeyEncipherment));
		}

		[TestMethod]
		public void IssueIncludesExactlyUrlAndDiscoveredAddresses()
		{
			using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			using var certificateAuthority = CreateCertificateAuthority(caKey);
			using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=ignored.example", serverKey, HashAlgorithmName.SHA256);
			var url = new Uri("https://server.example.test:9003");
			string[] addresses = { "192.0.2.42", "2001:db8::1", "2001:0db8:0:0::1" };

			using var certificate = ServerCertificateIssuer.Issue(
				certificateAuthority, request.CreateSigningRequest(), url, addresses);

			Assert.IsTrue(certificate.MatchesHostname("server.example.test", false, false));
			Assert.IsTrue(certificate.MatchesHostname("192.0.2.42", false, false));
			Assert.IsTrue(certificate.MatchesHostname("2001:db8::1", false, false));
			Assert.IsTrue(ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(certificate, url, addresses));
			Assert.IsFalse(ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(certificate, url, new[] { "192.0.2.42" }));
			Assert.IsFalse(ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(
				certificate, url, new[] { "192.0.2.42", "2001:db8::1", "192.0.2.43" }));
			Assert.IsFalse(ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(
				certificate, new Uri("https://other.example.test"), addresses));
		}

		[TestMethod]
		public void IssueRetainsConfiguredIpEvenWhenIneligibleForDiscovery()
		{
			using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			using var certificateAuthority = CreateCertificateAuthority(caKey);
			using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=ignored", serverKey, HashAlgorithmName.SHA256);
			var url = new Uri("https://127.0.0.1:9003");
			string[] addresses = { "192.0.2.42" };

			using var certificate = ServerCertificateIssuer.Issue(
				certificateAuthority, request.CreateSigningRequest(), url, addresses);
			Assert.IsTrue(certificate.MatchesHostname("127.0.0.1", false, false));
			Assert.IsTrue(ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(certificate, url, addresses));
			var duplicateUrl = new Uri("https://192.0.2.42:9003");
			using var duplicateCertificate = ServerCertificateIssuer.Issue(
				certificateAuthority, request.CreateSigningRequest(), duplicateUrl, addresses);
			Assert.IsTrue(ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(duplicateCertificate, duplicateUrl, addresses));
			var linkLocalUrl = new Uri("https://[fe80::1]:9003");
			using var linkLocalCertificate = ServerCertificateIssuer.Issue(
				certificateAuthority, request.CreateSigningRequest(), linkLocalUrl, addresses);
			Assert.IsTrue(linkLocalCertificate.MatchesHostname("fe80::1", false, false));
			Assert.IsTrue(ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(linkLocalCertificate, linkLocalUrl, addresses));
		}

		[TestMethod]
		public void ExpectedNamesRejectUnexpectedDnsAndOtherSanTypes()
		{
			using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=server.example.test", key, HashAlgorithmName.SHA256);
			var names = new SubjectAlternativeNameBuilder();
			names.AddDnsName("server.example.test");
			names.AddDnsName("unexpected.example.test");
			request.CertificateExtensions.Add(names.Build());
			using var extraDns = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
			var url = new Uri("https://server.example.test");
			Assert.IsFalse(ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(extraDns, url, Array.Empty<string>()));

			var uriRequest = new CertificateRequest("CN=server.example.test", key, HashAlgorithmName.SHA256);
			var uriNames = new SubjectAlternativeNameBuilder();
			uriNames.AddDnsName("server.example.test");
			uriNames.AddUri(new Uri("https://unexpected.example.test"));
			uriRequest.CertificateExtensions.Add(uriNames.Build());
			using var extraUri = uriRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
			Assert.IsFalse(ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(extraUri, url, Array.Empty<string>()));
		}

		[TestMethod]
		public void DiscoveryFiltersUnstableAndNonUnicastAddresses()
		{
			Assert.IsTrue(ServerCertificateAddresses.IsEligible(IPAddress.Parse("192.0.2.1"),
				DuplicateAddressDetectionState.Preferred, SuffixOrigin.OriginDhcp));
			Assert.IsTrue(ServerCertificateAddresses.IsEligible(IPAddress.Parse("2001:db8::1"),
				DuplicateAddressDetectionState.Preferred, SuffixOrigin.Manual));
			Assert.IsFalse(ServerCertificateAddresses.IsEligible(IPAddress.Parse("2001:db8::1"),
				DuplicateAddressDetectionState.Preferred, SuffixOrigin.Random));
			Assert.IsFalse(ServerCertificateAddresses.IsEligible(IPAddress.Parse("2001:db8::1"),
				DuplicateAddressDetectionState.Tentative, SuffixOrigin.Manual));
			foreach (string address in new[] { "127.0.0.1", "169.254.1.1", "224.0.0.1", "0.0.0.0", "::1", "fe80::1", "ff02::1", "::", "::ffff:192.0.2.1" })
				Assert.IsFalse(ServerCertificateAddresses.IsEligible(IPAddress.Parse(address),
					DuplicateAddressDetectionState.Preferred, SuffixOrigin.Manual), address);
		}

		[TestMethod]
		public void DiscoveredAddressesAreBoundedValidatedAndDeduplicated()
		{
			CollectionAssert.AreEqual(new[] { "192.0.2.1", "2001:db8::1" },
				ServerCertificateAddresses.Normalize(new[] { "2001:0db8::1", "192.0.2.1", "2001:db8::1" }));
			Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateAddresses.Normalize(new[] { "server.example.test" }));
			Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateAddresses.Normalize(new[] { "127.0.0.1" }));
			Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateAddresses.Normalize(new[] { "2001:db8::1%12" }));
			Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateAddresses.Normalize(
				Enumerable.Repeat("192.0.2.1", ServerCertificateAddresses.MaximumAddressCount + 1)));
			Assert.ThrowsExactly<ArgumentNullException>(() => ServerCertificateAddresses.Normalize(null));
		}

		[TestMethod]
		[DataRow(false, true)]
		[DataRow(true, false)]
		[DataRow(true, true)]
		public void IssueSupportsNewAndExistingEcdsaKeys(bool p384Authority, bool p384Server)
		{
			using var caKey = ECDsa.Create(p384Authority ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP256);
			using var certificateAuthority = CreateCertificateAuthority(caKey);
			using var serverKey = ECDsa.Create(p384Server ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=server.example.test", serverKey,
				p384Server ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA256);

			using var certificate = ServerCertificateIssuer.Issue(
				certificateAuthority, request.CreateSigningRequest(), new Uri("https://server.example.test:9003"));
			using var issuedKey = certificate.GetECDsaPublicKey();
			Assert.AreEqual(serverKey.KeySize, issuedKey.KeySize);
			Assert.AreEqual(p384Authority ? "1.2.840.10045.4.3.3" : "1.2.840.10045.4.3.2",
				certificate.SignatureAlgorithm.Value);
			using var chain = new X509Chain();
			chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
			chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
			chain.ChainPolicy.CustomTrustStore.Add(certificateAuthority);
			Assert.IsTrue(chain.Build(certificate), string.Join("; ", chain.ChainStatus.Select(status => status.StatusInformation)));
		}

		[TestMethod]
		[DataRow(256, true)]
		[DataRow(384, true)]
		[DataRow(521, false)]
		public void WindowsAuthorityStoreAcceptsOnlySupportedProtectedCngKeys(int bits, bool accepted)
		{
			if (!OperatingSystem.IsWindows())
			{
				Assert.Inconclusive("The Windows CA store is required for this test.");
				return;
			}
			CngAlgorithm algorithm = bits == 256 ? CngAlgorithm.ECDsaP256 :
				bits == 384 ? CngAlgorithm.ECDsaP384 : CngAlgorithm.ECDsaP521;
			var parameters = new CngKeyCreationParameters
			{
				KeyUsage = CngKeyUsages.Signing,
				ExportPolicy = CngExportPolicies.None
			};
			using CngKey key = CngKey.Create(algorithm, $"FuseCP.Test.CA.{Guid.NewGuid():N}", parameters);
			try
			{
				using var ecdsa = new ECDsaCng(key);
				var request = new CertificateRequest("CN=FuseCP Server CA test", ecdsa, HashAlgorithmName.SHA384);
				request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
				request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
				using var authority = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
				Type store = typeof(ServerCertificateIssuer).Assembly.GetType("FuseCP.EnterpriseServer.ServerCertificateAuthorityStore", true);
				MethodInfo validate = store.GetMethod("Validate", BindingFlags.NonPublic | BindingFlags.Static);

				if (accepted)
					validate.Invoke(null, new object[] { authority });
				else
				{
					var error = Assert.ThrowsExactly<TargetInvocationException>(() => validate.Invoke(null, new object[] { authority }));
					Assert.IsInstanceOfType<CryptographicException>(error.InnerException);
				}
			}
			finally { key.Delete(); }
		}

		[TestMethod]
		public void IssueRejectsUnsupportedEcdsaCertificateAuthorityKeys()
		{
			using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP521);
			using var certificateAuthority = CreateCertificateAuthority(caKey);
			using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=server.example.test", serverKey, HashAlgorithmName.SHA256);

			Assert.ThrowsExactly<CryptographicException>(() => ServerCertificateIssuer.Issue(
				certificateAuthority,
				request.CreateSigningRequest(),
				new Uri("https://server.example.test:9003")));
		}

		[TestMethod]
		public void IssueRejectsUnsupportedEcdsaServerKeys()
		{
			using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			using var certificateAuthority = CreateCertificateAuthority(caKey);
			using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP521);
			var request = new CertificateRequest("CN=server.example.test", serverKey, HashAlgorithmName.SHA512);

			Assert.ThrowsExactly<CryptographicException>(() => ServerCertificateIssuer.Issue(
				certificateAuthority, request.CreateSigningRequest(), new Uri("https://server.example.test:9003")));
		}

		[TestMethod]
		public void IssueRejectsHttpUrlsAndInvalidRequestSignatures()
		{
			using var caKey = RSA.Create(3072);
			using var certificateAuthority = CreateCertificateAuthority(caKey);
			using var serverKey = RSA.Create(2048);
			var request = new CertificateRequest("CN=server.example.test", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			byte[] signingRequest = request.CreateSigningRequest();

			Assert.ThrowsExactly<ArgumentException>(() => ServerCertificateIssuer.Issue(
				certificateAuthority, signingRequest, new Uri("http://server.example.test:9003")));

			signingRequest[^1] ^= 0x01;
			Assert.ThrowsExactly<CryptographicException>(() => ServerCertificateIssuer.Issue(
				certificateAuthority, signingRequest, new Uri("https://server.example.test:9003")));
		}

		[TestMethod]
		public void IssueRejectsNonCaSigningCertificates()
		{
			using var serverKey = RSA.Create(2048);
			var request = new CertificateRequest("CN=server.example.test", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			using var nonCaCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

			Assert.ThrowsExactly<CryptographicException>(() => ServerCertificateIssuer.Issue(
				nonCaCertificate,
				request.CreateSigningRequest(),
				new Uri("https://server.example.test:9003")));
		}

		[TestMethod]
		public void IssueRejectsWeakRsaCertificateAuthorityKeys()
		{
			using var caKey = RSA.Create(2048);
			using var certificateAuthority = CreateCertificateAuthority(caKey);
			using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=server.example.test", serverKey, HashAlgorithmName.SHA256);

			Assert.ThrowsExactly<CryptographicException>(() => ServerCertificateIssuer.Issue(
				certificateAuthority,
				request.CreateSigningRequest(),
				new Uri("https://server.example.test:9003")));
		}

		[TestMethod]
		public void IssueDoesNotOutliveTheCertificateAuthority()
		{
			using var caKey = RSA.Create(3072);
			using var certificateAuthority = CreateCertificateAuthority(caKey, DateTimeOffset.UtcNow.AddDays(5));
			using var serverKey = RSA.Create(2048);
			var request = new CertificateRequest("CN=server.example.test", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

			using var certificate = ServerCertificateIssuer.Issue(
				certificateAuthority,
				request.CreateSigningRequest(),
				new Uri("https://server.example.test:9003"));

			Assert.IsTrue(certificate.NotAfter <= certificateAuthority.NotAfter);
		}
	}
}
