// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FuseCP.EnterpriseServer
{
	internal static class LinuxServerCertificateAuthority
	{
		private const int Iterations = 600000;
		private const int MaximumIterations = 10000000;
		private const int MaximumKeyBytes = 65536;
		private const string Pbes2 = "1.2.840.113549.1.5.13";
		private const string Pbkdf2 = "1.2.840.113549.1.5.12";
		private const string HmacSha384 = "1.2.840.113549.2.10";
		private const string Aes256Cbc = "2.16.840.1.101.3.4.1.42";

		internal static void Create(byte[] password, out byte[] certificate, out byte[] encryptedKey)
		{
			ValidatePassword(password);
			using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			var request = new CertificateRequest(
				$"CN=FuseCP Server CA {Guid.NewGuid():D}", key, HashAlgorithmName.SHA384);
			request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
			request.CertificateExtensions.Add(new X509KeyUsageExtension(
				X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
			request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
			using X509Certificate2 authority = request.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(10));
			certificate = authority.RawData;
			encryptedKey = key.ExportEncryptedPkcs8PrivateKey(password,
				new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA384, Iterations));
		}

		internal static X509Certificate2 Open(byte[] certificate, byte[] encryptedKey, byte[] password)
		{
			ArgumentNullException.ThrowIfNull(certificate);
			ArgumentNullException.ThrowIfNull(encryptedKey);
			ValidatePassword(password);
			ValidateEncryption(encryptedKey);
			using X509Certificate2 authority = X509CertificateLoader.LoadCertificate(certificate);
			if (!string.Equals(authority.Subject, authority.Issuer, StringComparison.Ordinal) ||
				!authority.Subject.StartsWith("CN=FuseCP Server CA ", StringComparison.Ordinal) ||
				authority.Extensions["2.5.29.19"] is not X509BasicConstraintsExtension constraints ||
				!constraints.CertificateAuthority ||
				authority.Extensions["2.5.29.15"] is not X509KeyUsageExtension keyUsage ||
				(keyUsage.KeyUsages & X509KeyUsageFlags.KeyCertSign) == 0)
				throw new CryptographicException("The configured Linux Server CA certificate is invalid.");

			using ECDsa publicEcdsa = authority.GetECDsaPublicKey();
			if (publicEcdsa != null)
			{
				using ECDsa key = ECDsa.Create();
				key.ImportEncryptedPkcs8PrivateKey(password, encryptedKey, out int bytesRead);
				if (bytesRead != encryptedKey.Length || !ServerCertificateIssuer.IsSupportedEcdsaKey(key))
					throw new CryptographicException("The Linux Server CA ECDSA key is invalid or unsupported.");
				return authority.CopyWithPrivateKey(key);
			}

			using RSA publicRsa = authority.GetRSAPublicKey();
			if (publicRsa != null)
			{
				using RSA key = RSA.Create();
				key.ImportEncryptedPkcs8PrivateKey(password, encryptedKey, out int bytesRead);
				if (bytesRead != encryptedKey.Length || key.KeySize < 3072 || key.KeySize > 4096)
					throw new CryptographicException("The Linux Server CA RSA key is invalid or unsupported.");
				return authority.CopyWithPrivateKey(key);
			}
			throw new CryptographicException("The Linux Server CA key algorithm is unsupported.");
		}

		private static void ValidatePassword(byte[] password)
		{
			ArgumentNullException.ThrowIfNull(password);
			if (password.Length < 32 || password.Length > 1024)
				throw new ArgumentException("The protected Linux Server CA credential must contain 32 to 1024 bytes.", nameof(password));
		}

		private static void ValidateEncryption(byte[] encryptedKey)
		{
			if (encryptedKey.Length == 0 || encryptedKey.Length > MaximumKeyBytes)
				throw new CryptographicException("The encrypted Linux Server CA key has an invalid size.");
			try
			{
				var reader = new AsnReader(encryptedKey, AsnEncodingRules.DER);
				AsnReader envelope = reader.ReadSequence();
				reader.ThrowIfNotEmpty();
				AsnReader algorithm = envelope.ReadSequence();
				if (algorithm.ReadObjectIdentifier() != Pbes2)
					throw new CryptographicException("The Linux Server CA key must use PBES2.");
				AsnReader parameters = algorithm.ReadSequence();
				algorithm.ThrowIfNotEmpty();
				AsnReader derivation = parameters.ReadSequence();
				if (derivation.ReadObjectIdentifier() != Pbkdf2)
					throw new CryptographicException("The Linux Server CA key must use PBKDF2.");
				AsnReader pbkdf = derivation.ReadSequence();
				derivation.ThrowIfNotEmpty();
				byte[] salt = pbkdf.ReadOctetString();
				if (salt.Length < 16 || salt.Length > 64 ||
					!pbkdf.TryReadInt32(out int iterations) || iterations < Iterations || iterations > MaximumIterations)
					throw new CryptographicException("The Linux Server CA key derivation parameters are invalid.");
				AsnReader prf = pbkdf.ReadSequence();
				if (prf.ReadObjectIdentifier() != HmacSha384)
					throw new CryptographicException("The Linux Server CA key must use HMAC-SHA384.");
				if (prf.HasData)
					prf.ReadNull();
				prf.ThrowIfNotEmpty();
				pbkdf.ThrowIfNotEmpty();
				AsnReader encryption = parameters.ReadSequence();
				if (encryption.ReadObjectIdentifier() != Aes256Cbc || encryption.ReadOctetString().Length != 16)
					throw new CryptographicException("The Linux Server CA key must use AES-256-CBC.");
				encryption.ThrowIfNotEmpty();
				parameters.ThrowIfNotEmpty();
				byte[] ciphertext = envelope.ReadOctetString();
				envelope.ThrowIfNotEmpty();
				if (ciphertext.Length == 0 || ciphertext.Length % 16 != 0)
					throw new CryptographicException("The encrypted Linux Server CA key is invalid.");
			}
			catch (AsnContentException exception)
			{
				throw new CryptographicException("The encrypted Linux Server CA key is malformed.", exception);
			}
		}
	}
}
