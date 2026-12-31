# Execute both Windows modes against disposable roots, without registering any service.
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $repo 'deployment/windows/RelaxKonOSDatabaseRecovery.ps1')
$tokens = $null; $errors = $null
$source = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $repo 'deployment/bootstrap/Install-RelaxKonOS.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Invalid bootstrap syntax.' }
foreach ($name in 'Get-InstallStatePath','Read-InstallState','Open-RetainedIdentity') {
    $def = $source.Find({param($node)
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
            retainedIdentitySha256=(Get-FileHash -LiteralPath $keys).Hash; purgeDatabaseSha256=$null }
        $json = $record | ConvertTo-Json -Compress
        [IO.File]::WriteAllText($path,$json)
        $handle = Open-RetainedIdentity (Read-InstallState)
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
