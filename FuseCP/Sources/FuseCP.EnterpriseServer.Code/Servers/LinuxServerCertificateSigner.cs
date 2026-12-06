// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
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
using UnixFileMode = System.IO.UnixFileMode;

namespace FuseCP.EnterpriseServer
{
	[SupportedOSPlatform("linux")]
	public static class LinuxServerCertificateSigner
	{
		private const string CredentialsDirectory = "/run/credentials/fusecp-certificate-signer.service";
		private const string SocketDirectory = "/run/fusecp-certificate-signer";
		private const string SocketPath = SocketDirectory + "/signer.sock";
		private const int MaximumCredentialBytes = 65536;
		private const int IoTimeoutMilliseconds = 10000;

		public static void RunAsService(string[] args)
		{
			if (!OperatingSystem.IsLinux())
				throw new PlatformNotSupportedException("The Linux certificate signer requires Linux.");
			if (args.Length != 2 || args[0] != "--enterprise-uid" ||
				!uint.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out uint enterpriseUid) ||
				enterpriseUid == 0 || GetEffectiveUserId() == 0 || enterpriseUid == GetEffectiveUserId())
				throw new InvalidOperationException("The Linux signer requires distinct non-root signer and Enterprise user identities.");

			string directory = Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY");
			if (!string.Equals(directory, CredentialsDirectory, StringComparison.Ordinal))
				throw new InvalidOperationException("The Linux signer requires its systemd-provided credentials.");

			byte[] password = ReadCredential(directory, "ca-password");
			X509Certificate2 authority;
			try
			{
				byte[] certificate = ReadCredential(directory, "ca-certificate");
				byte[] encryptedKey = ReadCredential(directory, "ca-private-key");
				authority = LinuxServerCertificateAuthority.Open(certificate, encryptedKey, password);
			}
			finally
			{
				CryptographicOperations.ZeroMemory(password);
			}
			using (authority)
			using (Socket listener = OpenListener())
			{
				try
				{
					ServeAsync(listener, authority, enterpriseUid, CancellationToken.None).GetAwaiter().GetResult();
				}
				finally
				{
					listener.Dispose();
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
			if (signerUid == 0 || GetEffectiveUserId() == 0 || signerUid == GetEffectiveUserId())
				throw new InvalidOperationException("The Linux signer requires distinct non-root signer and Enterprise user identities.");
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

		private static byte[] ReadCredential(string directory, string name)
		{
			string path = Path.Combine(directory, name);
			if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
				(File.GetUnixFileMode(path) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
					UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite |
					UnixFileMode.OtherExecute)) != 0)
				throw new InvalidOperationException("The systemd signer credential has unsafe permissions.");
			using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			if (file.Length <= 0 || file.Length > MaximumCredentialBytes)
				throw new InvalidDataException("The systemd signer credential has an invalid size.");
			byte[] bytes = new byte[checked((int)file.Length)];
			file.ReadExactly(bytes);
			return bytes;
		}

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
							ServerCertificateSignRequest request = JsonSerializer.Deserialize<ServerCertificateSignRequest>(
								ServerCertificateSignerProtocol.ReadMessage(stream))
								?? throw new InvalidDataException("The certificate signer request was empty.");
							ServerCertificateSignResponse response = Sign(authority, request);
							ServerCertificateSignerProtocol.WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(response));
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
		private static extern uint GetEffectiveUserId();
	}
}
