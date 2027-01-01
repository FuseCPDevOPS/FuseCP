// Copyright (C) 2025 FuseCP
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

using Microsoft.Win32;
using Newtonsoft.Json.Bson;
using FuseCP.Providers;
using FuseCP.Providers.OS;
using FuseCP.Providers.Web;
using FuseCP.UniversalInstaller.Web;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Policy;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Dism;
using System.Collections.Immutable;

namespace FuseCP.UniversalInstaller;

public partial class WindowsInstaller : Installer
{
	private readonly Dictionary<string, string> existingSiteNames = new(StringComparer.OrdinalIgnoreCase);

	public override string InstallExeRootPath
	{
		get => base.InstallExeRootPath ??
			(base.InstallExeRootPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), FuseCP));
		set => base.InstallExeRootPath = value;
	}
	public override string InstallWebRootPath { get => base.InstallWebRootPath ?? InstallExeRootPath; set => base.InstallWebRootPath = value; }
	public override string WebsiteLogsPath => InstallExeRootPath ?? "";
	Providers.OS.Installer WinGet => ((IWindowsOperatingSystem)OSInfo.Current).WinGet;
	Shell PowerShellShell => ((IWindowsOperatingSystem)OSInfo.Current).PowerShell;

	public virtual void InstallWinGet()
	{
		var ver = OSInfo.WindowsVersion;
		if (!WinGet.IsInstallerInstalled &&
			(OSInfo.IsWindowsServer && ver >= WindowsVersion.WindowsServer2022 ||
			!OSInfo.IsWindowsServer && ver >= WindowsVersion.Windows10))
		{
			const string Version = "v1.12.350";
			var tmpFile = Path.GetTempFileName() + ".msixbundle";
			PowerShellShell.ExecScript($@"
Invoke-WebRequest -Uri ""https://github.com/microsoft/winget-cli/releases/download/{Version}/Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle"" -OutFile ""{tmpFile}""
Add-AppxPackage ""{tmpFile}""");
			File.Delete(tmpFile);
		}
	}
	public override void InstallNet10Runtime()
	{
		IisHostingPrerequisites.RequireHostingBundle(
			RuntimeEnvironment.GetRuntimeDirectory(),
			Path.Combine(Environment.SystemDirectory, "inetsrv", "config", "applicationHost.config"));
		InstallLog(".NET 10 ASP.NET Core runtime and IIS module are available.");
	}

	public override void RemoveNet10AspRuntime()
	{
		WinGet.Remove("Microsoft.DotNet.AspNetCore.8");

		ResetHasDotnet();
	}
	public override void RemoveNet10NetRuntime()
	{
		WinGet.Remove("Microsoft.DotNet.Runtime.8");

		ResetHasDotnet();
	}

	private static List<string> GetInstalledNetFX1To45VersionFromRegistry()
	{
		if (!OperatingSystem.IsWindows()) return new List<string>();
		var list = new List<string>();
		// Opens the registry key for the .NET Framework entry.
		using (RegistryKey ndpKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\"))
		{
			foreach (string versionKeyName in ndpKey.GetSubKeyNames())
			{
				// Skip .NET Framework 4.5 version information.
				if (versionKeyName == "v4")
				{
					continue;
				}

				if (versionKeyName.StartsWith("v"))
				{

					RegistryKey versionKey = ndpKey.OpenSubKey(versionKeyName);
					// Get the .NET Framework version value.
					string name = (string)versionKey.GetValue("Version", "");
					// Get the service pack (SP) number.
					string sp = versionKey.GetValue("SP", "").ToString();

					// Get the installation flag, or an empty string if there is none.
					string install = versionKey.GetValue("Install", "").ToString();
					if (string.IsNullOrEmpty(install)) // No install info; it must be in a child subkey.
						list.Add(name);
					else
					{
						if (!(string.IsNullOrEmpty(sp)) && install == "1")
						{
							list.Add(name);
						}
					}
					if (!string.IsNullOrEmpty(name))
					{
						continue;
					}
					foreach (string subKeyName in versionKey.GetSubKeyNames())
					{
						RegistryKey subKey = versionKey.OpenSubKey(subKeyName);
						name = (string)subKey.GetValue("Version", "");
						if (!string.IsNullOrEmpty(name))
							sp = subKey.GetValue("SP", "").ToString();

						install = subKey.GetValue("Install", "").ToString();
						if (string.IsNullOrEmpty(install)) //No install info; it must be later.
							list.Add(name);
						else
						{
							if (!(string.IsNullOrEmpty(sp)) && install == "1")
							{
								list.Add(name);
							}
							else if (install == "1")
							{
								list.Add(name);
							}
						}
					}
				}
			}
		}
		return list;
	}
	private static List<string> GetInstalledNetFX45PlusFromRegistry()
	{
		if (!OperatingSystem.IsWindows()) return new List<string>();
		var list = new List<string>();

		const string subkey = @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full\";

		using (RegistryKey ndpKey = Registry.LocalMachine.OpenSubKey(subkey))
		{
			if (ndpKey == null)
				return list;
			//First check if there's an specific version indicated
			if (ndpKey.GetValue("Version") != null)
			{
				list.Add(ndpKey.GetValue("Version").ToString());
			}
			else
			{
				if (ndpKey != null && ndpKey.GetValue("Release") != null)
				{
					list.Add(CheckFor45PlusVersion((int)ndpKey.GetValue("Release")));
				}
			}
			return list;
		}

		// Checking the version using >= enables forward compatibility.
		string CheckFor45PlusVersion(int releaseKey)
		{
			if (releaseKey >= 533320)
				return "4.8.1";
			if (releaseKey >= 528040)
				return "4.8";
			if (releaseKey >= 461808)
				return "4.7.2";
			if (releaseKey >= 461308)
				return "4.7.1";
			if (releaseKey >= 460798)
				return "4.7";
			if (releaseKey >= 394802)
				return "4.6.2";
			if (releaseKey >= 394254)
				return "4.6.1";
			if (releaseKey >= 393295)
				return "4.6";
			if (releaseKey >= 379893)
				return "4.5.2";
			if (releaseKey >= 378675)
				return "4.5.1";
			if (releaseKey >= 378389)
				return "4.5";
			// This code should never execute. A non-null release key should mean
			// that 4.5 or later is installed.
			return "";
		}
	}

	public virtual bool IsNet48Installed
	{
		get
		{
			if (OperatingSystem.IsWindows())
			{
				var versions = GetInstalledNetFX45PlusFromRegistry()
					.Select(ver =>
					{
						Version version = default;
						System.Version.TryParse(ver, out version);
						return version;
					});

				return versions.Any(ver => ver >= new System.Version(4, 8));
			}
			else return false;
		}
	}
	public virtual void InstallNet48()
	{
		if (!IsNet48Installed)
		{
			Log.WriteLine("Installing NET Framework 4.8");

			try
			{
				var file = DownloadFile("https://dotnet.microsoft.com/en-us/download/dotnet-framework/thank-you/net48-web-installer");
				if (file != null)
				{
					Shell.Exec($"\"{file}\" /q");
				}

				InstallLog("Installed .NET Framework 4.8.");
			}
			catch (Exception) { }
		}
	}

    public virtual void InstallWindowsFeature(params IEnumerable<string> features)
    {
        try
        {
            DismApi.Initialize(DismLogLevel.LogErrorsWarnings);
            using (var session = DismApi.OpenOnlineSession())
            {
				var installed = DismApi.GetFeatures(session)
					.Where(feat => feat.State == DismPackageFeatureState.Installed)
					.Select(feat => feat.FeatureName)
					.ToList();
				features = features.Except(installed);

                foreach (var feature in features)
                {
                    Log.WriteLine($"Enabling Windows feature {feature}...");

                    try
                    {
                        DismApi.EnableFeature(session, feature, false, false);
                    }
                    catch (Exception ex)
                    {
                        Log.WriteError($"Error enabling Windows feature {feature}: {ex.Message}", ex);
                    }

                    Log.WriteLine($"{feature} enabled successfully.");
                }
            }
        }
        catch (Exception ex)
        {
            Log.WriteError($"Error: {ex.Message}", ex);
        }
        finally
        {
            // Always shutdown
            DismApi.Shutdown();
        }
    }

    public virtual void InstallWindowsFeatures()
    {
        Info("Install Windows Features...");

        InstallWindowsFeature("IIS-WebServerRole", "IIS-WebServer", "IIS-CommonHttpFeatures", "IIS-HttpErrors",
            "IIS-HttpRedirect", "IIS-Security", "IIS-NetFxExtensibility45",
            "IIS-HttpCompressionDynamic", "IIS-StaticContent", "IIS-DefaultDocument", "IIS-DirectoryBrowsing",
            "IIS-WebDAV", "IIS-WebSockets", "IIS-ApplicationInit", "IIS-ISAPIFilter", "IIS-ISAPIExtensions",
            "IIS-ASPNET45", "IIS-BasicAuthentication", "IIS-HttpCompressionStatic", "IIS-FTPSvc",
            "NetFx4Extended-ASPNET45", "WCF-TCP-PortSharing45", "WCF-Pipe-Activation45",
            "WCF-TCP-Activation45", "WCF-HTTP-Activation45", "WAS-ProcessModel", "WAS-ConfigurationAPI");
    }

	private void InstallComponentPrerequisites(CommonSettings settings, bool checkCoreForLegacy)
	{
		if (settings.RunOnNetCore && IisApplicationLayout.FindNet10(ComponentTempPath, settings) != null)
		{
			InstallNet10Runtime();
			return;
		}
		if (checkCoreForLegacy && settings.RunOnNetCore) InstallNet10Runtime();
		InstallNet48();
		ConfigureAspNetTempFolderPermissions();
		InstallWindowsFeatures();
	}

    public override void InstallServerPrerequisites()
    {
		RequireCertificateIntegrationPrerequisites(Settings.Server);
		InstallComponentPrerequisites(Settings.Server, true);
    }

    public override void InstallStandaloneServerPrerequisites()
    {
		RequireCertificateIntegrationPrerequisites(Settings.Server, Settings.Core);
        if (Settings.Core.RunOnNetCore || Settings.WebPortal.RunOnNetCore) InstallNet10Runtime();
        InstallNet48();
        ConfigureAspNetTempFolderPermissions();
        InstallWindowsFeatures();
    }
    public override void InstallCorePrerequisites()
    {
		RequireCertificateIntegrationPrerequisites(Settings.Core);
		InstallComponentPrerequisites(Settings.Core, true);
    }
    public override void InstallWebDavPortalPrerequisites()
    {
        InstallNet48();
        ConfigureAspNetTempFolderPermissions();
        InstallWindowsFeatures();

    }
    public override void InstallWebPortalPrerequisites()
    {
		if (Settings.WebPortal.AcceptLetsEncryptTerms ||
			!string.IsNullOrEmpty(Settings.WebPortal.LetsEncryptCertificateDomains) ||
			!string.IsNullOrEmpty(Settings.WebPortal.LetsEncryptCertificateEmail))
			RequirePortalAcmePrerequisites();
		if (VerifiedNet10IisHost && !string.IsNullOrEmpty(Settings.WebPortal.CertificateFindValue))
		{
			using var certificate = FindPortalCertificate(Settings.WebPortal);
		}
		RequireCertificateIntegrationPrerequisites(Settings.WebPortal);
		string embeddedEnterprisePackage = Path.Combine(ComponentTempPath, "EmbeddedEnterprise");
		if (Settings.WebPortal.EmbedCore && Directory.Exists(embeddedEnterprisePackage))
			RequireCertificateIntegrationPrerequisites(embeddedEnterprisePackage, Settings.Core);
		InstallComponentPrerequisites(Settings.WebPortal, true);
    }
	public override bool IsRunningAsAdmin
		=> OperatingSystem.IsWindows() && new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

	public override void ShowLogFile()
	{
		try
		{
			var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Log.File);
			Shell.Standard.Exec($"notepad.exe \"{path}\"");
		}
		catch { }
	}

	public void UserAndDomain(string username, out string domain, out string user)
	{
		var bslash = username.IndexOf('\\');
		if (bslash >= 0)
		{
			user = username.Substring(bslash + 1);
			domain = username.Substring(0, bslash);
		}
		else
		{
			user = username;
			domain = "";
		}
	}

	public virtual string AppPoolName(CommonSettings setting) => $"FuseCP {setting.ComponentName} Pool";

	private string ModernSiteName(string legacyName, CommonSettings setting)
	{
		if (setting is ServerSettings && legacyName == ServerSiteId) return $"{FuseCP}-Agent";
		if (setting is CoreSettings && legacyName == CoreSiteId) return $"{FuseCP}-Core";
		if (setting is WebPortalSettings && legacyName == WebPortalSiteId) return $"{FuseCP}-Portal";
		if (setting is WebDavPortalSettings && legacyName == WebDavPortalSiteId) return $"{FuseCP}-WebDavPortal";
		return legacyName;
	}

	// Site names shipped by intermediate (pre-rename beta) installers. Upgrades may
	// encounter any of: the original legacy id, the intermediate modern name, or the
	// current modern name. Keep for one release cycle after the rename stabilises.
	private string IntermediateSiteName(string legacyName, CommonSettings setting)
	{
		if (setting is ServerSettings && legacyName == ServerSiteId) return $"{FuseCP}-Server";
		if (setting is CoreSettings && legacyName == CoreSiteId) return $"{FuseCP}-EnterpriseServer";
		return null;
	}

	private string[] SiteNameCandidates(string legacyName, CommonSettings setting)
	{
		var candidates = new List<string>();
		var modern = ModernSiteName(legacyName, setting);
		if (modern != legacyName) candidates.Add(modern);
		var intermediate = IntermediateSiteName(legacyName, setting);
		if (intermediate != null && !candidates.Contains(intermediate)) candidates.Add(intermediate);
		if (!candidates.Contains(legacyName)) candidates.Add(legacyName);
		return candidates.ToArray();
	}

	// True when the name is managed by the component rename mapping (i.e. renamed
	// or historically renamed identities exist for it). Custom site names have no
	// extra candidates and must not trigger IIS probing.
	private static bool HasRenamedIdentities(string[] candidates, string legacyName) =>
		candidates.Any(c => c != legacyName);

	private string ExistingSiteName(string legacyName, CommonSettings setting)
	{
		var candidates = SiteNameCandidates(legacyName, setting);
		if (!HasRenamedIdentities(candidates, legacyName)) return legacyName;
		var existing = candidates.Where(WebUtils.SiteExists).ToArray();
		if (existing.Length > 1)
			throw new InvalidOperationException($"Multiple IIS sites exist for this component ({string.Join(", ", existing)}). Resolve the ambiguity before continuing.");
		return existing.Length == 1 ? existing[0] : legacyName;
	}

	public override bool StandaloneWebDavSiteExists() =>
		WebUtils.SiteExists(ExistingSiteName(WebDavPortalSiteId, Settings.WebDavPortal));

	public void CreateApplicationPool(CommonSettings setting) => CreateApplicationPool(setting, false);

	private void CreateApplicationPool(CommonSettings setting, bool noManagedCode)
	{
		var appPoolName = AppPoolName(setting);
		string domain, user;
		UserAndDomain(setting.Username, out domain, out user);
		var password = setting.Password;
		var identity = WebUtils.GetWebIdentity(setting);
		var poolExists = WebUtils.ApplicationPoolExists(appPoolName);

		if (poolExists)
		{
			Log.WriteStart("Updating application pool");
			Log.WriteInfo($"Updating application pool \"{appPoolName}\"");

			WebUtils.UpdateApplicationPool(appPoolName, user, password, noManagedCode);

			Log.WriteEnd("Updated application pool");

			InstallLog($"Updated application pool named \"{appPoolName}\"");
		}
		else
		{
			Log.WriteStart("Creating application pool");
			Log.WriteInfo($"Creating application pool \"{appPoolName}\"");

			WebUtils.CreateApplicationPool(appPoolName, user, password, noManagedCode);

			Log.WriteEnd("Created application pool");

			InstallLog($"Created a new application pool named \"{appPoolName}\"");
		}
	}

	public void DeleteApplicationPool(CommonSettings setting)
	{
		var appPoolName = AppPoolName(setting);
		string domain, user;
		UserAndDomain(setting.Username, out domain, out user);
		var password = setting.Password;
		var identity = WebUtils.GetWebIdentity(setting);
		var poolExists = WebUtils.ApplicationPoolExists(appPoolName);
		if (!poolExists) Log.WriteInfo($"Application pool {appPoolName} not found.");
		else
		{
			Log.WriteStart($"Deleting Application Pool {appPoolName}");
			try
			{
				WebUtils.DeleteApplicationPool(appPoolName);

				Log.WriteEnd($"Application pool deleted");
			}
			catch (Exception ex)
			{
				Log.WriteError("Error deleting Application Pool", ex);
				if (IsUninstallAction) throw;
			}
		}
	}

	public Providers.ServerBinding[] Bindings(CommonSettings setting)
	{
		if (setting.WebSitePort != default)
		{
			return new[]
			{
				new Providers.ServerBinding()
				{
					IP = setting.WebSiteIp,
					Port = setting.WebSitePort.ToString(),
					Host = setting.WebSiteDomain,
					Protocol = IsHttps(setting) ? "https" : "http"
				}
			};
		}
		else if (!string.IsNullOrEmpty(setting.Urls))
		{
			var bindings = (setting.Urls ?? "")
				.Split(';')
				.Select(url =>
				{
					url = url.Trim();
					var uri = new Uri(url);
					IPAddress ip;
					string host;
					if (!IPAddress.TryParse(uri.Host, out ip))
					{
						ip = null;
						host = uri.Host;
					}
					else
					{
						host = "";
					}
					return new Providers.ServerBinding(uri.Scheme, ip?.ToString(), uri.Port.ToString(), host);
				})
				.ToArray();
			return bindings;
		}
		else return null;
	}

	private static SSLCertificate GetSSLCertificateFromX509Certificate2(X509Certificate2 cert)
	{
		var keySize = cert.GetRSAPublicKey()?.KeySize
			?? cert.GetECDsaPublicKey()?.KeySize
			?? cert.GetDSAPublicKey()?.KeySize
			?? 0;

		var certificate = new SSLCertificate
		{
			Hostname = cert.GetNameInfo(X509NameType.SimpleName, false),
			FriendlyName = cert.FriendlyName,
			CSRLength = keySize,
			Installed = true,
			DistinguishedName = cert.Subject,
			Hash = cert.GetCertHash(),
			SerialNumber = cert.SerialNumber,
			ExpiryDate = DateTime.Parse(cert.GetExpirationDateString()),
			ValidFrom = DateTime.Parse(cert.GetEffectiveDateString()),
			Success = true
		};

		return certificate;
	}

	public const string ServerCertificateFingerprintFileName = "server-certificate-fingerprint.txt";
	public const string ServerCertificateFingerprintDirectoryName = "ServerCertificateFingerprint";

	/// <summary>
	/// Stores the Server certificate fingerprint in a dedicated ProgramData subdirectory so
	/// protecting it does not change permissions on other FuseCP data. Failures are logged and
	/// never abort setup; the fingerprint remains in the setup log.
	/// </summary>
	public void SaveServerCertificateFingerprint(string host, X509Certificate2 certificate)
	{
		var fuseCpDirectory = Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), FuseCP);
		var directory = Path.Combine(fuseCpDirectory, ServerCertificateFingerprintDirectoryName);
		var legacyFile = Path.Combine(fuseCpDirectory, ServerCertificateFingerprintFileName);
		try
		{
			Directory.CreateDirectory(directory);
			// Restrict this dedicated directory before writing so the file cannot be replaced.
			SecurityUtils.GrantNtfsPermissionsBySid(directory, SystemSID.SYSTEM, NtfsPermission.FullControl, false, false);
			SecurityUtils.GrantNtfsPermissionsBySid(directory, SystemSID.ADMINISTRATORS, NtfsPermission.FullControl, false, true);
			var file = WriteServerCertificateFingerprintFile(directory, host, certificate);
			if (!TryDeleteServerCertificateFingerprintFile(legacyFile))
				InstallLog($"Could not remove the previous Server certificate fingerprint file at {legacyFile}.");
			InstallLog($"Saved the Server certificate fingerprint to {file}.");
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			// remove any stale fingerprint from an earlier installation rather than leave misleading data
			TryDeleteServerCertificateFingerprintFile(Path.Combine(directory, ServerCertificateFingerprintFileName));
			TryDeleteServerCertificateFingerprintFile(legacyFile);
			Log.WriteError($"Could not save the Server certificate fingerprint to {directory}.", ex);
			InstallLog("Could not save the Server certificate fingerprint file; use the fingerprint from this setup log.");
		}
	}

	private bool TryDeleteServerCertificateFingerprintFile(string path)
	{
		try
		{
			File.Delete(path);
			return true;
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			Log.WriteError($"Could not remove a stale Server certificate fingerprint file at {path}.", ex);
			return false;
		}
	}

	public static string WriteServerCertificateFingerprintFile(string directory, string host, X509Certificate2 certificate)
	{
		var path = Path.Combine(directory, ServerCertificateFingerprintFileName);
		File.WriteAllText(path,
			$"# FuseCP Server TLS certificate SHA-256 fingerprint{Environment.NewLine}" +
			$"# Host: {host}{Environment.NewLine}" +
			$"# Created (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}" +
			$"# Enter this value in the Portal's add-server \"Certificate fingerprint\" field.{Environment.NewLine}" +
			certificate.GetCertHashString(HashAlgorithmName.SHA256) + Environment.NewLine);
		return path;
	}

	public void CreateWebsite(string siteName, CommonSettings setting, string contentPath)
	{
		Info($"Creating Website {siteName}");
		var binding = Bindings(setting).FirstOrDefault();

		var ip = binding.IP;
		var port = binding.Port;
		var domain = binding.Host;
		var scheme = binding.Protocol;
		var userName = WebUtils.GetWebIdentity(setting);
		var userPassword = setting.Password;
		var appPool = AppPoolName(setting);
		var componentId = setting.ComponentCode;

		Log.WriteInfo(String.Format("Creating web site \"{0}\" ( IP: {1}, Port: {2}, Domain: {3} )", siteName, ip, port, domain));

		var oldSiteId = WebUtils.GetSiteIdByBinding(ip, port.ToString(), domain);
		if (oldSiteId != null)
		{
			// get site name
			string oldSiteName = IsIis7 ? oldSiteId : WebUtils.GetSite(oldSiteId).Name;
			throw new Exception($"'{oldSiteName}' web site already has server binding ( IP: {ip}, Port: {port}, Domain: {domain} )");
		}

		if (setting.RunOnNetCore)
			contentPath = IisApplicationLayout.FindNet10(contentPath, setting)?.ContentRoot ?? Path.Combine(contentPath, "bin_dotnet");

		//TODO certificate

		// create site
		var site = new WebSiteItem
		{
			Name = siteName,
			SiteIPAddress = ip,
			ContentPath = contentPath,
			AllowExecuteAccess = false,
			AllowScriptAccess = true,
			AllowSourceAccess = false,
			AllowReadAccess = true,
			AllowWriteAccess = false,
			AnonymousUsername = userName,
			AnonymousUserPassword = userPassword,
			AllowDirectoryBrowsingAccess = false,
			AuthAnonymous = true,
			AuthWindows = true,
			DefaultDocs = null,
			HttpRedirect = "",
			InstalledDotNetFramework = AspNetVersion.AspNet40,
			ApplicationPool = appPool,
			//
			Bindings = new Web.ServerBinding[] {
					new Web.ServerBinding(ip, port.ToString(), domain, scheme, componentId)
				}
		};

		if ((setting.CreateSelfSignedCertificate ||
			setting is WebPortalSettings && (!string.IsNullOrEmpty(setting.LetsEncryptCertificateEmail) ||
				VerifiedNet10IisHost && !string.IsNullOrEmpty(setting.CertificateFindValue))) &&
			WebUtils.SiteExists(siteName))
			throw new InvalidOperationException($"IIS site '{siteName}' already exists; it will not be overwritten.");
		var newSiteId = WebUtils.CreateSite(site);
		
		if (scheme == "https")
		{
			var webServer = OSInfo.Windows.WebServer;
			// Install certificate
			if (setting is WebPortalSettings && !string.IsNullOrEmpty(setting.LetsEncryptCertificateEmail))
			{
				RunCertificateIntegrationScript("Install-PortalLetsEncrypt.ps1",
					captureOutput: true,
					new[] { "-SiteName", newSiteId, "-HostName", domain, "-Port", port,
						"-EmailAddress", setting.LetsEncryptCertificateEmail });
			}
			else if (setting.CreateSelfSignedCertificate)
			{
				string storedThumbprint = null;
				try
				{
					var host = new Uri(GetUrls(setting).Split(';', ',')[0].Trim()).IdnHost;
					using var certificate = global::FuseCP.Agent.ServerSelfSignedCertificate.Create(host);
					var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
					using var imported = X509CertificateLoader.LoadPkcs12(
						certificate.Export(X509ContentType.Pfx, password), password,
						X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet);
					using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
					store.Open(OpenFlags.ReadWrite);
					store.Add(imported);
					storedThumbprint = imported.Thumbprint;
					WebUtils.BindCertificate(newSiteId, ip, port, domain, imported.GetCertHash(), StoreName.My.ToString());
					InstallLog($"Created a self-signed certificate for {host}. Clients must trust it separately.");
					if (setting is ServerSettings)
					{
						InstallLog($"Server certificate SHA-256 fingerprint: {imported.GetCertHashString(HashAlgorithmName.SHA256)}");
						SaveServerCertificateFingerprint(host, imported);
						Settings.Server.CertificateFingerprintDisplay = imported.GetCertHashString(HashAlgorithmName.SHA256);
					}
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					var cleanupErrors = new List<Exception>();
					try
					{
						if (storedThumbprint != null)
						{
							using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
							store.Open(OpenFlags.ReadWrite);
							foreach (var saved in store.Certificates.Find(X509FindType.FindByThumbprint, storedThumbprint, false))
								store.Remove(saved);
						}
					}
					catch (Exception rollbackEx) when (!(rollbackEx is OutOfMemoryException) && !(rollbackEx is StackOverflowException) && !(rollbackEx is AccessViolationException))
					{
						cleanupErrors.Add(rollbackEx);
					}
					try { WebUtils.DeleteSite(newSiteId); }
					catch (Exception rollbackEx) when (!(rollbackEx is OutOfMemoryException) && !(rollbackEx is StackOverflowException) && !(rollbackEx is AccessViolationException))
					{
						cleanupErrors.Add(rollbackEx);
					}
					if (cleanupErrors.Count > 0)
						throw new AggregateException("Certificate installation failed and cleanup was incomplete.", new[] { ex }.Concat(cleanupErrors));
					throw;
				}
			}
			else if (setting is WebPortalSettings portal && VerifiedNet10IisHost &&
				!string.IsNullOrEmpty(setting.CertificateFindValue))
			{
				using var certificate = FindPortalCertificate(portal);
				WebUtils.BindCertificate(newSiteId, ip, port, domain, certificate.GetCertHash(), nameof(StoreName.My));
			}
			else if (!string.IsNullOrEmpty(setting.CertificateFile))
			{
				var website = webServer.GetSite(siteName);
				webServer.InstallPFX(File.ReadAllBytes(setting.CertificateFile), setting.CertificatePassword, website);
			} else
			{
				var website = webServer.GetSite(siteName);
				var store = new X509Store(setting.CertificateStoreName, (StoreLocation)Enum.Parse(typeof(StoreLocation),
					setting.CertificateStoreLocation));
				store.Open(OpenFlags.MaxAllowed);
				var cert = store.Certificates.Find((X509FindType)Enum.Parse(typeof(X509FindType),
					setting.CertificateFindType), setting.CertificateFindValue, true)[0];
				if (setting is ServerSettings)
				{
					var fingerprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
					InstallLog($"Server certificate SHA-256 fingerprint: {fingerprint}");
					Settings.Server.CertificateFingerprintDisplay = fingerprint;
				}
				var certData = cert.Export(X509ContentType.Pfx);
				store.Close();
				var convertedCert = X509CertificateLoader.LoadPkcs12(
					certData,
					string.Empty,
					X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
				var password = Guid.NewGuid().ToString();
				var certDataWithPassword = convertedCert.Export(X509ContentType.Pfx, password);
				webServer.InstallPFX(certDataWithPassword, password, website);
			}
		} 
		Log.WriteEnd("Created web site");
		InstallLog($"Installed {siteName} website, listening on the url(s):{NewLine}" +
			$"{string.Join(NewLine, (GetUrls(setting) ?? "").Split(',', ';')
			.Select(url => "  " + url))}");

	}

	public void SetFolderPermission(string path, string account, NtfsPermission permission)
	{
		try
		{
			if (!FileUtils.DirectoryExists(path))
			{
				FileUtils.CreateDirectory(path);
				Log.WriteInfo(string.Format("Created {0} folder", path));
			}

			Log.WriteStart(string.Format("Setting '{0}' permission for '{1}' folder for '{2}' account", permission, path, account));
			SecurityUtils.GrantNtfsPermissions(path, null, account, permission, true, true);
			Log.WriteEnd("Set security permissions");
		}
		catch (Exception ex)
		{
			if (Utils.IsThreadAbortException(ex))
				return;

			Log.WriteError("Security error", ex);
		}
	}

	private void SetFolderPermissionBySid(string path, string account, NtfsPermission permission)
	{
		try
		{
			if (!FileUtils.DirectoryExists(path))
			{
				FileUtils.CreateDirectory(path);
				Log.WriteInfo(string.Format("Created {0} folder", path));
			}

			Log.WriteStart(string.Format("Setting '{0}' permission for '{1}' folder for '{2}' account", permission, path, account));
			SecurityUtils.GrantNtfsPermissionsBySid(path, account, permission, true, true);
			Log.WriteEnd("Set security permissions");
		}
		catch (Exception ex)
		{
			if (Utils.IsThreadAbortException(ex))
				return;

			Log.WriteError("Security error", ex);
		}
	}

	public virtual void ConfigureAspNetTempFolderPermissions()
	{
		string path;
		if (OSInfo.IsWindows && OSInfo.Windows.WebServer.Version.Major == 6)
		{
			// IIS_WPG -> C:\WINDOWS\Temp
			path = Environment.GetEnvironmentVariable("TMP", EnvironmentVariableTarget.Machine);
			SetFolderPermission(path, "IIS_WPG", NtfsPermission.Modify);

			// IIS_WPG - > C:\WINDOWS\Microsoft.NET\Framework\v2.0.50727\Temporary ASP.NET Files
			path = Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(),
				"Temporary ASP.NET Files");
			if (Utils.IsWin64() && Utils.IIS32Enabled())
				path = path.Replace("Framework64", "Framework");
			SetFolderPermission(path, "IIS_WPG", NtfsPermission.Modify);
		}
		// NETWORK_SERVICE -> C:\WINDOWS\Temp
		path = Environment.GetEnvironmentVariable("TMP", EnvironmentVariableTarget.Machine);
		//
		SetFolderPermissionBySid(path, SystemSID.NETWORK_SERVICE, NtfsPermission.Modify);
	}
	public override string[] UserIsMemeberOf(CommonSettings settings)
	{
		if (settings is ServerSettings)
		{
			if (OSInfo.Windows.WebServer.Version.Major >= 7)
			{
				return new string[] { "AD:Domain Admins", "SID:" + SystemSID.ADMINISTRATORS, "IIS_IUSRS" };
			}
			else
			{
				return new string[] { "AD:Domain Admins", "SID:" + SystemSID.ADMINISTRATORS, "IIS_WPG" };
			}
		}
		else
		{
			if (OSInfo.Windows.WebServer.Version.Major >= 7) return new string[] { "IIS_IUSRS" };
			else return new string[] { "IIS_WPG" };
		}
	}
	public virtual void CreateWindowsAccount(CommonSettings setting)
	{
		Info("Create user...");
		const string UserAccountExists = "Account already exists";
		const string UserAccountDescription = "{0} account for anonymous access to Internet Information Services";
		const string LogInfoMessage = "Creating Windows user account \"{0}\"";
		const string LogEndMessage = "Created windows user account";
		const string InstallLogMessageLocal = "Created a new Windows user account \"{0}\"";
		const string InstallLogMessageDomain = "Created a new Windows user account \"{0}\" in \"{1}\" domain";

		string domain, userName;
		UserAndDomain(setting.Username, out domain, out userName);

		Log.WriteStart(String.Format(LogInfoMessage, userName));

		var description = String.Format(UserAccountDescription, setting.ComponentName);
		var memberOf = UserIsMemeberOf(setting);
		var password = setting.Password;

		// create account
		SystemUserItem user = new SystemUserItem
		{
			Domain = domain,
			Name = userName,
			FullName = userName,
			Description = description,
			MemberOf = memberOf,
			Password = password,
			PasswordCantChange = true,
			PasswordNeverExpires = true,
			AccountDisabled = false,
			System = true
		};

		Transaction(() =>
		{
			// Exit with an error if Windows account with the same name already exists
			if (SecurityUtils.UserExists(domain, userName))
				throw new Exception(UserAccountExists);
		})
			.WithRollback(() => { });

		Transaction(() => SecurityUtils.CreateUser(user))
			.WithRollback(() => SecurityUtils.DeleteUser(domain, userName));

		// update log
		Log.WriteEnd(LogEndMessage);

		// update install log
		if (string.IsNullOrEmpty(domain))
		{
			InstallLog(string.Format(InstallLogMessageLocal, userName));
		}
		else
		{
			InstallLog(string.Format(InstallLogMessageDomain, userName, domain));
		}
	}
	public const string UserAccountDescription = "{0} account for anonymous access to Internet Information Services";
	public void DeleteUserAccount(CommonSettings settings)
	{
		var username = settings.Username;
		var bslash = username.IndexOf('\\');
		string domain = "";
		if (bslash >= 0)
		{
			domain = username.Substring(0, bslash);
			username = username.Substring(bslash + 1);
		}
		else
		{
			domain = Environment.MachineName;
		}
		var password = settings.Password;

		if (SecurityUtils.UserExists(domain, username)) SecurityUtils.DeleteUser(domain, username);
	}
	public virtual void AddUnixGroup(string group) => Shell.Exec($"groupadd {group}");
	public virtual void AddUnixUser(string user, string group, string password)
	{
		Shell.Exec($"useradd --home /home/{user} --gid {group} -m --shell /bin/false {user}");

		var shell = Shell.ExecAsync($"passwd {user}");
		shell.Input.WriteLine(password);
		shell.Input.WriteLine(password);
		var output = shell.Output().Result;
		Log.WriteLine(output);

		InstallLog($"Added System User {user}.");
	}
	public override void InstallWebsite(string name, string path, CommonSettings settings,
		string group, string dll, string description, string serviceId)
	{
		var legacyName = name;
		var modernName = ModernSiteName(name, settings);
		if (IsSetupAction && existingSiteNames.TryGetValue(name, out var existingName))
		{
			name = existingName;
			if (WebUtils.SiteExists(legacyName) || WebUtils.SiteExists(modernName))
				throw new InvalidOperationException($"An IIS site for '{legacyName}' already exists; it will not be overwritten.");
		}
		else if (IsInstallAction)
		{
			name = modernName;
			var candidates = SiteNameCandidates(legacyName, settings);
			if (HasRenamedIdentities(candidates, legacyName))
			{
				var conflicting = candidates.Where(WebUtils.SiteExists).ToArray();
				if (conflicting.Length > 0)
					throw new InvalidOperationException($"An IIS site for '{legacyName}' already exists ({string.Join(", ", conflicting)}); it will not be overwritten.");
			}
		}
		else
			name = ExistingSiteName(name, settings);
		if (settings.CreateSelfSignedCertificate && WebUtils.SiteExists(name))
			throw new InvalidOperationException($"IIS site '{name}' already exists; it will not be overwritten.");
		var noManagedCode = settings.RunOnNetCore && IisApplicationLayout.FindNet10(path, settings) != null;
		var poolExisted = WebUtils.ApplicationPoolExists(AppPoolName(settings));
		Transaction(() => CreateApplicationPool(settings, noManagedCode))
			.WithRollback(() => { if (!poolExisted) DeleteApplicationPool(settings); });
		
		CreateWebsite(name, settings, path);
	}

	protected virtual void PersistFirewallSettings() => SaveSettings();
	protected virtual void AddServerFirewallRule(string name, int port, string remote, bool includePublicProfile)
	{
		if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows Firewall requires Windows.");
		WindowsServerFirewall.Add(name, port, remote, includePublicProfile);
	}
	protected virtual void DeleteServerFirewallRule(string name)
	{
		if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows Firewall requires Windows.");
		WindowsServerFirewall.Remove(name);
	}

	private void ValidateServerFirewall()
	{
		var settings = Settings.Server;
		if (string.IsNullOrEmpty(settings.FirewallRemoteAddress)) return;
		if (!WindowsServerFirewall.TryNormalizeAddress(settings.FirewallRemoteAddress, out _))
			throw new InvalidOperationException("The Server firewall rule requires a specific IP address or non-zero CIDR subnet.");
		if (!string.IsNullOrEmpty(settings.FirewallRuleName))
			throw new InvalidOperationException("A previous Server firewall rule is still recorded; resolve it before installing.");
		var binding = Bindings(settings)?.FirstOrDefault() ?? throw new InvalidOperationException("The Server website binding is missing.");
		if (!int.TryParse(binding.Port, out var port) || port < 1 || port > 65535)
			throw new InvalidOperationException("The Server website port is invalid.");
		if (string.Equals(binding.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
			IPAddress.TryParse(binding.IP, out var ip) && IPAddress.IsLoopback(ip))
			throw new InvalidOperationException("The Server website is bound to a loopback address and cannot accept remote connections.");
	}

	public override void InstallServer()
	{
		ValidateServerFirewall();
		base.InstallServer();
		ConfigureServerFirewall();
	}

	public override void SetupServer()
	{
		if (string.IsNullOrEmpty(Settings.Server.FirewallRuleName)) ValidateServerFirewall();
		base.SetupServer();
		if (string.IsNullOrEmpty(Settings.Server.FirewallRuleName)) ConfigureServerFirewall();
	}

	public void ConfigureServerFirewall()
	{
		var settings = Settings.Server;
		if (string.IsNullOrEmpty(settings.FirewallRemoteAddress)) return;
		ValidateServerFirewall();
		var binding = Bindings(settings).First();
		var remote = WindowsServerFirewall.TryNormalizeAddress(settings.FirewallRemoteAddress, out var normalized)
			? normalized : throw new InvalidOperationException("The Server firewall address is invalid.");
		settings.FirewallRuleName = WindowsServerFirewall.NewRuleName();
		PersistFirewallSettings();
		AddServerFirewallRule(settings.FirewallRuleName, int.Parse(binding.Port), remote, settings.FirewallIncludePublicProfile);
		InstallLog($"Created restricted Windows Firewall rule for Server TCP port {binding.Port}.");
	}

	public void RemoveServerFirewall()
	{
		var settings = Settings.Server;
		if (string.IsNullOrEmpty(settings.FirewallRuleName)) return;
		DeleteServerFirewallRule(settings.FirewallRuleName);
		settings.FirewallRuleName = null;
		settings.FirewallRemoteAddress = null;
		settings.FirewallIncludePublicProfile = false;
		PersistFirewallSettings();
		InstallLog("Removed the installer-managed Server firewall rule.");
	}

	public override void RemoveWebsite(string siteId, CommonSettings setting)
	{
		var legacyName = siteId;
		siteId = ExistingSiteName(siteId, setting);
		if (IsUninstallAction)
			WebUtils.StopApplicationPoolForRemoval(AppPoolName(setting), siteId);
		if (IsUninstallAction && setting is ServerSettings)
			RemoveServerFirewall();
		RemoveFirewallRule(GetUrls(setting));

		Info($"Delete website {siteId}");
		Log.WriteStart($"Delete website {siteId}");
		WebUtils.DeleteSite(siteId);
		if (IsSetupAction && ModernSiteName(legacyName, setting) != legacyName)
			existingSiteNames[legacyName] = siteId;
		InstallLog($"Removed website {siteId}");
		Log.WriteEnd("Website deleted");
		DeleteApplicationPool(setting);
	}
	public override void ConfigureSchedulerService()
	{
		// Scheduler now runs in-process in EnterpriseServer; no standalone scheduler service config is needed.
	}
	public override void InstallSchedulerService()
	{
		// Backward-compatibility cleanup only: remove old standalone scheduler service if present.
		RemoveSchedulerService();
	}
	private OSService FindSchedulerService() => ServiceController.All()
		.FirstOrDefault(service => service != null &&
			string.Equals(service.Id, SchedulerServiceId, StringComparison.OrdinalIgnoreCase));

	public override void CheckFreshSchedulerService()
	{
		if (FindSchedulerService() != null)
			throw new InvalidOperationException("A legacy FuseCP scheduler service already exists. A fresh Core installation cannot replace it; investigate the existing installation before continuing.");
	}

	public override void CheckFreshEmbeddedPortalIisResources()
	{
		var legacyName = WebPortalSiteId;
		var modernName = ModernSiteName(legacyName, Settings.WebPortal);
		var poolName = AppPoolName(Settings.WebPortal);
		if (WebUtils.SiteExists(legacyName) || WebUtils.SiteExists(modernName) ||
			WebUtils.ApplicationPoolExists(poolName))
			throw new InvalidOperationException("An IIS Portal site or application pool already exists. A fresh embedded Portal installation cannot replace existing IIS resources.");
	}

	public override void RemoveSchedulerService()
	{
		var service = FindSchedulerService();
		if (service == null)
		{
			Info("The legacy scheduler service is not installed.");
			return;
		}

		if (!OperatingSystem.IsWindows())
			throw new PlatformNotSupportedException("The legacy Windows scheduler can only be removed on Windows.");
		using var identity = WindowsIdentity.GetCurrent();
		var principal = new WindowsPrincipal(identity);
		if (!principal.Identity.IsAuthenticated || !principal.IsInRole(WindowsBuiltInRole.Administrator))
			throw new UnauthorizedAccessException("An elevated Windows administrator is required to remove the legacy scheduler service.");
		var previous = System.Threading.Thread.CurrentPrincipal;
		try
		{
			System.Threading.Thread.CurrentPrincipal = principal;
			RemoveService(service.Id);
		}
		finally
		{
			System.Threading.Thread.CurrentPrincipal = previous;
		}
	}
	public override bool CheckOSSupported() => OSInfo.WindowsVersion >= WindowsVersion.Windows7;
	public override bool CheckIISVersionSupported() => CheckOSSupported();
	public override bool CheckInitSystemSupported() => true;
	public override bool CheckNetVersionSupported()
	{
		if (OSInfo.IsNet48) return true;
		var fxver = new Version(OSInfo.NetFXVersion);
		return OSInfo.IsCore &&
			int.Parse(Regex.Match(OSInfo.FrameworkDescription, "[0-9]+").Value) >= 8 &&
			(fxver.Major > 4 || fxver.Major == 4 && fxver.Minor >= 8);
	}

	public override void RestartAsAdmin()
	{
		if (RunAsAdmin)
		{
			//var currentp = Process.GetCurrentProcess();
			ProcessStartInfo procInfo = new ProcessStartInfo();
			procInfo.UseShellExecute = true;
			var assemblyFile = GetEntryAssembly().Location;
			if (OSInfo.IsMono) procInfo.FileName = "mono";
			else if (assemblyFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) procInfo.FileName = assemblyFile;
			else if (OSInfo.IsCore) procInfo.FileName = "dotnet";
			procInfo.WorkingDirectory = Environment.CurrentDirectory;
			procInfo.Arguments = string.Join(" ", Environment.GetCommandLineArgs()
				.Select(arg => arg.Contains(' ') ? $"\"{arg}\"" : arg));
			procInfo.Verb = "runas";
			try
			{
				var p = Process.Start(procInfo);
				p.WaitForExit();
				Environment.Exit(p.ExitCode);
			}
			catch (Exception ex)
			{
				Console.WriteLine("Error: " + ex.Message);
				Console.Read();
				Environment.Exit(-1);
			}
		}
	}

	public override string GetUninstallLog(ComponentSettings settings)
	{
		switch (settings.ComponentCode)
		{
			case Global.Server.ComponentCode:
				return
@"- Stop and remove the FuseCP.AgentCertificateActivator Windows service (if registered, including its pre-rename registration).
- Remove FuseCP Server website
- Delete FuseCP Server folder.
- Remove firewall rule.";
			case Global.Core.ComponentCode:
				return
@"- Stop and remove the FuseCP.CertificateSigner Windows service (if registered).
- Remove FuseCP Core website.
- Delete FuseCP Core folder.
- Remove FuseCP Database.
- Remove firewall rule.";
			case Global.WebPortal.ComponentCode:
				return
@"- Remove FuseCP WebPortal website.
- Delete FuseCP WebPortal folder.
- Remove firewall rule.";
			case Global.WebDavPortal.ComponentCode:
				return
@"- Remove FuseCP Core website.
- Delete FuseCP Core folder.
- Remove firewall rule.";
			case Global.StandaloneServer.ComponentCode:
				return
@"- Stop and remove the FuseCP.AgentCertificateActivator and FuseCP.CertificateSigner Windows services (if registered).
- Remove FuseCP WebPortal website.
- Delete FuseCP WebPortal, Core & Server folder.
- Remove firewall rule.";
			default: throw new NotSupportedException();
		}
	}

	public override void CreateUser(CommonSettings settings) => CreateWindowsAccount(settings);
	public override void RemoveUser(string username)
	{
		if (!string.IsNullOrEmpty(username))
		{
			var bslash = username.IndexOf('\\');
			string machine, user;
			if (bslash >= 0)
			{
				machine = username.Substring(0, bslash);
				if (bslash < username.Length - 1) user = username.Substring(bslash, username.Length - bslash - 1);
				else user = "";
			}
			else
			{
				machine = "";
				user = username;
			}
			if (SecurityUtils.UserExists(machine, user))
			{
				SecurityUtils.DeleteUser(machine, user);
				InstallLog($"Removed user {username}");
			}
		}
	}
}
