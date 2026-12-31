# Run without touching an installed Server. Exercise the real NTFS writer and switch functions.
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $repo 'deployment/windows/RelaxKonOSDatabaseRecovery.ps1')
$tokens = $errors = $null
$source = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $repo 'deployment/bootstrap/Install-RelaxKonOS.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Unexpected bootstrap syntax.' }
foreach ($name in 'Get-VersionsRoot','Get-VersionRoot','Copy-HostConfig') {
    $def = $source.Find({param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    . ([scriptblock]::Create($def.Extent.Text))
}
function Assert-Refusal([scriptblock] $Action) {
    try { & $Action } catch { return }
    throw 'Unverified configuration was accepted.'
}
function Assert-Readers([string]$Path, [string]$Reader) {
    $acl = Get-Acl -LiteralPath $Path
    $rules = @($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
    $expected = @('S-1-5-18',$owner)
    if ($Reader) { $expected += $Reader }
    if (!$acl.AreAccessRulesProtected -or $rules.Count -ne $expected.Count -or
        (Compare-Object $expected @($rules | ForEach-Object { $_.IdentityReference.Value }))) { throw 'Unexpected configuration ACL.' }
    foreach ($rule in $rules) {
        if ($rule.IsInherited -or $rule.AccessControlType -ne 'Allow') { throw 'Unexpected inherited rule.' }
        if ($rule.IdentityReference.Value -eq $Reader -and
            $rule.FileSystemRights -ne [Security.AccessControl.FileSystemRights]'Read,Synchronize') { throw 'Unexpected worker rights.' }
    }
}
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
$Mode = if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { 'windowsSystem' } else { 'windowsUser' }
$owner = if ($Mode -eq 'windowsSystem') { 'S-1-5-32-544' } else { $principal.Identity.User.Value }
$InstallRoot = Join-Path $repo ('.tmp\publish-' + [guid]::NewGuid().ToString('N'))
$before = Join-Path (Get-VersionRoot 'old') 'server\appsettings.host.json'
$after = Join-Path (Get-VersionRoot 'new') 'server\appsettings.host.json'
$aliasPath = Join-Path $InstallRoot 'alias'
$sourceDir = Split-Path -Parent $before
$destDir = Split-Path -Parent $after
$identity = @{ Jwt = @{ Secret = 's' * 48 }; Observability = @{
    InstanceId = [guid]::NewGuid().ToString('D'); AuditHmacKey = [Convert]::ToBase64String([byte[]](1..48)) } }
try {
    [void][IO.Directory]::CreateDirectory($sourceDir)
    [void][IO.Directory]::CreateDirectory($destDir)
    Assert-Refusal { Copy-HostConfig 'old' 'new' }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($identity | ConvertTo-Json))
    $hash = Publish-PrivateConfiguration $before $bytes $Mode
    Assert-Readers $before
    Copy-HostConfig 'old' 'new'
    Assert-Readers $after
    if ((Get-FileHash $after).Hash -cne $hash) { throw 'Changed identity.' }
    Assert-Refusal { Copy-HostConfig 'old' 'new' }
    $identity.Observability.InstanceId = [guid]::NewGuid().ToString('D')
    $next = Publish-PrivateConfiguration $after ([Text.Encoding]::UTF8.GetBytes(($identity | ConvertTo-Json))) $Mode
    $locked = [IO.File]::OpenRead($before)
    try { Assert-Refusal { Copy-HostConfig 'new' 'old' -Force } } finally { $locked.Dispose() }
    foreach ($target in $before,$after) {
        New-Item -ItemType HardLink -Path $aliasPath -Target $target | Out-Null
        try { Assert-Refusal { Copy-HostConfig 'new' 'old' -Force } } finally { [IO.File]::Delete($aliasPath) }
    }
    if ((Get-FileHash $before).Hash -cne $hash -or (Get-FileHash $after).Hash -cne $next) { throw 'Refusal changed a file.' }
    Copy-HostConfig 'new' 'old' -Force
    Assert-Readers $before
    if ((Get-FileHash $before).Hash -cne $next -or $next -eq $hash) { throw 'Old version kept stale settings.' }
    $reader = 'S-1-5-80-1-2-3-4-5'
    $worker = Join-Path $destDir 'appsettings.tunnel-watch.json'
    Assert-Refusal { Publish-PrivateConfiguration $worker $bytes 'windowsUser' $reader }
    Assert-Refusal { Publish-PrivateConfiguration $worker $bytes 'windowsSystem' 'S-1-5-19' }
    Assert-Refusal { Publish-PrivateConfiguration (Join-Path $destDir 'helper.json') $bytes 'windowsSystem' $reader }
    if ($Mode -eq 'windowsSystem') {
        $null = Publish-PrivateConfiguration $worker $bytes $Mode $reader
        Assert-Readers $worker $reader
        'PASS WindowsSystem isolated service read without write access'
    }
    $state = Join-Path $destDir 'install-state.json'
    $record = @{ version='old' }
    $pending = @{ version='new' }
    Assert-Refusal { Write-InstallationFile $state $pending $Mode -PriorDigest ('F' * 64) }
    if (Test-Path -LiteralPath $state) { throw 'Recreated missing record.' }
    $expected = Write-InstallationFile $state $record $Mode -PassThruDigest
    Assert-Refusal { Write-InstallationFile $state $pending $Mode -PriorDigest ('F' * 64) }
    $held = [IO.File]::OpenRead($state)
    try { Assert-Refusal { Write-InstallationFile $state $pending $Mode -PriorDigest $expected } }
    finally { $held.Dispose() }
    if ((Get-FileHash $state).Hash -cne $expected) { throw 'Overwrote previous installation record.' }
    Write-InstallationFile $state $pending $Mode -PriorDigest $expected
    if ((Get-Content $state -Raw | ConvertFrom-Json).version -cne 'new') { throw 'Missing activation.' }
    "PASS $Mode refused missing, changed and locked installation record, matched digest retry succeeded"
    if (Get-ChildItem -LiteralPath $InstallRoot -Recurse -Force -Filter '*.tmp') { throw 'Staged identity left over.' }
    "PASS $Mode private host switch, exclusive ACL, locked target, missing source, hard links and rollback"
} finally {
    $resolved = (Resolve-Path -LiteralPath $InstallRoot).ProviderPath
    if ($resolved -ine $InstallRoot -or [IO.Path]::GetDirectoryName($resolved) -ine (Join-Path $repo '.tmp')) { throw 'Unexpected test path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
