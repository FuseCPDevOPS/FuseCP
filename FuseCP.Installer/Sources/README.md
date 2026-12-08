# Installer

There is a programmers introduction video about the Installer on youtube [here](https://youtu.be/P1YzOntzIVk).

## Windows prerequisites

The Windows x64 installer is framework-dependent. Before running it, install
both the x64 **ASP.NET Core Runtime 10** and **.NET Desktop Runtime 10** from
the [.NET 10 downloads page](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
The ASP.NET Core Runtime includes the .NET Runtime; the SDK is not required.
Verify both `Microsoft.AspNetCore.App` and `Microsoft.WindowsDesktop.App` 10.x
appear in `dotnet --list-runtimes`. Extract the complete installer archive
before starting `FuseCP.Installer.exe`.
If a required runtime is missing, Windows displays a .NET installation dialog.
For command-line and emergency modes, use `FuseCP.Installer.Console.exe` instead.

The installer defaults to its Windows target. To build the portable installer
and setup assemblies for development, run:

```powershell
dotnet build FuseCP.Installer\Sources\FuseCP.UniversalInstaller\FuseCP.UniversalInstaller.csproj -p:InstallerTargetFramework=net10.0 -p:EmbedReferences=false -p:UseAppHost=false
```

This portable build is not yet a tested Linux or macOS installation package.
The Linux interface is console-only. To exclude the graphical installer
dependency from a portable development build, add `-p:InstallerConsoleOnly=true`
when building both the installer and setup assemblies. This portable build does
not itself create a Linux Server package or add published release assets.
The Linux CI job publishes a framework-dependent `linux-x64` console installer,
includes the Unix OS provider plugin, and checks startup. This still does not
test Server installation, provider functionality, or any of the requested
distributions.
It requires the .NET 10 runtime; it is not an installable package.
Server can also be cross-published for `linux-x64` without building the Windows
OS providers. The publish includes the Unix, Apache, vsftpd, BIND, PowerDNS,
MySQL, MariaDB and AWStats provider assemblies; their Linux behavior remains
untested. Local Server configuration files are excluded from this output. It is
not a distributable package: separate protected configuration and provider
validation are still required. Publish to a new empty directory; `dotnet publish`
does not remove configuration left by an earlier build.
When the generated installer `VersionInfo.cs` is absent, the universal installer
uses the shared version file from `FuseCP/Sources`.

The initial Linux Server packaging is intended to run Server as root so that
existing providers can perform privileged host operations. A compromised Server
could therefore take full control of the host. Restrict network access to trusted
Enterprise hosts and use authenticated, encrypted connections; these measures do
not eliminate the risk. Linux Portal must run under an unprivileged account.
The experimental Portal systemd unit uses a private runtime directory for .NET
named synchronization objects. For Portal URLs, `localhost` and loopback IP
addresses bind to loopback; other configured hostnames still bind all
interfaces and require firewall restrictions.
An experimental, uninstalled Server systemd unit and startup guard exist for
development only. In service mode, the configuration directory and its
`appsettings*.json` files must be root-owned and inaccessible to other users;
certificate and password files must also be root-owned and private. Symlinks,
hard-linked files, and group- or world-writable ancestors are rejected. The
experimental console command `FuseCP.Installer -linux-server-setup` requires an
interactive root terminal and an already-installed Server payload. It creates a
new `/etc/fusecp/server` configuration, never overwrites an existing one, and
offers self-signed HTTPS, an existing PFX, or explicitly confirmed HTTP. For a
self-signed certificate, transfer `server.crt` securely to Enterprise and
verify the displayed SHA-256 fingerprint. A failed setup may leave a private
partial configuration for an administrator to inspect; it does not start or
enable the service. Installed package ownership is not yet validated. The
Server listener binds all interfaces even when a hostname is specified; enforce
access limits with a firewall. Prototype Debian and RPM packages leave all services stopped on first
installation. On upgrade, they restart Server and activator services only if
each was running. The Server package no longer installs or owns the certificate
signer. Its upgrade hooks stop and disable only the legacy signer unit when
systemd reports that the unit came from the old Server package; they never
restart it. Enterprise-owned signer units are left alone. Removing the Server
package does not stop or disable the Enterprise signer. Root-managed Server
configuration and CA state are preserved. These packages are not ready for
distribution: third-party notices still need review, and real systemd upgrades,
dependency resolution, Fedora SELinux, and target distributions have not been
validated.
The **Build** workflow (`deploy-release.yaml`) can also be run manually with
`linux_test_only` selected to build experimental Debian and RPM Server packages
as a separate Actions artifact. It includes SHA-256 checksums and a warning;
these are not published release assets and are intended only for disposable
test machines.
Package metadata encodes prerelease identifiers to preserve SemVer ordering in
both package managers. Artifact filenames use the release version, except that
versions longer than 200 characters use its SHA-256 digest instead.
Enterprise code enables managed Linux Server certificate issuance, activation,
scheduled renewal, and administrator-confirmed fingerprint import. Public
recovery remains unavailable. On systemd Linux, Enterprise setup creates a
dedicated non-root `fusecp-enterprise` service account by default and installs
the Enterprise web service as `fusecp-enterpriseserver.service`, rather than
hosting Enterprise in the shared ASP.NET Core service. A prior `root` account
selection is migrated to the dedicated account; removal preserves that account
until an administrator confirms it is unused. Enterprise setup also installs
the protected signer unit and root-only setup command at
`/usr/local/sbin/fusecp-certificate-signer-setup`. The signer unit is disabled
and stopped; setup does not create CA state or start/enable the signer.

The signer and Enterprise service must run on the same Linux host. Run
`sudo fusecp-certificate-signer-setup` after Enterprise installation. Setup
requires the Enterprise service to use an explicit non-root account, creates a
dedicated non-root signer account and socket group, and writes the signer UID
and CA thumbprint into an Enterprise unit drop-in. It configures the Enterprise
process with the socket group without changing the account's global group
membership. Setup requires systemd 250 or newer and `systemd-creds`; it never
enables, starts, or restarts services. Review the result, restart Enterprise so
it receives the new environment and group, then enable/start
`fusecp-certificate-signer.service` when ready.

Setup prompts for a confirmed CA passphrase (32-1024 UTF-8 bytes). The CA key
is stored only as encrypted PKCS#8 (PBES2/PBKDF2-HMAC-SHA384/AES-256-CBC);
systemd receives the passphrase through a credential encrypted with the
explicit host key (`systemd-creds --with-key=host`). Keep an offline backup of
`/etc/fusecp/certificate-authority/authority.crt` and the encrypted
`authority.pk8`, and store the CA passphrase separately in an offline password
manager. `password.cred` is tied to the host's systemd credential key and is
not a portable backup. On host replacement, an administrator must restore and
verify the CA material, recreate the host-encrypted credential, confirm the
Enterprise UID and thumbprint, and review pending certificate operations before
resuming service. Setup refuses to overwrite existing or partial state; inspect
and recover such state manually rather than rerunning setup blindly.

Signer provisioning and the Enterprise-owned systemd units do not have a
disposable-target end-to-end validation yet. Real systemd credential delivery,
package installation/upgrade behavior, enrollment, interrupted-operation
recovery, and scheduled renewal with live reload still require validation on a
disposable target system. Self-signed HTTPS and certificate pin tests do not
validate managed enrollment or renewal.
The current Enterprise-owned unit/setup-command tests pass 4/4 under WSL.
Package lifecycle tests and Debian/RPM version-build fixture archives also
pass with the signer excluded from the Server package and legacy signer
migration covered. Separate CA provisioning tests simulate account, systemd,
and credential commands. These fixtures do not validate real host credential
delivery or actual package installation.
The experimental Linux OS provider supports CSR creation, private-key deletion,
address discovery, and identified activation calls. The Server package includes
an experimental activator unit that uses a root-only Unix socket and authenticates
both peers as root. It is not started or enabled by the package or setup. Any
root process has the same authority as Server; this does not protect against a
compromised root process. Setup offers an optional HTTPS live-reload setting for
testing; existing installations are not changed. The Enterprise activation
flow calls the identified helper protocol. Package and root-only setup
provisioning now exist, but real systemd, crash-recovery, and end-to-end
validation are still required. Administrators must not replace the configured
PFX or coordination files concurrently with certificate operations.
The key prototype stores Server
keys as unencrypted PKCS#8 files protected by
root-only filesystem permissions; it must not be used for CA keys. The experimental
`LinuxServer:LiveCertificateReload` setting is disabled by default. When enabled
for HTTPS, replace the configured PFX atomically using the existing password;
new TLS connections load the replacement without restarting Server. Invalid or
unsafe replacements cause new handshakes to fail rather than silently retaining
the old certificate. Managed enrollment still requires a protected Linux CA signer
and verified activation and rollback.

Fresh SQL Server database installation verifies that the bundled baseline
records a contiguous prefix of the current EF migration chain, then applies the
remaining migrations at install time. The baseline is not a complete schema by
itself, so older test bundles that only run the bundled script must not be used
for fresh SQL Server installations.
The installer test suite includes an opt-in `SqlServerIntegration` test that
creates and removes a uniquely named database; set
`FUSECP_TEST_SQLSERVER_CONNECTION` to a disposable SQL Server master connection
string to run it. This verifies database creation and migrations, not the full
Portal/Enterprise installation flow.
On Windows, a fresh .NET 10 Enterprise installation refuses to proceed if the
legacy standalone scheduler service exists; it does not remove that service.
On installation rollback, the installer removes only databases whose creation
was confirmed and SQL Server logins whose creation was confirmed. Other
partial resources, including SQLite files and MySQL/MariaDB users, are retained
for an administrator to inspect and remove manually if appropriate. Do not
allow another process to replace the database or login during installation
or rollback. A failed database command can have an uncertain outcome; never
delete an existing database or login merely because installation failed.
Uninstall has separate database-removal behavior. Installer logs and configuration may contain
sensitive information and must be protected and sanitized before sharing.

## Portal deployment and certificates

The experimental fresh-install package combines the .NET 10 Portal with
Enterprise Server embedded in the same process. A disposable Windows/SQL Server
installation and Portal sign-in have been manually verified; this does not
validate upgrade, setup, uninstall, or production deployment.
The standard Portal installer expects an existing Enterprise installation when
embedding. A separate experimental fresh-install path provisions an embedded
Enterprise database on SQL Server, without creating an Enterprise IIS site.
The scheduler runs in the embedded Portal process.

The **Build** and **Test** workflows attempt to build an experimental Linux
embedded-Portal offline bundle. The current publish is incomplete and the
bundle job fails closed until the Portal module assembly, login markup, and
WebForms configuration are supplied. Do not use previously built Linux
embedded-Portal bundles for deployment. A completed bundle contains the console installer,
the Unix OS provider plugin under `Providers/OS`, the embedded-dependency
`Setup2.dll` loader archive, and a Linux Portal/Enterprise component archive.
Nested installer payload files are included in `SHA256SUMS`. The bundle is
delivered only as a short-lived Actions artifact; it is not included in
published releases.
The bundle uses the `portal-embedded` component entry and runs the installer
with `-offline` from the extracted bundle directory. Linux supports the
systemd fresh-install path and the listed Enterprise database providers in
code, but provider migrations and actual installations are not certified.
Button-only console menus with two to nine options display number shortcuts
when they fit the terminal: press a displayed number to select that option.
Forms containing text fields or checkboxes continue to use Tab, arrow keys,
Space, and Enter so that typing numbers into fields is unaffected. On Linux,
fields and focused buttons use a dark-blue background for readability on
eight-color terminals such as `TERM=xterm`. Enter in a text field advances
with Next when that button is available and no other default is specified.
The bundle builder rejects publishes missing the Portal module assembly,
login markup, `Web.config`, `App_Data/SiteSettings.config`, or `Default.aspx`.
These presence checks do not validate session configuration or sign-in.
The installer checks the latter two files before creating resources. Linux
configuration is applied in the `bin_dotnet` content root, which is also
explicitly configured as WebForms' physical content root. After starting the
Linux Portal service, the installer verifies that it remains running; an
immediate startup exit fails the service-install step and removes the failed
unit. This check does not certify a complete installation.
Use only a disposable Linux host. The Portal and embedded Enterprise share the
unprivileged `fusecp-portal` service identity; Server remains separately
privileged. The certificate signer is provisioned as a separate non-root
service and requires the documented administrator setup step. Reconfiguration,
upgrade, and uninstall remain unsupported.
Only a fresh interactive installation is supported; reconfiguration, upgrade,
and uninstall are not. Use new disposable installation and database resources,
and inspect retained partial resources after a failure. On Windows, the fresh
path refuses existing Portal IIS sites or its application pool. On Linux, it
refuses an existing Portal systemd unit. Do not create or
replace those resources concurrently with installation. Select a Portal
installation path that does not already exist, including as an empty folder.
Separate Portal and Enterprise sites, whether on the same host or different
hosts, remain supported deployment goals and require their own testing.
Embedding Enterprise does not eliminate the separate Server component or its
authentication and transport requirements.

The Windows **Standalone Server Setup** also embeds Enterprise in the Portal
and creates separate Portal and Server IIS sites. For a fresh standalone
installation, the WebDAV Portal is optional and disabled by default; selecting
it adds a third site for its file-access features and requires a complete
WebDAV Portal in the standalone package. The default orchestrated build does
not currently build WebDAV; selecting it with an incomplete package fails
before installation. The installer records the
choice in `.fusecp-standalone-webdav` under the standalone installation root.
Keep this marker with the installation. For older installations without a
marker, the installer detects the existing WebDAV IIS site; it refuses
ambiguous site names. Setup and updates retain the existing selection, rather
than removing a WebDAV site or enabling one implicitly. If an unselected
WebDAV directory is present, the update stops for administrator inspection.
Standalone setup and upgrade of this option have not been tested end to end.

Embedding removes the separate Enterprise IIS site, but does not by itself
guarantee that Enterprise endpoints are private. Standalone configuration
currently allows Enterprise web services to be exposed through the Portal;
review that setting and network access. The Portal and Enterprise also share a
process and identity, so a compromise of that process affects both.

A public Portal certificate protects browser-to-Portal traffic. When Enterprise
is separate, Portal-to-Enterprise traffic also needs HTTPS with certificate
chain and hostname validation; a Portal certificate alone does not provide it.
Configure the Portal's Enterprise URL with a hostname covered by the
Enterprise HTTPS certificate. The Portal host must trust its issuing CA:

- A public CA is normally already trusted; verify the complete chain.
- For a private CA, obtain its public root certificate through a trusted
  channel and install it in the Portal host's trusted root store. Provide any
  required intermediate certificates to complete the chain.
- For a self-signed Enterprise certificate, verify its fingerprint through a
  trusted channel and explicitly trust that public certificate on the Portal
  host. Plan to update that trust when the certificate is replaced.

On Windows, use the machine certificate stores accessible to the Portal IIS
application pool. Install only verified public certificates, never a CA
private key. Do not disable certificate validation to make a connection work.
Embedded Enterprise is called in-process and does not need a separate
Portal-to-Enterprise HTTPS certificate; Portal still needs its own HTTPS
certificate. The Enterprise HTTPS certificate is distinct from the private CA
signing certificate used to issue managed Server certificates. Separate-site
HTTPS installation and validation remain untested end to end.

SQL Server connections currently trust its certificate permissively; use an
isolated test database until SQL certificate validation is addressed.

On Windows, new .NET 10 Server installs default to HTTPS with an installer-
generated self-signed certificate. The certificate wizard also offers an
existing/manual certificate and a **No certificate** option; no-certificate
mode switches the Server URLs to HTTP and is not recommended because traffic
is unencrypted. Obtain the self-signed certificate fingerprint through a
trusted channel and pin it when adding the Server in Enterprise.

The Windows Universal Installer bundles PowerShell 7 integration scripts for
the Enterprise certificate signer and Server IIS activator. Enterprise uses a
separate signer Windows service, never its IIS application-pool identity; the
installer offers an optional dedicated local account for interactive setup and
uses the virtual service account in unattended setup. Existing CA metadata and
certificates are checked before bootstrap, and an existing CA is not rotated.
The installer refuses partial or mismatched CA state instead of silently
reinitializing it. .NET 10 Windows certificate integration requires PowerShell
7. Fresh bootstrap, upgrades, service recovery, and clean-install end-to-end
validation remain incomplete; inspect retained services and CA state after a
failed installation. Do not rely on this flow for production.

Fresh Windows .NET 10 Portal installs offer Let's Encrypt by default, an
installed certificate, a certificate file, or a self-signed certificate.
In the graphical wizard, **Certificate Store** includes a picker for installed
certificates in `LocalMachine\My`. The console wizard accepts a store lookup:
use `LocalMachine`, `My`, `FindByThumbprint`, and the certificate thumbprint.
The installed certificate must have a private key, be currently valid, match
the Portal hostname, and permit TLS server authentication. It is bound
without exporting its private key; ensure HTTP.sys can access the key and
clients trust the complete certificate chain.

The Let's Encrypt option is **experimental and not validated end to end**.
It requires PowerShell 7, an externally resolvable Portal hostname, a contact
email address and explicit acceptance of the
[subscriber agreement](https://letsencrypt.org/repository/). HTTP-01 requires
public port 80 to reach the host for both issuance and renewal; the
self-hosted challenge listener can conflict with existing listeners. The
installer uses a dedicated win-acme client and renewal task and updates the
selected Portal IIS binding. Monitor the task, win-acme logs and certificate
expiry. Failures are reported without switching to another certificate.
After a failure, inspect the IIS site, scheduled task and protected
`%ProgramFiles%\FuseCP-Portal-ACME` directory before an administrator decides
how to recover; the installer refuses to overwrite an existing ACME directory
or task. Do not remove or replace these resources while renewal is running.
Actual issuance, automatic renewal, failure recovery and upgrade/uninstall
have not been validated; do not rely on this flow for production. DNS-01
remains future work.

For a Windows Server installation using an installer-generated self-signed
certificate, the setup completion log displays its SHA-256 fingerprint and a
copy is saved to
`%ProgramData%\FuseCP\ServerCertificateFingerprint\server-certificate-fingerprint.txt`,
in a dedicated folder whose write access is restricted to SYSTEM and
Administrators.
Obtain the fingerprint through a trusted channel and enter it in the
Portal's add-server page. Enterprise Server is configured to pin that
certificate. Focused local WCF HTTPS tests confirm that the matching
certificate is accepted and the Server password is sent within TLS, while a
mismatching pin is rejected before the peer receives application data.
Server registration and updates verify the shared password using an
authenticated, read-only Server request. If the Server's authentication
capabilities cannot be determined, the operation fails rather than accepting
unverified credentials. Compatibility with older Servers that lack capability
discovery has not been validated.
Private-CA enrollment and guarded IIS activation are implemented for pinned,
non-virtual Windows Servers, and a local end-to-end activation has been
verified. The CA root is not installed into Windows trust stores automatically,
so unpinned chain validation is not yet available. Automatic renewal,
protected CA backup and recovery, and clean-install validation remain
incomplete; do not rely on this flow for production. See the
[implementation progress](../../SERVER_CA_IMPLEMENTATION_PROGRESS.md).

Release discovery uses exactly one source. The default is GitHub releases at
`https://github.com/FuseCPDevOPS/FuseCP`. Set `Installer.GitHubUrl` in
`installer.settings.json` to `https://github.com/FuseCP/FuseCP` when releases
move to the main project. GitHub discovery excludes prereleases by default.
In the Windows installer, select **Application Settings**, check **Include
prereleases**, and save. Then select **Components** and click **View Available
Components** to refresh the list. Prereleases may be unstable. Alternatively,
set `Installer.IncludePrereleases` to `true` in `installer.settings.json` next
to the running installer executable. The runtime configuration file
`FuseCP.Installer.runtimeconfig.json` is not the installer settings file.

To explicitly select the stable mirror instead, set
`Installer.ReleaseSource` to `StableMirror` in `installer.settings.json`
(`GitHub` selects GitHub). The mirror never offers prereleases, even when
`IncludePrereleases` is true, and may be older than GitHub. There is no
automatic fallback between online sources or to the legacy installer service.
The Windows source selection UI is not implemented yet.

## Offline installation

For servers without internet access, the installer can install from an
**offline bundle**: a folder containing one release's `release.json` manifest
next to the component packages it describes. On a connected machine, download
the release assets (`release.json`, the component packages, `SHA256SUMS`, and
`FuseCP-Installer.zip`) from the official GitHub release into one folder,
verify the files against `SHA256SUMS` obtained through a trusted channel, and
transfer the folder to the target server.

Offline mode activates in either of two ways:

- Automatically, when a `release.json` manifest sits in the same folder as the
  running installer executable (the layout produced by downloading the release
  assets next to the extracted installer archive).
- Explicitly, with `-offline` (bundle folder = installer folder) or
  `-offline=<path>` on `FuseCP.Installer.exe` or
  `FuseCP.Installer.Console.exe`. `Installer.ReleaseSource` can also be set to
  `OfflineBundle` in `installer.settings.json`.

Every package is verified against the manifest's SHA-256 checksums before
extraction, exactly as for online sources. The bundled manifest itself is only
as trustworthy as the way the bundle was obtained, so always verify the
transferred files against the officially published `SHA256SUMS`. The offline
bundle cannot be combined with the developer-only `-local-package-test` or
`-local-setup-test` options. The Windows runtime prerequisites above must be
downloaded and installed manually on an offline server.

GitHub component packages require `fullSha256` and, when an update package is
used, `updateSha256` in the component's `release.json` entry. Each value is the
64-character hexadecimal SHA-256 of the corresponding archive or file. The
installer checks the complete download before extracting it; missing or
incorrect checksums cause the download to fail. Release publishing generates
these fields. Manifest entries are identified by their `code` and release
version; newly published manifests omit the unused numeric `id` field. Older
manifests containing an `id` remain readable. Automatic installer self-update is
disabled until it can retain release identity and verify its downloads; install
a newly downloaded installer manually instead. Existing legacy component
versions must be present in the selected source to run their setup or uninstall
package. Checksums from the release source detect corruption but do not
independently authenticate a compromised release source.

The planned stable mirror uses `https://download.fusecp.com/releases/`. Its
`latest.json` index contains a stable tag, for example
`{"version":"v2.0.0"}`. The corresponding immutable `v2.0.0/` directory
contains the release's `release.json` and named packages. Publish the complete
version directory before atomically replacing `latest.json`; never republish a
version directory with different contents. The mirror client validates the
stable tag, manifest identity, package names, and package SHA-256 checksums.
No real stable release or mirror deployment has yet been validated end to end;
do not deploy the mirror for installer use yet.

## Publishing a release

After the workflow is merged into the default branch, open **Actions → Publish
release → Run workflow**, select a trusted branch, and enter a version such as
`2.0.0-beta.1` or `2.0.0`. An optional `v` prefix is accepted. Prerelease
versions are marked as GitHub prereleases automatically; plain versions are
stable. Build metadata (`+...`) is not supported, and each numeric component
must be at most 65534 to fit the assembly version.

The workflow builds the selected commit, runs installer tests, creates the
experimental embedded-Portal package from the Portal, Enterprise, and Setup
archives, checks the packages, and generates `release.json` and `SHA256SUMS`
with package checksums. The experimental Windows/SQL Server-only component is
listed in both stable and prerelease manifests; its release listing does not
add reconfiguration, upgrade, or uninstall support. It then creates
the tag and a draft release, uploads the assets, and publishes the draft. It
will not overwrite an existing tag. If publishing fails after the tag is
created, inspect the tag and any draft release before retrying.

Currently the workflow produces Windows x64 full packages and an installer archive,
not an MSI; it skips WiX-based localization toolkit packaging as well. It does
not build the unpublished WebDAV and differential-update archives. The build
step reports its latest output periodically, with full logs after completion.
It does not publish differential updates or Linux/macOS packages;
those have not been validated. The Windows source selector, live mirror
deployment, and installer self-update verification remain incomplete, so the
published release is not yet an end-to-end replacement for the existing
installer service.

Run the installer tests from the repository root:

```powershell
dotnet test FuseCP.Installer\Sources\FuseCP.UniversalInstaller.Tests\FuseCP.UniversalInstaller.Tests.csproj
```