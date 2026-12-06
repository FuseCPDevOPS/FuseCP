// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.Server;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Extensions.Hosting;
using Mono.Unix.Native;
using ServerCertificateActivationPipeRequest = FuseCP.Providers.OS.ServerCertificateActivationPipeRequest;
using ServerCertificateActivationPipeResponse = FuseCP.Providers.OS.ServerCertificateActivationPipeResponse;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxServerCertificateKeysTests
{
	[TestMethod]
	public async Task ActivatorStartupFailureIsReturnedToServiceManager()
	{
		if (!System.OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for activator startup tests.");
			return;
		}
		await VerifyActivatorStartupFailure();
	}

	[SupportedOSPlatform("linux")]
	private static async Task VerifyActivatorStartupFailure()
	{
		string root = CreateFixture();
		try
		{
			string directory = Path.Combine(root, "etc", "server");
			File.WriteAllText(Path.Combine(directory, "appsettings.json"), "{}");
			File.WriteAllText(Path.Combine(directory, "appsettings.hardened.json"),
				"{\"LinuxServer\":{\"LiveCertificateReload\":false}}");
			using IHost host = LinuxServerCertificateActivatorService.BuildHost(directory);
			Task run = Task.Run(() => LinuxServerCertificateActivatorService.RunHost(host));
			if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(15))) != run)
			{
				await host.StopAsync();
				Assert.Fail("The failed activator did not stop.");
			}
			InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => run);
			StringAssert.Contains(error.Message, "requires live certificate reload");
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public async Task HostsIdentifiedOperationsOnPrivateUnixSocket()
	{
		if (!System.OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for activator socket tests.");
			return;
		}
		await VerifyActivatorSocketHost();
	}

	[SupportedOSPlatform("linux")]
	private static async Task VerifyActivatorSocketHost()
	{
		string root = CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		string path = Path.Combine(directory, "server.pfx");
		string socketPath = Path.Combine(directory, "activator.sock");
		const string password = "test-pfx-password";
		using var cancellation = new CancellationTokenSource();
		var listener = new TcpListener(IPAddress.Loopback, 0);
		Task server = null;
		int failStatus = 0;
		IHost host = null;
		try
		{
			using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			var request = new CertificateRequest("CN=server.example.test", key, HashAlgorithmName.SHA384);
			using X509Certificate2 certificate = request.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
			using (var file = new FileStream(path, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
			}))
				file.Write(certificate.Export(X509ContentType.Pkcs12, password));
			listener.Start();
			string url = $"https://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}/";
			server = Task.Run(async () =>
			{
				while (!cancellation.IsCancellationRequested)
				{
					try
					{
						using TcpClient client = await listener.AcceptTcpClientAsync(cancellation.Token);
						using X509Certificate2 activeCertificate = X509CertificateLoader.LoadPkcs12FromFile(path, password);
						using var stream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
						await stream.AuthenticateAsServerAsync(activeCertificate);
						using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
						string line;
						do
						{
							line = await reader.ReadLineAsync(cancellation.Token)
								?? throw new EndOfStreamException("The TLS probe ended before its HTTP headers.");
						} while (line.Length != 0);
						string body = Volatile.Read(ref failStatus) != 0 ? "invalid" : "<definitions/>";
						byte[] response = Encoding.ASCII.GetBytes(
							$"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
						await stream.WriteAsync(response, cancellation.Token);
					}
					catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
					catch (SocketException) when (cancellation.IsCancellationRequested) { break; }
					catch (ObjectDisposedException) when (cancellation.IsCancellationRequested) { break; }
				}
			});
			File.WriteAllText(Path.Combine(directory, "appsettings.json"), JsonSerializer.Serialize(new
			{
				applicationUrls = url,
				LinuxServer = new { LiveCertificateReload = true },
				ServerCertificate = new { File = path, Password = password }
			}));
			File.WriteAllText(Path.Combine(directory, "appsettings.hardened.json"), "{}");
			host = LinuxServerCertificateActivatorService.BuildHost(directory, socketPath);
			await host.StartAsync();
			for (int attempt = 0; attempt < 100 &&
				(!LinuxServerFileSecurity.Exists(socketPath) ||
				 File.GetUnixFileMode(socketPath) != (UnixFileMode.UserRead | UnixFileMode.UserWrite)); attempt++)
				await Task.Delay(50);
			Assert.IsTrue(LinuxServerFileSecurity.Exists(socketPath), "The activator socket did not become ready.");
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(socketPath));
			var operation = new ServerCertificateActivationPipeRequest
			{
				Operation = "prepare-helper-identity",
				OperationId = Guid.NewGuid(),
				ServerUrl = url
			};
			ServerCertificateActivationPipeResponse prepared = SendActivatorRequest(socketPath, operation);
			prepared.EnsureAcknowledgedHelper(operation.Operation, operation.OperationId, prepared.HelperIdentity);
			operation.HelperIdentity = prepared.HelperIdentity;
			operation.Operation = "enable-coordination-identified";
			SendActivatorRequest(socketPath, operation).EnsureAcknowledgedHelper(
				operation.Operation, operation.OperationId, operation.HelperIdentity);
			operation.Operation = "status-identified";
			ServerCertificateActivationPipeResponse status = SendActivatorRequest(socketPath, operation);
			status.EnsureAcknowledgedHelper(operation.Operation, operation.OperationId, operation.HelperIdentity);
			Assert.AreEqual(certificate.GetCertHashString(HashAlgorithmName.SHA256), status.CertificateFingerprint);
			Assert.AreEqual(0, status.RetainedJournalVersion);
			var issuedKey = LinuxServerCertificateKeys.Create(directory);
			var csr = CertificateRequest.LoadSigningRequest(issuedKey.Request, HashAlgorithmName.SHA384);
			using X509Certificate2 authority = ServerCertificateActivationValidationTests.CreateAuthority();
			using X509Certificate2 issued = ServerCertificateActivationValidationTests.Issue(authority, csr, "localhost", true);
			var activation = ServerCertificateActivationValidationTests.CreateRequest(authority, issued, new Uri(url));
			activation.KeyId = issuedKey.KeyId;
			activation.ExpectedPreviousCertificateFingerprint = status.CertificateFingerprint;
			operation.Operation = "activate-identified";
			operation.OperationId = Guid.NewGuid();
			Guid activationOperationId = operation.OperationId;
			operation.Activation = activation;
			ServerCertificateActivationPipeResponse activated = SendActivatorRequest(socketPath, operation);
			activated.EnsureAcknowledgedHelper(operation.Operation, operation.OperationId, operation.HelperIdentity);
			Assert.AreEqual(activation.CertificateFingerprint, activated.CertificateFingerprint);
			operation.Operation = "status-identified";
			operation.OperationId = Guid.NewGuid();
			status = SendActivatorRequest(socketPath, operation);
			status.EnsureAcknowledgedHelper(operation.Operation, operation.OperationId, operation.HelperIdentity);
			Assert.AreEqual(activationOperationId, status.ActivationOperationId);
			Assert.IsTrue(status.CanRollback);
			Assert.AreEqual(2, status.RetainedJournalVersion);
			operation.Operation = "rollback-identified";
			operation.ExpectedCertificateFingerprint = activation.CertificateFingerprint;
			Assert.IsFalse(string.IsNullOrEmpty(SendActivatorRequest(socketPath, operation).Error));
			operation.Operation = "fence-identified";
			operation.OperationId = activationOperationId;
			SendActivatorRequest(socketPath, operation).EnsureAcknowledgedHelper(
				operation.Operation, operation.OperationId, operation.HelperIdentity);
			operation.Operation = "rollback-identified";
			operation.ExpectedPreviousCertificateFingerprint = activation.ExpectedPreviousCertificateFingerprint;
			Assert.IsFalse(string.IsNullOrEmpty(SendActivatorRequest(socketPath, operation).Error));
			operation.RestoreActiveCertificate = true;
			ServerCertificateActivationPipeResponse restored = SendActivatorRequest(socketPath, operation);
			restored.EnsureAcknowledgedHelper(operation.Operation, operation.OperationId, operation.HelperIdentity);
			Assert.AreEqual(activation.ExpectedPreviousCertificateFingerprint, restored.PreviousCertificateFingerprint);
			for (int retry = 0; retry < 2; retry++)
			{
				ServerCertificateActivationPipeResponse settled = SendActivatorRequest(socketPath, operation);
				settled.EnsureAcknowledgedHelper(operation.Operation, operation.OperationId, operation.HelperIdentity);
				Assert.AreEqual(activation.CertificateFingerprint, settled.CertificateFingerprint);
				Assert.AreEqual(activation.ExpectedPreviousCertificateFingerprint, settled.PreviousCertificateFingerprint);
			}
			operation.ExpectedPreviousCertificateFingerprint = null;
			operation.RestoreActiveCertificate = false;
			operation.Operation = "status-identified";
			Volatile.Write(ref failStatus, 1);
			StringAssert.Contains(SendActivatorRequest(socketPath, operation).Error, "HTTPS endpoint");
			Volatile.Write(ref failStatus, 0);
			operation.HelperIdentity = Guid.NewGuid();
			Assert.IsFalse(string.IsNullOrEmpty(SendActivatorRequest(socketPath, operation).Error));
			await host.StopAsync();
			Assert.IsFalse(LinuxServerFileSecurity.Exists(socketPath));
			host.Dispose();
			host = null;
		}
		finally
		{
			if (host != null)
			{
				await host.StopAsync();
				host.Dispose();
			}
			cancellation.Cancel();
			listener.Stop();
			if (server != null)
				await server;
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("linux")]
	private static ServerCertificateActivationPipeResponse SendActivatorRequest(
		string path, ServerCertificateActivationPipeRequest request)
	{
		Socket socket = null;
		for (int attempt = 0; attempt < 100; attempt++)
		{
			socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			try
			{
				socket.Connect(new UnixDomainSocketEndPoint(path));
				break;
			}
			catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused && attempt < 99)
			{
				socket.Dispose();
				Thread.Sleep(50);
			}
			catch (SocketException)
			{
				socket.Dispose();
				throw;
			}
		}
		using (socket)
		{
			FuseCP.Providers.OS.LinuxServerCertificateActivationSocket.RequireRootPeer(socket);
			using var stream = new NetworkStream(socket, ownsSocket: false) { ReadTimeout = 10000, WriteTimeout = 10000 };
			byte[] message = JsonSerializer.SerializeToUtf8Bytes(request);
			Span<byte> header = stackalloc byte[4];
			BinaryPrimitives.WriteInt32LittleEndian(header, message.Length);
			stream.Write(header);
			stream.Write(message);
			stream.ReadExactly(header);
			int length = BinaryPrimitives.ReadInt32LittleEndian(header);
			if (length <= 0 || length > 128 * 1024)
				throw new InvalidDataException("The activator returned an invalid response length.");
			message = new byte[length];
			stream.ReadExactly(message);
			return JsonSerializer.Deserialize<ServerCertificateActivationPipeResponse>(message)
				?? throw new InvalidDataException("The activator returned an empty response.");
		}
	}

	[TestMethod]
	public void AuthenticatesLinuxActivatorSocketPeers()
	{
		if (!System.OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for activator socket tests.");
			return;
		}
		VerifyActivatorSocketPeers();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyActivatorSocketPeers()
	{
		string root = CreateFixture();
		try
		{
			string path = Path.Combine(root, "etc", "server", "test.sock");
			using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			listener.Bind(new UnixDomainSocketEndPoint(path));
			listener.Listen(1);
			using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			client.Connect(new UnixDomainSocketEndPoint(path));
			using Socket server = listener.Accept();
			FuseCP.Providers.OS.LinuxServerCertificateActivationSocket.RequireRootPeer(client);
			FuseCP.Providers.OS.LinuxServerCertificateActivationSocket.RequireRootPeer(server);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[TestMethod]
	public void DiscoversEligibleLinuxAddresses()
	{
		if (!System.OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required for address discovery.");
			return;
		}
		string[] addresses = LinuxServerCertificateAddresses.Discover();
		CollectionAssert.AreEqual(addresses, FuseCP.Providers.OS.ServerCertificateAddresses.Normalize(addresses));
	}

	[TestMethod]
	public void FiltersLinuxAddressFlagsAndRejectsMalformedMessages()
	{
		if (!System.OperatingSystem.IsLinux())
		{
			Assert.Inconclusive("Linux is required for address discovery.");
			return;
		}
		var interfaces = new HashSet<uint> { 2 };
		var addresses = new List<string>();
		LinuxServerCertificateAddresses.ParseDatagram(AddressMessage("192.0.2.1", 2, 0), interfaces, addresses);
		LinuxServerCertificateAddresses.ParseDatagram(AddressMessage("2001:db8::1", 2, 0), interfaces, addresses);
		LinuxServerCertificateAddresses.ParseDatagram(AddressMessage("2001:db8::2", 2, 1), interfaces, addresses);
		LinuxServerCertificateAddresses.ParseDatagram(AddressMessage("2001:db8::3", 2, 0x800), interfaces, addresses);
		LinuxServerCertificateAddresses.ParseDatagram(AddressMessage("192.0.2.2", 2, 0x40), interfaces, addresses);
		LinuxServerCertificateAddresses.ParseDatagram(AddressMessage("192.0.2.3", 2, 0x20), interfaces, addresses);
		LinuxServerCertificateAddresses.ParseDatagram(AddressMessage("192.0.2.4", 3, 0), interfaces, addresses);
		CollectionAssert.AreEqual(new[] { "192.0.2.1", "2001:db8::1" }, addresses);
		byte[] malformed = AddressMessage("192.0.2.1", 2, 0);
		malformed[24] = 3;
		Assert.ThrowsExactly<InvalidDataException>(() =>
			LinuxServerCertificateAddresses.ParseDatagram(malformed, interfaces, addresses));
	}

	private static byte[] AddressMessage(string value, uint interfaceIndex, uint flags)
	{
		IPAddress address = IPAddress.Parse(value);
		byte[] rawAddress = address.GetAddressBytes();
		int length = 16 + 8 + 4 + rawAddress.Length + 8;
		byte[] message = new byte[length];
		BitConverter.GetBytes(length).CopyTo(message, 0);
		BitConverter.GetBytes((ushort)20).CopyTo(message, 4);
		BitConverter.GetBytes(1u).CopyTo(message, 8);
		message[16] = address.AddressFamily == AddressFamily.InterNetwork ? (byte)2 : (byte)10;
		BitConverter.GetBytes(interfaceIndex).CopyTo(message, 20);
		BitConverter.GetBytes((ushort)(4 + rawAddress.Length)).CopyTo(message, 24);
		BitConverter.GetBytes((ushort)1).CopyTo(message, 26);
		rawAddress.CopyTo(message, 28);
		int flagsOffset = 28 + rawAddress.Length;
		BitConverter.GetBytes((ushort)8).CopyTo(message, flagsOffset);
		BitConverter.GetBytes((ushort)8).CopyTo(message, flagsOffset + 2);
		BitConverter.GetBytes(flags).CopyTo(message, flagsOffset + 4);
		return message;
	}

	[TestMethod]
	public void CreatesPrivateP384KeyMatchingCsr()
	{
		if (!System.OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for Server key storage tests.");
			return;
		}
		VerifyKeyCreation();
	}

	[TestMethod]
	public void PreparesOnlyVerifiedCertificateForRetainedKey()
	{
		if (!System.OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for Server key storage tests.");
			return;
		}
		VerifyActivationPreparation();
	}

	[TestMethod]
	public void PersistsHelperIdentityAndRejectsFencedOperations()
	{
		if (!System.OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for Server coordination tests.");
			return;
		}
		VerifyOperationFences();
	}

	[TestMethod]
	public void ActivatesAndRecoversCertificatesUsingDurableJournal()
	{
		if (!System.OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for Server certificate activation tests.");
			return;
		}
		VerifyCertificateTransaction();
	}

	[TestMethod]
	public void VerifiesRealTlsAndWsdlBeforeAcceptingActivation()
	{
		if (!System.OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for Server certificate activation tests.");
			return;
		}
		VerifyLiveCertificateProbe();
	}

	[TestMethod]
	public void DispatchesOnlyIdentifiedCertificateOperations()
	{
		if (!System.OperatingSystem.IsLinux() || Syscall.geteuid() != 0)
		{
			Assert.Inconclusive("Linux root is required for Server certificate activation tests.");
			return;
		}
		VerifyActivatorDispatch();
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyActivatorDispatch()
	{
		string root = CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		string path = Path.Combine(directory, "server.pfx");
		const string password = "test-pfx-password";
		try
		{
			using ECDsa oldKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			var oldRequest = new CertificateRequest("CN=old", oldKey, HashAlgorithmName.SHA384);
			using X509Certificate2 oldCertificate = oldRequest.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
			using (var file = new FileStream(path, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
			}))
				file.Write(oldCertificate.Export(X509ContentType.Pkcs12, password));
			var url = new Uri("https://server.example.test:9003/");
			var activator = new LinuxServerCertificateActivator(directory, path, password, url, (_, _) => { });
			var request = new ServerCertificateActivationPipeRequest
			{
				Operation = "prepare-helper-identity",
				OperationId = Guid.NewGuid(),
				ServerUrl = url.AbsoluteUri
			};
			request.ServerUrl = "https://other.example.test:9003/";
			Assert.ThrowsExactly<InvalidDataException>(() => activator.HandleRequest(request));
			request.ServerUrl = url.AbsoluteUri;
			ServerCertificateActivationPipeResponse prepared = activator.HandleRequest(request);
			prepared.EnsureAcknowledgedHelper(request.Operation, request.OperationId, prepared.HelperIdentity);
			request.HelperIdentity = Guid.NewGuid();
			request.Operation = "enable-coordination-identified";
			Assert.ThrowsExactly<InvalidOperationException>(() => activator.HandleRequest(request));
			request.HelperIdentity = prepared.HelperIdentity;
			activator.HandleRequest(request).EnsureAcknowledgedHelper(request.Operation, request.OperationId, request.HelperIdentity);
			request.Operation = "activate";
			Assert.ThrowsExactly<InvalidDataException>(() => activator.HandleRequest(request));

			var key = LinuxServerCertificateKeys.Create(directory);
			var csr = CertificateRequest.LoadSigningRequest(key.Request, HashAlgorithmName.SHA384);
			using X509Certificate2 authority = ServerCertificateActivationValidationTests.CreateAuthority();
			using X509Certificate2 issued = ServerCertificateActivationValidationTests.Issue(authority, csr, "server.example.test", true);
			request.Activation = ServerCertificateActivationValidationTests.CreateRequest(authority, issued, url);
			request.Activation.KeyId = key.KeyId;
			request.Activation.ExpectedPreviousCertificateFingerprint = oldCertificate.GetCertHashString(HashAlgorithmName.SHA256);
			request.Operation = "fence-identified";
			request.OperationId = Guid.NewGuid();
			activator.HandleRequest(request).EnsureAcknowledgedHelper(request.Operation, request.OperationId, request.HelperIdentity);
			request.Operation = "activate-identified";
			Assert.ThrowsExactly<InvalidOperationException>(() => activator.HandleRequest(request));
			request.OperationId = Guid.NewGuid();
			ServerCertificateActivationPipeResponse activated = activator.HandleRequest(request);
			Guid activationOperationId = request.OperationId;
			activated.EnsureAcknowledgedHelper(request.Operation, request.OperationId, request.HelperIdentity);
			Assert.AreEqual(request.Activation.CertificateFingerprint, activated.CertificateFingerprint);
			request.Operation = "status-identified";
			request.OperationId = Guid.NewGuid();
			ServerCertificateActivationPipeResponse status = activator.HandleRequest(request);
			status.EnsureAcknowledgedHelper(request.Operation, request.OperationId, request.HelperIdentity);
			Assert.IsTrue(status.CanRollback);
			Assert.AreEqual(activationOperationId, status.ActivationOperationId);
			request.Operation = "rollback-identified";
			request.OperationId = Guid.NewGuid();
			request.ExpectedCertificateFingerprint = activated.CertificateFingerprint;
			Assert.ThrowsExactly<InvalidOperationException>(() => activator.HandleRequest(request));
			request.Operation = "fence-identified";
			request.OperationId = activationOperationId;
			activator.HandleRequest(request).EnsureAcknowledgedHelper(request.Operation, request.OperationId, request.HelperIdentity);
			request.Operation = "rollback-identified";
			request.OperationId = Guid.NewGuid();
			ServerCertificateActivationPipeResponse rolledBack = activator.HandleRequest(request);
			rolledBack.EnsureAcknowledgedHelper(request.Operation, request.OperationId, request.HelperIdentity);
			Assert.AreEqual(request.Activation.ExpectedPreviousCertificateFingerprint, rolledBack.PreviousCertificateFingerprint);
			request.Operation = "status-identified";
			Assert.IsFalse(activator.HandleRequest(request).CanRollback);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyLiveCertificateProbe()
	{
		string root = CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		string path = Path.Combine(directory, "server.pfx");
		const string password = "test-pfx-password";
		using var cancellation = new CancellationTokenSource();
		var listener = new TcpListener(IPAddress.Loopback, 0);
		Task server = null;
		int failIssued = 0;
		int servePrevious = 0;
		try
		{
			using ECDsa oldKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			var oldRequest = new CertificateRequest("CN=localhost", oldKey, HashAlgorithmName.SHA384);
			using X509Certificate2 oldCertificate = oldRequest.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
			using (var file = new FileStream(path, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
			}))
				file.Write(oldCertificate.Export(X509ContentType.Pkcs12, password));

			var key = LinuxServerCertificateKeys.Create(directory);
			var csr = CertificateRequest.LoadSigningRequest(key.Request, HashAlgorithmName.SHA384);
			using X509Certificate2 authority = ServerCertificateActivationValidationTests.CreateAuthority();
			using X509Certificate2 issued = ServerCertificateActivationValidationTests.Issue(authority, csr, "localhost", true);
			string issuedFingerprint = issued.GetCertHashString(HashAlgorithmName.SHA256);
			listener.Start();
			int port = ((IPEndPoint)listener.LocalEndpoint).Port;
			var url = new Uri($"https://localhost:{port}/");
			var request = ServerCertificateActivationValidationTests.CreateRequest(authority, issued, url);
			request.KeyId = key.KeyId;
			request.ExpectedPreviousCertificateFingerprint = oldCertificate.GetCertHashString(HashAlgorithmName.SHA256);
			server = Task.Run(async () =>
			{
				while (!cancellation.IsCancellationRequested)
				{
					try
					{
						using TcpClient client = await listener.AcceptTcpClientAsync(cancellation.Token);
						using X509Certificate2 certificate = Volatile.Read(ref servePrevious) != 0
							? X509CertificateLoader.LoadPkcs12(oldCertificate.Export(X509ContentType.Pkcs12, password), password)
							: X509CertificateLoader.LoadPkcs12FromFile(path, password);
						using var stream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
						await stream.AuthenticateAsServerAsync(certificate);
						using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
						string line;
						do
						{
							line = await reader.ReadLineAsync(cancellation.Token)
								?? throw new EndOfStreamException("The TLS probe ended before its HTTP headers.");
						} while (line.Length != 0);
						string body = Volatile.Read(ref failIssued) != 0 &&
							certificate.GetCertHashString(HashAlgorithmName.SHA256) == issuedFingerprint
							? "invalid" : "<definitions/>";
						byte[] response = Encoding.ASCII.GetBytes(
							$"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
						await stream.WriteAsync(response, cancellation.Token);
					}
					catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
					catch (SocketException) when (cancellation.IsCancellationRequested) { break; }
					catch (ObjectDisposedException) when (cancellation.IsCancellationRequested) { break; }
					catch (IOException) when (Volatile.Read(ref servePrevious) != 0) { }
					catch (AuthenticationException) when (Volatile.Read(ref servePrevious) != 0) { }
				}
			});
			var fence = new LinuxServerCertificateOperationFence(directory);
			Guid identity = fence.PrepareIdentity();
			fence.EnableWithIdentity(identity);
			var transaction = new LinuxServerCertificateTransaction(directory, path, password, url);
			Guid activationOperationId = Guid.NewGuid();
			transaction.Activate(identity, activationOperationId, request);
			Assert.IsTrue(transaction.GetStatus(identity).CanRollback);
			Volatile.Write(ref servePrevious, 1);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.GetStatus(identity));
			Volatile.Write(ref servePrevious, 0);
			Volatile.Write(ref failIssued, 1);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.GetStatus(identity));
			Volatile.Write(ref failIssued, 0);
			fence.FenceForHelper(identity, activationOperationId);
			transaction.Rollback(identity, Guid.NewGuid(), issuedFingerprint);

			Volatile.Write(ref failIssued, 1);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Activate(identity, Guid.NewGuid(), request));
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, transaction.GetStatus(identity).CurrentCertificateFingerprint);
			Assert.IsFalse(transaction.GetStatus(identity).CanRollback);
		}
		finally
		{
			cancellation.Cancel();
			listener.Stop();
			if (server != null)
				server.GetAwaiter().GetResult();
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyCertificateTransaction()
	{
		string root = CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		string path = Path.Combine(directory, "server.pfx");
		string journalPath = Path.Combine(directory, "server-certificate-activation.json");
		const string password = "test-pfx-password";
		try
		{
			var url = new Uri("https://server.example.test:9003/");
			using ECDsa oldKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			var oldRequest = new CertificateRequest("CN=old", oldKey, HashAlgorithmName.SHA384);
			using X509Certificate2 oldCertificate = oldRequest.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
			using (var file = new FileStream(path, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
			}))
				file.Write(oldCertificate.Export(X509ContentType.Pkcs12, password));

			var key = LinuxServerCertificateKeys.Create(directory);
			var csr = CertificateRequest.LoadSigningRequest(key.Request, HashAlgorithmName.SHA384);
			using X509Certificate2 authority = ServerCertificateActivationValidationTests.CreateAuthority();
			using X509Certificate2 issued = ServerCertificateActivationValidationTests.Issue(authority, csr, "server.example.test", true);
			var request = ServerCertificateActivationValidationTests.CreateRequest(authority, issued, url);
			request.KeyId = key.KeyId;
			request.ExpectedPreviousCertificateFingerprint = oldCertificate.GetCertHashString(HashAlgorithmName.SHA256);
			string issuedFingerprint = issued.GetCertHashString(HashAlgorithmName.SHA256);

			var fence = new LinuxServerCertificateOperationFence(directory);
			Guid identity = fence.PrepareIdentity();
			fence.EnableWithIdentity(identity);
			int probes = 0;
			var transaction = new LinuxServerCertificateTransaction(directory, path, password, url, (_, _) => probes++);
			Guid blocked = Guid.NewGuid();
			fence.FenceForHelper(identity, blocked);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Activate(identity, blocked, request));
			Assert.IsFalse(File.Exists(journalPath));
			Assert.AreEqual(0, transaction.GetStatus(identity).RetainedJournalVersion);

			Guid activationOperationId = Guid.NewGuid();
			var result = transaction.Activate(identity, activationOperationId, request);
			Assert.AreEqual(issuedFingerprint, result.CertificateFingerprint);
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, result.PreviousCertificateFingerprint);
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(journalPath));
			Assert.IsTrue(transaction.GetStatus(identity).CanRollback);
			Assert.AreEqual(activationOperationId, transaction.GetStatus(identity).ActivationOperationId);
			Assert.AreEqual(2, transaction.GetStatus(identity).RetainedJournalVersion);
			using X509Certificate2 nextIssued = ServerCertificateActivationValidationTests.Issue(authority, csr, "server.example.test", true);
			var nextRequest = ServerCertificateActivationValidationTests.CreateRequest(authority, nextIssued, url);
			nextRequest.KeyId = key.KeyId;
			nextRequest.ExpectedPreviousCertificateFingerprint = issuedFingerprint;
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Activate(identity, Guid.NewGuid(), nextRequest));
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Activate(identity, activationOperationId, nextRequest));
			byte[] originalJournal = File.ReadAllBytes(journalPath);
			JsonNode journal = JsonNode.Parse(originalJournal);
			journal["ActivationOperationId"] = Guid.Empty;
			File.WriteAllText(journalPath, journal.ToJsonString());
			Assert.ThrowsExactly<InvalidDataException>(() => transaction.GetStatus(identity));
			journal["ActivationOperationId"] = activationOperationId;
			journal["HelperIdentity"] = Guid.NewGuid();
			File.WriteAllText(journalPath, journal.ToJsonString());
			Assert.ThrowsExactly<InvalidDataException>(() => transaction.GetStatus(identity));
			journal["Version"] = 1;
			journal.AsObject().Remove("HelperIdentity");
			journal.AsObject().Remove("ActivationOperationId");
			File.WriteAllText(journalPath, journal.ToJsonString());
			Assert.AreEqual(Guid.Empty, transaction.GetStatus(identity).ActivationOperationId);
			Assert.IsFalse(transaction.GetStatus(identity).CanRollback);
			Assert.AreEqual(1, transaction.GetStatus(identity).RetainedJournalVersion);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(identity, Guid.NewGuid(), issuedFingerprint));
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Activate(identity, Guid.NewGuid(), nextRequest));
			File.WriteAllBytes(journalPath, originalJournal);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(identity, activationOperationId, issuedFingerprint));
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(identity, Guid.NewGuid(), issuedFingerprint));
			fence.FenceForHelper(identity, activationOperationId);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(identity, activationOperationId, issuedFingerprint));
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(
				identity, activationOperationId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint));
			transaction.Rollback(identity, Guid.NewGuid(), issuedFingerprint);
			Assert.IsFalse(File.Exists(journalPath));
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, transaction.GetStatus(identity).CurrentCertificateFingerprint);
			Assert.AreEqual(10, probes);

			File.WriteAllBytes(journalPath, originalJournal);
			File.SetUnixFileMode(journalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(
				identity, Guid.NewGuid(), issuedFingerprint, request.ExpectedPreviousCertificateFingerprint));
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(
				identity, blocked, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint));
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(
				identity, activationOperationId, new string('0', 64), request.ExpectedPreviousCertificateFingerprint));
			var failedSettle = new LinuxServerCertificateTransaction(directory, path, password, url,
				(_, _) => throw new IOException("Simulated previous-certificate probe failure."));
			Assert.ThrowsExactly<IOException>(() => failedSettle.Rollback(
				identity, activationOperationId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint));
			Assert.IsTrue(File.Exists(journalPath));
			var settled = transaction.Rollback(identity, activationOperationId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint);
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, settled.RestoredCertificateFingerprint);
			Assert.IsFalse(File.Exists(journalPath));
			transaction.Rollback(identity, activationOperationId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint);
			Assert.AreEqual(Guid.Empty, transaction.GetStatus(identity).ActivationOperationId);

			journal = JsonNode.Parse(originalJournal);
			journal["Version"] = 1;
			journal.AsObject().Remove("HelperIdentity");
			journal.AsObject().Remove("ActivationOperationId");
			File.WriteAllText(journalPath, journal.ToJsonString());
			File.SetUnixFileMode(journalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(
				identity, activationOperationId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint));
			File.Delete(journalPath);

			var failing = new LinuxServerCertificateTransaction(directory, path, password, url, (fingerprint, _) =>
			{
				if (fingerprint == issuedFingerprint)
					throw new IOException("Simulated issued-certificate probe failure.");
			});
			Assert.ThrowsExactly<InvalidOperationException>(() => failing.Activate(identity, Guid.NewGuid(), request));
			Assert.IsFalse(File.Exists(journalPath));
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, transaction.GetStatus(identity).CurrentCertificateFingerprint);

			Guid rollbackActivationId = Guid.NewGuid();
			transaction.Activate(identity, rollbackActivationId, request);
			fence.FenceForHelper(identity, rollbackActivationId);
			var failingRollback = new LinuxServerCertificateTransaction(directory, path, password, url, (fingerprint, _) =>
			{
				if (fingerprint == request.ExpectedPreviousCertificateFingerprint)
					throw new IOException("Simulated previous-certificate probe failure.");
			});
			Assert.ThrowsExactly<InvalidOperationException>(() => failingRollback.Rollback(identity, Guid.NewGuid(), issuedFingerprint));
			Assert.IsTrue(transaction.GetStatus(identity).CanRollback);
			transaction.Rollback(identity, Guid.NewGuid(), issuedFingerprint);

			Guid fencedRollbackId = Guid.NewGuid();
			transaction.Activate(identity, fencedRollbackId, request);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(
				identity, fencedRollbackId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint, true));
			fence.FenceForHelper(identity, fencedRollbackId);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(
				identity, fencedRollbackId, issuedFingerprint, null, true));
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(
				identity, fencedRollbackId, new string('0', 64), request.ExpectedPreviousCertificateFingerprint, true));
			byte[] activeJournal = File.ReadAllBytes(journalPath);
			File.Delete(journalPath);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(
				identity, fencedRollbackId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint, true));
			File.WriteAllBytes(journalPath, activeJournal);
			File.SetUnixFileMode(journalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			Assert.ThrowsExactly<InvalidOperationException>(() => failingRollback.Rollback(
				identity, fencedRollbackId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint, true));
			Assert.IsTrue(transaction.GetStatus(identity).CanRollback);
			var fencedRollback = transaction.Rollback(
				identity, fencedRollbackId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint, true);
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, fencedRollback.RestoredCertificateFingerprint);
			Assert.AreEqual(issuedFingerprint, fencedRollback.ReplacedCertificateFingerprint);
			Assert.IsFalse(File.Exists(journalPath));
			transaction.Rollback(identity, fencedRollbackId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint, true);
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, transaction.GetStatus(identity).CurrentCertificateFingerprint);

			Guid laterActivationId = Guid.NewGuid();
			transaction.Activate(identity, laterActivationId, request);
			fence.FenceForHelper(identity, laterActivationId);
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(
				identity, fencedRollbackId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint, true));
			Assert.IsTrue(transaction.GetStatus(identity).CanRollback);
			transaction.Rollback(identity, laterActivationId, issuedFingerprint, request.ExpectedPreviousCertificateFingerprint, true);

			var interrupted = new LinuxServerCertificateTransaction(directory, path, password, url,
				(_, _) => throw new OutOfMemoryException("Simulated interruption after replacement."));
			Guid interruptedOperationId = Guid.NewGuid();
			Assert.ThrowsExactly<OutOfMemoryException>(() => interrupted.Activate(identity, interruptedOperationId, request));
			var reopened = new LinuxServerCertificateTransaction(directory, path, password, url, (_, _) => { });
			Assert.IsTrue(reopened.GetStatus(identity).CanRollback);
			Assert.AreEqual(interruptedOperationId, reopened.GetStatus(identity).ActivationOperationId);
			fence.FenceForHelper(identity, interruptedOperationId);
			Assert.ThrowsExactly<CryptographicException>(() => reopened.Rollback(identity, Guid.NewGuid(), new string('0', 64)));
			reopened.Rollback(identity, Guid.NewGuid(), issuedFingerprint);
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, reopened.GetStatus(identity).CurrentCertificateFingerprint);

			Guid changedBindingActivationId = Guid.NewGuid();
			transaction.Activate(identity, changedBindingActivationId, request);
			fence.FenceForHelper(identity, changedBindingActivationId);
			using ECDsa otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			var otherRequest = new CertificateRequest("CN=other", otherKey, HashAlgorithmName.SHA384);
			using X509Certificate2 other = otherRequest.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
			File.WriteAllBytes(path, other.Export(X509ContentType.Pkcs12, password));
			Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Rollback(identity, Guid.NewGuid(), issuedFingerprint));
			using (X509Certificate2 active = X509CertificateLoader.LoadPkcs12FromFile(path, password))
				Assert.AreEqual(other.GetCertHashString(HashAlgorithmName.SHA256), active.GetCertHashString(HashAlgorithmName.SHA256));
			using (ECDsa issuedKey = LinuxServerCertificateKeys.Open(directory, key.KeyId))
			using (X509Certificate2 issuedWithKey = issued.CopyWithPrivateKey(issuedKey))
				File.WriteAllBytes(path, issuedWithKey.Export(X509ContentType.Pkcs12, password));
			Assert.IsTrue(transaction.GetStatus(identity).CanRollback);
			File.WriteAllText(journalPath, "{}");
			Assert.ThrowsExactly<InvalidDataException>(() => transaction.GetStatus(identity));
			File.WriteAllBytes(journalPath, originalJournal);
			Guid nextOperationId = Guid.NewGuid();
			transaction.Activate(identity, nextOperationId, nextRequest);
			Assert.AreEqual(nextOperationId, transaction.GetStatus(identity).ActivationOperationId);
			fence.FenceForHelper(identity, nextOperationId);
			transaction.Rollback(identity, Guid.NewGuid(), nextRequest.CertificateFingerprint);
			Assert.AreEqual(issuedFingerprint, transaction.GetStatus(identity).CurrentCertificateFingerprint);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyOperationFences()
	{
		string root = CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		try
		{
			var store = new LinuxServerCertificateOperationFence(directory);
			Guid identity = store.PrepareIdentity();
			Guid operation = Guid.NewGuid();
			Assert.AreNotEqual(Guid.Empty, identity);
			Assert.ThrowsExactly<InvalidOperationException>(() => store.ExecuteForHelper(identity, operation, () => true));
			Assert.ThrowsExactly<InvalidOperationException>(() => store.EnableWithIdentity(Guid.NewGuid()));
			store.EnableWithIdentity(identity);
			Assert.IsTrue(store.ExecuteForHelper(identity, operation, () => true));
			Assert.ThrowsExactly<InvalidOperationException>(() => store.ReadForHelper(Guid.NewGuid(), () => true));

			store.FenceForHelper(identity, operation);
			var reopened = new LinuxServerCertificateOperationFence(directory);
			Assert.AreEqual(identity, reopened.PrepareIdentity());
			reopened.EnableWithIdentity(identity);
			reopened.FenceForHelper(identity, operation);
			bool called = false;
			Assert.ThrowsExactly<InvalidOperationException>(() => reopened.ExecuteForHelper(identity, operation, () => { called = true; return true; }));
			Assert.IsFalse(called);
			Assert.IsTrue(reopened.ExecuteForHelper(identity, Guid.NewGuid(), () => true));
			Assert.ThrowsExactly<ArgumentException>(() => reopened.FenceForHelper(identity, Guid.Empty));
			VerifyCrossProcessLock(directory, reopened, identity);

			string marker = Path.Combine(directory, $"server-certificate-fence-{operation:N}");
			File.WriteAllText(marker, "invalid");
			Assert.ThrowsExactly<InvalidDataException>(() => reopened.FenceForHelper(identity, operation));
			Assert.ThrowsExactly<InvalidDataException>(() => reopened.ExecuteForHelper(identity, operation, () => true));
			File.Delete(marker);
			File.CreateSymbolicLink(marker, Path.Combine(directory, "missing"));
			Assert.ThrowsExactly<InvalidOperationException>(() => reopened.ExecuteForHelper(identity, operation, () => true));

			string identityPath = Path.Combine(directory, "server-certificate-helper-id");
			File.Delete(identityPath);
			Assert.ThrowsExactly<InvalidDataException>(() => reopened.PrepareIdentity());
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyCrossProcessLock(string directory, LinuxServerCertificateOperationFence store, Guid identity)
	{
		var start = new ProcessStartInfo("python3")
		{
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false
		};
		start.ArgumentList.Add("-c");
		start.ArgumentList.Add("import fcntl,sys; f=open(sys.argv[1], 'r+'); fcntl.lockf(f,fcntl.LOCK_EX); print('locked',flush=True); sys.stdin.readline()");
		start.ArgumentList.Add(Path.Combine(directory, "server-certificate-coordination.lock"));
		using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the lock test process.");
		try
		{
			Task<string> ready = process.StandardOutput.ReadLineAsync();
			Assert.AreSame(ready, Task.WhenAny(ready, Task.Delay(TimeSpan.FromSeconds(10))).GetAwaiter().GetResult(),
				"The lock test process did not become ready.");
			Assert.AreEqual("locked", ready.GetAwaiter().GetResult());
			Task<bool> attempt = Task.Run(() => store.ReadForHelper(identity, () => true));
			Assert.AreSame(attempt, Task.WhenAny(attempt, Task.Delay(TimeSpan.FromSeconds(10))).GetAwaiter().GetResult(),
				"Coordination unexpectedly blocked on a concurrent helper.");
			Assert.ThrowsExactly<IOException>(() => attempt.GetAwaiter().GetResult());
		}
		finally
		{
			process.StandardInput.Close();
			if (!process.WaitForExit(10000))
			{
				process.Kill();
				process.WaitForExit();
			}
		}
		Assert.IsTrue(store.ReadForHelper(identity, () => true));
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyActivationPreparation()
	{
		string root = CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		try
		{
			var key = LinuxServerCertificateKeys.Create(directory);
			var csr = CertificateRequest.LoadSigningRequest(key.Request, HashAlgorithmName.SHA384);
			using X509Certificate2 authority = ServerCertificateActivationValidationTests.CreateAuthority();
			using X509Certificate2 issued = ServerCertificateActivationValidationTests.Issue(authority, csr, "server.example.test", true);
			using ECDsa oldKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
			var oldRequest = new CertificateRequest("CN=old", oldKey, HashAlgorithmName.SHA384);
			using X509Certificate2 current = oldRequest.CreateSelfSigned(
				DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
			var url = new Uri("https://server.example.test:9003/");
			var request = ServerCertificateActivationValidationTests.CreateRequest(authority, issued, url);
			request.KeyId = key.KeyId;
			request.ExpectedPreviousCertificateFingerprint = current.GetCertHashString(HashAlgorithmName.SHA256);

			using (X509Certificate2 prepared = LinuxServerCertificateActivation.Prepare(directory, url, request, current))
			{
				Assert.IsTrue(prepared.HasPrivateKey);
				Assert.AreEqual(request.CertificateFingerprint, prepared.GetCertHashString(HashAlgorithmName.SHA256));
			}
			request.ExpectedPreviousCertificateFingerprint = new string('0', 64);
			Assert.ThrowsExactly<CryptographicException>(() =>
				LinuxServerCertificateActivation.Prepare(directory, url, request, current));
			request.ExpectedPreviousCertificateFingerprint = current.GetCertHashString(HashAlgorithmName.SHA256);
			request.KeyId = LinuxServerCertificateKeys.Create(directory).KeyId;
			Assert.ThrowsExactly<CryptographicException>(() =>
				LinuxServerCertificateActivation.Prepare(directory, url, request, current));
			Assert.ThrowsExactly<InvalidDataException>(() =>
				LinuxServerCertificateActivation.Prepare(directory, new Uri("http://server.example.test:9003/"), request, current));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("linux")]
	private static void VerifyKeyCreation()
	{
		string root = CreateFixture();
		string directory = Path.Combine(root, "etc", "server");
		try
		{
			var result = LinuxServerCertificateKeys.Create(directory);
			string path = Path.Combine(directory, $"server-key-{result.KeyId:N}.pk8");
			Assert.AreNotEqual(Guid.Empty, result.KeyId);
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
			var request = CertificateRequest.LoadSigningRequest(result.Request, HashAlgorithmName.SHA384);
			using ECDsa publicKey = request.PublicKey.GetECDsaPublicKey()!;
			using ECDsa privateKey = LinuxServerCertificateKeys.Open(directory, result.KeyId);
			Assert.AreEqual(384, privateKey.KeySize);
			CollectionAssert.AreEqual(publicKey.ExportSubjectPublicKeyInfo(), privateKey.ExportSubjectPublicKeyInfo());

			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerCertificateKeys.Open(directory, result.KeyId));
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerCertificateKeys.Delete(directory, result.KeyId));
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			Assert.AreEqual(0, Syscall.link(path, path + ".hard"));
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerCertificateKeys.Open(directory, result.KeyId));
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerCertificateKeys.Delete(directory, result.KeyId));
			File.Delete(path + ".hard");
			File.Move(path, path + ".real");
			File.CreateSymbolicLink(path, path + ".real");
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerCertificateKeys.Open(directory, result.KeyId));
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerCertificateKeys.Delete(directory, result.KeyId));
			File.Delete(path);
			File.Move(path + ".real", path);
			using (var file = new FileStream(path, FileMode.Append, FileAccess.Write))
				file.WriteByte(0);
			Assert.ThrowsExactly<CryptographicException>(() => LinuxServerCertificateKeys.Open(directory, result.KeyId));
			Assert.ThrowsExactly<ArgumentException>(() => LinuxServerCertificateKeys.Open(directory, Guid.Empty));
			Assert.ThrowsExactly<ArgumentException>(() => LinuxServerCertificateKeys.Delete(directory, Guid.Empty));
			LinuxServerCertificateKeys.Delete(directory, result.KeyId);
			Assert.IsFalse(File.Exists(path));
			Assert.ThrowsExactly<IOException>(() => LinuxServerCertificateKeys.Delete(directory, result.KeyId));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("linux")]
	internal static string CreateFixture()
	{
		string root = $"/root/fusecp-server-key-test-{Guid.NewGuid():N}";
		Directory.CreateDirectory(root);
		string directory = Path.Combine(root, "etc", "server");
		LinuxServerFileSecurity.CreateConfigurationDirectory(directory);
		foreach (string name in new[] { "appsettings.json", "appsettings.hardened.json" })
		{
			string path = Path.Combine(directory, name);
			using var file = new FileStream(path, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
			});
		}
		return root;
	}
}
