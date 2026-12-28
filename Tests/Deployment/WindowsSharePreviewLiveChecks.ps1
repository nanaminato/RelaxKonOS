#requires -RunAsAdministrator
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ProbePath, [switch]$ConfirmIsolatedMachine,
    [string]$LocalReaderPath, [switch]$CheckWindowsPowerShell)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (!$ConfirmIsolatedMachine -or (Get-Service LanmanServer).Status -ne 'Running' -or
    @(Get-SmbShare | Where-Object { -not $_.Special }).Count) {
    throw 'Requires an isolated machine without ordinary shares.'
}
. (Resolve-Path -LiteralPath $ProbePath).Path
if ($LocalReaderPath) {
    # PowerShell 7 only. Compile the production reader in the fixture process.
    $source = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $LocalReaderPath).Path)
    Add-Type -TypeDefinition ($source + @'
public static class PreviewScopeFixture {
    public static bool[] Read(string program, string data) {
        var result = WindowsActiveShares.Read(program, data, CancellationToken.None);
        return new[] {result.Program, result.Data};
    }
}
'@)
}
$tag = 'RKPreview' + [guid]::NewGuid().ToString('N')
$root = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot $tag)).FullName
$program = Join-Path $root 'App'
$data = Join-Path $root 'Data'
$account = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$personal = $false
function Assert-WindowsPowerShellProjection($programHit, $dataHit) {
    # Match the SSH reader's single compound statement. Only the read-only
    # probe enters the stdin process. The parent owns the disposable shares.
    $values = @{ program=$program; data=$data; personal=$personal } | ConvertTo-Json -Compress
    $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($values))
    $probe = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $ProbePath).Path).Replace("`r`n","`n")
    $script = "& {`n`$ErrorActionPreference = 'Stop'`n`$ProgressPreference = 'SilentlyContinue'`n" +
        $probe + "`n`$roots = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('$encoded')) | ConvertFrom-Json`n" + @'
$program = $roots.program
$data = $roots.data
$personal = $roots.personal
$active = @{program=$null;data=$null}
Add-ActiveShareConflicts $active
@{active=$active; combined=(Get-ShareConflicts)} | ConvertTo-Json -Compress
}
'@
    $json = ($script + "`n`n") | & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -Command -
    if ($LASTEXITCODE -or !$json) { throw 'Windows PowerShell probe failed.' }
    $result = $json | ConvertFrom-Json
    foreach ($entry in $result.active,$result.combined) {
        if (!$entry -or ![object]::Equals($programHit,$entry.program) -or ![object]::Equals($dataHit,$entry.data)) {
            throw 'Unexpected Windows PowerShell projection.'
        }
    }
}
function Assert-Overlap($programHit, $dataHit) {
    if ($CheckWindowsPowerShell) { Assert-WindowsPowerShellProjection $programHit $dataHit }
    # Query the live provider separately so a matching registry entry cannot mask a miss.
    $active = @{ program = $null; data = $null }
    Add-ActiveShareConflicts $active
    if (![object]::Equals($programHit, $active.program) -or ![object]::Equals($dataHit, $active.data)) {
        throw 'Unexpected active projection.'
    }
    if (!$personal -and $LocalReaderPath) {
        $native = [RelaxKonOS.Client.Services.ServerCenter.UninstallPreview.PreviewScopeFixture]::Read($program,$data)
        if ($native[0] -ne [bool]$programHit -or $native[1] -ne [bool]$dataHit) {
            throw "Unexpected native projection $($native[0]) $($native[1])."
        }
    }
    $actual = Get-ShareConflicts
    if ($actual.Count -ne 2 -or ![object]::Equals($programHit, $actual.program) -or
        ![object]::Equals($dataHit, $actual.data)) { throw 'Unexpected share projection.' }
}
try {
    Assert-Overlap $null $null
    foreach ($part in 'App\child','Data','App-other') {
        foreach ($temporary in $false,$true) {
            $folder = Join-Path $root $part
            $null = New-Item -ItemType Directory -Path $folder -Force
            $name = $tag + '$'
            $share = $null
            try {
                $share = New-SmbShare -Name $name -Path $folder -ReadAccess $account -Description $tag -Temporary:$temporary
                if ($share.Temporary -ne $temporary) { throw 'Unexpected share lifetime.' }
                switch ($part) {
                    'App\child' { Assert-Overlap $true $null }
                    'Data'      { Assert-Overlap $null $true }
                    'App-other' { Assert-Overlap $null $null }
                }
                $personal = $true
                Assert-Overlap $null $null
                $personal = $false
                Write-Output "PASS hidden share scope $part temporary=$temporary local=$([bool]$LocalReaderPath) stdin=$([bool]$CheckWindowsPowerShell) and personal exclusion"
            } finally {
                if ($share) {
                    $actual = Get-SmbShare -Name $name
                    if ($actual.Path -cne $folder -or $actual.Description -cne $tag) { throw 'Share changed.' }
                    Remove-SmbShare -InputObject $actual -Force -Confirm:$false
                }
            }
            Assert-Overlap $null $null
        }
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
