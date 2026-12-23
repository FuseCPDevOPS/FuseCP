<%@ Control Language="C#" AutoEventWireup="true" CodeBehind="AutoUpdateServers.ascx.cs" Inherits="FuseCP.Portal.AutoUpdateServers" %>
<%@ Import Namespace="FuseCP.Portal" %>
<%@ Import Namespace="FuseCP.EnterpriseServer" %>

<div class="card-body">
    <div id="pnlUpdateActions" runat="server" class="buttons-in-panel-header d-flex align-items-center gap-2 flex-wrap mb-3">
        <asp:Label ID="lblSelectVersion" runat="server" meta:resourcekey="lblSelectVersion">Select version</asp:Label>
        <asp:DropDownList ID="ddlSelectVersion" runat="server"></asp:DropDownList>
        <asp:Button ID="btnUpdateServers" runat="server" meta:resourcekey="btnUpdateServers" Text="Update Servers"
            CssClass="btn btn-success ms-auto" OnClick="btnUpdateServers_Click" />
    </div>
    <asp:Label ID="lblNoVersions" runat="server" Visible="false" CssClass="text-warning d-block mb-3"
        meta:resourcekey="lblNoVersions">No Server update versions are available from the configured release feed.</asp:Label>

    <asp:DataList ID="dlServers" Runat="server" RepeatLayout="Flow" RepeatDirection="Horizontal">
        <ItemTemplate>
            <div class="col-md-4">
                <div class="card border-info server-panel matchHeight">
                    <div class="card-header">
                        <h3 class="card-title m-0 d-flex align-items-center gap-2" title="<%# Encode(Eval("ServerName") as string) %>">
                            <i class="bi bi-server" aria-hidden="true"></i>
                            <asp:CheckBox ID="chkServer" runat="server" Checked="true" Value='<%# Eval("ServerId") %>' />
                            <span><%# Encode(Eval("ServerName") as string) %></span>
                        </h3>
                    </div>
                    <div class="card-body py-2">
                        <span class="text-muted">Current version:</span>
                        <strong><%# Encode(Eval("CurrentVersion") as string) %></strong>
                    </div>
                </div>
            </div>
        </ItemTemplate>
    </asp:DataList>

    <table id="tblEmptyList" runat="server" class="table table-borderless mb-0 w-100">
        <tr>
            <td class="Normal text-center">
                <asp:Label ID="lblEmptyList" runat="server" meta:resourcekey="lblEmptyList" Text="Empty list..."></asp:Label>
            </td>
        </tr>
    </table>

    <asp:Panel ID="pnlConfirm" runat="server" Visible="false" CssClass="card border-warning mt-3">
        <div class="card-header">
            <strong meta:resourcekey="lblConfirmHeader">Confirm Server update</strong>
        </div>
        <div class="card-body">
            <asp:Label ID="lblConfirmSummary" runat="server" CssClass="d-block mb-2"></asp:Label>
            <asp:Button ID="btnConfirmUpdate" runat="server" meta:resourcekey="btnConfirmUpdate" Text="Update now"
                CssClass="btn btn-success" OnClick="btnConfirmUpdate_Click" />
            <asp:Button ID="btnCancelUpdate" runat="server" meta:resourcekey="btnCancelUpdate" Text="Cancel"
                CssClass="btn btn-secondary" OnClick="btnCancelUpdate_Click" CausesValidation="false" />
        </div>
    </asp:Panel>

    <asp:Panel ID="pnlResults" runat="server" Visible="false" CssClass="card mt-3">
        <div class="card-header">
            <strong meta:resourcekey="lblResultsHeader">Update results</strong>
            <asp:Label ID="lblResultsSummary" runat="server" CssClass="ms-2"></asp:Label>
        </div>
        <div class="card-body table-responsive">
            <asp:Repeater runat="server" ID="rptResults">
                <HeaderTemplate>
                    <table class="table table-sm mb-0">
                        <thead>
                            <tr>
                                <th>Server</th>
                                <th>Status</th>
                                <th>Mode</th>
                                <th>Version</th>
                                <th>Message</th>
                            </tr>
                        </thead>
                        <tbody>
                </HeaderTemplate>
                <ItemTemplate>
                    <tr>
                        <td><%# Encode(Eval("ServerName") as string) %></td>
                        <td class="<%# CssClassForStatus(Container.DataItem as ServerUpdateServerResult) %>"><%# FormatStatus(Container.DataItem as ServerUpdateServerResult) %></td>
                        <td><%# FormatMode(Container.DataItem as ServerUpdateServerResult) %></td>
                        <td><%# Encode(Eval("CurrentVersion") as string) %> &rarr; <%# Encode(Eval("TargetVersion") as string) %></td>
                        <td><%# Encode(Eval("Message") as string) %></td>
                    </tr>
                </ItemTemplate>
                <FooterTemplate>
                        </tbody>
                    </table>
                </FooterTemplate>
            </asp:Repeater>
        </div>
    </asp:Panel>
</div>