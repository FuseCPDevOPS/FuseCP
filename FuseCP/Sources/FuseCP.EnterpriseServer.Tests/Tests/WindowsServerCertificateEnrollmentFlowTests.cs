using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.EnterpriseServer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests;

[TestClass]
public class WindowsServerCertificateEnrollmentFlowTests
{
	[TestMethod]
	public void WindowsServerCsrCanBeIssuedByEnterpriseCertificateIssuer()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows OS provider is required for this test.");
			return;
		}

		VerifyWindowsEnrollmentFlow();
	}

	[SupportedOSPlatform("windows")]
	private static void VerifyWindowsEnrollmentFlow()
	{
		string sourcesPath = Path.GetFullPath(Path.Join(AppContext.BaseDirectory, "..", "..", "..", ".."));
		string providerPath = Path.Join(
			sourcesPath,
			"FuseCP.Server",
			"bin",
			"Providers",
			"FuseCP.Providers.OS.Windows2022.dll");
		Assert.IsTrue(File.Exists(providerPath), $"Windows OS provider not found at {providerPath}.");

		string providerDirectory = Path.GetDirectoryName(providerPath)!;
		string runtimeDirectory = Path.Join(providerDirectory, "runtimes", "win", "lib", "net10.0");
		AssemblyLoadContext loadContext = AssemblyLoadContext.Default;
		Assembly ResolveProviderDependency(AssemblyLoadContext context, AssemblyName assemblyName)
		{
			string name = assemblyName.Name;
			if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
				return null;

			foreach (string dependencyPath in new[] { providerDirectory, runtimeDirectory }
				.Select(directory => Path.Join(directory, $"{name}.dll")))
			{
				if (File.Exists(dependencyPath))
					return context.LoadFromAssemblyPath(dependencyPath);
			}

			return null;
		}

		loadContext.Resolving += ResolveProviderDependency;
		try
		{
			Assembly providerAssembly = Assembly.LoadFrom(providerPath);
			Type providerType = providerAssembly.GetType("FuseCP.Providers.OS.Windows2022", throwOnError: true)!;
			object provider = Activator.CreateInstance(providerType)!;
			MethodInfo createRequest = providerType.GetMethod("CreateServerCertificateSigningRequest")!;
			MethodInfo deleteKey = providerType.GetMethod("DeleteServerCertificatePrivateKey")!;
			object requestData = createRequest.Invoke(provider, null)!;
			byte[] certificateSigningRequest = (byte[])requestData.GetType()
				.GetProperty("Request")!.GetValue(requestData)!;
			Guid keyId = (Guid)requestData.GetType().GetProperty("KeyId")!.GetValue(requestData)!;

			try
			{
				using ECDsa caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
				var caRequest = new CertificateRequest(
					"CN=FuseCP Enrollment Test CA",
					caKey,
					HashAlgorithmName.SHA256);
				caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
				caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(
					X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign,
					true));
				caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
				using X509Certificate2 certificateAuthority = caRequest.CreateSelfSigned(
					DateTimeOffset.UtcNow.AddMinutes(-5),
					DateTimeOffset.UtcNow.AddYears(2));

				using var issuedCertificate = ServerCertificateIssuer.Issue(
					certificateAuthority,
					certificateSigningRequest,
					new Uri("https://server.example.test:9003"));

				Assert.IsTrue(issuedCertificate.MatchesHostname("server.example.test", false, false));
				Assert.IsFalse(issuedCertificate.MatchesHostname("attacker.example", false, false));

				var loadedRequest = CertificateRequest.LoadSigningRequest(
					certificateSigningRequest,
					HashAlgorithmName.SHA256,
					CertificateRequestLoadOptions.Default,
					RSASignaturePadding.Pkcs1);
				using ECDsa requestPublicKey = loadedRequest.PublicKey.GetECDsaPublicKey()!;
				using ECDsa issuedPublicKey = issuedCertificate.GetECDsaPublicKey()!;
				CollectionAssert.AreEqual(
					requestPublicKey.ExportSubjectPublicKeyInfo(),
					issuedPublicKey.ExportSubjectPublicKeyInfo());

				using var chain = new X509Chain();
				chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
				chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
				chain.ChainPolicy.CustomTrustStore.Add(certificateAuthority);
				Assert.IsTrue(
					chain.Build(issuedCertificate),
					string.Join("; ", chain.ChainStatus.Select(status => status.StatusInformation)));
			}
			finally
			{
				deleteKey.Invoke(provider, new object[] { keyId });
			}
		}
		finally
		{
			loadContext.Resolving -= ResolveProviderDependency;
		}
	}
}
