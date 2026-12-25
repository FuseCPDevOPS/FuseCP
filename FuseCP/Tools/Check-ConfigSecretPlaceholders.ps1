# Copyright (C) 2026 FuseCP
#
# This program is free software: you can redistribute it and/or modify
# it under the terms of the GNU General Public License as published by
# the Free Software Foundation, either version 3 of the License, or
# (at your option) any later version.
#
# This program is distributed in the hope that it will be useful,
# but WITHOUT ANY WARRANTY; without even the implied warranty of
# MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
# GNU General Public License for more details.
#
# You should have received a copy of the GNU General Public License
# along with this program.  If not, see <https://www.gnu.org/licenses/>.

<#
.SYNOPSIS
    Secret-scanning guard for template placeholder passwords in committed configuration.

.DESCRIPTION
    Verifies that password-like secret values in tracked configuration templates
    still match the canonical repository placeholders. Local/environment-specific
    values (for example a machine-regenerated <password> blob kept via
    skip-worktree) must never enter a commit.

    Contents are read from the git index (`git show :<path>`), so the same script
    validates staged content in a pre-commit hook and committed content in CI.

    Intentional template rotation: update the Allowed values for the affected
    path in the manifest below within the same commit and call it out in the PR
    description. Unexpected deviations fail the run.

.EXAMPLE
    pwsh -NoProfile -File FuseCP/Tools/Check-ConfigSecretPlaceholders.ps1
#>

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

# Repository root: script lives in FuseCP/Tools
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent (Split-Path -Parent $toolsDir)

# Canonical placeholder families (development defaults, never environment secrets):
#   cRDtpNCe...  encrypted "1234" server-password template
#   aWs7w...     legacy Web.Net6 encrypted template variant
#   0192iw0192IW shared development seed password
$manifest = @(
    [pscustomobject]@{
        Path    = 'FuseCP/Sources/FuseCP.Agent/Web.config'
        Pattern = '<password\s+value="(?<v>[^"]*)"'
        Allowed = @('cRDtpNCeBiql5KOQsKVyrA0sAiA=')
    },
    [pscustomobject]@{
        Path    = 'FuseCP/Sources/FuseCP.Agent/Web.Net6.config'
        Pattern = '<password\s+value="(?<v>[^"]*)"'
        Allowed = @('aWs7wiWmcyph0oYjIRyMBP2yQZQ=')
    },
    [pscustomobject]@{
        Path    = 'FuseCP/Sources/FuseCP.Agent/appsettings.json'
        Pattern = '"Password"\s*:\s*"(?<v>[^"]*)"'
        Allowed = @('cRDtpNCeBiql5KOQsKVyrA0sAiA=', '0192iw0192IW')
    },
    [pscustomobject]@{
        Path    = 'FuseCP/Sources/FuseCP.Core/appsettings.json'
        Pattern = '"Password"\s*:\s*"(?<v>[^"]*)"'
        Allowed = @('0192iw0192IW')
    },
    [pscustomobject]@{
        Path    = 'FuseCP/Sources/FuseCP.Core.Tests/appsettings.json'
        Pattern = '"Password"\s*:\s*"(?<v>[^"]*)"'
        Allowed = @('0192iw0192IW')
    },
    [pscustomobject]@{
        Path    = 'FuseCP/Sources/FuseCP.WebPortal/appsettings.json'
        Pattern = '"Password"\s*:\s*"(?<v>[^"]*)"'
        Allowed = @('0192iw0192IW')
    },
    [pscustomobject]@{
        Path    = 'FuseCP/Sources/FuseCP.Agent.Tests/Initialization/Server.cs'
        Pattern = 'Password\s*=\s*"(?<v>[^"]*)"'
        Allowed = @('cRDtpNCeBiql5KOQsKVyrA0sAiA=')
    }
)

function Get-IndexedContent([string]$relativePath) {
    # Prefer the git index so pre-commit validates staged content and CI validates
    # committed content with the same code path.
    Push-Location $repoRoot
    try {
        $output = & git show (":" + $relativePath) 2>$null
        if ($LASTEXITCODE -eq 0) {
            return ($output -join "`n")
        }
        # Not in the index (untracked/new): fall back to the working-tree file.
        $full = Join-Path $repoRoot ($relativePath -replace '/', [System.IO.Path]::DirectorySeparatorChar)
        if (Test-Path $full) {
            return [System.IO.File]::ReadAllText($full)
        }
        Write-Output ("SKIP (missing): " + $relativePath)
        return $null
    } finally {
        Pop-Location
    }
}

function ConvertTo-MaskedValue([string]$value) {
    if ([string]::IsNullOrEmpty($value)) { return '<empty>' }
    if ($value.Length -le 6) { return '***' }
    return ($value.Substring(0, 4) + '*** (length ' + $value.Length + ')')
}

$violations = New-Object System.Collections.Generic.List[string]

foreach ($entry in $manifest) {
    $content = Get-IndexedContent $entry.Path
    if ($null -eq $content) { continue }

    $lineNumber = 0
    foreach ($match in [regex]::Matches($content, $entry.Pattern)) {
        $lineNumber = ($content.Substring(0, $match.Index) -split "`n").Count
        $value = $match.Groups['v'].Value
        if ($entry.Allowed -notcontains $value) {
            $violations.Add(("{0}:{1}  value {2} is not an allowed placeholder for this file" -f $entry.Path, $lineNumber, (ConvertTo-MaskedValue $value)))
        }
    }
}

if ($violations.Count -gt 0) {
    Write-Host ""
    Write-Host "CONFIG SECRET PLACEHOLDER GUARD: FAILED" -ForegroundColor Red
    Write-Host ""
    foreach ($v in $violations) { Write-Host ("  - " + $v) }
    Write-Host ""
    Write-Host "Committed/staged configuration carries a non-canonical password value."
    Write-Host "Environment-specific secrets must stay local-only (appsettings.hardened.json"
    Write-Host "overlay or git skip-worktree); they must not enter commits or pull requests."
    Write-Host ""
    Write-Host "If this is an intentional template rotation, update the Allowed values for the"
    Write-Host "affected path in FuseCP/Tools/Check-ConfigSecretPlaceholders.ps1 within the same"
    Write-Host "commit and explain it in the PR description."
    exit 1
}

Write-Host "CONFIG SECRET PLACEHOLDER GUARD: PASSED ($($manifest.Count) files checked against the git index)."
exit 0