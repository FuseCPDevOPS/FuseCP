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

namespace FuseCP.Server
{
	public static class LinuxServerServiceConfiguration
	{
		public static void Validate(string password, int? httpPort, int? httpsPort,
			bool hasUnsupportedEndpoint, bool allowInsecureHttp, string certificateFile,
			string certificatePassword, string certificateKeyFile, string applicationUrls)
		{
			if (string.IsNullOrWhiteSpace(password))
				throw new InvalidOperationException("Linux Server requires a configured Server password.");
			if (hasUnsupportedEndpoint || httpPort.HasValue == httpsPort.HasValue ||
				string.IsNullOrWhiteSpace(applicationUrls) || applicationUrls.Contains(';'))
				throw new InvalidOperationException("Linux Server requires exactly one HTTP or HTTPS endpoint.");

			int port = httpPort.GetValueOrDefault(httpsPort.GetValueOrDefault());
			if (port < 1 || port > 65535)
				throw new InvalidOperationException("Linux Server requires a valid TCP port.");

			if (httpPort.HasValue)
			{
				if (!allowInsecureHttp)
					throw new InvalidOperationException("HTTP requires explicit LinuxServer:AllowInsecureHttp consent.");
				Console.Error.WriteLine("WARNING: Linux Server is running as root over unencrypted HTTP.");
				return;
			}

			if (string.IsNullOrWhiteSpace(certificateFile) || !Path.IsPathFullyQualified(certificateFile) ||
				string.IsNullOrEmpty(certificatePassword))
				throw new InvalidOperationException("HTTPS requires an absolute certificate file and its password.");
			if (!string.IsNullOrEmpty(certificateKeyFile))
			{
				if (!Path.IsPathFullyQualified(certificateKeyFile))
					throw new InvalidOperationException("The certificate password file path must be absolute.");
				certificatePassword = File.ReadAllText(certificateKeyFile).Trim();
			}

			try
			{
				using var certificate = X509CertificateLoader.LoadPkcs12FromFile(certificateFile, certificatePassword);
				ValidateCertificate(certificate, null!);
			}
			catch (CryptographicException ex)
			{
				throw new InvalidOperationException("Unable to load the Server certificate and private key.", ex);
			}
		}

		public static void ValidateCertificate(X509Certificate2 certificate, string host)
		{
			if (!certificate.HasPrivateKey || certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow ||
				certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
				throw new InvalidOperationException("The Server certificate must have a private key and be currently valid.");
			if (host != null && !certificate.MatchesHostname(host, allowWildcards: true, allowCommonName: false))
				throw new InvalidOperationException("The Server certificate must match the specified hostname or IP address.");
			foreach (var usage in certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>())
			{
				if (!usage.EnhancedKeyUsages.Cast<Oid>().Any(oid =>
					oid.Value == "1.3.6.1.5.5.7.3.1" || oid.Value == "2.5.29.37.0"))
					throw new InvalidOperationException("The Server certificate must permit TLS server authentication.");
			}
		}
	}
}
