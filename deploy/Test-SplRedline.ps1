[CmdletBinding()]
param(
    [Parameter(Mandatory)] [uri] $BaseUri,
    [uri] $HttpUri
)

$ErrorActionPreference = 'Stop'
if ($BaseUri.Scheme -ne 'https') { throw 'BaseUri must use https.' }

function Get-Response([uri] $Uri) {
    try {
        return Invoke-WebRequest -Uri $Uri -UseBasicParsing -MaximumRedirection 0
    }
    catch {
        if ($_.Exception.Response) {
            $response = $_.Exception.Response
            $content = ''
            $stream = $response.GetResponseStream()
            if ($stream) {
                try {
                    $reader = New-Object IO.StreamReader($stream)
                    try { $content = $reader.ReadToEnd() }
                    finally { $reader.Dispose() }
                }
                finally { $stream.Dispose() }
            }
            return [pscustomobject]@{
                StatusCode = [int] $response.StatusCode
                Content = $content
                Headers = $response.Headers
            }
        }
        throw
    }
}

function Require-Header($Response, [string] $Name, [string] $Pattern) {
    $value = [string] $Response.Headers[$Name]
    if ($value -notmatch $Pattern) { throw "$Name missing or invalid: '$value'." }
}

$health = Get-Response ([uri]::new($BaseUri, '/health'))
if ([int] $health.StatusCode -ne 200 -or ([string] $health.Content).Trim() -ne 'Healthy') {
    throw "/health failed: $([int] $health.StatusCode) $($health.Content)"
}

$login = Get-Response ([uri]::new($BaseUri, '/account/login'))
if ([int] $login.StatusCode -ne 200) { throw "/account/login returned $([int] $login.StatusCode)." }
Require-Header $login 'Strict-Transport-Security' 'max-age='
Require-Header $login 'Content-Security-Policy' "default-src 'self'"
Require-Header $login 'X-Content-Type-Options' '^nosniff$'
Require-Header $login 'Referrer-Policy' '^no-referrer$'
if ($login.Headers['X-Powered-By']) { throw 'X-Powered-By must not be exposed.' }
if ($login.Headers['Server']) { throw 'Server must not be exposed.' }

if ($HttpUri) {
    if ($HttpUri.Scheme -ne 'http') { throw 'HttpUri must use http.' }
    $http = Get-Response $HttpUri
    if ([int] $http.StatusCode -notin 301, 302, 307, 308) { throw "HTTP endpoint did not redirect: $([int] $http.StatusCode)." }
    $target = $null
    if (-not [uri]::TryCreate([string] $http.Headers['Location'], [UriKind]::Absolute, [ref] $target) -or
        $target.Scheme -ne 'https' -or $target.UserInfo -or
        $target.IdnHost -ne $BaseUri.IdnHost -or $target.Port -ne $BaseUri.Port) {
        throw "Expected HTTP redirect to https://$($BaseUri.Authority)."
    }
}

Write-Host "PASS: $BaseUri health, login and security headers."
Write-Warning 'This smoke test does not verify authentication, workflow, audit, session persistence or rollback. Complete REHEARSAL.md.'
