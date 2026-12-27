#requires -Version 7.4
#requires -RunAsAdministrator
# Run via WindowsSmbServiceAcceptance.ps1 -ExerciseBookmarkRemoval -ReceiveBookmarkTransfer.
# This fixture accepts synthetic sealed data and a one-time key over private stdin only.
param([Parameter(Mandatory)]$Account, [Parameter(Mandatory)][pscredential]$Credential)
$ErrorActionPreference = 'Stop'
if (!$ReceiveBookmarkTransfer -or !$ConfirmMachineChanges -or $Account.Name -cne $Credential.UserName -or
    $Account.Name -cnotmatch '^rksmb[a-f0-9]{12}$' -or (Assert-FixtureServer) -ne $initialPid) { throw 'Fixture required.' }
$service = 'RelaxKonOSServer'
$settings = "HKLM:\SYSTEM\CurrentControlSet\Services\$service"
if ((Get-Item -LiteralPath $settings).GetValueNames() -contains 'Environment' -or
    (Get-CimInstance Win32_Service -Filter "Name='$service'").StartName -ne 'NT AUTHORITY\LocalService') {
    throw 'Expected default LocalService installation without environment overrides.'
}
# A prior scenario may already have removed its temporary OS account.
# Require a fresh installation before restarting Core with a new recovery binding.
if ($record.installRoot -ne "$env:ProgramFiles\RelaxKonOS" -or $record.version -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$') {
    throw 'Expected default system fixture.'
}
$cli = Join-Path $record.installRoot "versions\$($record.version)\server\RelaxKonOS.Server.exe"
$report = & $cli auth preflight --database (Join-Path $record.dataRoot 'server\relaxkonos.db')
if ($LASTEXITCODE -ne 0 -or ($report -join '').Trim() -cne '[]') { throw 'Expected default fresh account database.' }
$packet = [Console]::In.ReadLine() | ConvertFrom-Json
$ids = @($packet.source, $packet.owner, $packet.destination, $packet.recipient) | ForEach-Object {
    ([guid]::ParseExact($_, 'D')).ToString('D')
}
$transit = [Convert]::FromBase64String($packet.key)
$encrypted = [Convert]::FromBase64String($packet.transfer)
if ($transit.Length -ne 32 -or $encrypted.Length -gt 1MB) { throw 'Invalid test input.' }
$target = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
$fingerprint = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($target))
$canonical = $Account.SID.Translate([Security.Principal.NTAccount]).Value
$binding = 'BusinessRecovery__Subjects__Windows__' + $Account.SID.Value + '__'
$file = Join-Path $env:ProgramData ('rk-transfer-' + [guid]::NewGuid().ToString('N') + '.key')
$environment = @("BusinessRecovery__HostId=$($ids[2])", "$($binding)Username=$canonical",
    "$($binding)SubjectId=$($ids[3])", "$($binding)KeyFile=$file")

function Restart-FixtureServer {
    Restart-Service -Name $service
    for ($i=0; $i -lt 60; $i++) {
        try {
            $null = Invoke-WebRequest -Uri "$($record.listenUrl)/healthz" -NoProxy -TimeoutSec 2 -MaximumRedirection 0
            return Assert-FixtureServer
        } catch { Start-Sleep -Milliseconds 500 }
    }
    throw 'Core health failed.'
}

function Receive-SealedBookmarks([byte[]]$Key, [int]$Expected) {
    $start = [Diagnostics.ProcessStartInfo]::new($cli)
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $start.CreateNoWindow = $true
    foreach ($item in @('business-transfer','receive','bookmarks') + $ids + $fingerprint) { $start.ArgumentList.Add($item) }
    $process = [Diagnostics.Process]::Start($start)
    $bytes = [IO.MemoryStream]::new()
    try {
        $output = $process.StandardOutput.BaseStream.CopyToAsync($bytes)
        $errorText = $process.StandardError.ReadToEndAsync()
        foreach ($part in $Key, $target, $encrypted) {
            $process.StandardInput.BaseStream.Write($part, 0, $part.Length)
        }
        $process.StandardInput.Close()
        if (!$process.WaitForExit(30000)) { $process.Kill(); throw 'Receiver timeout.' }
        $output.Wait()
        $errorText.Wait()
        if ($process.ExitCode -ne $Expected -or ($Expected -eq 0) -ne ($bytes.Length -gt 0)) {
            throw 'Unexpected transfer result.'
        }
        if ($Expected -eq 0) { return [Convert]::ToBase64String($bytes.ToArray()) }
    } finally { $bytes.Dispose(); $process.Dispose() }
}

# Create with a restricted ACL before writing any bytes.
$acl = [Security.AccessControl.FileSecurity]::new()
$acl.SetAccessRuleProtection($true, $false)
foreach ($sid in 'S-1-5-32-544','S-1-5-18','S-1-5-19') {
    $rights = if ($sid -eq 'S-1-5-19') { 'Read' } else { 'FullControl' }
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        [Security.Principal.SecurityIdentifier]::new($sid), $rights, 'Allow'))
}
$stream = [IO.FileSystemAclExtensions]::Create([IO.FileInfo]::new($file), 'CreateNew', 'Write', 'None', 4096, 'None', $acl)
try {
    try { $stream.Write($target, 0, $target.Length) } finally { $stream.Dispose() }
    $null = New-ItemProperty -LiteralPath $settings -Name Environment -PropertyType MultiString -Value $environment
    try {
        $initialPid = Restart-FixtureServer
        Assert-FixturePurge 0
        $refresh = Connect-FixtureUser 'Windows bookmark receiver'
        try {
            $path = 'browser/bookmarks'
            $restore = "$path/restore"
            Receive-SealedBookmarks ([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)) 66
            $sealed = Receive-SealedBookmarks $transit 0
            Invoke-FixtureRequest $restore @{data=$packet.backup} 409
            Invoke-FixtureRequest $restore @{data=$packet.transfer} 409
            if (@(Invoke-FixtureRequest $path).Count) { throw 'Unexpected imported records.' }
            Write-Output 'PASS wrong transit key, source backup and direct transfer refused.'
            $url = 'https://cross.example.test/1'
            $null = Invoke-FixtureRequest $path @{url=$url;title='Keep mine'} 201
            $before = Invoke-FixtureRequest "$path/removal/review" @{}
            $first = Invoke-FixtureRequest $restore @{data=$sealed}
            $again = Invoke-FixtureRequest $restore @{data=$sealed}
            if ($first.added -ne 2 -or $first.preserved -ne 1 -or $again.added -ne 0 -or $again.preserved -ne 3) {
                throw 'Incorrect restore totals.'
            }
            Invoke-FixtureRequest "$path/removal/apply" @{review=$before;confirmedDataId='browser.bookmarks'} 409
            $rows = @(Invoke-FixtureRequest $path)
            if ($rows.Count -ne 3 -or @(Invoke-FixtureRequest 'browser/history').Count) { throw 'Unexpected state.' }
            foreach ($i in 0..2) {
                $row = @($rows | Where-Object url -CEQ "https://cross.example.test/$i")
                $title = if ($i -eq 1) { 'Keep mine' } else { "Source $i" }
                if ($row.Count -ne 1 -or $row[0].title -cne $title) { throw 'Incorrect imported bookmark.' }
            }
            Assert-FixturePurge 66
            $plan = Invoke-FixtureRequest "$path/removal/review" @{}
            $result = Invoke-FixtureRequest "$path/removal/apply" @{review=$plan;confirmedDataId='browser.bookmarks'}
            if ($result.removed -ne 3 -or $result.planId -cne $plan.planId -or @(Invoke-FixtureRequest $path).Count) {
                throw 'Incorrect cleanup.'
            }
            Assert-FixturePurge 0
            Write-Output 'PASS Windows received 2, preserved 1, replay preserved 3, history empty, stale review refused, new review removed 3.'
        } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    } finally {
        Remove-ItemProperty -LiteralPath $settings -Name Environment
        $null = Restart-FixtureServer
    }
} finally {
    [Array]::Clear($target)
    [Array]::Clear($transit)
    Remove-Item -LiteralPath $file
}
if ((Test-Path -LiteralPath $file) -or (Get-Item -LiteralPath $settings).GetValueNames() -contains 'Environment') {
    throw 'Recovery binding remains.'
}
Write-Output 'PASS removed temporary recovery binding and key, restored Core health.'
