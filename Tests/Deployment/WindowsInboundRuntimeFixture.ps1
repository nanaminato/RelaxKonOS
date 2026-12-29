# Invoked only inside Test-InboundCredentialUninstall on an empty system VM.
if (!$ExerciseInboundRuntimeOnly -or $Mode -ne 'windowsSystem' -or !$ConfirmMachineChanges) {
    throw 'Requires the dedicated Windows system runtime exercise.'
}
$components = Join-Path $env:ProgramData 'RelaxKonOS-Components'
$runtime = Join-Path $components 'sing-box'
$archive = Join-Path $PSScriptRoot 'sing-box.zip'
if ((Test-Path -LiteralPath $components) -or (Get-Service -Name 'RelaxKonOSComponent-*' -ErrorAction SilentlyContinue) -or
    (Get-FileHash -LiteralPath $archive).Hash -ne 'd8b86ef58936dba9230ec6a57ffa4243933f3c14ef4809828b6c553440ed1518') {
    throw 'Expected an empty component tree and the pinned Windows x64 archive.'
}
$null = New-Item -ItemType Directory -Path $components
& icacls.exe $components /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
if ($LASTEXITCODE -or ((Get-Item -LiteralPath $components).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Cannot isolate the component cache.'
}
$null = New-Item -ItemType Directory -Path $runtime
[IO.File]::Copy($archive, (Join-Path $runtime 'runtime.archive'))
$retire = 'proxy-server/ledger/retirement'
$requests = [Collections.Generic.List[object]]::new()
$http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
try {
    $null = Connect-CertificateFixture $credential
    if ((Invoke-CertificateFixtureRequest GET $base) -or (Invoke-CertificateFixtureRequest GET proxy-server/principals) -or
        (Invoke-CertificateFixtureRequest GET proxy-server/status).installed) { throw 'Expected a fresh installation.' }
    $hostName = 'proxy.example.com'
    $leaf = New-TestCertificate @($hostName)
    $leafRoute = "certificates/$($leaf.id)"
    $inbound = [guid]::NewGuid()
    $saveKey = [guid]::NewGuid()
    $save = @{expectedRevision=0; inbounds=@(@{id=$inbound; name='Published'; protocol='trojan'
        listenAddress='127.0.0.1'; listenPort=24443; publicHost=$hostName; publicPort=24443
        serverName=$hostName; certificateId=$leaf.id; enabled=$true})}
    $operation = Invoke-Draft PUT proxy-server/configuration $save -key $saveKey
    Invoke-Draft POST proxy-server/principals @{displayName='Published owner'}
    $owner = Invoke-CertificateFixtureRequest GET proxy-server/principals
    Invoke-Draft POST $base @{principalId=$owner.id; name='Published grant'; inboundIds=@($inbound); enabled=$true}
    $issuedGrant = Invoke-CertificateFixtureRequest GET $base
    function Read-DraftConfiguration {
        return (Invoke-CertificateFixtureRequest GET proxy-server/configuration).configuration | ConvertTo-Json -Depth 12 -Compress
    }
    $journal = Join-Path $runtime 'publication.json'
    $failed = 'proxy_server.config_apply_failed'
    function Wait-Publication([guid]$expectedId, [string]$outcome) {
        for ($i=0; $i -lt 500; $i++) {
            # Allow Helper's atomic replace during observation.
            $file = [IO.File]::Open($journal, 'Open', 'Read', [IO.FileShare]'Read,Delete')
            $reader = [IO.StreamReader]::new($file)
            try { $receipt = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
            if ($receipt.OperationId -eq $expectedId -and $receipt.Outcome -ceq $outcome) { return $receipt }
            Start-Sleep -Milliseconds 20
        }
        throw "Missing fixed publication $outcome"
    }
    function Resume-Original([guid]$expectedId,[string]$problem) {
        $recovery = 'proxy-server/recovery'
        $key = [guid]::NewGuid()
        $job = Invoke-CertificateFixtureRequest POST $recovery $null 202 $key
        if ($job.operationId -ne $expectedId) { throw 'Recovery allocated another operation.' }
        $state = if ($problem) { 'failed' } else { 'succeeded' }
        for ($i=0; $i -lt 160; $i++) {
            $result = Invoke-CertificateFixtureRequest GET "proxy-server/operations/$expectedId"
            if ($result.state -eq $state -and $result.problemCode -ceq $problem) {
                $requests.Add(@{route=$recovery;body=$null;key=$key;operation=$expectedId;problem=$problem})
                return
            }
            Start-Sleep -Milliseconds 250
        }
        throw 'Failed to settle original operation.'
    }
    function Test-BlockedWrite([string]$file, [string]$outcome) {
        $barrier = Join-Path $runtime $file
        $null = New-Item -ItemType Directory -Path $barrier
        try {
            $key = [guid]::NewGuid()
            $id = Invoke-Draft POST $apply $null -problem 'proxy.operation_interrupted' -key $key
            $requests.Add(@{route=$apply;body=$null;key=$key;operation=$id;problem=$failed})
            $null = Wait-Publication $id $outcome
        } finally { [IO.Directory]::Delete($barrier) }
        Resume-Original $id $failed
        if ($outcome -eq 'Rejected') {
            if ((Wait-Publication $id Rejected).PreviousHash -or (Test-Path "$runtime\config.json")) { throw 'Unexpected first publication.' }
            Write-Output 'PASS WindowsSystem first publication rejected with absent baseline and original failure recovered'
        } else {
            $receipt = Wait-Publication $id Compensated
            $status = Invoke-CertificateFixtureRequest GET proxy-server/status
            $scm = @(Get-CimInstance Win32_Service -Filter "Name LIKE 'RelaxKonOSComponent-SingBox-%'")
            if ($receipt.PreviousHash -eq $receipt.CandidateHash -or (Get-FileHash "$runtime\config.json").Hash -cne $receipt.PreviousHash -or
                $status.running -or $status.bootEnabled -ne $false -or $status.recoveryRequired -or
                $scm.Count -ne 1 -or $scm[0].State -ne 'Stopped' -or $scm[0].StartMode -ne 'Manual') { throw 'Compensation mismatch.' }
            Write-Output 'PASS WindowsSystem interrupted switch restored original configuration and confirmed manual stopped SCM service'
        }
    }
    function Get-NativeProcessId {
        $native = @(Get-CimInstance Win32_Service -Filter "Name LIKE 'RelaxKonOSComponent-SingBox-%'")
        if ($native.Count -ne 1 -or !$native[0].ProcessId) { throw 'Missing sing-box component.' }
        return $native[0].ProcessId
    }
    $snapshot = Read-DraftConfiguration
    foreach ($keep in @($true,$false)) {
        Invoke-Draft POST proxy-server/runtime/install $null
        $apply = 'proxy-server/configuration/apply'
        if ($keep) { Test-BlockedWrite 'candidate.json.new' Rejected }
        $key = [guid]::NewGuid()
        $id = Invoke-Draft POST $apply $null -key $key
        $requests.Add(@{route=$apply;body=$null;key=$key;operation=$id})
        Invoke-Draft POST proxy-server/runtime/actions/start $null
        if (!(Invoke-CertificateFixtureRequest GET proxy-server/status).running -or
            !(Invoke-CertificateFixtureRequest GET $base).applied) { throw 'Missing live proxy grant.' }
        [CertificateFixtureClient]::CheckLeaf(24443,$hostName,$leaf.fingerprintSha256.Replace(':',''))
        Invoke-CertificateFixtureRequest POST "$retire/review" $null 409
        if (!$keep) {
            Assert-TestListener
            $nativeBefore = Get-NativeProcessId
            $core = Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
            try {
                $null = $core.Handle
                if ($core.Path -ne (Join-Path $program ('versions\' + (Read-Record).version + '\server\RelaxKonOS.Server.exe')) -or
                    $core.Id -ne (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId) { throw 'Unverified Core.' }
                $key = [guid]::NewGuid()
                $id = (Invoke-CertificateFixtureRequest POST $apply $null 202 $key).operationId
                $requests.Add(@{route=$apply;body=$null;key=$key;operation=$id})
                $null = Wait-Publication $id InFlight
                $core.Kill()
                if (!$core.WaitForExit(10000)) { throw 'Test Core remained active.' }
            } finally { $core.Dispose() }
            $http.Dispose()
            $receipt = Wait-Publication $id Committed
            $nativeAfter = Get-NativeProcessId
            if ($nativeBefore -eq $nativeAfter -or $receipt.CandidateHash -cne (Get-FileHash "$runtime\config.json").Hash) {
                throw 'Helper did not finish the switch.'
            }
            Start-Service -Name RelaxKonOSServer
            $until = [DateTime]::UtcNow.AddSeconds(50)
            while ($true) {
                try { Assert-Health; Assert-TestListener; break }
                catch {
                    if ([DateTime]::UtcNow -ge $until) { throw }
                    Start-Sleep -Milliseconds 400
                }
            }
            $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
            $null = Connect-CertificateFixture $credential
            Resume-Original $id ''
            if ((Get-NativeProcessId) -ne $nativeAfter) { throw 'Recovery restarted the component.' }
            [CertificateFixtureClient]::CheckLeaf(24443,$hostName,$leaf.fingerprintSha256.Replace(':',''))
            Write-Output 'PASS WindowsSystem Core exited during switch, recovered original commit with stable component and pinned TLS'
            Invoke-Draft POST $base @{principalId=$owner.id; name='Unpublished grant'; inboundIds=@($inbound); enabled=$true}
            Test-BlockedWrite 'published.txt.new' InFlight
            $extra = Invoke-CertificateFixtureRequest GET $base | Where-Object id -ne $issuedGrant.id
            if (!$extra.id -or $extra.applied) { throw 'Unexpected publication after compensation.' }
            Invoke-Draft POST "$base/$($extra.id)/rotate" @{enabled=$false}
            $extra = Invoke-CertificateFixtureRequest GET $base | Where-Object id -ne $issuedGrant.id
            Invoke-Draft DELETE "$base/$($extra.id)" @{confirmed=$true;expectedRevision=$extra.removalRevision}
        }
        $route = 'proxy-server/runtime/uninstall'
        $body = @{keepData=$keep}
        $key = [guid]::NewGuid()
        $id = Invoke-Draft POST $route $body -key $key
        $requests.Add(@{route=$route;body=$body;key=$key;operation=$id})
        if ((Test-Path -LiteralPath $journal) -or (Invoke-CertificateFixtureRequest GET proxy-server/status).installed -or
            (Get-Service -Name 'RelaxKonOSComponent-SingBox-*' -ErrorAction SilentlyContinue) -or
            (Test-Path "$runtime\sing-box.exe") -or (Test-Path "$runtime\installed.json") -or
            (Test-Path "$runtime\config.json") -ne $keep -or (Test-Path "$runtime\runtime.archive") -ne $keep) {
            throw 'Unexpected service, binary or runtime files after removal.'
        }
        $row = Invoke-CertificateFixtureRequest GET $base
        if ($row.id -ne $issuedGrant.id -or !$row.enabled -or $row.applied -or
            (Invoke-CertificateFixtureRequest GET proxy-server/principals).id -ne $owner.id -or
            (Invoke-CertificateFixtureRequest GET $leafRoute).deletionReview -or
            (Read-DraftConfiguration) -cne $snapshot) {
            throw 'Unexpected business state after runtime removal.'
        }
        Invoke-CertificateFixtureRequest POST "$retire/review" $null 409
        Write-Output "PASS WindowsSystem pinned TLS publication, runtime removed, grant, draft, owner and referenced leaf retained, keep files $keep"
    }
    $path = "$base/$($issuedGrant.id)"
    Invoke-Draft POST "$path/rotate" @{enabled=$false}
    $row = Invoke-CertificateFixtureRequest GET $base
    Invoke-Draft DELETE $path @{confirmed=$true;expectedRevision=$row.removalRevision}
    $current = Invoke-CertificateFixtureRequest GET proxy-server/principals
    Invoke-Draft DELETE "proxy-server/principals/$($owner.id)" @{confirmed=$true;expectedRevision=$current.removalRevision}
    Invoke-Draft PUT proxy-server/configuration @{expectedRevision=1;inbounds=@()}
    $revision = (Invoke-CertificateFixtureRequest GET $leafRoute).deletionReview.revision
    Grant-Access CertificateDelete "$leafRoute/delete/$revision"
    $job = Invoke-CertificateFixtureRequest DELETE $leafRoute @{confirmed=$true;expectedRevision=$revision} 202 ([guid]::NewGuid())
    Wait-CertificateFixtureOperation $leaf.id $job.operationId
    Invoke-CertificateFixtureRequest GET $leafRoute $null 404
    $offer = Invoke-CertificateFixtureRequest POST "$retire/review"
    if ($offer.configurationRevision -ne 2 -or $offer.retainedReceiptCount -lt 4) { throw 'Unexpected retirement review.' }
    $retired = Invoke-CertificateFixtureRequest POST "$retire/confirm" @{review=$offer;confirmed=$true}
    if ($retired.planId -cne $offer.planId -or $retired.configurationRevision -ne 3 -or
        $retired.retainedReceiptCount -ne $offer.retainedReceiptCount) { throw 'Unexpected retirement receipt.' }
    Write-Output 'PASS WindowsSystem separately removed grant, principal, configuration and certificate and retired empty ledger'
} finally { $http.Dispose() }
Complete-InboundRetirement
# Component host and lock are independent of the platform. Clean only this VM's new fixture tree.
if ((Resolve-Path -LiteralPath $components).Path -cne "$env:ProgramData\RelaxKonOS-Components" -or
    (Get-Service -Name 'RelaxKonOSComponent-*' -ErrorAction SilentlyContinue) -or
    ((Get-Item -LiteralPath $components -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    (Get-ChildItem -LiteralPath $components -Force -Recurse -Attributes ReparsePoint)) { throw 'Unsafe fixture directory.' }
Remove-Item -LiteralPath $components -Recurse -Force
Write-Output 'PASS WindowsSystem separately cleaned the new component test tree'
