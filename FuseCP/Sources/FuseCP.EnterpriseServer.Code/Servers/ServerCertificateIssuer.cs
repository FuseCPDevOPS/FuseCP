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
using System.Collections.Generic;
using System.Formats.Asn1;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.Providers.OS;
using NetIPAddress = System.Net.IPAddress;

namespace FuseCP.EnterpriseServer
{
	public static class ServerCertificateIssuer
	{
		private const int CertificateSigningRequestMaxBytes = 16 * 1024;
		private const int ServerCertificateValidityDays = 90;
		private const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";

		public static X509Certificate2 Issue(
			X509Certificate2 certificateAuthority,
			byte[] certificateSigningRequest,
			Uri serverUrl)
		{
			return Issue(certificateAuthority, certificateSigningRequest, serverUrl, Array.Empty<string>());
		}

		public static X509Certificate2 Issue(
			X509Certificate2 certificateAuthority,
			byte[] certificateSigningRequest,
			Uri serverUrl,
			IEnumerable<string> discoveredAddresses)
		{
			ArgumentNullException.ThrowIfNull(certificateAuthority);
			ArgumentNullException.ThrowIfNull(certificateSigningRequest);
			ArgumentNullException.ThrowIfNull(serverUrl);

			if (certificateSigningRequest.Length == 0 ||
				certificateSigningRequest.Length > CertificateSigningRequestMaxBytes)
				throw new ArgumentException("The certificate signing request has an invalid size.", nameof(certificateSigningRequest));

			ValidateCertificateAuthority(certificateAuthority);
			string host = GetServerHost(serverUrl, out NetIPAddress ipAddress);
			string[] addresses = ServerCertificateAddresses.Normalize(discoveredAddresses);

			var request = CertificateRequest.LoadSigningRequest(
				certificateSigningRequest,
				HashAlgorithmName.SHA256,
				CertificateRequestLoadOptions.Default,
				RSASignaturePadding.Pkcs1);

			X509KeyUsageFlags serverKeyUsage = ValidateServerPublicKey(request.PublicKey);

			using RSA rsaIssuerKey = certificateAuthority.GetRSAPrivateKey();
			using ECDsa ecdsaIssuerKey = certificateAuthority.GetECDsaPrivateKey();
			X509SignatureGenerator signatureGenerator;
			HashAlgorithmName signatureHash;
			if (rsaIssuerKey != null && rsaIssuerKey.KeySize >= 3072 && rsaIssuerKey.KeySize <= 4096)
			{
				signatureGenerator = X509SignatureGenerator.CreateForRSA(rsaIssuerKey, RSASignaturePadding.Pkcs1);
				signatureHash = HashAlgorithmName.SHA256;
			}
			else if (IsSupportedEcdsaKey(ecdsaIssuerKey))
			{
				signatureGenerator = X509SignatureGenerator.CreateForECDsa(ecdsaIssuerKey);
				signatureHash = ecdsaIssuerKey.KeySize == 384 ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA256;
			}
			else
			{
				throw new CryptographicException(
					"The certificate authority must use an ECDSA P-256 or P-384 key or an RSA private key between 3072 and 4096 bits.");
			}

			var leafRequest = new CertificateRequest(
				new X500DistinguishedName($"CN={host}"),
				request.PublicKey,
				signatureHash);
			var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
			if (ipAddress == null)
				subjectAlternativeNames.AddDnsName(host);
			else
				subjectAlternativeNames.AddIpAddress(ipAddress);
			foreach (string address in addresses)
			{
				NetIPAddress discoveredAddress = NetIPAddress.Parse(address);
				if (!discoveredAddress.Equals(ipAddress))
					subjectAlternativeNames.AddIpAddress(discoveredAddress);
			}

			leafRequest.CertificateExtensions.Add(subjectAlternativeNames.Build());
			leafRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
			leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(serverKeyUsage, true));
			leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
				new OidCollection { new Oid(ServerAuthenticationOid) }, false));
			leafRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(leafRequest.PublicKey, false));

			DateTimeOffset now = DateTimeOffset.UtcNow;
			DateTimeOffset issuerNotBefore = new DateTimeOffset(certificateAuthority.NotBefore.ToUniversalTime());
			DateTimeOffset issuerNotAfter = new DateTimeOffset(certificateAuthority.NotAfter.ToUniversalTime());
			if (now < issuerNotBefore || now >= issuerNotAfter)
				throw new CryptographicException("The certificate authority is not currently valid.");

			DateTimeOffset notBefore = now.AddMinutes(-5);
			if (notBefore < issuerNotBefore)
				notBefore = issuerNotBefore;
			DateTimeOffset notAfter = now.AddDays(ServerCertificateValidityDays);
			if (notAfter > issuerNotAfter)
				notAfter = issuerNotAfter;

			byte[] serialNumber = RandomNumberGenerator.GetBytes(16);
			serialNumber[0] &= 0x7f;
			if (Array.TrueForAll(serialNumber, value => value == 0))
				serialNumber[^1] = 1;

			return leafRequest.Create(
				certificateAuthority.SubjectName,
				signatureGenerator,
				notBefore,
				notAfter,
				serialNumber);
		}

		public static bool HasExpectedSubjectAlternativeNames(
			X509Certificate2 certificate,
			Uri serverUrl,
			IEnumerable<string> discoveredAddresses)
		{
			ArgumentNullException.ThrowIfNull(certificate);
			ArgumentNullException.ThrowIfNull(serverUrl);
			string host = GetServerHost(serverUrl, out NetIPAddress urlAddress);
			string[] addresses = ServerCertificateAddresses.Normalize(discoveredAddresses);
			var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			expected.Add(urlAddress == null ? "dns:" + host : "ip:" + urlAddress);
			foreach (string address in addresses)
				expected.Add("ip:" + address);

			X509Extension[] extensions = certificate.Extensions.Cast<X509Extension>()
				.Where(extension => extension.Oid?.Value == "2.5.29.17").ToArray();
			if (extensions.Length != 1)
				return false;

			var reader = new AsnReader(extensions[0].RawData, AsnEncodingRules.DER);
			AsnReader names = reader.ReadSequence();
			reader.ThrowIfNotEmpty();
			var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			while (names.HasData)
			{
				Asn1Tag tag = names.PeekTag();
				string name;
				if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 2)))
				{
					name = "dns:" + names.ReadCharacterString(
						UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 2)).TrimEnd('.');
				}
				else if (tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 7)))
				{
					byte[] bytes = names.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 7));
					if (bytes.Length != 4 && bytes.Length != 16)
						return false;
					name = "ip:" + new NetIPAddress(bytes);
				}
				else
				{
					return false;
				}
				if (!actual.Add(name))
					return false;
			}
			return actual.SetEquals(expected);
		}

		private static void ValidateCertificateAuthority(X509Certificate2 certificateAuthority)
		{
			if (!certificateAuthority.HasPrivateKey)
				throw new CryptographicException("The certificate authority has no private key.");

			var constraints = certificateAuthority.Extensions["2.5.29.19"] as X509BasicConstraintsExtension;
			if (constraints?.CertificateAuthority != true)
				throw new CryptographicException("The signing certificate is not a certificate authority.");

			var keyUsage = certificateAuthority.Extensions["2.5.29.15"] as X509KeyUsageExtension;
			if (keyUsage == null || (keyUsage.KeyUsages & X509KeyUsageFlags.KeyCertSign) == 0)
				throw new CryptographicException("The certificate authority is not permitted to sign certificates.");
		}

		private static X509KeyUsageFlags ValidateServerPublicKey(PublicKey publicKey)
		{
			using (RSA rsa = publicKey.GetRSAPublicKey())
			{
				if (rsa != null)
				{
					if (rsa.KeySize < 2048 || rsa.KeySize > 4096)
						throw new CryptographicException("RSA certificate signing requests must use a key between 2048 and 4096 bits.");

					return X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment;
				}
			}

			using (ECDsa ecdsa = publicKey.GetECDsaPublicKey())
			{
				if (!IsSupportedEcdsaKey(ecdsa))
					throw new CryptographicException("ECDSA certificate signing requests must use the NIST P-256 or P-384 curve.");

				return X509KeyUsageFlags.DigitalSignature;
			}
		}

		internal static bool IsSupportedEcdsaKey(ECDsa key)
		{
			if (key == null)
				return false;
			string curveOid = key.ExportParameters(false).Curve.Oid.Value;
			return (key.KeySize == 256 && string.Equals(curveOid, ECCurve.NamedCurves.nistP256.Oid.Value, StringComparison.Ordinal)) ||
				(key.KeySize == 384 && string.Equals(curveOid, ECCurve.NamedCurves.nistP384.Oid.Value, StringComparison.Ordinal));
		}

		private static string GetServerHost(Uri serverUrl, out NetIPAddress ipAddress)
		{
			ipAddress = null;
			if (!serverUrl.IsAbsoluteUri ||
				!string.Equals(serverUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(serverUrl.UserInfo))
				throw new ArgumentException("An absolute HTTPS Server URL without user information is required.", nameof(serverUrl));

			if (serverUrl.HostNameType == UriHostNameType.IPv4 ||
				serverUrl.HostNameType == UriHostNameType.IPv6)
			{
				if (!NetIPAddress.TryParse(serverUrl.Host.Trim('[', ']'), out ipAddress))
					throw new ArgumentException("The Server URL contains an invalid IP address.", nameof(serverUrl));

				return ipAddress.ToString();
			}

			string host = serverUrl.IdnHost.TrimEnd('.').ToLowerInvariant();
			if (serverUrl.HostNameType != UriHostNameType.Dns ||
				string.IsNullOrEmpty(host) ||
				Uri.CheckHostName(host) != UriHostNameType.Dns)
				throw new ArgumentException("The Server URL must contain a valid DNS name or IP address.", nameof(serverUrl));

			return host;
		}
	}
}
