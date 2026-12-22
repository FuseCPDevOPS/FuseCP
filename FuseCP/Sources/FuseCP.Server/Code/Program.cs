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

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Runtime.Loader;
using Microsoft.Extensions.Configuration;

namespace FuseCP.Server
{
	public static class Program
	{
		private static bool providerResolverConfigured;
		private static Dictionary<string, string> providerAssemblyMap;

		public static void Main(string[] args)
		{
			if (args.Any(argument =>
				string.Equals(argument, "--linux-server-certificate-activation-service", StringComparison.Ordinal)))
			{
				if (!System.OperatingSystem.IsLinux())
					throw new PlatformNotSupportedException("The Linux Server certificate activator requires Linux.");
				LinuxServerCertificateActivatorService.Run();
				return;
			}

			if (args.Any(argument =>
				string.Equals(argument, "--linux-server-setup", StringComparison.OrdinalIgnoreCase)))
			{
				if (args.Length != 1)
					throw new ArgumentException("Linux Server setup does not accept additional arguments.");
				FuseCP.UniversalInstaller.LinuxServerSetup.RunInteractive();
				return;
			}

			const string linuxServiceArgument = "--fusecp-linux-service";
			if (args.Any(argument => string.Equals(argument, linuxServiceArgument, StringComparison.Ordinal)))
			{
				if (!System.OperatingSystem.IsLinux())
					throw new PlatformNotSupportedException("The Linux Server service can only run on Linux.");

				try
				{
					LinuxServerFileSecurity.ValidateConfigurationDirectory(Directory.GetCurrentDirectory());
				}
				catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
				{
					Console.Error.WriteLine($"Linux Server configuration error: {ex.Message}");
					Environment.ExitCode = 1;
					return;
				}

				ServerAuthenticationSettingsManager.HardenedConfigPathOverride =
					Path.Join(Directory.GetCurrentDirectory(), "appsettings.hardened.json");
				FuseCP.Web.Services.Server.ConfigureBuilder += builder =>
				{
					try
					{
						if (FuseCP.Web.Services.Configuration.HttpsPort.HasValue)
						{
							if (!string.IsNullOrWhiteSpace(FuseCP.Web.Services.Configuration.CertificateFile))
								LinuxServerFileSecurity.ValidatePrivateFile(FuseCP.Web.Services.Configuration.CertificateFile);
							if (!string.IsNullOrWhiteSpace(FuseCP.Web.Services.Configuration.KeyFile))
								LinuxServerFileSecurity.ValidatePrivateFile(FuseCP.Web.Services.Configuration.KeyFile);
						}

						LinuxServerServiceConfiguration.Validate(
							FuseCP.Web.Services.Configuration.Password,
							FuseCP.Web.Services.Configuration.HttpPort,
							FuseCP.Web.Services.Configuration.HttpsPort,
							FuseCP.Web.Services.Configuration.NetTcpPort.HasValue ||
							FuseCP.Web.Services.Configuration.HttpFile.HasValue ||
							FuseCP.Web.Services.Configuration.HttpsFile.HasValue ||
							FuseCP.Web.Services.Configuration.NetTcpFile.HasValue,
							builder.Configuration.GetValue<bool>("LinuxServer:AllowInsecureHttp"),
							FuseCP.Web.Services.Configuration.CertificateFile,
							FuseCP.Web.Services.Configuration.CertificatePassword,
							FuseCP.Web.Services.Configuration.KeyFile,
							FuseCP.Web.Services.Configuration.ApplicationUrls);
						if (builder.Configuration.GetValue<bool>("LinuxServer:LiveCertificateReload"))
						{
							if (!System.OperatingSystem.IsLinux())
								throw new PlatformNotSupportedException("Live certificate reload requires Linux.");
							ConfigureLiveCertificate();
						}
					}
					catch (Exception ex) when (ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
					{
						throw new LinuxServerConfigurationException(ex.Message, ex);
					}
				};
				args = args.Where(argument => !string.Equals(argument, linuxServiceArgument, StringComparison.Ordinal)).ToArray();
			}

			if (args.Any(argument =>
				string.Equals(argument, "--server-certificate-activation-service", StringComparison.OrdinalIgnoreCase)))
			{
				if (!System.OperatingSystem.IsWindows())
					throw new PlatformNotSupportedException("The Server certificate activation helper can only run on Windows.");

				WindowsServerCertificateActivator.RunAsService(args);
				return;
			}

			//if (!Debugger.IsAttached) Debugger.Launch();
			ConfigureProviderAssemblyResolver();
			PasswordValidator.Init();
			try
			{
				FuseCP.Web.Services.StartupCore.Init(args);
			}
			catch (LinuxServerConfigurationException ex)
			{
				Console.Error.WriteLine($"Linux Server configuration error: {ex.Message}");
				Environment.ExitCode = 1;
			}
		}

		private sealed class LinuxServerConfigurationException : Exception
		{
			public LinuxServerConfigurationException(string message, Exception innerException) : base(message, innerException) { }
		}

		[SupportedOSPlatform("linux")]
		private static void ConfigureLiveCertificate()
		{
			if (!FuseCP.Web.Services.Configuration.HttpsPort.HasValue)
				throw new InvalidOperationException("Live certificate reload requires HTTPS.");
			string password = FuseCP.Web.Services.Configuration.CertificatePassword;
			if (!string.IsNullOrEmpty(FuseCP.Web.Services.Configuration.KeyFile))
				password = File.ReadAllText(FuseCP.Web.Services.Configuration.KeyFile);
			var liveCertificate = new LinuxServerLiveCertificate(
				FuseCP.Web.Services.Configuration.CertificateFile, password);
			try { liveCertificate.GetCertificate(); }
			catch { liveCertificate.Dispose(); throw; }
			FuseCP.Web.Services.Server.CertificateSelector = liveCertificate.GetCertificate;
			FuseCP.Web.Services.Server.ConfigureApp += app =>
				app.Lifetime.ApplicationStopped.Register(liveCertificate.Dispose);
		}

		private static void ConfigureProviderAssemblyResolver()
		{
			if (providerResolverConfigured)
				return;

			providerResolverConfigured = true;
			providerAssemblyMap = BuildProviderAssemblyMap();

			AssemblyLoadContext.Default.Resolving += (context, assemblyName) =>
			{
				if (assemblyName == null || string.IsNullOrEmpty(assemblyName.Name))
					return null;

				if (assemblyName.Name.StartsWith("FuseCP.", StringComparison.OrdinalIgnoreCase))
				{
					if (providerAssemblyMap.TryGetValue(assemblyName.Name, out var assemblyPath) && File.Exists(assemblyPath))
						return context.LoadFromAssemblyPath(assemblyPath);

					return null;
				}

				// Allow specific provider dependencies that are not FuseCP.* but are shipped in provider folders.
				if (assemblyName.Name.Equals("Microsoft.Management.Infrastructure", StringComparison.OrdinalIgnoreCase)
					|| assemblyName.Name.Equals("Microsoft.Management.Infrastructure.Native", StringComparison.OrdinalIgnoreCase)
					|| assemblyName.Name.Equals("System.ServiceProcess.ServiceController", StringComparison.OrdinalIgnoreCase))
				{
					var providerDependencyPath = ResolveDependencyFromProviderRoots(assemblyName.Name);
					if (!string.IsNullOrEmpty(providerDependencyPath) && File.Exists(providerDependencyPath))
						return context.LoadFromAssemblyPath(providerDependencyPath);
				}

				return null;
			};
		}

		private static string ResolveDependencyFromProviderRoots(string assemblySimpleName)
		{
			foreach (var providerRoot in GetProviderProbeRoots().Where(Directory.Exists))
			{
				var directPath = Path.Join(providerRoot, assemblySimpleName + ".dll");
				if (File.Exists(directPath))
					return directPath;

				var nestedPath = Directory.EnumerateFiles(providerRoot, assemblySimpleName + ".dll", SearchOption.AllDirectories)
					.FirstOrDefault();
				if (!string.IsNullOrEmpty(nestedPath))
					return nestedPath;
			}

			return null;
		}

		private static Dictionary<string, string> BuildProviderAssemblyMap()
		{
			var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			var versionMap = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
			foreach (var providerRoot in GetProviderProbeRoots().Where(Directory.Exists))
			{
				foreach (var file in Directory.EnumerateFiles(providerRoot, "*.dll", SearchOption.AllDirectories))
				{
					var name = Path.GetFileNameWithoutExtension(file);
					if (!name.StartsWith("FuseCP.", StringComparison.OrdinalIgnoreCase))
						continue;

					Version version;
					try
					{
						version = AssemblyName.GetAssemblyName(file).Version ?? new Version(0, 0, 0, 0);
					}
					catch (System.Exception ex) when (!(ex is System.OutOfMemoryException) && !(ex is System.StackOverflowException) && !(ex is System.AccessViolationException))
					{
						continue;
					}

					if (!map.TryGetValue(name, out var existingPath))
					{
						map[name] = file;
						versionMap[name] = version;
						continue;
					}

					if (!versionMap.TryGetValue(name, out var existingVersion))
						existingVersion = new Version(0, 0, 0, 0);

					if (version > existingVersion)
					{
						map[name] = file;
						versionMap[name] = version;
					}
				}
			}

			return map;
		}

		private static IEnumerable<string> GetProviderProbeRoots()
		{
			var baseDir = AppContext.BaseDirectory;
			yield return Path.Join(baseDir, "bin", "Providers");
			yield return Path.Join(baseDir, "bin", "OS");
			yield return Path.Join(baseDir, "bin", "DNS");
			yield return Path.Join(baseDir, "bin", "Providers", "OS");
			yield return Path.Join(baseDir, "Providers");
			yield return Path.Join(baseDir, "OS");
			yield return Path.Join(baseDir, "DNS");
			yield return Path.Join(baseDir, "ProvidersLegacy");
			yield return Path.Join(baseDir, "netstandard");
		}
	}
}

#endif
