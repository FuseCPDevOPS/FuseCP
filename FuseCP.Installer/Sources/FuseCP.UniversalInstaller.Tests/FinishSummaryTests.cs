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
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using FuseCP.Agent;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class FinishSummaryTests
{
	private const string GoldenFingerprint = "0643CA4FA8489D537B687BA04DB9524D8787EDB416F486D951DDE75DAD04461F";
	// Shared with FuseCP.Tests ServerJoinTokenTests so both implementations stay pinned to one format.
	private const string GoldenTokenWithFingerprint =
		"fcp-join:v1:eyJuYW1lIjoiU1JWMDEiLCJ1cmwiOiJodHRwczovL3NydjAxLmV4YW1wbGUuY29tOjkwMDMiLCJ0aHVtYnByaW50IjoiMDY0M0NBNEZBODQ4OUQ1MzdCNjg3QkEwNERCOTUyNEQ4Nzg3RURCNDE2RjQ4NkQ5NTFEREU3NURBRDA0NDYxRiJ9";
	private const string GoldenTokenWithoutFingerprint =
		"fcp-join:v1:eyJuYW1lIjoiV0VCMDIiLCJ1cmwiOiJodHRwOi8vd2ViMDIuY29udG9zby50ZXN0OjkwMDMiLCJ0aHVtYnByaW50IjpudWxsfQ";
	private const string GoldenTokenWithOs =
		"fcp-join:v1:eyJuYW1lIjoiU1JWMDEiLCJ1cmwiOiJodHRwczovL3NydjAxLmV4YW1wbGUuY29tOjkwMDMiLCJ0aHVtYnByaW50IjoiMDY0M0NBNEZBODQ4OUQ1MzdCNjg3QkEwNERCOTUyNEQ4Nzg3RURCNDE2RjQ4NkQ5NTFEREU3NURBRDA0NDYxRiIsIm9zIjoiV2luZG93cyBTZXJ2ZXIgMjAyNSJ9";

	[TestMethod]
	public void RecordValuesIncludePasswordsAndJoinTokenForServerInstallations()
	{
		var settings = new InstallerSettings
		{
			Server = new ServerSettings { ServerPasswordDisplay = "test-server-password" },
			Core = new CoreSettings { ServerAdminPasswordDisplay = "test-admin-password" }
		};
		var lines = FinishSummary.BuildRecordValues(settings);
		Assert.IsTrue(lines.Contains("Record these values now. They are shown only once:"));
		Assert.IsTrue(lines.Contains("- Server password: test-server-password"));
		Assert.IsTrue(lines.Contains("- Core administrator (serveradmin) password: test-admin-password"));
		Assert.IsTrue(lines.Any(line => line.StartsWith("- Server join token: fcp-join:v1:", StringComparison.Ordinal)),
			"The record block must offer a ready-to-paste join token for the installed Server.");
		Assert.IsFalse(lines.Any(line => line.Contains("Enterprise", StringComparison.Ordinal)),
			"The renamed component must be referenced as Core, never Enterprise.");
	}

	[TestMethod]
	public void RecordValuesEmptyWhenNothingToRecordExists()
	{
		var settings = new InstallerSettings
		{
			Core = new CoreSettings()
		};
		Assert.AreEqual(0, FinishSummary.BuildRecordValues(settings).Count);
		Assert.AreEqual(0, FinishSummary.BuildRecordValues(null).Count);
	}

	[TestMethod]
	public void RecordValuesRenderTokenOnlyBlockWhenNoPasswordsExist()
	{
		var settings = new InstallerSettings
		{
			Server = new ServerSettings
			{
				Urls = "https://srv01.example.com:9003",
				CertificateFingerprintDisplay = GoldenFingerprint
			}
		};
		var lines = FinishSummary.BuildRecordValues(settings);
		Assert.AreEqual(3, lines.Count);
		Assert.AreEqual("", lines[0]);
		Assert.AreEqual("Record these values now. They are shown only once:", lines[1]);
		Assert.AreEqual($"- Server join token: {FinishSummary.BuildServerJoinToken(Environment.MachineName, "https://srv01.example.com:9003", GoldenFingerprint, FinishSummary.DetectOperatingSystemText())}", lines[2]);
	}

	[TestMethod]
	public void BuildJoinTokenMatchesPortalGoldenVectorWithFingerprint()
	{
		Assert.AreEqual(GoldenTokenWithFingerprint,
			FinishSummary.BuildServerJoinToken("SRV01", "https://srv01.example.com:9003", GoldenFingerprint));
	}

	[TestMethod]
	public void BuildJoinTokenMatchesPortalGoldenVectorWithoutFingerprint()
	{
		Assert.AreEqual(GoldenTokenWithoutFingerprint,
			FinishSummary.BuildServerJoinToken("WEB02", "http://web02.contoso.test:9003", null));
	}

	[TestMethod]
	public void BuildJoinTokenMatchesPortalGoldenVectorWithOs()
	{
		Assert.AreEqual(GoldenTokenWithOs,
			FinishSummary.BuildServerJoinToken("SRV01", "https://srv01.example.com:9003", GoldenFingerprint, "Windows Server 2025"));
	}

	[TestMethod]
	public void SettingsLevelTokenCarriesDetectedOperatingSystem()
	{
		var settings = new InstallerSettings
		{
			Server = new ServerSettings { Urls = "https://srv01.example.com:9003" }
		};
		Assert.AreEqual(
			FinishSummary.BuildServerJoinToken(
				Environment.MachineName, "https://srv01.example.com:9003", null, FinishSummary.DetectOperatingSystemText()),
			FinishSummary.BuildServerJoinToken(settings));
	}

	[TestMethod]
	public void TokenResolvesFingerprintFromConfiguredCertificateFile()
	{
		// Linux parity: hosts provision their certificate outside the Windows import/create flows,
		// so the settings-level token must resolve the pin from the configured PFX file.
		string directory = Path.Combine(Path.GetTempPath(), $"fusecp-cert-{Guid.NewGuid():N}");
		Directory.CreateDirectory(directory);
		try
		{
			const string password = "pfx-pass";
			string pfxPath = Path.Combine(directory, "server.pfx");
			using (var certificate = ServerSelfSignedCertificate.Create("fusecp-test"))
				File.WriteAllBytes(pfxPath, certificate.Export(X509ContentType.Pkcs12, password));
			string fingerprint;
			using (var reloaded = X509CertificateLoader.LoadPkcs12(File.ReadAllBytes(pfxPath), password))
				fingerprint = reloaded.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);

			var settings = new InstallerSettings
			{
				Server = new ServerSettings
				{
					Urls = "https://srv.test:9003",
					CertificateFile = pfxPath,
					CertificatePassword = password
				}
			};
			Assert.AreEqual(fingerprint, FinishSummary.TryResolveServerCertificateFingerprint(settings.Server));
			Assert.AreEqual(
				FinishSummary.BuildServerJoinToken(Environment.MachineName, "https://srv.test:9003", fingerprint, FinishSummary.DetectOperatingSystemText()),
				FinishSummary.BuildServerJoinToken(settings));
		}
		finally
		{
			if (Directory.Exists(directory))
				Directory.Delete(directory, true);
		}
	}

	[TestMethod]
	public void TokenOmitsPinWhenNoReadableCertificateFile()
	{
		var settings = new InstallerSettings
		{
			Server = new ServerSettings
			{
				Urls = "https://srv.test:9003",
				CertificateFile = Path.Combine(Path.GetTempPath(), "fusecp-missing-" + Guid.NewGuid().ToString("N") + ".pfx"),
				CertificatePassword = "x"
			}
		};
		Assert.IsNull(FinishSummary.TryResolveServerCertificateFingerprint(settings.Server));
		Assert.AreEqual(
			FinishSummary.BuildServerJoinToken(Environment.MachineName, "https://srv.test:9003", null, FinishSummary.DetectOperatingSystemText()),
			FinishSummary.BuildServerJoinToken(settings));
	}

	[TestMethod]
	public void BuildJoinTokenOmitsFingerprintForHttpUrls()
	{
		Assert.AreEqual(GoldenTokenWithoutFingerprint,
			FinishSummary.BuildServerJoinToken("WEB02", "http://web02.contoso.test:9003", GoldenFingerprint),
			"A fingerprint must never be paired with an http URL; the portal would reject such a token.");
	}

	[TestMethod]
	public void BuildJoinTokenOmitsMalformedFingerprint()
	{
		string withoutFingerprint = FinishSummary.BuildServerJoinToken("SRV01", "https://srv01.example.com:9003", null);
		Assert.IsNotNull(withoutFingerprint);
		Assert.AreEqual(withoutFingerprint, FinishSummary.BuildServerJoinToken("SRV01", "https://srv01.example.com:9003", "not-a-hash"));
		Assert.AreEqual(withoutFingerprint, FinishSummary.BuildServerJoinToken("SRV01", "https://srv01.example.com:9003", new string('A', 63)));
	}

	[TestMethod]
	public void BuildJoinTokenReturnsNullForUnusableInputs()
	{
		Assert.IsNull(FinishSummary.BuildServerJoinToken((string)null, "https://a.test:9003", null));
		Assert.IsNull(FinishSummary.BuildServerJoinToken("  ", "https://a.test:9003", null));
		Assert.IsNull(FinishSummary.BuildServerJoinToken("SRV01", (string)null, null));
		Assert.IsNull(FinishSummary.BuildServerJoinToken("SRV01", "not a url", null));
		Assert.IsNull(FinishSummary.BuildServerJoinToken("SRV01", "ftp://a.test:9003", null));
		Assert.IsNull(FinishSummary.BuildServerJoinToken((InstallerSettings)null));
		Assert.IsNull(FinishSummary.BuildServerJoinToken(new InstallerSettings()));
	}

	[TestMethod]
	public void BuildJoinTokenFromSettingsUsesMachineNameAndConfiguredUrl()
	{
		var settings = new InstallerSettings
		{
			Server = new ServerSettings
			{
				Urls = "https://srv01.example.com:9003",
				CertificateFingerprintDisplay = GoldenFingerprint
			}
		};
		string expected = FinishSummary.BuildServerJoinToken(Environment.MachineName, "https://srv01.example.com:9003", GoldenFingerprint, FinishSummary.DetectOperatingSystemText());
		Assert.AreEqual(expected, FinishSummary.BuildServerJoinToken(settings));
	}

	[TestMethod]
	public void BuildJoinTokenPinsFirstBindingForMultiUrlSettings()
	{
		var settings = new InstallerSettings
		{
			Server = new ServerSettings { Urls = "https://srv-a.test:9003;https://srv-b.test:9004" }
		};
		string expected = FinishSummary.BuildServerJoinToken(Environment.MachineName, "https://srv-a.test:9003", null, FinishSummary.DetectOperatingSystemText());
		Assert.AreEqual(expected, FinishSummary.BuildServerJoinToken(settings));
	}

	[TestMethod]
	public void RecordValuesIncludeTokenForInstalledServerShapeWithWriteBackUrls()
	{
		// Regression for the beta.33 field report: a Windows server install whose effective URL was
		// derived from WebSiteIp/port and written back to Settings.Server.Urls by InstallServerWebsite
		// must render both the one-time password and the join token carrying the certificate pin.
		const string installedFingerprint = "D575FCDEF69B0FF32337BFE41288584AFC92E3B28928842FC9861437D9E06CF5";
		var settings = new InstallerSettings
		{
			Server = new ServerSettings
			{
				Urls = "https://172.20.0.69:9003",
				CertificateFingerprintDisplay = installedFingerprint,
				ServerPasswordDisplay = "test-server-password"
			}
		};
		var lines = FinishSummary.BuildRecordValues(settings);
		Assert.IsTrue(lines.Contains("- Server password: test-server-password"));
		string expectedToken = FinishSummary.BuildServerJoinToken(
			Environment.MachineName, "https://172.20.0.69:9003", installedFingerprint, FinishSummary.DetectOperatingSystemText());
		Assert.IsTrue(lines.Contains($"- Server join token: {expectedToken}"),
			"The record block must include the join token with the certificate fingerprint pinned.");
	}

	[TestMethod]
	public void RecordValuesOmitTokenWhenServerHasNoUsableUrl()
	{
		var settings = new InstallerSettings
		{
			Server = new ServerSettings
			{
				Urls = "",
				ServerPasswordDisplay = "test-server-password"
			}
		};
		var lines = FinishSummary.BuildRecordValues(settings);
		Assert.IsTrue(lines.Contains("- Server password: test-server-password"));
		Assert.IsFalse(lines.Any(line => line.StartsWith("- Server join token:", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void RecordValuesDiscloseRetainedPasswordWhenNothingWasGenerated()
	{
		// Beta.35 field report: an install over leftover settings keeps the existing credential and
		// generates nothing, so the display-only marker is empty; operators still need the password
		// to register the Server in the panel, so the retained plaintext is disclosed with its label.
		var settings = new InstallerSettings
		{
			Server = new ServerSettings
			{
				Urls = "https://srv01.example.com:9003",
				ServerPassword = "persisted-from-settings",
				ServerPasswordSHA = "stored-hash"
			}
		};
		var lines = FinishSummary.BuildRecordValues(settings);
		Assert.IsTrue(lines.Contains("- Server password (retained from existing configuration): persisted-from-settings"));
		Assert.IsFalse(lines.Any(line => line.StartsWith("- Server password:", StringComparison.Ordinal)),
			"The generated-password label must not be reused for a retained credential.");
	}
}