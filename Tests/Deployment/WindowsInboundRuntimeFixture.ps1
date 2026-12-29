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
    $snapshot = Read-DraftConfiguration
    foreach ($keep in @($true,$false)) {
        Invoke-Draft POST proxy-server/runtime/install $null
        $apply = 'proxy-server/configuration/apply'
        $key = [guid]::NewGuid()
        $id = Invoke-Draft POST $apply $null -key $key
        $requests.Add(@{route=$apply;body=$null;key=$key;operation=$id})
        Invoke-Draft POST proxy-server/runtime/actions/start $null
        if (!(Invoke-CertificateFixtureRequest GET proxy-server/status).running -or
            !(Invoke-CertificateFixtureRequest GET $base).applied) { throw 'Missing live proxy grant.' }
        [CertificateFixtureClient]::CheckLeaf(24443,$hostName,$leaf.fingerprintSha256.Replace(':',''))
        Invoke-CertificateFixtureRequest POST "$retire/review" $null 409
        $route = 'proxy-server/runtime/uninstall'
        $body = @{keepData=$keep}
        $key = [guid]::NewGuid()
        $id = Invoke-Draft POST $route $body -key $key
        $requests.Add(@{route=$route;body=$body;key=$key;operation=$id})
        if ((Invoke-CertificateFixtureRequest GET proxy-server/status).installed -or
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
