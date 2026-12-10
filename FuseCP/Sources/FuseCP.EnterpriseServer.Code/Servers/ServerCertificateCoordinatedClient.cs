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
using System.IO;
using FuseCP.Providers.OS;
using RemoteOperatingSystem = FuseCP.Server.Client.OperatingSystem;

namespace FuseCP.EnterpriseServer
{
	public sealed class ServerCertificateCoordinatedClient
	{
		private const string MissingAcknowledgementMessage = "The Server returned no certificate operation acknowledgement.";

		private readonly Func<ServerCertificateCoordinationRequest, ServerCertificateCoordinationAcknowledgement> enable;
		private readonly Func<ServerCertificateCoordinatedActivationRequest, ServerCertificateCoordinatedActivationResult> activate;
		private readonly Func<ServerCertificateCoordinationRequest, ServerCertificateCoordinatedRollbackResult> rollback;
		private readonly Func<ServerCertificateCoordinationRequest, ServerCertificateCoordinationAcknowledgement> fence;

		public ServerCertificateCoordinatedClient(RemoteOperatingSystem operatingSystem)
			: this(
				operatingSystem.EnableServerCertificateCoordination,
				operatingSystem.ActivateServerCertificateCoordinated,
				operatingSystem.RollbackServerCertificateCoordinated,
				operatingSystem.FenceServerCertificateOperation)
		{
		}

		public ServerCertificateCoordinatedClient(
			Func<ServerCertificateCoordinationRequest, ServerCertificateCoordinationAcknowledgement> enable,
			Func<ServerCertificateCoordinatedActivationRequest, ServerCertificateCoordinatedActivationResult> activate,
			Func<ServerCertificateCoordinationRequest, ServerCertificateCoordinatedRollbackResult> rollback,
			Func<ServerCertificateCoordinationRequest, ServerCertificateCoordinationAcknowledgement> fence)
		{
			this.enable = enable ?? throw new ArgumentNullException(nameof(enable));
			this.activate = activate ?? throw new ArgumentNullException(nameof(activate));
			this.rollback = rollback ?? throw new ArgumentNullException(nameof(rollback));
			this.fence = fence ?? throw new ArgumentNullException(nameof(fence));
		}

		public void Enable(Guid operationId, string serverUrl)
		{
			RequireAcknowledgement(enable(CreateRequest(operationId, serverUrl)), "enable-coordination", operationId);
		}

		public ServerCertificateActivationResult Activate(Guid operationId, ServerCertificateActivationRequest request)
		{
			ValidateOperationId(operationId);
			ArgumentNullException.ThrowIfNull(request);
			ServerCertificateCoordinatedActivationResult result = activate(new ServerCertificateCoordinatedActivationRequest
			{
				OperationId = operationId,
				Activation = request
			}) ?? throw new InvalidDataException(MissingAcknowledgementMessage);
			RequireAcknowledgement(result.Acknowledgement, "activate-fenced", operationId);
			return result.Activation ?? throw new InvalidDataException("The Server returned no coordinated activation result.");
		}

		public ServerCertificateRollbackResult Rollback(Guid operationId, string serverUrl, string expectedCertificateFingerprint)
		{
			ServerCertificateCoordinationRequest request = CreateRequest(operationId, serverUrl);
			request.ExpectedCertificateFingerprint = expectedCertificateFingerprint;
			ServerCertificateCoordinatedRollbackResult result = rollback(request)
				?? throw new InvalidDataException(MissingAcknowledgementMessage);
			RequireAcknowledgement(result.Acknowledgement, "rollback-fenced", operationId);
			return result.Rollback ?? throw new InvalidDataException("The Server returned no coordinated rollback result.");
		}

		public void Fence(Guid operationId, string serverUrl)
		{
			RequireAcknowledgement(fence(CreateRequest(operationId, serverUrl)), "fence", operationId);
		}

		private static ServerCertificateCoordinationRequest CreateRequest(Guid operationId, string serverUrl)
		{
			ValidateOperationId(operationId);
			ArgumentException.ThrowIfNullOrWhiteSpace(serverUrl);
			return new ServerCertificateCoordinationRequest { OperationId = operationId, ServerUrl = serverUrl };
		}

		private static void RequireAcknowledgement(ServerCertificateCoordinationAcknowledgement acknowledgement, string operation, Guid operationId)
		{
			if (acknowledgement == null)
				throw new InvalidDataException(MissingAcknowledgementMessage);
			acknowledgement.EnsureAcknowledged(operation, operationId);
		}

		private static void ValidateOperationId(Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
		}
	}
}
