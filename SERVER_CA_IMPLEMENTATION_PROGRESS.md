# Enterprise CA and Server enrollment progress

Status snapshot: 2026-12-10. This is not a production-readiness assessment.

## Current handoff

- On 2026-12-09, Linux installer lifecycle wiring was continued for fresh
  Enterprise and embedded Portal installs, setup/update, and removal. Recovery
  runs from a separate protected runtime; package updates atomically replace
  that runtime and restart its unit. Setup/update preserve signer enabled/running
  state and rollback interrupted signer-runtime upgrades. The
  Linux experimental package builder now emits a standalone Enterprise full
  archive and includes `SignerRecovery/` in it. The isolated Release test build
  passed with 0 warnings/errors, the current Windows filter passed 37 with 50
  Linux-only skips, and the authorized disposable Ubuntu root fixture filter
  passed 87/87. A regression now stops the signer after journaling even if it
  was initially inactive, closing the window for a concurrent start between the
  service-state probe and journal creation. A separate isolated `linux-x64`
  build assembled both actual Portal and standalone Enterprise archives;
  generated manifest hashes, ZIP CRCs, recovery payload inventories and required
  archive entries were checked.
  The Setup2 build had one `NU1701` warning for
  `Microsoft.Data.SqlClient.SNI 6.0.3`.
  The standalone Enterprise archive was transferred to the authorized VM and
  the real runtime helper staged and published its signer and recovery payloads
  in temporary root-owned runtime roots (291 and 219 files respectively); both
  roots were removed afterward. Follow-up disposable probes SIGKILLed an
  upgrader after candidate switch and first ran the actual staged recovery-host
  CLI in a private mount namespace. A further probe generated the recovery unit
  and protected wrapper with the production service helper;
  `systemd-analyze verify` accepted the unit, with only unrelated host
  XFS-accounting warnings. The generated wrapper then ran with its normal
  sanitized environment in a private mount namespace. The recovery host
  restored the prior verified runtime, cleared its journal, and resumed the
  fixture signer as active-but-disabled; the fake `systemctl` observed
  stop/show/start/show and no enable/disable calls. The real Portal remained
  active. No installed system unit or CA data was changed. This validates
  generated unit syntax and wrapper/recovery execution after process death, not
  installation through the systemd manager or reboot recovery.
  The release workflow now builds Linux assets in a separate Ubuntu job for
  prereleases, merges the Linux component manifest and files into the Windows
  release staging area, validates archives and checksums, and includes every
  manifest asset in GitHub attestations. Stable releases remain Windows-only.
  Linux Server packages are asset-only; the embedded Portal/Enterprise archives
  and `Setup2` are platform-routed installer components. The release-publishing
  tests passed (`pwsh -NoProfile -File FuseCP\Tools\Tests\ReleasePublishing.Tests.ps1`),
  the focused installer test filter reported 47 passed and 33 Linux-only skips
  (80 cases total) using
  `dotnet test FuseCP.Installer\Sources\FuseCP.UniversalInstaller.Tests\FuseCP.UniversalInstaller.Tests.csproj --configuration Release --no-restore --filter 'FullyQualifiedName~GitHubReleaseSelectionTests|FullyQualifiedName~ReleaseRoutingTests|FullyQualifiedName~LinuxEmbeddedPortalInstallationTests|FullyQualifiedName~LinuxEnterpriseCertificateSignerServiceTests|FullyQualifiedName~LinuxServerCertificateSignerTests|FullyQualifiedName~LinuxEnterpriseCertificateSignerRuntimeTests' -v minimal`,
  the Linux asset builder passed `bash -n`, and scoped `git diff --check`
  passed. The focused run is not a full installer suite; Windows skips all
  Linux-only signer runtime tests. Earlier isolated `linux-x64` archives and
  package fixtures did not validate the GitHub artifact handoff, merged
  manifest, or attestations. Workflow run
  `48413591111` built and uploaded the Linux artifact but failed the Windows
  verification step: 12 IIS site-naming cases lacked an isolated service
  controller, and 3 prerequisite cases lacked the packaged certificate scripts
  in test output. The test fixtures/output now include those dependencies; the
  isolated full installer suite passed with 254 passed, 54 Linux-only skips,
  and 0 failures, and solution synchronization passed. Follow-up run
  `48417227981` passed Windows verification and package builds and uploaded the
  Linux artifact, but failed in asset preparation because the workflow
  positionally splatted named manifest arguments. The correction to hashtable
  splatting passed manifest generation in run `48425998376`; that run then
  failed because the installer archive staging copied binaries but omitted
  the application `Tools` directory. `CreateSetupBuild` now copies the complete
  Tools tree into the archive staging folder, with a release regression test
  for path-preserving staging. Run `48434067924` verified the scripts were
  present but the startup check extracted only selected executables, omitting
  their Core dependency. The check now extracts the full installer archive.
  Run `48439977234` passed Linux asset generation, Windows verification,
  package build, and asset download, but startup still failed because Costura
  module initialization was explicitly disabled and its manual initializer
  has no call site. Costura now initializes during module load, before Main
  requires the embedded Core assembly, with a regression assertion. The
  follow-up [run 48447055237](https://github.com/FuseCPDevOPS/FuseCP/actions/runs/48447055237)
  succeeded end to end and published prerelease `v2.0.0-beta.9`. Linux and
  Windows assets, package startup, manifest/checksum validation, attestation
  creation and verification, and release publication all passed. Post-release
  checks matched all 12 manifest asset digests and 14 `SHA256SUMS` entries to
  GitHub's published asset digests, verified the release metadata digests, and
  confirmed the annotated tag targets the workflow commit. This validates the
  prerelease publishing path, not Linux production readiness or installed
  system upgrade/reboot recovery.
  Do not run the old installed signer setup command.
- On 2026-12-09, unintegrated signer and recovery staging gained 7z support in
  addition to ZIP. A selected-source full-package download helper re-resolves
  the release, compares its full-package metadata, downloads into private
  root-owned storage, and checks its SHA-256. An offline fixture covers full
  versus delta selection, source, version and metadata mismatches, checksum
  rejection, cancellation, permissions and cleanup. An isolated Release build
  passed with 0 warnings/errors, and the CI-selected Ubuntu root fixture filter
  passed 85/85. These fixtures do not establish release-manifest provenance or
  validate installed packages. At that earlier checkpoint these helpers were
  not wired into installer lifecycle operations and standalone Enterprise
  packaging still lacked the recovery host; see the current handoff above.
  Real signer deployment, interrupted-upgrade recovery and reboot remained open.
  Do not run the existing installed signer setup command.
- On 2026-12-09, an unintegrated systemd recovery watcher and assets were added.
  The root watcher retries lock contention every five seconds; other failures
  exit visibly and systemd restarts it. Its protected wrapper clears the
  environment before launching .NET, and the optional signer unit guard uses a
  privileged nonblocking transaction check. An isolated Release build passed
  with 0 warnings/errors and the CI-selected Ubuntu root fixture filter passed
  83/83. A disposable VM systemd probe used temporary units, a stand-in signer
  and a source-linked harness: it verified a running-but-disabled signer,
  live-upgrade exclusion, immediate rejection of a concurrent startup while the
  transaction lock was held, restoration after SIGKILL, retained rollback
  journal after a forced signer-start failure, and eventual retry/resumption
  without enabling the signer. The generated recovery unit's writable path was
  redirected to temporary test state; the probe did not deploy or test the real
  installed signer or its recovery-host dependency closure. Temporary units were
  removed; the Portal stayed active and installed signer inactive/disabled.
  Installer deployment, trusted .NET host validation, full-package download,
  real package lifecycle and reboot remain outstanding. Do not run the
  installed signer setup command.
- On 2026-12-09, the experimental embedded Portal release bundle gained a
  separate framework-dependent, code-only `SignerRecovery/` payload. Recovery
  staging validates its own inventory kind, required host/Mono files and
  checksum, excludes configuration, and rejects tampering. An upgrade-lifetime
  lock excludes recovery even when the transaction lock is released; a Linux
  fixture verifies that killing a separate lock holder releases that lock.
  The systemd adapter now rejects transitional service states instead of
  treating them as stopped. The isolated Release test build succeeded with
  0 warnings/errors. The CI-selected root Ubuntu `dotnet vstest` filter passed
  82/82. The experimental bundle built on the VM; its checksum and 218 code-only
  recovery entries were checked. A temporary harness staged and verified that
  locally checksummed bundle into a protected runtime; its published host
  rejected invalid maintenance arguments. This did not establish release
  provenance or test full dependency closure or a real recovery operation.
  The root-owned recovery service, protected .NET host,
  installer lifecycle wiring, full-package download, interrupted-upgrade
  wakeup/retry, and reboot test remain incomplete. The lifetime lock must be
  held by the eventual installer across the entire upgrade and signer restart.
  Existing installed signer setup must not be run.
- The administrator selected downloading the matching full release package
  for Linux signer upgrades; a delta package must not be treated as a complete
  signer runtime. The helper above is not yet integrated.
- The unintegrated runtime transaction now journals candidate-ready and
  rollback-ready phases. A recovery orchestrator holds a separate recovery
  lock while stopping and conditionally restarting an injected signer service,
  releases the transaction lock for startup, retains the journal on failure,
  and completes committed cleanup after restoring prior running-state intent.
  Startup checks reject pending or damaged candidates. Fixtures use fake
  service controls to exercise stopped/running states, stop/start failures,
  retries, concurrent recovery and partially completed committed cleanup.
  The isolated Release test-project build passed with zero warnings/errors;
  the CI-selected Ubuntu `dotnet vstest` filter passed 80/80. No systemd unit,
  trusted recovery-runtime deployment, signer-start guard or installer
  integration has been connected; real systemd, process-kill and reboot tests
  for this new orchestration remain outstanding. Do not run the installed
  signer setup command.
- Integration must arrange for an independently enabled root-owned recovery
  service to be waiting before an upgrade can create its journal. Signer
  startup must use the transaction startup check without waiting indefinitely
  for the upgrade lock: recovery stops the signer while holding that lock,
  so a blocking start guard can deadlock systemd. The coordinator must use
  its own trusted runtime, not the Portal or the runtime being replaced.
  Preserve the pending journal until a previously running signer is confirmed
  running, including when its unit was disabled; do not change enabled state.
- The runtime transaction exposes clean, pending and committed recovery
  states under its exclusive lock and rejects conflicting or orphaned state.
  A temporary standalone Ubuntu probe confirmed that a second process cannot
  recover while the upgrade lock is held, then sent SIGKILL to the process
  after its runtime switch and used a new process to restore the previous
  verified runtime and recover the recorded running-state intent. The probe
  did not operate systemd or restart the signer. The isolated Release
  test-project build passed with zero warnings/errors; the CI-selected Ubuntu
  `dotnet vstest` filter passed 76/76. Actual signer-start coordination,
  automatic process-death/reboot recovery, installer integration and service
  state restoration remain unimplemented; do not run the installed signer
  setup command.
- An unintegrated signer runtime transaction primitive now uses a root-owned
  flock, a flushed pending/committed journal, no-replace runtime renames, and
  verification of the previous runtime before rollback. Rollback retains the
  pending journal until the caller explicitly finishes it; committed cleanup
  can resume after partial deletion. Fixtures simulate interrupted filesystem
  states and a damaged candidate; they do not kill processes, reboot, or
  operate systemd. The isolated Release test-project build passed with zero
  warnings/errors, and the CI-selected Ubuntu fixture filter passed 76/76 as
  root using `dotnet vstest` on the isolated Windows-built assembly.
  The transaction is not wired to setup, the signer, or a recovery service;
  concurrent signer starts, process-death detection, service-state restoration
  and real installed-package recovery are still unimplemented. Do not run
  the installed signer setup command.
- On 2026-12-09, fresh signer runtime publication changed to Linux
  `renameat2` with `RENAME_NOREPLACE`, failing closed if atomic publication is
  unavailable. A concurrent fixture checks that exactly one publisher wins.
  Another fixture staged and published a checksum-verified runtime, generated
  signer assets referencing it, and executed their guard with a fake .NET
  host. The isolated Release test-project build passed with 0 warnings/errors;
  the CI-selected Ubuntu fixture filter passed 68/68. These tests do not install
  or start the real signer. The installer still points signer assets at the
  application runtime, and trusted installer integration, automatic recovery,
  service-state preservation and actual package lifecycle tests remain open.
- On 2026-12-09, verified ZIP staging gained a root-owned inventory of
  extracted signer file hashes and the selected package checksum.
  `VerifyVerifiedRuntime` rejects changed, missing, unlisted, linked or
  non-protected files and mismatched package checksums; `PublishVerifiedFresh`
  verifies before fresh publication. The inventory is not an independent
  signature and trusts protected root-owned storage. It does not authenticate
  the selected release and is not wired into the installer or recovery.
  The isolated Release test-project build passed with 0 warnings/errors. The
  CI-selected Linux fixture filter passed 66/66, and after additional inventory
  edge cases the focused runtime filter passed 4/4 on the authorized Ubuntu VM.
  Real installation, upgrade and interrupted-upgrade recovery remain untested
  and unimplemented; do not run the existing installed signer setup command.
- On 2026-12-09, conflict preflight was added before Linux Enterprise
  setup/reconfiguration and embedded Portal setup, in addition to the prior
  install/update checks. Enterprise setup was made virtual so the systemd
  installer can validate before its remove/configure/reinstall sequence. The
  isolated Release test-project build completed with 0 warnings and 0 errors;
  focused tests passed 27 with 4 Linux-only skips on Windows. The expanded
  CI-selected Linux fixture filter passed 66/66 on the authorized disposable
  Ubuntu VM. The preflight covers conflicting unmanaged unit/setup files only;
  it does not install or validate the isolated signer runtime. Durable recovery,
  trusted archive integration, service-state preservation and real install,
  crash, reboot and concurrent-start tests remain incomplete.
- On 2026-12-09, Linux Enterprise installation and update, fresh embedded
  Portal installation, and embedded Portal installation and update gained
  signer-asset conflict preflight before their normal mutation steps. A Portal
  without embedded Enterprise does not perform that preflight. The isolated
  Release test-project build completed with 0 warnings and 0 errors using
  `dotnet build FuseCP.Installer\Sources\FuseCP.UniversalInstaller.Tests\FuseCP.UniversalInstaller.Tests.csproj --configuration Release --no-restore -v minimal`.
  The focused Windows `dotnet test` filter for
  `LinuxEmbeddedPortalInstallationTests|LinuxEnterpriseCertificateSignerServiceTests`
  passed 25 tests and skipped 4 Linux-only tests. The full CI-selected Linux
  filter from `.github/workflows/test-release.yaml` passed 64/64 as root on the
  authorized disposable Ubuntu VM using `dotnet vstest` and the isolated
  Windows-built assembly. These are fixture tests, not real installation or
  crash/reboot validation. The separate recovery coordinator and isolated
  runtime integration remain unimplemented; do not run the existing installed
  signer setup command.
- A new, not-yet-integrated signer staging path copies a ZIP to private
  root-owned storage before checking the supplied SHA-256 and extracting
  code-only files. It rejects checksum mismatches, traversal, duplicate
  runtime files, linked/special entries and a symlink archive. The checksum
  still must be taken from the selected trusted release; the helper does not
  establish manifest provenance. The isolated Windows test-project build
  passed with 0 warnings/errors, and the CI-selected Ubuntu fixture filter
  passed 57/57 with `dotnet vstest` and the filter in
  `.github/workflows/test-release.yaml`.
  A temporary source-linked Ubuntu probe staged and published the existing
  experimental bundle, confirmed the Enterprise assembly bytes and excluded
  appsettings. Its checksum was calculated locally, so it validated package
  layout, not provenance or installation. Setup/update integration, recovery,
  actual installed-package testing and reboot/crash validation remain open.
- On 2026-12-09, signer asset installation and removal gained a preflight
  for both managed files; Enterprise and embedded Portal removal check those
  assets before stopping services. On the authorized Ubuntu VM, a private
  fixture copy ran
  `dotnet vstest FuseCP.UniversalInstaller.Tests.dll --TestCaseFilter:"FullyQualifiedName~LinuxEnterpriseCertificateSignerServiceTests|FullyQualifiedName~LinuxEnterpriseCertificateSignerRuntimeTests"`
  and passed 9/9, including unmanaged and dangling-link setup-command
  conflicts. A later full-filter run also covered FIFO rejection. The isolated
  Windows test-project build passed with 0 warnings
  and 0 errors. The preflight does not make file writes transactional or
  implement trusted-package provenance, setup/update integration, or crash
  recovery. The existing installed setup command remains unsafe to run.
- The administrator approved a separate root-owned systemd recovery
  coordinator enabled independently of the signer. Its durable recovery,
  signer-start coordination, and running-state restoration after a crash or
  reboot are not implemented. The full CI-selected Linux installer and
  certificate fixture filter subsequently passed 56/56 as root on the
  disposable Ubuntu VM, using the isolated Windows-built test assembly with
  `dotnet vstest` and the filter in `.github/workflows/test-release.yaml`.
  This is not an installed-package or interrupted-upgrade validation.
- A disposable Ubuntu embedded Portal installation completed and created its
  SQLite database (96 tables, 31 migration-history rows), but the first HTTP
  request returned 500. The unprivileged Portal account has no home directory;
  a separate named-mutex probe failed until a private systemd runtime directory
  was supplied. The test service also listened on `*:9001` despite a
  `localhost` URL, while the VM firewall was inactive. The test Portal was
  stopped and disabled; the registered Server remained active. A private-network
  probe with the runtime-directory and loopback-binding changes listened only
  on `127.0.0.1`, but returned HTTP 500 because the package lacks
  `FuseCP.Portal.Modules.dll`. Adding that assembly to a disposable copy
  advanced to a redirect; the redirected page still failed because the
  published payload lacks WebForms `Web.config`. A diagnostic copy using
  `Web6.config` then failed with a missing session-validation key; it is not
  a validated configuration or a safe deployment fix. CI publishing now
  separately includes the Portal module assembly and runtime content plus the
  established `Core.Web.config`; bundle and installer preflight reject missing
  essential files. An assembled disposable copy ran as `fusecp-portal` in a
  private network namespace, rendered the login form and authenticated against
  a copied SQLite database: HTTP 200, authentication cookie and logout marker,
  without the login form or a skin-load error. The private probe was stopped;
  the registered Server remained active. This does not validate a fresh install
  from the corrected bundle, session-security parity with `Web6.config`, signer
  provisioning or end-to-end enrollment. The modified CI workflow has not yet
  run in Actions.
- An experimental bundle passed SHA256SUMS, manifest hashes and required
  archive-content checks, but the fresh-VM wizard exposed stale source in the
  isolated build workspace: Enter on the install-folder field went Back. That
  bundle was removed. After synchronizing and rebuilding, a fresh Ubuntu
  26.04.1 VM installation completed with SQLite; Enter advanced correctly and
  the unprivileged Portal listened on `127.0.0.1:19004`. The first login attempt
  caused an OOM kill on the 1.5 GiB VM; after increasing VM memory, login
  succeeded with HTTP 200, an authentication cookie and a logout marker.
  The Setup2 build had NU1701 warnings; the modified CI workflow has not run.
  Actual signer setup found CRLF in the cross-built shell script. Source now
  writes Unix line endings and four Windows-built signer tests passed on Linux.
  The installed test bundle predates that source fix. After manually normalizing
  the test VM's managed unit and script, real setup
  created separate non-root identities and a host-encrypted credential that
  round-tripped, without plaintext passphrase in the CA files. Signer startup
  then failed because its identity cannot traverse the Enterprise `bin_dotnet`
  directory. The failing signer was stopped and disabled; this permission
  boundary needs a secure deployment design before lifecycle testing. The
  administrator selected a separate root-owned signer runtime rather than
  sharing the Portal file group. A temporary code-only runtime on the VM
  allowed the signer to read its assembly without reading Enterprise settings,
  but signer startup then rejected systemd's credential permissions: systemd
  delivered mode 0440 files with an ACL granting the signer read access and
  granting the owning group no permissions. The signer now opens each credential
  without following a final symlink and validates the root-owned file, its
  mode and the exact named-user ACL on the same descriptor. An isolated
  Enterprise build started the real signer using systemd credentials and
  produced its listening socket; the test service was then stopped and its
  temporary runtime restored. A durable isolated-runtime installation is still
  required. Do not run the installed root setup command while it points to
  application-writable Enterprise binaries.
  For an interrupted signer-runtime upgrade, the administrator selected
  automatic restoration of the previous verified runtime and signer resumption.
  This applies to installer runtime upgrades, not certificate snapshot recovery.
  A code-only runtime extracted directly from the checksum-verified experimental
  Portal package, with the current isolated Enterprise Code build substituted,
  started the real signer with systemd credentials on the disposable VM.
  It excluded application configuration, and the temporary unit change and
  probe runtime were removed afterward. This validates package dependency
  completeness for that probe, not installer integration or upgrade recovery.
  Newly generated setup commands now fail closed for untrusted runtime paths;
  newly generated units run the same check before starting the signer. The
  guard checks root ownership, non-root write access, special files, symlinks
  and hard links in both signer and .NET host/shared-framework trees. The
  generated systemd unit started the signer against the
  protected test runtime and rejected the same runtime after a DLL was made
  group-writable on the disposable VM; its original unit and runtime were
  restored afterward. Existing installed units are not automatically
  updated, and the guard does not validate package provenance or install an
  isolated runtime.
  The CI-selected installer/certificate test set discovered 49 cases and passed
  28 with 21 Linux-only cases skipped on Windows. The same Windows-built test
  assembly and expanded CI filter were run as root on the disposable Ubuntu
  VM with `dotnet vstest` and passed all 55 cases. The new staging fixture checks
  protected code-only copying, unsafe files and fresh publication; this helper
  is not wired into installation. A partial fresh-install integration was removed
  because it would break existing embedded setup/update after mutation. Signer
  setup, standalone and embedded installation, upgrade, cleanup and automatic
  interrupted-runtime-upgrade recovery still need a complete safe integration.
  These are isolated fixture tests, not validation of the installed certificate
  lifecycle.
  Bundle structure is not an installation or lifecycle validation.
- The runtime-directory, loopback-listener and console default-button changes
  passed 47 focused installer tests (3 skipped), including a real local HTTPS
  request. The bundle guard rejected each of three missing inputs in a
  disposable fixture. Unix provider and Web Services isolated-output builds
  passed. A Portal Modules build used
  an isolated output directory but existing Portal project targets still wrote
  `bin/Web.config` and attempted cleanup of `bin/WebServices` and `bin/refs` in
  the checkout. Their previous contents are unknown. Those targets now use
  `OutputPath`; a separate project-copy test confirmed an overridden output
  preserves sentinel files in the default `bin`. The generated designer-file
  side effect was reverted. Full Portal Modules builds should still use an
  isolated source copy because they can regenerate designer files.
- Linux certificate issuance, activation, scheduled renewal and internal
  identified-recovery entry points are enabled in code; the previous Linux
  lifecycle feature gates were removed at the administrator's direction.
  Existing authentication, pinning, writer coordination and helper checks
  remain enforced. The ServerEdit certificate page now supports Windows and
  Linux, with read-only live fingerprint inspection and explicit administrator
  confirmation before importing a replacement pin. Issuance remains a separate
  action.
- A fingerprint import rechecks the live certificate and authenticated Server
  connection before changing the pin. It does not clear a stale operation or
  accept a restored Server automatically; a pending or inconsistent operation
  remains blocked for administrator recovery.
  Existing helper startup checks reject tested partial-restored state, and the
  previously installed helper rejected one legacy activation against an active
  version-2 journal in an isolated VM. No automatic detection of a fully
  consistent snapshot rollback is planned; these local checks cannot prove it
  happened.
- Durable configuration evidence is now persisted. A random per-Server
  `ServerCertificateConfigurationStates.ConfigurationIdentity` is bound to
  each new certificate operation through `TargetConfigurationIdentity`;
  recovery also checks the registered Server fields, certificate pin, OS
  service/provider identity, operation owner and authenticated helper identity.
  The identity is independent of credentials and contains no secret-derived
  value.
- Database writer guards now cover Server, service, service-property,
  provider, provider-default and provider-group changes. They rotate the
  configuration identity and reject protected changes while certificate work
  is pending, including writes from older application binaries after these
  migrations are applied. Cooperating DataProvider paths retain their existing
  EF/stored-procedure selection and transaction ownership.
- The source-linked isolated operation/recovery suite passed 277 tests.
  Separate SQL Server DataProvider integration runs passed in both EF and
  stored-procedure modes. SQL Server direct-writer guards, identity
  rotation/rollback and `UpdateServer` coordination were verified on a
  per-user LocalDB instance. A fresh 34-migration chain and the regenerated
  idempotent install script are now validated; the installer passed twice
  against a blank disposable database. See the SQL Server follow-up below.
- MariaDB 12.2.2 was tested through `MySqlDbContext` on an isolated scratch
  database. The two certificate identity/writer-guard migrations applied on a
  manually seeded pre-target baseline, installing 16 triggers and five guard
  procedures. Direct SQL tests blocked 16 representative writes across all
  six guarded tables; identity rotation and the `Certificate:PinUpdate` and
  `Configuration:Writing` exceptions passed. This does not validate the
  DataProvider writer path or a full install.
- MariaDB 12.2.2 now passes the complete 30-migration MySQL EF chain on a fresh
  disposable database. The generated idempotent MySQL install script also
  passes through `DatabaseUtils.RunSqlScript` twice, retaining all 30 history
  rows and creating the expected brute-force tables. This validates fresh
  MariaDB installation, not upgrades containing tenant `Services` rows that
  reference removed providers.
- Legacy MySQL/PostgreSQL migration fixes remove orphan ProviderID 55 defaults,
  delete dependent `ServiceDefaultProperties` before removing providers, and
  stop later migrations from recreating the brute-force tables already added
  by `AddBruteForceProtection`. PostgreSQL 18 now passes its full 31-migration
  chain and generated installer twice on a disposable database; the six
  writer triggers and direct-SQL guard assertions also passed. MariaDB
  12.2.2 passes its full 30-migration chain, generated installer twice, and
  DataProvider writer checks through `MySqlDbContext`. A separate MySQL
  Community Server 26.10.0 install and writer-guard validation is recorded
  below.
- Runtime writer enforcement has been exercised on SQLite, SQL Server
  LocalDB, MariaDB 12.2.2, PostgreSQL 18, and MySQL Community Server 26.10.0.
  Recovery behavior across all providers and the administrator-only recovery
  path remain outstanding. Full consistent snapshot rollback detection is not
  planned; follow the manual administrator restore policy. Linux enrollment
  and renewal are enabled in code, but public recovery remains unavailable.
- Earlier installed startup/socket smoke checks used the older experimental
  VM package. Current-code Server/helper replacement, live reload, journal
  reopening, partial-state restore rejection and fenced rollback/retry passed
  in isolated VM systemd instances. The previously installed helper executable
  also rejected a valid legacy activation request against version-2 state
  without changing its test configuration or TLS pin. The registered
  installation was not upgraded or mutated. Complete Enterprise enrollment
  and scheduled renewal remain untested. Linux lifecycle is enabled in code,
  but this work is not a production-readiness approval.
- Linux service ownership has now been corrected in the installer code:
  systemd Linux Enterprise setup creates/reuses a non-root service account and
  installs Enterprise as `fusecp-core.service`, rather than using
  the shared ASP.NET Core host. It installs the signer unit and root-only setup
  command as Enterprise-owned assets; signer provisioning remains explicit and
  does not enable or start the signer.
- A fresh systemd Linux embedded-Portal path now runs Portal and Enterprise in
  one unprivileged `fusecp-portal.service`; the Server remains separate and
  privileged, while the certificate signer remains a separately provisioned
  service identity. Build and Test workflows generate/check an experimental
  offline bundle, but do not add it to published releases. A previous bundle
  omitted `App_Data/SiteSettings.config`; the publish and bundle/preflight
  checks now require it and `Default.aspx`.
- A disposable VM installation created partial Portal/Enterprise files and a
  SQLite database, but the Portal process exited after installation. The
  startup error traced to WebForms selecting the installation root rather than
  the published `bin_dotnet` content directory, then trying to create
  `App_Data` there as the unprivileged service user. Linux now explicitly sets
  the WebForms physical path to `AppContext.BaseDirectory`. Installer settings
  serialization also omits the one-time ServerAdmin password/update flag while
  retaining those values in memory. Linux Portal service setup now waits two
  seconds and fails/rolls back the unit if the service is no longer running.
- Focused embedded-Portal, settings-serialization and Linux systemd tests passed
  32/32 with 3 skipped. An isolated Portal publish and Installer.Core build
  succeeded; the test-only offline bundle passed its SHA256SUMS check. A fresh
  VM retest was not started because local Computer Use policy blocked access to
  the Windows Terminal before installer input. The new target and port remain
  unused. The prior partial installation and database remain preserved; its
  failed test Portal unit was removed. The registered Server remains active
  with PID 41582; the signer remains inactive and no CA-state directory exists.
  Successful Portal service startup, sign-in and provider migrations remain
  unvalidated.
- The console UI now numbers button-only menus with two to nine options when
  the numbered lines fit the terminal. Pressing a number activates its button;
  forms with text fields or checkboxes retain existing navigation. Six focused
  menu tests passed, and the isolated embedded Setup2 build succeeded with one
  NU1701 warning. A separate disposable-VM test bundle contains the rebuilt
  console DLL and embedded Setup2, with archive and manifest hashes verified;
  the user reported that the numbered menu works in Royal TS/Rebex. The full
  wizard and fresh installation have not yet been verified.
- The user reported invisible prerequisite values and installation-path text
  in that SSH client. An isolated .NET console probe with `TERM=xterm`
  reproduced the problem: .NET emitted black foreground and black background
  for the previous black-on-dark-gray field colors. A gray-on-dark-blue probe
  was readable according to the user. Non-Windows text fields, focused buttons
  and progress backgrounds now use dark blue; Windows colors are unchanged.
  The focused console/installer regression run passed 16 tests with 3 skipped;
  isolated Setup2 rebuilt with one NU1701 warning. A separate VM bundle was
  staged and its archive and manifest hashes verified. The user's screenshot
  confirms the installer path is now readable in Royal TS/Rebex; the full
  installation remains unvalidated.
- The Server package no longer contains Enterprise binaries or signer assets.
  Upgrade hooks stop/disable only the legacy signer unit when systemd identifies
  it as package-owned, never restart it, and leave an Enterprise-owned
  `/etc/systemd/system` unit untouched. Server package removal no longer manages
  the signer. CA/configuration state is preserved.
- The new Enterprise signer-unit/setup-command and service identity tests
  passed 4/4 under WSL (.NET SDK 10.0.114). The package lifecycle fixture
  passed, including legacy signer migration/rollback and Enterprise-owned-unit
  preservation. Debian/RPM
  version-build fixtures passed and verified signer exclusion. Isolated
  `FuseCP.UniversalInstaller.Core` and `FuseCP.Core` builds passed
  with 0 warnings and 0 errors. These checks do not install a package or alter
  systemd state. The earlier 24/24 Linux certificate-filter and 2/2 protected
  provisioning results covered the previous Server-bundled design; they are not
  validation of this ownership change. Actual package installation, CA
  provisioning on a disposable VM, Enterprise enrollment/recovery, and
  scheduled renewal with live reload remain unvalidated.

### Remaining work and completion criteria

1. Durable original Server/service-setting identity is implemented using a
   persisted random configuration identity and operation binding, without
   storing plaintext credentials or deriving an identifier from secrets.
   Validate recovery behavior on each supported database provider; the
   isolated recovery regression suite currently exercises SQLite only.
   Fresh MariaDB migration application is now separately validated below.
2. Database triggers now protect direct EF/SQL writes, provider definitions
   and older application binaries after migration, in addition to the
   transaction-owning application writers. Runtime writer checks pass on
   SQLite, SQL Server LocalDB, MariaDB 12.2.2 and PostgreSQL 18. SQL Server's
   full fresh migration chain, generated installer and DataProvider EF/stored-
   procedure paths now pass. MariaDB and PostgreSQL full chains and generated
   installers also pass; MariaDB upgrade preservation with tenant services
   referencing retired providers remains unvalidated. MySQL Community Server
   26.10.0 full installer and representative writer checks now pass (see
   follow-up below).
3. Keep the existing fail-closed checks for observable partial restores and
   the tested legacy-helper rejection. No automated detection or full snapshot
   rollback/downgrade test is planned: a fully consistent rollback cannot be
   identified locally, so the restore policy requires administrator
   intervention before certificate work resumes. Continue testing stale
   operation/configuration identities and abrupt interruption during
   certificate replacement and rollback; discarded replies and orderly helper
   restarts do not cover those failure modes.
4. The ServerEdit page provides an administrator-only inspect/confirm/import
   flow. Inspection uses a TLS handshake without sending Server credentials;
   import rechecks that fingerprint, verifies the authenticated pinned Server
   connection, and updates only the stored pin under the configuration writer
   guard. Issuance and activation remain separate confirmed actions. The Portal
   must not automatically mark a restore complete, clear stale operation
   state, or resume renewal merely because a fingerprint matches. Preserve
   original-operation ownership, authenticated helper identity, safe
   rollback/retry and owner-guarded pin completion.
5. Validate protected CA signer provisioning and the complete Enterprise
   controller-to-Server path on the authorized disposable VM: enrollment,
   interrupted-operation recovery, certificate/pin completion and actual
   scheduled renewal with live reload. The setup logic tests and package archive
   checks now pass, but use simulated system commands and do not validate actual
   host credential encryption or package installation. Repeat against the
   installed current package; the isolated systemd checks did not upgrade the
   registered package.
6. Record exact results and outstanding failures here and in
   `artifacts/PANEL_PROVIDER_TEST_WORKBOOK.md`. Linux lifecycle feature gates
   have been removed at the administrator's direction. Do not treat this code
   enablement as production-ready until the full path and safeguards have
   passed validation and received human review; component results are not a
   release-readiness decision.
7. Validate the experimental Linux embedded-Portal offline bundle on the
   authorized disposable systemd VM: fresh installation, Portal/embedded
   Enterprise startup, non-root Portal identity, signer separation and
   provisioning, and a disposable database. Test provider installation paths
   separately where safe. The CI bundle check validates packaging structure
   only; the artifact is not a published release or production installer. The
   assembled private copy passed SQLite sign-in. A fresh SQLite installation
   and sign-in passed on the resized VM. The provisioned signer still requires
   an isolated runtime and secure systemd credential ACL validation.

### Configuration identity and writer-guard database changes

- **EF impact:** Added `ServerCertificateConfigurationState` and its model
  configuration, and added nullable `TargetConfigurationIdentity` to
  `ServerCertificateOperation`. Generated provider migrations:
  `20261207094322_AddServerCertificateConfigurationIdentity` (SQLite),
  `20261207094350_AddServerCertificateConfigurationIdentity` (SQL Server),
  `20261207094403_AddServerCertificateConfigurationIdentity` (MySQL), and
  `20261207094415_AddServerCertificateConfigurationIdentity` (PostgreSQL).
  Each provider also has
  `20261207102500_ProtectServerCertificateConfigurationWriters`. The existing
  SQLite and PostgreSQL model snapshots were regenerated; this tree has no
  active SQL Server or MySQL model snapshot.
- **SQL impact:** Adds the per-Server identity table and operation binding
  column, backfills identities for registered Servers, and installs
  provider-specific guards that reject protected writes during an active
  certificate operation and rotate identity after configuration writes.
- **Generated artifacts:** Updated the provider migration install scripts and
  their copies under `FuseCP/Database/` for SQLite, SQL Server, PostgreSQL and
  MySQL. SQLite migration-chain/direct-SQL trigger tests pass. SQL Server's
  fresh 34-migration chain and regenerated installer pass on disposable
  LocalDB; the installer was applied twice and retained all 34 history rows,
  the fingerprint column, six enabled writer triggers and five expected
  procedures. PostgreSQL's complete 31-migration chain, installer and direct
  guard checks pass on PostgreSQL 18. The 30-migration MySQL chain and
  generated installer pass on MariaDB 12.2.2. These results do not establish
  MySQL Server compatibility or MariaDB populated-upgrade preservation.

### Isolated SQL Server writer validation (2026-12-07)

- Used only the per-user `MSSQLLocalDB` instance and uniquely named disposable
  databases. No shared SQL Server database or Windows service was changed.
  Earlier direct-writer tests used a hand-seeded pre-change baseline; the
  subsequent full-chain, populated upgrade/downgrade and installer tests are
  recorded in the SQL Server follow-up below.
- To isolate the writer changes, created a minimal schema representing the
  pre-change state, seeded the earlier migration history, and applied the
  configuration-identity and writer-guard migrations through EF. Verified
  all six SQL Server triggers were enabled and the initial identity backfill
  had no missing Server rows.
- SQL assertions passed for identity rotation on Server, service,
  service-property, provider, provider-default and provider-group changes;
  active certificate operations blocked direct SQL writes and unauthorized
  pin changes; the `PinUpdate` exception worked; transaction rollback reverted
  identity rotation; and the production `UpdateServer` procedure respected
  the guard.
- The actual `DataProvider.UpdateServer` EF and stored-procedure branches
  both passed through their configuration-write coordination transaction.
  The first EF run exposed SQL Server's `OUTPUT`/trigger incompatibility.
  `ServerConfiguration` now disables the SQL Server output clause for
  `Servers`, and a focused model-metadata regression test covers that setting.
- The source-linked isolated suite command
  `dotnet test .\RecoveryEvidence.Tests.csproj --no-restore -v minimal`
  passed 277 tests after removing the temporary LocalDB test source. The
  separate DataProvider integration test passed in EF and stored-procedure
  modes against the regenerated SQL Server installer database. The suite is
  not a substitute for end-to-end Linux enrollment, scheduled renewal, or
  snapshot/downgrade recovery tests.

Continuation safety: Windows is shared. Use isolated source-linked tests and
build outputs; do not run normal Enterprise/Server test assembly setup/cleanup,
write to checkout runtime paths, modify shared database data or restart shared
Windows services. Service operations are authorized only on the disposable
Ubuntu VM. Preserve unrelated local configuration, localization and submodule
changes. Keep generated migrations, snapshots and install SQL synchronized
through repository tooling for all four providers.

## P-384 default and upgrade order

- New Windows Server CA keys and Server CSR keys use ECDSA P-384 and
  SHA-384. Issuance and activation continue to accept existing P-256 keys;
  supported RSA issuance remains unchanged. Certificate fingerprints remain
  SHA-256. P-384 is not post-quantum cryptography.
- Upgrade every Enterprise instance and its signer to versions accepting
  P-384 CSRs before deploying the Windows OS provider that generates them.
  Upgrade the Server activation helper before deploying the provider, since
  the daily task may issue and activate a replacement automatically. Complete
  the other protocol upgrades described below before attempting issuance.
  Mixed older components may reject the new keys.
- The upgrade does not automatically replace an existing CA. Existing enrolled
  Server certificates remain subject to the normal renewal schedule; renewed
  certificates use the upgraded provider's new keys. Replacing an existing CA
  changes trust and pins and requires a separately designed and validated
  migration and recovery procedure; do not reinitialize a live CA as an upgrade
  step.
- Isolated issuer and Windows CA-key validation tests passed for P-256 and
  P-384 combinations and rejection of P-521; the isolated activator algorithm
  selection test passed. The Windows 2016 provider compiled in isolated output.
  The new CA bootstrap path remains untested on real infrastructure.
- On 2026-12-04 the P-384 support and renewal-error email source changes were
  deployed to the authorized local test installation. Enterprise and the
  signer were updated first, followed by the Server activator and Windows
  provider. The previous binaries were backed up and deployment hashes
  verified. The signer, activator, and affected IIS pools were running after
  restart; the Portal returned a login redirect and the Server returned HTTP
  200. The activator was unexpectedly stopped during the Enterprise phase;
  its stop cause was not established, and it was restarted before continuing.
  The existing CA and Server certificates were not changed, and no
  database migration was applied.
- On 2026-12-04 an administrator authorized an issuance and activation test
  for local test Server 9 (`127.0.0.1:9003`). Enterprise issued a new
  certificate from the existing P-256 CA; its P-384 public key, SHA-256
  fingerprint and chain were verified before activation. The Portal reported
  successful IIS activation and Enterprise pin update with rollback retained.
  An independent pinned TLS probe confirmed the expected P-384 certificate,
  hostname and TLS 1.3. This was manual issuance, not a scheduled renewal.
- An authorized simulated renewal-error summary was attempted through the
  renewal email sender, with test-only content. The configured local SMTP
  port 25 initially refused connections. After the administrator authorized
  starting the manually configured MailEnable SMTP Connector, a second
  attempt also returned `-1921`; no successful acceptance was confirmed.
  Diagnostics found the configured SMTP authentication password absent.
  The local connection did not use TLS, and the connector listens on all
  interfaces. After SMTP settings were saved, authentication succeeded and
  one test summary was accepted by SMTP. The administrator then authorized
  starting the MailEnable transfer and postoffice services; the inbound SMTP
  queue dropped from one file to zero, and the administrator confirmed receipt.
  All three services were left running. A real scheduled renewal remains
  unverified.
- The administrator-only System Settings page was temporarily restored so an
  administrator could save SMTP settings. Its uncommitted menu change was
  subsequently reverted at the user's request; saved SMTP settings were kept.

## Server certificate revocation

- Portal banner source changes add persistent notifications addressed to all
  users, an actual database role, or an individual user. Certificate expiry
  and renewal-failure alerts are restricted to administrator-role accounts.
  Expiry is calculated on request; failures are stored until successful
  renewal or daily reconciliation confirms a valid replacement is pinned.
  Notification failures are logged and do not stop renewal attempts. The
  daily email digest remains unimplemented.
- The renewal task sends one plain-text summary per run when it encounters
  errors, and sends nothing for a successful run. It uses the Server
  administrator account's email as recipient and the configured SMTP username
  as sender, following the existing scheduled-report convention. Configure
  both as usable email addresses; missing settings or SMTP failures are logged
  in the task. The message contains Server IDs and directs administrators to
  the task log for details. Actual SMTP delivery has not been tested.
- The notification table has generated migrations and install scripts for all
  four database providers. Four isolated notification and SQLite-upgrade
  tests passed. SQL Server, PostgreSQL and MySQL/MariaDB notification upgrades,
  reseller/user browser isolation and real scheduled renewal remain untested.
- On 2026-12-04 the banner was deployed to the authorized local test
  installation. A copy-only SQL Server backup was verified, and the generated
  `AddPortalNotifications` delta was rehearsed in a rolled-back transaction
  before application. The Portal and Enterprise binaries were backed up and
  replaced; both IIS pools and the certificate signer were restarted. The
  migration record and seven-column table were verified. A temporary
  user-targeted notification appeared in the authenticated administrator's
  Portal and disappeared after its test row was removed. Actual renewal
  failure alerts and other roles have not been tested in the live Portal.
- Renewal task work in progress: source changes register a daily 02:00 local
  schedule at Enterprise startup and renew enrolled, pinned Windows Servers
  at or inside the 30-day window. They issue a replacement and activate it;
  per-Server failures are written to the task log. Existing manual issuance
  retains its original reuse behavior. The schedule is created without a
  database migration and the administrator can change its time, but not
  disable, delete or change its daily cadence through the scheduler API.
- These startup changes force the **entire Enterprise scheduler** on, including
  other enabled schedules, even if configured off. Freeze mode can still skip
  executions. The user explicitly chose this behavior. Administrators must
  avoid revocation while scheduled issuance, activation, rollback or delayed
  helper work is in progress.
- Twenty-five isolated SQLite enrollment and schedule tests passed, including
  registration, repeat registration, invalid metadata, duplicate detection,
  and preservation of wall-clock values when tagging schedule updates as UTC
  for PostgreSQL.
  Isolated compile-only checks of the standalone and embedded startup code
  passed. Actual scheduled renewal/activation has not been verified;
  PostgreSQL and MySQL/MariaDB startup, cross-provider registration, time-zone
  behavior, and production readiness remain open.
- On 2026-12-04 the renewal changes were deployed to the authorized local
  test installation. A copy-only SQL Server database backup was verified
  before deployment, and the previous Portal and Enterprise binaries were
  saved in the session backup directory. The Portal and Enterprise IIS pools
  and certificate signer were restarted; the Server activator was not stopped.
  SQL Server registered one enabled daily renewal schedule for 02:00 on
  2026-12-05, and the authenticated Portal displayed it. The Portal HTTPS
  probe returned 200 and the signer and both application pools were running.
  No enrolled certificate was within 30 days of expiry at deployment; no
  scheduled run or certificate renewal was performed.

- Current design: the administrator is responsible for ensuring that
  issuance, activation, rollback and delayed helper work are not running
  before revoking. The action does not automatically coordinate with them.
  Overlapping operations can leave the Server binding and Enterprise pin
  mismatched and require manual repair. A timeout or Enterprise process exit
  does not establish that the helper has stopped.
- Before use, apply the revocation migration and update every Enterprise
  instance that can contact Servers; older versions do not enforce revocation.
  Verify the fingerprint and the intended replacement before revoking an
  active certificate: Enterprise will stop managing Servers that present it.
  If the status of an earlier operation is uncertain, resolve that uncertainty
  before proceeding. The confirmation warns about the operational restriction.
  Revocation affects all matching enrollment fingerprints in Enterprise only;
  it does not change the Server certificate or system trust stores. Requests
  already in flight may complete. Recovery remains unavailable.
- The source now exposes the administrator-confirmed revocation action without
  the test-only environment gate and displays revoked inventory entries.
  Twenty-eight isolated enrollment and revocation tests passed, including
  authorization, confirmation, fingerprint-wide revocation and inventory
  status. The Enterprise service, generated client, Portal and Portal Modules
  compiled with isolated output; the generated REST action uses POST.
  The local test installation was updated and the obsolete Portal pool opt-in
  removed. The two FuseCP IIS pools and signer were restarted with operator
  confirmation; the authenticated CA page displayed the new warning and
  Revoke button, and its confirmation was cancelled. No certificate was
  revoked. An accepted Portal postback, actual end-to-end revocation and
  production deployment have not yet been validated.
- The entries below are historical checkpoints. References in those entries
  to production revocation being blocked reflect the earlier automatic
  coordination design, not the current administrator-managed restriction.

- On 2026-12-04 the Portal JavaScript failure was traced to the earlier
  compile-only deployment omitting embedded resources. Portal and Portal
  Modules were rebuilt with `PrepareResources`, deployed, and the Portal pool
  restarted. On the authenticated CA page both WebResource requests returned
  HTTP 200, `ShowProgressDialogInternal` was present, and a reload produced no
  page errors. The isolated build used
  `-t:PrepareResources;Compile;CopyFilesToOutputDirectory`; a `Compile`-only
  output is not suitable for deployment because it can omit embedded resources.
  No revocation was performed. Production revocation remains blocked until
  activation and rollback participate in durable coordination.
- On 2026-12-04 the disposable local SQL Server database `FuseCP` received
  `AddServerCertificateRevocation`, `AddServerCertificateOperations`, and
  `AddServerCertificateOperationTarget`. The EF-generated delta was rehearsed
  in a rolled-back transaction before application. A copy-only database backup
  was created with checksum and verified with `RESTORE VERIFYONLY`.
  The Enterprise and Portal binaries were deployed, their IIS pools and the
  certificate signer were restarted. This Portal invokes Enterprise in-process
  using an assembly URL, so the test-only opt-in is on the Portal pool, not
  the separate Enterprise pool. Both pools and the signer are running;
  Portal login responds and the Enterprise SOAP WSDL advertises the revocation
  operation. After signing in again, the CA page loaded with the action enabled;
  its confirmation appeared and cancellation was tested without revoking a
  certificate. An accepted postback and actual revocation remain unverified.
  At that checkpoint the page reported a `WebResource.axd` 404 and
  `ShowProgressDialogInternal` JavaScript error; the subsequent resource-complete
  deployment above fixed those errors. Remove the Portal pool opt-in after
  disposable testing.
  The migrations add nullable revocation columns, the operations table and its
  nullable target identity columns; no generated install scripts were changed
  during deployment.
- On 2026-12-04, reran the isolated enrollment/revocation selection: 29 passed.
  Separately, 23 isolated certificate fingerprint and HTTPS transport tests
  passed. At that checkpoint, the test-only action was not deployed and no
  authenticated end-to-end revocation had been performed.
- Production revocation is not available. An explicitly opted-in,
  **uncoordinated test-only** action is now present in source for disposable
  environments, as authorized by the user. It is deployed locally for testing,
  but has not been end-to-end validated. The Enterprise process must have
  `FUSECP_TEST_ONLY_UNCOORDINATED_CERTIFICATE_REVOCATION=1` to enable it;
  absence or any other value disables it. The CA inventory shows a test-only
  button and warns that activation and rollback are not coordinated.
  The action requires an active non-demo administrator with a positive user
  ID and an explicit confirmation; the built-in supervisor fallback cannot
  perform it. The generated Enterprise REST contract uses POST. Revocation
  applies to every matching enrollment fingerprint and does not change the
  Server certificate or system trust stores.
  **Do not use this bypass outside disposable tests.** It does not reject
  concurrent issuance, activation, rollback or delayed helper work; a race can
  leave the Server binding and Enterprise pin mismatched. Revoking the active
  certificate interrupts Enterprise management, already in-flight requests
  may complete, and older Enterprise instances do not enforce revocation.
  Isolate or update other Enterprise instances and do not test while any
  certificate operation or helper rollback may still be running. Do not infer
  quiescence from a timeout or Enterprise process exit.
  Recovery remains unavailable. Remove the opt-in after testing; this bypass
  is not a replacement for durable coordination.
- The test-only controller and duplicate-fingerprint revocation were exercised
  using a disposable SQLite database, including missing/misconfigured opt-in,
  missing confirmation, unauthenticated, non-administrator, demo, suspended,
  invalid-status and supervisor callers. Twenty-nine isolated enrollment and
  revocation cases passed. The Enterprise generated contract was inspected for
  POST; the Enterprise service, generated client, Portal and Portal Modules
  compiled with isolated output, without deployment post-build targets. The
  first isolated service compile attempt failed while generator output was
  shared in parallel; the serial retry passed.
  Neither the actual authenticated SOAP/REST route nor Portal postback has
  been exercised. No service, live database, certificate, or local runtime
  configuration was changed in this pass.

  ```powershell
  dotnet test C:\Users\Administrator\.copilot\session-state\a0fcacd2-59ed-4063-9660-c3bc62d6e05d\files\ca-operation-tests\OperationStore.Tests.csproj --no-restore --filter "FullyQualifiedName~ServerCertificateEnrollmentStoreTests|FullyQualifiedName~Revok" -p:OutDir=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\experimental-revoke-tests\ -p:ServerPath=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\experimental-revoke-providers\ -p:NuGetAudit=false -v minimal
  dotnet msbuild FuseCP\Sources\FuseCP.Core\FuseCP.Core.csproj -t:Compile -m:1 -p:OutDir=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\experimental-enterprise\ -p:ServerPath=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\experimental-server-providers\ -p:NuGetAudit=false -v:minimal
  dotnet build FuseCP\Sources\FuseCP.Core\WebServices\FuseCP.Build\FuseCP.Core.Client.csproj --no-restore -p:OutDir=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\experimental-enterprise\ -p:ServerPath=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\experimental-server-providers\ -p:NuGetAudit=false -v minimal
  dotnet msbuild FuseCP\Sources\FuseCP.WebPortal\FuseCP.WebPortal.csproj '-t:Compile;CopyFilesToOutputDirectory' -m:1 -p:BuildProjectReferences=false -p:OutDir=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\experimental-enterprise\ -p:ServerPath=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\experimental-server-providers\ -p:NuGetAudit=false -v:minimal
  dotnet msbuild FuseCP\Sources\FuseCP.WebPortal\DesktopModules\FuseCP\FuseCP.Portal.Modules.csproj -t:Compile -m:1 -p:BuildProjectReferences=false -p:OutDir=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\experimental-enterprise\ -p:ServerPath=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\experimental-server-providers\ -p:NuGetAudit=false -v:minimal
  pwsh -NoProfile -File FuseCP\Tools\run-gui-modernization-guards.ps1 -FailOnHardRegressions
  ```
- The enrollment store now has nullable revocation time and actor fields.
  Recording a revocation preserves the first actor and time, and fingerprints
  revoked on any enrollment are excluded from certificate reuse. It is exposed
  only through the explicitly opted-in test-only endpoint described above. EF-generated
  `AddServerCertificateRevocation` migrations and install scripts cover
  SqlServer, MySql, PostgreSql and Sqlite; the local SQL Server migrations have
  since been deployed as noted above.
- Enterprise Server HTTPS clients now check the actual peer fingerprint against
  the enrollment store on TLS connection and before subsequent requests,
  including reused channels. Lookup failures reject the request. Unpinned
  clients retain normal TLS validation; unknown fingerprints remain allowed.
  These checks also cover direct Server discovery and connectivity probes.
  HTTP connections have no TLS certificate to check. Apply the migration before
  deploying these checks, and update all Enterprise instances before enabling
  revocation; older instances will not enforce it.
- Each guarded client uses its own WCF factory and checks all fingerprints
  observed by that handler before sending another request. This is deliberately
  conservative: after a rotation, revoking an earlier observed certificate can
  block a client even when a newer connection might be usable. The check queries
  the database and does not cancel requests already in flight. Guarded NetHttps
  clients use HTTP rather than WebSockets.
- Validation used an isolated test project to avoid the Enterprise test
  assembly's machine-wide setup. Thirty-two focused store, migration and
  transport tests passed, including reused channels, certificate rotation,
  lookup failures, the point-in-time revocation guard and HTTPS handshake
  rejection. Activation and rollback have not been tested end-to-end.
  Successful unpinned test connections used the existing trust-all test mode;
  a normally trusted unpinned certificate and trusted-chain hostname mismatch
  remain unverified.
  A targeted MariaDB upgrade and store test also passed against an EF-generated
  prior enrollment schema in a disposable database, which was removed.
  The full fresh MariaDB migration chain failed earlier on an existing
  `ServiceDefaultProperties`/`Providers` foreign-key error before reaching this
  migration. SQL Server and PostgreSQL migrations were generated but not applied.
- Certificate reuse now checks revocation across every enrollment with the
  same fingerprint, including enrollments for other Servers and differences in
  letter case. Previously, a later unrevoked duplicate row could be selected
  for issuance or activation even though Enterprise already rejected that
  fingerprint. A different unrevoked fingerprint can still be reused.
  Isolated SQLite tests covered both cases; 19 focused enrollment and
  revocation cases passed with the existing isolated harness. No Server
  component, database schema, migration or install script changed. This does
  not serialize revocation with in-flight issuance, activation or automatic
  rollback, and did not enable the Revoke action at that checkpoint.
  Validation:

  ```powershell
  dotnet test C:\Users\Administrator\.copilot\session-state\a0fcacd2-59ed-4063-9660-c3bc62d6e05d\files\ca-operation-tests\OperationStore.Tests.csproj --no-restore --filter "FullyQualifiedName~ServerCertificateEnrollmentStoreTests" -p:OutDir=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\revoke-tests\ -p:ServerPath=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\revoke-providers\ -p:NuGetAudit=false -v minimal
  dotnet test C:\Users\Administrator\.copilot\session-state\a0fcacd2-59ed-4063-9660-c3bc62d6e05d\files\ca-operation-tests\OperationStore.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~Revok|FullyQualifiedName~ServerCertificateEnrollmentStoreTests" -p:OutDir=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\revoke-tests\ -p:ServerPath=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\revoke-providers\ -v minimal
  ```
- Activation now checks both the issued and rollback fingerprints for recorded
  revocation before invoking the Server helper, checks the issued fingerprint
  again before saving the new pin, and checks the rollback fingerprint before
  restoring a binding or pin. It also verifies the reported rollback point.
  Unknown fingerprints remain allowed for existing bootstrap certificates.
  These point-in-time checks do not prevent concurrent revocation.
- A preliminary durable operation store now uses one non-expiring row per
  Server and an operation ID. The database primary key arbitrates competing
  inserts, and completion deletes only the row with the matching ID. A lost
  process or connection does not automatically clear the row. This is a
  foundation only: issuance, activation, rollback and revocation do **not**
  use it yet, and it does not itself authorize requests, report a retry
  message, establish remote quiescence, or provide a user-facing recovery
  action. Do not deploy it as completed lifecycle coordination or enable
  production revocation.
- The EF-generated `AddServerCertificateOperations` migrations add
  `ServerCertificateOperations` for SqlServer, MySql, PostgreSql and Sqlite;
  both sets of generated install scripts were updated. The new migrations have
  not been deployed. An isolated SQLite upgrade from the prior revocation
  migration passed; at this stage the new migrations had not been applied to
  SQL Server, PostgreSQL or MariaDB. The later target-identity checkpoint
  below records a disposable MariaDB upgrade. Four isolated SQLite tests passed, including
  competing contexts, retained records, stale-owner rejection, database
  failure and upgrade preservation. An additional disposable SQLite test
  used separate processes to race acquisition and check that a record survives
  its owner's exit or termination. This is not a remote-helper crash or
  recovery test.
- A preliminary owner-guarded pin-update primitive now captures the stored
  Server connection and pin, then uses a short serializable transaction to
  lock the matching operation row, verify the snapshot, update only the pin,
  recheck the connection, and restore the operation kind. A lost or replaced
  owner cannot complete that update; changed Server connection data or pins
  cause the transaction to roll back. The temporary operation-kind change is
  transactional and is not a new lifecycle state. A disposable SQLite test
  exercised both orderings of completion racing a pin update, and another
  terminated a process during the pin transaction and verified that the
  original pin and durable operation record remained.
  This primitive is **not wired into activation or recovery**. It does not
  prevent ordinary Server edits, deletion, service changes, old Enterprise
  instances, or writers using existing full-record stored procedures from
  racing the lifecycle. The transaction and locking behavior has not been
  tested against SQL Server, PostgreSQL, or MariaDB. No new schema migration
  or install SQL was needed for this primitive.
- The staged pin update now also rejects a recorded revoked target fingerprint
  inside its transaction; a revocation lookup failure rolls the transaction
  back. This is not a substitute for coordinating concurrent revocation or
  preventing other pin writers.
- An Enterprise activation coordinator now sequences durable acquisition,
  helper-mode enablement, a caller-supplied activation/verification callback,
  acknowledged fencing, and pin-verified completion. Contention returns a
  retry message before any helper request. The staged activation coordinator
  now acquires an `Activation:Preflight` record and atomically changes it to
  `Activation` before sending any helper request. A recovery attempt can
  release only the matching preflight record; that delete races atomically
  with the owner's transition, so a released owner cannot start a helper
  request. A caught preflight failure uses the same guarded release; cleanup
  errors report both failures. An uncertain transition or release commit
  requires inspecting the durable record. Once transitioned, the record must
  be treated as potentially remote even if the request was never sent.
  Older `Activation` records cannot be assumed to be preflight records.
  This staged primitive is not authorized or exposed as a recovery action,
  applies only to activation, and relies on all participants honoring the
  protocol; it is not safe to use with the live uncoordinated lifecycle.
  Isolated SQLite tests exercised concurrent preflight release versus remote
  start, stale owners, transition failures and existing records. A separate
  process-termination test confirmed the preflight record survives its owner
  and can then be released. Other database providers and actual helper crashes
  have not been tested for this transition.
  Completion locks the operation and Server rows in one serializable
  transaction, verifies the saved connection and pin, then deletes only the
  owned record. Its Server-row lock uses a no-op `UPDATE`, which can fire
  installation-specific triggers.
  The callback must verify the binding and use the owner-guarded pin update;
  that callback and recovery are not connected to the live controller.
  It is not safe to enable this coordinator on an
  installation yet.
  Fifteen isolated activation-coordinator tests passed, including rejected
  preflights, database and cleanup failures, a replacement owner, and lost
  helper acknowledgements.
  The isolated Enterprise harness passed 34 tests, including SQLite ordering,
  contention, simulated lost responses, changed connection/pin, and a waiting
  stale pin update. A disposable process terminated during pin-verified
  completion left the original pin and operation record intact. This is not an
  end-to-end remote-helper or power-loss test; SQL Server, PostgreSQL and
  MariaDB locking remain untested.
- A private experimental recovery sequence handles pending activation,
  rollback or recovery records in isolated tests only. It fences the recorded
  operation ID before reading status, then completes only if the binding
  matches the stored pin and the pin is not recorded as revoked. Completion
  checks revocation inside the same database transaction that verifies the pin
  and deletes the owned operation record. Unknown fingerprints remain allowed for bootstrap
  certificates. An acknowledgement failure, missing or mismatched binding,
  revoked pin, changed Server connection, or database error leaves recovery
  unconfirmed and normally retains the record; a completion commit can have
  an uncertain outcome. The coordinator does not alter a binding or pin.
- A separate staged recovery connection creates one private Server client for
  fencing and status. It requires the registered Windows HTTPS URL and stored
  SHA-256 pin, rejects additional pins and legacy client authentication, and
  installs the enrollment revocation check before opening the client. It
  sends Server request-authentication signatures and does not fall back to
  unpinned TLS. It requires exactly one currently registered OS service,
  verifies the supplied provider and custom settings against that service,
  rejects reserved or malformed custom setting names, and builds its own
  SOAP settings from the database instead of the caller's mutable objects.
  It rechecks the Server URL, stored credentials, pin, service, provider and
  custom properties before fencing and reading status. This point-in-time
  check cannot prevent changes between the check and the remote request.
  It also checks the supplied authentication mode and normalized shared
  secret against the current registered Server, using the existing
  encrypted/legacy secret compatibility path. These checks do **not** prevent
  concurrent service changes after a check or establish which connection,
  credential, or helper was used by the original operation. A private staged
  sequence uses this same client to fence and read status, and rejects changes
  to the Server connection or pin between opening the client and beginning recovery.
  Completion rechecks the Server
  connection and pin transactionally. This only establishes what was registered
  when recovery began: older operation records and the existing staged
  activation coordinator do not preserve the original target identity. A
  change before recovery could therefore cause fencing to target a different
  helper. Both
  public recovery entry points now reject recovery before sending a request or
  clearing a record. Preserve and verify the original operation identity and
  protect the service mapping before enabling recovery. The
  identity must be captured and bound to the connection actually used, without
  persisting plaintext credentials.
  Existing records without that evidence require a separate fail-closed
  recovery procedure; the current registration alone is not proof.
  The independently supplied fingerprint needed for mismatch recovery is not
  supported.
  Isolated loopback TLS/SOAP tests exercised fence, status, HMAC signatures and
  completion, plus wrong acknowledgements, mismatched bindings and changed
  Server connections. Separate tests rejected a mismatched pin, a revoked peer,
  revocation lookup failure, extra pins, and legacy client configuration before
  credentials were sent. The test peer is not the real Server service, and
  does not establish server-side authorization or helper behavior.
  Isolated tests also reject incorrect credentials and authentication mode,
  mismatched, missing, ambiguous or changed OS services, injected settings,
  and reserved SOAP-setting names. They cover encrypted service properties and
  stored Server secrets with plaintext and pre-hashed SHA-256 inputs.
- Coordinated Server enable, activation, rollback and fence calls now resolve
  the configured provider directly and fail if it cannot be loaded or does
  not support the coordinated Windows contract. They no longer silently use
  the general OS-provider fallback. Staged recovery now uses a separate
  coordinated status endpoint that also
  requires the configured coordinated Windows provider; the legacy status
  endpoint retains its existing fallback. The generated endpoint uses POST and
  requires an operation ID and URL. If the Server lacks this endpoint, recovery
  fails and keeps the operation record rather than retrying the legacy status
  method. Isolated service-level cases cover missing and incompatible providers
  across all five coordinated calls, and loopback tests cover the unavailable
  endpoint. These tests do not exercise a real helper or establish the original
  operation's provider identity.
- The Windows helper has a staged identity-aware pipe protocol. Its fence class
  now prepares and flushes a random helper identifier separately from enabling
  coordination. Preparation is repeatable and does not disable legacy
  activation or rollback. The subsequent enable request must supply that
  exact identifier; a missing or mismatched identifier cannot enable the new
  mode. Enablement waits for an in-flight legacy operation and permanently
  disables subsequent legacy operations. Retries flush the existing identity
  and enabled state again before acknowledging, including after an uncertain
  prior write or flush. The helper resumes an interrupted
  initialization using the existing identifier, and rejects an
  enabled legacy fence without an identifier. Identity-checked execution and
  fencing reject a different or malformed identifier before acting and use
  the same in-process serialization as existing fence operations. After
  identity-aware coordination is enabled, this helper version rejects older
  coordinated activation and fence commands that omit the identity. Its
  identified status command works after fencing and acknowledges both the
  operation and helper identifiers. Separate identified Server endpoints and
  an Enterprise transport client now carry the prepare, enable, activation,
  rollback, fence and status calls, checking operation and helper
  acknowledgements without a legacy fallback. Endpoint provider resolution
  requires the configured Windows provider and does not use OS fallback.
  The client is a transport primitive and does not itself configure or enforce
  TLS, authentication, operation ownership or target binding; those must be
  provided by the eventual lifecycle integration. Enabling coordination also
  disables legacy activation and rollback; do not call the enable endpoints
  on the running installation.
  The Windows OS provider now implements a separate identified-operation
  contract that forwards to those pipe commands; Windows 2022 and 2025 inherit
  it from the Windows 2016 provider. The live lifecycle does not use this
  contract yet. Isolated provider tests verify that Windows 2016, 2022,
  and 2025 reject missing identifiers before contacting the helper.
  The identifier is not a credential and is not sufficient proof by itself:
  cloned or restored registry state can reproduce it and lose tombstones.
  Complete lifecycle integration, restore and downgrade protection, and
  authenticated transport remain necessary. Existing operations without
  original identity evidence remain blocked by the public recovery coordinator.
  The selected lightweight direction uses the existing Enterprise database and
  helper rather than requiring an additional witness. Administrators must
  isolate old copies and follow a restore procedure before resuming certificate
  changes after VM restore or cloning. FuseCP cannot automatically detect every
  restored or cloned running copy; helper identity alone is insufficient.
  The restore procedure and downgrade protections are not yet implemented.
  The isolated fence harness passed 11 tests using temporary CurrentUser
  registry keys, including direct helper dispatch. It does not exercise a
  real helper service, pipe authentication, IIS or cross-process exclusion.
  The split makes it possible to persist identity before mode enablement. An
  uncertain enable response still requires retaining ownership;
  preparation alone does not establish that enabling is safe. Older helper
  binaries do not support preparation, and downgrade protection is still
  required before deploying or relying on this protocol.
  The updated isolated helper harness passed 12 tests, including mismatched
  identity, retry after preparation, legacy-mode preservation before enable,
  and enablement racing an in-flight legacy operation. Three isolated Windows
  provider checks and 116 Enterprise coordination/recovery tests also passed.
  These tests do not establish real pipe/IIS safety.
  With the identified endpoints and client, 149 isolated Enterprise and
  service-source tests passed, including missing or mismatched acknowledgements,
  missing or incompatible providers, and pinned authenticated loopback SOAP
  prepare/fence/status calls. The loopback peer is simulated and does not
  exercise Server authorization, a real helper pipe or IIS.
- A new staged `Identified:Preflight` record captures the registered HTTPS URL,
  normalized pin, OS service ID, provider ID and provider type before sending
  a helper-identity preparation request on the same pinned, authenticated
  connection. The acknowledged helper identity is written under the owned
  preflight row in a serializable transaction; a retry may confirm the same
  identity but cannot replace it. A changed target, missing or replaced owner,
  database failure, or mismatched helper leaves the operation unconfirmed.
  A preflight release races safely with identity binding and a late response
  cannot bind a released row. No certificate mutation or helper mode enable is
  performed by this staged preparation method. Passwords and service property
  values are not copied into the record.
  This is not yet a complete production identity guarantee: the live
  lifecycle does not use it, service properties, Server runtime mode and the
  new certificate pin are not recorded, and existing Server/service/provider
  writers and older Enterprise versions can bypass coordination. Checks cannot
  prevent changes after a check. There is no usable identified remote-start transition,
  recovery verification, authorization, confirmation, or safe restore workflow yet;
  public recovery and production revocation remain blocked.
  `AddServerCertificateOperationTarget` EF migrations add six nullable columns
  to `ServerCertificateOperations` for SqlServer, MySql, PostgreSql and Sqlite;
  old records retain null evidence and must not be treated as identified.
  All four generated install scripts were refreshed in both repository
  locations. Isolated SQLite tests include upgrade preservation, identity
  mismatch, changed registration, database failure and preflight release
  racing a delayed helper response. A disposable MariaDB database successfully
  applied the generated operation and target migration deltas and preserved an
  old operation with null target fields. SQL Server and PostgreSQL migration
  application and non-SQLite coordination locking remain untested. No shared
  database or running installation was changed.
  Final checkpoint validation reran seven focused identity-binding, failure
  and SQLite upgrade cases successfully. The database workflow Quick checks and
  solution scope sync also passed. These checks do not establish readiness for
  pre-production: complete the integration and safety work above, then validate
  on explicitly authorized disposable infrastructure.
- A private, isolated-test-only identified activation transition now locks the
  owned `Identified:Preflight` row, rechecks the recorded target and acknowledged
  helper against the current connection, and commits `Identified:Activation`.
  Release and start race on the same row: once start commits, preflight release
  fails; if release wins, start fails. A failed transaction preserves preflight;
  an uncertain commit must be resolved by inspecting the durable record.
  The transition sends no remote request and is deliberately not callable by
  the live lifecycle. It is **not** sufficient to permit helper enablement or
  certificate mutation: the new fingerprint, runtime and service-property
  evidence are still not durably bound, competing writers and older binaries
  remain unprotected, and the snapshot checks cannot prevent edits after
  commit. Older or incomplete identity records remain unusable. Recovery and
  production revocation remain disabled.
  Isolated SQLite tests covered both sequential orderings and a concurrent
  start/release race, stale ownership, missing or different helper identity,
  incomplete or changed target, changed service, and a failed final update.
  The isolated coordination, operation-store and recovery regression selection
  passed 117 cases. SQL Server, PostgreSQL and MariaDB locking, a crashed
  helper and real transport/IIS were not tested. No schema, migration or
  generated install SQL changed; the staged EF transaction updates only the
  operation kind and rolls back on verification failure.
  Validation commands:

  ```powershell
  pwsh -NoProfile -File FuseCP\Tools\Start-Of-Day.ps1 -SkipEnvironmentCheck
  dotnet test C:\Users\Administrator\.copilot\session-state\a0fcacd2-59ed-4063-9660-c3bc62d6e05d\files\ca-operation-tests\OperationStore.Tests.csproj --no-restore --filter "FullyQualifiedName~ServerCertificateRecoveryCoordinatorTests|FullyQualifiedName~ServerCertificateOperationStoreTests|FullyQualifiedName~ServerCertificateActivationCoordinatorTests" -p:OutDir=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\identified-tests\ -p:ServerPath=C:\Users\Administrator\.copilot\session-state\b9d45ae1-3631-45e0-b1cd-24ec7ffd5673\files\server-providers\ -p:NuGetAudit=false -v minimal
  ```

  Both passed. The start-of-day environment check was skipped to avoid
  starting shared services; the isolated harness does not run the normal
  Enterprise or Server test initializers.
- A staged recovery-ownership handoff can atomically replace an activation,
  rollback or recovery operation ID with a distinct recovery ID, after
  locking and checking the recorded Server connection and pin. The previous
  owner can no longer update the pin or complete the record; another recovery
  can later fence and inspect the replacement ID. The caller **must first
  obtain a valid fence acknowledgement for the old ID from the same
  authenticated, pinned Server**; the handoff does not itself enforce that
  prerequisite and is not wired to the recovery coordinator or exposed.
  An uncertain handoff commit requires inspecting the durable record, not
  assuming either ID owns it. Its no-op Server-row update can fire custom
  triggers. No schema or generated install SQL changes were needed.
- For a binding/pin mismatch, the selected direction is administrator
  verification of fingerprints and an explicit choice between adopting the
  verified active binding and restoring a verified previous binding. Neither
  choice is implemented. An entered or displayed fingerprint must not bypass
  certificate verification: the connection used for recovery must be
  authenticated and pinned using independently verified identity, with
  authorization and explicit confirmation. Rollback needs a new, owned
  operation ID after fencing the previous ID, then its own fence and binding
  verification before completion. It must remain recoverable after failure.
- Recovery is **not exposed in the Portal or Enterprise service**. The private
  staged sequence requires authenticated, pinned connections to the same
  registered Server for both fencing and status; it does not prove that
  its helper is the one used by the original operation, and service mapping
  is not yet enforced. It also requires coordination to have already been
  enabled on the helper. Issuance, binding/pin mismatch and an active revoked
  certificate remain blocked and need separately validated recovery workflows.
  Protect other Server edits and service changes, implement administrator
  authorization and confirmation, and validate real transport, helper and IIS
  behavior before exposing recovery. Do not enable coordination in the
  running installation.
  The isolated certificate harness passed 116 tests, including competing
  recoveries, stale ownership, revoked pins, lookup failures, and a
  simulated in-flight helper rollback using a temporary CurrentUser registry
  key. It also exercises handoff contention, stale owners, changed connection,
  transaction failure, and recovering a replacement ID. A separate disposable
  SQLite worker terminated inside the handoff transaction left the original
  pin and operation record intact. The helper test exercises the fence class
  directly, not the real helper pipe or IIS; handoff locking has not been
  tested on SQL Server, PostgreSQL, or MariaDB. The staged recovery sequencing
  tests invoke the private, unverified sequence directly; the public entry
  points remain blocked until the missing target proof is implemented.
- The Windows helper has an **opt-in** coordination mode.
  Enabling it is persistent and rejects legacy untagged activation and
  rollback requests. Tagged operations and fencing are serialized within the
  helper; fencing waits for the current helper operation, including its
  automatic rollback, to finish, then writes and flushes a permanent operation
  ID tombstone. A later tagged request with that ID is rejected, including
  after a helper restart. The client also requires an explicit matching
  operation/ID acknowledgement; an old helper rejects the new pipe commands
  instead of silently treating them as coordinated.
- The Server web service now exposes authenticated, POST-only enable,
  tagged activation, tagged rollback and fence operations through an optional
  Windows-provider interface. Existing provider interfaces remain unchanged.
  The Enterprise coordinated client sends operation IDs and rejects missing or
  mismatched acknowledgements; errors do not fall back to untagged calls.
  These are transport building blocks, **not an integrated lifecycle**:
  `ServerController` still uses the existing untagged activation and rollback
  calls, and issuance does not acquire an operation record.
  **Do not call the enable operation on an installation:** doing so
  persistently rejects the untagged calls that Enterprise currently needs.
  The generated contracts were checked for POST and SOAP headers; isolated
  client tests cover request IDs, acknowledgements, serialization and simulated
  transport failures. The helper-fence harness previously passed five tests;
  the Windows provider and Server service
  also compiled with isolated output. Actual remote SOAP/REST calls, old helper
  binaries, and the complete Enterprise-to-helper path have not been tested.
  The protocol's guarantees depend on the helper's single-instance pipe and its
  protected LocalMachine registry state. A downgrade, registry deletion,
  restore from an older snapshot, or other loss of that state can permit old
  requests again; safe provisioning, backup and recovery of this state are
  not implemented. Tombstones have no expiry and must not be purged merely
  because an operation is old. These limitations must be resolved before
  relying on the protocol.
- Isolated tests used uniquely named, cleaned-up CurrentUser registry keys;
  they covered enabling mode, rejection of legacy and late tagged requests,
  waiting for in-flight work, acknowledgements, corruption and storage
  failures. A separate process test verified a flushed tombstone after
  terminating its writer.
  They did not install or run the real helper, exercise LocalMachine registry
  permissions, simulate power loss, or test real IIS binding changes.
- Before wiring the store into the lifecycle, reject concurrent revocation
  with a retry message and serialize all relevant operations across Enterprise
  processes. Revocation affects every enrollment with a matching fingerprint,
  potentially across multiple Servers: acquire all affected Server records
  atomically, including protection against concurrent changes to the affected
  set. Account for Server URL/pin edits, removal and old Enterprise instances
  that do not participate. Do not clear an uncertain row merely because a
  timeout elapsed, a database connection closed, or a status snapshot matched:
  delayed requests or the Server helper's automatic rollback may still run.
  Extend and validate the helper protocol end to end, including integration
  and provider-specific validation of the owner-guarded pin update against a
  resumed stale Enterprise process. Then verify the actual binding and
  Enterprise pin before permitting an authorized recovery to clear the record.
  Recovery requires a
  newly verified bootstrap connection when a revoked certificate is active.
  The current store's `Complete`
  method is only safe when the caller has already established that the whole
  operation has finished; it is not a recovery protocol.
- Test authorization, confirmation, normally trusted unpinned connections,
  revocation enforcement, existing connections and recovery on disposable
  systems before exposing the action.

## Server onboarding

- The Portal's physical Server add form requires a System provider and registers
  it before optional software discovery. Selecting certificate enrollment also
  issues and activates the Enterprise CA certificate for a pinned HTTPS
  Windows Server. The option is off by default; the initial fingerprint must
  still be obtained independently and verified before registration.
- The Portal warns before adding a Server over HTTP and recommends HTTPS.
  Administrators can confirm the warning to continue with a legacy connection;
  this client-side warning does not prohibit HTTP through other interfaces.
- Keep certificate enrollment and software discovery unchecked by default.
  Enrollment changes the Server's HTTPS binding and has prerequisites;
  discovery also registers detected services, rather than only listing them.
  Revisit default enrollment once the required prerequisites can be verified.
- If setup fails after registration, the Server remains registered and the
  Portal links to it for inspection; it must not be added again. Activation
  recovery can itself fail, so check the live binding and Enterprise pin before
  retrying. This onboarding path still needs clean-install end-to-end testing.
- Before release, support enrollment and activation for both Windows and Linux
  Servers through the same provider-selection and pinned-bootstrap workflow.
  Linux support must include Server-side key generation and retention,
  certificate activation, verification and rollback, and must be tested with
  the supported Enterprise signer platforms. Keep the current Windows-only
  enrollment guard until the Linux implementation is available; selecting a
  Unix System provider already remains possible without certificate enrollment.

## Enterprise CA inventory (2026-12-03)

- The administrator-only Security > Enterprise CA page reads the configured
  Windows CA's public certificate metadata and lists recorded Server
  certificates issued by that CA, including expired certificates. The list
  is an enrollment inventory, not a live binding or revocation status.
- Each issued-certificate row shows the subject and offers a public
  certificate view with its issuer, DNS and IP subject alternative names,
  SHA-256 fingerprint and PEM. The page obtains certificate material through
  the existing administrator-only Server enrollment API; no private key is returned.
- The Enterprise API returns public metadata only; it does not open or export
  the CA signing key or Server private keys. An unavailable or unconfigured CA
  is reported as an error rather than an empty inventory.
- This page requires the existing Windows CA setup. Linux CA support and the
  clean-install and renewal work below remain outstanding.
- On the local Windows installation, the page was deployed and verified to
  show the configured CA and its recorded Server certificate. An unauthenticated
  SOAP request returned a fault without CA data. Focused SQLite inventory checks
  passed when run directly without the shared-machine test assembly setup.
- The subject column and certificate details were checked in the local Portal.
  The browser also reported a `WebResource.axd` 404 and a missing
  `ShowProgressDialogInternal` function during page load; this remains to be
  investigated. The certificate details control was usable.

## Goal and agreed design

An administrator obtains the initial Server TLS certificate's SHA-256
fingerprint through an independent trusted channel and enters it when adding
the Server. The fingerprint must authenticate the initial TLS connection
before the Server password is sent; displaying a fingerprint and asking the
administrator to click "trust" is not sufficient. The password remains a
separate authentication factor.

Enterprise will manage a private CA and issue a certificate for a Server
through this authenticated channel. The Server generates and retains its own
private key. The CA signing key must be protected at rest: OS-managed on
Windows, and encrypted or held by a protected key provider on Linux. A Linux
file with restrictive permissions alone is not encrypted. Certificate
renewal should be automatic. A narrowly scoped privileged Windows helper was
approved for IIS binding activation, not unrestricted command execution or
blanket administrator privileges.

The default for new CA and Server keys is ECDSA P-384 with SHA-384.
The issuer also accepts existing P-256 keys and RSA 2048-4096-bit Server
keys or RSA 3072-4096-bit CA keys for compatibility.

### CA signing-key protection recommendation

- Prefer a non-exportable PKCS#11/TPM/HSM-backed signing key where supported.
- For software-backed Linux deployments, use an encrypted PKCS#8 key file and
  obtain its unlock secret from a host-protected credential mechanism (for
  example, systemd encrypted credentials, TPM-backed where available). Import
  the key into process memory only; do not persist a decrypted copy.
- Select and validate the provider during setup. If no protected provider is
  configured, refuse CA creation/issuance rather than silently falling back
  to a plaintext key file. A systemd-specific option must not be assumed on
  hosts using another service manager.
- Approved Linux architecture: keep the CA key and its systemd-provided
  unlock credential inside a dedicated signer service running under its own
  Unix identity. Enterprise, including embedded Enterprise, requests signing
  over a restricted local IPC endpoint; do not put the credential on the
  shared `aspnetcore-shared-server` unit. Other service managers fail closed
  until a protected credential provider is implemented for them.
- Encrypt backups independently, restrict recovery access, and test restore.
  Do not put keys or unlock secrets in logs or ordinary configuration files.
- CA migration and recovery should not be exposed as panel actions. Use a
  separate privileged maintenance tool or provider-supported recovery
  workflow, with protected backup/restore verification before cutover. If a
  provider cannot securely restore the signing key, replace the CA and
  re-issue certificates instead of exporting the private key in plaintext.

Certificate renewal and expiry monitoring must run as a required Enterprise
scheduled task. Its cadence is fixed at once daily, while ServerAdmin users can
adjust its run time using the existing scheduler configuration. The task
renews 90-day Server certificates when 30 days remain and reports renewal
failures or impending expiry through email and a persistent login banner for
the ServerAdmin role. Alerts should avoid duplicate notifications and clear
when the issue is resolved.

## Implemented

- The Windows installer logs the SHA-256 fingerprint when it creates a
  self-signed Server certificate, and attempts to save it to
  `%ProgramData%\FuseCP\ServerCertificateFingerprint\server-certificate-fingerprint.txt`.
  The dedicated directory is ACL-restricted without changing permissions on
  other files in `%ProgramData%\FuseCP`. If saving fails, the installer logs
  the failure and directs the administrator to the setup log. Existing
  certificates and other platforms are not covered by this path.
- The add-server page accepts an **optional** fingerprint. Enterprise
  normalizes it, passes it to Server clients, and stores it in
  `Servers.CertificateFingerprint`. Migrations were added for SQL Server,
  MySQL, PostgreSQL and SQLite.
- The client configures a custom certificate validator for a supplied pin.
  The pin is retained for later connections; switching to CA trust is not
  implemented.
- Pinned WCF clients use a dedicated, unpooled channel factory and retain the
  custom certificate validator after endpoint behaviors are configured. A pin
  is accepted only with an absolute HTTPS URL.
- Updating a pinned Server to an HTTP URL now fails instead of silently
  removing the pin and continuing with a downgraded connection.
- An isolated Enterprise issuer core now validates PKCS#10 request signatures,
  accepts ECDSA P-256/P-384 or RSA 2048-4096-bit Server keys, derives the certificate
  identity from the HTTPS Server URL and eligible Server-reported IP addresses,
  and issues a 90-day server-auth certificate whose validity cannot exceed the
  CA certificate. It ignores
  CSR-requested names and accepts ECDSA P-256/P-384 or RSA 3072-4096-bit CA keys.
  ECDSA P-384 is the default for new CAs; RSA support remains for migration.
  Windows issuance is now connected to the authenticated Enterprise server
  API and a protected machine certificate store.
- `FuseCP/Tools/Install-ServerCertificateSigner.ps1` installs a dedicated
  `FuseCP.CertificateSigner` Windows service under its virtual service account
  by default, and offers an optional dedicated local user named
  `FuseCPEntCertSigner`. The signer runs under its own dedicated service
  identity, never the Portal IIS application-pool identity. The local account
  receives a generated random password, passed to the Service Control Manager
  without display or installer file storage; Windows retains credentials in
  its protected account and service stores. Its named pipe ACL allows only
  SYSTEM, Administrators, and the configured Enterprise process SID. The
  Enterprise identity is separate and must match the actual Enterprise
  process identity.
- `FuseCP/Tools/Initialize-ServerCertificateAuthority.ps1` requires the
  signer service to be installed and running. It creates a 10-year ECDSA P-384
  CA with a random full-GUID subject and non-exportable signing-only
  LocalMachine CNG key. The key file grants access only to SYSTEM,
  Administrators, and the signer service. The public metadata directory is
  read-only to Embedded Enterprise so it can authenticate the CA returned by
  the local signer; Enterprise does not receive CA key access.
- Enterprise resolves the configured CA by exact thumbprint from
  `LocalMachine\My` in the signer process, rejects unsupported or exportable
  keys, and exposes `IssueServerCertificate` through authenticated
  `esServers.asmx`. The operation requires an administrator, a non-virtual
  server with a pinned HTTPS URL, requests the CSR over the authenticated OS
  service, and returns only the public leaf and CA certificates, its server
  key ID, CA thumbprint, and expiry. Failed signing attempts delete the new
  server key.
- The signer pipe is a persistent first-instance local pipe with an ACL for
  the configured Enterprise SID, SYSTEM, and Administrators. Enterprise pins
  the expected CA thumbprint from read-only public metadata and verifies the
  returned chain, CSR public key, exact expected SAN set, and expiry before
  returning the certificate.
- Issuance queries addresses from the managed Server over the authenticated,
  fingerprint-pinned OS service before looking for a reusable certificate.
  Active interfaces contribute preferred unicast IPv4 and IPv6 addresses;
  loopback, link-local, multicast, unspecified, scoped and deprecated
  site-local addresses are excluded. The configured HTTPS URL host is always
  retained, even if it is an excluded IP. IPv6 addresses with random or
  unknown suffix origins are conservatively excluded because Windows does not
  reliably distinguish temporary from stable randomized addresses here.
  DHCP addresses can change; a subsequent issuance detects added or removed
  addresses and creates a new certificate rather than reusing a stale one.
  Discovery is capped at 128 addresses and fails explicitly when the response
  is invalid or too large. The Server's authenticated report is not independent
  proof of ownership; a compromised Server can claim another eligible address.
  All components must support this issuance protocol; follow the P-384 upgrade
  order above. This does not automatically deploy,
  activate or renew a certificate.
- The discovery and signer changes were compiled but have not been deployed
  or tested end-to-end against the local managed Server. Focused issuer and
  enrollment tests were invoked directly, and read-only Windows address
  discovery was checked. The normal test assembly initialization was not run
  because it changes services, certificates and databases on the shared host.
- The Windows OS provider now creates ECDSA P-384 CSRs with persistent,
  non-exportable machine CNG keys and can delete those keys by ID. The
  authenticated `OperatingSystem` service exposes these operations; Windows
  2019/2022/2025 providers inherit the implementation. Linux Server key
  enrollment remains deferred. A Windows-only automated test checks the CSR,
  key export policy, private-key export rejection, and key deletion. A
  Windows-only Enterprise integration test creates a provider CSR, issues it
  with the issuer core, and verifies URL-derived hostname matching, CSR/leaf
  public-key equality, chain validation, and provider-key cleanup.
- Local WCF HTTPS tests accept the exact matching RSA and ECDSA self-signed
  certificates and confirm the configured Server password is sent only inside
  the TLS request.
  A mismatching pin is rejected before the peer receives application data.
- The original fingerprint support was introduced in commits `3b6a64197` and
  `ffff2e5ca`, and was included in the published `v2.0.0-beta.3` release and
  subsequent releases.

### Windows signer test setup

On a disposable Windows Enterprise host, run the following as an administrator.
Use the actual identity configured for the embedded Portal application pool,
and the deployed `FuseCP.Core.dll` path. The installer prompts
whether to create the suggested local account; unattended use retains the
virtual service account unless `-ServiceAccountType LocalUser` is specified.

```powershell
pwsh -File FuseCP\Tools\Install-ServerCertificateSigner.ps1 `
  -EnterpriseIdentity 'IIS AppPool\<configured-pool-name>' `
  -EnterpriseAssemblyPath 'C:\path\to\FuseCP.Core.dll'
pwsh -File FuseCP\Tools\Initialize-ServerCertificateAuthority.ps1 `
  -EnterpriseIdentity 'IIS AppPool\<configured-pool-name>'
```

For unattended installation, add
`-ServiceAccountType LocalUser -LocalUserName FuseCPEntCertSigner` to the
signer installer command to choose the local-account option without prompting.
The signer installer starts the dedicated service and passes the Enterprise
identity's Windows SID for named-pipe access. The CA bootstrap then grants
private-key access only to the signer service identity (plus SYSTEM and local
Administrators), while allowing Enterprise to read the public CA thumbprint
for pipe-response verification. Do not run these commands on a production or
shared host until the disposable-host checks are complete.

## Validation and open security concerns

- Ten focused fingerprint test cases pass. Local WCF HTTPS tests accept the exact
  matching RSA and ECDSA self-signed certificates and confirm a configured
  Server password is sent only in the TLS request; a mismatching pin is
  rejected before the peer receives application data. This does not verify
  the production Server deployment or complete enrollment.
- Seven issuer-core tests pass for ECDSA and RSA Server keys, ECDSA and RSA CA
  signing, URL-derived DNS/IP SANs, ignored CSR identity extensions, CSR
  signature rejection, CA key constraints, 90-day validity and certificate-
  chain signing. These tests do not exercise the named-pipe signer service or
  the authenticated SOAP façade with a persisted CA.
- The Windows Enterprise enrollment-flow test passes when run on Windows. It
  validates the provider-to-issuer crypto flow only; it does not call the
  authenticated SOAP façade or use a persisted/protected CA key.
- Signer installation and Windows CA bootstrap were exercised on a Windows
  test host. The service is running under its dedicated local account, with
  named-pipe access granted to the configured Enterprise process identity.
  Bootstrap created the non-exportable ECDSA P-256 CA in `LocalMachine\My`,
  granted private-key access to the signer, and granted Enterprise read-only
  access to public CA metadata. The initial bootstrap attempt exposed an
  unsupported `New-Item -LiteralPath` parameter; the script was corrected to
  use `-Path`, and the rerun succeeded. A live signer-pipe smoke test issued an
  ephemeral certificate for a reserved `.test` hostname; CA-thumbprint,
  hostname, chain, and expiry validation passed. The CA private key was
  confirmed as non-exportable ECDSA P-256. ACL inspection confirmed the
  Enterprise app-pool identity has read-only metadata access and no private-key
  file ACL, while the signer has read-only key-file access. The smoke call ran
  as a local Administrator, so it does not prove pipe access from the Enterprise
  process or exercise the authenticated SOAP façade. The Windows CA store is
  local to one Enterprise host; multi-node Enterprise signing is not covered.
- Focused fingerprint, issuer, and Windows enrollment-flow tests passed
  (18 total); the Windows provider key-generation/deletion test also passed.
  The signer was stopped temporarily so both test projects could build and
  run. It was restarted afterward, and a post-build live signer-pipe smoke test
  passed.
- No automated integration test currently exercises authenticated SOAP
  issuance against the persisted CA or full Server enrollment.
- Local IIS SOAP endpoint follow-up (2026-12-02): the Portal stdout log
  identified a `TypeLoadException` because its copied
  `FuseCP.Core.Base.dll` predated the enrollment result DTO. A
  successful Portal project build refreshed the deployed dependency; after
  recycling the app pool, `https://localhost:9001/esServers?wsdl` returns HTTP
  200 and includes `IssueServerCertificate`.
- The Server site now has HTTPS bindings on ports 9003 and 9443. At the user's
  request, the HTTP binding on 9003 was replaced with HTTPS. Port 9003 uses an
  installer-equivalent self-signed certificate: RSA-2048/SHA-256, localhost
  DNS SAN, critical CA=false Basic Constraints, server-auth-only EKU, digital
  signature and key-encipherment usage, and one-year validity. Its private key
  is stored in `LocalMachine\My` and is non-exportable. SHA-256 fingerprint:
  `90754191A8D57AA2F7C8B5088225F31E5F8275F7FF206E14DBD51796BBCB0B87`.
  `https://localhost:9003/OperatingSystem?wsdl` returns HTTP 200; a plain HTTP
  probe to 9003 is reset. The existing HTTPS binding on 9443 remains unchanged.
  Server ID 7 still points to `https://localhost:9443` with its existing pin;
  the new 9003 certificate is not yet used by that Enterprise record. The
  Portal's ignored runtime-hardening overlay and a site-scoped IIS URL override
  are local test configuration; no tracked application configuration was
  changed.
- The initial HTTPS probes retrieved WSDL only. On 2026-12-02, an authenticated
  Portal session then attempted the Update action for disposable Server ID 7 to
  exercise the Enterprise connection check against its stored credential and
  HTTPS URL. The Portal returned "Error updating remote server" (reference ID
  `470040f7313b44a78a1c271e1f8a31f3`). No certificate-issuance operation was
  invoked. After reloading, the Server URL remained `https://localhost:9443`,
  while the page continued to report the Server as unavailable. IIS logs around
  the test interval recorded the Portal form POST and several Server SOAP POSTs
  with HTTP 200, but cannot tie those SOAP requests conclusively to this
  submission. These access statuses do not establish SOAP authentication or a
  successful update.
  The reference ID was not found in the local Portal stdout or Application
  event logs, and the task history did not provide detailed update logs. Treat
  this as inconclusive, not a pass; retrieve the exception details before
  attempting issuance. No credentials were entered in chat and no Server
  records were created or deleted.
- The Windows OS-provider test passes on the current host and verifies CSR
  generation, P-256 key size, non-exportability, and key cleanup. It does not
  verify that the configured production IIS/service identity can open the
  machine key.
- The bootstrap pin validates the exact certificate fingerprint rather than
  its hostname. CA-issued certificate validation must enforce the Server URL's
  hostname/IP SAN.
- `AutoDiscovery.asmx` exposes unauthenticated discovery methods; CSR, signing,
  renewal, or activation operations must not be added there. Enrollment must
  use an authenticated Server endpoint and process requests only after
  validating the existing Server credentials.
- The installer ACL helper was exercised on an isolated temporary directory:
  only SYSTEM and Administrators were allowed and the parent ACL was unchanged.
  Verify `SaveServerCertificateFingerprint` failure/stale-file handling on a
  disposable Windows install. Older installations may already have modified
  the ACL on `%ProgramData%\FuseCP`; its former entries cannot be safely
  reconstructed here.
- Local IIS HTTPS binding and WSDL access are now verified. Production IIS
  certificate binding/activation, Linux activation and end-to-end enrollment
  remain unverified.

### Current enrollment implementation validation (2026-12-02)

- Added a persisted `ServerCertificateEnrollments` inventory, an authenticated
  admin-only SOAP history endpoint, and an admin Server-edit panel for
  issuance/history and the public certificate bundle. Retries reuse the latest
  unexpired certificate for the same host. The private key remains on the
  Server; this workflow does not activate certificates or change TLS bindings.
- EF migrations were generated for SQL Server, MySQL, PostgreSQL, and SQLite.
  The generated `install.*.sql` files were refreshed under both
  `FuseCP/Sources/FuseCP.Core.Data/Migrations/` and
  `FuseCP/Database/`; the paired copies were SHA-256 verified as identical.
  They create the enrollment table and its server/key indexes.
- MariaDB was started temporarily for MySQL migration/script generation and
  returned to its original stopped state.
- The configured SQL Server database was updated to
  `20261202144309_AddServerCertificateEnrollments`. EF migration listing
  confirmed that migration is applied and reports 0 pending migrations. No
  certificate issuance was performed.
- `dotnet build FuseCP.WebPortalAndCore.sln --no-restore -v minimal`
  passed with 0 warnings and 0 errors.
- `dotnet test FuseCP\Sources\FuseCP.Core.Tests\FuseCP.Core.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~ServerCertificate" -v minimal`
  passed: 10 tests, 0 failures.
- The `FuseCP.CertificateSigner` service was stopped temporarily to release
  build outputs and was restarted after validation; its named pipe is available.
- Live Portal issuance retry (2026-12-02): the postback fix was built and
  verified in the rendered page, and the confirmation was accepted for Server
  ID 9. The Portal returned "Error issuing or retrieving the Server TLS
  certificate" (reference ID `685fe71e70aa4571a5cb070115e19ec8`). Searches of
  recent Portal stdout logs and Windows Application error events did not find
  the exception details. IIS access logs correlate the Portal form POST at
  15:30:53 UTC with a Server `POST /net/OperatingSystem` returning HTTP 500;
  Server stdout records a 178-byte SOAP fault, but no fault detail. A
  `/net/ServiceProvider` request in the same flow also returned HTTP 500. This
  points to the authenticated Server SOAP/provider initialization path before
  the signer call; that attempt did not establish the exact fault or credential
  state. A
  page reload displayed no issuance history or public certificate bundle, so
  successful issuance was not confirmed at that stage. Port 9003 remained
  HTTPS and its binding was not changed. The later successful authorized retry
  is documented below; the fault from this failed attempt remains unidentified.
- Read-only Server 9 follow-up (2026-12-02): the database record is pinned to
  the certificate served on HTTPS port 9003 and registers the Windows2025 OS
  provider. The provider assembly is present under the Server site's
  `bin\Providers` probe root. A direct, unauthenticated `GetServerAuthenticationInfo`
  call, with the certificate verified against the stored SHA-256 pin, returned
  HMAC v2 enabled, SHA-256 password format, legacy authentication disabled,
  and 300 seconds of allowed clock skew. The reported `legacy-sha256` KeyId is
  only an algorithm/format label (`BuildKeyId` does not fingerprint the secret),
  so it cannot establish that the Enterprise-stored secret matches the
  Server's secret.
- Before the successful retry documented below, the Server database had zero
  persisted certificate-enrollment rows for Server 9. Earlier stdout logs
  recorded HTTP 500 responses (178-byte SOAP
  faults) from `/net/OperatingSystem` and `/net/ServiceProvider`, but did not
  include the SOAP action or fault detail. Do not treat the
  `/net/ServiceProvider` failure as part of issuance: `AddService` calls
  `GetProviderDefaultSettings` after inserting a service row, while the
  certificate issuance path does not call that operation directly.
- Authenticated, read-only Server 9 follow-up (2026-12-02): after the user
  signed in, reloading the Server page refreshed live memory data. The page's
  `BindServerMemory` path calls Enterprise `GetSystemMemoryInfo`, and Server
  stdout records a 1308-byte `/net/OperatingSystem` SOAP POST returning HTTP
  200 (424-byte response). This confirms that the current Enterprise-stored
  credential and authenticated OS SOAP path work for at least that operation;
  a general credential mismatch is therefore less likely. The prior 500s
  remain unexplained and may be operation-specific; the request logs do not
  identify the SOAP action.
- The `FuseCP Server` IIS app pool runs as the local `FuseCP-Server` account,
  which is a member of local Administrators. The machine CNG key-store
  directory grants Administrators full control, so a simple directory ACL
  denial is less likely. At the time of this read-only follow-up, CSR creation
  under the live app-pool identity had not yet been tested, and no issuance was
  invoked. The successful authorized flow below subsequently demonstrates that
  the identity could perform live CSR creation; the earlier 500 remains
  unidentified.
- Successful live Server 9 CA issuance (2026-12-02): after explicit user
  authorization, the Portal action returned "Certificate issued and recorded"
  and reloaded the persisted enrollment row and public certificate bundle.
  The row is for `https://127.0.0.1:9003`, issued at 2026-12-02 16:07:18 UTC,
  with SHA-256 fingerprint
  `B63088925A7090D57A7EA77FDAD2498F49AC96470E73561AE2F6CEB3AB5E430F`,
  expiring 2027-03-02 16:07:18 UTC (90 days). At issuance, activation was
  marked "Not verified"; the Portal then stated the certificate was not
  installed or bound, and the HTTPS binding was not changed. This confirms the live
  authenticated CSR/signing/recording flow succeeded; the earlier SOAP 500
  remains unexplained. Do not include the public PEM bundle or any private-key
  material in this progress note.
- Unpinned HTTPS validation after issuance (2026-12-02): a direct .NET
  `HttpClient` GET to `https://127.0.0.1:9003/AutoDiscovery?wsdl` used default
  Windows certificate validation with no fingerprint pin and failed with
  `RemoteCertificateNameMismatch` and `RemoteCertificateChainErrors`.
  `curl.exe` using Schannel likewise failed with `SEC_E_UNTRUSTED_ROOT`.
  A TLS-only diagnostic handshake, rejected by its validation callback before
  any HTTP data was sent, identified the served certificate as self-signed
  `CN=localhost`, thumbprint
  `97BF89E3A6F099595E31CB267AC38D1208BFC89C`, with only a `localhost` DNS SAN.
  It does not match the newly issued leaf fingerprint
  `B63088925A7090D57A7EA77FDAD2498F49AC96470E73561AE2F6CEB3AB5E430F`.
  Therefore the CA-issued leaf is recorded but is not currently bound to the
  Server HTTPS endpoint. TLS failed before any SOAP/HMAC request could be
  tested. No pin or trust-store setting was changed.

## Remaining implementation

Windows Universal Installer source integration now packages the signer,
activator, and CA bootstrap PowerShell scripts for Windows .NET 10 installs.
Standalone and Embedded Enterprise install paths configure a separate signer
service using the Enterprise worker identity for pipe access; the signer
itself runs under a virtual service account by default or an optional dedicated
local account during interactive setup. The Windows Server activator runs as
LocalSystem with access restricted to the Server worker SID. Existing CA
metadata is checked before bootstrap, and missing or mismatched state fails
closed rather than rotating the CA. PowerShell 7 is required by these
integration paths.

New Windows .NET 10 Server installs now default to HTTPS with a self-signed
certificate. The wizard also offers manual certificate setup and a warned
no-certificate choice that uses HTTP. The focused installer defaults tests
passed (14 cases), and the Windows Universal Installer built successfully.
All three bundled PowerShell scripts passed parser checks; none was executed.
The build reported existing package-compatibility warnings in FuseCP.Setup.
No live services, databases, certificates, or deployments were changed.
Fresh CA bootstrap, clean installation, upgrades, service recovery, and
rollback remain unvalidated; do not rely on the integration for production.

1. Exercise authenticated issuance, persisted history, certificate delivery
   and key activation on disposable Enterprise and Server installations. The
   configured SQL Server schema is updated; other provider databases have not
   been updated. Authenticated issuance, persisted history, activation,
   rollback retention, and Enterprise pin rotation have now been verified on
   local Server 9; repeat on clean/disposable installations and other database
   providers before production.
2. Verify Windows key access under the dedicated signer identity; add protected
   CA backup/recovery and rotation outside the panel. Implement the isolated
   Linux signer service, encrypted PKCS#8 key storage, systemd
   encrypted-credential provisioning, and restricted local IPC. Keep CA
   credentials out of shared web-host units and fail closed when protected
   credential support is unavailable. Add provider-specific protected
   backup/recovery and rotation outside the panel, and test restore before
   production use.
3. Validate signer and restricted activator installation on clean Windows
   Enterprise and Server deployments, and repeat update, rollback and recovery
   tests before production.
4. Validate the in-progress Windows daily renewal task and implement Linux
   renewal. Add deduplicated email and persistent ServerAdmin login-banner
   alerts for failures or impending expiry, clearing them on resolution.
   CA-root trust distribution remains separate from the current pin-based
   Enterprise connections.
5. Implement the isolated Linux signer service and keep it available to
   embedded Enterprise through restricted local IPC.
6. Exercise fresh enrollment, rejection paths, renewal, rollback and recovery
   end to end on disposable systems before production use.

## Release workflow

`v2.0.0-beta.3` published successfully after fixes for the installer migration
test and embedded Portal package layout. Commit `d3f72ae8c` later added
periodic build progress and skips unpublished WebDAV and update archives in
the release workflow, without changing its published asset set. The actual
time savings have not been measured here. Release success does not validate
the CA or live fingerprint security.

## Certificate activation implementation follow-up (2026-12-02)

- Added the Windows certificate activation helper as a separate LocalSystem
  service with a SID-restricted named pipe. It validates the issued leaf,
  recorded CA, URL hostname, retained Server key, and currently
  pinned IIS certificate before changing the binding. The previous binding is
  journaled, the new endpoint is verified over HTTPS, and failures attempt
  automatic rollback.
- The IIS binding manager now recognizes the actual local site name
  `FuseCP Server`, rejects ambiguous sites/bindings, preserves raw `sslFlags`,
  and will not select an IP-specific binding for a DNS URL unless its host
  header matches exactly. Tests use temporary IIS configuration and do not
  commit changes to HTTP.sys.
- Added Enterprise activation/status orchestration, Portal confirmation and
  status controls, and transition-pin verification. The Enterprise pin is
  rotated only after the new binding and HTTPS endpoint are verified; the
  previous pin and IIS binding are restored when rollback succeeds, and
  incomplete recovery is surfaced as an error. Certificate issuance and
  activation REST routes are generated as POST operations.
- Validation completed:
  - `dotnet build FuseCP\Sources\FuseCP.WebPortalAndCore.sln --no-restore -p:OutDir=C:\Users\Administrator\AppData\Local\Temp\FuseCP-CA-validation\ -p:NuGetAudit=false -v minimal` — passed, 0 warnings/errors.
  - `dotnet build FuseCP\Sources\FuseCP.Agent.sln --no-restore -p:OutDir=C:\Users\Administrator\AppData\Local\Temp\FuseCP-CA-validation\Server\ -p:NuGetAudit=false -v minimal` — passed, 0 warnings/errors.
  - `dotnet test FuseCP\Sources\FuseCP.Agent.Tests\FuseCP.Agent.Tests.csproj --no-restore --filter "FullyQualifiedName~WindowsServerCertificateBindingManagerTests" -p:OutDir=C:\Users\Administrator\AppData\Local\Temp\FuseCP-CA-validation\ServerBindingTests\ -p:NuGetAudit=false -v minimal` — passed, 3 tests.
  - `pwsh -NoProfile -File FuseCP\Tools\check-sln-scope-sync.ps1` — passed.
  - PowerShell parser validation of `FuseCP\Tools\Install-ServerCertificateActivator.ps1` — passed; the installer was not executed.
- The normal-output Portal/Enterprise build could not copy `FuseCP.Web.Services.dll`
  because the running `FuseCP Certificate Signer` service held the destination
  file. The service was left running; isolated-output builds above passed.
  Enterprise certificate tests did not reach assertions when run with isolated
  output because their assembly initialization expects an `Initialization`
  directory copied into the default output layout. A combined Server test
  filter likewise exposed a provider-path assumption in
  `ServerCertificateKeyProviderTests`; the focused binding-manager tests passed
  when run independently.
- At this checkpoint, the activator had not yet been installed. The later
  preflight and activation sections record the subsequent live test; the CA
  root was not added to Windows trust stores.

## Live activation preflight (2026-12-02)

- After explicit authorization, built and temporarily installed the activator
  service, then queried its named pipe using the read-only `status` operation.
  The helper returned SHA-256 fingerprint
  `90754191A8D57AA2F7C8B5088225F31E5F8275F7FF206E14DBD51796BBCB0B87`,
  which matches the SHA-256 hash of the current self-signed `CN=localhost`
  certificate (SHA-1 thumbprint
  `97BF89E3A6F099595E31CB267AC38D1208BFC89C`). `CanRollback` was false,
  confirming no activation has occurred.
- The live `FuseCP Server` IIS site is started and still serves the old
  self-signed certificate. The `FuseCP Core` IIS site is stopped.
  The Portal returned HTTP 200 to an unauthenticated GET, but its current
  browser view was blank. No Enterprise activation request was issued.
- The first helper status request exposed two pipe defects: caller
  impersonation was attempted before reading pipe data, and the server
  disconnected before the response body was drained. Both were corrected in
  `WindowsServerCertificateActivator.cs`; the final isolated-output Server
  solution build passed with 0 warnings/errors, and the live helper status
  request then completed successfully.
- The temporary helper service and all three temporary build-output directories
  were removed after the check. The running `FuseCP Certificate Signer` service
  was not stopped, and no IIS site or app pool was restarted.
- A direct SQL Server pin lookup could not establish TLS trust and was not
  retried with certificate-validation bypass. The Enterprise site was stopped
  at this preflight snapshot; the live endpoint check below documents its
  subsequent route recovery. Authenticated status, activation, and pin rotation
  remain pending.

## Enterprise activation endpoint check (pre-activation snapshot)

- The Enterprise IIS site now uses the built `FuseCP.Core\bin`
  output, which contains the Core hosting `Web.config`. The source root contains
  the legacy configuration and produced the earlier IIS 404.17 response.
- The CoreWCF SOAP metadata route is `/esServers?wsdl`, not the legacy
  `/esServers.asmx?wsdl` route. The correct route returned HTTP 200 and its WSDL
  includes both certificate activation and activation-status operations.
- An unauthenticated read-only status request returned HTTP 401. The Portal
  browser is currently at its sign-in page, so no authenticated status request
  or activation was issued.
- The Enterprise IIS site and app pool are started, and the certificate signer
  remains running. The temporary activator service is not installed. Server 9's
  IIS binding, Enterprise pin, and trust store were not changed.

## Live activation completion (2026-12-02)

- After the earlier status failure, the restricted activator was installed as
  an automatic Windows service using the `FuseCP Server` worker SID. Its first
  status request exposed a missing `Microsoft.Web.Administration` runtime
  dependency. An explicit reference was added to `FuseCP.Agent.csproj`; an
  isolated Server build succeeded with 0 warnings/errors, and its generated
  dependency manifest was deployed before restarting only the helper. The
  live IIS app pool remained running.
- Authenticated status then reported the issued certificate as not active.
  Following the previously authorized confirmation, activation completed.
  The Portal now reports **Active IIS binding (rollback retained)** for
  fingerprint `B63088925A7090D57A7EA77FDAD2498F49AC96470E73561AE2F6CEB3AB5E430F`,
  expiring 2027-03-02. Enterprise updates its pin only after the new binding
  and HTTPS endpoint are verified.
- A TLS-only probe, with its validation callback rejecting the certificate,
  observed the same issued fingerprint on the live endpoint. A normal
  Windows-trust HTTPS request failed with `SEC_E_UNTRUSTED_ROOT`; the private
  CA root is absent from both LocalMachine and CurrentUser Root stores. The
  user chose to retain pin-based trust, so no trust-store change was made.
- Automatic renewal, CA-root trust distribution, protected CA backup/recovery,
  installer integration, and clean-install validation remain outstanding.

## Linux provider key operations (2026-12-06)

- The Unix provider now implements CSR creation and private-key deletion through
  the authenticated Server OS endpoint, using the root-protected Linux Server
  configuration directory. Linux enrollment remains disabled.
- An isolated Unix provider build and Server project build passed. An isolated
  Ubuntu 24.04 WSL exercise passed against the actual provider, and seven
  focused certificate test methods passed when invoked by a standalone harness.
  This is not a SOAP, systemd, crash-recovery, or distribution-matrix test.
- At that checkpoint, Linux address discovery, activator IPC, protected signing,
  Enterprise coordination and end-to-end deployment validation were still
  outstanding.

## Linux discovery and activator prototype (2026-12-06)

- Added Linux netlink address discovery and identified provider calls to an
  experimental root-only Unix socket activator. Both socket peers are checked
  with Linux peer credentials; legacy unfenced activation remains unsupported
  on Linux. An uninstalled systemd unit is supplied for further development.
- An isolated Ubuntu 24.04 WSL mount namespace exercised identified socket
  status, identity mismatch, operation fencing, live TLS activation and
  rollback, failed-WSDL automatic recovery, and rejection of an unprivileged
  socket peer. A test TLS/WSDL listener stood in for a deployed Server.
  Eleven focused test methods passed in a standalone harness. The isolated
  Server and Unix provider builds and solution sync check passed.
- `systemd-analyze verify` did not pass: the prototype Server executable was
  not installed at the unit's configured path, and the Windows-mounted unit
  had executable and world-writable mode bits in WSL. No service was installed
  or started. Real systemd, crash recovery, authenticated SOAP, the complete CI
  runner and a complete enrollment were not tested.
- Linux signing, Enterprise coordination, enrollment, renewal, independent
  bootstrap pin verification end to end, packaging, notices, and distribution
  validation remain incomplete. Keep Linux enrollment disabled.
- An experimental Linux CA key backend creates P-384 authorities and exports
  their keys only as AES-256-encrypted PKCS#8. It rejects plaintext, weak or
  malformed encryption, incorrect credentials, and mismatched keys; existing
  supported P-256 and RSA CA keys can also be opened. Four focused tests passed
  in the installer test project on Windows; the release-filtered installer
  suite passed all 18 tests in Ubuntu 24.04 WSL with private `/root` and `/run`
  mounts. This is not a credential provider, provisioning flow, signer service,
  or backup procedure.
- Enterprise issuance now explicitly rejects non-Windows Servers until the
  complete Linux enrollment and recovery path is ready. This prevents the new
  Unix CSR support from allowing an issued certificate that cannot be activated.
  An isolated SQLite regression test verified the Linux rejection and that a
  Windows Server still reaches the existing service check.

## Linux signer service prototype (2026-12-06)

- Added an uninstalled signer service and client using distinct non-root
  identities and Unix peer credentials. The client verifies the signer UID
  before sending a request and checks the configured CA, public key, SANs,
  chain and expiry in the response. The signer accepts only the configured
  Enterprise UID and uses the existing certificate issuer.
- The unit loads the CA password using systemd encrypted credentials. The key
  remains encrypted PKCS#8 on disk; the unlocked signing key exists only in
  the dedicated signer process. Setup and installation are not yet implemented.
- Separate signer and Enterprise processes in a private Ubuntu WSL mount
  namespace successfully exercised issuance and rejection of incorrect signer
  identity, CA fingerprint and unauthorized Enterprise peer. The credential
  files were simulated in private memory-backed mounts; this was not a real
  systemd credential or service installation test.
- The isolated Server and Enterprise code builds passed, and the 21
  release-filtered installer tests passed in Ubuntu WSL, including an actual
  unprivileged peer and activator startup-failure propagation.
- `systemd-analyze verify` could not pass because the prototype Enterprise
  executable is not installed at the unit's configured path. WSL also reported
  executable and world-writable mode bits on the Windows-mounted unit.
- Activator background failures now propagate to the process exit status rather
  than being reported as a successful service stop. Linux enrollment remains
  disabled pending provisioning, Enterprise integration, real systemd and
  end-to-end recovery validation.
- Enterprise now selects the signer by its own operating system; Linux requires
  an explicitly configured signer UID and CA thumbprint. Windows Server
  issuance through a Linux Enterprise signer has not been tested end to end.
- The Build workflow (`deploy-release.yaml`) has a manual Linux-only option to produce
  explicitly experimental Debian and RPM Server artifacts with checksums.
  These are Actions artifacts, not published release assets. The Linux setup
  and certificate suite passed 22 tests in an isolated Ubuntu WSL namespace;
  real systemd installation and managed Linux enrollment remain unvalidated.
- The experimental Server packages include the activator unit. Fresh HTTPS
  setup offers an opt-in to live reload but does not enable or start the unit.
  Mocked package lifecycle checks and Debian/RPM content fixtures passed;
  they did not install real packages or exercise real systemd upgrades.

## Linux identified preflight (2026-12-06)

- The authenticated, pinned recovery connection can now prepare and record a
  Linux helper identity. Linux cannot use the legacy fencing or status calls;
  recovery and enrollment remain disabled.
- An isolated SQLite and loopback TLS harness exercised identity preparation,
  authentication and pin rejection, changed targets, and database failures on
  Windows and Linux. It does not exercise a deployed Server, systemd, activation,
  renewal, or crash recovery. The isolated source build used existing dependency
  binaries and reported two assembly-version conflict warnings.
- Linux identified status now probes the live HTTPS certificate and WSDL before
  reporting the disk binding. Four focused tests passed in a private Ubuntu WSL
  mount, including stale TLS, invalid WSDL, and propagation through the Unix
  socket. The isolated harness build used existing dependency binaries and
  reported a System.Security.Permissions version-conflict warning. This does
  not validate deployed systemd services or end-to-end enrollment and recovery.
- The Linux activation journal now records the helper identity and activation
  operation ID before replacing the PFX. Identified status reports the recorded
  operation ID, including when a later recovery operation reads it. Version 1
  journals remain readable but report no operation identity; they are not proof
  of an identified activation. Version 2 journals reject a missing operation ID
  or a different helper identity. Older helpers cannot read version 2 journals;
  helper downgrade and snapshot restore still require an explicit safe procedure.
- A source-linked isolated harness on Ubuntu 24.04 WSL exercised a simulated
  interruption and an abrupt subprocess exit after PFX replacement, journal
  reopening, identified status dispatch, malformed identity, legacy journal
  handling, fencing and rollback.
  The build emitted four platform-analysis warnings in the harness. This was
  not a process-kill, systemd, socket transport, SOAP, deployed VM, enrollment
  or renewal test.
- Linux issuance, activation and renewal remain disabled. The journal identity
  is only a component prerequisite, not authorization for recovery. Enterprise
  still needs a coordinated identified lifecycle with durable new-pin and
  target evidence, owner-guarded pin updates, verified recovery connections
  when the live pin differs, writer and downgrade safeguards, safe rollback,
  renewal integration, and end-to-end validation. No shared service was
  restarted or deployed for this check.
- The Linux helper now checks, under the same cross-process lock as certificate
  mutation, that a retained activation's operation is fenced before a rollback
  or a subsequent activation. The new operation must have a different,
  unfenced ID. A version 1 journal lacks the necessary identity and therefore
  cannot authorize either operation and does not report coordinated rollback
  availability; its recovery still needs an explicit operator procedure.
  Automatic rollback inside the original activation remains serialized as part
  of that operation.
- An isolated Ubuntu 24.04 WSL harness passed four source-linked installer test
  methods, including identified activator socket requests, a TLS/WSDL listener,
  rejection of unfenced rollback, fencing and rollback. A separate harness
  scenario exercised a subsequent activation after fencing and an abrupt child
  process exit. The listener simulates live certificate reload; it is not the
  deployed Server. The harness build reported ten platform-analysis warnings.
  Real systemd, SOAP, Enterprise coordination, enrollment and renewal have not
  been tested by these checks.
- Generic operation completion now accepts only the existing legacy operation
  kinds and legacy activation preflight; it cannot clear identified operation
  records without their future coordinated completion protocol. An isolated
  SQLite harness checked identified and unknown records, legacy completion and
  stale-owner rejection. Older Enterprise binaries still lack this guard, so a
  deployment/downgrade safeguard remains necessary before enabling Linux.
- A tracked-source copy of the EF data projects built outside the checkout with
  packages restored from the local cache. No migrations, install scripts, or
  database changes were made. Durable issued-certificate and target evidence,
  including safe treatment of service properties and competing writers,
  remains to be designed and implemented before remote activation is enabled.
- An isolated prototype added an issued-certificate fingerprint to the
  operation model and generated migrations and install scripts for all four
  database providers without connecting to shared databases. The MySQL
  prototype used a fixed design-time MySQL 8.0.36 version instead of server
  autodetection, but regenerated hundreds of unrelated SQL changes. A
  separate MariaDB 10.11 design-time script matched the existing script apart
  from the prototype migration. Neither script was tested against MySQL or
  MariaDB, so provider compatibility still needs validation. SQLite migrations,
  including the prototype, applied to a disposable database; an older migration
  emitted a non-transactional PRAGMA warning. This was a tooling feasibility
  check only: no prototype schema or generated artifacts were added to the
  repository, and the complete durable evidence and recovery protocol still
  need to be implemented and validated.
- The staged identified activation transition now records the intended issued
  fingerprint in the existing operation row before remote activation. It
  checks the operation owner and helper, the enrollment key, validity, hostname,
  certificate bytes and revocation before committing. This is still a private
  staged transition, not an enabled Linux activation or recovery entry point.
  Four provider migrations and matching install scripts add the nullable field;
  no shared database was updated. MySQL scripts were generated using the
  isolated MariaDB 10.11 design-time configuration and require real
  MySQL/MariaDB compatibility validation.
- The isolated Enterprise build succeeded without warnings. A source-linked
  test assembly with its own test-only setup passed 32 focused tests covering
  ownership, invalid or revoked enrollment, rollback of database failures,
  concurrent preflight transitions, legacy completion and SQLite migrations.
  This does not test Enterprise or Server assembly initialization, a deployed
  helper, recovery after a lost response, or full enrollment/renewal.
- A private staged Linux recovery connection can now authenticate using only
  the old or intended certificate pins stored with the identified operation.
  It rechecks the registered Server, service and operation evidence before
  requests and during TLS revocation validation, fences the recorded helper
  operation, and checks that issued-certificate status identifies the original
  operation and retained rollback fingerprint. The public recovery entry point
  remains unavailable: point-in-time checks do not protect all competing writers
  or downgrades.
- For the verified issued-certificate case, a private staged completion now
  requires a separate connection pinned only to the issued certificate, then
  locks the operation, rechecks its target and revocation status, updates the
  Enterprise pin and deletes the operation in one serializable transaction.
  The public recovery entry point remains blocked.
- A source-linked isolated suite passed 62 checks, including loopback TLS/SOAP
  against old and new pins, unknown and revoked peers, an operation change
  during TLS setup, changed ownership, incorrect status evidence, atomic pin
  completion and failure rollback, and SQLite migration and preflight
  regressions. These are not deployed Server, systemd, actual lost-response
  recovery, enrollment, or renewal tests.
- A private staged previous-certificate completion now uses a connection
  pinned only to the recorded previous certificate. After fencing the original
  operation, it asks the Linux helper to settle an aborted activation under
  that same fenced identity. The helper confirms the active PFX and live
  endpoint, and removes only a matching identified journal. A missing journal
  is an idempotent no-op; an older or unrelated retained journal remains
  blocked. Enterprise verifies the acknowledgement and settled status before
  completing its owner-guarded database transaction. A lost response can be
  retried while ownership remains intact. This is staged code, not an enabled
  recovery entry point, and it does not resolve competing writers, downgrade or
  snapshot safeguards, or rollback when the issued certificate remains active.
- The isolated Enterprise recovery tests passed 34 focused cases, including
  previous-only TLS pinning, settlement acknowledgement and status checks,
  stale ownership, and pin completion. The source-linked Linux helper test
  harness compiled with ten platform-analysis warnings, but its new settlement
  tests have not run: the WSL startup attempt did not complete and was
  cancelled. The Unix provider, deployed helper, systemd, actual lost-response
  recovery, enrollment and renewal have not been validated by these checks.
- On the authorized disposable Ubuntu 26.04 VM, the self-contained
  source-linked helper harness passed its interrupted-activation scenarios and
  four installer test methods, including previous-certificate settlement,
  journal identity, fencing, rollback, repeated settlement over a private Unix
  socket and simulated live TLS/WSDL checks. It ran in private mount and
  network namespaces with temporary test certificates; the installed Server
  remained running and was
  not modified. Expected rejection cases logged errors. This was not a test of
  the installed activator, systemd integration, Enterprise enrollment or
  renewal. The temporary VM test directory was removed.
- A separate SQLite database was initialized for a disposable Enterprise test
  instance, including the issued-fingerprint migration. It has no Server,
  enrollment or certificate-operation records. No shared database was changed.
  The Enterprise host built in a separate worktree without warnings after
  restoring missing provider assets from the local cache. The instance is not
  configured or running; Linux enrollment remains disabled while the
  identified activation lifecycle and its safeguards are unfinished.
- A private staged activation sequence now prepares and binds the helper,
  enables identified coordination, records the validated enrollment and
  issued pin before the activation request, and confirms completion through
  a separate issued-pin-only connection. A lost or invalid response leaves
  the durable operation blocked; it is not automatically released on timeout.
  Eight isolated loopback TLS/SOAP scenarios passed, including lost responses,
  revoked enrollment, stale ownership, invalid acknowledgements and status,
  and a database failure. The full isolated recovery and operation suite passed
  168 cases. The peer was simulated: no real helper activation, systemd,
  enrollment or renewal was exercised. The public recovery entry point,
  Linux enrollment and renewal remain disabled pending the remaining competing
  writer, downgrade, restore, rollback and end-to-end safeguards.
- A private recovery sequence now inspects the fenced operation and chooses
  issued-only completion or previous-only settlement, rechecking through a
  separate single-pin connection before committing. Five isolated loopback
  cases covered both outcomes, incorrect status, changed ownership and a lost
  settlement reply. The Server peer was simulated; public recovery remains
  unavailable.
- Helper mode enablement now has a durable `Identified:Enabling` state before
  the request is sent. A lost or invalid enable acknowledgement cannot be
  cleared by the preflight release method, and a later start failure preserves
  that state. The private staged activation can retry enablement using the same
  operation after rechecking the target and helper identity; changed ownership
  or helper identity blocks the retry. This pre-activation recovery is not
  exposed publicly. The updated isolated recovery and operation suite passed
  177 cases; no deployed services or shared database were changed.
- A private staged rollback now fences the original operation and atomically
  claims it as `Identified:Rollback` before requesting any certificate change.
  Issued-pin completion cannot commit after that claim. The Linux helper can
  explicitly restore the previous certificate only for the matching fenced
  operation and journal; a repeated request is safe after the old certificate
  is live. Enterprise then verifies the previous-only connection and settles
  the journal before updating the pin and clearing ownership. A lost rollback
  reply leaves the rollback claim for retry. This is not a public rollback or
  recovery entry point, and competing configuration writers, mixed-version
  deployments and snapshot restoration remain unresolved.
- The isolated Enterprise suite passed 184 cases, including rollback claim
  failure, stale ownership, revocation, completion versus rollback and a
  simulated lost rollback reply. Isolated Unix and Windows 2016 OS provider
  builds passed without warnings. On the authorized disposable Ubuntu VM, the
  source-linked helper harness passed interrupted activation and four installer
  test methods, including fenced rollback, failure restoration, retry, delayed
  requests against a later activation, and private Unix socket transport.
  The harness used temporary certificates and private mount and network
  namespaces; it did not deploy or test the installed helper or systemd.
  Expected rejection cases logged errors. Its build emitted ten existing
  platform-analysis warnings; the temporary VM files were removed.
- Linux issuance and activation are now routed in source to the registered OS
  service and identified activation sequence, with request authentication and
  the registered HTTPS pin required. The renewal and alert-reconciliation
  queries share the same Linux lifecycle gate. That gate is hard-disabled:
  current issuance, activation, renewal and status behavior remains
  Windows-only, and public recovery remains unavailable. Windows continues to
  use its existing activation path.
- The isolated source-linked recovery, operation, gate, renewal-selection and
  alert tests passed 190 cases. They include simulated Linux selection and
  reconciliation, and confirm the controller rejects Linux while gated. They
  do not exercise an enabled controller-to-helper lifecycle or a real
  scheduled renewal. Competing writers and durable service-setting identity,
  mixed-version/downgrade and snapshot/restore safeguards, usable recovery,
  deployed systemd integration and end-to-end testing remain prerequisites
  before enabling Linux.
- A staged registered-target recovery dispatcher now reads the pending
  identified operation and registered connection details from Enterprise.
  It forces authenticated requests and selects only recorded pins, without
  first performing authentication autodiscovery against the old pin, which may
  no longer be live. It routes an existing rollback claim to rollback retry
  and an activation claim to verified recovery. Unknown or incomplete
  operation evidence remains blocked. The dispatcher is not a public
  administrator entry point and the hard gate remains disabled; service
  properties are still not durably bound across restart. The isolated
  Enterprise regression suite passed 200 cases, including recovery when the
  issued pin is live, previous-pin settlement, rollback retry, missing
  evidence and the disabled recovery gate. These used simulated peers, not
  the installed VM services.
- Identified status now reports the retained journal version: 0 means no
  journal, 1 means a legacy journal, and 2 means an identified journal.
  Missing evidence from an older helper, a legacy or inconsistent journal,
  or a journal owned by another operation blocks staged recovery. Deploy a
  compatible helper and provider before any eventual enablement.
- A private preactivation recovery path claims the pending operation before
  preparing and binding the helper, enabling coordination and fencing that
  operation. It releases ownership only after the helper reports the
  original live certificate and an empty journal. A lost response or
  inconsistent evidence leaves the operation blocked for retry or operator
  investigation. This path remains gated and is not an administrator action.
- The source-linked isolated Enterprise recovery, operation and enrollment
  tests passed 250 cases, including preactivation claim races, lost prepare,
  enable, fence and status responses, and unsupported journal evidence. A
  separate Linux harness on the disposable VM passed interrupted-activation
  scenarios and four installer
  test methods, including journal-version and Unix-socket status checks.
  It used private namespaces and temporary test certificates, not the installed
  helper or systemd. The harness build emitted ten platform-analysis warnings.
  Neither result verifies deployed recovery, enrollment or renewal.
- A recovery connection now also rechecks the AD settings included in its
  Server requests, including the password, before remote work and before
  committing a pin. Six changed-setting cases and a simulated change during
  activation are included in the 257-case isolated Enterprise regression run.
  Settings are compared in memory, not added to operation records. This is a
  point-in-time check only: it does not prevent concurrent writers or establish
  the original settings after a restart. Those safeguards remain necessary.

## Managed configuration writer coordination (2026-12-07)

- Server updates/deletion, service addition/updates/deletion, provider
  reassignment through service updates, and service-property writes now acquire
  a `Configuration:Writing` operation row in a serializable transaction.
  The write and removal of that temporary row commit together. Disposal without
  commit rolls back both. A pending certificate operation, including an unknown
  kind, rejects the writer; certificate acquisition cannot pass a writer's
  uncommitted row. Commit verifies the original owner and transaction.
- The SQL Server stored-procedure branches use the SQL transaction belonging to
  that same EF coordination context, rather than opening an independent
  connection. Existing EF/procedure selection remains unchanged.
  Authentication hardening acquires writer ownership before changing the remote
  shared secret and saves the local settings under that ownership. This is not
  a new recovery protocol for a lost authentication-hardening response.
- This restriction applies to the updated writers even while the Linux
  lifecycle gate is disabled. Apply the existing certificate-operation schema
  migrations before deploying these binaries. No schema, entity,
  configuration, DbContext wiring, migration or generated install SQL changed
  in this batch. The SQL operations added at runtime are a transactional
  `INSERT` and owner-guarded `DELETE` in `ServerCertificateOperations`;
  configuration updates/deletes remain in their existing EF/procedure paths.
  No plaintext settings or secret-derived digest was added to operation records.
- Isolated validation, from the source-linked `recovery-evidence-tests`
  directory after copying changed production sources into the sibling
  `ef-isolated` tree:
  - `dotnet test .\RecoveryEvidence.Tests.csproj --no-restore --filter
    'FullyQualifiedName~Configuration|FullyQualifiedName~ServiceLifecycleWriters'
    -v minimal`: passed 25 cases; the isolated build emitted no warnings.
    Cases include blocked writers, independent Server ownership, successful
    configuration and service lifecycle writes, malformed-input rollback,
    stale commit ownership, transaction disposal, and competing certificate
    acquisition.
  - `dotnet test .\RecoveryEvidence.Tests.csproj --no-build --no-restore
    -v minimal`: passed 275 cases.
- These results cover disposable SQLite databases and simulated Server peers,
  not SQL Server procedure execution, PostgreSQL or MySQL/MariaDB transaction
  behavior. No shared Windows service, runtime path or database was changed;
  Enterprise/Server test assembly initialization and cleanup were not run.
- Remaining work: durable original target/service-setting identity, coverage
  and enforcement for direct EF/SQL and provider-definition writers, old-binary
  and downgrade safeguards, validated snapshot/restore recovery, and the
  administrator recovery entry point. Linux enrollment, renewal and public
  recovery remain disabled. The installed Ubuntu activator/systemd and complete
  enrollment/recovery/renewal were not tested in this batch; component results
  are not authorization to enable the gates.

## Durable configuration identity and database writer guards (2026-12-07 continuation)

- Added a durable random configuration identity for each registered Server.
  New certificate operation records bind that identity with
  `TargetConfigurationIdentity`; identified recovery validates it alongside
  the original Server URL and pin, service/provider identity, operation owner
  and authenticated helper identity. No credentials or secret-derived
  identifiers are persisted. Recovery also rechecks current Server fields and
  the certificate pin before remote work and completion.
- Added provider-specific database guards for direct updates/deletes and
  older application binaries. The guards cover `Servers`, `Services`,
  `ServiceProperties`, `ServiceDefaultProperties`, `Providers` and
  `ResourceGroups`; they reject protected writes while certificate work is
  pending and rotate the per-Server identity for relevant configuration
  changes. This complements, rather than replaces, the transaction-owning
  DataProvider writers described above.
- EF impact: added `ServerCertificateConfigurationState` and its
  configuration, and nullable `TargetConfigurationIdentity` on
  `ServerCertificateOperation`. Generated schema migrations are
  `20261207094322_AddServerCertificateConfigurationIdentity` (SQLite),
  `20261207094350_AddServerCertificateConfigurationIdentity` (SQL Server),
  `20261207094403_AddServerCertificateConfigurationIdentity` (MySQL), and
  `20261207094415_AddServerCertificateConfigurationIdentity` (PostgreSQL).
  Each provider has `20261207102500_ProtectServerCertificateConfigurationWriters`.
  Existing SQLite and PostgreSQL model snapshots were regenerated; there are
  no active SQL Server or MySQL snapshots in this tree.
- SQL impact: creates and backfills the per-Server identity table, adds the
  operation-binding column, and installs the provider-specific writer
  protections and identity rotations. Generated `install.*.sql` files were
  updated under both the provider migration directories and `FuseCP/Database/`
  for all four providers.
- Validation from the isolated source-linked test project:
  - `dotnet test .\RecoveryEvidence.Tests.csproj --no-restore --filter
    "FullyQualifiedName~ServerCertificateOperationStoreTests|FullyQualifiedName~ServerCertificateRecoveryCoordinatorTests"
    -v minimal`: passed 242 tests, 0 failed.
  - `pwsh -File FuseCP/Tools/check-sln-scope-sync.ps1`: passed; 68 scope
    projects, 68 in `FuseCP.sln`, none missing.
  - Disposable SQLite migration-chain application and direct SQL writer-guard
    checks passed. SQL Server DataProvider EF and stored-procedure
    `UpdateServer` paths passed on the disposable LocalDB baseline.
  - Initial MariaDB 12.2.2 validation: applying the two target migrations with
    `dotnet ef database update --context MySqlDbContext --framework net10.0`
    passed on a manually seeded baseline. Direct SQL checks passed for 16
    blocked writes across the six guarded tables, identity rotation and both
    allowed operation exceptions. The initial fresh-database attempt failed in
    legacy baseline migration `20251105040706_v2.0.0` while seeding
    `ServiceDefaultProperties` without matching `Providers` rows; the
    follow-up below records the fixes and successful fresh-chain validation.
  - The initial attempt to apply the generated idempotent MySQL script failed with
    MariaDB error 1303 because the script nests guard-procedure DDL inside
    `MigrationsScript()`. The follow-up below records the executor fix and
    successful fresh-install script rerun. The MariaDB DataProvider writer
    path remains unverified. PostgreSQL runtime results are recorded in the
    follow-up below.
- This completes implementation work for durable original target identity,
  but does not complete multi-provider writer-enforcement validation or mixed
  version/downgrade recovery. Linux enrollment, renewal and public recovery
  remain disabled pending the remaining safeguards and end-to-end testing.
  Only the authorized disposable MariaDB scratch databases were created and
  dropped; no existing database data or service configuration was changed,
  and the Windows MariaDB service was not restarted.

### MariaDB fresh-install migration follow-up (2026-12-07)

- Fixed MySQL and PostgreSQL legacy baseline seeds that referenced missing
  ProviderID 55 rows. The provider-removal migrations now delete dependent
  `ServiceDefaultProperties` before deleting provider definitions. The MySQL
  and PostgreSQL provider-removal migrations no longer recreate
  `BruteForceLogs` or `IpSecurityPolicies`, which are already created by the
  earlier `AddBruteForceProtection` migration. Removed the invalid MySQL
  ProviderID 55 rollback reinsertion.
- **EF impact:** No entities, model configuration, active snapshots, or new
  migrations were added. Existing MySQL and PostgreSQL migration sources were
  corrected; the MySQL script executor now handles EF's idempotent
  `MigrationsScript()` wrappers without nesting stored-procedure DDL.
- **SQL impact:** Existing provider-default rows for retired providers are
  deleted before the corresponding `Providers` rows; no `Services` rows are
  deleted or remapped. ProviderID 55 default rows are absent from the corrected
  MySQL/PostgreSQL baseline seeds. The generated scripts were regenerated at
  `FuseCP/Sources/FuseCP.Core.Data/Migrations/{MySql,PostgreSql}/`
  and `FuseCP/Database/`.
- **Validation:** The isolated Data project built with 0 warnings and 0
  errors. A fresh MariaDB 12.2.2 database completed all 30 MySQL EF
  migrations. The generated idempotent script (655 EF migration wrappers)
  then ran twice through `DatabaseUtils.RunSqlScript`; both runs left 30
  migration-history rows, the expected two brute-force tables were present,
  and no ProviderID 55 default rows remained. PostgreSQL 18 successfully
  applied the corrected provider-removal migrations through
  `20260505094749_RemoveDeprecatedProvidersExchangeAndSql` on a fresh
  disposable database (six history rows; both brute-force tables present).
  Full EF migration and generated install-script runs both fail later at
  `20260507082949_RemoveLegacyCommunicationsProviders`: its
  `StorageSpaces` cleanup uses `"ServiceID"`, but PostgreSQL reports the
  existing column as `"ServiceId"`. In that failed run the certificate
  writer-guard migrations were not reached; the subsequent full-chain result
  is recorded in the PostgreSQL follow-up below.
- **Remaining database validation:** MariaDB populated-upgrade preservation
  for tenant `Services` that reference retired providers has not yet been
  tested. MariaDB runs through `MySqlDbContext`; a separate MySQL Server
  installation has not been tested. Keep Linux enrollment, renewal, and
  public recovery gates closed for the independent end-to-end and recovery
  work listed above.

### PostgreSQL full-chain validation (2026-12-07)

- Corrected the legacy cleanup to use the existing `"StorageSpaces"."ServiceId"`
  column. The generated PostgreSQL install script was regenerated in both
  `FuseCP/Sources/FuseCP.Core.Data/Migrations/PostgreSql/` and
  `FuseCP/Database/`.
- PostgreSQL 18 completed all 31 EF migrations on a disposable database. The
  generated idempotent installer also applied twice, retaining all 31
  migration-history rows and six writer-guard triggers.
- Direct SQL checks passed for protected writes across all six guarded tables,
  unauthorized certificate-pin changes, and the authorized pin-update and
  configuration-writing exceptions. Isolated DataProvider writer checks also
  passed. These database results do not validate restore/snapshot recovery or
  end-to-end Linux certificate enrollment.

### SQL Server full-chain and populated-upgrade validation (2026-12-07)

- Corrected the historical SQL Server migration sequence so
  `Servers.CertificateFingerprint` exists before the legacy `AddServer`
  procedure is created. The later fingerprint migration now conditionally
  adds or drops the column. The two provider-removal migrations preserve
  provider/default rows when tenant `Services` still reference them; their
  downgrade helper conditionally restores missing provider definitions using
  valid `IF ... BEGIN ... END` T-SQL.
- **EF impact:** No entities, model configuration, or new schema migrations
  were added for these compatibility fixes. The existing SQL Server migration
  sources were corrected, including the legacy `20251105062145_v2.0.0`
  migration, both provider-removal migrations, and
  `20261130225015_AddServerCertificateFingerprint`.
- **SQL impact:** Existing provider definitions and defaults are deleted only
  when no tenant service references the provider. Downgrade inserts missing
  provider definitions without duplicating preserved rows. The fingerprint
  column is added only when absent and dropped only when present. The
  idempotent installer was regenerated at
  `FuseCP/Sources/FuseCP.Core.Data/Migrations/SqlServer/install.sqlserver.sql`
  and copied to `FuseCP/Database/install.sqlserver.sql`.
- **Validation:** The isolated Data project built with 0 warnings and 0
  errors. A fresh disposable LocalDB completed the full 34-migration EF
  chain. A separate populated migration cycle preserved ProviderID 5, a
  tenant service referencing it, and its default-property row through upgrade,
  downgrade and re-upgrade. The regenerated idempotent installer applied
  twice to a blank disposable LocalDB; checks found 34 migration-history
  rows, the fingerprint column, six enabled writer triggers and five expected
  procedures. The isolated DataProvider integration test passed in both EF
  and stored-procedure modes against that installed schema. The source-linked
  recovery suite passed 277 tests after removing the temporary DB integration
  test source.
- Validation used only uniquely named databases on the per-user LocalDB
  instance. No shared SQL Server database or Windows service was changed.
  SQL Server schema/migration validation does not complete the outstanding
  Enterprise-to-Server recovery, snapshot/restore, or Linux enrollment and
  renewal work.

## Linux snapshot and downgrade precautions

These are isolation precautions, not a validated restore procedure or
permission to enable managed Linux certificates.

1. Before restoring or cloning, isolate the restored Enterprise and Server
   copies from production and from each other as needed. Do not start a copy
   that can reach the original database or Server: the Enterprise scheduler
   is always enabled.
2. Keep the original operation records, helper journal, certificates and keys
   intact. Never clear a pending operation, copy credentials into logs, or
   disable TLS pin checks merely to make a restored copy connect.
3. Use a consistent, verified backup of Enterprise and Server state; compare
   the registered Server target and pin, durable operation evidence, helper
   identity and the live certificate independently before reconnecting. If
   any evidence is missing or inconsistent, leave both sides isolated and
   escalate for operator-assisted recovery.
4. Do not run older Enterprise or helper binaries against identified
   operations or version-2 journals. Coordinate upgrades across every
   Enterprise instance, provider and helper before use. A tested rollback
   and restore procedure is still required; an older binary or snapshot is
   not a safe automatic fallback.

## Installed Ubuntu activator/systemd smoke checks (2026-12-07)

- Committed the managed configuration-writer batch locally as `cda74dbad`
  (`Enterprise: coordinate Server configuration writers`). Nothing was pushed.
  Testing used only the authorized disposable Ubuntu VM; no shared Windows
  service, runtime binary or database was changed.
- The installed package remains the older experimental build `99aced428`,
  with dpkg version
  `2.0.0~bifhgieifaabbbbbbbbbbbafihbbhgebedaabaca`.
  No newer Server/helper binaries were deployed. `dpkg -V fusecp-agent`
  reported no changed package files. These results do not validate the latest
  staged journal, fencing, rollback or Enterprise changes.
- `systemd-analyze verify` accepted the installed Server and activator units,
  with two unrelated systemd warnings about obsolete `CPUAccounting` options.
  The Server was initially running and disabled at boot; the activator was
  inactive. The previously independently verified self-signed certificate
  fingerprint and IP SAN matched a fresh live TLS connection, which returned
  HTTP 200 and a WSDL document at `/AutoDiscovery?wsdl`.
- The installed activator rejected startup with live reload disabled, logging
  the expected requirement and exiting nonzero (`ExecMainStatus=6`,
  `Result=core-dump`). Its automatic restart was stopped promptly.
  A temporary, root-private backup of the hardened configuration was retained
  before changing the live-reload setting. Only the VM Server was restarted.
- With live reload temporarily configured, the real installed activator
  started under systemd and created a root-owned mode-600 socket in its
  root-owned mode-700 runtime directory. A root client independently checked
  the socket server's peer UID and received the expected rejection for a
  random, unverified helper identity. A process with UID/GID 65534 and no
  supplementary groups could not connect to the socket.
- No helper preparation, coordination enablement, fencing, CSR issuance,
  certificate activation, rollback, pin update or renewal request was sent.
  In particular, accepting the live-reload setting does not prove actual
  certificate replacement/reload. Fresh TLS/WSDL checks retained the initial
  certificate throughout.
- Cleanup restored the original hardened-configuration bytes and private
  permissions, restarted only the VM Server with its original settings,
  stopped the activator, and verified socket and temporary-backup removal.
  The Server is running and still disabled at boot; the activator is inactive.
  A final independent pinned TLS/WSDL check passed.
- The smoke runner initially used the WebForms `.asmx` URL and received 404;
  it was corrected to the installed CoreWCF endpoint before service changes.
  An initial startup check also missed asynchronously published error evidence;
  the final check waited for the actual nonzero process exit and bounded
  journal publication. The corrected run passed all seven checks.
- Linux lifecycle and public-recovery gates remain disabled. Durable setting
  identity, remaining writer/version/restore safeguards and administrator
  recovery still precede installed mutation and end-to-end testing. Manual
  coverage and the last-tested date are recorded in
  `artifacts/PANEL_PROVIDER_TEST_WORKBOOK.md`, check 2b.6.

## Current-code real Server/helper lifecycle checks (2026-12-07)

- Published the current Server/helper sources outside the shared checkout,
  using the existing isolated worktree and copying the five Server/provider
  source files changed between its `3572a9ffe` baseline and `d78f8cc7b`.
  `dotnet publish` for `linux-x64`, self-contained, passed without warnings.
  The first no-restore attempt lacked Linux RID assets; restore was limited to
  the local NuGet cache with explicit `RuntimeIdentifier=linux-x64` and
  `RuntimeIdentifiers=linux-x64`, then publish succeeded.
- A separate Linux-only driver used the real activation IPC client and the
  production Server CSR/key helper. Its publish passed with four existing
  nullable-context warnings in the source-linked file-security helper.
  The driver generated a temporary CA signing key in memory only, and issued
  two P-384 test leaf certificates. This was not the Enterprise issuer or
  protected signer service, and the CA private key was not persisted.
- Transferred only the configuration-free payload and driver through pinned
  SSH and verified the archive SHA-256 before extraction. Test configuration,
  Server PFX/private keys and coordination state stayed root-private on the
  disposable VM. No shared Windows service, runtime path or database changed.
- Started separate temporary real Server and activator systemd units, with
  private mount namespaces binding their own configuration and socket paths.
  Their common private network namespace differed from the host namespace;
  test port 19003 was not listening on the host. These were real production
  Server/helper processes, not a simulated TLS listener, but they were not an
  upgrade of the registered installed package.
- The final driver/orchestration run passed 11 checks:
  temporary TLS setup; systemd/namespace isolation; helper preparation and
  enabled identified status; actual PFX replacement and live TLS/WSDL reload
  after discarding the activation reply; helper restart with unchanged identity
  and reopened version-2 journal; rejection of unfenced active rollback;
  fenced active rollback with a discarded reply and idempotent retry; rejection
  of a delayed original activation; a second independent replacement and
  verified restoration; unchanged registered Server PID/TLS pin; and cleanup.
  Server PID checks confirmed both replacement cycles and rollback used live
  reload rather than restarting the test Server.
- A follow-up isolated run passed 14 checks, including the above current-code
  lifecycle cases, startup rejection after partial restores with a missing
  coordination marker or mismatched helper identity, and a third temporary
  version-2 activation. The previously installed helper executable was run as
  a separate temporary systemd unit in the test namespaces and received a
  valid legacy `activate-fenced` request while a version-2 journal was active.
  It returned a fencing/coordination/identity-classified error without
  acknowledging the request; the root-private configuration bytes and live
  TLS fingerprint remained unchanged. This tests that helper/request path
  only, not a full downgrade, older Enterprise binary, or snapshot rollback.
- The initial driver stopped on the expected unfenced-rollback rejection
  because it expected `InvalidOperationException`, while the actual IPC client
  wraps helper errors in `CryptographicException`. Correcting that test
  expectation allowed the complete rerun to pass. No production code was
  changed to obtain the passing result.
- Cleanup stopped and removed both temporary units and deleted only their
  dedicated staging directory, payload and private test certificate state.
  The registered Server retained PID 41582, its independently verified initial
  TLS fingerprint and running state; its activator remained inactive.
  `dpkg -V fusecp-agent` reported no changed installed package files.
- These checks validate the real Server/helper path, not Enterprise durable
  target identity, owner-guarded pin completion, administrator recovery,
  controller enrollment, protected CA signer provisioning or scheduled renewal.
  Replies were deliberately discarded; no abrupt kill during PFX replacement,
  full VM snapshot restore, full package/Enterprise downgrade or
  database-provider race was tested.
  The hard-disabled gates remain unchanged. Manual coverage is recorded in
  `artifacts/PANEL_PROVIDER_TEST_WORKBOOK.md`, check 2b.7.

### Interim snapshot and clone handling

- Keep a restored or cloned Enterprise/Server pair isolated from production
  until the administrator has selected and restored one consistent recovery
  point. Do not allow duplicate Server identities or scheduled certificate
  operations from both copies.
- Restore the Enterprise database and the Server certificate configuration,
  active PFX, helper identity, coordination state and retained journal together.
  Do not delete coordination evidence or replace the PFX manually to clear a
  mismatch.
- Before reconnecting, verify the registered Server/configuration identity,
  certificate pin, helper identity, journal owner/version and active
  fingerprint. On any mismatch or suspected rollback, keep managed Linux
  certificate operations disabled and retain the state for administrator
  recovery.
- A matching fingerprint is evidence for the administrator, not an automatic
  completion signal. The Portal must not clear stale operation state, declare
  recovery successful or resume renewal until an administrator explicitly
  reviews the live Server identity and authorizes the next certificate action.
- A fully consistent rollback of both database and helper state cannot be
  detected by local checks alone. No external witness or automated snapshot
  detector will be added; after any restore/clone, the administrator must keep
  certificate work blocked, verify the live Server identity/fingerprint and
  explicitly authorize the next action. Implement and validate that manual
  administrator recovery path as described above.

## MySQL Server installer and writer validation (2026-12-07)

- The endpoint on port 3406 identified as MySQL Community Server 26.10.0.
  The prior MariaDB-generated MySQL installer failed on this server because it
  contained unsupported `DELETE ... RETURNING 1` statements.
- **EF impact:** No entities, model configuration, migrations or snapshots
  changed. The idempotent installer was regenerated with EF against the actual
  MySQL server dialect.
- **SQL impact:** Updated
  `FuseCP/Sources/FuseCP.Core.Data/Migrations/MySql/install.mysql.sql`
  and its copy `FuseCP/Database/install.mysql.sql`. The regenerated installer
  contains no `DELETE ... RETURNING` statements; both copies have matching
  SHA-256 `AA22F775B2C8B7A4599F84ED22CC2D7D1DBA0E07CBA70C0135F19E42CFDF47B4`.
- **Validation:** On the user-approved disposable `FuseCPMySqlValidation`
  database, the generated installer applied twice through
  `DatabaseUtils.RunSqlScript`; all 30 migration-history rows remained, and
  the expected 16 writer triggers and five guard procedures were present.
  Direct SQL updates to the `Servers` row were rejected during an active
  certificate operation. The DataProvider writer was also rejected without
  changing the row while that operation was pending, then succeeded after the
  operation record was removed.
  - `dotnet test .\RecoveryEvidence.Tests.csproj --no-restore --filter
    'FullyQualifiedName~MySqlServerValidationTests.MySqlServerInstallerAndWriterGuardsPass'
    -v minimal`: passed (1 test).
  - `dotnet test .\RecoveryEvidence.Tests.csproj --no-restore --filter
    'FullyQualifiedName~MySqlServerValidationTests.MySqlServerIdentityIsReported'
    --logger 'console;verbosity=detailed' -v quiet`: passed (1 test); confirmed
    MySQL Community Server 26.10.0.
- This validates a fresh MySQL install, installer idempotency and representative
  direct/DataProvider writer enforcement, not a populated provider-removal
  upgrade or restore/downgrade recovery. Linux enrollment and renewal are
  enabled in code; public recovery remains unavailable.

### Post-commit installer revalidation (2026-12-08)

- Revalidated the committed MySQL install SQL on a newly initialized,
  loopback-only MySQL Community Server 26.10.0 instance with a private
  temporary data directory. No shared database service or database was used.
- Built a temporary runner against the current `FuseCP.Core.Data`
  project and applied the current install script twice through the production
  `DatabaseUtils.RunSqlScript` path. Both applications passed; the database
  retained 30 migration-history rows, 16 writer triggers and 96 tables.
- This confirms post-commit fresh-install/idempotency behavior for the MySQL
  artifact. It does not repeat the separate writer-guard assertions or validate
  MariaDB populated upgrades, Linux signer provisioning or the Enterprise
  certificate lifecycle. The temporary server, database, runner and build
  output were removed after validation.

## Linux Enterprise CA page via signer RPC (2026-12-21)

- The Enterprise CA page failed deterministically on Linux:
  `ServerController.GetServerCertificateAuthority` called the Windows-only
  `ServerCertificateAuthorityStore`, whose thumbprint lookup throws
  `PlatformNotSupportedException` off Windows. The Linux CA design keeps private
  material root-only behind `fusecp-certificate-signer.service` and reaches
  Enterprise only through the provisioning environment variables, so the page
  never learned about the signer socket.
- Fix: extended the existing signer socket protocol with a read-only
  `GetAuthorityInfo` operation. The sign wire format is unchanged (no new field
  on `ServerCertificateSignRequest`); messages without an `operation` property
  still take the historical sign path, so old Enterprise and old signer runtimes
  keep interoperating during upgrades. Unknown `operation` values receive an
  error response, and the signer returns only the public CA DER plus thumbprint
  over the existing SO_PEERCRED-verified channel; private material never leaves
  the signer.
- `ServeAsync` dispatches per operation after the unchanged peer check.
  Enterprise reads authority information through a new
  `LinuxServerCertificateAuthorityReader` mirroring the proven sign-client
  pattern (5-second connect timeout, signer-UID peer check, length-prefixed
  JSON) and validates fail-closed: the loaded certificate thumbprint and the
  reported thumbprint must equal the provisioned pin, and BasicConstraints
  CA=true is required (parity with the Windows store). Socket, peer, timeout
  failures and error responses from an old signer map to a marked signer-
  unavailable state; missing or invalid provisioning settings map to a marked
  not-provisioned state. Both markers (`FuseCP.CA.NotProvisioned`,
  `FuseCP.CA.SignerUnavailable`) are defined once in
  `FuseCP.Core.Base` and prepended by the exception constructors so
  Portal matching cannot drift; the messages stay human-readable for logs.
- The controller now branches on host OS: Windows keeps the existing store path
  unchanged, Linux uses the reader, other platforms throw
  `PlatformNotSupportedException`. Issued-certificate lookup and revocation
  remain DB-only and platform-neutral as before.
- Portal maps the two marked expected states to actionable guidance without
  reference-ID noise (string-only `ShowErrorMessage`): not provisioned → run
  the certificate signer setup as root and restart Enterprise; signer
  unavailable → start `fusecp-certificate-signer.service` and retry. The new
  resource keys are mirrored in `FuseCP_SharedResources.ascx.resx` and
  `Languages/Resources.xml`. Unmatched exceptions keep today's generic error
  with reference ID. Cross-wire mapping relies on exception message text
  surviving the CoreWCF fault stack (the host sets
  `IncludeExceptionDetailInFaults`, and the Portal already matches server-side
  message text elsewhere, e.g. `FuseCPModuleBase.ProcessException`); matching
  walks the inner-exception chain, and if text does not survive, behavior
  degrades to today's generic error while Enterprise logs retain the full
  actionable text.
- Validation (Windows dev machine; .NET SDK 10.0.405 was installed via winget
  for this run because the `global.json`-pinned 10.0.200 SDK was missing from
  the machine): `FuseCP.Core.sln` and
  `FuseCP.WebPortalAndCore.sln` built with 0 errors (the first runs
  showed one transient MSB3231 output-directory lock warning from another local
  FuseCP service; a rebuild was clean at 0 warnings/0 errors); Portal Modules
  built with 0 warnings/0 errors; the targeted test filter passed 24, failed 0,
  skipped 1 (the Linux-branch controller test skips on Windows by design),
  covering the new protocol dispatch/validation tests, reader configuration
  mapping tests and the adjacent signer-configuration and issuance-guard
  regressions; `run-local-validation.ps1 -ChangedOnly` PASSED (29/0/0). The new
  Ubuntu socket fixture
  (`LinuxServerCertificateSignerTests.ServesAuthorityInfoAndLegacySignRequestsToConfiguredPeer`,
  covering authority-info delivery, legacy-format sign requests still signing,
  and unknown-operation rejection) compiles in the installer test project but
  executes only on the Ubuntu CI runner via the existing class filter;
  wrong-peer rejection stays covered by the existing peer test because the peer
  check precedes operation dispatch.
- Not validated here: live Linux end-to-end behavior on the 172.20.0.61 beta VM
  (maintainer deployment required — before provisioning expect the
  not-provisioned guidance; after signer setup plus
  `systemctl enable --now fusecp-certificate-signer.service` and an Enterprise
  restart, expect CA details with an empty issued list; with the signer stopped,
  expect the unavailable guidance); cross-wire marker survival under a real
  fault; and the full Windows CA page against a provisioned store. No manual
  test pass was run, so `artifacts/PANEL_PROVIDER_TEST_WORKBOOK.md` is
  unchanged.
- Operational note: viewing Enterprise CA details on Linux now requires the
  signer service running (inherent to the chosen approach); provisioning still
  explicitly does not enable or start it. The local dev machine's
  `FuseCP.CertificateSigner` service was stopped with operator authorization to
  release build-output locks and was restarted afterwards (confirmed Running).
- Security review flag per AGENTS.md: certificate-infrastructure surface; only
  public CA material crosses the already peer-verified channel and every
  validation step fails closed.

## Linux CA guided signer start after interactive provisioning (2026-12-21)

- After successful *interactive* provisioning during Enterprise setup/update on
  systemd Linux, the installer now offers a separate guided-start step
  (`LinuxCertificateSignerSetup.OfferGuidedSignerStart` in
  `FuseCP.UniversalInstaller.Core`): an explicit `[y/N]` confirmation (default
  No) to `systemctl restart <processUnit>` — required so Enterprise picks up
  the provisioned drop-in (`SupplementaryGroups`, signer UID and thumbprint
  environment entries, applied only at unit start) — followed by
  `systemctl enable --now fusecp-certificate-signer.service`. Both units are
  then verified with a short ActiveState poll (~5 s, `systemctl show
  --property=ActiveState --value`); a command failure or a unit that does not
  become active is reported as a warning with a `journalctl -u <unit> -n 50`
  hint and never as a false "started" (beta.17 lesson, mirroring the
  provision-core.sh polling pattern). Failures are caught individually
  with the remaining manual commands and there is no rollback; a failed
  Enterprise restart does not block the signer start attempt. Declining prints
  the manual restart/enable commands so the console outcome is unambiguous.
- Scope is strictly the installer flow: provisioning itself
  (`LinuxServerCertificateSignerSetup.Provision`, Enterprise assembly), the
  unattended `-linux-ca-provision=` opt-in, the standalone CLI handoff
  (`/usr/local/sbin/fusecp-certificate-signer-setup` → Enterprise
  `RunInteractive`) and all Windows behavior are unchanged and still enable or
  start nothing. The existing invariant that Enterprise-side provisioning never
  issues systemctl start/enable/restart is untouched — the guided start lives
  only in the installer layer, so
  `ProvisionsProtectedSignerWithoutStartingOrRestartingServices` remains valid.
- The guided-start core is an `internal static` method with injected delegates
  (systemctl executor, state poller, delay, confirmation prompt, output writer)
  and production defaults (`RunSystemctl`, console `PromptYesNo`), exercised on
  any OS without root through the existing
  `InternalsVisibleTo("FuseCP.UniversalInstaller.Tests")`. The passphrase
  zeroization, stdin provisioning contract, unattended skip messages, and the
  `UnixInstaller` running-state preservation logic are unchanged.
- Docs synced in the same change: the three posture statements in
  `FuseCP.Installer/Sources/README.md` (installer overview, standalone setup
  command cross-reference, "Provisioning the Enterprise CA on Linux"). Portal
  guidance strings (`FuseCP.CA.NotProvisioned`, `FuseCP.CA.SignerUnavailable`)
  remain accurate for declined/skipped/failed cases — no resource changes.
- Validation (Windows dev machine): `dotnet build FuseCP.Installer.sln` with 0
  errors (pre-existing warnings only; the first run hit a transient CS2012
  output lock on the UI.WinForms obj DLL, cleared via `dotnet build-server
  shutdown`). Targeted test filter
  `FullyQualifiedName~LinuxServerCertificateSignerSetupTests`: passed 6,
  failed 0, skipped 2 — the four new OS-independent guided-start tests
  (confirm → exact systemctl sequence and success line; decline → zero service
  calls plus printed guidance; restart failure → signer start still attempted,
  no false success; poll timeout → warning with journalctl hint, never "started")
  plus the two existing contract tests; the root-gated provisioning tests stay
  Inconclusive on Windows and remain covered by the Ubuntu CI filter.
  `run-local-validation.ps1 -ChangedOnly -SkipIfNoChanges -DisableNuGetAudit`
  PASSED (first attempt was blocked only by the local
  `FuseCP.AgentCertificateActivator` service locking Server bin DLLs; with
  operator authorization both it and `FuseCP.CertificateSigner` were stopped,
  validation passed, and both services were restarted and confirmed Running).
- Not validated here: real-host end-to-end behavior of the guided start (fresh
  install confirm path, update-path restart interaction, dead-unit warning
  path) — a disposable Ubuntu VM pass is still strongly advised before release
  confidence. No manual test pass was run, so
  `artifacts/PANEL_PROVIDER_TEST_WORKBOOK.md` is unchanged.
- Security review flag per AGENTS.md: starting the CA signing service is
  security-sensitive; mitigated by the explicit default-No console confirmation,
  the unattended and standalone paths still enabling/starting nothing, and
  warn-only verification instead of false success reporting.

## Package bootstrap stub vs installer-managed signer setup command (2026-12-21)

- Bug (first real E2E failure of the CA-provisioning flows): on a host with the
  `fusecp-enterprise` deb installed (beta.19, `fcp-ubuntu01`),
  `sudo /usr/local/sbin/fusecp-certificate-signer-setup` threw
  `InvalidOperationException: Refusing to overwrite an unmanaged signer service
  file`. Root cause: the enterprise package shipped a three-line bootstrap stub
  (`#!/bin/sh` / `set -eu` / `exec /usr/lib/fusecp/installer/FuseCP.Installer
  --certificate-signer-setup`) at exactly the path the installer manages, while
  `LinuxEnterpriseCertificateSignerService.IsManagedFile()` only accepted files
  carrying the `# Managed by the FuseCP Enterprise installer.` marker — so every
  validation of that path threw on any package-installed host: the standalone
  CLI (`Run` → `EnsureSignerAssets` → `Install`), the installer flow
  (`UnixInstaller.ValidateLinuxSignerInstallation()` at the start of
  install/setup/update), and even Enterprise removal
  (`ValidateRemoval()` on a fresh package host with only the stub present).
- Secondary defects in the same family: (a) the stub was a package-owned regular
  file with no `conffiles` entry, so after a successful first CLI run replaced it
  with the managed command, any later `apt upgrade fusecp-enterprise` silently
  clobbered it back to the stub while `EnsureSignerAssets()` early-returned on
  mere unit-file existence — leaving the unit's `ExecStartPre` validation pointed
  at a stub that ignores arguments; (b) `LinuxCertificateSignerSetup.Run()`
  checked CA-provisioned state *before* `EnsureSignerAssets()`, so a provisioned
  host could never self-repair a clobbered or missing setup command.
- Fix (no sign-protocol, guard-content, or gate changes — root, systemd-creds
  ≥ 250, loaded non-root unit, fresh state, preserve-never-rotate all unchanged;
  nothing provisions silently and provisioning still never enables or starts):
  - `LinuxEnterpriseCertificateSignerService` gained the stub text as
    `internal const string PackageSetupCommandStub` (single source of truth) and
    accepts an exact three-line match of it — in addition to the managed-marker
    shapes — for both overwrite and removal validation. Content-based,
    path-agnostic, EOL-agnostic (`File.ReadAllLines` + ordinal join); near-misses
    (extra lines, different exec target) and all prior rejections (foreign
    content, symlinks, non-regular files, FIFOs) are unchanged. New
    `internal static AreSignerServiceAssetsInPlace(unitDirectory, setupCommand)`
    reports unit-present AND marker-managed setup command (stub/missing/foreign
    → false) so repair can be triggered off a pure helper.
  - Packaging: `build-enterprise-package.sh` no longer ships the stub in the deb
    payload or lists it in the RPM `%files`; the package no longer owns the path,
    eliminating upgrade clobbers at the source. `provision-enterprise.sh
    configure` creates the stub only when neither a file nor a symlink exists at
    `/usr/local/sbin/fusecp-certificate-signer-setup` (mkdir -p guard for minimal
    systems, mode 755, one log line), mirroring the existing create-drop-ins-only-
    when-absent idempotent pattern; an existing file is never modified. Fresh
    installs without CA state also log a guidance line pointing at the entry
    point (informational only).
  - Self-heal: `Run()` now calls `EnsureSignerAssets()` before the
    already-provisioned early return, and `EnsureSignerAssets()` keeps the
    "unit present but isolated runtime missing → investigate" gate while
    replacing the bare `File.Exists(unitPath)` early return with the
    assets-in-place helper — unit present plus stub/missing sbin falls through to
    the idempotent `Install()` + `daemon-reload` from the already-published
    runtime (repair message; no re-staging). The "already provisioned; leaving it
    as-is" semantics are otherwise unchanged.
- Transitional-upgrade notes: hosts moving from beta.17–19 packages (which owned
  the path) to a build that no longer lists it may see dpkg/rpm delete the file
  or leave the old stub behind — provisioning recreates the stub when absent and
  the next CLI run heals managed→stub/missing drift. Between such an upgrade and
  the next CLI invocation `ExecStartPre` can hit a stub: it ignores
  `--validate-signer-runtime` and execs the full setup path, which runs as the
  unit's non-root user and fails closed at `RequireRoot()` (exit 1, signer
  restart refused, systemd retry logged) — validated on fcp-ubuntu01; a root CLI
  re-run heals it. Removal now deletes an
  exact-stub file even when it was package-owned on transitional hosts, leaving a
  stale dpkg file list until the next package operation — both acceptable.
- Immediate host unblock without a new build (operational): move the stub aside
  (`sudo mv /usr/local/sbin/fusecp-certificate-signer-setup /root/…bak`) and run
  `sudo /usr/lib/fusecp/installer/FuseCP.Installer --certificate-signer-setup`
  directly — the same code path the stub execs.
- Tests: `InstallReplacesPackageBootstrapStubWithManagedSetupCommand` (stub →
  managed marker command, 0755, idempotent re-install, `Remove()` deletes),
  `NearMissBootstrapStubIsStillRejected` (extra line / different exec target
  throw for `Install` and `ValidateRemoval`, file untouched, no unit created),
  `SignerServiceAssetsInPlaceRequireUnitAndManagedSetupCommand` (OS-independent
  matrix: no unit / missing sbin / stub / foreign → false; unit + managed →
  true), and the drift guard
  `ProvisioningScriptCarriesTheExactBootstrapStub` (walks up to `FuseCP.sln`,
  asserts `provision-enterprise.sh` contains the exact C# constant, CRLF-
  normalized; Inconclusive without a checkout). Existing rejection tests pass
  unchanged.
- Validation (Windows dev machine): `dotnet build FuseCP.Installer/Sources/
  FuseCP.Installer.sln` 0 errors (first attempt hit the known transient CS2012
  output lock on the WinForms obj DLL, cleared via `dotnet build-server
  shutdown`). Signer filters: `~LinuxEnterpriseCertificateSignerService|
  ~LinuxCertificateSignerSetup` passed 6 / failed 0 / skipped 8 (Linux-only
  inconclusive on Windows), `~LinuxServerCertificateSignerSetupTests` passed 6 /
  failed 0 / skipped 2. Full `FuseCP.UniversalInstaller.Tests` suite: 268 passed,
  57 skipped, 0 failed. Not validated here: the Linux-only stub-acceptance tests
  (need Ubuntu/root), and the full VM E2E (fresh-install stub creation, CLI
  provisioning through the entry point, clobber-and-heal, in-place package
  upgrade) — still pending the disposable-Ubuntu pass / next beta.
- Validation (Ubuntu host, 2026-12-21/22 UTC): run on **fcp-ubuntu01**
  (172.20.0.64, Ubuntu 26.04.1 LTS) — *not* a disposable VM: the operator
  authorized validating on this live beta.19 host instead (plan premise
  deviation; DB backed up first to `/root/fusecp-backups/
  FuseCP-pre-beta20-20261221.dump`). Code = shallow clone of `f093ac37f` +
  the same working-tree patch, .NET SDK 10.0.405, PowerShell 7.7.1 (needed by
  the Server.Client web-services normalization post-build step).
  - Unit tests: signer filters **14 passed / 0 failed / 0 skipped** — the
    Linux-only stub accept/reject and assets-in-place tests execute for real
    here. Full suite: 269 passed / 47 skipped / **9 failed**; the same 9 fail on
    a pristine `f093ac37f` rebuild (portal-setup/GitHub-routing/mirror/bundle
    tests) — pre-existing Linux-environment failures, unrelated to this change.
  - Packages: built `fusecp-installer` + `fusecp-enterprise` deb/rpm for
    `2.0.0-beta.20` (dpkg version `2.0.0~bhdhgifhcaabbadba`; installed beta.19
    confirmed as `...caabbacka` via `package-version.sh` — new sorts higher,
    clean apt upgrade). New enterprise deb lists **no** `/usr/local/sbin/` file
    (directory entry only); RPM `%files` lists none either.
  - Pre-upgrade repro: `sudo /usr/local/sbin/fusecp-certificate-signer-setup`
    threw the original `InvalidOperationException: Refusing to overwrite an
    unmanaged signer service file` (exit 1, no side effects) on the package-
    owned stub — the documented beta.19 failure reproduced verbatim.
  - Transitional upgrade: dpkg **deleted** the unmodified package-owned stub;
    `configure`'s create-only-if-absent logic **recreated it byte-identical**
    ("created the Enterprise certificate signer entry point…" line); afterwards
    `dpkg -S` → *no path found* (core regression check). Services stayed active;
    needrestart rebooted Enterprise onto the new binaries cleanly. Re-running
    `provision-enterprise.sh configure fresh`: no "created" line, stub sha
    unchanged, password bootstrap skipped ("drop-in already exists"), "service
    is already running", and the new CA-guidance lines printed (no CA state).
  - CLI provisioning: exit 0 — unit installed, isolated runtime staged from
    `bin_dotnet`, CA created (thumbprint `3D1A20C4…`), offline passphrase backup
    written mode 600, CA files 600 / dir 700, **nothing enabled or started**.
    Idempotent re-run: "Signer service assets are already installed." +
    "The Enterprise certificate authority is already provisioned; leaving it
    as-is." `systemctl enable --now fusecp-certificate-signer` → active;
    `systemctl restart fusecp-enterpriseserver` → active.
  - Clobber & heal: overwriting sbin with the exact stub and re-running the CLI
    as root printed "Repaired the signer service unit and setup command from the
    published isolated runtime."; sbin restored byte-identical to the managed
    backup; **all CA hashes unchanged** (never rotated). Overwriting with
    foreign content (`#!/bin/sh` + `exit 1`) → CLI refused with the existing
    `InvalidOperationException`, file untouched. Signer restarts active after
    the heal. Transitional-gap observation confirmed the corrected note above:
    with sbin = stub, a signer restart **fails closed** at `RequireRoot()`
    (ExecStartPre runs as the unit's non-root user; systemd logs the failure and
    retries) rather than silently skipping validation.
  - Reinstall safety: `apt-get install --reinstall` of the enterprise deb left
    sbin untouched (same sha, still unowned); all three services active.
  - Not validated on this host: RPM install path (Ubuntu), Portal UI CA page
    (no browser access — service health verified via systemd/journal instead),
    true fresh-install E2E on an empty host (existing data present), the
    installer upgrade flow for the "pending migrations" configure hint, and
    published beta.20 artifacts (locally built, no attestations until release).
  - Observation (out of scope): each Enterprise start logs one swallowed
    `Could not load file or assembly 'FuseCP.Server'` probe (deterministic,
    benign; `FuseCP.Server.dll` is not in the enterprise payload) — predates
    this change's concerns; worth a separate look if it ever matters.
