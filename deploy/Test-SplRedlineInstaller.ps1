#Requires -RunAsAdministrator
#Requires -Modules WebAdministration
<#
Run only on an isolated, already configured IIS target in a maintenance window.
Pass the same installer parameters in memory on both passes. This applies real changes.
Use -DeploymentIdentity in the installer arguments to retain a named web directory owner
as a deployer. All other non-administrative web grants are replaced by runtime RX.
#>
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)] [hashtable] $InstallerParameters)
$ErrorActionPreference = 'Stop'
foreach ($key in 'SiteName','SitePath','KeyPath','HostName','CertificateThumbprint','AppConnectionString') {
    if (!$InstallerParameters[$key]) { throw "Missing installer parameter $key." }
}
if ($InstallerParameters.WhatIf -or $InstallerParameters.Confirm) { throw 'Use the outer command for confirmation.' }
$name = $InstallerParameters.SiteName
$port = if ($InstallerParameters.Port) { $InstallerParameters.Port } else { 443 }
$uri = [uri] "https://$($InstallerParameters.HostName):$port/"
$config = Join-Path $env:windir 'System32\inetsrv\config\applicationHost.config'
Import-Module WebAdministration
if (!(Get-Website | Where-Object Name -eq $name)) { throw 'Expected an existing rehearsal site.' }

function Get-UnrelatedIisState {
    [xml]$document = Get-Content -LiteralPath $config -Raw
    foreach ($element in $document.SelectNodes('/configuration/system.applicationHost/sites/site | /configuration/system.applicationHost/applicationPools/add')) {
        if ($element.GetAttribute('name') -ne $name) { $element.OuterXml }
    }
}

function Get-InstallerState {
    (Get-FileHash -LiteralPath $config).Hash
    foreach ($path in $InstallerParameters.SitePath, $InstallerParameters.KeyPath) {
        (Get-Acl -LiteralPath $path).Sddl
        Get-ChildItem -LiteralPath $path -Recurse -Force | Sort-Object FullName | ForEach-Object {
            $_.FullName + (Get-Acl -LiteralPath $_.FullName).Sddl
        }
    }
}

if (!$PSCmdlet.ShouldProcess($name, 'Apply IIS installer twice and verify settings')) { return }
$unrelated = (Get-UnrelatedIisState) -join [Environment]::NewLine
foreach ($pass in 1,2) {
    & (Join-Path $PSScriptRoot 'Install-SplRedline.ps1') @InstallerParameters
    if (((Get-UnrelatedIisState) -join [Environment]::NewLine) -cne $unrelated) {
        throw "An unrelated site or pool changed on pass $pass."
    }
    & (Join-Path $PSScriptRoot 'Test-SplRedline.ps1') -BaseUri $uri
    $state = (Get-InstallerState) -join [Environment]::NewLine
    if ($pass -eq 1) { $first = $state }
    elseif ($first -cne $state) { throw 'IIS configuration or filesystem security changed on pass two.' }
}
Write-Host 'PASS: stable IIS configuration and ACLs, unrelated sites and pools unchanged, both smoke tests passed.'
