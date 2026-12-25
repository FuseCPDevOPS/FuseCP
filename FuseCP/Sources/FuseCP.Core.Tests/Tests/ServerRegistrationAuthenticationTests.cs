// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using FuseCP.Core;
using FuseCP.Providers;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ServerEntity = FuseCP.Core.Data.Entities.Server;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerRegistrationAuthenticationTests
	{
		[TestMethod]
		[DoNotParallelize]
		[DataRow(true, true)]
		[DataRow(false, true)]
		[DataRow(false, false)]
		public void RegistrationChecksCredentialsBeforeCreatingARecord(bool hmac, bool sha256)
		{
			using var cancellation = new CancellationTokenSource();
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var server = new AuthenticationServer(listener, cancellation, hmac, sha256);
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-Registration-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			try
			{
				using (var database = new DataProvider(connectionString))
					database.Database.EnsureCreated();
				new SecurityContext().SetThreadPrincipal(new UserInfo
				{
					UserId = 7, Role = UserRole.Administrator, Status = UserStatus.Active
				});
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);
				var info = new ServerInfo { ServerName = "negative test", ServerUrl = server.Url, Password = "incorrect" };

				Assert.AreEqual(BusinessErrorCodes.ERROR_ADD_SERVER_WRONG_PASSWORD, controller.AddServer(info, false));
				Assert.AreEqual(0, root.Database.Set<ServerEntity>().Count());
				Assert.AreEqual(1, server.AuthenticatedRequests);

				Assert.AreEqual(0, controller.CheckServerAvailable(server.Url, AuthenticationServer.Password));
				Assert.AreEqual(2, server.AuthenticatedRequests);
				Assert.AreEqual(BusinessErrorCodes.ERROR_ADD_SERVER_WRONG_PASSWORD,
					controller.CheckServerAvailable(server.Url, string.Empty));
				Assert.AreEqual(2, server.AuthenticatedRequests);
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		[TestMethod]
		[DoNotParallelize]
		public void RegistrationFailsClosedWhenServerReportsNoAuthenticationMode()
		{
			using var cancellation = new CancellationTokenSource();
			using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
			using var server = new AuthenticationServer(listener, cancellation, false, true, reportUnsupported: true);
			string path = Path.Join(Path.GetTempPath(), $"FuseCP-Registration-{Guid.NewGuid():N}.sqlite");
			string connectionString = $"DbType=Sqlite;Data Source={path};Pooling=False";
			IPrincipal previousPrincipal = Thread.CurrentPrincipal;
			try
			{
				using (var database = new DataProvider(connectionString))
					database.Database.EnsureCreated();
				new SecurityContext().SetThreadPrincipal(new UserInfo
				{
					UserId = 7, Role = UserRole.Administrator, Status = UserStatus.Active
				});
				using var root = new ControllerBase(new DataProvider(connectionString));
				using var controller = new ServerController(root);
				var info = new ServerInfo { ServerName = "unsupported", ServerUrl = server.Url, Password = "test" };

				Assert.ThrowsExactly<InvalidOperationException>(() => controller.AddServer(info, false));
				Assert.AreEqual(0, server.AuthenticatedRequests);
				Assert.AreEqual(0, root.Database.Set<ServerEntity>().Count());
			}
			finally
			{
				Thread.CurrentPrincipal = previousPrincipal;
				File.Delete(path);
			}
		}

		private sealed class AuthenticationServer : IDisposable
		{
			public const string Password = "registration-test-password";
			private readonly TcpListener listener;
			private readonly CancellationTokenSource cancellation;
			private readonly Task loop;
			private readonly bool hmac;
			private readonly bool sha256;
			private readonly bool reportUnsupported;
			private int authenticatedRequests;

			public AuthenticationServer(TcpListener listener, CancellationTokenSource cancellation, bool hmac, bool sha256, bool reportUnsupported = false)
			{
				this.listener = listener;
				this.cancellation = cancellation;
				this.hmac = hmac;
				this.sha256 = sha256;
				this.reportUnsupported = reportUnsupported;
				listener.Start();
				Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/basic";
				loop = RunAsync();
			}

			public string Url { get; }
			public int AuthenticatedRequests => Volatile.Read(ref authenticatedRequests);

			private async Task RunAsync()
			{
				CancellationToken shutdown = cancellation.Token;
				while (!shutdown.IsCancellationRequested)
				{
					TcpClient client;
					try
					{
						client = await listener.AcceptTcpClientAsync(shutdown);
					}
					catch (OperationCanceledException exception) when (
						shutdown.IsCancellationRequested && exception.CancellationToken == shutdown)
					{
						return;
					}

					using (client)
					{
						using NetworkStream stream = client.GetStream();
						string request = await ReadRequest(stream);
						string action = Header(request, "SOAPAction").Trim('"');
						string operation = action.Substring(action.LastIndexOf('/') + 1);
						if (operation == "Touch")
							await WriteResponse<string>(stream, operation, "http://tempuri.org/", null);
						else if (operation == "GetServerAuthenticationInfo")
							await WriteResponse(stream, operation, "http://tempuri.org/", new ServerAuthenticationInfo
							{
								SupportsHmacAuthentication = hmac,
								SupportsLegacyPasswordAuthentication = !hmac && !reportUnsupported,
								PasswordIsSha256 = sha256
							});
						else if (operation == "GetServiceItemsDiskSpace")
						{
							Interlocked.Increment(ref authenticatedRequests);
							if (HasValidCredentials(request, action))
								await WriteResponse(stream, operation, "http://smbsaas/fusecp/server/",
									Array.Empty<ServiceProviderItemDiskSpace>());
							else
								await WriteFault(stream, hmac ? "Invalid server request authentication" : "Invalid server password");
						}
						else
							throw new InvalidOperationException($"Unexpected Server operation: {operation}");
					}
				}
			}

			private bool HasValidCredentials(string request, string action)
			{
				string secret = sha256 ? Cryptor.SHA256(Password) : Cryptor.SHA1(Password);
				if (!hmac)
				{
					string xml = request.Substring(request.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4);
					XDocument body = XDocument.Parse(xml);
					return body.Descendants().Any(element => element.Name.LocalName == "Password" && element.Value == secret);
				}
				string resource = request.Split("\r\n")[0].Split(' ')[1];
				string expected = ServerRequestAuthentication.ComputeSignature(secret, action, resource,
					Header(request, ServerRequestAuthentication.TimestampHeaderName),
					Header(request, ServerRequestAuthentication.NonceHeaderName),
					Header(request, ServerRequestAuthentication.KeyIdHeaderName), string.Empty);
				return ServerRequestAuthentication.FixedTimeEquals(expected,
					Header(request, ServerRequestAuthentication.SignatureHeaderName));
			}

			private static async Task<string> ReadRequest(NetworkStream stream)
			{
				using var data = new MemoryStream();
				byte[] buffer = new byte[4096];
				int headerEnd = -1;
				int length = -1;
				while (true)
				{
					int count = await stream.ReadAsync(buffer);
					if (count == 0)
						throw new EndOfStreamException("Incomplete Server request.");
					data.Write(buffer, 0, count);
					string text = Encoding.UTF8.GetString(data.ToArray());
					if (headerEnd < 0 && (headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal)) >= 0)
						length = int.Parse(Header(text, "Content-Length"));
					if (headerEnd >= 0 && data.Length >= headerEnd + 4 + length)
						return text;
				}
			}

			private static string Header(string request, string name) =>
				request.Split("\r\n").First(line => line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))
					.Substring(name.Length + 1).Trim();

			private static async Task WriteResponse<T>(NetworkStream stream, string operation, string ns, T value)
			{
				using var text = new StringWriter();
				using (XmlWriter writer = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true }))
				{
					writer.WriteStartElement("s", "Envelope", "http://schemas.xmlsoap.org/soap/envelope/");
					writer.WriteStartElement("s", "Body", "http://schemas.xmlsoap.org/soap/envelope/");
					writer.WriteStartElement(operation + "Response", ns);
					if (value != null)
						new DataContractSerializer(typeof(T), operation + "Result", ns).WriteObject(writer, value);
					writer.WriteEndElement();
					writer.WriteEndElement();
					writer.WriteEndElement();
				}
				await WriteHttp(stream, "200 OK", text.ToString());
			}

			private static Task WriteFault(NetworkStream stream, string message) =>
				WriteHttp(stream, "500 Internal Server Error",
					$"<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><s:Fault><faultcode>s:Client</faultcode><faultstring>{message}</faultstring></s:Fault></s:Body></s:Envelope>");

			private static async Task WriteHttp(NetworkStream stream, string status, string body)
			{
				byte[] data = Encoding.UTF8.GetBytes(body);
				byte[] headers = Encoding.ASCII.GetBytes(
					$"HTTP/1.1 {status}\r\nContent-Type: text/xml; charset=utf-8\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n");
				await stream.WriteAsync(headers);
				await stream.WriteAsync(data);
				await stream.FlushAsync();
			}

			public void Dispose()
			{
				cancellation.Cancel();
				loop.GetAwaiter().GetResult();
			}
		}
	}
}
