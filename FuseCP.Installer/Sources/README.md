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
Only a fresh interactive installation is supported; reconfiguration, upgrade,
and uninstall are not. Use new disposable installation and database resources,
and inspect retained partial resources after a failure. The fresh
path refuses existing Portal IIS sites or its application pool; do not create
or replace those resources concurrently with installation. Select a Portal
installation path that does not already exist, including as an empty folder.
Separate Portal and Enterprise sites, whether on the same host or different
hosts, remain supported deployment goals and require their own testing.
Embedding Enterprise does not eliminate the separate Server component or its
authentication and transport requirements.

A public Portal certificate protects browser-to-Portal traffic. When Enterprise
is separate, Portal-to-Enterprise traffic also needs HTTPS with certificate
chain and hostname validation; a Portal certificate alone does not provide it.
Do not disable certificate validation to make a connection work. SQL Server
connections currently trust its certificate permissively; use an isolated
test database until SQL certificate validation is addressed.

The installer does not currently offer a working Let's Encrypt flow. The
intended first option is HTTP-01 when public port 80 reaches Portal, alongside
the ability to use an existing certificate. Issuance, IIS binding, automatic
renewal and failure handling must be implemented and tested before enabling
the option. DNS-01 remains future work for Let's Encrypt; the separate
private-CA enrollment and activation flow is documented below.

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
Private-CA enrollment and guarded IIS activation are implemented for pinned,
non-virtual Windows Servers, and a local end-to-end activation has been
verified. The CA root is not installed into Windows trust stores automatically,
so unpinned chain validation is not yet available. Automatic renewal,
protected CA backup and recovery, installer integration, and clean-install
validation remain incomplete; do not rely on this flow for production. See the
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