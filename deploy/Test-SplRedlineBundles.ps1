[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9.+-]*\z')]
    [string] $Version,
    [string] $Directory = '.'
)

$ErrorActionPreference = 'Stop'
$manifest = Join-Path $Directory 'SHA256SUMS'
$lines = @(Get-Content -LiteralPath $manifest)
$bundles = 'web', 'cli', 'ops'
if ($lines.Count -ne $bundles.Count) { throw 'Expected exactly three entries in SHA256SUMS.' }

$verified = foreach ($bundle in $bundles) {
    $name = "spl-redline-$Version-$bundle.zip"
    $pattern = '^([0-9a-fA-F]{64})  ' + [regex]::Escape($name) + '$'
    $entries = @($lines -cmatch $pattern)
    if ($entries.Count -ne 1) { throw "Expected one SHA256SUMS entry for $name." }

    $path = Join-Path $Directory $name
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing bundle $name." }
    $hash = Get-FileHash -LiteralPath $path -Algorithm SHA256
    if ($hash.Hash -ne $entries[0].Substring(0, 64)) { throw "SHA-256 mismatch for $name." }
    $hash
}
$verified
