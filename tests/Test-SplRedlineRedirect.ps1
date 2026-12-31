$ErrorActionPreference = 'Stop'
$smoke = Join-Path $PSScriptRoot '../deploy/Test-SplRedline.ps1'

function Invoke-WebRequest {
    param([uri] $Uri, [switch] $UseBasicParsing, [int] $MaximumRedirection)
    if ($Uri.Scheme -eq 'http') {
        return [pscustomobject]@{ StatusCode = 308; Headers = @{ Location = $location } }
    }
    return [pscustomobject]@{
        StatusCode = 200
        Content = 'Healthy'
        Headers = @{
            'Strict-Transport-Security' = 'max-age=31536000'
            'Content-Security-Policy' = "default-src 'self'"
            'X-Content-Type-Options' = 'nosniff'
            'Referrer-Policy' = 'no-referrer'
        }
    }
}

$location = 'https://LABELS.example:443/account/login?next=/'
& $smoke -BaseUri https://labels.example -HttpUri http://labels.example
$location = 'https://labels.example:8443/'
& $smoke -BaseUri https://labels.example:8443 -HttpUri http://labels.example

foreach ($location in @(
    'https://other.example/'
    'https://labels.example:8443/'
    'https://user@labels.example/'
    'http://labels.example/'
    '/login'
    ''
)) {
    try {
        & $smoke -BaseUri https://labels.example -HttpUri http://labels.example
    }
    catch {
        if ($_.Exception.Message -like 'Expected HTTP redirect to *') { continue }
        throw
    }
    throw "Accepted invalid Location '$location'."
}
