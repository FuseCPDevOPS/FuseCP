param(
    [Parameter(Mandatory)]
    [string] $Version,
    [Parameter(Mandatory)]
    [string] $AssetDirectory,
    [Parameter(Mandatory)]
    [string] $TemplatePath
)

$ErrorActionPreference = 'Stop'
$release = & (Join-Path $PSScriptRoot 'Get-ReleaseVersion.ps1') -Version $Version
$assets = [ordered]@{
    'standalone' = 'FuseCP-StandaloneServerSetup.7z'
    'portal' = 'FuseCP-Portal.7z'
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
        application = 'FuseCP'
        name = 'Setup'
        code = 'setup2'
        platforms = 'windows'
        description = 'Installer setup assembly.'
        fullFile = 'Setup2.dll.7z'
        version = $release.Tag
        beta = $release.Prerelease
    }
)

foreach ($component in $components) {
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
