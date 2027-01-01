<%@ Control Language="C#" AutoEventWireup="true" CodeBehind="ServersAddServer.ascx.cs"
    Inherits="FuseCP.Portal.ServersAddServer" %>
<%@ Register Src="UserControls/ServerPasswordControl.ascx" TagName="ServerPasswordControl" TagPrefix="uc1" %>
<%@ Register Src="UserControls/EnableAsyncTasksSupport.ascx" TagName="EnableAsyncTasksSupport"
    TagPrefix="fcp" %>
<fcp:EnableAsyncTasksSupport id="asyncTasks" runat="server" />
<asp:Panel ID="pnlRegistrationIncomplete" runat="server" Visible="false" CssClass="alert alert-warning">
    <asp:Localize ID="locRegistrationIncomplete" runat="server" meta:resourcekey="locRegistrationIncomplete" />
    <asp:HyperLink ID="lnkRegisteredServer" runat="server" meta:resourcekey="lnkRegisteredServer" />
</asp:Panel>
<asp:Panel ID="ServersAddServerPanel" runat="server" DefaultButton="btnAdd">
    <div class="card-body form-horizontal">
        <asp:Panel ID="pnlJoinTokenApplied" runat="server" Visible="false" CssClass="alert alert-success">
            <asp:Localize ID="locJoinTokenApplied" runat="server" meta:resourcekey="locJoinTokenApplied" />
        </asp:Panel>
        <div class="row mb-3">
            <asp:Label ID="lblJoinToken" runat="server" AssociatedControlID="txtJoinToken" CssClass="form-label col-sm-2 fw-bold" meta:resourcekey="lblJoinToken"></asp:Label>
            <div class="col-sm-6">
                <asp:TextBox ID="txtJoinToken" runat="server" CssClass="form-control" MaxLength="4096" autocomplete="off"></asp:TextBox>
            </div>
            <div class="col-sm-2">
                <asp:LinkButton id="btnApplyToken" runat="server" CausesValidation="False" CssClass="btn btn-outline-primary" OnClick="btnApplyToken_Click">
                    <i class="bi bi-clipboard-check me-1"></i><asp:Localize runat="server" meta:resourcekey="btnApplyTokenText"/>
                </asp:LinkButton>
            </div>
            <div class="col-sm-10 offset-md-2">
                <div class="form-text">
                    <asp:Localize ID="locJoinTokenHelp" runat="server" meta:resourcekey="locJoinTokenHelp" />
                </div>
            </div>
        </div>
        <div class="row mb-3">
            <asp:Label ID="lblServerName" runat="server" CssClass="form-label col-sm-2 fw-bold" meta:resourcekey="lblServerName" ></asp:Label>
            <div class="col-sm-10">
                <asp:TextBox ID="txtName" runat="server" CssClass="form-control" Text="New Server"></asp:TextBox>
                <asp:RequiredFieldValidator ID="valServerName" runat="server" ErrorMessage="*" ControlToValidate="txtName"></asp:RequiredFieldValidator>
            </div>
            <asp:Label ID="lblServerUrl" runat="server" CssClass="form-label col-sm-2 fw-bold" meta:resourcekey="lblServerUrl" ></asp:Label>
            <div class="col-sm-10">
                <asp:TextBox ID="txtUrl" runat="server" CssClass="form-control" Text="https://127.0.0.1:9003"></asp:TextBox>
                <asp:RequiredFieldValidator ID="valServerUrl" runat="server" ErrorMessage="*" ControlToValidate="txtUrl"></asp:RequiredFieldValidator>
            </div>
            <asp:Label ID="lblServerPassword" runat="server" CssClass="form-label col-sm-2 fw-bold" meta:resourcekey="lblServerPassword" ></asp:Label>
            <div class="col-sm-10">
                <uc1:ServerPasswordControl id="serverPassword" runat="server"></uc1:ServerPasswordControl>
            </div>
            <asp:Label ID="lblCertificateFingerprint" runat="server" CssClass="form-label col-sm-2 fw-bold" meta:resourcekey="lblCertificateFingerprint" ></asp:Label>
            <div class="col-sm-10">
                <asp:TextBox ID="txtCertificateFingerprint" runat="server" CssClass="form-control" autocomplete="off"></asp:TextBox>
                <div class="form-text">
                    <asp:Localize ID="locCertificateFingerprintHelp" runat="server" meta:resourcekey="locCertificateFingerprintHelp" />
                </div>
            </div>
            <asp:Label ID="lblSystemProvider" runat="server" AssociatedControlID="ddlSystemProvider" CssClass="form-label col-sm-2 fw-bold" meta:resourcekey="lblSystemProvider" />
            <div class="col-sm-10">
                <asp:DropDownList ID="ddlSystemProvider" runat="server" CssClass="form-select" />
                <asp:RequiredFieldValidator ID="valSystemProvider" runat="server" ControlToValidate="ddlSystemProvider" ValidationGroup="Server" ErrorMessage="*" />
                <asp:Label ID="lblDetectedOs" runat="server" Visible="false" CssClass="form-text text-muted"></asp:Label>
            </div>
            <div class="col-sm-10 offset-md-2">
                <asp:CheckBox runat="server" ID="cbEnrollCertificate" Checked="false" meta:resourcekey="cbEnrollCertificate" />
                <div class="form-text"><asp:Localize ID="locEnrollCertificateHelp" runat="server" meta:resourcekey="locEnrollCertificateHelp" /></div>
            </div>
            <div class="col-sm-10 offset-md-2">
                <asp:CheckBox runat="server" ID="cbAutoDiscovery" Checked="false" meta:resourcekey="cbAutoDiscovery" />
            </div>
        </div>
    </div>
    <div class="card-footer text-end">
        <asp:LinkButton id="btnCancel" runat="server" CausesValidation="False" CssClass="btn btn-warning" OnClick="btnCancel_Click">
            <i class="bi bi-x-lg me-1"></i>
            <asp:Localize runat="server" meta:resourcekey="btnCancel"/>
        </asp:LinkButton>
        &nbsp;
        <asp:LinkButton id="btnAdd" runat="server" ValidationGroup="Server" CssClass="btn btn-success" OnClick="btnAdd_Click" OnClientClick="if (/^http:/i.test(document.getElementById(this.getAttribute('data-server-url-id')).value.trim()) &amp;&amp; !confirm(this.getAttribute('data-http-warning'))) return false; ShowProgressDialog('Adding New server...');">
            <i class="bi bi-plus-lg me-1"></i>
            <asp:Localize runat="server" meta:resourcekey="btnAddText"/>
        </asp:LinkButton>
    </div>
</asp:Panel>
