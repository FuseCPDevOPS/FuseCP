// Copyright (C) 2025 FuseCP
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
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;

namespace FuseCP.Web.Clients
{
	public class CertificateValidator
	{		private static bool ValidateRemoteCertificate(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors error)
		{
#if DEBUG
			//return true;
			return error == SslPolicyErrors.None;
#else
			return error == SslPolicyErrors.None;
#endif
		}

		public static void Init()
		{
		#if NETFRAMEWORK
			ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls13;
			ServicePointManager.ServerCertificateValidationCallback += ValidateRemoteCertificate;
		#endif
		} 
	}

	/// <summary>
	/// Validates the remote TLS certificate against a single pinned SHA-256 fingerprint.
	/// Any mismatch fails closed; the machine trust store is not consulted.
	/// </summary>
	public class PinnedCertificateValidator : System.IdentityModel.Selectors.X509CertificateValidator
	{
		private readonly string fingerprint;

		public PinnedCertificateValidator(string normalizedFingerprint)
		{
			fingerprint = ClientBase.NormalizeCertificateFingerprint(normalizedFingerprint)
				?? throw new ArgumentNullException(nameof(normalizedFingerprint));
		}

		public override void Validate(X509Certificate2 certificate)
		{
			if (!ClientBase.MatchesCertificateFingerprint(certificate, fingerprint))
				throw new System.IdentityModel.Tokens.SecurityTokenValidationException(
					"The server TLS certificate does not match the pinned SHA-256 fingerprint configured for this server.");
		}
	}
}
