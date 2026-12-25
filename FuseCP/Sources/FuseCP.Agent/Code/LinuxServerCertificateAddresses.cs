// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FuseCP.Providers.OS;

#nullable enable annotations

namespace FuseCP.Agent
{
	internal static class LinuxServerCertificateAddresses
	{
		private const int NetlinkRoute = 0;
		private const int AfNetlink = 16;
		private const int SockRaw = 3;
		private const int SockCloexec = 0x80000;
		private const int MsgTrunc = 0x20;
		private const ushort NetlinkDone = 3;
		private const ushort NetlinkError = 2;
		private const ushort NewAddress = 20;
		private const ushort GetAddress = 22;
		private const ushort RequestDump = 0x301;
		private const uint Sequence = 1;
		private const uint UnusableFlags = 0x04 | 0x08 | 0x20 | 0x40;
		private const uint RandomIpv6Flags = 0x01 | 0x800;
		private const int MaximumDatagramBytes = 1024 * 1024;
		private const int MaximumMessages = 4096;

		[SupportedOSPlatform("linux")]
		internal static string[] Discover()
		{
			if (!System.OperatingSystem.IsLinux())
				throw new PlatformNotSupportedException("Linux address discovery requires Linux.");

			var interfaces = new HashSet<uint>(NetworkInterface.GetAllNetworkInterfaces()
				.Where(network =>
					network.OperationalStatus == OperationalStatus.Up &&
					network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
				.SelectMany(GetInterfaceAddressIndexes));

			int socket = Socket(AfNetlink, SockRaw | SockCloexec, NetlinkRoute);
			if (socket < 0) throw NativeError("open the address discovery socket");
			try
			{
				var local = new NetlinkAddress { Family = AfNetlink };
				if (Bind(socket, ref local, (uint)Marshal.SizeOf<NetlinkAddress>()) != 0)
					throw NativeError("bind the address discovery socket");

				byte[] request = new byte[24];
				BitConverter.GetBytes(request.Length).CopyTo(request, 0);
				BitConverter.GetBytes(GetAddress).CopyTo(request, 4);
				BitConverter.GetBytes(RequestDump).CopyTo(request, 6);
				BitConverter.GetBytes(Sequence).CopyTo(request, 8);
				var kernel = new NetlinkAddress { Family = AfNetlink };
				if (SendTo(socket, request, (nuint)request.Length, 0, ref kernel,
					(uint)Marshal.SizeOf<NetlinkAddress>()) != request.Length)
					throw NativeError("request Linux addresses");

				var result = new List<string>();
				byte[] buffer = new byte[MaximumDatagramBytes];
				Stopwatch timeout = Stopwatch.StartNew();
				bool done = false;
				for (int count = 0; !done && count < MaximumMessages; count++)
				{
					int remaining = 10000 - (int)Math.Min(timeout.ElapsedMilliseconds, 10000);
					var descriptor = new PollDescriptor { FileDescriptor = socket, Events = 1 };
					if (remaining <= 0 || Poll(ref descriptor, 1, remaining) != 1 || (descriptor.ReturnedEvents & 1) == 0)
						throw new IOException("Linux address discovery timed out or the socket failed.");
					uint addressLength = (uint)Marshal.SizeOf<NetlinkAddress>();
					nint received = ReceiveFrom(socket, buffer, (nuint)buffer.Length, MsgTrunc, out NetlinkAddress sender, ref addressLength);
					if (received < 0) throw NativeError("receive Linux addresses");
					if (received == 0 || received > buffer.Length || addressLength != Marshal.SizeOf<NetlinkAddress>() ||
						sender.Family != AfNetlink || sender.PortId != 0)
						throw new InvalidDataException("Linux address discovery received an invalid or truncated kernel response.");
					done = ParseDatagram(buffer.AsSpan(0, (int)received), interfaces, result);
				}
				if (!done) throw new InvalidDataException("Linux address discovery exceeded its message limit.");
				return ServerCertificateAddresses.Normalize(result);
			}
			finally
			{
				if (Close(socket) != 0)
					throw NativeError("close the address discovery socket");
			}
		}

		private static IEnumerable<uint> GetInterfaceAddressIndexes(NetworkInterface network)
		{
			IPInterfaceProperties properties = network.GetIPProperties();
			IPv4InterfaceProperties ipv4 = properties.GetIPv4Properties();
			IPv6InterfaceProperties ipv6 = properties.GetIPv6Properties();
			if (ipv4 != null && ipv4.Index > 0) yield return (uint)ipv4.Index;
			if (ipv6 != null && ipv6.Index > 0) yield return (uint)ipv6.Index;
		}

		internal static bool ParseDatagram(ReadOnlySpan<byte> data, ISet<uint> interfaces, List<string> addresses)
		{
			bool done = false;
			while (!data.IsEmpty)
			{
				if (data.Length < 16) throw new InvalidDataException("Incomplete Linux netlink header.");
				uint length = BitConverter.ToUInt32(data);
				if (length < 16 || length > data.Length) throw new InvalidDataException("Invalid Linux netlink message length.");
				ushort type = BitConverter.ToUInt16(data.Slice(4));
				ushort flags = BitConverter.ToUInt16(data.Slice(6));
				if (BitConverter.ToUInt32(data.Slice(8)) != Sequence || (flags & 0x10) != 0)
					throw new InvalidDataException("Linux address discovery was interrupted or returned an unexpected sequence.");
				ReadOnlySpan<byte> payload = data.Slice(16, checked((int)length - 16));
				if (type == NetlinkDone)
				{
					if ((payload.Length > 0 && payload.Length < 4) ||
						(payload.Length >= 4 && BitConverter.ToInt32(payload) != 0))
						throw new IOException("Linux address discovery failed.");
					done = true;
				}
				else if (type == NetlinkError)
				{
					if (payload.Length < 4 || BitConverter.ToInt32(payload) != 0)
						throw new IOException("Linux address discovery returned a kernel error.");
				}
				else if (type == NewAddress)
					ParseAddress(payload, interfaces, addresses);
				else
					throw new InvalidDataException("Linux address discovery returned an unexpected message type.");

				int alignedLength = checked(((int)length + 3) & ~3);
				if (alignedLength > data.Length) throw new InvalidDataException("Incomplete Linux netlink padding.");
				data = data.Slice(alignedLength);
				if (done && !data.IsEmpty) throw new InvalidDataException("Unexpected data after Linux address discovery completion.");
			}
			return done;
		}

		private static void ParseAddress(ReadOnlySpan<byte> payload, ISet<uint> interfaces, List<string> addresses)
		{
			if (payload.Length < 8) throw new InvalidDataException("Incomplete Linux address message.");
			int family = payload[0];
			uint flags = payload[2];
			uint index = BitConverter.ToUInt32(payload.Slice(4));
			if (!interfaces.Contains(index) || (family != 2 && family != 10)) return;
			int addressLength = family == 2 ? 4 : 16;
			IPAddress? address = null;
			IPAddress? local = null;
			payload = payload.Slice(8);
			while (!payload.IsEmpty)
			{
				if (payload.Length < 4) throw new InvalidDataException("Incomplete Linux address attribute.");
				int length = BitConverter.ToUInt16(payload);
				ushort type = (ushort)(BitConverter.ToUInt16(payload.Slice(2)) & 0x3fff);
				if (length < 4 || length > payload.Length) throw new InvalidDataException("Invalid Linux address attribute length.");
				ReadOnlySpan<byte> value = payload.Slice(4, length - 4);
				if (type == 8)
				{
					if (value.Length != 4) throw new InvalidDataException("Invalid Linux address flags.");
					flags = BitConverter.ToUInt32(value);
				}
				else if (type == 1 || type == 2)
				{
					if (value.Length != addressLength) throw new InvalidDataException("Invalid Linux address value.");
					if (type == 1) address = new IPAddress(value);
					else local = new IPAddress(value);
				}
				int alignedLength = (length + 3) & ~3;
				if (alignedLength > payload.Length) throw new InvalidDataException("Incomplete Linux address attribute padding.");
				payload = payload.Slice(alignedLength);
			}

			address = local ?? address;
			if (address == null) throw new InvalidDataException("Linux address message has no address.");
			if ((flags & UnusableFlags) != 0 || (family == 10 && (flags & RandomIpv6Flags) != 0))
				return;
			if (ServerCertificateAddresses.IsEligible(address, DuplicateAddressDetectionState.Preferred, SuffixOrigin.Manual))
			{
				if (addresses.Count >= ServerCertificateAddresses.MaximumAddressCount)
					throw new InvalidDataException("Linux address discovery exceeded the permitted address count.");
				addresses.Add(address.ToString());
			}
		}

		private static IOException NativeError(string action) =>
			new IOException($"Cannot {action}.", new Win32Exception(Marshal.GetLastPInvokeError()));

		[StructLayout(LayoutKind.Sequential)]
		private struct NetlinkAddress
		{
			internal ushort Family;
			internal ushort Padding;
			internal uint PortId;
			internal uint Groups;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct PollDescriptor
		{
			internal int FileDescriptor;
			internal short Events;
			internal short ReturnedEvents;
		}

		[DllImport("libc", EntryPoint = "socket", SetLastError = true)]
		private static extern int Socket(int domain, int type, int protocol);
		[DllImport("libc", EntryPoint = "bind", SetLastError = true)]
		private static extern int Bind(int socket, ref NetlinkAddress address, uint length);
		[DllImport("libc", EntryPoint = "sendto", SetLastError = true)]
		private static extern nint SendTo(int socket, byte[] buffer, nuint length, int flags, ref NetlinkAddress address, uint addressLength);
		[DllImport("libc", EntryPoint = "recvfrom", SetLastError = true)]
		private static extern nint ReceiveFrom(int socket, byte[] buffer, nuint length, int flags, out NetlinkAddress address, ref uint addressLength);
		[DllImport("libc", EntryPoint = "poll", SetLastError = true)]
		private static extern int Poll(ref PollDescriptor descriptors, nuint count, int timeout);
		[DllImport("libc", EntryPoint = "close", SetLastError = true)]
		private static extern int Close(int socket);
	}
}
