<%@ Control Language="C#" AutoEventWireup="true" CodeBehind="SecurityEnterpriseCA.ascx.cs" Inherits="FuseCP.Portal.SecurityEnterpriseCA" %>
<%@ Register Src="UserControls/EnableAsyncTasksSupport.ascx" TagName="EnableAsyncTasksSupport" TagPrefix="fcp" %>

<fcp:EnableAsyncTasksSupport ID="asyncTasks" runat="server" />
<asp:Panel ID="pnlAuthority" runat="server" Visible="false">
    <div class="card mb-3">
        <div class="card-header">
            <h3 class="card-title m-0"><asp:Localize runat="server" meta:resourcekey="locDetails" Text="Certificate authority details" /></h3>
        </div>
        <div class="card-body">
            <p><asp:Localize runat="server" meta:resourcekey="locPublicOnly" Text="Public certificate details only. Private keys are not displayed." /></p>
            <dl class="row mb-0">
                <dt class="col-md-3"><asp:Localize runat="server" meta:resourcekey="locSubject" Text="Subject" /></dt>
                <dd class="col-md-9"><asp:Literal ID="litSubject" runat="server" /></dd>
                <dt class="col-md-3"><asp:Localize runat="server" meta:resourcekey="locIssuer" Text="Issuer" /></dt>
                <dd class="col-md-9"><asp:Literal ID="litIssuer" runat="server" /></dd>
                <dt class="col-md-3"><asp:Localize runat="server" meta:resourcekey="locSerial" Text="Serial number" /></dt>
                <dd class="col-md-9 font-monospace"><asp:Literal ID="litSerial" runat="server" /></dd>
                <dt class="col-md-3"><asp:Localize runat="server" meta:resourcekey="locThumbprint" Text="CA thumbprint (SHA-1)" /></dt>
                <dd class="col-md-9 font-monospace text-break"><asp:Literal ID="litThumbprint" runat="server" /></dd>
                <dt class="col-md-3"><asp:Localize runat="server" meta:resourcekey="locFingerprint" Text="SHA-256 fingerprint" /></dt>
                <dd class="col-md-9 font-monospace text-break"><asp:Literal ID="litFingerprint" runat="server" /></dd>
                <dt class="col-md-3"><asp:Localize runat="server" meta:resourcekey="locValidFrom" Text="Valid from (UTC)" /></dt>
                <dd class="col-md-9"><asp:Literal ID="litValidFrom" runat="server" /></dd>
                <dt class="col-md-3"><asp:Localize runat="server" meta:resourcekey="locExpires" Text="Expires (UTC)" /></dt>
                <dd class="col-md-9"><asp:Literal ID="litExpires" runat="server" /></dd>
            </dl>
        </div>
    </div>
    <div class="card">
        <div class="card-header">
            <h3 class="card-title m-0"><asp:Localize runat="server" meta:resourcekey="locIssued" Text="Issued Server certificates" /></h3>
        </div>
        <div class="card-body">
            <p><asp:Localize runat="server" meta:resourcekey="locInventory" Text="Recorded certificates issued by the currently configured CA, including expired certificates." /></p>
            <p id="revocationWarning" class="text-muted"><asp:Localize runat="server" meta:resourcekey="locRevocationWarning" Text="Do not revoke while certificate issuance, activation, or rollback may still be running. Revoking the active certificate can interrupt Server management." /></p>
            <asp:Label ID="lblRevocationResult" runat="server" CssClass="alert alert-info d-block" Visible="false" />
            <asp:Panel ID="pnlEmpty" runat="server" Visible="false">
                <asp:Localize runat="server" meta:resourcekey="locEmpty" Text="No certificates have been recorded for this CA." />
            </asp:Panel>
            <asp:Panel ID="pnlCertificates" runat="server" Visible="false" CssClass="table-responsive">
                <table class="table table-sm align-middle">
                    <thead>
                        <tr>
                            <th><asp:Localize runat="server" meta:resourcekey="locServer" Text="Server" /></th>
                            <th><asp:Localize runat="server" meta:resourcekey="locSubject" Text="Subject" /></th>
                            <th><asp:Localize runat="server" meta:resourcekey="locServerUrl" Text="Server URL" /></th>
                            <th><asp:Localize runat="server" meta:resourcekey="locIssuedUtc" Text="Issued (UTC)" /></th>
                            <th><asp:Localize runat="server" meta:resourcekey="locCertificateExpires" Text="Expires (UTC)" /></th>
                            <th><asp:Localize runat="server" meta:resourcekey="locCertificate" Text="Certificate" /></th>
                            <th><asp:Localize runat="server" meta:resourcekey="locActions" Text="Actions" /></th>
                        </tr>
                    </thead>
                    <tbody>
                        <asp:Repeater ID="rptCertificates" runat="server" OnItemCommand="rptCertificates_ItemCommand">
                            <ItemTemplate>
                                <tr>
                                    <td><%#: Eval("ServerName") %></td>
                                    <td class="text-break"><%#: Eval("Subject") %></td>
                                    <td><%#: Eval("ServerUrl") %></td>
                                    <td><%#: Eval("IssuedUtc", "{0:yyyy-MM-dd HH:mm:ss}") %></td>
                                    <td><%#: Eval("NotAfterUtc", "{0:yyyy-MM-dd HH:mm:ss}") %></td>
                                    <td>
                                        <details>
                                            <summary class="btn btn-outline-primary btn-sm"><asp:Localize runat="server" meta:resourcekey="locViewCertificate" Text="View certificate" /></summary>
                                            <dl class="small mt-2">
                                                <dt><asp:Localize runat="server" meta:resourcekey="locIssuer" Text="Issuer" /></dt>
                                                <dd class="text-break"><%#: Eval("Issuer") %></dd>
                                                <dt><asp:Localize runat="server" meta:resourcekey="locAlternativeNames" Text="Subject alternative names" /></dt>
                                                <dd class="text-break" style="white-space: pre-line"><%#: Eval("SubjectAlternativeNames") %></dd>
                                                <dt><asp:Localize runat="server" meta:resourcekey="locCertificateFingerprint" Text="SHA-256 fingerprint" /></dt>
                                                <dd class="font-monospace text-break"><%#: Eval("CertificateFingerprint") %></dd>
                                            </dl>
                                            <label class="form-label">
                                                <asp:Localize runat="server" meta:resourcekey="locPublicCertificate" Text="Public certificate (PEM)" />
                                                <textarea readonly="readonly" rows="8" class="form-control font-monospace"><%#: Eval("CertificatePem") %></textarea>
                                            </label>
                                        </details>
                                    </td>
                                    <td>
                                        <asp:LinkButton runat="server" CssClass="btn btn-outline-danger btn-sm"
                                            CommandName="Revoke" CommandArgument='<%# Eval("CertificateFingerprint") %>'
                                            Visible='<%# !(bool)Eval("IsRevoked") %>'
                                            OnClientClick='<%# Eval("RevokeConfirmation") %>' CausesValidation="false"
                                            aria-describedby="revocationWarning" meta:resourcekey="btnRevokeCertificate" Text="Revoke" />
                                        <asp:Localize runat="server" Visible='<%# (bool)Eval("IsRevoked") %>'
                                            meta:resourcekey="locRevoked" Text="Revoked" />
                                    </td>
                                </tr>
                            </ItemTemplate>
                        </asp:Repeater>
                    </tbody>
                </table>
            </asp:Panel>
        </div>
    </div>
</asp:Panel>
