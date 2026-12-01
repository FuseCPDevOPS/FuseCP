param(
    [Parameter(Mandatory)]
    [uri] $BaseUri
)

$ErrorActionPreference = 'Stop'
if (!$BaseUri.IsLoopback -or $BaseUri.Scheme -notin @('http', 'https')) {
    throw 'The portal smoke test requires a loopback HTTP or HTTPS URL.'
}

$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$client = [System.Net.Http.HttpClient]::new($handler)
$client.Timeout = [TimeSpan]::FromSeconds(60)
try {
    $uri = $BaseUri
    for ($i = 0; $i -lt 10; $i++) {
        $response = $client.GetAsync($uri).GetAwaiter().GetResult()
        try {
            $status = [int] $response.StatusCode
            if ($status -in @(301, 302, 303, 307, 308)) {
                if ($null -eq $response.Headers.Location) {
                    throw "Portal returned HTTP $status without a redirect location."
                }
                $next = [uri]::new($uri, $response.Headers.Location)
                if ($next.Scheme -ne $BaseUri.Scheme -or $next.Host -ne $BaseUri.Host -or $next.Port -ne $BaseUri.Port) {
                    throw 'Portal redirected outside the requested loopback origin.'
                }
                $uri = $next
                continue
            }
            if ($status -ne 200) {
                throw "Portal returned HTTP $status at $($uri.AbsolutePath)."
            }
            $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if ($body -notmatch '<input\b[^>]*\btype\s*=\s*["'']?password(?:["''\s>/])') {
                throw 'Portal response did not contain a sign-in password field.'
            }
            Write-Output 'Portal IIS sign-in smoke test passed.'
            return
        }
        finally {
            $response.Dispose()
        }
    }
    throw 'Portal exceeded the maximum number of redirects.'
}
finally {
    $client.Dispose()
    $handler.Dispose()
}
