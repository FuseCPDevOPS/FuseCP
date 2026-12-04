[CmdletBinding()]
param(
	[Parameter(Mandatory = $true)]
	[ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
	[string]$ServerDllPath,

	[Parameter(Mandatory = $true)]
	[string]$ServerSid,

	[string]$ServiceName = "FuseCP.ServerCertificateActivator",

	[switch]$UpdateExisting
)

$ErrorActionPreference = "Stop"

if (-not [System.OperatingSystem]::IsWindows())
{
	throw "The Server certificate activation helper can only be installed on Windows."
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))
{
	throw "Run this script from an elevated PowerShell session."
}

$serverSidObject = [Security.Principal.SecurityIdentifier]::new($ServerSid)
if ($serverSidObject.IsWellKnown([Security.Principal.WellKnownSidType]::WorldSid) -or
	$serverSidObject.IsWellKnown([Security.Principal.WellKnownSidType]::AuthenticatedUserSid) -or
	$serverSidObject.IsWellKnown([Security.Principal.WellKnownSidType]::BuiltinUsersSid))
{
	throw "ServerSid must identify the FuseCP Server worker identity, not a broad local group."
}

$resolvedServerDll = (Resolve-Path -LiteralPath $ServerDllPath).Path
if ([IO.Path]::GetFileName($resolvedServerDll) -ne "FuseCP.Server.dll")
{
	throw "ServerDllPath must point to FuseCP.Server.dll."
}

$dotnetPath = (Get-Command "dotnet.exe" -ErrorAction Stop).Source
$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existingService -and -not $UpdateExisting)
{
	throw "Service '$ServiceName' already exists. Review it before changing its configuration."
}
if ($UpdateExisting -and -not $existingService)
{
	throw "Service '$ServiceName' does not exist; cannot update it."
}

$binaryPath = '"{0}" "{1}" --server-certificate-activation-service --server-sid "{2}"' -f `
	$dotnetPath, $resolvedServerDll, $serverSidObject.Value
if ($UpdateExisting)
{
	$existingConfig = Get-CimInstance -ClassName Win32_Service -Filter "Name = '$ServiceName'"
	if (-not $existingConfig -or $existingConfig.StartName -notin @('LocalSystem', 'NT AUTHORITY\SYSTEM'))
	{
		throw "The existing '$ServiceName' must run as LocalSystem."
	}
	& (Join-Path $env:SystemRoot 'System32\sc.exe') config $ServiceName binPath= $binaryPath start= auto | Out-Null
	if ($LASTEXITCODE -ne 0)
	{
		throw "Could not update the '$ServiceName' service configuration (sc.exe exit $LASTEXITCODE)."
	}
}
else
{
	New-Service -Name $ServiceName `
		-DisplayName "FuseCP Server Certificate Activator" `
		-Description "Restricted IIS certificate binding helper for the FuseCP Server." `
		-BinaryPathName $binaryPath `
		-StartupType Automatic | Out-Null
}

if ((Get-Service -Name $ServiceName).Status -ne [System.ServiceProcess.ServiceControllerStatus]::Running)
{
	Start-Service -Name $ServiceName
}
$deadline = [DateTime]::UtcNow.AddSeconds(30)
do
{
	$service = Get-Service -Name $ServiceName
	if ($service.Status -eq [System.ServiceProcess.ServiceControllerStatus]::Running)
	{
		return
	}
	Start-Sleep -Milliseconds 500
}
while ([DateTime]::UtcNow -lt $deadline)

throw "Service '$ServiceName' did not reach the Running state."
