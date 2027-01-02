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
interactive root terminal and an already-installed Server payload. The shipped
entry point is `sudo fusecp-agent-setup`, which runs the same wizard inside the
Server binary (`/usr/lib/fusecp/agent/FuseCP.Agent --linux-server-setup`). It creates a
new `/etc/fusecp/server` configuration, never overwrites an existing one, and
offers self-signed HTTPS, an existing PFX, or explicitly confirmed HTTP. The
Server password is generated automatically (24 cryptographically random
characters from an unambiguous alphabet) and printed once after provisioning;
it is stored only as a SHA hash with no plaintext copy on disk, so it must be
copied into the Enterprise configuration during setup — there is no recovery
path if it is lost. For a self-signed certificate, transfer `server.crt`
securely to Enterprise and verify the displayed SHA-256 fingerprint. On success,
setup enables and starts `fusecp-agent.service` (daemon-reload, then
`enable --now`); if systemd is not running the step is skipped with manual
instructions, and a failed start retains the written configuration while exiting
with code 1. A failed setup may still leave a private partial configuration for
an administrator to inspect. Installed package ownership is not yet validated. The
Server listener binds all interfaces even when a hostname is specified; enforce
access limits with a firewall. Prototype Debian and RPM packages still leave all services stopped on first installation (package hooks start nothing); a fresh install prints a console hint pointing at the Server's `fusecp-agent-setup`, whose run then enables and starts the service. During package configuration the post-install hook also makes a best-effort attempt to open the Agent control port (TCP 9003 by default; override with `FUSECP_AGENT_FIREWALL_PORT`) through an active firewalld or ufw so Enterprise can reach the new host without manual firewall steps; hosts without those tools are left untouched and warned about only on failure. On upgrade, they restart Server and activator services only if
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
test machines. The Linux build recipes are centralized in
`FuseCP.Installer/Sources/LinuxRelease/` scripts (`build-agent-packages.sh`,
`build-core-package.sh`, and `build-portal-package.sh`) that the Build, Test, and Publish workflows all
invoke, so a recipe change is made once. The legacy `FuseCP.InstallPackages`
(`InstallPackages.proj`, WSL-based) Debian/RPM packages are no longer built by
CI; produce them only with a local `deploy-release.bat` run.
The **Publish release** workflow (`publish-release.yaml`) builds Linux assets
for prereleases and merges the Enterprise, Portal, and Server `.deb`/`.rpm`
component packages into the release assets and platform-aware `release.json`.
Stable releases remain Windows-only. Linux assets are experimental and not
production-certified; the release workflow must pass its package and
attestation checks before any prerelease is published.
Package metadata encodes prerelease identifiers to preserve SemVer ordering in
both package managers. Artifact filenames use the release version, except that
versions longer than 200 characters use its SHA-256 digest instead.
Enterprise code enables managed Linux Server certificate issuance, activation,
scheduled renewal, and administrator-confirmed fingerprint import. Public
recovery remains unavailable. On systemd Linux, Enterprise setup creates a
dedicated non-root `fusecp-core` service account by default and installs
the Enterprise web service as `fusecp-core.service`, rather than
hosting Enterprise in the shared ASP.NET Core service. A prior `root` account
selection is migrated to the dedicated account; removal preserves that account
until an administrator confirms it is unused. Enterprise setup also installs
the signer unit and root-required setup command at
`/usr/local/sbin/fusecp-certificate-signer-setup`. On Linux, Enterprise setup
additionally offers to provision the Enterprise CA right there — interactively
on a console, or automatically only when the explicit
`-linux-ca-provision=<absolute-backup-path>` opt-in is given (see "Provisioning
the Enterprise CA on Linux" below). Interactive provisioning additionally offers
a separate, default-No confirmation to restart Enterprise and enable+start the
signer right after provisioning succeeds; the unattended opt-in path still
enables and starts nothing, leaving the signer unit disabled and stopped.

The Linux Enterprise deb/rpm packages are self-provisioning from their package
hooks: `postinst` runs the bundled `LinuxRelease/provision-core.sh`
(`configure fresh` on a first install, `configure upgrade` otherwise) and `prerm`
runs `remove`. On a fresh deb install `postinst` first asks the administrator via
debconf which database engine to use (local PostgreSQL, remote PostgreSQL, MySQL,
MariaDB, SQL Server, or SQLite — the latter is intended for development and
testing only) and how to reach it; the answers are stored in
`/etc/fusecp/enterprise-db.conf` (root-only, mode 600) and consumed by the
provisioning script. Non-interactive installs and rpm fall back to local
PostgreSQL over the peer-auth socket unless that file is edited beforehand.
`configure` is idempotent — it creates the `fusecp-core` system account and
group and the runtime directories, bootstraps the local PostgreSQL role and
database when that engine is selected (managed engines are only probed), loads
the matching bundled `install.<engine>.sql` schema only into an empty database
(the SQLite bootstrap refuses to overwrite an existing database file), generates
a random password for the built-in `serveradmin` account on a fresh install and
encrypts it the same way `Cryptor.Encrypt` does with a newly generated
`CryptoKey` (the password is written to `/etc/fusecp/serveradmin-password`, the
`CryptoKey` to `/etc/fusecp/crypto-key`, both root-only; the plaintext password
is echoed to the install console; an existing password is never overwritten).
The configuration drop-in then enables `Core__EncryptionEnabled`
and carries the `CryptoKey`, so the portal decrypts the stored password at
login; when the OpenSSL tooling is unavailable the password is stored
unencrypted and encryption stays disabled. It writes default systemd drop-ins
only when missing, creates the standalone CA entry point
`/usr/local/sbin/fusecp-certificate-signer-setup` only when no file exists at
that path (the package no longer owns it, so an installer-managed replacement
survives package upgrades; an existing file — stub or managed — is never
modified), then enables `fusecp-core.service`, starting it
only on a fresh install so an upgrade leaves a running service untouched.
Before enabling the service, provisioning pre-checks that the ASP.NET Core
Runtime 10 is present (`dotnet --list-runtimes` or the standard install roots)
and logs an explicit error with install hints when it is missing; after a
fresh-install start it polls briefly to confirm the unit stays active and logs
a warning (with a `journalctl` hint) instead of a false "started" when the
service dies right away. `remove` stops and disables the service but preserves
the database, role, account, and drop-ins. Re-running install, upgrade, or
repair is safe. Back up `/etc/fusecp/crypto-key`: encrypted data is
unrecoverable without it.
The `fusecp-core` deb/rpm is published as an experimental prerelease
release asset. It is self-provisioning from its package hooks and installs
independently of the other component packages.

Secret isolation is enforced at every layer: the Enterprise and Portal builds
fail if secret-bearing config files (`appsettings*.json`, `Web.config`,
`WsePolicyCache.Config`) or credential-looking values land in the publish
output (the Server package has an equivalent guard); Enterprise runtime
secrets live in root-only systemd drop-ins (600) and `/etc/fusecp/*` (600);
`/var/lib/fusecp/enterprise` (DataProtection keys) is 750, private to the
service account; and the Server configuration root `/etc/fusecp/server` is
written 600 by `LinuxServerSetup`. Unprivileged accounts — including the
Portal's `fusecp-portal` — cannot read Enterprise or Server configuration.

The signer and Enterprise service must run on the same Linux host. The installer
source now stages signer and recovery code from the selected, checksum-verified
full package into separate protected runtimes. Fresh Enterprise/embedded Portal
install and setup/update paths install a root-owned recovery service; setup and
updates use the runtime transaction to preserve the signer enabled state and
restart it only if it was running. Explicit Enterprise removal removes managed
service assets while preserving CA data and protected runtime files.

These are implementation and packaging-fixture results, not release readiness.
Do not run a signer setup command installed by a release older than the
isolated-runtime design: it predates the isolated runtime and may still invoke
Enterprise code from an application directory writable by Portal or Enterprise.
Setup/updates with the current source replace that command with the guarded
version — validation also accepts the exact documented three-line provisioning
bootstrap stub at that path, so package-created hosts are never blocked — and
standalone-package hosts can now use
`/usr/local/sbin/fusecp-certificate-signer-setup` directly (see "Provisioning
the Enterprise CA on Linux" below). The installer-managed setup
requires an explicit non-root Enterprise account, creates a dedicated non-root
signer account and socket group, and writes the signer UID and CA thumbprint
into an Enterprise unit drop-in. It configures the Enterprise process with the
socket group without changing global group membership. Setup requires systemd
250 or newer and `systemd-creds`; it does not enable or start the signer.
Review the result, restart Enterprise so it receives the new environment and
group, then enable/start `fusecp-certificate-signer.service` when ready. The
installer's own interactive provisioning flow offers that restart/enable step as
a confirmed follow-up prompt; the standalone CLI does not (see "Provisioning the
Enterprise CA on Linux" below).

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

### Provisioning the Enterprise CA on Linux

The CA is created only through one of these explicit entry points — never by a
package hook or a silent installer step — and every path preserves existing
state (provisioning refuses to overwrite or rotate an existing or partial CA):

- **During Enterprise setup/update** (Linux console): after the Enterprise unit
  and signer assets are installed, the installer offers to provision the CA.
  Confirming prompts for a double-entered masked passphrase (32–1024 UTF-8
  bytes) and provisions through the staged assembly; skipping logs the command
  to run later. After interactive provisioning succeeds, a separate default-No
  confirmation offers to restart Enterprise (so it receives the provisioned
  drop-in: supplementary groups, signer UID and CA thumbprint) and
  `enable --now fusecp-certificate-signer.service` immediately; confirming
  runs both steps in that order and verifies each unit stays active with brief
  polling, warning with a `journalctl -u <unit>` hint instead of reporting a
  false "started" when a unit dies. Failures are reported individually with the
  remaining manual commands and never roll back the provisioning; declining or
  skipping keeps the manual steps. Unattended or non-interactive runs skip with
  guidance unless the opt-in flag below is given.
- **Standalone CLI**: `/usr/local/sbin/fusecp-certificate-signer-setup` — the
  entry point is created by provisioning only when no file exists at
  that path (never package-owned; an existing file, stub or managed, is never
  modified) — stages the isolated signer runtime from the locally installed
  Enterprise publish (`/usr/lib/fusecp/core/bin_dotnet`; no download),
  installs or repairs the signer assets (a bootstrap stub or a missing/clobbered
  setup command is replaced with the installer-managed one, even on an already
  provisioned host), then runs the interactive provisioning described above.
- **Non-interactive opt-in**: pass `-linux-ca-provision=<absolute-backup-path>`
  to the installer (or `--auto-passphrase-file=<path>` to the standalone CLI)
  to generate a 64-character passphrase, provision automatically, and write a
  root-owned mode-600 copy of the passphrase to that path. Treat the file as the
  only portable backup; the flag is explicit — nothing provisions silently.

Provisioning itself runs inside the Enterprise assembly through
`--linux-certificate-signer-provision`, which reads
`{"processUnit": "...", "passphraseBase64": "..."}` from stdin so the passphrase
never appears in command-line arguments or logs, and reuses every gate of the
interactive setup (root, systemd-creds ≥ 250, loaded non-root Enterprise unit,
fresh state). It prints the CA thumbprint and the backup/enable guidance;
provisioning itself enables and starts nothing in every path — after interactive
installer provisioning the separate confirmed guided start described above can
restart Enterprise and enable the signer for you, while declined confirmations,
the standalone CLI and the non-interactive opt-in leave the manual steps: restart
Enterprise so it receives the new environment, then enable
`fusecp-certificate-signer.service` when ready.

Signer provisioning on a disposable Ubuntu VM created distinct non-root
identities and a host-encrypted credential, but the signer could not traverse
the installed Enterprise binary directory. A manually assembled, root-owned
test runtime allowed a real signer to start with systemd credentials after
the ACL validation fix; this temporary runtime is not the installer runtime.
Do not grant it the Portal file group as a workaround. Real installation from
the generated standalone package, execution through the installed recovery
systemd unit (including reboot recovery), enrollment, and scheduled renewal with
live reload still require end-to-end validation. Self-signed HTTPS and
certificate pin tests do not validate managed enrollment or renewal.
Newly generated signer setup commands and units now reject signer and .NET host
or shared-framework runtime paths that are not root-owned and protected from
non-root writes, including symbolic links and hard-linked files in those
runtime trees. Existing installed commands and units are not automatically
updated by this source change until the installer-managed setup/update runs.
The guard alone does not establish package provenance.
The current Enterprise-owned unit/setup-command tests pass 4/4 under WSL.
The CI-selected installer and certificate fixture filter passed 87/87 as root
on a disposable Ubuntu VM using the isolated Windows-built test assembly. This
includes lifecycle preflight, protected runtime staging, package download,
systemd adapter, interrupted-upgrade fixtures, and a regression test that
stops a signer which starts concurrently after an initially inactive state
probe. An isolated Windows run of the same filter passed 37 tests with 50
Linux-only skips. A separate isolated
`linux-x64` build assembled the actual Portal and standalone Enterprise
archives; their release-manifest checksums and ZIP integrity were verified.
The Setup2 build completed with one `NU1701` warning for
`Microsoft.Data.SqlClient.SNI 6.0.3`.
The standalone archive was then staged and published through the runtime helper
into temporary root-owned runtime directories on the disposable VM. This did
not install the package or exercise a unit under the systemd manager, reboot, or
certificate lifecycle. An isolated probe started an upgrade from the staged
checksum-verified code-only package, killed the upgrader after the candidate
runtime switch, and invoked the staged recovery-host CLI inside a private mount
namespace. A subsequent probe generated the recovery unit and protected wrapper
using the production service helper; `systemd-analyze verify` accepted the unit
with only unrelated host XFS-accounting warnings. The generated wrapper then ran
with its normal sanitized environment in a private mount namespace and restored
the previous verified runtime, cleared the journal, and resumed the fixture
signer from active-but-disabled state. A `/usr/bin/systemctl` shim observed
stop/show/start/show and no enable/disable calls; the live Portal remained
active. This validates unit syntax and wrapper/recovery execution after process
death, but not installation through the real systemd manager, reboot recovery,
an installed-package lifecycle, or certificate enrollment and renewal.
The staging helper copies a ZIP or 7z archive into private storage, checks the
selected release's full-package SHA-256, and extracts only signer or recovery
code. It records a protected inventory of extracted file hashes and verifies
the inventory and package checksum before publication or recovery. This detects
subsequent file changes but does not independently authenticate the release
manifest or protect against an administrator modifying both files and inventory.
Fresh runtime publication uses Linux atomic no-replace rename and fails if the
platform or filesystem does not support it. An isolated fixture connected a
verified published runtime to generated signer assets and ran their guard with
a fake .NET host; it did not install or start the real signer.
The runtime transaction and recovery primitive journals candidate and
rollback-ready states, locks concurrent managers, and restores a verified
previous runtime. Installer setup/update paths invoke this transaction. Fake
service controls cover stopped and running states and failed stop/start retries.
Installer code installs a systemd recovery watcher and privileged nonblocking
signer-start guard. A disposable systemd fixture using a stand-in signer restored
the previous runtime after SIGKILL, retried a failed signer start, and preserved
the disabled unit state. It did not use the installed signer or recovery host.
An earlier disposable Linux probe killed a separate
process after its runtime switch and restored the previous verified runtime
after the lock was released. That probe did not start or stop the signer; reboot
and installed signer service-state recovery remain untested. The integrated
download helper re-resolves the selected release and downloads its
checksum-verified full package rather than assuming an update archive contains
a complete runtime.
Offline fixtures exercise source, version and metadata mismatches, cancellation,
checksum rejection, private permissions and cleanup; this does not authenticate
the release manifest or establish release provenance.
The experimental Linux package builder includes a separate framework-dependent
recovery host in both the embedded Portal and standalone Enterprise archives.
The runtime transaction holds a lifetime lock while its transaction lock is
released for signer startup; fixtures verify lock release after a separate
lock-holder process is killed. Both package archives were assembled from
isolated `linux-x64` publishes and checked against their generated manifest
hashes and ZIP CRCs. The standalone archive's 291-file signer runtime and
219-file recovery runtime were staged, verified and published in temporary
root-owned directories on the disposable Ubuntu VM, then removed. This validates
the archive layout and staging code, not provenance of a published release:
the manifest was generated alongside these local test archives. The installed
recovery service, an actual installed-package upgrade, and reboot recovery
remain unvalidated.
The root-owned recovery coordinator is enabled independently of the signer by
the installer source before an upgrade can create its journal. This ordering
and actual installed recovery behavior still require disposable-host validation.
Signer asset installation and removal now preflight both the unit and setup
command for unmanaged files before changing either asset. Enterprise and
embedded Portal removal also perform this check before stopping their services.
Linux Enterprise and embedded Portal installation, setup/reconfiguration, and
updates check for these conflicts before modifying application files or services.
Signer runtime rollback does not make the Enterprise application/database
update itself transactional.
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
The fresh-install EF migration checks require an encrypted SQL Server
connection and preserve the configured certificate trust setting. For production,
use a certificate trusted by the installer host and configure
`TrustServerCertificate=False`.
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
sensitive information and must be protected and sanitized before sharing. If the installer fails
before its regular logging starts, the full exception details plus environment information are
written to `FuseCP.Installer.crash.log` next to the installer executable, or into the temp
directory when that location is not writable; the graphical error dialog shows the log path.

## Linux prerequisites

The Linux `.deb`/`.rpm` component packages (`fusecp-core`,
`fusecp-portal`, and `fusecp-agent`) are framework-dependent `linux-x64` builds.
Before installing them, install the x64 **ASP.NET Core Runtime 10** from the
[.NET 10 downloads page](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
(for example with the official `dotnet-install.sh` script); the packages do not
declare or install the runtime for you, and services fail to start without it.
The ASP.NET Core Runtime includes the .NET Runtime; the SDK is not required.
Verify that `Microsoft.AspNetCore.App` 10.x appears in `dotnet --list-runtimes`
before installing the packages.

The `dotnet` CLI must also be resolvable on the `PATH` seen by the service
accounts: the Portal page-compilation launcher looks up `dotnet` there and
fails with an unhelpful `NullReferenceException` when it is missing.
Distribution runtime packages provide `/usr/bin/dotnet` automatically; a
`dotnet-install.sh` install into `/usr/share/dotnet` needs a symlink such as
`ln -s /usr/share/dotnet/dotnet /usr/local/bin/dotnet`.

## Portal deployment and certificates

The experimental fresh-install package combines the .NET 10 Portal with
Enterprise Server embedded in the same process. A disposable Windows/SQL Server
installation and Portal sign-in have been manually verified; this does not
validate upgrade, setup, uninstall, or production deployment.
The standard Portal installer expects an existing Enterprise installation when
embedding. A separate experimental fresh-install path provisions an embedded
Enterprise database on SQL Server, without creating an Enterprise IIS site.
The scheduler runs in the embedded Portal process.

The standalone `fusecp-portal` deb/rpm (`build-portal-package.sh`) installs the
Portal under `/usr/lib/fusecp/portal` and is provisioned by the bundled
`provision-portal.sh`: on a first deb install `postinst` asks via debconf for
the Enterprise server location (default `http://localhost:9002`, matching the
installer fallback) and stores the answer in `/etc/fusecp/portal.conf`
(root-only, 600); the provisioning script then creates the unprivileged
`fusecp-portal` service account, makes `/var/lib/fusecp/portal` private (750),
and rewrites the active `<EnterpriseServer>` element of the deployed
`App_Data/SiteSettings.config` — re-applied on every configure because dpkg
replaces the file on upgrade. `SiteSettings.config` may hold SMTP credentials
set after install, so it is owned by the Portal account with mode 640
(readable by the service only). The unit is `Type=simple` (the Portal binary
sends no sd_notify READY). On a fresh install the provisioning also writes a
`49-listen.conf` drop-in (`Environment=ASPNETCORE_URLS=https://0.0.0.0:9001`) so
the panel listens on all interfaces by default and is reachable from other
hosts, matching Enterprise; it is written only once, so an administrator who
edits or removes it keeps their choice. When no certificate is configured,
provisioning generates a self-signed PFX at `/etc/fusecp/portal.pfx`
(mode 640, root + the portal account) and records its location and password in
`bin_dotnet/appsettings.hardened.json` (`ServerCertificate:File`/`Password`,
mode 640); browsers warn about the self-signed certificate until an
administrator replaces it with a trusted one (see "Portal deployment and
certificates" below). Without `openssl` the binding falls back to plain HTTP
on the same port and provisioning logs a plain-HTTP exposure warning.
Restrict access with a firewall when the host is internet-facing. When
`dotnet` is not on the service PATH (for
example after a `dotnet-install.sh` install), provisioning links
`/usr/local/bin/dotnet` to the installed CLI because the Portal page-compilation
launcher requires it. Provisioning also pre-checks that the ASP.NET Core Runtime
10 is present before enabling the service (logging an explicit error with
install hints when missing) and, after a fresh-install start, polls briefly to
confirm the unit stays active — logging a warning instead of a false "started"
when it does not. `remove` stops and disables the service but
preserves the account, runtime directory, and configuration.
If the Portal returns HTTP 500 on every request after a purge/reinstall
cycle, check `/tmp/Temporary_ASP.NET_Files-fusecp-portal`: WebFormsForCore
keeps its page-compilation codegen tree there (falling back to /tmp when the
runtime directory is not writable), and a tree left behind by an earlier
install whose UID was reassigned makes every request fail with
`UnauthorizedAccessException`. Remove that directory while the service is
stopped — WebFormsForCore recreates it owned by the portal account on the
first request. Fresh provisioning now removes such stale trees automatically
when the service is not running.
The `fusecp-portal` deb/rpm is published as an experimental prerelease release
asset. It is self-provisioning from its package hooks and installs independently
of the other component packages.

The experimental Linux embedded-Portal offline bundle has been removed from the
Build, Test, and Publish workflows and from published releases; the component
`.deb`/`.rpm` packages above are the supported Linux artifacts. The universal
installer's Linux offline install code path remains in the engine for local
experimentation only. Linux supports the systemd fresh-install path and the
listed Enterprise database providers in code, but provider migrations and
actual installations are not certified.
Button-only console menus with two to nine options display number shortcuts
when they fit the terminal: press a displayed number to select that option.
Forms containing text fields or checkboxes continue to use Tab, arrow keys,
Space, and Enter so that typing numbers into fields is unaffected. On Linux,
fields and focused buttons use a dark-blue background for readability on
eight-color terminals such as `TERM=xterm`. Enter in a text field advances
with Next when that button is available and no other default is specified.
The Linux embedded install path rejects publishes missing the Portal module
assembly, login markup and resources, skin control, `Web.config`,
`App_Data/SiteSettings.config`, or `Default.aspx`. These presence checks do not
validate session configuration or sign-in. A private VM probe using an assembled
copy and a disposable SQLite database authenticated successfully. A fresh
installation on a resized Ubuntu VM also authenticated using SQLite. Linux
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
For deployments where the Core server is addressed by IP rather than hostname,
see *Securing Portal → FuseCP Core connections when Core is reached by IP*
below for the `App_Data/SiteSettings.config` keys that enforce HTTPS and pin
the Core certificate fingerprint. Embedded Enterprise is called in-process and does not
need a separate
Portal-to-Enterprise HTTPS certificate; Portal still needs its own HTTPS
certificate. Serve the Portal over HTTPS before enabling logins; Forms
Authentication requires secure cookies and does not put tickets in URLs.
Disable the public HTTP binding or redirect it to the HTTPS endpoint at IIS or
the reverse proxy. On upgrade, check that any retained Portal configuration
sets `requireSSL="true"` and `cookieless="UseCookies"` for Forms Authentication.

Linux deployments are an exception to the `requireSSL="true"` guidance above:
WebFormsForCore does not report a secure connection for requests served by
Kestrel (the library has no `IsHttps` handling and only the IIS-native worker
requests override `IsSecure()`), so Forms Authentication with
`requireSSL="true"` rejects every valid ticket - over HTTP **and** HTTPS - as
a "valid ticket over non-SSL connection", trapping remote sign-ins in a login
loop. The Linux packages therefore ship their packaged `Web.config` with
`requireSSL="false"`, and transport secrecy comes from the binding itself:
fresh standalone Portal installs generate a self-signed certificate
(`/etc/fusecp/portal.pfx`) and listen on `https://0.0.0.0:9001`. Replace the
self-signed certificate with a trusted one for production (swap in the PFX and
update `ServerCertificate:Password` in `bin_dotnet/appsettings.hardened.json`,
mode 640). The Portal does not enable forwarded-headers middleware, so
terminating TLS at a reverse proxy in front of Kestrel does not make the
portal see a secure connection either. Do not re-enable `requireSSL="true"` on
Linux until WebFormsForCore reports the request scheme correctly.

The Enterprise HTTPS certificate is distinct from the private CA
signing certificate used to issue managed Server certificates. Separate-site
HTTPS installation and validation remain untested end to end.

SQL Server connections currently trust its certificate permissively; use an
isolated test database until SQL certificate validation is addressed.

On Windows, new .NET 10 Server installs default to HTTPS with an installer-
generated self-signed certificate. The certificate wizard also offers an
existing/manual certificate and a **No certificate** option; no-certificate
mode switches the Server URLs to HTTP and is not recommended because traffic
is unencrypted. Obtain the self-signed certificate fingerprint through a
trusted channel and pin it when adding the Server in Enterprise. The wizard
completion page shows the Server password and the certificate SHA-256
fingerprint once; record both before closing the wizard.

The Windows Universal Installer bundles PowerShell integration scripts for
the Enterprise certificate signer and Server IIS activator. Enterprise uses a
separate signer Windows service, never its IIS application-pool identity; the
installer offers an optional dedicated local account for interactive setup and
uses the virtual service account in unattended setup. Existing CA metadata and
certificates are checked before bootstrap, and an existing CA is not rotated.
The installer refuses partial or mismatched CA state instead of silently
reinitializing it. .NET 10 Windows certificate integration prefers PowerShell
7 and falls back to the built-in Windows PowerShell; the bundled scripts are
validated to run under both. Fresh bootstrap, upgrades, service recovery, and
clean-install end-to-end validation remain incomplete; inspect retained
services and CA state after a failed installation. Do not rely on this flow
for production.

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
It requires PowerShell 7 or the built-in Windows PowerShell, an externally
resolvable Portal hostname, a contact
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

Release discovery uses one configured source. The default `GitHub` source
checks upstream GitHub releases at `https://github.com/FuseCP/FuseCP` and
automatically falls back to the FuseCP stable mirror at
`https://download.fusecp.com/releases/` (resolved through its `latest.json`
index) whenever GitHub fails or yields no results. Set `Installer.GitHubUrl`
in `installer.settings.json` only when using a different GitHub repository.
GitHub discovery excludes prereleases by default.
In the Windows installer, select **Application Settings**, check **Include
prereleases**, and save. Then select **Components** and click **View Available
Components** to refresh the list. Prereleases may be unstable. Alternatively,
set `Installer.IncludePrereleases` to `true` in `installer.settings.json`, which
the installer stores under `%ProgramData%\FuseCP` so settings survive upgrades.
An older settings file sitting next to the installer executable is migrated once
on first run. The runtime configuration file
`FuseCP.Installer.runtimeconfig.json` is not the installer settings file.
The Portal's Admin → Servers → Auto Update module lists Agent versions from
the same GitHub feed but defaults to stable only; administrators can enable
**Show pre-release versions** on that page to include prerelease tags. Prerelease
artifacts still require a valid SHA-256 manifest entry and HTTPS download.

Set `Installer.ReleaseSource` to `StableMirror` in `installer.settings.json`
to bypass GitHub entirely (`GitHub`, the default, checks GitHub first and
falls back to the mirror automatically). Packages resolved through the
fallback carry the mirror origin, stay downloadable under the default
selection, and are verified with their manifest checksums as usual. Downloads
never switch source mid-transfer, and there is no fallback from the offline
bundle or to the legacy installer service. The mirror never offers
prereleases, even when `IncludePrereleases` is true, and may be older than
GitHub. The Windows source selection UI is not implemented yet; edit
`installer.settings.json` to change the source.

### Securing Portal → FuseCP Core connections when Core is reached by IP

Public CA certificates normally cannot cover a bare IP address, so split
installations that reach the Core server (FuseCP Core, formerly Enterprise
Server) by IP need an explicit trust decision. Prefer an `https://` URL in the
`EnterpriseServer` site setting (the Core URL key keeps its legacy name): an
`http://` URL with a private-range IP is currently treated as a local
connection and its transport security is silently downgraded to unencrypted,
which would send Core credentials in cleartext. Only the `https://` scheme
forces transport security for every Portal-to-Core call.

Choose one of these trust strategies per deployment:

- **Private CA or self-signed certificate with an IP SAN.** Serve Core over
  HTTPS with a certificate whose Subject Alternative Name includes the IP
  address, and import the public certificate (or its CA root) into the machine
  trust store accessible to the Portal IIS application pool. Standard chain
  validation then works; no fingerprint keys are needed. Obtain the public
  certificate through a trusted channel and install only the public
  certificate, never a private key.
- **Self-signed certificate plus SHA-256 fingerprint pin** (recommended
  default for IP access; requires no CA distribution). Read the certificate's
  SHA-256 fingerprint through a trusted channel and enter it in SiteSettings.
  The Portal fails closed on any mismatch, regardless of trust store state:

  ```powershell
  # From the PFX delivered over the trusted channel:
  $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new('C:\secure\core.pfx')
  $cert.GetCertHashString([System.Security.Cryptography.HashAlgorithmName]::SHA256)

  # Or from the Core site's binding on the Core host:
  Get-ChildItem Cert:\LocalMachine\My |
    Where-Object { $_.Thumbprint -eq '<thumbprint-of-the-binding-certificate>' } |
    ForEach-Object { $_.GetCertHashString([System.Security.Cryptography.HashAlgorithmName]::SHA256) }
  ```

Configure these optional keys in the Portal's `App_Data/SiteSettings.config`
(`<SiteSettings><Key>Value</Key>...</SiteSettings>`); there is no portal admin
UI for them, and values are cached when the application starts, so recycle the
Portal application pool after changing them. Each `CoreServer*` key fully
shadows its `EnterpriseServer*` counterpart when present; the two families are
never merged, and a malformed value under the winning key fails closed instead
of falling back to the other family:

| Purpose | Setting key (`CoreServer*` preferred; legacy fallback in parentheses) | Default | Meaning |
|---|---|---|---|
| Enforce HTTPS | `CoreServerRequireHttps` (`EnterpriseServerRequireHttps`) | `false` | Rejects non-loopback `http://` Core URLs at proxy configuration time. Loopback (`127.0.0.1`, `::1`, `localhost`) stays allowed for embedded and development scenarios. |
| Primary pinned certificate | `CoreServerCertificateFingerprint` (`EnterpriseServerCertificateFingerprint`) | empty | Primary pinned certificate for the Core TLS endpoint. Colons, dashes, and spaces are accepted as separators; case is ignored. Requires an `https://` Core URL. |
| Rotation fingerprints | `CoreServerCertificateFingerprints` (`EnterpriseServerCertificateFingerprints`) | empty | Additional accepted fingerprints (comma-, semicolon-, or whitespace-separated) for controlled rotation. |

Failure behavior when misconfigured (errors name the effective key):

- A malformed fingerprint value raises a configuration error the first time a
  Portal-to-Core proxy is configured after the settings change.
- An unparseable HTTPS-enforcement value (anything other than `true` or
  `false`) raises a configuration error naming the effective key instead of
  silently falling back to disabled enforcement.
- A pin combined with an `http://` Core URL fails closed with
  "A pinned server certificate fingerprint requires an https server URL."
- With HTTPS enforcement enabled (`CoreServerRequireHttps`, formerly
  `EnterpriseServerRequireHttps`) and a plaintext non-loopback `http://` Core
  URL, proxy configuration raises a configuration error naming both spellings
  of the setting, and the startup warm-up probe is skipped with a logged
  warning instead of contacting the plaintext endpoint.

Rotate a pinned certificate by adding the new fingerprint to the
`...CertificateFingerprints` rotation key, switching the Core certificate, and
only then removing the old fingerprint from the `...CertificateFingerprint`
primary key. Removing the old pin before the Core cert switch locks the Portal
out until the setting is fixed.

Never set `ClientBase.TrustAllCertificates` and never disable certificate
validation to make this connection work; use one of the two strategies above.
Embedded Core (`assembly://` URLs) is called in-process and needs neither
HTTPS enforcement nor fingerprint pins.

## Server join token

After installing a Server component, the installer finish summary prints a
**server join token** that an administrator can paste into the portal
(Infrastructure → Servers → Add Server → "Server join token") to prefill the
server name, URL, certificate fingerprint, and — when detected — a
human-readable operating-system hint:

```
fcp-join:v1:<base64url(UTF-8 JSON {"name","url","thumbprint","os"})>
```

(`thumbprint` and `os` are optional; `os` uses the installer's
`RuntimeInformation.OSDescription` convention and is shown as a selection hint,
auto-preselecting a bound system provider only on an exact, unambiguous name match;
non-Windows detections additionally fall back to a uniquely-named Unix/Linux system
provider such as "Unix System", so deb/rpm-installed agents prefill correctly.)

- The token is generated by `FuseCP.UniversalInstaller.Core`
  (`FinishSummary.BuildServerJoinToken`) and parsed by the portal through
  `FuseCP.Web.Clients.ServerJoinToken`; both implementations are pinned to the
  same wire format by shared golden test vectors
  (`FinishSummaryTests`, `ServerJoinTokenTests`).
- Linux parity: the interactive Linux server setup (`fusecp-installer -linux-server-setup`
  or the Agent binary's `--linux-server-setup`) prints the same token beside the
  one-time password, and where the certificate was provisioned outside the Windows
  import/create flows the pin is resolved from the configured PFX file
  (`FinishSummary.TryResolveServerCertificateFingerprint`); runtime-acquired
  certificates (Let's Encrypt) intentionally ship without an install-time pin.
- The token carries **no secrets**: it never includes the Server connection
  password, which must still be entered manually in the portal. Pasting a
  token only prefills the form; adding the server still runs the regular
  availability, credential, and certificate-pin checks.
- The `thumbprint` is included only when the configured server URL uses
  `https://` and the installer produced a well-formed SHA-256 fingerprint; the
  portal rejects any token pairing a fingerprint with an `http://` URL, or any
  malformed payload (bad base64url, non-object JSON, duplicate keys, embedded
  credentials in the URL, oversized input, control characters).
- Operators can create tokens for existing servers with any base64url tool,
  e.g.:

  ```powershell
  $json = '{"name":"SRV01","url":"https://srv01.example.com:9003","thumbprint":"<64-hex-sha256>"}'
  'fcp-join:v1:' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json)).TrimEnd('=').Replace('+', '-').Replace('/', '_')
  ```

  Property order and escaping must match `System.Text.Json` defaults; the
  portal validates every field strictly and fails closed on anything malformed.
  Note that tokens generated from installer settings use the machine name and
  the configured binding URL (which may be `localhost`/`http`) — review and
  correct them in the portal form before adding the server.

## Offline installation

For servers without internet access, the installer can install from an
**offline bundle**: a folder containing one release's `release.json` manifest
next to the component packages it describes. On a connected machine, download
the release assets (`release.json`, the component packages, `SHA256SUMS`, and
`FuseCP-Installer-Windows-x64.zip`) from the official GitHub release into one
folder,
verify each asset's GitHub artifact attestation and then verify the files
against the attested `SHA256SUMS`, and transfer the folder to the target
server. Use this command for `release.json`, `SHA256SUMS`,
`FuseCP-Installer-Windows-x64.zip`, and every component package:

```powershell
gh attestation verify <asset-path> --repo FuseCP/FuseCP `
  --signer-workflow FuseCP/FuseCP/.github/workflows/publish-release.yaml
```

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
as trustworthy as the way the bundle was obtained, so verify its attestation
before transfer and verify the transferred files against the attested
`SHA256SUMS`. The offline bundle cannot be combined with the developer-only `-local-package-test` or
`-local-setup-test` options. The Windows runtime prerequisites above must be
downloaded and installed manually on an offline server.

For local testing, `FuseCP/Tools/New-OfflineTestBundle.ps1` generates this bundle layout
from a local build: run `deploy-debug.bat`, then the script (parameters `-DeployFolder`,
`-OutputFolder`, `-Version`; defaults `FuseCP\Deploy\Debug` to `FuseCP\Build\OfflineBundle`
at version `2.0.0`). It stages copies of the deploy artifacts, builds the embedded Portal
package, generates `release.json` and `SHA256SUMS` with the release-publishing scripts
(accepting a missing Inno Setup EXE only through its skip switch, which the wrapper sets
when that asset was not built), and extracts `FuseCP-Installer-Windows-x64.zip` beside
the manifest so offline mode activates automatically next to `FuseCP.Installer.exe`.
The result carries a `LOCAL-TEST-BUILD.txt` marker: local debug packages have no release
attestation and exist to exercise the offline mechanism on disposable machines, never as
a substitute for verifying published releases through their attestations and
`SHA256SUMS`. Differential update packages and the WebDAV Portal are not part of the
generated bundle.

GitHub component packages require `fullSha256` and, when an update package is
used, `updateSha256` in the component's `release.json` entry. Each value is the
64-character hexadecimal SHA-256 of the corresponding archive or file. The
installer checks the complete download before extracting it; missing or
incorrect checksums cause the download to fail. Release publishing generates
these fields. Manifest entries are identified by their `code` and release
version; newly published manifests omit the unused numeric `id` field. Older
manifests containing an `id` remain readable. Newly published manifests also
stamp every component with an optional ISO-8601 UTC `released` timestamp set to
the manifest generation time; the panel's Auto Update feed uses it to show
release dates when GitHub release metadata is unavailable (for example, when it
falls back to the stable mirror). Manifests without the field remain readable.
Automatic installer self-update is
disabled until it can retain release identity and verify its downloads; install
a newly downloaded installer manually instead. Existing legacy component
versions must be present in the selected source to run their setup or uninstall
package. SHA-256 checksums detect corruption but do not independently
authenticate a compromised release source. GitHub artifact attestations
provide that provenance for assets from the published release; verify each
asset as shown above before relying on its manifest or checksums.

The stable mirror uses `https://download.fusecp.com/releases/`. Its
`latest.json` index contains a stable tag, for example
`{"version":"v2.0.0"}`. The corresponding immutable `v2.0.0/` directory
contains the release's `release.json` and named packages. Publish the complete
version directory before atomically replacing `latest.json`; never republish a
version directory with different contents. The mirror client validates the
stable tag, manifest identity, package names, and package SHA-256 checksums.
It is the default discovery source for installer component updates; a feed
built from beta artifacts should be verified like any other release before
relying on its contents.

## Inno Setup packaging

`FuseCP.Installer/Setup/fusecp-installer.iss` builds
`FuseCP-Installer-Setup-Windows-x64.exe`, an Inno Setup bootstrap that installs the same
payload as `FuseCP-Installer-Windows-x64.zip` into `%ProgramFiles%\FuseCP\Installer`. The
setup requires administrator privileges, targets x64 only, checks for the .NET 10 Desktop
and ASP.NET Core shared frameworks before installing (a hard stop when the Desktop runtime
is missing, a confirm-and-continue warning when ASP.NET Core is missing), creates a
Start-menu shortcut, and offers to launch the installer on completion.

Caveats:

- The installed bootstrap writes `FuseCP.Installer.log` and
  `FuseCP.Installer.crash.log` next to its executable, and self-update replaces
  files in place, so running it always requires elevation. `installer.settings.json`
  lives under `%ProgramData%\FuseCP`, so settings survive upgrades and
  reinstallation; delete that folder manually to reset them. An older settings
  file sitting next to the executable is migrated once on first run.
- Uninstalling removes the bootstrap files and shortcuts only. A deployed FuseCP instance
  is removed through the universal installer's own removal flows; the Add/Remove Programs
  entry is named "FuseCP Installer" to make that scope explicit.
- The package does not bundle the .NET runtimes; install them first as described in
  "Windows prerequisites".
- 7-Zip cannot inspect Inno Setup containers, so the release pipeline validates this asset
  through its SHA-256 checksum, artifact attestation, and the source staging directory it
  shares with the fully validated installer ZIP, rather than through archive listing.

The orchestrated build produces the package inside the `ZipInstaller` target of
`FuseCP/build.xml` whenever `BuildInstallerSolution=true` and `ISCC.exe` is discoverable
(`C:\Program Files (x86)\Inno Setup 6\ISCC.exe`, `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`,
or an explicit `/p:IsccExe=`). Version metadata comes from `/p:Version` and
`/p:FileVersion`. When compiling the script manually, point `/DSourceDir` at the staged
installer output (`FuseCP\Build\<Configuration>\Installer`); compiling directly against a
raw `bin` directory can include stale extras such as `Setup2.dll` or a generated
`installer.settings.json`.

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
with package checksums. It creates GitHub artifact attestations for every
package, `FuseCP-Installer-Windows-x64.zip`, `FuseCP-Installer-Setup-Windows-x64.exe`,
`release.json`, and `SHA256SUMS`, then verifies
each against the exact publishing workflow identity and checked-out commit
before creating the tag and release. Verify downloaded assets with
`gh attestation verify` as described above. The experimental Windows/SQL
Server-only component is listed in both stable and prerelease manifests; its
release listing does not add reconfiguration, upgrade, or uninstall support. It then creates
the tag and a draft release, uploads the assets, and publishes the draft. It
will not overwrite an existing tag. If publishing fails after the tag is
created, inspect the tag and any draft release before retrying.

The workflow produces Windows x64 full packages, an installer archive, and an
Inno Setup installer EXE. None of these is an MSI; GPO and SCCM deployment still
require an MSI wrapper that the project does not currently provide. For prereleases, a separate Ubuntu job builds experimental Linux
Enterprise, Portal, and Server component packages for publication alongside the
platform-aware manifest, using the same shared `LinuxRelease/` scripts
(`build-core-package.sh`, `build-portal-package.sh`, `build-agent-packages.sh`)
that the Build and Test workflows invoke. Each component package is
self-provisioning and installs independently of the others. Stable releases remain Windows-only.
Linux assets are not production-certified. The workflow does not build the unpublished WebDAV
and differential-update archives. The build step reports its latest output
periodically, with full logs after completion. The Windows source selector,
live mirror deployment, and installer self-update verification remain
incomplete, so the published release is not yet an end-to-end replacement for
the existing installer service.

Run the installer tests from the repository root:

```powershell
dotnet test FuseCP.Installer\Sources\FuseCP.UniversalInstaller.Tests\FuseCP.UniversalInstaller.Tests.csproj
```