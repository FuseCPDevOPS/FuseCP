// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FuseCP.Server
{
	internal static class ServerSelfSignedCertificate
	{
		public static X509Certificate2 Create(string host)
		{
			var hostType = Uri.CheckHostName(host);
			if (hostType == UriHostNameType.Unknown)
				throw new ArgumentException("A valid website hostname or IP address is required for the certificate.", nameof(host));

			using var key = RSA.Create(2048);
			var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			var names = new SubjectAlternativeNameBuilder();
			if (IPAddress.TryParse(host, out var ip)) names.AddIpAddress(ip);
			else names.AddDnsName(host);
			request.CertificateExtensions.Add(names.Build());
			request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
			request.CertificateExtensions.Add(new X509KeyUsageExtension(
				X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
			request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
				new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
			request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
			return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
		}
	}
}