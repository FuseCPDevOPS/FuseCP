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
$fixtureRoot = Join-Path $directory 'embedded-package-fixture'
$linuxManifestPath = Join-Path $directory 'linux-components.json'
$packages = @(
    'FuseCP-StandaloneServerSetup.7z',
    'FuseCP-Portal.7z',
    'FuseCP-Portal-Embedded.7z',
    'FuseCP-Core.7z',
    'FuseCP-Agent.7z',
    'Setup2.dll.7z',
    'fusecp-agent_2.0.0-beta.1_amd64.deb',
    'fusecp-agent_2.0.0-beta.1_x86_64.rpm',
    'fusecp-core_2.0.0-beta.1_amd64.deb',
    'fusecp-core_2.0.0-beta.1_x86_64.rpm',
    'fusecp-portal_2.0.0-beta.1_amd64.deb',
    'fusecp-portal_2.0.0-beta.1_x86_64.rpm',
    'FuseCP-Installer.zip',
    'FuseCP-Installer-Setup-Windows-x64.exe'
)
$publishedPackages = @(
    'FuseCP-StandaloneServerSetup-Windows-x64.7z',
    'FuseCP-Portal-Windows-x64.7z',
    'FuseCP-Portal-Embedded-Windows-x64.7z',
    'FuseCP-Core-Windows-x64.7z',
    'FuseCP-Agent-Windows-x64.7z',
    'Setup2.dll-Windows-x64.7z',
    'FuseCP-Installer-Windows-x64.zip'
)
New-Item -ItemType Directory -Path $directory | Out-Null
try {
    $workflow = Get-Content -LiteralPath (Join-Path $repository '.github\workflows\publish-release.yaml') -Raw
    $installerWeavers = Get-Content -LiteralPath (Join-Path $repository 'FuseCP.Installer\Sources\FuseCP.UniversalInstaller\FodyWeavers.xml') -Raw
    $linuxBuilder = Get-Content -LiteralPath (Join-Path $repository 'FuseCP.Installer\Sources\LinuxRelease\build-release-assets.sh') -Raw
    $linuxPortalPackageBuilder = Get-Content -LiteralPath (Join-Path $repository 'FuseCP.Installer\Sources\LinuxRelease\build-portal-package.sh') -Raw
    $linuxCorePackageBuilder = Get-Content -LiteralPath (Join-Path $repository 'FuseCP.Installer\Sources\LinuxRelease\build-core-package.sh') -Raw
    $webPortalProject = Get-Content -LiteralPath (Join-Path $repository 'FuseCP\Sources\FuseCP.WebPortal\FuseCP.WebPortal.csproj') -Raw
    $linuxServerBuilder = Get-Content -LiteralPath (Join-Path $repository 'FuseCP.Installer\Sources\LinuxRelease\build-agent-packages.sh') -Raw
    Assert-True ($installerWeavers -match '<PortableCostura[^>]*LoadAtModuleInit="true"') 'Installer embedded dependencies must be resolvable before Main is JIT-compiled.'
    Assert-True ($linuxPortalPackageBuilder.Contains('ErrorOnDuplicatePublishOutputFiles=false')) 'Linux Portal package publish must tolerate the replaced Core Web.config.'
    Assert-True ($linuxPortalPackageBuilder.Contains('BuildProjectReferences=false')) 'Linux Portal modules must reuse the already-published Portal build.'
    Assert-True (!$linuxPortalPackageBuilder.Contains('bin/wwwroot')) 'Linux Portal package publish must not stage build outputs into the repository; stale files under bin are picked up by the Portal content globs and break later publishes.'
    Assert-True ($webPortalProject.Contains('<Content Remove="bin\**\*.*"')) 'Portal publish content must exclude bin so stale build outputs cannot leak into publish output.'
    Assert-True ($webPortalProject.Contains('<Content Remove="obj\**\*.*"')) 'Portal publish content must exclude obj so stale build outputs cannot leak into publish output.'
    $coreProject = Get-Content -LiteralPath (Join-Path $repository 'FuseCP\Sources\FuseCP.Core\FuseCP.Core.csproj') -Raw
    $agentProject = Get-Content -LiteralPath (Join-Path $repository 'FuseCP\Sources\FuseCP.Agent\FuseCP.Agent.csproj') -Raw
    Assert-True ($coreProject.Contains('<Target Name="RemoveForeignAgentLogoFromPublish" AfterTargets="ComputeFilesToPublish" BeforeTargets="_HandleFileConflictsForPublish">')) 'Core publish must drop the transitively leaked Agent logo before the duplicate-publish-output check; fresh Linux checkouts activate the conditional Agent reference in FuseCP.Agent.Client.csproj.'
    Assert-True ($agentProject -match '(?s)<None Include="wwwroot\\img\\logo\.png">\s*<CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>') 'Agent must keep copying wwwroot/img/logo.png into its output; Pages/Index.cshtml serves it.'
    Assert-True ($linuxServerBuilder.Contains('test-live-certificate.sh')) 'Linux Agent package build must exercise the live-certificate guard.'
    Assert-True ($linuxServerBuilder.Contains('build-packages.sh')) 'Linux Agent package build must produce the Debian and RPM packages.'
    Assert-True ($linuxServerBuilder.Contains('--self-contained true')) 'Linux Agent packages must remain self-contained: they bundle their .NET runtime and therefore declare no system runtime dependencies in the package metadata.'
    Assert-True ($linuxPortalPackageBuilder.Contains('runtime_depends=') -and $linuxPortalPackageBuilder.Contains('aspnetcore-runtime-')) 'Linux Portal packages are framework-dependent and must declare .NET runtime dependencies derived from the published target framework.'
    Assert-True ($linuxCorePackageBuilder.Contains('runtime_depends=') -and $linuxCorePackageBuilder.Contains('aspnetcore-runtime-')) 'Linux Core packages are framework-dependent and must declare .NET runtime dependencies derived from the published target framework.'
    Assert-True ($linuxBuilder.Contains('build-agent-packages.sh') -and
        $linuxBuilder.Contains('build-core-package.sh') -and
        $linuxBuilder.Contains('build-portal-package.sh')) 'Linux release builder must produce the Agent, Core, and Portal packages.'
    Assert-True (!$linuxBuilder.Contains('build-embedded-portal.sh') -and
        !$linuxBuilder.Contains('build-installer-package.sh') -and
        !$linuxBuilder.Contains('Embedded-Portal-Offline')) 'Linux release builder must not reference retired installer or embedded bundle artifacts.'
    foreach ($workflowName in @('deploy-release.yaml', 'test-release.yaml')) {
        $linuxWorkflow = Get-Content -LiteralPath (Join-Path $repository ".github\workflows\$workflowName") -Raw
        Assert-True ($linuxWorkflow.Contains('build-agent-packages.sh')) "$workflowName must build the Linux Agent packages through the shared script."
        Assert-True (!$linuxWorkflow.Contains('BuildLinuxInstallPackages: "true"')) "$workflowName must not build the legacy Linux install packages."
    }
    $deployWorkflow = Get-Content -LiteralPath (Join-Path $repository '.github\workflows\deploy-release.yaml') -Raw
    Assert-True (!$deployWorkflow.Contains('wsl --install')) 'The deploy workflow must not install WSL for legacy Linux packaging.'
    Assert-True ($workflow.Contains('New-EmbeddedPortalReleasePackage.ps1')) 'Release workflow must build the embedded Portal package.'
    Assert-True ($workflow.Contains('name: Build Linux release assets')) 'Release workflow must build Linux release assets.'
    Assert-True ($workflow.Contains('linux-release-assets')) 'Release workflow must transfer Linux assets into the publish job.'
    Assert-True ($workflow.Contains('name: Expose PowerShell Core to MSBuild targets')) 'Linux MSBuild targets must be able to invoke pwsh as powershell.'
    Assert-True ($workflow.Contains('$manifestArguments = @{')) 'Release manifest arguments must use named hashtable splatting.'
    Assert-True ($workflow.Contains('$manifestArguments.LinuxManifestPath = $linuxManifestPath')) 'Prerelease manifest arguments must include the Linux manifest path.'
    Assert-True ($workflow.Contains('New-ReleaseManifest.ps1 @manifestArguments')) 'Release manifest must be generated from its named arguments.'
    Assert-True ($workflow.Contains('& $sevenZip x -y')) 'Installer startup checks must extract the complete archive with its dependency paths.'
    Assert-True (!$workflow.Contains("if: `${{ contains(inputs.version, '-') }}")) 'Linux assets must be built for stable and prerelease releases alike.'
    Assert-True ($workflow.Contains("needs.linux-assets.result == 'skipped'")) 'Stable releases must proceed when the Linux prerelease job is skipped.'
    Assert-True ($workflow.Contains('would overwrite an existing Windows package')) 'Linux asset copying must not overwrite Windows packages.'
    Assert-True ($workflow -match '(?m)^permissions:\r?\n  contents: write\r?\n  id-token: write\r?\n  attestations: write\r?\n  artifact-metadata: write\r?$') 'Release workflow must grant only the permissions needed to publish and attest release assets.'
    Assert-True ($workflow.Contains('uses: actions/attest@v4')) 'Release workflow must generate signed artifact attestations.'
    Assert-True ($workflow.Contains('subject-path: ${{ steps.release_assets.outputs.attestation_subjects }}')) 'Release workflow must attest the exact published asset list.'
    Assert-True ($workflow.Contains('FuseCP/Deploy/Release/$($_.fullFile)')) 'The attested subject list must include every package named by the release manifest.'
    Assert-True ($workflow.Contains('FuseCP/Deploy/Release/FuseCP-Installer-Windows-x64.zip')) 'The attested subject list must include the installer archive.'
    Assert-True ($workflow.Contains('FuseCP/Deploy/Release/FuseCP-Installer-Setup-Windows-x64.exe')) 'The attested subject list must include the Inno Setup installer.'
    Assert-True ($workflow.Contains('FuseCP/Deploy/Release/SHA256SUMS')) 'The attested subject list must include SHA256SUMS.'
    Assert-True ($workflow.Contains('FuseCP/Deploy/Release/release.json')) 'The attested subject list must include release.json.'
    Assert-True ($workflow.Contains('https://github.com/$env:GITHUB_REPOSITORY/releases/download/$tag')) 'Release notes must derive download links from the repository running the workflow.'
    Assert-True ($workflow.Contains('[Windows installer ZIP]($releaseBaseUrl/FuseCP-Installer-Windows-x64.zip)')) 'Release notes must prominently link to the upstream installer download.'
    Assert-True ($workflow.Contains('[Windows installer (Inno Setup)]($releaseBaseUrl/FuseCP-Installer-Setup-Windows-x64.exe)')) 'Release notes must link to the Inno Setup installer download.'
    Assert-True ($workflow.Contains("Code = 'agent-deb'")) 'Prerelease notes must select the Debian package from the release manifest.'
    Assert-True ($workflow.Contains("Code = 'agent-rpm'")) 'Prerelease notes must select the RPM package from the release manifest.'
    foreach ($packageCode in @('core-deb', 'core-rpm', 'portal-deb', 'portal-rpm')) {
        Assert-True ($workflow.Contains("Code = '$packageCode'")) "Prerelease notes must select the $packageCode package from the release manifest."
    }
    Assert-True ($workflow.Contains('Linux Agent for Debian/Ubuntu (.deb, amd64)')) 'Prerelease notes must label the Debian package for its target distributions and architecture.'
    Assert-True ($workflow.Contains('Linux Agent for RPM-based systems (.rpm, x86_64)')) 'Prerelease notes must label the RPM package for its target architecture.'
    foreach ($packageLabel in @(
        'Linux Core for Debian/Ubuntu (.deb, amd64)',
        'Linux Core for RPM-based systems (.rpm, x86_64)',
        'Linux Portal for Debian/Ubuntu (.deb, amd64)',
        'Linux Portal for RPM-based systems (.rpm, x86_64)'
    )) {
        Assert-True ($workflow.Contains($packageLabel)) "Prerelease notes must label the $packageLabel download."
    }
    $downloadBlockMatch = [regex]::Match($workflow, '(?ms)^ {10}\$downloadLinks = @\(.*?^ {10}\$downloadSection = [^\r\n]*')
    Assert-True $downloadBlockMatch.Success 'Could not find release note download-link generation.'
    $downloadBlock = $downloadBlockMatch.Value -replace '(?m)^ {10}', ''
    $tag = 'v2.0.0-beta.10'
    $releaseBaseUrl = "https://github.com/FuseCP/FuseCP/releases/download/$tag"
    $manifest = @(
        @{ code = 'core-deb'; fullFile = 'fusecp-core_2.0.0-beta.10_amd64.deb' },
        @{ code = 'core-rpm'; fullFile = 'fusecp-core_2.0.0-beta.10_x86_64.rpm' },
        @{ code = 'portal-deb'; fullFile = 'fusecp-portal_2.0.0-beta.10_amd64.deb' },
        @{ code = 'portal-rpm'; fullFile = 'fusecp-portal_2.0.0-beta.10_x86_64.rpm' },
        @{ code = 'agent-deb'; fullFile = 'fusecp-agent_2.0.0-beta.10_amd64.deb' },
        @{ code = 'agent-rpm'; fullFile = 'fusecp-agent_2.0.0-beta.10_x86_64.rpm' }
    )
    Invoke-Expression $downloadBlock
    Assert-True ($downloadSection.Contains('https://github.com/FuseCP/FuseCP/releases/download/v2.0.0-beta.10/FuseCP-Installer-Windows-x64.zip')) 'Installer quick link is incorrect.'
    Assert-True ($downloadSection.Contains('https://github.com/FuseCP/FuseCP/releases/download/v2.0.0-beta.10/FuseCP-Installer-Setup-Windows-x64.exe')) 'Inno Setup quick link is incorrect.'
    foreach ($filename in @(
        'fusecp-core_2.0.0-beta.10_amd64.deb',
        'fusecp-core_2.0.0-beta.10_x86_64.rpm',
        'fusecp-portal_2.0.0-beta.10_amd64.deb',
        'fusecp-portal_2.0.0-beta.10_x86_64.rpm'
    )) {
        Assert-True ($downloadSection.Contains("https://github.com/FuseCP/FuseCP/releases/download/v2.0.0-beta.10/$filename")) "Quick link did not use the upstream release and manifest filename: $filename"
    }
    Assert-True ($downloadSection.Contains('https://github.com/FuseCP/FuseCP/releases/download/v2.0.0-beta.10/fusecp-agent_2.0.0-beta.10_amd64.deb')) 'Debian quick link did not use the upstream release and manifest filename.'
    Assert-True ($downloadSection.Contains('https://github.com/FuseCP/FuseCP/releases/download/v2.0.0-beta.10/fusecp-agent_2.0.0-beta.10_x86_64.rpm')) 'RPM quick link did not use the upstream release and manifest filename.'
    $manifest = @()
    Assert-Throws { Invoke-Expression $downloadBlock }
    foreach ($filename in @(
        'FuseCP-Portal-Embedded-Windows-x64.7z'
    )) {
        Assert-True ($workflow.Contains($filename)) "Release workflow must use the qualified asset name $filename."
    }
    Assert-True ($workflow.Contains('--repo $env:GITHUB_REPOSITORY')) 'Release workflow must verify attestations in the repository running the workflow.'
    Assert-True ($workflow.Contains('--signer-workflow "$($env:GITHUB_REPOSITORY)/.github/workflows/publish-release.yaml"')) 'Release workflow must verify attestations against its exact signer workflow.'
    Assert-True ($workflow.Contains('--source-digest $env:GITHUB_SHA')) 'Release workflow must verify attestations against the checked-out source commit.'
    $attestIndex = $workflow.IndexOf('name: Attest published release assets')
    $verifyIndex = $workflow.IndexOf('name: Verify release artifact attestations')
    $publishIndex = $workflow.IndexOf('name: Publish completed release')
    Assert-True ($attestIndex -ge 0 -and $attestIndex -lt $verifyIndex -and $verifyIndex -lt $publishIndex) 'Release assets must be attested and verified before publishing.'
    foreach ($setting in @('BuildLegacyPackaging')) {
        Assert-True ($workflow -match "(?m)^ {6}${setting}: `"false`"\r?$") "Release workflow must disable $setting."
    }
    Assert-True ($workflow -match '(?m)^ {6}PublishReleaseAssetsOnly: "true"\r?$') 'Release workflow must skip unpublished archives.'

    $childScript = Join-Path $directory 'progress-child.ps1'
    @'
param([int] $Result)
Write-Output 'fixture build stage'
Start-Sleep -Seconds 3
[Console]::Error.WriteLine('fixture stderr')
exit $Result
'@ | Set-Content -LiteralPath $childScript -Encoding utf8NoBOM
    $progressScript = Join-Path $tools 'Invoke-ReleaseBuild.ps1'
    $pwsh = (Get-Process -Id $PID).Path
    $stdoutLog = Join-Path $directory 'progress.stdout.log'
    $stderrLog = Join-Path $directory 'progress.stderr.log'
    $progress = @(& $progressScript -FilePath $pwsh -ArgumentList @('-NoProfile', '-File', "`"$childScript`"", '-Result', '0') `
        -WorkingDirectory $directory -OutputLog $stdoutLog -ErrorLog $stderrLog -ProgressIntervalSeconds 1 6>&1)
    Assert-True (($progress | Out-String) -match 'Release build running .*fixture build stage') 'Build progress did not show live output.'
    Assert-True ((Get-Content -LiteralPath $stdoutLog -Raw) -match 'fixture build stage') 'Build stdout was not saved.'
    Assert-True ((Get-Content -LiteralPath $stderrLog -Raw) -match 'fixture stderr') 'Build stderr was not saved.'
    $failedBuildReported = $false
    try {
        & $progressScript -FilePath $pwsh -ArgumentList @('-NoProfile', '-File', "`"$childScript`"", '-Result', '7') `
            -WorkingDirectory $directory -OutputLog $stdoutLog -ErrorLog $stderrLog -ProgressIntervalSeconds 1 6>&1 | Out-Null
    }
    catch {
        $failedBuildReported = $_.Exception.Message -like '*Release build failed (exit 7).*'
    }
    Assert-True $failedBuildReported 'A failed build must report its exit code.'

    [xml] $build = Get-Content -LiteralPath (Join-Path $repository 'FuseCP\build.xml') -Raw
    $ns = [System.Xml.XmlNamespaceManager]::new($build.NameTable)
    $ns.AddNamespace('m', 'http://schemas.microsoft.com/developer/msbuild/2003')
    $installerTools = $build.SelectSingleNode("//m:Target[@Name='CreateSetupBuild']/m:ItemGroup/m:InstallerContent", $ns)
    $installerToolsCopy = $build.SelectSingleNode("//m:Target[@Name='CreateSetupBuild']/m:Copy[@SourceFiles='@(InstallerContent)']", $ns)
    Assert-True ($null -ne $installerTools -and $installerTools.GetAttribute('Include') -ceq '$(InstallerProjectBin)\Tools\**\*.*') 'Installer package content must include the complete Tools directory.'
    Assert-True ($null -ne $installerToolsCopy -and $installerToolsCopy.GetAttribute('DestinationFolder') -ceq '$(InstallerBuild)\Tools\%(RecursiveDir)') 'Installer build must preserve Tools paths when staging package content.'
    $installerToolsSource = Join-Path $directory 'installer-tools-source'
    $installerToolsOutput = Join-Path $directory 'installer-tools-output'
    New-Item -ItemType Directory -Path (Join-Path $installerToolsSource 'Tools\PortalAcme') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $installerToolsSource 'Tools\Install-ServerCertificateSigner.ps1') -Value 'fixture' -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $installerToolsSource 'Tools\PortalAcme\Update-PortalAcmeBinding.ps1') -Value 'fixture' -Encoding utf8NoBOM
    $installerToolsProject = Join-Path $directory 'installer-tools-copy.proj'
    $namespace = ' xmlns="http://schemas.microsoft.com/developer/msbuild/2003"'
    $installerToolsProjectXml = '<Project' + $namespace + '><ItemGroup>' +
        $installerTools.OuterXml.Replace($namespace, '') + '</ItemGroup><Target Name="Stage">' +
        $installerToolsCopy.OuterXml.Replace($namespace, '') + '</Target></Project>'
    Set-Content -LiteralPath $installerToolsProject -Value $installerToolsProjectXml -Encoding utf8NoBOM
    & dotnet msbuild $installerToolsProject '-nologo' '-v:quiet' '-t:Stage' `
        "-p:InstallerProjectBin=$installerToolsSource" "-p:InstallerBuild=$installerToolsOutput" `
        '-p:BuildInstallerSolution=true'
    Assert-True ($LASTEXITCODE -eq 0 -and
        (Test-Path -LiteralPath (Join-Path $installerToolsOutput 'Tools\Install-ServerCertificateSigner.ps1')) -and
        (Test-Path -LiteralPath (Join-Path $installerToolsOutput 'Tools\PortalAcme\Update-PortalAcmeBinding.ps1'))) 'Installer Tools files were not staged with their relative paths.'
    [xml] $serverProject = Get-Content -LiteralPath (Join-Path $repository 'FuseCP\Sources\FuseCP.Agent\FuseCP.Agent.csproj') -Raw
    $targetNames = @('BuildAndCopyModernOsProviders', 'PruneEmptyRuntimeOutputDirectories')
    $targetFixtures = foreach ($name in $targetNames) {
        $target = $serverProject.SelectSingleNode("//Target[@Name='$name']").Clone()
        $target.RemoveAttribute('AfterTargets')
        while ($target.HasChildNodes) { $null = $target.RemoveChild($target.FirstChild) }
        $message = $serverProject.CreateElement('Message')
        $message.SetAttribute('Text', "RAN_$name")
        $message.SetAttribute('Importance', 'high')
        $null = $target.AppendChild($message)
        $target.OuterXml
    }
    $targetProject = Join-Path $directory 'server-platform-targets.proj'
    Set-Content -LiteralPath $targetProject -Encoding utf8NoBOM -Value (
        '<Project>' + ($targetFixtures -join '') + '</Project>')
    foreach ($case in @(
        @{ Os = 'Windows_NT'; Rid = ''; Expected = $true },
        @{ Os = 'Windows_NT'; Rid = 'win-x64'; Expected = $true },
        @{ Os = 'Windows_NT'; Rid = 'linux-x64'; Expected = $false },
        @{ Os = 'Windows_NT'; Rid = 'linux-musl-x64'; Expected = $false },
        @{ Os = 'Unix'; Rid = 'linux-x64'; Expected = $false }
    )) {
        $output = @(& dotnet msbuild $targetProject '-nologo' '-v:normal' `
            '-t:BuildAndCopyModernOsProviders;PruneEmptyRuntimeOutputDirectories' `
            '-p:TargetFramework=net10.0' "-p:OS=$($case.Os)" "-p:RuntimeIdentifier=$($case.Rid)")
        Assert-True ($LASTEXITCODE -eq 0) "Server platform target evaluation failed: $output"
        foreach ($name in $targetNames) {
            $ran = @($output | Where-Object { $_.Trim() -ceq "RAN_$name" }).Count -eq 1
            Assert-True ($ran -eq $case.Expected) "Unexpected $name execution for $($case.Os) / $($case.Rid)."
        }
    }
    $archiveDefault = $build.SelectSingleNode('//m:PublishReleaseAssetsOnly', $ns)
    $archiveTargets = foreach ($name in @('ZipWebDavPortal', 'ZipUpdates')) {
        $target = $build.SelectSingleNode("//m:Target[@Name='$name']", $ns).Clone()
        $target.RemoveAttribute('DependsOnTargets')
        foreach ($exec in $target.SelectNodes('m:Exec', $ns)) {
            $exec.SetAttribute('Command', 'echo ARCHIVE_CREATED')
        }
        $target.OuterXml.Replace(' xmlns="http://schemas.microsoft.com/developer/msbuild/2003"', '')
    }
    $archiveProject = Join-Path $directory 'archive-targets.proj'
    $archiveXml = '<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><PropertyGroup>' +
        $archiveDefault.OuterXml.Replace(' xmlns="http://schemas.microsoft.com/developer/msbuild/2003"', '') +
        '</PropertyGroup>' + ($archiveTargets -join '') + '</Project>'
    Set-Content -LiteralPath $archiveProject -Value $archiveXml -Encoding utf8NoBOM
    $previousArchiveMode = $env:PublishReleaseAssetsOnly
    try {
        foreach ($releaseOnly in @('false', 'true')) {
            $env:PublishReleaseAssetsOnly = if ($releaseOnly -eq 'true') { 'true' } else { '' }
            $archiveOutput = @(& dotnet msbuild $archiveProject '-nologo' '-v:normal' '-t:ZipWebDavPortal;ZipUpdates')
            Assert-True ($LASTEXITCODE -eq 0) "Archive target test failed: $archiveOutput"
            $created = @($archiveOutput | Where-Object { $_.Trim() -ceq 'ARCHIVE_CREATED' }).Count
            $expected = if ($releaseOnly -eq 'true') { 0 } else { 6 }
            Assert-True ($created -eq $expected) "Unexpected archive count in $releaseOnly mode: $created."
        }
    }
    finally {
        $env:PublishReleaseAssetsOnly = $previousArchiveMode
    }
    Assert-True ($null -eq $build.SelectSingleNode('//m:BuildLocalizationToolkitMsi', $ns)) 'build.xml must not define BuildLocalizationToolkitMsi (WiX packaging was removed).'
    Assert-True ($null -eq $build.SelectSingleNode("//m:Target[@Name='CreateLocalizationToolkitBuild']/m:MSBuild[contains(@Projects, 'LocalizationToolkit.Wix')]", $ns)) 'build.xml must not reference the removed WiX localization toolkit packaging.'
    Assert-True ($null -eq $build.SelectSingleNode("//m:Target[@Name='WiXCreateRedistFileListBuild']", $ns)) 'build.xml must not re-add the WiX redist file list target.'

    $pattern = '(?m)^ {6}- name: Validate release version\r?\n(?:[^\r\n]*\r?\n)*? {8}run: \|\r?\n(?<body>(?: {10}[^\r\n]*\r?\n)+)'
    $match = [regex]::Match($workflow, $pattern)
    Assert-True $match.Success 'Could not find the release version validation step.'
    $body = ($match.Groups['body'].Value -split '\r?\n' | Where-Object { $_ -ne '' } |
        ForEach-Object { $_.Substring(10) }) -join "`n"
    $mockGit = @'
$ErrorActionPreference = 'Stop'
function git {
    switch ($env:FUSECP_TEST_TAG_STATE) {
        'missing' { $global:LASTEXITCODE = if ($args -contains '--exit-code') { 2 } else { 0 } }
        'existing' { $global:LASTEXITCODE = 0; 'abc123 refs/tags/v2.0.0-beta.1' }
        'failure' { $global:LASTEXITCODE = 128 }
    }
}
'@
    $runnerEpilogue = 'if ((Test-Path -LiteralPath variable:\LASTEXITCODE)) { exit $LASTEXITCODE }'
    $runnerScript = $mockGit + "`n" + $body + "`n" + $runnerEpilogue
    foreach ($state in @('missing', 'existing', 'failure')) {
        $runnerOutput = Join-Path $directory "workflow-$state.txt"
        $start = [System.Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
        $start.ArgumentList.Add('-NoProfile')
        $start.ArgumentList.Add('-Command')
        $start.ArgumentList.Add($runnerScript)
        $start.WorkingDirectory = $repository
        $start.UseShellExecute = $false
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.Environment['INPUT_VERSION'] = '2.0.0-beta.1'
        $start.Environment['GITHUB_OUTPUT'] = $runnerOutput
        $start.Environment['FUSECP_TEST_TAG_STATE'] = $state
        $process = [System.Diagnostics.Process]::Start($start)
        $stdout = $process.StandardOutput.ReadToEnd()
        $stderr = $process.StandardError.ReadToEnd()
        $process.WaitForExit()
        if ($state -eq 'missing') {
            Assert-True ($process.ExitCode -eq 0) "Missing-tag validation failed: $stdout $stderr"
            $outputs = Get-Content -LiteralPath $runnerOutput -Raw
            Assert-True ($outputs -match '(?m)^tag=v2\.0\.0-beta\.1\r?$' -and
                $outputs -match '(?m)^prerelease=true\r?$') 'Release step produced incorrect outputs.'
        }
        else {
            $expected = if ($state -eq 'existing') { 'already exists' } else { 'Could not check the remote tag' }
            Assert-True ($process.ExitCode -ne 0 -and $stderr.Contains($expected)) "Validation did not report $state tag state."
        }
        $process.Dispose()
    }

    $portalSource = Join-Path $fixtureRoot 'PortalSource'
    $portalFixture = Join-Path $fixtureRoot 'Portal'
    $coreFixture = Join-Path $fixtureRoot 'Enterprise'
    $setupFixture = Join-Path $fixtureRoot 'Setup'
    foreach ($path in @(
        (Join-Path $portalSource 'bin'),
        (Join-Path $coreFixture 'bin'),
        $setupFixture
    )) {
        New-Item -ItemType Directory -Path $path -Force | Out-Null
    }
    Set-Content -LiteralPath (Join-Path $portalSource 'bin\FuseCP.WebPortal.dll') -Value 'portal' -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $portalSource 'bin\FuseCP.WebPortal.runtimeconfig.json') -Value '{"runtimeOptions":{"tfm":"net10.0"}}' -Encoding utf8NoBOM
    Copy-Item -LiteralPath (Join-Path $repository 'FuseCP\Sources\FuseCP.WebPortal\Core.Web.config') -Destination (Join-Path $portalSource 'bin\Web.config')
    Copy-Item -LiteralPath (Join-Path $repository 'FuseCP\Sources\FuseCP.WebPortal\Global.asax') -Destination $portalSource
    Set-Content -LiteralPath (Join-Path $portalSource 'appsettings.json') -Value '{}' -Encoding utf8NoBOM
    $portalTarget = $build.SelectSingleNode("//m:Target[@Name='CreatePortalBuild']", $ns).Clone()
    $portalTarget.RemoveAttribute('DependsOnTargets')
    $portalProject = Join-Path $directory 'portal-target.proj'
    $portalProjectXml = '<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">' +
        $portalTarget.OuterXml.Replace(' xmlns="http://schemas.microsoft.com/developer/msbuild/2003"', '') + '</Project>'
    Set-Content -LiteralPath $portalProject -Value $portalProjectXml -Encoding utf8NoBOM
    & dotnet msbuild $portalProject -t:CreatePortalBuild "-p:PortalSrc=$portalSource" "-p:PortalBuild=$portalFixture" -p:UseAspNetPrecompile=false -v:quiet
    Assert-True ($LASTEXITCODE -eq 0) 'Portal build target failed.'
    [xml] $portalConfig = Get-Content -LiteralPath (Join-Path $portalFixture 'Web.config') -Raw
    $portalHost = $portalConfig.configuration.location.'system.webServer'.aspNetCore
    Assert-True ($portalHost.arguments -ceq '.\bin\FuseCP.WebPortal.dll') 'Portal build must point IIS at the bin assembly.'
    Assert-True ($portalHost.stdoutLogFile -ceq '.\App_Data\logs\stdout') 'Portal build must use the root-relative stdout path.'
    $web = $portalConfig.configuration.'system.web'
    Assert-True ($web.authentication.mode -ceq 'Forms' -and $web.authentication.forms.name -ceq '.FuseCPPORTALAUTHASPX') 'Portal build must enable Forms authentication with the existing cookie name.'
    Assert-True ($web.siteMap.defaultProvider -ceq 'FuseCPSiteMapProvider' -and @($web.siteMap.providers.add | Where-Object { $_.name -ceq 'FuseCPSiteMapProvider' -and $_.type -ceq 'FuseCP.WebPortal.FuseCPSiteMapProvider, FuseCP.WebPortal' }).Count -eq 1) 'Portal build must configure the custom sitemap provider.'
    Assert-True ((Get-Content -LiteralPath (Join-Path $portalFixture 'Global.asax') -Raw) -match 'Inherits="FuseCP\.WebPortal\.Global"') 'Portal build must preserve the application lifecycle declaration.'
    Set-Content -LiteralPath (Join-Path $coreFixture 'bin\FuseCP.Core.dll') -Value 'enterprise' -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $coreFixture 'bin\FuseCP.Core.runtimeconfig.json') -Value '{"runtimeOptions":{"tfm":"net10.0"}}' -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $coreFixture 'bin\appsettings.json') -Value '{}' -Encoding utf8NoBOM
    Copy-Item -LiteralPath (Join-Path $repository 'FuseCP\Sources\FuseCP.Core\Core.Web.config') -Destination (Join-Path $coreFixture 'bin\Web.config')
    Set-Content -LiteralPath (Join-Path $coreFixture 'Web.config') -Value '<configuration />' -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $setupFixture 'Setup2.dll') -Value 'setup' -Encoding utf8NoBOM

    $sevenZip = Join-Path $repository 'tools\7-Zip\7z.exe'
    foreach ($source in @(
        @{ Root = $portalFixture; Archive = (Join-Path $directory 'FuseCP-Portal.7z') },
        @{ Root = $coreFixture; Archive = (Join-Path $directory 'FuseCP-Core.7z') },
        @{ Root = $setupFixture; Archive = (Join-Path $directory 'Setup2.dll.7z') }
    )) {
        & $sevenZip a -t7z -mx=1 -bd -r $source.Archive (Join-Path $source.Root '*')
        Assert-True ($LASTEXITCODE -eq 0) "Could not create fixture archive $($source.Archive)."
    }

    foreach ($package in $packages | Where-Object {
        $_ -notin @('FuseCP-Portal.7z', 'FuseCP-Core.7z', 'FuseCP-Portal-Embedded.7z', 'Setup2.dll.7z')
    }) {
        Set-Content -LiteralPath (Join-Path $directory $package) -Value $package -Encoding utf8NoBOM
    }

    $enterpriseArchive = Join-Path $directory 'FuseCP-Core.7z'
    $enterpriseBackup = Join-Path $fixtureRoot 'enterprise-backup.7z'
    Copy-Item -LiteralPath $enterpriseArchive -Destination $enterpriseBackup
    & $sevenZip d -bd $enterpriseArchive 'bin\Web.config' | Out-Null
    Assert-True ($LASTEXITCODE -eq 0) 'Could not remove the Enterprise host configuration from the fixture.'
    $missingHostReported = $false
    try {
        & (Join-Path $tools 'New-EmbeddedPortalReleasePackage.ps1') -AssetDirectory $directory | Out-Null
    }
    catch {
        $missingHostReported = $_.Exception.Message -like '*EmbeddedEnterprise\bin\Web.config*'
    }
    Assert-True $missingHostReported 'A missing Enterprise host configuration must block packaging.'
    Copy-Item -LiteralPath $enterpriseBackup -Destination $enterpriseArchive -Force

    $portalArchive = Join-Path $directory 'FuseCP-Portal.7z'
    $portalBackup = Join-Path $fixtureRoot 'portal-backup.7z'
    Copy-Item -LiteralPath $portalArchive -Destination $portalBackup
    Copy-Item -LiteralPath (Join-Path $portalSource 'bin\Web.config') -Destination (Join-Path $portalFixture 'Web.config') -Force
    Push-Location $portalFixture
    try {
        & $sevenZip d -bd $portalArchive 'Web.config' | Out-Null
        Assert-True ($LASTEXITCODE -eq 0) 'Could not remove the Portal host configuration from the fixture.'
        & $sevenZip a -bd $portalArchive 'Web.config' | Out-Null
        Assert-True ($LASTEXITCODE -eq 0) 'Could not change the Portal host configuration in the fixture.'
    }
    finally { Pop-Location }
    $invalidHostReported = $false
    try {
        & (Join-Path $tools 'New-EmbeddedPortalReleasePackage.ps1') -AssetDirectory $directory | Out-Null
    }
    catch {
        $invalidHostReported = $_.Exception.Message -like '*IIS host configuration does not point to the expected assembly*'
    }
    Assert-True $invalidHostReported 'A Portal host pointing outside bin must block packaging.'
    Copy-Item -LiteralPath $portalBackup -Destination $portalArchive -Force

    & (Join-Path $tools 'New-EmbeddedPortalReleasePackage.ps1') -AssetDirectory $directory | Out-Null
    $embeddedListing = @(& $sevenZip l -slt -ba (Join-Path $directory 'FuseCP-Portal-Embedded.7z'))
    Assert-True ($LASTEXITCODE -eq 0) 'Could not list the generated embedded Portal package.'
    $embeddedEntries = @($embeddedListing | Where-Object { $_ -like 'Path = *' } |
        ForEach-Object { $_.Substring(7).Replace('/', '\') })
    foreach ($entry in @(
        'Global.asax',
        'bin\FuseCP.WebPortal.dll',
        'EmbeddedEnterprise\bin\FuseCP.Core.dll',
        'EmbeddedEnterprise\bin\FuseCP.Core.runtimeconfig.json',
        'EmbeddedEnterprise\bin\Web.config',
        'Setup\Setup2.dll'
    )) {
        Assert-True ($embeddedEntries -contains $entry) "Generated embedded Portal package is missing $entry."
    }

    $linuxComponents = @(
        @{ code = 'agent-deb'; name = 'Linux Agent Debian package'; platforms = 'unix'; fullFile = 'fusecp-agent_2.0.0-beta.1_amd64.deb'; assetOnly = $true },
        @{ code = 'agent-rpm'; name = 'Linux Agent RPM package'; platforms = 'unix'; fullFile = 'fusecp-agent_2.0.0-beta.1_x86_64.rpm'; assetOnly = $true },
        @{ code = 'core-deb'; name = 'Linux Core Debian package'; platforms = 'unix'; fullFile = 'fusecp-core_2.0.0-beta.1_amd64.deb'; assetOnly = $true },
        @{ code = 'core-rpm'; name = 'Linux Core RPM package'; platforms = 'unix'; fullFile = 'fusecp-core_2.0.0-beta.1_x86_64.rpm'; assetOnly = $true },
        @{ code = 'portal-deb'; name = 'Linux Portal Debian package'; platforms = 'unix'; fullFile = 'fusecp-portal_2.0.0-beta.1_amd64.deb'; assetOnly = $true },
        @{ code = 'portal-rpm'; name = 'Linux Portal RPM package'; platforms = 'unix'; fullFile = 'fusecp-portal_2.0.0-beta.1_x86_64.rpm'; assetOnly = $true }
    )
    ConvertTo-Json -InputObject $linuxComponents -Depth 10 |
        Set-Content -LiteralPath $linuxManifestPath -Encoding utf8NoBOM
    $manifestArguments = @{
        Version = '2.0.0-beta.1'
        AssetDirectory = $directory
        TemplatePath = $template
        LinuxManifestPath = $linuxManifestPath
    }
    $path = & $manifestScript @manifestArguments
    $manifest = @(Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable)
    Assert-True ($manifest.Count -eq 12) 'Unexpected number of release manifest entries.'
    foreach ($package in $publishedPackages) {
        Assert-True (Test-Path -LiteralPath (Join-Path $directory $package) -PathType Leaf) "Platform-qualified release package is missing: $package"
    }
    $setup = @($manifest | Where-Object { $_.code -ceq 'setup2' })
    $setupPlatforms = @($setup.platforms | Sort-Object -Unique) -join ','
    Assert-True ($setup.Count -eq 1 -and $setupPlatforms -ceq 'windows') 'Expected the Windows setup package.'
    foreach ($setupComponent in $setup) {
        foreach ($field in @('application', 'name', 'description')) {
            Assert-True (!$setupComponent.Contains($field)) "Setup package must not include unused $field metadata."
        }
    }
    foreach ($component in $manifest) {
        Assert-True (!$component.Contains('id') -and ![string]::IsNullOrWhiteSpace($component.code)) 'Manifest must identify components by code, without numeric IDs.'
        Assert-True (!$component.Contains('fullFilePath')) 'Manifest must not retain stale package paths.'
        $actual = (Get-FileHash -LiteralPath (Join-Path $directory $component.fullFile) -Algorithm SHA256).Hash
        Assert-True ($component.fullSha256 -ieq $actual) 'Package checksum did not match.'
        Assert-True ($component.version -ceq 'v2.0.0-beta.1' -and $component.beta) 'Release identity was not preserved.'
        Assert-True ($component.platforms -in @('windows', 'unix')) 'Unverified platform was advertised.'
        Assert-True (!$component.Contains('updateFile') -and !$component.Contains('upgradeFilePath')) 'Differential update was advertised.'
        # ConvertFrom-Json auto-dates ISO-8601 strings, so normalize back before matching.
        $releasedText = $component.released
        if ($releasedText -is [datetime]) {
            $releasedText = $releasedText.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)
        }
        Assert-True ($component.Contains('released') -and $releasedText -match '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$') 'Every manifest component must carry an ISO-8601 UTC released timestamp.'
    }
    $embedded = @($manifest | Where-Object { $_.code -ceq 'portal-embedded' })
    $embeddedPlatforms = @($embedded.platforms | Sort-Object -Unique) -join ','
    Assert-True ($embedded.Count -eq 1 -and $embeddedPlatforms -ceq 'windows') 'The Windows embedded Portal package must be present.'
    Assert-True (@($embedded | Where-Object { $_.platforms -ceq 'windows' -and $_.installerType -ceq 'FuseCP.Setup.PortalEmbedded200' -and $_.name -match 'Experimental' -and $_.description -match 'SQL Server only' }).Count -eq 1) 'Windows embedded Portal limitations must remain visible.'
    foreach ($expectedName in @(
        'FuseCP-Portal-Windows-x64.7z',
        'FuseCP-Portal-Embedded-Windows-x64.7z',
        'FuseCP-Core-Windows-x64.7z',
        'Setup2.dll-Windows-x64.7z'
    )) {
        Assert-True (@($manifest | Where-Object { $_.fullFile -ceq $expectedName }).Count -eq 1) "Windows platform-qualified package is missing from release.json: $expectedName"
    }
    Assert-True (@($manifest | Where-Object { $_.assetOnly -and $_.code -in @('agent-deb', 'agent-rpm', 'core-deb', 'core-rpm', 'portal-deb', 'portal-rpm') }).Count -eq 6) 'Linux component package assets must be marked asset-only.'
    $checksums = @(Get-Content -LiteralPath (Join-Path $directory 'SHA256SUMS'))
    Assert-True ($checksums.Count -eq 15) 'Checksum file does not list every published asset.'
    foreach ($line in $checksums) {
        $parts = $line -split '  ', 2
        $actual = (Get-FileHash -LiteralPath (Join-Path $directory $parts[1]) -Algorithm SHA256).Hash
        Assert-True ($parts[0] -ieq $actual) 'Published checksum did not match.'
    }

    Set-Content -LiteralPath (Join-Path $directory 'FuseCP-Portal.7z') -Value 'conflicting source' -Encoding utf8NoBOM
    Assert-Throws { & $manifestScript @manifestArguments }
    Remove-Item -LiteralPath (Join-Path $directory 'FuseCP-Portal.7z')

    $duplicateFilenameManifest = @($linuxComponents | ForEach-Object { $_.Clone() })
    $duplicateFilenameManifest[0].fullFile = 'FuseCP-Portal-Windows-x64.7z'
    ConvertTo-Json -InputObject $duplicateFilenameManifest -Depth 10 |
        Set-Content -LiteralPath $linuxManifestPath -Encoding utf8NoBOM
    Assert-Throws {
        & $manifestScript -Version '2.0.0-beta.1' -AssetDirectory $directory `
            -TemplatePath $template -LinuxManifestPath $linuxManifestPath
    }
    ConvertTo-Json -InputObject $linuxComponents -Depth 10 |
        Set-Content -LiteralPath $linuxManifestPath -Encoding utf8NoBOM
    $legacyTemplatePath = Join-Path $directory 'legacy-template.json'
    $legacyTemplate = @(Get-Content -LiteralPath $template -Raw | ConvertFrom-Json -AsHashtable)
    foreach ($component in $legacyTemplate) { $component['id'] = 250 }
    ConvertTo-Json -InputObject $legacyTemplate -Depth 10 | Set-Content -LiteralPath $legacyTemplatePath -Encoding utf8NoBOM
    $legacyPath = & $manifestScript -Version '2.0.0-beta.1' -AssetDirectory $directory -TemplatePath $legacyTemplatePath
    $legacyManifest = @(Get-Content -LiteralPath $legacyPath -Raw | ConvertFrom-Json -AsHashtable)
    foreach ($component in $legacyManifest) {
        Assert-True (!$component.Contains('id')) 'Legacy template IDs must not appear in published manifests.'
    }
    $path = & $manifestScript -Version '2.0.0' -AssetDirectory $directory -TemplatePath $template
    $stableManifest = @(Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable)
    foreach ($component in $stableManifest) {
        Assert-True ($component.version -ceq 'v2.0.0' -and !$component.beta) 'Stable release identity was not preserved.'
    }
    Assert-True (@($stableManifest | Where-Object { $_.code -ceq 'portal-embedded' }).Count -eq 1) 'Embedded Portal must be available in stable releases.'
    $path = & $manifestScript -Version '2.0.0' -AssetDirectory $directory -TemplatePath $template -LinuxManifestPath $linuxManifestPath
    $stableManifest = @(Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable)
    Assert-True ($stableManifest.Count -eq 12 -and
        @($stableManifest | Where-Object { $_.code -ceq 'agent-deb' -and !$_.beta }).Count -eq 1) 'Stable release manifest must include the Linux Agent assets without a prerelease flag.'

    Remove-Item -LiteralPath (Join-Path $directory 'FuseCP-Installer-Windows-x64.zip')
    Assert-Throws { & $manifestScript -Version '2.0.0' -AssetDirectory $directory -TemplatePath $template }
    Remove-Item -LiteralPath (Join-Path $directory 'FuseCP-Agent-Windows-x64.7z')
    Assert-Throws { & $manifestScript -Version '2.0.0' -AssetDirectory $directory -TemplatePath $template }
    Remove-Item -LiteralPath (Join-Path $directory 'FuseCP-Installer-Setup-Windows-x64.exe')
    Assert-Throws { & $manifestScript -Version '2.0.0' -AssetDirectory $directory -TemplatePath $template }

    Set-Content -LiteralPath (Join-Path $directory 'FuseCP-Installer-Windows-x64.zip') -Value 'installer-fixture' -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $directory 'FuseCP-Agent-Windows-x64.7z') -Value 'agent-fixture' -Encoding utf8NoBOM
    $skipPath = & $manifestScript -Version '2.0.0' -AssetDirectory $directory -TemplatePath $template -SkipInstallerSetupCheck
    $skipManifest = @(Get-Content -LiteralPath $skipPath -Raw | ConvertFrom-Json -AsHashtable)
    Assert-True ($skipManifest.Count -eq 6) 'A Windows-only local manifest must list every template component plus setup2.'
    $skipAgent = @($skipManifest | Where-Object { $_.code -ceq 'agent' })[0]
    $skipAgentHash = (Get-FileHash -LiteralPath (Join-Path $directory $skipAgent.fullFile) -Algorithm SHA256).Hash
    Assert-True ($skipAgent.fullSha256 -ieq $skipAgentHash) 'Skip-switch manifest checksum did not match the staged package.'
    $skipChecksums = @(Get-Content -LiteralPath (Join-Path $directory 'SHA256SUMS'))
    Assert-True (@($skipChecksums | Where-Object { $_ -match 'FuseCP-Installer-Setup-Windows-x64\.exe' }).Count -eq 0) 'SHA256SUMS must omit the Inno Setup package when it is unavailable and the skip switch is used.'
    Assert-True ($skipChecksums.Count -eq 8) 'Unexpected checksum count for the local skip-switch bundle.'
    Set-Content -LiteralPath (Join-Path $directory 'FuseCP-Installer-Setup-Windows-x64.exe') -Value 'setup-fixture' -Encoding utf8NoBOM
    $null = & $manifestScript -Version '2.0.0' -AssetDirectory $directory -TemplatePath $template -SkipInstallerSetupCheck
    $withSetupChecksums = @(Get-Content -LiteralPath (Join-Path $directory 'SHA256SUMS'))
    Assert-True (@($withSetupChecksums | Where-Object { $_ -match 'FuseCP-Installer-Setup-Windows-x64\.exe' }).Count -eq 1) 'SHA256SUMS must include the Inno Setup package when it is present.'
    Assert-True ($withSetupChecksums.Count -eq 9) 'Unexpected checksum count when the Inno Setup package is present.'

    $bundleDeploy = Join-Path $directory 'wrapper-deploy'
    $bundleOutput = Join-Path $directory 'wrapper-bundle'
    New-Item -ItemType Directory -Path $bundleDeploy | Out-Null
    Copy-Item -LiteralPath (Join-Path $directory 'FuseCP-Portal-Windows-x64.7z') -Destination (Join-Path $bundleDeploy 'FuseCP-Portal.7z')
    Copy-Item -LiteralPath (Join-Path $directory 'FuseCP-Core-Windows-x64.7z') -Destination (Join-Path $bundleDeploy 'FuseCP-Core.7z')
    Copy-Item -LiteralPath (Join-Path $directory 'Setup2.dll-Windows-x64.7z') -Destination (Join-Path $bundleDeploy 'Setup2.dll.7z')
    Set-Content -LiteralPath (Join-Path $bundleDeploy 'FuseCP-Agent.7z') -Value 'agent-package-fixture' -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $bundleDeploy 'FuseCP-StandaloneServerSetup.7z') -Value 'standalone-package-fixture' -Encoding utf8NoBOM
    $installerZipStaging = Join-Path $directory 'installer-zip-staging'
    New-Item -ItemType Directory -Path $installerZipStaging | Out-Null
    Set-Content -LiteralPath (Join-Path $installerZipStaging 'FuseCP.Installer.exe') -Value 'installer-fixture' -Encoding utf8NoBOM
    Compress-Archive -LiteralPath (Join-Path $installerZipStaging 'FuseCP.Installer.exe') -DestinationPath (Join-Path $bundleDeploy 'FuseCP-Installer.zip') -Force

    $null = & (Join-Path $tools 'New-OfflineTestBundle.ps1') -DeployFolder $bundleDeploy -OutputFolder $bundleOutput -Version '2.0.0'
    Assert-True (Test-Path -LiteralPath (Join-Path $bundleOutput 'FuseCP.Installer.exe') -PathType Leaf) 'The bundle wrapper must extract the installer beside release.json.'
    Assert-True ((Test-Path -LiteralPath (Join-Path $bundleDeploy 'FuseCP-Agent.7z') -PathType Leaf) -and
        !(Test-Path -LiteralPath (Join-Path $bundleDeploy 'FuseCP-Agent-Windows-x64.7z'))) 'The bundle wrapper must not rename packages inside the deploy folder.'
    $bundleManifest = @(Get-Content -LiteralPath (Join-Path $bundleOutput 'release.json') -Raw | ConvertFrom-Json -AsHashtable)
    $bundleCodes = @($bundleManifest | ForEach-Object { $_.code } | Sort-Object)
    Assert-True (($bundleCodes -join ',') -ceq 'agent,core,portal,portal-embedded,setup2,standalone') 'The bundle wrapper manifest lists unexpected components.'
    foreach ($component in $bundleManifest) {
        Assert-True ($component.version -ceq 'v2.0.0' -and !$component.beta) 'The bundle wrapper manifest lost the stable release identity.'
        $actual = (Get-FileHash -LiteralPath (Join-Path $bundleOutput $component.fullFile) -Algorithm SHA256).Hash
        Assert-True ($component.fullSha256 -ieq $actual) "The bundle wrapper checksum did not match: $($component.fullFile)"
    }
    $bundleChecksums = @(Get-Content -LiteralPath (Join-Path $bundleOutput 'SHA256SUMS'))
    Assert-True (@($bundleChecksums | Where-Object { $_ -match 'FuseCP-Installer-Setup-Windows-x64\.exe' }).Count -eq 0) 'Bundle checksums must omit the missing Inno Setup package.'
    Assert-True ($bundleChecksums.Count -eq 8) 'Unexpected bundle checksum count.'
    $bundleMarker = Get-Content -LiteralPath (Join-Path $bundleOutput 'LOCAL-TEST-BUILD.txt') -Raw
    Assert-True ($bundleMarker.Contains('LOCAL TEST BUNDLE') -and $bundleMarker.Contains('v2.0.0')) 'The bundle marker must identify the local test build and its version.'
}
finally {
    foreach ($package in ($packages + $publishedPackages)) {
        $file = Join-Path $directory $package
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
    $manifestPath = Join-Path $directory 'release.json'
    if (Test-Path -LiteralPath $manifestPath) { Remove-Item -LiteralPath $manifestPath }
    $checksumsPath = Join-Path $directory 'SHA256SUMS'
    if (Test-Path -LiteralPath $checksumsPath) { Remove-Item -LiteralPath $checksumsPath }
    $legacyTemplatePath = Join-Path $directory 'legacy-template.json'
    if (Test-Path -LiteralPath $legacyTemplatePath) { Remove-Item -LiteralPath $legacyTemplatePath }
    if (Test-Path -LiteralPath $linuxManifestPath) { Remove-Item -LiteralPath $linuxManifestPath }
    foreach ($file in @(
        'archive-targets.proj', 'portal-target.proj', 'server-platform-targets.proj',
        'progress-child.ps1', 'progress.stdout.log', 'progress.stderr.log', 'installer-tools-copy.proj'
    )) {
        $path = Join-Path $directory $file
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    foreach ($folder in @('installer-tools-source', 'installer-tools-output', 'wrapper-deploy', 'wrapper-bundle', 'installer-zip-staging')) {
        $path = Join-Path $directory $folder
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
    }
    foreach ($state in @('missing', 'existing', 'failure')) {
        $runnerOutput = Join-Path $directory "workflow-$state.txt"
        if (Test-Path -LiteralPath $runnerOutput) { Remove-Item -LiteralPath $runnerOutput }
    }
    if (Test-Path -LiteralPath $fixtureRoot) { Remove-Item -LiteralPath $fixtureRoot -Recurse -Force }
    Remove-Item -LiteralPath $directory
}

Write-Host 'Release publishing tests passed.'
