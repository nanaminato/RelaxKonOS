$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$fixtureRoot = Join-Path $repository ('.tmp/managed-cleanup-' + [guid]::NewGuid().ToString('N'))
$InstallRoot = Join-Path $fixtureRoot 'program'
$DataRoot = Join-Path $fixtureRoot 'data'
$Mode = 'windowsSystem'
$RemoveComponents = 'smb,nginx,frp,mihomo'
$oldProgramData = $env:ProgramData
$oldDotnet = $env:DOTNET_ENVIRONMENT
$oldAspnet = $env:ASPNETCORE_ENVIRONMENT
function Invoke-TestCleanup($executable, $contentRootFlag, $contentRoot, $maintenance, $dataRootFlag, $recordedData, $selectionFlag, $selection) {
    if ($selectionFlag -ne '--maintenanceComponents' -or $selection -ne $RemoveComponents) { throw 'Cleanup selection was not forwarded.' }
    if ($maintenance -ne '--maintenance=remove-managed-components' -or $dataRootFlag -ne '--maintenanceDataRoot' -or $recordedData -ne $DataRoot) {
        throw 'Cleanup was not bound to the recorded data root.'
    }
    if ($env:DOTNET_ENVIRONMENT -ne 'Production' -or $env:ASPNETCORE_ENVIRONMENT -ne 'Production') { throw 'Cleanup used a development environment.' }
    $receiptFolder = Join-Path $DataRoot 'server/deployment'
    New-Item -ItemType Directory -Path $receiptFolder -Force | Out-Null
    $components = @($selection -split ',') | ForEach-Object { @{ Component = $_; Succeeded = $true } }
    $id = [guid]::NewGuid().ToString('D')
    $revision = 'A' * 64
    $completed = @(
        @{ stage='FreezeConflictingWrites'; targetId=$id; status='Completed' }
        @{ stage='ReverifyPlanRevision'; targetId=$revision; status='Completed' }
        @{ stage='VerifyRetainedIndependence'; targetId=$id; status='Completed' }
    )
    foreach ($name in $selection.Split(',')) {
        $completed += @{stage='ProcessExplicitComponents';targetId=$name;status='Completed'}
        $completed += @{stage='VerifyComponentReceipts';targetId=$name;status='Completed'}
    }
    $execution = @{planId=$id;planRevision=$revision;succeeded=$true;completed=$completed;failed=@();notExecuted=@()}
    $content = [Text.Encoding]::UTF8.GetBytes((@{ OperationId = $id; Execution = $execution
        Succeeded = -not $script:failCleanup; Components = $components } | ConvertTo-Json -Depth 6))
    if (-not $script:stale) { [IO.File]::WriteAllBytes((Join-Path $receiptFolder 'component-cleanup.json'), $content) }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { Write-Output ('cleanup-ok ' + [BitConverter]::ToString($sha.ComputeHash($content)).Replace('-', '')) }
    finally { $sha.Dispose() }
    $global:LASTEXITCODE = if ($script:failCleanup) { 70 } else { 0 }
}
try {
    $env:ProgramData = Join-Path $fixtureRoot 'host'
    $env:DOTNET_ENVIRONMENT = 'FixtureEnvironment'
    $env:ASPNETCORE_ENVIRONMENT = 'FixtureEnvironment'
    $activePayload = Join-Path $InstallRoot 'versions/fixture'
    $server = Join-Path $activePayload 'server'
    New-Item -ItemType Directory -Path $server, (Join-Path $DataRoot 'server') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $server 'RelaxKonOS.Server.exe'), 'mocked native process')
    [IO.File]::WriteAllText((Join-Path $DataRoot 'server/relaxkonos.db'), 'ownership-fixture')
    $tokens = $null
    $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repository 'deployment/bootstrap/Uninstall-RelaxKonOS.ps1'), [ref]$tokens, [ref]$errors)
    if ($errors) { throw ($errors | Out-String) }
    $verify = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Assert-ComponentExecutionReceipt' }, $true)
    . ([scriptblock]::Create($verify.Extent.Text))
    $confirm = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Confirm-ManagedComponentCleanup' }, $true)
    . ([scriptblock]::Create($confirm.Extent.Text))
    $definition = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Invoke-ManagedComponentCleanup' }, $true)
    $purge = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Assert-PurgePaths' }, $true)
    . ([scriptblock]::Create($purge.Extent.Text))
    foreach ($selectedComponents in @('frp','mihomo')) {
        foreach ($base in @($DataRoot, (Join-Path $DataRoot 'server'))) {
            foreach ($relative in @('managed-mihomo','Proxy\state\mihomo-runtime.json','Proxy\engines\mihomo')) {
                $path = Join-Path $base $relative
                $directory = $relative -ne 'Proxy\state\mihomo-runtime.json'
                if ($directory) { $file = Join-Path $path 'retained' } else { $file = $path }
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)) | Out-Null
                [IO.File]::WriteAllText($file, 'retained')
                try {
                    Assert-PurgePaths
                    throw 'Nested runtime was accepted.'
                } catch {
                    if ($_.Exception.Message -notlike '*Mihomo files*' -and $_.Exception.Message -notlike '*unresolved proxy ownership*') { throw }
                }
                if ([IO.File]::ReadAllText($file) -ne 'retained') { throw 'Runtime data changed.' }
                [IO.File]::Delete($file)
                if ($directory) { [IO.Directory]::Delete($path, $false) }
                Assert-PurgePaths
            }
        }
    }
    Write-Output 'PASS: Windows platform purge blocked six runtime paths regardless of selection.'
    # Only the native process boundary is mocked; run the real cleanup function.
    Invoke-Expression $definition.Extent.Text.Replace('& $cleanupServer', 'Invoke-TestCleanup $cleanupServer')
    $script:failCleanup = $true
    $failed = $false
    try { Confirm-ManagedComponentCleanup (Invoke-ManagedComponentCleanup) } catch { $failed = $true }
    if (-not $failed) { throw 'Cleanup failure was accepted.' }
    if (-not (Test-Path -LiteralPath $InstallRoot) -or [IO.File]::ReadAllText((Join-Path $DataRoot 'server/relaxkonos.db')) -ne 'ownership-fixture') { throw 'Failed cleanup removed program or ownership data.' }
    if (Test-Path -LiteralPath (Join-Path $env:ProgramData 'RelaxKonOS-Deployment/component-cleanup.json')) { throw 'Failed cleanup published a successful receipt.' }
    $script:failCleanup = $false
    $audit = Join-Path $env:ProgramData 'RelaxKonOS-Deployment'
    $blocked = Join-Path $audit 'component-cleanup.json'
    [void][IO.Directory]::CreateDirectory($blocked)
    $proof = Invoke-ManagedComponentCleanup
    $failed = $false
    try { Confirm-ManagedComponentCleanup $proof } catch { $failed = $true }
    if (-not $failed -or [IO.Directory]::GetFileSystemEntries($audit).Length -ne 1) {
        throw 'Failed archive left temporary files.'
    }
    [IO.Directory]::Delete($blocked, $false)
    Write-Output 'PASS failed Windows archive preserved only the original destination'
    Confirm-ManagedComponentCleanup (Invoke-ManagedComponentCleanup)
    $savedReceipt = Get-Content -LiteralPath (Join-Path $env:ProgramData 'RelaxKonOS-Deployment/component-cleanup.json') -Raw | ConvertFrom-Json
    if (-not $savedReceipt.Succeeded) { throw 'Successful receipt was not preserved outside the data root.' }
    if ($env:DOTNET_ENVIRONMENT -ne 'FixtureEnvironment' -or $env:ASPNETCORE_ENVIRONMENT -ne 'FixtureEnvironment') { throw 'Cleanup leaked environment changes.' }
    $script:stale = $true
    $failed = $false
    try { Confirm-ManagedComponentCleanup (Invoke-ManagedComponentCleanup) } catch { $failed = $_.Exception.Message -like '*does not match this operation*' }
    if (-not $failed) { throw 'Another operation could reuse a stale successful receipt.' }
    $script:stale = $false
    $RemoveComponents = 'nginx,mihomo'
    Confirm-ManagedComponentCleanup (Invoke-ManagedComponentCleanup)
    $selectedReceipt = Get-Content -LiteralPath (Join-Path $env:ProgramData 'RelaxKonOS-Deployment/component-cleanup.json') -Raw | ConvertFrom-Json
    if ((@($selectedReceipt.Components | ForEach-Object { $_.Component }) -join ',') -ne 'nginx,mihomo') { throw 'Unselected components were cleaned up.' }
    Write-Output 'PASS: Windows cleanup refuses failed maintenance and preserves successful receipts.'
} finally {
    $env:ProgramData = $oldProgramData
    $env:DOTNET_ENVIRONMENT = $oldDotnet
    $env:ASPNETCORE_ENVIRONMENT = $oldAspnet
    $expectedPrefix = [IO.Path]::GetFullPath((Join-Path $repository '.tmp')).TrimEnd('\') + '\'
    if (-not [IO.Path]::GetFullPath($fixtureRoot).StartsWith($expectedPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe fixture path.' }
    if (Test-Path -LiteralPath $fixtureRoot) { Remove-Item -LiteralPath $fixtureRoot -Recurse -Force }
}
