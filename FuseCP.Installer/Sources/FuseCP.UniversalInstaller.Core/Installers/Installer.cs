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

using Microsoft.Identity.Client;
using Microsoft.Web.Administration;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using FuseCP.Core.Data;
using FuseCP.Providers;
using FuseCP.Providers.Common;
using FuseCP.Providers.OS;
using FuseCP.Providers.Utils;
using FuseCP.Providers.Web;
using FuseCP.UniversalInstaller.Core;
using UnixFileMode = FuseCP.Providers.OS.UnixFileMode;
using System;
using System.Collections;
using System.Data;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FuseCP.UniversalInstaller;

public abstract partial class Installer
{
	public const bool RunAsAdmin = true;
	public virtual string FuseCP => "FuseCP";
	public virtual string ServerFolder => "Agent";
	public virtual string CoreFolder => "Core";
	// Legacy (pre-rename) install subfolders under C:\FuseCP, recognised during upgrade detection.
	public virtual string LegacyServerFolder => "Server";
	public virtual string LegacyEnterpriseServerFolder => "EnterpriseServer";
	public virtual string LegacyEnterpriseServerAltFolder => "Enterprise Server";
	public virtual string WebPortalFolder => "Portal";
	public virtual string WebDavPortalFolder => "WebDavPortal";
	public virtual string ServerUser => $"{FuseCP}Agent";
	public virtual string EnterpriseServerUser => $"{FuseCP}Core";
	public virtual string WebPortalUser => $"{FuseCP}Portal";
	public static string DefaultWindowsUsername(CommonSettings settings, string hostname)
	{
		if (settings is ServerSettings)
		{
			const string prefix = "FCPAgent-";
			if (string.IsNullOrWhiteSpace(hostname)) throw new ArgumentException("A hostname is required.", nameof(hostname));
			return prefix + hostname.Substring(0, Math.Min(hostname.Length, 20 - prefix.Length));
		}
		if (settings is CoreSettings) return "FCPCore";
		if (settings is WebPortalSettings) return "FCPPortal";
		return settings.ComponentName.Replace(" ", string.Empty).Replace("FuseCP", "FCP");
	}
	public static string SetHttpScheme(string urls, bool useHttps)
	{
		if (string.IsNullOrWhiteSpace(urls)) return urls;
		var scheme = useHttps ? "https" : "http";
		return Regex.Replace(urls, @"(?i)(^|[;,]\s*)https?://", match => match.Groups[1].Value + scheme + "://");
	}
	public static void SetServerCertificateDefault(ServerSettings settings, bool useSelfSigned)
	{
		if (settings.UseNoCertificate)
		{
			settings.CreateSelfSignedCertificate = false;
			settings.Urls = SetHttpScheme(settings.Urls, false);
			return;
		}

		if (!string.IsNullOrEmpty(settings.CertificateFile) ||
			!string.IsNullOrEmpty(settings.CertificateStoreName) ||
			!string.IsNullOrEmpty(settings.CertificateFindValue) ||
		!string.IsNullOrEmpty(settings.CertificateStoreLocation) ||
		!string.IsNullOrEmpty(settings.CertificateFindType) ||
			!string.IsNullOrEmpty(settings.CertificatePassword) ||
			!string.IsNullOrEmpty(settings.LetsEncryptCertificateEmail) ||
			!string.IsNullOrEmpty(settings.LetsEncryptCertificateDomains) ||
			settings.ConfigureCertificateManually)
			return;

		settings.CreateSelfSignedCertificate = useSelfSigned && !settings.UseNoCertificate;
		settings.Urls = SetHttpScheme(settings.Urls, settings.CreateSelfSignedCertificate);
	}
	public static void ClearCertificateSettings(CommonSettings settings)
	{
		settings.CertificateStoreName = null;
		settings.CertificateStoreLocation = null;
		settings.CertificateFindValue = null;
		settings.CertificateFindType = null;
		settings.CertificateFile = null;
		settings.CertificatePassword = null;
		settings.LetsEncryptCertificateDomains = null;
		settings.LetsEncryptCertificateEmail = null;
		settings.AcceptLetsEncryptTerms = false;
		settings.ConfigureCertificateManually = false;
		settings.CreateSelfSignedCertificate = false;
		settings.UseNoCertificate = false;
	}
	public virtual string FuseCPWebUsersGroup => "FCP_IUSRS";
	public virtual string UnixAppRootPath => "/usr/share";
	public virtual string NewLine => Environment.NewLine;
	public virtual bool CanInstallServer => true;
	public virtual bool CanInstallEnterpriseServer => true;
	public virtual bool CanInstallPortal => true;
	public virtual string InstallerSettingsFile => "installer.settings.json";

	public virtual string InstallerSettingsPath
	{
		get
		{
			if (Path.IsPathRooted(InstallerSettingsFile)) return InstallerSettingsFile;
			var directory = InstallerSettingsDirectory ?? AppDomain.CurrentDomain.BaseDirectory;
			return Path.Combine(directory, InstallerSettingsFile);
		}
	}

	protected virtual string InstallerSettingsDirectory
	{
		get
		{
			if (OperatingSystem.IsWindows())
				return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FuseCP");
			return null;
		}
	}

	protected virtual string LegacyInstallerSettingsPath =>
		Path.Combine(AppDomain.CurrentDomain.BaseDirectory, InstallerSettingsFile);

	protected virtual string LegacySettingsFile => GetEntryAssembly().Location + ".config";
	public virtual string CertificateFolder => "Certificates";
	public virtual string TempPath => Settings.Installer.TempPath;
	public virtual string BackupPath => updateBackupPath ?? Path.Combine(TempPath, "Backup");
	public virtual string ComponentTempPath => Path.Combine(TempPath, "Component");
	public virtual bool IsWindows => OSInfo.IsWindows;
	public virtual bool IsUnix => OSInfo.IsUnix;
	public virtual bool IsLinux => OperatingSystem.IsLinux();
	public virtual bool IsMac => OSInfo.IsMac;
	public virtual bool IsSystemd => OSInfo.IsSystemd;
	public virtual bool IsOpenRC => OSInfo.IsOpenRC;
	public virtual bool IsInstallAction => Settings.Installer.Action == SetupActions.Install;
	public virtual bool IsUpdateAction => Settings.Installer.Action == SetupActions.Update;
	public virtual bool IsSetupAction => Settings.Installer.Action == SetupActions.Setup;
	public virtual bool IsUninstallAction => Settings.Installer.Action == SetupActions.Uninstall;
	public virtual string FuseCPGroup => FuseCP.ToLower();
	public virtual string FuseCPUnixGroup => FuseCPGroup;
	public bool VerifiedNet10IisHost { get; private set; }

	public void SelectIisRuntimeForWizard(CommonSettings settings, SetupActions action)
	{
		VerifiedNet10IisHost = false;
		if (!IsWindows || settings == null || settings is WebDavPortalSettings ||
			(action != SetupActions.Install && action != SetupActions.Setup && action != SetupActions.Update))
			return;

		if (action == SetupActions.Update)
		{
			if (IisApplicationLayout.FindNet10(settings.InstallPath, settings) != null ||
				IisApplicationLayout.FindNet10(ComponentTempPath, settings) != null)
				throw new NotSupportedException("Updates involving a .NET 10 IIS installation or package are not yet supported. The existing installation was not changed; keep an independent backup of the installation and database.");
			return;
		}

		var path = action == SetupActions.Setup ? settings.InstallPath : ComponentTempPath;
		if (IisApplicationLayout.FindNet10(path, settings) == null) return;

		settings.RunOnNetCore = true;
		VerifiedNet10IisHost = true;
		Log.WriteInfo($"Selected .NET 10 IIS hosting for {settings.ComponentName}.");
	}

	public const bool UseHttpsOnWindows = true;
	public const bool UseLettuceEncrypt = false;
	public Action OnExit { get; set; }
	public Action<Exception> OnError { get; set; }

	static bool? hasDotnet = null;
	public virtual bool HasDotnet
	{
		get
		{
			if (hasDotnet == null)
			{
				var find = Shell.Find("dotnet");
				hasDotnet = find != null && !Regex.IsMatch(find, "^/mnt/[a-zA-Z]/");
			}
			return hasDotnet.Value;
		}
		set => hasDotnet = value;
	}
	public void ResetHasDotnet() => hasDotnet = null;
	public virtual bool IsRemoteConsole =>
		!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PSRemotingProtocolVersion")) ||
		!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PSSenderInfo")) ||
		!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WSManStackVersion")) ||
		!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_CLIENT")) ||
		!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_TTY"));

	public bool NeedRemoveNet10Runtime = false;
	public bool NeedRemoveNet10AspRuntime = false;
	public virtual string InstallWebRootPath { get; set; } = null;
	public virtual string InstallExeRootPath { get; set; } = null;
	public abstract string WebsiteLogsPath { get; }

	int? estimatedOutputLines = null;
	public virtual Func<int> CalculateEstimateOutputLines { get; set; } = null;
	public virtual int EstimatedOutputLines
	{
		get => estimatedOutputLines ??= CalculateEstimateOutputLines != null ?
			CalculateEstimateOutputLines() : Files + DatabaseStatements + 50;
		set => estimatedOutputLines = value;
	}
	public int Files
	{
		get => Settings.Installer.Files;
		set => Settings.Installer.Files = value;
	}
	public int DatabaseStatements { get; set; } = 0;

	public InstallerSettings Settings { get; set; } = new InstallerSettings()
	{
		Server = new ServerSettings(),
			Core = new CoreSettings(),
		WebPortal = new WebPortalSettings(),
		Installer = new InstallerSpecificSettings(),
		WebDavPortal = new WebDavPortalSettings(),
		Standalone = new StandaloneSettings()
	};

	public Shell Shell { get; set; } = Shell.Standard.Clone;
	public Providers.OS.Installer OSInstaller => OSInfo.Current.DefaultInstaller;
	public IWebServer WebServer => OSInfo.Current.WebServer;
	public virtual ServiceController ServiceController => OSInfo.Current.ServiceController;
	public UI UI => UI.Current;
	LogWriter log = null;
	public virtual LogWriter Log => log ??= new LogWriter();

	public List<string> InstallLogs { get; private set; } = new List<string>();
	public void InstallLog(string msg)
	{
		InstallLogs.Add(msg);
		Log.WriteLine(msg);
	}
	public Action<string> OnInfo { get; set; }
	public void Info(string message)
	{
		OnInfo?.Invoke(message);
		Log.WriteLine(message);
	}
	public Assembly GetEntryAssembly()
	{
		var asm = Assembly.GetEntryAssembly();
		if (asm == null) asm = AppDomain.CurrentDomain.GetAssemblies()
			.FirstOrDefault(a => a.GetName().Name == "Setup2");
		return asm;
	}
	public virtual bool IsSetup => !GetEntryAssembly().GetName().Name.Contains("Installer");
	public virtual Version Version
	{
		get
		{
			if (!IsSetup) return GetEntryAssembly().GetName().Version;
			else return Settings.Installer.Version;
		}
	}

	public virtual string DisplayVersion
	{
		get
		{
			if (!IsSetup)
			{
				var informational = GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
				if (!string.IsNullOrWhiteSpace(informational))
				{
					var plusIndex = informational.IndexOf('+');
					if (plusIndex >= 0) informational = informational.Substring(0, plusIndex);
					return informational.Trim();
				}
			}
			return Version?.ToString() ?? string.Empty;
		}
	}

	public void ImportLegacySettings()
	{
		var configFile = LegacySettingsFile;
		if (Settings.Installer.OldConfigImported || !File.Exists(configFile)) return;

		Settings.Installer.OldConfigImported = true;
		
		var doc = XDocument.Load(configFile);
		var installer = doc.Element("installer");
		var instSettings = installer?.Element("settings");
		bool useProxy = false;
		Settings.Installer.Proxy = new ProxySettings();

		foreach (var setting in instSettings?.Elements("add"))
		{
			var key = setting.Attribute("key")?.Value;
			var value = setting.Attribute("value")?.Value;
			if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(value))
			{
				switch (key)
				{
					case "Web.AutoCheck":
						Settings.Installer.CheckForUpdate = bool.Parse(value);
						break;
					case "Web.Proxy.UseProxy":
						useProxy = bool.Parse(value);
						break;
					case "Web.Proxy.Server":
						Settings.Installer.Proxy.Address = value;
						break;
					case "Web.Proxy.UserName":
						Settings.Installer.Proxy.Username = value;
						break;
					case "Web.Proxy.Password":
						Settings.Installer.Proxy.Password = value;
						break;
				}
			}
		}

		if (!useProxy) Settings.Installer.Proxy = null;
		
		var components = installer?.Element("components")?.Elements("component");
		if (components != null)
		{
			foreach (var component in components)
			{
				var info = new ComponentInfo();
				info.ApplicationName = FuseCP;

				var settingsFromCode = new Dictionary<string, ComponentSettings>()
				{
					{ Global.Server.ComponentCode, Settings.Server },
					{ Global.Core.ComponentCode, Settings.Core },
					{ Global.WebPortal.ComponentCode, Settings.WebPortal },
					{ Global.EmbeddedWebPortal.ComponentCode, Settings.WebPortal },
					{ Global.WebDavPortal.ComponentCode, Settings.WebDavPortal },
					{ Global.StandaloneServer.ComponentCode, Settings.Standalone },
					// Transitional: installed-component records from pre-rename
					// installations carry the legacy component codes. Map them onto
					// the same settings objects so upgrades keep resolving. Remove
					// after one release cycle.
					{ Global.Server.LegacyComponentCode, Settings.Server },
					{ Global.Core.LegacyComponentCode, Settings.Core }
				};

				var settings = component.Element("settings")?.Elements("add");
				if (settings != null)
				{
					CommonSettings commonSettings = null;
					ComponentSettings componentSettings = null;

					foreach (var setting in settings.OrderBy(set => set.Attribute("key").Value))
					{
						var key = setting.Attribute("key")?.Value;
						var value = setting.Attribute("value")?.Value;
						if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(value))
						{
							switch (key)
							{
								case "ComponentCode":
									info.ComponentCode = value;
									componentSettings = settingsFromCode[value];
									commonSettings = componentSettings as CommonSettings;
									break;
								case "ComponentName":
									info.ComponentName = value;
									break;
								case "ComponentDescription":
									info.ComponentDescription = value;
									break;
								case "Release":
									info.Version = Version.Parse(value);
									info.VersionName = value;
									break;
								case "InstallFolder":
									componentSettings.InstallPath = value;
									break;
								case "InstallerType":
									info.InstallerType = value;
									break;
								case "InstallerPath":
									info.InstallerPath = value;
									break;
								case "WebSiteIP":
									commonSettings.WebSiteIp = value;
									break;
								case "WebSitePort":
									commonSettings.WebSitePort = int.Parse(value);
									break;
								case "WebSiteDomain":
									commonSettings.WebSiteDomain = value;
									break;
								case "UserAccount":
									commonSettings.Username = value;
									break;
								case "UserPassword":
									commonSettings.Password = value;
									break;
								case "Database":
									Settings.Core.DatabaseName = value;
									break;
								case "DatabaseUser":
									Settings.Core.DatabaseUser = value;
									break;
								case "DatabaseServer":
									Settings.Core.DatabaseServer = value;
									break;
								case "InstallConnectionString":
									Settings.Core.DbInstallConnectionString = value;
									Settings.Core.DatabaseType = global::FuseCP.Core.Data.DbType.SqlServer;
									break;
								case "ConnectionString":
									var csb = new ConnectionStringBuilder(value);
									var pwd = (csb["Password"] ?? csb["Pwd"]) as string;
									int port = 1433;
									var server = csb["Server"] as string;
									if (server != null && server.Contains(','))
									{
										var tokens = server.Split(',');
										int.TryParse(tokens.LastOrDefault() ?? "", out port);
									}
									Settings.Core.DatabaseWindowsAuthentication =
										(csb["Integrated Security"] as bool?) == true;
									Settings.Core.DatabasePort = port;
									Settings.Core.DatabasePassword = pwd;
									Settings.Core.DatabaseType = global::FuseCP.Core.Data.DbType.SqlServer;
									break;
								case "CryptoKey":
									Settings.Core.CryptoKey = value;
									break;
								default: break;
							}
						}
					}
				}
				Log.WriteInfo("Imported legacy component {0} {1}; its original package is not available from the selected release source.", info.ComponentCode, info.VersionName);
				Settings.Installer.InstalledComponents.Add(info);
			}
		}

		SaveSettings();
	}

	public void LoadSettings()
	{
		var path = InstallerSettingsPath;
		MigrateLegacySettings(path);
		if (File.Exists(path))
		{
			var settings = JsonConvert.DeserializeObject<InstallerSettings>(
				File.ReadAllText(path), new VersionConverter(), new StringEnumConverter());
			settings.Installer.Version = Version;
			settings.Installer.TempPath = FileUtils.GetTempDirectory();
			settings.Installer.UI = UI.Current.GetType().Name;
			var unattendedInstallPackages = Settings.Installer.UnattendedInstallPackages;
			var action = Settings.Installer.Action;
			Settings = settings;
			if (!string.IsNullOrEmpty(unattendedInstallPackages))
			{
				Settings.Installer.UnattendedInstallPackages = unattendedInstallPackages;
				Settings.Installer.Action = action;
			}
		}
		else
		{
			Settings.Installer.TempPath = FileUtils.GetTempDirectory();
			SaveSettings();
		}
	}
	public void SaveSettings()
	{
		var path = InstallerSettingsPath;
		var tempPath = TempPath;
		var ui = UI.Current.GetType().Name;
		var version = Version;
		var serverAdminPassword = Settings.Core.ServerAdminPassword;
		var updateServerAdminPassword = Settings.Core.UpdateServerAdminPassword;
		string json;
		try
		{
			Settings.Installer.TempPath = null;
			Settings.Installer.Version = null;
			Settings.Installer.UI = null;
			Settings.Core.ServerAdminPassword = null;
			Settings.Core.UpdateServerAdminPassword = false;
			json = JsonConvert.SerializeObject(Settings, Formatting.Indented,
				new VersionConverter(), new StringEnumConverter());
		}
		finally
		{
			Settings.Installer.TempPath = tempPath;
			Settings.Installer.UI = ui;
			Settings.Installer.Version = version;
			Settings.Core.ServerAdminPassword = serverAdminPassword;
			Settings.Core.UpdateServerAdminPassword = updateServerAdminPassword;
		}
		var directory = Path.GetDirectoryName(path);
		if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
			Directory.CreateDirectory(directory);
		File.WriteAllText(path, json);
	}

	private void MigrateLegacySettings(string path)
	{
		try
		{
			if (Path.IsPathRooted(InstallerSettingsFile)) return;
			if (File.Exists(path)) return;
			var legacy = LegacyInstallerSettingsPath;
			if (string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) return;
			if (!File.Exists(legacy)) return;
			var directory = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
			File.Copy(legacy, path);
			Log.WriteInfo($"Migrated installer settings from '{legacy}' to '{path}'.");
			File.Delete(legacy);
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			Log.WriteError("Failed to migrate installer settings", ex);
		}
	}

	public void UpdateSettings()
	{
		if (HasError) return;

		if (Settings.Installer.Component != null)
		{
			ComponentInfo component;
			switch (Settings.Installer.Action)
			{
				case SetupActions.Install:
					Settings.Installer.InstalledComponents.Add(Settings.Installer.Component);
					break;
				case SetupActions.Uninstall:
					component = Settings.Installer.InstalledComponents
						.FirstOrDefault(c => c.ComponentCode == Settings.Installer.Component.ComponentCode);
					if (component != null) Settings.Installer.InstalledComponents.Remove(component);
					break;
				case SetupActions.Setup:
					break;
				case SetupActions.Update:
					component = Settings.Installer.InstalledComponents
						.FirstOrDefault(c => c.ComponentCode == Settings.Installer.Component.ComponentCode);
					if (component != null) Settings.Installer.InstalledComponents.Remove(component);
					Settings.Installer.InstalledComponents.Add(Settings.Installer.Component);
					break;
			}
			Settings.Installer.Component = null;
			SaveSettings();
		}
	}

	private string updateBackupPath;
	private string updateBackupMarker;
	private string updateBackupDestination;
	private bool preserveUpdateBackup;
	public virtual void Cleanup()
	{
		if (HasError && updateBackupMarker != null) preserveUpdateBackup = true;
		if (!HasError && !preserveUpdateBackup && updateBackupMarker != null)
		{
			File.Delete(updateBackupMarker);
			updateBackupMarker = null;
		}
		Settings.Installer.Component = null;
		Error = null;
		InstallLogs.Clear();
		Cancel = new CancellationTokenSource();
	}

	public void PassLegacyArguments(Hashtable args, ComponentInfo info)
	{
		if (!info.UsesNewInstaller)
		{
			var fileName = info.FullFilePath.Replace('\\', Path.DirectorySeparatorChar);

			args[Global.Parameters.ComponentName] = info.ComponentName;
			args[Global.Parameters.ApplicationName] = FuseCP;
			args[Global.Parameters.ComponentCode] = info.ComponentCode;
			args[Global.Parameters.ComponentDescription] = info.ComponentDescription;
			args[Global.Parameters.Version] = info.Version.ToString();
			args[Global.Parameters.InstallerFolder] = TempPath;
			args[Global.Parameters.InstallerPath] = info.InstallerPath.Replace('\\', Path.DirectorySeparatorChar);
			args[Global.Parameters.InstallerType] = info.InstallerType;
			args[Global.Parameters.Installer] = Path.GetFileName(fileName);
			args[Global.Parameters.ShellVersion] = Installer.Current.LoadContext.GetShellVersion();
			args[Global.Parameters.BaseDirectory] = FileUtils.GetCurrentDirectory();
			args[Global.Parameters.ShellMode] = Global.VisualInstallerShell;
			args[Global.Parameters.IISVersion] = Global.IISVersion;
			args[Global.Parameters.SetupXml] = null; //TODO Pass SetupXml
			args[Global.Parameters.UIType] = UI.Current.GetType().Name;
		}
	}
	public bool RunSetup(ComponentInfo info, SetupActions action)
	{
		if (action == SetupActions.Install && IsComponentInstalled(info))
		{
			UI.Current.ShowWarning(Global.Messages.ComponentIsAlreadyInstalled);
			return false;
		}
		else if (action != SetupActions.Install && !IsComponentInstalled(info))
		{
			UI.Current.ShowWarning(Global.Messages.ComponentIsNotInstalled);
			return false;
		}
		try
		{
			if (action == SetupActions.Setup || action == SetupActions.Uninstall)
			{
				var release = Releases.GetReleaseFileInfo(info.ComponentCode, info.VersionName)
					?? throw new InvalidDataException($"The selected source does not have {info.ComponentCode} {info.VersionName}.");
				info = new ComponentInfo(info, release);
			}
			Settings.Installer.Component = info;
			Settings.Installer.Action = action;
			info.FullFilePath = info.FullFilePath?.Replace('\\', Path.DirectorySeparatorChar);
			info.UpgradeFilePath = info.UpgradeFilePath?.Replace('\\', Path.DirectorySeparatorChar);
			info.InstallerPath = info.InstallerPath?.Replace('\\', Path.DirectorySeparatorChar);
			var file = new RemoteFile(info, action != SetupActions.Update);
			string installerPath = info.InstallerPath;
			string installerType = info.InstallerType;

			// download installer
			var tmpFolder = ComponentTempPath;

            if (UI.Current.DownloadSetup(file, action == SetupActions.Uninstall || action == SetupActions.Setup))
            {
                UI.Current.ShowWaitCursor();
				string path = Path.Combine(tmpFolder, installerPath);
				string method;
				switch (Settings.Installer.Action)
				{
					default:
					case SetupActions.Install: method = "Install"; break;
					case SetupActions.Uninstall: method = "Uninstall"; break;
					case SetupActions.Setup: method = "Setup"; break;
					case SetupActions.Update: method = "Update"; break;
				}
				Log.WriteStart(string.Format("Running installer {0}.{1} from {2}", installerType, method, path));

				var json = JsonConvert.SerializeObject(Settings, new VersionConverter(), new StringEnumConverter());

				var hashtable = new Hashtable();
				hashtable["ParametersJson"] = json;
				UI.PassArguments(hashtable);
				PassLegacyArguments(hashtable, info);

				//run installer
				var res = (Result)LoadContext.Execute(path, installerType, method, new object[] { hashtable }) == Result.OK;

				var legacyBackup = Path.Combine(TempPath, "Backup");
				if (Directory.Exists(legacyBackup))
					Log.WriteInfo($"Preserving update backup at '{legacyBackup}'.");
				else
					Task.Run(() => FileUtils.DeleteTempDirectory());

				LoadSettings();

				UI.EndWaitCursor();

				Log.WriteInfo(string.Format("Installer returned {0}", res));
				Log.WriteEnd("Installer finished");

				return res;
			}
		}
		catch (Exception ex)
		{
			Log.WriteError("Installer error", ex);
			UI.Current.ShowError(ex);
		}

		return false;
	}
	public bool Install(ComponentInfo info) => RunSetup(info, SetupActions.Install);
	public bool Uninstall(ComponentInfo info) => RunSetup(info, SetupActions.Uninstall);
	public bool Setup(ComponentInfo info) => RunSetup(info, SetupActions.Setup);
	public bool Update(ComponentInfo info) => RunSetup(info, SetupActions.Update);
	public bool Equals(string a, string b)
	{
		return a.Equals(b, StringComparison.OrdinalIgnoreCase) ||
			a.Replace(" ", "").Equals(b.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
	}
	public async Task RunUnattended()
	{
		UI.ShowWaitCursor();

		var releases = Installer.Current.Releases;

		var components = await releases.GetAvailableComponentsAsync();

		var componentsToInstall = Settings.Installer.UnattendedInstallPackages.Split(',', ';')
			.Select(name => name.Trim())
			.Where(name => !string.IsNullOrEmpty(name))
			.ToArray();

		components = components
			.Where(c => componentsToInstall.Any(ci => Equals(c.ComponentName, ci) ||
				Equals(c.ComponentCode, ci) || Equals(c.Component, ci)))
			.Where(c => OSInfo.IsWindows && c.Platforms.HasFlag(Platforms.Windows) ||
				!OSInfo.IsWindows && c.Platforms.HasFlag(Platforms.Unix))
			.ToList();

		var success = true;
		foreach (var component in components)
		{
			Log.WriteInfo($"Unattended ${Settings.Installer.Action} ${component.ComponentName}.");
			success &= RunSetup(component, Settings.Installer.Action);
		}

        Settings.Installer.UnattendedInstallPackages = null;
        SaveSettings();

        UI.EndWaitCursor();

		Exit(success ? 0 : 1);
	}

	protected bool? Net10RuntimeInstalled { get; set; }
	public bool CheckNet10RuntimeInstalled()
	{
		if (Net10RuntimeInstalled != null) return Net10RuntimeInstalled.Value;

		if (HasDotnet)
		{
			var output = Shell.Exec("dotnet --info").Output().Result ?? "";
			NeedRemoveNet10AspRuntime = !output.Contains("Microsoft.AspNetCore.App 10.");
			NeedRemoveNet10Runtime = !output.Contains("Microsoft.NETCore.App 10.");
			var installed = !NeedRemoveNet10Runtime && !NeedRemoveNet10AspRuntime;
			Net10RuntimeInstalled = installed;
			return installed;
		}
		else
		{
			NeedRemoveNet10Runtime = NeedRemoveNet10AspRuntime = true;
			Net10RuntimeInstalled = false;
			return false;
		}
	}
	public abstract void InstallNet10Runtime();
	public abstract void RemoveNet10AspRuntime();
	public abstract void RemoveNet10NetRuntime();
	public virtual void RemoveNet10Runtime()
	{
		if (NeedRemoveNet10Runtime) RemoveNet10NetRuntime();
		if (NeedRemoveNet10AspRuntime) RemoveNet10AspRuntime();

		if (NeedRemoveNet10Runtime || NeedRemoveNet10AspRuntime)
			InstallLog("Removed .NET 10 Runtime");
	}
	public virtual string[] UserIsMemeberOf(CommonSettings settings) => new string[0];
	public virtual void SetFilePermissions(string folder, string user = null)
	{
		if (!Path.IsPathRooted(folder)) folder = Path.Combine(InstallWebRootPath, folder);

		if (!OSInfo.IsWindows)
		{
			Info("Grant file permissions...");
			OSInfo.Unix.GrantUnixPermissions(folder,
				UnixFileMode.UserWrite | UnixFileMode.GroupWrite |
				UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead |
				UnixFileMode.UserExecute | UnixFileMode.GroupExecute, true);
			InstallLog($"Granted file permissions on {folder}.");
		}
		else
		{
			if (!string.IsNullOrEmpty(user))
			{
				((WindowsInstaller)this).SetFolderPermission(folder, user, NtfsPermission.FullControl);
			}
		}
	}
	public virtual void SetFileOwner(string folder, string owner, string group)
	{
		if (!Path.IsPathRooted(folder)) folder = Path.Combine(InstallWebRootPath, folder);

		if (!OSInfo.IsWindows)
		{
			if (string.IsNullOrEmpty(owner)) owner = "root";
			Info("Set file owner...");
			OSInfo.Unix.ChangeUnixFileOwner(folder, owner, group, true);
			InstallLog($"Changed file owner in {folder}.");
		}
	}

	public IEnumerable<int> ExternalPortsFromUrls(string urls)
	{
		return (urls ?? "").Split(',', ';')
			.Select(url => new Uri(url))
			.Where(uri => uri.Host != "localhost" && uri.Host != "127.0.0.1" && uri.Host != "::1")
			.Select(uri => uri.Port);
	}
	public virtual void OpenFirewall(string urls) => OpenFirewall(ExternalPortsFromUrls(urls));
	public virtual void RemoveFirewallRule(string urls) => RemoveFirewallRule(ExternalPortsFromUrls(urls));
	public virtual void OpenFirewall(int port) { }
	public virtual void RemoveFirewallRule(int port) { }
	public virtual void OpenFirewall(params IEnumerable<int> ports)
	{
		if (ports.Any())
		{
			Info("Configure firewall...");
			foreach (int port in ports) OpenFirewall(port);
			InstallLog($"Opened firewall on {string.Join(",", ports.OfType<object>().ToArray())}");
		}
	}
	public virtual void RemoveFirewallRule(params IEnumerable<int> ports)
	{
		if (ports.Any())
		{
			Info("Configure firewall...");
			foreach (int port in ports) RemoveFirewallRule(port);
			InstallLog($"Closed firewall on {string.Join(",", ports.OfType<object>().ToArray())}");
		}
	}

	protected bool IsIis7 => OSInfo.IsWindows && OSInfo.Windows.WebServer.Version.Major >= 7;
	protected bool IsHttps(CommonSettings settings)
	{
		if (settings is WebPortalSettings && !string.IsNullOrEmpty(settings.LetsEncryptCertificateEmail))
			return true;
		if (IsWindows && settings.CreateSelfSignedCertificate && string.IsNullOrEmpty(settings.Urls))
			return true;
		if (!string.IsNullOrEmpty(settings.Urls))
		{
			return settings.Urls.Split(';', ',')
				.Select(url => new Uri(url))
				.Any(uri => uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase));
		}
		return (IsIis7 || !OSInfo.IsWindows) && Utils.IsHttps(UseHttpsOnWindows, settings.WebSiteIp, settings.WebSiteDomain);
	}
	public virtual string GetUrls(CommonSettings settings)
	{
		if (!string.IsNullOrEmpty(settings.Urls)) return settings.Urls;
		else
		{
			var isHttps = IsHttps(settings);
			return $"http{(isHttps ? "s" : "")}://{(!string.IsNullOrEmpty(settings.WebSiteDomain) ? settings.WebSiteDomain : settings.WebSiteIp)}:{settings.WebSitePort}";
		}
	}

	public virtual void CreateUser(CommonSettings settings)
	{
		var username = settings.Username;
		var password = settings.Password;
		string domain = "";
		if (settings.UseActiveDirectory)
		{
			var tokens = username.Split('\\');
			if (tokens.Length == 2)
			{
				domain = tokens[0];
				username = tokens[1];
			}
		}
	}
	public virtual void InstallWebsite(string name, string path, CommonSettings settings,
		string group, string dll, string description, string serviceId)
	{
		/* var remoteServerSettings = new RemoteServerSettings() { ADEnabled = false };
		// Create web users group
		if (!SecurityUtils.GroupExists(FuseCPWebUsersGroup, remoteServerSettings, ""))
		{
			var group = new SystemGroup() { GroupName = FuseCPWebUsersGroup, Name = FuseCPWebUsersGroup, Description = "FuseCP Website User Group" };
			SecurityUtils.CreateGroup(group, remoteServerSettings, "", "");
		} */

		var site = new WebSite()
		{
			ContentPath = path,
			GroupName = FuseCPWebUsersGroup,
			AspNetInstalled = "4I",
			AnonymousUsername = settings.Username ?? "",
			AnonymousUserPassword = settings.Password ?? "",
			ApplicationPool = name,
			DedicatedApplicationPool = true,
			EnableAnonymousAccess = true,
			EnableBasicAuthentication = true,
			EnableDynamicCompression = false,
			EnableWritePermissions = true,
			Name = name,
			LogsPath = WebsiteLogsPath,
		};
		if (!string.IsNullOrEmpty(settings.Urls))
		{
			site.Bindings = (settings.Urls ?? "")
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
					return new ServerBinding(uri.Scheme, ip?.ToString(), uri.Port.ToString(), host);
				})
				.ToArray();
		}
		else
		{
			bool isHttps = IsHttps(settings);

			site.Bindings = new[] {
					new ServerBinding(isHttps ? "https" : "http", settings.WebSiteIp, settings.WebSitePort.ToString(), settings.WebSiteDomain)
				};
		}
		Transaction(() =>
		{
			Info($"Install Website {name}");

			((HostingServiceProviderBase)WebServer).ProviderSettings.Settings.Add("WebGroupName", FuseCPWebUsersGroup);

			WebServer.CreateSite(site);
			InstallLog($"Installed {name} website, listening on the url(s):" +
				$"{string.Join(NewLine, (GetUrls(settings) ?? "").Split(',', ';')
					.Select(url => "  " + url))}");
		})
		.WithRollback(() => WebServer.DeleteSite(site.SiteId));

		int p = 0;
		var ports = site.Bindings
			.Where(binding => binding.IP != "127.0.0.1" && binding.IP != "::1" && binding.Host != "localhost")
			.Select(binding => int.TryParse(binding.Port, out p) ? p : 0);
		OpenFirewall(ports);
	}

	public virtual void RemoveUser(string username)
	{
		if (!string.IsNullOrEmpty(username) && OSInfo.IsWindows)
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
	public virtual void RemoveWebsite(string siteId, CommonSettings setting)
	{
		RemoveFirewallRule(GetUrls(setting));

		Info($"Delete website {siteId}");
		WebServer.DeleteSite(siteId);
		InstallLog($"Removed website {siteId}");
	}

	public void InstallService(ServiceDescription description)
	{
		Transaction(() =>
		{
			Info($"Install service {description.ServiceId}");
			var service = ServiceController.Install(description);
			service.Enable();
			var status = service.Info;
			if (status != null && status.Status == OSServiceStatus.Running) service.Stop();
			service.Start();
			if (IsLinux && description.ServiceId == LinuxPortalSystemdService.ServiceId)
			{
				System.Threading.Thread.Sleep(TimeSpan.FromSeconds(2));
				if (service.Info?.Status != OSServiceStatus.Running)
					throw new InvalidOperationException($"Linux Portal service '{description.ServiceId}' did not remain running after startup.");
			}
			InstallLog($"Installed service {description.ServiceId}");
		})
		.WithRollback(() => RemoveService(description.ServiceId));
	}
	public void RemoveService(string serviceId)
	{
		Info($"Remove service {serviceId}");
		var service = ServiceController[serviceId];
		service.Stop();
		service.Disable();
		service.Remove();
		InstallLog($"Removed service {serviceId}.");
	}
	public virtual Func<string, string> UnzipFilter => null;

	public async Task<string> DownloadFileAsync(string url)
	{
		Info($"Download {url}.");
		var web = new HttpClient();
		var tmp = Path.GetTempFileName();
		tmp = Path.ChangeExtension(tmp, Path.GetExtension(url));
		using (HttpResponseMessage response = await web.GetAsync(url))
		{
			if (response.StatusCode != System.Net.HttpStatusCode.OK) throw new Exception($"Could not download file {url}. Status code: {response.StatusCode}");

			using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write))
			{
				await response.Content.CopyToAsync(file);
			}
		}
		var name = Regex.Replace(url, @"(.*?/)|(?:\?.*$)", "", RegexOptions.Singleline);
		InstallLog($"Downloaded file {name}");
		return tmp;
	}
	public string DownloadFile(string url) => DownloadFileAsync(url).Result;
	public string SetupFilter(string file) => file != null && !Regex.IsMatch(file, @"^(?:[a-zA-Z ]+/)?Setup(?:/|$)") ? file : null;
	public string Net48Filter(string file)
	{
		file = SetupFilter(file);
		return (file != null && !Regex.IsMatch(file, "(?:^|/)bin_dotnet(?:/|$)") && !Regex.IsMatch(file, "(?:^|/)appsettings.json$", RegexOptions.IgnoreCase)) ? file : null;
	}
	public virtual string Net10Filter(string file)
	{
		file = SetupFilter(file);
		return (file != null && !Regex.IsMatch(file, "(?:^|/)bin/(?!netstandard(?:/|$))")) ? file : null;
	}
	public virtual string ConfigAndSetupFilter(string file)
	{
		return OSInfo.IsWindows ? SetupFilter(file) : Net10Filter(file);
	}
	public virtual string CorrectEnterpriseServer(string file)
	{
		if (OSInfo.IsWindows) return file;
		if (file == null) return null;
		if (file == "Enterprise Server") return "EnterpriseServer";
		if (file.EndsWith("/Enterprise Server")) return file.Substring(0, file.Length - "/Enterprise Server".Length) + "/EnterpriseServer";
		if (file.StartsWith("Enterprise Server/")) return "EnterpriseServer/" + file.Substring("Enterprise Server/".Length);
		return file.Replace("/Enterprise Server/", "/EnterpriseServer/");
		//return Regex.Replace(file, "(?<=/|^)Enterprise Server(?=/|$)", "EnterpriseServer");
	}
	public virtual string StandaloneInstallFilter(string file) => CorrectEnterpriseServer(SetupFilter(file));
	public virtual string StandaloneUpdateFiler(string file) => CorrectEnterpriseServer(ConfigAndSetupFilter(file));
	public virtual string StandardUpdateFilter(string file) => ConfigAndSetupFilter(file);
	public virtual string StandardInstallFilter(string file) => OSInfo.IsWindows ? SetupFilter(file) : Net10Filter(file);
	public virtual void CopyFile(string source, string destination, bool settings = false)
	{
		if (File.Exists(source))
		{
			File.Copy(source, destination, true);
			if (settings)
			{
				if (IsUnix)
				{
					var owner = OSInfo.Unix.GetUnixFileOwner(source);
					OSInfo.Unix.ChangeUnixFileOwner(destination, owner.Owner, owner.Group);
					var mode = OSInfo.Unix.GetUnixPermissions(source);
					OSInfo.Unix.GrantUnixPermissions(destination, mode);
				}
				else if (OperatingSystem.IsWindows())
				{
					var sourceInfo = new FileInfo(source);
					var acl = sourceInfo.GetAccessControl();
					acl.SetAccessRuleProtection(true, true);
					var destInfo = new FileInfo(destination);
					destInfo.SetAccessControl(acl);
				}
			}
			Log.ProgressOne();
		}
	}
	public string GetFiltered(string file, string root, string destroot, Func<string, string> filter)
	{
		if (file.StartsWith(root))
		{
			int len = root.Length;
			if (!root.EndsWith(Path.DirectorySeparatorChar.ToString()) && len < file.Length) len++;
			file = file.Substring(len)
				.Replace(Path.DirectorySeparatorChar, '/');
			var dest = filter == null ? file : filter(file);
			if (dest == null) return null;
			return Path.Combine(destroot, dest.Replace('/', Path.DirectorySeparatorChar));
		}
		else return file;
	}
	public void CopySettings(string source, string destination, bool settings)
	{
		if (settings)
		{ // Copy security settings
			if (IsUnix)
			{
				/* var owner = OSInfo.Unix.GetUnixFileOwner(source);
				OSInfo.Unix.ChangeUnixFileOwner(destination, owner.Owner, owner.Group);
				var mode = OSInfo.Unix.GetUnixPermissions(source);
				OSInfo.Unix.GrantUnixPermissions(destination, mode);*/
				var srcInfo = Mono.Unix.UnixFileSystemInfo.GetFileSystemEntry(source);
				var destInfo = Mono.Unix.UnixFileSystemInfo.GetFileSystemEntry(destination);
				destInfo.FileAccessPermissions = srcInfo.FileAccessPermissions;
				destInfo.SetOwner(srcInfo.OwnerUserId, srcInfo.OwnerGroupId);
				destInfo.Refresh();
			}
			else if (OperatingSystem.IsWindows())
			{
				var sourceInfo = new DirectoryInfo(source);
				var acl = sourceInfo.GetAccessControl();
				acl.SetAccessRuleProtection(true, true);
				var destInfo = new DirectoryInfo(destination);
				destInfo.SetAccessControl(acl);
			}
		}
	}
	private void DeleteRootDirectory(string destination)
	{
		if (destination != Settings.Standalone.InstallPath)
			DeleteDirectoryWithRetry(destination);
		else
		{
			DeleteDirectoryWithRetry(Settings.Core.InstallPath);
			DeleteDirectoryWithRetry(Settings.Server.InstallPath);
			DeleteDirectoryWithRetry(Settings.WebPortal.InstallPath);
			DeleteDirectoryWithRetry(Settings.WebDavPortal.InstallPath);
		}
	}

	internal void DeleteDirectoryWithRetry(string directory, int attempts = 12, int delayMilliseconds = 500)
	{
		if (!Directory.Exists(directory)) return;
		for (var attempt = 0; ; attempt++)
		{
			try
			{
				Directory.Delete(directory, true);
				return;
			}
			catch (Exception ex) when (OperatingSystem.IsWindows() &&
				(ex is UnauthorizedAccessException || ex is IOException io && (io.HResult & 0xFFFF) is 32 or 33 or 145))
			{
				if (attempt >= attempts)
					throw new IOException(
						$"Could not remove '{directory}'. A running service or application may be holding files in this folder " +
						"(for example a certificate service loading FuseCP.Agent.dll). Stop it and rerun the installer.", ex);
				if (attempt == 0) Log.WriteInfo($"Waiting for files in '{directory}' to be released.");
				System.Threading.Thread.Sleep(delayMilliseconds);
			}
		}
	}

	public void RemoveComponentFolder(string directory)
	{
		if (!Directory.Exists(directory)) return;
		// Uninstall waits up to ~60s: pool teardown releases worker processes asynchronously and a
		// still-mapped DLL surfaces as access-denied rather than sharing-violation, so treat both as transient.
		const int attempts = 120;
		for (var attempt = 0; ; attempt++)
		{
			try
			{
				Directory.Delete(directory, true);
				return;
			}
			catch (Exception ex) when (IsWindows && IsUninstallAction &&
				(ex is UnauthorizedAccessException || ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33 or 145))
			{
				if (attempt >= attempts)
					throw new IOException(
						$"Could not remove '{directory}'. Check file permissions and whether another process is using the files." +
						DescribeHoldingProcesses(directory), ex);
				if (attempt == 0)
					Log.WriteInfo($"Waiting for files in '{directory}' to be released.{DescribeHoldingProcesses(directory)}");
				System.Threading.Thread.Sleep(500);
			}
		}
	}

	/// <summary>
	/// Best-effort diagnostic listing processes whose loaded modules live under the given directory.
	/// Holders are reported, never terminated, so unrelated hosts stay untouched; failures here only
	/// weaken the message and must never mask the original deletion error.
	/// </summary>
	private static string DescribeHoldingProcesses(string directory)
	{
		if (!OperatingSystem.IsWindows())
			return string.Empty;
		try
		{
			string prefix = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			var holders = new List<string>();
			foreach (Process process in Process.GetProcesses())
			{
				using (process)
				{
					try
					{
						foreach (ProcessModule module in process.Modules)
						{
							string fileName = module.FileName ?? string.Empty;
							if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
							{
								holders.Add($"{process.ProcessName}({process.Id}) via {Path.GetFileName(module.FileName)}");
								break;
							}
						}
					}
					catch
					{
						// Processes we cannot inspect are simply skipped.
					}
				}
			}
			return holders.Count == 0
				? string.Empty
				: " Detected holders: " + string.Join(", ", holders.Distinct()) + ".";
		}
		catch
		{
			return string.Empty;
		}
	}

	private static bool IsAppDataPath(string relativePath) =>
		relativePath.Split(Path.DirectorySeparatorChar)
			.Any(part => part.Equals("App_Data", StringComparison.OrdinalIgnoreCase));

	private static bool IsWithinDirectory(string directory, string path)
	{
		var relativePath = Path.GetRelativePath(directory, path);
		return !Path.IsPathRooted(relativePath) && relativePath != ".." &&
			!relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
	}

	private void RestoreUpdateFiles(string backup, string destination)
	{
		foreach (var directory in Directory.EnumerateDirectories(backup, "*", SearchOption.AllDirectories))
		{
			var relativePath = Path.GetRelativePath(backup, directory);
			if (!IsAppDataPath(relativePath)) continue;
			var target = Path.Combine(destination, relativePath);
			Directory.CreateDirectory(target);
			CopySettings(directory, target, true);
		}

		foreach (var file in Directory.EnumerateFiles(backup, "*", SearchOption.AllDirectories))
		{
			var name = Path.GetFileName(file);
			var relativePath = Path.GetRelativePath(backup, file);
			var parent = Path.GetDirectoryName(relativePath);
			var inAppData = parent != null && IsAppDataPath(parent);
			if (!name.Equals("web.config", StringComparison.OrdinalIgnoreCase) &&
				!name.Equals("appsettings.json", StringComparison.OrdinalIgnoreCase) &&
				!(name.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase) &&
					name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) &&
				!inAppData)
				continue;

			var target = Path.Combine(destination, relativePath);
			Directory.CreateDirectory(Path.GetDirectoryName(target));
			CopyFile(file, target, true);
		}
	}

	public void CopyFiles(string source, string destination, bool clearDestination = false,
		Func<string, string> filter = null, string root = null, string destroot = null, bool settings = false)
	{
		if (root == null && destroot == null)
		{
			Info("Copy files...");
			bool destinationChanged = false;
			if (IsUpdateAction)
			{
				if (!Directory.Exists(destination))
					throw new DirectoryNotFoundException($"Cannot update: installation directory '{destination}' does not exist.");
				var legacyBackup = Path.Combine(TempPath, "Backup");
				if (IsWithinDirectory(destination, legacyBackup))
					throw new IOException("Cannot update: the backup directory is inside the installation directory.");
				if (Directory.Exists(legacyBackup))
					throw new IOException($"Cannot update while a previous backup exists at '{legacyBackup}'. Preserve or restore it before removing it.");
				var tempParent = Path.GetDirectoryName(Path.GetFullPath(TempPath))
					?? throw new IOException("Cannot determine a persistent update backup directory.");
				var destinationPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
				if (OperatingSystem.IsWindows()) destinationPath = destinationPath.ToUpperInvariant();
				var destinationId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(destinationPath)));
				var backupRoot = Path.Combine(tempParent, "Backups", destinationId);
				if (IsWithinDirectory(destination, backupRoot) || IsWithinDirectory(TempPath, backupRoot))
					throw new IOException("Cannot update: the persistent backup directory is inside the installation or temporary directory.");
				Directory.CreateDirectory(backupRoot);
				var marker = Path.Combine(backupRoot, "pending.txt");
				var backup = Path.Combine(backupRoot, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
				FileStream markerStream;
				try
				{
					markerStream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
				}
				catch (IOException) when (File.Exists(marker))
				{
					throw new IOException($"Cannot update while a previous update requires recovery. Review backup '{File.ReadAllText(marker)}' before removing the marker '{marker}'.");
				}
				updateBackupPath = backup;
				updateBackupMarker = marker;
				preserveUpdateBackup = true;
				using (markerStream)
				using (var writer = new StreamWriter(markerStream))
					writer.Write(backup);
				Log.WriteInfo($"Creating update backup at '{BackupPath}'.");
				try
				{
					CopyFiles(destination, BackupPath, clearDestination, null, destination, BackupPath, true);
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					throw new IOException($"Could not create the installation backup at '{BackupPath}'. The installation was not changed.", ex);
				}
				updateBackupDestination = destination;
				preserveUpdateBackup = false;
			}
			Transaction(() =>
			{
				destinationChanged = true;
				if (clearDestination && Directory.Exists(destination)) DeleteRootDirectory(destination);
				CopyFiles(source, destination, clearDestination, filter, source, destination);
				if (IsUpdateAction) RestoreUpdateFiles(BackupPath, destination);
				// delete source temporary directory after successful copying
				Directory.Delete(source, true);
				InstallLog("Unzipped & installed distribution files");
			})
				.WithRollback(() =>
				{
					try
					{
						if (destinationChanged)
						{
							if (Directory.Exists(destination)) DeleteRootDirectory(destination);
							if (IsUpdateAction)
								CopyFiles(BackupPath, destination, clearDestination, null, BackupPath, destination, true);
						}
						if (Directory.Exists(source)) Directory.Delete(source, true);
					}
					catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
					{
						throw new IOException($"Could not restore the installation. The update backup is at '{BackupPath}'.", ex);
					}
				});
		}
		else
		{
			if (root == null) root = source;
			if (destroot == null) destroot = destination;
			destination = GetFiltered(source, root, destroot, filter);
			if (destination == null) return;
			if (Directory.Exists(source))
			{
				if (!Directory.Exists(destination)) Directory.CreateDirectory(destination);
				CopySettings(source, destination, settings);
				foreach (var file in Directory.GetFiles(source))
				{
					var dest = GetFiltered(file, root, destroot, filter);
					if (dest != null)
					{
						CopyFile(file, dest, settings);
					}
				}
				foreach (var dir in Directory.GetDirectories(source))
				{
					var dest = GetFiltered(dir, root, destroot, filter);
					if (dest != null) CopyFiles(dir, dest, clearDestination, filter, root, destroot, settings);
				}
			}
			else if (File.Exists(source) && destination != null)
			{
				CopyFile(source, destination, settings);
			}
		}
		Log.WriteLine();
	}

	public void UnzipFromStream(Stream resource, string destinationPath, Func<string, string> filter = null)
	{
		Transaction(() =>
		{
			Info($"Unizp {Path.GetFileName(destinationPath)}");

			Directory.CreateDirectory(destinationPath);

			if (filter == null) filter = name => name;

			var dirs = new HashSet<string>();
			using (var zip = new ZipArchive(resource))
			{
				foreach (var zipEntry in zip.Entries)
				{
					var name = filter?.Invoke(zipEntry.FullName);

					if (name != null)
					{
						var fullName = Path.GetFullPath(Path.Combine(destinationPath, name.Replace('/', Path.DirectorySeparatorChar)));

						if (string.IsNullOrEmpty(zipEntry.Name))
							Directory.CreateDirectory(fullName);
						else
							zipEntry.ExtractToFile(fullName);

						Shell.Log?.Invoke($"Extracted {name}{NewLine}");
					}
				}
			}
		})
		.WithRollback(() => Directory.Delete(destinationPath, true));
	}

	private string GetEnterpriseUpdateCryptoKey(CoreSettings settings)
	{
		var oldRoot = settings.InstallPath;
		if (updateBackupDestination != null)
		{
			var relativePath = Path.GetRelativePath(updateBackupDestination, oldRoot);
			if (Path.IsPathRooted(relativePath) || relativePath == ".." ||
				relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
				throw new InvalidOperationException("The Core installation is outside the update backup.");
			oldRoot = Path.Combine(BackupPath, relativePath);
		}

		var key = settings.CryptoKey;
		void CheckKey(string candidate)
		{
			if (string.IsNullOrEmpty(candidate)) return;
			if (!string.IsNullOrEmpty(key) && key != candidate)
				throw new InvalidOperationException("Cannot update Core: its existing encryption keys do not match.");
			key = candidate;
		}

		foreach (var folder in new[] { "", "bin", "bin_dotnet" })
		{
			var file = Path.Combine(oldRoot, folder, "appsettings.json");
			if (File.Exists(file))
			{
				var oldSettings = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(file),
					new VersionConverter(), new StringEnumConverter());
				CheckKey(oldSettings?.Core?.CryptoKey);
			}
		}

		var legacyConfig = Path.Combine(oldRoot, "Web.config");
		if (File.Exists(legacyConfig))
			CheckKey(XElement.Load(legacyConfig).Element("appSettings")?
				.Elements("add").FirstOrDefault(e =>
					string.Equals((string)e.Attribute("key"), "FuseCP.CryptoKey", StringComparison.OrdinalIgnoreCase))?
				.Attribute("value")?.Value);

		return key;
	}

	private bool IsNet10WindowsHost(CommonSettings settings) =>
		IsWindows && settings.RunOnNetCore &&
		IisApplicationLayout.FindNet10(settings.InstallPath, settings) != null;

	private void CheckNet10SetupPrerequisites(CommonSettings settings)
	{
		if (IsNet10WindowsHost(settings)) InstallNet10Runtime();
	}

	internal static string ResolveServerPasswordHash(string serverPassword, string serverPasswordSha)
	{
		if (!string.IsNullOrEmpty(serverPassword))
			return CryptoUtils.IsSHA256(serverPassword) ? serverPassword : CryptoUtils.ComputeSHAServerPassword(serverPassword);
		return serverPasswordSha;
	}

	public virtual void ConfigureAppsettings(CommonSettings settings)
	{
		AppSettings appsettings = null;
		string folder;
		WebPortalSettings webSettings = null;
		bool embedEnterpriseServer = false;
		if (settings is ServerSettings) folder = ServerFolder;
		else if (settings is CoreSettings) folder = CoreFolder;
		else if (settings is WebDavPortalSettings) folder = WebDavPortalFolder;
		else if (settings is WebPortalSettings)
		{
			folder = WebPortalFolder;
			webSettings = (WebPortalSettings)settings;
			embedEnterpriseServer = webSettings.EmbedCore;
		}
		else throw new NotSupportedException();

		var layout = IsWindows && settings.RunOnNetCore
			? IisApplicationLayout.FindNet10(settings.InstallPath, settings) : null;
		var appsettingsRoot = layout?.ContentRoot ?? Path.Combine(settings.InstallPath, "bin_dotnet");
		var appsettingsfile = Path.Combine(appsettingsRoot, "appsettings.json");
		var sourceSettingsFile = appsettingsfile;
		if (!File.Exists(sourceSettingsFile) && layout != null)
			sourceSettingsFile = Path.Combine(Path.GetDirectoryName(layout.AssemblyPath), "appsettings.json");
		if (File.Exists(sourceSettingsFile))
		{
			appsettings = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(sourceSettingsFile),
				new VersionConverter(), new StringEnumConverter()) ?? new AppSettings();
		}
		else
		{
			appsettings = new AppSettings();
		}

		var urls = settings.Urls;
		if (string.IsNullOrEmpty(urls)) urls = GetUrls(settings);

		appsettings.applicationUrls = urls;
		var allowedHosts = (urls ?? "").Split(',', ';')
			.Select(url => new Uri(url.Trim()).Host)
			.ToList();
		if (allowedHosts.Any(host => host == "localhost"))
		{
			allowedHosts.Add("127.0.0.1");
			allowedHosts.Add("::1");
		}
		if (allowedHosts.Any(host => host == "*")) appsettings.AllowedHosts = null;
		else appsettings.AllowedHosts = string.Join(";", allowedHosts.Distinct());

		if (settings.UseNoCertificate)
		{
			appsettings.Certificate = null;
			appsettings.LettuceEncrypt = null;
		}
		else if (layout != null && settings is WebPortalSettings && !string.IsNullOrEmpty(settings.LetsEncryptCertificateEmail))
		{
			appsettings.LettuceEncrypt = null;
			appsettings.Certificate = null;
		}
		else if (!string.IsNullOrEmpty(settings.LetsEncryptCertificateEmail) && !string.IsNullOrEmpty(settings.LetsEncryptCertificateDomains))
		{
			appsettings.LettuceEncrypt = new AppSettings.LettuceEncryptSetting()
			{
				AcceptTermOfService = true,
				EmailAddress = settings.LetsEncryptCertificateEmail,
				OtherSettings = appsettings.LettuceEncrypt?.OtherSettings,
				DomainNames = settings.LetsEncryptCertificateDomains
					?.Split(',', ';')
					.Select(domain => domain.Trim())
					.ToArray() ?? new string[0]
			};
		}
		else if (!string.IsNullOrEmpty(settings.CertificateFile) && layout != null)
		{
			// IIS binds the selected certificate; the hosted application does not need a PFX copy.
		}
		else if (!string.IsNullOrEmpty(settings.CertificateFile) && !string.IsNullOrEmpty(settings.CertificatePassword))
		{
			// create a local copy of the certificate file
			var certFile = settings.CertificateFile;
			var certFolder = Path.Combine(Path.GetDirectoryName(settings.InstallPath), CertificateFolder);
			if (!Directory.Exists(certFolder)) Directory.CreateDirectory(certFolder);
			var shadowFileName = $"{Guid.NewGuid()}.{Path.GetFileName(certFile)}";
			var shadowFile = Path.Combine(certFolder, shadowFileName);
			File.Copy(certFile, shadowFile);
			OSInfo.Unix.GrantUnixPermissions(shadowFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);

			appsettings.Certificate = new AppSettings.CertificateSetting()
			{
				File = shadowFile,
				Password = settings.CertificatePassword,
				OtherSettings = appsettings.Certificate?.OtherSettings
			};
		}
		else if (!string.IsNullOrEmpty(settings.CertificateStoreLocation) && !string.IsNullOrEmpty(settings.CertificateStoreName))
		{
			appsettings.Certificate = new AppSettings.CertificateSetting()
			{
				FindValue = settings.CertificateFindValue,
				OtherSettings = appsettings.Certificate?.OtherSettings
			};
			Enum.TryParse<StoreLocation>(settings.CertificateStoreLocation, out appsettings.Certificate.StoreLocation);
			Enum.TryParse<StoreName>(settings.CertificateStoreName, out appsettings.Certificate.StoreName);
			Enum.TryParse<X509FindType>(settings.CertificateFindType, out appsettings.Certificate.FindType);
		}

		if (string.IsNullOrEmpty(appsettings.probingPaths)) appsettings.probingPaths = Path.Combine("..", "bin", "netstandard");

		if (settings is WebPortalSettings wsettings)
		{
			if (webSettings.EmbedCore)
			{
				var esRoot = Path.GetFullPath(Path.Combine(settings.InstallPath, wsettings.CorePath));
				string esJsonFile;
				IisApplicationLayout esLayout = null;
				if (layout != null)
				{
					esLayout = IisApplicationLayout.FindNet10(esRoot, Settings.Core)
						?? throw new InvalidOperationException("The embedded Core must be a .NET 10 installation.");
					var portalBin = Path.GetDirectoryName(layout.AssemblyPath);
					var esBin = Path.GetDirectoryName(esLayout.AssemblyPath);
					var esProbe = Path.GetRelativePath(portalBin, esBin);
					if (Path.IsPathRooted(esProbe))
						throw new InvalidOperationException("The Portal and embedded Core must be on the same volume.");
					appsettings.probingPaths = string.Join(";", Path.Combine("..", "bin", "netstandard"),
						esProbe, Path.Combine(esProbe, "Code"), Path.Combine(esProbe, "netstandard"));
					appsettings.exposeWebServices = webSettings.ExposeCoreWebServices ? "EnterpriseServer" : "false";
					esJsonFile = Path.Combine(esLayout.ContentRoot, "appsettings.json");
				}
				else
				{
					appsettings.probingPaths = @$"..\bin\netstandard;..\{webSettings.CorePath}\bin_dotnet;..\{webSettings.CorePath}\bin\netstandard";
					appsettings.probingPaths = appsettings.probingPaths.Replace('\\', Path.DirectorySeparatorChar);
					esJsonFile = Path.Combine(esRoot, "bin_dotnet", "appsettings.json");
				}
				if (File.Exists(esJsonFile))
				{
					var esSettings = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(esJsonFile),
						new VersionConverter(), new StringEnumConverter()) ?? new AppSettings();
					appsettings.Core = esSettings.Core;

					var esCstring = appsettings.Core?.ConnectionString;
					var csb = new ConnectionStringBuilder(esCstring);
					if ((csb["DbType"] as string)?.Contains("Sqlite") == true)
					{
						if (csb["Data Source"] != null)
						{
							var cspath = (string)csb["Data Source"];
							if (layout != null && !Path.IsPathRooted(cspath))
							{
								var esBin = Path.GetDirectoryName(esLayout.AssemblyPath);
								var portalBin = Path.GetDirectoryName(layout.AssemblyPath);
								csb["Data Source"] = Path.GetRelativePath(portalBin, Path.GetFullPath(cspath, esBin));
							}
							else if (layout == null)
							{
								cspath = Regex.Replace(cspath, $@"^\.\.{Regex.Escape(Path.DirectorySeparatorChar.ToString())}", "");
								csb["Data Source"] = Path.Combine("..", Settings.WebPortal.CorePath, cspath);
							}
						}
						appsettings.Core.ConnectionString = csb.ConnectionString;
					}
				}
				else throw new NotSupportedException("Core settings file not found. You must install Core prior to installing the WebPortal with embedded Core.");
			}
		}
		else if (settings is CoreSettings esettings)
		{
			var connectionString = DatabaseUtils.BuildConnectionString(esettings.DatabaseType, esettings.DatabaseServer,
				esettings.DatabasePort, esettings.DatabaseName, esettings.DatabaseUser, esettings.DatabasePassword, null, false);
			var csb = new ConnectionStringBuilder(connectionString);
			if ((csb["DbType"] as string)?.Contains("Sqlite") == true)
			{
				if (csb["Data Source"] != null)
				{
					csb["Data Source"] = Path.Combine("..", (string)csb["Data Source"]);
				}
				connectionString = csb.ConnectionString;
			}

			appsettings.Core ??= new AppSettings.CoreSetting();
			if (IsUpdateAction)
			{
				esettings.CryptoKey = GetEnterpriseUpdateCryptoKey(esettings);
				if (string.IsNullOrEmpty(esettings.CryptoKey))
					throw new InvalidOperationException("Cannot update Core: the existing encryption key was not found in the installer settings, appsettings.json, or Web.config.");
			}
			else if (string.IsNullOrEmpty(esettings.CryptoKey))
				esettings.CryptoKey = appsettings.Core.CryptoKey;
			if (string.IsNullOrEmpty(esettings.CryptoKey)) esettings.CryptoKey = CryptoUtils.GetRandomString(20);
			appsettings.Core.CryptoKey = esettings.CryptoKey;
			appsettings.Core.ConnectionString = connectionString;
			appsettings.Core.EncryptionEnabled = true;
			appsettings.Scheduler ??= new AppSettings.SchedulerSetting();
			appsettings.Scheduler.Enabled = true;
		}
	else if (settings is ServerSettings srvSettings &&
		(!string.IsNullOrEmpty(srvSettings.ServerPassword) || !string.IsNullOrEmpty(srvSettings.ServerPasswordSHA)))
	{
		string pwsha = ResolveServerPasswordHash(srvSettings.ServerPassword, srvSettings.ServerPasswordSHA);
		appsettings.Server ??= new AppSettings.ServerSetting();
		appsettings.Server.Password = pwsha;
		appsettings.Agent ??= new AppSettings.AgentSetting();
		appsettings.Agent.Password = pwsha;
	}

		var path = Path.GetDirectoryName(appsettingsfile);
		if (!Directory.Exists(path)) Directory.CreateDirectory(path);
		File.WriteAllText(appsettingsfile, JsonConvert.SerializeObject(appsettings, Formatting.Indented, new JsonSerializerSettings()
		{
			ContractResolver = new AppSettings.IgnoreAllowedHostsResolver(),
			Converters = new List<JsonConverter>() { new VersionConverter(), new StringEnumConverter() }
		}));
	}

	public void ConfigureCertificateNetFX(CommonSettings settings, XElement configuration)
	{
		// server certificate
		if (!settings.ConfigureCertificateManually)
		{
			if (!string.IsNullOrEmpty(settings.CertificateStoreLocation) &&
				!string.IsNullOrEmpty(settings.CertificateStoreName) &&
				!string.IsNullOrEmpty(settings.CertificateFindType) &&
				!string.IsNullOrEmpty(settings.CertificateFindValue))
			{
				var serviceModel = configuration.Element("system.serviceModel");
				if (serviceModel == null)
				{
					serviceModel = new XElement("system.serviceModel");
					configuration.Add(serviceModel);
				}
				var behaviors = serviceModel.Element("behaviors");
				if (behaviors == null)
				{
					behaviors = new XElement("behaviors");
					serviceModel.Add(behaviors);
				}
				var serviceBehaiors = behaviors.Element("serviceBehaviors");
				if (serviceBehaiors == null)
				{
					serviceBehaiors = new XElement("serviceBehaviors");
					behaviors.Add(serviceBehaiors);
				}
				var behavior = serviceBehaiors.Element("behavior");
				if (behavior == null)
				{
					behavior = new XElement("behavior");
					serviceBehaiors.Add(behavior);
				}
				var serviceCredentials = behavior.Element("serviceCredentials");
				if (serviceCredentials == null)
				{
					serviceCredentials = new XElement("serviceCredentials");
					behavior.Add(serviceCredentials);
				}
				var cert = serviceCredentials.Element("serviceCertificate");
				if (cert != null) cert.Remove();
				cert = new XElement("serviceCertificate", new XAttribute("storeName", settings.CertificateStoreName),
					new XAttribute("storeLocation", settings.CertificateStoreLocation),
					new XAttribute("x509FindType", settings.CertificateFindType),
					new XAttribute("findValue", settings.CertificateFindValue));
				serviceCredentials.Add(cert);
			}
			else throw new PlatformNotSupportedException("Certificate file or Let's Encrypt not supported on Windows.");
		}
	}
	public virtual string GetUninstallLog(ComponentSettings settings) => "";
	public void UnzipFromResource(string resourcePath, string destinationPath, Func<string, string> filter = null)
	{
		Transaction(() =>
		{
			var assembly = GetEntryAssembly();
			var resourceName = assembly.GetManifestResourceNames()
				.FirstOrDefault(res => res.EndsWith(resourcePath, StringComparison.OrdinalIgnoreCase));

			if (resourceName == null) throw new NotSupportedException($"Cannot find {resourcePath} in resources.");

			using (var resource = assembly.GetManifestResourceStream(resourceName))
			{
				UnzipFromStream(resource, destinationPath, filter);
			}
		})
		.WithRollback(() => Directory.Delete(destinationPath));
	}
	public virtual void InstallWinAcme() => Shell.Exec("dotnet tool install win-acme --global");
	public virtual bool IsRunningAsAdmin => true;
	public virtual void RestartAsAdmin() { }

	bool exitCalled = false;
	public virtual void Exit(int errorCode = 0)
	{
		if (!exitCalled)
		{
			exitCalled = true;
			SaveSettings();
			OnExit?.Invoke();
			UI.Exit();
			Environment.Exit(errorCode);
		}
	}
	protected void ParseConnectionString(string connectionString, out global::FuseCP.Core.Data.DbType dbType, out string server, out string user, out string password,
		out bool windowsAuthentication, out bool trustCertificate)
	{
		server = user = password = "";
		windowsAuthentication = false;
		dbType = global::FuseCP.Core.Data.DbType.Unknown;

		var csb = new System.Data.Common.DbConnectionStringBuilder();
		csb.ConnectionString = connectionString;

		string get(string key) => csb.ContainsKey(key) ? csb[key] as string : null;

		string type = get("dbtype");
		Enum.TryParse<global::FuseCP.Core.Data.DbType>(type, out dbType);
		server = get("server");
		user = get("uid") ?? get("user id") ?? get("username") ?? get("user");
		password = get("pwd") ?? get("password");
		var security = get("integrated sceurity");
		windowsAuthentication = security.Equals("true", StringComparison.OrdinalIgnoreCase) ||
			security.Equals("sspi");
		var tc = get("trustservercertificate");
		trustCertificate = tc != null && tc.Equals("true", StringComparison.OrdinalIgnoreCase);
	}
	public abstract bool CheckOSSupported();
	public abstract bool CheckInitSystemSupported();
	public abstract bool CheckIISVersionSupported();
	public abstract bool CheckNetVersionSupported();

	public virtual void WaitForDownloadToComplete()
	{
		Info("Download & Unzip Component...");

		var progressFile = Path.Combine(TempPath, SetupLoader.DownloadProgressFile);
		var nofFilesFile = Path.Combine(TempPath, SetupLoader.NofFilesFile);
		int n = 0;
		var info = new FileInfo(progressFile);
		while (info.Exists)
		{
			while (info.Exists && n < info.Length)
			{
				Log.ProgressOne();
				n++;
			}
			Thread.Sleep(50);
			info = new FileInfo(progressFile);
		}
		while (n++ < 100) Log.ProgressOne();

		if (File.Exists(nofFilesFile))
		{
			var fileTxt = File.ReadAllText(nofFilesFile);
			Installer.Current.Files = int.Parse(fileTxt);
			File.Delete(nofFilesFile);
		}
		Log.WriteLine();
	}
	public virtual ILoadContext LoadContext
	{
		get
		{
			if (OSInfo.IsCore) return Activator.CreateInstance(GetType("FuseCP.UniversalInstaller.LoadContextImplementation, FuseCP.UniversalInstaller.Runtime.NetCore")) as ILoadContext;
			else return Activator.CreateInstance(GetType("FuseCP.UniversalInstaller.LoadContextImplementation, FuseCP.UniversalInstaller.Runtime.NetFX")) as ILoadContext;
		}
	}

	public virtual SecurityUtils SecurityUtils
	{
		get
		{
			if (OSInfo.IsCore) return Activator.CreateInstance(GetType("FuseCP.UniversalInstaller.Runtime.SecurityUtils, FuseCP.UniversalInstaller.Runtime.NetCore")) as SecurityUtils;
			else return Activator.CreateInstance(GetType("FuseCP.UniversalInstaller.Runtime.SecurityUtils, FuseCP.UniversalInstaller.Runtime.NetFX")) as SecurityUtils;
		}
	}

	public virtual WebUtils WebUtils
	{
		get
		{
			if (OSInfo.IsCore) return Activator.CreateInstance(GetType("FuseCP.UniversalInstaller.Runtime.WebUtils, FuseCP.UniversalInstaller.Runtime.NetCore")) as WebUtils;
			else return Activator.CreateInstance(GetType("FuseCP.UniversalInstaller.Runtime.WebUtils, FuseCP.UniversalInstaller.Runtime.NetFX")) as WebUtils;
		}
	}

	// Gets a Type by name. On NET Core it uses the custom AssemblyLoadContext.
	public virtual Type GetType(string name)
	{
		if (OSInfo.IsCore)
		{
			var ctx = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(Assembly.GetExecutingAssembly());
			if (ctx != null && ctx.GetType().Name == "SetupAssemblyLoadContext")
			{
				var defaultCtx = System.Runtime.Loader.AssemblyLoadContext.Default;
				var loadCustom = ctx.GetType().GetMethod("Load", BindingFlags.Instance | BindingFlags.NonPublic);
				var loadDefault = defaultCtx.GetType().GetMethod("Load", BindingFlags.Instance | BindingFlags.NonPublic);
				if (loadCustom == null || loadDefault == null)
					throw new InvalidOperationException($"Cannot resolve '{name}' because assembly loading from the setup load context is unavailable.");
				return Type.GetType(name, asmName =>
					(loadCustom.Invoke(ctx, new object[] { asmName }) ??
						loadDefault.Invoke(defaultCtx, new object[] { asmName })) as Assembly,
					(Func<Assembly, string, bool, Type>)((asm, type, ignoreCase) =>
						asm.GetType(type, true, ignoreCase)));
			}
		}
		return Type.GetType(name);
	}

	static Installer current;
	public static Installer Current
	{
		get
		{
			if (current == null)
			{
				var flavor = OSInfo.OSFlavor;
				switch (flavor)
				{
					// TODO support for Ubuntu variants
					case OSFlavor.Windows: current = new WindowsInstaller(); break;
					case OSFlavor.Mac: current = new MacInstaller(); break;
					case OSFlavor.Debian: current = new DebianInstaller(); break;
					case OSFlavor.Ubuntu: current = new UbuntuInstaller(); break;
					case OSFlavor.Mint: current = new MintInstaller(); break;
					case OSFlavor.Kali: current = new KaliInstaller(); break;
					case OSFlavor.Fedora: current = new FedoraInstaller(); break;
					case OSFlavor.RedHat: current = new RedHatInstaller(); break;
					case OSFlavor.CentOS: current = new CentOSInstaller(); break;
					case OSFlavor.Alma: current = new AlmaInstaller(); break;
					case OSFlavor.Rocky: current = new RockyInstaller(); break;
					case OSFlavor.Oracle: current = new OracleInstaller(); break;
					case OSFlavor.SUSE: current = new SuseInstaller(); break;
					case OSFlavor.Arch: current = new ArchInstaller(); break;
					case OSFlavor.Alpine: current = new AlpineInstaller(); break;
					default:
						var assembly = Assembly.GetExecutingAssembly();
						var type = assembly.GetType($"FuseCP.UniversalInstaller.{flavor}");
						if (type != null) current = Activator.CreateInstance(type) as Installer;
						else throw new PlatformNotSupportedException("This OS is not supported by the installer.");
						break;
				}
				current.Shell.LogCommand += msg => current.Log.WriteInfo($"> {msg}");
			}
			return current;
		}
	}

	public const string SelfUpdateUnavailableMessage = "Automatic installer updates are not available yet. Download the installer from the selected release source.";

	public bool CheckForInstallerUpdate(out ComponentUpdateInfo component)
	{
		component = null;
		throw new NotSupportedException(SelfUpdateUnavailableMessage);
	}

	public bool DownloadInstallerUpdate(ComponentUpdateInfo component)
	{
		throw new NotSupportedException(SelfUpdateUnavailableMessage);
	}
}
