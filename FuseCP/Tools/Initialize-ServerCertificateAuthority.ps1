#Requires -Version 7.0
#Requires -RunAsAdministrator

[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$EnterpriseIdentity
)

$ErrorActionPreference = 'Stop'

if (-not [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
        [System.Runtime.InteropServices.OSPlatform]::Windows)) {
    throw 'The Windows Server CA bootstrap tool can only run on Windows.'
}

$signerServiceName = 'FuseCP.CertificateSigner'
$service = Get-CimInstance -ClassName Win32_Service -Filter "Name = '$signerServiceName'"
if (-not $service) {
    throw "Install the '$signerServiceName' service before creating the Server CA."
}
$signerIdentity = $service.StartName
$isVirtualServiceAccount = [string]::Equals(
    $signerIdentity,
    "NT SERVICE\$signerServiceName",
    [StringComparison]::OrdinalIgnoreCase)
$isLocalUser = $signerIdentity.StartsWith("$env:COMPUTERNAME\", [StringComparison]::OrdinalIgnoreCase) -or
    $signerIdentity.StartsWith('.\', [StringComparison]::OrdinalIgnoreCase)
if (-not $isVirtualServiceAccount -and -not $isLocalUser) {
    throw "The '$signerServiceName' service must run as its dedicated virtual account or a local user account; found '$signerIdentity'."
}
if ($signerIdentity.StartsWith('.\', [StringComparison]::OrdinalIgnoreCase)) {
    $signerIdentity = "$env:COMPUTERNAME\$($signerIdentity.Substring(2))"
}
if ($service.State -ne 'Running') {
    throw "Start the '$signerServiceName' service before creating the Server CA."
}

$identity = [System.Security.Principal.NTAccount]::new($signerIdentity)
try {
    $signerSid = $identity.Translate([System.Security.Principal.SecurityIdentifier])
}
catch [System.Security.Principal.IdentityNotMappedException] {
    throw "Signer service identity '$signerIdentity' could not be resolved. Verify the service account before bootstrapping the CA."
}
$enterpriseAccount = [System.Security.Principal.NTAccount]::new($EnterpriseIdentity)
try {
    $enterpriseSid = $enterpriseAccount.Translate([System.Security.Principal.SecurityIdentifier])
}
catch [System.Security.Principal.IdentityNotMappedException] {
    throw "Enterprise runtime identity '$EnterpriseIdentity' could not be resolved. Provide the configured Portal application-pool or service identity."
}
$authorityDirectory = Join-Path $env:ProgramData 'FuseCP\ServerCertificateAuthority'
$thumbprintPath = Join-Path $authorityDirectory 'authority-thumbprint.txt'
$publicCertificatePath = Join-Path $authorityDirectory 'authority.cer'

if (Test-Path -LiteralPath $authorityDirectory) {
    throw "CA bootstrap state already exists at '$authorityDirectory'; refusing to overwrite it."
}

$store = [System.Security.Cryptography.X509Certificates.X509Store]::new(
    [System.Security.Cryptography.X509Certificates.StoreName]::My,
    [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
$store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
try {
    if (@($store.Certificates | Where-Object Subject -Like 'CN=FuseCP Server CA *').Count -gt 0) {
        throw 'A FuseCP Server CA certificate already exists in the LocalMachine\My store.'
    }
}
finally {
    $store.Close()
}

if (-not $PSCmdlet.ShouldProcess(
        "$authorityDirectory and LocalMachine\My",
        "Create a non-exportable ECDSA CA key for '$signerIdentity' and grant '$EnterpriseIdentity' read-only access to public CA metadata")) {
    return
}

$authorityId = [Guid]::NewGuid().ToString('N')
$keyName = "FuseCP.ServerCertificateAuthority.$authorityId"
$key = $null
$certificate = $null
$storeAdded = $false
$directoryCreated = $false

try {
    $keyParameters = [System.Security.Cryptography.CngKeyCreationParameters]::new()
    $keyParameters.Provider = [System.Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider
    $keyParameters.KeyCreationOptions = [System.Security.Cryptography.CngKeyCreationOptions]::MachineKey
    $keyParameters.KeyUsage = [System.Security.Cryptography.CngKeyUsages]::Signing
    $keyParameters.ExportPolicy = [System.Security.Cryptography.CngExportPolicies]::None
    $key = [System.Security.Cryptography.CngKey]::Create(
        [System.Security.Cryptography.CngAlgorithm]::ECDsaP256,
        $keyName,
        $keyParameters)

    $keyFile = Join-Path (Join-Path $env:ProgramData 'Microsoft\Crypto\Keys') $key.UniqueName
    if (-not (Test-Path -LiteralPath $keyFile -PathType Leaf)) {
        throw "The generated machine CNG key file was not found at '$keyFile'."
    }

    $keyAcl = Get-Acl -LiteralPath $keyFile
    $keyAcl.SetAccessRuleProtection($true, $false)
    foreach ($rule in @($keyAcl.Access)) {
        $keyAcl.RemoveAccessRuleSpecific($rule) | Out-Null
    }
    $keyAcl.SetAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
        [System.Security.Principal.SecurityIdentifier]::new('S-1-5-18'),
        [System.Security.AccessControl.FileSystemRights]::FullControl,
        [System.Security.AccessControl.AccessControlType]::Allow))
    $keyAcl.SetAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
        [System.Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'),
        [System.Security.AccessControl.FileSystemRights]::FullControl,
        [System.Security.AccessControl.AccessControlType]::Allow))
    $keyAcl.SetAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
        $identity,
        [System.Security.AccessControl.FileSystemRights]::Read,
        [System.Security.AccessControl.AccessControlType]::Allow))
    Set-Acl -LiteralPath $keyFile -AclObject $keyAcl

    $ecdsa = [System.Security.Cryptography.ECDsaCng]::new($key)
    try {
        $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
            "CN=FuseCP Server CA $authorityId",
            $ecdsa,
            [System.Security.Cryptography.HashAlgorithmName]::SHA256)
        $request.CertificateExtensions.Add(
            [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new(
                $true, $false, 0, $true))
        $request.CertificateExtensions.Add(
            [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
                [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyCertSign -bor
                [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::CrlSign,
                $true))
        $request.CertificateExtensions.Add(
            [System.Security.Cryptography.X509Certificates.X509SubjectKeyIdentifierExtension]::new(
                $request.PublicKey, $false))
        $certificate = $request.CreateSelfSigned(
            [DateTimeOffset]::UtcNow.AddMinutes(-5),
            [DateTimeOffset]::UtcNow.AddYears(10))
    }
    finally {
        $ecdsa.Dispose()
    }

    New-Item -ItemType Directory -Path $authorityDirectory | Out-Null
    $directoryCreated = $true
    $directoryAcl = Get-Acl -LiteralPath $authorityDirectory
    $directoryAcl.SetAccessRuleProtection($true, $false)
    $directoryAcl.SetAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
        [System.Security.Principal.SecurityIdentifier]::new('S-1-5-18'),
        [System.Security.AccessControl.FileSystemRights]::FullControl,
        [System.Security.AccessControl.InheritanceFlags]::ContainerInherit -bor
        [System.Security.AccessControl.InheritanceFlags]::ObjectInherit,
        [System.Security.AccessControl.PropagationFlags]::None,
        [System.Security.AccessControl.AccessControlType]::Allow))
    $directoryAcl.SetAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
        [System.Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'),
        [System.Security.AccessControl.FileSystemRights]::FullControl,
        [System.Security.AccessControl.InheritanceFlags]::ContainerInherit -bor
        [System.Security.AccessControl.InheritanceFlags]::ObjectInherit,
        [System.Security.AccessControl.PropagationFlags]::None,
        [System.Security.AccessControl.AccessControlType]::Allow))
    $directoryAcl.SetAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
        $signerSid,
        [System.Security.AccessControl.FileSystemRights]::ReadAndExecute,
        [System.Security.AccessControl.InheritanceFlags]::ContainerInherit -bor
        [System.Security.AccessControl.InheritanceFlags]::ObjectInherit,
        [System.Security.AccessControl.PropagationFlags]::None,
        [System.Security.AccessControl.AccessControlType]::Allow))
    $directoryAcl.SetAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
        $enterpriseSid,
        [System.Security.AccessControl.FileSystemRights]::ReadAndExecute,
        [System.Security.AccessControl.InheritanceFlags]::ContainerInherit -bor
        [System.Security.AccessControl.InheritanceFlags]::ObjectInherit,
        [System.Security.AccessControl.PropagationFlags]::None,
        [System.Security.AccessControl.AccessControlType]::Allow))
    Set-Acl -LiteralPath $authorityDirectory -AclObject $directoryAcl

    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    try {
        $store.Add($certificate)
        $storeAdded = $true
    }
    finally {
        $store.Close()
    }

    [System.IO.File]::WriteAllText($thumbprintPath, $certificate.Thumbprint, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllBytes(
        $publicCertificatePath,
        $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))

    Write-Output "Server CA thumbprint: $($certificate.Thumbprint)"
    Write-Output "Server CA subject: $($certificate.Subject)"
    Write-Output "Public certificate: $publicCertificatePath"
    Write-Output "Signer service granted CA key access: $signerIdentity"
    Write-Output "Enterprise identity granted read-only access to public CA metadata: $EnterpriseIdentity"
}
catch {
    $primaryError = $_
    if ($storeAdded) {
        $cleanupStore = [System.Security.Cryptography.X509Certificates.X509Store]::new(
            [System.Security.Cryptography.X509Certificates.StoreName]::My,
            [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
        $cleanupStore.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        try {
            $cleanupStore.Remove($certificate)
        }
        finally {
            $cleanupStore.Close()
        }
    }

    if (Test-Path -LiteralPath $thumbprintPath) {
        Remove-Item -LiteralPath $thumbprintPath
    }
    if (Test-Path -LiteralPath $publicCertificatePath) {
        Remove-Item -LiteralPath $publicCertificatePath
    }
    if ($directoryCreated) {
        [System.IO.Directory]::Delete($authorityDirectory)
    }
    if ($key) {
        $key.Delete()
    }

    throw $primaryError
}
finally {
    if ($certificate) {
        $certificate.Dispose()
    }
    if ($key) {
        $key.Dispose()
    }
}
