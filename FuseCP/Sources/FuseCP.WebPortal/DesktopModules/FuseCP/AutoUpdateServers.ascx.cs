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
using System.Collections.Generic;
using System.Linq;
using System.Web.UI.WebControls;
using FuseCP.EnterpriseServer;

namespace FuseCP.Portal {
	public partial class AutoUpdateServers : FuseCPModuleBase {
		private const string ViewStateSelectedServers = "AutoUpdateServers.SelectedServers";
		private const string ViewStateServerRows = "AutoUpdateServers.ServerRows";

		[Serializable]
		private class ServerRow {
			public int ServerId { get; set; }
			public string ServerName { get; set; }
			public string CurrentVersion { get; set; }
		}

		protected void Page_Load(object sender, EventArgs e) {
			try {
				if (!IsPostBack || ViewState[ViewStateServerRows] == null) {
					BindVersions();
					BindServers();
				}
				UpdateConfirmationSummary();
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				ProcessException(ex);
				this.DisableControls = true;
			}
		}

		private void BindVersions() {
			ServerUpdateVersionInfo[] versions;
			try {
				versions = ES.Services.Servers.GetServerUpdateVersions() ?? new ServerUpdateVersionInfo[0];
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				throw new InvalidOperationException(Loc("ServerUpdate.FeedLoadFailed", "The Server update feed could not be loaded."), ex);
			}

			ddlSelectVersion.Items.Clear();
			foreach (var version in versions) {
				ddlSelectVersion.Items.Add(new ListItem {
					Value = version.Version,
					Text = string.Format("{0} ({1})", version.Version, version.Source)
				});
			}

			pnlUpdateActions.Visible = ddlSelectVersion.Items.Count > 0;
			lblNoVersions.Visible = ddlSelectVersion.Items.Count == 0;
		}

		private void BindServers() {
			var servers = ES.Services.Servers.GetServers() ?? new ServerInfo[0];
			var rows = new List<ServerRow>(servers.Length);
			foreach (var server in servers) {
				string currentVersion = null;
				try {
					currentVersion = ES.Services.Servers.GetServerVersion(server.ServerId);
				} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
					// Unreachable servers are listed with an unknown version.
				}
				rows.Add(new ServerRow {
					ServerId = server.ServerId,
					ServerName = server.ServerName,
					CurrentVersion = string.IsNullOrWhiteSpace(currentVersion)
						? Loc("ServerUpdate.UnknownVersion", "unknown")
						: currentVersion
				});
			}

			ViewState[ViewStateServerRows] = rows;
			dlServers.DataSource = rows;
			dlServers.DataBind();
			tblEmptyList.Visible = rows.Count == 0;
		}

		private void UpdateConfirmationSummary() {
			var selected = GetStoredSelectedServerIds();
			lblConfirmSummary.Text = selected.Length == 0
				? string.Empty
				: string.Format("{0} {1}: {2}",
					Loc("ServerUpdate.ConfirmTarget", "Target version"),
					ddlSelectVersion.SelectedValue,
					string.Join(", ", selected.Select(GetServerName)));
		}

		private List<int> CollectCheckedServerIds() {
			var selected = new List<int>();
			foreach (DataListItem item in dlServers.Items) {
				var chkServer = (System.Web.UI.WebControls.CheckBox)item.FindControl("chkServer");
				if (chkServer != null && chkServer.Checked) {
					selected.Add(int.Parse(chkServer.Attributes["Value"]));
				}
			}
			return selected;
		}

		private int[] GetStoredSelectedServerIds() {
			return ViewState[ViewStateSelectedServers] as int[] ?? new int[0];
		}

		private string GetServerName(int serverId) {
			var rows = ViewState[ViewStateServerRows] as List<ServerRow>;
			var row = rows?.FirstOrDefault(r => r.ServerId == serverId);
			return row != null ? PortalAntiXSS.EncodeOld(row.ServerName ?? string.Empty) : "Server " + serverId;
		}

		protected void btnUpdateServers_Click(object sender, EventArgs e) {
			var selected = CollectCheckedServerIds();
			if (selected.Count == 0) {
				pnlConfirm.Visible = false;
				ShowWarningMessage("NO_SERVERS_SELECTED");
				return;
			}

			ViewState[ViewStateSelectedServers] = selected.ToArray();
			pnlResults.Visible = false;
			UpdateConfirmationSummary();
			pnlConfirm.Visible = true;
		}

		protected void btnCancelUpdate_Click(object sender, EventArgs e) {
			ViewState[ViewStateSelectedServers] = new int[0];
			pnlConfirm.Visible = false;
		}

		protected void btnConfirmUpdate_Click(object sender, EventArgs e) {
			var selected = GetStoredSelectedServerIds();
			if (selected.Length == 0) {
				pnlConfirm.Visible = false;
				return;
			}

			ServerUpdateBatchResult batch;
			try {
				batch = ES.Services.Servers.UpdateServers(selected, ddlSelectVersion.SelectedValue);
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				ProcessException(ex);
				return;
			}

			ViewState[ViewStateSelectedServers] = new int[0];
			pnlConfirm.Visible = false;

			var results = batch?.Results ?? new List<ServerUpdateServerResult>();
			rptResults.DataSource = results;
			rptResults.DataBind();
			pnlResults.Visible = true;

			var succeeded = results.Count(r => r.Status == ServerUpdateStatuses.Success);
			var skipped = results.Count(r => r.Status == ServerUpdateStatuses.Skipped);
			var failed = results.Count(r => r.Status == ServerUpdateStatuses.Failed);

			lblResultsSummary.Text = string.Format("{0} {1}, {2} {3}, {4} {5}",
				succeeded, Loc("ServerUpdate.UpdatedServers", "updated"),
				skipped, Loc("ServerUpdate.SkippedServers", "skipped"),
				failed, Loc("ServerUpdate.FailedServers", "failed"));

			if (failed == 0 && results.Count > 0) {
				ShowSuccessMessage("SERVERS_UPDATED");
			} else if (failed > 0 && succeeded + skipped > 0) {
				ShowWarningMessage("SERVERS_UPDATED");
			}
		}

		private string Loc(string key, string fallback) {
			try {
				var value = GetSharedLocalizedString(key);
				return string.IsNullOrWhiteSpace(value) ? fallback : value;
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				return fallback;
			}
		}

		protected string FormatStatus(ServerUpdateServerResult result) {
			switch (result.Status) {
				case ServerUpdateStatuses.Success: return Loc("ServerUpdate.StatusSuccess", "success");
				case ServerUpdateStatuses.Skipped: return Loc("ServerUpdate.StatusSkipped", "skipped");
				default: return Loc("ServerUpdate.StatusFailed", "failed");
			}
		}

		protected string FormatMode(ServerUpdateServerResult result) {
			if (result.Mode == ServerUpdateModes.Pulled) return Loc("ServerUpdate.ModePulled", "pulled");
			if (result.Mode == ServerUpdateModes.Pushed) return Loc("ServerUpdate.ModePushed", "pushed");
			return string.Empty;
		}

		protected string CssClassForStatus(ServerUpdateServerResult result) {
			switch (result.Status) {
				case ServerUpdateStatuses.Success: return "text-success";
				case ServerUpdateStatuses.Skipped: return "text-muted";
				default: return "text-danger";
			}
		}

		protected string Encode(string value) => PortalAntiXSS.EncodeOld(value ?? string.Empty);
	}
}