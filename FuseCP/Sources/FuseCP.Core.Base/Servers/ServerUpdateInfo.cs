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

namespace FuseCP.Core
{
	/// <summary>
	/// One Server update artifact offered by the release feed chain. The download URL is
	/// pinned to the resolved manifest (HTTPS only) and the SHA-256 checksum is mandatory.
	/// </summary>
	[Serializable]
	public class ServerUpdateVersionInfo
	{
		/// <summary>Release version as published by the feed, e.g. "v1.2.3".</summary>
		public string Version { get; set; }
		/// <summary>Supplying source: "github" or "mirror".</summary>
		public string Source { get; set; }
		/// <summary>Artifact file name inside the release, e.g. "FuseCP-Server-Update.zip".</summary>
		public string FileName { get; set; }
		/// <summary>Pinned absolute HTTPS download URL of the artifact.</summary>
		public string DownloadUrl { get; set; }
		/// <summary>Mandatory SHA-256 checksum (64 hex characters) of the artifact.</summary>
		public string Sha256 { get; set; }
		/// <summary>True when the artifact comes from updateFile/updateSha256, false for the full package.</summary>
		public bool IsUpdateArtifact { get; set; }
		/// <summary>True when the release tag is a prerelease (e.g. "v2.0.0-beta.1").</summary>
		public bool IsPreRelease { get; set; }
		/// <summary>Publish date of the release as reported by the feed source; null when the source provides no date (e.g. the stable mirror).</summary>
		public DateTime? ReleasedUtc { get; set; }
		/// <summary>Release component code this artifact updates: "agent", "core", or "portal". Defaults to "agent" for backward compatibility.</summary>
		public string Component { get; set; } = "agent";
	}

	/// <summary>Status of one updatable component installed on the Enterprise machine (Core or Portal).</summary>
	[Serializable]
	public class LocalhostComponentStatus
	{
		public string Component { get; set; }
		public string DisplayName { get; set; }
		/// <summary>False when the component's assemblies were not detected on this machine.</summary>
		public bool Detected { get; set; }
		/// <summary>Reason the component is unavailable (not detected, source tree, unsupported artifact, etc.).</summary>
		public string UnavailableReason { get; set; }
		/// <summary>Installed assembly file version, e.g. "2.0.0.0".</summary>
		public string CurrentVersion { get; set; }
		/// <summary>"iis", "service", "systemd", or "" when unknown.</summary>
		public string HostingMode { get; set; }
		/// <summary>Install system token: "windows", "deb", "rpm", or empty when unknown/not detected.</summary>
		public string InstallType { get; set; }
		public string ResolvedInstallDirectory { get; set; }
		/// <summary>Highest feed version newer than the installed one that this host can apply.</summary>
		public string TargetVersion { get; set; }
		public string TargetFileName { get; set; }
		public bool TargetIsPreRelease { get; set; }
		/// <summary>Phase of a pending/applied operation: none, staged, apply-launched, applied, failed, rolled-back.</summary>
		public string UpdatePhase { get; set; }
		public string UpdateMessage { get; set; }
	}

	/// <summary>Per-server outcome of a Server update batch.</summary>
	[Serializable]
	public class ServerUpdateServerResult
	{
		public int ServerId { get; set; }
		public string ServerName { get; set; }
		/// <summary>One of the <see cref="ServerUpdateStatuses"/> constants.</summary>
		public string Status { get; set; }
		/// <summary>One of the <see cref="ServerUpdateModes"/> constants, empty when not applicable.</summary>
		public string Mode { get; set; }
		/// <summary>Version reported by the Server before the update ("unknown" when unreachable).</summary>
		public string CurrentVersion { get; set; }
		public string TargetVersion { get; set; }
		public string Message { get; set; }
	}

	public static class ServerUpdateStatuses
	{
		public const string Success = "success";
		public const string Skipped = "skipped";
		public const string Failed = "failed";
	}

	public static class ServerUpdateModes
	{
		public const string Pulled = "pulled";
		public const string Pushed = "pushed";
	}

	/// <summary>Structured result of the admin-initiated Server update batch.</summary>
	[Serializable]
	public class ServerUpdateBatchResult
	{
		/// <summary>Identifier assigned when an asynchronous batch was started; empty for legacy synchronous batches.</summary>
		public string BatchId { get; set; }
		public string TargetVersion { get; set; }
		public DateTime StartedUtc { get; set; }
		public DateTime CompletedUtc { get; set; }
		public List<ServerUpdateServerResult> Results { get; set; } = new List<ServerUpdateServerResult>();
	}
}