# Execute both Windows modes against disposable roots, without registering any service.
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $repo 'deployment/windows/RelaxKonOSDatabaseRecovery.ps1')
$tokens = $null; $errors = $null
$source = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $repo 'deployment/bootstrap/Install-RelaxKonOS.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Invalid bootstrap syntax.' }
foreach ($name in 'Get-InstallStatePath','Read-InstallState','Open-ActivationRecord','Open-RetainedIdentity') {
    $def = $source.Find({param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    . ([scriptblock]::Create($def.Extent.Text))
}
$uninstaller = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $repo 'deployment/bootstrap/Uninstall-RelaxKonOS.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Invalid uninstaller syntax.' }
foreach ($name in 'Read-ActiveRemovalRecord','Read-RemovalHostIdentity','New-RetainedHostIdentity') {
    $def = $uninstaller.Find({param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    . ([scriptblock]::Create($def.Extent.Text))
}
function Assert-Refused([scriptblock]$Action, [string]$Message) {
    try { $result = & $Action }
    catch { if ($_.Exception.Message -like $Message) { return }; throw }
    if ($result -is [IDisposable]) { $result.Dispose() }
    throw "Unsafe installation accepted ($Message)."
}
foreach ($Mode in 'windowsSystem','windowsUser') {
    $case = Join-Path $repo ('.tmp\identity-' + [guid]::NewGuid().ToString('N'))
    $DataRoot = Join-Path $case 'data'
    $InstallRoot = Join-Path $case 'program'
    $store = Join-Path $DataRoot 'server'
    $copy = Join-Path $DataRoot 'deployment'
    $keys = Join-Path $copy 'appsettings.host.json'
    $config = Join-Path $InstallRoot 'appsettings.host.json'
    $path = Get-InstallStatePath
    try {
        $null = Open-RetainedIdentity (Read-InstallState)
        [void][IO.Directory]::CreateDirectory($store)
        [void][IO.Directory]::CreateDirectory($copy)
        [void][IO.Directory]::CreateDirectory($InstallRoot)
        $null = Open-RetainedIdentity (Read-InstallState)
        foreach ($name in 'event-alerts.db-wal','security-audit.db','relaxkonos.db-journal','unclaimed') {
            $orphan = Join-Path $store $name
            [IO.File]::WriteAllText($orphan, 'preserve')
            Assert-Refused { Open-RetainedIdentity (Read-InstallState) } 'Unclaimed server data.*'
            Assert-Refused { Read-ServerIdentity $DataRoot $config $InstallRoot $Mode } 'Unclaimed server data.*'
            if ([IO.File]::ReadAllText($orphan) -cne 'preserve') { throw 'Orphan data changed.' }
            [IO.File]::Delete($orphan)
        }
        $settings = @{ Jwt=@{Secret=('s' * 48)}; Observability=@{
            InstanceId=[guid]::NewGuid().ToString(); AuditHmacKey=[Convert]::ToBase64String([byte[]](1..48)) } }
        $original = $settings | ConvertTo-Json -Depth 4 -Compress
        [IO.File]::WriteAllText($keys,$original)
        $record = [ordered]@{ schemaVersion=1; installed=$false; version='1.2'; mode=$Mode
            installRoot=$InstallRoot; dataRoot=$DataRoot; installationId=('rki-' + [guid]::NewGuid().ToString('N'))
            networkProfile='local'; listenUrl='http://127.0.0.1:5000'; certificateMode='none'; fileAccess='restricted'
            previousVersion=$null; autoStart=$true; guardianEnabled=$false
            retainedIdentitySha256=(Get-FileHash -LiteralPath $keys).Hash; purgeDatabaseSha256=$null }
        $json = $record | ConvertTo-Json -Compress
        [IO.File]::WriteAllText($path,$json)
        $digest = $null
        $loaded = Read-InstallState ([ref]$digest)
        if (!$digest -or $digest -cne (Get-FileHash -LiteralPath $path).Hash) { throw 'Incorrect bound digest.' }
        $prior = Open-ActivationRecord $digest
        try {
            Assert-Refused { [IO.File]::WriteAllText($path,$json + ' ') } '*'
        } finally { $prior.Dispose() }
        [IO.File]::WriteAllText($path,$json + ' ')
        Assert-Refused { Open-ActivationRecord $digest } '*Changed installation file*'
        [IO.File]::WriteAllText($path,$json)
        "PASS $Mode bound installation bytes held through recovery, changed bytes refused"
        $handle = Open-RetainedIdentity $loaded
        $handle.Dispose()
        foreach ($field in 'installRoot','dataRoot','schemaVersion','version','mode') {
            $bad = $json | ConvertFrom-Json
            $bad.$field = 'invalid!'
            [IO.File]::WriteAllText($path, ($bad | ConvertTo-Json -Compress))
            Assert-Refused { Open-RetainedIdentity (Read-InstallState) } 'Invalid installation record.*'
        }
        foreach ($duplicate in 'installationId','InstaLLed','data\u0052oot') {
            [IO.File]::WriteAllText($path, ('{"' + $duplicate + '":"conflict",' + $json.Substring(1)))
            Assert-Refused { Read-InstallState } 'Invalid installation record.*'
        }
        [IO.File]::WriteAllText($path,$json)
        foreach ($file in $path,$keys) {
            $link = Join-Path $case 'alias'
            New-Item -ItemType HardLink -Path $link -Target $file | Out-Null
            try {
                $errorText = if ($file -eq $path) { 'Invalid installation record.*' } else { 'Missing or changed retained identity.*' }
                Assert-Refused { Open-RetainedIdentity (Read-InstallState) } $errorText
            } finally { [IO.File]::Delete($link) }
        }
        [IO.File]::WriteAllText($config, ($original.Replace($settings.Observability.InstanceId,[guid]::Empty.ToString())))
        Assert-Refused { Read-ServerIdentity $DataRoot $config $InstallRoot $Mode } 'Invalid host identity.*'
        [IO.File]::Delete($config)
        if ((Read-ServerIdentity $DataRoot $config $InstallRoot $Mode).Observability.InstanceId -cne $settings.Observability.InstanceId) {
            throw 'Retained identity was not selected.'
        }
        [IO.File]::WriteAllText($keys, $original + ' ')
        Assert-Refused { Read-ServerIdentity $DataRoot $config $InstallRoot $Mode } 'Invalid retained identity binding.*'
        [IO.File]::WriteAllText($keys, $original)
        $active = $json | ConvertFrom-Json
        $active.installed = $true
        $active.PSObject.Properties.Remove('retainedIdentitySha256')
        $active.PSObject.Properties.Remove('purgeDatabaseSha256')
        [IO.File]::WriteAllText($path, ($active | ConvertTo-Json -Compress))
        Assert-Refused { Read-ServerIdentity $DataRoot $config $InstallRoot $Mode } 'Invalid retained identity binding.*'
        # Even identical duplicate values would be collapsed by ConvertFrom-Json.
        $duplicate = $original.Replace('"Secret":', '"Se\u0063ret":"' + $settings.Jwt.Secret + '","Secret":')
        if ($duplicate -ceq $original) { throw 'Could not create nested duplicate fixture.' }
        $valid = $active | ConvertTo-Json -Compress
        $ExpectedInstallationId = $active.installationId
        $Text = @{ idMismatch='Unexpected id.' }
        $null = Read-ActiveRemovalRecord
        foreach ($invalid in @($json, ('{"insta\u006cled":false,' + $valid.Substring(1)),
                ($valid.Replace('"installed":true','"installed":"true"')),
                ($valid.Replace('127.0.0.1','0.0.0.0')),
                ($valid.Replace(':5000',':65536')),
                ($valid.Replace('http://','https://')),
                ($valid.Replace('"autoStart":true','"autoStart":1')),
                ($valid.Replace('"guardianEnabled":false','"guardianEnabled":"false"')),
                ($valid.Replace('"previousVersion":null','"previousVersion":"../2"')),
                ($valid + (' ' * 65536)))) {
            if ($invalid -ceq $valid) { throw 'Invalid test document was not generated.' }
            [IO.File]::WriteAllText($path,$invalid)
            Assert-Refused { Read-ActiveRemovalRecord } 'Refusing to remove an installation*'
        }
        [IO.File]::WriteAllText($path,$valid)
        $link = Join-Path $case 'record-link'
        New-Item -Path $link -ItemType HardLink -Target $path | Out-Null
        try { Assert-Refused { Read-ActiveRemovalRecord } 'Refusing to remove an installation*' }
        finally { [IO.File]::Delete($link) }
        $null = Read-ActiveRemovalRecord
        $activePayload = Join-Path $InstallRoot 'versions\1.2'
        $server = Join-Path $activePayload 'server'
        [void][IO.Directory]::CreateDirectory($server)
        $hostFile = Join-Path $server 'appsettings.host.json'
        [IO.File]::WriteAllText($hostFile,$duplicate)
        $initialHostDigest = (Get-FileHash -LiteralPath $hostFile).Hash
        Assert-Refused { Read-RemovalHostIdentity } 'Invalid host identity.*'
        [IO.File]::WriteAllText($hostFile,$original)
        $initialHostDigest = (Get-FileHash -LiteralPath $hostFile).Hash
        $null = Read-RemovalHostIdentity
        [IO.File]::AppendAllText($hostFile,' ')
        Assert-Refused { Read-RemovalHostIdentity } '*Changed installation file*'
        Write-Output "PASS $Mode uninstall refused ambiguous flags, version, record links, duplicate and changed identity"
        if ($Mode -eq 'windowsUser' -and !([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
                [Security.Principal.WindowsBuiltInRole]::Administrator)) {
            . (Join-Path $repo 'deployment/windows/RelaxKonOSPersonalRuntime.ps1')
            function Start-Process {
                param($FilePath,$WorkingDirectory,$WindowStyle,[switch]$PassThru,$ArgumentList)
                if ($FilePath -ne (Join-Path $server 'RelaxKonOS.Server.exe') -or $WorkingDirectory -ne $server -or
                    ($ArgumentList -join ' ') -cne '--urls http://127.0.0.1:5000') { throw 'Wrong personal startup arguments.' }
                throw 'Reached verified launch.'
            }
            $start = { Start-PersonalServer $InstallRoot $DataRoot }
            [IO.File]::WriteAllText($path,$valid.Replace('127.0.0.1','0.0.0.0'))
            Assert-Refused $start 'Invalid installation record.*'
            [IO.File]::WriteAllText($path,$valid)
            [IO.File]::Delete($hostFile)
            Assert-Refused $start 'Missing personal host identity.'
            [IO.File]::WriteAllText($hostFile,$duplicate)
            Assert-Refused $start 'Invalid host identity.*'
            [IO.File]::WriteAllText($hostFile,$original)
            Assert-Refused $start 'Reached verified launch.'
            Write-Output 'PASS windowsUser sign-in rejected conflicting listener, missing and duplicate host keys before mock launch'
        }
        [IO.File]::WriteAllText($config, $duplicate)
        Assert-Refused { Read-ServerIdentity $DataRoot $config $InstallRoot $Mode } 'Invalid host identity.*'
        Write-Output "PASS $Mode hard-linked record and identity refused, escaped duplicate host key refused"
        [IO.File]::WriteAllText($config, $original)
        $null = Read-ServerIdentity $DataRoot $config $InstallRoot $Mode
        [IO.File]::Delete($config)
        [IO.File]::WriteAllText($path, $json)
        [IO.File]::Delete($keys)
        Assert-Refused { Read-ServerIdentity $DataRoot $config $InstallRoot $Mode } 'Unclaimed server data.*'
        Write-Output "PASS $Mode fresh and retained identity, orphan data, conflicting roots, duplicate keys and invalid active host"
    } finally {
        if ([IO.Directory]::Exists($case) -and [IO.Path]::GetFullPath($case).StartsWith(
            (Join-Path $repo '.tmp\identity-'), [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $case -Force -Recurse
        }
    }
}
