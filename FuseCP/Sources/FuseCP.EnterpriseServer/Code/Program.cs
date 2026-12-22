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

namespace FuseCP.EnterpriseServer
{
	public static class Program
	{

		public static void Main(string[] args)
		{
			if (args.Length > 0 &&
				string.Equals(args[0], "--linux-certificate-signer-service", System.StringComparison.OrdinalIgnoreCase))
			{
				if (!System.OperatingSystem.IsLinux())
					throw new System.PlatformNotSupportedException("The Linux certificate signer service can only run on Linux.");
				LinuxServerCertificateSigner.RunAsService(args[1..]);
				return;
			}
			if (args.Length > 0 &&
				string.Equals(args[0], "--linux-certificate-signer-setup", System.StringComparison.OrdinalIgnoreCase))
			{
				if (!System.OperatingSystem.IsLinux())
					throw new System.PlatformNotSupportedException("Linux certificate signer setup can only run on Linux.");
				if (args.Length != 1)
					throw new System.InvalidOperationException("Linux certificate signer setup does not accept command-line arguments.");
				LinuxServerCertificateSignerSetup.RunInteractive();
				return;
			}
			if (args.Length > 0 &&
				string.Equals(args[0], "--linux-certificate-signer-provision", System.StringComparison.OrdinalIgnoreCase))
			{
				if (!System.OperatingSystem.IsLinux())
					throw new System.PlatformNotSupportedException("Linux certificate signer provisioning can only run on Linux.");
				if (args.Length != 1)
					throw new System.InvalidOperationException("Linux certificate signer provisioning does not accept command-line arguments.");
				LinuxServerCertificateSignerSetup.ProvisionFromStandardInput();
				return;
			}
			if (args.Length > 0 &&
				string.Equals(args[0], "--linux-certificate-signer-standalone-setup", System.StringComparison.OrdinalIgnoreCase))
			{
				if (!System.OperatingSystem.IsLinux())
					throw new System.PlatformNotSupportedException("Linux certificate signer standalone setup can only run on Linux.");
				string autoPassphraseFile = null;
				const string autoPrefix = "--auto-passphrase-file=";
				if (args.Length > 2 || (args.Length == 2 && !args[1].StartsWith(autoPrefix, System.StringComparison.OrdinalIgnoreCase)))
					throw new System.InvalidOperationException(
						"Linux certificate signer standalone setup accepts only --auto-passphrase-file=<path> as an optional argument.");
				if (args.Length == 2)
				{
					autoPassphraseFile = args[1][autoPrefix.Length..];
					if (string.IsNullOrWhiteSpace(autoPassphraseFile))
						throw new System.InvalidOperationException("The automatic passphrase backup path must not be empty.");
				}
				FuseCP.UniversalInstaller.LinuxCertificateSignerSetup.Run(autoPassphraseFile);
				return;
			}
			if (args.Length > 0 &&
				string.Equals(args[0], "--certificate-signer-service", System.StringComparison.OrdinalIgnoreCase))
			{
				if (!System.OperatingSystem.IsWindows())
					throw new System.PlatformNotSupportedException("The Windows certificate signer service can only run on Windows.");
				WindowsServerCertificateSigner.RunAsService(args[1..]);
				return;
			}

            //if (!Debugger.IsAttached) Debugger.Launch();
            UsernamePasswordValidator.Init();
            //Web.Clients.CertificateValidator.Init();
			//Web.Clients.AssemblyLoader.Init(null, null, false);
            Web.Services.Server.ConfigurationComplete = () => Web.Services.Configuration.SchedulerEnabled = true;
			Web.Services.Server.ConfigureBuilder = builder => builder.Services.AddHostedService<Code.ScheduleWorker>();
			Web.Services.StartupCore.Init(args);
        }
    }
}

#endif
