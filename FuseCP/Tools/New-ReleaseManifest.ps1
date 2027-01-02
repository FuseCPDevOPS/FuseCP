param(
    [Parameter(Mandatory)]
    [string] $Version,
    [Parameter(Mandatory)]
    [string] $AssetDirectory,
    [Parameter(Mandatory)]
    [string] $TemplatePath,
    [string] $LinuxManifestPath,
    [switch] $SkipInstallerSetupCheck
)

$ErrorActionPreference = 'Stop'
$release = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1') -Version $Version
$assets = [ordered]@{
    'standalone' = @{ sourceFile = 'FuseCP-StandaloneServerSetup.7z'; fullFile = 'FuseCP-StandaloneServerSetup-Windows-x64.7z' }
    'portal' = @{ sourceFile = 'FuseCP-Portal.7z'; fullFile = 'FuseCP-Portal-Windows-x64.7z' }
    'portal-embedded' = @{ sourceFile = 'FuseCP-Portal-Embedded.7z'; fullFile = 'FuseCP-Portal-Embedded-Windows-x64.7z' }
    'core' = @{ sourceFile = 'FuseCP-Core.7z'; fullFile = 'FuseCP-Core-Windows-x64.7z' }
    'agent' = @{ sourceFile = 'FuseCP-Agent.7z'; fullFile = 'FuseCP-Agent-Windows-x64.7z' }
}

function Move-ReleaseAsset([string] $SourceFile, [string] $DestinationFile) {
    $sourcePath = Join-Path $AssetDirectory $SourceFile
    $destinationPath = Join-Path $AssetDirectory $DestinationFile
    $sourceExists = Test-Path -LiteralPath $sourcePath -PathType Leaf
    $destinationExists = Test-Path -LiteralPath $destinationPath -PathType Leaf

    if ($sourceExists -and $destinationExists) {
        throw "Both source and platform-qualified release assets exist: $SourceFile, $DestinationFile"
    }
    if ($sourceExists) {
        Move-Item -LiteralPath $sourcePath -Destination $destinationPath
    }
    if (!(Test-Path -LiteralPath $destinationPath -PathType Leaf) -or
        (Get-Item -LiteralPath $destinationPath).Length -eq 0) {
        throw "Required release package is missing or empty: $SourceFile"
    }
}

$windowsAssets = @($assets.Values) + @(
    @{ sourceFile = 'Setup2.dll.7z'; fullFile = 'Setup2.dll-Windows-x64.7z' }
)
foreach ($asset in $windowsAssets) {
    Move-ReleaseAsset -SourceFile $asset.sourceFile -DestinationFile $asset.fullFile
}
Move-ReleaseAsset -SourceFile 'FuseCP-Installer.zip' -DestinationFile 'FuseCP-Installer-Windows-x64.zip'

$template = @(Get-Content -LiteralPath $TemplatePath -Raw | ConvertFrom-Json -AsHashtable)
$components = @(
    foreach ($code in $assets.Keys) {
        $entries = @($template | Where-Object { $_.code -ceq $code })
        if ($entries.Count -ne 1) {
            throw "Release template must contain exactly one '$code' component."
        }
        $component = $entries[0]
        $null = $component.Remove('id')
        $templateUpdateFile = if ($component.Contains('updateFile')) { [string]$component['updateFile'] } else { $null }
        $null = $component.Remove('updateFile')
        $null = $component.Remove('upgradeFilePath')
        $null = $component.Remove('updateSha256')
        $null = $component.Remove('fullFilePath')
        $component['fullFile'] = $assets[$code].fullFile
        $component['platforms'] = 'windows'
        $component['version'] = $release.Tag
        $component['beta'] = $release.Prerelease

        # Attach the differential update ZIP produced by build.xml (FuseCP-<code>-<version>-Update.zip)
        # when present; releases without it keep the legacy full-package-only manifest shape.
        if (![string]::IsNullOrWhiteSpace($templateUpdateFile)) {
            $updateCandidates = @(Get-ChildItem -LiteralPath $AssetDirectory -Filter ('FuseCP-' + $code + '-*-Update.zip') -File |
                Where-Object { $_.Name -ine $templateUpdateFile })
            if ($updateCandidates.Count -gt 1) {
                throw "Multiple differential update packages found for '$code': $($updateCandidates.Name -join ', ')"
            }
            if ($updateCandidates.Count -eq 1) {
                if ($templateUpdateFile -notmatch '\A[A-Za-z0-9._-]+\z') {
                    throw "Differential update package name is unsafe: $templateUpdateFile"
                }
                Move-Item -LiteralPath $updateCandidates[0].FullName -Destination (Join-Path $AssetDirectory $templateUpdateFile)
                $component['updateFile'] = $templateUpdateFile
            }
        }
        $component
    }
    [ordered]@{
        code = 'setup2'
        platforms = 'windows'
        fullFile = 'Setup2.dll-Windows-x64.7z'
        version = $release.Tag
        beta = $release.Prerelease
    }
)

if (![string]::IsNullOrWhiteSpace($LinuxManifestPath)) {
    $linuxComponents = @(Get-Content -LiteralPath $LinuxManifestPath -Raw | ConvertFrom-Json -AsHashtable)
    if ($linuxComponents.Count -eq 0) {
        throw 'The Linux release manifest has no components.'
    }
    foreach ($component in $linuxComponents) {
        if ($null -eq $component -or [string]::IsNullOrWhiteSpace($component['code']) -or
            [string]$component['platforms'] -cne 'unix') {
            throw 'Linux release components must have a code and platforms=unix.'
        }
        $null = $component.Remove('id')
        $null = $component.Remove('updateFile')
        $null = $component.Remove('upgradeFilePath')
        $null = $component.Remove('updateSha256')
        $null = $component.Remove('fullFilePath')
        $component['version'] = $release.Tag
        $component['beta'] = $release.Prerelease
    }
    $components += $linuxComponents
}

# Stamp every component with the manifest generation time (ISO-8601 UTC) so mirror-delivered
# releases still expose a publish date; GitHub release metadata remains authoritative when the
# feed can reach it. Components that already carry a date (e.g. from linux-release.json) keep it.
$releasedUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)
foreach ($component in $components) {
    if ([string]::IsNullOrWhiteSpace([string]$component['released'])) {
        $component['released'] = $releasedUtc
    }
}

$componentPlatforms = @{}
$componentFiles = @{}
foreach ($component in $components) {
    $code = [string]$component['code']
    $filename = [string]$component['fullFile']
    if ([string]::IsNullOrWhiteSpace($code) -or
        $filename -notmatch '\A[A-Za-z0-9._-]+\z') {
        throw 'Release components must have a code and a safe package filename.'
    }
    $platformMask = 0
    foreach ($platform in ([string]$component['platforms'] -split ',')) {
        switch ($platform.Trim().ToLowerInvariant()) {
            'windows' { $platformMask = $platformMask -bor 1 }
            'unix' { $platformMask = $platformMask -bor 2 }
            default { throw "Unsupported release platform: $platform" }
        }
    }
    if ($platformMask -eq 0) {
        throw "Release component '$code' has no supported platform."
    }
    $fileKey = $filename.ToLowerInvariant()
    if ($componentFiles.ContainsKey($fileKey)) {
        throw "Release package filename '$filename' is assigned to multiple components."
    }
    $componentFiles[$fileKey] = $true
    $key = $code.ToLowerInvariant()
    if ($componentPlatforms.ContainsKey($key) -and
        ($componentPlatforms[$key] -band $platformMask) -ne 0) {
        throw "Release component '$code' duplicates a platform variant."
    }
    $componentPlatforms[$key] = $componentPlatforms[$key] -bor $platformMask

    $path = Join-Path $AssetDirectory $component.fullFile
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
        throw "Required release package is missing or empty: $path"
    }
    $component['fullSha256'] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()

    if ($component.Contains('updateFile')) {
        $updatePath = Join-Path $AssetDirectory $component.updateFile
        if (!(Test-Path -LiteralPath $updatePath -PathType Leaf) -or (Get-Item -LiteralPath $updatePath).Length -eq 0) {
            throw "Differential update package is missing or empty: $updatePath"
        }
        $component['updateSha256'] = (Get-FileHash -LiteralPath $updatePath -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

$installer = Join-Path $AssetDirectory 'FuseCP-Installer-Windows-x64.zip'
if (!(Test-Path -LiteralPath $installer -PathType Leaf) -or (Get-Item -LiteralPath $installer).Length -eq 0) {
    throw "Required installer package is missing or empty: $installer"
}

$installerSetup = Join-Path $AssetDirectory 'FuseCP-Installer-Setup-Windows-x64.exe'
$installerSetupPresent = (Test-Path -LiteralPath $installerSetup -PathType Leaf) -and
    (Get-Item -LiteralPath $installerSetup).Length -ne 0
if (!$installerSetupPresent -and !$SkipInstallerSetupCheck) {
    throw "Required installer setup package is missing or empty: $installerSetup"
}

$manifest = Join-Path $AssetDirectory 'release.json'
ConvertTo-Json -InputObject $components -Depth 10 | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
$files = @($components | ForEach-Object { $_.fullFile }) +
    @($components | Where-Object { $_.Contains('updateFile') } | ForEach-Object { $_.updateFile }) +
    @('FuseCP-Installer-Windows-x64.zip', 'FuseCP-Installer-Setup-Windows-x64.exe', 'release.json')
if (!$installerSetupPresent) {
    $files = @($files | Where-Object { $_ -ine 'FuseCP-Installer-Setup-Windows-x64.exe' })
}
$checksums = foreach ($file in $files) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $AssetDirectory $file) -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $file"
}
$checksums | Set-Content -LiteralPath (Join-Path $AssetDirectory 'SHA256SUMS') -Encoding utf8NoBOM
Write-Output $manifest
