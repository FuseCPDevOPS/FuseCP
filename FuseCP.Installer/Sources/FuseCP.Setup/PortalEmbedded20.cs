// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Linq;
using FuseCP.UniversalInstaller;

namespace FuseCP.Setup
{
	public class PortalEmbedded200 : Portal
	{
		public override Version MinimalInstallerVersion => new Version("2.0.0");
		public override ComponentInfo Component => Settings.Installer.InstalledComponents
			.FirstOrDefault(component => component.ComponentCode == Global.EmbeddedWebPortal.ComponentCode);

		public override UI.SetupWizard Wizard(object args, bool setup = false)
		{
			if (!ParseArgs(args) || !CheckInstallerVersion()) return null;
			bool linuxSystemd = OperatingSystem.IsLinux() && Installer.Current.IsSystemd;
			if (setup || (!Installer.Current.IsWindows && !linuxSystemd) || Settings.Installer.IsUnattended)
			{
				UI.Current.ShowWarning("Fresh embedded Portal installation supports interactive Windows or systemd Linux installation only.");
				return null;
			}

			if (Installer.Current.IsWindows)
			{
				Installer.Current.SelectIisRuntimeForWizard(Settings.WebPortal, SetupActions.Install);
				if (!Installer.Current.VerifiedNet10IisHost)
				{
					UI.Current.ShowWarning("The fresh embedded Portal package requires a .NET 10 IIS host.");
					return null;
				}
			}
			else
			{
				Settings.WebPortal.RunOnNetCore = true;
				Settings.WebPortal.Username = LinuxPortalSystemdService.NormalizePortalUser(Settings.WebPortal.Username);
			}
			Settings.EnterpriseServer.RunOnNetCore = true;
			var wizard = UI.Current.Wizard
				.Introduction(ComponentSettings)
				.CheckPrerequisites()
				.LicenseAgreement()
				.FreshInstallFolder(Settings.WebPortal)
				.Web(Settings.WebPortal)
				.Certificate(Settings.WebPortal)
				.InsecureHttpWarning(Settings.WebPortal);
			if (!linuxSystemd)
				wizard = wizard.UserAccount(Settings.WebPortal);
			return wizard
				.Database()
				.ServerAdminPassword();
		}

		public Result Install(object args) => InstallOrSetup(args, "Install Portal with embedded Enterprise",
			Installer.Current.InstallFreshEmbeddedWebPortal);

		private Result Unsupported()
		{
			UI.Current.ShowWarning("Setup, update and uninstall are not supported for the fresh embedded Portal test.");
			return Result.Abort;
		}

		public Result Setup(object args) => Unsupported();
		public Result Update(object args) => Unsupported();
		public Result Uninstall(object args) => Unsupported();
	}
}
