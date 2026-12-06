// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.Providers.OS;

#nullable enable

namespace FuseCP.Server
{
	internal static class ServerCertificateActivationValidation
	{
		internal static void ValidateRequest(ServerCertificateActivationRequest? request, Uri serverUrl)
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

			if (!Uri.TryCreate(request.ServerUrl, UriKind.Absolute, out Uri? requestUrl) ||
				!string.Equals(requestUrl.AbsoluteUri, serverUrl.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
				throw new InvalidDataException("The Server certificate activation URL is inconsistent.");
		}

		internal static void ValidateCertificates(
			ServerCertificateActivationRequest request, Uri serverUrl,
			X509Certificate2 authority, X509Certificate2 certificate)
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

			X509BasicConstraintsExtension? constraints = certificate.Extensions
				.OfType<X509BasicConstraintsExtension>()
				.SingleOrDefault();
			if (constraints == null || constraints.CertificateAuthority)
				throw new CryptographicException("The issued Server certificate must be an end-entity certificate.");

			X509EnhancedKeyUsageExtension? enhancedKeyUsage = certificate.Extensions
				.OfType<X509EnhancedKeyUsageExtension>()
				.SingleOrDefault();
			if (enhancedKeyUsage == null ||
				!enhancedKeyUsage.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1"))
				throw new CryptographicException("The issued Server certificate is missing the TLS server-authentication usage.");

			X509BasicConstraintsExtension? authorityConstraints = authority.Extensions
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

		internal static bool PublicKeysMatch(ECDsa first, ECDsa second)
		{
			ECParameters firstParameters = first.ExportParameters(includePrivateParameters: false);
			ECParameters secondParameters = second.ExportParameters(includePrivateParameters: false);
			return firstParameters.Q.X.AsSpan().SequenceEqual(secondParameters.Q.X) &&
				firstParameters.Q.Y.AsSpan().SequenceEqual(secondParameters.Q.Y);
		}

		internal static string GetSha256Fingerprint(X509Certificate2 certificate)
		{
			return Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
		}

		internal static string NormalizeSha256(string fingerprint)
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

		private static string NormalizeThumbprint(string? thumbprint)
		{
			string normalized = new string((thumbprint ?? string.Empty)
				.Where(character => !char.IsWhiteSpace(character) && character != ':' && character != '-')
				.ToArray())
				.ToUpperInvariant();
			if (normalized.Length != 40 || normalized.Any(character => !Uri.IsHexDigit(character)))
				throw new CryptographicException("A valid SHA-1 certificate authority thumbprint is required.");
			return normalized;
		}
	}
}
