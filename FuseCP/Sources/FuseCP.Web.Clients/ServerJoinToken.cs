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
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FuseCP.Web.Clients
{
	/// <summary>
	/// Decoded server join token payload: the display name, URL, and optional pinned certificate
	/// fingerprint used to prefill the portal's Add Server form.
	/// </summary>
	public sealed class ServerJoinTokenData
	{
		/// <summary>Server display name (trimmed).</summary>
		public string Name { get; set; }

		/// <summary>Absolute http(s) server URL (trimmed).</summary>
		public string Url { get; set; }

		/// <summary>Normalized SHA-256 certificate fingerprint, or null when the token carries none.</summary>
		public string CertificateFingerprint { get; set; }

		/// <summary>Detected operating-system display text (e.g. "Windows Server 2025"), or null.</summary>
		public string Os { get; set; }
	}

	/// <summary>
	/// Encodes and decodes the "server join token" that operators paste into the portal's Add Server
	/// form to prefill the server name, URL, certificate fingerprint, and detected operating system:
	/// <c>fcp-join:v1:&lt;base64url(UTF-8 JSON {"name","url","thumbprint","os"})&gt;</c>, where
	/// <c>thumbprint</c> and <c>os</c> are optional.
	/// The token carries no secrets and is never an authentication factor: registering a server still
	/// requires an administrator session, the server connection password, and the regular server
	/// availability checks. Decoding is deliberately strict so malformed or hostile input fails
	/// closed instead of reaching any later processing step; diagnostics never echo token contents.
	/// </summary>
	public static class ServerJoinToken
	{
		/// <summary>The fixed token prefix, including the format version.</summary>
		public const string Prefix = "fcp-join:v1:";

		private const int MaxTokenLength = 4096;
		private const int MaxPayloadBytes = 4096;
		private const int MaxNameLength = 100;
		private const int MaxUrlLength = 500;
		private const int MaxOperatingSystemLength = 100;

		private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

		private sealed class TokenPayload
		{
			public string name { get; set; }
			public string url { get; set; }
			public string thumbprint { get; set; }
			// Omitted when absent so tokens without OS detection keep their historical encoding.
			[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
			public string os { get; set; }
		}

		/// <summary>
		/// Builds a server join token. Throws <see cref="ArgumentException"/> when the values would
		/// not pass <see cref="TryDecode"/>, so callers never emit an unusable token.
		/// </summary>
		public static string Encode(string name, string url, string certificateFingerprint, string operatingSystem = null)
		{
			string validatedName = ValidateName(name);
			Uri uri = ValidateUrl(url);
			string fingerprint = ClientBase.NormalizeCertificateFingerprint(certificateFingerprint);
			if (fingerprint != null &&
				!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
				throw new ArgumentException("A server certificate fingerprint can only be encoded with an https:// server URL.");

			var payload = new TokenPayload
			{
				name = validatedName,
				url = url.Trim(),
				thumbprint = fingerprint,
				os = NormalizeOperatingSystem(operatingSystem)
			};
			byte[] bytes = StrictUtf8.GetBytes(JsonSerializer.Serialize(payload));
			return Prefix + ToBase64Url(bytes);
		}

		/// <summary>
		/// Decodes and validates a pasted server join token. Returns false with a safe diagnostic
		/// message for any malformed input; token contents are never echoed back.
		/// </summary>
		public static bool TryDecode(string token, out ServerJoinTokenData data, out string error)
		{
			data = null;
			error = null;

			if (string.IsNullOrWhiteSpace(token))
			{
				error = "The server join token is empty.";
				return false;
			}

			token = token.Trim();
			if (token.Length > MaxTokenLength)
			{
				error = "The server join token is too long.";
				return false;
			}
			foreach (char character in token)
			{
				if (character < 0x20 || character == 0x7F)
				{
					error = "The server join token contains invalid characters.";
					return false;
				}
			}
			if (!token.StartsWith(Prefix, StringComparison.Ordinal))
			{
				error = "The server join token has an unsupported format. It must start with the fcp-join:v1: prefix.";
				return false;
			}

			string payload = token.Substring(Prefix.Length);
			foreach (char character in payload)
			{
				if (!IsBase64UrlChar(character))
				{
					error = "The server join token payload is not valid base64url.";
					return false;
				}
			}

			byte[] bytes;
			try
			{
				bytes = FromBase64Url(payload);
			}
			catch (FormatException)
			{
				error = "The server join token payload is not valid base64url.";
				return false;
			}
			catch (ArgumentException)
			{
				error = "The server join token payload is not valid base64url.";
				return false;
			}

			if (bytes.Length == 0)
			{
				error = "The server join token payload is empty.";
				return false;
			}
			if (bytes.Length > MaxPayloadBytes)
			{
				error = "The server join token payload is too large.";
				return false;
			}

			string json;
			try
			{
				json = StrictUtf8.GetString(bytes);
			}
			catch (DecoderFallbackException)
			{
				error = "The server join token payload is not valid UTF-8.";
				return false;
			}

			JsonDocument document;
			try
			{
				document = JsonDocument.Parse(json);
			}
			catch (JsonException)
			{
				error = "The server join token payload is not valid JSON.";
				return false;
			}

			using (document)
			{
				if (document.RootElement.ValueKind != JsonValueKind.Object)
				{
					error = "The server join token payload must be a JSON object.";
					return false;
				}

				string name = null;
				string url = null;
				string thumbprint = null;
				string operatingSystem = null;
				bool sawThumbprint = false;
				var seen = new HashSet<string>(StringComparer.Ordinal);
				foreach (JsonProperty property in document.RootElement.EnumerateObject())
				{
					switch (property.Name)
					{
						case "name":
						case "url":
						case "thumbprint":
						case "os":
							if (!seen.Add(property.Name))
							{
								error = "The server join token contains duplicate '" + property.Name + "' entries.";
								return false;
							}
							if (property.Value.ValueKind == JsonValueKind.String)
							{
								string value = property.Value.GetString();
								if (property.Name == "name")
									name = value;
								else if (property.Name == "url")
									url = value;
								else if (property.Name == "os")
									operatingSystem = value;
								else
								{
									sawThumbprint = true;
									thumbprint = value;
								}
							}
							else if (property.Value.ValueKind == JsonValueKind.Null &&
								(property.Name == "thumbprint" || property.Name == "os"))
							{
								if (property.Name == "os")
									operatingSystem = null;
								else
								{
									sawThumbprint = true;
									thumbprint = null;
								}
							}
							else
							{
								error = "The '" + property.Name + "' value in the server join token must be a string.";
								return false;
							}
							break;
						default:
							// Unknown properties are ignored so future token versions stay forward compatible.
							break;
					}
				}

				try
				{
					string validatedName = ValidateName(name);
					Uri uri = ValidateUrl(url);

					string fingerprint = null;
					if (sawThumbprint && !string.IsNullOrWhiteSpace(thumbprint))
						fingerprint = ClientBase.NormalizeCertificateFingerprint(thumbprint);
					if (fingerprint != null &&
						!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
						throw new ArgumentException("A server certificate fingerprint can only be used with an https:// server URL.");

					string operatingSystemText = NormalizeOperatingSystem(operatingSystem);

					data = new ServerJoinTokenData
					{
						Name = validatedName,
						Url = url.Trim(),
						CertificateFingerprint = fingerprint,
						Os = operatingSystemText
					};
					return true;
				}
				catch (ArgumentException ex)
				{
					// Validator messages are fixed strings and never interpolate token contents.
					error = ex.Message;
					return false;
				}
			}
		}

		private static bool IsBase64UrlChar(char character)
		{
			bool isLetter = (character >= 'A' && character <= 'Z') || (character >= 'a' && character <= 'z');
			bool isDigit = character >= '0' && character <= '9';
			bool isBase64UrlSymbol = character == '-' || character == '_';
			return isLetter || isDigit || isBase64UrlSymbol;
		}

		private static byte[] FromBase64Url(string payload)
		{
			switch (payload.Length % 4)
			{
				case 0:
					break;
				case 2:
					payload += "==";
					break;
				case 3:
					payload += "=";
					break;
				default:
					throw new FormatException("Invalid base64url length.");
			}
			return Convert.FromBase64String(payload.Replace('-', '+').Replace('_', '/'));
		}

		private static string ToBase64Url(byte[] bytes)
		{
			return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
		}

		private static string ValidateName(string name)
		{
			if (string.IsNullOrWhiteSpace(name))
				throw new ArgumentException("The server join token must include a server name.");
			string trimmed = name.Trim();
			if (trimmed.Length > MaxNameLength)
				throw new ArgumentException("The server name in the server join token must not exceed " + MaxNameLength + " characters.");
			foreach (char character in trimmed)
			{
				if (character < 0x20 || character == 0x7F)
					throw new ArgumentException("The server name in the server join token contains invalid characters.");
			}
			return trimmed;
		}

		/// <summary>
		/// Normalizes the optional detected-OS display text: absent/blank becomes null, surrounding
		/// whitespace is removed, and control characters or excessive length are rejected so the hint
		/// shown in the portal can never carry injected markup-like content into labels or selectors.
		/// </summary>
		private static string NormalizeOperatingSystem(string operatingSystem)
		{
			if (string.IsNullOrWhiteSpace(operatingSystem))
				return null;
			string trimmed = operatingSystem.Trim();
			if (trimmed.Length > MaxOperatingSystemLength)
				throw new ArgumentException("The operating system text in the server join token must not exceed " + MaxOperatingSystemLength + " characters.");
			foreach (char character in trimmed)
			{
				if (character < 0x20 || character == 0x7F)
					throw new ArgumentException("The operating system text in the server join token contains invalid characters.");
			}
			return trimmed;
		}

		private static Uri ValidateUrl(string url)
		{
			if (string.IsNullOrWhiteSpace(url))
				throw new ArgumentException("The server join token must include a server URL.");
			string trimmed = url.Trim();
			if (trimmed.Length > MaxUrlLength)
				throw new ArgumentException("The server URL in the server join token must not exceed " + MaxUrlLength + " characters.");
			if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri))
				throw new ArgumentException("The server URL in the server join token is not a valid absolute URL.");
			if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
				!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
				throw new ArgumentException("The server URL in the server join token must use http:// or https://.");
			if (string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length > 0)
				throw new ArgumentException("The server URL in the server join token must not contain credentials or an empty host.");
			// Uri normalization can strip an empty "user@" prefix, so also inspect the raw authority region.
			int authorityStart = trimmed.IndexOf("//", StringComparison.Ordinal);
			if (authorityStart >= 0)
			{
				int authorityEnd = trimmed.IndexOfAny(new[] { '/', '?', '#' }, authorityStart + 2);
				string authority = authorityEnd < 0
					? trimmed.Substring(authorityStart + 2)
					: trimmed.Substring(authorityStart + 2, authorityEnd - authorityStart - 2);
				if (authority.IndexOf('@') >= 0)
					throw new ArgumentException("The server URL in the server join token must not contain credentials or an empty host.");
			}
			return uri;
		}
	}
}