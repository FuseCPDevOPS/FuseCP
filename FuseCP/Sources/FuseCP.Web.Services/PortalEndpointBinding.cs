// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Net;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace FuseCP.Web.Services;

internal static class PortalEndpointBinding
{
	internal static void Listen(KestrelServerOptions options, bool isPortal, string host, int port,
		Action<ListenOptions> configure)
	{
		if (isPortal && string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
			options.ListenLocalhost(port, configure);
		else if (isPortal && host != null &&
			IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address))
			options.Listen(address, port, configure);
		else
			options.ListenAnyIP(port, configure);
	}
}
