#requires -RunAsAdministrator
# Use an isolated, disposable VM. Neither start services nor change server configuration.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Helper, [Parameter(Mandatory)][string]$Tests)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$Helper = (Resolve-Path -LiteralPath $Helper).Path
$Tests = (Resolve-Path -LiteralPath $Tests).Path
if ((Get-Service LanmanServer).Status -ne 'Running' -or
    @(Get-SmbShare | Where-Object { -not $_.Special }).Count) {
    throw 'Requires a running SMB server with no ordinary shares.'
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$name = 'RKRemark' + [guid]::NewGuid().ToString('N')
$path = Join-Path 'C:\' $name
$probe = Join-Path $path 'probe.bin'
$share = $null
$dir = New-Item -ItemType Directory -Path $path
try {
    $acl = Get-Acl -LiteralPath $path
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $identity.User, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    Set-Acl -LiteralPath $path -AclObject $acl
    [IO.File]::WriteAllBytes($probe, [guid]::NewGuid().ToByteArray())
    $before = (Get-FileHash -LiteralPath $probe).Hash
    $share = New-SmbShare -Name $name -Path $path -Description 'RK original' -ReadAccess $identity.Name
    $rules = @(Get-SmbShareAccess -Name $name)
    if ($rules.Count -ne 1 -or $rules[0].AccessRight -ne 'Read' -or $rules[0].AccessControlType -ne 'Allow' -or
        ([Security.Principal.NTAccount]::new($rules[0].AccountName)).Translate([Security.Principal.SecurityIdentifier]) -ne $identity.User) {
        throw 'Unexpected fixture access.'
    }
    & $Tests --smb-windows-remark $Helper $name $path
    if ($LASTEXITCODE) { throw 'Windows SMB remark transaction failed.' }
    if ((Get-SmbShare -Name $name).Description -ne 'RK original' -or
        (Get-FileHash -LiteralPath $probe).Hash -ne $before) { throw 'Fixture changed.' }
    if ((Get-FileHash -LiteralPath "\\localhost\$name\probe.bin").Hash -ne $before) { throw 'SMB read mismatch.' }
    Write-Output 'PASS SMB loopback read and preserved probe.'
}
finally {
    if ($null -ne $share) {
        $actual = Get-SmbShare -Name $name
        if ($actual.Path -cne $path -or $actual.Description -notin 'RK original', 'RK changed') {
            throw 'Fixture ownership changed. Inspect the share manually.'
        }
        Remove-SmbShare -InputObject $actual -Force -Confirm:$false
    }
    if ($dir.FullName -cne $path -or $path -cnotmatch '^C:\\RKRemark[a-f0-9]{32}$' -or
        (Get-Item -LiteralPath $path).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected fixture directory.'
    }
    if (Test-Path -LiteralPath $probe) { Remove-Item -LiteralPath $probe }
    [IO.Directory]::Delete($path, $false)
    if (@(Get-SmbShare | Where-Object Name -eq $name).Count -or (Test-Path -LiteralPath $path)) {
        throw 'Fixture cleanup failed.'
    }
    Write-Output 'PASS temporary share and directory removed.'
}
