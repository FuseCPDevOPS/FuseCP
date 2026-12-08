// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Runtime.Versioning;
using FuseCP.Providers.OS;

namespace FuseCP.Server
{
	[SupportedOSPlatform("linux")]
	internal sealed class LinuxServerCertificateActivator
	{
		private readonly Uri serverUrl;
		private readonly LinuxServerCertificateOperationFence fence;
		private readonly LinuxServerCertificateTransaction transaction;

		internal LinuxServerCertificateActivator(
			string directory, string certificatePath, string password, Uri serverUrl,
			Action<string, bool> probe = null)
		{
			ArgumentNullException.ThrowIfNull(serverUrl);
			transaction = new LinuxServerCertificateTransaction(directory, certificatePath, password, serverUrl, probe);
			fence = new LinuxServerCertificateOperationFence(directory);
			this.serverUrl = serverUrl;
		}

		internal void ValidatePersistedState() => transaction.ValidatePersistedState();

		internal ServerCertificateActivationPipeResponse HandleRequest(ServerCertificateActivationPipeRequest request)
		{
			if (request == null)
				throw new InvalidDataException("The Server certificate activation request was empty.");
			if (request.OperationId == Guid.Empty)
				throw new InvalidDataException("A certificate operation identifier is required.");
			string url = request.ServerUrl ?? request.Activation?.ServerUrl;
			if (!Uri.TryCreate(url, UriKind.Absolute, out Uri requestUrl) ||
				!string.Equals(requestUrl.AbsoluteUri, serverUrl.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
				throw new InvalidDataException("The Server certificate activation URL is inconsistent.");

			string operation = request.Operation?.ToLowerInvariant();
			if (operation == "prepare-helper-identity")
			{
				Guid identity = fence.PrepareIdentity();
				return Acknowledge(operation, request.OperationId, identity);
			}
			if (request.HelperIdentity == Guid.Empty)
				throw new InvalidDataException("A Server certificate helper identity is required.");

			switch (operation)
			{
				case "enable-coordination-identified":
					fence.EnableWithIdentity(request.HelperIdentity);
					return Acknowledge(operation, request.OperationId, request.HelperIdentity);
				case "fence-identified":
					fence.FenceForHelper(request.HelperIdentity, request.OperationId);
					return Acknowledge(operation, request.OperationId, request.HelperIdentity);
				case "activate-identified":
					if (request.Activation == null)
						throw new InvalidDataException("The Server certificate activation is missing.");
					ServerCertificateActivationResult activated =
						transaction.Activate(request.HelperIdentity, request.OperationId, request.Activation);
					ServerCertificateActivationPipeResponse activation = Acknowledge(operation, request.OperationId, request.HelperIdentity);
					activation.CertificateFingerprint = activated.CertificateFingerprint;
					activation.PreviousCertificateFingerprint = activated.PreviousCertificateFingerprint;
					return activation;
				case "rollback-identified":
					ServerCertificateRollbackResult restored =
						transaction.Rollback(request.HelperIdentity, request.OperationId, request.ExpectedCertificateFingerprint,
							request.ExpectedPreviousCertificateFingerprint, request.RestoreActiveCertificate);
					ServerCertificateActivationPipeResponse rollback = Acknowledge(operation, request.OperationId, request.HelperIdentity);
					rollback.CertificateFingerprint = restored.ReplacedCertificateFingerprint;
					rollback.PreviousCertificateFingerprint = restored.RestoredCertificateFingerprint;
					return rollback;
				case "status-identified":
					ServerCertificateActivationStatus status = transaction.GetStatus(request.HelperIdentity);
					ServerCertificateActivationPipeResponse response = Acknowledge(operation, request.OperationId, request.HelperIdentity);
					response.CertificateFingerprint = status.CurrentCertificateFingerprint;
					response.PreviousCertificateFingerprint = status.PreviousCertificateFingerprint;
					response.CanRollback = status.CanRollback;
					response.ActivationOperationId = status.ActivationOperationId;
					response.RetainedJournalVersion = status.RetainedJournalVersion;
					return response;
				default:
					throw new InvalidDataException("The Server certificate activation operation is not supported.");
			}
		}

		private static ServerCertificateActivationPipeResponse Acknowledge(string operation, Guid operationId, Guid identity) =>
			new ServerCertificateActivationPipeResponse
			{
				AcknowledgedOperation = operation,
				AcknowledgedOperationId = operationId,
				HelperIdentity = identity
			};
	}
}
