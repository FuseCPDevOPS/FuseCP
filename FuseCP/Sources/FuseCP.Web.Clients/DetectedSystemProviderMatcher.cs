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
using System.Text.RegularExpressions;

namespace FuseCP.Web.Clients
{
	/// <summary>
	/// Result of matching a detected operating-system string against the System provider
	/// display names offered by the portal's Add Server form.
	/// </summary>
	public sealed class DetectedSystemProviderMatch
	{
		private DetectedSystemProviderMatch(bool found, int index, bool wasGuessed)
		{
			Found = found;
			Index = index;
			WasGuessed = wasGuessed;
		}

		/// <summary>A unique provider entry was matched.</summary>
		public bool Found { get; }

		/// <summary>Index into the caller-provided display-name list; valid only when <see cref="Found"/> is true.</summary>
		public int Index { get; }

		/// <summary>True when the entry was derived from a build-number heuristic rather than a direct name match; callers should surface this as a best guess.</summary>
		public bool WasGuessed { get; }

		internal static DetectedSystemProviderMatch NotFound() => new DetectedSystemProviderMatch(false, -1, false);

		internal static DetectedSystemProviderMatch NameMatch(int index) => new DetectedSystemProviderMatch(true, index, false);

		internal static DetectedSystemProviderMatch GuessedMatch(int index) => new DetectedSystemProviderMatch(true, index, true);
	}

	/// <summary>
	/// Maps the operating-system description carried by a server join token onto a System
	/// provider display name for preselection in the portal's Add Server form. Matching is
	/// deliberately conservative: a provider is selected only when exactly one dropdown entry
	/// can claim the detection, so customized or renamed provider sets degrade to "nothing
	/// preselected" instead of a wrong pick. The Add Server flow still verifies the chosen
	/// provider on the target machine (IsInstalled), so a best-guess selection fails loudly
	/// rather than silently registering the wrong provider.
	/// </summary>
	public static class DetectedSystemProviderMatcher
	{
		// Legacy installers emit RuntimeInformation.OSDescription verbatim, which is always
		// "Microsoft Windows 10.0.<build>" on every current Windows release (Windows 10,
		// Windows 11, Server 2016-2025 alike): no product name, no client/server distinction.
		// The ladder below resolves such strings to a preferred Windows Server provider.
		// Thresholds mirror WindowsOSInfo.GetVersion (FuseCP.Providers.Base/OS/WindowsOSInfo.cs)
		// and the provider IsInstalled() acceptance matrices:
		//   Windows Server 2016 provider accepts Server 2016 and Windows 10 clients;
		//   Windows Server 2019 provider accepts Server 2019 only;
		//   Windows Server 2022 provider accepts Server 2022 and Windows 11 clients;
		//   Windows Server 2025 provider accepts Server 2025 only.
		// Where a build is shared by a client and a server SKU (26100+: Windows 11 24H2 vs
		// Server 2025; 17763: Windows 10 1809 vs Server 2019) the server SKU is preferred,
		// because join tokens originate from server installations.
		private const int Server2025Build = 26000;
		private const int Server2022Build = 20348;
		private const int Windows10ModernClientBuild = 18362;
		private const int Server2019Build = 17763;

		private const string WindowsServer2016Provider = "Windows Server 2016";
		private const string WindowsServer2019Provider = "Windows Server 2019";
		private const string WindowsServer2022Provider = "Windows Server 2022";
		private const string WindowsServer2025Provider = "Windows Server 2025";

		private static readonly Regex LegacyWindowsDescription = new Regex(
			@"^(?:Microsoft\s+)?Windows\s+(?<major>\d+)\.(?<minor>\d+)(?:\.(?<build>\d+))?",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>
		/// Returns the unique provider entry claimed by <paramref name="detectedOperatingSystem"/>,
		/// or a not-found result when the detection is empty, ambiguous, or unknown.
		/// </summary>
		/// <param name="detectedOperatingSystem">The token-carried OS description, e.g. "Microsoft Windows 10.0.26100" or "Ubuntu 24.04 LTS".</param>
		/// <param name="providerDisplayNames">Provider display names aligned with the dropdown entries; indices are returned positionally.</param>
		public static DetectedSystemProviderMatch TryMatch(string detectedOperatingSystem, IReadOnlyList<string> providerDisplayNames)
		{
			if (string.IsNullOrWhiteSpace(detectedOperatingSystem) || providerDisplayNames == null)
				return DetectedSystemProviderMatch.NotFound();

			string detected = detectedOperatingSystem.Trim();
			string[] names = new string[providerDisplayNames.Count];
			for (int i = 0; i < names.Length; i++)
				names[i] = providerDisplayNames[i]?.Trim();

			// Tier A: exact display-name match (historical behavior).
			List<int> exact = FindMatches(names, name =>
				name != null && string.Equals(name, detected, StringComparison.OrdinalIgnoreCase));
			if (exact.Count == 1)
				return DetectedSystemProviderMatch.NameMatch(exact[0]);

			// Tier B: friendly product names such as "Windows Server 2022 Standard" start with
			// the seeded provider display name; forward-compatible with richer detection.
			List<int> prefix = FindMatches(names, name =>
				!string.IsNullOrEmpty(name) && detected.StartsWith(name, StringComparison.OrdinalIgnoreCase));
			if (prefix.Count == 1)
				return DetectedSystemProviderMatch.NameMatch(prefix[0]);

			// Tier C: deb/rpm-installed agents run under the single seeded Unix system provider;
			// route any clearly non-Windows detection there (historical behavior).
			if (detected.IndexOf("Windows", StringComparison.OrdinalIgnoreCase) < 0)
			{
				List<int> unix = FindMatches(names, name =>
					!string.IsNullOrEmpty(name) &&
					(name.StartsWith("Unix", StringComparison.OrdinalIgnoreCase) ||
					 name.StartsWith("Linux", StringComparison.OrdinalIgnoreCase)));
				if (unix.Count == 1)
					return DetectedSystemProviderMatch.NameMatch(unix[0]);
			}

			// Tier D: legacy raw "Microsoft Windows 10.0.<build>" descriptions resolve through
			// the build ladder; every selection here is a best guess and must be labeled as such.
			Match legacy = LegacyWindowsDescription.Match(detected);
			if (legacy.Success && legacy.Groups["major"].Value == "10" &&
				legacy.Groups["build"].Success && int.TryParse(legacy.Groups["build"].Value, out int build))
			{
				string preferred = PreferredWindowsProvider(build);
				List<int> guess = FindMatches(names, name =>
					string.Equals(name, preferred, StringComparison.OrdinalIgnoreCase));
				if (guess.Count == 1)
					return DetectedSystemProviderMatch.GuessedMatch(guess[0]);
			}

			return DetectedSystemProviderMatch.NotFound();
		}

		private static string PreferredWindowsProvider(int build)
		{
			if (build >= Server2025Build)
				return WindowsServer2025Provider;
			if (build >= Server2022Build)
				return WindowsServer2022Provider;
			if (build >= Windows10ModernClientBuild)
				return WindowsServer2016Provider;
			if (build >= Server2019Build)
				return WindowsServer2019Provider;
			// Older 10.0.x builds (including the 14393 Windows 10 1607 / Server 2016 tie) are
			// Windows 10 clients per the IsInstalled matrix, which the 2016 provider accepts.
			return WindowsServer2016Provider;
		}

		private static List<int> FindMatches(string[] names, Func<string, bool> predicate)
		{
			var matches = new List<int>();
			for (int i = 0; i < names.Length; i++)
				if (predicate(names[i]))
					matches.Add(i);
			return matches;
		}
	}
}