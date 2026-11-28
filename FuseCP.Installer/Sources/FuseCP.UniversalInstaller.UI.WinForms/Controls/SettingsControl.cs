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
using System.Threading;
using System.Diagnostics;
using System.IO;
using System.Configuration;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Data;
using System.Text;
using System.Windows.Forms;

using FuseCP.UniversalInstaller;

namespace FuseCP.UniversalInstaller.Controls
{
	/// <summary>
	/// Settings control
	/// </summary>
	internal partial class SettingsControl : ResultViewControl
	{
		/// <summary>
		/// Initializes a new instance of the SettingsControl class.
		/// </summary>
		public SettingsControl()
		{
			InitializeComponent();
		}

		/// <summary>
		/// Shows control
		/// </summary>
		/// <param name="context"></param>
		public override void ShowControl(FCPAppContext context)
		{
			base.ShowControl(context);
			if (!IsInitialized)
			{
				AppContext = context;
				LoadSettings();
				IsInitialized = true;
			}
		}

		/// <summary>
		/// Loads application settings
		/// </summary>
		private void LoadSettings()
		{
			var appConfig = Installer.Current.Settings.Installer;
			chkAutoUpdate.Checked = appConfig.CheckForUpdate;
			chkIncludePrereleases.Checked = appConfig.IncludePrereleases;
			chkIncludePrereleases.Enabled = appConfig.ReleaseSource == ReleaseSource.GitHub;
			var hasProxy = appConfig.Proxy != null;
			chkUseHTTPProxy.Checked = hasProxy;
			if (hasProxy)
			{
				txtAddress.Text = appConfig.Proxy.Address;
				txtUserName.Text = appConfig.Proxy.Username;
				txtPassword.Text = appConfig.Proxy.Password;
			} else
			{
				txtAddress.Text = txtUserName.Text = txtPassword.Text = "";
			}
		}

		private void OnUseHTTPProxyCheckedChanged(object sender, EventArgs e)
		{
			txtAddress.Enabled = chkUseHTTPProxy.Checked;
			txtUserName.Enabled = chkUseHTTPProxy.Checked;
			txtPassword.Enabled = chkUseHTTPProxy.Checked;
		}

		/// <summary>
		/// Save application configuration
		/// </summary>
		/// <param name="sender"></param>
		/// <param name="e"></param>
		private void OnUpdateClick(object sender, EventArgs e)
		{
			var settings = Installer.Current.Settings.Installer;
			var previousAutoUpdate = settings.CheckForUpdate;
			var previousIncludePrereleases = settings.IncludePrereleases;
			var previousProxy = settings.Proxy;
			settings.CheckForUpdate = chkAutoUpdate.Checked;
			settings.IncludePrereleases = chkIncludePrereleases.Checked;
			if (!chkUseHTTPProxy.Checked) settings.Proxy = null;
			else
			{
				settings.Proxy = new ProxySettings()
				{
					Address = txtAddress.Text,
					Username = txtUserName.Text,
					Password = txtPassword.Text
				};
			}
			try
			{
				Installer.Current.SaveSettings();
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				settings.CheckForUpdate = previousAutoUpdate;
				settings.IncludePrereleases = previousIncludePrereleases;
				settings.Proxy = previousProxy;
				Log.WriteError("Failed to save application settings", ex);
				AppContext.AppForm.ShowError("Could not save settings. See the installer log for details.");
				return;
			}
			var settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Installer.Current.InstallerSettingsFile);
			AppContext.AppForm.ShowInfo($"Settings saved to {settingsPath}. Select Components and click View Available Components to refresh the list.");
		}

		/// <summary>
		/// Checks for updates
		/// </summary>
		/// <param name="sender"></param>
		/// <param name="e"></param>
		private void OnCheckClick(object sender, EventArgs e)
		{
			AppContext.AppForm.ShowInfo(Installer.SelfUpdateUnavailableMessage);
		}

		/// <summary>
		/// Starts check
		/// </summary>
		private void StartCheck()
		{
			bool startUpdate = CheckForUpdate();
			if (startUpdate)
			{
				AppContext.AppForm.Close();
			}
		}

		/// <summary>
		/// Checks for update
		/// </summary>
		/// <returns></returns>
		private bool CheckForUpdate()
		{
			bool updateAvailable = false;
			ComponentUpdateInfo component;
			try
			{
				updateAvailable = AppContext.AppForm.CheckForUpdate(out component);
				AppContext.AppForm.FinishProgress();
			}
			catch (Exception ex)
			{
				Log.WriteError("Service error", ex);
				AppContext.AppForm.FinishProgress();
				AppContext.AppForm.ShowServerError();
				return false;
			}
			
			string appName = AppContext.AppForm.Text;
			if (updateAvailable)
			{
				string message = string.Format("This version of {0} is out of date.\nWould you like to download the latest version?", appName);
				if (MessageBox.Show(AppContext.AppForm, message, appName, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
				{
					return AppContext.AppForm.StartUpdateProcess(component);
				}
			}
			else
			{
				string message = string.Format("This version of {0} is up to date.", appName);
				Log.WriteInfo(message);
				AppContext.AppForm.ShowInfo(message);
			}
			return false;
		}

		private void OnViewLogClick(object sender, EventArgs e)
		{
			Log.ShowLogFile();
		}
	}
}
