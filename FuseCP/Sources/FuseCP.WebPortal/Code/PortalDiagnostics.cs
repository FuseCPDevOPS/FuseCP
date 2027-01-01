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
using System.Web;

namespace FuseCP.Portal
{
	/// <summary>
	/// Writes portal diagnostics to the process console. The ANCM host captures
	/// stdout/stderr into App_Data\logs\stdout_*.log (Web.config stdoutLogEnabled),
	/// which is currently the only sink that records unhandled page exceptions.
	/// </summary>
	public static class PortalDiagnostics
	{
		private static readonly object SyncRoot = new object();

		public static void LogWarning(string message, Exception error = null)
		{
			Write("warn", message, error);
		}

		public static void LogError(string message, Exception error = null)
		{
			Write("fail", message, error);
		}

		public static void LogUnhandledException(Exception error, string source)
		{
			string requestInfo = BuildRequestInfo();
			Write("fail", $"unhandled page exception ({source}) [{requestInfo}]", error);
		}

		private static string BuildRequestInfo()
		{
			try
			{
				HttpContext context = HttpContext.Current;
				if (context == null)
					return "no request context";

				string url = context.Request.Url != null ? context.Request.Url.ToString() : "?";
				string pid = context.Request.QueryString["pid"];
				string userId = context.Request.QueryString[PortalUtils.USER_ID_PARAM];
				string spaceId = context.Request.QueryString[PortalUtils.SPACE_ID_PARAM];
				string userName = context.User != null && context.User.Identity != null && context.User.Identity.IsAuthenticated
					? context.User.Identity.Name
					: "anonymous";

				return $"url={url} pid={pid ?? "-"} UserID={userId ?? "-"} SpaceID={spaceId ?? "-"} user={userName}";
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				return "request info unavailable";
			}
		}

		private static void Write(string level, string message, Exception error)
		{
			try
			{
				lock (SyncRoot)
				{
					Console.Error.WriteLine($"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z {level}: FuseCP.WebPortal: {message}");
					if (error != null)
						Console.Error.WriteLine(error.ToString());
					Console.Error.Flush();
				}
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// Console output is the last-resort diagnostics sink; a write failure here must not propagate.
			}
		}
	}
}