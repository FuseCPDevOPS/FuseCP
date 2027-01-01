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

using System.Runtime.Versioning;
using System.Linq;
using FuseCP.Providers.OS;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Web.Administration;

namespace FuseCP.Agent.Tests;

[TestClass]
[DoNotParallelize]
public class WindowsServerCertificateBindingManagerTests
{
	[TestMethod]
	public void ReplacesOnlyTheMatchingFuseCpHttpsBinding()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("IIS configuration is available only on Windows.");
			return;
		}

		VerifyBindingReplacement();
	}

	[TestMethod]
	public void RejectsUnexpectedCurrentCertificateAndAmbiguousServerBindings()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("IIS configuration is available only on Windows.");
			return;
		}

		VerifyBindingGuards();
	}

	[TestMethod]
	public void DoesNotSelectSpecificIpBindingForDnsServerUrl()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("IIS configuration is available only on Windows.");
			return;
		}

		VerifySpecificIpBindingDoesNotMatchDnsName();
	}

	[TestMethod]
	public void RecognizesEveryRenamedServerSiteIdentity()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("IIS configuration is available only on Windows.");
			return;
		}

		foreach (string siteName in new[] { "FuseCP-Agent", "FuseCP Server", "FuseCP-Server", "FuseCPServer" })
		{
			string root = CreateTemporaryConfiguration(addAmbiguousBinding: false, out string config, siteName);
			try
			{
				var manager = new WindowsServerCertificateBindingManager(config);
				WindowsServerCertificateBindingSnapshot binding = manager.GetBinding(new Uri("https://server.example.test:9003"));
				Assert.AreEqual(siteName, binding.SiteName);
			}
			finally
			{
				Directory.Delete(root, recursive: true);
			}
		}
	}

	[SupportedOSPlatform("windows")]
	private static void VerifySpecificIpBindingDoesNotMatchDnsName()
	{
		string root = CreateTemporaryConfiguration(addAmbiguousBinding: false, out string config);
		try
		{
			string configuration = File.ReadAllText(config).Replace(
				"192.0.2.42:9003:server.example.test",
				"192.0.2.42:9003:",
				StringComparison.Ordinal);
			File.WriteAllText(config, configuration);

			var manager = new WindowsServerCertificateBindingManager(config);
			Assert.ThrowsExactly<InvalidOperationException>(() =>
				manager.GetBinding(new Uri("https://server.example.test:9003")));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("windows")]
	private static void VerifyBindingReplacement()
	{
		string root = CreateTemporaryConfiguration(addAmbiguousBinding: false, out string config);
		try
		{
			byte[] newHash = CreateHash(1);
			var manager = new WindowsServerCertificateBindingManager(config);
			Uri url = new("https://server.example.test:9003");
			WindowsServerCertificateBindingSnapshot before = manager.GetBinding(url);
			Assert.IsNull(before.CertificateHash);

			using var configuration = new ServerManager(false, config);
			Site site = configuration.Sites[before.SiteName];
			WindowsServerCertificateBindingManager.ConfigureCertificateBinding(site, before, newHash, "My");
			Binding updated = site.Bindings.Single();

			CollectionAssert.AreEqual(newHash, updated.CertificateHash);
			Assert.AreEqual("My", updated.CertificateStoreName);
			Assert.AreEqual(before.BindingInformation, updated.BindingInformation);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("windows")]
	private static void VerifyBindingGuards()
	{
		string root = CreateTemporaryConfiguration(addAmbiguousBinding: false, out string config);
		try
		{
			var manager = new WindowsServerCertificateBindingManager(config);
			Uri url = new("https://server.example.test:9003");
			WindowsServerCertificateBindingSnapshot binding = manager.GetBinding(url);

			using (var configuration = new ServerManager(false, config))
			{
				Site site = configuration.Sites[binding.SiteName];
				WindowsServerCertificateBindingManager.ConfigureCertificateBinding(
					site,
					binding,
					CreateHash(1),
					"My");
				Assert.ThrowsExactly<InvalidOperationException>(() =>
					WindowsServerCertificateBindingManager.ConfigureCertificateBinding(
						site,
						binding,
						CreateHash(2),
						"My"));
			}
			Assert.IsNull(manager.GetBinding(url).CertificateHash);

			string ambiguousRoot = CreateTemporaryConfiguration(addAmbiguousBinding: true, out string ambiguousConfig);
			try
			{
				var ambiguousManager = new WindowsServerCertificateBindingManager(ambiguousConfig);
				Assert.ThrowsExactly<InvalidOperationException>(() => ambiguousManager.GetBinding(url));
			}
			finally
			{
				Directory.Delete(ambiguousRoot, recursive: true);
			}
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[SupportedOSPlatform("windows")]
	private static string CreateTemporaryConfiguration(bool addAmbiguousBinding, out string config, string primarySiteName = "FuseCP Server")
	{
		string root = Path.Combine(Path.GetTempPath(), $"fusecp-iis-certificate-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		config = Path.Combine(root, "applicationHost.config");
		string secondSite = addAmbiguousBinding
			? """
			    <site name="FuseCP-Server" id="2"><bindings>
			      <binding protocol="https" bindingInformation="192.0.2.42:9003:server.example.test" sslFlags="1" />
			    </bindings></site>
			  """
			: string.Empty;
		File.WriteAllText(config, """
			<configuration>
			  <configSections>
			    <sectionGroup name="system.applicationHost">
			      <section name="sites" allowDefinition="AppHostOnly" overrideModeDefault="Deny" />
			    </sectionGroup>
			  </configSections>
			  <system.applicationHost><sites>
			    <site name="{SITE_NAME}" id="1"><bindings>
			    <binding protocol="https" bindingInformation="192.0.2.42:9003:server.example.test" sslFlags="1" />
			    </bindings></site>
			    {SECOND_SITE}
			  </sites></system.applicationHost>
			</configuration>
			"""
			.Replace("{SECOND_SITE}", secondSite, StringComparison.Ordinal)
		.Replace("{SITE_NAME}", primarySiteName, StringComparison.Ordinal));
		return root;
	}

	private static byte[] CreateHash(byte firstByte)
	{
		var hash = new byte[20];
		hash[0] = firstByte;
		return hash;
	}
}
