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
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text.Json;

namespace FuseCP.Providers.OS
{
	[Serializable]
	public class ServerCertificateActivationRequest
	{
		public Guid KeyId { get; set; }
		public string ServerUrl { get; set; }
		public byte[] Certificate { get; set; }
		public byte[] AuthorityCertificate { get; set; }
		public string AuthorityThumbprint { get; set; }
		public string CertificateFingerprint { get; set; }
		public string ExpectedPreviousCertificateFingerprint { get; set; }
	}

	[Serializable]
	public class ServerCertificateActivationResult
	{
		public string CertificateFingerprint { get; set; }
		public string PreviousCertificateFingerprint { get; set; }
	}

	[Serializable]
	public class ServerCertificateActivationStatus
	{
		public string CurrentCertificateFingerprint { get; set; }
		public string PreviousCertificateFingerprint { get; set; }
		public bool CanRollback { get; set; }
		public Guid ActivationOperationId { get; set; }
		[field: OptionalField]
		public int? RetainedJournalVersion { get; set; }
	}

	[Serializable]
	public class ServerCertificateRollbackResult
	{
		public string RestoredCertificateFingerprint { get; set; }
		public string ReplacedCertificateFingerprint { get; set; }
	}

	[Serializable]
	public class ServerCertificateCoordinationRequest
	{
		public Guid OperationId { get; set; }
		public string ServerUrl { get; set; }
		public string ExpectedCertificateFingerprint { get; set; }
	}

	[Serializable]
	public class ServerCertificateCoordinatedActivationRequest
	{
		public Guid OperationId { get; set; }
		public ServerCertificateActivationRequest Activation { get; set; }
	}

	[Serializable]
	public class ServerCertificateIdentifiedCoordinationRequest
	{
		public Guid HelperIdentity { get; set; }
		public Guid OperationId { get; set; }
		public string ServerUrl { get; set; }
		public string ExpectedCertificateFingerprint { get; set; }
		public string ExpectedPreviousCertificateFingerprint { get; set; }
		[field: OptionalField]
		public bool RestoreActiveCertificate { get; set; }
	}

	[Serializable]
	public class ServerCertificateIdentifiedActivationRequest
	{
		public Guid HelperIdentity { get; set; }
		public Guid OperationId { get; set; }
		public ServerCertificateActivationRequest Activation { get; set; }
	}

	[Serializable]
	public class ServerCertificateCoordinationAcknowledgement
	{
		public string Operation { get; set; }
		public Guid OperationId { get; set; }

		public void EnsureAcknowledged(string operation, Guid operationId)
		{
			if (operationId == Guid.Empty || OperationId != operationId ||
				!string.Equals(Operation, operation, StringComparison.Ordinal))
				throw new InvalidDataException("The Server did not acknowledge the expected certificate operation.");
		}
	}

	[Serializable]
	public class ServerCertificateIdentifiedAcknowledgement : ServerCertificateCoordinationAcknowledgement
	{
		public Guid HelperIdentity { get; set; }

		public void EnsureAcknowledgedHelper(string operation, Guid operationId, Guid helperIdentity)
		{
			EnsureAcknowledged(operation, operationId);
			if (helperIdentity == Guid.Empty || HelperIdentity != helperIdentity)
				throw new InvalidDataException("The Server did not acknowledge the expected certificate helper identity.");
		}
	}

	[Serializable]
	public class ServerCertificateIdentifiedActivationResult
	{
		public ServerCertificateIdentifiedAcknowledgement Acknowledgement { get; set; }
		public ServerCertificateActivationResult Activation { get; set; }
	}

	[Serializable]
	public class ServerCertificateIdentifiedRollbackResult
	{
		public ServerCertificateIdentifiedAcknowledgement Acknowledgement { get; set; }
		public ServerCertificateRollbackResult Rollback { get; set; }
	}

	[Serializable]
	public class ServerCertificateIdentifiedStatusResult
	{
		public ServerCertificateIdentifiedAcknowledgement Acknowledgement { get; set; }
		public ServerCertificateActivationStatus Status { get; set; }
	}

	[Serializable]
	public class ServerCertificateCoordinatedActivationResult
	{
		public ServerCertificateCoordinationAcknowledgement Acknowledgement { get; set; }
		public ServerCertificateActivationResult Activation { get; set; }
	}

	[Serializable]
	public class ServerCertificateCoordinatedRollbackResult
	{
		public ServerCertificateCoordinationAcknowledgement Acknowledgement { get; set; }
		public ServerCertificateRollbackResult Rollback { get; set; }
	}

	public class ServerCertificateActivationPipeRequest
	{
		public string Operation { get; set; }
		public Guid OperationId { get; set; }
		public Guid HelperIdentity { get; set; }
		public string ServerUrl { get; set; }
		public string ExpectedCertificateFingerprint { get; set; }
		public string ExpectedPreviousCertificateFingerprint { get; set; }
		public bool RestoreActiveCertificate { get; set; }
		public ServerCertificateActivationRequest Activation { get; set; }
	}

	public class ServerCertificateActivationPipeResponse
	{
		public string CertificateFingerprint { get; set; }
		public string PreviousCertificateFingerprint { get; set; }
		public bool CanRollback { get; set; }
		public Guid ActivationOperationId { get; set; }
		public int? RetainedJournalVersion { get; set; }
		public string Error { get; set; }
		public string AcknowledgedOperation { get; set; }
		public Guid AcknowledgedOperationId { get; set; }
		public Guid HelperIdentity { get; set; }

		public void EnsureAcknowledged(string operation, Guid operationId)
		{
			if (!string.Equals(AcknowledgedOperation, operation, StringComparison.Ordinal) ||
				AcknowledgedOperationId != operationId)
				throw new InvalidDataException("The Server certificate helper did not acknowledge the expected coordinated operation.");
		}

		public void EnsureAcknowledgedHelper(string operation, Guid operationId, Guid helperIdentity)
		{
			EnsureAcknowledged(operation, operationId);
			if (helperIdentity == Guid.Empty || HelperIdentity != helperIdentity)
				throw new InvalidDataException("The Server certificate helper did not acknowledge the expected helper identity.");
		}
	}

	public static class ServerCertificatePrivateKeyNames
	{
		private const string Prefix = "FuseCP.ServerCertificate.";

		public static string GetName(Guid keyId)
		{
			if (keyId == Guid.Empty)
				throw new ArgumentException("A Server certificate key identifier is required.", nameof(keyId));

			return Prefix + keyId.ToString("N");
		}
	}

	public static class ServerCertificateActivationClient
	{
		public const string PipeName = "FuseCP.AgentCertificateActivator";
		private const int MaximumMessageBytes = 128 * 1024;
		private const int ConnectionTimeoutMilliseconds = 5000;

		public static ServerCertificateActivationResult Activate(ServerCertificateActivationRequest request)
		{
			ArgumentNullException.ThrowIfNull(request);
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "activate",
				Activation = request
			});
			return new ServerCertificateActivationResult
			{
				CertificateFingerprint = response.CertificateFingerprint,
				PreviousCertificateFingerprint = response.PreviousCertificateFingerprint
			};
		}

		public static ServerCertificateActivationResult ActivateFenced(Guid operationId, ServerCertificateActivationRequest request)
		{
			ValidateOperationId(operationId);
			ArgumentNullException.ThrowIfNull(request);
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "activate-fenced",
				OperationId = operationId,
				Activation = request
			});
			response.EnsureAcknowledged("activate-fenced", operationId);
			return new ServerCertificateActivationResult
			{
				CertificateFingerprint = response.CertificateFingerprint,
				PreviousCertificateFingerprint = response.PreviousCertificateFingerprint
			};
		}

		public static ServerCertificateActivationStatus GetStatus(string serverUrl)
		{
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "status",
				ServerUrl = serverUrl
			});
			return new ServerCertificateActivationStatus
			{
				CurrentCertificateFingerprint = response.CertificateFingerprint,
				PreviousCertificateFingerprint = response.PreviousCertificateFingerprint,
				CanRollback = response.CanRollback
			};
		}

		public static ServerCertificateRollbackResult Rollback(string serverUrl, string expectedCertificateFingerprint)
		{
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "rollback",
				ServerUrl = serverUrl,
				ExpectedCertificateFingerprint = expectedCertificateFingerprint
			});
			return new ServerCertificateRollbackResult
			{
				RestoredCertificateFingerprint = response.PreviousCertificateFingerprint,
				ReplacedCertificateFingerprint = response.CertificateFingerprint
			};
		}

		public static ServerCertificateRollbackResult RollbackFenced(
			Guid operationId, string serverUrl, string expectedCertificateFingerprint)
		{
			ValidateOperationId(operationId);
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "rollback-fenced",
				OperationId = operationId,
				ServerUrl = serverUrl,
				ExpectedCertificateFingerprint = expectedCertificateFingerprint
			});
			response.EnsureAcknowledged("rollback-fenced", operationId);
			return new ServerCertificateRollbackResult
			{
				RestoredCertificateFingerprint = response.PreviousCertificateFingerprint,
				ReplacedCertificateFingerprint = response.CertificateFingerprint
			};
		}

		public static void EnableCoordination(string serverUrl)
		{
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "enable-coordination",
				ServerUrl = serverUrl
			});
			response.EnsureAcknowledged("enable-coordination", Guid.Empty);
		}

		public static void Fence(Guid operationId, string serverUrl)
		{
			ValidateOperationId(operationId);
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "fence",
				OperationId = operationId,
				ServerUrl = serverUrl
			});
			response.EnsureAcknowledged("fence", operationId);
		}

		public static Guid PrepareHelperIdentity(Guid operationId, string serverUrl)
		{
			ValidateOperationId(operationId);
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "prepare-helper-identity",
				OperationId = operationId,
				ServerUrl = serverUrl
			});
			response.EnsureAcknowledged("prepare-helper-identity", operationId);
			if (response.HelperIdentity == Guid.Empty)
				throw new InvalidDataException("The Server certificate helper did not return an identity.");
			return response.HelperIdentity;
		}

		public static void EnableIdentifiedCoordination(Guid helperIdentity, Guid operationId, string serverUrl)
		{
			ValidateIdentifiedOperation(helperIdentity, operationId);
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "enable-coordination-identified",
				HelperIdentity = helperIdentity,
				OperationId = operationId,
				ServerUrl = serverUrl
			});
			response.EnsureAcknowledgedHelper("enable-coordination-identified", operationId, helperIdentity);
		}

		public static ServerCertificateActivationResult ActivateIdentified(
			Guid helperIdentity, Guid operationId, ServerCertificateActivationRequest request)
		{
			ValidateIdentifiedOperation(helperIdentity, operationId);
			ArgumentNullException.ThrowIfNull(request);
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "activate-identified",
				HelperIdentity = helperIdentity,
				OperationId = operationId,
				Activation = request
			});
			response.EnsureAcknowledgedHelper("activate-identified", operationId, helperIdentity);
			return new ServerCertificateActivationResult
			{
				CertificateFingerprint = response.CertificateFingerprint,
				PreviousCertificateFingerprint = response.PreviousCertificateFingerprint
			};
		}

		public static ServerCertificateRollbackResult RollbackIdentified(
			Guid helperIdentity, Guid operationId, string serverUrl, string expectedCertificateFingerprint)
			=> RollbackIdentified(helperIdentity, operationId, serverUrl, expectedCertificateFingerprint, null);

		public static ServerCertificateRollbackResult RollbackIdentified(
			Guid helperIdentity, Guid operationId, string serverUrl,
			string expectedCertificateFingerprint, string expectedPreviousCertificateFingerprint)
			=> RollbackIdentified(helperIdentity, operationId, serverUrl,
				expectedCertificateFingerprint, expectedPreviousCertificateFingerprint, false);

		public static ServerCertificateRollbackResult RollbackIdentified(
			Guid helperIdentity, Guid operationId, string serverUrl,
			string expectedCertificateFingerprint, string expectedPreviousCertificateFingerprint,
			bool restoreActiveCertificate)
		{
			ValidateIdentifiedOperation(helperIdentity, operationId);
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "rollback-identified",
				HelperIdentity = helperIdentity,
				OperationId = operationId,
				ServerUrl = serverUrl,
				ExpectedCertificateFingerprint = expectedCertificateFingerprint,
				ExpectedPreviousCertificateFingerprint = expectedPreviousCertificateFingerprint,
				RestoreActiveCertificate = restoreActiveCertificate
			});
			response.EnsureAcknowledgedHelper("rollback-identified", operationId, helperIdentity);
			return new ServerCertificateRollbackResult
			{
				RestoredCertificateFingerprint = response.PreviousCertificateFingerprint,
				ReplacedCertificateFingerprint = response.CertificateFingerprint
			};
		}

		public static void FenceIdentified(Guid helperIdentity, Guid operationId, string serverUrl)
		{
			ValidateIdentifiedOperation(helperIdentity, operationId);
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "fence-identified",
				HelperIdentity = helperIdentity,
				OperationId = operationId,
				ServerUrl = serverUrl
			});
			response.EnsureAcknowledgedHelper("fence-identified", operationId, helperIdentity);
		}

		public static ServerCertificateActivationStatus GetIdentifiedStatus(
			Guid helperIdentity, Guid operationId, string serverUrl)
		{
			ValidateIdentifiedOperation(helperIdentity, operationId);
			ServerCertificateActivationPipeResponse response = Send(new ServerCertificateActivationPipeRequest
			{
				Operation = "status-identified",
				HelperIdentity = helperIdentity,
				OperationId = operationId,
				ServerUrl = serverUrl
			});
			response.EnsureAcknowledgedHelper("status-identified", operationId, helperIdentity);
			return new ServerCertificateActivationStatus
			{
				CurrentCertificateFingerprint = response.CertificateFingerprint,
				PreviousCertificateFingerprint = response.PreviousCertificateFingerprint,
				CanRollback = response.CanRollback,
				ActivationOperationId = response.ActivationOperationId,
				RetainedJournalVersion = response.RetainedJournalVersion
			};
		}

		private static void ValidateIdentifiedOperation(Guid helperIdentity, Guid operationId)
		{
			if (helperIdentity == Guid.Empty)
				throw new ArgumentException("A Server certificate helper identity is required.", nameof(helperIdentity));
			ValidateOperationId(operationId);
		}

		private static void ValidateOperationId(Guid operationId)
		{
			if (operationId == Guid.Empty)
				throw new ArgumentException("A certificate operation identifier is required.", nameof(operationId));
		}

		private static ServerCertificateActivationPipeResponse Send(ServerCertificateActivationPipeRequest request)
		{
			byte[] message = JsonSerializer.SerializeToUtf8Bytes(request);
			if (OperatingSystem.IsLinux())
				return SendLinux(request, message);
			if (!OperatingSystem.IsWindows())
				throw new PlatformNotSupportedException("Server certificate activation is available only on Windows and Linux.");

			using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None);
			pipe.Connect(ConnectionTimeoutMilliseconds);
			WriteMessage(pipe, message);
			ServerCertificateActivationPipeResponse response = JsonSerializer.Deserialize<ServerCertificateActivationPipeResponse>(ReadMessage(pipe))
				?? throw new InvalidDataException("The Server certificate activation helper returned an empty response.");
			if (!string.IsNullOrEmpty(response.Error))
				throw new CryptographicException(response.Error);

			return response;
		}

		[System.Runtime.Versioning.SupportedOSPlatform("linux")]
		private static ServerCertificateActivationPipeResponse SendLinux(ServerCertificateActivationPipeRequest request, byte[] message)
		{
			if (request.Operation != "prepare-helper-identity" &&
				request.Operation != "enable-coordination-identified" &&
				request.Operation != "activate-identified" &&
				request.Operation != "rollback-identified" &&
				request.Operation != "fence-identified" &&
				request.Operation != "status-identified")
				throw new NotSupportedException("Linux Server certificate activation requires identified coordination.");

			using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
			// Transitional: prefer the renamed socket; fall back to the pre-rename
			// socket path when only an older activator helper is present.
			var endpointPath = System.IO.File.Exists(LinuxServerCertificateActivationSocket.Path)
				? LinuxServerCertificateActivationSocket.Path
				: System.IO.File.Exists(LinuxServerCertificateActivationSocket.LegacyPath)
					? LinuxServerCertificateActivationSocket.LegacyPath
					: LinuxServerCertificateActivationSocket.Path;
			socket.ConnectAsync(new UnixDomainSocketEndPoint(endpointPath), System.Threading.CancellationToken.None)
				.AsTask().WaitAsync(TimeSpan.FromMilliseconds(ConnectionTimeoutMilliseconds)).GetAwaiter().GetResult();
			LinuxServerCertificateActivationSocket.RequireRootPeer(socket);
			using var stream = new NetworkStream(socket, ownsSocket: false)
			{
				ReadTimeout = 90000,
				WriteTimeout = ConnectionTimeoutMilliseconds
			};
			WriteMessage(stream, message);
			ServerCertificateActivationPipeResponse response = JsonSerializer.Deserialize<ServerCertificateActivationPipeResponse>(ReadMessage(stream))
				?? throw new InvalidDataException("The Server certificate activation helper returned an empty response.");
			if (!string.IsNullOrEmpty(response.Error))
				throw new CryptographicException(response.Error);
			return response;
		}

		private static void WriteMessage(Stream stream, byte[] message)
		{
			if (message.Length == 0 || message.Length > MaximumMessageBytes)
				throw new InvalidDataException("The Server certificate activation message is outside the permitted size.");

			Span<byte> header = stackalloc byte[sizeof(int)];
			BinaryPrimitives.WriteInt32LittleEndian(header, message.Length);
			stream.Write(header);
			stream.Write(message);
			stream.Flush();
		}

		private static byte[] ReadMessage(Stream stream)
		{
			Span<byte> header = stackalloc byte[sizeof(int)];
			ReadExactly(stream, header);
			int length = BinaryPrimitives.ReadInt32LittleEndian(header);
			if (length <= 0 || length > MaximumMessageBytes)
				throw new InvalidDataException("The Server certificate activation response is outside the permitted size.");

			byte[] message = new byte[length];
			ReadExactly(stream, message);
			return message;
		}

		private static void ReadExactly(Stream stream, Span<byte> buffer)
		{
			while (!buffer.IsEmpty)
			{
				int bytesRead = stream.Read(buffer);
				if (bytesRead == 0)
					throw new EndOfStreamException("The Server certificate activation connection ended before the full message was received.");

				buffer = buffer[bytesRead..];
			}
		}

	}
}
