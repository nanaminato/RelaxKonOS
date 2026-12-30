# Invoked by WindowsPersonalHelperAcceptance in a disposable VM. The client runs
# as the temporary standard account. Only the fixed protected worker is elevated.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Harness, [Parameter(Mandatory)] $Owner, [Parameter(Mandatory)][pscredential] $TestAccount, [switch] $ConfirmMachineChanges)
$ErrorActionPreference = 'Stop'
$sid = $Owner.SID.Value
$name = $Owner.Name
if (!$ConfirmMachineChanges -or $TestAccount.UserName -cne $name -or $name -cnotmatch '^rkhelper[0-9a-f]{9}$' -or
    (Get-LocalUser -SID $Owner.SID).Name -cne $name -or (Get-Service "RelaxKonOSPersonalHelper-$sid").Status -ne 'Running' -or
    (Get-Process nginx -ErrorAction SilentlyContinue) -or (Get-Service '*nginx*' -ErrorAction SilentlyContinue)) {
    throw 'Expected the temporary personal Helper owner and no Nginx.'
}
$root = Join-Path $env:ProgramFiles "RelaxKonOS-Personal\$sid"
$data = "$env:SystemDrive\Users\$name\AppData\Local\RelaxKonOS-Personal\data"
$archive = Join-Path $PSScriptRoot 'nginx-1.30.6.zip'
$worker = Join-Path $root 'payload\RelaxKonOS.PrivilegedHelper.exe'
$exe = (Resolve-Path -LiteralPath (Join-Path $Harness 'RelaxKonOS.ModuleHost.Windows.Tests.exe')).Path
$status = Join-Path $data 'retention-test.txt'
if ((Test-Path -LiteralPath $status) -or (Test-Path -LiteralPath "$root\webserver") -or
    (Get-FileHash $archive).Hash -ne 'C6EE35EDB0A861063323F709192AE50D1EEFAF2EA7D00678BD2B22D8542DC61E') {
    throw 'Unexpected test input.'
}
$package = Join-Path $data 'server\webserver-packages'
$null = [IO.Directory]::CreateDirectory($package)
Copy-Item -LiteralPath $archive -Destination $package
$first = [guid]::NewGuid().ToString('N')
$second = [guid]::NewGuid().ToString('N')
function Wait-OwnerStage([string] $Stage) {
    for ($i=0; $i -lt 150; $i++) {
        if ($Stage -and (Test-Path -LiteralPath $status) -and (Get-Content -LiteralPath $status -Tail 1) -ceq "READY $Stage") { return }
        if ($ownerProcess.HasExited) {
            $code = $ownerProcess.ExitCode
            Write-Output "FIXTURE EXIT $code"
            if ($Stage -or $code) { throw 'Owner fixture failed.' }
            return
        }
        Start-Sleep -Milliseconds 400
    }
    throw 'Owner fixture timed out.'
}
# In an SSH service session, run only the fixture under the disposable
# account's Windows identity. The ephemeral credential stays on stdin.
$start = [Diagnostics.ProcessStartInfo]::new($exe)
$start.WorkingDirectory = Split-Path -Parent $exe
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardInput = $true
foreach ($value in '--personal-nginx-retention',$sid,$first,$second) { $start.ArgumentList.Add($value) }
$ownerProcess = [Diagnostics.Process]::Start($start)
try {
    $ownerProcess.StandardInput.WriteLine($TestAccount.GetNetworkCredential().Password)
    # Coordinate independent administrative readers with the ordinary owner.
    # Use only the fixed paths under this disposable SID, never a path from the owner.
    foreach ($item in 'content','witness') {
        Wait-OwnerStage $item
        $trees = @(Get-ChildItem -LiteralPath "$root\webserver" -Force)
        if ($trees.Count -ne 1 -or !$trees[0].PSIsContainer -or
            $trees[0].Name -cnotmatch '^nginx-retained-[0-9a-f]{32}$' -or
            ((Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ((Get-Item -LiteralPath "$root\webserver").Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-ChildItem -LiteralPath "$root\webserver" -Force -Recurse -Attributes ReparsePoint)) {
            throw 'Expected one protected retained tree.'
        }
        $leaf = if ($item -eq 'content') { 'conf\mime.types' } else { '.helper-retained.json' }
        $path = Join-Path $trees[0].FullName $leaf
        $reader = [IO.File]::Open($path,'Open','Read','Read')
        try {
            $hash = (Get-FileHash -LiteralPath $path).Hash
            $ownerProcess.StandardInput.WriteLine('held')
            Wait-OwnerStage release
        } finally { $reader.Dispose() }
        if ((Get-FileHash -LiteralPath $path).Hash -cne $hash) { throw 'Changed retained file.' }
        $ownerProcess.StandardInput.WriteLine('released')
    }
    $ownerProcess.StandardInput.Close()
    foreach ($phase in 'remove','recover') {
        Wait-OwnerStage $phase
        if ($ownerProcess.HasExited) { throw 'Unexpected owner process exit.' }
        $nonce = if ($phase -eq 'remove') { $first } else { $second }
        $program = Start-Process -FilePath $worker -WorkingDirectory (Split-Path -Parent $worker) -WindowStyle Hidden -PassThru -ArgumentList @(
            '--remove-personal-nginx-retention', $nonce, $ownerProcess.Id)
        if (!$program.WaitForExit(60000)) { throw 'Elevated worker timeout.' }
        $expected = if ($phase -eq 'remove') { 66 } else { 0 }
        if ($program.ExitCode -ne $expected) {
            Write-Output "FIXTURE WORKER $phase $($program.ExitCode)"
            throw 'Unexpected worker exit.'
        }
    }
    Wait-OwnerStage ''
    if ((Get-Content -LiteralPath $status | Where-Object { $_ -cmatch '^PASS ' }).Count -ne 5 -or
        [IO.Directory]::GetFileSystemEntries("$root\webserver").Length) { throw 'Unexpected retained entries.' }
    Write-Output 'PASS standard owner token and elevated personal worker completed journal recovery with no retained entries'
} finally {
    if (!$ownerProcess.HasExited) { $ownerProcess.Kill(); $ownerProcess.WaitForExit() }
    $ownerProcess.Dispose()
    if (Test-Path -LiteralPath $status) {
        Get-Content -LiteralPath $status | Where-Object { $_ -cmatch '^PASS [a-zA-Z ,]+$' }
        Get-Content -LiteralPath $status | Where-Object { $_ -cmatch '^FAILED [a-z]+ [a-zA-Z]+$' } | ForEach-Object { "FIXTURE $_" }
    }
}
