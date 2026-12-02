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
using System.Runtime.Versioning;
using Microsoft.Web.Administration;

namespace FuseCP.Providers.OS
{
	[SupportedOSPlatform("windows")]
	public sealed class WindowsServerCertificateBindingManager
	{
		private static readonly string[] ServerSiteNames = { "FuseCP Server", "FuseCP-Server", "FuseCPServer" };
		private readonly string _applicationHostConfigPath;

		public WindowsServerCertificateBindingManager()
		{
		}

		public WindowsServerCertificateBindingManager(string applicationHostConfigPath)
		{
			_applicationHostConfigPath = applicationHostConfigPath;
		}

		public WindowsServerCertificateBindingSnapshot GetBinding(Uri serverUrl)
		{
			ValidateUrl(serverUrl);
			using ServerManager manager = CreateServerManager();
			return FindBinding(manager, serverUrl);
		}

		public WindowsServerCertificateBindingSnapshot SetCertificate(
			Uri serverUrl,
			string expectedSiteName,
			string expectedBindingInformation,
			byte[] expectedCertificateHash,
			string expectedCertificateStoreName,
			byte[] certificateHash,
			string certificateStoreName)
		{
			ValidateUrl(serverUrl);
			if (certificateHash == null || certificateHash.Length != 20)
				throw new ArgumentException("An IIS SHA-1 certificate hash is required.", nameof(certificateHash));
			if (string.IsNullOrWhiteSpace(certificateStoreName))
				throw new ArgumentException("A certificate store name is required.", nameof(certificateStoreName));

			using (ServerManager manager = CreateServerManager())
			{
				WindowsServerCertificateBindingSnapshot current = FindBinding(manager, serverUrl);
				if (!string.Equals(current.SiteName, expectedSiteName, StringComparison.OrdinalIgnoreCase) ||
					!string.Equals(current.BindingInformation, expectedBindingInformation, StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("The FuseCP Server HTTPS binding changed after it was inspected.");

				if (!HashesEqual(current.CertificateHash, expectedCertificateHash) ||
					!string.Equals(
						current.CertificateStoreName,
						expectedCertificateStoreName,
						StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("The FuseCP Server HTTPS certificate changed after it was inspected.");

				Site site = manager.Sites[current.SiteName]
					?? throw new InvalidOperationException($"IIS site '{current.SiteName}' was not found.");
				ConfigureCertificateBinding(site, current, certificateHash, certificateStoreName);
				manager.CommitChanges();
			}

			using ServerManager verificationManager = CreateServerManager();
			WindowsServerCertificateBindingSnapshot verified = FindBinding(verificationManager, serverUrl);
			if (!HashesEqual(verified.CertificateHash, certificateHash) ||
				!string.Equals(verified.CertificateStoreName, certificateStoreName, StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(verified.SiteName, expectedSiteName, StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(verified.BindingInformation, expectedBindingInformation, StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException(
					$"IIS did not retain the requested FuseCP Server certificate binding. " +
					$"Expected {Convert.ToHexString(certificateHash)} in {certificateStoreName}; " +
					$"found {Convert.ToHexString(verified.CertificateHash ?? Array.Empty<byte>())} in {verified.CertificateStoreName}.");

			return verified;
		}

		public static void ConfigureCertificateBinding(
			Site site,
			WindowsServerCertificateBindingSnapshot expectedBinding,
			byte[] certificateHash,
			string certificateStoreName)
		{
			ArgumentNullException.ThrowIfNull(site);
			ArgumentNullException.ThrowIfNull(expectedBinding);
			if (certificateHash == null || certificateHash.Length != 20)
				throw new ArgumentException("An IIS SHA-1 certificate hash is required.", nameof(certificateHash));
			if (string.IsNullOrWhiteSpace(certificateStoreName))
				throw new ArgumentException("A certificate store name is required.", nameof(certificateStoreName));
			if (!string.Equals(site.Name, expectedBinding.SiteName, StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException("The selected IIS site does not match the inspected FuseCP Server site.");

			Binding binding = FindExactBinding(site, expectedBinding.BindingInformation);
			if (!HashesEqual(binding.CertificateHash, expectedBinding.CertificateHash) ||
				!string.Equals(
					binding.CertificateStoreName,
					expectedBinding.CertificateStoreName,
					StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException("The FuseCP Server HTTPS certificate changed after it was inspected.");

			object sslFlags = binding.GetAttributeValue("sslFlags");
			site.Bindings.Remove(binding);
			Binding replacement = site.Bindings.Add(
				expectedBinding.BindingInformation,
				(byte[])certificateHash.Clone(),
				certificateStoreName);
			if (sslFlags != null)
				replacement.SetAttributeValue("sslFlags", sslFlags);
		}

		private ServerManager CreateServerManager()
		{
			return string.IsNullOrWhiteSpace(_applicationHostConfigPath)
				? new ServerManager()
				: new ServerManager(false, _applicationHostConfigPath);
		}

		private static WindowsServerCertificateBindingSnapshot FindBinding(ServerManager manager, Uri serverUrl)
		{
			var matches = new List<(Site Site, Binding Binding)>();
			foreach (string siteName in ServerSiteNames)
			{
				Site site = manager.Sites[siteName];
				if (site == null)
					continue;

				matches.AddRange(site.Bindings
					.Where(binding => MatchesUrl(binding, serverUrl))
					.Select(binding => (site, binding)));
			}

			if (matches.Count != 1)
				throw new InvalidOperationException(
					matches.Count == 0
						? "No matching HTTPS binding was found on a recognized FuseCP Server IIS site."
						: "The Server URL matches multiple FuseCP Server HTTPS bindings; activation is ambiguous.");

			(Site matchedSite, Binding matchedBinding) = matches[0];
			return new WindowsServerCertificateBindingSnapshot(
				matchedSite.Name,
				matchedBinding.BindingInformation,
				matchedBinding.CertificateHash == null ? null : (byte[])matchedBinding.CertificateHash.Clone(),
				matchedBinding.CertificateStoreName);
		}

		private static Binding FindExactBinding(Site site, string bindingInformation)
		{
			return site.Bindings.SingleOrDefault(binding =>
				string.Equals(binding.Protocol, "https", StringComparison.OrdinalIgnoreCase) &&
				string.Equals(binding.BindingInformation, bindingInformation, StringComparison.OrdinalIgnoreCase))
				?? throw new InvalidOperationException("The inspected FuseCP Server HTTPS binding was not found.");
		}

		private static bool MatchesUrl(Binding binding, Uri serverUrl)
		{
			if (!string.Equals(binding.Protocol, "https", StringComparison.OrdinalIgnoreCase))
				return false;

			string information = binding.BindingInformation;
			int lastSeparator = information.LastIndexOf(':');
			int portSeparator = lastSeparator > 0 ? information.LastIndexOf(':', lastSeparator - 1) : -1;
			if (portSeparator < 0 || lastSeparator < 0 ||
				!int.TryParse(information[(portSeparator + 1)..lastSeparator], out int port) ||
				port != serverUrl.Port)
				return false;

			string host = information[(lastSeparator + 1)..];
			if (host.Length > 0)
				return string.Equals(host, serverUrl.IdnHost.Trim('[', ']'), StringComparison.OrdinalIgnoreCase);

			string address = information[..portSeparator].Trim('[', ']');
			if (address.Length == 0 || address == "*" || address == "0.0.0.0" || address == "::")
				return true;

			if (IPAddress.TryParse(serverUrl.IdnHost.Trim('[', ']'), out IPAddress urlAddress) &&
				IPAddress.TryParse(address, out IPAddress bindingAddress))
				return urlAddress.Equals(bindingAddress);

			return false;
		}

		private static void ValidateUrl(Uri serverUrl)
		{
			ArgumentNullException.ThrowIfNull(serverUrl);
			if (!serverUrl.IsAbsoluteUri ||
				!string.Equals(serverUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
				!string.IsNullOrEmpty(serverUrl.UserInfo))
				throw new ArgumentException("An absolute HTTPS Server URL without user information is required.", nameof(serverUrl));
		}

		private static bool HashesEqual(byte[] first, byte[] second)
		{
			return first == null ? second == null : second != null && first.AsSpan().SequenceEqual(second);
		}
	}

	public sealed class WindowsServerCertificateBindingSnapshot
	{
		internal WindowsServerCertificateBindingSnapshot(
			string siteName,
			string bindingInformation,
			byte[] certificateHash,
			string certificateStoreName)
		{
			SiteName = siteName;
			BindingInformation = bindingInformation;
			CertificateHash = certificateHash;
			CertificateStoreName = certificateStoreName;
		}

		public string SiteName { get; }
		public string BindingInformation { get; }
		public byte[] CertificateHash { get; }
		public string CertificateStoreName { get; }
	}
}
