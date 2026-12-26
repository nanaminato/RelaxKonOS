#Requires -Version 7.6
#Requires -RunAsAdministrator
# Uses an explicitly mismatching ID for every call. Never request data removal.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string]$ExpectedInstallationId,
    [Parameter(Mandatory)][string]$Bundle,
    [Parameter(Mandatory)][string]$Uninstaller
)
$ErrorActionPreference = 'Stop'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$record = Get-Content -Raw -LiteralPath "$data\install-state.json" | ConvertFrom-Json
if ($record.installationId -cne $ExpectedInstallationId -or !$record.installed -or $record.mode -ne 'windowsSystem' -or
    $record.listenUrl -notmatch '^https?://127\.0\.0\.1:\d+$' -or $record.version -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$' -or
    $record.installRoot -ne "$env:ProgramFiles\RelaxKonOS" -or $record.dataRoot -ne $data) { throw 'Wrong installation.' }
$library = "$env:ProgramFiles\RelaxKonOS\versions\$($record.version)\server\e_sqlite3.dll"
if ((Get-FileHash -LiteralPath $library).Hash -ne (Get-FileHash -LiteralPath "$Bundle\payload\windows\server\e_sqlite3.dll").Hash) {
    throw 'Unexpected SQLite library.'
}
$foreign = 'rki-' + [guid]::NewGuid().ToString('N')
if ($foreign -eq $ExpectedInstallationId) { throw 'Expected an unrelated ID.' }
function Assert-Rejected([string]$ExpectedMessage) {
    try {
        & $Uninstaller -Mode windowsSystem -ExpectedInstallationId $foreign -NonInteractive -Language en-US
        throw 'Uninstall should have been refused.'
    } catch {
        if ($_.Exception.Message -notlike $ExpectedMessage) { throw }
    }
}
Assert-Rejected 'The host installation id does not match the request.'
$handle = [Runtime.InteropServices.NativeLibrary]::Load($library)
try {
    Assert-Rejected 'This PowerShell process has loaded installation files.*'
} finally { [Runtime.InteropServices.NativeLibrary]::Free($handle) }
Assert-Rejected 'The host installation id does not match the request.'
'PASS foreign identity, mapped installation library rejected first, foreign identity after release'
