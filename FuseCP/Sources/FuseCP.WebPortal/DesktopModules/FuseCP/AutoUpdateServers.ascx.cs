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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Web.UI.WebControls;
using FuseCP.Core;
using FuseCP.Providers.Common;
using FCP = FuseCP.Core;

namespace FuseCP.Portal {
	public partial class AutoUpdateServers : FuseCPModuleBase {
		private const string ViewStateSelectedServers = "AutoUpdateServers.SelectedServers";
		private const string ViewStateSelectedLocals = "AutoUpdateServers.SelectedLocals";
		private const string ViewStateServerRows = "AutoUpdateServers.ServerRows";
		private const string ViewStateLocalHostStatuses = "AutoUpdateServers.LocalHostStatuses";
		private const string ViewStatePendingBatch = "AutoUpdateServers.PendingBatch";
		private const string SessionActiveBatch = "AutoUpdateServers.ActiveBatch";
		private const string SessionCompletedBatch = "AutoUpdateServers.CompletedBatch";
		private static readonly TimeSpan CompletedBatchRecallWindow = TimeSpan.FromMinutes(30);

		/// <summary>
		/// Portal-side registry of remote update batches currently being polled. Like the server probe
		/// coordinator this assumes a single portal worker process; viewstate already carries the batch
		/// id per user so only the snapshot memoization lives here.
		/// </summary>
		private sealed class PendingAgentBatch
		{
			public int[] ServerIds;
			public DateTime CreatedUtc = DateTime.UtcNow;
			public ServerUpdateBatchResult Snapshot;
			public DateTime SnapshotUtc;
		}

		private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PendingAgentBatch> pendingAgentBatches =
			new System.Collections.Concurrent.ConcurrentDictionary<string, PendingAgentBatch>();

		private const string InstallTypeWindows = "windows";
		private const string InstallTypeDeb = "deb";
		private const string InstallTypeRpm = "rpm";

		[Serializable]
		private class ServerRow {
			public int ServerId { get; set; }
			public string ServerName { get; set; }
			/// <summary>Display version: the probed version or the localized "unknown" placeholder.</summary>
			public string CurrentVersion { get; set; }
			/// <summary>Raw probed version (null when unreachable); used for target comparisons.</summary>
			public string DetectedVersion { get; set; }
			/// <summary>Raw package-type token: "deb", "rpm", or empty.</summary>
			public string InstallType { get; set; }
			public string InstallTypeLabel { get; set; }
			public bool CanUpdate { get; set; }
			public bool ShowPackageManagedNote { get; set; }
			public string PackageManagedNote { get; set; }
			/// <summary>True while the background probe is still within its display grace window.</summary>
			public bool IsChecking { get; set; }
			/// <summary>True when the card shows a settled (resolved or unavailable) result.</summary>
			public bool IsProbed { get; set; }
			/// <summary>Only agents with a verified version can be selected for bulk update.</summary>
			public bool IsSelectable { get; set; }
			/// <summary>Highlights the card icon green once the probe returned an actual version.</summary>
			public string ProbeIconCssClass => string.IsNullOrEmpty(DetectedVersion) ? string.Empty : "text-success";
			/// <summary>Matches the icon highlight on the role badge: green when the probe resolved a version.</summary>
			public string ProbeBadgeColorClass => string.IsNullOrEmpty(DetectedVersion) ? "bg-secondary" : "bg-success";
		}

		private enum ServerProbeState { Checking, Resolved, Unavailable }

		private sealed class ServerProbeRecord {
			public ServerProbeState State;
			public ServerInstallInfo Info;
			public DateTime UpdatedUtc;
		}

		private static readonly ConcurrentDictionary<int, ServerProbeRecord> ServerProbes =
			new ConcurrentDictionary<int, ServerProbeRecord>();
		private static readonly object ServerProbeGate = new object();
		private const int ServerProbeMaxAgeMinutes = 5;
		private static readonly TimeSpan ServerProbeDisplayGrace = TimeSpan.FromSeconds(75);

		protected void Page_Load(object sender, EventArgs e) {
			try {
				if (!IsPostBack || ViewState[ViewStateServerRows] == null) {
					if (!IsPostBack)
						ApplySavedPrereleasePreference();
					BindVersions();
					BindServers();
				}
				BindLocalHosts();
				UpdateConfirmationSummary();

				// Async batch orchestration: silent polls keep the status hidden fresh; the poller's
				// finalize postback lands on btnFinalizeBatch_Click which renders results and applies
				// any selected localhost components.
				BindRemoteBatchProgress();
				if (!IsPostBack && string.Equals(Request.QueryString["fusecpFinalize"], "1", StringComparison.Ordinal)) {
					FinalizeFromQuery(Request.QueryString["bc"]);
				} else if (!IsPostBack) {
					TryRenderRememberedResults();
				}
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				ProcessException(ex);
				this.DisableControls = true;
			}
		}

		/// <summary>
		/// Finalizes a completed batch from the poller's GET navigation: pulls remote results by id,
		/// applies any opted-in localhost components, and renders one combined table. Context arrives
		/// in the query string because viewstate is absent on navigations and this module lives under
		/// UpdatePanel where programmatic postbacks are unreliable.
		/// </summary>
		private void FinalizeFromQuery(string context) {
			var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var part in (context ?? string.Empty).Split('|')) {
				var separator = part.IndexOf(':');
				if (separator > 0 && separator < part.Length - 1)
					fields[part.Substring(0, separator)] = part.Substring(separator + 1);
			}

			var batchId = fields.TryGetValue("id", out var idValue) ? idValue : null;
			var targetVersion = fields.TryGetValue("target", out var targetValue) ? targetValue : null;
			var selectedIds = ParseCsvIntegers(fields.TryGetValue("ids", out var idsValue) ? idsValue : null);
			var localNames = (fields.TryGetValue("loc", out var locValue) ? locValue : string.Empty)
				.Split(',', StringSplitOptions.RemoveEmptyEntries);

			ViewState.Remove(ViewStatePendingBatch);
			Session.Remove(SessionActiveBatch);
			if (!string.IsNullOrEmpty(batchId))
				pendingAgentBatches.TryRemove(batchId, out _);
			hidUpdateBatchStatus.Value = string.Empty;
			hidBatchContext.Value = string.Empty;
			lblBatchProgress.Visible = false;

			ServerUpdateBatchResult batch = null;
			try {
				if (!string.IsNullOrEmpty(batchId))
					batch = ES.Services.Servers.GetUpdateBatchResults(batchId);
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				lblBatchProgress.Visible = true;
				lblBatchProgress.Text = Loc("ServerUpdate.BatchFetchFailed", "The update batch results could not be retrieved from the Enterprise service.");
			}
			batch = batch ?? new ServerUpdateBatchResult { BatchId = batchId, TargetVersion = targetVersion };

			try {
				// Localhost Core/Portal ride along after the Agents so a local restart can never
				// interrupt pending remote pushes (the Enterprise batch has fully settled by now).
				if (localNames.Length > 0 && !string.IsNullOrWhiteSpace(batch.TargetVersion)) {
					IEnumerable<LocalhostComponentStatus> statuses = null;
					try {
						statuses = ES.Services.Servers.GetLocalHostUpdateStatusesWithPrereleases(chkIncludePrereleases.Checked);
					} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
						statuses = null;
					}
					if (statuses != null) {
						var wanted = new HashSet<string>(localNames, StringComparer.OrdinalIgnoreCase);
						foreach (var plan in statuses.Where(s => s != null && s.Detected &&
							!string.IsNullOrWhiteSpace(s.Component) && wanted.Contains(s.Component))) {
							batch.Results.Add(RunLocalUpdateResult(plan, batch.TargetVersion));
						}
					}
				}

				ShowBatchResults(batch);
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				lblBatchProgress.Visible = true;
				lblBatchProgress.Text = Loc("ServerUpdate.BatchRenderFailed", "The update results could not be rendered.") + ": " + ex.Message;
			}

			// Updated servers must re-probe on the next load instead of showing cached descriptors.
			InvalidateServerProbes(selectedIds);
			BindLocalHosts();
		}

		private static int[] ParseCsvIntegers(string value) {
			if (string.IsNullOrWhiteSpace(value))
				return new int[0];
			return value.Split(',', StringSplitOptions.RemoveEmptyEntries)
				.Select(part => int.TryParse(part, out var id) ? id : 0)
				.Where(id => id != 0)
				.ToArray();
		}

		#region Remembered preferences (panel-wide SystemSettings)

		private void ApplySavedPrereleasePreference() {
			chkIncludePrereleases.Checked =
				GetAutoUpdateSettings()[FCP.SystemSettings.AUTO_UPDATE_INCLUDE_PRERELEASES_KEY] == "1";
		}

		private FCP.SystemSettings GetAutoUpdateSettings() {
			try {
				return ES.Services.System.GetSystemSettings(FCP.SystemSettings.AUTO_UPDATE_SETTINGS) ?? FCP.SystemSettings.Empty;
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				// Remembering preferences is best-effort; fall back to defaults when unavailable.
				return FCP.SystemSettings.Empty;
			}
		}

		private void SaveAutoUpdateSetting(string key, string value) {
			try {
				var settings = GetAutoUpdateSettings();
				settings[key] = value;
				ES.Services.System.SetSystemSettings(FCP.SystemSettings.AUTO_UPDATE_SETTINGS, settings);
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				// Remembering preferences is best-effort; never fail the page over it.
			}
		}

		#endregion

		private void BindLocalHosts() {
			LocalhostComponentStatus[] statuses;
			try {
				statuses = ES.Services.Servers.GetLocalHostUpdateStatusesWithPrereleases(chkIncludePrereleases.Checked) ?? new LocalhostComponentStatus[0];
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				throw new InvalidOperationException(Loc("ServerUpdate.FeedLoadFailed", "The Server update feed could not be loaded."), ex);
			}

			FillLocalHostCard(statuses.FirstOrDefault(s => string.Equals(s.Component, "core", StringComparison.OrdinalIgnoreCase)),
				lblLocalCoreInfo, lblLocalCoreInstallType, lblLocalCoreStatus, btnUpdateLocalCore, chkLocalCore);
			FillLocalHostCard(statuses.FirstOrDefault(s => string.Equals(s.Component, "portal", StringComparison.OrdinalIgnoreCase)),
				lblLocalPortalInfo, lblLocalPortalInstallType, lblLocalPortalStatus, btnUpdateLocalPortal, chkLocalPortal);

			// Tracked so the bulk-update confirmation can offer local Core/Portal updates at the selected version.
			ViewState[ViewStateLocalHostStatuses] = statuses.ToList();
		}

		private void FillLocalHostCard(LocalhostComponentStatus status, Label infoLabel, Label installTypeLabel,
			Label statusLabel, Button updateButton, CheckBox includeCheckbox) {
			if (updateButton != null) {
				updateButton.Visible = false;
				updateButton.Enabled = true;
			}
			if (installTypeLabel != null) {
				installTypeLabel.Visible = status != null && status.Detected;
				installTypeLabel.Text = status == null ? string.Empty : GetInstallTypeLabel(status.InstallType, GetHostingPlatformHint(status.HostingMode));
			}
			if (infoLabel == null || statusLabel == null) {
				ApplyIncludeCheckbox(includeCheckbox, detected: false, hasTarget: false, desiredCheck: false);
				return;
			}
			if (status == null) {
				infoLabel.Text = Loc("ServerUpdate.LocalNotDetected", "Not detected on this machine.");
				statusLabel.Text = string.Empty;
				ApplyIncludeCheckbox(includeCheckbox, detected: false, hasTarget: false, desiredCheck: false);
				return;
			}

			infoLabel.Text = string.Format("{0}: {1}",
				Loc("ServerUpdate.CurrentVersionLabel", "Current version"),
				string.IsNullOrWhiteSpace(status.CurrentVersion) ? Loc("ServerUpdate.UnknownVersion", "unknown") : status.CurrentVersion);

			if (!string.IsNullOrWhiteSpace(status.UnavailableReason)) {
				statusLabel.Text = status.UnavailableReason;
				// Detected but not updatable here (e.g. source checkout): show the control disabled so
				// the bulk-update scope stays visible instead of vanishing.
				ApplyIncludeCheckbox(includeCheckbox, detected: status.Detected, hasTarget: false, desiredCheck: false);
				return;
			}

			if (!string.IsNullOrWhiteSpace(status.UpdateMessage)) {
				statusLabel.Text = status.UpdateMessage;
			}

			var hasTarget = !string.IsNullOrWhiteSpace(status.TargetVersion);
			if (hasTarget) {
				if (updateButton != null) {
					updateButton.Visible = true;
					updateButton.CommandArgument = status.TargetVersion;
				}
				string packageType = GetPackageTypeLabel(status.TargetFileName);
				statusLabel.Text = (statusLabel.Text.Length > 0 ? statusLabel.Text + " " : string.Empty) +
					string.Format("{0} {1}{2}{3}",
						Loc("ServerUpdate.AvailableTarget", "Available:"),
						status.TargetVersion,
						status.TargetIsPreRelease ? " (" + GetPreReleaseKindLabel(status.TargetVersion) + ")" : string.Empty,
						string.IsNullOrEmpty(packageType) ? string.Empty : " " + packageType);
			}

			// Pre-checked whenever an update target exists and the currently selected version differs
			// from what is installed; switching versions re-evaluates via the state-flip detection below.
			var selectedVersion = ddlSelectVersion.Items.Count > 0 ? ddlSelectVersion.SelectedValue : null;
			var desiredCheck = hasTarget && !string.IsNullOrWhiteSpace(selectedVersion) &&
				!ServerVersionCompare.VersionsMatch(status.CurrentVersion ?? string.Empty, selectedVersion);

			ApplyIncludeCheckbox(includeCheckbox, detected: status.Detected, hasTarget: hasTarget, desiredCheck: desiredCheck);
		}

		/// <summary>
		/// Keeps the "Include in Update Servers" checkbox visible for every detected component while
		/// interactive only when an update target exists. The checked default follows target/version
		/// mismatch and is rewritten solely when that state flips, so viewstate preserves the user's
		/// manual choice across other postbacks.
		/// </summary>
		private void ApplyIncludeCheckbox(CheckBox includeCheckbox, bool detected, bool hasTarget, bool desiredCheck) {
			if (includeCheckbox == null)
				return;
			includeCheckbox.Visible = detected;
			includeCheckbox.Enabled = hasTarget;
			var eligibilityKey = "AutoUpdateServers.LocalEligibility." + includeCheckbox.ID;
			var previous = ViewState[eligibilityKey] as string;
			var current = desiredCheck ? "1" : "0";
			if (previous == null || previous != current) {
				includeCheckbox.Checked = desiredCheck;
				ViewState[eligibilityKey] = current;
			}
		}

		private string GetPackageTypeLabel(string fileName) {
			if (string.IsNullOrWhiteSpace(fileName))
				return null;
			switch (System.IO.Path.GetExtension(fileName).ToLowerInvariant()) {
				case ".zip": return Loc("ServerUpdate.PackageTypeZip", "ZIP update");
				case ".7z": return Loc("ServerUpdate.PackageType7z", "7z package");
				case ".deb": return Loc("ServerUpdate.PackageTypeDeb", "DEB package");
				case ".rpm": return Loc("ServerUpdate.PackageTypeRpm", "RPM package");
				default: return null;
			}
		}

		private static string GetHostingPlatformHint(string hostingMode) {
			switch ((hostingMode ?? string.Empty).Trim().ToLowerInvariant()) {
				case "systemd": return "linux";
				case "iis":
				case "service": return "windows";
				default: return null;
			}
		}

		private string GetInstallTypeLabel(string installType, string osPlatform) {
			switch ((installType ?? string.Empty).Trim().ToLowerInvariant()) {
				case InstallTypeDeb: return Loc("ServerUpdate.InstallTypeLinuxDeb", "Linux - DEB");
				case InstallTypeRpm: return Loc("ServerUpdate.InstallTypeLinuxRpm", "Linux - RPM");
				case InstallTypeWindows: return Loc("ServerUpdate.InstallTypeWindows", "Windows");
			}
			if (string.Equals(osPlatform, "linux", StringComparison.OrdinalIgnoreCase))
				return Loc("ServerUpdate.InstallTypeLinux", "Linux");
			if (string.Equals(osPlatform, InstallTypeWindows, StringComparison.OrdinalIgnoreCase))
				return Loc("ServerUpdate.InstallTypeWindows", "Windows");
			return Loc("ServerUpdate.InstallTypeUnknown", "unknown");
		}

		protected void btnUpdateLocalCore_Click(object sender, EventArgs e) {
			UpdateLocalHostComponent("core");
		}

		protected void btnUpdateLocalPortal_Click(object sender, EventArgs e) {
			UpdateLocalHostComponent("portal");
		}

		private void UpdateLocalHostComponent(string component) {
			var button = component == "core" ? btnUpdateLocalCore : btnUpdateLocalPortal;
			var targetVersion = button.CommandArgument as string;
			if (string.IsNullOrWhiteSpace(targetVersion))
				return;

			button.Enabled = false;
			try {
				var result = ES.Services.Servers.UpdateLocalHostWithPrereleases(component, targetVersion, chkIncludePrereleases.Checked);
				if (result != null && !string.IsNullOrWhiteSpace(result.UnavailableReason))
					throw new InvalidOperationException(result.UnavailableReason);
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				ProcessException(ex);
			}
			BindLocalHosts();
		}

		private void BindVersions() {
			ServerUpdateVersionInfo[] versions;
			try {
				versions = ES.Services.Servers.GetServerUpdateVersionsWithPrereleases(chkIncludePrereleases.Checked) ?? new ServerUpdateVersionInfo[0];
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				throw new InvalidOperationException(Loc("ServerUpdate.FeedLoadFailed", "The Server update feed could not be loaded."), ex);
			}

			ddlSelectVersion.Items.Clear();
			foreach (var version in versions) {
				ddlSelectVersion.Items.Add(new ListItem {
					Value = version.Version,
					Text = FormatVersionItemText(version)
				});
			}

			RestoreSelectedVersion();

			// No panel wrapping the version row: WebFormsForCore misplaces composite server controls
			// nested in static card markup, so the row stays visible and empty-feed states rely on
			// lblNoVersions plus the null/empty guards in the update handlers.
			lblNoVersions.Visible = ddlSelectVersion.Items.Count == 0;
		}

		private string FormatVersionItemText(ServerUpdateVersionInfo version) {
			var details = new List<string>();
			if (version.ReleasedUtc.HasValue)
				details.Add(version.ReleasedUtc.Value.ToString("dd MMMM yyyy", CultureInfo.InvariantCulture));
			if (version.IsPreRelease)
				details.Add(GetPreReleaseKindLabel(version.Version));
			return details.Count == 0
				? version.Version
				: version.Version + " (" + string.Join(", ", details) + ")";
		}

		/// <summary>Distinguishes prerelease channels in UI text; unknown or stable flavors keep the generic label.</summary>
		private string GetPreReleaseKindLabel(string versionText) {
			switch (ServerVersionCompare.GetPreReleaseChannel(versionText)) {
				case "rc": return Loc("ServerUpdate.ReleaseCandidateLabel", "release candidate");
				default: return Loc("ServerUpdate.PreReleaseLabel", "pre-release");
			}
		}

		private void RestoreSelectedVersion() {
			if (ddlSelectVersion.Items.Count == 0)
				return;

			var saved = GetAutoUpdateSettings()[FCP.SystemSettings.AUTO_UPDATE_SELECTED_TARGET_VERSION_KEY];
			if (!string.IsNullOrWhiteSpace(saved)) {
				foreach (ListItem item in ddlSelectVersion.Items) {
					if (string.Equals(item.Value, saved, StringComparison.Ordinal)) {
						ddlSelectVersion.ClearSelection();
						item.Selected = true;
						return;
					}
				}
			}
		}

		protected void chkIncludePrereleases_CheckedChanged(object sender, EventArgs e) {
			SaveAutoUpdateSetting(FCP.SystemSettings.AUTO_UPDATE_INCLUDE_PRERELEASES_KEY, chkIncludePrereleases.Checked ? "1" : "0");
			ViewState[ViewStateSelectedServers] = new int[0];
			pnlConfirm.Visible = false;
			pnlResults.Visible = false;
			BindVersions();
			// The toggle does not change probed server data; refresh button availability against
			// the (possibly refiltered) selection instead of re-probing every Agent.
			RefreshServerUpdateButtons();
			BindLocalHosts();
			UpdateConfirmationSummary();
		}

		protected void ddlSelectVersion_SelectedIndexChanged(object sender, EventArgs e) {
			SaveAutoUpdateSetting(FCP.SystemSettings.AUTO_UPDATE_SELECTED_TARGET_VERSION_KEY, ddlSelectVersion.SelectedValue ?? string.Empty);
			ViewState[ViewStateSelectedServers] = new int[0];
			pnlConfirm.Visible = false;
			RefreshServerUpdateButtons();
			UpdateConfirmationSummary();
		}

		protected void btnRefreshFeed_Click(object sender, EventArgs e) {
			var button = (Button)sender;
			button.Enabled = false;
			try {
				var count = ES.Services.Servers.RefreshServerUpdateFeed();
				lblFeedStatus.Visible = true;
				lblFeedStatus.Text = string.Format(Loc("ServerUpdate.FeedRefreshedFormat", "Feed refreshed at {0}: {1} version(s) listed."),
					DateTime.Now.ToString("HH:mm:ss"), count);
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				ProcessException(ex);
				button.Enabled = true;
				return;
			}
			button.Enabled = true;

			// Force fresh feed data and a full re-probe of every server descriptor.
			ExpireAllServerProbes();
			BindVersions();
			BindLocalHosts();
			BindServers();
			UpdateConfirmationSummary();
		}

		private void BindServers() {
			var servers = ES.Services.Servers.GetServers() ?? new ServerInfo[0];
			var targetVersion = ddlSelectVersion.Items.Count > 0 ? ddlSelectVersion.SelectedValue : null;

			EnsureServerProbesStarted(servers.Select(s => s.ServerId));

			var rows = new List<ServerRow>(servers.Length);
			foreach (var server in servers) {
				rows.Add(BuildServerRow(server, targetVersion));
			}

			ViewState[ViewStateServerRows] = rows;
			dlServers.DataSource = rows;
			dlServers.DataBind();
			tblEmptyList.Visible = rows.Count == 0;
			hidPendingProbes.Value = PendingProbeCount.ToString(CultureInfo.InvariantCulture);
		}

		private ServerRow BuildServerRow(ServerInfo server, string targetVersion) {
			ServerProbeRecord record = null;
			lock (ServerProbeGate) {
				ServerProbes.TryGetValue(server.ServerId, out record);
			}

			var row = new ServerRow {
				ServerId = server.ServerId,
				ServerName = server.ServerName
			};

			if (record != null && record.State == ServerProbeState.Resolved) {
				var info = record.Info;
				var currentVersion = info.Version;
				row.IsProbed = true;
				row.IsSelectable = true;
				row.DetectedVersion = string.IsNullOrWhiteSpace(currentVersion) ? null : currentVersion;
				row.CurrentVersion = string.IsNullOrWhiteSpace(currentVersion)
					? Loc("ServerUpdate.UnknownVersion", "unknown")
					: currentVersion;
				row.InstallType = (info.PackageType ?? string.Empty).Trim().ToLowerInvariant();
				row.InstallTypeLabel = GetInstallTypeLabel(row.InstallType, info.OsPlatform);
				ApplyUpdateAvailability(row, targetVersion);
				return row;
			}

			bool settled = record != null && record.State == ServerProbeState.Unavailable;
			bool stillChecking = record != null && record.State == ServerProbeState.Checking &&
				(DateTime.UtcNow - record.UpdatedUtc) <= ServerProbeDisplayGrace;

			if (stillChecking) {
				row.IsChecking = true;
				return row;
			}

			// Unavailable, or still probing past the display grace window: show the placeholder.
			row.IsProbed = true;
			row.CurrentVersion = Loc("ServerUpdate.UnknownVersion", "unknown");
			row.InstallTypeLabel = GetInstallTypeLabel(string.Empty, null);
			return row;
		}

		/// <summary>
		/// Registers and dispatches detached probes for servers without a fresh result. Background
		/// tasks inherit the request's CallContext/AsyncLocal state (HttpContext, principal), so the
		/// Enterprise account checks inside the probe run under the same authorization as the page.
		/// </summary>
		private static void EnsureServerProbesStarted(IEnumerable<int> serverIds) {
			if (serverIds == null) return;

			// Warm the request-scoped proxy and auth-ticket caches on this thread so detached
			// probes only ever read them concurrently.
			_ = ES.Services.AuthTicket;
			_ = ES.Services.Servers;

			var toStart = new List<int>();
			lock (ServerProbeGate) {
				var now = DateTime.UtcNow;
				foreach (var serverId in serverIds.Distinct()) {
					if (ServerProbes.TryGetValue(serverId, out var record)) {
						if (record.State == ServerProbeState.Checking)
							continue; // a probe is already in flight
						if ((now - record.UpdatedUtc) < TimeSpan.FromMinutes(ServerProbeMaxAgeMinutes))
							continue; // the existing result is still fresh
					}
					ServerProbes[serverId] = new ServerProbeRecord { State = ServerProbeState.Checking, UpdatedUtc = now };
					toStart.Add(serverId);
				}
			}

			foreach (var serverId in toStart) {
				var id = serverId;
				_ = Task.Run(() => {
					ServerInstallInfo info = null;
					try {
						info = ES.Services.Servers.GetServerInstallInfo(id);
					} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
						// Detached probes degrade to "unavailable"; the page never observes this.
					}
					lock (ServerProbeGate) {
						ServerProbes[id] = new ServerProbeRecord {
							State = info != null && !string.IsNullOrWhiteSpace(info.Version)
								? ServerProbeState.Resolved
								: ServerProbeState.Unavailable,
							Info = info,
							UpdatedUtc = DateTime.UtcNow
						};
					}
				});
			}
		}

		private static void InvalidateServerProbes(IEnumerable<int> serverIds) {
			if (serverIds == null) return;
			lock (ServerProbeGate) {
				foreach (var serverId in serverIds.Distinct())
					ServerProbes.TryRemove(serverId, out _);
			}
		}

		private static void ExpireAllServerProbes() {
			lock (ServerProbeGate) {
				ServerProbes.Clear();
			}
		}

		private static int PendingProbeCount {
			get {
				lock (ServerProbeGate) {
					var count = 0;
					foreach (var record in ServerProbes.Values) {
						if (record.State == ServerProbeState.Checking) count++;
					}
					return count;
				}
			}
		}

		private void ApplyUpdateAvailability(ServerRow row, string targetVersion) {
			var outdated = !string.IsNullOrWhiteSpace(targetVersion) &&
				!ServerVersionCompare.VersionsMatch(row.DetectedVersion ?? string.Empty, targetVersion);
			row.CanUpdate = outdated && row.InstallType != InstallTypeDeb && row.InstallType != InstallTypeRpm;
			row.ShowPackageManagedNote = outdated && (row.InstallType == InstallTypeDeb || row.InstallType == InstallTypeRpm);
			row.PackageManagedNote = row.InstallType == InstallTypeRpm
				? Loc("ServerUpdate.PackageManagedRpmNote", "Managed by an RPM package; update it via your package manager.")
				: Loc("ServerUpdate.PackageManagedDebNote", "Managed by a DEB package; update it via your package manager.");
		}

		/// <summary>Re-evaluates the per-server buttons against the newly selected target without re-probing the Servers.</summary>
		private void RefreshServerUpdateButtons() {
			var rows = ViewState[ViewStateServerRows] as List<ServerRow>;
			if (rows == null)
				return;

			var targetVersion = ddlSelectVersion.Items.Count > 0 ? ddlSelectVersion.SelectedValue : null;
			foreach (DataListItem item in dlServers.Items) {
				var chkServer = (CheckBox)item.FindControl("chkServer");
				if (chkServer == null)
					continue;
				int serverId;
				if (!int.TryParse(chkServer.Attributes["Value"], out serverId))
					continue;
				var row = rows.FirstOrDefault(r => r.ServerId == serverId);
				if (row == null)
					continue;

				ApplyUpdateAvailability(row, targetVersion);

				var updateButton = (Button)item.FindControl("btnUpdateServer");
				if (updateButton != null)
					updateButton.Visible = row.CanUpdate;
				var noteLabel = (Label)item.FindControl("lblPackageManagedNote");
				if (noteLabel != null) {
					noteLabel.Visible = row.ShowPackageManagedNote;
					noteLabel.Text = row.PackageManagedNote;
				}
			}
		}

		protected void btnUpdateSingleServer_Click(object sender, EventArgs e) {
			var button = (Button)sender;
			int serverId;
			if (!int.TryParse(button.CommandArgument, out serverId))
				return;

			var targetVersion = ddlSelectVersion.SelectedValue;
			if (string.IsNullOrWhiteSpace(targetVersion))
				return;

			button.Enabled = false;
			ServerUpdateBatchResult batch;
			try {
				batch = ES.Services.Servers.UpdateServersWithPrereleases(new[] { serverId }, targetVersion, chkIncludePrereleases.Checked);
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				ProcessException(ex);
				button.Enabled = true;
				return;
			}
			button.Enabled = true;

			ViewState[ViewStateSelectedServers] = new int[0];
			pnlConfirm.Visible = false;
			ShowBatchResults(batch);

			InvalidateServerProbes(new[] { serverId });
			BindServers();
			UpdateConfirmationSummary();
		}

		private void UpdateConfirmationSummary() {
			var selected = GetStoredSelectedServerIds();
			var locals = ResolveSelectedLocalStatuses(GetStoredSelectedLocals());

			if (selected.Length == 0 && locals.Count == 0) {
				lblConfirmSummary.Text = string.Empty;
				return;
			}

			var summary = selected.Length > 0
				? string.Format("{0} {1}: {2}",
					Loc("ServerUpdate.ConfirmTarget", "Target version"),
					ddlSelectVersion.SelectedValue,
					string.Join(", ", selected.Select(GetServerName)))
				: string.Format("{0} {1}",
					Loc("ServerUpdate.ConfirmTarget", "Target version"),
					ddlSelectVersion.SelectedValue);

			if (locals.Count > 0) {
				summary += string.Format(Loc("ServerUpdate.ConfirmIncludesLocal", ", plus local {0}"),
					string.Join(" & ", locals.Select(GetLocalDisplayName)));
			}
			lblConfirmSummary.Text = summary;
		}

		/// <summary>Localhost components the user opted into the bulk update via their card checkboxes.</summary>
		private List<string> CollectCheckedLocalComponents() {
			var selected = new List<string>();
			if (chkLocalCore.Visible && chkLocalCore.Checked) selected.Add("core");
			if (chkLocalPortal.Visible && chkLocalPortal.Checked) selected.Add("portal");
			return selected;
		}

		private List<LocalhostComponentStatus> ResolveSelectedLocalStatuses(IEnumerable<string> components) {
			var statuses = ViewState[ViewStateLocalHostStatuses] as List<LocalhostComponentStatus>;
			if (statuses == null || components == null)
				return new List<LocalhostComponentStatus>();
			var wanted = new HashSet<string>(components, StringComparer.OrdinalIgnoreCase);
			return statuses.Where(s => s != null && s.Detected &&
				!string.IsNullOrWhiteSpace(s.Component) && wanted.Contains(s.Component)).ToList();
		}

		private string[] GetStoredSelectedLocals() {
			return ViewState[ViewStateSelectedLocals] as string[] ?? new string[0];
		}

		private static string GetLocalDisplayName(LocalhostComponentStatus status) =>
			string.IsNullOrWhiteSpace(status.DisplayName) ? status.Component : status.DisplayName;

		/// <summary>Applies one localhost component update at the batch target and maps the outcome onto a result row.</summary>
		private ServerUpdateServerResult RunLocalUpdateResult(LocalhostComponentStatus plan, string targetVersion) {
			var result = new ServerUpdateServerResult {
				ServerId = 0,
				ServerName = GetLocalDisplayName(plan),
				CurrentVersion = string.IsNullOrWhiteSpace(plan.CurrentVersion)
					? Loc("ServerUpdate.UnknownVersion", "unknown")
					: plan.CurrentVersion,
				TargetVersion = targetVersion,
				Mode = string.Empty
			};
			try {
				var updated = ES.Services.Servers.UpdateLocalHostWithPrereleases(plan.Component, targetVersion, chkIncludePrereleases.Checked);
				if (updated != null && !string.IsNullOrWhiteSpace(updated.UnavailableReason)) {
					result.Status = ServerUpdateStatuses.Failed;
					result.Message = updated.UnavailableReason;
				} else {
					result.Status = ServerUpdateStatuses.Success;
					result.Message = updated?.UpdateMessage ?? string.Empty;
				}
			} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
				result.Status = ServerUpdateStatuses.Failed;
				result.Message = ex.Message;
			}
			return result;
		}

		private List<int> CollectCheckedServerIds() {
			var selected = new List<int>();
			foreach (DataListItem item in dlServers.Items) {
				var chkServer = (CheckBox)item.FindControl("chkServer");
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
			var locals = CollectCheckedLocalComponents();
			if (selected.Count == 0 && locals.Count == 0) {
				pnlConfirm.Visible = false;
				ShowWarningMessage("NO_SERVERS_SELECTED");
				return;
			}

			ViewState[ViewStateSelectedServers] = selected.ToArray();
			ViewState[ViewStateSelectedLocals] = locals.ToArray();
			pnlResults.Visible = false;
			UpdateConfirmationSummary();
			pnlConfirm.Visible = true;
		}

		protected void btnCancelUpdate_Click(object sender, EventArgs e) {
			ViewState[ViewStateSelectedServers] = new int[0];
			ViewState[ViewStateSelectedLocals] = new string[0];
			pnlConfirm.Visible = false;
		}

		protected void btnConfirmUpdate_Click(object sender, EventArgs e) {
			var selected = GetStoredSelectedServerIds();
			var targetVersion = ddlSelectVersion.Items.Count > 0 ? ddlSelectVersion.SelectedValue : null;
			var locals = ResolveSelectedLocalStatuses(GetStoredSelectedLocals());
			if (string.IsNullOrWhiteSpace(targetVersion) || (selected.Length == 0 && locals.Count == 0)) {
				pnlConfirm.Visible = false;
				return;
			}

			pnlConfirm.Visible = false;

			if (selected.Length > 0) {
				// Agents run asynchronously on the Enterprise worker so large fleets never hold an HTTP
				// request open; the status poller finishes via a context-carrying GET navigation.
				try {
					var batchId = ES.Services.Servers.StartUpdateServersBatch(selected, targetVersion, chkIncludePrereleases.Checked);
					pendingAgentBatches[batchId] = new PendingAgentBatch { ServerIds = selected };
					ViewState[ViewStatePendingBatch] = batchId;
					Session[SessionActiveBatch] = batchId;
					// Seed the polling token in this very response; without it the client poller's
					// first tick would see the idle default and never begin fetching.
					hidUpdateBatchStatus.Value = "pending";
					hidBatchContext.Value = string.Join("|",
						"id:" + batchId,
						"ids:" + string.Join(",", selected),
						"target:" + targetVersion,
						"loc:" + string.Join(",", locals.Select(GetLocalDisplayName)));
					lblBatchProgress.Visible = true;
					lblBatchProgress.Text = string.Format(
						Loc("ServerUpdate.BatchStartedFormat", "Updating {0} Servers to {1}; live progress is available under Serveradmin \u203a Tasks."),
						selected.Length, targetVersion);
				} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
					ProcessException(ex);
				}
				return;
			}

			// Locals-only batches keep the synchronous flow: each component restarts this host, so
			// there is nothing to poll and ordering must stay inside one request.
			var batch = new ServerUpdateBatchResult { TargetVersion = targetVersion };
			foreach (var plan in locals) {
				batch.Results.Add(RunLocalUpdateResult(plan, targetVersion));
			}
			ViewState[ViewStateSelectedLocals] = new string[0];
			ShowBatchResults(batch);
			BindLocalHosts();
		}

		/// <summary>Refreshes the polling status hidden and the progress label from the memoized remote snapshot.</summary>
		private void BindRemoteBatchProgress() {
			hidUpdateBatchStatus.Value = string.Empty;

			// The status poller performs silent GET fetches, which carry no viewstate; the session-scoped
			// batch id bridges them (a process-wide "latest entry" fallback would leak stale batches from
			// other sessions/administrators into unrelated page loads).
			var batchId = ViewState[ViewStatePendingBatch] as string;
			if (string.IsNullOrEmpty(batchId))
				batchId = Session?[SessionActiveBatch] as string;
			if (!string.IsNullOrEmpty(batchId) && !pendingAgentBatches.ContainsKey(batchId)) {
				// Registry lost it (process recycle): drop the dead reference everywhere.
				Session?.Remove(SessionActiveBatch);
				ViewState.Remove(ViewStatePendingBatch);
				return;
			}
			if (string.IsNullOrEmpty(batchId))
				return;

			if (!pendingAgentBatches.TryGetValue(batchId, out var record)) {
				ViewState.Remove(ViewStatePendingBatch);
				lblBatchProgress.Visible = false;
				return;
			}

			if (record.Snapshot == null || (DateTime.UtcNow - record.SnapshotUtc) >= TimeSpan.FromSeconds(2)) {
				try {
					record.Snapshot = ES.Services.Servers.GetUpdateBatchResults(batchId);
					record.SnapshotUtc = DateTime.UtcNow;
				} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
					// Transient Enterprise hiccup: announce "pending" so the poller keeps ticking,
					// otherwise the empty default would silence it permanently.
					hidUpdateBatchStatus.Value = "pending";
					return;
				}
			}

			var snapshot = record.Snapshot;
			if (snapshot != null && snapshot.CompletedUtc != default(DateTime)) {
				hidUpdateBatchStatus.Value = "complete";
				return;
			}

			var total = record.ServerIds?.Length ?? 0;
			var settled = snapshot?.Results?.Count ?? 0;
			lblBatchProgress.Visible = true;
			lblBatchProgress.Text = string.Format(
				Loc("ServerUpdate.BatchRunningFormat", "Updating Servers... ({0} of {1} settled)"), settled, total);
			hidUpdateBatchStatus.Value = "pending";
		}

		private sealed class CompletedBatchRecall
		{
			public ServerUpdateBatchResult Batch;
			public DateTime StampUtc;
		}

		/// <summary>Re-renders a recently finalized batch on plain GETs within the recall window.</summary>
		private void TryRenderRememberedResults() {
			var recall = Session[SessionCompletedBatch] as CompletedBatchRecall;
			if (recall == null || recall.Batch == null)
				return;
			if (DateTime.UtcNow - recall.StampUtc > CompletedBatchRecallWindow) {
				Session.Remove(SessionCompletedBatch);
				return;
			}
			ShowBatchResults(recall.Batch);
		}

		private void ShowBatchResults(ServerUpdateBatchResult batch) {
			var results = batch?.Results ?? new List<ServerUpdateServerResult>();
			rptResults.DataSource = results;
			rptResults.DataBind();
			pnlResults.Visible = true;

			// Remember the outcome in-session so plain refreshes re-render it instead of losing
			// the table when the volatile process registry drops the batch.
			if (batch != null && results.Count > 0) {
				try {
					Session[SessionCompletedBatch] = new CompletedBatchRecall { Batch = batch, StampUtc = DateTime.UtcNow };
				} catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException)) {
					// Session recall is best-effort; the render above already showed the results.
				}
			}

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

		protected string Loc(string key, string fallback) {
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