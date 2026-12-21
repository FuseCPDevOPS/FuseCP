// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FuseCP.EnterpriseServer
{
	[SupportedOSPlatform("linux")]
	public static class LinuxServerCertificateSignerSetup
	{
		private const string SignerUser = "fusecp-certificate-signer";
		private const string SocketGroup = "fusecp-certificate-enterprise";
		private const string SignerService = "fusecp-certificate-signer.service";
		private const string SignerConfiguration = "/etc/fusecp/certificate-signer.conf";
		private const string AuthorityDirectory = "/etc/fusecp/certificate-authority";
		private const string SignerServiceUnit = "/etc/systemd/system/fusecp-certificate-signer.service";
		private const string EnterpriseDropInName = "50-fusecp-certificate-signer.conf";

		public static void RunInteractive()
		{
			if (!OperatingSystem.IsLinux())
				throw new PlatformNotSupportedException("Linux certificate signer setup requires Linux.");
			RequireRoot();
			if (Console.IsInputRedirected)
				throw new InvalidOperationException("Signer setup requires an interactive terminal; do not pass the CA passphrase on the command line.");
			if (!File.Exists(SignerServiceUnit))
				throw new FileNotFoundException("Install FuseCP Enterprise to create the certificate signer service before running setup.", SignerServiceUnit);

			Console.WriteLine("This setup creates a dedicated CA for Enterprise and Servers on this Linux host.");
			Console.WriteLine("The signer runs as a separate non-root user; the CA private key is encrypted at rest.");
			Console.WriteLine("The CA passphrase is needed for an offline backup and administrator-led recovery.");
			string processUnit = ReadRequired("Systemd service unit hosting the Enterprise process (for example fusecp-enterpriseserver.service or fusecp-portal.service): ");
			byte[] password = ReadConfirmedPassphrase();
			try
			{
				if (!string.Equals(ReadLine("Type PROVISION to create the signer and CA: "), "PROVISION", StringComparison.Ordinal))
				{
					Console.WriteLine("Setup cancelled; no signer state was created.");
					return;
				}

				string thumbprint = Provision(processUnit, password);
				Console.WriteLine($"Signer credentials and CA created. CA thumbprint: {thumbprint}");
				Console.WriteLine($"Back up {AuthorityDirectory}/authority.crt and authority.pk8 offline, and store the CA passphrase separately.");
				Console.WriteLine("password.cred is host-key encrypted and is not a portable CA backup.");
				Console.WriteLine("No service was enabled, started, or restarted.");
				Console.WriteLine($"After reviewing the configuration, restart the Enterprise host with: systemctl restart {processUnit}");
				Console.WriteLine($"Then enable the signer when ready: systemctl enable --now {SignerService}");
			}
			finally
			{
				CryptographicOperations.ZeroMemory(password);
			}
		}

		internal const int MaxProvisionRequestBytes = 16 * 1024;

		// Non-interactive provisioning entry point for installer/automation callers.
		// Reads {"processUnit":"<unit>.service","passphraseBase64":"<b64>"} from stdin so the
		// passphrase never appears in command-line arguments, and delegates to Provision()
		// with all of its gates and preserve-never-rotate semantics unchanged. The decoded
		// password is owned by Provision(), which zeroizes it on every exit path.
		public static void ProvisionFromStandardInput()
		{
			RequireRoot();

			byte[] password = null;
			try
			{
				string requestJson = ReadStandardInputWithLimit();
				(string processUnit, byte[] parsed) = ParseProvisionRequest(requestJson);
				password = parsed;

				string thumbprint = Provision(processUnit, password);
				Console.WriteLine($"CA_THUMBPRINT={thumbprint}");
				Console.WriteLine($"Signer credentials and CA created. CA thumbprint: {thumbprint}");
				Console.WriteLine($"Back up {AuthorityDirectory}/authority.crt and authority.pk8 offline, and store the CA passphrase separately.");
				Console.WriteLine("password.cred is host-key encrypted and is not a portable CA backup.");
				Console.WriteLine("No service was enabled, started, or restarted.");
				Console.WriteLine($"After reviewing the configuration, restart the Enterprise host with: systemctl restart {processUnit}");
				Console.WriteLine($"Then enable the signer when ready: systemctl enable --now {SignerService}");
			}
			finally
			{
				// Provision() zeroizes the password itself once entered; this guard only covers
				// failures between parsing and that hand-off (ZeroMemory on zeros is harmless).
				if (password != null)
					CryptographicOperations.ZeroMemory(password);
			}
		}

		internal static (string ProcessUnit, byte[] Password) ParseProvisionRequest(string requestJson)
		{
			JsonDocument document;
			try
			{
				document = JsonDocument.Parse(requestJson);
			}
			catch (JsonException ex)
			{
				throw new InvalidOperationException($"The provisioning request is not valid JSON: {ex.Message}", ex);
			}
			using (document)
			{
				if (document.RootElement.ValueKind != JsonValueKind.Object)
					throw new InvalidOperationException("The provisioning request must be a JSON object.");

				string processUnit = null;
				string passphraseBase64 = null;
				foreach (JsonProperty property in document.RootElement.EnumerateObject())
				{
					if (property.NameEquals("processUnit"))
					{
						if (processUnit != null || property.Value.ValueKind != JsonValueKind.String)
							throw new InvalidOperationException("The provisioning request needs exactly one string 'processUnit'.");
						processUnit = property.Value.GetString();
					}
					else if (property.NameEquals("passphraseBase64"))
					{
						if (passphraseBase64 != null || property.Value.ValueKind != JsonValueKind.String)
							throw new InvalidOperationException("The provisioning request needs exactly one string 'passphraseBase64'.");
						passphraseBase64 = property.Value.GetString();
					}
					else
					{
						throw new InvalidOperationException($"The provisioning request contains an unsupported property '{property.Name}'.");
					}
				}
				if (string.IsNullOrEmpty(processUnit))
					throw new InvalidOperationException("The provisioning request needs a 'processUnit'.");
				if (passphraseBase64 == null)
					throw new InvalidOperationException("The provisioning request needs a 'passphraseBase64'.");

				byte[] password;
				try
				{
					password = Convert.FromBase64String(passphraseBase64);
				}
				catch (FormatException ex)
				{
					throw new InvalidOperationException("The provisioning request passphrase is not valid Base64.", ex);
				}
				if (password.Length < 32 || password.Length > 1024)
				{
					CryptographicOperations.ZeroMemory(password);
					throw new InvalidOperationException("The CA passphrase must contain 32 to 1024 UTF-8 bytes.");
				}
				return (processUnit, password);
			}
		}

		private static string ReadStandardInputWithLimit()
		{
			Stream input = Console.OpenStandardInput();
			using var buffer = new MemoryStream();
			var chunk = new byte[4096];
			int read;
			while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
			{
				buffer.Write(chunk, 0, read);
				if (buffer.Length > MaxProvisionRequestBytes)
					throw new InvalidOperationException("The provisioning request exceeds the supported size.");
			}
			return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
		}

		internal static string Provision(
			string processUnit,
			byte[] password,
			LinuxServerCertificateSignerSetupPaths paths = null,
			ILinuxServerCertificateSignerSetupCommandRunner commands = null)
		{
			ArgumentNullException.ThrowIfNull(password);
			paths ??= LinuxServerCertificateSignerSetupPaths.Default;
			commands ??= new LinuxServerCertificateSignerSetupCommandRunner();
			try
			{
				if (!OperatingSystem.IsLinux())
					throw new PlatformNotSupportedException("Linux certificate signer setup requires Linux.");
				RequireRoot();
				if (password.Length < 32 || password.Length > 1024)
					throw new ArgumentException("The CA passphrase must contain 32 to 1024 UTF-8 bytes.", nameof(password));
				if (!Regex.IsMatch(processUnit ?? string.Empty, @"\A[A-Za-z0-9_.@:-]+\.service\z", RegexOptions.CultureInvariant))
					throw new InvalidOperationException("Enter a valid systemd service unit name hosting the Enterprise process.");
				if (!EntryExists(paths.SignerServiceUnit, commands))
					throw new FileNotFoundException("Install FuseCP Enterprise to create the certificate signer service before running setup.", paths.SignerServiceUnit);

				RequireSystemdCredentialsVersion(commands);
				string enterpriseUser = ValidateProcessHostUnit(processUnit, commands);
				string enterpriseUidText = RunText(commands, "id", "-u", enterpriseUser);
				if (!uint.TryParse(enterpriseUidText, NumberStyles.None, CultureInfo.InvariantCulture, out uint enterpriseUid) || enterpriseUid == 0)
					throw new InvalidOperationException("The Enterprise host service must run as an existing non-root Linux user.");

				EnsureAccountDoesNotExist(commands, "group", SocketGroup);
				EnsureAccountDoesNotExist(commands, "passwd", SignerUser);
				// The validated unit name contains no path separators and cannot be rooted on Linux.
				string dropInDirectory = Path.Join(paths.SystemdUnitDirectory, processUnit + ".d");
				string dropIn = Path.Join(dropInDirectory, EnterpriseDropInName);
				string authorityDirectory = Path.Join(paths.FuseCpDirectory, "certificate-authority");
				EnsureFreshProvisioningState(paths, commands, authorityDirectory, dropIn);
				EnsureDirectory(paths.FuseCpDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite |
					UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
					UnixFileMode.OtherRead | UnixFileMode.OtherExecute, create: true, commands);
				EnsureDirectory(paths.SystemdUnitDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite |
					UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
					UnixFileMode.OtherRead | UnixFileMode.OtherExecute, create: false, commands);

				EnsureDirectory(authorityDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite |
					UnixFileMode.UserExecute, create: true, commands);
				LinuxServerCertificateAuthority.Create(password, out byte[] certificateBytes, out byte[] encryptedKey);
				string thumbprint;
				try
				{
					using X509Certificate2 authority = LinuxServerCertificateAuthority.Open(certificateBytes, encryptedKey, password);
					thumbprint = authority.Thumbprint.ToUpperInvariant();
					WritePrivateFile(Path.Join(authorityDirectory, "authority.crt"), certificateBytes);
					WritePrivateFile(Path.Join(authorityDirectory, "authority.pk8"), encryptedKey);
					WriteSystemdPasswordCredential(authorityDirectory, password, commands);
				}
				finally
				{
					CryptographicOperations.ZeroMemory(encryptedKey);
				}

				RunRequired(commands, "groupadd", "--system", SocketGroup);
				RunRequired(commands, "useradd", "--system", "--no-create-home", "--home-dir", "/nonexistent",
					"--shell", GetNoLoginShell(), "--gid", SocketGroup, SignerUser);
				string signerUidText = RunText(commands, "id", "-u", SignerUser);
				if (!uint.TryParse(signerUidText, NumberStyles.None, CultureInfo.InvariantCulture, out uint signerUid) ||
					signerUid == 0 || signerUid == enterpriseUid)
					throw new InvalidOperationException("The signer and Enterprise host must have distinct non-root UIDs.");

				WritePrivateFile(paths.SignerConfiguration,
					Encoding.UTF8.GetBytes($"FUSECP_ENTERPRISE_UID={enterpriseUid.ToString(CultureInfo.InvariantCulture)}\n"));
				EnsureDirectory(dropInDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite |
					UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
					UnixFileMode.OtherRead | UnixFileMode.OtherExecute, create: true, commands);
				WritePublicFile(dropIn, Encoding.UTF8.GetBytes(
					$"[Service]\nSupplementaryGroups={SocketGroup}\n" +
					$"Environment={LinuxServerCertificateSignerConfiguration.SignerUidSetting}={signerUid.ToString(CultureInfo.InvariantCulture)}\n" +
					$"Environment={LinuxServerCertificateSignerConfiguration.AuthorityThumbprintSetting}={thumbprint}\n"));
				RunRequired(commands, "systemctl", "daemon-reload");
				return thumbprint;
			}
			finally
			{
				CryptographicOperations.ZeroMemory(password);
			}
		}

		private static void RequireSystemdCredentialsVersion(ILinuxServerCertificateSignerSetupCommandRunner commands)
		{
			string output = RunText(commands, "systemd-creds", "--version");
			Match match = Regex.Match(output, @"\b(?<version>[0-9]+)\b", RegexOptions.CultureInvariant);
			if (!match.Success || !int.TryParse(match.Groups["version"].Value, NumberStyles.None,
				CultureInfo.InvariantCulture, out int version) || version < 250)
				throw new InvalidOperationException("Signer setup requires systemd-creds version 250 or newer.");
		}

		private static string ValidateProcessHostUnit(string unit, ILinuxServerCertificateSignerSetupCommandRunner commands)
		{
			string state = RunText(commands, "systemctl", "show", "--property=LoadState", "--value", unit);
			if (!string.Equals(state, "loaded", StringComparison.Ordinal))
				throw new InvalidOperationException($"The systemd unit hosting Enterprise '{unit}' is not loaded.");
			string fragment = RunText(commands, "systemctl", "show", "--property=FragmentPath", "--value", unit);
			if (!Path.IsPathFullyQualified(fragment) || !EntryExists(fragment, commands))
				throw new InvalidOperationException($"The systemd unit hosting Enterprise '{unit}' has no installed unit file.");
			string user = RunText(commands, "systemctl", "show", "--property=User", "--value", unit);
			if (!Regex.IsMatch(user, @"\A(?:[A-Za-z0-9_][A-Za-z0-9_.-]*\$?|[1-9][0-9]*)\z", RegexOptions.CultureInvariant))
				throw new InvalidOperationException($"The systemd unit hosting Enterprise '{unit}' must explicitly run as a non-root service user.");
			return user;
		}

		private static void EnsureFreshProvisioningState(
			LinuxServerCertificateSignerSetupPaths paths,
			ILinuxServerCertificateSignerSetupCommandRunner commands,
			string authorityDirectory,
			string dropIn)
		{
			foreach (string path in new[]
			{
				authorityDirectory,
				paths.SignerConfiguration,
				dropIn
			})
			{
				if (EntryExists(path, commands))
					throw new InvalidOperationException($"Signer setup found existing or partial state at '{path}'; inspect it before proceeding.");
			}
		}

		private static void EnsureAccountDoesNotExist(
			ILinuxServerCertificateSignerSetupCommandRunner commands, string database, string account)
		{
			LinuxServerCertificateSignerSetupCommandResult result =
				commands.Run("getent", null, database, account);
			if (result.ExitCode == 0)
				throw new InvalidOperationException($"The {database} entry '{account}' already exists; inspect it before proceeding.");
			if (result.ExitCode != 2)
				throw new InvalidOperationException($"Could not check whether the {database} entry '{account}' exists: {result.StandardErrorText}");
		}

		private static void EnsureDirectory(
			string path, UnixFileMode mode, bool create, ILinuxServerCertificateSignerSetupCommandRunner commands)
		{
			if (EntryExists(path, commands))
			{
				string details = RunText(commands, "stat", "-c", "%u:%a:%F", "--", path);
				string[] parts = details.Split(':', 3);
				if (parts.Length != 3 || parts[0] != "0" || parts[2] != "directory" ||
					!TryParseOctal(parts[1], out int existingMode) ||
					(existingMode & 0xE12) != 0)
					throw new InvalidOperationException($"The directory '{path}' must be a root-owned, non-writable system directory.");
				return;
			}
			if (!create)
				throw new DirectoryNotFoundException($"Required system directory '{path}' does not exist.");
			Directory.CreateDirectory(path, mode);
			File.SetUnixFileMode(path, mode);
			string created = RunText(commands, "stat", "-c", "%u:%a:%F", "--", path);
			string[] createdParts = created.Split(':', 3);
			if (createdParts.Length != 3 || createdParts[0] != "0" || createdParts[2] != "directory")
				throw new InvalidOperationException($"The created directory '{path}' is not root-owned.");
		}

		private static bool TryParseOctal(string value, out int mode)
		{
			mode = 0;
			if (string.IsNullOrEmpty(value))
				return false;
			foreach (char digit in value)
			{
				if (digit < '0' || digit > '7')
					return false;
				mode = checked(mode * 8 + digit - '0');
			}
			return true;
		}

		private static bool EntryExists(string path, ILinuxServerCertificateSignerSetupCommandRunner commands)
		{
			LinuxServerCertificateSignerSetupCommandResult result =
				commands.Run("stat", null, "-c", "%F", "--", path);
			if (result.ExitCode == 0)
				return true;
			if (result.ExitCode == 1)
				return false;
			throw new InvalidOperationException($"Could not inspect signer setup path '{path}': {result.StandardErrorText}");
		}

		private static void WriteSystemdPasswordCredential(
			string authorityDirectory, byte[] password, ILinuxServerCertificateSignerSetupCommandRunner commands)
		{
			string temporaryPath = Path.Join(authorityDirectory, $".password.cred.{Guid.NewGuid():N}");
			string credentialPath = Path.Join(authorityDirectory, "password.cred");
			try
			{
				RunRequired(commands, "systemd-creds", password, "--no-ask-password", "--with-key=host",
					"--name=ca-password", "encrypt", "-", temporaryPath);
				if (!EntryExists(temporaryPath, commands))
					throw new InvalidOperationException("systemd-creds did not create the encrypted CA password credential.");
				File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
				var file = new FileInfo(temporaryPath);
				if (file.Length <= 0 || file.Length > 65536)
					throw new InvalidDataException("systemd-creds produced an invalid CA password credential.");
				LinuxServerCertificateSignerSetupCommandResult decrypted = commands.Run(
					"systemd-creds", null, "--no-ask-password", "--with-key=host", "--name=ca-password",
					"decrypt", temporaryPath, "-");
				try
				{
					RequireSuccess("systemd-creds decrypt", decrypted);
					if (!CryptographicOperations.FixedTimeEquals(password, decrypted.StandardOutput))
						throw new CryptographicException("The encrypted CA password credential did not round-trip.");
				}
				finally
				{
					CryptographicOperations.ZeroMemory(decrypted.StandardOutput);
				}
				File.Move(temporaryPath, credentialPath);
				File.SetUnixFileMode(credentialPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
			}
			finally
			{
				if (EntryExists(temporaryPath, commands))
					File.Delete(temporaryPath);
			}
		}

		private static void WritePrivateFile(string path, byte[] contents)
		{
			using var file = new FileStream(path, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				Share = FileShare.None,
				UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
				Options = FileOptions.WriteThrough
			});
			file.Write(contents);
			file.Flush(flushToDisk: true);
		}

		private static void WritePublicFile(string path, byte[] contents)
		{
			using var file = new FileStream(path, new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				Share = FileShare.None,
				UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
					UnixFileMode.GroupRead | UnixFileMode.OtherRead,
				Options = FileOptions.WriteThrough
			});
			file.Write(contents);
			file.Flush(flushToDisk: true);
		}

		private static string GetNoLoginShell()
		{
			if (File.Exists("/usr/sbin/nologin"))
				return "/usr/sbin/nologin";
			if (File.Exists("/sbin/nologin"))
				return "/sbin/nologin";
			throw new FileNotFoundException("Could not find a system nologin shell.");
		}

		private static string ReadRequired(string prompt)
		{
			string value = ReadLine(prompt).Trim();
			if (value.Length == 0)
				throw new InvalidOperationException("A value is required.");
			return value;
		}

		private static string ReadLine(string prompt)
		{
			Console.Write(prompt);
			return Console.ReadLine() ?? throw new InvalidOperationException("Interactive input ended unexpectedly.");
		}

		private static byte[] ReadConfirmedPassphrase()
		{
			byte[] first = ReadSecretBytes("Offline CA passphrase (minimum 32 UTF-8 bytes): ");
			try
			{
				byte[] second = ReadSecretBytes("Confirm offline CA passphrase: ");
				try
				{
					if (first.Length < 32 || first.Length > 1024)
						throw new InvalidOperationException("The CA passphrase must contain 32 to 1024 UTF-8 bytes.");
					if (!CryptographicOperations.FixedTimeEquals(first, second))
						throw new InvalidOperationException("The CA passphrases do not match.");
					return (byte[])first.Clone();
				}
				finally
				{
					CryptographicOperations.ZeroMemory(second);
				}
			}
			finally
			{
				CryptographicOperations.ZeroMemory(first);
			}
		}

		private static byte[] ReadSecretBytes(string prompt)
		{
			Console.Write(prompt);
			var characters = new char[1024];
			int length = 0;
			try
			{
				while (true)
				{
					ConsoleKeyInfo key = Console.ReadKey(intercept: true);
					if (key.Key == ConsoleKey.Enter)
					{
						Console.WriteLine();
						return Encoding.UTF8.GetBytes(characters, 0, length);
					}
					if (key.Key == ConsoleKey.Backspace)
					{
						if (length > 0)
						{
							characters[--length] = '\0';
							Console.Write("\b \b");
						}
						continue;
					}
					if (key.Key == ConsoleKey.Escape || (key.Modifiers & ConsoleModifiers.Control) != 0 &&
						(key.KeyChar == 'c' || key.KeyChar == 'C'))
						throw new OperationCanceledException("Passphrase entry was cancelled.");
					if (!char.IsControl(key.KeyChar))
					{
						if (length == characters.Length)
							throw new InvalidOperationException("The passphrase exceeds the maximum supported length.");
						characters[length++] = key.KeyChar;
						Console.Write('*');
					}
				}
			}
			finally
			{
				Array.Clear(characters);
			}
		}

		private static string RunText(ILinuxServerCertificateSignerSetupCommandRunner commands, string executable, params string[] arguments)
		{
			LinuxServerCertificateSignerSetupCommandResult result = commands.Run(executable, null, arguments);
			RequireSuccess($"{executable} {string.Join(" ", arguments)}", result);
			return result.StandardOutputText.Trim();
		}

		private static void RunRequired(
			ILinuxServerCertificateSignerSetupCommandRunner commands, string executable, params string[] arguments)
		{
			RequireSuccess($"{executable} {string.Join(" ", arguments)}", commands.Run(executable, null, arguments));
		}

		private static void RunRequired(
			ILinuxServerCertificateSignerSetupCommandRunner commands,
			string executable,
			byte[] standardInput,
			params string[] arguments)
		{
			RequireSuccess($"{executable} {string.Join(" ", arguments)}",
				commands.Run(executable, standardInput, arguments));
		}

		private static void RequireSuccess(string operation, LinuxServerCertificateSignerSetupCommandResult result)
		{
			if (result.ExitCode != 0)
				throw new InvalidOperationException($"{operation} failed: {result.StandardErrorText.Trim()}");
		}

		private static void RequireRoot()
		{
			if (LinuxServerCertificateSigner.GetEffectiveUserId() != 0)
				throw new InvalidOperationException("Linux certificate signer setup must run as root.");
		}
	}

	internal sealed class LinuxServerCertificateSignerSetupPaths
	{
		internal static LinuxServerCertificateSignerSetupPaths Default { get; } =
			new LinuxServerCertificateSignerSetupPaths(
				"/etc/fusecp",
				"/etc/systemd/system",
				"/etc/systemd/system/fusecp-certificate-signer.service");

		internal LinuxServerCertificateSignerSetupPaths(
			string fuseCpDirectory, string systemdUnitDirectory, string signerServiceUnit)
		{
			FuseCpDirectory = fuseCpDirectory;
			SystemdUnitDirectory = systemdUnitDirectory;
			SignerServiceUnit = signerServiceUnit;
			SignerConfiguration = Path.Join(fuseCpDirectory, "certificate-signer.conf");
		}

		internal string FuseCpDirectory { get; }
		internal string SystemdUnitDirectory { get; }
		internal string SignerServiceUnit { get; }
		internal string SignerConfiguration { get; }
	}

	internal sealed class LinuxServerCertificateSignerSetupCommandResult
	{
		internal LinuxServerCertificateSignerSetupCommandResult(int exitCode, byte[] standardOutput, string standardError)
		{
			ExitCode = exitCode;
			StandardOutput = standardOutput ?? Array.Empty<byte>();
			StandardErrorText = standardError ?? string.Empty;
		}

		internal int ExitCode { get; }
		internal byte[] StandardOutput { get; }
		internal string StandardOutputText => Encoding.UTF8.GetString(StandardOutput);
		internal string StandardErrorText { get; }
	}

	internal interface ILinuxServerCertificateSignerSetupCommandRunner
	{
		LinuxServerCertificateSignerSetupCommandResult Run(
			string executable, byte[] standardInput, params string[] arguments);
	}

	internal sealed class LinuxServerCertificateSignerSetupCommandRunner : ILinuxServerCertificateSignerSetupCommandRunner
	{
		public LinuxServerCertificateSignerSetupCommandResult Run(
			string executable, byte[] standardInput, params string[] arguments)
		{
			var start = new ProcessStartInfo(executable)
			{
				UseShellExecute = false,
				RedirectStandardInput = standardInput != null,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			foreach (string argument in arguments)
				start.ArgumentList.Add(argument);

			using Process process = Process.Start(start)
				?? throw new InvalidOperationException($"Could not start required command '{executable}'.");
			Task<byte[]> stdout = ReadAllBytesAsync(process.StandardOutput.BaseStream);
			Task<string> stderr = process.StandardError.ReadToEndAsync();
			if (standardInput != null)
			{
				process.StandardInput.BaseStream.Write(standardInput);
				process.StandardInput.Close();
			}
			process.WaitForExit();
			Task.WaitAll(stdout, stderr);
			return new LinuxServerCertificateSignerSetupCommandResult(process.ExitCode, stdout.Result, stderr.Result);
		}

		private static async Task<byte[]> ReadAllBytesAsync(Stream stream)
		{
			using var output = new MemoryStream();
			await stream.CopyToAsync(output);
			return output.ToArray();
		}
	}
}
