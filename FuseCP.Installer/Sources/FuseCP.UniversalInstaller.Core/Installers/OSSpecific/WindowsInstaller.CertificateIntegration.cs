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
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Threading;
using FuseCP.Providers.OS;

namespace FuseCP.UniversalInstaller;

public partial class WindowsInstaller
{
	private const string CertificateSignerServiceName = "FuseCP.CertificateSigner";
	private const string CertificateActivatorServiceName = "FuseCP.AgentCertificateActivator";
	// Pre-rename registration removed by Install-ServerCertificateActivator.ps1 on install; also
	// cleared here so uninstalling a host that never ran a post-rename install leaves no orphan.
	private const string LegacyCertificateActivatorServiceName = "FuseCP.ServerCertificateActivator";
	private const string CertificateAuthorityDirectoryName = "ServerCertificateAuthority";
	private const string CertificateAuthorityThumbprintFileName = "authority-thumbprint.txt";
	private const string CertificateAuthorityPublicFileName = "authority.cer";
	private const string CertificateAuthoritySubjectPrefix = "CN=FuseCP Server CA ";

	private static string CertificateToolsPath =>
		Path.Combine(AppContext.BaseDirectory, "Tools");

	private static string CertificateAuthorityDirectory =>
		Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
			"FuseCP", CertificateAuthorityDirectoryName);

	protected virtual void RequireCertificateIntegrationPrerequisites(params CommonSettings[] components)
		=> RequireCertificateIntegrationPrerequisites(ComponentTempPath, components);

	protected virtual void RequireCertificateIntegrationPrerequisites(string packagePath, params CommonSettings[] components)
	{
		if (!OperatingSystem.IsWindows()) return;
		if (!components.Any(component => IisApplicationLayout.FindNet10(packagePath, component) != null))
			return;

		_ = FindScriptHost();
		foreach (string scriptName in new[]
		{
			"Install-ServerCertificateSigner.ps1",
			"Install-ServerCertificateActivator.ps1",
			"Initialize-ServerCertificateAuthority.ps1"
		})
		{
			string scriptPath = Path.Combine(CertificateToolsPath, scriptName);
			if (!File.Exists(scriptPath))
				throw new FileNotFoundException(
					$"The installer package is missing its Windows certificate integration script '{scriptName}'.",
					scriptPath);
		}
	}

	internal static IReadOnlyList<string> PowerShell7SearchRoots()
	{
		var roots = new List<string>();
		void AddRoot(string baseDirectory)
		{
			if (!string.IsNullOrWhiteSpace(baseDirectory))
				roots.Add(Path.Combine(baseDirectory, "PowerShell", "7"));
		}
		AddRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
		AddRoot(Environment.GetEnvironmentVariable("ProgramW6432"));
		AddRoot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
		return roots;
	}

	internal static IEnumerable<string> PowerShell7Candidates()
	{
		string path = Environment.GetEnvironmentVariable("PATH") ?? "";
		foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
			yield return Path.Combine(directory.Trim('"'), "pwsh.exe");
		foreach (string root in PowerShell7SearchRoots())
			yield return Path.Combine(root, "pwsh.exe");
	}

	internal static IEnumerable<string> ScriptHostCandidates()
	{
		foreach (string candidate in PowerShell7Candidates())
			yield return candidate;
		string windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
		if (!string.IsNullOrWhiteSpace(windowsDirectory))
		{
			yield return Path.Combine(windowsDirectory, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
			yield return Path.Combine(windowsDirectory, "SysWOW64", "WindowsPowerShell", "v1.0", "powershell.exe");
		}
	}

	private static string FindScriptHost()
	{
		string executable = ScriptHostCandidates().FirstOrDefault(candidate => File.Exists(candidate));
		return executable ?? throw new InvalidOperationException(
			"PowerShell 7 or Windows PowerShell is required to install the Windows certificate signer and activator. " +
			"No pwsh.exe was found on PATH or under the standard PowerShell install locations, and no powershell.exe was found under the Windows directory.");
	}

	public static void ValidatePortalAcmeSettings(WebPortalSettings settings)
	{
		ArgumentNullException.ThrowIfNull(settings);
		if (!settings.AcceptLetsEncryptTerms)
			throw new InvalidOperationException("The Let's Encrypt terms must be accepted before certificate issuance.");
		string domain = settings.WebSiteDomain?.Trim();
		if (string.IsNullOrWhiteSpace(domain) || !string.Equals(domain, settings.WebSiteDomain, StringComparison.Ordinal) ||
			!domain.Contains('.') || domain.Length > 253 ||
			!System.Text.RegularExpressions.Regex.IsMatch(domain, @"^[a-zA-Z0-9]+(?:[a-zA-Z0-9.-]*[a-zA-Z0-9])?$") ||
			Uri.CheckHostName(domain) != UriHostNameType.Dns ||
			!string.Equals(domain, settings.LetsEncryptCertificateDomains, StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException("Portal ACME requires the website's public DNS hostname as its sole certificate domain.");
		if (settings.WebSitePort < 1 || settings.WebSitePort > 65535)
			throw new InvalidOperationException("Portal ACME requires a valid HTTPS port.");
		if (string.IsNullOrWhiteSpace(settings.LetsEncryptCertificateEmail))
			throw new InvalidOperationException("Portal ACME requires a valid contact email address.");
		try
		{
			var address = new System.Net.Mail.MailAddress(settings.LetsEncryptCertificateEmail);
			if (!string.Equals(address.Address, settings.LetsEncryptCertificateEmail, StringComparison.Ordinal))
				throw new InvalidOperationException("Portal ACME requires a valid contact email address.");
		}
		catch (FormatException ex)
		{
			throw new InvalidOperationException("Portal ACME requires a valid contact email address.", ex);
		}
	}

	private void RequirePortalAcmePrerequisites()
	{
		if (!OperatingSystem.IsWindows())
			throw new PlatformNotSupportedException("Portal ACME installation requires Windows IIS.");
		ValidatePortalAcmeSettings(Settings.WebPortal);
		_ = FindScriptHost();
		foreach (string path in new[]
		{
			Path.Combine(CertificateToolsPath, "Install-PortalLetsEncrypt.ps1"),
			Path.Combine(CertificateToolsPath, "PortalAcme", "Update-PortalAcmeBinding.ps1"),
			Path.Combine(CertificateToolsPath, "PortalAcme", "wacs.exe"),
			Path.Combine(CertificateToolsPath, "PortalAcme", "settings_default.json"),
			Path.Combine(CertificateToolsPath, "PortalAcme", "public_suffix_list.dat")
		})
			if (!File.Exists(path)) throw new FileNotFoundException("The installer package is missing a Portal ACME file.", path);
	}

	public static void ValidatePortalCertificate(X509Certificate2 certificate, string host)
	{
		ArgumentNullException.ThrowIfNull(certificate);
		var now = DateTime.UtcNow;
		if (!certificate.HasPrivateKey || certificate.NotBefore.ToUniversalTime() > now ||
			certificate.NotAfter.ToUniversalTime() <= now || string.IsNullOrWhiteSpace(host) ||
			!certificate.MatchesHostname(host, false, false))
			throw new InvalidOperationException("The selected Portal certificate must have a private key, be currently valid, and match the website hostname.");
		foreach (var extension in certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>())
			if (!extension.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1" || oid.Value == "2.5.29.37.0"))
				throw new InvalidOperationException("The selected Portal certificate does not permit TLS server authentication.");
	}

	public static X509Certificate2 FindPortalCertificate(WebPortalSettings settings)
	{
		ArgumentNullException.ThrowIfNull(settings);
		if (!string.Equals(settings.CertificateStoreLocation, nameof(StoreLocation.LocalMachine), StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(settings.CertificateStoreName, nameof(StoreName.My), StringComparison.OrdinalIgnoreCase) ||
			!Enum.TryParse(settings.CertificateFindType, true, out X509FindType findType) ||
			string.IsNullOrWhiteSpace(settings.CertificateFindValue))
			throw new InvalidOperationException("Choose a Portal certificate from the LocalMachine\\My certificate store.");
		using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
		store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
		var matches = store.Certificates.Find(findType, settings.CertificateFindValue, false);
		if (matches.Count != 1)
			throw new InvalidOperationException("The Portal certificate lookup must identify exactly one certificate in LocalMachine\\My.");
		var certificate = matches[0];
		try
		{
			ValidatePortalCertificate(certificate, string.IsNullOrWhiteSpace(settings.WebSiteDomain) ? settings.WebSiteIp : settings.WebSiteDomain);
			return certificate;
		}
		catch
		{
			certificate.Dispose();
			throw;
		}
	}

	protected virtual void RunCertificateIntegrationScript(string scriptName, params string[] arguments)
		=> RunCertificateIntegrationScript(scriptName, captureOutput: false, arguments);

	// Friendly step names keep PowerShell script file names out of user-visible install logs;
	// unknown scripts (for example test probes) never surface their file name either.
	private static string GetCertificateStepLabel(string scriptName) => scriptName switch
	{
		"Install-ServerCertificateActivator.ps1" => "Server certificate activator",
		"Install-ServerCertificateSigner.ps1" => "Core certificate signer",
		"Initialize-ServerCertificateAuthority.ps1" => "Server certificate authority initialization",
		"Install-PortalLetsEncrypt.ps1" => "Portal Let's Encrypt certificate",
		_ => null
	};

	protected virtual void RunCertificateIntegrationScript(string scriptName, bool captureOutput, string[] arguments)
	{
		string scriptPath = Path.Combine(CertificateToolsPath, scriptName);
		if (!File.Exists(scriptPath))
			throw new FileNotFoundException($"The installer package is missing '{scriptName}'.", scriptPath);

		string host = FindScriptHost();
		var startInfo = new ProcessStartInfo
		{
			FileName = host,
			WorkingDirectory = CertificateToolsPath,
			UseShellExecute = !captureOutput,
			CreateNoWindow = captureOutput,
			RedirectStandardOutput = captureOutput,
			RedirectStandardError = captureOutput
		};
		if (!captureOutput)
			startInfo.WindowStyle = ProcessWindowStyle.Normal;
		foreach (string argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath }
			.Concat(arguments))
			startInfo.ArgumentList.Add(argument);

		string stepLabel = GetCertificateStepLabel(scriptName);
		if (stepLabel == null)
			InstallLog("Running Windows certificate integration step.");
		else
			InstallLog($"Running Windows certificate integration step: {stepLabel}.");
		using Process process = Process.Start(startInfo)
			?? throw new InvalidOperationException($"Could not start PowerShell for '{scriptName}'.");
		var tail = new Queue<string>();
		void Record(string line)
		{
			InstallLog($"[{stepLabel ?? "certificate integration"}] {line}");
			tail.Enqueue(line);
			while (tail.Count > 20)
				tail.Dequeue();
		}
		if (captureOutput)
		{
			process.OutputDataReceived += (_, e) => { if (e.Data != null) Record(e.Data); };
			process.ErrorDataReceived += (_, e) => { if (e.Data != null) Record(e.Data); };
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
		}
		process.WaitForExit();
		if (captureOutput)
			process.WaitForExit();
		if (process.ExitCode != 0)
		{
			string commandLine = string.Join(" ", startInfo.ArgumentList
				.Select(argument => argument.Contains(' ') ? $"\"{argument}\"" : argument));
			string detail = captureOutput && tail.Count > 0
				? $"{Environment.NewLine}Script output:{Environment.NewLine}{string.Join(Environment.NewLine, tail)}"
				: string.Empty;
			throw new InvalidOperationException(
				$"Windows certificate integration script '{scriptName}' failed with exit code {process.ExitCode}." +
				$"{Environment.NewLine}Host: {host}{Environment.NewLine}Command: {commandLine}{detail}");
		}
	}

	private string GetIisWorkerIdentity(CommonSettings settings)
	{
		if (!string.IsNullOrWhiteSpace(settings.Username))
			return WebUtils.GetWebIdentity(settings);
		return $"IIS AppPool\\{AppPoolName(settings)}";
	}

	private void EnsureCertificateSigner(bool embeddedEnterprise)
	{
		if (!OperatingSystem.IsWindows()) return;

		string enterprisePath = embeddedEnterprise
			? Path.GetFullPath(Path.Combine(Settings.WebPortal.InstallPath, Settings.WebPortal.CorePath))
			: Settings.Core.InstallPath;
		IisApplicationLayout layout = IisApplicationLayout.FindNet10(
			enterprisePath, Settings.Core);
		if (layout == null)
		{
			InstallLog("Skipped the Windows certificate signer because this Core installation does not use .NET 10.");
			return;
		}

		CommonSettings enterpriseRuntime = embeddedEnterprise ? Settings.WebPortal : Settings.Core;
		string enterpriseIdentity = GetIisWorkerIdentity(enterpriseRuntime);
		bool updateExisting = ServiceController.Info(CertificateSignerServiceName) != null;
		var signerArguments = new List<string>
		{
			"-EnterpriseIdentity", enterpriseIdentity,
			"-EnterpriseAssemblyPath", layout.AssemblyPath
		};
		if (updateExisting)
			signerArguments.Add("-UpdateExisting");
		else if (Settings.Installer.IsUnattended)
			signerArguments.AddRange(new[] { "-ServiceAccountType", "VirtualServiceAccount" });
		signerArguments.Add("-Confirm:$false");

		RunCertificateIntegrationScript("Install-ServerCertificateSigner.ps1", signerArguments.ToArray());
		EnsureServerCertificateAuthority(enterpriseIdentity);
	}

	private void EnsureServerCertificateAuthority(string enterpriseIdentity)
	{
		string authorityDirectory = CertificateAuthorityDirectory;
		string thumbprintPath = Path.Combine(authorityDirectory, CertificateAuthorityThumbprintFileName);
		string publicCertificatePath = Path.Combine(authorityDirectory, CertificateAuthorityPublicFileName);
		bool metadataExists = Directory.Exists(authorityDirectory);

		using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
		store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
		var existingAuthorities = store.Certificates
			.Cast<X509Certificate2>()
			.Where(certificate => certificate.Subject.StartsWith(
				CertificateAuthoritySubjectPrefix, StringComparison.Ordinal))
			.ToArray();

		if (metadataExists)
		{
			if (!File.Exists(thumbprintPath) || !File.Exists(publicCertificatePath))
				throw new InvalidOperationException(
					$"Existing Server CA metadata at '{authorityDirectory}' is incomplete. The installer will not create or rotate a CA; repair the existing installation before retrying.");

			string configuredThumbprint = File.ReadAllText(thumbprintPath).Trim();
			if (configuredThumbprint.Length != 40 || configuredThumbprint.Any(character => !Uri.IsHexDigit(character)))
				throw new InvalidDataException("The existing Server CA thumbprint metadata is invalid; refusing to create or rotate a CA.");

			using X509Certificate2 publicCertificate =
				X509CertificateLoader.LoadCertificateFromFile(publicCertificatePath);
			var matchingAuthorities = store.Certificates.Find(
				X509FindType.FindByThumbprint, configuredThumbprint, validOnly: false);
			var basicConstraints = publicCertificate.Extensions
				.OfType<X509BasicConstraintsExtension>()
				.FirstOrDefault();
			var keyUsage = publicCertificate.Extensions
				.OfType<X509KeyUsageExtension>()
				.FirstOrDefault();
			if (matchingAuthorities.Count != 1 ||
				!string.Equals(matchingAuthorities[0].Thumbprint, publicCertificate.Thumbprint, StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(matchingAuthorities[0].Thumbprint, configuredThumbprint, StringComparison.OrdinalIgnoreCase) ||
				!matchingAuthorities[0].HasPrivateKey ||
				!publicCertificate.Subject.StartsWith(CertificateAuthoritySubjectPrefix, StringComparison.Ordinal) ||
				!string.Equals(publicCertificate.Subject, publicCertificate.Issuer, StringComparison.Ordinal) ||
				basicConstraints?.CertificateAuthority != true ||
				keyUsage?.KeyUsages.HasFlag(X509KeyUsageFlags.KeyCertSign) != true)
				throw new InvalidOperationException(
					$"The existing Server CA metadata at '{authorityDirectory}' does not match exactly one usable LocalMachine CA certificate. The installer will not create or rotate a CA.");

			InstallLog($"Preserved the existing Server CA '{configuredThumbprint}'; no CA rotation or replacement was attempted.");
			return;
		}

		if (existingAuthorities.Length > 0)
			throw new InvalidOperationException(
				"A FuseCP Server CA certificate exists in LocalMachine\\My but its metadata directory is missing. The installer will not initialize or rotate a CA; restore the metadata or use the approved recovery procedure.");

		RunCertificateIntegrationScript(
			"Initialize-ServerCertificateAuthority.ps1",
			captureOutput: true,
			new[] { "-EnterpriseIdentity", enterpriseIdentity, "-Confirm:$false" });
	}

	private void EnsureCertificateActivator()
	{
		if (!OperatingSystem.IsWindows()) return;

		IisApplicationLayout layout = IisApplicationLayout.FindNet10(
			Settings.Server.InstallPath, Settings.Server);
		if (layout == null)
		{
			InstallLog("Skipped the Windows certificate activator because this Server installation does not use .NET 10.");
			return;
		}

		string serverIdentity = GetIisWorkerIdentity(Settings.Server);
		string serverSid = new NTAccount(serverIdentity)
			.Translate(typeof(SecurityIdentifier))
			.Value;
		var arguments = new List<string>
		{
			"-ServerDllPath", layout.AssemblyPath,
			"-ServerSid", serverSid
		};
		if (ServiceController.Info(CertificateActivatorServiceName) != null)
			arguments.Add("-UpdateExisting");

		RunCertificateIntegrationScript("Install-ServerCertificateActivator.ps1", captureOutput: true, arguments.ToArray());
	}

	public override void StopCertificateServicesForFileReplacement()
	{
		StopCertificateServiceForUpdate(CertificateActivatorServiceName);
	}

	private void StopCertificateServiceForUpdate(string serviceName)
	{
		if (!OperatingSystem.IsWindows()) return;

		OSService service = ServiceController.Info(serviceName);
		if (service == null || service.Status != OSServiceStatus.Running) return;

		using WindowsIdentity identity = WindowsIdentity.GetCurrent();
		var principal = new WindowsPrincipal(identity);
		if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
			throw new UnauthorizedAccessException("An elevated Windows administrator is required to update the certificate services.");

		var previousPrincipal = Thread.CurrentPrincipal;
		try
		{
			Thread.CurrentPrincipal = principal;
			ServiceController[serviceName].Stop();
		}
		finally
		{
			Thread.CurrentPrincipal = previousPrincipal;
		}

		DateTime deadline = DateTime.UtcNow.AddSeconds(30);
		while (DateTime.UtcNow < deadline)
		{
			service = ServiceController.Info(serviceName);
			if (service == null || service.Status == OSServiceStatus.Stopped) return;
			Thread.Sleep(500);
		}

		throw new TimeoutException($"Certificate service '{serviceName}' did not stop within 30 seconds.");
	}

	/// <summary>
	/// Stops and unregisters a certificate integration service during uninstall. Stopping is
	/// best-effort (a service that refuses to stop is marked for deletion by sc.exe and cleaned
	/// up on the next restart); the registration removal itself must succeed so no automatic-start
	/// service is left pointing at binaries that Remove* folder steps are about to delete.
	/// </summary>
	private void RemoveCertificateService(string serviceName)
	{
		if (!OperatingSystem.IsWindows()) return;
		if (ServiceController.Info(serviceName) == null)
		{
			InstallLog($"The '{serviceName}' Windows service is not registered; nothing to remove.");
			return;
		}

		InstallLog($"Stopping the '{serviceName}' Windows service.");
		try
		{
			ServiceController[serviceName].Stop();
		}
		catch (Exception ex)
		{
			// Managed stop can fail on odd service states; sc.exe stop is the documented fallback.
			InstallLog($"WARNING: managed stop of '{serviceName}' failed ({ex.Message}); falling back to sc.exe.");
			try
			{
				RunScExe($"stop \"{serviceName}\"");
			}
			catch (Exception scEx)
			{
				InstallLog($"WARNING: sc.exe stop of '{serviceName}' also failed ({scEx.Message}).");
			}
		}

		// Always wait for the stop to settle, even when the initial stop call failed: a service that
		// stops two seconds late still releases its loaded assemblies in time for folder removal.
		var deadline = DateTime.UtcNow.AddSeconds(30);
		OSService service;
		do
		{
			service = ServiceController.Info(serviceName);
			if (service == null || service.Status == OSServiceStatus.Stopped) break;
			Thread.Sleep(500);
		} while (DateTime.UtcNow < deadline);
		if (service != null && service.Status != OSServiceStatus.Stopped)
			InstallLog($"WARNING: '{serviceName}' did not stop within 30 seconds; marking it for deletion instead.");

		ServiceController[serviceName].Remove();
		InstallLog($"Removed the '{serviceName}' Windows service.");
	}

	private static void RunScExe(string arguments)
	{
		using var process = Process.Start(new ProcessStartInfo(
			Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe"), arguments)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
		});
		process.WaitForExit();
		if (process.ExitCode != 0)
			throw new InvalidOperationException($"sc.exe exited with code {process.ExitCode}.");
	}

	public override void RemoveServer()
	{
		// Unregister the certificate activator before files are deleted; leaving an
		// automatic-start service pointed at removed binaries would fail on every boot.
		RemoveCertificateService(CertificateActivatorServiceName);
		RemoveCertificateService(LegacyCertificateActivatorServiceName);
		base.RemoveServer();
	}

	public override void RemoveCore()
	{
		RemoveCertificateService(CertificateSignerServiceName);
		// Parity with the standalone flow: clear a legacy scheduler service left by pre-in-process
		// installations (no-op, logged, when absent).
		RemoveSchedulerService();
		base.RemoveCore();
	}

	public override void RemoveStandaloneServer()
	{
		RemoveCertificateService(CertificateActivatorServiceName);
		RemoveCertificateService(LegacyCertificateActivatorServiceName);
		RemoveCertificateService(CertificateSignerServiceName);
		base.RemoveStandaloneServer();
	}

	private void StopCertificateServicesForUpdate(params CommonSettings[] components)
	{
		if (components.Any(component => component is CoreSettings &&
			IisApplicationLayout.FindNet10(ComponentTempPath, component) != null))
			StopCertificateServiceForUpdate(CertificateSignerServiceName);
		if (components.Any(component => component is ServerSettings &&
			IisApplicationLayout.FindNet10(ComponentTempPath, component) != null))
			StopCertificateServiceForUpdate(CertificateActivatorServiceName);
	}

	public override void UpdateCore()
	{
		StopCertificateServicesForUpdate(Settings.Core);
		base.UpdateCore();
	}

	public override void UpdateServer()
	{
		StopCertificateServicesForUpdate(Settings.Server);
		base.UpdateServer();
	}

	public override void UpdateStandaloneServer()
	{
		PrepareStandaloneWebDavUpdate();
		StopCertificateServicesForUpdate(Settings.Core, Settings.Server);
		base.UpdateStandaloneServer();
	}

	public override void InstallCoreWebsite()
	{
		StopCertificateServiceForUpdate(CertificateSignerServiceName);
		base.InstallCoreWebsite();
		EnsureCertificateSigner(embeddedEnterprise: false);
	}

	public override void InstallWebPortalWebsite()
	{
		if (Settings.WebPortal.EmbedCore)
			StopCertificateServiceForUpdate(CertificateSignerServiceName);
		base.InstallWebPortalWebsite();
		if (Settings.WebPortal.EmbedCore)
			EnsureCertificateSigner(embeddedEnterprise: true);
	}

	public override void InstallServerWebsite()
	{
		StopCertificateServiceForUpdate(CertificateActivatorServiceName);
		if (Settings.Server.UseNoCertificate)
		{
			Settings.Server.Urls = Installer.SetHttpScheme(Settings.Server.Urls, false);
			InstallLog("WARNING: the Server is configured without TLS; traffic is unencrypted and must remain on an isolated network or protected tunnel.");
		}
		base.InstallServerWebsite();
		EnsureCertificateActivator();
	}
}
