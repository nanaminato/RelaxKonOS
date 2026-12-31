# The parent keeps two actual coordinator copies open across bootstrap exit.
[CmdletBinding(DefaultParameterSetName='Personal')]
param(
    [Parameter(Mandatory,ParameterSetName='Personal')][string] $PersonalFixture,
    [Parameter(Mandatory,ParameterSetName='System')][string] $Bundle,
    [Parameter(Mandatory,ParameterSetName='System')][switch] $ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$system = $PSCmdlet.ParameterSetName -eq 'System'
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -ne $system) {
    throw 'Incorrect privilege level for this test.'
}
$process = [Diagnostics.Process]::new()
$start = $process.StartInfo
$exe = if ($PSVersionTable.PSEdition -eq 'Desktop') { 'powershell.exe' } else { 'pwsh.exe' }
$start.FileName = Join-Path $PSHOME $exe
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
$start.Arguments = '-NoProfile -NonInteractive -File '
if ($system) {
    if (!$ConfirmMachineChanges -or $PSVersionTable.PSEdition -ne 'Core') { throw 'Requires confirmed disposable VM and pwsh.' }
    $retry = Join-Path $PSScriptRoot 'WindowsPurgeRetryAcceptance.ps1'
    $Bundle = (Get-Item -LiteralPath $Bundle).FullName
    $base = [Environment]::GetFolderPath('ProgramFiles')
    $start.Arguments += '"' + $retry + '" -Bundle "' + $Bundle + '" -ConfirmMachineChanges -InterruptAt AfterDataDetach -PauseForWorkspaceLock'
    $mode = 'windowsSystem'
} else {
    $base = [Environment]::GetFolderPath('LocalApplicationData')
    $start.Arguments += '"' + (Get-Item -LiteralPath $PersonalFixture).FullName + '"'
    $mode = 'windowsUser'
}
$held = @{}
$started = $false
try {
    $started = $process.Start()
    if (!$started) { throw 'Bootstrap did not start.' }
    $process.BeginErrorReadLine()
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $line = $process.StandardOutput.ReadLineAsync()
        if (!$line.Wait(180000) -or $null -eq $line.Result -or $watch.Elapsed.TotalSeconds -gt 180) {
            throw 'Missing bootstrap checkpoint.'
        }
    } until ($line.Result -cmatch '\Aworkspace (RelaxKonOS-Uninstall-[a-f0-9]{32})\z')
    $name = $Matches[1]
    if (!$system -and $name -cne $env:RK_WORKSPACE) { throw 'Wrong personal test workspace.' }
    $directory = Join-Path $base $name
    if ([IO.File]::GetAttributes($directory) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked workspace.' }
    $payload = [IO.Directory]::GetFileSystemEntries($directory)
    if ($payload.Length -le 2) { throw 'Missing release dependencies.' }
    foreach ($leaf in 'RelaxKonOS.Server.exe','RelaxKonOS.Server.dll') {
        $path = Join-Path $directory $leaf
        if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked copy.' }
        $held[$leaf] = [IO.File]::OpenRead($path)
    }
    $process.StandardInput.WriteLine('locked')
    $process.StandardInput.Close()
    if (!$process.WaitForExit(15000) -or $process.ExitCode -ne 76) { throw 'Unexpected interruption result.' }
    $watch.Restart()
    while ([IO.Directory]::GetFileSystemEntries($directory).Length -ne $held.Count) {
        if ($watch.Elapsed.TotalSeconds -gt 20) { throw 'Unblocked coordinator copies remain.' }
        Start-Sleep -Milliseconds 100
    }
    foreach ($leaf in $held.Keys) {
        if (![IO.File]::Exists((Join-Path $directory $leaf)) -or $held[$leaf].ReadByte() -ne 77 -or
            $held[$leaf].ReadByte() -ne 90) { throw 'Unexpected remaining executable or assembly.' }
    }
    "PASS $mode after bootstrap exit only two locked copies remained of $($payload.Length)"
} finally {
    foreach ($file in $held.Values) { $file.Dispose() }
    if ($started -and !$process.HasExited) { $process.StandardInput.Close(); [void]$process.WaitForExit(15000) }
    $process.Dispose()
}
$watch.Restart()
while ([IO.Directory]::GetFileSystemEntries($base,$name).Length) {
    if ($watch.Elapsed.TotalSeconds -gt 40) { throw 'Workspace still present after release.' }
    Start-Sleep -Milliseconds 100
}
"PASS $mode workspace removed after both locks released"
if ($system) {
    & $retry -Bundle $Bundle -ConfirmMachineChanges -InterruptAt AfterDataDetach -VerifyInterruption
}
