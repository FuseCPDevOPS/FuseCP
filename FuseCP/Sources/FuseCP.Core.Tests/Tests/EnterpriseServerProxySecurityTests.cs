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
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.ServiceModel;
using System.Text;
using System.Threading.Tasks;
using FuseCP.Web.Clients;
using EnterpriseServerConfigurationException = FuseCP.Core.EnterpriseServerConfigurationException;
using EnterpriseServerProxyConfigurator = FuseCP.Core.EnterpriseServerProxyConfigurator;

namespace FuseCP.Tests
{
	[ServiceContract(Namespace = "urn:FuseCP.Tests.EnterpriseServerProxySecurity")]
	[HasPolicy(HasPolicyAttribute.ServerAuthenticated)]
	public interface IEnterpriseProbe
	{
		[OperationContract]
		string Probe();
	}

	public class EnterpriseProbeAssemblyClient : ClientAssemblyBase, IEnterpriseProbe
	{
		public string Probe() => throw new NotSupportedException();
	}

	public class EnterpriseProbeClient :
		ClientBase<IEnterpriseProbe, EnterpriseProbeAssemblyClient>,
		IEnterpriseProbe
	{
		public string Probe() => base.Client.Probe();
	}

	[TestClass]
	public class EnterpriseServerProxySecurityTests
	{
		static X509Certificate2 CreateTestCertificate(string subject = "CN=enterprise.test")
		{
			using var key = RSA.Create(2048);
			var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
			subjectAlternativeNames.AddIpAddress(IPAddress.Loopback);
			request.CertificateExtensions.Add(subjectAlternativeNames.Build());
			using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
			var encoded = generated.Export(X509ContentType.Pfx);
			return X509CertificateLoader.LoadPkcs12(encoded, null, X509KeyStorageFlags.UserKeySet);
		}

		static async Task<string> ReadHttpRequestAsync(SslStream stream)
		{
			using var request = new MemoryStream();
			var buffer = new byte[4096];
			var headerEnd = -1;
			var contentLength = -1;

			while (true)
			{
				var read = await stream.ReadAsync(buffer.AsMemory());
				if (read == 0) break;
				request.Write(buffer, 0, read);

				var requestBytes = request.ToArray();
				var requestText = Encoding.ASCII.GetString(requestBytes);
				if (headerEnd < 0)
				{
					headerEnd = requestText.IndexOf("\r\n\r\n", StringComparison.Ordinal);
					if (headerEnd >= 0)
					{
						var headers = requestText.Substring(0, headerEnd).Split("\r\n");
						var contentLengthHeader = Array.Find(headers,
							header => header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
						if (contentLengthHeader == null ||
							!int.TryParse(contentLengthHeader.Substring(contentLengthHeader.IndexOf(':') + 1).Trim(), out contentLength))
							throw new InvalidDataException("The WCF request did not include a valid Content-Length header.");
					}
				}

				if (headerEnd >= 0 && contentLength >= 0 && request.Length >= headerEnd + 4 + contentLength)
					return Encoding.UTF8.GetString(requestBytes);
			}

			return Encoding.UTF8.GetString(request.ToArray());
		}

		static async Task WriteProbeResponseAsync(SslStream stream)
		{
			var body = Encoding.UTF8.GetBytes(
				"<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
				"<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\">" +
				"<s:Body><ProbeResponse xmlns=\"urn:FuseCP.Tests.EnterpriseServerProxySecurity\">" +
				"<ProbeResult>certificate-pinned</ProbeResult>" +
				"</ProbeResponse></s:Body></s:Envelope>");
			var headers = Encoding.ASCII.GetBytes(
				$"HTTP/1.1 200 OK\r\nContent-Type: text/xml; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
			await stream.WriteAsync(headers.AsMemory());
			await stream.WriteAsync(body.AsMemory());
			await stream.FlushAsync();
		}

		[TestMethod]
		[DataRow("http://127.0.0.1:9002", true)]
		[DataRow("http://localhost:9002", true)]
		[DataRow("HTTP://LOCALHOST:9002", true)]
		[DataRow("http://[::1]:9002", true)]
		[DataRow("https://127.0.0.1:9002", true)]
		[DataRow("http://10.1.2.3:9002", false)]
		[DataRow("http://192.168.1.10:9002", false)]
		[DataRow("http://example.com:9002", false)]
		[DataRow("not a url", false)]
		public void IsLoopbackUrlDetectsOnlyLiteralLoopbackHosts(string url, bool expected)
		{
			Assert.AreEqual(expected, EnterpriseServerProxyConfigurator.IsLoopbackUrl(url));
		}

		static Func<string, string> SettingsGetter(Dictionary<string, string> settings) =>
			settingName => settings.TryGetValue(settingName, out var value) ? value : null;

		[TestMethod]
		public void ResolveRenamedSiteSettingPrefersPresentRenamedKey()
		{
			var settings = new Dictionary<string, string> { ["Core"] = "core-value", ["Legacy"] = "legacy-value" };
			Assert.AreEqual("Core", EnterpriseServerProxyConfigurator.ResolveRenamedSiteSettingKey(SettingsGetter(settings), "Core", "Legacy"));
			Assert.AreEqual("core-value", EnterpriseServerProxyConfigurator.ResolveRenamedSiteSetting(SettingsGetter(settings), "Core", "Legacy"));
		}

		[TestMethod]
		public void ResolveRenamedSiteSettingFallsBackToLegacyWhenRenamedAbsentOrWhitespace()
		{
			var missing = new Dictionary<string, string> { ["Legacy"] = "legacy-value" };
			Assert.AreEqual("Legacy", EnterpriseServerProxyConfigurator.ResolveRenamedSiteSettingKey(SettingsGetter(missing), "Core", "Legacy"));
			Assert.AreEqual("legacy-value", EnterpriseServerProxyConfigurator.ResolveRenamedSiteSetting(SettingsGetter(missing), "Core", "Legacy"));

			var whitespace = new Dictionary<string, string> { ["Core"] = "   ", ["Legacy"] = "legacy-value" };
			Assert.AreEqual("Legacy", EnterpriseServerProxyConfigurator.ResolveRenamedSiteSettingKey(SettingsGetter(whitespace), "Core", "Legacy"));
			Assert.AreEqual("legacy-value", EnterpriseServerProxyConfigurator.ResolveRenamedSiteSetting(SettingsGetter(whitespace), "Core", "Legacy"));
		}

		[TestMethod]
		public void ResolveRenamedSiteSettingReturnsNullWhenNeitherKeyPresent()
		{
			var settings = new Dictionary<string, string>();
			Assert.IsNull(EnterpriseServerProxyConfigurator.ResolveRenamedSiteSetting(SettingsGetter(settings), "Core", "Legacy"));
		}

		[TestMethod]
		public void ExplicitFalseRenamedValueShadowsTrueLegacyValue()
		{
			var settings = new Dictionary<string, string> { ["CoreRequireHttps"] = "false", ["LegacyRequireHttps"] = "true" };
			Assert.AreEqual("false", EnterpriseServerProxyConfigurator.ResolveRenamedSiteSetting(
				SettingsGetter(settings), "CoreRequireHttps", "LegacyRequireHttps"));
		}

		[TestMethod]
		public void MalformedRenamedValueDoesNotFallBackToLegacyValue()
		{
			var settings = new Dictionary<string, string> { ["Core"] = "not-a-fingerprint", ["Legacy"] = new string('A', 64) };
			var resolved = EnterpriseServerProxyConfigurator.ResolveRenamedSiteSetting(SettingsGetter(settings), "Core", "Legacy");
			Assert.AreEqual("not-a-fingerprint", resolved);
			Assert.ThrowsExactly<ArgumentException>(() => ClientBase.NormalizeCertificateFingerprint(resolved));
		}

		[TestMethod]
		[DataRow(null)]
		[DataRow("")]
		[DataRow("   ")]
		public void ParseRequireHttpsSiteSettingTreatsEmptyValuesAsFalse(string value)
		{
			Assert.IsFalse(EnterpriseServerProxyConfigurator.ParseRequireHttpsSiteSetting(value, "CoreServerRequireHttps"));
		}

		[TestMethod]
		[DataRow("true", true)]
		[DataRow("TRUE", true)]
		[DataRow("True", true)]
		[DataRow("false", false)]
		[DataRow("False", false)]
		public void ParseRequireHttpsSiteSettingParsesBooleansCaseInsensitively(string value, bool expected)
		{
			Assert.AreEqual(expected, EnterpriseServerProxyConfigurator.ParseRequireHttpsSiteSetting(value, "CoreServerRequireHttps"));
		}

		[TestMethod]
		[DataRow("ture")]
		[DataRow("yes")]
		[DataRow("1")]
		public void ParseRequireHttpsSiteSettingThrowsOnGarbageNamingTheKey(string value)
		{
			var exception = Assert.ThrowsExactly<EnterpriseServerConfigurationException>(
				() => EnterpriseServerProxyConfigurator.ParseRequireHttpsSiteSetting(value, "CoreServerRequireHttps"));
			StringAssert.Contains(exception.Message, "CoreServerRequireHttps");
		}

		[TestMethod]
		public void ConfigureRejectsPlaintextHttpWhenRequireHttpsEnabled()
		{
			var cnfg = new EnterpriseServerProxyConfigurator
			{
				EnterpriseServerUrl = "http://10.1.2.3:9002",
				RequireHttps = true,
			};

			var exception = Assert.ThrowsExactly<EnterpriseServerConfigurationException>(
				() => cnfg.Configure(new EnterpriseProbeClient()));
			StringAssert.Contains(exception.Message, "CoreServerRequireHttps");
			StringAssert.Contains(exception.Message, "EnterpriseServerRequireHttps");
		}

		[TestMethod]
		[DataRow("http://127.0.0.1:9002")]
		[DataRow("http://localhost:9002")]
		[DataRow("http://[::1]:9002")]
		public void ConfigureAllowsLoopbackHttpWhenRequireHttpsEnabled(string url)
		{
			var cnfg = new EnterpriseServerProxyConfigurator
			{
				EnterpriseServerUrl = url,
				RequireHttps = true,
			};
			var client = new EnterpriseProbeClient();

			cnfg.Configure(client);

			Assert.AreEqual(Protocols.NetHttp, client.Protocol);
		}

		[TestMethod]
		public void ConfigureAllowsHttpsWhenRequireHttpsEnabled()
		{
			var cnfg = new EnterpriseServerProxyConfigurator
			{
				EnterpriseServerUrl = "https://10.1.2.3:9002",
				RequireHttps = true,
			};
			var client = new EnterpriseProbeClient();

			cnfg.Configure(client);

			Assert.AreEqual(Protocols.NetHttps, client.Protocol);
		}

		[TestMethod]
		public void ConfigureKeepsCurrentBehaviorWhenRequireHttpsDisabled()
		{
			var cnfg = new EnterpriseServerProxyConfigurator
			{
				EnterpriseServerUrl = "http://10.1.2.3:9002",
			};
			var client = new EnterpriseProbeClient();

			cnfg.Configure(client);

			Assert.AreEqual(Protocols.NetHttp, client.Protocol);
		}

		[TestMethod]
		public void ConfigureAssignsNormalizedFingerprintPins()
		{
			var primary = new string('A', 32) + new string('B', 32);
			var messyPrimary = string.Join(":", Enumerable.Range(0, 32)
				.Select(i => primary.Substring(i * 2, 2).ToLowerInvariant()));
			var extra = new string('C', 64);
			var messyExtra = " " + extra.Replace("CC", "C-C") + " ";

			var cnfg = new EnterpriseServerProxyConfigurator
			{
				EnterpriseServerUrl = "https://127.0.0.1:9002",
				ServerCertificateFingerprint = messyPrimary,
				ServerCertificateFingerprints = new[] { messyExtra, extra },
			};
			var client = new EnterpriseProbeClient();

			cnfg.Configure(client);

			Assert.AreEqual(primary, client.ServerCertificateFingerprint);
			CollectionAssert.AreEqual(new[] { extra }, client.ServerCertificateFingerprints);
		}

		[TestMethod]
		public void ConfigureWrapsMalformedPrimaryFingerprintError()
		{
			var cnfg = new EnterpriseServerProxyConfigurator
			{
				EnterpriseServerUrl = "https://127.0.0.1:9002",
				ServerCertificateFingerprint = "not-a-fingerprint",
			};

			var exception = Assert.ThrowsExactly<EnterpriseServerConfigurationException>(
				() => cnfg.Configure(new EnterpriseProbeClient()));
			StringAssert.Contains(exception.Message, nameof(EnterpriseServerProxyConfigurator.ServerCertificateFingerprint));
		}

		[TestMethod]
		public void ConfigureWrapsMalformedExtraFingerprintError()
		{
			var cnfg = new EnterpriseServerProxyConfigurator
			{
				EnterpriseServerUrl = "https://127.0.0.1:9002",
				ServerCertificateFingerprints = new[] { new string('A', 40) },
			};

			var exception = Assert.ThrowsExactly<EnterpriseServerConfigurationException>(
				() => cnfg.Configure(new EnterpriseProbeClient()));
			StringAssert.Contains(exception.Message, nameof(EnterpriseServerProxyConfigurator.ServerCertificateFingerprints));
		}

		[TestMethod]
		public void PinnedProxyFailsClosedOnHttpUrl()
		{
			var cnfg = new EnterpriseServerProxyConfigurator
			{
				EnterpriseServerUrl = "http://127.0.0.1:9002",
				ServerCertificateFingerprint = new string('A', 64),
			};
			var client = new EnterpriseProbeClient();
			cnfg.Configure(client);

			var exception = Assert.ThrowsExactly<NotSupportedException>(() => client.Probe());
			StringAssert.Contains(exception.Message, "https");
		}

		[TestMethod]
		public async Task ConfiguredProxyAcceptsMatchingPinnedCertificateOverTls()
		{
			using var serverCertificate = CreateTestCertificate("CN=127.0.0.1");
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			var port = ((IPEndPoint)listener.LocalEndpoint).Port;

			var serverTask = Task.Run(async () =>
			{
				using var connection = await listener.AcceptTcpClientAsync();
				using var tls = new SslStream(connection.GetStream(), leaveInnerStreamOpen: false);
				try
				{
					await tls.AuthenticateAsServerAsync(serverCertificate, false, SslProtocols.Tls12, false);
					var request = await ReadHttpRequestAsync(tls);
					await WriteProbeResponseAsync(tls);
					return request;
				}
				finally
				{
					listener.Stop();
				}
			});

			try
			{
				var cnfg = new EnterpriseServerProxyConfigurator
				{
					// /basic keeps the text/xml BasicHttps binding the fake SOAP responder serves; pin wiring is unchanged.
					EnterpriseServerUrl = $"https://127.0.0.1:{port}/basic",
					ServerCertificateFingerprint = serverCertificate.GetCertHashString(HashAlgorithmName.SHA256),
				};
				using var client = new EnterpriseProbeClient();
				cnfg.Configure(client);
				client.Credentials.Password = "test-enterprise-secret";

				string result = client.Probe();

				var request = await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
				Assert.AreEqual("certificate-pinned", result);
				StringAssert.Contains(request, "urn:FuseCP.Tests.EnterpriseServerProxySecurity");
			}
			finally
			{
				listener.Stop();
			}
		}

		[TestMethod]
		public async Task ConfiguredProxyRejectsWrongPinBeforeApplicationData()
		{
			using var serverCertificate = CreateTestCertificate("CN=127.0.0.1");
			using var otherCertificate = CreateTestCertificate("CN=other.test");
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			var port = ((IPEndPoint)listener.LocalEndpoint).Port;

			var serverTask = Task.Run(async () =>
			{
				TcpClient connection;
				try
				{
					connection = await listener.AcceptTcpClientAsync();
				}
				catch (ObjectDisposedException)
				{
					return 0;
				}

				using (connection)
				{
					using var tls = new SslStream(connection.GetStream(), leaveInnerStreamOpen: false);
					try
					{
						await tls.AuthenticateAsServerAsync(serverCertificate, false, SslProtocols.Tls12, false);
						var buffer = new byte[4096];
						return await tls.ReadAsync(buffer.AsMemory());
					}
					catch (AuthenticationException)
					{
						return 0;
					}
					catch (IOException)
					{
						return 0;
					}
					catch (ObjectDisposedException)
					{
						return 0;
					}
					finally
					{
						listener.Stop();
					}
				}
			});

			try
			{
				var cnfg = new EnterpriseServerProxyConfigurator
				{
					// /basic keeps the text/xml BasicHttps binding the fake SOAP responder serves; pin wiring is unchanged.
					EnterpriseServerUrl = $"https://127.0.0.1:{port}/basic",
					ServerCertificateFingerprint = otherCertificate.GetCertHashString(HashAlgorithmName.SHA256),
				};
				using var client = new EnterpriseProbeClient();
				cnfg.Configure(client);
				client.Credentials.Password = "test-enterprise-secret";

				var validationException = Assert.ThrowsExactly<System.ServiceModel.Security.SecurityNegotiationException>(
					() => client.Probe());
				StringAssert.Contains(validationException.ToString(), "remote certificate was rejected");
				Assert.AreEqual(0, await serverTask.WaitAsync(TimeSpan.FromSeconds(10)),
					"The HTTPS peer received application data before the pinned certificate was accepted.");
			}
			finally
			{
				listener.Stop();
			}
		}
	}
}