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
using System.Text.RegularExpressions;

namespace FuseCP.Core
{
	/// <summary>
	/// Canonical comparison helpers for feed release tags (e.g. "v2.0.0") and installed assembly
	/// file versions (e.g. "2.0.0.0"), shared by the update feed orchestrator and the portal UI.
	/// </summary>
	public static class ServerVersionCompare
	{
		public static string StripVersionPrefix(string value) =>
			!string.IsNullOrEmpty(value) && (value[0] == 'v' || value[0] == 'V') ? value.Substring(1) : value ?? string.Empty;

		/// <summary>
		/// Compares an installed component version with a feed release tag. When either side carries a
		/// prerelease suffix (e.g. "2.0.0-beta.21"), exact release identity is required: the normalized
		/// strings must be equal, because numeric-component comparison would treat every 2.0.0 prerelease
		/// as interchangeable. Otherwise the first three numeric components are compared ("2.0.0.0"
		/// matches "v2.0.0"). Returns false when either side cannot be parsed so callers never skip on
		/// an unverified match.
		/// </summary>
		public static bool VersionsMatch(string installedVersion, string targetVersion)
		{
			var installedText = Normalize(installedVersion);
			var targetText = Normalize(targetVersion);
			if (installedText == null || targetText == null)
				return false;

			if (HasPreReleaseSuffix(installedText) || HasPreReleaseSuffix(targetText))
				return string.Equals(installedText, targetText, StringComparison.OrdinalIgnoreCase);

			return TryParseComparableVersion(installedText, out var installed) &&
				TryParseComparableVersion(targetText, out var target) &&
				installed.Major == target.Major && installed.Minor == target.Minor && installed.Build == target.Build;
		}

		private static string Normalize(string value)
		{
			if (string.IsNullOrWhiteSpace(value)) return null;
			var text = StripVersionPrefix(value.Trim());
			return text.Length == 0 ? null : text;
		}

		/// <summary>
		/// Identifies the prerelease channel from the leading alphabetic SemVer identifier —
		/// "beta.21" yields "beta", "rc.1" yields "rc" — so UIs can label channels distinctly.
		/// Returns null for stable versions or anything without a recognizable channel word.
		/// </summary>
		public static string GetPreReleaseChannel(string version)
		{
			var text = Normalize(version);
			if (text == null) return null;
			var match = Regex.Match(text, @"^\d+(?:\.\d+){0,3}-([A-Za-z]+)");
			return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
		}

		private static bool HasPreReleaseSuffix(string normalizedVersion) =>
			Regex.IsMatch(normalizedVersion, @"^\d+(\.\d+){0,3}-\S");

		private static bool TryParseComparableVersion(string value, out Version version)
		{
			version = null;
			if (string.IsNullOrWhiteSpace(value)) return false;
			var text = StripVersionPrefix(value.Trim());
			var match = Regex.Match(text, @"^[0-9]+(\.[0-9]+){0,2}");
			return match.Success && Version.TryParse(match.Value, out version);
		}
	}
}