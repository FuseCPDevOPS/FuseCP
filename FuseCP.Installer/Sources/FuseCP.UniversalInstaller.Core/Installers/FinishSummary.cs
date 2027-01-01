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

using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FuseCP.UniversalInstaller;

/// <summary>
/// Builds the one-time record-values section of the installer finish summary so every UI renders
/// identical content. Values listed here are not recoverable after the wizard closes; secrets that
/// are persisted elsewhere (for example the Server certificate fingerprint, which is written to
/// ProgramData and the setup log) are otherwise not duplicated in this block. The server join token
/// is the exception: it deliberately carries the public SHA-256 certificate fingerprint because its
/// purpose is to move the full trusted-connection pin into the portal in one paste. The token never
/// carries secrets such as the Server connection password.
/// </summary>
public static class FinishSummary
{
	public static IReadOnlyList<string> BuildRecordValues(InstallerSettings settings)
	{
		var lines = new List<string>();
		if (settings == null)
			return lines;
		var serverPassword = settings.Server?.ServerPasswordDisplay;
		var retainedPassword = false;
		if (string.IsNullOrEmpty(serverPassword))
		{
			// Nothing was generated during this run (an existing credential was kept, or settings were
			// reloaded mid-flow dropping the display-only marker). Disclose the effective plaintext so
			// operators registering the Server in the panel are not locked out; the elevated operator can
			// already read it from disk, and the label keeps its origin unambiguous.
			serverPassword = settings.Server?.ServerPassword;
			retainedPassword = !string.IsNullOrEmpty(serverPassword);
		}
		var adminPassword = settings.Core?.ServerAdminPasswordDisplay;
		var joinToken = BuildServerJoinToken(settings);
		if (string.IsNullOrEmpty(serverPassword) && string.IsNullOrEmpty(adminPassword) && joinToken == null)
			return lines;
		lines.Add("");
		lines.Add("Record these values now. They are shown only once:");
		if (!string.IsNullOrEmpty(serverPassword))
			lines.Add(retainedPassword
				? $"- Server password (retained from existing configuration): {serverPassword}"
				: $"- Server password: {serverPassword}");
		if (!string.IsNullOrEmpty(adminPassword))
			lines.Add($"- Core administrator (serveradmin) password: {adminPassword}");
		if (joinToken != null)
			lines.Add($"- Server join token: {joinToken}");
		return lines;
	}

	/// <summary>
	/// Builds the join token for a completed Server installation from the installer settings, or
	/// returns null when no token can be built (no Server component or no usable URL). The machine
	/// name seeds the display name; administrators can correct every value in the portal form.
	/// When several bindings are configured, the first one is pinned into the token.
	/// </summary>
	public static string BuildServerJoinToken(InstallerSettings settings)
	{
		var server = settings?.Server;
		if (server == null || string.IsNullOrWhiteSpace(server.Urls))
			return null;
		string firstUrl = server.Urls.Split(',', ';')[0].Trim();
		// Windows populates CertificateFingerprintDisplay during cert import/create; Linux hosts
		// provision their certificate outside those flows, so resolve it from the configured file
		// instead - tokens carry the same pin on both platforms whenever a static cert exists.
		string fingerprint = string.IsNullOrWhiteSpace(server.CertificateFingerprintDisplay)
			? TryResolveServerCertificateFingerprint(server)
			: server.CertificateFingerprintDisplay;
		return BuildServerJoinToken(System.Environment.MachineName, firstUrl, fingerprint, DetectOperatingSystemText());
	}

	/// <summary>
	/// Hashes the statically configured Server certificate (PFX file plus its password) into the
	/// normalized SHA-256 fingerprint used by join tokens. Returns null when no file is configured,
	/// the file is unreadable, or loading fails - certificates acquired at runtime (Let's Encrypt)
	/// intentionally have no install-time pin. Never throws.
	/// </summary>
	public static string TryResolveServerCertificateFingerprint(ServerSettings server)
	{
		if (server == null || string.IsNullOrWhiteSpace(server.CertificateFile))
			return null;
		try
		{
			string path = server.CertificateFile;
			if (!Path.IsPathRooted(path) && !string.IsNullOrEmpty(server.InstallPath))
				path = Path.Combine(server.InstallPath, path);
			if (!File.Exists(path))
				return null;
			using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader
				.LoadPkcs12(File.ReadAllBytes(path), server.CertificatePassword);
			return certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
		}
		catch
		{
			return null;
		}
	}

	/// <summary>
	/// Best-effort human-readable operating-system description for the join token hint, using the
	/// same RuntimeInformation.OSDescription convention the installer already logs as "OS:". Returns
	/// null when undetectable or outside the portal's 100-character limit so the field stays omitted.
	/// </summary>
	public static string DetectOperatingSystemText()
	{
		try
		{
			string description = System.Runtime.InteropServices.RuntimeInformation.OSDescription?.Trim();
			if (string.IsNullOrWhiteSpace(description) || description.Length > 100)
				return null;
			return description;
		}
		catch
		{
			return null;
		}
	}

	/// <summary>
	/// Builds a server join token: fcp-join:v1:&lt;base64url(UTF-8 JSON {"name","url","thumbprint","os"})&gt;
	/// with thumbprint and os optional. Returns null when the name or URL is unusable. The fingerprint
	/// is included only for https URLs and only when it is a well-formed SHA-256 hash, mirroring the
	/// portal's join-token validation rules (FuseCP.Web.Clients.ServerJoinToken); both implementations
	/// are pinned by shared golden test vectors.
	/// </summary>
	public static string BuildServerJoinToken(string name, string url, string certificateFingerprint, string operatingSystem = null)
	{
		if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
			return null;
		name = name.Trim();
		url = url.Trim();
		if (!System.Uri.TryCreate(url, System.UriKind.Absolute, out var uri))
			return null;
		if (!string.Equals(uri.Scheme, System.Uri.UriSchemeHttp, System.StringComparison.OrdinalIgnoreCase) &&
			!string.Equals(uri.Scheme, System.Uri.UriSchemeHttps, System.StringComparison.OrdinalIgnoreCase))
			return null;

		string thumbprint = null;
		if (string.Equals(uri.Scheme, System.Uri.UriSchemeHttps, System.StringComparison.OrdinalIgnoreCase) &&
			!string.IsNullOrWhiteSpace(certificateFingerprint))
		{
			string candidate = certificateFingerprint.Trim();
			if (Regex.IsMatch(candidate, "^[0-9A-Fa-f]{64}$"))
				thumbprint = candidate.ToUpperInvariant();
		}

		var payload = new JoinTokenPayload
		{
			name = name,
			url = url,
			thumbprint = thumbprint,
			os = string.IsNullOrWhiteSpace(operatingSystem) ? null : operatingSystem.Trim()
		};
		byte[] bytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(payload));
		return ServerJoinTokenPrefix + System.Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
	}

	private const string ServerJoinTokenPrefix = "fcp-join:v1:";

	private sealed class JoinTokenPayload
	{
		public string name { get; set; }
		public string url { get; set; }
		public string thumbprint { get; set; }
		// Omitted when absent so tokens without OS detection keep their historical encoding.
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public string os { get; set; }
	}
}