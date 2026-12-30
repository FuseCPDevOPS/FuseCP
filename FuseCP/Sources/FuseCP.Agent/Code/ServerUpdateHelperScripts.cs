// Copyright (C) 2026 FuseCP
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

namespace FuseCP.Agent.Code
{
	/// <summary>
	/// Generates the detached swap-helper scripts used to replace the Server install tree
	/// while the Server process is down. The helper backs up the current installation, copies
	/// the staged tree over it (never touching local configuration or certificates), restarts
	/// the hosting service / application, verifies recovery, and rolls back on any failure.
	/// All state transitions are written to a fixed result file so Enterprise can poll the
	/// outcome after the Server process has restarted.
	/// </summary>
	public static class ServerUpdateHelperScripts
	{
		public const string WindowsScriptFileName = "fusecp-agent-update.ps1";
		public const string LinuxScriptFileName = "fusecp-agent-update.sh";

		public static string GetWindowsScript() => WindowsScript;

		public static string GetLinuxScript() => LinuxScript;

		private const string WindowsScript = """
param(
    [Parameter(Mandatory = $true)][string]$InstallDir,
    [Parameter(Mandatory = $true)][string]$StagedDir,
    [Parameter(Mandatory = $true)][string]$PreviousDir,
    [Parameter(Mandatory = $true)][string]$WorkDir,
    [Parameter(Mandatory = $true)][string]$LogFile,
    [Parameter(Mandatory = $true)][string]$ResultFile,
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$HostingMode,
    [Parameter(Mandatory = $true)][string]$MainAssembly,
    [Parameter(Mandatory = $true)][string]$ServerPid
)

$ErrorActionPreference = 'Stop'
$script:SwapStarted = $false
$script:ServiceName = $null

function Write-Log([string]$message) {
    $line = '{0} {1}' -f (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd HH:mm:ss'), $message
    try { Add-Content -LiteralPath $LogFile -Value $line -ErrorAction SilentlyContinue } catch { }
    Write-Output $line
}

function ConvertTo-JsonString([string]$value) {
    if ($null -eq $value) { return '""' }
    $escaped = $value.Replace('\', '\\').Replace('"', '\"')
    $escaped = $escaped.Replace("`r", '\r').Replace("`n", '\n')
    return '"' + $escaped + '"'
}

function Write-Result([string]$status, [string]$message) {
    $timestamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    $json = '{"status":' + (ConvertTo-JsonString $status) +
            ',"message":' + (ConvertTo-JsonString $message) +
            ',"version":' + (ConvertTo-JsonString $Version) +
            ',"timestampUtc":' + (ConvertTo-JsonString $timestamp) + '}'
    try { Set-Content -LiteralPath $ResultFile -Value $json -Encoding UTF8 -ErrorAction SilentlyContinue } catch { }
}

function Test-ExcludedPath([string]$relativePath, [switch]$StagingOnly) {
    $segments = $relativePath -split '[\\/]' | Where-Object { $_ -ne '' }
    if ($segments.Count -eq 0) { return $false }
    foreach ($segment in $segments) {
        if ($segment.StartsWith('.fusecp-update')) { return $true }
    }
    if ($StagingOnly) { return $false }
    $fileName = $segments[$segments.Count - 1]
    if ($fileName -ieq 'Web.config' -or $fileName -ieq 'WsePolicyCache.Config') { return $true }
    if ($fileName -imatch '^appsettings.*\.json$') { return $true }
    if ($fileName -imatch '\.pfx$') { return $true }
    if ($segments.Count -gt 1 -and $segments[0] -ieq 'Setup') { return $true }
    return $false
}

function Copy-FileWithRetry([string]$source, [string]$destination) {
    $directory = Split-Path -Parent $destination
    if (-not (Test-Path -LiteralPath $directory)) { New-Item -ItemType Directory -Path $directory -Force | Out-Null }
    $attempt = 0
    while ($true) {
        try {
            Copy-Item -LiteralPath $source -Destination $destination -Force -ErrorAction Stop
            return
        } catch {
            $attempt = $attempt + 1
            if ($attempt -ge 3) { throw }
            Write-Log ('Copy failed (attempt {0}): {1} - {2}' -f $attempt, $destination, $_.Exception.Message)
            Start-Sleep -Seconds 5
        }
    }
}

function Copy-Entry([string]$sourcePath, [string]$destRoot, [string]$relative, [switch]$StagingOnly) {
    if (Test-ExcludedPath $relative -StagingOnly:$StagingOnly) { return }
    $item = Get-Item -LiteralPath $sourcePath -Force
    $destination = [System.IO.Path]::Combine($destRoot, $relative)
    if ($item.PSIsContainer) {
        if (-not (Test-Path -LiteralPath $destination)) { New-Item -ItemType Directory -Path $destination -Force | Out-Null }
        foreach ($child in (Get-ChildItem -LiteralPath $sourcePath -Force)) {
            Copy-Entry $child.FullName $destRoot ([System.IO.Path]::Combine($relative, $child.Name)) -StagingOnly:$StagingOnly
        }
    } else {
        Copy-FileWithRetry $sourcePath $destination
    }
}

function Copy-Tree([string]$source, [string]$destination, [switch]$StagingOnly) {
    if (-not (Test-Path -LiteralPath $destination)) { New-Item -ItemType Directory -Path $destination -Force | Out-Null }
    foreach ($child in (Get-ChildItem -LiteralPath $source -Force)) {
        Copy-Entry $child.FullName $destination $child.Name -StagingOnly:$StagingOnly
    }
}

function Remove-InstallChildren([string]$installDir) {
    Get-ChildItem -LiteralPath $installDir -Force | Where-Object { -not $_.Name.StartsWith('.fusecp-update') } |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
}

$offlineFile = [System.IO.Path]::Combine($InstallDir, 'app_offline.htm')

try {
    Write-Result 'running' 'Helper started.'
    Write-Log ('FuseCP Server update helper starting. Version={0} HostingMode={1}' -f $Version, $HostingMode)

    if ($HostingMode -ieq 'iis') {
        Set-Content -LiteralPath $offlineFile -Value '<!DOCTYPE html><html><body>FuseCP Server is updating.</body></html>' -Encoding UTF8
        Write-Log 'Wrote app_offline.htm; waiting for the application to release its file locks.'
    }

    if ($HostingMode -ieq 'service') {
        $service = Get-CimInstance -ClassName Win32_Service -Filter ('ProcessId=' + $ServerPid) -ErrorAction SilentlyContinue |
            Select-Object -First 1
        if ($null -eq $service) { throw 'Could not resolve the Windows service hosting the Server process.' }
        $script:ServiceName = $service.Name
        Write-Log ('Stopping service ''{0}''.' -f $script:ServiceName)
        Stop-Service -Name $script:ServiceName -Force -ErrorAction Stop
    }

    $deadline = (Get-Date).UtcNow.AddSeconds(180)
    $locksReleased = $false
    while ((Get-Date).UtcNow -lt $deadline) {
        try {
            $handle = [System.IO.File]::Open($MainAssembly, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
            $handle.Close()
            $handle.Dispose()
            $locksReleased = $true
            break
        } catch {
            Start-Sleep -Seconds 2
        }
    }
    if (-not $locksReleased) {
        if ($HostingMode -ieq 'iis') { Remove-Item -LiteralPath $offlineFile -Force -ErrorAction SilentlyContinue }
        throw 'The Server process did not release its files within the timeout.'
    }

    if (Test-Path -LiteralPath $PreviousDir) { Remove-Item -LiteralPath $PreviousDir -Recurse -Force }
    New-Item -ItemType Directory -Path $PreviousDir -Force | Out-Null
    Write-Log 'Backing up the current installation.'
    Copy-Tree $InstallDir $PreviousDir -StagingOnly

    if (-not (Test-Path -LiteralPath $PreviousDir) -or
        ((Get-ChildItem -LiteralPath $PreviousDir -Force | Measure-Object).Count -eq 0)) {
        throw 'Backup of the installation directory failed; aborting without changes.'
    }

    Write-Log 'Applying the staged update.'
    $script:SwapStarted = $true
    Copy-Tree $StagedDir $InstallDir

    if ($HostingMode -ieq 'service') {
        Write-Log ('Starting service ''{0}''.' -f $script:ServiceName)
        Start-Service -Name $script:ServiceName -ErrorAction Stop
        $deadline = (Get-Date).UtcNow.AddSeconds(60)
        $running = $false
        while ((Get-Date).UtcNow -lt $deadline) {
            $status = (Get-Service -Name $script:ServiceName -ErrorAction SilentlyContinue).Status
            if ($status -eq 'Running') { $running = $true; break }
            Start-Sleep -Seconds 2
        }
        if (-not $running) { throw ('Service ''{0}'' did not return to the running state after the update.' -f $script:ServiceName) }
    }

    if ($HostingMode -ieq 'iis') {
        Remove-Item -LiteralPath $offlineFile -Force -ErrorAction SilentlyContinue
        Write-Log 'Removed app_offline.htm; the updated application starts with the next request.'
    }

    Set-Content -LiteralPath ([System.IO.Path]::Combine($WorkDir, 'applied-version.txt')) -Value $Version -Encoding UTF8
    try {
        Set-Content -LiteralPath ([System.IO.Path]::Combine($InstallDir, '.fusecp-agent.version')) -Value $Version -Encoding UTF8 -ErrorAction Stop
    } catch { Write-Log 'Could not write the release version marker; version reporting will fall back to file versions.' }
    Write-Result 'applied' ('Server updated to version {0}.' -f $Version)
    Write-Log 'Update applied successfully.'
    exit 0
}
catch {
    $message = $_.Exception.Message
    Write-Log ('FAILURE: ' + $message)
    if ($script:SwapStarted -and (Test-Path -LiteralPath $PreviousDir)) {
        try {
            Write-Log 'Rolling back to the previous installation.'
            Remove-InstallChildren $InstallDir
            Copy-Tree $PreviousDir $InstallDir -StagingOnly
            if ($HostingMode -ieq 'iis') {
                Remove-Item -LiteralPath $offlineFile -Force -ErrorAction SilentlyContinue
            } elseif ($script:ServiceName) {
                Start-Service -Name $script:ServiceName -ErrorAction SilentlyContinue
            }
            Write-Result 'rolled-back' ('Update failed and was rolled back: ' + $message)
        }
        catch {
            Write-Result 'failed' ('Update failed and rollback also failed: ' + $message + ' / ' + $_.Exception.Message)
        }
    } else {
        if ($HostingMode -ieq 'iis') { Remove-Item -LiteralPath $offlineFile -Force -ErrorAction SilentlyContinue }
        if ($script:ServiceName) { Start-Service -Name $script:ServiceName -ErrorAction SilentlyContinue }
        Write-Result 'failed' ('Update failed before any changes were applied: ' + $message)
    }
    exit 1
}
""";

		private const string LinuxScript = """
#!/bin/bash
# Detached FuseCP Server update helper. Invoked with:
#   <script> INSTALL_DIR STAGED_DIR PREVIOUS_DIR WORK_DIR LOG_FILE RESULT_FILE VERSION UNIT_NAME [MODE]
# MODE=package installs a staged DEB/RPM through the native manager; MODE=swap (default) copies the
# staged tree over the installation with backup/rollback.
set -u

INSTALL_DIR="$1"
STAGED_DIR="$2"
PREVIOUS_DIR="$3"
WORK_DIR="$4"
LOG_FILE="$5"
RESULT_FILE="$6"
VERSION="$7"
UNIT_NAME="$8"
MODE="${9:-swap}"

SWAP_STARTED=0

log() {
    local line
    line="$(date -u +%Y-%m-%dT%H:%M:%SZ) $1"
    echo "$line" >> "$LOG_FILE" 2>/dev/null || true
    echo "$line"
}

write_result() {
    local status="$1"
    local message="$2"
    local escaped
    escaped="$(printf '%s' "$message" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g' | tr '\n\r' '  ')"
    printf '{"status":"%s","message":"%s","version":"%s","timestampUtc":"%s"}\n' \
        "$status" "$escaped" "$VERSION" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" > "$RESULT_FILE" 2>/dev/null || true
}

# $1 = relative path. Mirrors ServerUpdateTransfer.IsExcludedUpdatePath: local configuration,
# certificates, setup payloads, and staging folders are never overwritten by an update.
is_excluded() {
    local rel="$1"
    case "/$rel/" in
        */.fusecp-update*) return 0 ;;
    esac
    local base
    base="$(basename "$rel")"
    case "$base" in
        Web.config|WsePolicyCache.Config|appsettings*.json|*.pfx) return 0 ;;
    esac
    local first="${rel%%/*}"
    if [ "$first" = "Setup" ] && [ "$rel" != "$base" ]; then
        return 0
    fi
    return 1
}

# $1 = source, $2 = destination root, $3 = mode (full|staging)
copy_tree() {
    local src="$1" dst="$2" mode="$3"
    local entry rel
    mkdir -p "$dst" || return 1
    for entry in "$src"/* "$src"/.[!.]* "$src"/..?*; do
        [ -e "$entry" ] || continue
        rel="${entry#$src/}"
        if [ "$mode" = "full" ]; then
            is_excluded "$rel" && continue
        else
            case "/$rel/" in */.fusecp-update*) continue ;; esac
        fi
        if [ -d "$entry" ]; then
            mkdir -p "$dst/$rel" || return 1
            cp -a "$entry/." "$dst/$rel/" || return 1
        else
            mkdir -p "$(dirname "$dst/$rel")" || return 1
            cp -a "$entry" "$dst/$rel.tmp.$$" && mv -f "$dst/$rel.tmp.$$" "$dst/$rel" || { rm -f "$dst/$rel.tmp.$$"; return 1; }
        fi
    done
    return 0
}

rollback() {
    log "Rolling back to the previous installation."
    find "$INSTALL_DIR" -mindepth 1 -maxdepth 1 ! -name '.fusecp-update*' -exec rm -rf {} + 2>/dev/null || true
    copy_tree "$PREVIOUS_DIR" "$INSTALL_DIR" staging || log "WARNING: rollback copy reported errors."
    systemctl start "$UNIT_NAME" >/dev/null 2>&1 || log "WARNING: rollback restart of $UNIT_NAME failed."
}

write_result "running" "Helper started."
log "FuseCP Server update helper starting. Version=$VERSION Unit=$UNIT_NAME"

if ! systemctl stop "$UNIT_NAME" >/dev/null 2>&1; then
    write_result "failed" "systemctl stop $UNIT_NAME failed."
    exit 1
fi

state=""
deadline=$(( $(date +%s) + 90 ))
while [ "$(date +%s)" -lt "$deadline" ]; do
    state="$(systemctl is-active "$UNIT_NAME" 2>/dev/null || true)"
    if [ "$state" != "active" ] && [ "$state" != "activating" ] && [ "$state" != "deactivating" ]; then
        state="stopped"
        break
    fi
    sleep 2
done
if [ "$state" != "stopped" ]; then
    write_result "failed" "Service $UNIT_NAME did not stop within the timeout."
    systemctl start "$UNIT_NAME" >/dev/null 2>&1 || true
    exit 1
fi

if [ "$MODE" = "package" ]; then
    pkg=""
    for candidate in "$STAGED_DIR"/*.deb "$STAGED_DIR"/*.rpm; do
        if [ -f "$candidate" ]; then pkg="$candidate"; break; fi
    done
    if [ -z "$pkg" ]; then
        systemctl start "$UNIT_NAME" >/dev/null 2>&1 || true
        write_result "failed" "No DEB/RPM package was found in the staged update."
        exit 1
    fi
    log "Installing native package $(basename "$pkg") through the OS package manager."
    installed=0
    case "$pkg" in
        *.deb)
            if dpkg -i "$pkg" >>"$LOG_FILE" 2>&1; then
                installed=1
            elif apt-get install -yf >>"$LOG_FILE" 2>&1; then
                installed=1
            fi ;;
        *.rpm)
            if rpm -Uvh "$pkg" >>"$LOG_FILE" 2>&1; then
                installed=1
            fi ;;
    esac
    if [ "$installed" -ne 1 ]; then
        systemctl start "$UNIT_NAME" >/dev/null 2>&1 || true
        write_result "failed" "Native package installation failed; see $LOG_FILE."
        exit 1
    fi

    if ! systemctl start "$UNIT_NAME" >/dev/null 2>&1; then
        write_result "failed" "systemctl start $UNIT_NAME failed; package was installed but the service did not restart."
        exit 1
    fi

    active=0
    deadline=$(( $(date +%s) + 90 ))
    while [ "$(date +%s)" -lt "$deadline" ]; do
        if [ "$(systemctl is-active "$UNIT_NAME" 2>/dev/null || true)" = "active" ]; then
            active=1
            break
        fi
        sleep 2
    done
    if [ "$active" -ne 1 ]; then
        write_result "failed" "Service $UNIT_NAME did not become active after the package update."
        exit 1
    fi
else
    rm -rf "$PREVIOUS_DIR"
    mkdir -p "$PREVIOUS_DIR"
    if ! copy_tree "$INSTALL_DIR" "$PREVIOUS_DIR" staging; then
        write_result "failed" "Backup of the installation directory failed; aborting without changes."
        systemctl start "$UNIT_NAME" >/dev/null 2>&1 || true
        exit 1
    fi

    SWAP_STARTED=1
    log "Applying the staged update."
    if ! copy_tree "$STAGED_DIR" "$INSTALL_DIR" full; then
        systemctl stop "$UNIT_NAME" >/dev/null 2>&1 || true
        rollback
        write_result "rolled-back" "Update failed while copying files and was rolled back."
        exit 1
    fi

    if ! systemctl start "$UNIT_NAME" >/dev/null 2>&1; then
        log "systemctl start $UNIT_NAME failed."
        rollback
        write_result "rolled-back" "Update failed while restarting the service and was rolled back."
        exit 1
    fi

    active=0
    deadline=$(( $(date +%s) + 90 ))
    while [ "$(date +%s)" -lt "$deadline" ]; do
        if [ "$(systemctl is-active "$UNIT_NAME" 2>/dev/null || true)" = "active" ]; then
            active=1
            break
        fi
        sleep 2
    done
    if [ "$active" -ne 1 ]; then
        log "Service $UNIT_NAME did not become active after the update."
        systemctl stop "$UNIT_NAME" >/dev/null 2>&1 || true
        rollback
        write_result "rolled-back" "Service did not recover after the update; rolled back to the previous installation."
        exit 1
    fi
fi

echo "$VERSION" > "$WORK_DIR/applied-version.txt" 2>/dev/null || true
echo "$VERSION" > "$INSTALL_DIR/.fusecp-agent.version" 2>/dev/null || true
write_result "applied" "Server updated to version $VERSION."
log "Update applied successfully."
exit 0
""";
	}
}