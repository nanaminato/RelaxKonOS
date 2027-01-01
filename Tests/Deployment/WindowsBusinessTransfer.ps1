#requires -Version 7.4
#requires -RunAsAdministrator
# Run via WindowsSmbServiceAcceptance.ps1 with either -ExerciseBookmarkRemoval -ReceiveBookmarkTransfer
# or -ReceiveSubscriptionTransfer, on a clean isolated installation.
# This fixture accepts synthetic sealed data and a one-time key over private stdin only.
param([Parameter(Mandatory)]$Account, [Parameter(Mandatory)][pscredential]$Credential)
$ErrorActionPreference = 'Stop'
if ((!$ReceiveBookmarkTransfer -and !$ReceiveSubscriptionTransfer) -or !$ConfirmMachineChanges -or $Account.Name -cne $Credential.UserName -or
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
$resultPacket = $null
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

function Invoke-SealedTransfer([byte[]]$Key, [int]$Expected, [byte[]]$DestinationKey = $target,
                               [byte[]]$Payload = $encrypted, [string[]]$Scope = $ids, [switch]$Send) {
    $direction = if ($Send) { 'send' } else { 'receive' }
    $outputFingerprint = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($DestinationKey))
    $start = [Diagnostics.ProcessStartInfo]::new($cli)
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $start.CreateNoWindow = $true
    $kind = if ($ReceiveSubscriptionTransfer) { 'subscription' } else { 'bookmarks' }
    foreach ($item in @('business-transfer',$direction,$kind) + $Scope + $outputFingerprint) { $start.ArgumentList.Add($item) }
    $process = [Diagnostics.Process]::Start($start)
    $bytes = [IO.MemoryStream]::new()
    try {
        $output = $process.StandardOutput.BaseStream.CopyToAsync($bytes)
        $errorText = $process.StandardError.ReadToEndAsync()
        foreach ($part in $Key, $DestinationKey, $Payload) {
            $process.StandardInput.BaseStream.Write($part, 0, $part.Length)
        }
        $process.StandardInput.Close()
        if (!$process.WaitForExit(30000)) { $process.Kill(); throw 'Transfer timeout.' }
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
$readerSid = [Security.Principal.NTAccount]::new('NT SERVICE', $service).Translate([Security.Principal.SecurityIdentifier]).Value
$acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
foreach ($sid in 'S-1-5-32-544','S-1-5-18',$readerSid) {
    $rights = if ($sid -eq $readerSid) { 'Read' } else { 'FullControl' }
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
        if ($ReceiveSubscriptionTransfer) {
            $refresh = Connect-FixtureUser 'Windows subscription receiver'
            try {
                $path = 'proxy/subscriptions'
                $restore = "$path/restore"
                Invoke-SealedTransfer ([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)) 66
                $sealed = Invoke-SealedTransfer $transit 0
                $body = @{confirmed=$true;sourceUrl='https://feed.example.test/new';data=$packet.backup}
                Invoke-FixtureRequest $restore $body 400
                $body.data = $packet.transfer
                Invoke-FixtureRequest $restore $body 400
                $body.data = $sealed
                $feed = Invoke-FixtureRequest $restore $body 201
                if ($feed.isActive -or $feed.name -cne 'Feed' -or $feed.lastUpdatedAt -or
                    !$feed.id -or !$feed.profileId) { throw 'Wrong restored subscription.' }
                Invoke-FixtureRequest $restore $body 409
                if ($packet.forward) {
                    # A second, independently scoped transfer from the installed Windows service.
                    if (![Console]::IsInputRedirected -or ![Console]::IsOutputRedirected) { throw 'Use private pipes.' }
                    $next = $packet.forward
                    $nextIds = @($ids[2], $ids[3], ([guid]::ParseExact($next.destination, 'D')).ToString('D'),
                                ([guid]::ParseExact($next.recipient, 'D')).ToString('D'))
                    $nextKey = [Convert]::FromBase64String($next.key)
                    if ($nextKey.Length -ne 32 -or $next.key -ceq $packet.key) { throw 'Use independent transfer keys.' }
                    try {
                        $backup = (Invoke-FixtureRequest "$path/$($feed.id)/backup" @{}).data
                        $payload = [Convert]::FromBase64String($backup)
                        $forwarded = Invoke-SealedTransfer -Key $target -Expected 0 -DestinationKey $nextKey -Payload $payload -Scope $nextIds -Send
                        $resultPacket = @{source=$ids[2]; owner=$ids[3]; destination=$nextIds[2]; recipient=$nextIds[3]
                                          backup=$backup; transfer=$forwarded} | ConvertTo-Json -Compress
                    } finally { [Array]::Clear($nextKey) }
                }
                $profile = "proxy/profiles/$($feed.profileId)"
                Invoke-FixtureRequest "$profile/removal/review" @{} 409
                Assert-FixturePurge 66 'retained=proxy.profiles retained=proxy.subscriptions'
                Write-Output 'PASS Windows recovered inactive subscription, rejected duplicate, blocked profile deletion and platform purge.'
                $remove = "$path/$($feed.id)/removal"
                $stale = Invoke-FixtureRequest "$remove/review" @{}
            } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }

            $initialPid = Restart-FixtureServer
            $refresh = Connect-FixtureUser 'Windows subscription confirmation'
            try {
                Invoke-FixtureRequest "$remove/apply" @{review=$stale;confirmedSubscriptionId=$feed.id} 409
                $plan = Invoke-FixtureRequest "$remove/review" @{}
                if ($plan.subscriptionId -cne $feed.id -or $plan.profileId -cne $feed.profileId -or $plan.profileMissing) {
                    throw 'Wrong selection.'
                }
                Invoke-FixtureRequest "$remove/apply" @{review=$plan;confirmedSubscriptionId=$feed.profileId} 409
                $confirmation = @{review=$plan;confirmedSubscriptionId=$feed.id}
                $result = Invoke-FixtureRequest "$remove/apply" $confirmation
                if ($result.planId -cne $plan.planId -or $result.subscriptionId -cne $feed.id -or
                    $result.profileId -cne $feed.profileId -or @(Invoke-FixtureRequest $path).Count) {
                    throw 'Removal did not match reviewed item.'
                }
                Invoke-FixtureRequest "$remove/apply" $confirmation 409
                Assert-FixturePurge 66 'retained=proxy.profiles'
                Write-Output 'PASS previous session, wrong confirmation and replay refused. Only the profile still blocked purge.'
            } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }

            $initialPid = Restart-FixtureServer
            $refresh = Connect-FixtureUser 'Windows subscription receipt'
            try {
                $receipt = Invoke-FixtureRequest "$path/removal/receipts/$($plan.planId)"
                $profiles = @(Invoke-FixtureRequest 'proxy/profiles')
                if ($receipt.planId -cne $result.planId -or $receipt.subscriptionId -cne $feed.id -or
                    $receipt.profileId -cne $feed.profileId -or $receipt.removedAt -ne $result.removedAt -or
                    $profiles.Count -ne 1 -or $profiles[0].id -cne $feed.profileId -or @(Invoke-FixtureRequest $path).Count) {
                    throw 'Missing receipt or retained profile.'
                }
                $draft = Invoke-FixtureRequest "$profile/removal/review" @{}
                if ($draft.profileId -cne $feed.profileId -or $draft.revision -ne $profiles[0].revision) {
                    throw 'Wrong draft selected.'
                }
                $removed = Invoke-FixtureRequest "$profile/removal/apply" @{review=$draft;confirmedProfileId=$feed.profileId}
                if ($removed.planId -cne $draft.planId -or $removed.profileId -cne $feed.profileId) {
                    throw 'Wrong draft receipt.'
                }
                Assert-FixturePurge 0
                Write-Output 'PASS restart retained receipt and profile. Separate fixture profile deletion released purge.'
            } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
        } else {
            $refresh = Connect-FixtureUser 'Windows bookmark receiver'
            try {
                $path = 'browser/bookmarks'
                $restore = "$path/restore"
                Invoke-SealedTransfer ([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)) 66
                $sealed = Invoke-SealedTransfer $transit 0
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
        }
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
if ($resultPacket) {
    [Console]::Out.WriteLine("Forwarded subscription $resultPacket")
}
