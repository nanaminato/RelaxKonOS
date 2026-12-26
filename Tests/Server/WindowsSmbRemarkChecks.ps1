#requires -RunAsAdministrator
# Use an isolated, disposable VM. Neither start services nor change server configuration.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Helper, [Parameter(Mandatory)][string]$Tests, [switch]$Access)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$Helper = (Resolve-Path -LiteralPath $Helper).Path
$Tests = (Resolve-Path -LiteralPath $Tests).Path
if ((Get-Service LanmanServer).Status -ne 'Running' -or
    @(Get-SmbShare | Where-Object { -not $_.Special }).Count) {
    throw 'Requires a running SMB server with no ordinary shares.'
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$prefix = if ($Access) { 'RKAccess' } else { 'RKRemark' }
$name = $prefix + [guid]::NewGuid().ToString('N')
$path = Join-Path 'C:\' $name
$probe = Join-Path $path 'probe.bin'
$dir = New-Item -ItemType Directory -Path $path
try {
    $acl = Get-Acl -LiteralPath $path
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $identity.User, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    Set-Acl -LiteralPath $path -AclObject $acl
    [IO.File]::WriteAllBytes($probe, [guid]::NewGuid().ToByteArray())
    $before = (Get-FileHash -LiteralPath $probe).Hash
    if ($Access) {
        & $Tests --smb-windows-access $Helper $name $path
        if ($LASTEXITCODE) { throw 'Windows SMB access change failed.' }
    } else {
        $null = New-SmbShare -Name $name -Path $path -Description 'RK original' -ReadAccess $identity.Name
        & $Tests --smb-windows-remark $Helper $name $path
        if ($LASTEXITCODE) { throw 'Windows SMB remark transaction failed.' }
    }
    $rules = @(Get-SmbShareAccess -Name $name)
    if ($rules.Count -ne 1 -or $rules[0].AccessControlType -ne 'Allow' -or
        ([Security.Principal.NTAccount]::new($rules[0].AccountName)).Translate([Security.Principal.SecurityIdentifier]) -ne $identity.User) {
        throw 'Unexpected fixture access.'
    }
    # The Helper grants Read + Synchronize, without Execute. Check the actual mask
    # independently because the SMB cmdlet may display that grant as Custom.
    $live = Get-SmbShare -Name $name
    if ($Access) {
        $dacl = [Security.AccessControl.RawSecurityDescriptor]::new($live.SecurityDescriptor).DiscretionaryAcl
        if ($dacl.Count -ne 1 -or $dacl[0].AccessMask -ne 0x00120089 -or
            $dacl[0].SecurityIdentifier -ne $identity.User -or $dacl[0].AceQualifier -ne 'AccessAllowed') {
            throw 'Unexpected final read mask.'
        }
    } elseif ($rules[0].AccessRight -ne 'Read') { throw 'Unexpected read grant.' }
    if ($live.Description -ne 'RK original' -or
        (Get-FileHash -LiteralPath $probe).Hash -ne $before) { throw 'Fixture changed.' }
    if ((Get-FileHash -LiteralPath "\\localhost\$name\probe.bin").Hash -ne $before) { throw 'SMB read mismatch.' }
    Write-Output 'PASS SMB loopback read and preserved probe.'
}
finally {
    $actual = Get-SmbShare | Where-Object Name -eq $name
    if ($null -ne $actual) {
        if ($actual.Path -cne $path -or $actual.Description -notin 'RK original', 'RK changed') {
            throw 'Fixture ownership changed. Inspect the share manually.'
        }
        Remove-SmbShare -InputObject $actual -Force -Confirm:$false
    }
    if ($dir.FullName -cne $path -or $path -cnotmatch '^C:\\RK(Remark|Access)[a-f0-9]{32}$' -or
        (Get-Item -LiteralPath $path).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected fixture directory.'
    }
    $write = Join-Path $path 'write.bin'
    if ($Access -and (Test-Path -LiteralPath $write)) { Remove-Item -LiteralPath $write }
    if (Test-Path -LiteralPath $probe) { Remove-Item -LiteralPath $probe }
    [IO.Directory]::Delete($path, $false)
    if (@(Get-SmbShare | Where-Object Name -eq $name).Count -or (Test-Path -LiteralPath $path)) {
        throw 'Fixture cleanup failed.'
    }
    Write-Output 'PASS temporary share and directory removed.'
}
