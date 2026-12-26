#requires -RunAsAdministrator
# Installed, disposable Windows system VM only. Stop before the first service action
# even if a regression lets an overlapping folder through preflight.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Uninstaller,
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string]$ExpectedInstallationId,
    [switch]$ConfirmIsolatedMachine, [switch]$PurgeTestInstall)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$Uninstaller = (Resolve-Path -LiteralPath $Uninstaller).Path
$program = Join-Path $env:ProgramFiles 'RelaxKonOS'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$state = Get-Content -LiteralPath (Join-Path $data 'install-state.json') -Raw | ConvertFrom-Json
if (!$ConfirmIsolatedMachine -or !$state.installed -or $state.mode -ne 'windowsSystem' -or
    $state.installationId -cne $ExpectedInstallationId -or $state.installRoot -ne $program -or
    $state.dataRoot -ne $data -or (Get-Service LanmanServer).Status -ne 'Running' -or
    @(Get-SmbShare | Where-Object { -not $_.Special }).Count) { throw 'Requires a clean isolated system VM.' }

function Get-FixtureServices {
    $services = @(Get-CimInstance Win32_Service -Filter "Name LIKE 'RelaxKonOS%'" | Sort-Object Name)
    if ($services.Count -ne 6 -or @($services | Where-Object State -ne 'Running').Count) {
        throw 'Expected six running platform services.'
    }
    foreach ($service in $services) { "$($service.Name)=$($service.ProcessId)" }
}

$before = Get-FixtureServices
$account = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$breakpoint = Set-PSBreakpoint -Script $Uninstaller -Command Stop-PlatformWrites -Action { throw 'Preflight missed a live share.' }
try {
    foreach ($root in $program,$data) {
        $tag = 'RKScope' + [guid]::NewGuid().ToString('N')
        $name = $tag + '$'
        $folder = New-Item -ItemType Directory -Path (Join-Path $root $tag)
        $marker = Join-Path $folder.FullName 'probe'
        $share = $null
        try {
            [IO.File]::WriteAllText($marker, $tag)
            $share = New-SmbShare -Name $name -Path $folder.FullName -ReadAccess $account -Description 'RK scope'
            $purge = $root -eq $data
            try {
                & $Uninstaller -Mode windowsSystem -Language en-US -NonInteractive -ExpectedInstallationId $ExpectedInstallationId -RemoveData:$purge -ConfirmRemoveData:$purge
                throw 'Uninstall unexpectedly succeeded.'
            } catch {
                if ($_.Exception.Message -cne 'deployment.smb_path_in_use') { throw }
            }
            if ([IO.File]::ReadAllText($marker) -cne $tag -or (Compare-Object $before (Get-FixtureServices))) {
                throw 'Preflight disturbed an existing service or shared file.'
            }
            Write-Output "PASS hidden share protected before stop, purge=$purge."
        } finally {
            if ($share) {
                $actual = Get-SmbShare -Name $name
                if ($actual.Path -cne $folder.FullName -or $actual.Description -ne 'RK scope') { throw 'Share changed.' }
                Remove-SmbShare -InputObject $actual -Force -Confirm:$false
            }
            $actualFolder = Get-Item -LiteralPath $folder.FullName
            if ($actualFolder.Parent.FullName -ne $root -or $actualFolder.Name -cne $tag -or
                $actualFolder.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Test path changed.' }
            if ([IO.File]::ReadAllText($marker) -cne $tag) { throw 'Probe changed.' }
            Remove-Item -LiteralPath $marker
            [IO.Directory]::Delete($folder.FullName, $false)
        }
    }
} finally { Remove-PSBreakpoint -Breakpoint $breakpoint }
if (@(Get-SmbShare | Where-Object { -not $_.Special }).Count) { throw 'Unexpected remaining share.' }

if ($PurgeTestInstall) {
    $tag = 'RKScope' + [guid]::NewGuid().ToString('N')
    $name = $tag + '$'
    $folder = New-Item -ItemType Directory -Path (Join-Path 'C:\' $tag)
    $marker = Join-Path $folder.FullName 'probe'
    $share = $null
    try {
        [IO.File]::WriteAllText($marker, $tag)
        $share = New-SmbShare -Name $name -Path $folder.FullName -ReadAccess $account -Description 'RK retain'
        $before = (Get-SmbShare -Name $name).SecurityDescriptor
        & $Uninstaller -Mode windowsSystem -Language en-US -NonInteractive -ExpectedInstallationId $ExpectedInstallationId -RemoveData -ConfirmRemoveData
        if ((Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $data) -or
            (Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue)) { throw 'Incomplete uninstall.' }
        $live = Get-SmbShare -Name $name
        if ($live.SecurityDescriptor -cne $before -or $live.Path -cne $folder.FullName -or
            [IO.File]::ReadAllText("\\localhost\$name\probe") -cne $tag) { throw 'Independent share changed.' }
        Write-Output 'PASS removed system programs and data, independent hidden SMB share and UNC read preserved.'
    } finally {
        if ($share) {
            $actual = Get-SmbShare -Name $name
            if ($actual.Path -cne $folder.FullName -or $actual.Description -ne 'RK retain') { throw 'Share changed.' }
            Remove-SmbShare -InputObject $actual -Force -Confirm:$false
        }
        if ($folder.FullName -cne ('C:\' + $tag) -or
            (Get-Item -LiteralPath $folder.FullName).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            [IO.File]::ReadAllText($marker) -cne $tag) { throw 'Test path changed.' }
        Remove-Item -LiteralPath $marker
        [IO.Directory]::Delete($folder.FullName, $false)
    }
}
