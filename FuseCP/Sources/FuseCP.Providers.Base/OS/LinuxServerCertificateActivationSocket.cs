// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace FuseCP.Providers.OS
{
	[SupportedOSPlatform("linux")]
	public static class LinuxServerCertificateActivationSocket
	{
		public const string Path = "/run/fusecp-agent-activator/activation.sock";

		// Transitional alias: pre-rename installs created the activator socket under
		// /run/fusecp-server-activator. Callers fall back to it and the helper binds
		// it as well while older components may still be present. Remove after one
		// release cycle.
		public const string LegacyPath = "/run/fusecp-server-activator/activation.sock";

		public static void RequireRootPeer(Socket socket)
		{
			if (LinuxSocketPeer.GetUserId(socket) != 0)
				throw new UnauthorizedAccessException("The Server certificate socket peer must run as root.");
		}
	}
}
