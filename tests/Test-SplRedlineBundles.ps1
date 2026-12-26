$ErrorActionPreference = 'Stop'
$verify = Join-Path $PSScriptRoot '../deploy/Test-SplRedlineBundles.ps1'
$directory = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
$manifest = Join-Path $directory.FullName 'SHA256SUMS'

function Assert-Rejected([string[]] $Lines, [string] $Reason) {
    Set-Content -LiteralPath $manifest -Value $Lines -Encoding ASCII
    try {
        & $verify -Directory $directory.FullName -Version 1.2.3
    }
    catch {
        if ($_.Exception.Message.Contains($Reason)) { return }
        throw
    }
    throw "Expected failure containing '$Reason'."
}

try {
    $lines = foreach ($kind in 'cli', 'ops', 'web') {
        $name = "spl-redline-1.2.3-$kind.zip"
        $path = Join-Path $directory.FullName $name
        Set-Content -LiteralPath $path -Value $kind
        $digest = (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
        "$digest  $name"
    }
    Set-Content -LiteralPath $manifest -Value $lines -Encoding ASCII
    $result = @(& $verify -Directory $directory.FullName -Version 1.2.3)
    if ($result.Count -ne 3) { throw 'Expected all three hashes.' }

    Assert-Rejected ($lines + $lines[0]) 'exactly three'
    Assert-Rejected $lines[0,0,2] 'one SHA256SUMS entry'
    Assert-Rejected ($lines -replace '1\.2\.3-web', '2.0.0-web') 'one SHA256SUMS entry'
    Assert-Rejected ($lines -replace '  spl-', '  ../spl-') 'one SHA256SUMS entry'
    Add-Content -LiteralPath $path -Value 'changed'
    Assert-Rejected $lines 'SHA-256 mismatch'
    Remove-Item -LiteralPath $path
    Assert-Rejected $lines 'Missing bundle'
    Write-Output 'Bundle checks passed.'
}
finally {
    Remove-Item -LiteralPath $directory.FullName -Recurse -Force
}
