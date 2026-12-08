using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using FuseCP.Web.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.UniversalInstaller.Tests;

[TestClass]
public class PortalEndpointBindingTests
{
	[TestMethod]
	[DataRow(true, "localhost", "127.0.0.1")]
	[DataRow(true, "127.0.0.1", "127.0.0.1")]
	[DataRow(true, "[::1]", "::1")]
	[DataRow(true, "example.test", "::")]
	[DataRow(false, "localhost", "::")]
	[DataRow(false, "127.0.0.1", "::")]
	public void ListenerUsesLoopbackOnlyForPortalLoopbackHosts(bool isPortal, string host, string expectedAddress)
	{
		var options = new KestrelServerOptions();
		IPEndPoint endpoint = null;
		PortalEndpointBinding.Listen(options, isPortal, host, 19004, listener => endpoint = listener.IPEndPoint);

		Assert.IsNotNull(endpoint);
		Assert.AreEqual(IPAddress.Parse(expectedAddress), endpoint.Address);
		Assert.AreEqual(19004, endpoint.Port);
	}

	[TestMethod]
	public async Task HttpsLoopbackListenerServesRequests()
	{
		using var key = RSA.Create(2048);
		var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		var names = new SubjectAlternativeNameBuilder();
		names.AddIpAddress(IPAddress.Loopback);
		request.CertificateExtensions.Add(names.Build());
		using var generated = request.CreateSelfSigned(System.DateTimeOffset.UtcNow.AddMinutes(-1), System.DateTimeOffset.UtcNow.AddMinutes(5));
		using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null);
		var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = System.Array.Empty<string>() });
		builder.WebHost.UseKestrel(options => PortalEndpointBinding.Listen(options, true, "127.0.0.1", 0,
			listener => listener.UseHttps(certificate)));
		await using var app = builder.Build();
		app.Run(context => context.Response.WriteAsync("ok"));
		await app.StartAsync();
		var address = System.Linq.Enumerable.Single(app.Urls);
		using var handler = new HttpClientHandler
		{
			UseProxy = false,
			SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
			ServerCertificateCustomValidationCallback = (_, serverCertificate, _, _) =>
				serverCertificate != null && serverCertificate.Thumbprint == certificate.Thumbprint
		};
		using var client = new HttpClient(handler);

		Assert.AreEqual("ok", await client.GetStringAsync(address));
	}
}
