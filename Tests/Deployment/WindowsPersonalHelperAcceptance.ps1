# Elevated half only. This does not exercise the non-elevated desktop or UAC.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Bundle, [switch] $ConfirmMachineChanges, [string] $NginxOwnerHarness)
$ErrorActionPreference = 'Stop'
$admin = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if ($PSVersionTable.PSVersion -lt [version]'7.5' -or !$ConfirmMachineChanges -or !$admin.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or
    (Get-Service 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or
    (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\ProductOptions').ProductType -ne 'WinNT') {
    throw 'Use a clean disposable workstation with explicit confirmation and an administrator token.'
}
$Bundle = (Resolve-Path -LiteralPath $Bundle).Path
$engine = Join-Path $Bundle 'deployment\windows\Set-RelaxKonOSPersonalPrivileges.ps1'
$payload = Join-Path $Bundle 'payload\windows'
$ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
if (!(Test-Path -LiteralPath $engine -PathType Leaf) -or
    ((Get-Item -LiteralPath $Bundle).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    (Get-ChildItem -LiteralPath $Bundle -Force -Recurse -Attributes ReparsePoint)) { throw 'Invalid release.' }
$name = 'rkhelper' + [guid]::NewGuid().ToString('N').Substring(0,9)
$profilePath = Join-Path "$env:SystemDrive\Users" $name
if (Test-Path -LiteralPath $profilePath) { throw 'Unexpected profile.' }
$password = ConvertTo-SecureString ('Zz6!' + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(30))) -AsPlainText -Force
$user = New-LocalUser -Name $name -Password $password -AccountExpires (Get-Date).AddMinutes(15)
$sid = $user.SID.Value
$service = "RelaxKonOSPersonalHelper-$sid"
$root = Join-Path $env:ProgramFiles "RelaxKonOS-Personal\$sid"
$personal = Join-Path $profilePath 'AppData\Local\RelaxKonOS-Personal'
$source = Join-Path $personal 'program\versions\test'
$request = Join-Path $personal 'data\request.json'
$owned = $false
function Invoke-TestHelper([string] $Action, [switch]$ExpectBusy, [switch]$ExpectRecovery) {
    $body = @{ownerSid=$sid;action=$Action;helperSource=(Join-Path $source 'privileged-helper')
        fileAccess='restricted';fileRoots=@();addFirewallRule=$false;removeFirewallRules=$false}
    if ($ExpectRecovery) {
        # Fail listener validation after publishing a different policy, before any firewall calls.
        $body.fileAccess = 'whitelist'
        $body.fileRoots = @(Join-Path $personal 'data')
        $body.addFirewallRule = $true
        $body.listenUrl = 'file:///invalid'
    }
    [IO.File]::WriteAllText($request,($body | ConvertTo-Json))
    $messages = & $ps -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File $engine -RequestPath $request 2>&1
    if ($ExpectRecovery) {
        if (!$LASTEXITCODE -or ($messages -join ' ') -notmatch 'Invalid listener') { throw 'Expected post-publication failure.' }
        return
    }
    if ($ExpectBusy) {
        if (!$LASTEXITCODE -or ($messages -join ' ') -notmatch 'Cannot reserve the personal Helper configuration') {
            throw 'Expected Helper configuration reservation refusal.'
        }
        return
    }
    if ($LASTEXITCODE -ne 0) { throw "Helper $Action failed." }
}
function Assert-PrivateConfiguration {
    $acl = Get-Acl -LiteralPath "$root\helper.json"
    $type = [Security.Principal.SecurityIdentifier]
    $rules = @($acl.GetAccessRules($true,$true,$type))
    if (!$acl.AreAccessRulesProtected -or $acl.GetOwner($type).Value -ne 'S-1-5-32-544' -or
        $rules.Count -ne 3 -or (Compare-Object @($sid,'S-1-5-32-544','S-1-5-18') @($rules | ForEach-Object { $_.IdentityReference.Value }))) {
        throw 'Wrong personal Helper configuration principals.'
    }
    foreach ($rule in $rules) {
        $expected = if ($rule.IdentityReference.Value -eq $sid) { 'Read,Synchronize' } else { 'FullControl' }
        if ($rule.IsInherited -or $rule.AccessControlType -ne 'Allow' -or
            $rule.FileSystemRights -ne [Security.AccessControl.FileSystemRights]$expected) { throw 'Wrong Helper rights.' }
    }
    if (Get-ChildItem -LiteralPath $root -Filter '*.tmp' -Force) { throw 'Staged configuration remains.' }
}
function Assert-TestFiles {
    foreach ($file in $files) {
        if ([IO.File]::ReadAllText((Join-Path $root $file)) -cne $file) { throw 'Retained bytes changed.' }
    }
}
function Assert-HelperGone {
    if (Get-Service -Name $service -ErrorAction SilentlyContinue) { throw 'Helper service survived.' }
    foreach ($entry in 'helper.json','module-host','payload','payload.previous') {
        if (Test-Path -LiteralPath (Join-Path $root $entry)) { throw 'Helper program or configuration survived.' }
    }
}
try {
    if ($sid -notmatch '^S-1-5-21-\d+-\d+-\d+-\d+$' -or (Test-Path -LiteralPath $root)) { throw 'Unexpected SID root.' }
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
    $credential = [pscredential]::new($name,$password)
    # The profile is the required artifact. A process in an SSH service session
    # need not have access to an interactive window station.
    $null = Start-Process -FilePath "$env:SystemRoot\System32\whoami.exe" -Credential $credential -LoadUserProfile -WorkingDirectory $env:SystemRoot -WindowStyle Hidden -Wait -PassThru
    $profile = Get-CimInstance Win32_UserProfile -Filter "SID='$sid'"
    if (!$profile -or $profile.Special -or $profile.LocalPath -ine $profilePath) { throw 'Unexpected test identity.' }
    if (Test-Path -LiteralPath $personal) { throw 'Existing personal installation.' }
    if ((Get-Item -LiteralPath $profilePath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Linked test profile.'
    }
    $null = [IO.Directory]::CreateDirectory((Join-Path $personal 'data'))
    $null = [IO.Directory]::CreateDirectory((Join-Path $source 'server'))
    Copy-Item -LiteralPath "$payload\privileged-helper" -Destination $source -Recurse
    Copy-Item -LiteralPath "$payload\server\module-host" -Destination "$source\server" -Recurse
    $owned = $true
    $files = @('webserver\nginx\conf\nginx.conf','webserver\nginx-retained-fixture\site.txt',
        'runtimes\frp\config\fixture\frpc.toml','runtimes\frp\versions\fixture.txt','unrelated.txt')
    foreach ($iteration in 1,2) {
        Invoke-TestHelper install
        $config = Get-Content -LiteralPath "$root\helper.json" -Raw | ConvertFrom-Json
        if ((Get-Service $service).Status -ne 'Running' -or $config.personalOwnerSid -cne $sid -or
            $config.nginxRoot -ine "$root\webserver\nginx" -or $config.runtimePrivateRoot -ine "$root\runtimes" -or
            $config.helperExecutableSha256 -cne (Get-FileHash "$payload\privileged-helper\RelaxKonOS.PrivilegedHelper.exe").Hash) {
            throw 'Unexpected running Helper or component paths.'
        }
        Assert-PrivateConfiguration
        if ($iteration -eq 1) {
            $path = "$root\helper.json"
            $currentPid = (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId
            $started = (Get-Process -Id $currentPid).StartTime
            $digest = (Get-FileHash $path).Hash
            $held = [IO.File]::OpenRead($path)
            try {
                foreach ($action in 'install','uninstall') {
                    Invoke-TestHelper $action -ExpectBusy
                    if ((Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId -ne $currentPid -or
                        (Get-Process -Id $currentPid).StartTime -ne $started -or
                        (Get-FileHash $path).Hash -cne $digest) { throw 'Original Helper changed on refusal.' }
                }
            } finally { $held.Dispose() }
            'PASS personal Helper rejected locked reinstall and uninstall before stopping the original process'
            Invoke-TestHelper install
            Assert-PrivateConfiguration
            $replacement = Get-Content $path -Raw | ConvertFrom-Json
            if (!$replacement.sharedSecret -or $replacement.sharedSecret -cne $config.sharedSecret -or
                $replacement.personalOwnerSid -cne $sid -or (Get-Service $service).Status -ne 'Running') {
                throw 'Unexpected reinstallation identity.'
            }
            'PASS personal Helper retry preserved identity, administrator ownership and owner read access only'

            $previousHash = (Get-FileHash $path).Hash
            $previousStart = (Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId).StartTime
            Invoke-TestHelper install -ExpectRecovery
            Assert-PrivateConfiguration
            $restored = Get-CimInstance Win32_Service -Filter "Name='$service'"
            if ($restored.State -ne 'Running' -or (Get-Process -Id $restored.ProcessId).StartTime -eq $previousStart -or
                (Get-FileHash $path).Hash -cne $previousHash -or (Test-Path "$root\payload.previous")) {
                throw 'Previous Helper policy or service did not recover.'
            }
            'PASS personal Helper restored original bytes, private ACL and running service after rejected listener'
            if ($NginxOwnerHarness) {
                & "$PSScriptRoot\WindowsPersonalNginxAcceptance.ps1" -Harness $NginxOwnerHarness -Owner $user -TestAccount $credential -ConfirmMachineChanges
            }
            foreach ($file in $files) {
                $path = Join-Path $root $file
                $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
                $stream = [IO.File]::Open($path,'CreateNew','Write')
                try { $stream.Write([Text.Encoding]::UTF8.GetBytes($file)) } finally { $stream.Dispose() }
            }
        }
        Assert-TestFiles
        Write-Output "PASS personal Helper running with verified payload, owner, Nginx and runtime roots, fixture bytes intact round $iteration"
        Invoke-TestHelper uninstall
        Assert-HelperGone
        Assert-TestFiles
        Write-Output "PASS personal Helper removed service, programs and config, preserved active and retained site fixtures, FRP and unrelated file round $iteration"
    }
} finally {
    if ((Get-LocalUser -SID $user.SID).Name -cne $name) { throw 'Test owner changed.' }
    Disable-LocalUser -SID $user.SID
    if ($owned -and (Test-Path -LiteralPath "$root\helper.json")) { Invoke-TestHelper uninstall }
    Assert-HelperGone
    if ($owned -and (Test-Path -LiteralPath $root)) {
        $resolved = (Resolve-Path -LiteralPath $root).Path
        if ($resolved -ine "$env:ProgramFiles\RelaxKonOS-Personal\$sid" -or
            ((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-ChildItem -LiteralPath $root -Recurse -Force -Attributes ReparsePoint)) { throw 'Unexpected fixture path.' }
        foreach ($file in $files) {
            $path = Join-Path $resolved $file
            if ((Test-Path -LiteralPath $path) -and [IO.File]::ReadAllText($path) -ceq $file) { [IO.File]::Delete($path) }
        }
        foreach ($dir in 'webserver\nginx\conf','webserver\nginx','webserver\nginx-retained-fixture','webserver',
            'runtimes\frp\config\fixture','runtimes\frp\config','runtimes\frp\versions','runtimes\frp','runtimes') {
            $path = Join-Path $resolved $dir
            if (Test-Path -LiteralPath $path) { [IO.Directory]::Delete($path,$false) }
        }
        [IO.Directory]::Delete($resolved,$false)
    }
    for ($i=0; $i -lt 60; $i++) {
        $profile = Get-CimInstance Win32_UserProfile -Filter "SID='$sid'"
        if (!$profile.Loaded) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($profile) {
        if ($profile.Loaded -or $profile.Special -or $profile.LocalPath -ine $profilePath) { throw 'Unexpected profile.' }
        Remove-CimInstance -InputObject $profile
    }
    Remove-LocalUser -SID $user.SID
    if ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath $profilePath) -or
        (Get-LocalUser -SID $user.SID -ErrorAction SilentlyContinue)) { throw 'Incomplete test cleanup.' }
    Write-Output 'PASS temporary personal Helper owner, profile and fixture directory removed'
}
