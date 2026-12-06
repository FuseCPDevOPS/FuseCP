// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;

namespace FuseCP.EnterpriseServer
{
	internal static class ServerCertificateSigner
	{
		internal static ServerCertificateEnrollmentResult Issue(
			byte[] certificateSigningRequest,
			Uri serverUrl,
			string[] discoveredAddresses)
		{
			if (OperatingSystem.IsWindows())
				return WindowsServerCertificateSigner.Issue(certificateSigningRequest, serverUrl, discoveredAddresses);

			if (OperatingSystem.IsLinux())
			{
				LinuxServerCertificateSignerConfiguration configuration =
					LinuxServerCertificateSignerConfiguration.LoadFromEnvironment();
				return LinuxServerCertificateSigner.Issue(
					certificateSigningRequest,
					serverUrl,
					discoveredAddresses,
					configuration.SignerUid,
					configuration.AuthorityThumbprint);
			}

			throw new PlatformNotSupportedException("Server certificate issuance requires a supported Enterprise host.");
		}
	}
}
