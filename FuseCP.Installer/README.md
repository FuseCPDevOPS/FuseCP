# FuseCP Installer

This directory contains the FuseCP universal installer: the executable that
downloads, unpacks, and configures the FuseCP components (Portal, Enterprise
Server, Server, Standalone setup, WebDAV Portal) on Windows and Linux hosts.

For the detailed operational documentation — prerequisites, release sources,
offline installation, Linux packaging, and publish workflow specifics — see
[Sources/README.md](Sources/README.md).

## Directory layout

| Path | Purpose |
| ---- | ------- |
| `Sources/` | All installer source projects (see below) |
| `Sources/FuseCP.Installer.sln` | Installer solution |
| `Sources/FuseCP.UniversalInstaller/` | Main executable project. Builds `FuseCP.Installer.exe` (WinForms app host, `net10.0-windows`) and, on portable Linux builds, the console entrypoint |
| `Sources/FuseCP.UniversalInstaller.Core/` | Shared installer engine: settings, per-component install logic (`Installer.*.cs`), release source routing (`Installer.ReleaseSource.cs`), HTTP/download helpers (`InstallerWebService/`), IIS and Linux systemd integration |
| `Sources/FuseCP.Setup/` | Setup assembly (`Setup2.dll`): per-component entry points (`StandaloneServer200`, `Portal200`, `EnterpriseServer200`, `Server200`, `WebDavPortal200`, `PortalEmbedded200`) that run inside a dedicated `AssemblyLoadContext` and drive the wizard steps from `BaseSetup` |
| `Sources/FuseCP.UniversalInstaller.Runtime/` | Network/runtime plumbing (settings persistence, web services, WMI, security helpers) |
| `Sources/FuseCP.UniversalInstaller.UI.WinForms/` | Graphical Windows wizard (default UI on Windows) |
| `Sources/FuseCP.UniversalInstaller.UI.Avalonia/` | Cross-platform GUI (fallback when WinForms is unavailable) |
| `Sources/FuseCP.UniversalInstaller.UI.Console/` | Console wizard (only supported UI on Linux) |
| `Sources/FuseCP.UniversalInstaller.Bootstrapper/` | Native app host (`FuseCP.Installer.exe`): verifies the required .NET runtimes are installed, then launches the managed installer |
| `Sources/FuseCP.UniversalInstaller.DotnetHost/` | Helper executable extracted and run in a separate `dotnet` process to enumerate and verify installed certificates in certificate stores (used under Mono/non-Windows runtimes) |
| `Sources/FuseCP.UniversalInstaller.Tests/` | Installer test project (MSTest) |
| `Sources/FuseCP.InstallPackages/` | Legacy installer-service packaging (Debian/RPM recipes). No longer built by CI; see its own README |
| `Sources/LinuxRelease/` | Linux release scripts (`build-enterprise-package.sh`, `build-portal-package.sh`, `build-server-packages.sh`, `build-embedded-portal.sh`, `build-installer-package.sh`, `build-release-assets.sh`) called by the Build, Test, and Publish workflows, plus `provision-enterprise.sh` — the idempotent service-account, multi-database (local/remote PostgreSQL, MySQL, MariaDB, SQL Server, SQLite), schema, and systemd provisioning script bundled into the Enterprise deb/rpm payload and invoked by its postinst/prerm hooks — and `provision-portal.sh` — the standalone Portal provisioning script (service account, Enterprise server location in `SiteSettings.config`, systemd lifecycle) |
| `Sources/LinuxServer/` | Linux Server packaging support: systemd units, setup scripts, package tests |
| `Sources/LinuxPortal/` | Linux embedded-Portal bundle script |
| `Sources/Release.json` | Component catalog (codes, filenames, `Setup2.dll` entry types) embedded in the release manifest |
| `Sources/VersionInfo.cs` | Version information linked into the installer and setup projects |
| `Lib/` | Local NuGet package source referenced via `RestoreSources` (`PortableCostura.Fody`, `Ionic.Zip.Reduced`, `Microsoft.Web.*` assemblies). Do not delete: the Setup and UniversalInstaller projects fail to restore without it |

## How the installer works

### Startup

1. The user runs `FuseCP.Installer.exe` (Windows) or the console entrypoint.
   On Windows the executable is a native app host from
   `FuseCP.UniversalInstaller.Bootstrapper` that checks that the required
   .NET runtimes (ASP.NET Core Runtime 10 and .NET Desktop Runtime 10, or the
   .NET 10 runtime on Linux) are installed and re-launches the managed entry
   point if they are not.
2. `FuseCP.UniversalInstaller.Program.Main` initializes the
   `AssemblyLoader`, which extracts all dependency assemblies and native
   libraries embedded in the executable (embedded via Fody/PortableCostura with
   `EmbedReferences=true`) into a per-run temporary folder and wires them into
   a custom `AssemblyLoadContext`. This is why the distributed installer is a
   small set of files rather than a folder full of DLLs.
3. The exe dispatches on arguments before the main UI: special Linux maintenance
   flags (`--linux-signer-runtime-watch|recover|check`), `-linux-server-setup`,
   and emergency modes (`-emergency=help`,
   `-emergency=recover-server-credential -serverId=...`). These bypass the
   assembly loading and run standalone tooling (e.g. credential recovery via
   `FuseCP/Tools/Recover-ServerCredential.ps1`).
4. Otherwise `Installer.StartMain()` selects the UI (WinForms by default on
   Windows; console on Linux; `-ui=winforms|avalonia|console` overrides; GUI
   flags are rejected on Linux), applies `-unattended=` / `-action=` arguments,
   and runs the wizard.

### Installing a component

1. The wizard collects component settings (install path, web site settings,
   certificate, service accounts, database choice, etc.) and persists them in
   `installer.settings.json` next to the executable (`InstallerSettings` in
   `FuseCP.UniversalInstaller.Core`).
2. The installer resolves the component from the configured release source —
   GitHub releases (`Installer.GitHubUrl`, default `https://github.com/FuseCP/FuseCP`),
   the planned stable mirror, an offline bundle (`-offline`), or a local test
   package — and downloads the component package and its `Setup2.dll` loader.
3. `Setup2.dll` is loaded into an isolated `AssemblyLoadContext` and its entry
   class (for example `FuseCP.Setup.StandaloneServer200` or
   `FuseCP.Setup.Portal200`, selected by `installerType` in the release
   manifest) is invoked with the serialized settings as JSON. Each setup class
   derives from `BaseSetup`, which implements the `Install`, `Setup`, `Update`,
   and `Uninstall` actions on top of the shared installer engine
   (`Installer.InstallPortal`, `Installer.InstallEnterpriseServer`,
   `Installer.InstallServer`, ...).
4. The engine performs the actual work: unpacking the component, creating the
   web site (IIS on Windows, systemd service on Linux), configuring
   certificates (self-signed, existing, or Let's Encrypt), provisioning service
   accounts and databases, and registering components so updates and
   reconfiguration can find them.
5. Platform support differs by design: the Windows path supports the full
   wizard (IIS, firewall, PowerShell-based certificate signer integration);
   the Linux path is console-only, runs the Server as root, and relies on
   systemd. See `Sources/README.md` for the full list of supported scenarios
   and caveats.

### Build and test

Build the Windows installer (default target):

```powershell
dotnet build FuseCP.Installer\Sources\FuseCP.UniversalInstaller\FuseCP.UniversalInstaller.csproj
```

Build the portable Linux console installer (development only; requires the .NET
10 runtime on the target host):

```powershell
dotnet build FuseCP.Installer\Sources\FuseCP.UniversalInstaller\FuseCP.UniversalInstaller.csproj -p:InstallerTargetFramework=net10.0 -p:EmbedReferences=false -p:UseAppHost=false -p:InstallerConsoleOnly=true
```

Run the installer tests:

```powershell
dotnet test FuseCP.Installer\Sources\FuseCP.UniversalInstaller.Tests\FuseCP.UniversalInstaller.Tests.csproj
```

CI builds and publishes the installer through
`.github/workflows/test-release.yaml`, `deploy-release.yaml`, and
`publish-release.yaml`; the `LinuxRelease/` scripts are the single source of the
Linux packaging recipes used by all of them.