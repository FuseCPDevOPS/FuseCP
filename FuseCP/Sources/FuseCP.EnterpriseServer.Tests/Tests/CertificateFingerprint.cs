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
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.Web.Clients;

namespace FuseCP.Tests
{
	[TestClass]
	public class CertificateFingerprint
	{
		static X509Certificate2 CreateTestCertificate(string subject = "CN=fingerprint.test")
		{
			using var key = RSA.Create(2048);
			var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
		}

		[TestMethod]
		public void NormalizeAcceptsSeparatorsAndCase()
		{
			var expected = new string('A', 32) + new string('B', 32);
			var withColons = string.Join(":", System.Linq.Enumerable.Range(0, 32)
				.Select(i => expected.Substring(i * 2, 2).ToLowerInvariant()));

			Assert.AreEqual(expected, ClientBase.NormalizeCertificateFingerprint(expected.ToLowerInvariant()));
			Assert.AreEqual(expected, ClientBase.NormalizeCertificateFingerprint(withColons));
			Assert.AreEqual(expected, ClientBase.NormalizeCertificateFingerprint(" " + expected.Replace("AB", "A-B") + " "));
		}

		[TestMethod]
		public void NormalizeReturnsNullForEmptyInput()
		{
			Assert.IsNull(ClientBase.NormalizeCertificateFingerprint(null));
			Assert.IsNull(ClientBase.NormalizeCertificateFingerprint(""));
			Assert.IsNull(ClientBase.NormalizeCertificateFingerprint("   "));
		}

		[TestMethod]
		public void NormalizeRejectsMalformedInput()
		{
			// too short (SHA-1 length), non-hex characters, and wrong length
			Assert.ThrowsExactly<ArgumentException>(() => ClientBase.NormalizeCertificateFingerprint(new string('A', 40)));
			Assert.ThrowsExactly<ArgumentException>(() => ClientBase.NormalizeCertificateFingerprint(new string('G', 64)));
			Assert.ThrowsExactly<ArgumentException>(() => ClientBase.NormalizeCertificateFingerprint(new string('A', 63)));
		}

		[TestMethod]
		public void MatchesCertificateFingerprintComparesSha256()
		{
			using var certificate = CreateTestCertificate();
			var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);

			Assert.IsTrue(ClientBase.MatchesCertificateFingerprint(certificate, fingerprint));
			Assert.IsTrue(ClientBase.MatchesCertificateFingerprint(certificate, fingerprint.ToLowerInvariant()));
			Assert.IsFalse(ClientBase.MatchesCertificateFingerprint(certificate, new string('A', 64)));
			Assert.IsFalse(ClientBase.MatchesCertificateFingerprint(null, fingerprint));
			Assert.IsFalse(ClientBase.MatchesCertificateFingerprint(certificate, null));
		}

		[TestMethod]
		public void PinnedValidatorFailsClosedOnMismatch()
		{
			using var pinned = CreateTestCertificate();
			using var other = CreateTestCertificate("CN=other.test");
			var validator = new PinnedCertificateValidator(pinned.GetCertHashString(HashAlgorithmName.SHA256));

			validator.Validate(pinned); // must not throw
			Assert.ThrowsExactly<System.IdentityModel.Tokens.SecurityTokenValidationException>(() => validator.Validate(other));
		}
	}
}
