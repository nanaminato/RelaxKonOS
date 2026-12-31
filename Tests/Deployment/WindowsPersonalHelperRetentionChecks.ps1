# Run only the file-management functions on a new, disposable tree.
# No installation, service, user profile or firewall settings are accessed.
[CmdletBinding()]
param([string] $Engine)
if (!$Engine) { $Engine = Join-Path $PSScriptRoot '../../deployment/windows/Set-RelaxKonOSPersonalPrivileges.ps1' }
$ErrorActionPreference = 'Stop'
$tokens = $errors = $null
. (Join-Path (Split-Path -Parent $Engine) 'RelaxKonOSDatabaseRecovery.ps1')
$ast = [Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath $Engine).Path,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw 'Invalid personal privilege script.' }
foreach ($name in 'Assert-NoReparse','Open-HelperConfiguration','Get-PersonalHelperPayloads','Remove-PersonalHelperFiles') {
    $functionAst = @($ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq $name},$false))
    if ($functionAst.Count -ne 1) { throw "Missing or duplicate $name." }
    . ([scriptblock]::Create($functionAst[0].Extent.Text))
}
$branch = $ast.Extent.Text.Split([string[]]@("if (" + '$request.action' + " -eq 'uninstall') {"),[StringSplitOptions]::None)
if ($branch.Length -ne 2) { throw 'Unexpected uninstall flow.' }
$body = $branch[1].Substring(0,$branch[1].IndexOf('exit 0'))
if ($body.IndexOf('Get-PersonalHelperPayloads') -lt 0 -or
    $body.IndexOf('Get-PersonalHelperPayloads') -gt $body.IndexOf('Stop-Service') -or
    !$body.Contains('if ($existing) { Remove-PersonalHelperFiles $removal }') -or $body.Contains('Remove-Item')) {
    throw 'Expected a checked Helper removal before service changes and no root sweep.'
}
$base = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$fixture = [IO.Path]::Combine($base,'rk-helper-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $fixture
$root = Join-Path $fixture 'program files\personal'
$configPath = Join-Path $root 'helper.json'
function Invoke-Removal {
    $locked = Open-HelperConfiguration
    try { Remove-PersonalHelperFiles $locked }
    finally { $locked.Dispose() }
}
function New-HelperSample {
    foreach ($sub in 'payload','payload.previous','module-host\runtime-test') {
        $dir = [IO.Directory]::CreateDirectory((Join-Path $root $sub))
        [IO.File]::WriteAllText((Join-Path $dir.FullName 'binary'), 'program')
    }
    [IO.File]::WriteAllText($configPath,'{}')
}
function Assert-PayloadRemoved {
    foreach ($sub in 'payload','payload.previous','module-host','helper.json') {
        if (Test-Path -LiteralPath (Join-Path $root $sub)) { throw 'Helper programs or configuration survived.' }
    }
}
try {
    # Run only the same request decoder used inside the UAC host.
    $start = $ast.Extent.Text.IndexOf('$inputFile = ')
    $end = $ast.Extent.Text.IndexOf('$sid = [string]$request.ownerSid')
    if ($start -lt 0 -or $end -le $start) { throw 'Missing UAC request decoder.' }
    $decode = [scriptblock]::Create($ast.Extent.Text.Substring($start,$end-$start))
    $RequestPath = Join-Path $fixture 'request.json'
    $unicode = 'C:\' + [char]0x6587 + [char]0x4ef6
    $json = '{"fileRoots":["C:\\ascii","C:\\' + [char]0x6587 + [char]0x4ef6 + '"]}'
    [IO.File]::WriteAllText($RequestPath,$json,[Text.UTF8Encoding]::new($false))
    . $decode
    if ($request.fileRoots.Count -ne 2 -or $request.fileRoots[0] -cne 'C:\ascii' -or
        $request.fileRoots[1] -cne $unicode) { throw 'UAC file roots changed.' }
    foreach ($invalid in 'duplicate','invalidUtf8') {
        if ($invalid -eq 'duplicate') {
            [IO.File]::WriteAllText($RequestPath,'{"action":"install","\u0061ction":"uninstall"}')
        } else {
            $bytes = [Text.Encoding]::UTF8.GetBytes($json)
            $bytes[16] = 0xff
            [IO.File]::WriteAllBytes($RequestPath,$bytes)
        }
        $refused = $false
        try { . $decode } catch { $refused = $true }
        if (!$refused) { throw "Accepted $invalid UAC request." }
    }
    [IO.File]::Delete($RequestPath)
    'PASS personal Helper preserved BOM-less UTF-8 roots and refused duplicate fields and malformed UTF-8'
    New-HelperSample
    $held = [IO.File]::OpenRead($configPath)
    try {
        try { Invoke-Removal; throw 'Accepted locked configuration.' }
        catch { if ($_.Exception.Message -ne 'Cannot reserve the personal Helper configuration.') { throw } }
    } finally { $held.Dispose() }
    $aliasPath = Join-Path $fixture 'second-link'
    New-Item -ItemType HardLink -Path $aliasPath -Target $configPath | Out-Null
    try {
        try { Invoke-Removal; throw 'Accepted linked configuration.' }
        catch { if ($_.Exception.Message -ne 'Cannot reserve the personal Helper configuration.') { throw } }
    } finally { [IO.File]::Delete($aliasPath) }
    [IO.File]::SetAttributes($configPath,'ReadOnly')
    try {
        try { Invoke-Removal; throw 'Accepted read-only configuration.' }
        catch { if ($_.Exception.Message -ne 'Read-only Helper configuration.') { throw } }
    } finally { [IO.File]::SetAttributes($configPath,'Normal') }
    if (!(Test-Path (Join-Path $root 'payload\binary'))) { throw 'Removed payload on reservation failure.' }
    'PASS personal Helper refused locked, linked and read-only configuration before program removal'
    Invoke-Removal
    if (Test-Path -LiteralPath $root) { throw 'Empty Helper root survived.' }
    Write-Output 'PASS clean personal Helper removed its programs, configuration and empty root'
    New-HelperSample
    $retained = @('webserver\nginx\conf\nginx.conf','webserver\nginx-retained-test\html\index.html',
        'runtimes\frp\config\instance\frpc.toml','runtimes\frp\versions\frpc.exe','foreign\payload','unrelated.txt')
    foreach ($sub in $retained) {
        $file = Join-Path $root $sub
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        [IO.File]::WriteAllText($file,$sub)
    }
    $link = Join-Path $root 'module-host\runtime-test\link'
    $null = New-Item -ItemType Junction -Path $link -Target (Join-Path $root 'webserver')
    try {
        try { Invoke-Removal; throw 'Junction accepted.' }
        catch { if ($_.Exception.Message -ne 'Linked Helper program entry.') { throw } }
        if (!(Test-Path -LiteralPath $configPath) -or !(Test-Path -LiteralPath (Join-Path $root 'payload\binary'))) {
            throw 'Partial deletion before checking the final subtree.'
        }
    } finally { [IO.Directory]::Delete($link,$false) }
    Write-Output 'PASS personal Helper refused nested junction before touching programs or owner configuration'
    Invoke-Removal
    Assert-PayloadRemoved
    New-HelperSample
    [IO.File]::Delete((Join-Path $root 'payload.previous\binary'))
    [IO.Directory]::Delete((Join-Path $root 'payload.previous'),$false)
    Invoke-Removal
    Assert-PayloadRemoved
    foreach ($sub in $retained) {
        if ([IO.File]::ReadAllText((Join-Path $root $sub)) -cne $sub) { throw 'Retained file changed.' }
    }
    Write-Output 'PASS repeated Helper removal preserved active and retained Nginx, FRP configuration and binaries, and unrelated siblings'
} finally {
    $resolved = (Resolve-Path -LiteralPath $fixture).Path
    if ($resolved -cne $fixture -or [IO.Path]::GetDirectoryName($resolved) -ine $base.TrimEnd('\') -or
        [IO.Path]::GetFileName($resolved) -cnotmatch '^rk-helper-[0-9a-f]{32}$' -or
        ((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ($link -and (Test-Path -LiteralPath $link))) { throw 'Unexpected test directory.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
