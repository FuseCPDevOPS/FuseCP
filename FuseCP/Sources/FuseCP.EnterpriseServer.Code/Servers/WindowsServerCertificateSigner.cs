// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.Providers.OS;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SignRequest = FuseCP.EnterpriseServer.ServerCertificateSignRequest;
using SignResponse = FuseCP.EnterpriseServer.ServerCertificateSignResponse;
using static FuseCP.EnterpriseServer.ServerCertificateSignerProtocol;

namespace FuseCP.EnterpriseServer
{
	public static class WindowsServerCertificateSigner
	{
		public const string ServiceName = "FuseCP.CertificateSigner";
		public const string PipeName = "FuseCP.ServerCertificateSigner";
		private const int ConnectionTimeoutMilliseconds = 5000;

		public static ServerCertificateEnrollmentResult Issue(byte[] certificateSigningRequest, Uri serverUrl, string[] discoveredAddresses)
		{
			ArgumentNullException.ThrowIfNull(certificateSigningRequest);
			ArgumentNullException.ThrowIfNull(serverUrl);
			if (!OperatingSystem.IsWindows())
				throw new PlatformNotSupportedException("The Windows certificate signer is not available on this platform.");
			if (!serverUrl.IsAbsoluteUri ||
				!string.Equals(serverUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(serverUrl.UserInfo))
				throw new ArgumentException("An absolute HTTPS Server URL without user information is required.", nameof(serverUrl));
			string[] addresses = ServerCertificateAddresses.Normalize(discoveredAddresses);

			string expectedAuthorityThumbprint = ServerCertificateAuthorityStore.GetConfiguredThumbprint();

			byte[] request = JsonSerializer.SerializeToUtf8Bytes(new SignRequest
			{
				ServerUrl = serverUrl.AbsoluteUri,
				CertificateSigningRequest = certificateSigningRequest,
				DiscoveredAddresses = addresses
			});
			using var pipe = new NamedPipeClientStream(
				".",
				PipeName,
				PipeDirection.InOut,
				PipeOptions.None);
			pipe.Connect(ConnectionTimeoutMilliseconds);
			WriteMessage(pipe, request);
			SignResponse response = JsonSerializer.Deserialize<SignResponse>(ReadMessage(pipe))
				?? throw new InvalidDataException("The certificate signer returned an empty response.");
			if (!string.IsNullOrEmpty(response.Error))
				throw new CryptographicException(response.Error);
			if (response.Certificate == null ||
				response.AuthorityCertificate == null ||
				string.IsNullOrWhiteSpace(response.AuthorityThumbprint))
				throw new InvalidDataException("The certificate signer returned an incomplete certificate response.");

			ValidateResponse(
				response,
				certificateSigningRequest,
				serverUrl,
				addresses,
				expectedAuthorityThumbprint);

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

		[SupportedOSPlatform("windows")]
		public static void RunAsService(string[] args)
		{
			if (!OperatingSystem.IsWindows())
				throw new PlatformNotSupportedException("The Windows certificate signer service can only run on Windows.");

			string enterpriseSidValue = GetArgumentValue(args, "--enterprise-sid");
			if (string.IsNullOrWhiteSpace(enterpriseSidValue))
				throw new ArgumentException("A valid Enterprise process SID is required to start the certificate signer service.");

			using IHost host = Host.CreateDefaultBuilder(Array.Empty<string>())
				.UseContentRoot(Path.GetDirectoryName(typeof(WindowsServerCertificateSigner).Assembly.Location))
				.UseWindowsService(options => options.ServiceName = ServiceName)
				.ConfigureServices(services =>
				{
					services.AddSingleton(enterpriseSidValue);
					services.AddHostedService<WindowsServerCertificateSignerWorker>();
				})
				.Build();
			host.Run();
		}

		private static string GetArgumentValue(string[] args, string name)
		{
			for (int index = 0; index < args.Length - 1; index++)
			{
				if (string.Equals(args[index], name, StringComparison.OrdinalIgnoreCase))
					return args[index + 1];
			}

			throw new ArgumentException($"The required '{name}' service argument is missing.");
		}

		private sealed class WindowsServerCertificateSignerWorker : BackgroundService
		{
			private readonly string _enterpriseSidValue;
			private readonly ILogger<WindowsServerCertificateSignerWorker> _logger;

			public WindowsServerCertificateSignerWorker(
				string enterpriseSidValue,
				ILogger<WindowsServerCertificateSignerWorker> logger)
			{
				_enterpriseSidValue = enterpriseSidValue ?? throw new ArgumentNullException(nameof(enterpriseSidValue));
				_logger = logger ?? throw new ArgumentNullException(nameof(logger));
			}

			protected override async Task ExecuteAsync(CancellationToken stoppingToken)
			{
				using NamedPipeServerStream pipe = CreatePipe();
				while (!stoppingToken.IsCancellationRequested)
				{
					bool connectionAccepted = false;
					try
					{
						await pipe.WaitForConnectionAsync(stoppingToken);
						connectionAccepted = true;
						HandleConnection(pipe);
					}
					catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
					{
						break;
					}
					catch (Exception ex) when (!(ex is OutOfMemoryException) &&
						!(ex is StackOverflowException) &&
						!(ex is AccessViolationException))
					{
						_logger.LogError(ex, "Certificate signer request failed.");
						if (pipe.IsConnected)
							TryWriteError(pipe, ex.Message);
					}
					finally
					{
						if (connectionAccepted)
							pipe.Disconnect();
					}
				}
			}

			private NamedPipeServerStream CreatePipe()
			{
				if (!OperatingSystem.IsWindows())
					throw new PlatformNotSupportedException("The Windows certificate signer pipe is not available on this platform.");

				var security = new PipeSecurity();
				security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
				security.AddAccessRule(new PipeAccessRule(
					new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
					PipeAccessRights.FullControl,
					AccessControlType.Allow));
				security.AddAccessRule(new PipeAccessRule(
					new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
					PipeAccessRights.FullControl,
					AccessControlType.Allow));
				security.AddAccessRule(new PipeAccessRule(
					new SecurityIdentifier(_enterpriseSidValue),
					PipeAccessRights.ReadWrite,
					AccessControlType.Allow));

				return NamedPipeServerStreamAcl.Create(
					PipeName,
					PipeDirection.InOut,
					maxNumberOfServerInstances: 1,
					PipeTransmissionMode.Byte,
					PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
					inBufferSize: 4096,
					outBufferSize: 4096,
					security);
			}

			private static void HandleConnection(Stream pipe)
			{
				byte[] requestBytes = ReadMessage(pipe);
				SignRequest request = JsonSerializer.Deserialize<SignRequest>(requestBytes)
					?? throw new InvalidDataException("The certificate signer request was empty.");
				if (request.CertificateSigningRequest == null ||
					request.CertificateSigningRequest.Length == 0 ||
					request.DiscoveredAddresses == null ||
					!Uri.TryCreate(request.ServerUrl, UriKind.Absolute, out Uri serverUrl))
					throw new InvalidDataException("The certificate signer request is invalid.");

				using X509Certificate2 certificateAuthority = ServerCertificateAuthorityStore.Open();
				using X509Certificate2 certificate = ServerCertificateIssuer.Issue(
					certificateAuthority,
					request.CertificateSigningRequest,
					serverUrl,
					request.DiscoveredAddresses);

				var response = new SignResponse
				{
					Certificate = certificate.RawData,
					AuthorityCertificate = certificateAuthority.RawData,
					AuthorityThumbprint = certificateAuthority.Thumbprint,
					NotAfterUtc = certificate.NotAfter.ToUniversalTime()
				};
				WriteMessage(pipe, JsonSerializer.SerializeToUtf8Bytes(response));
			}

			private void TryWriteError(Stream pipe, string message)
			{
				try
				{
					WriteMessage(pipe, JsonSerializer.SerializeToUtf8Bytes(new SignResponse
					{
						Error = message.Length > 2048 ? message[..2048] : message
					}));
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) &&
					!(ex is StackOverflowException) &&
					!(ex is AccessViolationException))
				{
					_logger.LogWarning(ex, "Could not return the certificate signer error to the local caller.");
				}
			}
		}
	}
}
