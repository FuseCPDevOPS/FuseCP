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
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using System.Web;
using System.Web.UI.WebControls;
using FuseCP.EnterpriseServer;

namespace FuseCP.Portal
{
	public partial class SecurityEnterpriseCA : FuseCPModuleBase
	{
		protected void Page_Init(object sender, EventArgs e)
		{
			Page.Load += LoadAuthority;
		}

		private async void LoadAuthority(object sender, EventArgs e)
		{
			if (IsPostBack)
				return;

			await BindAuthority();
		}

		private async Task BindAuthority()
		{
			try
			{
				ServerCertificateAuthorityInfo authority = await ES.Services.Servers.GetServerCertificateAuthorityAsync();
				if (authority == null || authority.Certificates == null)
					throw new InvalidOperationException("The Enterprise Server returned no CA inventory response.");

				litSubject.Text = HttpUtility.HtmlEncode(authority.Subject);
				litIssuer.Text = HttpUtility.HtmlEncode(authority.Issuer);
				litSerial.Text = HttpUtility.HtmlEncode(authority.SerialNumber);
				litThumbprint.Text = HttpUtility.HtmlEncode(authority.Thumbprint);
				litFingerprint.Text = HttpUtility.HtmlEncode(authority.Sha256Fingerprint);
				litValidFrom.Text = authority.NotBeforeUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
				litExpires.Text = authority.NotAfterUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
				pnlEmpty.Visible = authority.Certificates.Length == 0;
				pnlCertificates.Visible = authority.Certificates.Length > 0;
				rptCertificates.DataSource = await GetCertificateDetails(authority.Certificates);
				rptCertificates.DataBind();
				pnlAuthority.Visible = true;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) &&
				!(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				if (ServerCertificateAuthorityErrorMarkers.IsNotProvisioned(ex))
					ShowErrorMessage("SERVER_CERTIFICATE_AUTHORITY_NOT_PROVISIONED");
				else if (ServerCertificateAuthorityErrorMarkers.IsSignerUnavailable(ex))
					ShowErrorMessage("SERVER_CERTIFICATE_AUTHORITY_SIGNER_UNAVAILABLE");
				else
					ShowErrorMessage("SERVER_CERTIFICATE_AUTHORITY", ex);
			}
		}

		protected async void rptCertificates_ItemCommand(object source, RepeaterCommandEventArgs e)
		{
			if (!string.Equals(e.CommandName, "Revoke", StringComparison.Ordinal))
				return;

			try
			{
				bool changed = await ES.Services.Servers.SetServerCertificateRevokedAsync(
					(string)e.CommandArgument, true);
				await BindAuthority();
				lblRevocationResult.Text = HttpUtility.HtmlEncode(GetLocalizedString(
					changed ? "RevokeCompleted.Text" : "RevokeAlreadyRecorded.Text"));
				lblRevocationResult.Visible = true;
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) &&
				!(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				ShowErrorMessage("SERVER_CERTIFICATE_REVOKE", ex);
			}
		}

		private async Task<List<IssuedCertificateView>> GetCertificateDetails(
			ServerCertificateIssuedInfo[] certificates)
		{
			var enrollmentsByServer = new Dictionary<int, ServerCertificateEnrollmentResult[]>();
			var result = new List<IssuedCertificateView>(certificates.Length);
			foreach (ServerCertificateIssuedInfo issued in certificates)
			{
				if (!enrollmentsByServer.TryGetValue(issued.ServerId, out ServerCertificateEnrollmentResult[] enrollments))
				{
					enrollments = await ES.Services.Servers.GetServerCertificateEnrollmentsAsync(issued.ServerId);
					if (enrollments == null)
						throw new InvalidOperationException("The Enterprise Server returned no certificate enrollment response.");
					enrollmentsByServer.Add(issued.ServerId, enrollments);
				}

				ServerCertificateEnrollmentResult enrollment = enrollments.FirstOrDefault(item =>
					string.Equals(item.CertificateFingerprint, issued.CertificateFingerprint, StringComparison.OrdinalIgnoreCase));
				if (enrollment?.Certificate == null || enrollment.Certificate.Length == 0)
					throw new InvalidOperationException("The issued certificate's public material could not be found.");

				using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(enrollment.Certificate);
				if (!string.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256),
					issued.CertificateFingerprint, StringComparison.OrdinalIgnoreCase))
					throw new CryptographicException("The issued certificate does not match its recorded fingerprint.");

				result.Add(new IssuedCertificateView
				{
					ServerName = issued.ServerName,
					ServerUrl = issued.ServerUrl,
					IssuedUtc = issued.IssuedUtc,
					NotAfterUtc = issued.NotAfterUtc,
					CertificateFingerprint = issued.CertificateFingerprint,
					Subject = certificate.Subject,
					Issuer = certificate.Issuer,
					IsRevoked = issued.IsRevoked,
					RevokeConfirmation = "return confirm('" +
						HttpUtility.JavaScriptStringEncode(GetLocalizedString("RevokeConfirmation.Text")) + "');",
					SubjectAlternativeNames = GetSubjectAlternativeNames(certificate, GetLocalizedString("NoAlternativeNames.Text")),
					CertificatePem = "-----BEGIN CERTIFICATE-----" + Environment.NewLine +
						Convert.ToBase64String(certificate.RawData, Base64FormattingOptions.InsertLineBreaks) +
						Environment.NewLine + "-----END CERTIFICATE-----"
				});
			}
			return result;
		}

		private static string GetSubjectAlternativeNames(X509Certificate2 certificate, string emptyText)
		{
			X509Extension extension = certificate.Extensions["2.5.29.17"];
			if (extension == null)
				return emptyText;

			var names = new X509SubjectAlternativeNameExtension(extension.RawData, extension.Critical);
			var values = names.EnumerateDnsNames().Select(name => "DNS: " + name)
				.Concat(names.EnumerateIPAddresses().Select(address => "IP: " + address))
				.ToArray();
			return values.Length == 0 ? emptyText : string.Join(Environment.NewLine, values);
		}

		private sealed class IssuedCertificateView
		{
			public string ServerName { get; set; }
			public string ServerUrl { get; set; }
			public DateTime IssuedUtc { get; set; }
			public DateTime NotAfterUtc { get; set; }
			public string CertificateFingerprint { get; set; }
			public string Subject { get; set; }
			public string Issuer { get; set; }
			public bool IsRevoked { get; set; }
			public string RevokeConfirmation { get; set; }
			public string SubjectAlternativeNames { get; set; }
			public string CertificatePem { get; set; }
		}
	}
}
