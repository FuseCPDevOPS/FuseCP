#Requires -Version 7.0
#Requires -RunAsAdministrator

param(
    [Parameter(Mandatory = $true)][long]$SiteId,
    [Parameter(Mandatory = $true)][string]$HostName,
    [Parameter(Mandatory = $true)][int]$Port,
    [Parameter(Mandatory = $true)][string]$Thumbprint,
    [string]$PreviousThumbprint
)

$ErrorActionPreference = 'Stop'
if ($Thumbprint -notmatch '^[A-Fa-f0-9]{40}$' -or
    ($PreviousThumbprint -and $PreviousThumbprint -notmatch '^[A-Fa-f0-9]{40}$') -or
    $Port -lt 1 -or $Port -gt 65535 -or
    [Uri]::CheckHostName($HostName) -ne [UriHostNameType]::Dns) {
    throw 'Invalid Portal certificate binding parameters.'
}

$store = [System.Security.Cryptography.X509Certificates.X509Store]::new(
    [System.Security.Cryptography.X509Certificates.StoreName]::My,
    [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
try {
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
    $certificates = $store.Certificates.Find(
        [System.Security.Cryptography.X509Certificates.X509FindType]::FindByThumbprint,
        $Thumbprint, $false)
    if ($certificates.Count -ne 1) {
        throw 'The issued certificate was not found uniquely in LocalMachine\My.'
    }
    $certificate = $certificates[0]
    if (-not $certificate.HasPrivateKey -or
        -not $certificate.MatchesHostname($HostName, $false, $false) -or
        $certificate.NotBefore.ToUniversalTime() -gt [DateTime]::UtcNow -or
        $certificate.NotAfter.ToUniversalTime() -le [DateTime]::UtcNow) {
        throw 'The issued certificate does not contain a valid private key and Portal hostname.'
    }
    $chain = [System.Security.Cryptography.X509Certificates.X509Chain]::new()
    try {
        $chain.ChainPolicy.ApplicationPolicy.Add(
            [System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1'))
        if (-not $chain.Build($certificate)) {
            throw 'The issued Portal certificate chain could not be validated.'
        }
    }
    finally { $chain.Dispose() }

    Add-Type -Path (Join-Path $env:SystemRoot 'System32\inetsrv\Microsoft.Web.Administration.dll')
    $manager = [Microsoft.Web.Administration.ServerManager]::new()
    try {
        $site = @($manager.Sites | Where-Object Id -eq $SiteId)
        if ($site.Count -ne 1) { throw "Portal IIS site $SiteId was not found uniquely." }
        $bindings = @($site[0].Bindings | Where-Object {
            $_.Protocol -eq 'https' -and $_.EndPoint.Port -eq $Port -and
            [string]::Equals($_.Host, $HostName, [StringComparison]::OrdinalIgnoreCase)
        })
        if ($bindings.Count -ne 1) {
            throw 'The expected Portal HTTPS binding was not found uniquely.'
        }
        $binding = $bindings[0]
        $current = if ($binding.CertificateHash) {
            [Convert]::ToHexString($binding.CertificateHash)
        } else { '' }
        if ($current -and -not [string]::Equals($current, $Thumbprint, [StringComparison]::OrdinalIgnoreCase) -and
            (-not $PreviousThumbprint -or
             -not [string]::Equals($current, $PreviousThumbprint, [StringComparison]::OrdinalIgnoreCase))) {
            throw 'The Portal binding has changed since issuance; refusing to replace its certificate.'
        }
        $binding.CertificateHash = $certificate.GetCertHash()
        $binding.CertificateStoreName = 'My'
        $binding.SslFlags = $binding.SslFlags -bor [Microsoft.Web.Administration.SslFlags]::Sni
        $manager.CommitChanges()
    }
    finally { $manager.Dispose() }

    $verification = [Microsoft.Web.Administration.ServerManager]::new()
    try {
        $site = @($verification.Sites | Where-Object Id -eq $SiteId)
        if ($site.Count -ne 1) { throw 'Portal IIS site disappeared after updating the binding.' }
        $bindings = @($site[0].Bindings | Where-Object {
            $_.Protocol -eq 'https' -and $_.EndPoint.Port -eq $Port -and
            [string]::Equals($_.Host, $HostName, [StringComparison]::OrdinalIgnoreCase)
        })
        if ($bindings.Count -ne 1 -or -not $bindings[0].CertificateHash -or
            [Convert]::ToHexString($bindings[0].CertificateHash) -ne $Thumbprint.ToUpperInvariant()) {
            throw 'Portal IIS certificate binding could not be verified after updating it.'
        }
    }
    finally { $verification.Dispose() }
}
finally { $store.Dispose() }
