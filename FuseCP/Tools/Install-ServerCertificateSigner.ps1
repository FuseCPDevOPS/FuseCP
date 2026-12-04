#Requires -Version 7.0
#Requires -RunAsAdministrator

[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$EnterpriseIdentity,

    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$EnterpriseAssemblyPath,

    [ValidateSet('VirtualServiceAccount', 'LocalUser')]
    [string]$ServiceAccountType,

    [ValidatePattern('^[A-Za-z0-9._-]{1,20}$')]
    [string]$LocalUserName = 'FuseCPEntCertSigner',

    [switch]$UpdateExisting
)

$ErrorActionPreference = 'Stop'
$serviceName = 'FuseCP.CertificateSigner'
$virtualServiceIdentity = "NT SERVICE\$serviceName"

function New-GeneratedServicePassword {
    $characterGroups = @(
        'ABCDEFGHJKLMNPQRSTUVWXYZ',
        'abcdefghijkmnopqrstuvwxyz',
        '23456789',
        '!@#$%+=_-'
    )
    $allCharacters = $characterGroups -join ''
    $characters = [char[]]::new(32)
    $index = 0
    foreach ($group in $characterGroups) {
        $characters[$index++] = $group[[System.Security.Cryptography.RandomNumberGenerator]::GetInt32($group.Length)]
    }
    while ($index -lt $characters.Length) {
        $characters[$index++] = $allCharacters[[System.Security.Cryptography.RandomNumberGenerator]::GetInt32($allCharacters.Length)]
    }
    for ($index = $characters.Length - 1; $index -gt 0; $index--) {
        $swapIndex = [System.Security.Cryptography.RandomNumberGenerator]::GetInt32($index + 1)
        $temporary = $characters[$index]
        $characters[$index] = $characters[$swapIndex]
        $characters[$swapIndex] = $temporary
    }

    $securePassword = [System.Security.SecureString]::new()
    try {
        foreach ($character in $characters) {
            $securePassword.AppendChar($character)
        }
        $securePassword.MakeReadOnly()
        return $securePassword
    }
    catch {
        $securePassword.Dispose()
        throw
    }
    finally {
        [Array]::Clear($characters, 0, $characters.Length)
    }
}
if (-not [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
        [System.Runtime.InteropServices.OSPlatform]::Windows)) {
    throw 'The Windows certificate signer installer can only run on Windows.'
}
$assemblyPath = (Resolve-Path -LiteralPath $EnterpriseAssemblyPath).Path
if ([System.IO.Path]::GetFileName($assemblyPath) -ne 'FuseCP.EnterpriseServer.dll') {
    throw 'EnterpriseAssemblyPath must point to FuseCP.EnterpriseServer.dll.'
}

$existingService = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($UpdateExisting -and -not $existingService) {
    throw "Service '$serviceName' does not exist; cannot update it."
}
if ($existingService -and -not $UpdateExisting) {
    throw "Service '$serviceName' already exists; refusing to overwrite its configuration."
}

if ($UpdateExisting) {
    $existingConfig = Get-CimInstance -ClassName Win32_Service -Filter "Name = '$serviceName'"
    if (-not $existingConfig) {
        throw "Could not read the existing '$serviceName' configuration."
    }

    $serviceIdentity = $existingConfig.StartName
    if ([string]::Equals($serviceIdentity, $virtualServiceIdentity, [StringComparison]::OrdinalIgnoreCase)) {
        $ServiceAccountType = 'VirtualServiceAccount'
    }
    elseif ($serviceIdentity.StartsWith("$env:COMPUTERNAME\", [StringComparison]::OrdinalIgnoreCase)) {
        $ServiceAccountType = 'LocalUser'
        $LocalUserName = $serviceIdentity.Substring($env:COMPUTERNAME.Length + 1)
    }
    elseif ($serviceIdentity.StartsWith('.\', [StringComparison]::OrdinalIgnoreCase)) {
        $ServiceAccountType = 'LocalUser'
        $LocalUserName = $serviceIdentity.Substring(2)
    }
    else {
        throw "The existing '$serviceName' must run as its dedicated virtual service account or a local account; found '$serviceIdentity'."
    }
}
elseif ([string]::IsNullOrWhiteSpace($ServiceAccountType)) {
    if ($WhatIfPreference -or [Console]::IsInputRedirected) {
        $ServiceAccountType = 'VirtualServiceAccount'
    }
    else {
        $createLocalUser = Read-Host "Create a dedicated local user '$LocalUserName' for the signer? [y/N]"
        $ServiceAccountType = if ($createLocalUser -match '^(?i)y(es)?$') {
            'LocalUser'
        }
        else {
            'VirtualServiceAccount'
        }
    }
}

if ($ServiceAccountType -eq 'LocalUser') {
    if (-not $PSBoundParameters.ContainsKey('LocalUserName') -and
        -not $WhatIfPreference -and
        -not [Console]::IsInputRedirected) {
        $suggestedUserName = Read-Host "Local account name [$LocalUserName]"
        if (-not [string]::IsNullOrWhiteSpace($suggestedUserName)) {
            $LocalUserName = $suggestedUserName.Trim()
        }
    }
    if ($LocalUserName -notmatch '^[A-Za-z0-9._-]{1,20}$') {
        throw 'LocalUserName must be 1-20 characters using only letters, digits, dot, underscore, or hyphen.'
    }
    if (-not $UpdateExisting) {
        $serviceIdentity = "$env:COMPUTERNAME\$LocalUserName"
    }
}
elseif (-not $UpdateExisting) {
    $serviceIdentity = $virtualServiceIdentity
}

$dotnetPath = (Get-Command dotnet.exe -ErrorAction Stop).Source
$enterpriseAccount = [System.Security.Principal.NTAccount]::new($EnterpriseIdentity)
try {
    $enterpriseSid = $enterpriseAccount.Translate(
        [System.Security.Principal.SecurityIdentifier]).Value
}
catch [System.Security.Principal.IdentityNotMappedException] {
    throw "Enterprise runtime identity '$EnterpriseIdentity' could not be resolved. Provide the configured Portal application-pool or service identity."
}

if ($ServiceAccountType -eq 'LocalUser' -and -not $WhatIfPreference -and -not $UpdateExisting) {
    if (-not (Get-Command New-LocalUser -ErrorAction SilentlyContinue)) {
        throw 'New-LocalUser is unavailable. Use 64-bit PowerShell 7 on Windows or retain the virtual service account.'
    }
    if (Get-LocalUser -Name $LocalUserName -ErrorAction SilentlyContinue) {
        throw "Local user '$LocalUserName' already exists; refusing to change or reuse its password."
    }
}

$scPath = Join-Path $env:SystemRoot 'System32\sc.exe'
if (-not (Test-Path -LiteralPath $scPath -PathType Leaf)) {
    throw "The Windows Service Control utility was not found at '$scPath'."
}

$binaryPath = '"{0}" "{1}" --certificate-signer-service --enterprise-sid "{2}"' -f `
    $dotnetPath, $assemblyPath, $enterpriseSid
$accountDescription = if ($ServiceAccountType -eq 'LocalUser') {
    "Create local account '$serviceIdentity' and install under that account"
}
else {
    "Install under virtual service account '$serviceIdentity'"
}
if ($ServiceAccountType -eq 'LocalUser' -and -not ('FuseCPServiceLogonRight' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

public static class FuseCPServiceLogonRight
{
    private const uint PolicyCreateAccount = 0x00000010;
    private const uint PolicyLookupNames = 0x00000800;
    private const string ServiceLogonRight = "SeServiceLogonRight";

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("advapi32.dll", PreserveSig = true)]
    private static extern uint LsaOpenPolicy(
        IntPtr systemName,
        ref LsaObjectAttributes objectAttributes,
        uint desiredAccess,
        out IntPtr policyHandle);

    [DllImport("advapi32.dll", PreserveSig = true)]
    private static extern uint LsaAddAccountRights(
        IntPtr policyHandle,
        IntPtr accountSid,
        ref LsaUnicodeString userRights,
        uint countOfRights);

    [DllImport("advapi32.dll", PreserveSig = true)]
    private static extern uint LsaRemoveAccountRights(
        IntPtr policyHandle,
        IntPtr accountSid,
        [MarshalAs(UnmanagedType.U1)]
        bool allRights,
        ref LsaUnicodeString userRights,
        uint countOfRights);

    [DllImport("advapi32.dll", PreserveSig = true)]
    private static extern uint LsaClose(IntPtr policyHandle);

    [DllImport("advapi32.dll", PreserveSig = true)]
    private static extern uint LsaNtStatusToWinError(uint status);

    public static void Grant(string sidValue)
    {
        Update(sidValue, add: true);
    }

    public static void Revoke(string sidValue)
    {
        Update(sidValue, add: false);
    }

    private static void Update(string sidValue, bool add)
    {
        SecurityIdentifier sid = new SecurityIdentifier(sidValue);
        byte[] sidBytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(sidBytes, 0);

        IntPtr sidBuffer = IntPtr.Zero;
        IntPtr rightBuffer = IntPtr.Zero;
        IntPtr policyHandle = IntPtr.Zero;
        try
        {
            sidBuffer = Marshal.AllocHGlobal(sidBytes.Length);
            rightBuffer = Marshal.StringToHGlobalUni(ServiceLogonRight);
            Marshal.Copy(sidBytes, 0, sidBuffer, sidBytes.Length);
            LsaUnicodeString right = new LsaUnicodeString
            {
                Length = (ushort)(ServiceLogonRight.Length * sizeof(char)),
                MaximumLength = (ushort)((ServiceLogonRight.Length + 1) * sizeof(char)),
                Buffer = rightBuffer
            };
            LsaObjectAttributes attributes = new LsaObjectAttributes
            {
                Length = Marshal.SizeOf<LsaObjectAttributes>()
            };
            uint status = LsaOpenPolicy(
                IntPtr.Zero,
                ref attributes,
                PolicyCreateAccount | PolicyLookupNames,
                out policyHandle);
            ThrowOnError(status, "open the local security policy");

            status = add
                ? LsaAddAccountRights(policyHandle, sidBuffer, ref right, 1)
                : LsaRemoveAccountRights(policyHandle, sidBuffer, false, ref right, 1);
            ThrowOnError(status, add ? "grant service logon rights" : "remove service logon rights");

            status = LsaClose(policyHandle);
            policyHandle = IntPtr.Zero;
            ThrowOnError(status, "close the local security policy");
        }
        finally
        {
            if (policyHandle != IntPtr.Zero)
            {
                ThrowOnError(LsaClose(policyHandle), "close the local security policy");
            }
            if (rightBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(rightBuffer);
            }
            if (sidBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(sidBuffer);
            }
            Array.Clear(sidBytes, 0, sidBytes.Length);
        }
    }

    private static void ThrowOnError(uint status, string operation)
    {
        if (status != 0)
        {
            throw new Win32Exception(
                (int)LsaNtStatusToWinError(status),
                "Could not " + operation + ".");
        }
    }
}
'@
}

if (-not $PSCmdlet.ShouldProcess(
        $serviceName,
        "$accountDescription with pipe access for '$EnterpriseIdentity'")) {
    return
}

function Invoke-ServiceControl {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)

    $output = & $scPath @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "sc.exe $($Arguments -join ' ') failed with exit code ${LASTEXITCODE}: $($output -join [Environment]::NewLine)"
    }

    $output
}

$localUserCreated = $false
$serviceLogonRightGranted = $false
$serviceCreated = $false
$servicePassword = $null
try {
    if ($UpdateExisting) {
        Invoke-ServiceControl @(
            'config', $serviceName,
            'binPath=', $binaryPath,
            'start=', 'auto'
        ) | Out-Host
    }
    elseif ($ServiceAccountType -eq 'LocalUser') {
        $servicePassword = New-GeneratedServicePassword
        New-LocalUser `
            -Name $LocalUserName `
            -Password $servicePassword `
            -AccountNeverExpires `
            -PasswordNeverExpires `
            -UserMayNotChangePassword `
            -Description 'FuseCP certificate signing service account' |
            Out-Null
        $localUserCreated = $true

        $serviceAccount = [System.Security.Principal.NTAccount]::new($serviceIdentity)
        $serviceAccountSid = $serviceAccount.Translate(
            [System.Security.Principal.SecurityIdentifier]).Value
        [FuseCPServiceLogonRight]::Grant($serviceAccountSid)
        $serviceLogonRightGranted = $true

        $credential = [System.Management.Automation.PSCredential]::new(
            $serviceIdentity,
            $servicePassword)
        New-Service `
            -Name $serviceName `
            -BinaryPathName $binaryPath `
            -DisplayName 'FuseCP Certificate Signer' `
            -Description 'Isolated signer for FuseCP Server certificates.' `
            -StartupType Automatic `
            -Credential $credential |
            Out-Null
    }
    else {
        Invoke-ServiceControl @(
            'create', $serviceName,
            'binPath=', $binaryPath,
            'start=', 'auto',
            'obj=', $serviceIdentity,
            'password=', ''
        ) | Out-Host
    }
    $serviceCreated = -not $UpdateExisting

    Invoke-ServiceControl @('sidtype', $serviceName, 'unrestricted') | Out-Host
    Invoke-ServiceControl @(
        'failure', $serviceName,
        'reset=', '86400',
        'actions=', 'restart/5000/restart/5000/restart/5000'
    ) | Out-Host
    if ((Get-Service -Name $serviceName).Status -ne 'Running') {
        Invoke-ServiceControl @('start', $serviceName) | Out-Host
    }

    $startupDeadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $serviceState = (Get-Service -Name $serviceName).Status.ToString()
        if ($serviceState -eq 'Running') {
            break
        }
        if ($serviceState -eq 'Stopped') {
            throw "Service '$serviceName' stopped during startup; check its Windows event log entries."
        }
        Start-Sleep -Seconds 1
    } while ([DateTime]::UtcNow -lt $startupDeadline)
    if ($serviceState -ne 'Running') {
        throw "Service '$serviceName' did not reach Running state within 30 seconds."
    }

    $operation = if ($UpdateExisting) { 'Updated and started' } else { 'Installed and started' }
    Write-Output "$operation '$serviceName' as '$serviceIdentity'."
    if ($ServiceAccountType -eq 'LocalUser' -and -not $UpdateExisting) {
        Write-Output "Created '$LocalUserName' with a cryptographically random password. It was not displayed or written to a file; Windows retains the account and service credentials in its protected stores."
    }
    Write-Output "The named pipe grants access only to the Enterprise SID '$enterpriseSid', SYSTEM, and Administrators."
    Write-Output 'Run Initialize-ServerCertificateAuthority.ps1 next to create the protected CA; it detects the signer account from the installed service.'
}
catch {
    $installationError = $_
    if ($serviceCreated) {
        try {
            Invoke-ServiceControl @('stop', $serviceName) | Out-Host
        }
        catch {
            Write-Warning "Could not stop the partially installed signer service: $($_.Exception.Message)"
        }
        try {
            Invoke-ServiceControl @('delete', $serviceName) | Out-Host
        }
        catch {
            Write-Warning "Could not remove the partially installed signer service: $($_.Exception.Message)"
        }
    }
    if ($serviceLogonRightGranted) {
        try {
            [FuseCPServiceLogonRight]::Revoke($serviceAccountSid)
        }
        catch {
            Write-Warning "Could not remove the service logon right from '$serviceIdentity': $($_.Exception.Message)"
        }
    }
    if ($localUserCreated) {
        try {
            Remove-LocalUser -Name $LocalUserName -ErrorAction Stop
        }
        catch {
            Write-Warning "Could not remove the partially created local user '$LocalUserName': $($_.Exception.Message)"
        }
    }

    throw $installationError
}
finally {
    if ($servicePassword) {
        $servicePassword.Dispose()
    }
}
