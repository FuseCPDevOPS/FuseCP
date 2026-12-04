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
using System.Reflection;
using System.Runtime.Serialization;
using System.ServiceModel;
using FuseCP.EnterpriseServer;
using FuseCP.Providers;
using FuseCP.Providers.OS;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerCertificateCoordinatedClientTests
	{
		[TestMethod]
		public void SendsAndChecksTheSameIdentifierAcrossAllOperations()
		{
			Guid id = Guid.NewGuid();
			var calls = new List<string>();
			var activation = new ServerCertificateActivationRequest { ServerUrl = "https://server.example.test" };
			var activationResult = new ServerCertificateActivationResult { CertificateFingerprint = "new" };
			var rollbackResult = new ServerCertificateRollbackResult { RestoredCertificateFingerprint = "old" };
			var client = new ServerCertificateCoordinatedClient(
				request =>
				{
					Assert.AreEqual(id, request.OperationId);
					Assert.AreEqual(activation.ServerUrl, request.ServerUrl);
					calls.Add("enable");
					return Ack("enable-coordination", id);
				},
				request =>
				{
					Assert.AreEqual(id, request.OperationId);
					Assert.AreSame(activation, request.Activation);
					calls.Add("activate");
					return new ServerCertificateCoordinatedActivationResult
					{
						Acknowledgement = Ack("activate-fenced", id),
						Activation = activationResult
					};
				},
				request =>
				{
					Assert.AreEqual(id, request.OperationId);
					Assert.AreEqual("new", request.ExpectedCertificateFingerprint);
					calls.Add("rollback");
					return new ServerCertificateCoordinatedRollbackResult
					{
						Acknowledgement = Ack("rollback-fenced", id),
						Rollback = rollbackResult
					};
				},
				request =>
				{
					Assert.AreEqual(id, request.OperationId);
					calls.Add("fence");
					return Ack("fence", id);
				});

			client.Enable(id, activation.ServerUrl);
			Assert.AreSame(activationResult, client.Activate(id, activation));
			Assert.AreSame(rollbackResult, client.Rollback(id, activation.ServerUrl, "new"));
			client.Fence(id, activation.ServerUrl);
			CollectionAssert.AreEqual(new[] { "enable", "activate", "rollback", "fence" }, calls);
		}

		[TestMethod]
		public void MissingOrMismatchedAcknowledgementsAndResultsAreRejected()
		{
			Guid id = Guid.NewGuid();
			var client = new ServerCertificateCoordinatedClient(
				_ => null,
				_ => new ServerCertificateCoordinatedActivationResult
				{
					Acknowledgement = Ack("activate-fenced", Guid.NewGuid()),
					Activation = new ServerCertificateActivationResult()
				},
				_ => new ServerCertificateCoordinatedRollbackResult
				{
					Acknowledgement = Ack("rollback-fenced", id)
				},
				_ => Ack("activate-fenced", id));

			Assert.ThrowsExactly<InvalidDataException>(() => client.Enable(id, "https://server.example.test"));
			Assert.ThrowsExactly<InvalidDataException>(() => client.Activate(id, new ServerCertificateActivationRequest()));
			Assert.ThrowsExactly<InvalidDataException>(() => client.Rollback(id, "https://server.example.test", "new"));
			Assert.ThrowsExactly<InvalidDataException>(() => client.Fence(id, "https://server.example.test"));
		}

		[TestMethod]
		public void TransportFailureDoesNotFallBackAndInvalidIdentifiersAreRejectedBeforeSending()
		{
			int calls = 0;
			var client = new ServerCertificateCoordinatedClient(
				_ => { calls++; throw new NotSupportedException("Old helper"); },
				_ => throw new AssertFailedException("Unexpected activation"),
				_ => throw new AssertFailedException("Unexpected rollback"),
				_ => throw new AssertFailedException("Unexpected fence"));

			Assert.ThrowsExactly<ArgumentException>(() => client.Enable(Guid.Empty, "https://server.example.test"));
			Assert.AreEqual(0, calls);
			Assert.ThrowsExactly<NotSupportedException>(() => client.Enable(Guid.NewGuid(), "https://server.example.test"));
			Assert.AreEqual(1, calls);
		}

		[TestMethod]
		public void GeneratedClientContractsRequireSoapHeaders()
		{
			foreach (string name in new[]
			{
				"EnableServerCertificateCoordination",
				"ActivateServerCertificateCoordinated",
				"RollbackServerCertificateCoordinated",
				"FenceServerCertificateOperation",
				"PrepareServerCertificateHelperIdentity",
				"EnableIdentifiedServerCertificateCoordination",
				"ActivateIdentifiedServerCertificate",
				"RollbackIdentifiedServerCertificate",
				"FenceIdentifiedServerCertificateOperation",
				"GetIdentifiedServerCertificateStatus"
			})
			{
				MethodInfo method = typeof(FuseCP.Server.Client.IOperatingSystem).GetMethod(name);
				Assert.IsNotNull(method);
				Assert.IsNotNull(method.GetCustomAttribute<OperationContractAttribute>());
				Assert.IsNotNull(method.GetCustomAttribute<SoapHeaderAttribute>());
			}
		}

		[TestMethod]
		public void IdentifiedClientUsesAndChecksBothIdentitiesAcrossAllOperations()
		{
			Guid id = Guid.NewGuid();
			Guid helper = Guid.NewGuid();
			const string url = "https://server.example.test";
			var calls = new List<string>();
			ServerCertificateIdentifiedAcknowledgement Acknowledge(
				ServerCertificateIdentifiedCoordinationRequest request, string operation)
			{
				Assert.AreEqual(id, request.OperationId);
				Assert.AreEqual(helper, request.HelperIdentity);
				Assert.AreEqual(url, request.ServerUrl);
				calls.Add(operation);
				return IdentifiedAck(operation, id, helper);
			}
			var client = new ServerCertificateIdentifiedClient(
				request =>
				{
					Assert.AreEqual(id, request.OperationId);
					Assert.AreEqual(url, request.ServerUrl);
					calls.Add("prepare-helper-identity");
					return IdentifiedAck("prepare-helper-identity", id, helper);
				},
				request => Acknowledge(request, "enable-coordination-identified"),
				request =>
				{
					Assert.AreEqual(id, request.OperationId);
					Assert.AreEqual(helper, request.HelperIdentity);
					Assert.AreEqual(url, request.Activation.ServerUrl);
					calls.Add("activate-identified");
					return new ServerCertificateIdentifiedActivationResult
					{
						Acknowledgement = IdentifiedAck("activate-identified", id, helper),
						Activation = new ServerCertificateActivationResult { CertificateFingerprint = "new" }
					};
				},
				request =>
				{
					Assert.AreEqual("new", request.ExpectedCertificateFingerprint);
					return new ServerCertificateIdentifiedRollbackResult
					{
						Acknowledgement = Acknowledge(request, "rollback-identified"),
						Rollback = new ServerCertificateRollbackResult { RestoredCertificateFingerprint = "old" }
					};
				},
				request => Acknowledge(request, "fence-identified"),
				request => new ServerCertificateIdentifiedStatusResult
				{
					Acknowledgement = Acknowledge(request, "status-identified"),
					Status = new ServerCertificateActivationStatus { CurrentCertificateFingerprint = "old" }
				});
			Assert.AreEqual(helper, client.Prepare(id, url));
			client.Enable(helper, id, url);
			Assert.AreEqual("new", client.Activate(helper, id, new ServerCertificateActivationRequest { ServerUrl = url }).CertificateFingerprint);
			Assert.AreEqual("old", client.Rollback(helper, id, url, "new").RestoredCertificateFingerprint);
			client.Fence(helper, id, url);
			Assert.AreEqual("old", client.ReadStatus(helper, id, url).CurrentCertificateFingerprint);
			CollectionAssert.AreEqual(new[] { "prepare-helper-identity", "enable-coordination-identified",
				"activate-identified", "rollback-identified", "fence-identified", "status-identified" }, calls);
		}

		[TestMethod]
		public void IdentifiedClientRejectsMissingOrMismatchedAcknowledgementsAndResults()
		{
			Guid id = Guid.NewGuid();
			Guid helper = Guid.NewGuid();
			const string url = "https://server.example.test";
			var client = new ServerCertificateIdentifiedClient(
				_ => IdentifiedAck("prepare-helper-identity", id, Guid.Empty),
				_ => IdentifiedAck("enable-coordination-identified", id, Guid.NewGuid()),
				_ => new ServerCertificateIdentifiedActivationResult
				{
					Acknowledgement = IdentifiedAck("activate-identified", Guid.NewGuid(), helper),
					Activation = new ServerCertificateActivationResult()
				},
				_ => new ServerCertificateIdentifiedRollbackResult
				{
					Acknowledgement = IdentifiedAck("rollback-identified", id, helper)
				},
				_ => null,
				_ => new ServerCertificateIdentifiedStatusResult
				{
					Acknowledgement = IdentifiedAck("fence-identified", id, helper),
					Status = new ServerCertificateActivationStatus()
				});
			Assert.ThrowsExactly<InvalidDataException>(() => client.Prepare(id, url));
			Assert.ThrowsExactly<InvalidDataException>(() => client.Enable(helper, id, url));
			Assert.ThrowsExactly<InvalidDataException>(() => client.Activate(helper, id, new ServerCertificateActivationRequest { ServerUrl = url }));
			Assert.ThrowsExactly<InvalidDataException>(() => client.Rollback(helper, id, url, "new"));
			Assert.ThrowsExactly<InvalidDataException>(() => client.Fence(helper, id, url));
			Assert.ThrowsExactly<InvalidDataException>(() => client.ReadStatus(helper, id, url));
			Assert.ThrowsExactly<ArgumentException>(() => client.Fence(Guid.Empty, id, url));
			Assert.ThrowsExactly<ArgumentException>(() => client.Enable(helper, Guid.Empty, url));
		}

		[TestMethod]
		public void IdentifiedClientDoesNotFallBackAfterTransportFailure()
		{
			int calls = 0;
			var client = new ServerCertificateIdentifiedClient(
				_ => { calls++; throw new NotSupportedException("Old helper"); },
				_ => throw new AssertFailedException("Unexpected enable"),
				_ => throw new AssertFailedException("Unexpected activation"),
				_ => throw new AssertFailedException("Unexpected rollback"),
				_ => throw new AssertFailedException("Unexpected fence"),
				_ => throw new AssertFailedException("Unexpected status"));
			Assert.ThrowsExactly<NotSupportedException>(() => client.Prepare(Guid.NewGuid(), "https://server.example.test"));
			Assert.AreEqual(1, calls);
		}

		[TestMethod]
		public void CoordinatedActivationContractPreservesOperationIdAndCertificateData()
		{
			var request = new ServerCertificateCoordinatedActivationRequest
			{
				OperationId = Guid.NewGuid(),
				Activation = new ServerCertificateActivationRequest
				{
					KeyId = Guid.NewGuid(),
					ServerUrl = "https://server.example.test",
					Certificate = new byte[] { 1, 2, 3 }
				}
			};
			var serializer = new DataContractSerializer(typeof(ServerCertificateCoordinatedActivationRequest));
			using var stream = new MemoryStream();
			serializer.WriteObject(stream, request);
			stream.Position = 0;
			var copy = (ServerCertificateCoordinatedActivationRequest)serializer.ReadObject(stream);
			Assert.AreEqual(request.OperationId, copy.OperationId);
			Assert.AreEqual(request.Activation.KeyId, copy.Activation.KeyId);
			Assert.AreEqual(request.Activation.ServerUrl, copy.Activation.ServerUrl);
			CollectionAssert.AreEqual(request.Activation.Certificate, copy.Activation.Certificate);
		}

		[TestMethod]
		public void IdentifiedContractsPreserveHelperAndOperationIdentifiers()
		{
			Guid helperIdentity = Guid.NewGuid();
			Guid operationId = Guid.NewGuid();
			var request = new ServerCertificateIdentifiedCoordinationRequest
			{
				HelperIdentity = helperIdentity,
				OperationId = operationId,
				ServerUrl = "https://server.example.test",
				ExpectedCertificateFingerprint = "fingerprint"
			};
			var serializer = new DataContractSerializer(typeof(ServerCertificateIdentifiedCoordinationRequest));
			using var stream = new MemoryStream();
			serializer.WriteObject(stream, request);
			stream.Position = 0;
			var copy = (ServerCertificateIdentifiedCoordinationRequest)serializer.ReadObject(stream);
			Assert.AreEqual(helperIdentity, copy.HelperIdentity);
			Assert.AreEqual(operationId, copy.OperationId);
			Assert.AreEqual(request.ServerUrl, copy.ServerUrl);
			Assert.AreEqual(request.ExpectedCertificateFingerprint, copy.ExpectedCertificateFingerprint);

			var activation = new ServerCertificateIdentifiedActivationRequest
			{
				HelperIdentity = helperIdentity,
				OperationId = operationId,
				Activation = new ServerCertificateActivationRequest { ServerUrl = request.ServerUrl }
			};
			serializer = new DataContractSerializer(typeof(ServerCertificateIdentifiedActivationRequest));
			using var activationStream = new MemoryStream();
			serializer.WriteObject(activationStream, activation);
			activationStream.Position = 0;
			var activationCopy = (ServerCertificateIdentifiedActivationRequest)serializer.ReadObject(activationStream);
			Assert.AreEqual(helperIdentity, activationCopy.HelperIdentity);
			Assert.AreEqual(operationId, activationCopy.OperationId);
			Assert.AreEqual(request.ServerUrl, activationCopy.Activation.ServerUrl);
		}

		private static ServerCertificateCoordinationAcknowledgement Ack(string operation, Guid operationId) =>
			new ServerCertificateCoordinationAcknowledgement { Operation = operation, OperationId = operationId };

		private static ServerCertificateIdentifiedAcknowledgement IdentifiedAck(string operation, Guid operationId, Guid helperIdentity) =>
			new ServerCertificateIdentifiedAcknowledgement { Operation = operation, OperationId = operationId, HelperIdentity = helperIdentity };
	}
}
