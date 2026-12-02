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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.EnterpriseServer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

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
		public void IssueRejectsUnsupportedEcdsaCertificateAuthorityKeys()
		{
			using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			using var certificateAuthority = CreateCertificateAuthority(caKey);
			using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=server.example.test", serverKey, HashAlgorithmName.SHA256);

			Assert.ThrowsExactly<CryptographicException>(() => ServerCertificateIssuer.Issue(
				certificateAuthority,
				request.CreateSigningRequest(),
				new Uri("https://server.example.test:9003")));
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
