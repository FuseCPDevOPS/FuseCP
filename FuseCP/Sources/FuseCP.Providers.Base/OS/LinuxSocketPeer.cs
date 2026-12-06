// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.ComponentModel;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FuseCP.Providers.OS
{
	[SupportedOSPlatform("linux")]
	public static class LinuxSocketPeer
	{
		public static uint GetUserId(Socket socket)
		{
			ArgumentNullException.ThrowIfNull(socket);
			uint length = (uint)Marshal.SizeOf<PeerCredentials>();
			int descriptor = checked((int)socket.SafeHandle.DangerousGetHandle());
			if (GetSocketOption(descriptor, 1, 17, out PeerCredentials credentials, ref length) != 0)
				throw new IOException("Unable to authenticate the local socket peer.",
					new Win32Exception(Marshal.GetLastPInvokeError()));
			if (length != Marshal.SizeOf<PeerCredentials>() || credentials.ProcessId <= 0)
				throw new IOException("The local socket peer credentials are invalid.");
			return credentials.UserId;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct PeerCredentials
		{
			internal int ProcessId;
			internal uint UserId;
			internal uint GroupId;
		}

		[DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
		private static extern int GetSocketOption(int socket, int level, int name, out PeerCredentials value, ref uint length);
	}
}
