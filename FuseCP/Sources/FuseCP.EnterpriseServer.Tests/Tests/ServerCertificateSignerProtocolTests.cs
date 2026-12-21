// Copyright (C) 2026 FuseCP
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using FuseCP.EnterpriseServer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FuseCP.Tests
{
	[TestClass]
	public class ServerCertificateSignerProtocolTests
	{
		private static readonly Assembly CodeAssembly = typeof(LinuxServerCertificateSignerConfiguration).Assembly;

		private static Type ProtocolType => CodeAssembly.GetType(
			"FuseCP.EnterpriseServer.ServerCertificateSignerProtocol", throwOnError: true);

		[TestMethod]
		public void ClassifyRequestDefaultsToSignForLegacyRequests()
		{
			Assert.AreEqual("Sign", ClassifyRequest(
				"{\"ServerUrl\":\"https://server.example.test:9003/\",\"CertificateSigningRequest\":\"AQID\",\"DiscoveredAddresses\":[\"192.0.2.42\"]}"));
			Assert.AreEqual("Sign", ClassifyRequest("{}"));
			Assert.AreEqual("Sign", ClassifyRequest("{\"operation\":\"\"}"));
			Assert.AreEqual("Sign", ClassifyRequest("{\"operation\":\"sign\"}"));
			Assert.AreEqual("Sign", ClassifyRequest("{\"Operation\":\"SIGN\"}"));
		}

		[TestMethod]
		public void ClassifyRequestDefaultsToSignForMalformedOrNonObjectPayloads()
		{
			Assert.AreEqual("Sign", ClassifyRequest("not-json"));
			Assert.AreEqual("Sign", ClassifyRequest("[1,2]"));
			Assert.AreEqual("Sign", ClassifyRequest("\"sign\""));
		}

		[TestMethod]
		public void ClassifyRequestRecognizesGetAuthorityInfoCaseInsensitively()
		{
			Assert.AreEqual("GetAuthorityInfo", ClassifyRequest("{\"operation\":\"GetAuthorityInfo\"}"));
			Assert.AreEqual("GetAuthorityInfo", ClassifyRequest("{\"Operation\":\"getauthorityinfo\"}"));
			Assert.AreEqual("GetAuthorityInfo", ClassifyRequest("{\"OPERATION\":\"GetAuthorityInfo\"}"));
		}

		[TestMethod]
		public void ClassifyRequestRejectsUnknownOperations()
		{
			Assert.AreEqual("Unsupported", ClassifyRequest("{\"operation\":\"RevokeEverything\"}"));
			Assert.AreEqual("Unsupported", ClassifyRequest("{\"operation\":42}"));
			Assert.AreEqual("Unsupported", ClassifyRequest("{\"operation\":null}"));
		}

		[TestMethod]
		public void AuthorityInfoRequestSerializesTheExplicitOperationLiteral()
		{
			Type requestType = CodeAssembly.GetType(
				"FuseCP.EnterpriseServer.ServerCertificateAuthorityInfoRequest", throwOnError: true);
			object request = Activator.CreateInstance(requestType, nonPublic: true);
			byte[] message = JsonSerializer.SerializeToUtf8Bytes(request);

			Assert.AreEqual("GetAuthorityInfo", ClassifyRequest(message));
			using JsonDocument document = JsonDocument.Parse(message);
			Assert.AreEqual("GetAuthorityInfo", document.RootElement.GetProperty("Operation").GetString());
		}

		[TestMethod]
		public void SignRequestWireFormatRemainsUnchanged()
		{
			Type requestType = CodeAssembly.GetType(
				"FuseCP.EnterpriseServer.ServerCertificateSignRequest", throwOnError: true);
			string[] properties = requestType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
				.Select(property => property.Name)
				.OrderBy(name => name, StringComparer.Ordinal)
				.ToArray();
			CollectionAssert.AreEqual(
				new[] { "CertificateSigningRequest", "DiscoveredAddresses", "ServerUrl" }, properties);
		}

		[TestMethod]
		public void ValidateAuthorityInfoResponseAcceptsTheMatchingCaCertificate()
		{
			using X509Certificate2 authority = CreateCertificateAuthority(ca: true);
			object response = CreateAuthorityInfoResponse(authority.RawData, authority.Thumbprint);

			ValidateAuthorityInfoResponse(response, authority.Thumbprint.ToLowerInvariant());
		}

		[TestMethod]
		public void ValidateAuthorityInfoResponseRejectsThumbprintMismatches()
		{
			using X509Certificate2 authority = CreateCertificateAuthority(ca: true);
			string wrongThumbprint = new string('A', 40);

			Assert.ThrowsExactly<CryptographicException>(() =>
				ValidateAuthorityInfoResponse(
					CreateAuthorityInfoResponse(authority.RawData, authority.Thumbprint), wrongThumbprint));
			Assert.ThrowsExactly<CryptographicException>(() =>
				ValidateAuthorityInfoResponse(
					CreateAuthorityInfoResponse(authority.RawData, wrongThumbprint), authority.Thumbprint));
		}

		[TestMethod]
		public void ValidateAuthorityInfoResponseRejectsNonCaCertificates()
		{
			using X509Certificate2 leaf = CreateCertificateAuthority(ca: false);

			Assert.ThrowsExactly<CryptographicException>(() =>
				ValidateAuthorityInfoResponse(
					CreateAuthorityInfoResponse(leaf.RawData, leaf.Thumbprint), leaf.Thumbprint));
		}

		[TestMethod]
		public void ValidateAuthorityInfoResponseRejectsIncompleteResponses()
		{
			using X509Certificate2 authority = CreateCertificateAuthority(ca: true);

			Assert.ThrowsExactly<InvalidDataException>(() =>
				ValidateAuthorityInfoResponse(
					CreateAuthorityInfoResponse(null, authority.Thumbprint), authority.Thumbprint));
			Assert.ThrowsExactly<InvalidDataException>(() =>
				ValidateAuthorityInfoResponse(
					CreateAuthorityInfoResponse(Array.Empty<byte>(), authority.Thumbprint), authority.Thumbprint));
			Assert.ThrowsExactly<InvalidDataException>(() =>
				ValidateAuthorityInfoResponse(
					CreateAuthorityInfoResponse(authority.RawData, " "), authority.Thumbprint));
		}

		private static string ClassifyRequest(string json)
		{
			return ClassifyRequest(Encoding.UTF8.GetBytes(json));
		}

		private static string ClassifyRequest(byte[] message)
		{
			MethodInfo classify = ProtocolType.GetMethod(
				"ClassifyRequest", BindingFlags.Static | BindingFlags.NonPublic);
			object kind = classify.Invoke(null, new object[] { message });
			return kind.ToString();
		}

		private static object CreateAuthorityInfoResponse(byte[] certificate, string thumbprint)
		{
			Type responseType = CodeAssembly.GetType(
				"FuseCP.EnterpriseServer.ServerCertificateAuthorityInfoResponse", throwOnError: true);
			object response = Activator.CreateInstance(responseType, nonPublic: true);
			responseType.GetProperty("AuthorityCertificate").SetValue(response, certificate);
			responseType.GetProperty("AuthorityThumbprint").SetValue(response, thumbprint);
			return response;
		}

		private static void ValidateAuthorityInfoResponse(object response, string expectedAuthorityThumbprint)
		{
			MethodInfo validate = ProtocolType.GetMethod(
				"ValidateAuthorityInfoResponse", BindingFlags.Static | BindingFlags.NonPublic);
			try
			{
				validate.Invoke(null, new object[] { response, expectedAuthorityThumbprint });
			}
			catch (TargetInvocationException exception) when (exception.InnerException != null)
			{
				ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
			}
		}

		private static X509Certificate2 CreateCertificateAuthority(bool ca)
		{
			using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
			var request = new CertificateRequest("CN=FuseCP Test CA", key, HashAlgorithmName.SHA256);
			request.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
			if (ca)
			{
				request.CertificateExtensions.Add(new X509KeyUsageExtension(
					X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
			}
			request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
			return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
		}
	}
}