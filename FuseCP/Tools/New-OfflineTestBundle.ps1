param(
    [string] $DeployFolder,
    [string] $OutputFolder,
    [string] $Version = '2.0.0'
)

$ErrorActionPreference = 'Stop'
$tools = $PSScriptRoot
$repository = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ([string]::IsNullOrWhiteSpace($DeployFolder)) {
    $DeployFolder = Join-Path $repository 'FuseCP\Deploy\Debug'
}
if ([string]::IsNullOrWhiteSpace($OutputFolder)) {
    $OutputFolder = Join-Path $repository 'FuseCP\Build\OfflineBundle'
}
if (!(Test-Path -LiteralPath $DeployFolder -PathType Container)) {
    throw "Deploy folder was not found: $DeployFolder. Run deploy-debug.bat (or deploy-release.bat) first."
}
$DeployFolder = (Resolve-Path -LiteralPath $DeployFolder).Path
$OutputFolder = [System.IO.Path]::GetFullPath($OutputFolder)
if ($OutputFolder -ieq $DeployFolder) {
    throw 'The bundle output folder must differ from the deploy folder; manifest generation renames packages in place.'
}

$release = & (Join-Path $tools 'Get-ReleaseVersion.ps1') -Version $Version

$requiredInputs = @(
    'FuseCP-Portal.7z',
    'FuseCP-Core.7z',
    'FuseCP-Agent.7z',
    'FuseCP-StandaloneServerSetup.7z',
    'Setup2.dll.7z',
    'FuseCP-Installer.zip'
)
$missingInputs = @($requiredInputs | Where-Object {
    $file = Join-Path $DeployFolder $_
    !(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-Item -LiteralPath $file).Length -eq 0
})
if ($missingInputs.Count -gt 0) {
    throw ("Required deploy artifacts are missing or empty: " + ($missingInputs -join ', ') +
        ". Run deploy-debug.bat (or deploy-release.bat) before generating the offline test bundle.")
}

if (Test-Path -LiteralPath $OutputFolder) {
    Remove-Item -LiteralPath $OutputFolder -Recurse -Force
}
New-Item -ItemType Directory -Path $OutputFolder | Out-Null
foreach ($name in $requiredInputs) {
    Copy-Item -LiteralPath (Join-Path $DeployFolder $name) -Destination $OutputFolder
}
$installerSetupSource = Join-Path $DeployFolder 'FuseCP-Installer-Setup-Windows-x64.exe'
$installerSetupStaged = (Test-Path -LiteralPath $installerSetupSource -PathType Leaf) -and
    (Get-Item -LiteralPath $installerSetupSource).Length -ne 0
if ($installerSetupStaged) {
    Copy-Item -LiteralPath $installerSetupSource -Destination $OutputFolder
}

& (Join-Path $tools 'New-EmbeddedPortalReleasePackage.ps1') -AssetDirectory $OutputFolder | Out-Null

$manifestArguments = @{
    Version = $Version
    AssetDirectory = $OutputFolder
    TemplatePath = (Join-Path $repository 'FuseCP.Installer\Sources\Release.json')
}
if (!$installerSetupStaged) {
    $manifestArguments.SkipInstallerSetupCheck = $true
}
$manifestPath = & (Join-Path $tools 'New-ReleaseManifest.ps1') @manifestArguments

$manifest = @(Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json)
foreach ($component in $manifest) {
    $package = Join-Path $OutputFolder $component.fullFile
    if (!(Test-Path -LiteralPath $package -PathType Leaf)) {
        throw "The generated manifest references a package that is not in the bundle: $($component.fullFile)"
    }
}

Expand-Archive -LiteralPath (Join-Path $OutputFolder 'FuseCP-Installer-Windows-x64.zip') `
    -DestinationPath $OutputFolder -Force
if (!(Test-Path -LiteralPath (Join-Path $OutputFolder 'FuseCP.Installer.exe') -PathType Leaf)) {
    throw 'The installer archive did not extract FuseCP.Installer.exe next to release.json.'
}

$commit = 'unknown'
$previousPreference = $ErrorActionPreference
try {
    $ErrorActionPreference = 'Continue'
    $gitOutput = & git -C $repository rev-parse HEAD
    if ($LASTEXITCODE -eq 0 -and ![string]::IsNullOrWhiteSpace("$gitOutput")) {
        $commit = "$gitOutput".Trim()
    }
}
finally {
    $ErrorActionPreference = $previousPreference
}

$marker = @"
LOCAL TEST BUNDLE - NOT A PUBLISHED RELEASE
Generated: $((Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture))
Source commit: $commit
Manifest version: $($release.Tag)
Configuration: local build (deploy-debug/deploy-release output), without release attestation.
Use this bundle only to exercise the installer offline mechanism on disposable machines.
Verify published releases through their GitHub artifact attestations and SHA256SUMS instead.
"@
Set-Content -LiteralPath (Join-Path $OutputFolder 'LOCAL-TEST-BUILD.txt') -Value $marker -Encoding utf8NoBOM

Write-Host "Offline test bundle ready: $OutputFolder"
Write-Host ("Components: " + (($manifest | ForEach-Object { $_.code }) -join ', '))
if (!$installerSetupStaged) {
    Write-Host 'Inno Setup EXE was not available in the deploy output; SHA256SUMS omits it.'
}
Write-Host ''
Write-Host 'Copy the whole folder to the target server, install the .NET 10 ASP.NET Core Runtime and .NET Desktop Runtime (x64),'
Write-Host 'then run FuseCP.Installer.exe. Offline mode activates automatically because release.json sits beside the installer;'
Write-Host '-offline=<path> also works when the installer runs from a different folder.'