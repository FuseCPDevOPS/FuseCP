// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.EnterpriseServer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxServerCertificateAuthorityTests
{
	[TestMethod]
	public void CreatesEncryptedAuthorityAndIssuesCertificate()
	{
		byte[] password = RandomNumberGenerator.GetBytes(32);
		try
		{
			LinuxServerCertificateAuthority.Create(password, out byte[] publicCertificate, out byte[] encryptedKey);
			using X509Certificate2 authority = LinuxServerCertificateAuthority.Open(publicCertificate, encryptedKey, password);
			using ECDsa serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			var request = new CertificateRequest("CN=ignored", serverKey, HashAlgorithmName.SHA384);
			var url = new Uri("https://server.example.test:9003");
			byte[] csr = request.CreateSigningRequest();
			using X509Certificate2 issued = ServerCertificateIssuer.Issue(authority, csr, url);
			Assert.IsTrue(issued.MatchesHostname(url.Host, false, false));
			using var chain = new X509Chain();
			chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
			chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
			chain.ChainPolicy.CustomTrustStore.Add(authority);
			Assert.IsTrue(chain.Build(issued));
			using ECDsa key = authority.GetECDsaPrivateKey();
			Assert.AreEqual(384, key.KeySize);
			var response = new ServerCertificateSignResponse
			{
				Certificate = issued.RawData,
				AuthorityCertificate = authority.RawData,
				AuthorityThumbprint = authority.Thumbprint,
				NotAfterUtc = issued.NotAfter.ToUniversalTime()
			};
			ServerCertificateSignerProtocol.ValidateResponse(response, csr, url, Array.Empty<string>(), authority.Thumbprint);
			Assert.Throws<CryptographicException>(() =>
				ServerCertificateSignerProtocol.ValidateResponse(response, csr, url, Array.Empty<string>(), new string('A', 40)));
			Assert.Throws<CryptographicException>(() =>
				ServerCertificateSignerProtocol.ValidateResponse(response, csr, new Uri("https://other.example.test"),
					Array.Empty<string>(), authority.Thumbprint));
			response.NotAfterUtc = response.NotAfterUtc.AddSeconds(1);
			Assert.Throws<InvalidDataException>(() =>
				ServerCertificateSignerProtocol.ValidateResponse(response, csr, url, Array.Empty<string>(), authority.Thumbprint));
		}
		finally
		{
			CryptographicOperations.ZeroMemory(password);
		}
	}

	[TestMethod]
	public void RejectsWrongPasswordPlaintextAndWeakEncryption()
	{
		byte[] password = RandomNumberGenerator.GetBytes(32);
		byte[] wrongPassword = RandomNumberGenerator.GetBytes(32);
		try
		{
			LinuxServerCertificateAuthority.Create(password, out byte[] certificate, out byte[] encryptedKey);
			Assert.Throws<CryptographicException>(() =>
				LinuxServerCertificateAuthority.Open(certificate, encryptedKey, wrongPassword));
			using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			byte[] plaintext = key.ExportPkcs8PrivateKey();
			try
			{
				Assert.Throws<CryptographicException>(() =>
					LinuxServerCertificateAuthority.Open(certificate, plaintext, password));
			}
			finally
			{
				CryptographicOperations.ZeroMemory(plaintext);
			}
			byte[] weakKey = key.ExportEncryptedPkcs8PrivateKey(password,
				new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA384, 1000));
			Assert.Throws<CryptographicException>(() =>
				LinuxServerCertificateAuthority.Open(certificate, weakKey, password));
			Assert.Throws<ArgumentException>(() =>
				LinuxServerCertificateAuthority.Open(certificate, encryptedKey, new byte[8]));
		}
		finally
		{
			CryptographicOperations.ZeroMemory(password);
			CryptographicOperations.ZeroMemory(wrongPassword);
		}
	}

	[TestMethod]
	public void RejectsMismatchedKeyAndTamperedEnvelope()
	{
		byte[] password = RandomNumberGenerator.GetBytes(32);
		try
		{
			LinuxServerCertificateAuthority.Create(password, out byte[] certificate, out byte[] encryptedKey);
			using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			byte[] otherKey = other.ExportEncryptedPkcs8PrivateKey(password,
				new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA384, 600000));
			Assert.Throws<ArgumentException>(() =>
				LinuxServerCertificateAuthority.Open(certificate, otherKey, password));
			Array.Resize(ref encryptedKey, encryptedKey.Length - 1);
			Assert.Throws<CryptographicException>(() =>
				LinuxServerCertificateAuthority.Open(certificate, encryptedKey, password));
		}
		finally
		{
			CryptographicOperations.ZeroMemory(password);
		}
	}

	[TestMethod]
	public void OpensCompatibleP256AndRsaAuthorities()
	{
		byte[] password = RandomNumberGenerator.GetBytes(32);
		try
		{
			using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			using RSA rsa = RSA.Create(3072);
			VerifyCompatibleAuthority(ecdsa, password);
			VerifyCompatibleAuthority(rsa, password);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(password);
		}
	}

	private static void VerifyCompatibleAuthority(AsymmetricAlgorithm key, byte[] password)
	{
		CertificateRequest request = key switch
		{
			ECDsa ecdsa => new CertificateRequest("CN=FuseCP Server CA test", ecdsa, HashAlgorithmName.SHA384),
			RSA rsa => new CertificateRequest("CN=FuseCP Server CA test", rsa, HashAlgorithmName.SHA384, RSASignaturePadding.Pkcs1),
			_ => throw new InvalidOperationException()
		};
		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
		using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
		byte[] encryptedKey = key.ExportEncryptedPkcs8PrivateKey(password,
			new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA384, 600000));
		using X509Certificate2 opened = LinuxServerCertificateAuthority.Open(certificate.RawData, encryptedKey, password);
		Assert.IsTrue(opened.HasPrivateKey);
	}
}
