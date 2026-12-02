[CmdletBinding()]
param(
	[Parameter(Mandatory = $true)]
	[ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
	[string]$ServerDllPath,

	[Parameter(Mandatory = $true)]
	[string]$ServerSid,

	[string]$ServiceName = "FuseCP.ServerCertificateActivator"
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
if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue)
{
	throw "Service '$ServiceName' already exists. Review it before changing its configuration."
}

$binaryPath = '"{0}" "{1}" --server-certificate-activation-service --server-sid "{2}"' -f `
	$dotnetPath, $resolvedServerDll, $serverSidObject.Value
New-Service -Name $ServiceName `
	-DisplayName "FuseCP Server Certificate Activator" `
	-Description "Restricted IIS certificate binding helper for the FuseCP Server." `
	-BinaryPathName $binaryPath `
	-StartupType Automatic | Out-Null

Start-Service -Name $ServiceName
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
