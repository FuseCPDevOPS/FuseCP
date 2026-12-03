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
				"FenceServerCertificateOperation"
			})
			{
				MethodInfo method = typeof(FuseCP.Server.Client.IOperatingSystem).GetMethod(name);
				Assert.IsNotNull(method);
				Assert.IsNotNull(method.GetCustomAttribute<OperationContractAttribute>());
				Assert.IsNotNull(method.GetCustomAttribute<SoapHeaderAttribute>());
			}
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

		private static ServerCertificateCoordinationAcknowledgement Ack(string operation, Guid operationId) =>
			new ServerCertificateCoordinationAcknowledgement { Operation = operation, OperationId = operationId };
	}
}
