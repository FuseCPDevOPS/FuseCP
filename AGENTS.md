# FuseCP Agent Instructions

This file is the single source of truth for all AI coding agents working in this repository (Kilo, Claude Code, Codex, Copilot, Cursor, Aider, or any other). Tool-specific instruction files (for example `.github/copilot-instructions.md`) are thin pointers to here and must not duplicate this content.

## Architecture

FuseCP is a hosting control panel migrated from SolidCP to ASP.NET Core on .NET 10. Three primary layers:

- **Portal** (`FuseCP/Sources/FuseCP.WebPortal/`): Front-end GUI, ASP.NET WebForms on .NET 10
- **Enterprise** (`FuseCP/Sources/FuseCP.Core*/`): Business logic, EF Core database access
- **Server** (`FuseCP/Sources/FuseCP.Agent*/`): Execution layer on managed hosts

Solutions are split across `FuseCP/Sources/`. Many have ordering/dependency relationships.

### Repository Structure

- **Master solution**: root `FuseCP.sln` aggregates the three `FuseCP/Sources/*.sln` (Portal, Enterprise, Server); keep them in sync on project add/remove/rename (see Build Orchestration).
- **Git submodules** (`.gitmodules`, all tracking branch `FuseCP`): `FuseCP/Lib/swaggerwcf`, `FuseCP/Lib/novnc-fusecp`, `FuseCP/Lib/WebFormsForCore`, `FuseCP/Sources/Tools/SSL-Certificate-Maker`, `tools/wpkg`, `tools/MSBuildCommunityTasks/Source`. Run `git submodule update --init` after cloning; do not edit or commit submodule contents directly — upstream changes go to the respective repos.
- **Centralized version pinning**: package versions are pinned repo-wide via `PackageReference Update` in root `Directory.Build.targets` (e.g. bootstrap 5.3.8, MSTest 4.5.1, WebFormsForCore 1.4.6, CoreWCF 1.9.1) and crypto pins in `Directory.Build.props` / `FuseCP/Sources/Directory.Build.props`. Change versions there, not per-project.

## Core Principles

- Keep changes minimal and task-focused. Preserve existing behavior unless explicitly requested.
- Match existing architecture and coding style in the touched project.
- Do not modify unrelated files.
- Prefer root-cause fixes over cosmetic patches.
- Validate null handling, error paths, and permission checks.
- Keep backward compatibility in shared contracts unless explicitly approved.
- Update docs when behavior, configuration, or deployment steps change.
- FuseCP is a migrated codebase: if implementation intent is unclear, consult `origin/SolidCPv1` branch for legacy behavior before changing contracts or build wiring.

## Reference Docs

- `.github/AI_FUSECP_PLAYBOOK.md` — safe starting workflow / first 5 minutes
- `.github/AI_DIRECTIVES.md` — minimum standards and accountability for AI-assisted work
- `.github/AI_CLEANUP_DIRECTIVE.md` — mandatory checklist for feature/provider removals
- `TESTING_ENVIRONMENT.md` — environment prerequisites
- `DATABASE_WORKFLOW_COMPLETE.md` — full EF/database workflow reference
- `FuseCP.Installer/Sources/README.md` — installer sources, release publishing, and current limitations
- `FuseCP/Sources/POWERSHELL_HOSTING_TROUBLESHOOTING.md` — read first for provider-side PowerShell hosting, runspaces, module loading, or IIS-hosted execution behavior
- `artifacts/PANEL_PROVIDER_TEST_WORKBOOK.md` — manual panel & provider test results, per-check findings, and last-tested dates (source of truth for manual test coverage)

## Tech Stack

- **Runtime**: .NET 10 (SDK 10.0.200 per `global.json`). Main-tree TFMs: `net10.0`, `net10.0-windows` (Windows-only providers: Exchange, SharePoint, RDS/TerminalServices, HyperV, OS, WebDav, DNS, mail filters), `netstandard2.0` (build tooling, e.g. `FuseCP.Build`). No net48 projects in the main tree; .NET Framework v4.8 remains only in submodules and `_preprocessed` artifacts (root `Directory.Build.props` still retargets legacy v2.0–v4.5.2 projects to v4.8).
- **Web**: ASP.NET Core (Server), ASP.NET WebForms on Core (Portal), CoreWCF
- **Database**: Entity Framework Core on .NET 10, EF 6 (via packages, e.g. `EntityFramework6.Npgsql`); SqlServer/MySQL/PostgreSQL for production; SQLite is development/testing only (single-writer file locking — not suitable for concurrent multi-administrator use)
- **Testing**: MSTest (`Microsoft.VisualStudio.TestTools.UnitTesting`)
- **Build**: MSBuild orchestration (`build.xml`), `dotnet build` for individual solutions
- **Installer**: Universal Installer with WinForms, Avalonia, and console UIs
- **Frontend**: LESS/CSS, Bootstrap 5.3 (migrating from 3), jQuery, Bootstrap Icons

## C# Coding Conventions

- Copyright header: `Copyright (C) 2026 FuseCP` (GPL v3 license block)
- Namespace pattern: `FuseCP.{Layer}.{Feature}` (e.g. `FuseCP.Core`, `FuseCP.Providers.Web`)
- Use `#region` blocks for logical grouping in large controller classes
- Security checks at method entry: `SecurityContext.CheckAccount(DemandAccount.NotDemo | DemandAccount.IsActive)`
- Provider pattern: `ServiceProviderProxy.Init(provider, serviceId)` for provider initialization
- Exception filter pattern: `catch (Exception ex) when (!(ex is OutOfMemoryException) && !(ex is StackOverflowException) && !(ex is AccessViolationException))`
- Tab indentation (not spaces) in most files
- `using` directives at top, not file-scoped namespaces (legacy files); file-scoped namespaces in newer test files
- Prefer existing safe helpers over direct casts for remoted PSObject properties

## Security

- Never expose secrets, credentials, tokens, or private tenant data.
- Never commit environment-specific `Web.config` secrets (connection strings, machineKey, private endpoints).
- Commit only structural/runtime-safe Web.config changes; keep secrets local-only.
- When `Web.config` needs functional fixes: create a sanitized commit-safe variant for git, then restore local secret-bearing values after commit and keep them local-only (for example via local git index flags such as `skip-worktree` where appropriate).
- Runtime auth config: write to `appsettings.hardened.json` as narrow overlay, not base `appsettings.json`.
- Template placeholder passwords in committed configs are guarded by `FuseCP/Tools/Check-ConfigSecretPlaceholders.ps1` (pre-commit hook via `Install-Git-Hooks.ps1` + CI workflow `config-secret-guard.yml`). Never change an allowed placeholder value without updating the guard manifest in the same commit and calling it out for review.
- Avoid introducing insecure defaults. Flag security-sensitive changes for maintainer review.
- Never delete `FuseCP.Installer/Sources/FuseCP.InstallPackages/src/bin/fusecp-installer` unless explicitly requested.

## Installer and Releases

- The installer and release workflow must not depend on WiX; no WiX projects, targets, or bundled tooling remain in the repository.
- Preserve the ability to migrate existing SolidCP installations; do not remove legacy migration paths before a replacement is validated.
- Keep release sources explicitly selected, pin downloads to the selected version, and verify package checksums before extraction. Do not silently fall back to another source.
- Follow `FuseCP.Installer/Sources/README.md` for release publishing and unvalidated installer features.

## Build & Validation

### Test Environments
- IIS or application pools may be restarted for development and validation when
  the environment is explicitly designated for testing and an operator has
  authorized the restart. Prefer restarting only the affected pool and account
  for other users. Running from a source checkout alone does not establish that
  an environment is safe to restart or authorize changes to other services or data.

### Quick References
- **Start of day**: `pwsh -File FuseCP/Tools/Start-Of-Day.ps1` — run at the start of each new development day/session before making code changes
- **Fast validation**: `pwsh -File FuseCP/Tools/run-local-validation.ps1 -ChangedOnly -SkipIfNoChanges -DisableNuGetAudit`
- **Solution sync**: `pwsh -File FuseCP/Tools/check-sln-scope-sync.ps1` — also the minimum check for docs-only changes
- **Unlock portal build**: `pwsh -File FuseCP/Tools/Unlock-WebPortal-Build.ps1`

### Validation Strategy
Use **smallest relevant scope first**:
- Portal: `dotnet build FuseCP.WebPortalAndCore.sln` (from `FuseCP/Sources`)
- Enterprise: `dotnet build FuseCP.Core.sln`
- Server: `dotnet build FuseCP.Agent.sln`
- Tests: `dotnet build FuseCP.Tests.sln` then `dotnet test FuseCP.Tests.sln --configuration Release --no-build -v n`

### Validation Options (`run-local-validation.ps1`)
- `-Scope Portal|Enterprise|Server|Shared` (default `Shared`): scope selection, used with `-ChangedOnly`
- `-Configuration Debug|Release` (default `Debug`): build configuration
- `-ChangedOnly`: fast iteration, path-based scope inference
- `-SkipIfNoChanges`: avoid unnecessary builds
- `-IncludeTests`: include test projects in validation
- `-UseOrchestratedBuild`: use the `build.xml` orchestrated build instead of per-solution `dotnet build`
- `-BaseRef` (default `HEAD`): git ref for the changed-file diff used by `-ChangedOnly`
- `-DisableNuGetAudit`: reduce local noise during iteration only
- `-NoRestore`: skip NuGet restore for repeated local loops
- `-SkipEfWorkflowGuards` / `-SkipDatabaseWorkflow`: skip the EF/database verification steps
- `-JsonOutputPath`: machine-readable output for PR tooling
- `-ScopeMapPath`: extend path-to-scope routing from JSON

### Build Orchestration
- Prefer orchestrated builds (`build.xml`, `build-debug.bat`, `build-release.bat`, `deploy-*.bat`) for end-to-end validation; independent solution order may be insufficient.
- If `w3wp` locks `bin_dotnet`, stop IIS worker processes first or use `Unlock-WebPortal-Build.ps1` (it stops `w3wp` and can rerun the Portal Modules build with `-RunBuild`).
- Run the narrowest relevant build/tests first, then broaden if needed. Report what was validated and what could not be validated locally.
- Keep `FuseCP.sln` synchronized with `FuseCP/Sources/FuseCP.WebPortal.sln`, `FuseCP/Sources/FuseCP.Core.sln`, and `FuseCP/Sources/FuseCP.Agent.sln` for project add/remove/rename.

### Warning Policy
- Prioritize low-risk fixes: exact-version alignment, removal of unnecessary references.
- Do not hide warnings globally; prefer explicit fixes.
- Never weaken project dependency edges to silence warnings.
- Verify critical runtime assemblies still resolve after any reference change: `FuseCP.Core.dll`, `FuseCP.Agent.dll`, `FuseCP.Core.Client.dll`.

## Manual Test Coverage

Source of truth: `artifacts/PANEL_PROVIDER_TEST_WORKBOOK.md` (~105 KB — read it only when manual test coverage is in scope: manual test runs, updating coverage results, investigating open findings, or PR notes about manual tests). Keep it updated after each manual test pass; the workbook is the only place the last-tested date and environment are maintained.

## Database / Entity Framework Workflow

### Schema Changes
1. Edit Entity classes in `FuseCP/Sources/FuseCP.Core.Data/Entities/`
2. Update Fluent API configuration in `Configuration/` if needed
3. Add `ApplyConfiguration(model, new MyEntityConfiguration());` in `DbContextBase.OnModelCreating()`
4. Add DbSet property in `DbContext.Sets.cs`
5. Run `FuseCP/Sources/FuseCP.Core.Data/MigrationAdd.bat` to generate migrations for all 4 providers (SqlServer/MySQL/PostgreSQL/SQLite)
6. Commit Entity, Configuration, migration files, and regenerated `install.*.sql` files

### SQLite FK Constraint Rule
`PRAGMA foreign_keys = OFF` is a no-op inside transactions. When deleting from parent tables (e.g. `Providers`), emit `migrationBuilder.Sql(...)` to delete child rows from non-cascading FK tables FIRST. Non-cascading FK tables to `Providers`: `ServiceDefaultProperties`, `Services`. Pattern:
```csharp
migrationBuilder.Sql(@"DELETE FROM ""ServiceDefaultProperties"" WHERE ""ProviderID"" IN (1, 2, 3);");
migrationBuilder.DeleteData(table: "Providers", keyColumn: "ProviderID", keyValue: 1);
```

### Provider Removal Dependency Rule
Never delete from `Providers` first. Handle `ServiceDefaultProperties` -> `Services` -> then `Providers`. Remap `Services` rows to replacement provider (preferred) or explicitly remove. Only after dependents are handled may `migrationBuilder.DeleteData(...)` remove provider records. Apply this logic consistently across SqlServer/MySql/PostgreSql/Sqlite migrations.

### Known Local Issues
- **MySQL**: Bat hardcodes password but local has none. Re-run with `Uid=root;` (no Pwd). The MySQL migration/install-script steps will fail with "Access denied" — this is expected; after the bat finishes, manually re-run:
  ```
  dotnet ef migrations add --framework net10.0 --no-build -o Migrations\MySql --context MySqlDbContext <MigrationName> -- "DbType=MySql;Server=localhost;Database=FuseCP;Uid=root;"
  dotnet ef migrations script --framework net10.0 --no-build -o Migrations\MySql\install.mysql.sql --context MySqlDbContext -i -- "DbType=MySql;Server=localhost;Database=FuseCP;Uid=root;"
  Copy-Item -Force "Migrations\MySql\install.mysql.sql" "..\..\Database\install.mysql.sql"
  ```
- **SQL Server**: "Stream was not readable" during `install.sqlserver.sql` generation via `migrations script -i` is pre-existing; the previous file is copied in its place and CI regenerates it correctly. Does not block validation.
- **PostgreSQL**: `Host=localhost;Port=5433;User ID=postgres;Password=Password12`

### Rules
- Never hand-edit EF model snapshots or migration files.
- `install.*.sql` are generated artifacts, not source of truth.
- SQLite upgrades run through EF migrations only.
- Verification is fully automated via `FuseCP/Tools/Orchestrate-Database-Workflow.ps1` (modes: Quick, Full, Verify, Fix, Report) — it runs in CI, local validation, and pre-commit hooks; do not hand-run verification scripts.
- Full reference: `DATABASE_WORKFLOW_COMPLETE.md`.

### AI Response Requirements for DB Changes
When proposing or implementing database changes, explicitly show both impacts:
- **EF side**: Entities/Configuration touched, DbContext wiring changes, migration names created for SqlServer/MySql/PostgreSql/Sqlite.
- **SQL side**: concrete operations introduced (`INSERT/UPDATE/DELETE`, data remap, seed add/remove, FK-safety deletes) and where they appear (`migrationBuilder.Sql(...)` and/or generated `install.*.sql` deltas).
- **Artifacts**: which generated scripts changed (`FuseCP/Sources/FuseCP.Core.Data/Migrations/*/install.*.sql`, `FuseCP/Database/install.*.sql`) and any known local generation exceptions.

## UI / LESS / CSS Workflow

### Source Files (edit these)
- `FuseCP/Sources/FuseCP.WebPortal/App_Themes/Default/Styles/main.less`
- `FuseCP/Sources/FuseCP.WebPortal/App_Themes/Default/Styles/Menus.less`
- `FuseCP/Sources/FuseCP.WebPortal/App_Themes/Default/Styles/defaultVariables.less`
- `FuseCP/Sources/FuseCP.WebPortal/App_Themes/Default/Styles/defaultTheme.less`

### Compiled Output (NEVER edit directly): `main.css`

### Recompile
```
cd FuseCP/Sources/FuseCP.WebPortal/App_Themes/Default/Styles
npm run build:css
```
Commit both the `.less` and the recompiled `main.css` together.

### Bootstrap 3 -> 5.3 Migration
Replace deprecated: `panel`, `well`, `input-group-addon`, `btn-default`, `pull-*`, `img-responsive`, `hidden-*`, `visible-*`. Replace Glyphicons with Bootstrap Icons. Do not break existing behaviors or remove accessibility semantics.

- Regression guard for portal modernization: `pwsh -File FuseCP/Tools/run-gui-modernization-guards.ps1` (ripgrep-based; use `-FailOnHardRegressions` to block).

## Exchange Provider Patterns

- **Provider parity**: Only Exchange 2019 remains (`FuseCP.Providers.HostedSolution.Exchange2019`); 2013/2016 were removed. For multi-version provider families still in the tree (e.g. SharePoint 2016/2019, HyperV 2016/2019/2022), apply shared-behavior changes consistently across the versions in the same commit.
- **PSObject type variance**: NEVER direct cast on `GetPSObjectProperty()` results. Use: `ObjToBoolean`, `ConvertByteSizePropertyToKB/MB`, `ConvertUnlimitedIntPropertyToInt32`.
- **No-language runspace**: Guard `ConfirmPreference` and `Get-MailboxSearch` with try-catch + fallback.
- **Property access**: Prefer `PSObject.Properties["name"]` over `PSObject.Members["name"]`.

## Cleanup Checklist (Removing Features/Providers/Components)

DO NOT perform partial removals. Must satisfy ALL:
1. **Solution files**: Remove from ALL `.sln` + `ProjectConfigurationPlatforms`
2. **Source code**: Delete source files and project directories
3. **Database**: Remove EF seed, entities, configs, migrations (regenerate install scripts)
4. **Dependencies**: Remove NuGet/assembly refs, unused usings
5. **Localization**: Search `Languages/Resources.xml` for component strings
6. **Config/Docs**: Update web.config, README, CHANGELOG, upgrade scenarios
7. **Build**: Remove from `build.xml`, build/deploy scripts
8. **Tests**: Delete test fixtures and examples
9. **Artifacts**: Regenerate scope reports
10. **Provider verification**: Targeted build, verify contract stability

## Branch & Commit Convention

### Branch Names
- `portal/<issue-or-topic>`
- `enterprise/<issue-or-topic>`
- `server/<issue-or-topic>`
- `shared/<issue-or-topic>` for cross-module work

### Commit Messages
Module prefix + imperative summary:
- `Portal: fix login redirect loop`
- `Enterprise: handle null quota rows`
- `Server: retry app pool recycle`
- `Shared:` for multi-module commits

### Push Approval
- Obtain explicit human approval for the commits before pushing them to any remote repository. Local commits may be prepared without approval.

## PR Hygiene

- Include: concise summary, risk notes, exact validation commands run, what was NOT validated.
- AI disclosure: tools used, parts generated/transformed, manual validation performed.
- DB schema PRs: EF view + SQL view + provider retirement safety.
- Sanitize GitHub Actions artifact names (remove `"`, `:`, `<`, `>`, `|`, `*`, `?`, `\r`, `\n`, `\\`, `/`).
- Use `FuseCP/Tools/Create-Upstream-PR.ps1` for upstream PRs.
- Escalate to maintainers: installer packaging, security defaults, multi-sln deps, major upgrades.

## Dependency/CVE Updates

- Validate compatibility across all affected TFMs (`net10.0`, `net10.0-windows`, `netstandard2.0`).
- Validate all affected solution scopes (Portal, Enterprise, Server) before merge.
- Update related scripts/docs if package requirements or commands change.

## Legal

- Copyright header: `Copyright (C) 2026 FuseCP`
- Keep year current in generator inputs and outputs (`build.xml`, `VersionInfo.*`).
- All AI-assisted output must be reviewed and approved by a human contributor before merge.
- Never fabricate test results, benchmarks, incident data, or release notes.
