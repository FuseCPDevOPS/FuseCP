// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using FuseCP.Providers.OS;

namespace FuseCP.EnterpriseServer
{
	[SupportedOSPlatform("linux")]
	internal static class LinuxServerCertificateAuthorityReader
	{
		private const string NotProvisionedMessage =
			"The Enterprise Server CA is not provisioned on this host. Run the FuseCP certificate signer setup as root on the Enterprise host, then restart the Enterprise service.";
		private const string SignerUnavailableMessage =
			"The Linux certificate signer service is not running or not reachable on the Enterprise host. Start fusecp-certificate-signer.service and retry.";

		internal static ServerCertificateAuthorityInfo GetPublicInformation()
		{
			if (!OperatingSystem.IsLinux())
				throw new PlatformNotSupportedException("The Linux certificate signer requires Linux.");
			LinuxServerCertificateSignerConfiguration configuration = LoadRequiredConfiguration();

			using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			ServerCertificateAuthorityInfoResponse response;
			try
			{
				using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
					socket.ConnectAsync(
						new UnixDomainSocketEndPoint(LinuxServerCertificateSigner.SocketPath),
						timeout.Token).AsTask().GetAwaiter().GetResult();
				if (LinuxSocketPeer.GetUserId(socket) != configuration.SignerUid)
					throw new UnauthorizedAccessException("The certificate signer peer is not the configured signer identity.");
				using var stream = new NetworkStream(socket, ownsSocket: false)
				{
					ReadTimeout = LinuxServerCertificateSigner.IoTimeoutMilliseconds,
					WriteTimeout = LinuxServerCertificateSigner.IoTimeoutMilliseconds
				};
				ServerCertificateSignerProtocol.WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(
					new ServerCertificateAuthorityInfoRequest()));
				response = JsonSerializer.Deserialize<ServerCertificateAuthorityInfoResponse>(
					ServerCertificateSignerProtocol.ReadMessage(stream))
					?? throw new InvalidDataException("The certificate signer returned an empty response.");
			}
			catch (SocketException exception)
			{
				throw Unavailable(exception);
			}
			catch (IOException exception)
			{
				throw Unavailable(exception);
			}
			catch (TimeoutException exception)
			{
				throw Unavailable(exception);
			}
			catch (OperationCanceledException exception)
			{
				throw Unavailable(exception);
			}
			catch (UnauthorizedAccessException exception)
			{
				throw Unavailable(exception);
			}

			if (!string.IsNullOrEmpty(response.Error))
				throw new ServerCertificateAuthorityUnavailableException(SignerUnavailableMessage);

			ServerCertificateSignerProtocol.ValidateAuthorityInfoResponse(response, configuration.AuthorityThumbprint);
			using X509Certificate2 authority = X509CertificateLoader.LoadCertificate(response.AuthorityCertificate);
			return new ServerCertificateAuthorityInfo
			{
				Subject = authority.Subject,
				Issuer = authority.Issuer,
				SerialNumber = authority.SerialNumber,
				Thumbprint = authority.Thumbprint,
				Sha256Fingerprint = authority.GetCertHashString(HashAlgorithmName.SHA256),
				NotBeforeUtc = authority.NotBefore.ToUniversalTime(),
				NotAfterUtc = authority.NotAfter.ToUniversalTime()
			};
		}

		internal static LinuxServerCertificateSignerConfiguration LoadRequiredConfiguration()
		{
			try
			{
				return LinuxServerCertificateSignerConfiguration.LoadFromEnvironment();
			}
			catch (InvalidOperationException exception)
			{
				throw new ServerCertificateAuthorityNotProvisionedException(NotProvisionedMessage, exception);
			}
		}

		private static ServerCertificateAuthorityUnavailableException Unavailable(Exception innerException) =>
			new ServerCertificateAuthorityUnavailableException(SignerUnavailableMessage, innerException);
	}
}