param(
    [Parameter(Mandatory)]
    [string] $FilePath,
    [Parameter(Mandatory)]
    [string[]] $ArgumentList,
    [Parameter(Mandatory)]
    [string] $WorkingDirectory,
    [Parameter(Mandatory)]
    [string] $OutputLog,
    [Parameter(Mandatory)]
    [string] $ErrorLog,
    [ValidateRange(1, 3600)]
    [int] $ProgressIntervalSeconds = 15
)

$ErrorActionPreference = 'Stop'
$process = Start-Process -FilePath $FilePath -ArgumentList $ArgumentList `
    -WorkingDirectory $WorkingDirectory -NoNewWindow -PassThru `
    -RedirectStandardOutput $OutputLog -RedirectStandardError $ErrorLog
$elapsed = [Diagnostics.Stopwatch]::StartNew()
$lastProgress = [TimeSpan]::Zero
try {
    while (!$process.WaitForExit(1000)) {
        if (($elapsed.Elapsed - $lastProgress).TotalSeconds -lt $ProgressIntervalSeconds) {
            continue
        }
        $lastProgress = $elapsed.Elapsed
        $latest = @(Get-Content -LiteralPath $OutputLog -Tail 1 -ErrorAction Stop)
        $line = if ($latest.Count -gt 0) { "$($latest[-1])".Trim() } else { '' }
        if ($line.Length -gt 300) { $line = $line.Substring(0, 300) + '...' }
        Write-Host ("Release build running ({0:mm\:ss}): {1}" -f $elapsed.Elapsed, $line)
    }

    $process.WaitForExit()
    Get-Content -LiteralPath $OutputLog
    Get-Content -LiteralPath $ErrorLog
    if ($process.ExitCode -ne 0) {
        throw "Release build failed (exit $($process.ExitCode))."
    }
}
finally {
    if (!$process.HasExited) {
        $process.Kill($true)
        $process.WaitForExit()
    }
    $process.Dispose()
}
