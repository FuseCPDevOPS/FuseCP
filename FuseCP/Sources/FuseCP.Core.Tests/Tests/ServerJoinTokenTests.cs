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
using System.Text;
using FuseCP.Web.Clients;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	/// <summary>
	/// Security-focused tests for the server join token decoder used by the portal Add Server form.
	/// The golden vectors are shared with the installer's FinishSummaryTests so both implementations
	/// are pinned to the same wire format.
	/// </summary>
	[TestClass]
	public class ServerJoinTokenTests
	{
		private const string GoldenFingerprint = "0643CA4FA8489D537B687BA04DB9524D8787EDB416F486D951DDE75DAD04461F";
		private const string GoldenUrlWithFingerprint = "https://srv01.example.com:9003";
		private const string GoldenUrlWithoutFingerprint = "http://web02.contoso.test:9003";
		private const string GoldenTokenWithFingerprint =
			"fcp-join:v1:eyJuYW1lIjoiU1JWMDEiLCJ1cmwiOiJodHRwczovL3NydjAxLmV4YW1wbGUuY29tOjkwMDMiLCJ0aHVtYnByaW50IjoiMDY0M0NBNEZBODQ4OUQ1MzdCNjg3QkEwNERCOTUyNEQ4Nzg3RURCNDE2RjQ4NkQ5NTFEREU3NURBRDA0NDYxRiJ9";
		private const string GoldenTokenWithoutFingerprint =
			"fcp-join:v1:eyJuYW1lIjoiV0VCMDIiLCJ1cmwiOiJodHRwOi8vd2ViMDIuY29udG9zby50ZXN0OjkwMDMiLCJ0aHVtYnByaW50IjpudWxsfQ";
		private const string GoldenOperatingSystem = "Windows Server 2025";
		private const string GoldenTokenWithOs =
			"fcp-join:v1:eyJuYW1lIjoiU1JWMDEiLCJ1cmwiOiJodHRwczovL3NydjAxLmV4YW1wbGUuY29tOjkwMDMiLCJ0aHVtYnByaW50IjoiMDY0M0NBNEZBODQ4OUQ1MzdCNjg3QkEwNERCOTUyNEQ4Nzg3RURCNDE2RjQ4NkQ5NTFEREU3NURBRDA0NDYxRiIsIm9zIjoiV2luZG93cyBTZXJ2ZXIgMjAyNSJ9";

		private static string Payload(string json) =>
			ServerJoinToken.Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
				.TrimEnd('=').Replace('+', '-').Replace('/', '_');

		private static bool TryDecode(string token, out ServerJoinTokenData data, out string error) =>
			ServerJoinToken.TryDecode(token, out data, out error);

		[TestMethod]
		public void GoldenVectorWithFingerprintDecodesToExpectedValues()
		{
			Assert.IsTrue(TryDecode(GoldenTokenWithFingerprint, out var data, out _));
			Assert.AreEqual("SRV01", data.Name);
			Assert.AreEqual(GoldenUrlWithFingerprint, data.Url);
			Assert.AreEqual(GoldenFingerprint, data.CertificateFingerprint);
		}

		[TestMethod]
		public void GoldenVectorWithoutFingerprintDecodesToNullFingerprint()
		{
			Assert.IsTrue(TryDecode(GoldenTokenWithoutFingerprint, out var data, out _));
			Assert.AreEqual("WEB02", data.Name);
			Assert.AreEqual(GoldenUrlWithoutFingerprint, data.Url);
			Assert.IsNull(data.CertificateFingerprint);
		}

	[TestMethod]
	public void EncodeReproducesGoldenVectors()
	{
		Assert.AreEqual(GoldenTokenWithFingerprint, ServerJoinToken.Encode("SRV01", GoldenUrlWithFingerprint, GoldenFingerprint));
		Assert.AreEqual(GoldenTokenWithoutFingerprint, ServerJoinToken.Encode("WEB02", GoldenUrlWithoutFingerprint, null));
	}

	[TestMethod]
	public void OperatingSystemFieldRoundTripsAndMatchesGoldenVector()
	{
		string token = ServerJoinToken.Encode("SRV01", GoldenUrlWithFingerprint, GoldenFingerprint, GoldenOperatingSystem);
		Assert.AreEqual(GoldenTokenWithOs, token);
		Assert.IsTrue(TryDecode(token, out var data, out _));
		Assert.AreEqual(GoldenOperatingSystem, data.Os);
		Assert.AreEqual("SRV01", data.Name);
	}

	[TestMethod]
	public void TokensWithoutOperatingSystemKeepHistoricalEncoding()
	{
		Assert.AreEqual(GoldenTokenWithFingerprint,
			ServerJoinToken.Encode("SRV01", GoldenUrlWithFingerprint, GoldenFingerprint, null));
		Assert.AreEqual(GoldenTokenWithoutFingerprint,
			ServerJoinToken.Encode("WEB02", GoldenUrlWithoutFingerprint, null, "   "));
	}

	[TestMethod]
	public void InvalidOperatingSystemTextIsRejectedOrTreatedAsAbsent()
	{
		Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\",\"os\":\"" + new string('o', 101) + "\"}"), out _, out _));
		Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\",\"os\":\"a\\u0001b\"}"), out _, out _));
		Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\",\"os\":123}"), out _, out _));
		Assert.IsTrue(TryDecode(Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\",\"os\":\"\"}"), out var empty, out _));
		Assert.IsNull(empty.Os);
		Assert.IsTrue(TryDecode(Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\",\"os\":null}"), out var nullOs, out _));
		Assert.IsNull(nullOs.Os);
	}

		[TestMethod]
		public void EncodeRoundTripsUnicodeNames()
		{
			string token = ServerJoinToken.Encode("Srvér 01", GoldenUrlWithoutFingerprint, null);
			Assert.IsTrue(TryDecode(token, out var data, out _));
			Assert.AreEqual("Srvér 01", data.Name);
		}

		[TestMethod]
		public void SurroundingWhitespaceIsTolerated()
		{
			Assert.IsTrue(TryDecode("  \r\n" + GoldenTokenWithFingerprint + " ", out _, out _));
		}

		[TestMethod]
		public void MissingThumbprintKeyIsAcceptedAsNoFingerprint()
		{
			string token = Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\"}");
			Assert.IsTrue(TryDecode(token, out var data, out _));
			Assert.IsNull(data.CertificateFingerprint);
		}

		[TestMethod]
		public void EmptyThumbprintStringIsAcceptedAsNoFingerprint()
		{
			string token = Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\",\"thumbprint\":\"  \"}");
			Assert.IsTrue(TryDecode(token, out var data, out _));
			Assert.IsNull(data.CertificateFingerprint);
		}

		[TestMethod]
		public void FingerprintSeparatorsAndCaseAreNormalized()
		{
			var builder = new StringBuilder();
			for (int i = 0; i < GoldenFingerprint.Length; i += 2)
			{
				if (builder.Length > 0)
					builder.Append(':');
				builder.Append(GoldenFingerprint.Substring(i, 2).ToLowerInvariant());
			}
			string token = Payload("{\"name\":\"A\",\"url\":\"" + GoldenUrlWithFingerprint + "\",\"thumbprint\":\"" + builder + "\"}");
			Assert.IsTrue(TryDecode(token, out var data, out _));
			Assert.AreEqual(GoldenFingerprint, data.CertificateFingerprint);
		}

		[TestMethod]
		public void UnknownPropertiesAreIgnored()
		{
			string token = Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\",\"provider\":\"Windows2022\",\"future\":{\"x\":1}}");
			Assert.IsTrue(TryDecode(token, out var data, out _));
			Assert.AreEqual("A", data.Name);
		}

		[TestMethod]
		public void NullOrEmptyTokensAreRejected()
		{
			Assert.IsFalse(TryDecode(null, out _, out var error));
			Assert.IsNotNull(error);
			Assert.IsFalse(TryDecode("", out _, out _));
			Assert.IsFalse(TryDecode("   ", out _, out _));
			Assert.IsFalse(TryDecode(ServerJoinToken.Prefix, out _, out _), "An empty payload must be rejected.");
		}

		[TestMethod]
		public void WrongPrefixOrVersionIsRejected()
		{
			string body = GoldenTokenWithFingerprint.Substring(ServerJoinToken.Prefix.Length);
			Assert.IsFalse(TryDecode("fusecp:" + body, out _, out _));
			Assert.IsFalse(TryDecode("fcp-join:v2:" + body, out _, out _));
			Assert.IsFalse(TryDecode("FCP-JOIN:V1:" + body, out _, out _), "The prefix match must be case-sensitive.");
			Assert.IsFalse(TryDecode("http://" + body, out _, out _));
		}

		[TestMethod]
		public void InvalidBase64PayloadsAreRejected()
		{
			Assert.IsFalse(TryDecode(ServerJoinToken.Prefix + "!!!!", out _, out _));
			Assert.IsFalse(TryDecode(ServerJoinToken.Prefix + "A", out _, out _), "A single base64 character cannot form a quantum.");
			Assert.IsFalse(TryDecode(ServerJoinToken.Prefix + "+ab", out _, out _), "Standard base64 characters must be rejected.");
			Assert.IsFalse(TryDecode(ServerJoinToken.Prefix + GoldenTokenWithFingerprint.Substring(ServerJoinToken.Prefix.Length) + "=", out _, out _));
		}

		[TestMethod]
		public void ControlCharactersInsideTokenAreRejected()
		{
			Assert.IsFalse(TryDecode(GoldenTokenWithFingerprint.Insert(12, "\n"), out _, out _));
			Assert.IsFalse(TryDecode(GoldenTokenWithFingerprint.Insert(12, "\t"), out _, out _));
			Assert.IsFalse(TryDecode(GoldenTokenWithFingerprint.Insert(12, "\u007F"), out _, out _));
		}

		[TestMethod]
		public void OversizedTokensAreRejectedBeforeDecoding()
		{
			Assert.IsFalse(TryDecode(ServerJoinToken.Prefix + new string('A', 5000), out _, out _));
		}

		[TestMethod]
		public void OversizedDecodedPayloadsAreRejected()
		{
			string json = "{\"unknown\":\"" + new string('x', 5000) + "\"}";
			Assert.IsFalse(TryDecode(Payload(json), out _, out _));
		}

		[TestMethod]
		public void NonObjectJsonPayloadsAreRejected()
		{
			Assert.IsFalse(TryDecode(Payload("[1,2]"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("\"text\""), out _, out _));
			Assert.IsFalse(TryDecode(Payload("42"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("not json at all"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{trailing comma,}"), out _, out _));
		}

		[TestMethod]
		public void InvalidUtf8PayloadsAreRejected()
		{
			byte[] invalidUtf8 = new byte[] { 0x7B, 0x22, 0x6E, (byte)0xC3, 0x28, 0x7D };
			string token = ServerJoinToken.Prefix + Convert.ToBase64String(invalidUtf8).TrimEnd('=').Replace('+', '-').Replace('/', '_');
			Assert.IsFalse(TryDecode(token, out _, out _));
		}

		[TestMethod]
		public void DuplicateKnownKeysAreRejected()
		{
			string token = Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\",\"name\":\"B\"}");
			Assert.IsFalse(TryDecode(token, out _, out _));
			string thumbprintToken = Payload("{\"name\":\"A\",\"url\":\"" + GoldenUrlWithFingerprint + "\",\"thumbprint\":\"" + GoldenFingerprint + "\",\"thumbprint\":\"" + GoldenFingerprint + "\"}");
			Assert.IsFalse(TryDecode(thumbprintToken, out _, out _));
		}

		[TestMethod]
		public void NonStringKnownValuesAreRejected()
		{
			Assert.IsFalse(TryDecode(Payload("{\"name\":123,\"url\":\"http://a.test:9003\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":true}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":[\"A\"],\"url\":\"http://a.test:9003\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\",\"thumbprint\":5}"), out _, out _));
		}

		[TestMethod]
		public void MissingNameOrUrlIsRejected()
		{
			Assert.IsFalse(TryDecode(Payload("{\"url\":\"http://a.test:9003\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":null,\"url\":\"http://a.test:9003\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"   \",\"url\":\"http://a.test:9003\"}"), out _, out _));
		}

		[TestMethod]
		public void NamesWithControlCharactersOrExcessiveLengthAreRejected()
		{
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\u0001B\",\"url\":\"http://a.test:9003\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"" + new string('n', 101) + "\",\"url\":\"http://a.test:9003\"}"), out _, out _));
			Assert.IsTrue(TryDecode(Payload("{\"name\":\"" + new string('n', 100) + "\",\"url\":\"http://a.test:9003\"}"), out _, out _));
		}

		[TestMethod]
		public void UnusableUrlsAreRejected()
		{
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"/relative/path\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"not a url\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"ftp://a.test\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"file:///c:/temp\"}"), out _, out _));
		}

		[TestMethod]
		public void UrlsWithEmbeddedCredentialsAreRejected()
		{
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"https://user:pass@a.test:9003\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"https://@a.test:9003\"}"), out _, out _));
		}

		[TestMethod]
		public void ExcessivelyLongUrlsAreRejected()
		{
			string longUrl = "http://a.test:9003/" + new string('p', 600);
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"" + longUrl + "\"}"), out _, out _));
		}

		[TestMethod]
		public void ThumbprintWithNonHttpsUrlIsRejected()
		{
			string token = Payload("{\"name\":\"A\",\"url\":\"http://a.test:9003\",\"thumbprint\":\"" + GoldenFingerprint + "\"}");
			Assert.IsFalse(TryDecode(token, out _, out _));
		}

		[TestMethod]
		public void MalformedThumbprintsAreRejected()
		{
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"" + GoldenUrlWithFingerprint + "\",\"thumbprint\":\"" + new string('A', 63) + "\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"" + GoldenUrlWithFingerprint + "\",\"thumbprint\":\"" + new string('G', 64) + "\"}"), out _, out _));
			Assert.IsFalse(TryDecode(Payload("{\"name\":\"A\",\"url\":\"" + GoldenUrlWithFingerprint + "\",\"thumbprint\":\"" + GoldenFingerprint.Substring(0, 40) + "\"}"), out _, out _),
				"SHA-1-length fingerprints must be rejected.");
		}

		[TestMethod]
		public void EncodeRejectsValuesThatWouldFailDecoding()
		{
			Assert.ThrowsExactly<ArgumentException>(() => ServerJoinToken.Encode(null, GoldenUrlWithFingerprint, null));
			Assert.ThrowsExactly<ArgumentException>(() => ServerJoinToken.Encode("  ", GoldenUrlWithFingerprint, null));
			Assert.ThrowsExactly<ArgumentException>(() => ServerJoinToken.Encode(new string('n', 101), GoldenUrlWithFingerprint, null));
			Assert.ThrowsExactly<ArgumentException>(() => ServerJoinToken.Encode("A", "not a url", null));
			Assert.ThrowsExactly<ArgumentException>(() => ServerJoinToken.Encode("A", "ftp://a.test", null));
			Assert.ThrowsExactly<ArgumentException>(() => ServerJoinToken.Encode("A", "https://user:pass@a.test", null));
			Assert.ThrowsExactly<ArgumentException>(() => ServerJoinToken.Encode("A", GoldenUrlWithFingerprint, new string('A', 63)));
			Assert.ThrowsExactly<ArgumentException>(() => ServerJoinToken.Encode("A", GoldenUrlWithoutFingerprint, GoldenFingerprint),
				"A fingerprint with an http:// URL must be rejected.");
		}

		[TestMethod]
		public void DecodeErrorsNeverEchoTokenContents()
		{
			string secretMarker = "SUPERSECRET-MARKER";
			string token = Payload("{\"name\":\"" + secretMarker + "\",\"url\":\"http://a.test:9003\",\"thumbprint\":\"bad\"}");
			Assert.IsFalse(TryDecode(token, out _, out var error));
			Assert.IsFalse(error.Contains(secretMarker), "Error diagnostics must not echo token contents.");
		}
	}
}