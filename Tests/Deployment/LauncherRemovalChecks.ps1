# Exercise the generated standalone launcher. No service or real engine runs.
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$source = Join-Path $root 'deployment/launcher/RelaxKonOS-Deploy.ps1'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw 'Generated launcher syntax error.' }
$names = 'Skip-JsonWhitespace','Read-JsonString','Read-JsonValue','Read-JsonObject','Read-JsonArray',
    'ConvertFrom-StrictJsonObject','Read-InstallState','Get-StateField','Get-StateFlag','Invoke-UninstallAction'
foreach ($node in $ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst]},$true)) {
    if ($node.Name -in $names) { . ([scriptblock]::Create($node.Extent.Text)) }
}
function Stop-Launcher($code,$message) { throw $code }
function Get-NowUtc { '2026-12-01T00:00:00Z' }
function Get-ModeInstallState { $path }
function Get-ModeInstallRoot { $program }
function Get-ModeDataRoot { $dir }
function Get-UninstallEnginePath { 'fixture' }
function Get-PowerShellHost { 'fixture' }
function Enter-WriteLock {}
function Invoke-Preflight {}
function Get-ResultJson($mode,$state,$healthy,$retained) { return $retained }
function Write-Event($stage) { if ($stage -eq 'completed') { $script:completed = $true } }
function Invoke-Engine($hostFile, $arguments) {
    $script:called = $true
    $index = [array]::IndexOf($arguments,'-ExpectedInstallationId')
    if ($index -lt 0 -or $arguments[$index+1] -cne $id) { throw 'Missing identity at engine boundary.' }
    if ($null -eq $after) { [IO.File]::Delete($path) }
    else { [IO.File]::WriteAllText($path,$after) }
    return 0
}
function Check-Removal($policy,$beforeText,$after,$errorCode,$engineExpected) {
    $script:optionsRetention = $policy
    $script:called = $script:completed = $false
    $script:record = @{}
    [IO.File]::WriteAllText($path,$beforeText)
    try { Invoke-UninstallAction }
    catch {
        if (!$errorCode -or $_.Exception.Message -cne $errorCode) { throw }
    }
    if ($script:completed -eq [bool]$errorCode -or $script:called -ne $engineExpected) {
        throw "Wrong result for $policy with expected error $errorCode."
    }
    if ($script:completed -and ($record.result -ne ($policy -eq 'retain') -or
        ($policy -eq 'retain' -and $record.installationId -cne $id))) { throw 'Unexpected receipt.' }
}
$dir = Join-Path ([IO.Path]::GetTempPath()) ('rk-launcher-' + [guid]::NewGuid().ToString('N'))
$path = Join-Path $dir 'install-state.json'
$program = Join-Path $dir 'program'
$id = 'rki-' + ('a' * 32)
$other = 'rki-' + ('b' * 32)
$incomplete = 'server-deployment.uninstall_incomplete'
$invalid = 'server-deployment.failed'
[void][IO.Directory]::CreateDirectory($dir)
try {
    foreach ($optionsMode in 'windowsUser','windowsSystem') {
        $doc = [ordered]@{schemaVersion=1; installed=$true; version='1.2'; installationId=$id; mode=$optionsMode
            guardianEnabled=$false; autoStart=$true; installRoot=$program; dataRoot=$dir}
        $active = $doc | ConvertTo-Json -Compress
        $doc.installed = $false
        $doc.retainedIdentitySha256 = 'A' * 64
        $doc.purgeDatabaseSha256 = $null
        $saved = $doc | ConvertTo-Json -Compress
        $optionsExpectedInstallationId = $other
        Check-Removal retain $active $saved 'server-deployment.installation_id_mismatch' $false
        $optionsExpectedInstallationId = $null
        Check-Removal retain ('{"insta\u006cled":true,'+$active.Substring(1)) $saved $invalid $false
        Check-Removal retain $active $null $incomplete $true
        Check-Removal retain $active $active $incomplete $true
        Check-Removal retain $active ($saved.Replace($id,$other)) $incomplete $true
        Check-Removal retain $active ($saved.Replace('"1.2"','"1.3"')) $incomplete $true
        Check-Removal retain $active ($saved.Replace('"installed":false','"installed":"false"')) $invalid $true
        Check-Removal retain $active ($saved.Replace('null',('"' + ('A' * 64) + '"'))) $incomplete $true
        Check-Removal retain $active $saved $null $true
        Check-Removal delete $active $saved $incomplete $true
        Check-Removal delete $active '{' $invalid $true
        Check-Removal delete $active $null $null $true
        "PASS $optionsMode launcher matched original installation and retention across 12 simulated engine outcomes"
    }
} finally {
    [IO.File]::Delete($path)
    [IO.Directory]::Delete($dir,$false)
}
