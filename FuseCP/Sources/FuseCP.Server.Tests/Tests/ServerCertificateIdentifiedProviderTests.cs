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

using System.Reflection;
using System.Runtime.Loader;
using FuseCP.Providers.OS;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Server.Tests;

[TestClass]
public class ServerCertificateIdentifiedProviderTests
{
	[TestMethod]
	[DataRow("Windows2016")]
	[DataRow("Windows2022")]
	public void WindowsProviderRejectsMissingIdentityBeforeContactingHelper(string providerName)
	{
		string assemblyName = $"FuseCP.Providers.OS.{providerName}";
		string sourcesPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
		string providerDirectory = Path.Combine(sourcesPath, "FuseCP.Server", "bin", "Providers");
		string path = Path.Combine(AppContext.BaseDirectory, assemblyName + ".dll");
		if (!File.Exists(path))
			path = Path.Combine(providerDirectory, assemblyName + ".dll");
		Assert.IsTrue(File.Exists(path), $"Windows OS provider not found at {path}.");

		AssemblyLoadContext context = AssemblyLoadContext.Default;
		Assembly? ResolveProviderDependency(AssemblyLoadContext _, AssemblyName dependency)
		{
			foreach (string directory in new[] { AppContext.BaseDirectory, providerDirectory })
			{
				string dependencyPath = Path.Combine(directory, dependency.Name + ".dll");
				if (File.Exists(dependencyPath))
					return context.LoadFromAssemblyPath(dependencyPath);
			}
			return null;
		}

		context.Resolving += ResolveProviderDependency;
		try
		{
			Type providerType = Assembly.LoadFrom(path).GetType("FuseCP.Providers.OS." + providerName, throwOnError: true)!;
			var provider = (IIdentifiedServerCertificateOperatingSystem)Activator.CreateInstance(providerType)!;
			var request = new ServerCertificateIdentifiedCoordinationRequest
			{
				OperationId = Guid.NewGuid(),
				ServerUrl = "https://server.example.test"
			};
			Assert.ThrowsExactly<ArgumentNullException>(() => provider.PrepareServerCertificateHelperIdentity(null!));
			Assert.ThrowsExactly<ArgumentException>(() => provider.PrepareServerCertificateHelperIdentity(
				new ServerCertificateCoordinationRequest { ServerUrl = request.ServerUrl }));
			Assert.ThrowsExactly<ArgumentNullException>(() => provider.EnableIdentifiedServerCertificateCoordination(null!));
			Assert.ThrowsExactly<ArgumentException>(() => provider.EnableIdentifiedServerCertificateCoordination(request));
			Assert.ThrowsExactly<ArgumentNullException>(() => provider.ActivateIdentifiedServerCertificate(null!));
			Assert.ThrowsExactly<ArgumentException>(() => provider.ActivateIdentifiedServerCertificate(
				new ServerCertificateIdentifiedActivationRequest { OperationId = request.OperationId }));
			Assert.ThrowsExactly<ArgumentNullException>(() => provider.RollbackIdentifiedServerCertificate(null!));
			Assert.ThrowsExactly<ArgumentNullException>(() => provider.FenceIdentifiedServerCertificateOperation(null!));
			Assert.ThrowsExactly<ArgumentNullException>(() => provider.GetIdentifiedServerCertificateStatus(null!));
			Assert.ThrowsExactly<ArgumentException>(() => provider.RollbackIdentifiedServerCertificate(request));
			Assert.ThrowsExactly<ArgumentException>(() => provider.FenceIdentifiedServerCertificateOperation(request));
			Assert.ThrowsExactly<ArgumentException>(() => provider.GetIdentifiedServerCertificateStatus(request));
			request.HelperIdentity = Guid.NewGuid();
			request.OperationId = Guid.Empty;
			Assert.ThrowsExactly<ArgumentException>(() => provider.FenceIdentifiedServerCertificateOperation(request));
		}
		finally
		{
			context.Resolving -= ResolveProviderDependency;
		}
	}
}
