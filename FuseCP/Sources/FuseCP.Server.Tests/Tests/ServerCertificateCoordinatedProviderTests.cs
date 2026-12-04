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
using FuseCP.Providers;
using FuseCP.Providers.OS;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RemoteService = FuseCP.Server.OperatingSystem;

namespace FuseCP.Server.Tests;

public sealed class CertificateTestNonOsProvider : HostingServiceProviderBase
{
	public override bool IsInstalled() => true;
}

[TestClass]
public class ServerCertificateCoordinatedProviderTests
{
	private sealed class FallbackGuardService : RemoteService
	{
		protected override IHostingServiceProvider Provider =>
			throw new AssertFailedException("The coordinated call used the fallback provider.");
	}

	[TestMethod]
	[DataRow("enable")]
	[DataRow("activate")]
	[DataRow("rollback")]
	[DataRow("fence")]
	[DataRow("status")]
	[DataRow("identified-prepare")]
	[DataRow("identified-enable")]
	[DataRow("identified-activate")]
	[DataRow("identified-rollback")]
	[DataRow("identified-fence")]
	[DataRow("identified-status")]
	public void MissingConfiguredProviderDoesNotFallBack(string operation)
	{
		var service = CreateService("Missing.Provider, Missing.Provider");
		Assert.ThrowsExactly<TypeLoadException>(() => Invoke(service, operation));
	}

	[TestMethod]
	[DataRow("enable")]
	[DataRow("activate")]
	[DataRow("rollback")]
	[DataRow("fence")]
	[DataRow("status")]
	[DataRow("identified-prepare")]
	[DataRow("identified-enable")]
	[DataRow("identified-activate")]
	[DataRow("identified-rollback")]
	[DataRow("identified-fence")]
	[DataRow("identified-status")]
	public void NonOperatingSystemProviderIsRejected(string operation)
	{
		var service = CreateService(typeof(CertificateTestNonOsProvider).AssemblyQualifiedName!);
		Assert.ThrowsExactly<NotSupportedException>(() => Invoke(service, operation));
	}

	[TestMethod]
	public void CoordinatedStatusRequiresOperationAndUrlBeforeProviderAccess()
	{
		var service = CreateService("Missing.Provider, Missing.Provider");
		Assert.ThrowsExactly<ArgumentNullException>(() => service.GetCoordinatedServerCertificateStatus(null!));
		Assert.ThrowsExactly<ArgumentException>(() => service.GetCoordinatedServerCertificateStatus(
			new ServerCertificateCoordinationRequest { ServerUrl = "https://server.example.test" }));
		Assert.ThrowsExactly<ArgumentNullException>(() => service.GetCoordinatedServerCertificateStatus(
			new ServerCertificateCoordinationRequest { OperationId = Guid.NewGuid() }));
	}

	[TestMethod]
	public void IdentifiedCallsRejectMissingIdentityAndOperationBeforeProviderAccess()
	{
		var service = CreateService("Missing.Provider, Missing.Provider");
		var request = new ServerCertificateIdentifiedCoordinationRequest
		{
			OperationId = Guid.NewGuid(),
			ServerUrl = "https://server.example.test"
		};
		Assert.ThrowsExactly<ArgumentException>(() => service.EnableIdentifiedServerCertificateCoordination(request));
		Assert.ThrowsExactly<ArgumentException>(() => service.RollbackIdentifiedServerCertificate(request));
		Assert.ThrowsExactly<ArgumentException>(() => service.FenceIdentifiedServerCertificateOperation(request));
		Assert.ThrowsExactly<ArgumentException>(() => service.GetIdentifiedServerCertificateStatus(request));
		Assert.ThrowsExactly<ArgumentException>(() => service.ActivateIdentifiedServerCertificate(
			new ServerCertificateIdentifiedActivationRequest
			{
				OperationId = request.OperationId,
				Activation = new ServerCertificateActivationRequest { ServerUrl = request.ServerUrl }
			}));
		request.HelperIdentity = Guid.NewGuid();
		request.OperationId = Guid.Empty;
		Assert.ThrowsExactly<ArgumentException>(() => service.EnableIdentifiedServerCertificateCoordination(request));
		Assert.ThrowsExactly<ArgumentException>(() => service.PrepareServerCertificateHelperIdentity(
			new ServerCertificateCoordinationRequest { ServerUrl = request.ServerUrl }));
	}

	private static RemoteService CreateService(string providerType) => new FallbackGuardService
	{
		ProviderSettings = new ServiceProviderSettings { ProviderType = providerType },
		ServerSettings = new RemoteServerSettings()
	};

	private static void Invoke(RemoteService service, string operation)
	{
		var request = new ServerCertificateCoordinationRequest
		{
			OperationId = Guid.NewGuid(),
			ServerUrl = "https://server.example.test"
		};
		var identified = new ServerCertificateIdentifiedCoordinationRequest
		{
			HelperIdentity = Guid.NewGuid(),
			OperationId = request.OperationId,
			ServerUrl = request.ServerUrl
		};
		switch (operation)
		{
			case "enable": service.EnableServerCertificateCoordination(request); break;
			case "activate": service.ActivateServerCertificateCoordinated(new ServerCertificateCoordinatedActivationRequest
			{
				OperationId = request.OperationId,
				Activation = new ServerCertificateActivationRequest { ServerUrl = request.ServerUrl }
			}); break;
			case "rollback": service.RollbackServerCertificateCoordinated(request); break;
			case "fence": service.FenceServerCertificateOperation(request); break;
			case "status": service.GetCoordinatedServerCertificateStatus(request); break;
			case "identified-prepare": service.PrepareServerCertificateHelperIdentity(request); break;
			case "identified-enable": service.EnableIdentifiedServerCertificateCoordination(identified); break;
			case "identified-activate": service.ActivateIdentifiedServerCertificate(new ServerCertificateIdentifiedActivationRequest
			{
				HelperIdentity = identified.HelperIdentity,
				OperationId = request.OperationId,
				Activation = new ServerCertificateActivationRequest { ServerUrl = request.ServerUrl }
			}); break;
			case "identified-rollback": service.RollbackIdentifiedServerCertificate(identified); break;
			case "identified-fence": service.FenceIdentifiedServerCertificateOperation(identified); break;
			case "identified-status": service.GetIdentifiedServerCertificateStatus(identified); break;
			default: throw new ArgumentOutOfRangeException(nameof(operation));
		}
	}
}
