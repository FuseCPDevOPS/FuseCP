# FuseCP

[![Build](https://github.com/FuseCP/FuseCP/actions/workflows/deploy-release.yaml/badge.svg)](https://github.com/FuseCP/FuseCP/actions/workflows/deploy-release.yaml)
[![Test](https://github.com/FuseCP/FuseCP/actions/workflows/test-release.yaml/badge.svg)](https://github.com/FuseCP/FuseCP/actions/workflows/test-release.yaml)

FuseCP is a complete, open-source control panel for Cloud Computing Companies and IT Providers. It lets you provision and manage a full suite of hosted services across your infrastructure from a single web-based administration portal.

> FuseCP is the successor to SolidCP. It is free, open source, and actively developed.

**Website & downloads:** [www.fusecp.com](https://www.fusecp.com) · [Upstream GitHub releases](https://github.com/FuseCP/FuseCP/releases)

---

## What can FuseCP manage?
| Category | Services |
| -------- | -------- |
| **Web hosting** | IIS 10, FTP |
| **Databases** | SQL Server 2022, MySQL, MariaDB, SQLite, PostgreSQL |
| **Email & collaboration** | Microsoft Exchange SE & 2019, Mailenable, Smartermail |
| **Directory services** | Active Directory |
| **Remote access** | Microsoft RemoteApp / RDS, Guacamole (browser-based RDP/VNC/SSH) |
| **Virtualisation** | Hyper-V, Proxmox |
| **Billing integration** | WHMCS module included |

FuseCP uses a multi-tenant model, meaning one installation can serve multiple resellers and their end customers, each with their own isolated service quotas and hosting plans.

---

## Installing FuseCP
Download releases from the [upstream FuseCP GitHub releases page](https://github.com/FuseCP/FuseCP/releases). Use a stable release for production; prereleases are for evaluation and may include experimental packages.

### Windows

The universal installer is distributed as `FuseCP-Installer-Windows-x64.zip` and as
an Inno Setup package, `FuseCP-Installer-Setup-Windows-x64.exe`, which installs the same
bootstrap under `%ProgramFiles%\FuseCP\Installer` and requires administrator privileges.
Either file is the installer; the separate Portal, Core, and Agent archives are component packages, not the installer to launch.

1. Download the Windows x64 installer ZIP or the Inno Setup EXE from the selected upstream release.
2. For the .NET 10 installer, install both the x64
   [ASP.NET Core Runtime 10](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
   and **.NET Desktop Runtime 10**. The SDK is not required.
3. With the ZIP, extract the entire archive, then run `FuseCP.Installer.exe` for the
   graphical installer or `FuseCP.Installer.Console.exe` for command-line use. With the
   EXE, run the setup (it checks for the .NET runtimes first), then start *FuseCP Installer*
   from the Start-menu shortcut.
4. Follow the setup prompts to select and configure the required components.

See the [installer documentation](FuseCP.Installer/Sources/README.md) for
prerequisites, release-source settings, offline installation, and limitations.

The installer sets up three components on your Windows Server:

| Component | Role |
| --------- | ---- |
| **Portal** | The web-based administration interface (IIS) |
| **Core** | The business logic and database service |
| **Agent** | Runs on each managed host to execute provisioning actions |

All three can run on the same machine for small deployments, or be split across servers for larger environments.

The Windows Standalone Server setup embeds Core in the Portal and uses
separate Portal and Agent IIS sites. WebDAV Portal is optional and disabled
by default. Embedding does not automatically make Core web services
private; review their exposure and network access.

The Windows .NET 10 installer offers Portal certificates from Let's Encrypt,
the machine certificate store, a file, or a self-signed certificate. The
Let's Encrypt flow is experimental and has not been tested end to end.
Separate Windows Server installs default to self-signed HTTPS; HTTP without a
certificate is not recommended. For prerequisites, trust requirements and
validation limits, see the [installer documentation](FuseCP.Installer/Sources/README.md).

### Experimental Linux Agent packages

Linux Agent `.deb` and `.rpm` packages are available only in prereleases.
They install the Linux Agent component, not Portal or Core, and are
experimental; use them only on disposable test systems. Select the matching
package from an upstream prerelease:

* Debian/Ubuntu x64: `fusecp-agent_<version>_amd64.deb`
* RPM-based x86_64 distributions: `fusecp-agent_<version>_x86_64.rpm`

Install the downloaded package with the system package manager:

```sh
sudo apt install ./fusecp-agent_<version>_amd64.deb
```

```sh
sudo dnf install ./fusecp-agent_<version>_x86_64.rpm
```

On a fresh installation the services remain stopped and no Agent password
exists yet. Run `sudo fusecp-agent-setup` from an interactive root terminal to
configure the Agent; the command runs the setup wizard shipped inside the installed
Agent component (`/usr/lib/fusecp/agent/FuseCP.Agent --linux-server-setup`).
Setup writes the `/etc/fusecp/server` configuration, generates
and prints the one-time Agent password once, then enables and starts
`fusecp-agent.service` when systemd is running. The Linux Agent runs with
root privileges, so a compromise can give an attacker full host control.

### Supported platforms

* **Operating system**: Windows Server 2016 / 2019 / 2022 / 2025
* **Database**: SQL Server (Express or full), MySQL, MariaDB
* **.NET**: .NET Framework 4.8 (current release) — .NET 10 support in progress

---
## Getting started

After installation, open the FuseCP Portal URL in a browser. Log in with the administrator account created during setup.

From the portal you can:

1. **Add servers** — register your managed hosts under *Server* → *Servers*
2. **Create hosting plans** — define resource quotas under *System* → *Hosting Plans*
3. **Add resellers and customers** — provision accounts under *Account Management*
4. **Provision services** — assign web, mail, database, and other services to customer packages

Full administration documentation is available at [www.fusecp.com](https://www.fusecp.com).

---

## Production server authentication recovery

If a managed host starts returning `Invalid server request authentication`, the Core database credential and the server host password are out of sync. In production, fix the server host first, then reconcile the Core-side record.

1. Update the managed server's `appsettings.json` or `appsettings.hardened.json` so the `Agent:Password` value (the legacy `Server:Password` key is still read) matches the real server secret.
2. Recycle the server's IIS application pool or restart the service so the new password is loaded.
3. Run the recovery tool from a machine that can reach the Core database:

   ```powershell
   [pwsh|powershell] -File FuseCP/Tools/Recover-ServerCredential.ps1 `
     -ServerName "<Server Name>" `
     -Password "<server password>" `
     -Mode sha256 `
     -ConfigPath "FuseCP/Sources/FuseCP.WebPortal/Web.config"
   ```

   Use `-DryRun` first if you want to confirm the target server and connection string before writing changes. If the server stores a legacy plain password, use `-Mode sha1`; if it stores a SHA256-based secret, use `-Mode sha256`.

---

## Upgrading from SolidCP

FuseCP is a direct successor to SolidCP and maintains database and configuration compatibility. The upgrade path is covered in the installation documentation on [www.fusecp.com](https://www.fusecp.com).

---

## Support & community

* **Website**: [www.fusecp.com](https://www.fusecp.com)
* **Issues**: [GitHub Issues](../../issues)
* **Security vulnerabilities**: see [SECURITY.md](SECURITY.md) for responsible disclosure

---

## For developers and contributors

If you want to build FuseCP from source, contribute code, or understand the internal architecture, see:

| Document | Purpose |
| -------- | ------- |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Development workflow, build commands, and PR process |
| [TESTING_ENVIRONMENT.md](TESTING_ENVIRONMENT.md) | Local test environment setup |
| [AI_DIRECTIVES.md](.github/AI_DIRECTIVES.md) | Standards for AI-assisted contributions, CSS/LESS and DB schema rules |
| [AI_FUSECP_PLAYBOOK.md](.github/AI_FUSECP_PLAYBOOK.md) | Safe-first workflow for AI coding agents |
| [FuseCP.Core.Data/README.md](FuseCP/Sources/FuseCP.Core.Data/README.md) | EF database layer, migrations, and scaffolding |
| [PROCESS_STREAMLINING.md](PROCESS_STREAMLINING.md) | Tooling and process notes |

---

## License

FuseCP is released under the GNU General Public License v3. See [LICENSE](LICENSE) for details.

---

## Community standards

* [Code of Conduct](CODE_OF_CONDUCT.md)
* [Security Policy](SECURITY.md)
* [Contributing Guide](CONTRIBUTING.md)

---

## Component naming (2.0)

With the 2.0 release the two backend components were renamed to make their roles clearer:

| Before (≤ 2.0-beta) | Now |
| -------------------- | --- |
| Enterprise Server | **FuseCP Core** — business logic, database access, orchestration |
| Server / Server Agent | **FuseCP Agent** — provisioning actions on each managed host |

Project and assembly names follow the new scheme (`FuseCP.Core`, `FuseCP.Core.Data`, `FuseCP.Agent`, …).

Identities that change on upgrade:

| Area | Old | New |
| ---- | --- | --- |
| Windows install path | `C:\FuseCP\EnterpriseServer`, `C:\FuseCP\Server` | `C:\FuseCP\Core`, `C:\FuseCP\Agent` |
| Windows accounts | `FCPEnterprise`, `FCPServer-<host>` | `FCPCore`, `FCPAgent-<host>` |
| IIS users / sites / pools | `FuseCPEnterpriseServer`, site `FuseCP-EnterpriseServer`, pool `FuseCP Enterprise Server Pool` | `FuseCPCore`, site `FuseCP-Core`, pool `FuseCP Core Pool` (and the Agent equivalents) |
| Linux packages & units | `fusecp-enterprise` / `fusecp-server` deb/rpm, `fusecp-server*.service` | `fusecp-core` / `fusecp-agent`, `fusecp-agent*.service` |
| Config sections | appsettings `EnterpriseServer:` / `Server:`, web.config `FuseCP.server` | appsettings `Core:` / `Agent:`, web.config `FuseCP.agent` |
| Windows service names | host services inherited the assembly name | pinned to `FuseCP.Core` / `FuseCP.Agent`; activator service is `FuseCP.AgentCertificateActivator` |

Upgrading from a pre-rename installation is handled automatically where possible: the installer
recognizes pre-rename sites, services, packages, and install folders; old configuration keys and
connection values keep working through a one-release-cycle transition window; and database upgrades
rewrite stored task/controller type names via the `MigrateRenamedComponentVocabulary` EF migration.
A few identifiers are intentionally unchanged for stability: the `EnterpriseServer` connection-string
name, the database name/user, `FuseCP.CertificateSigner`, the legacy scheduler-service cleanup names,
and certificate/crypto key prefixes.

For Linux packages, remove the pre-rename package before installing the renamed one where your
distribution requires it.

---

## Architecture

FuseCP is organized into three primary layers:

| Layer | Description |
| ----- | ----------- |
| **Portal** | ASP.NET (WebForms, migrating to Core) front-end — user-facing web UI |
| **Core** | Business logic, database access (EF Core 9 / EF 6), and service orchestration |
| **Agent** | Execution agent that runs on managed hosts and carries out provisioning actions |

Source code is under `FuseCP/Sources/`. Build and deployment scripts are under `FuseCP/` and `tools/`.

---

## Prerequisites

| Requirement | Notes |
| ----------- | ----- |
| .NET 10 SDK | Required for Core-targeted builds and EF migrations |
| Visual Studio / MSBuild | Required for full orchestrated builds |
| Node.js / npm | Required for portal LESS → CSS compilation (`FuseCP/Sources/FuseCP.WebPortal/App_Themes/Default/Styles/`) |
| PowerShell (`pwsh` preferred, `powershell` supported) | Required for all tooling scripts |
| SQL Server Express (local) | Required for integration testing |
| IIS | Required for portal integration tests |

First-time full setup (elevated PowerShell):

```powershell
powershell -File FuseCP/Tools/bootstrap-test-environment.ps1 `
  -Install -RunAllProfiles -InstallSqlExpress -InstallIIS -InstallWsl
```

Check prerequisites only:

```powershell
[pwsh|powershell] -File FuseCP/Tools/check-test-environment.ps1 -Profile Unit
```

---

## Quick Start

### 1. Clone

```bash
git clone https://github.com/FuseCP/FuseCP.git
git submodule update --init --recursive
```

### 2. Start of day

```powershell
[pwsh|powershell] -File FuseCP/Tools/Start-Of-Day.ps1
```

### 3. Build (debug)

```powershell
# Full orchestrated build
FuseCP/build-debug.bat

# Or via the scripted validation entrypoint (recommended for CI-like local checks)
[pwsh|powershell] -File FuseCP/Tools/run-local-validation.ps1
```

### 4. Validate changed files only (fast loop)

```powershell
[pwsh|powershell] -File FuseCP/Tools/run-local-validation.ps1 -ChangedOnly -SkipIfNoChanges -DisableNuGetAudit
```

### 5. Deploy (debug, local)

```powershell
FuseCP/deploy-debug.bat
```

### 6. End of day

Run the VS Code task **Done for today** or:

```powershell
[pwsh|powershell] -File FuseCP/Tools/Done-For-Today.ps1
```

---

## Folder Structure

```
FuseCP/                         Build, deploy, and tooling scripts
  Sources/                      All C# / VB source code
    FuseCP.WebPortal/           Portal ASP.NET project
      App_Themes/Default/Styles/  LESS + compiled CSS theme files
    FuseCP.Core/    Business logic layer
    FuseCP.Core.Data/  EF database layer (Entities, Migrations, Config)
    FuseCP.Agent/              Server agent project
  Database/                     SQL install and update scripts
  Tools/                        PowerShell dev and CI tooling scripts
  Bin/                          Shared compiled output
FuseCP.Installer/               Universal installer sources and packaging
Languages/                      Localization resource files
tools/                          Third-party build tools (7-Zip, WebDeploy, etc.)
artifacts/                      Local build and session artifacts (gitignored)
```

---

## UI Theme Development (LESS/CSS)

All portal styling is authored in LESS source files — never edit `main.css` directly.

| File | Purpose |
| ---- | ------- |
| `main.less` | Main theme rules — colors, layout, component overrides |
| `Menus.less` | Navigation, menus, popup and grid rules |
| `defaultVariables.less` | Shared LESS variables (`@footer-bg`, Bootstrap overrides, etc.) |
| `defaultTheme.less` | Root entry point — imports all of the above |
| `main.css` | **Compiled output — do not edit** |

Recompile after editing any `.less` file:

```powershell
cd FuseCP/Sources/FuseCP.WebPortal/App_Themes/Default/Styles
npm run build:css
```

Commit both the `.less` source and the recompiled `main.css` together.

---

## Database Schema Changes (Entity Framework)

FuseCP uses EF Core 9 on .NET 10 and EF 6 on .NET Framework, with a single shared `DbContext` in `FuseCP.Core.Data`.

### Workflow

1. Edit Entity class(es) in `FuseCP/Sources/FuseCP.Core.Data/Entities/`.
2. Update Fluent API configuration in `Configuration/` for cross-DB type mapping if needed.
3. Create a migration:

   ```bat
   cd FuseCP/Sources/FuseCP.Core.Data
   MigrationAdd.bat
   ```

4. Review the generated files under `Migrations/`.
5. Also update `FuseCP/Database/update_db.sql` to keep the legacy SQL path in sync.

### Apply pending EF migrations to your local database

When code includes new entities/tables (for example `IpSecurityPolicies`), update your local DB before running the portal/server.

1. Open PowerShell in repository root.
2. Change directory to the EF data project.
3. Run `dotnet ef database update` with the provider/connection you use locally.

#### Finding your connection details

Your local database name and credentials are in `FuseCP/Sources/FuseCP.WebPortal/Web.config` under the `<connectionStrings>` section:

```xml
<add name="EnterpriseServer"
     connectionString="DbType=SqlServer;Server=(local);Database=YOUR_DB;uid=YOUR_USER;pwd=YOUR_PASSWORD;TrustServerCertificate=true"
     providerName="System.Data.EntityClient" />
```

Use those values (database name, uid, pwd) in the commands below.

#### Windows Integrated Authentication (recommended for local dev):

```powershell
Set-Location "FuseCP/Sources/FuseCP.Core.Data"
dotnet ef database update --framework net10.0 --context SqlServerDbContext -- "DbType=SqlServer;Server=(local);Initial Catalog=YOUR_DB;Integrated Security=True;TrustServerCertificate=true"
```

#### SQL Login authentication (if your local SQL instance uses SQL users):

```powershell
Set-Location "FuseCP/Sources/FuseCP.Core.Data"
dotnet ef database update --framework net10.0 --context SqlServerDbContext -- "DbType=SqlServer;Server=(local);Initial Catalog=YOUR_DB;Uid=YOUR_USER;Pwd=YOUR_PASSWORD;TrustServerCertificate=true"
```

Replace `YOUR_DB`, `YOUR_USER`, and `YOUR_PASSWORD` with the values from your `Web.config`.

#### Optional verification (shows migration chain known to EF):

```powershell
Set-Location "FuseCP/Sources/FuseCP.Core.Data"
dotnet ef migrations list --framework net10.0 --context SqlServerDbContext -- "DbType=SqlServer;Server=(local);Initial Catalog=YOUR_DB;Integrated Security=True;TrustServerCertificate=true"
```

If update fails with a login error, switch authentication mode (Integrated Security vs SQL login) and retry with credentials that can modify schema in the target database.

For scaffolding from an existing database or porting raw SQL changes, see the full guide in [`FuseCP/Sources/FuseCP.Core.Data/README.md`](FuseCP/Sources/FuseCP.Core.Data/README.md).

**Never edit EF model snapshot (`.cs`) files by hand** — always let `dotnet ef` maintain them.

---

## Validation Reference

```powershell
# Broadest (full build, all scopes)
[pwsh|powershell] -File FuseCP/Tools/run-local-validation.ps1

# Changed files only
[pwsh|powershell] -File FuseCP/Tools/run-local-validation.ps1 -ChangedOnly -SkipIfNoChanges

# Scoped (Portal, Enterprise, or Server)
[pwsh|powershell] -File FuseCP/Tools/run-local-validation.ps1 -Scope Portal

# After initial restore (skip restore for speed)
[pwsh|powershell] -File FuseCP/Tools/run-local-validation.ps1 -Scope Enterprise -NoRestore

# Machine-readable output for PR tooling
[pwsh|powershell] -File FuseCP/Tools/run-local-validation.ps1 -ChangedOnly -JsonOutputPath artifacts/validation/summary.json
```

> In scoped mode, `Portal` already builds `FuseCP.WebPortalAndCore.sln`; selecting both `Portal` and `Enterprise` does not run a redundant extra build.

---

## Governance

| Document | Purpose |
| -------- | ------- |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Development workflow, architecture overview, PR process |
| [AI_DIRECTIVES.md](.github/AI_DIRECTIVES.md) | Minimum standards for AI-assisted contributions, including CSS/LESS and DB schema rules |
| [AI_FUSECP_PLAYBOOK.md](.github/AI_FUSECP_PLAYBOOK.md) | Safe-first workflow and scope tips for AI coding agents |
| [TESTING_ENVIRONMENT.md](TESTING_ENVIRONMENT.md) | Local test environment setup and profiles |
| [SECURITY.md](SECURITY.md) | Vulnerability disclosure policy |
| [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) | Community standards |
| [PROCESS_STREAMLINING.md](PROCESS_STREAMLINING.md) | Tooling and process optimization notes |
| [CHANGELOG](CHANGELOG) | Release history |

