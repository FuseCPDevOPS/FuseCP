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
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;

namespace FuseCP.EnterpriseServer
{
	internal static class ServerCertificateFingerprintProbe
	{
		private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

		internal static string Read(string serverUrl)
		{
			if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out Uri uri) ||
				!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				string.IsNullOrWhiteSpace(uri.Host) ||
				!string.IsNullOrEmpty(uri.UserInfo))
				throw new ArgumentException("A valid HTTPS Server URL without embedded credentials is required.", nameof(serverUrl));

			using var timeout = new CancellationTokenSource(Timeout);
			using var client = new TcpClient();
			client.ConnectAsync(uri.DnsSafeHost, uri.Port, timeout.Token).GetAwaiter().GetResult();

			string fingerprint = null;
			using var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false,
				(_, certificate, _, _) =>
				{
					if (certificate == null)
						return false;

					fingerprint = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
					return true;
				});
			tls.AuthenticateAsClientAsync(
				new SslClientAuthenticationOptions { TargetHost = uri.DnsSafeHost },
				timeout.Token).GetAwaiter().GetResult();

			return fingerprint ?? throw new InvalidOperationException("The Server did not present a TLS certificate.");
		}
	}
}
