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

using FuseCP.Web.Clients;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	/// <summary>
	/// Tests for the join-token detected-OS to System provider matcher used by the portal's
	/// Add Server form preselection. The seeded provider set mirrors the database seed:
	/// Windows Server 2016/2019/2022/2025 plus the single Unix System provider.
	/// </summary>
	[TestClass]
	public class DetectedSystemProviderMatcherTests
	{
		private const int Provider2016 = 0;
		private const int Provider2019 = 1;
		private const int Provider2022 = 2;
		private const int Provider2025 = 3;
		private const int ProviderUnix = 4;

		private static readonly string[] SeededProviders =
		{
			"Windows Server 2016",
			"Windows Server 2019",
			"Windows Server 2022",
			"Windows Server 2025",
			"Unix System"
		};

		private static void AssertSelected(string detected, string[] providers, int expectedIndex, bool expectedGuessed)
		{
			DetectedSystemProviderMatch match = DetectedSystemProviderMatcher.TryMatch(detected, providers);
			Assert.IsTrue(match.Found, $"Expected '{detected}' to select index {expectedIndex}.");
			Assert.AreEqual(expectedIndex, match.Index);
			Assert.AreEqual(expectedGuessed, match.WasGuessed);
		}

		private static void AssertNotFound(string detected, string[] providers)
		{
			DetectedSystemProviderMatch match = DetectedSystemProviderMatcher.TryMatch(detected, providers);
			Assert.IsFalse(match.Found, $"Expected '{detected}' to leave the selection untouched.");
			Assert.AreEqual(-1, match.Index);
		}

		[TestMethod]
		public void ExactDisplayNameMatchSelectsProvider()
		{
			AssertSelected("Windows Server 2022", SeededProviders, Provider2022, false);
			AssertSelected("Unix System", SeededProviders, ProviderUnix, false);
		}

		[TestMethod]
		public void ExactDisplayNameMatchIsCaseInsensitiveAndTrimmed()
		{
			AssertSelected("windows server 2025", SeededProviders, Provider2025, false);
			AssertSelected("  Windows Server 2019  ", SeededProviders, Provider2019, false);
		}

		[TestMethod]
		public void FriendlyProductNamePrefixMatchSelectsProvider()
		{
			AssertSelected("Windows Server 2022 Standard", SeededProviders, Provider2022, false);
			AssertSelected("Windows Server 2019 Datacenter", SeededProviders, Provider2019, false);
		}

		[TestMethod]
		public void LegacyRawWindowsDescriptionPrefersServerSkusOverClientEditions()
		{
			// Build 26100 is shared by Windows 11 24H2 and Server 2025; the server SKU wins.
			AssertSelected("Microsoft Windows 10.0.26100", SeededProviders, Provider2025, true);
			// Build 17763 is shared by Windows 10 1809 and Server 2019; the server SKU wins.
			AssertSelected("Microsoft Windows 10.0.17763", SeededProviders, Provider2019, true);
		}

		[TestMethod]
		public void BuildLadderResolvesKnownBands()
		{
			// Server-only and client bands per the provider IsInstalled() acceptance matrices.
			AssertSelected("Microsoft Windows 10.0.20348", SeededProviders, Provider2022, true);
			AssertSelected("Microsoft Windows 10.0.22631", SeededProviders, Provider2022, true);
			AssertSelected("Microsoft Windows 10.0.19045", SeededProviders, Provider2016, true);
			AssertSelected("Microsoft Windows 10.0.18362", SeededProviders, Provider2016, true);
			AssertSelected("Microsoft Windows 10.0.14393", SeededProviders, Provider2016, true);
			AssertSelected("Microsoft Windows 10.0.10240", SeededProviders, Provider2016, true);
		}

		[TestMethod]
		public void LegacyDescriptionWithoutBuildNumberIsNotMatched()
		{
			AssertNotFound("Microsoft Windows 10.0", SeededProviders);
			AssertNotFound("Microsoft Windows", SeededProviders);
		}

		[TestMethod]
		public void SurroundingWhitespaceInLegacyDescriptionIsTolerated()
		{
			AssertSelected("  Microsoft Windows 10.0.17763 ", SeededProviders, Provider2019, true);
		}

		[TestMethod]
		public void NonWindowsDetectionFallsBackToUnixProvider()
		{
			AssertSelected("Ubuntu 24.04 LTS", SeededProviders, ProviderUnix, false);
			AssertSelected("#1 SMP PREEMPT_DYNAMIC Thu Jun 27 10:39:36 UTC 2024", SeededProviders, ProviderUnix, false);
		}

		[TestMethod]
		public void EmptyOrGarbageDetectionsLeaveSelectionUntouched()
		{
			AssertNotFound(null, SeededProviders);
			AssertNotFound("", SeededProviders);
			AssertNotFound("   ", SeededProviders);
			AssertNotFound("Windows NT", SeededProviders);
		}

		[TestMethod]
		public void UnparseableNonWindowsTextStillRoutesToUnixProvider()
		{
			// Historical parity: any detection that is clearly not Windows lands on the single
			// seeded Unix system provider, even when the text carries no recognizable distribution.
			AssertSelected("???", SeededProviders, ProviderUnix, false);
		}

		[TestMethod]
		public void NullProviderListLeavesSelectionUntouched()
		{
			AssertNotFound("Microsoft Windows 10.0.26100", null);
		}

		[TestMethod]
		public void MissingCandidateProviderLeavesSelectionUntouched()
		{
			// A customized dropdown without the preferred Windows provider must not force a pick.
			AssertNotFound("Microsoft Windows 10.0.26100", new[] { "Unix System" });
			AssertNotFound("Windows Server 2025", new[] { "Unix System" });
		}

		[TestMethod]
		public void DuplicateDisplayNamesAreTreatedAsAmbiguous()
		{
			AssertNotFound("Windows Server 2025", new[] { "Windows Server 2025", "Windows Server 2025" });
			AssertNotFound("Microsoft Windows 10.0.20348", new[] { "Windows Server 2022", "Windows Server 2022" });
		}

		[TestMethod]
		public void AmbiguousFriendlyNamePrefixesLeaveSelectionUntouched()
		{
			// Two entries claim "Windows Server 2022 ..." equally; nothing is uniquely selected.
			AssertNotFound("Windows Server 2022 R2", new[] { "Windows Server 202", "Windows Server 2022" });
		}

		[TestMethod]
		public void UnknownWindowsMajorVersionIsNotMatched()
		{
			AssertNotFound("Microsoft Windows 12.0.30000", SeededProviders);
		}
	}
}