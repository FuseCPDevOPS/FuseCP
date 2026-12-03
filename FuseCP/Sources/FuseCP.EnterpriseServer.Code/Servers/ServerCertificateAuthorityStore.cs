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
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FuseCP.EnterpriseServer
{
	internal static class ServerCertificateAuthorityStore
	{
		private const string AuthorityDirectoryName = "ServerCertificateAuthority";
		private const string AuthorityThumbprintFileName = "authority-thumbprint.txt";
		private const string AuthoritySubjectPrefix = "CN=FuseCP Server CA ";

		public static X509Certificate2 Open()
		{
			string thumbprint = GetConfiguredThumbprint();

			using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
			store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
			X509Certificate2Collection matches = store.Certificates.Find(
				X509FindType.FindByThumbprint,
				thumbprint,
				validOnly: false);
			if (matches.Count != 1)
				throw new CryptographicException(
					$"Expected exactly one LocalMachine certificate for the configured Server CA thumbprint; found {matches.Count}.");

			var certificateAuthority = new X509Certificate2(matches[0]);
			try
			{
				Validate(certificateAuthority);
				return certificateAuthority;
			}
			catch
			{
				certificateAuthority.Dispose();
				throw;
			}
		}

		public static string GetConfiguredThumbprint()
		{
			if (!OperatingSystem.IsWindows())
				throw new PlatformNotSupportedException("Windows CA signing is not available on this platform.");

			string thumbprintPath = Path.Combine(
				Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
				"FuseCP",
				AuthorityDirectoryName,
				AuthorityThumbprintFileName);
			if (!File.Exists(thumbprintPath))
				throw new FileNotFoundException(
					"Initialize the protected FuseCP Server CA before requesting certificate issuance.",
					thumbprintPath);

			string thumbprint = File.ReadAllText(thumbprintPath).Trim();
			if (thumbprint.Length != 40 || !IsHex(thumbprint))
				throw new InvalidDataException("The configured Server CA thumbprint is invalid.");

			return thumbprint.ToUpperInvariant();
		}

		public static ServerCertificateAuthorityInfo GetPublicInformation()
		{
			string thumbprint = GetConfiguredThumbprint();
			using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
			store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
			X509Certificate2Collection matches = store.Certificates.Find(
				X509FindType.FindByThumbprint, thumbprint, validOnly: false);
			if (matches.Count != 1)
				throw new CryptographicException(
					$"Expected exactly one LocalMachine certificate for the configured Server CA thumbprint; found {matches.Count}.");

			using X509Certificate2 authority = X509CertificateLoader.LoadCertificate(matches[0].RawData);
			var constraints = authority.Extensions["2.5.29.19"] as X509BasicConstraintsExtension;
			if (constraints?.CertificateAuthority != true)
				throw new CryptographicException("The configured Server CA certificate is not a CA certificate.");

			return new ServerCertificateAuthorityInfo
			{
				Subject = authority.Subject,
				Issuer = authority.Issuer,
				SerialNumber = authority.SerialNumber,
				Thumbprint = authority.Thumbprint,
				Sha256Fingerprint = authority.GetCertHashString(HashAlgorithmName.SHA256),
				NotBeforeUtc = authority.NotBefore.ToUniversalTime(),
				NotAfterUtc = authority.NotAfter.ToUniversalTime()
			};
		}

		private static void Validate(X509Certificate2 certificateAuthority)
		{
			if (!certificateAuthority.HasPrivateKey ||
				!string.Equals(certificateAuthority.Subject, certificateAuthority.Issuer, StringComparison.Ordinal) ||
				!certificateAuthority.Subject.StartsWith(AuthoritySubjectPrefix, StringComparison.Ordinal))
				throw new CryptographicException("The configured Server CA certificate is not a matching self-signed CA certificate.");

			var constraints = certificateAuthority.Extensions["2.5.29.19"] as X509BasicConstraintsExtension;
			var keyUsage = certificateAuthority.Extensions["2.5.29.15"] as X509KeyUsageExtension;
			if (constraints?.CertificateAuthority != true ||
				keyUsage == null ||
				(keyUsage.KeyUsages & X509KeyUsageFlags.KeyCertSign) == 0)
				throw new CryptographicException("The configured Server CA certificate is not permitted to sign certificates.");

			using RSA rsa = certificateAuthority.GetRSAPrivateKey();
			if (rsa is RSACng rsaCng)
			{
				if (rsaCng.Key.ExportPolicy != CngExportPolicies.None ||
					rsaCng.Key.KeyUsage != CngKeyUsages.Signing)
					throw new CryptographicException("The Server CA CNG key must be non-exportable and signing-only.");
				if (rsa.KeySize < 3072 || rsa.KeySize > 4096)
					throw new CryptographicException("The RSA Server CA key must be between 3072 and 4096 bits.");
				return;
			}

			using ECDsa ecdsa = certificateAuthority.GetECDsaPrivateKey();
			if (ecdsa is not ECDsaCng ecdsaCng ||
				ecdsaCng.Key.ExportPolicy != CngExportPolicies.None ||
				ecdsaCng.Key.KeyUsage != CngKeyUsages.Signing ||
				ecdsa.KeySize != 256 ||
				!string.Equals(
					ecdsa.ExportParameters(false).Curve.Oid.Value,
					ECCurve.NamedCurves.nistP256.Oid.Value,
					StringComparison.Ordinal))
				throw new CryptographicException(
					"The Server CA must use a non-exportable, signing-only ECDSA P-256 CNG key or an approved RSA CNG key.");
		}

		private static bool IsHex(string value)
		{
			foreach (char character in value)
			{
				if (!Uri.IsHexDigit(character))
					return false;
			}

			return true;
		}
	}
}
