// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FuseCP.Providers.OS;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FuseCP.Agent
{
	[SupportedOSPlatform("linux")]
	internal static class LinuxServerCertificateActivatorService
	{
		private const int MaximumMessageBytes = 128 * 1024;
		private const int IoTimeoutMilliseconds = 10000;

		internal static void Run()
		{
			if (!System.OperatingSystem.IsLinux())
				throw new PlatformNotSupportedException("The Linux Server certificate activator requires Linux.");
			string directory = Directory.GetCurrentDirectory();
			LinuxServerFileSecurity.ValidateConfigurationDirectory(directory);
			using IHost host = BuildHost(directory);
			RunHost(host);
		}

		internal static void RunHost(IHost host)
		{
			Worker worker = host.Services.GetRequiredService<Worker>();
			host.Run();
			worker.ThrowIfFailed();
		}

		internal static IHost BuildHost(string directory) =>
			BuildHost(directory, LinuxServerCertificateActivationSocket.Path);

		internal static IHost BuildHost(string directory, string socketPath)
		{
			LinuxServerFileSecurity.ValidateConfigurationDirectory(directory);
			return Host.CreateDefaultBuilder(Array.Empty<string>())
				.UseContentRoot(directory)
				.ConfigureAppConfiguration(configuration =>
					configuration.AddJsonFile("appsettings.hardened.json", optional: true, reloadOnChange: false))
				.ConfigureServices(services =>
				{
					services.AddSingleton(new ServicePaths(directory, socketPath));
					services.AddSingleton<Worker>();
					services.AddHostedService(provider => provider.GetRequiredService<Worker>());
				})
				.Build();
		}

		private sealed record ServicePaths(string Directory, string SocketPath);

		private sealed class Worker : BackgroundService
		{
			private readonly IConfiguration configuration;
			private readonly ILogger<Worker> logger;
			private readonly ServicePaths paths;
			private ExceptionDispatchInfo failure;

			public Worker(IConfiguration configuration, ILogger<Worker> logger, ServicePaths paths)
			{
				this.configuration = configuration;
				this.logger = logger;
				this.paths = paths;
			}

			protected override async Task ExecuteAsync(CancellationToken stoppingToken)
			{
				try
				{
					await RunWorkerAsync(stoppingToken);
				}
				catch (Exception exception) when (!IsFatal(exception))
				{
					failure = ExceptionDispatchInfo.Capture(exception);
					throw;
				}
			}

			internal void ThrowIfFailed() => failure?.Throw();

			private async Task RunWorkerAsync(CancellationToken stoppingToken)
			{
				string directory = paths.Directory;
				LinuxServerFileSecurity.ValidateConfigurationDirectory(directory);
				if (!configuration.GetValue<bool>("LinuxServer:LiveCertificateReload"))
					throw new InvalidOperationException("Linux Server certificate activation requires live certificate reload.");
				string url = Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ??
					Environment.GetEnvironmentVariable("DOTNET_URLS") ?? configuration["applicationUrls"];
				if (string.IsNullOrWhiteSpace(url) || url.Contains(';') ||
					!Uri.TryCreate(url, UriKind.Absolute, out Uri serverUrl))
					throw new InvalidOperationException("Linux Server certificate activation requires one configured HTTPS URL.");
				string certificatePath = configuration["ServerCertificate:File"];
				string password = configuration["ServerCertificate:Password"];
				string passwordFile = configuration["ServerCertificate:KeyFile"];
				if (!string.IsNullOrWhiteSpace(passwordFile))
				{
					LinuxServerFileSecurity.ValidatePrivateFile(passwordFile);
					password = File.ReadAllText(passwordFile);
				}
				var activator = new LinuxServerCertificateActivator(directory, certificatePath, password, serverUrl);
				activator.ValidatePersistedState();
				using (var current = new LinuxServerLiveCertificate(certificatePath, password))
					current.GetCertificate();

			string socketPath = paths.SocketPath;
			LinuxServerFileSecurity.ValidatePrivateDirectory(Path.GetDirectoryName(socketPath));
			if (LinuxServerFileSecurity.Exists(socketPath))
				throw new IOException("The Linux Server certificate activation socket already exists; inspect it before restarting the helper.");

			// Transitional: also serve the pre-rename socket path while older Core
			// components may still connect there. Only bound when the legacy runtime
			// directory exists. Remove after one release cycle.
			string legacySocketPath = null;
			if (LinuxServerCertificateActivationSocket.LegacyPath != socketPath &&
				Directory.Exists(Path.GetDirectoryName(LinuxServerCertificateActivationSocket.LegacyPath)))
			{
				legacySocketPath = LinuxServerCertificateActivationSocket.LegacyPath;
				if (LinuxServerFileSecurity.Exists(legacySocketPath))
				{
					logger.LogWarning("Removing stale legacy activation socket '{Path}'.", legacySocketPath);
					File.Delete(legacySocketPath);
				}
			}

			async Task AcceptLoopAsync(Socket listener, string path, CancellationToken token)
			{
				while (!token.IsCancellationRequested)
				{
					using Socket connection = await listener.AcceptAsync(token);
					try
					{
						LinuxServerCertificateActivationSocket.RequireRootPeer(connection);
						using var stream = new NetworkStream(connection, ownsSocket: false)
						{
							ReadTimeout = IoTimeoutMilliseconds,
							WriteTimeout = IoTimeoutMilliseconds
						};
						try
						{
							ServerCertificateActivationPipeRequest request =
								JsonSerializer.Deserialize<ServerCertificateActivationPipeRequest>(ReadMessage(stream))
								?? throw new InvalidDataException("The Server certificate activation request was empty.");
							WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(activator.HandleRequest(request)));
						}
						catch (Exception ex) when (!IsFatal(ex))
						{
							logger.LogError(ex, "Linux Server certificate activation request failed.");
							try
							{
								WriteMessage(stream, JsonSerializer.SerializeToUtf8Bytes(new ServerCertificateActivationPipeResponse
								{
									Error = ex.Message.Length > 2048 ? ex.Message[..2048] : ex.Message
								}));
							}
							catch (Exception writeException) when (!IsFatal(writeException))
							{
								logger.LogWarning(writeException, "Unable to return the Linux Server certificate activation error.");
							}
						}
					}
					catch (Exception ex) when (!IsFatal(ex))
					{
						logger.LogError(ex, "Linux Server certificate activation connection rejected.");
					}
				}
			}

			bool listening = false;
			string legacyBoundPath = null;
			try
			{
				using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
				listener.Bind(new UnixDomainSocketEndPoint(socketPath));
				File.SetUnixFileMode(socketPath, System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite);
				listener.Listen(8);
				listening = true;

				Socket legacyCandidate = null;
				Task legacyLoop = null;
				if (legacySocketPath != null)
				{
					try
					{
						legacyCandidate = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
						legacyCandidate.Bind(new UnixDomainSocketEndPoint(legacySocketPath));
						File.SetUnixFileMode(legacySocketPath, System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite);
						legacyCandidate.Listen(8);
					}
					catch (Exception ex) when (!IsFatal(ex))
					{
						logger.LogWarning(ex, "Unable to bind the legacy activation socket '{Path}'; continuing with the renamed socket only.", legacySocketPath);
						legacyCandidate?.Dispose();
						legacyCandidate = null;
					}
					if (legacyCandidate != null)
					{
						legacyBoundPath = legacySocketPath;
						legacyLoop = AcceptLoopAsync(legacyCandidate, legacySocketPath, stoppingToken);
					}
				}

				var loops = new List<Task> { AcceptLoopAsync(listener, socketPath, stoppingToken) };
				if (legacyLoop != null)
					loops.Add(legacyLoop);
				if (legacyCandidate != null)
				{
					using (legacyCandidate)
					{
						await Task.WhenAll(loops);
					}
				}
				else
				{
					await Task.WhenAll(loops);
				}
			}
			catch (OperationCanceledException) when (listening && stoppingToken.IsCancellationRequested)
			{
				logger.LogDebug("Linux Server certificate activation listener stopped.");
			}
			finally
			{
				if (legacyBoundPath != null)
					File.Delete(legacyBoundPath);
				if (listening)
					File.Delete(socketPath);
			}
			}
		}

		private static byte[] ReadMessage(Stream stream)
		{
			Span<byte> header = stackalloc byte[sizeof(int)];
			stream.ReadExactly(header);
			int length = BinaryPrimitives.ReadInt32LittleEndian(header);
			if (length <= 0 || length > MaximumMessageBytes)
				throw new InvalidDataException("The Server certificate activation message is outside the permitted size.");
			byte[] message = new byte[length];
			stream.ReadExactly(message);
			return message;
		}

		private static void WriteMessage(Stream stream, byte[] message)
		{
			if (message.Length == 0 || message.Length > MaximumMessageBytes)
				throw new InvalidDataException("The Server certificate activation response is outside the permitted size.");
			Span<byte> header = stackalloc byte[sizeof(int)];
			BinaryPrimitives.WriteInt32LittleEndian(header, message.Length);
			stream.Write(header);
			stream.Write(message);
			stream.Flush();
		}

		private static bool IsFatal(Exception exception) =>
			exception is OutOfMemoryException or StackOverflowException or AccessViolationException;
	}
}
