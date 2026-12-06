// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.EnterpriseServer;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Unix.Native;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxServerCertificateSignerTests
{
	[TestMethod]
	public async Task SignsOnlyValidRequestsAndContinuesAfterAnError()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for the isolated signer socket test.");
			return;
		}
		await VerifySigning();
	}

	[SupportedOSPlatform("linux")]
	private static async Task VerifySigning()
	{
		string root = LinuxServerCertificateKeysTests.CreateFixture();
		string path = Path.Combine(root, "etc", "server", "signer.sock");
		byte[] password = RandomNumberGenerator.GetBytes(32);
		using var cancellation = new CancellationTokenSource();
		try
		{
			LinuxServerCertificateAuthority.Create(password, out byte[] publicCertificate, out byte[] encryptedKey);
			using X509Certificate2 authority = LinuxServerCertificateAuthority.Open(publicCertificate, encryptedKey, password);
			using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			listener.Bind(new UnixDomainSocketEndPoint(path));
			listener.Listen(8);
			Task server = LinuxServerCertificateSigner.ServeAsync(listener, authority, 0, cancellation.Token);
			try
			{
				ServerCertificateSignResponse failure = Request(path, new ServerCertificateSignRequest
				{
					ServerUrl = "https://server.example.test",
					CertificateSigningRequest = new byte[] { 1, 2, 3 },
					DiscoveredAddresses = Array.Empty<string>()
				});
				Assert.IsFalse(string.IsNullOrEmpty(failure.Error));
				using ECDsa serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
				byte[] csr = new CertificateRequest("CN=ignored", serverKey, HashAlgorithmName.SHA384).CreateSigningRequest();
				var url = new Uri("https://server.example.test:9003");
				string[] addresses = { "192.0.2.42" };
				ServerCertificateSignResponse response = Request(path, new ServerCertificateSignRequest
				{
					ServerUrl = url.AbsoluteUri,
					CertificateSigningRequest = csr,
					DiscoveredAddresses = addresses
				});
				Assert.IsNull(response.Error);
				ServerCertificateSignerProtocol.ValidateResponse(response, csr, url, addresses, authority.Thumbprint);
			}
			finally
			{
				cancellation.Cancel();
				await server;
			}
		}
		finally
		{
			CryptographicOperations.ZeroMemory(password);
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task RejectsUnconfiguredPeerAndRootServiceIdentity()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for the isolated signer socket test.");
			return;
		}
		await VerifyPeerRejection();
	}

	[SupportedOSPlatform("linux")]
	private static async Task VerifyPeerRejection()
	{
		Assert.Throws<InvalidOperationException>(() =>
			LinuxServerCertificateSigner.RunAsService(new[] { "--enterprise-uid", "0" }));
		string root = Path.Combine("/run", $"fusecp-signer-test-{Guid.NewGuid():N}");
		const UnixFileMode directoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
			UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
			UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
		Directory.CreateDirectory(root, directoryMode);
		File.SetUnixFileMode(root, directoryMode);
		string path = Path.Combine(root, "signer.sock");
		byte[] password = RandomNumberGenerator.GetBytes(32);
		using var cancellation = new CancellationTokenSource();
		try
		{
			LinuxServerCertificateAuthority.Create(password, out byte[] certificate, out byte[] encryptedKey);
			using X509Certificate2 authority = LinuxServerCertificateAuthority.Open(certificate, encryptedKey, password);
			using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			listener.Bind(new UnixDomainSocketEndPoint(path));
			listener.Listen(8);
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
				UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite);
			Task server = LinuxServerCertificateSigner.ServeAsync(listener, authority, 0, cancellation.Token);
			try
			{
				var start = new ProcessStartInfo("setpriv")
				{
					RedirectStandardError = true,
					UseShellExecute = false
				};
				foreach (string argument in new[]
				{
					"--reuid=65534", "--regid=65534", "--clear-groups", "python3", "-c",
					"import socket,sys; s=socket.socket(socket.AF_UNIX); s.settimeout(10); s.connect(sys.argv[1]); sys.exit(0 if not s.recv(1) else 2)",
					path
				})
					start.ArgumentList.Add(argument);
				using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the peer test process.");
				try
				{
					await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
					Assert.AreEqual(0, process.ExitCode, await process.StandardError.ReadToEndAsync());
				}
				finally
				{
					if (!process.HasExited)
					{
						process.Kill();
						process.WaitForExit();
					}
				}
				ServerCertificateSignResponse response = Request(path, new ServerCertificateSignRequest
				{
					ServerUrl = "https://server.example.test",
					CertificateSigningRequest = new byte[] { 1, 2, 3 },
					DiscoveredAddresses = Array.Empty<string>()
				});
				Assert.IsFalse(string.IsNullOrEmpty(response.Error));
			}
			finally
			{
				cancellation.Cancel();
				await server;
			}
		}
		finally
		{
			CryptographicOperations.ZeroMemory(password);
			Directory.Delete(root, recursive: true);
		}
	}

	private static ServerCertificateSignResponse Request(string path, ServerCertificateSignRequest request)
	{
		using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
		socket.Connect(new UnixDomainSocketEndPoint(path));
		using var stream = new NetworkStream(socket, ownsSocket: false) { ReadTimeout = 10000, WriteTimeout = 10000 };
		ServerCertificateSignerProtocol.WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(request));
		return JsonSerializer.Deserialize<ServerCertificateSignResponse>(ServerCertificateSignerProtocol.ReadMessage(stream));
	}
}
