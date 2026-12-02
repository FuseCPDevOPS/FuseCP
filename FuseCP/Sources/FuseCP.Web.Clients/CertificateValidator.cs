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
		private readonly string[] fingerprints;

		public static System.ServiceModel.Security.X509ServiceCertificateAuthentication CreateAuthentication(string normalizedFingerprint)
		{
			return CreateAuthentication(new[] { normalizedFingerprint });
		}

		public static System.ServiceModel.Security.X509ServiceCertificateAuthentication CreateAuthentication(
			IEnumerable<string> normalizedFingerprints)
		{
			return new System.ServiceModel.Security.X509ServiceCertificateAuthentication()
			{
				CertificateValidationMode = System.ServiceModel.Security.X509CertificateValidationMode.Custom,
				CustomCertificateValidator = new PinnedCertificateValidator(normalizedFingerprints)
			};
		}

		public PinnedCertificateValidator(string normalizedFingerprint)
			: this(new[] { normalizedFingerprint })
		{
		}

		public PinnedCertificateValidator(IEnumerable<string> normalizedFingerprints)
		{
			if (normalizedFingerprints == null)
				throw new ArgumentNullException(nameof(normalizedFingerprints));

			fingerprints = normalizedFingerprints
				.Select(ClientBase.NormalizeCertificateFingerprint)
				.Where(fingerprint => fingerprint != null)
				.Distinct(StringComparer.Ordinal)
				.ToArray();
			if (fingerprints.Length == 0)
				throw new ArgumentException("At least one valid SHA-256 certificate fingerprint is required.", nameof(normalizedFingerprints));
		}

		public override void Validate(X509Certificate2 certificate)
		{
			if (certificate == null || !fingerprints.Any(fingerprint =>
				ClientBase.MatchesCertificateFingerprint(certificate, fingerprint)))
				throw new System.IdentityModel.Tokens.SecurityTokenValidationException(
					"The server TLS certificate does not match any pinned SHA-256 fingerprint configured for this server.");
		}
	}
}
