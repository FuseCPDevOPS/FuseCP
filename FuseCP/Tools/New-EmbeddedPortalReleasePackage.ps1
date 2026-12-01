param(
    [Parameter(Mandatory)]
    [string] $AssetDirectory
)

$ErrorActionPreference = 'Stop'
$assets = (Resolve-Path -LiteralPath $AssetDirectory).Path
$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$sevenZip = Join-Path $repositoryRoot 'tools\7-Zip\7z.exe'
if (!(Test-Path -LiteralPath $sevenZip -PathType Leaf)) {
    throw "7-Zip was not found: $sevenZip"
}

$portalArchive = Join-Path $assets 'FuseCP-Portal.7z'
$enterpriseArchive = Join-Path $assets 'FuseCP-EnterpriseServer.7z'
$setupArchive = Join-Path $assets 'Setup2.dll.7z'
foreach ($archive in @($portalArchive, $enterpriseArchive, $setupArchive)) {
    if (!(Test-Path -LiteralPath $archive -PathType Leaf) -or (Get-Item -LiteralPath $archive).Length -eq 0) {
        throw "Required source release package is missing or empty: $archive"
    }
}

$output = Join-Path $assets 'FuseCP-Portal-Embedded.7z'
$staging = Join-Path ([System.IO.Path]::GetTempPath()) ('fusecp-embedded-release-' + [guid]::NewGuid().ToString('N'))
$portalRoot = Join-Path $staging 'Portal'
$embeddedRoot = Join-Path $portalRoot 'EmbeddedEnterprise'
$setupRoot = Join-Path $portalRoot 'Setup'

function Invoke-7Zip([string[]] $Arguments, [string] $Operation) {
    & $sevenZip @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Operation failed (7-Zip exit $LASTEXITCODE)."
    }
}

function Assert-IisHost([string] $ConfigPath, [string] $AssemblyPath) {
    [xml] $config = Get-Content -LiteralPath $ConfigPath -Raw
    $sections = @($config.configuration.'system.webServer') + @(
        $config.configuration.location | Where-Object { $_.path -eq '.' -or $_.path -eq '' } |
            ForEach-Object { $_.'system.webServer' }
    )
    foreach ($section in $sections) {
        if ($null -eq $section -or $null -eq $section.aspNetCore) { continue }
        $handler = @($section.handlers.add | Where-Object { $_.modules -ieq 'AspNetCoreModuleV2' })
        $hostConfig = $section.aspNetCore
        $process = [System.IO.Path]::GetFileName([string] $hostConfig.processPath)
        if ($handler.Count -eq 0 -or $process -inotmatch '^dotnet(\.exe)?$') { continue }
        $argument = [regex]::Match([string] $hostConfig.arguments, '^\s*(?:"(?<path>[^"]+)"|(?<path>\S+))(?:\s|$)')
        if (!$argument.Success) { continue }
        $target = [System.IO.Path]::GetFullPath($argument.Groups['path'].Value, (Split-Path -Parent $ConfigPath))
        if ($target -ieq [System.IO.Path]::GetFullPath($AssemblyPath)) { return }
    }
    throw "IIS host configuration does not point to the expected assembly: $ConfigPath"
}

New-Item -ItemType Directory -Path $staging | Out-Null
try {
    New-Item -ItemType Directory -Path $portalRoot, $embeddedRoot, $setupRoot -Force | Out-Null
    Invoke-7Zip -Arguments @('x', '-bd', '-y', "-o$portalRoot", $portalArchive) -Operation 'Portal package extraction'
    Invoke-7Zip -Arguments @('x', '-bd', '-y', "-o$embeddedRoot", $enterpriseArchive) -Operation 'Enterprise package extraction'
    Invoke-7Zip -Arguments @('x', '-bd', '-y', "-o$setupRoot", $setupArchive, 'Setup2.dll') -Operation 'Setup assembly extraction'

    $requiredFiles = @(
        'bin\FuseCP.WebPortal.dll',
        'bin\FuseCP.WebPortal.runtimeconfig.json',
        'Web.config',
        'appsettings.json',
        'EmbeddedEnterprise\bin\FuseCP.EnterpriseServer.dll',
        'EmbeddedEnterprise\bin\FuseCP.EnterpriseServer.runtimeconfig.json',
        'EmbeddedEnterprise\bin\Web.config',
        'EmbeddedEnterprise\bin\appsettings.json',
        'EmbeddedEnterprise\Web.config',
        'Setup\Setup2.dll'
    )
    foreach ($relativePath in $requiredFiles) {
        if (!(Test-Path -LiteralPath (Join-Path $portalRoot $relativePath) -PathType Leaf)) {
            throw "Combined Portal package is missing required file: $relativePath"
        }
    }

    foreach ($runtimeConfig in @(
        (Join-Path $portalRoot 'bin\FuseCP.WebPortal.runtimeconfig.json'),
        (Join-Path $embeddedRoot 'bin\FuseCP.EnterpriseServer.runtimeconfig.json')
    )) {
        $runtime = Get-Content -LiteralPath $runtimeConfig -Raw | ConvertFrom-Json
        if ($runtime.runtimeOptions.tfm -ne 'net10.0') {
            throw "Combined Portal package contains a non-.NET 10 host: $runtimeConfig"
        }
    }

    Assert-IisHost -ConfigPath (Join-Path $portalRoot 'Web.config') -AssemblyPath (Join-Path $portalRoot 'bin\FuseCP.WebPortal.dll')
    Assert-IisHost -ConfigPath (Join-Path $embeddedRoot 'bin\Web.config') -AssemblyPath (Join-Path $embeddedRoot 'bin\FuseCP.EnterpriseServer.dll')

    if (Test-Path -LiteralPath $output) {
        Remove-Item -LiteralPath $output -Force
    }
    Invoke-7Zip -Arguments @('a', '-t7z', '-mx=9', '-bd', '-r', $output, (Join-Path $portalRoot '*')) -Operation 'Combined Portal package creation'
    Invoke-7Zip -Arguments @('t', '-bd', $output) -Operation 'Combined Portal package validation'

    $listing = @(& $sevenZip l -slt -ba $output)
    if ($LASTEXITCODE -ne 0) {
        throw "Could not list combined Portal package: $output"
    }
    $entries = @($listing | Where-Object { $_ -like 'Path = *' } |
        ForEach-Object { $_.Substring(7).Replace('/', '\') })
    foreach ($relativePath in $requiredFiles) {
        if ($entries -notcontains $relativePath) {
            throw "Combined Portal archive is missing required entry: $relativePath"
        }
    }

    Write-Output $output
}
catch {
    if (Test-Path -LiteralPath $output) {
        Remove-Item -LiteralPath $output -Force
    }
    throw
}
finally {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
}
