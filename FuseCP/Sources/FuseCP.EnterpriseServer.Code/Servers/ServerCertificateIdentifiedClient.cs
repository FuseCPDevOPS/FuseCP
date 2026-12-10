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
	public sealed class ServerCertificateIdentifiedClient
	{
		private const string MissingAcknowledgementMessage = "The Server returned no certificate operation acknowledgement.";

		private readonly Func<ServerCertificateCoordinationRequest, ServerCertificateIdentifiedAcknowledgement> prepare;
		private readonly Func<ServerCertificateIdentifiedCoordinationRequest, ServerCertificateIdentifiedAcknowledgement> enable;
		private readonly Func<ServerCertificateIdentifiedActivationRequest, ServerCertificateIdentifiedActivationResult> activate;
		private readonly Func<ServerCertificateIdentifiedCoordinationRequest, ServerCertificateIdentifiedRollbackResult> rollback;
		private readonly Func<ServerCertificateIdentifiedCoordinationRequest, ServerCertificateIdentifiedAcknowledgement> fence;
		private readonly Func<ServerCertificateIdentifiedCoordinationRequest, ServerCertificateIdentifiedStatusResult> status;

		public ServerCertificateIdentifiedClient(RemoteOperatingSystem operatingSystem)
			: this(
				operatingSystem.PrepareServerCertificateHelperIdentity,
				operatingSystem.EnableIdentifiedServerCertificateCoordination,
				operatingSystem.ActivateIdentifiedServerCertificate,
				operatingSystem.RollbackIdentifiedServerCertificate,
				operatingSystem.FenceIdentifiedServerCertificateOperation,
				operatingSystem.GetIdentifiedServerCertificateStatus)
		{
		}

		public ServerCertificateIdentifiedClient(
			Func<ServerCertificateCoordinationRequest, ServerCertificateIdentifiedAcknowledgement> prepare,
			Func<ServerCertificateIdentifiedCoordinationRequest, ServerCertificateIdentifiedAcknowledgement> enable,
			Func<ServerCertificateIdentifiedActivationRequest, ServerCertificateIdentifiedActivationResult> activate,
			Func<ServerCertificateIdentifiedCoordinationRequest, ServerCertificateIdentifiedRollbackResult> rollback,
			Func<ServerCertificateIdentifiedCoordinationRequest, ServerCertificateIdentifiedAcknowledgement> fence,
			Func<ServerCertificateIdentifiedCoordinationRequest, ServerCertificateIdentifiedStatusResult> status)
		{
			this.prepare = prepare ?? throw new ArgumentNullException(nameof(prepare));
			this.enable = enable ?? throw new ArgumentNullException(nameof(enable));
			this.activate = activate ?? throw new ArgumentNullException(nameof(activate));
			this.rollback = rollback ?? throw new ArgumentNullException(nameof(rollback));
			this.fence = fence ?? throw new ArgumentNullException(nameof(fence));
			this.status = status ?? throw new ArgumentNullException(nameof(status));
		}

		public Guid Prepare(Guid operationId, string serverUrl)
		{
			ValidateOperation(operationId, serverUrl);
			ServerCertificateIdentifiedAcknowledgement acknowledgement = prepare(new ServerCertificateCoordinationRequest
			{
				OperationId = operationId,
				ServerUrl = serverUrl
			}) ?? throw new InvalidDataException(MissingAcknowledgementMessage);
			acknowledgement.EnsureAcknowledged("prepare-helper-identity", operationId);
			if (acknowledgement.HelperIdentity == Guid.Empty)
				throw new InvalidDataException("The Server returned no certificate helper identity.");
			return acknowledgement.HelperIdentity;
		}

		public void Enable(Guid helperIdentity, Guid operationId, string serverUrl)
		{
			RequireAcknowledgement(enable(CreateRequest(helperIdentity, operationId, serverUrl)),
				"enable-coordination-identified", operationId, helperIdentity);
		}

		public ServerCertificateActivationResult Activate(Guid helperIdentity, Guid operationId, ServerCertificateActivationRequest request)
		{
			ArgumentNullException.ThrowIfNull(request);
			ValidateIdentity(helperIdentity);
			ValidateOperation(operationId, request.ServerUrl);
			ServerCertificateIdentifiedActivationResult result = activate(new ServerCertificateIdentifiedActivationRequest
			{
				HelperIdentity = helperIdentity,
				OperationId = operationId,
				Activation = request
			}) ?? throw new InvalidDataException(MissingAcknowledgementMessage);
			RequireAcknowledgement(result.Acknowledgement, "activate-identified", operationId, helperIdentity);
			return result.Activation ?? throw new InvalidDataException("The Server returned no identified activation result.");
		}

		public ServerCertificateRollbackResult Rollback(Guid helperIdentity, Guid operationId, string serverUrl, string expectedFingerprint)
			=> Rollback(helperIdentity, operationId, serverUrl, expectedFingerprint, null);

		public ServerCertificateRollbackResult Rollback(
			Guid helperIdentity, Guid operationId, string serverUrl, string expectedFingerprint, string expectedPreviousFingerprint)
			=> Rollback(helperIdentity, operationId, serverUrl, expectedFingerprint, expectedPreviousFingerprint, false);

		public ServerCertificateRollbackResult Rollback(
			Guid helperIdentity, Guid operationId, string serverUrl, string expectedFingerprint, string expectedPreviousFingerprint,
			bool restoreActiveCertificate)
		{
			ServerCertificateIdentifiedCoordinationRequest request = CreateRequest(helperIdentity, operationId, serverUrl);
			request.ExpectedCertificateFingerprint = expectedFingerprint;
			request.ExpectedPreviousCertificateFingerprint = expectedPreviousFingerprint;
			request.RestoreActiveCertificate = restoreActiveCertificate;
			ServerCertificateIdentifiedRollbackResult result = rollback(request)
				?? throw new InvalidDataException(MissingAcknowledgementMessage);
			RequireAcknowledgement(result.Acknowledgement, "rollback-identified", operationId, helperIdentity);
			return result.Rollback ?? throw new InvalidDataException("The Server returned no identified rollback result.");
		}

		public void Fence(Guid helperIdentity, Guid operationId, string serverUrl)
		{
			RequireAcknowledgement(fence(CreateRequest(helperIdentity, operationId, serverUrl)),
				"fence-identified", operationId, helperIdentity);
		}

		public ServerCertificateActivationStatus ReadStatus(Guid helperIdentity, Guid operationId, string serverUrl)
		{
			ServerCertificateIdentifiedStatusResult result = status(CreateRequest(helperIdentity, operationId, serverUrl))
				?? throw new InvalidDataException(MissingAcknowledgementMessage);
			RequireAcknowledgement(result.Acknowledgement, "status-identified", operationId, helperIdentity);
			return result.Status ?? throw new InvalidDataException("The Server returned no identified certificate status.");
		}

		private static ServerCertificateIdentifiedCoordinationRequest CreateRequest(Guid helperIdentity, Guid operationId, string serverUrl)
		{
			ValidateIdentity(helperIdentity);
			ValidateOperation(operationId, serverUrl);
			return new ServerCertificateIdentifiedCoordinationRequest
			{
				HelperIdentity = helperIdentity,
				OperationId = operationId,
				ServerUrl = serverUrl
			};
		}

		private static void RequireAcknowledgement(
			ServerCertificateIdentifiedAcknowledgement acknowledgement, string operation, Guid operationId, Guid helperIdentity)
		{
			if (acknowledgement == null)
				throw new InvalidDataException(MissingAcknowledgementMessage);
			acknowledgement.EnsureAcknowledgedHelper(operation, operationId, helperIdentity);
		}

		private static void ValidateIdentity(Guid helperIdentity)
		{
			if (helperIdentity == Guid.Empty)
				throw new ArgumentException("A Server certificate helper identity is required.", nameof(helperIdentity));
		}

		private static void ValidateOperation(Guid operationId, string serverUrl)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
			ArgumentException.ThrowIfNullOrWhiteSpace(serverUrl);
		}
	}
}
