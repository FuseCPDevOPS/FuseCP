<%@ Control Language="C#" AutoEventWireup="true" CodeBehind="SmtpServerSettings.ascx.cs" Inherits="FuseCP.Portal.SmtpServerSettings" %>
<div class="card-body">
    <div class="container">
        <h2><asp:Localize runat="server" meta:resourcekey="HeaderSmtpSettings" /></h2>
        <fieldset>
            <div class="row mb-3">
                <label for="txtSmtpServer" class="col-sm-2 form-label">
                    <asp:Localize ID="SettinglblSmtpServer" runat="server" meta:resourcekey="SettinglblSmtpServer" />
                </label>
                <div class="col-sm-6">
                    <asp:TextBox ID="txtSmtpServer" runat="server" CssClass="form-control" meta:resourcekey="SettingPlcSmtpServer" />
                </div>
            </div>
            <div class="row mb-3">
                <label for="txtSmtpPort" class="col-sm-2 form-label">
                    <asp:Localize ID="SettinglblSmtpPort" runat="server" meta:resourcekey="SettinglblSmtpPort" />
                </label>
                <div class="col-sm-6">
                    <asp:TextBox ID="txtSmtpPort" runat="server" CssClass="form-control" meta:resourcekey="SettingPlcSmtpPort" />
                </div>
            </div>
            <div class="row mb-3">
                <label for="txtSmtpUser" class="col-sm-2 form-label">
                    <asp:Localize ID="SettinglblSmtpUser" runat="server" meta:resourcekey="SettinglblSmtpUser" />
                </label>
                <div class="col-sm-6">
                    <asp:TextBox ID="txtSmtpUser" runat="server" CssClass="form-control" meta:resourcekey="SettingPlcSmtpUser" />
                </div>
            </div>
            <div class="row mb-3">
                <label for="txtSmtpPassword" class="col-sm-2 form-label">
                    <asp:Localize ID="SettinglblSmtpUserPassword" runat="server" meta:resourcekey="SettinglblSmtpUserPassword" />
                </label>
                <div class="col-sm-6">
                    <asp:TextBox ID="txtSmtpPassword" runat="server" CssClass="form-control" meta:resourcekey="SettingPlcSmtpUserPassword" TextMode="Password" />
                </div>
            </div>
            <div class="row mb-3">
                <label for="chkEnableSsl" class="col-sm-2 form-label">
                    <asp:Localize ID="SettinglblSmtpEnableSSL" runat="server" meta:resourcekey="SettinglblSmtpEnableSSL" />
                </label>
                <div class="col-sm-6">
                    <asp:CheckBox ID="chkEnableSsl" runat="server" CssClass="fcp-check-inline" Text="Enable" meta:resourcekey="SettingchkSmtpEnableSSL" />
                </div>
            </div>
            <div class="row mb-3">
                <label for="chkEnableLegacySSL" class="col-sm-2 form-label">
                    <asp:Localize ID="SettinglblEnableLegacySSL" runat="server" meta:resourcekey="SettinglblSmtpEnableLegacySSL" Text="Enable Support for unsecure SSL Versions TLS1 and TLS1.1 (Not recommended):" />
                </label>
                <div class="col-sm-6">
                    <asp:CheckBox ID="chkEnableLegacySSL" runat="server" CssClass="fcp-check-inline" Text="Enable" meta:resourcekey="SettingchkSmtpEnableLegacySSL" />
                </div>
            </div>
        </fieldset>
        <div class="row">
            <div class="col-md-12">
                <p>
                    <asp:Localize ID="configuremailtemplates" runat="server" meta:resourcekey="Settingsconfiguremailtemplates" /><br />
                    <asp:HyperLink ID="MailTemplates" runat="server" NavigateUrl="/Default.aspx?mid=25&ctl=mail_templates&UserID=1" Text="Serveradmin - Home" />
                </p>
            </div>
        </div>
        <hr />
        <asp:LinkButton ID="btnSaveSmtpSettings" runat="server" CssClass="btn btn-success w-100" meta:resourcekey="SettingbtnSaveSettings" OnClick="btnSaveSMTP_Click" />
    </div>
</div>
