// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FuseCP.Server
{
	[SupportedOSPlatform("linux")]
	internal sealed class LinuxServerLiveCertificate : IDisposable
	{
		private const int MaximumCertificateBytes = 4 * 1024 * 1024;
		private readonly object sync = new();
		private readonly string path;
		private readonly string password;
		private readonly List<X509Certificate2> certificates = new();
		private byte[] currentHash;
		private bool disposed;

		internal LinuxServerLiveCertificate(string path, string password)
		{
			this.path = path;
			this.password = password;
		}

		internal X509Certificate2 GetCertificate()
		{
			lock (sync)
			{
				ObjectDisposedException.ThrowIf(disposed, this);
				LinuxServerFileSecurity.ValidatePrivateFile(path);
				using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
				if (stream.Length <= 0 || stream.Length > MaximumCertificateBytes)
					throw new InvalidDataException("The Server certificate file has an invalid size.");
				byte[] data = new byte[checked((int)stream.Length)];
				try
				{
					stream.ReadExactly(data);
					byte[] hash = SHA256.HashData(data);
					if (currentHash != null && CryptographicOperations.FixedTimeEquals(currentHash, hash))
						return certificates[certificates.Count - 1];
					X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(data, password);
					try
					{
						LinuxServerServiceConfiguration.ValidateCertificate(certificate, null);
						certificates.Add(certificate);
						currentHash = hash;
						return certificate;
					}
					catch
					{
						certificate.Dispose();
						throw;
					}
				}
				finally
				{
					CryptographicOperations.ZeroMemory(data);
				}
			}
		}

		public void Dispose()
		{
			lock (sync)
			{
				if (disposed)
					return;
				disposed = true;
				foreach (X509Certificate2 certificate in certificates)
					certificate.Dispose();
				certificates.Clear();
			}
		}
	}
}
