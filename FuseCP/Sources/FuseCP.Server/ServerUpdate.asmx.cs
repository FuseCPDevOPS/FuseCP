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

using System.ComponentModel;
using FuseCP.Providers.Common;
using FuseCP.Server.Code;
using FuseCP.Web.Services;

namespace FuseCP.Server
{
	/// <summary>
	/// Authenticated Server self-update surface used by the Enterprise orchestrator
	/// (pull staging, chunked push fallback, detached swap apply, and status polling).
	/// The ServerPolicy attribute enforces the same request authentication as the other
	/// Enterprise-to-Server provider calls (HMAC v2 with legacy password fallback) —
	/// never anonymous. Update operations are deliberately kept off the AutoDiscovery
	/// discovery surface.
	/// </summary>
	[WebService(Namespace = "http://tempuri.org/")]
	[WebServiceBinding(ConformsTo = WsiProfiles.BasicProfile1_1)]
	[Policy("ServerPolicy")]
	[ToolboxItem(false)]
	public class ServerUpdate : WebService
	{
		/// <summary>
		/// Pull path: validates the HTTPS URL and checksum, downloads the archive into the
		/// staging area, verifies SHA-256, extracts it with path-traversal guards, and writes
		/// the pending-update marker. Package-managed installs are refused.
		/// </summary>
		[WebMethod]
		public ServerUpdatePrepareResult PrepareServerUpdate(string version, string url, string sha256)
		{
			return ServerUpdateManager.PrepareServerUpdate(version, url, sha256);
		}

		/// <summary>
		/// Push fallback: starts a chunked-upload session for an archive that the Enterprise
		/// server downloaded and verified on behalf of this host.
		/// </summary>
		[WebMethod]
		public ServerUpdatePushBeginResult BeginPushedUpdate(string version, string sha256, long size)
		{
			return ServerUpdateManager.BeginPushedUpdate(version, sha256, size);
		}

		/// <summary>Appends one fixed-size chunk of the pushed archive at the given offset.</summary>
		[WebMethod]
		public ServerUpdatePushResult UploadUpdateChunk(long offset, byte[] data)
		{
			return ServerUpdateManager.UploadUpdateChunk(offset, data);
		}

		/// <summary>
		/// Finishes the pushed upload: verifies the final size and SHA-256, stages the archive,
		/// and writes the pending-update marker.
		/// </summary>
		[WebMethod]
		public ServerUpdatePushResult CompletePushedUpdate(string sha256)
		{
			return ServerUpdateManager.CompletePushedUpdate(sha256);
		}

		/// <summary>
		/// Launches the detached swap helper and marks the update pending. Returns immediately;
		/// the Server process is restarted by the helper, never blocked on this request.
		/// </summary>
		[WebMethod]
		public ServerUpdateApplyResult ApplyServerUpdate()
		{
			return ServerUpdateManager.ApplyServerUpdate();
		}

		/// <summary>
		/// Reports the staging/apply phase and result for Enterprise polling. State is read from
		/// marker files so the answer survives the Server restart performed by the helper.
		/// </summary>
		[WebMethod]
		public ServerUpdateStatusResult GetUpdateStatus()
		{
			return ServerUpdateManager.GetUpdateStatus();
		}
	}
}