#requires -RunAsAdministrator
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ProbePath, [switch]$ConfirmIsolatedMachine)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (!$ConfirmIsolatedMachine -or (Get-Service LanmanServer).Status -ne 'Running' -or
    @(Get-SmbShare | Where-Object { -not $_.Special }).Count) {
    throw 'Requires an isolated machine without ordinary shares.'
}
. (Resolve-Path -LiteralPath $ProbePath).Path
$tag = 'RKPreview' + [guid]::NewGuid().ToString('N')
$root = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot $tag)).FullName
$program = Join-Path $root 'App'
$data = Join-Path $root 'Data'
$account = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$personal = $false
function Assert-Overlap($programHit, $dataHit) {
    $actual = Get-ShareConflicts
    if ($actual.Count -ne 2 -or ![object]::Equals($programHit, $actual.program) -or
        ![object]::Equals($dataHit, $actual.data)) { throw 'Unexpected share projection.' }
}
try {
    Assert-Overlap $null $null
    foreach ($part in 'App\child','Data','App-other') {
        $folder = Join-Path $root $part
        $null = New-Item -ItemType Directory -Path $folder -Force
        $name = $tag + '$'
        $share = $null
        try {
            $share = New-SmbShare -Name $name -Path $folder -ReadAccess $account -Description $tag
            switch ($part) {
                'App\child' { Assert-Overlap $true $null }
                'Data'      { Assert-Overlap $null $true }
                'App-other' { Assert-Overlap $null $null }
            }
            $personal = $true
            Assert-Overlap $null $null
            $personal = $false
            Write-Output "PASS hidden share scope $part and personal exclusion"
        } finally {
            if ($share) {
                $actual = Get-SmbShare -Name $name
                if ($actual.Path -cne $folder -or $actual.Description -cne $tag) { throw 'Share changed.' }
                Remove-SmbShare -InputObject $actual -Force -Confirm:$false
            }
        }
        Assert-Overlap $null $null
    }
} finally {
    if ((Split-Path -Parent $root) -ne $PSScriptRoot -or (Split-Path -Leaf $root) -cne $tag -or
        @(Get-SmbShare | Where-Object { $_.Name -eq ($tag + '$') }).Count) { throw 'Check fixture.' }
    foreach ($part in 'App\child','App','Data','App-other','') {
        $path = if ($part) { Join-Path $root $part } else { $root }
        if ([IO.Directory]::Exists($path)) { [IO.Directory]::Delete($path, $false) }
    }
}
Write-Output 'PASS preview fixture removed'
