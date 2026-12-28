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

using FuseCP.Core;
using FuseCP.Providers.Common;
using System;
using System.Collections;
using System.Configuration;
using System.Data;
using System.Linq;
using System.Runtime.Remoting.Messaging;
using System.Web;
using System.Web.Security;
using System.Web.UI;
using System.Web.UI.HtmlControls;
using System.Web.UI.WebControls;
using System.Web.UI.WebControls.WebParts;
using System.Threading;
using System.Threading.Tasks;

using FuseCP.Providers.OS;

namespace FuseCP.Portal
{
	public partial class ServersEditServer : FuseCPModuleBase
	{
		private static readonly TimeSpan NonCriticalLoadTimeout = TimeSpan.FromSeconds(8);
		private const string DiagnosticsUnavailableText = "Server unavailable";
		private const string StoredServerUrlViewStateKey = "StoredServerUrl";
		private const string HasStoredCertificatePinViewStateKey = "HasStoredCertificatePin";

		int ServerId;
		Task<ServerInfo> serverInfo = null;
		private readonly object _serverInfoLock = new object();
		async Task<ServerInfo> ServerInfo()
		{
			try
			{
				lock (_serverInfoLock)
				{
					if (serverInfo == null)
					{
						serverInfo = ES.Services.Servers.GetServerByIdAsync(ServerId);
					}
				}
				return await serverInfo;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				throw;

			}
		}

		protected void Page_Init(object sender, EventArgs e)
		{
			Page.Load += PageLoadAsync;
		}
		protected async void PageLoadAsync(object sender, EventArgs e)
		{
			if (!IsPostBack)
			{
				try
				{
					ServerId = PanelRequest.ServerId;
					await Task.WhenAll(BindTools(), BindServer());
					await Task.WhenAll(
						LoadNonCriticalAsync(BindServerMemory, SetMemoryDiagnosticsUnavailable),
						LoadNonCriticalAsync(BindServerVersion, () => SetDiagnosticsText(fcpVersion, DiagnosticsUnavailableText)),
						LoadNonCriticalAsync(BindServerFilepath, () => SetDiagnosticsText(fcpFilepath, DiagnosticsUnavailableText)));
				}
				catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
				{
					ShowErrorMessage("SERVER_GET_SERVER", ex);
					return;
				}

				IPAddressesHeader.IsCollapsed = IsIpAddressesCollapsed;
				try
				{
					await BindServerCertificateEnrollments();
				}
				catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
				{
					ShowErrorMessage("SERVER_CERTIFICATE_GET_ENROLLMENTS", ex);
				}
			}
			else
			{
				UpdateCertificateMigrationVisibility();
			}
		}

		private async Task BindServerCertificateEnrollments()
		{
			ServerInfo server = await ServerInfo();
			if (server == null)
				return;

			bool supportedServer = !server.VirtualServer &&
				(server.OSPlatform == OSPlatform.Windows || server.OSPlatform == OSPlatform.Linux) &&
				FuseCP.Web.Clients.ClientBase.IsHttpsUrl(server.ServerUrl);
			bool hasPin = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(server.CertificateFingerprint) != null;
			btnIssueServerCertificate.Visible = false;
			btnActivateServerCertificate.Visible = false;
			btnInspectServerCertificate.Visible = supportedServer && !hasPin;
			pnlServerCertificateFingerprint.Visible = false;
			btnImportServerCertificateFingerprint.Visible = false;
			lblCertificateEligibility.Text = supportedServer
				? "Certificate actions require a verified HTTPS connection. Issuance retrieves an unexpired certificate on retries; activation is a separate administrator action."
				: "Certificate actions require a non-virtual Windows or Linux Server with an HTTPS URL.";

			var enrollments = await ES.Services.Servers.GetServerCertificateEnrollmentsAsync(ServerId);
			if (enrollments == null)
				throw new InvalidOperationException("The Enterprise Server returned no certificate inventory response.");

			pnlCertificateHistory.Visible = enrollments.Length > 0;
			foreach (ServerCertificateEnrollmentResult enrollment in enrollments)
				enrollment.ActivationStatus = "Not verified";

			bool connectionVerified = false;
			if (supportedServer && hasPin)
			{
				try
				{
					ServerCertificateActivationStatus activationStatus =
						await ES.Services.Servers.GetServerCertificateActivationStatusAsync(ServerId);
					if (activationStatus == null)
						throw new InvalidOperationException("The Enterprise Server returned no certificate activation status.");

					connectionVerified = true;
					string activeFingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(
						activationStatus.CurrentCertificateFingerprint);
					foreach (ServerCertificateEnrollmentResult enrollment in enrollments)
					{
						string enrollmentFingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(
							enrollment.CertificateFingerprint);
						enrollment.ActivationStatus =
							string.Equals(activeFingerprint, enrollmentFingerprint, StringComparison.Ordinal)
								? activationStatus.CanRollback ? "Active Server endpoint (rollback retained)" : "Active Server endpoint"
								: "Not active";
					}
				}
				catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) &&
					!(ex is System.StackOverflowException) &&
					!(ex is System.AccessViolationException))
				{
					foreach (ServerCertificateEnrollmentResult enrollment in enrollments)
						enrollment.ActivationStatus = "Unable to verify";
					lblCertificateActionStatus.CssClass = "alert alert-warning d-block mt-2";
					lblCertificateActionStatus.Text =
						"The Server could not be verified using its stored fingerprint. Inspect the live fingerprint before changing Enterprise trust.";
					ShowErrorMessage("SERVER_CERTIFICATE_STATUS", ex);
				}
			}
			else if (supportedServer)
			{
				lblCertificateActionStatus.CssClass = "alert alert-warning d-block mt-2";
				lblCertificateActionStatus.Text =
					"The Server has no valid stored fingerprint. Inspect the live fingerprint before changing Enterprise trust.";
			}

			btnInspectServerCertificate.Visible = supportedServer && !connectionVerified;
			btnIssueServerCertificate.Visible = supportedServer && connectionVerified;
			btnActivateServerCertificate.Visible = supportedServer && connectionVerified && enrollments.Length > 0;
			rptServerCertificateEnrollments.DataSource = enrollments;
			rptServerCertificateEnrollments.DataBind();
		}

		protected static string GetCertificateBundle(ServerCertificateEnrollmentResult enrollment)
		{
			if (enrollment.Certificate == null || enrollment.Certificate.Length == 0 ||
				enrollment.AuthorityCertificate == null || enrollment.AuthorityCertificate.Length == 0)
				throw new InvalidOperationException("A certificate inventory record is missing public certificate material.");

			return ToCertificatePem(enrollment.Certificate) + Environment.NewLine +
				ToCertificatePem(enrollment.AuthorityCertificate);
		}

		private static string ToCertificatePem(byte[] certificate)
		{
			return "-----BEGIN CERTIFICATE-----" + Environment.NewLine +
				Convert.ToBase64String(certificate, Base64FormattingOptions.InsertLineBreaks) +
				Environment.NewLine + "-----END CERTIFICATE-----";
		}

		private async Task LoadNonCriticalAsync(Func<Task> action, Action onFailure)
		{
			try
			{
				await WithTimeoutAsync(action());
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				onFailure?.Invoke();
			}
		}

		private static async Task WithTimeoutAsync(Task task)
		{
			Task completedTask = await Task.WhenAny(task, Task.Delay(NonCriticalLoadTimeout));
			if (completedTask != task)
				throw new TimeoutException();

			await task;
		}

		private void SetMemoryDiagnosticsUnavailable()
		{
			SetDiagnosticsText(freeMemory, "N/A");
			SetDiagnosticsText(totalMemory, "N/A");
		}

		private static void SetDiagnosticsText(WebControl control, string value)
		{
			if (control is null)
				return;

			switch (control)
			{
				case Label label:
					label.Text = value;
					break;
			}
		}
		//protected void rbUsersCreationMode_SelectedIndexChanged(object sender, EventArgs e)
		//{
		//    if (this.rbUsersCreationMode.SelectedValue == "1")
		//    {
		//        this.trAuthType.Visible = true;
		//    }

		//    else
		//    {
		//        this.trAuthType.Visible = false;
		//    }
		//}
		//protected void ddlAdAuthType_SelectedIndexChanged(object sender, EventArgs e)
		//{
		//    if (this.ddlAdAuthType.SelectedValue == "Secure")
		//    {
		//        this.trAddDomain.Visible = true;
		//        this.trAdUserName.Visible = true;
		//        this.trAdPassword.Visible = true;
		//        this.trAdButton.Visible = true;
		//    }
		//    if (this.ddlAdAuthType.SelectedValue == "Delegation")
		//    {
		//        this.trAddDomain.Visible = true;
		//        this.trAdUserName.Visible = true;
		//        this.trAdPassword.Visible = true;
		//        this.trAdButton.Visible = true;
		//    }
		//    else
		//    {
		//        this.trAddDomain.Visible = false;
		//        this.trAdUserName.Visible = false;
		//        this.trAdPassword.Visible = false;
		//        this.trAdButton.Visible = false;
		//    }
		//}
		private async Task BindTools()
		{
			try
			{
				if (lnkTerminalSessions != null)
					lnkTerminalSessions.NavigateUrl = EditUrl("ServerID", ServerId.ToString(), "edit_termservices");

				if (lnkWindowsServices != null)
					lnkWindowsServices.NavigateUrl = EditUrl("ServerID", ServerId.ToString(), "edit_winservices");
				if (lnkUnixServices != null)
					lnkUnixServices.NavigateUrl = EditUrl("ServerID", ServerId.ToString(), "edit_winservices");
				if (lnkWindowsProcesses != null)
					lnkWindowsProcesses.NavigateUrl = EditUrl("ServerID", ServerId.ToString(), "edit_processes");
				if (lnkEventViewer != null)
					lnkEventViewer.NavigateUrl = EditUrl("ServerID", ServerId.ToString(), "edit_eventviewer");
				if (lnkServerReboot != null)
				{
					lnkServerReboot.NavigateUrl = EditUrl("ServerID", ServerId.ToString(), "edit_reboot");
					lnkServerReboot.Visible = true;
				}

				if (lnkBackup != null)
					lnkBackup.NavigateUrl = EditUrl("ServerID", ServerId.ToString(), "backup");
				if (lnkRestore != null)
					lnkRestore.NavigateUrl = EditUrl("ServerID", ServerId.ToString(), "restore");

				bool hasBackupPage = PortalUtils.PageExists("Backup");
				if (lnkBackup != null) lnkBackup.Visible = hasBackupPage;
				if (lnkRestore != null) lnkRestore.Visible = hasBackupPage;

				var local_serverInfo = await ServerInfo();
				bool isWindows = local_serverInfo.OSPlatform == OSPlatform.Windows;
				if (pnTerminalPanel != null) pnTerminalPanel.Visible = isWindows;
				if (pnWindowsServices != null) pnWindowsServices.Visible = isWindows;
				if (pnUnixServices != null) pnUnixServices.Visible = !isWindows;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				throw;
			}
		}

		private async Task BindServer()
		{
			ServerInfo server = await ServerInfo();

			if (server == null)
			{
				RedirectToBrowsePage();
				return;
			}

			// header
			txtName.Text = PortalAntiXSS.DecodeOld(server.ServerName);
			txtComments.Text = PortalAntiXSS.DecodeOld(server.Comments);


			// connection
			txtUrl.Text = server.ServerUrl;
			ViewState[StoredServerUrlViewStateKey] = server.ServerUrl ?? string.Empty;
			bool hasStoredCertificatePin = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(server.CertificateFingerprint) != null;
			ViewState[HasStoredCertificatePinViewStateKey] = hasStoredCertificatePin;
			pnlCertificateMigration.Attributes["data-stored-url"] = server.ServerUrl ?? string.Empty;
			pnlCertificateMigration.Attributes["data-has-pin"] = hasStoredCertificatePin ? "true" : "false";
			UpdateCertificateMigrationVisibility();

			// AD
			rbUsersCreationMode.SelectedIndex = server.ADEnabled ? 1 : 0;
			Utils.SelectListItem(ddlAdAuthType, server.ADAuthenticationType);
			txtDomainName.Text = server.ADRootDomain;
			txtAdUsername.Text = server.ADUsername;
			txtAdParentDomain.Text = server.ADParentDomain;
			txtAdParentDomainController.Text = server.ADParentDomainController;

			chkUseAdParentDomain.Checked = !string.IsNullOrEmpty(server.ADParentDomain);

			chkUseAdParentDomain_StateChanged(null, null);

			// Preview Domain
			txtPreviewDomain.Text = server.InstantDomainAlias;

			bool hasStoredCredential = !string.IsNullOrWhiteSpace(server.Password);
			string credentialMode = server.PasswordIsSHA256 ? "SHA-256" : "legacy SHA-1";
			lblServerCredentialState.Text = hasStoredCredential
				? $"Stored {credentialMode} credential present"
				: "No stored credential";
			lblServerCredentialState.CssClass = !hasStoredCredential
				? "badge bg-danger"
				: server.PasswordIsSHA256
					? "badge bg-success"
					: "badge bg-warning text-dark";
			lblServerCredentialGuidance.Text = hasStoredCredential
				? "Portal only edits the server URL. Direct GUI and web API password reset is disabled. Rotate the secret on the server host, then reconcile Enterprise with Recover-ServerCredential.ps1."
				: "Portal only edits the server URL. FuseCP does not currently have a stored server credential. Recover on the server host, then reconcile Enterprise with Recover-ServerCredential.ps1.";
		}

		private void UpdateCertificateMigrationVisibility()
		{
			if (pnlCertificateMigration == null || txtUrl == null)
				return;

			string storedUrl = ViewState[StoredServerUrlViewStateKey] as string ?? string.Empty;
			bool hasStoredPin = ViewState[HasStoredCertificatePinViewStateKey] is bool pin && pin;
			string candidateUrl = (txtUrl.Text ?? string.Empty).Trim();
			bool urlChanged = !string.Equals(candidateUrl.TrimEnd('/'), storedUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
			bool candidateHttps = FuseCP.Web.Clients.ClientBase.IsHttpsUrl(candidateUrl);
			bool showInspect = urlChanged && candidateHttps;
			bool showRemove = urlChanged && !candidateHttps && hasStoredPin;

			pnlCertificateMigration.Visible = showInspect || showRemove;
			pnlCandidateFingerprintInspect.Visible = showInspect;
			pnlRemoveCertificatePin.Visible = showRemove;
			if (!showInspect)
			{
				pnlCandidateFingerprint.Visible = false;
				hfCandidateFingerprint.Value = string.Empty;
				chkConfirmCandidateFingerprint.Checked = false;
			}
			if (!showRemove)
				chkRemoveCertificatePin.Checked = false;
		}

		private async Task BindServerVersion()
		{
			fcpVersion.Text = await ES.Services.Servers.GetServerVersionAsync(ServerId);
		}

		private async Task BindServerMemory()
		{
			try
			{
				//Memory memory = await ES.Services.Servers.GetMemoryAsync(ServerId);
                SystemMemoryInfo memory = null;
                // We need to get the ServiceInfo for VPS2012 servers, because only this way allows access to the Remote Hyper-V API.
                // Otherwise, it will return information about the local server.
                ServiceInfo ServiceInfo = (await ES.Services.Servers.GetServicesByServerIdGroupNameAsync(PanelRequest.ServerId, ResourceGroups.VPS2012)).FirstOrDefault();
				memory = ServiceInfo != null
					? await ES.Services.VPS2012.GetSystemMemoryInfoAsync(ServiceInfo.ServiceId) //this is only immportant for Remote Hyper-V
					: await ES.Services.Servers.GetSystemMemoryInfoAsync(PanelRequest.ServerId);

				freeMemory.Text = (memory.FreePhysicalKB / 1024).ToString();
				totalMemory.Text = (memory.TotalVisibleSizeKB / 1024).ToString();
				ramGauge.Total = (int)memory.TotalVisibleSizeKB / 1024;
				ramGauge.Progress = (int)((memory.TotalVisibleSizeKB / 1024) - (memory.FreePhysicalKB / 1024));
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				freeMemory.Text = "N/A";
				totalMemory.Text = "N/A";
			}
		}

		private async Task BindServerFilepath()
		{
			fcpFilepath.Text = await ES.Services.Servers.GetServerFilePathAsync(ServerId);
		}

		private void UpdateServer()
		{
			if (!Page.IsValid)
				return;

			ServerInfo server = new ServerInfo();

			// header
			server.ServerId = PanelRequest.ServerId;
			server.ServerName = txtName.Text;
			server.Comments = txtComments.Text;

			// connection
			server.ServerUrl = txtUrl.Text;

			bool wantsCandidateFingerprint = chkConfirmCandidateFingerprint.Checked &&
				!string.IsNullOrWhiteSpace(hfCandidateFingerprint.Value);
			bool wantsFingerprintRemoval = chkRemoveCertificatePin.Checked;

			// AD
			server.ADEnabled = (rbUsersCreationMode.SelectedIndex == 1);
			server.ADAuthenticationType = ddlAdAuthType.SelectedValue;
			server.ADRootDomain = txtDomainName.Text;
			server.ADUsername = txtAdUsername.Text;
			server.ADParentDomain = txtAdParentDomain.Text;

			// Preview Domain
			server.InstantDomainAlias = txtPreviewDomain.Text;

			try
			{
				if (wantsCandidateFingerprint && wantsFingerprintRemoval)
					throw new InvalidOperationException("Inspect and confirm a certificate fingerprint or remove the stored fingerprint, but not both in the same update.");
				if (wantsCandidateFingerprint && !FuseCP.Web.Clients.ClientBase.IsHttpsUrl(server.ServerUrl))
					throw new ArgumentException("A certificate fingerprint can only be stored with an https:// server URL.", nameof(server.ServerUrl));
				if (wantsFingerprintRemoval && FuseCP.Web.Clients.ClientBase.IsHttpsUrl(server.ServerUrl))
					throw new ArgumentException("A stored certificate fingerprint can only be removed when the server URL does not use https.", nameof(server.ServerUrl));
				if (wantsCandidateFingerprint)
					server.CertificateFingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(hfCandidateFingerprint.Value);
				if (wantsFingerprintRemoval)
					server.ClearCertificateFingerprint = true;

				int result = ES.Services.Servers.UpdateServer(server);
				if (result < 0)
				{
					ShowResultMessage(result);
					return;
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				ShowErrorMessage("SERVER_UPDATE_SERVER", ex);
				return;
			}

			// return to browse page
			RedirectToBrowsePage();
		}

		private void DeleteServer()
		{
			try
			{
				int result = ES.Services.Servers.DeleteServer(PanelRequest.ServerId);
				if (result < 0)
				{
					ShowResultMessage(result);
					return;
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				ShowErrorMessage("SERVER_DELETE_SERVER", ex);
				return;
			}

			RedirectToBrowsePage();
		}

		protected void btnDelete_Click(object sender, EventArgs e)
		{
			DeleteServer();
		}

		protected void btnUpdate_Click(object sender, EventArgs e)
		{
			UpdateServer();
		}

		protected async void btnInspectServerCertificate_Click(object sender, EventArgs e)
		{
			ServerId = PanelRequest.ServerId;
			btnInspectServerCertificate.Enabled = false;
			try
			{
				string fingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(
					await ES.Services.Servers.GetCurrentServerCertificateFingerprintAsync(ServerId));
				if (fingerprint == null)
					throw new UnauthorizedAccessException("The Enterprise Server did not authorize fingerprint inspection.");

				ServerInfo server = await ServerInfo();
				string storedFingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(server?.CertificateFingerprint);
				lblServerCertificateFingerprint.Text = storedFingerprint == null
					? $"Live SHA-256 fingerprint: {fingerprint}. No fingerprint is currently stored."
					: $"Live SHA-256 fingerprint: {fingerprint}. Stored fingerprint: {storedFingerprint}.";
				hfServerCertificateFingerprint.Value = fingerprint;
				chkConfirmServerCertificateFingerprint.Checked = false;
				pnlServerCertificateFingerprint.Visible = true;
				btnImportServerCertificateFingerprint.Visible = true;
				lblCertificateActionStatus.CssClass = "alert alert-warning d-block mt-2";
				lblCertificateActionStatus.Text =
					"Inspection does not change Enterprise trust. Confirm the fingerprint only after verifying that this is the intended Server.";
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) &&
				!(ex is System.StackOverflowException) &&
				!(ex is System.AccessViolationException))
			{
				ShowErrorMessage("SERVER_CERTIFICATE_FINGERPRINT_INSPECT", ex);
			}
			finally
			{
				btnInspectServerCertificate.Enabled = true;
			}
		}

		protected async void btnInspectCandidateFingerprint_Click(object sender, EventArgs e)
		{
			btnInspectCandidateFingerprint.Enabled = false;
			try
			{
				string fingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(
					await ES.Services.Servers.ProbeServerCertificateFingerprintAsync((txtUrl.Text ?? string.Empty).Trim()));
				if (fingerprint == null)
					throw new UnauthorizedAccessException("The Enterprise Server did not authorize fingerprint inspection.");

				ServerInfo server = await ServerInfo();
				string storedFingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(server?.CertificateFingerprint);
				lblCandidateFingerprint.Text = storedFingerprint == null
					? $"Live SHA-256 fingerprint: {fingerprint}. No fingerprint is currently stored."
					: $"Live SHA-256 fingerprint: {fingerprint}. Stored fingerprint: {storedFingerprint}.";
				hfCandidateFingerprint.Value = fingerprint;
				chkConfirmCandidateFingerprint.Checked = false;
				pnlCandidateFingerprint.Visible = true;
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) &&
				!(ex is System.StackOverflowException) &&
				!(ex is System.AccessViolationException))
			{
				ShowErrorMessage("SERVER_CERTIFICATE_FINGERPRINT_PROBE", ex);
			}
			finally
			{
				btnInspectCandidateFingerprint.Enabled = true;
			}
		}

		protected async void btnImportServerCertificateFingerprint_Click(object sender, EventArgs e)
		{
			ServerId = PanelRequest.ServerId;
			btnImportServerCertificateFingerprint.Enabled = false;
			try
			{
				if (!chkConfirmServerCertificateFingerprint.Checked)
					throw new InvalidOperationException("Explicitly confirm that the inspected fingerprint belongs to this Server.");

				string fingerprint = FuseCP.Web.Clients.ClientBase.NormalizeCertificateFingerprint(
					hfServerCertificateFingerprint.Value);
				if (fingerprint == null)
					throw new InvalidOperationException("Inspect the live Server fingerprint again before importing it.");

				int result = await ES.Services.Servers.SetServerCertificateFingerprintAsync(
					ServerId, fingerprint, confirmed: true);
				if (result < 0)
				{
					ShowResultMessage(result);
					return;
				}

				pnlServerCertificateFingerprint.Visible = false;
				hfServerCertificateFingerprint.Value = "";
				chkConfirmServerCertificateFingerprint.Checked = false;
				lblCertificateActionStatus.CssClass = "alert alert-success d-block mt-2";
				lblCertificateActionStatus.Text =
					"The fingerprint was rechecked, the authenticated Server connection succeeded, and Enterprise trust was updated. Certificate issuance remains a separate action.";
				await BindServerCertificateEnrollments();
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) &&
				!(ex is System.StackOverflowException) &&
				!(ex is System.AccessViolationException))
			{
				ShowErrorMessage("SERVER_CERTIFICATE_FINGERPRINT_IMPORT", ex);
			}
			finally
			{
				btnImportServerCertificateFingerprint.Enabled = true;
			}
		}

		protected async void btnIssueServerCertificate_Click(object sender, EventArgs e)
		{
			ServerId = PanelRequest.ServerId;
			btnIssueServerCertificate.Enabled = false;
			try
			{
				ServerInfo server = await ServerInfo();
				if (server == null)
					throw new InvalidOperationException("The Server was not found.");
				if (!string.Equals(txtUrl.Text.Trim(), server.ServerUrl, StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("Save the Server URL before issuing a certificate.");

				ServerCertificateEnrollmentResult result =
					await ES.Services.Servers.IssueServerCertificateAsync(PanelRequest.ServerId);
				if (result == null)
					throw new UnauthorizedAccessException("The Enterprise Server did not authorize certificate issuance.");

				lblCertificateActionStatus.CssClass = result.WasReused
					? "alert alert-info d-block mt-2"
					: "alert alert-success d-block mt-2";
				lblCertificateActionStatus.Text = result.WasReused
					? "Retrieved the existing unexpired certificate. No new certificate was issued."
					: "Certificate issued and recorded. It has not been installed or bound; activation is not verified.";
				await BindServerCertificateEnrollments();
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				ShowErrorMessage("SERVER_CERTIFICATE_ISSUE", ex);
			}
			finally
			{
				btnIssueServerCertificate.Enabled = true;
			}
		}

		protected async void btnActivateServerCertificate_Click(object sender, EventArgs e)
		{
			ServerId = PanelRequest.ServerId;
			btnActivateServerCertificate.Enabled = false;
			try
			{
				ServerInfo server = await ServerInfo();
				if (server == null)
					throw new InvalidOperationException("The Server was not found.");
				if (!string.Equals(txtUrl.Text.Trim(), server.ServerUrl, StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("Save the Server URL before activating a certificate.");

				ServerCertificateActivationResult result =
					await ES.Services.Servers.ActivateServerCertificateAsync(PanelRequest.ServerId);
				if (result == null)
					throw new UnauthorizedAccessException("The Enterprise Server did not authorize certificate activation.");

				lblCertificateActionStatus.CssClass = "alert alert-success d-block mt-2";
				lblCertificateActionStatus.Text =
					"The issued certificate is active on the Server HTTPS endpoint, the endpoint passed verification, and Enterprise now pins its fingerprint.";
				await BindServerCertificateEnrollments();
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) &&
				!(ex is System.StackOverflowException) &&
				!(ex is System.AccessViolationException))
			{
				ShowErrorMessage("SERVER_CERTIFICATE_ACTIVATE", ex);
			}
			finally
			{
				btnActivateServerCertificate.Enabled = true;
			}
		}

		protected void btnCancel_Click(object sender, EventArgs e)
		{
			RedirectToBrowsePage();
		}

		protected void btnDiscoverServices_Click(object sender, EventArgs e)
		{
			try
			{
				int result = ES.Services.Servers.DiscoverAndAddServices(PanelRequest.ServerId);
				if (result < 0)
				{
					ShowResultMessage(result);
					return;
				} else
				{
					ServerServicesControl.BindServices();
				}
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				ShowErrorMessage("SERVER_DISCOVER_SERVICES", ex);
				return;
			}
		}

		protected void btnChangeADPassword_Click(object sender, EventArgs e)
		{
			Page.Validate("ADPassword");
			if (!Page.IsValid)
			{
				return;
			}

			try
			{
				int result = ES.Services.Servers.UpdateServerADPassword(
					 PanelRequest.ServerId, adPassword.Password);
				if (result < 0)
				{
					ShowResultMessage(result);
					return;
				}

				ShowSuccessMessage("SERVER_UPDATE_AD_PSW");
			}
			catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
			{
				ShowErrorMessage("SERVER_UPDATE_AD_PSW", ex);
				return;
			}
		}

		protected bool IsIpAddressesCollapsed
		{
			get
			{
				return PanelRequest.GetBool("IpAddressesCollapsed", true);
			}
		}

		protected void chkUseAdParentDomain_StateChanged(object sender, EventArgs e)
		{
			//divParentDomain.Visible = chkUseAdParentDomain.Checked;
			//trParentDomainController.Visible = chkUseAdParentDomain.Checked;
			lblAdParentDomain.Visible = chkUseAdParentDomain.Checked;
			lblAdParentDomainController.Visible = chkUseAdParentDomain.Checked;
			txtAdParentDomain.Visible = chkUseAdParentDomain.Checked;
			txtAdParentDomainController.Visible = chkUseAdParentDomain.Checked;

			if (!chkUseAdParentDomain.Checked)
			{
				txtAdParentDomain.Text = null;
			}
		}
	}
}
