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
using FCP = FuseCP.EnterpriseServer;

namespace FuseCP.Portal
{
    public partial class SmtpServerSettings : FuseCPModuleBase
    {
        private const string SMTP_SERVER = "SmtpServer";
        private const string SMTP_PORT = "SmtpPort";
        private const string SMTP_USERNAME = "SmtpUsername";
        private const string SMTP_PASSWORD = "SmtpPassword";
        private const string SMTP_ENABLE_SSL = "SmtpEnableSsl";
        private const string SMTP_ENABLE_LEGACYSSL = "SmtpEnableLegacySSL";

        protected void Page_Load(object sender, EventArgs e)
        {
            if (!IsPostBack)
            {
                try
                {
                    LoadSettings();
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
                {
                    ShowErrorMessage("SYSTEM_SETTINGS_LOAD", ex);
                }
            }
        }

        private void LoadSettings()
        {
            FCP.SystemSettings settings = ES.Services.System.GetSystemSettings(FCP.SystemSettings.SMTP_SETTINGS);
            if (settings == null)
            {
                return;
            }

            txtSmtpServer.Text = settings[SMTP_SERVER];
            txtSmtpPort.Text = settings[SMTP_PORT];
            txtSmtpUser.Text = settings[SMTP_USERNAME];
            txtSmtpPassword.Text = settings[SMTP_PASSWORD];
            chkEnableSsl.Checked = Utils.ParseBool(settings[SMTP_ENABLE_SSL], false);
            chkEnableLegacySSL.Checked = Utils.ParseBool(settings[SMTP_ENABLE_LEGACYSSL], false);
        }

        protected void btnSaveSMTP_Click(object sender, EventArgs e)
        {
            try
            {
                FCP.SystemSettings settings = new FCP.SystemSettings
                {
                    [SMTP_SERVER] = txtSmtpServer.Text.Trim(),
                    [SMTP_PORT] = txtSmtpPort.Text.Trim(),
                    [SMTP_USERNAME] = txtSmtpUser.Text.Trim(),
                    [SMTP_PASSWORD] = txtSmtpPassword.Text,
                    [SMTP_ENABLE_SSL] = chkEnableSsl.Checked.ToString(),
                    [SMTP_ENABLE_LEGACYSSL] = chkEnableLegacySSL.Checked.ToString()
                };

                int result = ES.Services.System.SetSystemSettings(FCP.SystemSettings.SMTP_SETTINGS, settings);
                if (result < 0)
                {
                    ShowResultMessage(result);
                    return;
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
            {
                ShowErrorMessage("SYSTEM_SETTINGS_SAVE", ex);
                return;
            }

            ShowSuccessMessage("SYSTEM_SETTINGS_SAVE");
        }
    }
}
