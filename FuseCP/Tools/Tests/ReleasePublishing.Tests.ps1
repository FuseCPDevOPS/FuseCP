$ErrorActionPreference = 'Stop'
$tools = Split-Path -Parent $PSScriptRoot
$versionScript = Join-Path $tools 'Get-ReleaseVersion.ps1'
$manifestScript = Join-Path $tools 'New-ReleaseManifest.ps1'
$repository = Split-Path -Parent (Split-Path -Parent $tools)
$template = Join-Path $repository 'FuseCP.Installer\Sources\Release.json'

function Assert-True([bool] $condition, [string] $message) {
    if (!$condition) { throw $message }
}

function Assert-Throws([scriptblock] $action) {
    $failed = $false
    try { & $action } catch { $failed = $true }
    if (!$failed) { throw 'Expected an error, but the operation succeeded.' }
}

$stable = & $versionScript -Version 'v2.0.0'
Assert-True ($stable.Tag -ceq 'v2.0.0' -and !$stable.Prerelease -and $stable.FileVersion -ceq '2.0.0.0') 'Stable version was parsed incorrectly.'
$beta = & $versionScript -Version '2.0.0-beta.1'
Assert-True ($beta.Tag -ceq 'v2.0.0-beta.1' -and $beta.Prerelease -and $beta.FileVersion -ceq '2.0.0.0') 'Beta version was parsed incorrectly.'
foreach ($invalid in @('2.0', '01.2.3', '2.0.0-beta.01', '2.0.0+build', '65535.0.0', '2.0.0;bad')) {
    Assert-Throws { & $versionScript -Version $invalid }
}

$directory = Join-Path ([System.IO.Path]::GetTempPath()) ('fusecp-release-test-' + [guid]::NewGuid().ToString('N'))
$packages = @(
    'FuseCP-StandaloneServerSetup.7z',
    'FuseCP-Portal.7z',
    'FuseCP-EnterpriseServer.7z',
    'FuseCP-Server.7z',
    'Setup2.dll.7z',
    'FuseCP-Installer.zip'
)
New-Item -ItemType Directory -Path $directory | Out-Null
try {
    foreach ($package in $packages) {
        Set-Content -LiteralPath (Join-Path $directory $package) -Value $package -Encoding utf8NoBOM
    }

    $path = & $manifestScript -Version '2.0.0-beta.1' -AssetDirectory $directory -TemplatePath $template
    $manifest = @(Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable)
    Assert-True ($manifest.Count -eq 5) 'Unexpected number of release manifest entries.'
    foreach ($component in $manifest) {
        $actual = (Get-FileHash -LiteralPath (Join-Path $directory $component.fullFile) -Algorithm SHA256).Hash
        Assert-True ($component.fullSha256 -ieq $actual) 'Package checksum did not match.'
        Assert-True ($component.version -ceq 'v2.0.0-beta.1' -and $component.beta) 'Release identity was not preserved.'
        Assert-True ($component.platforms -ceq 'windows') 'Unverified platform was advertised.'
        Assert-True (!$component.Contains('updateFile') -and !$component.Contains('upgradeFilePath')) 'Differential update was advertised.'
    }
    $checksums = @(Get-Content -LiteralPath (Join-Path $directory 'SHA256SUMS'))
    Assert-True ($checksums.Count -eq 7) 'Checksum file does not list every published asset.'
    foreach ($line in $checksums) {
        $parts = $line -split '  ', 2
        $actual = (Get-FileHash -LiteralPath (Join-Path $directory $parts[1]) -Algorithm SHA256).Hash
        Assert-True ($parts[0] -ieq $actual) 'Published checksum did not match.'
    }

    $path = & $manifestScript -Version '2.0.0' -AssetDirectory $directory -TemplatePath $template
    $stableManifest = @(Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable)
    foreach ($component in $stableManifest) {
        Assert-True ($component.version -ceq 'v2.0.0' -and !$component.beta) 'Stable release identity was not preserved.'
    }

    Remove-Item -LiteralPath (Join-Path $directory 'FuseCP-Installer.zip')
    Assert-Throws { & $manifestScript -Version '2.0.0' -AssetDirectory $directory -TemplatePath $template }
    Remove-Item -LiteralPath (Join-Path $directory 'FuseCP-Server.7z')
    Assert-Throws { & $manifestScript -Version '2.0.0' -AssetDirectory $directory -TemplatePath $template }
}
finally {
    foreach ($package in $packages) {
        $file = Join-Path $directory $package
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
    $manifestPath = Join-Path $directory 'release.json'
    if (Test-Path -LiteralPath $manifestPath) { Remove-Item -LiteralPath $manifestPath }
    $checksumsPath = Join-Path $directory 'SHA256SUMS'
    if (Test-Path -LiteralPath $checksumsPath) { Remove-Item -LiteralPath $checksumsPath }
    Remove-Item -LiteralPath $directory
}

Write-Host 'Release publishing tests passed.'
