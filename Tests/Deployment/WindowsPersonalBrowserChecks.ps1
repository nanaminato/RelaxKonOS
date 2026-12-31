#requires -Version 7.5
# Extract only the assertions. Never run the deployment entry point on this machine.
$ErrorActionPreference = 'Stop'
$path = Join-Path $PSScriptRoot 'WindowsStatelessAcceptance.ps1'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw 'Invalid Windows acceptance script.' }
foreach ($name in 'Get-PersonalRecordProcess','Assert-TestListener','Assert-Blocked','Assert-PersonalBusinessStop','Start-PersonalDeploymentFixture','Assert-DeploymentSibling','Assert-DetachedDeployment','Get-NginxLauncherSnapshot','Get-IndexLength','Test-ReadSharingViolation','Assert-EmptyPersonalNginxStorage','Assert-PersonalRecordRemoval') {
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
    $audit = [IO.Directory]::CreateTempSubdirectory('rk-launcher-check-')
    try {
        $operations = $audit.CreateSubdirectory('operations')
        $fixture = Join-Path $operations.FullName 'test.json'
        [IO.File]::WriteAllText($fixture,'first')
        [IO.File]::WriteAllText((Join-Path $audit.FullName 'deploy.lock'),'')
        $baseline = Get-NginxLauncherSnapshot $audit.FullName
        [IO.File]::WriteAllText($fixture,'other')
        if ((Get-NginxLauncherSnapshot $audit.FullName) -ceq $baseline) { throw 'Missed launcher drift.' }
        [IO.File]::WriteAllText((Join-Path $audit.FullName 'component-cleanup.json'),'')
        Assert-Refused { Get-NginxLauncherSnapshot $audit.FullName } 'Unexpected receipt directory.'
    } finally { $audit.Delete($true) }
    Write-Output 'PASS Nginx recovery detects launcher drift and refuses existing component receipts'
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
    $issue = 'Unexpected personal business stop boundary.'
    Assert-Refused { Assert-PersonalBusinessStop $failedBackup $process $previousHelper } $issue
    [IO.File]::Delete($runtimePath)
    Assert-PersonalBusinessStop $failedBackup $process $previousHelper
    $process.HasExited = $false
    Assert-Refused { Assert-PersonalBusinessStop $failedBackup $process $previousHelper } $issue
    $process.HasExited = $true
    $helper.ProcessId++
    Assert-Refused { Assert-PersonalBusinessStop $failedBackup $process $previousHelper } $issue
    $helper.ProcessId = $previousHelper
    $failedBackup.notExecuted[0].targetId = 'platform.data'
    Assert-Refused { Assert-PersonalBusinessStop $failedBackup $process $previousHelper } $issue
    $failedBackup.notExecuted[0].targetId = 'platform.binaries'
    $failedBackup.recoveryMaterialPreserved = $false
    Assert-Refused { Assert-PersonalBusinessStop $failedBackup $process $previousHelper } $issue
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
    & {
        $before = '{"applications":[{"id":"keep","name":"original"}],"revisions":[{"applicationId":"keep","id":"old","limits":{"cpu":1}},{"applicationId":"keep","id":"new"},{"applicationId":"remove","id":"other"}]}' | ConvertFrom-Json
        $json = '{"applications":[{"id":"keep","name":"original"}],"revisions":[{"applicationId":"keep","id":"new"},{"applicationId":"keep","id":"old","limits":{"cpu":1}}]}'
        $target = $before.applications[0]
        Assert-DeploymentSibling $before $target ($json | ConvertFrom-Json)
        foreach ($change in 'duplicate','content','instance','missing','foreign') {
            $after = $json | ConvertFrom-Json
            switch ($change) {
                duplicate { $after.revisions[0] = $after.revisions[1] }
                content { $after.revisions[1].limits.cpu = 2 }
                instance { $after.applications[0].name = 'changed' }
                missing { $after.revisions = @($after.revisions[0]) }
                foreign { $after.revisions[1].applicationId = 'remove' }
            }
            Assert-Refused { Assert-DeploymentSibling $before $target $after } 'Unselected deployment or its revisions changed.'
        }
        'PASS unselected deployment and revisions matched regardless of order, refused duplicates, changes and omissions'
    }
    & {
        $folder = $root.CreateSubdirectory('detached')
        $splitRoot = $folder.CreateSubdirectory('private-inputs')
        $expected = @{}
        $files = @()
        try {
            foreach ($leaf in 'catalog.json','operations.json','secrets.json') {
                $path = Join-Path $folder.FullName $leaf
                $files += $path
                [IO.File]::WriteAllText($path,$leaf)
                $expected[$leaf] = (Get-FileHash -LiteralPath $path).Hash
            }
            $splitFile = Join-Path $splitRoot.FullName 'secrets.json'
            $files += $splitFile
            [IO.File]::WriteAllText($splitFile,'secrets.json')
            foreach ($split in $false,$true) {
                Assert-DetachedDeployment $folder.FullName $split $expected
                foreach ($leaf in $expected.Keys) {
                    $path = if ($split -and $leaf -eq 'secrets.json') { $splitFile } else { Join-Path $folder.FullName $leaf }
                    [IO.File]::WriteAllText($path,'replacement')
                    Assert-Refused { Assert-DetachedDeployment $folder.FullName $split $expected } "Detached deployment changed $leaf."
                    [IO.File]::WriteAllText($path,$leaf)
                }
            }
            Write-Output 'PASS colocated and separate deployment layouts refused catalog, operation and ciphertext changes even with an identical alternate input'
        } finally {
            foreach ($file in $files) { [IO.File]::Delete($file) }
            $splitRoot.Delete()
            $folder.Delete()
        }
    }
    & {
        $names = 'DOCKER_HOST','Path','ApplicationDeployments__RootDirectory','ApplicationDeployments__SecretDirectory'
        $originalEnv = @{}
        foreach ($name in $names) { $originalEnv[$name] = [Environment]::GetEnvironmentVariable($name) }
        $cli = $root.FullName
        $fake = Join-Path $cli 'docker.exe'
        $leafName = 'registered-deployments'
        $inputsRoot = Join-Path $data 'server\private-inputs'
        function Start-PersonalServer {
            if ($env:ApplicationDeployments__RootDirectory -cne "data/$leafName" -or
                $env:ApplicationDeployments__SecretDirectory -cne $inputsRoot) { throw 'Wrong deployment paths.' }
            if ($withInventory) {
                if ($env:Path -cne "$cli;$($originalEnv.Path)" -or $env:DOCKER_HOST -cne 'npipe:////./pipe/docker_engine') {
                    throw 'Missing inventory settings.'
                }
                throw 'Simulated start failure.'
            }
            if ($env:Path -cne $originalEnv.Path -or $env:DOCKER_HOST -cne $originalEnv.DOCKER_HOST) {
                throw 'Inventory leaked to recovery.'
            }
        }
        try {
            $env:ApplicationDeployments__RootDirectory = 'unrelated'
            Assert-Refused { Start-PersonalDeploymentFixture } 'Unexpected personal deployment overrides.'
            $env:ApplicationDeployments__RootDirectory = $env:ApplicationDeployments__SecretDirectory = $null
            $customCatalog = $separateInputs = $withInventory = $true
            [IO.File]::WriteAllBytes($fake, [byte[]]@())
            Assert-Refused { Start-PersonalDeploymentFixture -UseInventory } 'Simulated start failure.'
            [IO.File]::Delete($fake)
            $withInventory = $false
            Start-PersonalDeploymentFixture
            if ($null -ne $env:ApplicationDeployments__RootDirectory -or $null -ne $env:ApplicationDeployments__SecretDirectory) {
                throw 'Deployment settings remained after restart.'
            }
        } finally {
            [IO.File]::Delete($fake)
            foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name,$originalEnv[$name]) }
        }
    }
    Write-Output 'PASS personal deployment isolated roots, failed start cleanup and recovery without inventory overrides'
    $storage = [IO.Directory]::CreateTempSubdirectory('rk-nginx-check-')
    try {
        $html = $storage.CreateSubdirectory('html')
        $file = Join-Path $html.FullName 'index.html'
        try {
            $missing = 'Missing protected sample site.'
            Assert-Refused { Get-IndexLength $storage.FullName } $missing
            [IO.File]::WriteAllBytes($file,[byte[]]@())
            Assert-Refused { Get-IndexLength $storage.FullName } $missing
            $locked = [IO.File]::Open($file,'Open','Write','None')
            try {
                $locked.WriteByte(42)
                $locked.Flush($true)
                if (!(Test-ReadSharingViolation $file)) { throw 'Missing exclusive hold.' }
                if ((Get-IndexLength $storage.FullName) -ne 1) { throw 'Wrong sample length.' }
            } finally { $locked.Dispose() }
            if (Test-ReadSharingViolation $file) { throw 'Unblocked input mistaken for exclusive lock.' }
        } finally {
            [IO.File]::Delete($file)
            $html.Delete()
        }
        Write-Output 'PASS personal site entry checked without opening its contents, missing and empty samples refused'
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
