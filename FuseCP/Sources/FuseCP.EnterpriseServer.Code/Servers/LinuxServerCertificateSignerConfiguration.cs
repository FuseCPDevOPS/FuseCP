// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Globalization;

namespace FuseCP.EnterpriseServer
{
	public sealed class LinuxServerCertificateSignerConfiguration
	{
		public const string SignerUidSetting = "FUSECP_LINUX_CERTIFICATE_SIGNER_UID";
		public const string AuthorityThumbprintSetting = "FUSECP_LINUX_CERTIFICATE_AUTHORITY_THUMBPRINT";

		private LinuxServerCertificateSignerConfiguration(uint signerUid, string authorityThumbprint)
		{
			SignerUid = signerUid;
			AuthorityThumbprint = authorityThumbprint;
		}

		public uint SignerUid { get; }
		public string AuthorityThumbprint { get; }

		public static LinuxServerCertificateSignerConfiguration LoadFromEnvironment() =>
			Load(Environment.GetEnvironmentVariable);

		internal static LinuxServerCertificateSignerConfiguration Load(Func<string, string> getSetting)
		{
			ArgumentNullException.ThrowIfNull(getSetting);
			string signerUidValue = getSetting(SignerUidSetting);
			if (!uint.TryParse(signerUidValue, NumberStyles.None, CultureInfo.InvariantCulture, out uint signerUid) ||
				signerUid == 0)
				throw new InvalidOperationException(
					$"The {SignerUidSetting} setting must contain the explicitly configured non-root signer UID.");

			string thumbprint = getSetting(AuthorityThumbprintSetting);
			if (!IsSha1Thumbprint(thumbprint))
				throw new InvalidOperationException(
					$"The {AuthorityThumbprintSetting} setting must contain the explicitly configured 40-digit CA thumbprint.");

			return new LinuxServerCertificateSignerConfiguration(signerUid, thumbprint.ToUpperInvariant());
		}

		private static bool IsSha1Thumbprint(string value)
		{
			if (value == null || value.Length != 40)
				return false;
			foreach (char character in value)
			{
				if (!Uri.IsHexDigit(character))
					return false;
			}
			return true;
		}
	}
}
