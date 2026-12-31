$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$fixtureRoot = Join-Path $repository ('.tmp/retained-windows-' + [guid]::NewGuid().ToString('N'))
$InstallRoot = Join-Path $fixtureRoot 'program'
$DataRoot = Join-Path $fixtureRoot 'data'
$Mode = if ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) { 'windowsSystem' } else { 'windowsUser' }
. (Join-Path $repository 'deployment/windows/RelaxKonOSDatabaseRecovery.ps1')
$RemoveData = $false
$NonInteractive = $true
$versionsRoot = Join-Path $InstallRoot 'versions'
$currentLink = Join-Path $InstallRoot 'current'
$activePayload = Join-Path $versionsRoot '1.0'
$serverRoot = Join-Path $activePayload 'server'
$serverData = Join-Path $DataRoot 'server'
$secret = 'fixture-jwt-secret-at-least-32-characters'
$instance = [guid]::NewGuid().ToString()
$auditKey = [Convert]::ToBase64String([byte[]](1..48))
# The behavioral test never changes services or host ACLs.
function icacls { $global:LASTEXITCODE = 0 }
try {
    New-Item -ItemType Directory -Path $serverRoot, $serverData -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $serverRoot 'RelaxKonOS.Server.exe'), 'fixture')
    [IO.File]::WriteAllText((Join-Path $serverData 'relaxkonos.db'), 'retained-database')
    New-Item -ItemType Junction -Path $currentLink -Target $activePayload | Out-Null
    New-Item -ItemType Junction -Path (Join-Path $serverRoot 'data') -Target $serverData | Out-Null
    $settings = @{ Jwt = @{ Secret = $secret }; Observability = @{ InstanceId = $instance; AuditHmacKey = $auditKey } }
    [IO.File]::WriteAllText((Join-Path $serverRoot 'appsettings.host.json'), ($settings | ConvertTo-Json -Depth 5))
    $source = [IO.File]::ReadAllText((Join-Path $repository 'deployment/bootstrap/Uninstall-RelaxKonOS.ps1')).Replace("`r`n", "`n")
    $tokens = $null; $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw 'Windows uninstaller did not parse.' }
    $native = $ast.Find({ param($node)
        $node -is [Management.Automation.Language.IfStatementAst] -and $node.Extent.Text.StartsWith("if (-not ('RelaxKonOS.UninstallDirectory'")
    }, $true)
    . ([scriptblock]::Create($native.Extent.Text))
    foreach ($name in @('Assert-CurrentRelease','Get-DataStamp','Get-RemovalHash','Get-PhysicalDirectory','Get-FileStamp','New-RetainedHostIdentity',
        'Read-RemovalHostIdentity','Start-RemovalPublication','Close-RemovalPublication','Get-ServerDataJunctions','Remove-ProgramTree','Remove-PlatformChildren','Remove-PlatformEntry')) {
        $def = $ast.Find({ param($node)
            $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
        }, $true)
        . ([scriptblock]::Create($def.Extent.Text))
    }
    $initialHostDigest = Get-FileStamp (Join-Path $serverRoot 'appsettings.host.json')
    $removalFiles = @{}
    $statePath = Join-Path $DataRoot 'install-state.json'
    $state = [ordered]@{ schemaVersion=1; installRoot=$InstallRoot; dataRoot=$DataRoot; installed=$true; version='1.0'; mode=$Mode
        networkProfile='local'; listenUrl='http://127.0.0.1:5000'; certificateMode='none'; fileAccess='restricted'
        previousVersion=$null; autoStart=$true; guardianEnabled=$false; installationId='rki-0123456789abcdef0123456789abcdef' }
    $recovery = Join-Path $DataRoot 'deployment\.purge-sqlite'
    [IO.File]::WriteAllText($statePath,($state | ConvertTo-Json))
    $activeDigest = Get-FileStamp $statePath
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $recovery))
    $before = Get-DataStamp
    foreach ($RemoveData in @($false,$true)) {
        [IO.File]::Open($recovery,'CreateNew','Write','None').Dispose()
        try { Get-DataStamp; throw 'Unexpected stale copy accepted.' }
        catch { if ($_.Exception.Message -ne 'Unexpected database recovery material.') { throw } }
        finally { [IO.File]::Delete($recovery) }
        if ((Get-DataStamp) -cne $before) { throw 'Unexpected data stamp.' }
    }
    $RemoveData = $false
    $dataLink = Join-Path $serverRoot 'data'
    $abandonedVersion = Join-Path $versionsRoot '2.0'
    $abandonedServer = Join-Path $abandonedVersion 'server'
    $foreignLink = Join-Path $abandonedServer 'data'
    $foreignRoot = Join-Path $fixtureRoot 'other-data'
    [void][IO.Directory]::CreateDirectory($abandonedServer)
    [void][IO.Directory]::CreateDirectory($foreignRoot)
    New-Item -ItemType Junction -Path $foreignLink -Target $foreignRoot | Out-Null
    try {
        try { Start-RemovalPublication; throw 'Accepted a foreign data junction.' }
        catch { if ($_.Exception.Message -cne 'Refusing to remove a payload with a foreign Server data junction.') { throw } }
        if (![IO.Directory]::Exists($dataLink) -or ![IO.Directory]::Exists($currentLink) -or
            ![IO.Directory]::Exists($foreignLink) -or (Get-DataStamp) -cne $before) { throw 'Partial detach before validating every version.' }
    } finally {
        [IO.Directory]::Delete($foreignLink,$false)
        [IO.Directory]::Delete($abandonedServer,$false)
        [IO.Directory]::Delete($abandonedVersion,$false)
        [IO.Directory]::Delete($foreignRoot,$false)
    }
    Write-Output 'PASS foreign data junction on another version stopped all detachments'
    $identityFile = Join-Path $DataRoot 'deployment\appsettings.host.json'
    Start-RemovalPublication
    if ((Get-DataStamp) -cne $before -or (Test-Path $identityFile)) { throw 'Premature publication.' }
    $blocked = $false
    try { [IO.File]::OpenRead($statePath).Dispose() }
    catch [IO.IOException] { $blocked = ($_.Exception.GetBaseException().HResult -band 65535) -eq 32 }
    if (!$blocked) { throw 'Competing read was able to block replacement.' }
    Close-RemovalPublication
    if ((Get-ChildItem -LiteralPath $DataRoot -Recurse -Filter '*.tmp' -Force) -or
        (Test-Path $identityFile) -or (Get-DataStamp) -cne $before) { throw 'Staged files survived cancellation.' }
    'PASS cancellation discarded both staged files, late conflicting open refused, active record unchanged'
    Start-RemovalPublication
    $null = $removalFiles.Identity.Publish()
    $original = [IO.File]::ReadAllBytes($identityFile)
    [IO.File]::AppendAllText($identityFile,' ')
    try {
        try { Remove-ProgramTree; throw 'Accepted a changed retained identity.' }
        catch { if ($_.Exception.GetBaseException().Message -cne 'Changed installation file.') { throw } }
        if (![IO.Directory]::Exists($currentLink) -or ![IO.Directory]::Exists($dataLink) -or
            (Get-DataStamp) -cne $before) { throw 'Changed identity did not stop removal.' }
    } finally { [IO.File]::WriteAllBytes($identityFile,$original) }
    Write-Output 'PASS changed retained identity refused before registration and junction removal'
    Close-RemovalPublication
    $stateLock = [IO.File]::Open($statePath,'Open','Read','Read')
    try {
        $blocked = $false
        try { Start-RemovalPublication } catch {
            $cause = $_.Exception.GetBaseException()
            if ($cause -isnot [ComponentModel.Win32Exception] -or $cause.NativeErrorCode -ne 32) { throw }
            $blocked = $true
        }
        if (!$blocked -or ![IO.Directory]::Exists($currentLink) -or ![IO.Directory]::Exists($dataLink) -or
            (Get-DataStamp) -cne $before) { throw 'Registration failure detached the current release or data.' }
    } finally { Close-RemovalPublication; $stateLock.Dispose() }
    Write-Output 'PASS locked installation record kept both junctions and the original registration'
    Write-Output 'PASS Windows recovery material rejected on repeated retain and purge checks.'
    $held = Join-Path $serverRoot 'RelaxKonOS.Server.exe'
    $lock = [IO.File]::Open($held, 'Open', 'Read', 'Read')
    $blocked = $false
    try {
        Start-RemovalPublication
        $null = $removalFiles.Identity.Publish()
        try { Remove-ProgramTree }
        catch [IO.IOException] { $blocked = ($_.Exception.GetBaseException().HResult -band 65535) -eq 32 }
    } finally { $lock.Dispose() }
    if (!$blocked -or (Test-Path -LiteralPath $currentLink) -or ![IO.File]::Exists($held) -or
        ([IO.File]::ReadAllText($statePath) | ConvertFrom-Json).installed -ne $false) {
        throw 'Partial payload deletion did not preserve an uninstalled record.'
    }
    Write-Output 'PASS Windows payload lock leaves a detached, uninstalled record.'
    Remove-PlatformChildren $InstallRoot ''
    [IO.Directory]::Delete($InstallRoot, $false)
    if (Test-Path -LiteralPath $InstallRoot) { throw 'Program files survived uninstall.' }
    if ([IO.File]::ReadAllText((Join-Path $serverData 'relaxkonos.db')) -ne 'retained-database') { throw 'Uninstall traversed the persistent data junction.' }
    $serverHostConfig = Join-Path $fixtureRoot 'new-release/appsettings.host.json'
    $restored = Read-ServerIdentity $DataRoot $serverHostConfig $InstallRoot $Mode
    if ($restored.Jwt.Secret -ne $secret -or $restored.Observability.InstanceId -ne $instance -or
        $restored.Observability.AuditHmacKey -ne $auditKey) {
        throw 'Reinstall lost retained JWT/audit identity.'
    }
    Write-Output 'PASS: Windows payload removal preserves junction data and reinstall identity.'

    # The program tree is gone. A sharing violation during data purge must not
    # turn this retained installation into a fresh one on the next install.
    $record = Join-Path $DataRoot 'install-state.json'
    $identityFile = Join-Path $DataRoot 'deployment/appsettings.host.json'
    $identityBytes = [IO.File]::ReadAllText($identityFile)
    $installer = [Management.Automation.Language.Parser]::ParseFile(
        (Join-Path $repository 'deployment/bootstrap/Install-RelaxKonOS.ps1'), [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw 'Windows installer did not parse.' }
    foreach ($name in @('Get-InstallStatePath','Read-InstallState','Open-RetainedIdentity')) {
        $def = $installer.Find({ param($node)
            $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
        }, $true)
        . ([scriptblock]::Create($def.Extent.Text))
    }
    $recordBytes = [IO.File]::ReadAllText($record)
    $handle = Open-RetainedIdentity (Read-InstallState)
    try {
        $writeBlocked = $false
        try { [IO.File]::WriteAllText($identityFile, 'changed') } catch [IO.IOException] { $writeBlocked = $true }
        if (!$writeBlocked) { throw 'Identity changed during reinstall.' }
    } finally { $handle.Dispose() }
    [IO.File]::WriteAllText($record, 'broken')
    try { Read-InstallState; throw 'Accepted damaged installation record.' }
    catch { if ($_.Exception.Message -notlike 'Invalid installation record.*') { throw } }
    [IO.File]::WriteAllText($record, $recordBytes)
    [IO.File]::WriteAllText($identityFile, $identityBytes + ' ')
    try { Open-RetainedIdentity (Read-InstallState); throw 'Accepted changed identity.' }
    catch { if ($_.Exception.Message -notlike 'Missing or changed retained identity.*') { throw } }
    [IO.File]::WriteAllText($identityFile, $identityBytes)
    foreach ($variant in 'absent','short','wrong-type') {
        $candidate = Read-InstallState
        switch ($variant) {
            'absent' { $candidate.PSObject.Properties.Remove('purgeDatabaseSha256') }
            'short' { $candidate.purgeDatabaseSha256 = 'bad' }
            'wrong-type' { $candidate.purgeDatabaseSha256 = 1 }
        }
        try { Open-RetainedIdentity $candidate; throw 'Accepted malformed database binding.' }
        catch { if ($_.Exception.Message -notlike 'Missing or changed retained identity.*') { throw } }
    }
    $copy = Join-Path $DataRoot 'deployment\.purge-sqlite'
    [IO.File]::WriteAllText($copy, 'copy')
    try { Open-RetainedIdentity (Read-InstallState); throw 'Accepted unbound database copy.' }
    catch { if ($_.Exception.Message -notlike 'Missing or changed retained identity.*') { throw } }
    Write-Output 'PASS Windows missing, malformed and unbound database metadata refused.'
    $dbFile = Join-Path $serverData 'relaxkonos.db'
    try { Remove-PlatformEntry $dbFile $serverData; throw 'Unregistered database removed.' }
    catch { if ($_.Exception.Message -cne 'Database member appeared during recursive cleanup.') { throw } }
    if ([IO.File]::ReadAllText($dbFile) -cne 'retained-database') { throw 'Lost late database.' }
    [IO.File]::Delete($dbFile)
    Write-Output 'PASS Windows recursive cleanup refused a newly appearing database.'
    foreach ($relative in @('zz-busy', 'deployment/zz-busy')) {
        $busy = Join-Path $DataRoot $relative
        $lock = [IO.File]::Open($busy, 'CreateNew', 'Write', 'Read')
        $blocked = $false
        try {
            try { Remove-PlatformChildren $DataRoot '' }
            catch [IO.IOException] {
                $cause = $_.Exception.GetBaseException()
                $blocked = ($cause.HResult -band 65535) -eq 32 -and $cause.Message.Contains($busy)
            }
            # Only the nested fixture requires the server data to be gone.
            # The root fixture can be enumerated before or after it.
            if (!$blocked -or ($relative -eq 'deployment/zz-busy' -and [IO.Directory]::Exists($serverData)) -or
                ![IO.File]::Exists($record) -or ![IO.File]::Exists($identityFile) -or ![IO.File]::Exists($copy) -or
                [IO.File]::ReadAllText($record) -cne $recordBytes -or
                [IO.File]::ReadAllText($identityFile) -cne $identityBytes) {
                throw "Partial data cleanup lost installation identity at $relative."
            }
        } finally { $lock.Dispose() }
        [IO.File]::Delete($busy)
    }
    $lock = [IO.File]::Open($record, 'Open', 'Read', 'Read')
    try {
        try { Remove-PlatformChildren $DataRoot ''; throw 'Deleted locked installation record.' }
        catch [IO.IOException] { if (($_.Exception.GetBaseException().HResult -band 65535) -ne 32) { throw } }
        if ([IO.File]::Exists($identityFile)) { throw 'Final cleanup not reached.' }
        try { Open-RetainedIdentity (Read-InstallState); throw 'Reused a retired identity.' }
        catch { if ($_.Exception.Message -notlike 'Missing or changed retained identity.*') { throw } }
    } finally { $lock.Dispose() }
    Write-Output 'PASS Windows final record locked after key deletion, reinstall refused. Changed or malformed identity refused.'
    Remove-PlatformChildren $DataRoot ''
    if ([IO.Directory]::GetFileSystemEntries($DataRoot).Count) { throw 'Retry left platform data.' }
    Write-Output 'PASS: partial Windows purge preserves the record and identity until ordinary files are removed.'
} finally {
    if ($removalFiles) { Close-RemovalPublication }
    # Only the explicitly created workspace fixture may be removed.
    $expectedPrefix = [IO.Path]::GetFullPath((Join-Path $repository '.tmp')).TrimEnd('\') + '\'
    if (-not [IO.Path]::GetFullPath($fixtureRoot).StartsWith($expectedPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe fixture path.' }
    if (Test-Path -LiteralPath $currentLink) { [IO.Directory]::Delete($currentLink, $false) }
    $remainingLink = Join-Path $serverRoot 'data'
    if (Test-Path -LiteralPath $remainingLink) { [IO.Directory]::Delete($remainingLink, $false) }
    if (Test-Path -LiteralPath $fixtureRoot) { Remove-Item -LiteralPath $fixtureRoot -Recurse -Force }
    Remove-Item Function:\icacls
}
