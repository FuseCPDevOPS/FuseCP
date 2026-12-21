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

namespace FuseCP.EnterpriseServer
{
	/// <summary>
	/// Stable markers for the expected Enterprise CA states that Portal maps to actionable guidance.
	/// </summary>
	public static class ServerCertificateAuthorityErrorMarkers
	{
		public const string NotProvisioned = "FuseCP.CA.NotProvisioned";
		public const string SignerUnavailable = "FuseCP.CA.SignerUnavailable";

		private const int MaximumInnerExceptionDepth = 10;

		public static bool IsNotProvisioned(Exception exception)
		{
			return ContainsMarker(exception, NotProvisioned);
		}

		public static bool IsSignerUnavailable(Exception exception)
		{
			return ContainsMarker(exception, SignerUnavailable);
		}

		private static bool ContainsMarker(Exception exception, string marker)
		{
			int depth = 0;
			for (Exception current = exception; current != null && depth < MaximumInnerExceptionDepth; depth++)
			{
				if (current.Message != null &&
					current.Message.IndexOf(marker, StringComparison.Ordinal) >= 0)
					return true;
				current = current.InnerException;
			}
			return false;
		}
	}

	/// <summary>
	/// The Enterprise CA is not provisioned on this host, or the certificate signer configuration is missing.
	/// </summary>
	public class ServerCertificateAuthorityNotProvisionedException : Exception
	{
		public ServerCertificateAuthorityNotProvisionedException(string message)
			: base(ServerCertificateAuthorityErrorMarkers.NotProvisioned + ": " + message)
		{
		}

		public ServerCertificateAuthorityNotProvisionedException(string message, Exception innerException)
			: base(ServerCertificateAuthorityErrorMarkers.NotProvisioned + ": " + message, innerException)
		{
		}
	}

	/// <summary>
	/// The certificate signer is configured but unreachable, or the running signer cannot serve authority information.
	/// </summary>
	public class ServerCertificateAuthorityUnavailableException : Exception
	{
		public ServerCertificateAuthorityUnavailableException(string message)
			: base(ServerCertificateAuthorityErrorMarkers.SignerUnavailable + ": " + message)
		{
		}

		public ServerCertificateAuthorityUnavailableException(string message, Exception innerException)
			: base(ServerCertificateAuthorityErrorMarkers.SignerUnavailable + ": " + message, innerException)
		{
		}
	}
}