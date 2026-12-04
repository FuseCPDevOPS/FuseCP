using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FuseCP.Providers.OS;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Server.Tests;

[TestClass]
public class ServerCertificateKeyProviderTests
{
	[TestMethod]
	public void WindowsProviderCreatesNonExportableEcdsaP256CsrAndDeletesKey()
	{
		if (!System.OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The Windows OS provider is required for this test.");
			return;
		}

		VerifyWindowsProvider();
	}

	[SupportedOSPlatform("windows")]
	private static void VerifyWindowsProvider()
	{
		string sourcesPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
		string providerPath = Path.Combine(
			sourcesPath,
			"FuseCP.Server",
			"bin",
			"Providers",
			"FuseCP.Providers.OS.Windows2022.dll");
		Assert.IsTrue(File.Exists(providerPath), $"Windows OS provider not found at {providerPath}.");

		string providerDirectory = Path.GetDirectoryName(providerPath)!;
		string runtimeDirectory = Path.Combine(providerDirectory, "runtimes", "win", "lib", "net10.0");
		AssemblyLoadContext loadContext = AssemblyLoadContext.Default;
		Assembly? ResolveProviderDependency(AssemblyLoadContext context, AssemblyName assemblyName)
		{
			foreach (string directory in new[] { providerDirectory, runtimeDirectory })
			{
				string dependencyPath = Path.Combine(directory, $"{assemblyName.Name}.dll");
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
			MethodInfo createRequest = providerType.GetMethod(nameof(IWindowsOperatingSystem.CreateServerCertificateSigningRequest))!;
			MethodInfo deleteKey = providerType.GetMethod(nameof(IWindowsOperatingSystem.DeleteServerCertificatePrivateKey))!;
			ServerCertificateSigningRequest requestData =
				(ServerCertificateSigningRequest)createRequest.Invoke(provider, null)!;
			bool keyDeleted = false;

			try
			{
				Assert.AreNotEqual(Guid.Empty, requestData.KeyId);
				Assert.IsNotEmpty(requestData.Request);

				var request = CertificateRequest.LoadSigningRequest(
					requestData.Request,
					HashAlgorithmName.SHA256,
					CertificateRequestLoadOptions.Default,
					RSASignaturePadding.Pkcs1);
				using ECDsa publicKey = request.PublicKey.GetECDsaPublicKey()!;
				Assert.AreEqual(256, publicKey.KeySize);
				Assert.AreEqual(
					ECCurve.NamedCurves.nistP256.Oid.Value,
					publicKey.ExportParameters(false).Curve.Oid.Value);

				string keyName = $"FuseCP.ServerCertificate.{requestData.KeyId:N}";
				using (CngKey key = CngKey.Open(
					keyName,
					CngProvider.MicrosoftSoftwareKeyStorageProvider,
					CngKeyOpenOptions.MachineKey))
				{
					Assert.AreEqual(CngExportPolicies.None, key.ExportPolicy);
					using var ecdsa = new ECDsaCng(key);
					Assert.IsFalse(CanExportPrivateKey(ecdsa), "The persisted Server private key was exportable.");
				}

				deleteKey.Invoke(provider, new object[] { requestData.KeyId });
				keyDeleted = true;
				string deletedKeyName = $"FuseCP.ServerCertificate.{requestData.KeyId:N}";
				Assert.ThrowsExactly<CryptographicException>(() =>
				{
					using CngKey deletedKey = CngKey.Open(
						deletedKeyName,
						CngProvider.MicrosoftSoftwareKeyStorageProvider,
						CngKeyOpenOptions.MachineKey);
				});
			}
			finally
			{
				if (!keyDeleted)
					deleteKey.Invoke(provider, new object[] { requestData.KeyId });
			}
		}
		finally
		{
			loadContext.Resolving -= ResolveProviderDependency;
		}
	}

	private static bool CanExportPrivateKey(ECDsa ecdsa)
	{
		try
		{
			byte[] exportedPrivateKey = ecdsa.ExportPkcs8PrivateKey();
			CryptographicOperations.ZeroMemory(exportedPrivateKey);
			return true;
		}
		catch (CryptographicException)
		{
			return false;
		}
	}
}
