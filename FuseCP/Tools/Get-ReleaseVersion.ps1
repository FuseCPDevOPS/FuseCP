param(
    [Parameter(Mandatory)]
    [string] $Version
)

$ErrorActionPreference = 'Stop'
$pattern = '^(?:v)?(?<major>0|[1-9][0-9]*)\.(?<minor>0|[1-9][0-9]*)\.(?<patch>0|[1-9][0-9]*)(?:-(?<prerelease>(?:0|[1-9][0-9]*|[0-9A-Za-z-]*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9][0-9]*|[0-9A-Za-z-]*[A-Za-z-][0-9A-Za-z-]*))*))?$'
$match = [regex]::Match($Version, $pattern, [System.Text.RegularExpressions.RegexOptions]::CultureInvariant)
if (!$match.Success) {
    throw 'Version must be MAJOR.MINOR.PATCH with an optional SemVer prerelease, for example 2.0.0-beta.1.'
}

$parts = foreach ($name in @('major', 'minor', 'patch')) {
    $number = 0
    if (![int]::TryParse($match.Groups[$name].Value, [ref] $number) -or $number -gt 65534) {
        throw "Version component '$name' must be between 0 and 65534."
    }
    $number
}

$core = $parts -join '.'
$prerelease = $match.Groups['prerelease'].Value
$normalized = if ($prerelease) { "$core-$prerelease" } else { $core }
[pscustomobject]@{
    Version = $normalized
    Tag = "v$normalized"
    FileVersion = "$core.0"
    Prerelease = [bool] $prerelease
}
