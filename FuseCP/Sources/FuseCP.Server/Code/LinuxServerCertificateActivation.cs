// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.Providers.OS;
using static FuseCP.Server.ServerCertificateActivationValidation;

namespace FuseCP.Server
{
	[SupportedOSPlatform("linux")]
	internal static class LinuxServerCertificateActivation
	{
		internal static X509Certificate2 Prepare(
			string directory, Uri configuredServerUrl,
			ServerCertificateActivationRequest request, X509Certificate2 currentCertificate)
		{
			ArgumentNullException.ThrowIfNull(configuredServerUrl);
			ArgumentNullException.ThrowIfNull(currentCertificate);
			if (!configuredServerUrl.IsAbsoluteUri ||
				!string.Equals(configuredServerUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(configuredServerUrl.UserInfo))
				throw new InvalidDataException("An absolute HTTPS Server URL without user information is required.");
			ValidateRequest(request, configuredServerUrl);
			if (!currentCertificate.HasPrivateKey)
				throw new CryptographicException("The current Server certificate does not have a recoverable private key.");
			if (!string.Equals(GetSha256Fingerprint(currentCertificate),
				NormalizeSha256(request.ExpectedPreviousCertificateFingerprint), StringComparison.Ordinal))
				throw new CryptographicException("The current Server certificate does not match the previously pinned fingerprint.");

			using X509Certificate2 authority = X509CertificateLoader.LoadCertificate(request.AuthorityCertificate);
			using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(request.Certificate);
			ValidateCertificates(request, configuredServerUrl, authority, certificate);
			using ECDsa key = LinuxServerCertificateKeys.Open(directory, request.KeyId);
			using ECDsa publicKey = certificate.GetECDsaPublicKey()
				?? throw new CryptographicException("The issued Server certificate does not contain an ECDSA public key.");
			if (!PublicKeysMatch(key, publicKey))
				throw new CryptographicException("The issued Server certificate does not match the retained Server private key.");
			return certificate.CopyWithPrivateKey(key);
		}
	}
}
