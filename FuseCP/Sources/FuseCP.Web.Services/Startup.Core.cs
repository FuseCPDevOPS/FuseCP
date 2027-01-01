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

#if !NETFRAMEWORK
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Razor;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Systemd;
using FuseCP.Providers;
using FuseCP.Providers.OS;
using FuseCP.Web.Services;
using Swashbuckle.AspNetCore.Swagger;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Runtime.CompilerServices;

namespace FuseCP.Web.Services
{
	public static class StartupCore
	{
		public const int KB = Configuration.KB;
		public const int MB = Configuration.MB;
		public const int MaxReceivedMessageSize = Configuration.MaxReceivedMessageSize;
		public const int MaxBufferSize = Configuration.MaxBufferSize;
		public const int MaxBytesPerRead = Configuration.MaxBytesPerRead;
		public const int MaxDepth = Configuration.MaxDepth;
		public const int MaxArrayLength = Configuration.MaxArrayLength;
		public const int MaxStringContentLength = Configuration.MaxStringContentLength;
		public const int MaxNameTableCharCount = Configuration.MaxNameTableCharCount;
		public const bool AllowInsecureHttp = Configuration.AllowInsecureHttp;

		public static bool IsIIS => OSInfo.IsWindows && NativeMethods.IsAspNetCoreModuleLoaded();

		// Windows service identity is pinned here so it no longer derives implicitly
		// from the entry assembly name. Unknown hosts keep the framework default
		// (entry assembly name).
		internal static string GetPinnedWindowsServiceName()
		{
			var entryAssemblyName = Assembly.GetEntryAssembly()?.GetName().Name;
			switch (entryAssemblyName)
			{
				case "FuseCP.Core":
					return "FuseCP.Core";
				case "FuseCP.Agent":
					return "FuseCP.Agent";
				default:
					return null;
			}
		}

		public static void Log(string msg)
		{
			Console.WriteLine(msg);
			if (Debugger.IsAttached) Debugger.Log(1, "FuseCP", msg);
			//Trace.TraceInformation(msg);
		}
		public static void Error(string msg)
		{
			var col = Console.ForegroundColor;
			Console.ForegroundColor = ConsoleColor.Red;
			Console.WriteLine(msg);
			Console.ForegroundColor = col;
			if (Debugger.IsAttached) Debugger.Log(1, "FuseCP", msg);
			//Trace.TraceError(msg);
		}

		static int? HttpPort = null;
		static int? HttpsPort = null;
		static int? NetTcpPort = null;
		static string HttpHost = null;
		static string HttpsHost = null;
		static string NetTcpHost = null;
		static StoreLocation StoreLocation = StoreLocation.LocalMachine;
		static StoreName StoreName = StoreName.My;
		static X509FindType FindType = X509FindType.FindBySubjectName;
		static string CertificateName = null;
		static string CertificateFile = null;
		static string CertificatePassword = null;
		static string Password;
		static string KeyFile = null;
		static string AllowedHosts = "0.0.0.0";
		static bool IsLocalService = false;
		static TraceLevel TraceLevel = TraceLevel.Off;
		static X509Certificate2 Certificate = null;
		static string WebApplicationsPath = null;
		static int? ServerRequestTimeout = null;
		static string ConnectionString = null;
		static string AltConnectionString = null;
		static string CryptoKey = null;
		static string AltCryptoKey = null;
		static bool? EncryptionEnabled = null;
		static string ExposeWebServices = null;
		static ulong? HttpFile = null;
		static ulong? HttpsFile = null;
		static ulong? NetTcpFile = null;
		static TimeSpan IdleShutdownTime = default;

		static X509Certificate2 GetCertificate()
		{
			// Resolve a configured key file before the file/store branch: the PFX
			// password may live only in ServerCertificate:KeyFile, and the branch
			// below requires a non-empty CertificatePassword to take the file path
			// at all (KeyFile-only configuration otherwise reported "No certificate
			// specified" and crashed Kestrel with a null server certificate). The
			// password is trimmed so echo-style key files with a trailing newline
			// do not fail PFX loading with "password may be incorrect".
			if (!string.IsNullOrEmpty(CertificateFile) && string.IsNullOrEmpty(CertificatePassword) && !string.IsNullOrEmpty(KeyFile))
			{
				var keyFile = new FileInfo(KeyFile).FullName;
				if (File.Exists(keyFile)) CertificatePassword = File.ReadAllText(keyFile).Trim();
			}
			if (string.IsNullOrEmpty(CertificateFile) || string.IsNullOrEmpty(CertificatePassword))
			{
				if (!string.IsNullOrEmpty(CertificateName))
				{
					using X509Store store = new X509Store(StoreName, StoreLocation);
					store.Open(OpenFlags.ReadOnly);
					Certificate = store.Certificates.Find(FindType, CertificateName, false).FirstOrDefault();
					if (Certificate != null) Log($"Use certificate {Certificate.GetNameInfo(X509NameType.SimpleName, false)} {Certificate.FriendlyName} found in {StoreName} at {StoreLocation}");
					else Error($"Certificate for {CertificateName} not found in {StoreName} at {StoreLocation}");
					return Certificate;
				}
			}
			else
			{
				var file = new FileInfo(CertificateFile).FullName;
				if (File.Exists(file))
				{
					if (!string.IsNullOrEmpty(KeyFile))
					{
						var keyFile = new FileInfo(KeyFile).FullName;
						if (File.Exists(keyFile)) CertificatePassword = File.ReadAllText(keyFile).Trim();
					}
					Certificate = X509CertificateLoader.LoadPkcs12FromFile(file, CertificatePassword, X509KeyStorageFlags.DefaultKeySet);
					if (Certificate != null) Log($"Use certificate {Certificate.SubjectName.Name} from {file}.");
					else Error($"The certificate {file} was not found.");
					return Certificate;
				}
			}
			Error("No certificate specified.");
			return null;
		}

		static string[] EnumerateServerConfigurationDirectories(WebApplicationBuilder builder)
		{
			var directories = new List<string>
			{
				AppContext.BaseDirectory,
				Directory.GetCurrentDirectory(),
				builder.Environment.ContentRootPath
			};
			try
			{
				var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
				var parent = Directory.GetParent(baseDir);
				if (parent != null) directories.Add(parent.FullName);
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				// The parent directory is only an extra candidate; probing it is best effort.
			}
			return directories
				.Where(d => !string.IsNullOrWhiteSpace(d))
				.Select(Path.GetFullPath)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToArray();
		}

		public static void Init(string[] args)
		{
			var builder = WebApplication.CreateBuilder(args);

			var configDirectories = EnumerateServerConfigurationDirectories(builder);
			foreach (string directory in configDirectories)
				builder.Configuration.AddJsonFile(Path.Join(directory, "appsettings.json"), optional: true, reloadOnChange: true);

			// Optional overlay for runtime-hardened security settings (e.g. Server.Password).
			// Loaded after appsettings.json so its values take precedence.
			// This file is written by HardenServerAuthentication and is never overwritten by builds.
			string overlayDirectory = configDirectories.Reverse()
				.FirstOrDefault(d => File.Exists(Path.Join(d, "appsettings.hardened.json")));
			if (overlayDirectory != null)
				builder.Configuration.AddJsonFile(Path.Join(overlayDirectory, "appsettings.hardened.json"), optional: true, reloadOnChange: true);
			else
				builder.Configuration.AddJsonFile("appsettings.hardened.json", optional: true, reloadOnChange: true);

			Configuration.Read(builder.Configuration, args);

			HttpPort = Configuration.HttpPort;
			HttpHost = Configuration.HttpHost;
			HttpFile = Configuration.HttpFile;
			HttpsPort = Configuration.HttpsPort;
			HttpsHost = Configuration.HttpsHost;
			HttpsFile = Configuration.HttpsFile;
			NetTcpPort = Configuration.NetTcpPort;
			NetTcpHost = Configuration.NetTcpHost;
			NetTcpFile = Configuration.NetTcpFile;
			StoreLocation = Configuration.StoreLocation;
			StoreName = Configuration.StoreName;
			FindType = Configuration.FindType;
			CertificateName = Configuration.CertificateName;
			CertificateFile = Configuration.CertificateFile;
			CertificatePassword = Configuration.CertificatePassword;
			Password = Configuration.Password;
			AllowedHosts = Configuration.AllowedHosts;
			TraceLevel = Configuration.TraceLevel;
			KeyFile = Configuration.KeyFile;
			ExposeWebServices = Configuration.ExposeWebServices;
			WebApplicationsPath = Configuration.WebApplicationsPath;
			ServerRequestTimeout = Configuration.ServerRequestTimeout;
			ConnectionString = Configuration.ConnectionString;
			AltConnectionString = Configuration.AltConnectionString;
			if (!string.IsNullOrWhiteSpace(ConnectionString))
			{
				Environment.SetEnvironmentVariable("FUSECP_CONNECTIONSTRING", ConnectionString);
			}
			if (!string.IsNullOrWhiteSpace(AltConnectionString))
			{
				Environment.SetEnvironmentVariable("FUSECP_ALT_CONNECTIONSTRING", AltConnectionString);
			}
			CryptoKey = Configuration.CryptoKey;
			AltCryptoKey = Configuration.AltCryptoKey;
			EncryptionEnabled = Configuration.EncryptionEnabled;
			TraceLevel = Configuration.TraceLevel;
			IsLocalService = Configuration.IsLocalService;
			IdleShutdownTime = Configuration.IdleShutdownTime;

			// Ensure shared Log.Write* APIs respect configured trace level before host starts.
			ApplyServerLogLevel(TraceLevel);

			if (TraceLevel != TraceLevel.Off)
			{
				try
				{
					TraceListener listener;
					if (OSInfo.IsWindows)
					{
						// Avoid OS provider initialization here; it can pull in optional assemblies
						// (e.g. System.Management.Automation) and crash startup.
						Type eventLogListenerType = Type.GetType("FuseCP.Agent.Utils.EventLogTraceListener, FuseCP.Agent.Utils", throwOnError: false);
						listener = eventLogListenerType == null
							? null
							: Activator.CreateInstance(eventLogListenerType) as TraceListener;
					}
					else
					{
						listener = OSInfo.Current.DefaultTraceListener;
					}

					if (listener != null)
					{
						Trace.Listeners.Add(listener);
					}

					Log($"Trace level set to {TraceLevel}");
				}
				catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
				{
					Error($"Failed to initialize trace listener: {ex.Message}");
				}
			}

			Server.ConfigurationComplete?.Invoke();

			builder.Services.AddRazorPages();
			builder.Services.AddHttpContextAccessor();

			builder.Services.Configure<ForwardedHeadersOptions>(options =>
			{
				options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
				options.KnownProxies.Clear();
				options.KnownIPNetworks.Clear();
				options.KnownProxies.Add(IPAddress.Loopback);
				options.KnownProxies.Add(IPAddress.IPv6Loopback);
			});
			if (!Configuration.SchedulerEnabled && IdleShutdownTime != default && OSInfo.IsSystemd &&
				(HttpFile.HasValue || HttpsFile.HasValue || NetTcpFile.HasValue))
			{
				Console.WriteLine($"Idle shutdown time set to {IdleShutdownTime}");
				builder.Services.AddSingleton<ISystemdNotifier, SystemdNotifier>();
				builder.Services.AddHostedService<IdleShutdownService>();
			}

			if (OSInfo.IsSystemd)
			{
				builder.Host.UseSystemd();
			} else if (OSInfo.IsWindows)
			{
				var serviceName = GetPinnedWindowsServiceName();
				if (!string.IsNullOrEmpty(serviceName))
					builder.Host.UseWindowsService(options => options.ServiceName = serviceName);
				else
					builder.Host.UseWindowsService();
			}
			Server.ConfigureBuilder?.Invoke(builder);
			ConfigureServices(builder.Services);

			if (NetTcpPort.HasValue)
			{
				builder.WebHost.UseNetTcp(NetTcpPort.Value);
				Log($"Listen on net.tcp port {NetTcpPort.Value}");
			}

			if (IsIIS)
			{
				ConfigureIISServices(builder);
			}
			else
			{
				if (NetTcpPort.HasValue) builder.WebHost.UseNetTcp(NetTcpPort.Value);

				builder.WebHost.UseKestrel(options =>
				{
					options.AllowSynchronousIO = true;

					if (OSInfo.IsSystemd && !HttpFile.HasValue && !HttpsFile.HasValue && !NetTcpFile.HasValue)
					{
						options.UseSystemd();
					}

					if (HttpPort.HasValue && !HttpFile.HasValue) PortalEndpointBinding.Listen(options, Configuration.IsPortal, HttpHost, HttpPort.Value, listenOptions =>
					{
						if (Debugger.IsAttached) listenOptions.UseConnectionLogging();
					});
					if (HttpsPort.HasValue && !HttpsFile.HasValue) PortalEndpointBinding.Listen(options, Configuration.IsPortal, HttpsHost, HttpsPort.Value, listenOptions =>
					{
						listenOptions.UseHttps(listenOptions =>
						{
							// if (Certificate == null) return;
							Certificate = GetCertificate();
							listenOptions.ServerCertificate = Certificate;
							var selector = Server.CertificateSelector;
							if (selector != null)
								listenOptions.ServerCertificateSelector = (_, _) => selector();

						});

						if (Debugger.IsAttached) listenOptions.UseConnectionLogging();
					});
					if (HttpFile.HasValue) options.ListenHandle(HttpFile.Value, listenOptions =>
					{
						if (Debugger.IsAttached) listenOptions.UseConnectionLogging();
					});
					if (HttpsFile.HasValue) options.ListenHandle(HttpsFile.Value, listenOptions =>
					{
						listenOptions.UseHttps(listenOptions =>
						{
							Certificate = GetCertificate();
							listenOptions.ServerCertificate = Certificate;
							var selector = Server.CertificateSelector;
							if (selector != null)
								listenOptions.ServerCertificateSelector = (_, _) => selector();

						});

						if (Debugger.IsAttached) listenOptions.UseConnectionLogging();
					});
				});
			}

			Server.ContentRoot = builder.Environment.ContentRootPath;
			Server.WebRoot = builder.Environment.WebRootPath;
			if (Server.ContentRoot.EndsWith($"{Path.DirectorySeparatorChar}bin")) Server.ContentRoot = Path.GetDirectoryName(Server.ContentRoot);
			
			var app = builder.Build();

			app.UseForwardedHeaders();

			if (app.Environment.IsDevelopment())
			{
				app.UseDeveloperExceptionPage();
			}

			app.UseDefaultFiles()
				.UseStaticFiles()
				.UseRouting();

			app.MapRazorPages();

			ConfigureWCF(app);

			var tunnelHandler = new TunnelHandlerCore();
			tunnelHandler.Init(app);

			if (!Configuration.SchedulerEnabled && IdleShutdownTime != default && OSInfo.IsSystemd &&
				(HttpFile.HasValue || HttpsFile.HasValue || NetTcpFile.HasValue)) app.UseIdleTimeout(IdleShutdownTime);

			Server.ConfigureApp?.Invoke(app);

			app.Run();
		}

		private static void ApplyServerLogLevel(TraceLevel traceLevel)
		{
			try
			{
				Type logType = Type.GetType("FuseCP.Agent.Utils.Log, FuseCP.Agent.Utils", throwOnError: false);
				if (logType == null)
				{
					return;
				}

				var property = logType.GetProperty("LogLevel", BindingFlags.Public | BindingFlags.Static);
				property?.SetValue(null, traceLevel);
			}
			catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))
			{
				Error($"Failed to apply server log level: {ex.Message}");
			}
		}

		// Extracted into a separate NoInlining method so the JIT does not attempt to
		// load IISServerOptions from Microsoft.AspNetCore.Server.IIS on Linux, where
		// that type is absent from the assembly.
		[MethodImpl(MethodImplOptions.NoInlining)]
		private static void ConfigureIISServices(WebApplicationBuilder builder)
		{
			builder.Services.Configure<IISServerOptions>(options =>
			{
				options.AllowSynchronousIO = true;
				options.MaxRequestBodySize = MaxReceivedMessageSize;
			});
			builder.WebHost.UseIIS();
		}

		// Transitional alias: pre-rename host assemblies still display under their old
		// space-form names; normalize them to the new identities so swagger/WSDL titles
		// and descriptions stay consistent. Remove after one release cycle.
		internal static string NormalizeServiceAssemblyName(string spacedName)
		{
			switch (spacedName)
			{
				case "FuseCP EnterpriseServer":
					return "FuseCP Core";
				case "FuseCP Server":
					return "FuseCP Agent";
				default:
					return spacedName;
			}
		}

		public static void ConfigureServices(IServiceCollection services)
		{
			//Enable CoreWCF Services, with metadata (WSDL) support
			var a = Assembly.GetEntryAssembly();
			var srvcAssemblies = AppDomain.CurrentDomain.GetAssemblies()
				.Select(assembly => NormalizeServiceAssemblyName(assembly.GetName().Name.Replace('.', ' ')))
				.Where(name => name == "FuseCP Agent" || name == "FuseCP Core");
			var title = $"{string.Join(" & ", srvcAssemblies.Distinct().ToArray())} API";
            var hasServer = title.Contains("FuseCP Agent");
            var hasEnterprise = title.Contains("FuseCP Core");

            var openServices = $"{(hasServer || hasEnterprise ? "but the " : "")}{(hasEnterprise ? $"esAuthentication{(hasServer ? ", " : " & ")}esTest{(hasServer ? ", " : " ")}" : "")}{(hasServer ? "AutoDiscovery & Test " : "")}";
            var clientAssembly = $"{(hasEnterprise ? "FuseCP.Core.Client " : "")}{(hasEnterprise && hasServer ? "& " : "")}{(hasServer ? "FuseCP.Agent.Client " : "")}";

            var ver = a.GetCustomAttribute<AssemblyVersionAttribute>();
			services
				.AddServiceModelServices()
				.AddServiceModelMetadata()
				.AddServiceModelWebServices(o =>
				{
					o.Title = title;
					o.Version = ver?.Version ?? "1.0";
					o.Description = $"This is the REST API of FuseCP. Note that all {openServices}services use Basic Http Authentication. If you use .NET, you might want to access the API over WCF/SOAP, in this case refer to the {clientAssembly}assembly.";
					o.TermsOfService = new("http://fusecp.com/terms");
					o.ContactName = "Contact";
					o.ContactEmail = "support@fusecp.com";
					o.ContactUrl = new("http://fusecp.com/contact");
					o.ExternalDocumentUrl = new("http://fusecp.com/apidoc.pdf");
					o.ExternalDocumentDescription = "Documentation";
				});

            services.AddSingleton(new SwaggerOptions());
			//.AddSingleton<IServiceBehavior, UseRequestHeadersForMetadataAddressBehavior>();
		}

		public static IServiceBuilder AddServiceEndpoint(this IServiceBuilder builder, Type service, Type contract, Binding binding, Uri address)
		{
			var readerQuotas = new XmlDictionaryReaderQuotas
			{
				MaxBytesPerRead = MaxBytesPerRead,
				MaxDepth = MaxDepth,
				MaxArrayLength = MaxArrayLength,
				MaxStringContentLength = MaxStringContentLength,
				MaxNameTableCharCount = MaxNameTableCharCount
			};
			if (binding is BasicHttpBinding basicBinding)
			{
				basicBinding.MaxReceivedMessageSize = MaxReceivedMessageSize;
				basicBinding.MaxBufferSize = MaxBufferSize;
				basicBinding.ReaderQuotas = readerQuotas;
			} else if (binding is WSHttpBinding wsBinding)
			{
				wsBinding.MaxReceivedMessageSize = MaxReceivedMessageSize;
				wsBinding.ReaderQuotas = readerQuotas;
			} else if (binding is NetHttpBinding netBinding)
			{
				netBinding.MaxReceivedMessageSize = MaxReceivedMessageSize;
				netBinding.MaxBufferSize = MaxBufferSize;
				netBinding.ReaderQuotas = readerQuotas;
			} else if (binding is NetTcpBinding tcpBinding)
			{
				tcpBinding.MaxReceivedMessageSize = MaxReceivedMessageSize;
				tcpBinding.MaxBufferSize = MaxBufferSize;
				tcpBinding.ReaderQuotas = readerQuotas;
			}
			builder.AddServiceEndpoint(service, contract, binding, address, address, conf => conf.EndpointBehaviors.Add(new SoapHeaderMessageInspector()));
			return builder;
		}
		public static IServiceBuilder AddServiceWebEndpoint(this IServiceBuilder builder, Type service, Type contract, WebHttpBinding binding, Uri address)
		{
			var readerQuotas = new XmlDictionaryReaderQuotas
			{
				MaxBytesPerRead = MaxBytesPerRead,
				MaxDepth = MaxDepth,
				MaxArrayLength = MaxArrayLength,
				MaxStringContentLength = MaxStringContentLength,
				MaxNameTableCharCount = MaxNameTableCharCount
			};
			binding.MaxReceivedMessageSize = MaxReceivedMessageSize;
			binding.MaxBufferSize = MaxBufferSize;
			binding.ReaderQuotas = readerQuotas;
			builder.AddServiceWebEndpoint(service, contract, binding, address, address, behavior =>
			{
				behavior.AutomaticFormatSelectionEnabled = true;
				//behavior.DefaultBodyStyle = CoreWCF.Web.WebMessageBodyStyle.WrappedRequest;
				behavior.HelpEnabled = true;
			});
			return builder;
		}

		public static void ConfigureWCF(IApplicationBuilder app)
		{
			app.UseSwagger();
			app.UseSwaggerUI();

            app.UseServiceModel(builder =>
			{
				var webServices = ServiceTypes.Types;

				var isLocal = Configuration.IsLocalService;

				foreach (var ws in webServices)
				{
					var policy = ws.Contract.GetCustomAttributes(false).OfType<Services.PolicyAttribute>().FirstOrDefault();
					var isEncrypted = policy != null;
					var isAuthenticated = isEncrypted && policy.Policy != PolicyAttribute.Encrypted;

					BasicHttpBinding basicHttpBinding;
					WSHttpBinding wsHttpBinding;
					NetHttpBinding netHttpBinding;
					NetTcpBinding netTcpBinding = null, netTcpSslBinding = null;
					WebHttpBinding webHttpBinding;

					Uri basicUri, wsHttpUri, netHttpUri, netTcpUri = null, netTcpSslUri, webHttpUri, defaultUri;

					builder.AddService(ws.Service, options =>
						{
							//if (HttpPort.HasValue) options.BaseAddresses.Add(new Uri($"http://{HttpHost}:{HttpPort}/{ws.Service.Name}"));
							//if (HttpsPort.HasValue) options.BaseAddresses.Add(new Uri($"https://{HttpsHost}:{HttpsPort}/{ws.Service.Name}"));
							//if (NetTcpPort.HasValue) options.BaseAddresses.Add(new Uri($"tcp.net://{NetTcpHost}:{NetTcpPort}/{ws.Service.Name}"));
							options.DebugBehavior.IncludeExceptionDetailInFaults = true;
						});

					if (isEncrypted)
					{
						if (HttpPort.HasValue && (isLocal || AllowInsecureHttp))
						{
							basicHttpBinding = new BasicHttpBinding(BasicHttpSecurityMode.None);
							basicUri = new Uri($"http://{HttpHost}:{HttpPort}/basic/{ws.Service.Name}");
							wsHttpBinding = new WSHttpBinding(CoreWCF.SecurityMode.None);
							wsHttpUri = new Uri($"http://{HttpHost}:{HttpPort}/ws/{ws.Service.Name}");
							netHttpBinding = new NetHttpBinding(BasicHttpSecurityMode.None);
							netHttpBinding.WebSocketSettings.TransportUsage = WebSocketTransportUsage.Never;
							netHttpUri = new Uri($"http://{HttpHost}:{HttpPort}/net/{ws.Service.Name}");
							webHttpBinding = new WebHttpBinding(isAuthenticated ? WebHttpSecurityMode.TransportCredentialOnly : WebHttpSecurityMode.None);
							webHttpBinding.Security.Transport.ClientCredentialType = HttpClientCredentialType.None;
							webHttpUri = new Uri($"http://{HttpHost}:{HttpPort}/api/{ws.Service.Name}");
							defaultUri = new Uri($"http://{HttpHost}:{HttpPort}/{ws.Service.Name}");
							builder.AddServiceEndpoint(ws.Service, ws.Contract, basicHttpBinding, defaultUri)
												.AddServiceEndpoint(ws.Service, ws.Contract, basicHttpBinding, basicUri)
												.AddServiceEndpoint(ws.Service, ws.Contract, wsHttpBinding, wsHttpUri)
												.AddServiceEndpoint(ws.Service, ws.Contract, netHttpBinding, netHttpUri)
												.AddServiceWebEndpoint(ws.Service, ws.Contract, webHttpBinding, webHttpUri);
						}
						if (HttpsPort.HasValue)
						{
							basicHttpBinding = new BasicHttpBinding(BasicHttpSecurityMode.Transport);
							basicHttpBinding.Security.Transport.ClientCredentialType = HttpClientCredentialType.None;
							basicUri = new Uri($"https://{HttpsHost}:{HttpsPort}/basic/{ws.Service.Name}");
							wsHttpBinding = new WSHttpBinding(CoreWCF.SecurityMode.Transport);
							wsHttpBinding.Security.Transport.ClientCredentialType = HttpClientCredentialType.None;
							wsHttpUri = new Uri($"https://{HttpsHost}:{HttpsPort}/ws/{ws.Service.Name}");
							netHttpBinding = new NetHttpBinding(BasicHttpSecurityMode.Transport);
							netHttpBinding.Security.Transport.ClientCredentialType = HttpClientCredentialType.None;
							netHttpBinding.WebSocketSettings.TransportUsage = WebSocketTransportUsage.Never;
							netHttpUri = new Uri($"https://{HttpsHost}:{HttpsPort}/net/{ws.Service.Name}");
							webHttpBinding = new WebHttpBinding(WebHttpSecurityMode.Transport);
							webHttpBinding.Security.Transport.ClientCredentialType = HttpClientCredentialType.None;
							webHttpUri = new Uri($"https://{HttpsHost}:{HttpsPort}/api/{ws.Service.Name}");
							defaultUri = new Uri($"https://{HttpsHost}:{HttpsPort}/{ws.Service.Name}");
							builder.AddServiceEndpoint(ws.Service, ws.Contract, basicHttpBinding, defaultUri)
												.AddServiceEndpoint(ws.Service, ws.Contract, basicHttpBinding, basicUri)
												.AddServiceEndpoint(ws.Service, ws.Contract, wsHttpBinding, wsHttpUri)
												.AddServiceEndpoint(ws.Service, ws.Contract, netHttpBinding, netHttpUri)
												.AddServiceWebEndpoint(ws.Service, ws.Contract, webHttpBinding, webHttpUri);
						}
						if (NetTcpPort.HasValue)
						{
							if (Certificate != null)
							{
								netTcpSslBinding = new NetTcpBinding(SecurityMode.Transport);
								netTcpSslBinding.Security.Message.ClientCredentialType = MessageCredentialType.None;
								netTcpSslBinding.Security.Transport.ClientCredentialType = TcpClientCredentialType.None;
								netTcpSslUri = new Uri($"net.tcp://{NetTcpHost}:{NetTcpPort}/tcp/ssl/{ws.Service.Name}");
								builder.AddServiceEndpoint(ws.Service, ws.Contract, netTcpSslBinding, netTcpSslUri);
							}
							if (isLocal || AllowInsecureHttp)
							{
								netTcpBinding = new NetTcpBinding(SecurityMode.None);
								netTcpBinding.Security.Message.ClientCredentialType = MessageCredentialType.None;
								netTcpBinding.Security.Transport.ClientCredentialType = TcpClientCredentialType.None;
								netTcpUri = new Uri($"net.tcp://{NetTcpHost}:{NetTcpPort}/tcp/{ws.Service.Name}");
								builder.AddServiceEndpoint(ws.Service, ws.Contract, netTcpBinding, netTcpUri);
							}
						}
					}
					else // isEncrypted = false
					{
						if (HttpPort.HasValue)
						{
							basicHttpBinding = new BasicHttpBinding(BasicHttpSecurityMode.None);
							basicUri = new Uri($"http://{HttpHost}:{HttpPort}/basic/{ws.Service.Name}");
							wsHttpBinding = new WSHttpBinding(CoreWCF.SecurityMode.None);
							wsHttpUri = new Uri($"http://{HttpHost}:{HttpPort}/ws/{ws.Service.Name}");
							netHttpBinding = new NetHttpBinding(BasicHttpSecurityMode.None);
							netHttpBinding.WebSocketSettings.TransportUsage = WebSocketTransportUsage.Never;
							netHttpUri = new Uri($"http://{HttpHost}:{HttpPort}/net/{ws.Service.Name}");
							webHttpBinding = new WebHttpBinding(WebHttpSecurityMode.None);
							webHttpUri = new Uri($"http://{HttpHost}:{HttpPort}/api/{ws.Service.Name}");
							defaultUri = new Uri($"http://{HttpHost}:{HttpPort}/{ws.Service.Name}");
							builder.AddServiceEndpoint(ws.Service, ws.Contract, basicHttpBinding, defaultUri)
											.AddServiceEndpoint(ws.Service, ws.Contract, basicHttpBinding, basicUri)
											.AddServiceEndpoint(ws.Service, ws.Contract, wsHttpBinding, wsHttpUri)
											.AddServiceEndpoint(ws.Service, ws.Contract, netHttpBinding, netHttpUri)
											.AddServiceWebEndpoint(ws.Service, ws.Contract, webHttpBinding, webHttpUri);
						}
						if (HttpsPort.HasValue)
						{
							basicHttpBinding = new BasicHttpBinding(BasicHttpSecurityMode.Transport);
							basicHttpBinding.Security.Transport.ClientCredentialType = HttpClientCredentialType.None;
							basicUri = new Uri($"https://{HttpsHost}:{HttpsPort}/basic/{ws.Service.Name}");
							wsHttpBinding = new WSHttpBinding(CoreWCF.SecurityMode.Transport);
							wsHttpBinding.Security.Transport.ClientCredentialType = HttpClientCredentialType.None;
							wsHttpUri = new Uri($"https://{HttpsHost}:{HttpsPort}/ws/{ws.Service.Name}");
							netHttpBinding = new NetHttpBinding(BasicHttpSecurityMode.Transport);
							netHttpBinding.Security.Transport.ClientCredentialType = HttpClientCredentialType.None;
							netHttpBinding.WebSocketSettings.TransportUsage = WebSocketTransportUsage.Never;
							netHttpUri = new Uri($"https://{HttpsHost}:{HttpsPort}/net/{ws.Service.Name}");
							webHttpBinding = new WebHttpBinding(WebHttpSecurityMode.Transport);
							webHttpBinding.Security.Transport.ClientCredentialType = HttpClientCredentialType.None;
							webHttpUri = new Uri($"https://{HttpsHost}:{HttpsPort}/api/{ws.Service.Name}");
							defaultUri = new Uri($"https://{HttpsHost}:{HttpsPort}/{ws.Service.Name}");
							builder.AddServiceEndpoint(ws.Service, ws.Contract, basicHttpBinding, defaultUri)
												.AddServiceEndpoint(ws.Service, ws.Contract, basicHttpBinding, basicUri)
												.AddServiceEndpoint(ws.Service, ws.Contract, wsHttpBinding, wsHttpUri)
												.AddServiceEndpoint(ws.Service, ws.Contract, netHttpBinding, netHttpUri)
												.AddServiceWebEndpoint(ws.Service, ws.Contract, webHttpBinding, webHttpUri);
						}
						if (NetTcpPort.HasValue)
						{
							if (Certificate != null)
							{
								netTcpSslBinding = new NetTcpBinding(SecurityMode.Transport);
								netTcpSslBinding.Security.Message.ClientCredentialType = MessageCredentialType.None;
								netTcpSslBinding.Security.Transport.ClientCredentialType = TcpClientCredentialType.None;
								netTcpSslUri = new Uri($"net.tcp://{NetTcpHost}:{NetTcpPort}/tcp/ssl/{ws.Service.Name}");
								builder.AddServiceEndpoint(ws.Service, ws.Contract, netTcpSslBinding, netTcpSslUri);
							}
							netTcpBinding = new NetTcpBinding(SecurityMode.None);
							netTcpUri = new Uri($"net.tcp://{NetTcpHost}:{NetTcpPort}/tcp/{ws.Service.Name}");
							builder.AddServiceEndpoint(ws.Service, ws.Contract, netTcpBinding, netTcpUri);
						}
					}
				}

				// Configure WSDL to be available
				var serviceMetadataBehavior = app.ApplicationServices.GetRequiredService<ServiceMetadataBehavior>();
				serviceMetadataBehavior.HttpGetEnabled = HttpPort.HasValue;
				serviceMetadataBehavior.HttpsGetEnabled = HttpsPort.HasValue;

				builder.ConfigureAllServiceHostBase(host =>
				{
					if (Certificate != null) host.Credentials.ServiceCertificate.Certificate = Certificate;
					var behavior = host.Description.Behaviors.Find<ServiceDebugBehavior>();
					if (behavior != null) behavior.IncludeExceptionDetailInFaults = true;
					else
					{
						var debugBehavior = new ServiceDebugBehavior() { IncludeExceptionDetailInFaults = true };
						host.Description.Behaviors.Add(debugBehavior);
					}
					host.Authorization.ServiceAuthorizationManager = new RestAuthorizationManager();
					foreach (var endpoint in host.Description.Endpoints.Where(endpoint => endpoint.Binding is WebHttpBinding))
					{
							endpoint.EndpointBehaviors.Add(new SoapHeaderMessageInspector());
					}
				});
			});
		}
	}
}
#endif
