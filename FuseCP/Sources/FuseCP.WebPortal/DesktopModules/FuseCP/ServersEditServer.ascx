<%@ Control Language="C#" AutoEventWireup="true" CodeBehind="ServersEditServer.ascx.cs" Inherits="FuseCP.Portal.ServersEditServer" %>
<%@ Register Src="ServerVLANsControl.ascx" TagName="ServerVLANsControl" TagPrefix="uc5" %>
<%@ Register Src="ServerServicesControl.ascx" TagName="ServerServicesControl" TagPrefix="uc4" %>
<%@ Register Src="ServerIPAddressesControl.ascx" TagName="ServerIPAddressesControl" TagPrefix="uc2" %>
<%@ Register Src="ServerDnsRecordsControl.ascx" TagName="ServerDnsRecordsControl" TagPrefix="uc3" %>
<%@ Register Src="UserControls/ServerPasswordControl.ascx" TagName="ServerPasswordControl" TagPrefix="uc1" %>
<%@ Register Src="UserControls/Gauge.ascx" TagName="Gauge" TagPrefix="fcp" %>
<%@ Register TagPrefix="fcp" TagName="CollapsiblePanel" Src="UserControls/CollapsiblePanel.ascx" %>
<%@ Register Src="UserControls/EnableAsyncTasksSupport.ascx" TagName="EnableAsyncTasksSupport" TagPrefix="fcp" %>
<%@ Register TagPrefix="fcp" TagName="ProductVersion" Src="SkinControls/ProductVersion.ascx" %>
<%@ Import Namespace="FuseCP.Portal" %>
<%@ Import Namespace="FuseCP.Core" %>

<fcp:EnableAsyncTasksSupport ID="asyncTasks" runat="server" />
<asp:ValidationSummary ID="summary" runat="server" ShowMessageBox="true" ShowSummary="false" ValidationGroup="Server" />

<section>
    <div class="card-body">
        <div class="row">
            <div class="col-md-8">
                <table class="table table-borderless align-middle mb-0">
                    <tr>
                        <td class="Normal">
                            <asp:TextBox ID="txtName" runat="server" CssClass="form-control"></asp:TextBox>
                            <asp:RequiredFieldValidator ID="VirtualServerNameValidator" runat="server" ControlToValidate="txtName"
                                ValidationGroup="Server" meta:resourcekey="ServerNameValidator">
                            </asp:RequiredFieldValidator>
                        </td>
                    </tr>
                    <tr>
                        <td class="Normal">
                            <asp:TextBox ID="txtComments" runat="server" CssClass="form-control"
                                Rows="3" TextMode="MultiLine">
                            </asp:TextBox>
                        </td>
                    </tr>
                </table>
                <fcp:CollapsiblePanel ID="ConnectionHeader" runat="server" IsCollapsed="true"
                    TargetControlID="ConnectionPanel" ResourceKey="ConnectionHeader" Text="Connection Settings"></fcp:CollapsiblePanel>
                <asp:Panel ID="ConnectionPanel" runat="server" Height="0" Style="overflow: hidden;">
                    <table class="table table-borderless align-middle mb-0">
                        <tr>
                            <td class="SubHead" >
                                <asp:Label ID="lblServerUrl" runat="server" meta:resourcekey="lblServerUrl"></asp:Label>
                            </td>
                            <td class="Normal">
                                <asp:TextBox ID="txtUrl" runat="server" CssClass="form-control" onchange="fusecpCertificateMigrationChanged()"></asp:TextBox>
                            </td>
                        </tr>
                        <tr>
                            <td colspan="2">
                                <asp:Panel ID="pnlCertificateMigration" runat="server" Visible="false" CssClass="border rounded p-3">
                                    <div class="fw-bold mb-1">
                                        <asp:Label ID="lblCertificateMigrationTitle" runat="server" meta:resourcekey="lblCertificateMigrationTitle" />
                                    </div>
                                    <asp:Label ID="lblCertificateMigrationHelp" runat="server" CssClass="form-text d-block mb-2" meta:resourcekey="lblCertificateMigrationHelp" />
                                    <asp:Panel ID="pnlCandidateFingerprintInspect" runat="server" Visible="false">
                                        <asp:Button ID="btnInspectCandidateFingerprint" runat="server" CssClass="btn btn-outline-warning"
                                            CausesValidation="false" UseSubmitBehavior="false"
                                            OnClick="btnInspectCandidateFingerprint_Click"
                                            meta:resourcekey="btnInspectCandidateFingerprint" />
                                        <asp:Panel ID="pnlCandidateFingerprint" runat="server" Visible="false" CssClass="border rounded p-3 mt-2">
                                            <asp:HiddenField ID="hfCandidateFingerprint" runat="server" />
                                            <asp:Label ID="lblCandidateFingerprint" runat="server" CssClass="d-block font-monospace mb-2" />
                                            <div class="form-check mb-2">
                                                <asp:CheckBox ID="chkConfirmCandidateFingerprint" runat="server" CssClass="form-check-input" />
                                                <asp:Label ID="lblConfirmCandidateFingerprint" runat="server"
                                                    AssociatedControlID="chkConfirmCandidateFingerprint" CssClass="form-check-label"
                                                    meta:resourcekey="lblConfirmCandidateFingerprint" />
                                            </div>
                                            <div class="form-text">
                                                <asp:Localize runat="server" meta:resourcekey="locCandidatePinSaveHint" Text="The confirmed fingerprint is stored when you press Update; the connection to the new URL is verified with it before the change is saved." />
                                            </div>
                                        </asp:Panel>
                                    </asp:Panel>
                                    <asp:Panel ID="pnlRemoveCertificatePin" runat="server" Visible="false">
                                        <div class="form-check">
                                            <asp:CheckBox ID="chkRemoveCertificatePin" runat="server" CssClass="form-check-input" />
                                            <asp:Label ID="lblRemoveCertificatePin" runat="server"
                                                AssociatedControlID="chkRemoveCertificatePin" CssClass="form-check-label text-danger"
                                                meta:resourcekey="lblRemoveCertificatePin" />
                                        </div>
                                    </asp:Panel>
                                </asp:Panel>
                            </td>
                        </tr>
                        <tr>
                            <td class="SubHead align-top" >
                                <asp:Label ID="lblNewPassword" runat="server" Text="Credential Recovery"></asp:Label>
                            </td>
                            <td class="Normal">
                                <div class="form-text">
                                    Connection Settings only manages the server URL. Reset the credential on the server host with the installer or configuration tool, then reconcile Enterprise with the emergency recovery CLI.
                                </div>
                            </td>
                        </tr>
                    </table>
                    <script type="text/javascript">
                        function fusecpCertificateMigrationChanged() {
                            var root = document.getElementById('<%= pnlCertificateMigration.ClientID %>');
                            if (!root) return;
                            var urlInput = document.getElementById('<%= txtUrl.ClientID %>');
                            var url = ((urlInput && urlInput.value) || '').trim().toLowerCase();
                            var storedUrl = (root.getAttribute('data-stored-url') || '').trim().toLowerCase();
                            var hasPin = root.getAttribute('data-has-pin') === 'true';
                            var changed = url.replace(/\/+$/, '') !== storedUrl.replace(/\/+$/, '');
                            var isHttps = url.indexOf('https:') === 0;
                            var confirmBox = document.getElementById('<%= chkConfirmCandidateFingerprint.ClientID %>');
                            var hiddenFingerprint = document.getElementById('<%= hfCandidateFingerprint.ClientID %>');
                            var resultPanel = document.getElementById('<%= pnlCandidateFingerprint.ClientID %>');
                            if (confirmBox) confirmBox.checked = false;
                            if (hiddenFingerprint) hiddenFingerprint.value = '';
                            if (resultPanel) resultPanel.style.display = 'none';
                            var inspectPanel = document.getElementById('<%= pnlCandidateFingerprintInspect.ClientID %>');
                            var removePanel = document.getElementById('<%= pnlRemoveCertificatePin.ClientID %>');
                            var showInspect = changed && isHttps;
                            var showRemove = changed && !isHttps && hasPin;
                            if (inspectPanel) inspectPanel.style.display = showInspect ? '' : 'none';
                            if (removePanel) removePanel.style.display = showRemove ? '' : 'none';
                            root.style.display = (showInspect || showRemove) ? '' : 'none';
                        }
                    </script>
                </asp:Panel>
                <fcp:CollapsiblePanel ID="ServerCertificateHeader" runat="server" IsCollapsed="true"
                    TargetControlID="ServerCertificatePanel" ResourceKey="ServerCertificateHeader" Text="Server TLS Certificates"></fcp:CollapsiblePanel>
                <asp:Panel ID="ServerCertificatePanel" runat="server" Height="0" Style="overflow: hidden;">
                    <div class="p-3">
                        <asp:Label ID="lblCertificateSafetyNote" runat="server" CssClass="alert alert-warning d-block"
                            meta:resourcekey="lblCertificateSafetyNote" />
                        <asp:Label ID="lblCertificateEligibility" runat="server" CssClass="form-text d-block mb-2" />
                        <asp:Button ID="btnInspectServerCertificate" runat="server" CssClass="btn btn-outline-warning"
                            CausesValidation="false" UseSubmitBehavior="false" Visible="false"
                            OnClick="btnInspectServerCertificate_Click"
                            meta:resourcekey="btnInspectServerCertificate" />
                        <asp:Panel ID="pnlServerCertificateFingerprint" runat="server" Visible="false" CssClass="border rounded p-3 mt-2">
                            <asp:HiddenField ID="hfServerCertificateFingerprint" runat="server" />
                            <asp:Label ID="lblServerCertificateFingerprint" runat="server" CssClass="d-block font-monospace mb-2" />
                            <div class="form-check mb-2">
                                <asp:CheckBox ID="chkConfirmServerCertificateFingerprint" runat="server" CssClass="form-check-input" />
                                <asp:Label ID="lblConfirmServerCertificateFingerprint" runat="server"
                                    AssociatedControlID="chkConfirmServerCertificateFingerprint" CssClass="form-check-label"
                                    meta:resourcekey="lblConfirmServerCertificateFingerprint" />
                            </div>
                            <asp:Button ID="btnImportServerCertificateFingerprint" runat="server" CssClass="btn btn-warning"
                                CausesValidation="false" UseSubmitBehavior="false" Visible="false"
                                OnClick="btnImportServerCertificateFingerprint_Click"
                                OnClientClick="if (!confirm('Use this fingerprint for the Server TLS connection? A certificate will be issued only after this trust change succeeds.')) return false;"
                                meta:resourcekey="btnImportServerCertificateFingerprint" />
                        </asp:Panel>
                        <asp:Button ID="btnIssueServerCertificate" runat="server" CssClass="btn btn-primary"
                            CausesValidation="false" UseSubmitBehavior="false"
                            OnClick="btnIssueServerCertificate_Click"
                            OnClientClick="if (!confirm('Issue or retrieve the Server TLS certificate? This will not install it or change the TLS binding.')) return false;"
                            meta:resourcekey="btnIssueServerCertificate" />
                        <asp:Button ID="btnActivateServerCertificate" runat="server" CssClass="btn btn-success ms-2"
                            CausesValidation="false" UseSubmitBehavior="false"
                            OnClick="btnActivateServerCertificate_Click"
                            OnClientClick="if (!confirm('Activate the latest issued certificate on the live Server TLS endpoint? The previous certificate will be restored if verification fails.')) return false;"
                            meta:resourcekey="btnActivateServerCertificate" />
                        <asp:Label ID="lblCertificateActionStatus" runat="server" CssClass="d-block mt-2" />
                        <asp:Panel ID="pnlCertificateHistory" runat="server" Visible="false" CssClass="mt-3">
                            <h6>Certificate issuance history</h6>
                            <div class="table-responsive">
                                <table class="table table-sm align-middle">
                                    <thead>
                                        <tr>
                                            <th>Issued (UTC)</th>
                                            <th>Server URL</th>
                                            <th>SHA-256 fingerprint</th>
                                            <th>Expires (UTC)</th>
                                            <th>Activation</th>
                                            <th>Certificate</th>
                                        </tr>
                                    </thead>
                                    <tbody>
                                        <asp:Repeater ID="rptServerCertificateEnrollments" runat="server">
                                            <ItemTemplate>
                                                <tr>
                                                    <td><%#: Eval("IssuedUtc", "{0:yyyy-MM-dd HH:mm:ss}") %></td>
                                                    <td><%#: Eval("ServerUrl") %></td>
                                                    <td class="font-monospace"><%#: Eval("CertificateFingerprint") %></td>
                                                    <td><%#: Eval("NotAfterUtc", "{0:yyyy-MM-dd HH:mm:ss}") %></td>
                                                    <td><%#: Eval("ActivationStatus") %></td>
                                                    <td>
                                                        <details>
                                                            <summary class="btn btn-outline-primary btn-sm"><asp:Localize runat="server" meta:resourcekey="locViewCertificate" Text="View certificate" /></summary>
                                                            <label class="form-label mt-2">
                                                                <asp:Localize runat="server" meta:resourcekey="locCertificateBundle" Text="Public certificate bundle (leaf followed by CA)" />
                                                                <textarea readonly="readonly" rows="10" class="form-control font-monospace"><%#: GetCertificateBundle((ServerCertificateEnrollmentResult)Container.DataItem) %></textarea>
                                                            </label>
                                                        </details>
                                                    </td>
                                                </tr>
                                            </ItemTemplate>
                                        </asp:Repeater>
                                    </tbody>
                                </table>
                            </div>
                        </asp:Panel>
                    </div>
                </asp:Panel>
                <fcp:CollapsiblePanel ID="ADHeader" runat="server" IsCollapsed="true"
                    TargetControlID="ADPanel" ResourceKey="ADHeader" Text="Active Directory Settings"></fcp:CollapsiblePanel>
                <asp:Panel ID="ADPanel" runat="server" Height="0" Style="overflow: hidden;">
                    <table class="table table-borderless align-middle mb-0">
                        <tr>
                            <td class="SubHead align-top">
                                <asp:Label ID="lblSecurityMode" runat="server" meta:resourcekey="lblSecurityMode"></asp:Label>
                            </td>
                            <td class="Normal align-top">
                                <asp:RadioButtonList ID="rbUsersCreationMode" runat="server" AutoPostBack="True" resourcekey="rbUsersCreationMode" CssClass="Normal" onchange="AccountChange();">
                                    <asp:ListItem Value="0">LocalAccounts</asp:ListItem>
                                    <asp:ListItem Value="1">ADAccounts</asp:ListItem>
                                </asp:RadioButtonList>
                            </td>
                        </tr>
                        <tr id="trAuthType" runat="server">
                            <td class="SubHead">
                                <asp:Label ID="lblAuthType" runat="server" meta:resourcekey="lblAuthType"></asp:Label>
                            </td>
                            <td class="Normal">
                                <asp:DropDownList ID="ddlAdAuthType" runat="server" AutoPostBack="True" meta:resourcekey="ddlAdAuthType" CssClass="form-control">
                                    <asp:ListItem Value="None">None</asp:ListItem>
                                    <asp:ListItem Value="Secure">Secure</asp:ListItem>
                                    <asp:ListItem Value="Delegation">Delegation</asp:ListItem>
                                    <asp:ListItem Value="Anonymous">Anonymous</asp:ListItem>

                                </asp:DropDownList>
                            </td>
                        </tr>

                        <tr id="trUseAdParentDomain" runat="server">
                            <td class="SubHead">
                                <asp:Label ID="lblAdUseParentDomain" runat="server" meta:resourcekey="lblAdUseParentDomain"></asp:Label>
                            </td>
                            <td class="Normal">
                                <asp:CheckBox ID="chkUseAdParentDomain" runat="server" AutoPostBack="true" OnCheckedChanged="chkUseAdParentDomain_StateChanged" />
                            </td>
                        </tr>

                        <tr id="trParentDomain" runat="server">
                            <td class="SubHead">
                                <asp:Label ID="lblAdParentDomain" runat="server" meta:resourcekey="lblAdParentDomain"></asp:Label>
                            </td>
                            <td class="Normal">
                                <asp:TextBox ID="txtAdParentDomain" runat="server" CssClass="form-control"></asp:TextBox>
                            </td>
                        </tr>

                        <tr id="trParentDomainController" runat="server">
                            <td class="SubHead">
                                <asp:Label ID="lblAdParentDomainController" runat="server" meta:resourcekey="lblAdParentDomainController"></asp:Label>
                            </td>
                            <td class="Normal">
                                <asp:TextBox ID="txtAdParentDomainController" runat="server" CssClass="form-control"></asp:TextBox>
                            </td>
                        </tr>

                        <tr id="trAddDomain" runat="server">
                            <td class="SubHead">
                                <asp:Label ID="lblAdDomain" runat="server" meta:resourcekey="lblAdDomain"></asp:Label>
                            </td>
                            <td class="Normal">
                                <asp:TextBox ID="txtDomainName" runat="server" CssClass="form-control"></asp:TextBox>
                            </td>
                        </tr>
                        <tr id="trAdUserName" runat="server">
                            <td class="SubHead">
                                <asp:Label ID="lblAdUsername" runat="server" meta:resourcekey="lblAdUsername"></asp:Label>
                            </td>
                            <td class="Normal">
                                <asp:TextBox ID="txtAdUsername" runat="server" CssClass="form-control"></asp:TextBox>
                            </td>
                        </tr>
                        <tr id="trAdPassword" runat="server">
                            <td class="SubHead align-top">
                                <asp:Label ID="lblAdPassword" runat="server" meta:resourcekey="lblAdPassword"></asp:Label>
                            </td>
                            <td class="Normal">
                                <uc1:ServerPasswordControl ID="adPassword" runat="server"
                                    ValidationEnabled="false" ValidationGroup="ADPassword" onkeyup="change(this,'btnChangeADPassword');"></uc1:ServerPasswordControl>
                            </td>
                        </tr>
                        <tr id="trAdButton" runat="server">
                            <td class="Normal"></td>
                            <td class="Normal">
                                <asp:Button ID="btnChangeADPassword" meta:resourcekey="btnChangeADPassword" runat="server" CssClass="btn btn-primary" CausesValidation="false" UseSubmitBehavior="false" OnClick="btnChangeADPassword_Click" ValidationGroup="ADPassword" />
                            </td>
                        </tr>
                    </table>
                </asp:Panel>
                <fcp:CollapsiblePanel ID="PreviewDomainHeader" runat="server" IsCollapsed="true"
                    TargetControlID="PreviewDomainPanel" ResourceKey="PreviewDomainHeader" Text="Preview Domain"></fcp:CollapsiblePanel>
                <asp:Panel ID="PreviewDomainPanel" runat="server" Height="0" Style="overflow: hidden;">
                    <table class="table table-borderless align-middle mb-0">
                        <tr>
                            <td class="Normal">
                                <div class="d-flex flex-wrap gap-2 align-items-center">
                                    customerdomain.com.&nbsp;<asp:TextBox ID="txtPreviewDomain" runat="server" CssClass="form-control" CausesValidation="true"></asp:TextBox>
                                    <asp:RegularExpressionValidator ID="DomainFormatValidator" ValidationGroup="Server" runat="server" meta:resourcekey="DomainFormatValidator"
                                        ControlToValidate="txtPreviewDomain" Display="Dynamic" SetFocusOnError="true"
                                        ValidationExpression="^([a-zA-Z0-9]([a-zA-Z0-9\-]{0,61}[a-zA-Z0-9])?\.){1,10}[a-zA-Z]{2,15}$">
                                    </asp:RegularExpressionValidator>
                                </div>
                            </td>
                        </tr>
                    </table>
                </asp:Panel>
                <fcp:CollapsiblePanel ID="IPAddressesHeader" runat="server" IsCollapsed="true"
                    TargetControlID="IPAddressesPanel" ResourceKey="IPAddressesHeader" Text="IP Addresses"></fcp:CollapsiblePanel>
                <asp:Panel ID="IPAddressesPanel" runat="server" Height="0" Style="overflow: hidden;">
                    <table class="table table-borderless align-middle mb-0">
                        <tr>
                            <td>
                                <uc2:ServerIPAddressesControl ID="ServerIPAddressesControl1" runat="server"></uc2:ServerIPAddressesControl>
                            </td>
                        </tr>
                    </table>
                </asp:Panel>
                <fcp:CollapsiblePanel ID="VLANsHeader" runat="server" IsCollapsed="true"
                    TargetControlID="VLANsPanel" ResourceKey="VLANsHeader" Text="Private Network VLANs"></fcp:CollapsiblePanel>
                <asp:Panel ID="VLANsPanel" runat="server" Height="0" Style="overflow: hidden;">
                    <table class="table table-borderless align-middle mb-0">
                        <tr>
                            <td>
                                <uc5:ServerVLANsControl ID="ServerVLANsControl1" runat="server"></uc5:ServerVLANsControl>
                            </td>
                        </tr>
                    </table>
                </asp:Panel>
                <fcp:CollapsiblePanel ID="ServicesHeader" runat="server"
                    TargetControlID="ServicesPanel" ResourceKey="ServicesHeader" Text="Services"></fcp:CollapsiblePanel>
                <asp:Panel ID="ServicesPanel" runat="server" Height="0" Style="overflow: hidden;">
                    <table class="table table-borderless align-middle mb-0">
                        <tr>
                            <td class="Normal">
                                <div>
                                    <asp:Button ID="btnDiscoverServices" meta:resourcekey="btnDiscoverServices" runat="server" CssClass="btn btn-primary" CausesValidation="false" OnClick="btnDiscoverServices_Click"  OnClientClick="ShowProgressDialog('Search installed software...');" Text = "'Search installed software" />
                                </div>      
                                <div>&nbsp;</div>
                            </td>
                        </tr>
                        <tr>
                            <td>
                                <uc4:ServerServicesControl ID="ServerServicesControl" runat="server"></uc4:ServerServicesControl>
                            </td>
                        </tr>
                    </table>
                </asp:Panel>
                <fcp:CollapsiblePanel ID="DnsRecordsHeader" runat="server" IsCollapsed="true"
                    TargetControlID="DnsRecordsPanel" ResourceKey="DnsRecordsHeader" Text="DNS Records Template"></fcp:CollapsiblePanel>
                <asp:Panel ID="DnsRecordsPanel" runat="server" Height="0" Style="overflow: hidden;">
                    <table class="table table-borderless align-middle mb-0">
                        <tr>
                            <td>
                                <uc3:ServerDnsRecordsControl ID="ServerDnsRecordsControl1" runat="server"></uc3:ServerDnsRecordsControl>

                            </td>
                        </tr>
                    </table>
                </asp:Panel>
            </div>
            <div class="col-md-4">
                <div class="card border-primary">
                    <div class="card-header">
                        <h5 class="mb-0"><i class="bi bi-wrench me-1"></i><asp:Label ID="lblServerTools" runat="server" meta:resourcekey="lblServerTools" Text="Server Tools"></asp:Label></h5>
                    </div>
                    <ul class="list-group">
                        <asp:Panel ID="pnTerminalPanel" runat="server">
                            <li class="list-group-item">
                                <asp:HyperLink ID="lnkTerminalSessions" runat="server"
                                    meta:resourcekey="lnkTerminalConnections" Text="Remote Desktop Sessions">
                                </asp:HyperLink>
                            </li>
                        </asp:Panel>
                        <asp:Panel ID="pnWindowsServices" runat="server">
                            <li class="list-group-item">
                                <asp:HyperLink ID="lnkWindowsServices" runat="server"
                                    meta:resourcekey="lnkWindowsServices" Text="Windows Services">
                                </asp:HyperLink>
                            </li>
                        </asp:Panel>
                        <asp:Panel ID="pnUnixServices" runat="server" Visible="false">
                            <li class="list-group-item">
                                <asp:HyperLink ID="lnkUnixServices" runat="server"
                                    meta:resourcekey="lnkUnixServices" Text="System Services">
                                </asp:HyperLink>
                            </li>
                        </asp:Panel>
                        <li class="list-group-item">
                            <asp:HyperLink ID="lnkWindowsProcesses" runat="server"
                                meta:resourcekey="lnkWindowsProcesses" Text="System Processes">
                            </asp:HyperLink>
                        </li>
                        <li class="list-group-item">
                            <asp:HyperLink ID="lnkEventViewer" runat="server"
                                meta:resourcekey="lnkEventViewer" Text="Event Viewer">
                            </asp:HyperLink>

                        </li>
                        <li class="list-group-item">
                            <asp:HyperLink ID="lnkServerReboot" runat="server"
                                meta:resourcekey="lnkServerReboot" Text="Server Reboot">
                            </asp:HyperLink>
                        </li>
                        <li class="list-group-item">
                            <div class="mb-2">
                                <asp:Label ID="lblServerConnectionPasswordTools" runat="server" Text="Connection Credential State" CssClass="fw-bold" />
                            </div>
                            <div class="mb-2">
                                <asp:Label ID="lblServerCredentialState" runat="server" CssClass="badge" />
                            </div>
                            <asp:Label ID="lblServerCredentialGuidance" runat="server" CssClass="form-text d-block" />
                        </li>
                    </ul>
                </div>
                <br />
                <div class="card border-primary">
                    <div class="card-header">
                        <h5 class="mb-0"><i class="bi bi-medkit me-1"></i><asp:Label ID="lblRecoveryTools" runat="server" meta:resourcekey="lblRecoveryTools" Text="Server Recovery"></asp:Label></h5>
                    </div>
                    <ul class="list-group">
                        <li class="list-group-item">
                            <asp:HyperLink ID="lnkBackup" runat="server"
                                meta:resourcekey="lnkBackup" Text="Backup">
                            </asp:HyperLink>
                        </li>
                        <li class="list-group-item">
                            <asp:HyperLink ID="lnkRestore" runat="server"
                                meta:resourcekey="lnkRestore" Text="Restore">
                            </asp:HyperLink>
                        </li>

                    </ul>
                </div>
                <br />
                <div class="card border-primary">

                    <ul class="list-group">

                        <li class="list-group-item">
                            <asp:Label ID="lblServerVersion" runat="server" meta:resourcekey="lblServerVersion" Text="FuseCP Server Version"></asp:Label>
                            :<br />
                            <asp:Localize ID="locVersion" runat="server" meta:resourcekey="locVersion" />
                            <asp:Label ID="fcpVersion" runat="server" />
                        </li>
                        <li class="list-group-item">
                            <asp:Label ID="lblServerFilePath" runat="server" meta:resourcekey="lblServerFilePath" Text="FuseCP Server Filepath"></asp:Label>
                            :<br />
                            <asp:Localize ID="locFilepath" runat="server" meta:resourcekey="locFilepath" />
                            <asp:Label ID="fcpFilepath" runat="server" />
                        </li>

                    </ul>
                </div>
                <br />
                <div class="card border-primary">
                    <div class="card-header">
                        <h5 class="mb-0"><i class="bi bi-microchip me-1"></i><asp:Label ID="lblServerRAM" runat="server" meta:resourcekey="lblServerRAM" Text="Server RAM"></asp:Label></h5>
                    </div>
                    <ul class="list-group">
                        <li class="list-group-item">
                            <asp:Label ID="lblFreeMemory" runat="server" meta:resourcekey="lblFreeMemory" Text="Free Memory"></asp:Label>
                            :
                <asp:Localize ID="locFreeMemory" runat="server" meta:resourcekey="locFreeMemory" />
                            <asp:Label ID="freeMemory" runat="server" />
                            (MB)
                        </li>
                        <li class="list-group-item">
                            <asp:Label ID="lblTotalMemory" runat="server" meta:resourcekey="lblTotalMemory" Text="Total Memory"></asp:Label>
                            :
                <asp:Localize ID="locTotalMemory" runat="server" meta:resourcekey="locTotalMemory" />
                            <asp:Label ID="totalMemory" runat="server" />
                            (MB)
                        </li>
                        <li class="list-group-item">Usage:
                            <fcp:Gauge ID="ramGauge" runat="server" Progress="0" Total="100" />
                        </li>
                    </ul>
                </div>

            </div>
        </div>

    </div>
</section>
<div class="card-footer text-end">
    <asp:LinkButton ID="btnDelete" runat="server" CausesValidation="false" CssClass="btn btn-danger" OnClick="btnDelete_Click" OnClientClick="return confirm('Are you sure you want to delete server?');"><i class="bi bi-trash me-1"></i><asp:Localize runat="server" meta:resourcekey="btnDeleteText" /></asp:LinkButton>
    <asp:LinkButton ID="btnCancel" runat="server" CausesValidation="false" CssClass="btn btn-warning" OnClick="btnCancel_Click"><i class="bi bi-x-lg me-1"></i><asp:Localize runat="server" meta:resourcekey="btnCancel" /></asp:LinkButton>
    <asp:LinkButton ID="btnUpdate" runat="server" ValidationGroup="Server" CssClass="btn btn-success" OnClick="btnUpdate_Click" OnClientClick="ShowProgressDialog('Updating Server...');"><span class="bi bi-arrow-clockwise">&nbsp;</span>&nbsp;<asp:Localize runat="server" meta:resourcekey="btnUpdateText" /></asp:LinkButton>
</div>

