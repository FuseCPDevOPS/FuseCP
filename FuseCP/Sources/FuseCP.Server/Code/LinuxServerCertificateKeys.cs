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

namespace FuseCP.Server
{
	[SupportedOSPlatform("linux")]
	internal static class LinuxServerCertificateKeys
	{
		internal static ServerCertificateSigningRequest Create(string directory)
		{
			LinuxServerFileSecurity.ValidateConfigurationDirectory(directory);
			Guid keyId = Guid.NewGuid();
			string path = GetPath(directory, keyId);
			using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			var request = new CertificateRequest("CN=FuseCP Server", key, HashAlgorithmName.SHA384);
			byte[] csr = request.CreateSigningRequest();
			byte[] privateKey = key.ExportPkcs8PrivateKey();
			bool created = false;
			try
			{
				using (var stream = new FileStream(path, new FileStreamOptions
				{
					Mode = FileMode.CreateNew,
					Access = FileAccess.Write,
					Share = FileShare.None,
					UnixCreateMode = System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite
				}))
				{
					created = true;
					stream.Write(privateKey);
					stream.Flush(flushToDisk: true);
				}
				LinuxServerFileSecurity.ValidatePrivateFile(path);
				LinuxServerFileSecurity.FlushDirectory(directory);
				return new ServerCertificateSigningRequest { KeyId = keyId, Request = csr };
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) &&
				!(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				if (created)
				{
					try
					{
						File.Delete(path);
						LinuxServerFileSecurity.FlushDirectory(directory);
					}
					catch (Exception cleanupException) when (!(cleanupException is OutOfMemoryException) &&
						!(cleanupException is StackOverflowException) && !(cleanupException is AccessViolationException))
					{
						throw new AggregateException("Server key creation failed and the partial key could not be deleted.", ex, cleanupException);
					}
				}
				throw;
			}
			finally
			{
				CryptographicOperations.ZeroMemory(privateKey);
			}
		}

		internal static void Delete(string directory, Guid keyId)
		{
			LinuxServerFileSecurity.ValidateConfigurationDirectory(directory);
			string path = GetPath(directory, keyId);
			LinuxServerFileSecurity.ValidatePrivateFile(path);
			File.Delete(path);
			LinuxServerFileSecurity.FlushDirectory(directory);
		}

		internal static ECDsa Open(string directory, Guid keyId)
		{
			LinuxServerFileSecurity.ValidateConfigurationDirectory(directory);
			string path = GetPath(directory, keyId);
			LinuxServerFileSecurity.ValidatePrivateFile(path);
			byte[] privateKey = File.ReadAllBytes(path);
			try
			{
				ECDsa key = ECDsa.Create();
				try
				{
					key.ImportPkcs8PrivateKey(privateKey, out int bytesRead);
					if (bytesRead != privateKey.Length || key.KeySize != 384 ||
						key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP384.Oid.Value)
						throw new CryptographicException("The Server private key must be an ECDSA P-384 key.");
					return key;
				}
				catch
				{
					key.Dispose();
					throw;
				}
			}
			finally
			{
				CryptographicOperations.ZeroMemory(privateKey);
			}
		}

		private static string GetPath(string directory, Guid keyId)
		{
			if (keyId == Guid.Empty)
				throw new ArgumentException("A Server certificate key identifier is required.", nameof(keyId));
			return Path.Combine(directory, $"server-key-{keyId:N}.pk8");
		}
	}
}
