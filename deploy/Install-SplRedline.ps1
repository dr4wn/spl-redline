#Requires -RunAsAdministrator
#Requires -Modules WebAdministration
<#
  One-time IIS setup for spl-redline on Windows (Server or 10/11 with IIS).
  Prerequisites: IIS with the ASP.NET Core Hosting Bundle for .NET 10, SQL Server reachable from this machine,
  database migrated with `spl-redline migrate`.

  Creates an app pool (no managed code, ApplicationPoolIdentity, user profile loaded), a site with an HTTPS binding
  on an existing certificate, a key folder that only the pool can read, and the pool's environment variables.
  Secrets go into applicationHost.config, outside the site folder, never into web.config.
#>
param(
    [Parameter(Mandatory)] [string] $CertificateThumbprint,
    [Parameter(Mandatory)] [string] $AppConnectionString,
    [string] $SiteName = 'spl-redline',
    [string] $HostName = '',
    [int] $Port = 443,
    [string] $SitePath = 'C:\inetpub\spl-redline',
    [string] $KeyPath = 'C:\inetpub\spl-redline-keys'
)
$ErrorActionPreference = 'Stop'
Import-Module WebAdministration
$appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'

if (-not (Get-ChildItem Cert:\LocalMachine\My | Where-Object Thumbprint -eq $CertificateThumbprint)) {
    throw "No certificate $CertificateThumbprint in LocalMachine\My."
}

foreach ($dir in $SitePath, $KeyPath) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }

if (-not (Test-Path "IIS:\AppPools\$SiteName")) { New-WebAppPool -Name $SiteName | Out-Null }
$pool = "IIS:\AppPools\$SiteName"
Set-ItemProperty $pool -Name managedRuntimeVersion -Value ''
Set-ItemProperty $pool -Name processModel.identityType -Value ApplicationPoolIdentity
Set-ItemProperty $pool -Name processModel.loadUserProfile -Value $true
Set-ItemProperty $pool -Name startMode -Value AlwaysRunning

# key ring: pool identity modifies, administrators and SYSTEM keep full control, nothing inherited
$identity = "IIS AppPool\$SiteName"
icacls $KeyPath /inheritance:r /grant:r "${identity}:(OI)(CI)M" 'Administrators:(OI)(CI)F' 'SYSTEM:(OI)(CI)F' | Out-Null
icacls $SitePath /grant "${identity}:(OI)(CI)RX" | Out-Null

# environment variables live on the pool in applicationHost.config; remove first so reruns replace values
$vars = @{
    'ASPNETCORE_ENVIRONMENT'  = 'Production'
    'ConnectionStrings__App'  = $AppConnectionString
    'DataProtection__KeyPath' = $KeyPath
}
foreach ($name in $vars.Keys) {
    $value = $vars[$name]
    # appcmd has no escape for a single quote inside a value
    if ($value.Contains("'")) { throw "$name contains a single quote; change the password." }
    # removal fails when the variable is absent; Windows PowerShell 5.1 turns that stderr into a terminating error under Stop
    $ErrorActionPreference = 'Continue'
    & $appcmd set config -section:system.applicationHost/applicationPools "/-[name='$SiteName'].environmentVariables.[name='$name']" /commit:apphost 2>&1 | Out-Null
    $ErrorActionPreference = 'Stop'
    & $appcmd set config -section:system.applicationHost/applicationPools "/+[name='$SiteName'].environmentVariables.[name='$name',value='$value']" /commit:apphost | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "appcmd failed setting $name." }
}

if (-not (Get-Website -Name $SiteName)) {
    # SNI when a host name is given, so other sites can share port 443
    New-Website -Name $SiteName -PhysicalPath $SitePath -ApplicationPool $SiteName -Port $Port -HostHeader $HostName -Ssl `
        -SslFlags $(if ($HostName) { 1 } else { 0 }) | Out-Null
    (Get-WebBinding -Name $SiteName -Protocol https).AddSslCertificate($CertificateThumbprint, 'My')
}
else {
    Write-Warning "Site $SiteName exists; binding and certificate left as they are."
}

Restart-WebAppPool -Name $SiteName
Write-Host "Site $SiteName ready at https://$(if ($HostName) { $HostName } else { 'localhost' }):$Port/. Deploy with the IIS publish profile, then check /health."
