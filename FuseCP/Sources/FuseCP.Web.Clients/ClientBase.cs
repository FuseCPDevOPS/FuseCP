// Copyright (C) 2025 FuseCP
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
using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using System.ServiceModel;
using System.ServiceModel.Channels;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Reflection;
using System.CodeDom;
using System.ServiceModel.Description;
using System.Net;
using System.Diagnostics;
using System.IO;
using Renci.SshNet;
using FuseCP.Providers.OS;
using FuseCP.Providers;
using System.Net.Sockets;

#if !NETFRAMEWORK && gRPC
using Grpc.Core;
using Grpc.Core.Interceptors;
using ProtoBuf.Grpc.Client;
using Grpc.Net.Client;
#endif

namespace FuseCP.Web.Clients
{

	public enum Protocols { BasicHttp, NetHttp, WSHttp, BasicHttps, NetHttps, WSHttps, NetTcp, NetTcpSsl, NetPipe, NetPipeSsl, RESTHttp, RESTHttps, gRPC, gRPCSsl, gRPCWeb, gRPCWebSsl, Assembly, Ssh }

	public class UserNamePasswordCredentials
	{
		public string UserName { get; set; }
		public string Password { get; set; }
	}

	public class ClientBase : IDisposable
	{
		public const long MaximumMessageSize = 10 * 1024 * 1024; // 10 MB
		public const bool UseMessageSecurityOverHttp = true;
		public static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(120);
		public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(120);
		public static bool TrustAllCertificates = false;

		Protocols protocol = Protocols.NetHttp;
		public Protocols Protocol
		{
			get => protocol;
			set
			{
				if (value != protocol)
				{
					_url = _url
						.Strip("basic")
						.Strip("net")
						.Strip("ws")
						.Strip("gprc")
						.Strip("gprc/web")
						.Strip("ssl")
						.Strip("tcp")
						.Strip("tcp/ssl")
						.Strip("pipe")
						.Strip("pipe/ssl");

					SetProtocol(_url, ref value);

					_url.AssertScheme(value);

					if (value == Protocols.NetTcp && IsEncrypted && !IsLocal) value = Protocols.NetTcpSsl;

					if (value == Protocols.BasicHttp) _url = _url.SetApi("basic");
					else if (value == Protocols.BasicHttps) _url = _url.SetApi("basic");
					else if (value == Protocols.NetHttp) _url = _url.SetApi("net");
					else if (value == Protocols.NetHttps) _url = _url.SetApi("net");
					else if (value == Protocols.WSHttp) _url = _url.SetApi("ws");
					else if (value == Protocols.WSHttps) _url = _url.SetApi("ws");
					else if (value == Protocols.NetTcp) _url = _url.SetApi("tcp");
					else if (value == Protocols.NetTcpSsl) _url = _url.SetApi("tcp/ssl");
					else if (value == Protocols.gRPC) _url = _url.SetApi("grpc");
					else if (value == Protocols.gRPCSsl) _url = _url.SetApi("grpc");
					else if (value == Protocols.gRPCWeb) _url = _url.SetApi("grpc/web");
					else if (value == Protocols.gRPCWebSsl) _url = _url.SetApi("grpc/web");
					else if (value == Protocols.NetPipe) _url = _url.SetApi("pipe");
					else if (value == Protocols.NetPipeSsl) _url = _url.SetApi("pipe/ssl");
					else if (value == Protocols.Assembly) _url = _url.SetScheme("assembly");
					else if (value == Protocols.Ssh) _url = _url.SetScheme("ssh");
				}
				protocol = value;
			}
		}

		public void SetProtocol(string local_url, ref Protocols local_protocol)
		{
			if (local_url.StartsWith("https://"))
			{
				switch (local_protocol)
				{
					case Protocols.BasicHttp: local_protocol = Protocols.BasicHttps; break;
					case Protocols.NetHttp: local_protocol = Protocols.NetHttps; break;
					case Protocols.WSHttp: local_protocol = Protocols.WSHttps; break;
					case Protocols.gRPC: local_protocol = Protocols.gRPCSsl; break;
					case Protocols.gRPCWeb: local_protocol = Protocols.gRPCWebSsl; break;
					default: break;
				}
			}
			else if (local_url.StartsWith("http://"))
			{
				switch (local_protocol)
				{
					case Protocols.BasicHttps: local_protocol = Protocols.BasicHttp; break;
					case Protocols.NetHttps: local_protocol = Protocols.NetHttp; break;
					case Protocols.WSHttps: local_protocol = Protocols.WSHttp; break;
					case Protocols.gRPCSsl: local_protocol = Protocols.gRPC; break;
					case Protocols.gRPCWebSsl: local_protocol = Protocols.gRPCWeb; break;
					default: break;
				}
			}
			else if (local_url.StartsWith("ssh://"))
			{
				switch (local_protocol)
				{
					case Protocols.BasicHttps: local_protocol = Protocols.BasicHttp; break;
					case Protocols.NetHttps: local_protocol = Protocols.NetHttp; break;
					case Protocols.WSHttps: local_protocol = Protocols.WSHttp; break;
					case Protocols.gRPCSsl: local_protocol = Protocols.gRPC; break;
					case Protocols.gRPCWebSsl: local_protocol = Protocols.gRPCWeb; break;
					case Protocols.NetTcpSsl: local_protocol = Protocols.NetTcp; break;
					default: break;
				}
			}
		}
		public UserNamePasswordCredentials Credentials { get; set; } = new UserNamePasswordCredentials();

		/// <summary>
		/// Optional SHA-256 fingerprint of the remote server's TLS certificate. When set, the client
		/// trusts exactly the matching certificate instead of the machine trust store and fails closed
		/// on any mismatch. Requires an https URL.
		/// </summary>
		public string ServerCertificateFingerprint { get; set; }

		/// <summary>
		/// Additional exact SHA-256 certificate fingerprints accepted during a controlled pin transition.
		/// </summary>
		public string[] ServerCertificateFingerprints { get; set; } = Array.Empty<string>();

		private Func<string, bool> serverCertificateRevocationCheck;
		protected bool transportInitialized;

		/// <summary>Checks whether the remote TLS certificate's SHA-256 fingerprint is revoked.</summary>
		public Func<string, bool> ServerCertificateRevocationCheck
		{
			get => serverCertificateRevocationCheck;
			set
			{
				if (transportInitialized)
					throw new InvalidOperationException("Certificate revocation checks must be configured before opening a client.");
				serverCertificateRevocationCheck = value;
			}
		}

		/// <summary>
		/// Normalizes a SHA-256 certificate fingerprint to 64 uppercase hexadecimal digits.
		/// Returns null for empty input; throws <see cref="ArgumentException"/> for malformed input.
		/// </summary>
		public static string NormalizeCertificateFingerprint(string fingerprint)
		{
			if (string.IsNullOrWhiteSpace(fingerprint)) return null;
			var hex = Regex.Replace(fingerprint, @"[\s:\-]", "");
			if (!Regex.IsMatch(hex, "^[0-9A-Fa-f]{64}$"))
				throw new ArgumentException(
					"The server certificate fingerprint must be the certificate's SHA-256 hash: " +
					"64 hexadecimal digits, optionally separated by colons, dashes or spaces.");
			return hex.ToUpperInvariant();
		}

		public static bool IsHttpsUrl(string url)
		{
			return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
				string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
		}

		public static bool MatchesCertificateFingerprint(System.Security.Cryptography.X509Certificates.X509Certificate2 certificate, string fingerprint)
		{
			var normalized = NormalizeCertificateFingerprint(fingerprint);
			if (certificate == null || normalized == null) return false;
			var actual = certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
			return string.Equals(actual, normalized, StringComparison.OrdinalIgnoreCase);
		}

		public static string[] NormalizeCertificateFingerprints(IEnumerable<string> fingerprints)
		{
			return fingerprints?
				.Select(NormalizeCertificateFingerprint)
				.Where(fingerprint => fingerprint != null)
				.Distinct(StringComparer.Ordinal)
				.ToArray()
				?? Array.Empty<string>();
		}

		public object SoapHeader { get; set; } = null;

		public V Header<V>() => (V)SoapHeader;
		public TimeSpan? Timeout { get; set; } = null;

		protected string _url = null;
		public string Url
		{
			get { return _url; }
			set
			{
				_url = value;
				if (string.IsNullOrEmpty(_url)) throw new ArgumentNullException("Url must not be null or empty.");

				if (_url.StartsWith("http://"))
				{
					if (_url.HasApi("basic")) protocol = Protocols.BasicHttp;
					else if (_url.HasApi("net")) protocol = Protocols.NetHttp;
					else if (_url.HasApi("ws")) protocol = Protocols.WSHttp;
					else if (_url.HasApi("grpc")) protocol = Protocols.gRPC;
					else if (_url.HasApi("grpc/web")) protocol = Protocols.gRPCWeb;
					else protocol = Protocols.BasicHttp;
				
					/* if (IsEncrypted && !IsLocal &&
						!(protocol == Protocols.WSHttp && UseMessageSecurityOverHttp)) throw new NotSupportedException("This protocol is not secure over this connection."); */
				}
				else if (_url.StartsWith("https://"))
				{
					if (_url.HasApi("basic")) protocol = Protocols.BasicHttps;
					else if (_url.HasApi("net")) protocol = Protocols.NetHttps;
					else if (_url.HasApi("ws")) protocol = Protocols.WSHttps;
					else if (_url.HasApi("grpc")) protocol = Protocols.gRPCSsl;
					else if (_url.HasApi("grpc/web")) protocol = Protocols.gRPCWebSsl;
					else protocol = Protocols.BasicHttps;
				}
				else if (_url.StartsWith("net.tcp://"))
				{
					if (_url.HasApi("tcp/ssl")) protocol = Protocols.NetTcpSsl;
					else if (_url.HasApi("tcp"))
					{
						if (IsEncrypted && !IsLocal) throw new NotSupportedException("This protocol is not secure over this connection.");
						else protocol = Protocols.NetTcp;
					}
					else if (_url.HasApi("ssl"))
					{
						protocol = Protocols.NetTcpSsl;
						_url = _url.SetApi("tcp/ssl");
					}
					else
					{
						if (IsEncrypted && !IsLocal) throw new NotSupportedException("This protocol is not secure over this connection.");
						protocol = Protocols.NetTcp;
						_url = _url.SetApi("tcp");
					}
				}
				//#if NETFRAMEWORK
				else if (_url.StartsWith("net.pipe://"))
				{
					if (_url.HasApi("pipe/ssl")) protocol = Protocols.NetPipeSsl;
					else if (_url.HasApi("pipe"))
					{
						if (IsEncrypted && !IsLocal) throw new NotSupportedException("This protocol is not secure over this connection.");
						else protocol = Protocols.NetPipe;
					}
					else throw new NotSupportedException("net.pipe url must include pipe api");
				}
				//#endif
				else if (_url.StartsWith("assembly://")) Protocol = Protocols.Assembly;
				else if (_url.StartsWith("ssh://"))
				{
					if (_url.HasApi("basic")) protocol = Protocols.BasicHttp;
					else if (_url.HasApi("net")) protocol = Protocols.NetHttp;
					else if (_url.HasApi("ws")) protocol = Protocols.WSHttp;
					else if (_url.HasApi("grpc")) protocol = Protocols.gRPC;
					else if (_url.HasApi("grpc/web")) protocol = Protocols.gRPCWeb;
					else if (_url.HasApi("tcp")) protocol = Protocols.NetTcp;
					else if (_url.HasApi("tcp/ssl")) protocol = Protocols.NetTcpSsl;
					else protocol = Protocols.BasicHttp;

				}
				else throw new NotSupportedException("illegal protocol");
			}
		}

		public Protocols ToHttp(Protocols local_protocol)
		{
			switch (local_protocol)
			{
				case Protocols.WSHttps: return Protocols.WSHttp;
				case Protocols.NetHttps: return Protocols.NetHttp;
				case Protocols.BasicHttps: return Protocols.BasicHttp;
				case Protocols.RESTHttps: return Protocols.RESTHttp;
				case Protocols.gRPCWebSsl: return Protocols.gRPCWeb;
				default: return local_protocol;
			}
		}
		public Protocols ToHttp() => Protocol = ToHttp(Protocol);

		public Protocols ToHttps(Protocols local_protocol)
		{
			switch (local_protocol)
			{
				case Protocols.BasicHttp: return Protocols.BasicHttps;
				case Protocols.NetHttp: return Protocols.NetHttps;
				case Protocols.WSHttp: return Protocols.WSHttps;
				case Protocols.RESTHttp: return Protocols.RESTHttps;
				case Protocols.gRPCWeb: return Protocols.gRPCWebSsl;
				default: return local_protocol;
			}
		}
		public Protocols ToHttps() => Protocol = ToHttps(Protocol);

		public bool IsWCF => Protocol < Protocols.gRPC;
		public bool IsGRPC => Protocol >= Protocols.gRPC && Protocol < Protocols.Assembly;
		public bool IsAssembly => Protocol == Protocols.Assembly;
		public bool IsSsl => Protocol == Protocols.BasicHttps || Protocol == Protocols.WSHttps || Protocol == Protocols.NetHttps || Protocol == Protocols.NetTcpSsl || Protocol == Protocols.NetPipeSsl ||
			Protocol == Protocols.gRPCSsl || Protocol == Protocols.gRPCWebSsl;

		public bool IsSsh => Protocol == Protocols.Ssh;
		public bool IsSecureProtocol => IsSsl || IsSsh ||
			Protocol == Protocols.WSHttp && IsEncrypted;

		public bool IsHttp => Protocol <= Protocols.WSHttp;
		public bool IsHttps => Protocol >= Protocols.BasicHttps && Protocol <= Protocols.WSHttps;

		public Type ServiceInterface => this.GetType().GetInterfaces()
					.FirstOrDefault(i => i.GetCustomAttribute<ServiceContractAttribute>() != null);
		public HasPolicyAttribute Policy => ServiceInterface?.GetCustomAttribute<HasPolicyAttribute>();
		public bool IsEncrypted => Policy != null;

		public bool IsLocal
		{
			get
			{
				if (IsSsh) return true;
				var host = new Uri(_url).Host;
				return _url.StartsWith("pipe://", StringComparison.OrdinalIgnoreCase) || DnsService.IsHostLAN(host);
			}
		}

		public bool IsDefaultApi => !Regex.IsMatch(_url, "(?:basic|net|ws|grpc|grpc/ssl|tcp|tcp/ssl|pipe|pipe/ssl)(?:/[A-Za-z0-9_�]+)?/?(?:\\?|$)");

		public bool IsAuthenticated
		{
			get
			{
				var serviceInterface = this.GetType().GetInterfaces()
					.FirstOrDefault(i => i.GetCustomAttribute<ServiceContractAttribute>() != null);
				var policy = serviceInterface?.GetCustomAttribute<HasPolicyAttribute>()?.Policy;
				return policy != null && policy != HasPolicyAttribute.Encrypted;
			}
		}
		public bool HasSoapHeaders => ServiceInterface?.GetCustomAttribute<FuseCP.Providers.SoapHeaderAttribute>() != null;

		public bool CheckSoapHeader(string methodName)
		{
			var service = ServiceInterface;
			var method = service.GetMethod(methodName);
			if (method == null) throw new ArgumentException($"Method {this.GetType().Name}.{methodName} not found");
            var soapAttr = method.GetCustomAttribute<FuseCP.Providers.SoapHeaderAttribute>();
			if (soapAttr != null && SoapHeader == null) throw new Exception($"Must assign a SoapHeader for calling method {this.GetType().Name}.{methodName}");
			return soapAttr != null;
		}

		public static void StartAllSshTunnels(IEnumerable<string> urls) => ClientBase<ClientAssemblyBase, ClientAssemblyBase>.StartAllSshTunnels(urls);
		public static void DisposeAllSshTunnels() => ClientBase<ClientAssemblyBase, ClientAssemblyBase>.DisposeAllSshTunnels();
		public virtual void Close() { }
		public void Dispose()
		{
			Close();
		}
	}
	static class StringExtensions
	{
		public static string Strip(this string url, string api)
		{
			url = Regex.Replace(url, $"/{api}/", "/");
			url = Regex.Replace(url, $"/{api}(?=\\?|$)", "");
			return url;
		}
		public static string SetScheme(this string url, string scheme) => Regex.Replace(url, "^[a-zA-Z.]+://", $"{scheme}://");

		public static string AssertScheme(this string url, Protocols protocol)
		{
			bool isHttpMismatch = url.StartsWith("http://") && !(protocol == Protocols.BasicHttp || protocol == Protocols.NetHttp || protocol == Protocols.WSHttp || protocol == Protocols.gRPC || protocol == Protocols.gRPCWeb);
			bool isHttpsMismatch = url.StartsWith("https://") && !(protocol == Protocols.BasicHttps || protocol == Protocols.NetHttps || protocol == Protocols.WSHttps || protocol == Protocols.gRPCSsl || protocol == Protocols.gRPCWebSsl);
			bool isTcpMismatch = url.StartsWith("net.tcp://") && !(protocol == Protocols.NetTcp || protocol == Protocols.NetTcpSsl);
			bool isPipeMismatch = url.StartsWith("net.pipe://") && !(protocol == Protocols.NetPipe || protocol == Protocols.NetPipeSsl);
			bool isAssemblyMismatch = url.StartsWith("assembly://") && protocol != Protocols.Assembly;
			bool isSshMismatch = url.StartsWith("ssh://") && (protocol == Protocols.Assembly || protocol == Protocols.NetPipe || protocol == Protocols.NetPipeSsl);
			if (isHttpMismatch || isHttpsMismatch || isTcpMismatch || isPipeMismatch || isAssemblyMismatch || isSshMismatch)
				throw new NotSupportedException("This protocol is not valid for this connection.");
			return url;
		}

		public static string SetApi(this string url, string api)
		{
			var parts = url.Split('?');
			url = parts[0];
			if (url[url.Length - 1] == '/') url = url.Substring(0, url.Length - 1);
			url = Regex.Replace(url, "(/(?:net|ws|basic|ssl|tcp|pipe|tcp/ssl|pipe/ssl|grpc|grpc/web))(?=(?:/[a-zA-Z0-9_]+)?$)|((?<!/(?:net|ws|basic|ssl|tcp|pipe|tcp/ssl|pipe/ssl|grpc|grpc/web)(?:/[a-zA-Z0-9_]+)?)$)", $"/{api}");

			return parts.Length > 1 ? $"{url}?{parts[1]}" : url;
		}

		public static bool HasApi(this string url, string api) => Regex.IsMatch(url, $"/{api}(?:/|$|\\?)");
	}
	// web service client
	public class ClientBase<T, U> : ClientBase
		where T : class
		where U : ClientAssemblyBase, T, new()
	{


#if !NETFRAMEWORK && gRPC
		static Dictionary<string, GrpcChannel> GrpcPool = new Dictionary<string, GrpcChannel>();
#endif
		static readonly Dictionary<string, ChannelFactory<T>> FactoryPool = new Dictionary<string, ChannelFactory<T>>();
		ChannelFactory<T> factory;
		bool privateFactory = false;

		T client = null;

		Binding GetNamedPipeBinding(bool secure)
		{
#if NETFRAMEWORK
            if (!OSInfo.IsWindows) throw new PlatformNotSupportedException("net.pipe binding only supported on Windows.");
#else
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("net.pipe binding only supported on Windows.");
#endif
            NetNamedPipeBinding pipe;
			pipe = secure ? new NetNamedPipeBinding(NetNamedPipeSecurityMode.Transport) : new NetNamedPipeBinding(NetNamedPipeSecurityMode.None);

			pipe.MaxReceivedMessageSize = MaximumMessageSize;
			return pipe;
		}


		static readonly ConcurrentDictionary<string, SshTunnel> SshTunnels = new ConcurrentDictionary<string, SshTunnel>();
		static readonly object SshLock = new object();
		static bool SshDisposed = false;

		public static SshTunnel StartSshTunnel(string url)
		{
			lock (SshLock) if (SshDisposed) throw new ObjectDisposedException("Ssh tunnels have been disposed.");

			var tunnel = new SshTunnel(url);

			ThreadPool.QueueUserWorkItem(state => {
				lock (tunnel) tunnel.Create();
			});

			return tunnel;
		}

		public static void WaitForTunnelReady(SshTunnel tunnel)
		{
			Thread.Sleep(0);
			// block until ssh tunnel is ready
            bool wait;
			lock (tunnel) wait = (tunnel.Client == null || tunnel.ForwardedPort == null ||
					!tunnel.Client.IsConnected && !tunnel.ForwardedPort.IsStarted && tunnel.IsConnecting) &&
					tunnel.ConnectException == null;
			while (wait)
			{
				Thread.Sleep(1);
				lock (tunnel) wait = (tunnel.Client == null || tunnel.ForwardedPort == null ||
						!tunnel.Client.IsConnected && !tunnel.ForwardedPort.IsStarted && tunnel.IsConnecting) &&
						tunnel.ConnectException == null;
			}
		}

        public static new void StartAllSshTunnels(IEnumerable<string> urls)
		{
			foreach (var url in urls.Take(50).Where(url => url.StartsWith("ssh://"))) // only pre start the first 50 servers due to performance reasons
			{
				lock (SshLock) SshTunnels.GetOrAdd(url, StartSshTunnel);
			}
		}

		public static new void DisposeAllSshTunnels()
		{
			lock (SshLock)
			{
				SshDisposed = true;

				foreach (var tunnel in SshTunnels.Values.ToArray())
				{
					SshTunnel t;
					SshTunnels.TryRemove(tunnel.Url, out t);
					tunnel.Dispose();
				}
			}
		}

		string UseSsh(string serviceurl)
		{
			SshTunnel tunnel;
			lock (SshLock) tunnel = SshTunnels.GetOrAdd(_url, StartSshTunnel);

			WaitForTunnelReady(tunnel);

			lock (tunnel)
			{
				if (tunnel.ConnectException != null)
				{
					var ex = tunnel.ConnectException;
					tunnel.ConnectException = null;
					SshTunnel t;
					SshTunnels.TryRemove(tunnel.Url, out t);
					throw ex;
				}
			}

			serviceurl = tunnel.AccessUrl;

			if (tunnel.Uri.Protocol == null)
			{
				if (IsHttps)
				{
					ToHttp(); 
					serviceurl = serviceurl.SetScheme("http");
				}
				else if (IsHttp) serviceurl = serviceurl.SetScheme("http");
				else if (Protocol == Protocols.NetTcp || Protocol == Protocols.NetTcpSsl)
				{
					if (Protocol == Protocols.NetTcpSsl) Protocol = Protocols.NetTcp;
					serviceurl = serviceurl.SetScheme("net.tcp");
				}
				else throw new NotSupportedException("This protocol is not supported over ssh tunnel.");
			} else {
				if (tunnel.Uri.Protocol == "http" && IsHttps) ToHttp();
				else if (tunnel.Uri.Protocol == "https" && IsHttp) ToHttps();
			}

            return serviceurl;
		}

		protected T Client
		{
			get
			{
				var serviceurl = _url;
				if (serviceurl.StartsWith("ssh://")) serviceurl = UseSsh(serviceurl);

				serviceurl = $"{serviceurl}/{this.GetType().Name}";
				transportInitialized = true;

				if (client != null)
				{
					if (client is IClientChannel chan)
					{
						// reuse client if it uses the same address
						if (chan.RemoteAddress.Uri.AbsoluteUri != serviceurl)
						{
							client = null;
						}
						else
						{
							if (chan.State != CommunicationState.Opened && chan.State != CommunicationState.Opening)
							{
								if (chan.State == CommunicationState.Faulted || chan.State == CommunicationState.Closed) client = null;
								else chan.Open();
							}
							return client;
						}
					}
					else return client;
				}


				if (IsWCF)
				{
					var isEncrypted = IsEncrypted;

					Binding binding = null;
					switch (Protocol)
					{
						case Protocols.BasicHttp:
							if (!isEncrypted || IsLocal)
							{
								var basic = new BasicHttpBinding(BasicHttpSecurityMode.None);
								basic.MaxReceivedMessageSize = MaximumMessageSize;
								binding = basic;
							}
							else
							{
								throw new NotSupportedException("This protocol is not secure on this connection.");
							}
							break;
						case Protocols.BasicHttps:
							var basics = new BasicHttpBinding(BasicHttpSecurityMode.Transport);
							basics.MaxReceivedMessageSize = MaximumMessageSize;
							binding = basics;
							break;
						case Protocols.NetHttp:
							if (!isEncrypted || IsLocal)
							{
								var nethttp = new NetHttpBinding(BasicHttpSecurityMode.None);
								nethttp.MaxReceivedMessageSize = MaximumMessageSize;
								binding = nethttp;
							}
							else
							{
								throw new NotSupportedException("This protocol is not secure on this connection.");
							}
							break;
						case Protocols.NetHttps:
							var nethttps = new NetHttpBinding(BasicHttpSecurityMode.Transport);
							nethttps.MaxReceivedMessageSize = MaximumMessageSize;
							if (ServerCertificateRevocationCheck != null)
								nethttps.WebSocketSettings.TransportUsage = WebSocketTransportUsage.Never;
							binding = nethttps;
							break;
						case Protocols.WSHttp:
							if (isEncrypted)
							{
								var ws = new WSHttpBinding(SecurityMode.Message);
								ws.MaxReceivedMessageSize = MaximumMessageSize;
								ws.Security.Message.EstablishSecurityContext = true;
								ws.Security.Message.NegotiateServiceCredential = true;
								binding = ws;
							}
							else
							{
								var ws = new WSHttpBinding(SecurityMode.None);
								ws.MaxReceivedMessageSize = MaximumMessageSize;
								binding = ws;
							}
							break;
						case Protocols.WSHttps:
							var wss = new WSHttpBinding(SecurityMode.Transport);
							wss.MaxReceivedMessageSize = MaximumMessageSize;
							binding = wss;
							break;
						case Protocols.NetTcp:
							if (!isEncrypted || IsLocal)
							{
								var tcp = new NetTcpBinding(SecurityMode.None);
								tcp.MaxReceivedMessageSize = MaximumMessageSize;
								tcp.Security.Transport.ClientCredentialType = TcpClientCredentialType.None;
								tcp.Security.Message.ClientCredentialType = MessageCredentialType.None;
								binding = tcp;
							}
							else
							{
								throw new NotSupportedException("This protocol is not secure on this connection.");
							}
							break;
						case Protocols.NetTcpSsl:
							var tcps = new NetTcpBinding(SecurityMode.Transport);
							tcps.MaxReceivedMessageSize = MaximumMessageSize;
							tcps.Security.Transport.ClientCredentialType = TcpClientCredentialType.None;
							tcps.Security.Message.ClientCredentialType = MessageCredentialType.None;
							binding = tcps;
							break;
						case Protocols.NetPipe:
							binding = GetNamedPipeBinding(false);
							break;
						case Protocols.NetPipeSsl:
							binding = GetNamedPipeBinding(true);
							break;
					}
					if (binding == null)
					{
						throw new NotSupportedException($"Unsupported protocol '{Protocol}' for service client '{typeof(T).FullName}'.");
					}
					binding.ReceiveTimeout = Timeout ?? ReceiveTimeout;
					binding.SendTimeout = Timeout ?? SendTimeout;

					var endpoint = new EndpointAddress(serviceurl);

					var pinnedFingerprints = NormalizeCertificateFingerprints(
						ServerCertificateFingerprints?.Concat(new[] { ServerCertificateFingerprint }));
					bool checkRevocation = ServerCertificateRevocationCheck != null && IsHttpsUrl(serviceurl);
					if (pinnedFingerprints.Length > 0 || checkRevocation)
					{
						if (pinnedFingerprints.Length > 0 && !IsHttpsUrl(serviceurl))
							throw new NotSupportedException("A pinned server certificate fingerprint requires an https server URL.");

						// Per-client certificate validation must never use a shared factory.
						privateFactory = true;
						factory = new ChannelFactory<T>(binding, endpoint);
					}
					else
					{
						lock (FactoryPool)
						{
							if (!FactoryPool.TryGetValue(serviceurl, out factory))
							{
								factory = new ChannelFactory<T>(binding, endpoint);
							}
							else
							{
								FactoryPool[_url] = null;
							}
						}

					}

					if (pinnedFingerprints.Length == 0 && TrustAllCertificates)
					{
						factory.Credentials.ServiceCertificate.SslCertificateAuthentication =
							new System.ServiceModel.Security.X509ServiceCertificateAuthentication()
							{
								CertificateValidationMode = System.ServiceModel.Security.X509CertificateValidationMode.None
							};
					}

					if (SoapHeader != null || Credentials != null && Credentials.Password != null && (IsSecureProtocol || IsLocal))
					{
						foreach (var b in factory.Endpoint.EndpointBehaviors.ToArray().Where(b => b is SoapHeaderClientBehavior))
						{
							factory.Endpoint.EndpointBehaviors.Remove(b);
						}
						factory.Endpoint.EndpointBehaviors.Add(new SoapHeaderClientBehavior() { Client = this });
					}
					// set certificate validation mode to PeerOrChainTrust
					var clientCredentials = factory.Endpoint.EndpointBehaviors.OfType<ClientCredentials>().FirstOrDefault();
					if (clientCredentials == null)
					{
						clientCredentials = new ClientCredentials();
						factory.Endpoint.EndpointBehaviors.Add(clientCredentials);
					}
					if (pinnedFingerprints.Length > 0)
					{
						factory.Credentials.ServiceCertificate.SslCertificateAuthentication =
							PinnedCertificateValidator.CreateAuthentication(pinnedFingerprints);
						clientCredentials.ServiceCertificate.SslCertificateAuthentication =
							PinnedCertificateValidator.CreateAuthentication(pinnedFingerprints);
					}
					else
					{
						clientCredentials.ServiceCertificate.Authentication.CertificateValidationMode =
							System.ServiceModel.Security.X509CertificateValidationMode.PeerOrChainTrust;
					}
					if (checkRevocation)
						factory.Endpoint.EndpointBehaviors.Add(
							new ServerCertificateRevocationBehavior(ServerCertificateRevocationCheck));

					client = factory.CreateChannel();
					((IClientChannel)client).OperationTimeout = Timeout ?? TimeSpan.FromSeconds(120);


				}
#if !NETFRAMEWORK && gRPC
				else if (IsGRPC)
				{
					// TODO soap header & username credentials

					throw new NotSupportedException("gRPC is not yet supported.");

					GrpcChannel gchannel;
					if (!GrpcPool.TryGetValue(_url, out gchannel))
					{
						GrpcPool[_url] = gchannel = GrpcChannel.ForAddress(_url);
					}
					client = gchannel.CreateGrpcService<T>();
				}
#endif
				else if (IsAssembly)
				{
					var assemblyClient = new U();
					assemblyClient.Client = this;
					assemblyClient.AssemblyName = _url.Substring("assembly://".Length);
					client = assemblyClient;
				}
				else throw new NotSupportedException("Unsupported protocol in FuseCP.Web.Clients.ClientBase");
				if (client is IClientChannel channel) channel.Open();
				return client;
			}
		}

		public override void Close()
		{
			if (!privateFactory)
			{
				lock (FactoryPool)
				{
					FactoryPool[_url] = factory;
					factory = null;
				}
			}
			if (client != null && client is IClientChannel channel &&
				(channel.State == CommunicationState.Opening || channel.State == CommunicationState.Opened))
				channel.Close();
			if (privateFactory && factory != null)
			{
				// Private factories are not returned to the shared pool; release them here.
				try { factory.Close(); }
				catch (CommunicationException) { factory.Abort(); }
				catch (TimeoutException) { factory.Abort(); }
				factory = null;
			}
		}

		public ClientBase(): base() { }
		public ClientBase(string url) : this()
		{
			Url = url;
		}
	}
}
