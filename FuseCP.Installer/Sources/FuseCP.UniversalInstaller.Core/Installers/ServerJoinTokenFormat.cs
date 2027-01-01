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
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FuseCP.UniversalInstaller;

/// <summary>
/// Shared wire format for the portal "server join token":
/// fcp-join:v1:&lt;base64url(UTF-8 JSON {"name","url","thumbprint","os"})&gt;.
/// Compiled into UniversalInstaller.Core and linked into FuseCP.Agent (whose shared-source
/// Linux server setup emits tokens too), so every emitting surface produces byte-identical
/// tokens; the portal-side parser lives in FuseCP.Web.Clients.ServerJoinToken and both sides
/// are pinned by shared golden test vectors. thumbprint and os are optional.
/// </summary>
internal static class ServerJoinTokenFormat
{
	internal const string Prefix = "fcp-join:v1:";

	/// <summary>
	/// Builds a server join token. Returns null when the name or URL is unusable. The fingerprint
	/// is included only for https URLs and only when it is a well-formed SHA-256 hash, mirroring
	/// the portal's join-token validation rules.
	/// </summary>
	internal static string Build(string name, string url, string certificateFingerprint, string operatingSystem = null)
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
		return Prefix + Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
	}

	/// <summary>
	/// Best-effort human-readable operating-system description for the join token hint, using the
	/// same RuntimeInformation.OSDescription convention the installer already logs as "OS:". Returns
	/// null when undetectable or outside the portal's 100-character limit so the field stays omitted.
	/// </summary>
	internal static string DetectOperatingSystemText()
	{
		try
		{
			string description = System.Runtime.InteropServices.RuntimeInformation.OSDescription?.Trim();
			if (string.IsNullOrWhiteSpace(description) || description.Length > 100)
				return null;
			return description;
		}
		catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
		{
			return null;
		}
	}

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