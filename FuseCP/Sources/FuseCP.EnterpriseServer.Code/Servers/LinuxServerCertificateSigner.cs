// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.Providers.OS;
using Microsoft.Win32.SafeHandles;
using UnixFileMode = System.IO.UnixFileMode;

namespace FuseCP.EnterpriseServer
{
	[SupportedOSPlatform("linux")]
	public static class LinuxServerCertificateSigner
	{
		private const string CredentialsDirectory = "/run/credentials/fusecp-certificate-signer.service";
		private const string SocketDirectory = "/run/fusecp-certificate-signer";
		internal const string SocketPath = SocketDirectory + "/signer.sock";
		private const string DistinctUsersRequired = "The Linux signer requires distinct non-root signer and Enterprise user identities.";
		private const int MaximumCredentialBytes = 65536;
		internal const int IoTimeoutMilliseconds = 10000;
		private const int AtCurrentWorkingDirectory = -100;
		private const int AtEmptyPath = 0x1000;
		private const int OpenDirectory = 0x10000;
		private const int OpenNoFollow = 0x20000;
		private const int OpenCloseOnExec = 0x80000;
		private const int OpenNonBlocking = 0x800;
		private const ushort FileTypeMask = 0xF000;
		private const ushort DirectoryType = 0x4000;
		private const ushort RegularFileType = 0x8000;
		private const ushort UnsafeDirectoryMode = 0xE12;
		private const ushort SystemdCredentialMode = 0x120;
		private const uint RequiredStatxFields = 0xF;

		public static void RunAsService(string[] args)
		{
			if (!OperatingSystem.IsLinux())
				throw new PlatformNotSupportedException("The Linux certificate signer requires Linux.");
			if (args.Length != 2 || args[0] != "--enterprise-uid" ||
				!uint.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out uint enterpriseUid) ||
				enterpriseUid == 0)
				throw new InvalidOperationException(DistinctUsersRequired);

			uint signerUid = GetEffectiveUserId();
			if (signerUid == 0 || enterpriseUid == signerUid)
				throw new InvalidOperationException(DistinctUsersRequired);

			string directory = Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY");
			if (!string.Equals(directory, CredentialsDirectory, StringComparison.Ordinal))
				throw new InvalidOperationException("The Linux signer requires its systemd-provided credentials.");

			byte[] password = ReadCredential(directory, "ca-password", signerUid);
			X509Certificate2 authority;
			try
			{
				byte[] certificate = ReadCredential(directory, "ca-certificate", signerUid);
				byte[] encryptedKey = ReadCredential(directory, "ca-private-key", signerUid);
				authority = LinuxServerCertificateAuthority.Open(certificate, encryptedKey, password);
			}
			finally
			{
				CryptographicOperations.ZeroMemory(password);
			}
			using (authority)
			{
				Socket listener = OpenListener();
				try
				{
					using (listener)
						ServeAsync(listener, authority, enterpriseUid, CancellationToken.None).GetAwaiter().GetResult();
				}
				finally
				{
					File.Delete(SocketPath);
				}
			}
		}

		public static ServerCertificateEnrollmentResult Issue(
			byte[] certificateSigningRequest, Uri serverUrl, string[] discoveredAddresses,
			uint signerUid, string expectedAuthorityThumbprint)
		{
			ArgumentNullException.ThrowIfNull(certificateSigningRequest);
			ArgumentNullException.ThrowIfNull(serverUrl);
			ArgumentException.ThrowIfNullOrWhiteSpace(expectedAuthorityThumbprint);
			if (!OperatingSystem.IsLinux())
				throw new PlatformNotSupportedException("The Linux certificate signer requires Linux.");
			if (signerUid == 0)
				throw new InvalidOperationException(DistinctUsersRequired);
			uint enterpriseUid = GetEffectiveUserId();
			if (enterpriseUid == 0 || signerUid == enterpriseUid)
				throw new InvalidOperationException(DistinctUsersRequired);
			if (!serverUrl.IsAbsoluteUri ||
				!string.Equals(serverUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(serverUrl.UserInfo))
				throw new ArgumentException("An absolute HTTPS Server URL without user information is required.", nameof(serverUrl));
			string[] addresses = ServerCertificateAddresses.Normalize(discoveredAddresses);
			using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
				socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), timeout.Token).AsTask().GetAwaiter().GetResult();
			if (LinuxSocketPeer.GetUserId(socket) != signerUid)
				throw new UnauthorizedAccessException("The certificate signer peer is not the configured signer identity.");
			using var stream = new NetworkStream(socket, ownsSocket: false)
			{
				ReadTimeout = IoTimeoutMilliseconds,
				WriteTimeout = IoTimeoutMilliseconds
			};
			ServerCertificateSignerProtocol.WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(
				new ServerCertificateSignRequest
				{
					ServerUrl = serverUrl.AbsoluteUri,
					CertificateSigningRequest = certificateSigningRequest,
					DiscoveredAddresses = addresses
				}));
			ServerCertificateSignResponse response = JsonSerializer.Deserialize<ServerCertificateSignResponse>(
				ServerCertificateSignerProtocol.ReadMessage(stream))
				?? throw new InvalidDataException("The certificate signer returned an empty response.");
			if (!string.IsNullOrEmpty(response.Error))
				throw new CryptographicException(response.Error);
			if (response.Certificate == null || response.AuthorityCertificate == null ||
				string.IsNullOrWhiteSpace(response.AuthorityThumbprint))
				throw new InvalidDataException("The certificate signer returned an incomplete certificate response.");
			ServerCertificateSignerProtocol.ValidateResponse(
				response, certificateSigningRequest, serverUrl, addresses, expectedAuthorityThumbprint);
			using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(response.Certificate);
			return new ServerCertificateEnrollmentResult
			{
				Certificate = response.Certificate,
				AuthorityCertificate = response.AuthorityCertificate,
				AuthorityThumbprint = expectedAuthorityThumbprint,
				NotBeforeUtc = certificate.NotBefore.ToUniversalTime(),
				NotAfterUtc = response.NotAfterUtc
			};
		}

		internal static byte[] ReadCredential(string directory, string name, uint signerUid)
		{
			if (signerUid == 0 || name != Path.GetFileName(name) ||
				string.IsNullOrEmpty(name) || name == "." || name == "..")
				throw new InvalidOperationException("The systemd signer credential identity or name is invalid.");

			using SafeFileHandle parent = OpenCredentialHandle(AtCurrentWorkingDirectory, directory,
				OpenDirectory | OpenNoFollow | OpenCloseOnExec);
			Statx parentStat = GetCredentialStat(parent);
			if ((parentStat.Mode & FileTypeMask) != DirectoryType || parentStat.Uid != 0 ||
				(parentStat.Mode & UnsafeDirectoryMode) != 0)
				throw new InvalidOperationException("The systemd signer credential directory has unsafe permissions.");

			using SafeFileHandle handle = OpenCredentialHandle(parent.DangerousGetHandle().ToInt32(), name,
				OpenNoFollow | OpenCloseOnExec | OpenNonBlocking);
			Statx stat = GetCredentialStat(handle);
			if ((stat.Mode & FileTypeMask) != RegularFileType || stat.Uid != 0 || stat.LinkCount != 1 ||
				(stat.Mode & 0xFFF) != SystemdCredentialMode || !HasExpectedCredentialAcl(handle, signerUid))
				throw new InvalidOperationException("The systemd signer credential has unsafe permissions.");

			using var file = new FileStream(handle, FileAccess.Read);
			if (file.Length <= 0 || file.Length > MaximumCredentialBytes)
				throw new InvalidDataException("The systemd signer credential has an invalid size.");
			byte[] bytes = new byte[checked((int)file.Length)];
			file.ReadExactly(bytes);
			return bytes;
		}

		private static SafeFileHandle OpenCredentialHandle(int directory, string path, int flags)
		{
			int descriptor = OpenAt(directory, path, flags);
			if (descriptor < 0)
				throw new IOException("Cannot open a systemd signer credential safely.",
					new Win32Exception(Marshal.GetLastPInvokeError()));
			return new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
		}

		private static Statx GetCredentialStat(SafeFileHandle handle)
		{
			if (GetStatx(handle.DangerousGetHandle().ToInt32(), "", AtEmptyPath, RequiredStatxFields, out Statx stat) != 0)
				throw new IOException("Cannot inspect a systemd signer credential.",
					new Win32Exception(Marshal.GetLastPInvokeError()));
			if ((stat.Mask & RequiredStatxFields) != RequiredStatxFields)
				throw new InvalidOperationException("The systemd signer credential metadata is incomplete.");
			return stat;
		}

		private static bool HasExpectedCredentialAcl(SafeFileHandle handle, uint signerUid)
		{
			byte[] acl = new byte[44];
			nint length = GetFileXattr(handle.DangerousGetHandle().ToInt32(), "system.posix_acl_access",
				acl, (nuint)acl.Length);
			return length == acl.Length && IsExpectedCredentialAcl(acl, signerUid);
		}

		internal static bool IsExpectedCredentialAcl(ReadOnlySpan<byte> acl, uint signerUid)
		{
			if (acl.Length != 44 || BinaryPrimitives.ReadUInt32LittleEndian(acl) != 2)
				return false;
			// The group mode bits represent the ACL mask, not the owning group's permissions.
			return IsAclEntry(acl, 4, 1, 4, uint.MaxValue) &&
				IsAclEntry(acl, 12, 2, 4, signerUid) &&
				IsAclEntry(acl, 20, 4, 0, uint.MaxValue) &&
				IsAclEntry(acl, 28, 16, 4, uint.MaxValue) &&
				IsAclEntry(acl, 36, 32, 0, uint.MaxValue);
		}

		private static bool IsAclEntry(ReadOnlySpan<byte> acl, int offset, ushort tag, ushort permissions, uint id) =>
			BinaryPrimitives.ReadUInt16LittleEndian(acl.Slice(offset)) == tag &&
			BinaryPrimitives.ReadUInt16LittleEndian(acl.Slice(offset + 2)) == permissions &&
			BinaryPrimitives.ReadUInt32LittleEndian(acl.Slice(offset + 4)) == id;

		private static Socket OpenListener()
		{
			UnixFileMode mode = File.GetUnixFileMode(SocketDirectory);
			if ((File.GetAttributes(SocketDirectory) & FileAttributes.ReparsePoint) != 0 ||
				(mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherRead |
					UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
				throw new InvalidOperationException("The Linux signer socket directory has unsafe permissions.");
			var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			try
			{
				listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
				File.SetUnixFileMode(SocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite |
					UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
				listener.Listen(8);
				return listener;
			}
			catch
			{
				listener.Dispose();
				throw;
			}
		}

		internal static async Task ServeAsync(
			Socket listener, X509Certificate2 authority, uint enterpriseUid, CancellationToken stoppingToken)
		{
			while (!stoppingToken.IsCancellationRequested)
			{
				Socket connection;
				try
				{
					connection = await listener.AcceptAsync(stoppingToken);
				}
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
				{
					break;
				}
				using (connection)
				{
					try
					{
						if (LinuxSocketPeer.GetUserId(connection) != enterpriseUid)
							throw new UnauthorizedAccessException("The certificate signer peer is not the configured Enterprise identity.");
						using var stream = new NetworkStream(connection, ownsSocket: false)
						{
							ReadTimeout = IoTimeoutMilliseconds,
							WriteTimeout = IoTimeoutMilliseconds
						};
						try
						{
							byte[] message = ServerCertificateSignerProtocol.ReadMessage(stream);
							switch (ServerCertificateSignerProtocol.ClassifyRequest(message))
							{
								case ServerCertificateSignerRequestKind.GetAuthorityInfo:
									ServerCertificateSignerProtocol.WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(
										new ServerCertificateAuthorityInfoResponse
										{
											AuthorityCertificate = authority.RawData,
											AuthorityThumbprint = authority.Thumbprint
										}));
									break;
								case ServerCertificateSignerRequestKind.Unsupported:
									Console.Error.WriteLine("Certificate signer received an unsupported operation.");
									ServerCertificateSignerProtocol.WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(
										new ServerCertificateSignResponse
										{
											Error = "The certificate signer request is not supported; inspect the signer service log."
										}));
									break;
								default:
									ServerCertificateSignRequest request = JsonSerializer.Deserialize<ServerCertificateSignRequest>(message)
										?? throw new InvalidDataException("The certificate signer request was empty.");
									ServerCertificateSignResponse response = Sign(authority, request);
									ServerCertificateSignerProtocol.WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(response));
									break;
							}
						}
						catch (Exception exception) when (!IsFatal(exception))
						{
							Console.Error.WriteLine($"Certificate signer request failed: {exception}");
							try
							{
								ServerCertificateSignerProtocol.WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(
									new ServerCertificateSignResponse { Error = "Certificate signing failed; inspect the signer service log." }));
							}
							catch (Exception writeException) when (!IsFatal(writeException))
							{
								Console.Error.WriteLine($"Unable to return the certificate signer error: {writeException}");
							}
						}
					}
					catch (Exception exception) when (!IsFatal(exception))
					{
						Console.Error.WriteLine($"Certificate signer connection rejected: {exception}");
					}
				}
			}
		}

		private static ServerCertificateSignResponse Sign(X509Certificate2 authority, ServerCertificateSignRequest request)
		{
			if (request.CertificateSigningRequest == null || request.CertificateSigningRequest.Length == 0 ||
				request.DiscoveredAddresses == null ||
				!Uri.TryCreate(request.ServerUrl, UriKind.Absolute, out Uri serverUrl))
				throw new InvalidDataException("The certificate signer request is invalid.");

			using X509Certificate2 certificate = ServerCertificateIssuer.Issue(
				authority, request.CertificateSigningRequest, serverUrl, request.DiscoveredAddresses);
			return new ServerCertificateSignResponse
			{
				Certificate = certificate.RawData,
				AuthorityCertificate = authority.RawData,
				AuthorityThumbprint = authority.Thumbprint,
				NotAfterUtc = certificate.NotAfter.ToUniversalTime()
			};
		}

		private static bool IsFatal(Exception exception) =>
			exception is OutOfMemoryException or StackOverflowException or AccessViolationException;

		[DllImport("libc", EntryPoint = "geteuid")]
		internal static extern uint GetEffectiveUserId();

		[DllImport("libc", EntryPoint = "openat", SetLastError = true)]
		private static extern int OpenAt(int directory, string path, int flags);

		[DllImport("libc", EntryPoint = "statx", SetLastError = true)]
		private static extern int GetStatx(int directory, string path, int flags, uint mask, out Statx stat);

		[DllImport("libc", EntryPoint = "fgetxattr", SetLastError = true)]
		private static extern nint GetFileXattr(int descriptor, string name, byte[] value, nuint size);

		[StructLayout(LayoutKind.Explicit, Size = 256)]
		private struct Statx
		{
			[FieldOffset(0)] public uint Mask;
			[FieldOffset(16)] public uint LinkCount;
			[FieldOffset(20)] public uint Uid;
			[FieldOffset(28)] public ushort Mode;
		}
	}
}
