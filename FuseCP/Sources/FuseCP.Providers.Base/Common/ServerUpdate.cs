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

namespace FuseCP.Providers.Common
{
	/// <summary>
	/// Structured error codes returned by the ServerUpdate service. The Enterprise
	/// orchestrator branches on these codes (for example FEED_UNREACHABLE triggers
	/// the push fallback), so they are part of the internal contract.
	/// </summary>
	public static class ServerUpdateErrorCodes
	{
		/// <summary>The staged archive could not be downloaded because the feed was unreachable.</summary>
		public const string FeedUnreachable = "FEED_UNREACHABLE";
		/// <summary>A request parameter failed validation (URL, checksum, version).</summary>
		public const string ValidationError = "VALIDATION_ERROR";
		/// <summary>The downloaded archive does not match the published SHA-256 checksum.</summary>
		public const string ChecksumMismatch = "CHECKSUM_MISMATCH";
		/// <summary>The Server install is owned by an OS package; update via the package manager.</summary>
		public const string PackageManaged = "PACKAGE_MANAGED";
		/// <summary>Staging, spooling, or marker files could not be written.</summary>
		public const string StorageError = "STORAGE_ERROR";
		/// <summary>The archive contains an entry that is not safe to extract (zip-slip).</summary>
		public const string UnsafeArchive = "UNSAFE_ARCHIVE";
		/// <summary>No staged update is pending for the requested operation.</summary>
		public const string NoPendingUpdate = "NO_PENDING_UPDATE";
		/// <summary>Another update operation is already in progress.</summary>
		public const string Busy = "BUSY";
		/// <summary>The hosting mode could not be resolved or is not supported for self-update.</summary>
		public const string UnsupportedHosting = "UNSUPPORTED_HOSTING";
		/// <summary>The staged update requires a .NET shared framework that is not installed on this host.</summary>
		public const string RuntimePrerequisite = "RUNTIME_PREREQUISITE";
		/// <summary>Applying the staged update failed before the helper was launched.</summary>
		public const string ApplyFailed = "APPLY_FAILED";
	}

	/// <summary>Common shape of the ServerUpdate service result objects.</summary>
	public interface IServerUpdateResult
	{
		bool IsSuccess { get; set; }
		string ErrorCode { get; set; }
		string Message { get; set; }
		string Version { get; set; }
	}

	/// <summary>Result of <c>PrepareServerUpdate</c> (pull path staging).</summary>
	[Serializable]
	public class ServerUpdatePrepareResult : IServerUpdateResult
	{
		public bool IsSuccess { get; set; }
		public string ErrorCode { get; set; }
		public string Message { get; set; }
		public string Version { get; set; }
		public string StagedPath { get; set; }
	}

	/// <summary>Result of <c>BeginPushedUpdate</c> (push fallback session start).</summary>
	[Serializable]
	public class ServerUpdatePushBeginResult : IServerUpdateResult
	{
		public bool IsSuccess { get; set; }
		public string ErrorCode { get; set; }
		public string Message { get; set; }
		public string Version { get; set; }
		/// <summary>Fixed chunk size in bytes the caller must use for UploadUpdateChunk.</summary>
		public long ChunkSize { get; set; }
		/// <summary>Total archive size in bytes declared by the caller.</summary>
		public long ExpectedSize { get; set; }
	}

	/// <summary>Result of <c>UploadUpdateChunk</c> and <c>CompletePushedUpdate</c>.</summary>
	[Serializable]
	public class ServerUpdatePushResult : IServerUpdateResult
	{
		public bool IsSuccess { get; set; }
		public string ErrorCode { get; set; }
		public string Message { get; set; }
		public string Version { get; set; }
		public long ReceivedBytes { get; set; }
		public string StagedPath { get; set; }
	}

	/// <summary>Result of <c>ApplyServerUpdate</c>.</summary>
	[Serializable]
	public class ServerUpdateApplyResult : IServerUpdateResult
	{
		public bool IsSuccess { get; set; }
		public string ErrorCode { get; set; }
		public string Message { get; set; }
		public string Version { get; set; }
		/// <summary>State after the call, e.g. "apply-launched".</summary>
		public string Phase { get; set; }
		/// <summary>Absolute path of the detached helper log file.</summary>
		public string HelperLogPath { get; set; }
	}

	/// <summary>Result of <c>GetUpdateStatus</c>.</summary>
	[Serializable]
	public class ServerUpdateStatusResult
	{
		/// <summary>True when a pending or recently completed update state exists.</summary>
		public bool HasUpdate { get; set; }
		/// <summary>none | staged | applying | apply-launched | applied | failed | rolled-back.</summary>
		public string Phase { get; set; }
		public string Version { get; set; }
		public string Message { get; set; }
		public DateTime TimestampUtc { get; set; }
		public string HelperLogPath { get; set; }
	}
}