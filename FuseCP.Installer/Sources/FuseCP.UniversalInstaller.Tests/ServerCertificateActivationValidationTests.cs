// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.Providers.OS;
using FuseCP.Server;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class ServerCertificateActivationValidationTests
{
	[TestMethod]
	public void RejectsWrongFingerprintAuthorityHostnameAndUsage()
	{
		using X509Certificate2 authority = CreateAuthority();
		using X509Certificate2 otherAuthority = CreateAuthority();
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
		var csr = new CertificateRequest("CN=FuseCP Server", key, HashAlgorithmName.SHA384);
		using X509Certificate2 certificate = Issue(authority, csr, "server.example.test", true);
		var url = new Uri("https://server.example.test:9003/");
		var request = CreateRequest(authority, certificate, url);

		ServerCertificateActivationValidation.ValidateRequest(request, url);
		ServerCertificateActivationValidation.ValidateCertificates(request, url, authority, certificate);

		request.CertificateFingerprint = new string('0', 64);
		Assert.ThrowsExactly<CryptographicException>(() =>
			ServerCertificateActivationValidation.ValidateCertificates(request, url, authority, certificate));
		request.CertificateFingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
		request.AuthorityThumbprint = otherAuthority.Thumbprint;
		Assert.ThrowsExactly<CryptographicException>(() =>
			ServerCertificateActivationValidation.ValidateCertificates(request, url, authority, certificate));
		Assert.ThrowsExactly<CryptographicException>(() =>
			ServerCertificateActivationValidation.ValidateCertificates(request, url, otherAuthority, certificate));
		request.AuthorityThumbprint = authority.Thumbprint;
		Assert.ThrowsExactly<CryptographicException>(() =>
			ServerCertificateActivationValidation.ValidateCertificates(request, new Uri("https://wrong.example.test/"), authority, certificate));

		using X509Certificate2 noServerUsage = Issue(authority, csr, "server.example.test", false);
		request.CertificateFingerprint = noServerUsage.GetCertHashString(HashAlgorithmName.SHA256);
		Assert.ThrowsExactly<CryptographicException>(() =>
			ServerCertificateActivationValidation.ValidateCertificates(request, url, authority, noServerUsage));
	}

	internal static X509Certificate2 CreateAuthority()
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
		var request = new CertificateRequest("CN=FuseCP test CA", key, HashAlgorithmName.SHA384);
		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
		return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10));
	}

	internal static X509Certificate2 Issue(
		X509Certificate2 authority, CertificateRequest request, string hostname, bool serverAuth)
	{
		request.CertificateExtensions.Clear();
		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
		if (serverAuth)
			request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
				new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
		var names = new SubjectAlternativeNameBuilder();
		names.AddDnsName(hostname);
		request.CertificateExtensions.Add(names.Build());
		return request.Create(authority, DateTimeOffset.UtcNow.AddMinutes(-1),
			DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(16));
	}

	internal static ServerCertificateActivationRequest CreateRequest(
		X509Certificate2 authority, X509Certificate2 certificate, Uri url) => new()
	{
		KeyId = Guid.NewGuid(),
		ServerUrl = url.AbsoluteUri,
		Certificate = certificate.RawData,
		AuthorityCertificate = authority.RawData,
		AuthorityThumbprint = authority.Thumbprint,
		CertificateFingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256),
		ExpectedPreviousCertificateFingerprint = new string('1', 64)
	};
}
