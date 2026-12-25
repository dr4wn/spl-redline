[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)] [string] $SitePath,
    [Parameter(Mandatory)] [string] $RuntimeIdentity,
    [string] $DeploymentIdentity
)
$ErrorActionPreference = 'Stop'
$root = Get-Item -LiteralPath $SitePath -Force
if ($root -isnot [IO.DirectoryInfo] -or !$root.Parent -or
    ($root.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected a dedicated non-root web directory without links.'
}
if ((Get-ChildItem -LiteralPath $root.FullName -Force | Select-Object -First 1) -and
    !(Test-Path -LiteralPath (Join-Path $root.FullName 'SplRedline.Web.dll') -PathType Leaf)) {
    throw 'Expected an empty directory or a published SPL Redline web bundle.'
}

# Inheritance cannot secure protected descendants or override explicit grants.
function Get-WebChildren([string] $Directory) {
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Link at $($item.FullName)" }
        $child = Get-Acl -LiteralPath $item.FullName
        if ($child.AreAccessRulesProtected -or $child.GetAccessRules($true, $false, [Security.Principal.SecurityIdentifier]).Count) {
            throw "Review custom permissions at $($item.FullName)"
        }
        $item
        if ($item.PSIsContainer) { Get-WebChildren $item.FullName }
    }
}
$children = @(Get-WebChildren $root.FullName)
$acl = Get-Acl -LiteralPath $root.FullName
$rights = @{ 'S-1-5-18' = 'FullControl'; 'S-1-5-32-544' = 'FullControl' }
$sidType = [Security.Principal.SecurityIdentifier]
$runtime = [Security.Principal.NTAccount]::new($RuntimeIdentity).Translate($sidType)
$rights.Add($runtime.Value, 'ReadAndExecute')
if ($DeploymentIdentity) {
    $operatorSid = [Security.Principal.NTAccount]::new($DeploymentIdentity).Translate($sidType)
    if ($operatorSid.Value -ne $acl.GetOwner($sidType).Value) { throw 'Deployment account must own the directory.' }
    $rights.Add($operatorSid.Value, 'Modify')
}
$desired = [Security.AccessControl.DirectorySecurity]::new()
$desired.SetAccessRuleProtection($true, $false)
foreach ($sid in ($rights.Keys | Sort-Object)) {
    $desired.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        [Security.Principal.SecurityIdentifier]::new($sid), $rights[$sid],
        'ContainerInherit, ObjectInherit', 'None', 'Allow'))
}
$target = $desired.GetSecurityDescriptorSddlForm('Access')
# Windows may retain the auto-inherited marker on a protected DACL.
if (($acl.GetSecurityDescriptorSddlForm('Access') -replace '^D:PAI', 'D:P') -ne $target) {
    if (!$PSCmdlet.ShouldProcess($root.FullName, 'Replace web permissions')) { return }
    $root.SetAccessControl($desired)
}
foreach ($item in (@($root) + $children)) {
    $actual = Get-Acl -LiteralPath $item.FullName
    $rules = $actual.GetAccessRules($true, $true, $sidType)
    if ($rules.Count -ne $rights.Count) { throw "Unexpected ACL at $($item.FullName)" }
    foreach ($rule in $rules) {
        $id = $rule.IdentityReference.Value
        $expected = [Security.AccessControl.FileSystemRights] $rights[$id]
        if (!$rights.ContainsKey($id) -or $rule.AccessControlType -ne 'Allow' -or
            $rule.FileSystemRights -ne ($expected -bor [Security.AccessControl.FileSystemRights]::Synchronize)) {
            throw "Unexpected permissions at $($item.FullName) for $id"
        }
    }
}
