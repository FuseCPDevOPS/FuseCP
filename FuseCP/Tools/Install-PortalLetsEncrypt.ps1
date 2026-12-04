#Requires -Version 7.0
#Requires -RunAsAdministrator

param(
    [Parameter(Mandatory = $true)][string]$SiteName,
    [Parameter(Mandatory = $true)][string]$HostName,
    [Parameter(Mandatory = $true)][int]$Port,
    [Parameter(Mandatory = $true)][string]$EmailAddress
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($SiteName) -or $Port -lt 1 -or $Port -gt 65535 -or
    [Uri]::CheckHostName($HostName) -ne [UriHostNameType]::Dns -or
    $HostName -notmatch '^(?=.{1,253}$)[a-zA-Z0-9]+(?:[a-zA-Z0-9.-]*[a-zA-Z0-9])?$') {
    throw 'A valid public Portal DNS name, IIS site ID and HTTPS port are required.'
}
try {
    $email = [System.Net.Mail.MailAddress]::new($EmailAddress)
    if ($email.Address -ne $EmailAddress) { throw 'Invalid email address.' }
}
catch { throw 'A valid ACME contact email address is required.' }

Add-Type -Path (Join-Path $env:SystemRoot 'System32\inetsrv\Microsoft.Web.Administration.dll')
$manager = [Microsoft.Web.Administration.ServerManager]::new()
try {
    $site = $manager.Sites[$SiteName]
    if (-not $site) { throw "Portal IIS site '$SiteName' was not found." }
    $siteId = $site.Id
}
finally { $manager.Dispose() }

$source = Join-Path $PSScriptRoot 'PortalAcme'
$destination = Join-Path $env:ProgramFiles 'FuseCP-Portal-ACME'
$clientName = 'FuseCP-Portal-ACME'
foreach ($file in @('wacs.exe', 'settings_default.json', 'public_suffix_list.dat', 'Update-PortalAcmeBinding.ps1')) {
    if (-not (Test-Path -LiteralPath (Join-Path $source $file) -PathType Leaf)) {
        throw "The installer package is missing Portal ACME file '$file'."
    }
}
if (Test-Path -LiteralPath $destination) {
    throw "Portal ACME directory '$destination' already exists. Inspect the existing installation; it will not be overwritten."
}
$existingTasks = @(Get-ScheduledTask | Where-Object { $_.TaskName -like "$clientName*" })
if ($existingTasks.Count -gt 0) {
    throw "A '$clientName' scheduled task already exists; it will not be overwritten."
}

$directory = New-Item -ItemType Directory -Path $destination -ErrorAction Stop
$acl = [System.Security.AccessControl.DirectorySecurity]::new()
$acl.SetAccessRuleProtection($true, $false)
$inheritance = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
$propagation = [System.Security.AccessControl.PropagationFlags]::None
foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
    $rule = [System.Security.AccessControl.FileSystemAccessRule]::new(
        [System.Security.Principal.SecurityIdentifier]::new($sid),
        [System.Security.AccessControl.FileSystemRights]::FullControl,
        $inheritance, $propagation, [System.Security.AccessControl.AccessControlType]::Allow)
    $acl.AddAccessRule($rule)
}
Set-Acl -LiteralPath $destination -AclObject $acl

foreach ($file in @('wacs.exe', 'settings_default.json', 'public_suffix_list.dat', 'Update-PortalAcmeBinding.ps1')) {
    Copy-Item -LiteralPath (Join-Path $source $file) -Destination (Join-Path $destination $file)
}
$settings = Get-Content -LiteralPath (Join-Path $destination 'settings_default.json') -Raw | ConvertFrom-Json
$settings.Client.ClientName = $clientName
$settings.Client.ConfigurationPath = Join-Path $destination 'Data'
$settings.Cache.ReuseDays = 0
$settings.Cache.DeleteStaleFiles = $false
$settings.Store.CertificateStore.PrivateKeyExportable = $false
$settings.Script.PowershellExecutablePath = (Get-Command pwsh.exe -ErrorAction Stop).Source
$settings | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath (Join-Path $destination 'settings.json') -Encoding utf8

$scriptPath = Join-Path $destination 'Update-PortalAcmeBinding.ps1'
$scriptParameters = "$SiteId '$HostName' $Port '{CertThumbprint}' '{OldCertThumbprint}'"
$arguments = @(
    '--source', 'manual', '--host', $HostName,
    '--validation', 'selfhosting',
    '--store', 'certificatestore', '--certificatestore', 'My',
    '--installation', 'script', '--script', $scriptPath, '--scriptparameters', $scriptParameters,
    '--emailaddress', $EmailAddress, '--accepttos', '--usedefaulttaskuser', '--setuptaskscheduler'
)
& (Join-Path $destination 'wacs.exe') @arguments
if ($LASTEXITCODE -ne 0) {
    throw "Portal ACME issuance failed (win-acme exit $LASTEXITCODE). Inspect '$destination' and the IIS site before retrying."
}
$tasks = @(Get-ScheduledTask | Where-Object { $_.TaskName -like "$clientName*" })
if ($tasks.Count -ne 1) {
    throw "The '$clientName' renewal task was not found uniquely after issuance; inspect '$destination' and the IIS site."
}
$task = $tasks[0]
$actions = @($task.Actions)
$triggers = @($task.Triggers | Where-Object { $_.Enabled -and $_.CimClass.CimClassName -eq 'MSFT_TaskDailyTrigger' })
try {
    $principalSid = ([System.Security.Principal.NTAccount]::new($task.Principal.UserId)).Translate(
        [System.Security.Principal.SecurityIdentifier]).Value
}
catch {
    throw "The Portal renewal task principal could not be verified: $($_.Exception.Message)"
}
if ($task.State -eq 'Disabled' -or $principalSid -ne 'S-1-5-18' -or
    $task.Principal.LogonType -ne 'ServiceAccount' -or $task.Principal.RunLevel -ne 'Highest' -or
    $actions.Count -ne 1 -or
    -not [string]::Equals($actions[0].Execute.Trim('"'), (Join-Path $destination 'wacs.exe'), [StringComparison]::OrdinalIgnoreCase) -or
    -not [string]::Equals($actions[0].WorkingDirectory.Trim('"'), $destination, [StringComparison]::OrdinalIgnoreCase) -or
    $actions[0].Arguments -notmatch '^\s*--renew(?:\s|$)' -or $triggers.Count -ne 1) {
    throw "The Portal renewal task configuration is not healthy; inspect '$destination' and the scheduled task."
}
$manager = [Microsoft.Web.Administration.ServerManager]::new()
try {
    $site = $manager.Sites[$SiteName]
    $bindings = if ($site) {
        @($site.Bindings | Where-Object {
            $_.Protocol -eq 'https' -and $_.EndPoint.Port -eq $Port -and
            [string]::Equals($_.Host, $HostName, [StringComparison]::OrdinalIgnoreCase)
        })
    } else { @() }
    if ($bindings.Count -ne 1 -or -not $bindings[0].CertificateHash) {
        throw 'Portal issuance did not result in the expected IIS HTTPS certificate binding.'
    }
}
finally { $manager.Dispose() }
Write-Output "Portal ACME issuance completed with a dedicated '$clientName' renewal task."
