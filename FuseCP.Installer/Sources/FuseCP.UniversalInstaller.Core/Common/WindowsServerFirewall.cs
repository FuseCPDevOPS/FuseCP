// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace FuseCP.UniversalInstaller;

public static class WindowsServerFirewall
{
	private const string Prefix = "FuseCP Server ";
	private const string Group = "FuseCP Installer";

	public static bool TryNormalizeAddress(string value, out string address)
	{
		address = null;
		if (string.IsNullOrWhiteSpace(value)) return false;
		value = value.Trim();
		if (value.Contains('%')) return false;
		if (value.Contains('/'))
		{
			if (!IPNetwork.TryParse(value, out var network) || network.PrefixLength == 0 ||
				network.BaseAddress.IsIPv4MappedToIPv6 || network.BaseAddress.IsIPv6Multicast ||
				(network.BaseAddress.AddressFamily == AddressFamily.InterNetwork && network.BaseAddress.GetAddressBytes()[0] >= 224)) return false;
			address = network.ToString();
			return true;
		}
		if (!IPAddress.TryParse(value, out var ip) || ip.Equals(IPAddress.Any) ||
			ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast) ||
			ip.IsIPv4MappedToIPv6 || ip.IsIPv6Multicast ||
			(ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes()[0] >= 224)) return false;
		address = ip.ToString();
		return true;
	}

	public static string NewRuleName() => Prefix + Guid.NewGuid().ToString("N");

	private static void ValidateRuleName(string name)
	{
		if (name == null || !name.StartsWith(Prefix, StringComparison.Ordinal) ||
			!Guid.TryParseExact(name.Substring(Prefix.Length), "N", out _))
			throw new InvalidOperationException("The saved Server firewall rule name is invalid.");
	}

	[SupportedOSPlatform("windows")]
	private static dynamic Policy()
	{
		var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true);
		return Activator.CreateInstance(type);
	}

	[SupportedOSPlatform("windows")]
	public static void Add(string name, int port, string remoteAddress, bool includePublicProfile)
	{
		ValidateRuleName(name);
		if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
		if (!TryNormalizeAddress(remoteAddress, out var remote))
			throw new ArgumentException("A specific IP address or non-zero CIDR subnet is required.", nameof(remoteAddress));

		dynamic policy = Policy();
		dynamic rules = policy.Rules;
		foreach (dynamic existing in rules)
			if (string.Equals((string)existing.Name, name, StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException($"Firewall rule '{name}' already exists.");
		var type = Type.GetTypeFromProgID("HNetCfg.FWRule", true);
		dynamic rule = Activator.CreateInstance(type);
		rule.Name = name;
		rule.Grouping = Group;
		rule.Description = "FuseCP Server access from the configured Enterprise Server.";
		rule.Direction = 1;
		rule.Action = 1;
		rule.Protocol = 6;
		rule.LocalPorts = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
		rule.RemoteAddresses = remote;
		rule.Profiles = includePublicProfile ? 7 : 3;
		rule.Enabled = true;
		rules.Add(rule);
	}

	[SupportedOSPlatform("windows")]
	public static void Remove(string name)
	{
		ValidateRuleName(name);
		dynamic policy = Policy();
		dynamic rules = policy.Rules;
		var matches = 0;
		foreach (dynamic rule in rules)
		{
			if (!string.Equals((string)rule.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
			if (!string.Equals((string)rule.Grouping, Group, StringComparison.Ordinal))
				throw new InvalidOperationException($"Firewall rule '{name}' is not owned by the FuseCP installer.");
			matches++;
		}
		if (matches > 1) throw new InvalidOperationException($"Firewall rule '{name}' is ambiguous.");
		if (matches == 1) rules.Remove(name);
	}
}
