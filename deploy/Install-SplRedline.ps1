#Requires -RunAsAdministrator
#Requires -Modules WebAdministration
<#
  One-time IIS setup for SPL Redline on Windows Server or Windows 10/11 with IIS.

  Prerequisites:
  - IIS and ASP.NET Core Hosting Bundle for .NET 10
  - a hostname-valid certificate with a private key in LocalMachine\My
  - SQL Server reachable with certificate validation
  - the database migrated and the runtime login provisioned

  The runtime connection string is written through Microsoft.Web.Administration. It is not passed to appcmd or
  printed. It remains in applicationHost.config, protected by that file's Windows ACL unless the operator separately
  configures IIS configuration encryption.
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
param(
    [Parameter(Mandatory)] [string] $CertificateThumbprint,
    [Parameter(Mandatory)] [string] $AppConnectionString,
    [Parameter(Mandatory)] [string] $HostName,
    [string] $SiteName = 'spl-redline',
    [int] $Port = 443,
    [string] $SitePath = 'C:\inetpub\spl-redline',
    [string] $KeyPath = 'C:\inetpub\spl-redline-keys',
    [string] $AppPoolAclIdentity,
    [string] $DeploymentIdentity,
    [switch] $SkipAppPoolIdentityConfiguration,
    [switch] $SkipAppPoolRestart
)

$ErrorActionPreference = 'Stop'
Import-Module WebAdministration

function Resolve-DeploymentPath([string] $Path, [string] $Name) {
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    $root = [IO.Path]::GetPathRoot($full).TrimEnd('\')
    if (-not $full -or $full -eq $root) { throw "$Name must not be a drive root." }
    return $full
}

function Set-AppPoolEnvironment([string] $PoolName, [hashtable] $Values) {
    $assembly = Join-Path $env:windir 'System32\inetsrv\Microsoft.Web.Administration.dll'
    if (-not (Test-Path -LiteralPath $assembly)) { throw "Missing IIS administration assembly: $assembly" }
    if (-not ('Microsoft.Web.Administration.ServerManager' -as [type])) { Add-Type -Path $assembly }

    $manager = [Microsoft.Web.Administration.ServerManager]::new()
    try {
        $config = $manager.GetApplicationHostConfiguration()
        $section = $config.GetSection('system.applicationHost/applicationPools')
        $pool = $section.GetCollection() | Where-Object {
            [string] $_.GetAttributeValue('name') -eq $PoolName
        } | Select-Object -First 1
        if (-not $pool) { throw "IIS application pool $PoolName was not found." }

        $variables = $pool.GetCollection('environmentVariables')
        foreach ($entry in $Values.GetEnumerator()) {
            $item = $variables | Where-Object {
                [string] $_.GetAttributeValue('name') -eq [string] $entry.Key
            } | Select-Object -First 1
            if (-not $item) {
                $item = $variables.CreateElement('add')
                $item.SetAttributeValue('name', [string] $entry.Key)
                # IIS validates required attributes when the element enters the collection.
                $item.SetAttributeValue('value', [string] $entry.Value)
                $variables.Add($item) | Out-Null
            }
            else {
                $item.SetAttributeValue('value', [string] $entry.Value)
            }
        }
        $manager.CommitChanges()
    }
    finally {
        $manager.Dispose()
    }
}

function Set-IisSite(
    [string] $Name,
    [string] $PoolName,
    [string] $PhysicalPath,
    [string] $BindingInformation,
    [Security.Cryptography.X509Certificates.X509Certificate2] $Certificate
) {
    $assembly = Join-Path $env:windir 'System32\inetsrv\Microsoft.Web.Administration.dll'
    if (-not ('Microsoft.Web.Administration.ServerManager' -as [type])) { Add-Type -Path $assembly }

    $manager = [Microsoft.Web.Administration.ServerManager]::new()
    try {
        $site = $manager.Sites | Where-Object Name -eq $Name | Select-Object -First 1
        if (-not $site) {
            $site = $manager.Sites.Add($Name, 'https', $BindingInformation, $PhysicalPath)
        }

        $application = $site.Applications['/']
        $application.ApplicationPoolName = $PoolName
        $application.VirtualDirectories['/'].PhysicalPath = $PhysicalPath
        $site.ServerAutoStart = $true

        $binding = $site.Bindings | Where-Object {
            $_.Protocol -eq 'https' -and $_.BindingInformation -eq $BindingInformation
        } | Select-Object -First 1
        if (-not $binding) { $binding = $site.Bindings.Add($BindingInformation, 'https') }
        $binding.SslFlags = 1
        $binding.CertificateHash = $Certificate.GetCertHash()
        $binding.CertificateStoreName = 'My'
        $manager.CommitChanges()
    }
    finally {
        $manager.Dispose()
    }
}

if ([string]::IsNullOrWhiteSpace($HostName) -or $HostName -match '[/\\:]') {
    throw 'HostName must be a DNS hostname without a scheme, path or port.'
}
if ($Port -lt 1 -or $Port -gt 65535) { throw 'Port must be between 1 and 65535.' }

$SitePath = Resolve-DeploymentPath $SitePath 'SitePath'
$KeyPath = Resolve-DeploymentPath $KeyPath 'KeyPath'
if ($SitePath -eq $KeyPath -or $SitePath.StartsWith("$KeyPath\", 'OrdinalIgnoreCase') -or
    $KeyPath.StartsWith("$SitePath\", 'OrdinalIgnoreCase')) { throw 'SitePath and KeyPath must be separate directories.' }
if ([string]::IsNullOrWhiteSpace($AppPoolAclIdentity)) { $AppPoolAclIdentity = "IIS AppPool\$SiteName" }

$thumbprint = ($CertificateThumbprint -replace '\s', '').ToUpperInvariant()
$certificate = Get-Item -LiteralPath "Cert:\LocalMachine\My\$thumbprint" -ErrorAction SilentlyContinue
if (-not $certificate) { throw "No certificate $thumbprint in LocalMachine\My." }
if (-not $certificate.HasPrivateKey) { throw "Certificate $thumbprint has no private key." }
if ($certificate.NotAfter -le (Get-Date).AddDays(14)) { throw "Certificate $thumbprint expires within 14 days." }

$connection = [System.Data.SqlClient.SqlConnectionStringBuilder]::new($AppConnectionString)
if ([string]::IsNullOrWhiteSpace($connection.DataSource) -or [string]::IsNullOrWhiteSpace($connection.InitialCatalog)) {
    throw 'AppConnectionString must name a SQL Server and database.'
}
if (-not $connection.Encrypt -or $connection.TrustServerCertificate) {
    throw 'Production SQL must use Encrypt=True;TrustServerCertificate=False with a trusted, hostname-valid certificate.'
}

if (-not (Get-WebGlobalModule -Name AspNetCoreModuleV2 -ErrorAction SilentlyContinue)) {
    throw 'AspNetCoreModuleV2 is not installed. Install or repair the ASP.NET Core Hosting Bundle for .NET 10.'
}
$runtimes = & dotnet --list-runtimes
$dotnetExitCode = $LASTEXITCODE
$hasRequiredRuntime = $false
if ($dotnetExitCode -eq 0) {
    $hasRequiredRuntime = & (Join-Path $PSScriptRoot 'Test-AspNetCoreRuntime.ps1') -RuntimeList @($runtimes)
}
if (-not $hasRequiredRuntime) {
    throw 'Microsoft.AspNetCore.App 10.x is not installed.'
}

if (-not $PSCmdlet.ShouldProcess("IIS site $SiteName", 'Create or update application pool, HTTPS binding and protected settings')) {
    return
}

foreach ($dir in $SitePath, $KeyPath) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }

if ($SkipAppPoolIdentityConfiguration) {
    $assembly = Join-Path $env:windir 'System32\inetsrv\Microsoft.Web.Administration.dll'
    if (-not ('Microsoft.Web.Administration.ServerManager' -as [type])) { Add-Type -Path $assembly }
    $poolManager = [Microsoft.Web.Administration.ServerManager]::new()
    try {
        if (-not ($poolManager.ApplicationPools | Where-Object Name -eq $SiteName | Select-Object -First 1)) {
            throw "Caller-managed IIS application pool was not found: $SiteName"
        }
    }
    finally { $poolManager.Dispose() }
}
else {
    if (-not (Test-Path "IIS:\AppPools\$SiteName")) { New-WebAppPool -Name $SiteName | Out-Null }
    $poolPath = "IIS:\AppPools\$SiteName"
    Set-ItemProperty $poolPath -Name managedRuntimeVersion -Value ''
    Set-ItemProperty $poolPath -Name processModel.identityType -Value ApplicationPoolIdentity
    Set-ItemProperty $poolPath -Name processModel.loadUserProfile -Value $true
    Set-ItemProperty $poolPath -Name startMode -Value AlwaysRunning
}

& icacls $KeyPath /inheritance:r /grant:r "${AppPoolAclIdentity}:(OI)(CI)M" '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Failed to set the Data Protection key ACL on $KeyPath." }
& (Join-Path $PSScriptRoot 'Set-SplRedlineWebAcl.ps1') -SitePath $SitePath `
    -RuntimeIdentity $AppPoolAclIdentity -DeploymentIdentity $DeploymentIdentity

Set-AppPoolEnvironment $SiteName @{
    'ASPNETCORE_ENVIRONMENT'  = 'Production'
    'AllowedHosts'             = $HostName
    'ConnectionStrings__App'  = $AppConnectionString
    'DataProtection__KeyPath' = $KeyPath
}

$bindingInformation = "*:${Port}:${HostName}"
Set-IisSite -Name $SiteName -PoolName $SiteName -PhysicalPath $SitePath `
    -BindingInformation $bindingInformation -Certificate $certificate

if (Test-Path -LiteralPath (Join-Path $SitePath 'SplRedline.Web.dll')) {
    if (-not $SkipAppPoolRestart) {
        Restart-WebAppPool -Name $SiteName
        if ((Get-Website | Where-Object Name -eq $SiteName | Select-Object -First 1).State -ne 'Started') {
            Start-Website -Name $SiteName
        }
    }
}
else {
    Write-Warning "IIS is configured, but no web bundle is deployed at $SitePath yet."
}

Write-Host "IIS site $SiteName is configured at https://${HostName}:$Port/. Deploy the verified web ZIP, then run Test-SplRedline.ps1 and complete REHEARSAL.md."
