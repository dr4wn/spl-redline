[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [AllowEmptyCollection()]
    [string[]] $RuntimeList,
    [ValidateRange(1, 99)]
    [int] $MajorVersion = 10
)

$runtimePrefix = [Regex]::Escape("Microsoft.AspNetCore.App $MajorVersion.")
return [bool] ($RuntimeList -match "^$runtimePrefix")
