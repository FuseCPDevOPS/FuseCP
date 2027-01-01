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
using System.Data;
using System.Configuration;
using System.Collections;
using System.Linq;
using System.Web;
using System.Web.Security;
using System.Web.UI;
using System.Web.UI.WebControls;
using System.Web.UI.WebControls.WebParts;
using System.Web.UI.HtmlControls;

using FuseCP.Core;
using FuseCP.Providers.Common;
using FuseCP.Providers.OS;
using FuseCP.Web.Clients;

namespace FuseCP.Portal
{
    public partial class ServersAddServer : FuseCPModuleBase
    {
        protected void Page_Load(object sender, EventArgs e)
        {
            if (!IsPostBack || ddlSystemProvider.Items.Count == 0)
                BindSystemProviders();

            btnAdd.Attributes["data-server-url-id"] = txtUrl.ClientID;
            btnAdd.Attributes["data-http-warning"] = GetLocalizedString("HttpConnectionWarning.Text");
        }

        private void BindSystemProviders()
        {
            ResourceGroupInfo group = ES.Services.Servers.GetResourceGroups()
                .Single(x => x.GroupName == ResourceGroups.Os);
            ddlSystemProvider.DataSource = ES.Services.Servers.GetProvidersByGroupId(group.GroupId);
            ddlSystemProvider.DataTextField = "DisplayName";
            ddlSystemProvider.DataValueField = "ProviderId";
            ddlSystemProvider.DataBind();
            ddlSystemProvider.Items.Insert(0, new ListItem(GetLocalizedString("SelectSystemProvider.Text"), ""));
        }

        protected void btnApplyToken_Click(object sender, EventArgs e)
        {
            // Decode the pasted server join token and prefill the form; adding the server still
            // requires the connection password, provider selection, and the normal Add Server flow.
            if (ServerJoinToken.TryDecode(txtJoinToken.Text, out ServerJoinTokenData tokenData, out string decodeError))
            {
                txtName.Text = tokenData.Name;
                txtUrl.Text = tokenData.Url;
                txtCertificateFingerprint.Text = tokenData.CertificateFingerprint ?? string.Empty;
                ApplyDetectedOperatingSystem(tokenData.Os);
                pnlJoinTokenApplied.Visible = true;
            }
            else
            {
                // The diagnostic never echoes token contents; log it for operators, show a generic error.
                System.Diagnostics.Trace.TraceWarning("Server join token rejected: {0}", decodeError);
                lblDetectedOs.Visible = false;
                pnlJoinTokenApplied.Visible = false;
                ShowErrorMessage("SERVER_INVALID_JOIN_TOKEN");
            }
        }

        /// <summary>
        /// Shows the token-carried detected OS as a selection hint and preselects the bound system
        /// provider when exactly one dropdown entry matches the detected name case-insensitively.
        /// Distribution strings (e.g. "Ubuntu 24.04 LTS") never equal seeded provider display names,
        /// so non-Windows detections additionally fall back to a uniquely-named Unix/Linux provider -
        /// anything ambiguous leaves the manual choice untouched.
        /// </summary>
        private void ApplyDetectedOperatingSystem(string operatingSystem)
        {
            if (string.IsNullOrEmpty(operatingSystem))
            {
                lblDetectedOs.Visible = false;
                return;
            }

            lblDetectedOs.Text = GetLocalizedString("locDetectedOsPrefix.Text") + operatingSystem;
            lblDetectedOs.Visible = true;

            var matches = new System.Collections.Generic.List<int>();
            for (int i = 0; i < ddlSystemProvider.Items.Count; i++)
            {
                ListItem item = ddlSystemProvider.Items[i];
                if (string.IsNullOrEmpty(item.Value))
                    continue;
                if (string.Equals(item.Text != null ? item.Text.Trim() : null, operatingSystem, StringComparison.OrdinalIgnoreCase))
                    matches.Add(i);
            }
            if (matches.Count == 0 && !operatingSystem.Contains("Windows", StringComparison.OrdinalIgnoreCase))
            {
                // Deb/rpm-installed agents run under the single seeded Unix system provider; route
                // any non-Windows detection there instead of leaving the required dropdown unset.
                for (int i = 0; i < ddlSystemProvider.Items.Count; i++)
                {
                    ListItem item = ddlSystemProvider.Items[i];
                    string text = item.Text != null ? item.Text.Trim() : null;
                    if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(item.Value))
                        continue;
                    if (text.StartsWith("Unix", StringComparison.OrdinalIgnoreCase) ||
                        text.StartsWith("Linux", StringComparison.OrdinalIgnoreCase))
                        matches.Add(i);
                }
            }
            if (matches.Count == 1)
                ddlSystemProvider.SelectedIndex = matches[0];
        }

        protected void btnAdd_Click(object sender, EventArgs e)
        {
            // add server
            if (!Page.IsValid)
                return;

            string postedProvider = Request.Form[ddlSystemProvider.UniqueID];
            if (!int.TryParse(postedProvider, out int providerId))
            {
                ShowErrorMessage("SERVER_ADD_SERVICE");
                return;
            }

            ServerInfo server = new ServerInfo();
            server.ServerName = txtName.Text.Trim();
            server.ServerUrl = txtUrl.Text.Trim();
            server.Password = serverPassword.Password;
            server.CertificateFingerprint = txtCertificateFingerprint.Text.Trim();
            server.Comments = "";
            server.VirtualServer = false;

            if (cbEnrollCertificate.Checked &&
                (string.IsNullOrWhiteSpace(server.CertificateFingerprint) ||
                 !Uri.TryCreate(server.ServerUrl, UriKind.Absolute, out Uri serverUri) ||
                 !string.Equals(serverUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            {
                ShowErrorMessage("SERVER_CERTIFICATE_ISSUE",
                    new InvalidOperationException("Certificate enrollment requires an HTTPS URL and the initial certificate fingerprint."));
                return;
            }

            int serverId = 0;
            string errorMessageKey = "SERVER_ADD_SERVER";
            try
            {
                ResourceGroupInfo group = ES.Services.Servers.GetResourceGroups()
                    .Single(x => x.GroupName == ResourceGroups.Os);
                ProviderInfo provider = ES.Services.Servers.GetProvidersByGroupId(group.GroupId)
                    .SingleOrDefault(x => x.ProviderId == providerId);
                if (provider == null)
                    throw new InvalidOperationException("Select a valid System provider.");

                // add a server
                serverId = ES.Services.Servers.AddServer(server, false);

                if (serverId < 0)
                {
                    ShowResultMessage(serverId);
                    return;
                }
                if (serverId == 0)
                    throw new InvalidOperationException("Enterprise returned an invalid Server ID.");

                errorMessageKey = "SERVER_ADD_SERVICE";
                BoolResult installed = ES.Services.Servers.IsInstalled(serverId, providerId);
                if (installed == null || !installed.IsSuccess)
                    throw new InvalidOperationException("The selected System provider could not be verified on the Server.");
                if (!installed.Value)
                    throw new InvalidOperationException("The selected System provider does not match the Server.");

                int serviceId = ES.Services.Servers.AddService(new ServiceInfo
                {
                    ServerId = serverId,
                    ProviderId = providerId,
                    ServiceName = provider.DisplayName
                });
                if (serviceId <= 0)
                    throw new InvalidOperationException($"Could not register the System provider (result {serviceId}).");

                if (cbAutoDiscovery.Checked)
                {
                    errorMessageKey = "SERVER_DISCOVER_SERVICES";
                    int discoveryResult = ES.Services.Servers.DiscoverAndAddServices(serverId);
                    if (discoveryResult <= 0)
                        throw new InvalidOperationException($"Software discovery failed (result {discoveryResult}).");
                }

                if (cbEnrollCertificate.Checked)
                {
                    errorMessageKey = "SERVER_CERTIFICATE_ISSUE";
                    ServerInfo registeredServer = ES.Services.Servers.GetServerById(serverId);
                    if (registeredServer == null ||
                        (registeredServer.OSPlatform != OSPlatform.Windows && registeredServer.OSPlatform != OSPlatform.Linux))
                        throw new InvalidOperationException("Certificate enrollment currently supports Windows and Linux Servers only.");
                    if (ES.Services.Servers.IssueServerCertificate(serverId) == null)
                        throw new InvalidOperationException("Enterprise did not authorize certificate issuance.");
                    errorMessageKey = "SERVER_CERTIFICATE_ACTIVATE";
                    if (ES.Services.Servers.ActivateServerCertificate(serverId) == null)
                        throw new InvalidOperationException("Enterprise did not authorize certificate activation.");
                }
            }
            catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
            {
                if (serverId > 0)
                {
                    ServersAddServerPanel.Visible = false;
                    pnlRegistrationIncomplete.Visible = true;
                    lnkRegisteredServer.NavigateUrl = EditUrl("ServerID", serverId.ToString(), "edit_server");
                    ShowErrorMessage(errorMessageKey, ex);
                    return;
                }
                if (ex.Message.Contains("Invalid URI"))
                {
                    ShowErrorMessage("SERVER_INVALID_URL");
                    return;
                }
                ShowErrorMessage("SERVER_ADD_SERVER", ex);
                return;
            }

            Response.Redirect(EditUrl("ServerID", serverId.ToString(), "edit_server"));
        }

        protected void btnCancel_Click(object sender, EventArgs e)
        {
            RedirectToBrowsePage();
        }
    }
}
