// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using FuseCP.Providers;
using FuseCP.Agent;

[assembly: InternalsVisibleTo("FuseCP.UniversalInstaller.Tests")]

namespace FuseCP.UniversalInstaller;

public enum LinuxServerCertificateMode
{
	SelfSigned,
	Existing,
	Http
}

public sealed class LinuxServerSetupOptions
{
	public string Host { get; set; }
	public int Port { get; set; } = 9003;
	public string ServerPassword { get; set; }
	public LinuxServerCertificateMode CertificateMode { get; set; }
	public byte[] CertificateBytes { get; set; }
	public string CertificatePassword { get; set; }
	public bool AllowInsecureHttp { get; set; }
	public bool EnableExperimentalCertificateActivator { get; set; }
}

public static class LinuxServerSetup
{
	private const string ConfigurationDirectory = "/etc/fusecp/server";
	private const string ServerExecutable = "/usr/lib/fusecp/agent/FuseCP.Agent";
	private const string ServerServiceUnit = "fusecp-agent.service";
	private const int MinimumPasswordLength = 16;
	private const int GeneratedPasswordLength = 24;
	// Unambiguous alphabet (no 0/O, 1/l/I) so the one-time printed password
	// is easy to transcribe into the Enterprise configuration.
	private const string PasswordAlphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKMNPQRSTUVWXYZ23456789";

	public static void RunInteractive()
	{
		if (!System.OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("Linux Server setup requires Linux.");
		LinuxServerFileSecurity.RequireRoot();
		if (Console.IsInputRedirected)
			throw new InvalidOperationException("Linux Server setup requires an interactive terminal; do not pass passwords on the command line.");
		if (!File.Exists(ServerExecutable))
			throw new FileNotFoundException("Install the Linux Server package before running setup.", ServerExecutable);

		Console.WriteLine("FuseCP Server runs as root. Restrict its network access to trusted Core hosts.");
		Console.WriteLine("The listener binds all network interfaces; configure your firewall separately.");
		var options = new LinuxServerSetupOptions
		{
			Host = ReadRequired("Server DNS name or IP address used by Core: "),
			Port = ReadPort(),
			// Generated, not typed: the password is entered once into the
			// Enterprise configuration and never touched again afterwards.
			ServerPassword = GenerateServerPassword()
		};

		Console.WriteLine("Transport: [1] self-signed HTTPS (default), [2] existing PFX, [3] unencrypted HTTP");
		switch (ReadLine("Choice: ").Trim())
		{
			case "":
			case "1":
				options.CertificateMode = LinuxServerCertificateMode.SelfSigned;
				break;
			case "2":
				options.CertificateMode = LinuxServerCertificateMode.Existing;
				options.CertificateBytes = File.ReadAllBytes(ReadRequired("PFX file path: "));
				options.CertificatePassword = ReadSecret("PFX password: ");
				break;
			case "3":
				Console.WriteLine("WARNING: HTTP exposes credentials and privileged Server operations to the network.");
				if (ReadLine("Type HTTP to acknowledge this risk: ") != "HTTP")
					throw new InvalidOperationException("Unencrypted HTTP was not explicitly confirmed.");
				options.CertificateMode = LinuxServerCertificateMode.Http;
				options.AllowInsecureHttp = true;
				break;
			default:
				throw new InvalidOperationException("Unknown transport choice; no configuration was written.");
		}

		if (options.CertificateMode != LinuxServerCertificateMode.Http)
		{
			Console.WriteLine("Experimental certificate activator: not production-ready; managed enrollment remains disabled.");
			Console.WriteLine("This opts into live TLS certificate reload; it does not start or enable the activator.");
			options.EnableExperimentalCertificateActivator = string.Equals(
				ReadLine("Configure experimental live reload? [y/N]: ").Trim(), "y", StringComparison.OrdinalIgnoreCase);
		}

		if (!string.Equals(ReadLine("Create a new Server configuration? [y/N]: ").Trim(), "y", StringComparison.OrdinalIgnoreCase))
		{
			Console.WriteLine("Setup cancelled; no configuration was written.");
			return;
		}

		string fingerprint = Provision(ConfigurationDirectory, options);
		Console.WriteLine($"Configuration created in {ConfigurationDirectory}.");
		Console.WriteLine();
		Console.WriteLine("Generated Server password (printed once; stored only as a SHA hash and not recoverable):");
		Console.WriteLine($"    {options.ServerPassword}");
		Console.WriteLine("Enter this password in Core when adding this Server. It is required once;");
		Console.WriteLine("Core then authenticates automatically and the password is never needed again.");
		Console.WriteLine();
		if (fingerprint != null)
		{
			Console.WriteLine($"Server certificate SHA-256 fingerprint: {fingerprint}");
			Console.WriteLine("Verify the fingerprint through a trusted channel when configuring Core.");
			if (options.CertificateMode == LinuxServerCertificateMode.SelfSigned)
				Console.WriteLine($"Transfer {ConfigurationDirectory}/server.crt through a trusted channel and configure Core to trust it.");
		}
		// Parity with the Windows/console installer finish summary: offer the paste-ready join token
		// carrying name, URL, certificate pin and detected OS - never the Server password. The format
		// lives in shared source so this Agent-linked compilation emits identical tokens.
		string joinToken = ServerJoinTokenFormat.Build(
			System.Environment.MachineName,
			new UriBuilder(options.CertificateMode == LinuxServerCertificateMode.Http ? "http" : "https",
				options.Host, options.Port).Uri.AbsoluteUri,
			fingerprint,
			ServerJoinTokenFormat.DetectOperatingSystemText());
		if (!string.IsNullOrEmpty(joinToken))
		{
			Console.WriteLine();
			Console.WriteLine("Server join token (paste into Core when adding this Server; carries the name,");
			Console.WriteLine("URL and certificate pin, never the password):");
			Console.WriteLine($"    {joinToken}");
		}
		Console.WriteLine();
		if (!Directory.Exists("/run/systemd/system"))
		{
			Console.WriteLine("systemd is not running on this system, so the FuseCP Server service was not enabled or started.");
			Console.WriteLine("After booting with systemd, review the configuration and firewall, then run:");
			Console.WriteLine($"    systemctl daemon-reload && systemctl enable --now {ServerServiceUnit}");
		}
		else if (StartFuseCPService(true, RunSystemctlForSetup) == LinuxServerSetup.StartStatus.Started)
		{
			Console.WriteLine($"FuseCP Server enabled and started ({ServerServiceUnit}).");
		}
		else
		{
			Console.WriteLine();
			Console.WriteLine("WARNING: the FuseCP Server service could NOT be enabled or started.");
			Console.WriteLine($"The configuration in {ConfigurationDirectory} was written successfully and retained, but the Server is not running.");
			Console.WriteLine("Review the configuration and firewall, then start it manually:");
			Console.WriteLine($"    systemctl daemon-reload && systemctl enable --now {ServerServiceUnit}");
			Environment.ExitCode = 1;
		}
		if (options.EnableExperimentalCertificateActivator)
			Console.WriteLine("The experimental root-only activator must be reviewed and started separately; managed enrollment remains disabled.");
	}

	internal enum StartStatus
	{
		Started,
		SkippedNoSystemd,
		Failed
	}

	// Pure-logic wrapper around the systemctl start sequence so unit tests can run
	// on any OS without root or systemd. daemon-reload runs first because the package
	// postinst skips it when systemd was not running at install time.
	internal static StartStatus StartFuseCPService(bool systemdRunning, Func<IReadOnlyList<string>, string> runSystemctl)
	{
		if (!systemdRunning)
			return StartStatus.SkippedNoSystemd;
		try
		{
			runSystemctl(new[] { "daemon-reload" });
			runSystemctl(new[] { "enable", "--now", ServerServiceUnit });
			return StartStatus.Started;
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			return StartStatus.Failed;
		}
	}

	private static string RunSystemctlForSetup(IReadOnlyList<string> arguments)
	{
		const string systemctl = "/usr/bin/systemctl";
		var start = new ProcessStartInfo(systemctl)
		{
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};
		foreach (string argument in arguments)
			start.ArgumentList.Add(argument);
		using var process = Process.Start(start)
			?? throw new InvalidOperationException("Could not start systemctl to enable and start the FuseCP Server service.");
		var stdout = process.StandardOutput.ReadToEndAsync();
		var stderr = process.StandardError.ReadToEndAsync();
		process.WaitForExit();
		string output = (stdout.GetAwaiter().GetResult() + Environment.NewLine + stderr.GetAwaiter().GetResult()).Trim();
		if (process.ExitCode != 0)
			throw new InvalidOperationException($"systemctl {string.Join(' ', arguments)} failed (exit {process.ExitCode}): {output}");
		return output;
	}

	public static string Provision(string directory, LinuxServerSetupOptions options)
	{
		if (!System.OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("Linux Server setup requires Linux.");
		ArgumentNullException.ThrowIfNull(options);
		LinuxServerFileSecurity.RequireRoot();
		if (string.IsNullOrWhiteSpace(options.Host) || Uri.CheckHostName(options.Host) == UriHostNameType.Unknown)
			throw new InvalidOperationException("A valid Server DNS name or IP address is required.");
		if (options.Port < 1 || options.Port > 65535)
			throw new InvalidOperationException("The Server port must be between 1 and 65535.");
		if (string.IsNullOrWhiteSpace(options.ServerPassword) || options.ServerPassword.Length < MinimumPasswordLength)
			throw new InvalidOperationException($"The Server password must contain at least {MinimumPasswordLength} characters.");
		if (!Enum.IsDefined(options.CertificateMode))
			throw new InvalidOperationException("Unknown Server transport choice.");
		if (options.CertificateMode == LinuxServerCertificateMode.Http && !options.AllowInsecureHttp)
			throw new InvalidOperationException("Unencrypted HTTP requires explicit confirmation.");
		if (options.CertificateMode == LinuxServerCertificateMode.Http && options.EnableExperimentalCertificateActivator)
			throw new InvalidOperationException("The experimental certificate activator requires HTTPS.");

		byte[] certificateBytes = null;
		byte[] publicCertificate = null;
		string certificatePassword = null;
		string fingerprint = null;
		if (options.CertificateMode != LinuxServerCertificateMode.Http)
		{
			byte[] existingCertificate = options.CertificateBytes == null ? null : (byte[])options.CertificateBytes.Clone();
			using X509Certificate2 certificate = options.CertificateMode == LinuxServerCertificateMode.SelfSigned
				? ServerSelfSignedCertificate.Create(options.Host)
				: LoadExistingCertificate(existingCertificate, options.CertificatePassword);
			LinuxServerServiceConfiguration.ValidateCertificate(certificate, options.Host);
			fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
			publicCertificate = Encoding.ASCII.GetBytes(certificate.ExportCertificatePem());
			if (options.CertificateMode == LinuxServerCertificateMode.SelfSigned)
			{
				certificatePassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
				certificateBytes = certificate.Export(X509ContentType.Pkcs12, certificatePassword);
			}
			else
			{
				certificatePassword = options.CertificatePassword;
				certificateBytes = existingCertificate;
			}
		}

		string scheme = options.CertificateMode == LinuxServerCertificateMode.Http ? "http" : "https";
		string url = new UriBuilder(scheme, options.Host, options.Port).Uri.AbsoluteUri;
		var settings = new
		{
			applicationUrls = url,
			Server = new { Password = Cryptor.SHA256(options.ServerPassword) },
			LinuxServer = new
			{
				AllowInsecureHttp = options.CertificateMode == LinuxServerCertificateMode.Http,
				LiveCertificateReload = options.EnableExperimentalCertificateActivator
			},
			ServerCertificate = certificateBytes == null ? null : new
			{
				File = Path.Join(directory, "server.pfx"),
				Password = certificatePassword
			}
		};

		try
		{
			LinuxServerFileSecurity.CreateConfigurationDirectory(directory);
			if (certificateBytes != null)
			{
				WritePrivateFile(Path.Join(directory, "server.pfx"), certificateBytes);
				WritePrivateFile(Path.Join(directory, "server.crt"), publicCertificate);
			}
			WritePrivateFile(Path.Join(directory, "appsettings.hardened.json"), Encoding.UTF8.GetBytes("{}\n"));
			WritePrivateFile(Path.Join(directory, "appsettings.json"),
				Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(settings, Formatting.Indented)));
			LinuxServerFileSecurity.ValidateConfigurationDirectory(directory);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
		{
			throw new InvalidOperationException($"Setup did not complete. Existing or incomplete configuration at '{directory}' was retained; inspect it before retrying.", ex);
		}
		return fingerprint;
	}

	private static X509Certificate2 LoadExistingCertificate(byte[] certificateBytes, string password)
	{
		if (certificateBytes == null || certificateBytes.Length == 0 || string.IsNullOrEmpty(password))
			throw new InvalidOperationException("An existing PFX and its nonempty password are required.");
		try
		{
			return X509CertificateLoader.LoadPkcs12(certificateBytes, password);
		}
		catch (CryptographicException ex)
		{
			throw new InvalidOperationException("Unable to load the existing PFX and private key.", ex);
		}
	}

	private static void WritePrivateFile(string path, byte[] contents)
	{
		if (!System.OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("Linux Server setup requires Linux.");
		using var file = new FileStream(path, new FileStreamOptions
		{
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			Share = FileShare.None,
			UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
		});
		file.Write(contents);
		File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
	}

	private static string ReadLine(string prompt)
	{
		Console.Write(prompt);
		return Console.ReadLine() ?? throw new EndOfStreamException("Setup input ended.");
	}

	private static string ReadRequired(string prompt)
	{
		string value = ReadLine(prompt).Trim();
		return string.IsNullOrEmpty(value) ? throw new InvalidOperationException("A value is required.") : value;
	}

	private static int ReadPort()
	{
		string value = ReadLine("Server TCP port [9003]: ").Trim();
		if (value.Length == 0) return 9003;
		if (!int.TryParse(value, out int port) || port < 1 || port > 65535)
			throw new InvalidOperationException("The Server port must be between 1 and 65535.");
		return port;
	}

	private static string GenerateServerPassword()
	{
		// 24 characters from a 54-character alphabet (~138 bits of entropy),
		// comfortably above the minimum length Provision enforces.
		var password = new StringBuilder(GeneratedPasswordLength);
		for (int i = 0; i < GeneratedPasswordLength; i++)
			password.Append(PasswordAlphabet[RandomNumberGenerator.GetInt32(PasswordAlphabet.Length)]);
		return password.ToString();
	}

	private static string ReadSecret(string prompt)
	{
		Console.Write(prompt);
		var value = new StringBuilder();
		while (true)
		{
			ConsoleKeyInfo key = Console.ReadKey(intercept: true);
			if (key.Key == ConsoleKey.Enter) break;
			if (key.Key == ConsoleKey.Backspace)
			{
				if (value.Length > 0) value.Length--;
			}
			else if (!char.IsControl(key.KeyChar))
				value.Append(key.KeyChar);
		}
		Console.WriteLine();
		return value.ToString();
	}
}
