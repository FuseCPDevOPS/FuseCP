[CmdletBinding()]
param(
	[Parameter(Mandatory = $true)]
	[ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
	[string]$ServerDllPath,

	[Parameter(Mandatory = $true)]
	[string]$ServerSid,

	[string]$ServiceName = "FuseCP.AgentCertificateActivator",

	[switch]$UpdateExisting
)

$ErrorActionPreference = "Stop"

if ($env:OS -ne "Windows_NT")
{
	throw "The Server certificate activation helper can only be installed on Windows.";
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
	throw "ServerSid must identify the FuseCP Agent worker identity, not a broad local group."
}

$resolvedServerDll = (Resolve-Path -LiteralPath $ServerDllPath).Path
if ([IO.Path]::GetFileName($resolvedServerDll) -ne "FuseCP.Agent.dll")
{
	throw "ServerDllPath must point to FuseCP.Agent.dll."
}

$dotnetPath = (Get-Command "dotnet.exe" -ErrorAction Stop).Source
$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue

# Transitional migration: pre-rename installs registered the activator as
# 'FuseCP.ServerCertificateActivator'. Remove the legacy registration so the
# renamed service can be created cleanly (the service holds no persistent state).
$legacyServiceName = 'FuseCP.ServerCertificateActivator'
if (-not $existingService)
{
	$legacyService = Get-Service -Name $legacyServiceName -ErrorAction SilentlyContinue
	if ($legacyService)
	{
		if ($legacyService.Status -ne [System.ServiceProcess.ServiceControllerStatus]::Stopped)
		{
			& (Join-Path $env:SystemRoot 'System32\sc.exe') stop $legacyServiceName | Out-Null
			$deadline = [DateTime]::UtcNow.AddSeconds(30)
			do
			{
				$legacyService = Get-Service -Name $legacyServiceName -ErrorAction SilentlyContinue
				if (-not $legacyService -or $legacyService.Status -eq [System.ServiceProcess.ServiceControllerStatus]::Stopped) { break }
				Start-Sleep -Milliseconds 500
			}
			while ([DateTime]::UtcNow -lt $deadline)
		}
		& (Join-Path $env:SystemRoot 'System32\sc.exe') delete $legacyServiceName | Out-Null
		if ($LASTEXITCODE -ne 0)
		{
			throw "Could not remove the legacy '$legacyServiceName' service (sc.exe exit $LASTEXITCODE). Remove it manually and re-run."
		}
		Write-Output "Removed legacy service '$legacyServiceName' (renamed to '$ServiceName')."
	}
}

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
	if ($existingService.Status -ne [System.ServiceProcess.ServiceControllerStatus]::Stopped)
	{
		Stop-Service -Name $ServiceName
		$stopDeadline = [DateTime]::UtcNow.AddSeconds(30)
		do
		{
			$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
			if (-not $existingService -or $existingService.Status -eq [System.ServiceProcess.ServiceControllerStatus]::Stopped) { break }
			Start-Sleep -Milliseconds 500
		}
		while ([DateTime]::UtcNow -lt $stopDeadline)
	}
	# Recreate rather than reconfigure via 'sc.exe config': the registration holds no persistent
	# state, and sc.exe's option parsing rejects updated binPath values intermittently (exit 1639).
	& (Join-Path $env:SystemRoot 'System32\sc.exe') delete $ServiceName | Out-Null
	if ($LASTEXITCODE -ne 0)
	{
		throw "Could not remove the '$ServiceName' service for recreation (sc.exe exit $LASTEXITCODE). Remove it manually and re-run."
	}
	$removeDeadline = [DateTime]::UtcNow.AddSeconds(30)
	do
	{
		$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
		if (-not $existingService) { break }
		Start-Sleep -Milliseconds 500
	}
	while ([DateTime]::UtcNow -lt $removeDeadline)
	if ($existingService)
	{
		throw "The '$ServiceName' service could not be removed for recreation; it is still registered."
	}
}

New-Service -Name $ServiceName `
	-DisplayName "FuseCP Agent Certificate Activator" `
	-Description "Restricted IIS certificate binding helper for the FuseCP Agent." `
	-BinaryPathName $binaryPath `
	-StartupType Automatic | Out-Null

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
