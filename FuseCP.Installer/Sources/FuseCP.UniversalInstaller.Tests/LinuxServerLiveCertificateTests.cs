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
using FuseCP.Server;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Unix.Native;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxServerLiveCertificateTests
{
	[TestMethod]
	public void ReloadsValidReplacementAndRejectsUnsafeOrInvalidFiles()
	{
		if (!System.OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for Server certificate reload tests.");
			return;
		}
		VerifyReload();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyReload()
	{
		string root = LinuxServerCertificateKeysTests.CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		string path = Path.Combine(directory, "server.pfx");
		const string password = "test-pfx-password";
		try
		{
			using ECDsa firstKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			using ECDsa secondKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			using X509Certificate2 first = SelfSigned(firstKey);
			using X509Certificate2 second = SelfSigned(secondKey);
			WritePrivate(path, first.Export(X509ContentType.Pkcs12, password));
			using var selector = new LinuxServerLiveCertificate(path, password);
			X509Certificate2 original = selector.GetCertificate();
			Assert.AreEqual(first.GetCertHashString(HashAlgorithmName.SHA256),
				original.GetCertHashString(HashAlgorithmName.SHA256));
			Assert.AreSame(original, selector.GetCertificate());

			Replace(path, second.Export(X509ContentType.Pkcs12, password));
			X509Certificate2 replacement = selector.GetCertificate();
			Assert.AreEqual(second.GetCertHashString(HashAlgorithmName.SHA256),
				replacement.GetCertHashString(HashAlgorithmName.SHA256));
			Assert.IsTrue(original.HasPrivateKey, "The previous certificate must remain usable by existing connections.");

			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
			Assert.ThrowsExactly<InvalidOperationException>(() => selector.GetCertificate());
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			Replace(path, new byte[] { 1, 2, 3 });
			Assert.ThrowsExactly<CryptographicException>(() => selector.GetCertificate());
			using X509Certificate2 expired = SelfSigned(secondKey, expired: true);
			Replace(path, expired.Export(X509ContentType.Pkcs12, password));
			Assert.ThrowsExactly<InvalidOperationException>(() => selector.GetCertificate());
			Replace(path, first.Export(X509ContentType.Pkcs12, password));
			Assert.AreEqual(first.GetCertHashString(HashAlgorithmName.SHA256),
				selector.GetCertificate().GetCertHashString(HashAlgorithmName.SHA256));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	private static X509Certificate2 SelfSigned(ECDsa key, bool expired = false)
	{
		var request = new CertificateRequest("CN=server.example.test", key, HashAlgorithmName.SHA384);
		var names = new SubjectAlternativeNameBuilder();
		names.AddDnsName("server.example.test");
		request.CertificateExtensions.Add(names.Build());
		return expired
			? request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1))
			: request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
	}

	[SupportedOSPlatform("linux")]
	private static void WritePrivate(string path, byte[] bytes)
	{
		using var file = new FileStream(path, new FileStreamOptions
		{
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
		});
		file.Write(bytes);
	}

	[SupportedOSPlatform("linux")]
	private static void Replace(string path, byte[] bytes)
	{
		string replacement = path + ".new";
		WritePrivate(replacement, bytes);
		File.Move(replacement, path, overwrite: true);
	}
}
