// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.Server;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Server.Tests;

[TestClass]
public class LinuxServerServiceConfigurationTests
{
	[TestMethod]
	public void RejectsMissingPasswordAndAmbiguousEndpoints()
	{
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			LinuxServerServiceConfiguration.Validate("", 9003, null, false, true, "", "", "", "http://localhost:9003"));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			LinuxServerServiceConfiguration.Validate("configured", null, null, false, false, "", "", "", null!));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			LinuxServerServiceConfiguration.Validate("configured", 9003, 9004, false, true, "", "", "", "http://localhost:9003;https://localhost:9004"));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			LinuxServerServiceConfiguration.Validate("configured", 9003, null, true, true, "", "", "", "http://localhost:9003"));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			LinuxServerServiceConfiguration.Validate("configured", 0, null, false, true, "", "", "", "http://localhost:0"));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			LinuxServerServiceConfiguration.Validate("configured", 9003, null, false, true, "", "", "", "http://localhost:9003;http://localhost:9004"));
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			LinuxServerServiceConfiguration.Validate("configured", 9003, null, false, true, "", "", "", "http://localhost:9003;ftp://localhost:21"));
	}

	[TestMethod]
	public void HttpRequiresExplicitConsent()
	{
		Assert.ThrowsExactly<InvalidOperationException>(() =>
			LinuxServerServiceConfiguration.Validate("configured", 9003, null, false, false, "", "", "", "http://localhost:9003"));
		LinuxServerServiceConfiguration.Validate("configured", 9003, null, false, true, "", "", "", "http://localhost:9003");
	}

	[TestMethod]
	public void HttpsRequiresUsableCurrentlyValidCertificate()
	{
		string path = Path.Combine(Path.GetTempPath(), $"fusecp-linux-cert-{Guid.NewGuid():N}.pfx");
		using RSA key = RSA.Create(2048);
		var request = new CertificateRequest("CN=server.example.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		try
		{
			using (var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1)))
				File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, "fixture-password"));

			LinuxServerServiceConfiguration.Validate("configured", null, 9003, false, false, path, "fixture-password", "", "https://server.example.test:9003");
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				LinuxServerServiceConfiguration.Validate("configured", null, 9003, false, false, path, "wrong-password", "", "https://server.example.test:9003"));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				LinuxServerServiceConfiguration.Validate("configured", null, 9003, false, false, "relative.pfx", "fixture-password", "", "https://server.example.test:9003"));

			using (var expired = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1)))
				File.WriteAllBytes(path, expired.Export(X509ContentType.Pkcs12, "fixture-password"));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				LinuxServerServiceConfiguration.Validate("configured", null, 9003, false, false, path, "fixture-password", "", "https://server.example.test:9003"));

			request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
				new OidCollection { new Oid("1.3.6.1.5.5.7.3.2") }, false));
			using (var clientCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1)))
				File.WriteAllBytes(path, clientCertificate.Export(X509ContentType.Pkcs12, "fixture-password"));
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				LinuxServerServiceConfiguration.Validate("configured", null, 9003, false, false, path, "fixture-password", "", "https://server.example.test:9003"));
		}
		finally
		{
			if (File.Exists(path)) File.Delete(path);
		}
	}
}
