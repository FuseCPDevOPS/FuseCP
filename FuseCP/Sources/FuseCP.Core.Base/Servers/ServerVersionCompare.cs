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
		/// Compares a Server-reported assembly file version (e.g. "2.0.0.0") with a feed release
		/// tag (e.g. "v2.0.0") on the first three numeric components. Returns false when either
		/// side cannot be parsed so callers never skip on an unverified match.
		/// </summary>
		public static bool VersionsMatch(string installedVersion, string targetVersion)
		{
			if (!TryParseComparableVersion(installedVersion, out var installed) ||
				!TryParseComparableVersion(targetVersion, out var target))
				return false;
			return installed.Major == target.Major && installed.Minor == target.Minor && installed.Build == target.Build;
		}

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