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
			if (setup || !Installer.Current.IsWindows || Settings.Installer.IsUnattended)
			{
				UI.Current.ShowWarning("The fresh embedded Portal test supports interactive Windows installation only.");
				return null;
			}

			Installer.Current.SelectIisRuntimeForWizard(Settings.WebPortal, SetupActions.Install);
			if (!Installer.Current.VerifiedNet10IisHost)
			{
				UI.Current.ShowWarning("The fresh embedded Portal package requires a .NET 10 IIS host.");
				return null;
			}
			Settings.EnterpriseServer.RunOnNetCore = true;
			return UI.Current.Wizard
				.Introduction(ComponentSettings)
				.CheckPrerequisites()
				.LicenseAgreement()
				.FreshInstallFolder(Settings.WebPortal)
				.Web(Settings.WebPortal)
				.Certificate(Settings.WebPortal)
				.InsecureHttpWarning(Settings.WebPortal)
				.UserAccount(Settings.WebPortal)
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
