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
	[Serializable]
	public class ServerCertificateAuthorityInfo
	{
		public string Subject { get; set; }
		public string Issuer { get; set; }
		public string SerialNumber { get; set; }
		public string Thumbprint { get; set; }
		public string Sha256Fingerprint { get; set; }
		public DateTime NotBeforeUtc { get; set; }
		public DateTime NotAfterUtc { get; set; }
		public ServerCertificateIssuedInfo[] Certificates { get; set; }
	}

	[Serializable]
	public class ServerCertificateIssuedInfo
	{
		public int ServerId { get; set; }
		public string ServerName { get; set; }
		public string ServerUrl { get; set; }
		public string CertificateFingerprint { get; set; }
		public bool IsRevoked { get; set; }
		public DateTime IssuedUtc { get; set; }
		public DateTime NotBeforeUtc { get; set; }
		public DateTime NotAfterUtc { get; set; }
	}
}
