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
using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Authentication;
using System.ServiceModel.Channels;
using System.ServiceModel.Description;
using System.ServiceModel.Dispatcher;
using System.Threading;
using System.Threading.Tasks;

namespace FuseCP.Web.Clients
{
	internal sealed class ServerCertificateRevocationBehavior : IEndpointBehavior
	{
		private readonly Func<string, bool> isRevoked;

		public ServerCertificateRevocationBehavior(Func<string, bool> isRevoked)
		{
			this.isRevoked = isRevoked ?? throw new ArgumentNullException(nameof(isRevoked));
		}

		public void AddBindingParameters(ServiceEndpoint endpoint, BindingParameterCollection bindingParameters)
		{
			if (bindingParameters.Find<Func<HttpClientHandler, HttpMessageHandler>>() != null)
				throw new InvalidOperationException("The client already has an HTTP message handler factory.");

			bindingParameters.Add(new Func<HttpClientHandler, HttpMessageHandler>(handler =>
			{
				var observedFingerprints = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
				var existingValidation = handler.ServerCertificateCustomValidationCallback;
				handler.ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) =>
				{
					if (certificate == null ||
						!(existingValidation != null
							? existingValidation(request, certificate, chain, errors)
							: errors == SslPolicyErrors.None))
						return false;

					string fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
					if (isRevoked(fingerprint))
						throw new AuthenticationException("The server TLS certificate has been revoked.");
					observedFingerprints.TryAdd(fingerprint, 0);
					return true;
				};
				return new RevocationCheckingHandler(handler, observedFingerprints, isRevoked);
			}));
		}

		public void ApplyClientBehavior(ServiceEndpoint endpoint, ClientRuntime clientRuntime) { }
		public void ApplyDispatchBehavior(ServiceEndpoint endpoint, EndpointDispatcher endpointDispatcher) { }
		public void Validate(ServiceEndpoint endpoint) { }

		private sealed class RevocationCheckingHandler : DelegatingHandler
		{
			private readonly ConcurrentDictionary<string, byte> observedFingerprints;
			private readonly Func<string, bool> isRevoked;

			public RevocationCheckingHandler(HttpMessageHandler innerHandler,
				ConcurrentDictionary<string, byte> observedFingerprints, Func<string, bool> isRevoked) : base(innerHandler)
			{
				this.observedFingerprints = observedFingerprints;
				this.isRevoked = isRevoked;
			}

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				// A pooled connection does not identify its peer to this handler, so check every peer it has observed.
				foreach (string fingerprint in observedFingerprints.Keys)
					if (isRevoked(fingerprint))
						throw new AuthenticationException("A previously accepted server TLS certificate has been revoked.");

				return base.SendAsync(request, cancellationToken);
			}
		}
	}
}
