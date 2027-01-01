# Never run an installer or change a service. Use the real uninstaller functions in a private tree.
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$verify = Join-Path $repo 'deployment/windows/RelaxKonOSDeploymentVerification.ps1'
. $verify
$engine = Join-Path $repo 'deployment/bootstrap/Uninstall-RelaxKonOS.ps1'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($engine,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw 'Invalid Windows uninstall engine' }
$source = $ast.Extent.Text
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $bytes = [Text.Encoding]::UTF8.GetBytes([IO.File]::ReadAllText($verify).Replace([string][char]13 + [char]10, [string][char]10))
    $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','')
} finally { $sha.Dispose() }
if (-not $source.Contains($hash)) { throw 'Uninstaller and verification source pins differ.' }
foreach ($name in @('Assert-GuardianTasks','Assert-ExternalGuardianPath','Remove-PlatformEntry','Remove-PlatformChildren','Publish-GuardianHandoff')) {
    $def = $ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$false)
    . ([scriptblock]::Create($def.Extent.Text))
}
function Reject-Handoff([scriptblock] $Action,[string] $Expected) {
    try { & $Action } catch { if ($_.Exception.Message -like "*$Expected*") { return }; throw }
    throw "Missing rejection for $Expected"
}
function Get-CimInstance {
    [CmdletBinding()]param([string] $ClassName,[string] $Filter)
    if ($ClassName -eq 'Win32_Service' -and $Filter -eq "Name='RelaxKonOSGuardian'") { return $script:svc }
    if ($ClassName -eq 'Win32_Process' -and $Filter -eq 'ProcessId=342') { return $script:running }
    throw 'Unexpected test query.'
}
function Invoke-CimMethod {
    [CmdletBinding()]param($InputObject,$MethodName)
    if ($MethodName -ne 'GetOwnerSid' -or $InputObject -ne $script:running) { throw 'Unexpected process query.' }
    [pscustomobject]@{ReturnValue=0; Sid='S-1-5-18'}
}
function Get-Acl { [CmdletBinding()]param($LiteralPath) $script:acl }
function sc.exe {
    if (($args -join ' ') -ne 'showsid RelaxKonOSServer') { throw 'Unexpected SCM operation' }
    $global:LASTEXITCODE = 0
    return 'S-1-5-80-1-2-3-4-5'
}
$script:acl = [Security.AccessControl.DirectorySecurity]::new()
$script:acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
$fixture = Join-Path $repo ('.tmp\guardian-handoff-' + [guid]::NewGuid().ToString('N'))
$InstallRoot = Join-Path $fixture 'program'
$DataRoot = Join-Path $fixture 'data'
$keepGuardian = $true
$agent = Join-Path $DataRoot 'guardian'
$config = Join-Path $agent 'guardian.json'
$exe = Get-GuardianProgramPath $InstallRoot '1.0'
$inputDir = Join-Path $InstallRoot 'versions\1.0\guardian'
$serverData = Join-Path $DataRoot 'server'
foreach ($dir in @($agent,$serverData,$inputDir,(Split-Path -Parent $exe))) { [IO.Directory]::CreateDirectory($dir) | Out-Null }
$cmd = '"' + $exe + '" --config "' + $config + '"'
$script:svc = [pscustomobject]@{ StartName='LocalSystem'; StartMode='Auto'; State='Running'; PathName=$cmd; ProcessId=342 }
$script:running = [pscustomobject]@{ ExecutablePath=$exe; CommandLine=$cmd }
$url = 'http://127.0.0.1:5000/healthz'
$settings = @{ pipeName='relaxkonos-guardian'; dataDirectory=$agent; sharedSecret=('X' * 64)
    protectedServerMonitor=@{serviceName='RelaxKonOSServer'; serverServiceSid='S-1-5-80-1-2-3-4-5'; healthUrl=$url} }
function Write-FixturePayload {
    [IO.Directory]::CreateDirectory($inputDir) | Out-Null
    [IO.File]::WriteAllText((Join-Path $inputDir 'RelaxKonOS.Guardian.Agent.exe'),'fixture')
}
try {
    Write-FixturePayload
    [IO.File]::WriteAllText($exe,'fixture')
    [IO.File]::WriteAllText($config,($settings | ConvertTo-Json))
    $script:svc.StartName = 'LocalService'
    Reject-Handoff { Get-GuardianHandoff $InstallRoot $DataRoot '1.0' $url } 'registration mismatch'
    $script:svc.StartName = 'LocalSystem'
    $script:running.CommandLine += ' --foreign'
    Reject-Handoff { Get-GuardianHandoff $InstallRoot $DataRoot '1.0' $url } 'configuration mismatch'
    $script:running.CommandLine = $cmd
    Reject-Handoff { Get-GuardianHandoff $InstallRoot $DataRoot '1.0' ($url + 'bad') } 'settings mismatch'
    $first = Get-GuardianHandoff $InstallRoot $DataRoot '1.0' $url
    $scripts = Join-Path $agent 'scripts.json'
    $jobs = Join-Path $agent 'workloads.json'
    [IO.File]::WriteAllText($scripts,'[{"state":"running"}]')
    Reject-Handoff { Assert-GuardianTasks } 'handed off'
    [IO.File]::WriteAllText($scripts,'[{"state":"succeeded"}]')
    $job = @{runAsIdentity='S-1-5-18';executablePath=(Join-Path $env:SystemRoot 'System32\where.exe');workingDirectory=$serverData;arguments=@()}
    [IO.File]::WriteAllText($jobs,(ConvertTo-Json -InputObject @($job)))
    Reject-Handoff { Assert-GuardianTasks } 'depends on platform'
    $job.workingDirectory = $fixture
    $job.arguments = @('--source=..\data')
    [IO.File]::WriteAllText($jobs,(ConvertTo-Json -InputObject @($job)))
    Reject-Handoff { Assert-GuardianTasks } 'workload arguments'
    $job.arguments = @('--flag')
    [IO.File]::WriteAllText($jobs,(ConvertTo-Json -InputObject @($job)))
    Assert-GuardianTasks
    $keepGuardian = $false
    Reject-Handoff { Assert-GuardianTasks } 'handed off'
    $keepGuardian = $true
    $marker = Join-Path $agent 'handoff.json'
    $state = @{version='1.0'}
    $confirmed = $first
    $guardianDirectory = $agent
    Publish-GuardianHandoff
    foreach ($delete in @($false,$true)) {
        Remove-PlatformChildren $InstallRoot 'guardian-service'
        if ($delete) { Remove-PlatformChildren $DataRoot 'guardian' }
        if ((Test-Path -LiteralPath $inputDir) -or (Test-Path -LiteralPath $serverData) -eq $delete -or
            -not (Test-Path -LiteralPath $exe) -or -not (Test-Path -LiteralPath $jobs)) { throw 'Wrong retention scope.' }
        Write-FixturePayload
        $second = Get-GuardianHandoff $InstallRoot $DataRoot '1.0' $url -Reattach
        if ($first.ProcessId -ne $second.ProcessId) { throw 'Agent changed.' }
    }
    [IO.File]::AppendAllText($config,' ')
    Reject-Handoff { Get-GuardianHandoff $InstallRoot $DataRoot '1.0' $url -Reattach } 'record mismatch'
    Write-Output 'PASS simulated Guardian handoff, PID, roots, tasks, settings, retention and platform purge.'
} finally {
    $prefix = [IO.Path]::GetFullPath((Join-Path $repo '.tmp\guardian-handoff-'))
    if (-not [IO.Path]::GetFullPath($fixture).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
        (Get-Item -LiteralPath $fixture -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe fixture' }
    Remove-Item -LiteralPath $fixture -Recurse -Force
}
