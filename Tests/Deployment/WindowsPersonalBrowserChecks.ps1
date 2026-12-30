#requires -Version 7.5
# Extract only the assertions. Never run the deployment entry point on this machine.
$ErrorActionPreference = 'Stop'
$path = Join-Path $PSScriptRoot 'WindowsStatelessAcceptance.ps1'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw 'Invalid Windows acceptance script.' }
foreach ($name in 'Get-PersonalRecordProcess','Assert-TestListener','Assert-Blocked','Assert-PersonalBackupStop','Assert-EmptyPersonalNginxStorage','Assert-PersonalRecordRemoval') {
    $definition = $ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $node.Name -eq $name},$true)
    if (!$definition) { throw "Missing $name." }
    . ([scriptblock]::Create($definition.Extent.Text))
}
function Assert-Refused([scriptblock]$Action,[string]$Reason) {
    try { & $Action } catch {
        if ($_.Exception.Message -cne $Reason) { throw }
        return
    }
    throw "Expected rejection: $Reason"
}
$personalRecords = $true
$personalNginx = $false
$identity = @{User=@{Value='fixture-sid'}}
$original = @('fixture-installation')
$assignment = $ast.Find({param($node) $node -is [Management.Automation.Language.AssignmentStatementAst] -and
    $node.Left.Extent.Text -match '\$services$'}, $true)
if (!$assignment) { throw 'Missing service selection.' }
$personal = $true
. ([scriptblock]::Create($assignment.Extent.Text))
if ($services.Count -ne 1 -or $services[0] -cne 'RelaxKonOSPersonalHelper-fixture-sid') { throw 'Wrong personal service name.' }
$port = 10001
$options = @{}
$root = [IO.Directory]::CreateTempSubdirectory('rk-personal-check-')
try {
    $data = $root.FullName
    $program = Join-Path $data program
    $state = @{installed=$true; installationId=$original[0]; mode='windowsUser'; version='1.0-dev'; installRoot=$program; dataRoot=$data}
    $process = @{Id=123; StartTime=[datetime]::UtcNow; SessionId=[Diagnostics.Process]::GetCurrentProcess().SessionId
        Path=(Join-Path $program 'versions\1.0-dev\server\RelaxKonOS.Server.exe')}
    $runtimePath = Join-Path $data runtime.json
    $listener = @{LocalAddress='127.0.0.1'; OwningProcess=123}
    $processOwner = @{Sid=$identity.User.Value; ReturnValue=0}
    $helper = @{ProcessId=222}
    function Save-Runtime {
        $row = @{pid=$process.Id; executable=$process.Path; startedAtUtc=$process.StartTime.ToString('O')}
        [IO.File]::WriteAllText($runtimePath, ($row | ConvertTo-Json))
    }
    function Read-Record { $state }
    function Get-Process($Id) { if ($Id -ne $process.Id) { throw 'Wrong PID.' }; $process }
    function Get-CimInstance($ClassName,$Filter) {
        if ($ClassName -eq 'Win32_Service' -and $Filter -eq "Name='RelaxKonOSPersonalHelper-fixture-sid'") { return $helper }
        if ($ClassName -eq 'Win32_Process' -and $Filter -eq "ProcessId=$($process.Id)") { return $process }
        throw 'Unexpected WMI query.'
    }
    function Invoke-CimMethod($InputObject,$MethodName) {
        if ($MethodName -ne 'GetOwnerSid' -or $InputObject.Id -ne $process.Id) { throw 'Wrong owner query.' }
        $processOwner
    }
    function Get-NetTCPConnection($State,$LocalPort) {
        if ($State -ne 'Listen' -or $LocalPort -ne $port) { throw 'Wrong socket.' }
        $listener
    }
    function Assert-Health { }
    Save-Runtime
    Assert-TestListener
    foreach ($case in @(
        @($state,'installationId','other'), @($state,'mode','windowsSystem'),
        @($process,'SessionId',-1), @($process,'Path','swapped.exe'),
        @($process,'StartTime',$process.StartTime.AddSeconds(1)),
        @($processOwner,'Sid','other'), @($processOwner,'ReturnValue',2)
    )) {
        $object,$key,$value = $case
        $saved = $object[$key]
        $object[$key] = $value
        Assert-Refused { Assert-TestListener } 'Unexpected personal Server process.'
        $object[$key] = $saved
    }
    $state.version = '..'
    Assert-Refused { Assert-TestListener } 'Invalid personal runtime registration.'
    $state.version = '1.0-dev'
    $listener.LocalAddress = '0.0.0.0'
    Assert-Refused { Assert-TestListener } 'Unexpected local listener.'
    $listener.LocalAddress = '::1'
    $listener.OwningProcess = 124
    Assert-Refused { Assert-TestListener } 'Unexpected local listener.'
    $listener.OwningProcess = 123
    Assert-TestListener
    Write-Output 'PASS personal browser installation, account, session, start time, executable and listener checks'
    $uninstall = { throw 'blocked' }
    Assert-Blocked @{} 'blocked'
    $uninstall = { $helper.ProcessId++; throw 'blocked' }
    Assert-Refused { Assert-Blocked @{} 'blocked' } 'Service restarted during preflight.'
    $uninstall = { $process.StartTime = $process.StartTime.AddSeconds(1); Save-Runtime; throw 'blocked' }
    Assert-Refused { Assert-Blocked @{} 'blocked' } 'Personal Core restarted during preflight.'
    Write-Output 'PASS personal browser preflight detects Helper and Core restarts'
    $browser = @('browser.bookmarks','browser.history')
    $rows = @('plan','revision','plan','browser.bookmarks','browser.history','platform.binaries') |
        ForEach-Object { [pscustomobject]@{targetId=$_} }
    $receipt = @{succeeded=$true; completed=$rows; failed=@(); notExecuted=@(); recoveryMaterialPreserved=$true}
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false $browser } 'Personal runtime or Helper survived removal.'
    $failedBackup = @{recoveryMaterialPreserved=$true; completed=@('plan','revision','plan')
        notExecuted=@(@{targetId='platform.binaries'})}
    $process.HasExited = $true
    $helper.State = 'Running'
    $previousHelper = $helper.ProcessId
    $issue = 'Unexpected personal backup stop boundary.'
    Assert-Refused { Assert-PersonalBackupStop $failedBackup $process $previousHelper } $issue
    [IO.File]::Delete($runtimePath)
    Assert-PersonalBackupStop $failedBackup $process $previousHelper
    $process.HasExited = $false
    Assert-Refused { Assert-PersonalBackupStop $failedBackup $process $previousHelper } $issue
    $process.HasExited = $true
    $helper.ProcessId++
    Assert-Refused { Assert-PersonalBackupStop $failedBackup $process $previousHelper } $issue
    $helper.ProcessId = $previousHelper
    $failedBackup.notExecuted[0].targetId = 'platform.data'
    Assert-Refused { Assert-PersonalBackupStop $failedBackup $process $previousHelper } $issue
    $failedBackup.notExecuted[0].targetId = 'platform.binaries'
    $failedBackup.recoveryMaterialPreserved = $false
    Assert-Refused { Assert-PersonalBackupStop $failedBackup $process $previousHelper } $issue
    Write-Output 'PASS personal locked backup requires stopped Core, unchanged Helper and retained program and recovery material'
    Assert-PersonalRecordRemoval $receipt $false $browser
    $errorText = 'Unexpected personal record removal receipt.'
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $true $browser } $errorText
    $receipt.completed += [pscustomobject]@{targetId='platform.data'}
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $true $browser } $errorText
    $receipt.recoveryMaterialPreserved = $false
    Assert-PersonalRecordRemoval $receipt $true $browser
    $receipt.notExecuted = @('leftover')
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $true $browser } $errorText
    $receipt.notExecuted = @()
    $receipt.completed[4].targetId = 'browser.bookmarks'
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $true $browser } $errorText
    $backups = @(('application-deployments.definition-backup.' + ('a'*32)), ('application-deployments.definition-backup.' + ('b'*32)))
    $receipt.completed = @('plan','revision','plan','platform.binaries','platform.data') | ForEach-Object { [pscustomobject]@{targetId=$_} }
    Assert-PersonalRecordRemoval $receipt $true @()
    $receipt.recoveryMaterialPreserved = $true
    $receipt.completed = (@('plan','revision','plan') + $backups + 'platform.binaries') | ForEach-Object { [pscustomobject]@{targetId=$_} }
    Assert-PersonalRecordRemoval $receipt $false $backups
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false $backups[1,0] } $errorText
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false $browser } $errorText
    $sources = @(('docker.compose-sources.' + ('c'*32)), ('docker.compose-sources.' + ('d'*32)))
    $receipt.completed = (@('plan','revision','plan') + $sources + 'platform.binaries') | ForEach-Object { [pscustomobject]@{targetId=$_} }
    Assert-PersonalRecordRemoval $receipt $false $sources
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false $backups } $errorText
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false $sources[1,0] } $errorText
    $instance = 'application-deployments.instances.' + ('e'*32)
    $receipt.completed = @('plan','revision','plan',$instance,'platform.binaries') | ForEach-Object { [pscustomobject]@{targetId=$_} }
    Assert-PersonalRecordRemoval $receipt $false @($instance)
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false @($sources[0]) } $errorText
    $proxy = @('browser.bookmarks', ('proxy.profiles.' + ('1'*32)), ('proxy.subscriptions.' + ('2'*32)))
    $receipt.completed = (@('plan','revision','plan') + $proxy + 'platform.binaries') | ForEach-Object { [pscustomobject]@{targetId=$_} }
    Assert-PersonalRecordRemoval $receipt $false $proxy
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false $proxy[0,2,1] } $errorText
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false $proxy[0,1] } $errorText
    $definition = 'tunnels.definitions.' + ('5'*32)
    $profile = 'tunnels.profiles.' + ('5'*32)
    $receipt.completed = @('plan','revision','plan','browser.bookmarks',$definition,'platform.binaries') |
        ForEach-Object { [pscustomobject]@{targetId=$_} }
    Assert-PersonalRecordRemoval $receipt $false @('browser.bookmarks',$definition)
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false @('browser.bookmarks',$profile) } $errorText
    $leaves = @(('certificates.leaves.' + ('6'*32)), ('certificates.leaves.' + ('7'*32)))
    $receipt.completed = (@('plan','revision','plan') + $leaves + 'platform.binaries') | ForEach-Object { [pscustomobject]@{targetId=$_} }
    Assert-PersonalRecordRemoval $receipt $false $leaves
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false $leaves[1,0] } $errorText
    Assert-Refused { Assert-PersonalRecordRemoval $receipt $false $sources } $errorText
    $storage = [IO.Directory]::CreateTempSubdirectory('rk-nginx-check-')
    try {
        $web = $storage.CreateSubdirectory('webserver')
        Assert-EmptyPersonalNginxStorage $storage.FullName
        & {
            $personalNginx = $true
            function Assert-EmptyPersonalNginxStorage([string]$Root) {
                if ($Root -cne (Join-Path $env:ProgramFiles 'RelaxKonOS-Personal\fixture-sid')) { throw 'Wrong SID root.' }
            }
            $target = 'webserver.nginx-retained.' + ('a'*32)
            $receipt = @{succeeded=$true; failed=@(); notExecuted=@(); recoveryMaterialPreserved=$true}
            $receipt.completed = @('plan','revision','plan',$target,'platform.binaries') |
                ForEach-Object { [pscustomobject]@{targetId=$_} }
            Assert-PersonalRecordRemoval $receipt $false @($target)
            Assert-Refused { Assert-PersonalRecordRemoval $receipt $false @('webserver.nginx-retained.' + ('b'*32)) } $errorText
            Assert-Refused { Assert-PersonalRecordRemoval $receipt $true @($target) } $errorText
        }
        foreach ($path in (Join-Path $storage.FullName 'helper.json'), (Join-Path $web.FullName 'pending.json')) {
            [IO.File]::WriteAllText($path, '{}')
            try { Assert-Refused { Assert-EmptyPersonalNginxStorage $storage.FullName } 'Unexpected personal Nginx or Helper leftovers.' }
            finally { [IO.File]::Delete($path) }
        }
        $web.Delete()
        Assert-Refused { Assert-EmptyPersonalNginxStorage $storage.FullName } 'Unexpected personal Nginx or Helper leftovers.'
    } finally { $storage.Delete() }
    Write-Output 'PASS personal Nginx only accepts an empty protected webserver directory, rejects Helper or journal remnants'
    Write-Output 'PASS personal certificate receipt order and source substitution refusal'
    Write-Output 'PASS personal tunnel definition receipt and profile substitution refusal'
    Write-Output 'PASS personal proxy profile and subscription order, missing record and swapped receipt refused'
    Write-Output 'PASS personal retained instance exact receipt and Compose substitution refusal'
    Write-Output 'PASS personal Compose exact order, reversed projects and substituted backup batch refused'
    Write-Output 'PASS personal backup selection, swapped receipts, browser substitution and final purge'
    Write-Output 'PASS personal browser exact keep and purge selections, recovery flag and residual runtime checks'
} finally {
    if ([IO.File]::Exists($runtimePath)) { [IO.File]::Delete($runtimePath) }
    $root.Delete()
}
