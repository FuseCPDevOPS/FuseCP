<%@ Control Language="C#" AutoEventWireup="true" CodeBehind="AutoUpdateServers.ascx.cs" Inherits="FuseCP.Portal.AutoUpdateServers" %>
<%@ Import Namespace="FuseCP.Portal" %>
<%@ Import Namespace="FuseCP.Core" %>

<div class="card-body">
    <div class="card border-secondary mb-3">
        <div class="card-header py-2">
            <h3 class="card-title m-0 d-flex align-items-center gap-2">
                <i class="bi bi-sliders" aria-hidden="true"></i>
                <span>Feed settings</span>
            </h3>
        </div>
        <div class="card-body py-2">
            <div class="d-flex align-items-center gap-3 flex-wrap">
                <asp:CheckBox ID="chkIncludePrereleases" runat="server" AutoPostBack="true"
                    OnCheckedChanged="chkIncludePrereleases_CheckedChanged" meta:resourcekey="chkIncludePrereleases"
                    Text="Show pre-release versions (may be unstable)" />
                <asp:Button ID="btnRefreshFeed" runat="server" Text="Refresh feed"
                    CssClass="btn btn-outline-secondary btn-sm" OnClick="btnRefreshFeed_Click" />
                <asp:Label ID="lblFeedStatus" runat="server" Visible="false" CssClass="text-muted small"></asp:Label>
            </div>
            <div class="d-flex align-items-center gap-2 flex-wrap mt-3 pt-3 border-top">
                <asp:Label ID="lblSelectVersion" runat="server" meta:resourcekey="lblSelectVersion">Select version</asp:Label>
                <asp:DropDownList ID="ddlSelectVersion" runat="server" AutoPostBack="true"
                    OnSelectedIndexChanged="ddlSelectVersion_SelectedIndexChanged"></asp:DropDownList>
                <asp:LinkButton ID="btnUpdateServers" runat="server" meta:resourcekey="btnUpdateServers" Text="Update Servers"
                    CssClass="btn btn-success ms-auto" OnClick="btnUpdateServers_Click" />
                <%-- WebFormsForCore mis-attaches the last parseable child of a multi-control container to the
                     next container; this hidden tail absorbs that displacement invisibly. Do not remove. --%>
                <asp:Label ID="lblVersionRowTail" runat="server" Visible="false"></asp:Label>
            </div>
        </div>
    </div>

    <div class="row g-2 mb-3">
        <div class="col-md-6">
            <div class="card border-secondary h-100">
                <div class="card-header py-2">
                    <h3 class="card-title m-0 d-flex align-items-center gap-2">
                        <i class="bi bi-cpu" aria-hidden="true"></i>
                        <span>Core</span>
                    </h3>
                </div>
                <div class="card-body py-2">
                    <asp:CheckBox ID="chkLocalCore" runat="server" Visible="false"
                        meta:resourcekey="chkLocalCore" Text="Include in Update Servers" CssClass="d-block mb-1 fw-semibold" />
                    <asp:Label ID="lblLocalCoreInfo" runat="server" CssClass="d-block"></asp:Label>
                    <asp:Label ID="lblLocalCoreInstallType" runat="server" Visible="false"
                        CssClass="badge bg-light border text-dark d-inline-block mt-1"></asp:Label>
                    <asp:Label ID="lblLocalCoreStatus" runat="server" CssClass="d-block text-muted small"></asp:Label>
                    <asp:Button ID="btnUpdateLocalCore" runat="server" Visible="false"
                        meta:resourcekey="btnUpdateLocalCore" Text="Update Core" CssClass="btn btn-warning btn-sm mt-2"
                        OnClick="btnUpdateLocalCore_Click" OnClientClick="return confirm('Update the local Core component now? The service will restart.');" />
                </div>
            </div>
        </div>
        <div class="col-md-6">
            <div class="card border-secondary h-100">
                <div class="card-header py-2">
                    <h3 class="card-title m-0 d-flex align-items-center gap-2">
                        <i class="bi bi-window" aria-hidden="true"></i>
                        <span>Portal</span>
                    </h3>
                </div>
                <div class="card-body py-2">
                    <asp:CheckBox ID="chkLocalPortal" runat="server" Visible="false"
                        meta:resourcekey="chkLocalPortal" Text="Include in Update Servers" CssClass="d-block mb-1 fw-semibold" />
                    <asp:Label ID="lblLocalPortalInfo" runat="server" CssClass="d-block"></asp:Label>
                    <asp:Label ID="lblLocalPortalInstallType" runat="server" Visible="false"
                        CssClass="badge bg-light border text-dark d-inline-block mt-1"></asp:Label>
                    <asp:Label ID="lblLocalPortalStatus" runat="server" CssClass="d-block text-muted small"></asp:Label>
                    <asp:Button ID="btnUpdateLocalPortal" runat="server" Visible="false"
                        meta:resourcekey="btnUpdateLocalPortal" Text="Update Portal" CssClass="btn btn-warning btn-sm mt-2"
                        OnClick="btnUpdateLocalPortal_Click" OnClientClick="return confirm('Update the local Portal component now? The site will restart.');" />
                </div>
            </div>
        </div>
    </div>

    <asp:Label ID="lblNoVersions" runat="server" Visible="false" CssClass="text-warning d-block mb-3"
        meta:resourcekey="lblNoVersions">No Server update versions are available from the configured release feed.</asp:Label>

    <div id="probeHost" runat="server">
    <asp:DataList ID="dlServers" Runat="server" RepeatLayout="Flow" RepeatDirection="Horizontal">
        <ItemTemplate>
            <div class="col-md-4">
                <div class="card border-info server-panel matchHeight">
                    <div class="card-header">
                        <h3 class="card-title m-0 d-flex align-items-center gap-2" title="<%# Encode(Eval("ServerName") as string) %>">
                            <i class="bi bi-server <%# Eval("ProbeIconCssClass") %>" aria-hidden="true"></i>
                            <asp:CheckBox ID="chkServer" runat="server" Checked='<%# Eval("IsSelectable") %>' Value='<%# Eval("ServerId") %>' />
                            <span><%# Encode(Eval("ServerName") as string) %></span>
                            <span class="badge <%# Eval("ProbeBadgeColorClass") %> ms-auto"><%# Loc("ServerUpdate.AgentRoleLabel", "Agent") %></span>
                        </h3>
                    </div>
                    <div class="card-body py-2">
                        <div class="d-flex align-items-center gap-2 flex-wrap">
                            <asp:PlaceHolder ID="phChecking" runat="server" Visible='<%# Eval("IsChecking") %>'>
                                <span class="spinner-border spinner-border-sm text-secondary" role="status" aria-hidden="true"></span>
                                <span class="text-muted small"><%# Loc("ServerUpdate.CheckingVersion", "Checking...") %></span>
                            </asp:PlaceHolder>
                            <asp:PlaceHolder ID="phProbed" runat="server" Visible='<%# Eval("IsProbed") %>'>
                                <span class="text-nowrap">
                                    <span class="text-muted"><%# Loc("ServerUpdate.CurrentVersionLabel", "Current version") %>:</span>
                                    <strong><%# Encode(Eval("CurrentVersion") as string) %></strong>
                                </span>
                                <span class="badge bg-light border text-dark"><%# Encode(Eval("InstallTypeLabel") as string) %></span>
                                <asp:Button ID="btnUpdateServer" runat="server" Visible='<%# Eval("CanUpdate") %>'
                                    CommandArgument='<%# Eval("ServerId") %>' Text='<%# Loc("ServerUpdate.UpdateThisServer", "Update") %>'
                                    CssClass="btn btn-warning btn-sm ms-auto"
                                    OnClick="btnUpdateSingleServer_Click"
                                    OnClientClick="return confirm('Update this Server now? The service will restart.');" />
                                <asp:Label ID="lblPackageManagedNote" runat="server" Visible='<%# Eval("ShowPackageManagedNote") %>'
                                    CssClass="text-muted small ms-auto" Text='<%# Encode(Eval("PackageManagedNote") as string) %>' />
                            </asp:PlaceHolder>
                        </div>
                    </div>
                </div>
            </div>
        </ItemTemplate>
    </asp:DataList>
    <asp:HiddenField ID="hidPendingProbes" runat="server" Value="0" />
    </div>

    <script type="text/javascript">
        // Silently refetches this page while server version probes are pending and swaps the
        // refreshed cards into place, mirroring the fresh form state so postbacks from the
        // swapped cards keep validating. Stops when nothing is pending or the attempt cap hits.
        (function () {
            var hostId = '<%= probeHost.ClientID %>';
            var pendingId = '<%= hidPendingProbes.ClientID %>';
            var pageUrl = window.location.pathname + window.location.search;
            var maxAttempts = 40;
            var intervalMs = 3000;
            var attempts = 0;
            var busy = false;

            function readPending() {
                var el = document.getElementById(pendingId);
                return el ? parseInt(el.value || '0', 10) : 0;
            }

            // NOTE: hidden __VIEWSTATE/__EVENTVALIDATION fields are deliberately NOT mirrored from
            // fetched renders; adopting another render's validation blob poisons every later
            // postback from this page (event-validation 500). Swapped card controls keep their
            // names and are rebound server-side on the next postback, which needs no mirroring.

            function scheduleNext() {
                window.setTimeout(tick, intervalMs);
            }

            function tick() {
                if (!readPending() || attempts >= maxAttempts) return;
                if (busy) { scheduleNext(); return; }
                attempts++;
                busy = true;
                fetch(pageUrl, { credentials: 'same-origin', headers: { 'X-Requested-With': 'FuseCPProbePoll' } })
                    .then(function (response) { return response.ok ? response.text() : null; })
                    .then(function (html) {
                        if (!html) return;
                        var doc = new DOMParser().parseFromString(html, 'text/html');
                        var fresh = doc.getElementById(hostId);
                        var live = document.getElementById(hostId);
                        if (!fresh || !live) return;
                        // Checkbox state is server-computed (only resolvable agents start checked),
                        // so the swapped-in markup replaces it wholesale.
                        live.innerHTML = fresh.innerHTML;
                    })
                    .catch(function () { /* keep prior state; the next attempt retries */ })
                    .then(function () {
                        busy = false;
                        if (readPending()) scheduleNext();
                    });
            }

            window.setTimeout(tick, 1500);
        })();
    </script>

    <script type="text/javascript">
        // Polls the asynchronous Server update batch started from the confirm panel so Update
        // Servers never blocks a single HTTP request. While pending it refreshes the status
        // hidden field via silent fetches; once the Enterprise batch reports completion it
        // raises a postback that renders results and applies any selected localhost components.
        (function () {
            var statusId = '<%= hidUpdateBatchStatus.ClientID %>';
            var contextId = '<%= hidBatchContext.ClientID %>';
            var pageUrl = window.location.pathname + window.location.search;
            var maxAttempts = 90;   // ~4 minutes; larger fleets keep progressing server-side regardless
            var intervalMs = 2500;
            var attempts = 0;
            var busy = false;

            function readStatus() {
                var el = document.getElementById(statusId);
                return el ? (el.value || '') : '';
            }

            // Finishing through a full GET navigation: this module is hosted under UpdatePanel, where
            // programmatic __doPostBack dies inside the AJAX runtime. The batch context travels in the
            // query string so no viewstate or postback machinery is required to render results.
            function finishBatch() {
                var ctxEl = document.getElementById(contextId);
                var ctx = ctxEl ? (ctxEl.value || '') : '';
                // Strip any stale finalize params so repeat runs never stack duplicate query keys.
                var clean = window.location.pathname + window.location.search
                    .replace(/([?&])fusecpFinalize=[^&]*&?/g, '$1')
                    .replace(/([?&])bc=[^&]*&?/g, '$1')
                    .replace(/[?&]+$/, '');
                var joiner = clean.indexOf('?') >= 0 ? '&' : '?';
                window.location.assign(clean + joiner + 'fusecpFinalize=1&bc=' + encodeURIComponent(ctx));
            }

            function scheduleNext() { window.setTimeout(tick, intervalMs); }

            function tick() {
                var status = readStatus();
                if (!status || attempts >= maxAttempts) return;
                if (status === 'complete') { finishBatch(); return; }
                if (busy) { scheduleNext(); return; }
                attempts++;
                busy = true;
                fetch(pageUrl, { credentials: 'same-origin', headers: { 'X-Requested-With': 'FuseCPBatchPoll' } })
                    .then(function (response) { return response.ok ? response.text() : null; })
                    .then(function (html) {
                        if (!html) return;
                        var doc = new DOMParser().parseFromString(html, 'text/html');
                        var fresh = doc.getElementById(statusId);
                        if (!fresh) return;
                        var live = document.getElementById(statusId);
                        if (live) live.value = fresh.value || '';
                    })
                    .catch(function () { /* transient failure; the next attempt retries */ })
                    .then(function () {
                        busy = false;
                        var next = readStatus();
                        // Act on completion immediately: this tick killed the chain, so waiting for
                        // a future tick would leave a completed batch unnoticed forever.
                        if (next === 'complete') { finishBatch(); return; }
                        if (next) scheduleNext();
                    });
            }

            window.setTimeout(tick, 2000);
        })();
    </script>

    <table id="tblEmptyList" runat="server" class="table table-borderless mb-0 w-100">
        <tr>
            <td class="Normal text-center">
                <asp:Label ID="lblEmptyList" runat="server" meta:resourcekey="lblEmptyList" Text="Empty list..."></asp:Label>
            </td>
        </tr>
    </table>

    <%-- Results panel positioned before the confirm panel on purpose: WFFC's render pipeline
         drops sibling subtrees placed after the trailing batch trio; this spot renders reliably. --%>
    <asp:Panel ID="pnlResultsOuter" runat="server">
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
    </asp:Panel>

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

    <%-- The batch trio stays LAST in the module: every container placed after it (or wrapping it)
         caused the WFFC render pipeline to drop all following siblings, and a bare run made
         lblBatchProgress get absorbed into pnlConfirm. As the final markup run there is neither
         victim nor poison. --%>
        <asp:Label ID="lblBatchProgress" runat="server" Visible="false" CssClass="alert alert-info d-block mt-3"></asp:Label>
        <asp:HiddenField ID="hidUpdateBatchStatus" runat="server" Value="" />
        <%-- Carries the started-batch context so the poller can finish via a plain GET navigation
             (this module runs under UpdatePanel; programmatic __doPostBack is not reliable here). --%>
        <asp:HiddenField ID="hidBatchContext" runat="server" Value="" />
        <%-- Sacrificial tail: WFFC drops the last parseable control of a user control when nothing
             follows it. Do not remove — hidBatchContext depends on this absorbing the fate. --%>
        <asp:Label ID="lblModuleTail" runat="server" Visible="false" Text=""></asp:Label>
</div>