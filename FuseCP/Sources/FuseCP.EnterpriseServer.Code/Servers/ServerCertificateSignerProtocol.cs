// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace FuseCP.EnterpriseServer
{
	internal sealed class ServerCertificateSignRequest
	{
		public string ServerUrl { get; set; }
		public byte[] CertificateSigningRequest { get; set; }
		public string[] DiscoveredAddresses { get; set; }
	}

	internal sealed class ServerCertificateSignResponse
	{
		public byte[] Certificate { get; set; }
		public byte[] AuthorityCertificate { get; set; }
		public string AuthorityThumbprint { get; set; }
		public DateTime NotAfterUtc { get; set; }
		public string Error { get; set; }
	}

	internal sealed class ServerCertificateAuthorityInfoRequest
	{
		public string Operation => "GetAuthorityInfo";
	}

	internal sealed class ServerCertificateAuthorityInfoResponse
	{
		public byte[] AuthorityCertificate { get; set; }
		public string AuthorityThumbprint { get; set; }
		public string Error { get; set; }
	}

	internal enum ServerCertificateSignerRequestKind
	{
		Sign,
		GetAuthorityInfo,
		Unsupported
	}

	internal static class ServerCertificateSignerProtocol
	{
		private const int MaximumMessageBytes = 32 * 1024;

		internal static void WriteMessage(Stream stream, byte[] message)
		{
			if (message.Length == 0 || message.Length > MaximumMessageBytes)
				throw new InvalidDataException("The certificate signer message is outside the permitted size.");

			Span<byte> header = stackalloc byte[sizeof(int)];
			BinaryPrimitives.WriteInt32LittleEndian(header, message.Length);
			stream.Write(header);
			stream.Write(message);
			stream.Flush();
		}

		internal static byte[] ReadMessage(Stream stream)
		{
			Span<byte> header = stackalloc byte[sizeof(int)];
			stream.ReadExactly(header);
			int length = BinaryPrimitives.ReadInt32LittleEndian(header);
			if (length <= 0 || length > MaximumMessageBytes)
				throw new InvalidDataException("The certificate signer message is outside the permitted size.");

			byte[] message = new byte[length];
			stream.ReadExactly(message);
			return message;
		}

		internal static ServerCertificateSignerRequestKind ClassifyRequest(byte[] message)
		{
			ArgumentNullException.ThrowIfNull(message);
			JsonDocument document;
			try
			{
				document = JsonDocument.Parse(message);
			}
			catch (JsonException)
			{
				// Malformed or legacy payloads keep the historical path so the sign
				// deserializer reports them as invalid requests, exactly as before.
				return ServerCertificateSignerRequestKind.Sign;
			}
			using (document)
			{
				if (document.RootElement.ValueKind != JsonValueKind.Object)
					return ServerCertificateSignerRequestKind.Sign;
				foreach (JsonProperty property in document.RootElement.EnumerateObject()
					.Where(prop => string.Equals(prop.Name, "operation", StringComparison.OrdinalIgnoreCase)))
				{
					if (property.Value.ValueKind != JsonValueKind.String)
						return ServerCertificateSignerRequestKind.Unsupported;
					string operation = property.Value.GetString();
					if (string.IsNullOrWhiteSpace(operation) ||
						string.Equals(operation, "sign", StringComparison.OrdinalIgnoreCase))
						return ServerCertificateSignerRequestKind.Sign;
					if (string.Equals(operation, "getauthorityinfo", StringComparison.OrdinalIgnoreCase))
						return ServerCertificateSignerRequestKind.GetAuthorityInfo;
					return ServerCertificateSignerRequestKind.Unsupported;
				}
				return ServerCertificateSignerRequestKind.Sign;
			}
		}

		internal static void ValidateAuthorityInfoResponse(
			ServerCertificateAuthorityInfoResponse response,
			string expectedAuthorityThumbprint)
		{
			if (response.AuthorityCertificate == null || response.AuthorityCertificate.Length == 0 ||
				string.IsNullOrWhiteSpace(response.AuthorityThumbprint))
				throw new InvalidDataException("The certificate signer returned an incomplete CA authority response.");

			using X509Certificate2 authority = X509CertificateLoader.LoadCertificate(response.AuthorityCertificate);
			if (!string.Equals(authority.Thumbprint, expectedAuthorityThumbprint, StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(response.AuthorityThumbprint, expectedAuthorityThumbprint, StringComparison.OrdinalIgnoreCase))
				throw new CryptographicException("The certificate signer returned an unexpected CA certificate.");

			X509BasicConstraintsExtension constraints = authority.Extensions["2.5.29.19"] as X509BasicConstraintsExtension;
			if (constraints?.CertificateAuthority != true)
				throw new CryptographicException("The certificate signer returned a certificate that is not a certificate authority.");
		}

		internal static void ValidateResponse(
			ServerCertificateSignResponse response,
			byte[] certificateSigningRequest,
			Uri serverUrl,
			string[] discoveredAddresses,
			string expectedAuthorityThumbprint)
		{
			using X509Certificate2 authority = X509CertificateLoader.LoadCertificate(response.AuthorityCertificate);
			if (!string.Equals(authority.Thumbprint, expectedAuthorityThumbprint, StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(response.AuthorityThumbprint, expectedAuthorityThumbprint, StringComparison.OrdinalIgnoreCase))
				throw new CryptographicException("The certificate signer returned an unexpected CA certificate.");

			using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(response.Certificate);
			CertificateRequest signingRequest = CertificateRequest.LoadSigningRequest(
				certificateSigningRequest, HashAlgorithmName.SHA256,
				CertificateRequestLoadOptions.Default, RSASignaturePadding.Pkcs1);
			if (!HasSamePublicKey(signingRequest.PublicKey, certificate.PublicKey) ||
				!ServerCertificateIssuer.HasExpectedSubjectAlternativeNames(certificate, serverUrl, discoveredAddresses))
				throw new CryptographicException("The certificate signer returned a certificate for a different key or subject alternative names.");

			using var chain = new X509Chain();
			chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
			chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
			chain.ChainPolicy.CustomTrustStore.Add(authority);
			if (!chain.Build(certificate))
				throw new CryptographicException("The certificate signer returned a certificate that does not chain to the configured CA.");

			if (response.NotAfterUtc.ToUniversalTime() != certificate.NotAfter.ToUniversalTime())
				throw new InvalidDataException("The certificate signer returned an inconsistent certificate expiry.");
		}

		private static bool HasSamePublicKey(PublicKey first, PublicKey second) =>
			string.Equals(first.Oid.Value, second.Oid.Value, StringComparison.Ordinal) &&
			CryptographicOperations.FixedTimeEquals(first.EncodedKeyValue.RawData, second.EncodedKeyValue.RawData) &&
			CryptographicOperations.FixedTimeEquals(first.EncodedParameters.RawData, second.EncodedParameters.RawData);
	}
}
