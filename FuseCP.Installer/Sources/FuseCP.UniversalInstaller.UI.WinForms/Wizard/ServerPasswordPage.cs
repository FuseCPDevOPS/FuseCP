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

using System;
using System.ComponentModel;

namespace FuseCP.UniversalInstaller.WinForms
{
	public partial class ServerPasswordPage : BannerWizardPage
	{
		public ServerPasswordPage()
		{
			InitializeComponent();
		}
		public ServerSettings Settings => Installer.Current.Settings.Server;
		protected override void InitializePageInternal()
		{
			base.InitializePageInternal();
			this.Text = "Server Password";
			this.Description = "The installer generates a strong server password automatically and shows it once on the final page.";

			// Manual entry is intentionally unsupported; the only action here is an optional reset.
			chkChangePassword.Checked = false;
		}

		protected internal override void OnBeforeDisplay(EventArgs e)
		{
			base.OnBeforeDisplay(e);

			this.AllowMoveBack = true;
			this.AllowMoveNext = true;
			this.AllowCancel = true;
		}

		protected internal override void OnAfterDisplay(EventArgs e)
		{
			base.OnAfterDisplay(e);
			//unattended setup
			if (Installer.Current.Settings.Installer.IsUnattended && AllowMoveNext)
				Wizard.GoNext();
		}
		protected internal override void OnBeforeMoveNext(CancelEventArgs e)
		{
			if (chkChangePassword.Checked)
			{
				// Machine-generated replacement password; shown once on the finish summary.
				Settings.ServerPassword = Utils.GenerateServerPassword();
				Settings.ServerPasswordSHA = "";
				Settings.UpdateServerPassword = true;
				Settings.ServerPasswordDisplay = Settings.ServerPassword;
			}
			else
			{
				Settings.UpdateServerPassword = false;
			}
			base.OnBeforeMoveNext(e);
		}
	}
}