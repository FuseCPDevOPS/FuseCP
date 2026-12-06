// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.Server;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Unix.Native;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class LinuxServerCertificateKeysTests
{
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
						using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12FromFile(path, password);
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
				}
			});
			var fence = new LinuxServerCertificateOperationFence(directory);
			Guid identity = fence.PrepareIdentity();
			fence.EnableWithIdentity(identity);
			var transaction = new LinuxServerCertificateTransaction(directory, path, password, url);
			transaction.Activate(identity, Guid.NewGuid(), request);
			Assert.IsTrue(transaction.GetStatus(identity).CanRollback);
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

			var result = transaction.Activate(identity, Guid.NewGuid(), request);
			Assert.AreEqual(issuedFingerprint, result.CertificateFingerprint);
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, result.PreviousCertificateFingerprint);
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(journalPath));
			Assert.IsTrue(transaction.GetStatus(identity).CanRollback);
			transaction.Rollback(identity, Guid.NewGuid(), issuedFingerprint);
			Assert.IsFalse(File.Exists(journalPath));
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, transaction.GetStatus(identity).CurrentCertificateFingerprint);
			Assert.AreEqual(2, probes);

			var failing = new LinuxServerCertificateTransaction(directory, path, password, url, (fingerprint, _) =>
			{
				if (fingerprint == issuedFingerprint)
					throw new IOException("Simulated issued-certificate probe failure.");
			});
			Assert.ThrowsExactly<InvalidOperationException>(() => failing.Activate(identity, Guid.NewGuid(), request));
			Assert.IsFalse(File.Exists(journalPath));
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, transaction.GetStatus(identity).CurrentCertificateFingerprint);

			transaction.Activate(identity, Guid.NewGuid(), request);
			var failingRollback = new LinuxServerCertificateTransaction(directory, path, password, url, (fingerprint, _) =>
			{
				if (fingerprint == request.ExpectedPreviousCertificateFingerprint)
					throw new IOException("Simulated previous-certificate probe failure.");
			});
			Assert.ThrowsExactly<InvalidOperationException>(() => failingRollback.Rollback(identity, Guid.NewGuid(), issuedFingerprint));
			Assert.IsTrue(transaction.GetStatus(identity).CanRollback);
			transaction.Rollback(identity, Guid.NewGuid(), issuedFingerprint);

			var interrupted = new LinuxServerCertificateTransaction(directory, path, password, url,
				(_, _) => throw new OutOfMemoryException("Simulated interruption after replacement."));
			Assert.ThrowsExactly<OutOfMemoryException>(() => interrupted.Activate(identity, Guid.NewGuid(), request));
			var reopened = new LinuxServerCertificateTransaction(directory, path, password, url, (_, _) => { });
			Assert.IsTrue(reopened.GetStatus(identity).CanRollback);
			Assert.ThrowsExactly<CryptographicException>(() => reopened.Rollback(identity, Guid.NewGuid(), new string('0', 64)));
			reopened.Rollback(identity, Guid.NewGuid(), issuedFingerprint);
			Assert.AreEqual(request.ExpectedPreviousCertificateFingerprint, reopened.GetStatus(identity).CurrentCertificateFingerprint);

			transaction.Activate(identity, Guid.NewGuid(), request);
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
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			Assert.AreEqual(0, Syscall.link(path, path + ".hard"));
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerCertificateKeys.Open(directory, result.KeyId));
			File.Delete(path + ".hard");
			File.Move(path, path + ".real");
			File.CreateSymbolicLink(path, path + ".real");
			Assert.ThrowsExactly<InvalidOperationException>(() => LinuxServerCertificateKeys.Open(directory, result.KeyId));
			File.Delete(path);
			File.Move(path + ".real", path);
			using (var file = new FileStream(path, FileMode.Append, FileAccess.Write))
				file.WriteByte(0);
			Assert.ThrowsExactly<CryptographicException>(() => LinuxServerCertificateKeys.Open(directory, result.KeyId));
			Assert.ThrowsExactly<ArgumentException>(() => LinuxServerCertificateKeys.Open(directory, Guid.Empty));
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
