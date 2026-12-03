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
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace FuseCP.Providers.OS
{
	public static class ServerCertificateAddresses
	{
		public const int MaximumAddressCount = 128;

		[SupportedOSPlatform("windows")]
		public static string[] Discover()
		{
			var addresses = new List<string>();
			foreach (NetworkInterface networkInterface in NetworkInterface.GetAllNetworkInterfaces())
			{
				if (networkInterface.OperationalStatus != OperationalStatus.Up ||
					networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
					continue;

				foreach (UnicastIPAddressInformation unicast in networkInterface.GetIPProperties().UnicastAddresses)
				{
					if (IsEligible(unicast.Address, unicast.DuplicateAddressDetectionState, unicast.SuffixOrigin))
						addresses.Add(unicast.Address.ToString());
				}
			}

			return Normalize(addresses);
		}

		public static bool IsEligible(IPAddress address, DuplicateAddressDetectionState state, SuffixOrigin suffixOrigin)
		{
			return state == DuplicateAddressDetectionState.Preferred &&
				IsEligibleAddress(address) &&
				(address.AddressFamily != AddressFamily.InterNetworkV6 ||
					(suffixOrigin != SuffixOrigin.Random && suffixOrigin != SuffixOrigin.Other));
		}

		public static string[] Normalize(IEnumerable<string> addresses)
		{
			ArgumentNullException.ThrowIfNull(addresses);
			var normalized = new HashSet<string>(StringComparer.Ordinal);
			int count = 0;
			foreach (string value in addresses)
			{
				if (++count > MaximumAddressCount)
					throw new ArgumentException("The Server returned too many certificate addresses.", nameof(addresses));
				if (!IPAddress.TryParse(value, out IPAddress address) || !IsEligibleAddress(address))
					throw new ArgumentException("The Server returned an invalid or ineligible certificate address.", nameof(addresses));
				normalized.Add(address.ToString());
			}
			return normalized.OrderBy(value => value, StringComparer.Ordinal).ToArray();
		}

		private static bool IsEligibleAddress(IPAddress address)
		{
			if (address == null || IPAddress.IsLoopback(address))
				return false;
			if (address.AddressFamily == AddressFamily.InterNetwork)
			{
				byte[] bytes = address.GetAddressBytes();
				return bytes[0] != 0 && bytes[0] < 224 &&
					!(bytes[0] == 169 && bytes[1] == 254);
			}
			if (address.AddressFamily == AddressFamily.InterNetworkV6)
			{
				return !address.Equals(IPAddress.IPv6Any) && !address.IsIPv4MappedToIPv6 &&
					!address.IsIPv6LinkLocal && !address.IsIPv6Multicast &&
					!address.IsIPv6SiteLocal && address.ScopeId == 0;
			}
			return false;
		}
	}
}
