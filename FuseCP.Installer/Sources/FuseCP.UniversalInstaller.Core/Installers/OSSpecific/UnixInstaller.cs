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

using FuseCP.Providers.OS;
using System;
using System.Collections.Generic;
using System.Text;
using System.Reflection;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Newtonsoft.Json.Converters;
using FuseCP.EnterpriseServer;
using AspNetCoreSharedServer;

namespace FuseCP.UniversalInstaller;

public abstract class UnixInstaller : Installer
{
	public override string InstallExeRootPath { get => base.InstallExeRootPath ?? $"{UnixAppRootPath}/{FuseCP.ToLower()}"; set => base.InstallExeRootPath = value; }
	public override string InstallWebRootPath { get => base.InstallWebRootPath ?? $"/var/www/{FuseCP.ToLower()}"; set => base.InstallWebRootPath = value; }
	public override string WebsiteLogsPath => $"/var/log/{FuseCP.ToLower()}";
	public override string UnixServerServiceId => "fusecp-server";
	public override string UnixEnterpriseServerServiceId => "fusecp-enterpriseserver";
	public override string UnixPortalServiceId => "fusecp-portal";
	public override string FuseCPGroup => FuseCP.ToLower();
	public override string FuseCPUnixGroup => FuseCPGroup;
	public UnixInstaller() : base() { }
	bool installedAspNetCoreSharedServer = false;
	private bool _enterpriseWasRunningForUpdate;
	private bool _signerWasRunningForUpdate;
	protected virtual bool IsLinuxSystemd => IsLinux && IsSystemd;
	protected virtual void ValidateLinuxSignerInstallation() =>
		ValidateLinuxSignerAssets();

	private void ValidateLinuxSignerAssets()
	{
		LinuxEnterpriseCertificateSignerService.ValidateInstallation();
		LinuxEnterpriseCertificateSignerService.ValidateRecoveryInstallation();
	}

	[SupportedOSPlatform("linux")]
	private sealed class PreparedSignerRelease : IDisposable
	{
		private readonly LinuxEnterpriseCertificateSignerRuntime.DownloadedFullPackage package;
		public string SignerStage { get; set; }
		public string RecoveryStage { get; set; }
		public string Sha256 => package.Sha256;
		public string Archive => package.Archive;

		public PreparedSignerRelease(LinuxEnterpriseCertificateSignerRuntime.DownloadedFullPackage package,
			string signerStage, string recoveryStage)
		{
			this.package = package;
			SignerStage = signerStage;
			RecoveryStage = recoveryStage;
		}

		public void Dispose()
		{
			if (!OperatingSystem.IsLinux())
				throw new PlatformNotSupportedException("Linux signer package staging requires Linux.");
			if (SignerStage != null && Directory.Exists(SignerStage))
				LinuxEnterpriseCertificateSignerRuntime.DiscardStage(SignerStage);
			if (RecoveryStage != null && Directory.Exists(RecoveryStage))
				LinuxEnterpriseCertificateSignerRuntime.DiscardStage(
					RecoveryStage, LinuxEnterpriseCertificateSignerRuntime.RecoveryRuntimeRoot);
			package.Dispose();
		}
	}

	private ComponentInfo GetLinuxSignerPackageComponent()
	{
		var selected = Settings.Installer.Component;
		if (selected == null)
			throw new InvalidOperationException("The selected release component is unavailable for Linux signer runtime installation.");
		if (string.Equals(selected.ComponentCode, "portal-embedded", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(selected.ComponentCode, "enterprise server", StringComparison.OrdinalIgnoreCase))
			return selected;
		return Settings.Installer.InstalledComponents.FirstOrDefault(component =>
			string.Equals(component.ComponentCode, "enterprise server", StringComparison.OrdinalIgnoreCase))
			?? throw new InvalidOperationException("A selected Enterprise release is required to install the Linux signer runtime.");
	}

	private static string GetLinuxSignerPackagePrefix(ComponentInfo component) =>
		string.Equals(component.ComponentCode, "portal-embedded", StringComparison.OrdinalIgnoreCase)
			? "EmbeddedEnterprise/bin_dotnet"
			: "bin_dotnet";

	private PreparedSignerRelease DownloadAndStageSignerRelease(ComponentInfo component)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("Linux signer package staging requires Linux.");
		var package = LinuxEnterpriseCertificateSignerRuntime.DownloadSelectedFullPackageAsync(
			Releases, component, cancellationToken: Cancel.Token).GetAwaiter().GetResult();
		string signerStage = null;
		string recoveryStage = null;
		try
		{
			signerStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedArchive(
				package.Archive, package.Sha256, GetLinuxSignerPackagePrefix(component));
			recoveryStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedRecoveryArchive(
				package.Archive, package.Sha256, "SignerRecovery",
				LinuxEnterpriseCertificateSignerRuntime.RecoveryRuntimeRoot);
			return new PreparedSignerRelease(package, signerStage, recoveryStage);
		}
		catch
		{
			if (signerStage != null && Directory.Exists(signerStage))
				LinuxEnterpriseCertificateSignerRuntime.DiscardStage(signerStage);
			if (recoveryStage != null && Directory.Exists(recoveryStage))
				LinuxEnterpriseCertificateSignerRuntime.DiscardStage(
					recoveryStage, LinuxEnterpriseCertificateSignerRuntime.RecoveryRuntimeRoot);
			package.Dispose();
			throw;
		}
	}

	private void EnsureLinuxRecoveryRuntime(PreparedSignerRelease release, string dotnet)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The Linux signer recovery runtime requires Linux.");
		bool recoveryRuntimeUpdated = false;
		if (LinuxEnterpriseCertificateSignerRuntime.HasPublishedRecoveryRuntime())
		{
			string current = Path.Combine(LinuxEnterpriseCertificateSignerRuntime.RecoveryRuntimeRoot, "current");
			string currentPackage = LinuxEnterpriseCertificateSignerRuntime.GetVerifiedRecoveryPackageSha256(current);
			if (string.Equals(currentPackage, release.Sha256, StringComparison.OrdinalIgnoreCase))
				LinuxEnterpriseCertificateSignerRuntime.DiscardStage(
					release.RecoveryStage, LinuxEnterpriseCertificateSignerRuntime.RecoveryRuntimeRoot);
			else
			{
				LinuxEnterpriseCertificateSignerRuntime.ReplaceVerifiedRecovery(
					release.RecoveryStage, release.Sha256,
					LinuxEnterpriseCertificateSignerRuntime.RecoveryRuntimeRoot);
				recoveryRuntimeUpdated = true;
			}
		}
		else
		{
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedRecoveryFresh(
				release.RecoveryStage, release.Sha256,
				LinuxEnterpriseCertificateSignerRuntime.RecoveryRuntimeRoot);
		}
		release.RecoveryStage = null;
		LinuxEnterpriseCertificateSignerService.InstallRecovery(
			LinuxEnterpriseCertificateSignerRuntime.CurrentRecoveryAssembly(), dotnet);
		LinuxEnterpriseCertificateSignerService.ReloadSystemd();
		LinuxEnterpriseCertificateSignerService.EnableRecoveryService();
		if (recoveryRuntimeUpdated)
			LinuxEnterpriseCertificateSignerService.RestartRecoveryService();
	}

	protected virtual void EnsureFreshLinuxSignerRuntime()
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		using var lifetime = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLifetime();
		using var release = DownloadAndStageSignerRelease(GetLinuxSignerPackageComponent());
		string dotnet = Shell.Find("dotnet")
			?? throw new FileNotFoundException(".NET 10 runtime was installed but the dotnet executable was not found.");
		if (LinuxEnterpriseCertificateSignerRuntime.HasPublishedRuntime())
		{
			LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(
				Path.Combine(LinuxEnterpriseCertificateSignerRuntime.RuntimeRoot, "current"), release.Sha256);
			LinuxEnterpriseCertificateSignerRuntime.DiscardStage(release.SignerStage);
		}
		else
		{
			LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(release.SignerStage, release.Sha256);
		}
		release.SignerStage = null;
		EnsureLinuxRecoveryRuntime(release, dotnet);
	}

	protected virtual void RunLinuxSignerRuntimeUpgrade(Action installer)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		bool transactionStarted = false;
		var service = new LinuxEnterpriseCertificateSignerService.SystemdSignerControl();
		try
		{
			using (LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLifetime())
			{
				var component = GetLinuxSignerPackageComponent();
				using var release = DownloadAndStageSignerRelease(component);
				string dotnet = Shell.Find("dotnet")
					?? throw new FileNotFoundException(".NET 10 runtime was installed but the dotnet executable was not found.");
				if (!LinuxEnterpriseCertificateSignerRuntime.HasPublishedRuntime())
				{
					LinuxEnterpriseCertificateSignerRuntime.PublishVerifiedFresh(release.SignerStage, release.Sha256);
					release.SignerStage = null;
					release.SignerStage = LinuxEnterpriseCertificateSignerRuntime.StageVerifiedArchive(
						release.Archive, release.Sha256, GetLinuxSignerPackagePrefix(component));
				}
				else
					LinuxEnterpriseCertificateSignerRuntime.VerifyVerifiedRuntime(
						Path.Combine(LinuxEnterpriseCertificateSignerRuntime.RuntimeRoot, "current"));

				EnsureLinuxRecoveryRuntime(release, dotnet);
				InstallLinuxSignerAssets(dotnet);
				bool wasRunning;
				using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease())
				{
					transactionStarted = true;
					// Stop even if initially inactive: a concurrent start may have raced the state probe.
					wasRunning = lease.PrepareAndStopSigner(release.SignerStage, release.Sha256, service);
					release.SignerStage = null;
					installer();
					lease.SwitchToCandidate();
				}
				if (wasRunning)
				{
					service.Start();
					if (!service.IsRunning)
						throw new InvalidOperationException("The signer service did not resume after its runtime upgrade.");
				}
				using var commitLease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease();
				commitLease.Commit();
			}
		}
		catch (Exception updateError)
		{
			if (!transactionStarted)
				throw;
			try
			{
				LinuxEnterpriseCertificateSignerRuntime.RecoverInterruptedUpgrade(service);
			}
			catch (Exception recoveryError)
			{
				throw new AggregateException(
					"The Enterprise operation failed and automatic signer runtime recovery remains pending.",
					updateError, recoveryError);
			}
			throw;
		}
	}

	private static void InstallLinuxSignerAssets(string dotnet)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		LinuxEnterpriseCertificateSignerService.Install(
			LinuxEnterpriseCertificateSignerRuntime.CurrentAssembly(), dotnet,
			recoveryCommand: LinuxEnterpriseCertificateSignerService.RecoveryCommand);
		LinuxEnterpriseCertificateSignerService.ReloadSystemd();
	}

	private static void EnsureLinuxSignerRuntimeForRemoval(
		LinuxEnterpriseCertificateSignerRuntime.UpgradeLease lease)
	{
		if (!OperatingSystem.IsLinux())
			throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
		LinuxEnterpriseCertificateSignerService.ValidateRemoval();
		LinuxEnterpriseCertificateSignerService.ValidateRecoveryRemoval();
		if (lease.GetRecoveryState() != LinuxEnterpriseCertificateSignerRuntime.RecoveryState.Clean)
			throw new InvalidOperationException("Recover the interrupted signer runtime upgrade before removing Enterprise.");
	}

	public virtual void InstallAspNetCoreSharedServer()
	{
		Log.WriteStart("Install AspNetCoreSharedServer");

		const string AspNetCoreSharedServerVersion = "1.3.0";

		if (installedAspNetCoreSharedServer) return;
		installedAspNetCoreSharedServer = true;

        if (!OSInfo.IsMac) Shell.Exec($"dotnet tool install AspNetCoreSharedServer -g --version {AspNetCoreSharedServerVersion}");
        else
        {
            if (!System.IO.Directory.Exists("/var/bin")) System.IO.Directory.CreateDirectory("/var/bin");
            Shell.Exec($"dotnet tool install AspNetCoreSharedServer --tool-path /var/bin --version {AspNetCoreSharedServerVersion}");
        }

        AddUnixGroup("www-data");
		AddUnixUser("www-data", "www-data", Utils.GetRandomString(16));

		var conf = Configuration.Current;
		using (var mutex = new Configuration.NamedMutex())
		{
			conf.Load();
			conf.EnableHttp3 = false;
			conf.User = "www-data";
			conf.IdleTimeout = TimeSpan.FromMinutes(5);
			conf.Recycle = TimeSpan.FromHours(29);
			conf.Group = null;
			conf.Save();
		}

		const string ServiceId = "aspnetcore-shared-server";
		const string Description = "ASP.NET Core Shared Server support for shared hosting of ASP.NET Core applications";
        string Command;
        if (!OSInfo.IsMac) Command = "/root/.dotnet/tools/AspNetCoreSharedServer";
        else Command = "/var/bin/AspNetCoreSharedServer";
        string Directory = Path.GetDirectoryName(Command);

		ServiceDescription service;
		if (IsSystemd)
		{
			service = new SystemdServiceDescription()
			{
				ServiceId = ServiceId,
				Description = Description,
				Executable = Command,
				Directory = Directory,
				DependsOn = new List<string>() { "network-online.target" },
				Environment = new Dictionary<string, string>()
				{
					{ "ASPNETCORE_ENVIRONMENT", "Production" }
				},
				Restart = "on-failure",
				RestartSec = "1s",
				StartLimitBurst = "5",
				StartLimitIntervalSec = "500",
				User = "root",
				Group = "root",
				SyslogIdentifier = ServiceId
			};
		}
		else if (IsOpenRC)
		{
			var rcservice = new OpenRCServiceDescription()
			{
				ServiceId = ServiceId,
				Description = Description,
				Environment = new Dictionary<string, string>()
				{
					{ "ASPNETCORE_ENVIRONMENT", "Production" }
				},
				CommandUser = "root",
				Command = Command,
				CommandBackground = true,
				WorkingDirectory = Directory,
				PidFile = $"/run/{ServiceId}.pid",
				StopTimeout = 30
			};
			if (!OSInfo.IsWSL) rcservice.Need = "net";
			service = rcservice;
		}
		else if (OSInfo.IsMac)
		{
			var log = Path.Combine(WebsiteLogsPath, $"{ServiceId}.log");
			service = new LaunchdServiceDescription()
			{
				Label = ServiceId,
				Executable = Command,
				WorkingDirectory = Directory,
				Environment = new Dictionary<string, string>()
				{
					{ "ASPNETCORE_ENVIRONMENT", "Production" },
					{ "PATH", Environment.GetEnvironmentVariable("PATH") }
				},
				ExitTimeout = 30,
				KeepAlive = true,
				RunAtLoad = true,
				StandardOutPath = log,
				StandardErrorPath = log,
				StartOnMount = true
			};
		}
		else throw new NotSupportedException("Only SystemD, OpenRC and Launchd are supported.");

		InstallService(service);

		Log.WriteEnd("Installed AspNetCoreSharedServer");
	}
	public override void InstallWebsite(string name, string path, CommonSettings settings,
		string group, string dll, string description, string serviceId)
	{
		Info($"Creating Website {name}");

		Log.WriteStart(string.Format("Creating web site \"{0}\" ( Urls: {1} )", name, settings.Urls));

		InstallAspNetCoreSharedServer();

		if (!File.Exists(dll) && !Debugger.IsAttached)
		{
			throw new FileNotFoundException($"The service executable {dll} was not found.");
		}

		var app = new Application()
		{
			Name = serviceId,
			Assembly = dll,
			User = settings.Username ?? "root",
			Group = group,
			Urls = settings.Urls,
			ListenUrls = settings.Urls,
			EnableHttp3 = false,
			Environment = new Dictionary<string, string>() {
				{ "ASPNETCORE_ENVIRONMENT", "Production" }
			},
		};

		var conf = Configuration.Current;
		conf.Add(app);

		Thread.Sleep(1000);

		var error = Configuration.Current.ReadError();
		if (error != null) throw new InvalidOperationException(error);

		InstallLog($"Installed {name} website, listening on the url(s):{NewLine}" +
			$"{string.Join(NewLine, (GetUrls(settings) ?? "").Split(',', ';')
			.Select(url => "  " + url))}");

		OpenFirewall(settings.Urls ?? "");

		Log.WriteEnd($"Created web site \"{name}\"");
	}
    public override void InstallSchedulerService()
    {
		// Backward-compatibility cleanup only: remove old standalone scheduler service if present.
		RemoveSchedulerService();
    }
    public virtual void AddUnixGroup(string group) => Shell.Exec($"groupadd {group}");
	public virtual void AddUnixUser(string user, string group, string password)
	{
		if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password)) return;

		Shell.Exec($"useradd --home /home/{user} --gid {group} -m --shell /bin/false {user}");

		var shell = Shell.ExecAsync($"passwd {user}");
		shell.Input.WriteLine(password);
		shell.Input.WriteLine(password);
		var output = shell.Output().Result;
		Log.WriteLine(output);

		if (user == "www-data")
		{
			if (!Directory.Exists("/var/www/.dotnet"))
			{
				Directory.CreateDirectory("/var/www/.dotnet");
				Shell.Exec($"chown -R {user}:{group} /var/www/.dotnet");
				Shell.Exec($"chmod -R 755 /var/www/.dotnet");
			}
		}

		InstallLog($"Added System User {user}.");
	}
	public override void CreateUser(CommonSettings settings)
	{
		Transaction(() =>
		{
			AddUnixGroup(FuseCPUnixGroup);
			AddUnixUser(settings.Username, FuseCPUnixGroup, settings.Password);
		}).WithRollback(() => RemoveUser(settings.Username));
	}
	public override void CreateEnterpriseServerUser()
	{
		if (!IsLinuxSystemd)
		{
			base.CreateEnterpriseServerUser();
			return;
		}

		var settings = Settings.EnterpriseServer;
		settings.Username = LinuxEnterpriseCertificateSignerService.NormalizeEnterpriseUser(settings.Username);

		bool createdUser = false;
		Transaction(() =>
		{
			createdUser = EnsureLinuxServiceUser(settings.Username);
		}).WithRollback(() =>
		{
			if (createdUser)
				RemoveUser(settings.Username);
		});
	}
	public override void CreateWebPortalUser()
	{
		if (!IsLinuxSystemd)
		{
			base.CreateWebPortalUser();
			return;
		}

		var settings = Settings.WebPortal;
		settings.Username = LinuxPortalSystemdService.NormalizePortalUser(settings.Username);
		bool createdUser = false;
		Transaction(() =>
		{
			createdUser = EnsureLinuxServiceUser(settings.Username);
		}).WithRollback(() =>
		{
			if (createdUser)
				RemoveUser(settings.Username);
		});
	}
	private bool EnsureLinuxServiceUser(string username)
	{
		if (Shell.Exec($"getent group {FuseCPUnixGroup}").ExitCode().Result != 0)
			Shell.Exec($"groupadd --system {FuseCPUnixGroup}");

		bool createdUser = false;
		if (Shell.Exec($"getent passwd {username}").ExitCode().Result != 0)
		{
			Shell.Exec($"useradd --system --no-create-home --gid {FuseCPUnixGroup} --shell /bin/false {username}");
			createdUser = true;
		}

		string uid = Shell.Exec($"id -u {username}").Output().Result.Trim();
		if (!uint.TryParse(uid, out uint parsedUid) || parsedUid == 0)
			throw new InvalidOperationException("FuseCP web services must run as an existing non-root Linux service account.");
		return createdUser;
	}
	public override void RemoveUser(string username) => Shell.Standard.Exec($"userdel {username}");
	public override void RemoveEnterpriseServerUser()
	{
		if (IsLinuxSystemd)
		{
			InstallLog($"Preserved the Enterprise service account {Settings.EnterpriseServer.Username}.");
			return;
		}
		base.RemoveEnterpriseServerUser();
	}
	public override void RemoveWebPortalUser()
	{
		if (IsLinuxSystemd)
		{
			InstallLog($"Preserved the Portal service account {Settings.WebPortal.Username}.");
			return;
		}
		base.RemoveWebPortalUser();
	}
	/*public override void RemoveWebsite(string serviceId, CommonSettings settings)
	{
		var service = ServiceController[serviceId];

		if (service.Info != null)
		{
			service.Stop();
			service.Disable();
			service.Remove();

			InstallLog($"Removed {serviceId} service");

			RemoveFirewallRule(GetUrls(settings));
		}
	}*/
	public override void RemoveWebsite(string serviceId, CommonSettings settings)
	{
		Configuration.Current.Load();
		var app = Configuration.Current.Applications.FirstOrDefault(app => app.Name == serviceId);
		if (app != null)
		{
			Configuration.Current.Remove(app);
			InstallLog($"Removed {serviceId} service");

			RemoveFirewallRule(GetUrls(settings));
		}
	}

	public override void RemoveServerWebsite()
	{
		RemoveWebsite(UnixServerServiceId, Settings.Server);

		//InstallLog($"Removed {UnixServerServiceId} service & website.");
	}

	public override void RemoveEnterpriseServerWebsite()
	{
		if (IsLinuxSystemd)
		{
			if (IsSetupAction)
			{
				if (ServiceUnitExists(UnixEnterpriseServerServiceId))
					RemoveService(UnixEnterpriseServerServiceId);
				RemoveWebsite(UnixEnterpriseServerServiceId, Settings.EnterpriseServer);
				Shell.Exec("systemctl daemon-reload");
				return;
			}
			if (!OperatingSystem.IsLinux())
				throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
			using (LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLifetime())
			using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease())
			{
				EnsureLinuxSignerRuntimeForRemoval(lease);
				StopAndDisableSigner();
				if (File.Exists(LinuxEnterpriseCertificateSignerService.RecoveryUnitPath()))
					LinuxEnterpriseCertificateSignerService.DisableRecoveryService();
				LinuxEnterpriseCertificateSignerService.Remove();
				LinuxEnterpriseCertificateSignerService.RemoveRecovery();
				if (ServiceUnitExists(UnixEnterpriseServerServiceId))
					RemoveService(UnixEnterpriseServerServiceId);
				RemoveWebsite(UnixEnterpriseServerServiceId, Settings.EnterpriseServer);
				LinuxEnterpriseCertificateSignerService.ReloadSystemd();
			}
			return;
		}
		RemoveWebsite(UnixEnterpriseServerServiceId, Settings.EnterpriseServer);

		//InstallLog($"Removed {UnixEnterpriseServerServiceId} service & website.");
	}

	public override void UpdateEnterpriseServer()
	{
		if (IsLinuxSystemd)
		{
			ValidateLinuxSignerInstallation();
			RunLinuxSignerRuntimeUpgrade(() =>
			{
				CreateEnterpriseServerUser();
				base.UpdateEnterpriseServer();
			});
			return;
		}
		base.UpdateEnterpriseServer();
	}

	public override void InstallEnterpriseServer()
	{
		if (IsLinuxSystemd)
		{
			ValidateLinuxSignerInstallation();
			EnsureFreshLinuxSignerRuntime();
		}
		base.InstallEnterpriseServer();
	}
	public override void SetupEnterpriseServer()
	{
		if (IsLinuxSystemd)
		{
			ValidateLinuxSignerInstallation();
			RunLinuxSignerRuntimeUpgrade(() => base.SetupEnterpriseServer());
			return;
		}
		base.SetupEnterpriseServer();
	}

	public override void RemoveWebPortalWebsite()
	{
		if (IsLinuxSystemd)
		{
			if (IsSetupAction)
			{
				if (ServiceUnitExists(UnixPortalServiceId))
					RemoveService(UnixPortalServiceId);
				else
					RemoveWebsite(UnixPortalServiceId, Settings.WebPortal);
				return;
			}
			if (Settings.WebPortal.EmbedEnterpriseServer)
			{
				if (!OperatingSystem.IsLinux())
					throw new PlatformNotSupportedException("The isolated signer runtime requires Linux.");
				using (LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLifetime())
				using (var lease = LinuxEnterpriseCertificateSignerRuntime.AcquireUpgradeLease())
				{
					EnsureLinuxSignerRuntimeForRemoval(lease);
					if (ServiceUnitExists(UnixPortalServiceId))
						RemoveService(UnixPortalServiceId);
					else
						RemoveWebsite(UnixPortalServiceId, Settings.WebPortal);
					StopAndDisableSigner();
					if (File.Exists(LinuxEnterpriseCertificateSignerService.RecoveryUnitPath()))
						LinuxEnterpriseCertificateSignerService.DisableRecoveryService();
					LinuxEnterpriseCertificateSignerService.Remove();
					LinuxEnterpriseCertificateSignerService.RemoveRecovery();
					LinuxEnterpriseCertificateSignerService.ReloadSystemd();
				}
				return;
			}
			if (ServiceUnitExists(UnixPortalServiceId))
				RemoveService(UnixPortalServiceId);
			else
				RemoveWebsite(UnixPortalServiceId, Settings.WebPortal);
			LinuxEnterpriseCertificateSignerService.ReloadSystemd();
			return;
		}
		RemoveWebsite(UnixPortalServiceId, Settings.WebPortal);

		//InstallLog($"Removed {UnixPortalServiceId} service & website.");
	}
	public override void CheckFreshEmbeddedPortalIisResources()
	{
		if (!IsLinuxSystemd)
		{
			base.CheckFreshEmbeddedPortalIisResources();
			return;
		}

		if (ServiceUnitExists(UnixPortalServiceId))
			throw new InvalidOperationException("A Portal systemd service already exists; it will not be overwritten.");
	}
	public override void InstallFreshEmbeddedWebPortal()
	{
		if (IsLinuxSystemd && IsInstallAction)
		{
			ValidateLinuxSignerInstallation();
			EnsureFreshLinuxSignerRuntime();
		}
		base.InstallFreshEmbeddedWebPortal();
	}
	public override void InstallWebPortal()
	{
		if (IsLinuxSystemd && Settings.WebPortal.EmbedEnterpriseServer)
		{
			ValidateLinuxSignerInstallation();
			EnsureFreshLinuxSignerRuntime();
		}
		base.InstallWebPortal();
	}
	public override void UpdateWebPortal()
	{
		if (IsLinuxSystemd && Settings.WebPortal.EmbedEnterpriseServer)
		{
			ValidateLinuxSignerInstallation();
			RunLinuxSignerRuntimeUpgrade(() => base.UpdateWebPortal());
			return;
		}
		base.UpdateWebPortal();
	}
	public override void SetupWebPortal()
	{
		if (IsLinuxSystemd && Settings.WebPortal.EmbedEnterpriseServer)
		{
			ValidateLinuxSignerInstallation();
			RunLinuxSignerRuntimeUpgrade(() => base.SetupWebPortal());
			return;
		}
		base.SetupWebPortal();
	}
	public override void InstallWebPortalPrerequisites()
	{
		if (IsLinuxSystemd)
			InstallNet10Runtime();
		else
			base.InstallWebPortalPrerequisites();
	}
	public override void InstallWebPortalWebsite()
	{
		if (!IsLinuxSystemd)
		{
			base.InstallWebPortalWebsite();
			return;
		}

		CreateWebPortalUser();
		SetWebPortalFilePermissions();
		SetWebPortalFileOwner();
		if (Settings.WebPortal.EmbedEnterpriseServer)
			InstallLinuxEmbeddedEnterpriseSignerAssets();

		var service = CreatePortalService();
		if (ServiceUnitExists(UnixPortalServiceId))
		{
			bool wasRunning = IsServiceRunning(UnixPortalServiceId);
			ServiceController.Install(service);
			if (wasRunning)
				ServiceController[UnixPortalServiceId].Start();
		}
		else
		{
			InstallService(service);
		}
	}
	protected virtual void InstallLinuxEmbeddedEnterpriseSignerAssets()
	{
		string dotnet = Shell.Find("dotnet")
			?? throw new FileNotFoundException(".NET 10 runtime was installed but the dotnet executable was not found.");
		InstallLinuxSignerAssets(dotnet);
	}
	private SystemdServiceDescription CreatePortalService()
	{
		string assembly = Path.GetFullPath(Path.Combine(
			Settings.WebPortal.InstallPath, "bin_dotnet", "FuseCP.WebPortal.dll"));
		if (!File.Exists(assembly) && !Debugger.IsAttached)
			throw new FileNotFoundException($"The Portal service assembly {assembly} was not found.");
		string dotnet = Shell.Find("dotnet")
			?? throw new FileNotFoundException(".NET 10 runtime was installed but the dotnet executable was not found.");
		return LinuxPortalSystemdService.CreateServiceDescription(
			assembly, dotnet, Settings.WebPortal.Username, FuseCPUnixGroup,
			Settings.WebPortal.EmbedEnterpriseServer);
	}
	public override void OpenFirewall(int port)
	{
		if (Shell.Default.Find("ufw") != null)
		{
			Shell.Default.Exec($"ufw allow {port}/tcp");

			//InstallLog($"Opened firewall on port {port}.");
		}
	}

	public override void RemoveFirewallRule(int port)
	{
		if (Shell.Default.Find("ufw") != null)
		{
			Shell.Default.Exec($"ufw delete allow {port}/tcp");

			//InstallLog($"Removed firewall rule for port {port}.");
		}
	}

	public override void ReadServerConfiguration()
	{
		var appsettingsfile = Path.Combine(Settings.Server.InstallPath, "bin_dotnet", "appsettings.json");
		if (File.Exists(appsettingsfile))
		{
			var appsettings = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(appsettingsfile),
				new VersionConverter(), new StringEnumConverter()) ?? new AppSettings();
			Settings.Server.Urls = appsettings.applicationUrls;
			Settings.Server.ServerPasswordSHA = appsettings.Server?.Password ?? "";
			Settings.Server.ServerPassword = "";
			Settings.Server.LetsEncryptCertificateEmail = appsettings.LettuceEncrypt?.EmailAddress;
			Settings.Server.LetsEncryptCertificateDomains = (appsettings.LettuceEncrypt != null && appsettings.LettuceEncrypt.DomainNames != null) ? string.Join(", ", appsettings.LettuceEncrypt.DomainNames) : "";
			Settings.Server.CertificateFile = appsettings.Certificate?.File;
			Settings.Server.CertificatePassword = appsettings.Certificate?.Password;
			Settings.Server.CertificateStoreLocation = appsettings.Certificate?.StoreLocation.ToString();
			Settings.Server.CertificateStoreName = appsettings.Certificate?.StoreName.ToString();
			Settings.Server.CertificateFindType = appsettings.Certificate?.FindType.ToString();
			Settings.Server.CertificateFindValue = appsettings.Certificate?.FindValue;
		}
	}
	//public override void ConfigureEnterpriseServerNetFX() { }
	//public override void ConfigureServerNetFX() { }
	public override void InstallServerPrerequisites()
	{
		InstallNet10Runtime();
	}
	public override void InstallEnterpriseServerPrerequisites()
	{
		if (IsLinuxSystemd)
			InstallNet10Runtime();
		else
			base.InstallEnterpriseServerPrerequisites();
	}

	public override void InstallEnterpriseServerWebsite()
	{
		if (!IsLinuxSystemd)
		{
			base.InstallEnterpriseServerWebsite();
			return;
		}

		CreateEnterpriseServerUser();
		SetEnterpriseServerFilePermissions();
		SetEnterpriseServerFileOwner();
		var service = CreateEnterpriseServerService();
		InstallLinuxSignerAssets(Shell.Find("dotnet")
			?? throw new FileNotFoundException(".NET 10 runtime was installed but the dotnet executable was not found."));
		RemoveWebsite(UnixEnterpriseServerServiceId, Settings.EnterpriseServer);
		InstallService(service);
		if (OperatingSystem.IsLinux())
			LinuxCertificateSignerSetup.OfferProvisioningDuringInstall(
				UnixEnterpriseServerServiceId + ".service");
	}

	public override void DisableEnterpriseServerWebsite()
	{
		if (!IsLinuxSystemd)
		{
			base.DisableEnterpriseServerWebsite();
			return;
		}

		_enterpriseWasRunningForUpdate = IsServiceRunning(UnixEnterpriseServerServiceId);
		_signerWasRunningForUpdate = IsSignerServiceInstalled() &&
			IsServiceRunning(LinuxEnterpriseCertificateSignerService.ServiceId);
		if (_enterpriseWasRunningForUpdate)
			ServiceController[UnixEnterpriseServerServiceId].Stop();
		if (_signerWasRunningForUpdate)
			ServiceController[LinuxEnterpriseCertificateSignerService.ServiceId].Stop();
	}

	public override void EnableEnterpriseServerWebsite()
	{
		if (!IsLinuxSystemd)
		{
			base.EnableEnterpriseServerWebsite();
			return;
		}

		CreateEnterpriseServerUser();
		SetEnterpriseServerFilePermissions();
		SetEnterpriseServerFileOwner();
		var service = CreateEnterpriseServerService();
		string dotnet = Shell.Find("dotnet")
			?? throw new FileNotFoundException(".NET 10 runtime was installed but the dotnet executable was not found.");
		InstallLinuxSignerAssets(dotnet);
		RemoveWebsite(UnixEnterpriseServerServiceId, Settings.EnterpriseServer);

		if (ServiceUnitExists(UnixEnterpriseServerServiceId))
		{
			ServiceController.Install(service);
			if (_enterpriseWasRunningForUpdate)
				ServiceController[UnixEnterpriseServerServiceId].Start();
		}
		else
		{
			InstallService(service);
		}
		if (_signerWasRunningForUpdate)
			ServiceController[LinuxEnterpriseCertificateSignerService.ServiceId].Start();
		_enterpriseWasRunningForUpdate = false;
		_signerWasRunningForUpdate = false;
		if (OperatingSystem.IsLinux())
			LinuxCertificateSignerSetup.OfferProvisioningDuringInstall(
				UnixEnterpriseServerServiceId + ".service");
	}

	private SystemdServiceDescription CreateEnterpriseServerService()
	{
		string assembly = Path.GetFullPath(Path.Combine(
			Settings.EnterpriseServer.InstallPath, "bin_dotnet", "FuseCP.EnterpriseServer.dll"));
		if (!File.Exists(assembly) && !Debugger.IsAttached)
			throw new FileNotFoundException($"The Enterprise service assembly {assembly} was not found.");
		string dotnet = Shell.Find("dotnet")
			?? throw new FileNotFoundException(".NET 10 runtime was installed but the dotnet executable was not found.");
		return LinuxEnterpriseCertificateSignerService.CreateEnterpriseServiceDescription(
			UnixEnterpriseServerServiceId, assembly, dotnet, Settings.EnterpriseServer.Username, FuseCPUnixGroup);
	}

	private bool IsServiceRunning(string serviceId) =>
		ServiceController[serviceId].Info?.Status == OSServiceStatus.Running;

	private bool IsSignerServiceInstalled() =>
		File.Exists(LinuxEnterpriseCertificateSignerService.UnitPath()) ||
		ServiceUnitExists(LinuxEnterpriseCertificateSignerService.ServiceId);

	private static bool ServiceUnitExists(string serviceId)
	{
		string filename = serviceId + ".service";
		return File.Exists(Path.Combine("/etc/systemd/system", filename)) ||
			File.Exists(Path.Combine("/lib/systemd/system", filename)) ||
			File.Exists(Path.Combine("/usr/lib/systemd/system", filename));
	}

	private void StopAndDisableSigner()
	{
		if (!IsSignerServiceInstalled())
			return;
		var service = ServiceController[LinuxEnterpriseCertificateSignerService.ServiceId];
		if (service.Info?.Status == OSServiceStatus.Running)
			service.Stop();
		service.Disable();
	}

	public override Func<string, string> UnzipFilter => Net10Filter;
	public override bool IsRunningAsAdmin
	{
		get
		{
			//var uid = Mono.Posix.Syscall.getuid();
			var euid = Mono.Unix.Native.Syscall.geteuid();
			return euid == 0;
		}
	}
	public override bool CheckOSSupported() => CheckInitSystemSupported();
	public override bool CheckIISVersionSupported() => false;
	public override bool CheckInitSystemSupported() => IsSystemd || IsOpenRC || IsMac;
	public override bool CheckNetVersionSupported() => OSInfo.IsMono || OSInfo.IsCore && int.Parse(Regex.Match(OSInfo.FrameworkDescription, "[0-9]+").Value) >= 8;
	public override void RestartAsAdmin()
	{
		var password = UI.GetRootPassword();
		var assembly = GetEntryAssembly()?.Location;
		string arguments = null;
		arguments = Environment.CommandLine;
		Shell shell = null;
		arguments = string.IsNullOrEmpty(arguments) ? assembly : arguments;
		if (OSInfo.IsMono) shell = Shell.ExecScript($"echo {password} | sudo -S mono --debug {arguments}");
		else if (OSInfo.IsCore) shell = Shell.ExecScript($"echo {password} | sudo -S dotnet {arguments}");
		else throw new NotSupportedException();
		Environment.Exit(shell.ExitCode().Result -1);
	}

	public override void ShowLogFile()
	{
		try
		{
			var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Log.File);
			if (UI.IsGraphical && Shell.Find("gedit") != null) Shell.Standard.Exec($"gedit \"{path}\"");
			else UI.ShowLogFile();
		}
		catch { }
	}
	public override string GetUninstallLog(ComponentSettings settings)
	{
		switch (settings.ComponentCode)
		{
			case Global.Server.ComponentCode:
				return
@"- Remove FuseCP Server website
- Delete FuseCP Server folder.
- Remove firewall rule.";
			case Global.EntServer.ComponentCode:
				return
@"- Remove FuseCP EnterpriseServer website.
- Delete FuseCP EnterpriseServer folder.
- Remove firewall rule.";
			case Global.WebPortal.ComponentCode:
				return
@"- Remove FuseCP WebPortal website.
- Delete FuseCP WebPortal folder.
- Remove firewall rule.";
			case Global.WebDavPortal.ComponentCode:
				return
@"- Remove FuseCP EnterpriseServer website.
- Delete FuseCP EnterpriseServer folder.
- Remove firewall rule.";
			case Global.StandaloneServer.ComponentCode:
				return
@"- Remove FuseCP WebPortal website.
- Delete FuseCP WebPortal, EnterpriseServer & Server folder.
- Remove firewall rule.";
			default: throw new NotSupportedException();
		}
	}

	public override void CreateWebDavPortalUser() { }
	public override void RemoveWebDavPortalUser() { }
	public override void InstallWebDavPortalWebsite() { }
	public override void RemoveWebDavPortalWebsite() { }
	public override void RemoveWebPortalFolder() { }
	public override string[] UserIsMemeberOf(CommonSettings settings)
	{
		return new string[] { FuseCPUnixGroup };
	}
}
