param(
    [Parameter(Mandatory)]
    [string] $Version,
    [Parameter(Mandatory)]
    [string] $AssetDirectory,
    [Parameter(Mandatory)]
    [string] $TemplatePath,
    [string] $LinuxManifestPath
)

$ErrorActionPreference = 'Stop'
$release = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1') -Version $Version
$assets = [ordered]@{
    'standalone' = 'FuseCP-StandaloneServerSetup.7z'
    'portal' = 'FuseCP-Portal.7z'
    'portal-embedded' = 'FuseCP-Portal-Embedded.7z'
    'enterprise server' = 'FuseCP-EnterpriseServer.7z'
    'server' = 'FuseCP-Server.7z'
}

$template = @(Get-Content -LiteralPath $TemplatePath -Raw | ConvertFrom-Json -AsHashtable)
$components = @(
    foreach ($code in $assets.Keys) {
        $entries = @($template | Where-Object { $_.code -ceq $code })
        if ($entries.Count -ne 1) {
            throw "Release template must contain exactly one '$code' component."
        }
        $component = $entries[0]
        $null = $component.Remove('id')
        $null = $component.Remove('updateFile')
        $null = $component.Remove('upgradeFilePath')
        $null = $component.Remove('updateSha256')
        $null = $component.Remove('fullFilePath')
        $component['fullFile'] = $assets[$code]
        $component['platforms'] = 'windows'
        $component['version'] = $release.Tag
        $component['beta'] = $release.Prerelease
        $component
    }
    [ordered]@{
        code = 'setup2'
        platforms = 'windows'
        fullFile = 'Setup2.dll.7z'
        version = $release.Tag
        beta = $release.Prerelease
    }
)

if (![string]::IsNullOrWhiteSpace($LinuxManifestPath)) {
    if (!$release.Prerelease) {
        throw 'Experimental Linux components may only be added to prerelease manifests.'
    }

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
}

$installer = Join-Path $AssetDirectory 'FuseCP-Installer.zip'
if (!(Test-Path -LiteralPath $installer -PathType Leaf) -or (Get-Item -LiteralPath $installer).Length -eq 0) {
    throw "Required installer package is missing or empty: $installer"
}

$manifest = Join-Path $AssetDirectory 'release.json'
ConvertTo-Json -InputObject $components -Depth 10 | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
$files = @($components | ForEach-Object { $_.fullFile }) + @('FuseCP-Installer.zip', 'release.json')
$checksums = foreach ($file in $files) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $AssetDirectory $file) -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $file"
}
$checksums | Set-Content -LiteralPath (Join-Path $AssetDirectory 'SHA256SUMS') -Encoding utf8NoBOM
Write-Output $manifest
