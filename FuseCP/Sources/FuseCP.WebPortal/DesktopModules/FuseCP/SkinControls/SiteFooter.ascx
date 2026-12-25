<%@ Control Language="C#" AutoEventWireup="true" CodeBehind="SiteFooter.ascx.cs" Inherits="FuseCP.Portal.SkinControls.SiteFooter" %>
<%@ Register TagPrefix="fcp" TagName="ProductVersion" Src="ProductVersion.ascx" %>
<div class="row">
    <asp:Panel runat="server" ID="Copyright" CssClass="col-md-2 Copyright">
        <asp:Localize ID="locPoweredBy" runat="server" meta:resourcekey="locPoweredBy" />
    </asp:Panel>
    <asp:Panel runat="server" ID="EntityFrameworkPanel" Visible="false" CssClass="col-md-7 UseEntityFramework">
        <asp:CheckBox runat="server" ID="chkUseEntityFramework" AutoPostBack="True" Text="Use EntityFramework for database access"
            OnCheckedChanged="chkUseEntityFramework_CheckedChanged" meta:resourcekey="chkUseEntityFramework" />
    </asp:Panel>
    <asp:PlaceHolder runat="server" ID="versionHolder">
        <div class="col-md-3 Version">
            <asp:Localize ID="locVersion" runat="server" meta:resourcekey="locVersion" />
            <fcp:ProductVersion ID="fcpVersion" runat="server" AssemblyName="FuseCP.Portal.Modules" />
        </div>
    </asp:PlaceHolder>
</div>