// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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
	public void CredentialAclRejectsUnexpectedOrMalformedEntries()
	{
		if (!OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required for the credential ACL test.");
			return;
		}
		VerifyCredentialAcl();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyCredentialAcl()
	{
		byte[] acl = CreateCredentialAcl(65534);
		Assert.IsTrue(LinuxServerCertificateSigner.IsExpectedCredentialAcl(acl, 65534));
		Assert.IsFalse(LinuxServerCertificateSigner.IsExpectedCredentialAcl(acl, 65533));
		Assert.IsFalse(LinuxServerCertificateSigner.IsExpectedCredentialAcl(acl.AsSpan(0, 43), 65534));
		foreach (int offset in new[] { 0, 4, 6, 12, 14, 20, 22, 28, 30, 36, 38 })
		{
			byte[] invalid = (byte[])acl.Clone();
			invalid[offset] ^= 1;
			Assert.IsFalse(LinuxServerCertificateSigner.IsExpectedCredentialAcl(invalid, 65534),
				$"Unexpected ACL accepted after changing byte {offset}.");
		}
	}

	[TestMethod]
	public void CredentialReaderRequiresRootOwnedFileAndExactSignerAcl()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for the credential ACL test.");
			return;
		}
		VerifyCredentialReader();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyCredentialReader()
	{
		string root = LinuxServerCertificateKeysTests.CreateFixture();
		string credential = Path.Combine(root, "credential");
		const uint signerUid = 65534;
		try
		{
			File.WriteAllText(credential, "fixture");
			SetCredentialAcl(credential, CreateCredentialAcl(signerUid));
			CollectionAssert.AreEqual(System.Text.Encoding.UTF8.GetBytes("fixture"),
				LinuxServerCertificateSigner.ReadCredential(root, "credential", signerUid));

			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSigner.ReadCredential(root, "credential", 65533));
			Assert.AreEqual(0, RemoveXattr(credential, "system.posix_acl_access"));
			File.SetUnixFileMode(credential, UnixFileMode.UserRead | UnixFileMode.GroupRead);
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSigner.ReadCredential(root, "credential", signerUid));
			SetCredentialAcl(credential, CreateCredentialAcl(signerUid));
			File.SetUnixFileMode(credential, UnixFileMode.UserRead | UnixFileMode.UserWrite |
				UnixFileMode.GroupRead);
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSigner.ReadCredential(root, "credential", signerUid));
			SetCredentialAcl(credential, CreateCredentialAcl(signerUid));
			File.SetUnixFileMode(credential, UnixFileMode.UserRead | UnixFileMode.GroupRead);
			byte[] extraPrincipal = new byte[52];
			byte[] expectedAcl = CreateCredentialAcl(signerUid);
			Array.Copy(expectedAcl, 0, extraPrincipal, 0, 28);
			WriteAclEntry(extraPrincipal, 28, 8, 4, 65533);
			Array.Copy(expectedAcl, 28, extraPrincipal, 36, 16);
			SetCredentialAcl(credential, extraPrincipal);
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSigner.ReadCredential(root, "credential", signerUid));
			SetCredentialAcl(credential, CreateCredentialAcl(signerUid));
			Assert.AreEqual(0, Syscall.chown(credential, (int)signerUid, 0));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSigner.ReadCredential(root, "credential", signerUid));
			Assert.AreEqual(0, Syscall.chown(credential, 0, 0));
			SetCredentialAcl(credential, CreateCredentialAcl(signerUid));
			string hardLink = Path.Combine(root, "hardlink");
			Assert.AreEqual(0, Syscall.link(credential, hardLink));
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSigner.ReadCredential(root, "credential", signerUid));
			File.Delete(hardLink);
			File.CreateSymbolicLink(Path.Combine(root, "link"), credential);
			Assert.Throws<IOException>(() =>
				LinuxServerCertificateSigner.ReadCredential(root, "link", signerUid));
			File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite |
				UnixFileMode.UserExecute | UnixFileMode.GroupWrite);
			Assert.Throws<InvalidOperationException>(() =>
				LinuxServerCertificateSigner.ReadCredential(root, "credential", signerUid));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	private static byte[] CreateCredentialAcl(uint signerUid)
	{
		byte[] acl = new byte[44];
		BinaryPrimitives.WriteUInt32LittleEndian(acl, 2);
		WriteAclEntry(acl, 4, 1, 4, uint.MaxValue);
		WriteAclEntry(acl, 12, 2, 4, signerUid);
		WriteAclEntry(acl, 20, 4, 0, uint.MaxValue);
		WriteAclEntry(acl, 28, 16, 4, uint.MaxValue);
		WriteAclEntry(acl, 36, 32, 0, uint.MaxValue);
		return acl;
	}

	private static void WriteAclEntry(byte[] acl, int offset, ushort tag, ushort permissions, uint id)
	{
		BinaryPrimitives.WriteUInt16LittleEndian(acl.AsSpan(offset), tag);
		BinaryPrimitives.WriteUInt16LittleEndian(acl.AsSpan(offset + 2), permissions);
		BinaryPrimitives.WriteUInt32LittleEndian(acl.AsSpan(offset + 4), id);
	}

	private static void SetCredentialAcl(string path, byte[] acl)
	{
		if (SetXattr(path, "system.posix_acl_access", acl, (nuint)acl.Length, 0) != 0)
			throw new IOException($"Could not set test credential ACL (errno {Marshal.GetLastPInvokeError()}).");
	}

	[DllImport("libc", EntryPoint = "setxattr", SetLastError = true)]
	private static extern int SetXattr(string path, string name, byte[] value, nuint size, int flags);

	[DllImport("libc", EntryPoint = "removexattr", SetLastError = true)]
	private static extern int RemoveXattr(string path, string name);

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

	[TestMethod]
	public async Task ServesAuthorityInfoAndLegacySignRequestsToConfiguredPeer()
	{
		if (!OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for the isolated signer socket test.");
			return;
		}
		await VerifyAuthorityInfo();
	}

	[SupportedOSPlatform("linux")]
	private static async Task VerifyAuthorityInfo()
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
				ServerCertificateAuthorityInfoResponse authorityInfo = RequestAuthorityInfo(path);
				Assert.IsTrue(string.IsNullOrEmpty(authorityInfo.Error));
				CollectionAssert.AreEqual(authority.RawData, authorityInfo.AuthorityCertificate);
				Assert.AreEqual(authority.Thumbprint, authorityInfo.AuthorityThumbprint);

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

				ServerCertificateSignResponse unsupported = RequestRaw(path, "{\"operation\":\"RevokeEverything\"}");
				Assert.IsFalse(string.IsNullOrEmpty(unsupported.Error));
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

	private static ServerCertificateAuthorityInfoResponse RequestAuthorityInfo(string path)
	{
		using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
		socket.Connect(new UnixDomainSocketEndPoint(path));
		using var stream = new NetworkStream(socket, ownsSocket: false) { ReadTimeout = 10000, WriteTimeout = 10000 };
		ServerCertificateSignerProtocol.WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(
			new ServerCertificateAuthorityInfoRequest()));
		return JsonSerializer.Deserialize<ServerCertificateAuthorityInfoResponse>(
			ServerCertificateSignerProtocol.ReadMessage(stream));
	}

	private static ServerCertificateSignResponse RequestRaw(string path, string json)
	{
		using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
		socket.Connect(new UnixDomainSocketEndPoint(path));
		using var stream = new NetworkStream(socket, ownsSocket: false) { ReadTimeout = 10000, WriteTimeout = 10000 };
		ServerCertificateSignerProtocol.WriteMessage(stream, System.Text.Encoding.UTF8.GetBytes(json));
		return JsonSerializer.Deserialize<ServerCertificateSignResponse>(ServerCertificateSignerProtocol.ReadMessage(stream));
	}
}
