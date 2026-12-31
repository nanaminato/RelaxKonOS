#requires -Version 7.4
#requires -RunAsAdministrator
# Called only by WindowsSmbServiceAcceptance.ps1 after verifying the loopback
# listener and authenticating the disposable Windows account.
param([Parameter(Mandatory)][string]$Archive)
$ErrorActionPreference = 'Stop'
$native = 'webservers/native'
$homePath = 'C:\nginx'
$exe = "$homePath\nginx.exe"
$master = $null
$keepPendingFixture = $false
if (!(Get-Command Invoke-FixtureRequest -CommandType Function -ErrorAction SilentlyContinue) -or
    !$ConfirmMachineChanges -or !$headers.Authorization -or
    (Test-Path -LiteralPath $homePath) -or (Get-Process nginx -ErrorAction SilentlyContinue) -or
    (Get-Service nginx -ErrorAction SilentlyContinue)) { throw 'Expected the clean, authenticated fixture.' }
function Remove-FixturePlatform {
    $beforeInstall = Get-Content -Raw -LiteralPath "$env:ProgramData\RelaxKonOS\install-state.json" | ConvertFrom-Json
    if ($beforeInstall.installationId -cne $ExpectedInstallationId) { throw 'Installation changed.' }
    $options = @{ Mode='windowsSystem'; Language='en-US'; NonInteractive=$true; InstallRoot=$record.installRoot
        DataRoot=$record.dataRoot; ExpectedInstallationId=$ExpectedInstallationId }
    $lines = @(& $uninstaller @options -RemoveData -ConfirmRemoveData *>&1 |
        Where-Object { "$_".StartsWith('uninstall-execution ') })
    if ($lines.Count -ne 1) { throw 'Missing purge receipt.' }
    $receipt = "$($lines[0])".Substring('uninstall-execution '.Length) | ConvertFrom-Json
    if (!$receipt.succeeded -or $receipt.failed.Count -or $receipt.notExecuted.Count -or
        $receipt.completed[-1].targetId -ne 'platform.data' -or (Test-Path -LiteralPath $record.installRoot) -or
        (Test-Path -LiteralPath $record.dataRoot) -or (Get-Service -Name 'RelaxKonOS*')) { throw 'Incomplete purge.' }
    return $receipt
}
function Install-FixturePlatform {
    & $installer -Mode windowsSystem -Language en-US -NonInteractive -BundlePath $BundlePath -ServerPort $port -NetworkProfile local -CertificateMode none -GuardianEnabled $(if ($ExerciseNativeNginxRecovery) { "false" } else { "true" }) -AutoStart true *> $null
    $fresh = Get-Content -Raw -LiteralPath "$env:ProgramData\RelaxKonOS\install-state.json" | ConvertFrom-Json
    if (!$fresh.installed -or $fresh.mode -cne 'windowsSystem' -or $fresh.version -cne $record.version -or
        $fresh.installationId -cnotmatch '^rki-[0-9a-f]{32}$' -or $fresh.installationId -eq $ExpectedInstallationId -or
        $fresh.listenUrl -cne $record.listenUrl) { throw 'Unexpected fresh installation.' }
    $null = Assert-FixtureServer
    return $fresh.installationId
}
function Test-NativeNginxEdits([string]$Instance, [bool]$Online, [int]$Capacity = 0) {
    $recovery = Join-Path $env:ProgramData 'RelaxKonOS-NginxNative'
    if (Test-Path -LiteralPath $recovery) { throw 'Existing Nginx journal.' }
    $policy = "$homePath\conf\relaxkonos-publish.json"
    $endpoint = "$native/$Instance/sites"
    $ip = if ($NativeNginxPrivateAddress) { [Net.IPAddress]::Parse($NativeNginxPrivateAddress) }
        elseif ($ExerciseNativeNginxIPv6) { [Net.IPAddress]::IPv6Loopback } else { [Net.IPAddress]::Loopback }
    $v6 = $ip.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetworkV6
    $hostLiteral = if ($v6) { "[$ip]" } else { $ip.ToString() }
    $rules = @{ ListenAddress=$ip.ToString(); First='first.example.test'; Second='second.example.test'; DefaultHost='fallback.example.test'
        Port=18280; AlternatePort=18281; AllowNamePort=$true; ExecutableSha256=(Get-FileHash -LiteralPath $exe).Hash.ToLowerInvariant() }
    $original = @'
worker_processes 1;
events {}
http {
    server { listen 127.0.0.1:18280; listen 127.0.0.1:18281; server_name fallback.example.test; root fallback; }
    # keep spacing and comments
    server { listen 127.0.0.1:18280; server_name first.example.test; root site; }
}
'@
    $workerCount = if ($Capacity) { $Capacity } elseif ($Online -and $ExerciseNativeNginxWorkers) { 3 } else { 1 }
    $original = $original.Replace('worker_processes 1;', "worker_processes $workerCount;")
    $tlsMode = $Online -and $ExerciseNativeNginxTls
    $tlsDir = "$homePath\conf\tls"
    $leaves = $null
    if ($tlsMode) {
        Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

public static class NginxTlsFixture
{
    public static void Check(IPAddress ip, string host, int port, string expected, string hash)
    {
        using var socket = new TcpClient(ip.AddressFamily) { ReceiveTimeout = 4000, SendTimeout = 4000 };
        socket.Connect(ip, port);
        using var stream = new SslStream(socket.GetStream(), false, (_, cert, chain, errors) =>
            cert != null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0 &&
            cert.GetCertHashString(HashAlgorithmName.SHA256).Equals(hash, StringComparison.OrdinalIgnoreCase));
        stream.AuthenticateAsClient(new SslClientAuthenticationOptions
        {
            TargetHost = host, AllowTlsResume = false,
            CertificateChainPolicy = new X509ChainPolicy { DisableCertificateDownloads = true,
                RevocationMode = X509RevocationMode.NoCheck }
        });
        stream.Write(Encoding.ASCII.GetBytes("GET /relaxkonos-probe HTTP/1.0\r\nHost: " + host + "\r\nConnection: close\r\n\r\n"));
        using var reader = new StreamReader(stream, Encoding.ASCII);
        var response = reader.ReadToEnd().Split(new[] { "\r\n\r\n" }, 2, StringSplitOptions.None);
        if (response.Length != 2 || !response[0].StartsWith("HTTP/1.1 200 ") && !response[0].StartsWith("HTTP/1.0 200 ") ||
            response[1] != expected) throw new InvalidDataException();
    }
}
'@
        $original = $original -replace '(127\.0\.0\.1:1828[01]);', '$1 ssl;'
        foreach ($slot in 'fallback','site') {
            $original = $original.Replace("root $slot;", "root $slot; ssl_certificate C:/nginx/conf/tls/$slot.pem; ssl_certificate_key C:/nginx/conf/tls/$slot.key;")
        }
    }
    $original = $original.Replace('127.0.0.1:', "${hostLiteral}:")
    function New-FixtureLeaf([string]$Slot) {
        $key = [Security.Cryptography.RSA]::Create(2048)
        try {
            $csr = [Security.Cryptography.X509Certificates.CertificateRequest]::new("CN=$Slot",$key,
                [Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
            $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
            foreach ($name in $rules.First,$rules.Second,$rules.DefaultHost) { $san.AddDnsName($name) }
            $csr.CertificateExtensions.Add($san.Build())
            $now = [DateTimeOffset]::UtcNow
            $leaf = $csr.CreateSelfSigned($now.AddMinutes(-5),$now.AddDays(1))
            try {
                [IO.File]::WriteAllText("$tlsDir\$Slot.pem",$leaf.ExportCertificatePem())
                [IO.File]::WriteAllText("$tlsDir\$Slot.key",$key.ExportPkcs8PrivateKeyPem())
                return $leaf.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256).ToLowerInvariant()
            } finally { $leaf.Dispose() }
        } finally { $key.Dispose() }
    }
    function Read-Offer([bool]$Allowed) {
        $projection = Invoke-FixtureRequest $endpoint
        $row = $projection.items[1]
        $offers = @($row.actions | Where-Object { $_.action -in 'previewName','previewPort' -and $_.availability -eq 'allowed' })
        if ($projection.summary.outcome -ne 'complete' -or !$projection.revision -or $projection.items.Count -ne 2 -or
            $offers.Count -ne (2 * [int]$Allowed) -or $projection.items[0].actions.action -contains 'previewName' -or
            ($projection | ConvertTo-Json -Depth 12) -match 'nginx\.conf\b|ExecutableSha256|keep spacing') { throw "Unexpected edit offer $($offers.Count)." }
        return $row
    }
    function New-Review([string]$Name, [int]$Port) {
        $row = Read-Offer $true
        $patch = @()
        if ($Name) { $patch += @{kind='serverName';fieldRef=$row.names[0].fieldRef;name=$Name} }
        if ($Port) { $patch += @{kind='listenPort';fieldRef=$row.listeners[0].fieldRef;port=$Port} }
        $intent = @{kind='update';siteRef=$row.siteRef;expectedRevision=$row.revision;changes=$patch}
        $preview = Invoke-FixtureRequest "$endpoint/preview" $intent
        if ($Name -and $Port) {
            $expected = $row.listeners[0].value -replace ':[0-9]+$',":$Port"
            if (!($row.actions | Where-Object { $_.action -eq 'previewNamePort' -and $_.availability -eq 'allowed' }) -or
                $preview.differences.Count -ne 2 -or $preview.differences[0].field -cne 'ServerName' -or
                $preview.differences[0].before -cne $row.names[0].value -or $preview.differences[0].after -cne $Name -or
                $preview.differences[1].field -cne 'ListenPort' -or $preview.differences[1].before -cne $row.listeners[0].value -or
                $preview.differences[1].after -cne $expected) { throw 'Unexpected joint preview.' }
        }
        if ($preview.requiresReload -ne $Online -or !$preview.reviewId -or $preview.expectedRevision -cne $row.revision) { throw 'Unexpected review.' }
        return @{intent=$intent;reviewId=$preview.reviewId;operationId=[guid]::NewGuid().ToString('D')}
    }
    function New-CertificateReview([string]$Slot) {
        $row = Read-Offer $true
        $field = $row.certificate
        $before = if ($Slot -eq 'alternate') { 'primary' } else { 'alternate' }
        if ($field.value -cne $before -or !$field.fieldRef -or $field.isIncluded -or $field.isInherited -or
            !($row.actions | Where-Object { $_.action -eq 'previewCertificate' -and $_.availability -eq 'allowed' })) {
            throw 'Missing certificate offer.'
        }
        $patch = @{kind='certificate';fieldRef=$field.fieldRef;certificateSlot=$Slot}
        $intent = @{kind='update';siteRef=$row.siteRef;expectedRevision=$row.revision;changes=@($patch)}
        $patch.certificateSlot = 'C:/nginx/conf/tls/site.pem'
        Invoke-FixtureRequest "$endpoint/preview" $intent 400
        $patch.certificateSlot = $before
        Invoke-FixtureRequest "$endpoint/preview" $intent 409
        $patch.certificateSlot = $Slot
        $patch.fieldRef = $row.listeners[0].fieldRef
        Invoke-FixtureRequest "$endpoint/preview" $intent 409
        $patch.fieldRef = $field.fieldRef
        $preview = Invoke-FixtureRequest "$endpoint/preview" $intent
        $difference = $preview.differences[0]
        if (!$preview.requiresReload -or !$preview.reviewId -or $preview.expectedRevision -cne $row.revision -or
            $preview.differences.Count -ne 1 -or $difference.field -cne 'Certificate' -or $difference.redacted -or
            $difference.before -cne $before -or $difference.after -cne $Slot) { throw 'Unexpected certificate preview.' }
        $wire = ConvertTo-Json -InputObject @($row,$preview) -Depth 12
        if ($wire -match 'PRIVATE KEY|alternate\.key|site\.pem|conf/tls' -or
            ($leaves.Values | Where-Object { $wire.Contains($_) })) { throw 'TLS material disclosed.' }
        return @{intent=$intent;reviewId=$preview.reviewId;operationId=[guid]::NewGuid().ToString('D')}
    }
    function Assert-LiveRoutes([string]$ActiveHost, [int]$ActivePort, [string]$Slot='primary') {
        if ($running.HasExited -or [int](Get-Content -LiteralPath $pidFile) -ne $running.Id) { throw 'Master changed.' }
        foreach ($address in $rules.First,$rules.Second,$rules.DefaultHost) {
            foreach ($listen in $rules.Port,$rules.AlternatePort) {
                $body = if ($address -eq $ActiveHost -and $listen -eq $ActivePort) { 'site' } else { 'fallback' }
                if ($tlsMode) {
                    $hash = if ($body -eq 'fallback') { $leaves.ControlSha256 }
                            elseif ($Slot -eq 'alternate') { $leaves.AlternateSha256 } else { $leaves.SiteSha256 }
                    [NginxTlsFixture]::Check($ip,$address,$listen,$body,$hash)
                    continue
                }
                $response = Invoke-WebRequest -NoProxy -TimeoutSec 3 -MaximumRedirection 0 -Uri "http://${hostLiteral}:$listen/relaxkonos-probe" -Headers @{Host=$address}
                if ([Text.Encoding]::ASCII.GetString($response.RawContentStream.ToArray()) -cne $body) { throw 'Unexpected live binding.' }
            }
        }
    }
    function Confirm-PrivateRoutes([string]$Stage) {
        if (!$NativeNginxPrivateAddress) { return }
        $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $rules.Port,$rules.AlternatePort)
        if (@($listeners | Where-Object { $_.LocalAddress -cne $rules.ListenAddress }).Count -or
            @($listeners.LocalPort | Sort-Object -Unique).Count -ne 2) { throw 'Unexpected private socket.' }
        if ($VerifyNativeNginxPeer) {
            # Only public certificate digests go to the peer, over the operator's SSH channel.
            [Console]::WriteLine("PEER $Stage $($leaves.ControlSha256) $($leaves.SiteSha256) $($leaves.AlternateSha256)")
            [Console]::Out.Flush()
            if ([Console]::ReadLine() -cne "checked $Stage") { throw 'Private peer failed.' }
        }
        Write-Output "PASS private TLS $Stage, two exact listeners, peer=$([bool]$VerifyNativeNginxPeer)"
    }
    function Get-WorkerGeneration {
        $workers = @(Get-CimInstance Win32_Process -Filter "Name='nginx.exe' AND ParentProcessId=$($running.Id)" |
            Sort-Object ProcessId)
        if ($workers.Count -ne $workerCount -or $running.HasExited) { throw "Expected $workerCount workers, found $($workers.Count)." }
        $members = foreach ($child in $workers) {
            $process = Get-Process -Id $child.ProcessId -ErrorAction Stop
            try {
                if ($child.ExecutablePath -ine $exe -or $process.Path -ine $exe -or $process.StartTime -lt $running.StartTime) {
                    throw 'Unexpected direct worker.'
                }
                "$($child.ProcessId)/$($process.StartTime.ToUniversalTime().Ticks)"
            } finally { $process.Dispose() }
        }
        return $members -join ','
    }
    function Assert-WorkersReplaced([string]$Previous, [string]$Current) {
        foreach ($member in $Previous.Split(',')) {
            if ($member -in $Current.Split(',')) { throw 'A worker survived the reload.' }
        }
    }
    function Test-PartialWorkerChange {
        # Preserve the other workers and the entire configuration during the review.
        # An unobserved child exit must invalidate a review even with identical responses.
        try {
            [IO.File]::WriteAllText($config,$original.Replace('worker_processes 3;', 'worker_processes 2;'))
            $null = Read-Offer $false
        } finally { [IO.File]::WriteAllText($config,$original) }
        # A replacement can permanently shift attribution of a shared socket. Start a
        # fresh review in that case only. Each replacement must still invalidate its review.
        $matched = $false
        for ($trial = 1; $trial -le 4; $trial++) {
            Test-WorkerReplacement ([ref]$matched)
            if ($matched) { return }
        }
        throw 'Cannot reproduce listener evidence after four independently reviewed replacements.'
    }
    function Test-WorkerReplacement([ref]$Matched) {
        $request = New-Review $rules.Second
        $old = Get-WorkerGeneration
        $ports = @($rules.Port,$rules.AlternatePort)
        function Get-Owners {
            $rows = @(Get-NetTCPConnection -State Listen -LocalPort $ports -LocalAddress $rules.ListenAddress -ErrorAction Stop |
                Sort-Object LocalPort,OwningProcess)
            if (($rows.LocalPort | Sort-Object -Unique) -join ',' -ne ($ports -join ',')) { throw 'Unexpected listeners.' }
            return $rows.OwningProcess
        }
        $untouched = $old.Split(',')
        # Windows can attribute a shared socket to different members on successive reads.
        # Require two matching samples around identity validation before stopping a child.
        for ($attempt = 0; $attempt -lt 32; $attempt++) {
            $owners = @(Get-Owners)
            $victim = $untouched | Where-Object { [int]$_.Split('/')[0] -notin $owners } | Select-Object -First 1
            if (!$victim) { continue }
            $process = Get-Process -Id ([int]$victim.Split('/')[0]) -ErrorAction Stop
            try {
                if ($process.Path -ine $exe -or "$($process.Id)/$($process.StartTime.ToUniversalTime().Ticks)" -cne $victim -or
                    (Get-WorkerGeneration) -cne $old -or $running.HasExited) {
                    throw 'Interrupted worker identity changed.'
                }
                if ((@(Get-Owners) -join ',') -cne ($owners -join ',')) { continue }
                $process.Kill()
                if (!$process.WaitForExit(5000)) { throw 'Fixture child did not exit.' }
                break
            } finally { $process.Dispose() }
        }
        if ($attempt -eq 32) { throw 'No repeatable listener sample.' }
        for ($i=0; $i -lt 60; $i++) {
            Start-Sleep -Milliseconds 150
            try { $new = Get-WorkerGeneration } catch { continue }
            if ($victim -notin $new.Split(',')) { break }
        }
        if ($i -eq 60) { throw 'Missing worker replacement.' }
        for ($sample = 0; $sample -lt 12; $sample++) {
            if ((@(Get-Owners) -join ',') -ceq ($owners -join ',')) { break }
        }
        if ((Get-WorkerGeneration) -cne $new) { throw 'Worker changed during listener sampling.' }
        foreach ($member in $untouched) {
            if ($member -cne $victim -and $member -notin $new.Split(',')) { throw 'Additional worker changed.' }
        }
        Assert-LiveRoutes $rules.First $rules.Port
        Invoke-FixtureRequest $endpoint $request 409
        if ((Get-WorkerGeneration) -cne $new -or [IO.File]::ReadAllText($config) -cne $original) {
            throw 'Worker drift changed the site.'
        }
        if ($sample -eq 12) {
            Write-Output "PASS shared listener attribution shifted, stale review 409 $($request.operationId), unchanged routes and configuration, new review required"
            return
        }
        $Matched.Value = $true
        Write-Output "PASS wrong worker count refused, child replaced $old -> $new, matching listener samples $owners, stale review 409 $($request.operationId)"
    }
    function Confirm-LiveEdit($Request, [string]$Expected, [string]$Domain, [int]$ExpectedPort, [string]$Slot='primary') {
        $old = Get-WorkerGeneration
        $result = Invoke-FixtureRequest $endpoint $Request
        if ($result.outcome -cne 'verified' -or $result.operationId -ne $Request.operationId -or !$result.switched -or
            !$result.validationPassed -or !$result.reloadConfirmed -or !$result.probePassed) { throw "Unexpected apply outcome $($result.outcome)" }
        $next = Get-WorkerGeneration
        Assert-WorkersReplaced $old $next
        Assert-LiveRoutes $Domain $ExpectedPort $Slot
        $again = Invoke-FixtureRequest $endpoint $Request
        $read = Invoke-FixtureRequest "$native/operations/$($Request.operationId)"
        if ($old -eq $next -or (Get-WorkerGeneration) -ne $next -or ($result | ConvertTo-Json) -cne ($again | ConvertTo-Json) -or
            ($result | ConvertTo-Json) -cne ($read | ConvertTo-Json) -or (Get-Acl -LiteralPath $config).Sddl -cne $rights -or
            [IO.File]::ReadAllText($config) -cne $Expected) { throw 'Online receipt or worker changed.' }
        Write-Output "PASS online $($Request.intent.changes.kind -join '+') $($Request.operationId) master=$($running.Id) worker=$old->$next six routes, replay, ACL and exact configuration"
    }
    function Test-LiveRollback([switch]$Certificate, [switch]$Joint) {
        $request = if ($Certificate) { New-CertificateReview 'alternate' }
            elseif ($Joint) { New-Review $rules.Second $rules.AlternatePort } else { New-Review $rules.Second }
        $candidateText = if ($Certificate) { $original.Replace('/tls/site.', '/tls/alternate.') }
            elseif ($Joint) { $move } else { $renamed }
        $before = Get-WorkerGeneration
        $probe = "$homePath\site\relaxkonos-probe"
        # Change only the fixture response, after the actual transactional write.
        # Leave the candidate and the protected journal entirely to the Helper.
        $ready = [Threading.ManualResetEventSlim]::new()
        $job = Start-ThreadJob -ArgumentList $config,$probe,$candidateText,$original,$ready -ScriptBlock {
            param($entry,$marker,$candidate,$initial,$signal)
            $deadline = [DateTime]::UtcNow.AddSeconds(40)
            $signal.Set()
            foreach ($step in @($candidate,$initial)) {
                while ($true) {
                    if ([DateTime]::UtcNow -gt $deadline) { throw 'Missing configuration exchange.' }
                    try {
                        $stream = [IO.File]::Open($entry,'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
                        try {
                            $reader = [IO.StreamReader]::new($stream)
                            try { $seen = $reader.ReadToEnd() } finally { $reader.Dispose() }
                        } finally { $stream.Dispose() }
                        if ($seen -ceq $step) { break }
                    } catch [IO.IOException] {}
                    [Threading.Thread]::Sleep(10)
                }
                if ($step -ceq $candidate) { [IO.File]::WriteAllText($marker,'wrong-response') }
                else { [IO.File]::WriteAllText($marker,'site') }
            }
        }
        try {
            if (!$ready.Wait(10000)) { throw 'Rollback fixture did not start.' }
            $result = Invoke-FixtureRequest $endpoint $request
            $null = Receive-Job $job -Wait -ErrorAction Stop
        } finally {
            Remove-Job $job -Force
            $ready.Dispose()
            [IO.File]::WriteAllText($probe,'site')
        }
        $after = Get-WorkerGeneration
        Assert-WorkersReplaced $before $after
        if ($result.operationId -ne $request.operationId -or $result.outcome -cne 'restored' -or
            !$result.switched -or !$result.validationPassed -or !$result.reloadConfirmed -or $result.probePassed -ne $false -or
            [IO.File]::ReadAllText($config) -cne $original -or (Get-Acl -LiteralPath $config).Sddl -cne $rights -or
            $before -eq $after -or (Test-Path "$recovery\pending")) { throw 'Missing rollback evidence.' }
        $again = Invoke-FixtureRequest $endpoint $request
        $read = Invoke-FixtureRequest "$native/operations/$($request.operationId)"
        if (($read | ConvertTo-Json) -cne ($result | ConvertTo-Json) -or ($again | ConvertTo-Json) -cne ($result | ConvertTo-Json) -or
            (Get-WorkerGeneration) -ne $after) { throw 'Rollback replay changed worker or receipt.' }
        Assert-LiveRoutes $rules.First $rules.Port
        Write-Output "PASS live rollback $($request.operationId) kind=$($request.intent.changes.kind -join '+') master=$($running.Id) worker=$before->$after candidate probe false, original bytes, ACL and all routes restored, replay unchanged"
    }
    function Confirm-Edit($Request, [string]$Expected) {
        $result = Invoke-FixtureRequest $endpoint $Request
        if ($result.outcome -cne 'diskVerified' -or $result.operationId -ne $Request.operationId -or
            !$result.switched -or !$result.validationPassed -or $null -ne $result.reloadConfirmed -or
            $null -ne $result.probePassed) { throw "Unexpected apply outcome $($result.outcome)" }
        $again = Invoke-FixtureRequest $endpoint $Request
        $read = Invoke-FixtureRequest "$native/operations/$($Request.operationId)"
        if (($result | ConvertTo-Json) -cne ($again | ConvertTo-Json) -or ($result | ConvertTo-Json) -cne ($read | ConvertTo-Json) -or
            ![Linq.Enumerable]::SequenceEqual([IO.File]::ReadAllBytes($config),[Text.Encoding]::UTF8.GetBytes($Expected)) -or
            (Get-Acl -LiteralPath $config).Sddl -cne $rights -or (Get-Service nginx).Status -ne 'Stopped' -or
            (Get-Process nginx -ErrorAction SilentlyContinue)) { throw 'Receipt, config, ACL or service drift.' }
        Write-Output "PASS Windows diskVerified $($Request.intent.changes.kind -join '+') $($Request.operationId) replay, readback, exact bytes, ACL and stopped service"
    }
    function Test-PendingReinstall([string]$Operation, [string]$Verifier, [string]$Expected, [switch]$Certificate) {
        $activeHost = if ($Certificate) { $rules.First } else { $rules.Second }
        $activeSlot = if ($Certificate) { 'alternate' } else { 'primary' }
        $marker = "$recovery\pending"
        $key = "$recovery\.journal.key"
        $files = @($config,$exe,$policy,$marker,$key)
        if ($Online) {
            $files += @($reloadPolicy,$pidFile,"$homePath\site\relaxkonos-probe","$homePath\fallback\relaxkonos-probe")
            if ($tlsMode) { $files += @(Get-ChildItem -LiteralPath $tlsDir -File | Select-Object -ExpandProperty FullName) }
            $workerGeneration = Get-WorkerGeneration
        }
        $hashes = (Get-FileHash -LiteralPath $files).Hash
        $directoryAcl = (Get-Acl -LiteralPath $recovery).Sddl
        $servicePath = (Get-CimInstance Win32_Service -Filter "Name='nginx'").PathName
        function Assert-PendingFixture {
            $service = Get-CimInstance Win32_Service -Filter "Name='nginx'"
            if ($Online) {
                Assert-LiveRoutes $activeHost $rules.Port $activeSlot
                if ($service -or (Get-WorkerGeneration) -ne $workerGeneration) {
                    throw 'Live worker or service changed.'
                }
            } elseif ($service.PathName -cne $servicePath -or $service.StartMode -ne 'Disabled' -or
                $service.State -ne 'Stopped' -or (Get-Process nginx -ErrorAction SilentlyContinue)) {
                throw 'Stopped service changed.'
            }
            if ((Get-Acl -LiteralPath $recovery).Sddl -cne $directoryAcl -or
                (Get-Acl -LiteralPath $config).Sddl -cne $rights -or
                ((Get-FileHash -LiteralPath $files).Hash -join ',') -cne ($hashes -join ',')) {
                throw 'Pending external site or recovery material changed.'
            }
        }
        Assert-PendingFixture
        $purge = Remove-FixturePlatform
        Assert-PendingFixture
        $runtime = if ($Online) { "master=$($running.Id) worker=$workerGeneration slot=$activeSlot six routes" } else { 'stopped service' }
        Write-Output "PASS $($purge.planId) purged $($purge.completed.Count) steps, $runtime, configuration, program, policy, key and pending snapshot intact"
        $newId = Install-FixturePlatform
        Assert-PendingFixture
        Write-Output "PASS reinstalled $newId, independent pending journal unchanged"
        Invoke-FixtureRequest $native $null 401
        $newRefresh = Connect-FixtureUser 'Nginx pending recovery after platform purge'
        try {
            $inventory = Invoke-FixtureRequest $native
            $ref = $inventory.items[0].instanceRef
            $expectedState = if ($Online) { 'running' } else { 'stopped' }
            if (!$ref -or $ref -ceq $Instance -or $inventory.items.Count -ne 1 -or
                $inventory.items[0].processState -ne $expectedState) { throw 'Expected a new reference with unchanged process state.' }
            Invoke-FixtureRequest $endpoint $null 404
            $endpoint = "$native/$ref/sites"
            $uri = "$native/operations/$Operation"
            Invoke-FixtureRequest $uri $null 404
            $competing = if ($Certificate) { New-CertificateReview 'primary' } else { New-Review $rules.First }
            Invoke-FixtureRequest $endpoint $competing 409
            Assert-PendingFixture
            $pendingId = & $Verifier --nginx-reconcile pending
            if ($LASTEXITCODE -or $pendingId -cne $Operation) { throw 'Pending record lost after reinstall.' }
            & $Verifier --nginx-reconcile $Operation candidate
            if ($LASTEXITCODE -or (Test-Path -LiteralPath $marker) -or [IO.File]::ReadAllText($config) -cne $Expected) {
                throw 'Reinstalled Helper could not confirm candidate.'
            }
            Invoke-FixtureRequest $uri $null 404
            Write-Output "PASS old session, reference and receipt isolated, blocked competing request, local confirmation $Operation"
            if ($Online) {
                Assert-LiveRoutes $activeHost $rules.Port $activeSlot
                if ((Get-WorkerGeneration) -ne $workerGeneration) { throw 'Local confirmation reloaded the worker.' }
                $restore = if ($Certificate) { New-CertificateReview 'primary' } else { New-Review $rules.First }
                Confirm-LiveEdit $restore $original $rules.First $rules.Port
            } else { Confirm-Edit (New-Review $rules.First) $original }
        } finally {
            Invoke-FixtureRequest 'auth/logout' @{refreshToken=$newRefresh} 204
            $headers.Clear()
        }
    }
    function Close-SortFixture([Diagnostics.Process]$Child) {
        try {
            $Child.StandardInput.Close()
            if (!$Child.WaitForExit(5000) -or $Child.ExitCode) { throw 'Sort fixture failed to exit.' }
        } finally { $Child.Dispose() }
    }
    function Request-RecycledPid([int]$Previous) {
        # Windows chooses the PID. Keep at most one of our own sort readers alive,
        # with no input files. EOF releases it even on cancellation of the caller.
        $info = [Diagnostics.ProcessStartInfo]::new("$env:SystemRoot\System32\sort.exe")
        $info.UseShellExecute = $false
        $info.CreateNoWindow = $true
        $info.RedirectStandardInput = $true
        $info.RedirectStandardOutput = $true
        $timer = [Diagnostics.Stopwatch]::StartNew()
        for ($attempt = 1; $attempt -le 3072 -and $timer.Elapsed.TotalSeconds -lt 75; $attempt++) {
            $child = [Diagnostics.Process]::Start($info)
            if ($child.Id -eq $Previous) {
                $reuse.Reader = $child
                $reuse.Attempts = $attempt
                return
            }
            Close-SortFixture $child
        }
    }
    function Start-RecycledMaster([int]$Previous) {
        # Only let a new copy run if Windows assigns it the old PID. Nonmatches
        # never execute nginx or access the live listener, PID file or config.
        Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.ComponentModel;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class RecycledNginxFixture
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        public short Show, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
        ref StartupInfo startup, out ProcessInfo info);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(SafeFileHandle process, uint code);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);

    public static Process TryStart(int previous, out int attempts)
    {
        const string path = @"C:\nginx\nginx.exe";
        var elapsed = Stopwatch.StartNew();
        attempts = 0;
        while (attempts < 3072 && elapsed.Elapsed.TotalSeconds < 75)
        {
            attempts++;
            var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            var command = new StringBuilder("\"" + path + "\" -p C:/nginx/ -c conf/nginx.conf");
            if (!CreateProcessW(path, command, IntPtr.Zero, IntPtr.Zero, false, 0x08000004,
                    IntPtr.Zero, @"C:\nginx", ref start, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            using var process = new SafeFileHandle(info.Process, true);
            using var thread = new SafeFileHandle(info.Thread, true);
            Process child = null;
            bool running = false;
            try
            {
                if (info.ProcessId != previous) continue;
                child = Process.GetProcessById(previous);
                if (ResumeThread(thread) != 1) throw new Win32Exception(Marshal.GetLastWin32Error());
                running = true;
                return child;
            }
            finally
            {
                if (!running)
                {
                    child?.Dispose();
                    if (!TerminateProcess(process, 0) || WaitForSingleObject(process, 5000) != 0)
                        throw new InvalidOperationException("Suspended fixture cleanup failed.");
                }
            }
        }
        return null;
    }
}
'@
        $attempts = 0
        $child = [RecycledNginxFixture]::TryStart($Previous, [ref]$attempts)
        $reuse.Attempts = $attempts
        return $child
    }
    function Test-InterruptedEdit([ValidateSet('original','candidate')][string]$Decision, [switch]$ReplaceMaster, [switch]$Certificate) {
        $service = 'RelaxKonOSPrivilegedHelper'
        if ($record.installRoot -ine "$env:ProgramFiles\RelaxKonOS" -or $record.version -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$') {
            throw 'Expected a standard system installation.'
        }
        $helperPath = Join-Path $record.installRoot "versions\$($record.version)\privileged-helper\RelaxKonOS.PrivilegedHelper.exe"
        $before = (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId
        if (!$before -or (Get-Process -Id $before).Path -ine $helperPath -or
            (Get-Service $service).DependentServices.Count -or (Test-Path "$recovery\pending")) {
            throw 'Expected independent installed Helper and empty pending slot.'
        }
        $request = if ($Certificate) { New-CertificateReview 'alternate' } else { New-Review $rules.Second }
        $candidateText = if ($Certificate) { $original.Replace('/tls/site.', '/tls/alternate.') } else { $renamed }
        $id = $request.operationId
        $receipt = Join-Path $recovery ($id.Replace('-','') + '.receipt')
        # Block only the final CreateNew after the real encrypted snapshot appears.
        # No journal contents are fabricated and no existing receipt is replaced.
        $ready = [Threading.ManualResetEventSlim]::new()
        $job = Start-ThreadJob -ArgumentList $recovery,$receipt,$ready -ScriptBlock {
            param($root,$path,$signal)
            $deadline = [DateTime]::UtcNow.AddSeconds(40)
            $signal.Set()
            while (![IO.File]::Exists("$root\pending")) {
                if ([DateTime]::UtcNow -gt $deadline) { throw 'No recovery marker.' }
                [Threading.Thread]::Sleep(1)
            }
            $null = New-Item -ItemType Directory -Path $path -ErrorAction Stop
        }
        try {
            if (!$ready.Wait(10000)) { throw 'Receipt blocker did not start.' }
            $result = Invoke-FixtureRequest $endpoint $request
            $null = Receive-Job $job -Wait -ErrorAction Stop
            if ($result.outcome -cne 'unconfirmed' -or $result.operationId -ne $id -or
                !(Test-Path -LiteralPath $receipt -PathType Container) -or
                [IO.File]::ReadAllText($config) -cne $candidateText) { throw 'Missing interrupted write.' }
        } finally {
            Remove-Job $job -Force
            $ready.Dispose()
            if ([IO.Directory]::Exists($receipt)) { [IO.Directory]::Delete($receipt, $false) }
        }
        Write-Output "PASS blocked final receipt after disk edit $id"
        Restart-Service -Name $service -ErrorAction Stop
        $after = (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId
        if (!$after -or $before -eq $after -or (Assert-FixtureServer) -ne $initialPid) { throw 'Unexpected service restart.' }
        $pending = & $helperPath --nginx-reconcile pending
        if ($LASTEXITCODE -or $pending -cne $id) { throw 'Missing local operation.' }
        $uri = "$native/operations/$id"
        $read = Invoke-FixtureRequest $uri
        $retry = Invoke-FixtureRequest $endpoint $request
        if ($read.outcome -cne 'recoveryRequired' -or $read.operationId -ne $id -or
            $retry.outcome -cne 'recoveryRequired' -or $retry.operationId -ne $id) { throw 'Lost pending operation.' }
        $competing = if ($Certificate) { New-CertificateReview 'primary' } else { New-Review $rules.First }
        Invoke-FixtureRequest $endpoint $competing 409
        if ([IO.File]::ReadAllText($config) -cne $candidateText) { throw 'Second edit changed configuration.' }
        Write-Output "PASS Helper restart $before to $after, Core $initialPid, pending lookup, replay and competing edit blocked"
        if ($ConfirmNativePurgeAndReinstall -and $Online -eq [bool]$PurgeWithLiveNginx -and $Decision -eq 'candidate') {
            Test-PendingReinstall $id $helperPath $candidateText -Certificate:$Certificate
            return
        }
        $expectedHost = if ($Certificate) { $rules.First } else { $rules.Second }
        $expectedSlot = if ($Certificate -and $Decision -eq 'candidate') { 'alternate' } else { 'primary' }
        $extra = @()
        if ($ReplaceMaster) {
            if (!$Online) { throw 'Expected online master.' }
            $old = $running.Id
            $oldStart = $running.StartTime.ToUniversalTime().Ticks
            & $helperPath --nginx-reconcile $id $Decision --new-master $old
            if ($LASTEXITCODE -ne 78 -or !(Test-Path "$recovery\pending")) { throw 'Original process accepted as replacement.' }
            if ($running.Path -ne $exe -or [int](Get-Content -LiteralPath $pidFile) -ne $old) { throw 'Unexpected master.' }
            & $exe @arguments -s quit
            if ($LASTEXITCODE -or !$running.WaitForExit(15000)) { throw 'Master did not quit.' }
            $running.Dispose()
            if ($ExerciseNativeNginxPidReuse) { Request-RecycledPid $old }
            if ($Decision -eq 'original') {
                # Restore only the fixture file with the master stopped. Verification
                # must observe the replacement serving the original bytes and routes.
                [IO.File]::WriteAllText($config, $original)
                $expectedHost = $rules.First
            }
            $replacement = if ($ExerciseNativeNginxMasterReuse) { Start-RecycledMaster $old }
            if (!$replacement) {
                # On exhaustion still reconcile the actual pending operation before failing the test.
                $replacement = Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $homePath -WindowStyle Hidden -PassThru
            }
            # The owning scope must clean up this process even when a later assertion fails.
            Set-Variable -Scope 1 -Name running -Value $replacement
            for ($index = 0; $index -lt 60; $index++) {
                try { Assert-LiveRoutes $expectedHost $rules.Port $expectedSlot; break }
                catch { if ($replacement.HasExited -or $index -eq 59) { throw }; Start-Sleep -Milliseconds 125 }
            }
            if ($ExerciseNativeNginxMasterReuse -and $replacement.Id -eq $old) {
                $newStart = $replacement.StartTime.ToUniversalTime().Ticks
                if ($replacement.Path -ine $exe -or [int](Get-Content -LiteralPath $pidFile) -ne $old -or $newStart -le $oldStart) {
                    throw 'Unverified master replacement.'
                }
                $reuse.Replaced = $true
                Write-Output "PASS independent master PID=$old started=$oldStart->$newStart attempts=$($reuse.Attempts)"
            }
            if ($reuse.Reader) {
                if ($reuse.Reader.HasExited -or $reuse.Reader.Id -ne $old) { throw 'Lost PID reuse fixture.' }
                & $helperPath --nginx-reconcile $id $Decision --new-master $old
                if ($LASTEXITCODE -ne 78 -or !(Test-Path "$recovery\pending")) { throw 'Unrelated process accepted.' }
                Write-Output "PASS unrelated sort PID=$old started=$($reuse.Reader.StartTime.ToUniversalTime().Ticks) attempts=$($reuse.Attempts) denied"
            }
            $inventory = Invoke-FixtureRequest "$native/discover" @{}
            $freshRef = $inventory.items[0].instanceRef
            if (!$freshRef -or $freshRef -ceq $Instance -or $inventory.summary.outcome -ne 'complete' -or
                $inventory.items.Count -ne 1) { throw 'Expected fresh master reference.' }
            Invoke-FixtureRequest $endpoint $null 404
            & $helperPath --nginx-reconcile $id $Decision
            if ($LASTEXITCODE -ne 78) { throw 'Implicit replacement accepted.' }
            & $helperPath --nginx-reconcile $id $Decision --new-master ((Get-WorkerGeneration).Split('/')[0])
            if ($LASTEXITCODE -ne 78) { throw 'Worker accepted as replacement.' }
            $extra = @('--new-master', $replacement.Id)
            $savedPolicy = [IO.File]::ReadAllBytes($reloadPolicy)
            try {
                [IO.File]::AppendAllText($reloadPolicy, " ")
                & $helperPath --nginx-reconcile $id $Decision @extra
                if ($LASTEXITCODE -ne 78 -or !(Test-Path "$recovery\pending")) { throw 'Changed consent accepted.' }
            } finally { [IO.File]::WriteAllBytes($reloadPolicy, $savedPolicy) }
            Write-Output "PASS pending $id master=$old->$($replacement.Id), old reference, implicit restart, worker and changed consent rejected"
        }
        $wrong = 'original'
        $expected = $candidateText
        if ($Decision -eq 'original') {
            if (!$ReplaceMaster) { [IO.File]::WriteAllText($config, $original) }
            $wrong = 'candidate'
            $expected = $original
        }
        & $helperPath --nginx-reconcile $id $wrong @extra
        if ($LASTEXITCODE -ne 78 -or !(Test-Path "$recovery\pending")) { throw 'Mismatched decision allowed.' }
        if ($Online) {
            $worker = Get-WorkerGeneration
            Assert-LiveRoutes $expectedHost $rules.Port $expectedSlot
            $probe = "$homePath\site\relaxkonos-probe"
            try {
                [IO.File]::WriteAllText($probe,'unexpected')
                & $helperPath --nginx-reconcile $id $Decision @extra
                if ($LASTEXITCODE -ne 78 -or !(Test-Path "$recovery\pending")) { throw 'Live mismatch allowed.' }
            } finally { [IO.File]::WriteAllText($probe,'site') }
            Write-Output "PASS live response mismatch blocked local confirmation of $id"
        }
        foreach ($pass in 1,2) {
            & $helperPath --nginx-reconcile $id $Decision @extra
            if ($LASTEXITCODE -or (Test-Path "$recovery\pending")) { throw 'Local verification failed.' }
        }
        $final = Invoke-FixtureRequest $uri
        $again = Invoke-FixtureRequest $endpoint $request
        if ($final.operationId -ne $id -or $final.outcome -ne "reconciled$Decision" -or
            ($again | ConvertTo-Json) -cne ($final | ConvertTo-Json) -or !$final.validationPassed -or
            $null -ne $final.reloadConfirmed -or
            [IO.File]::ReadAllText($config) -cne $expected -or (Get-Acl -LiteralPath $config).Sddl -cne $rights -or
            ($Online -and ($final.probePassed -ne $true -or (Get-WorkerGeneration) -ne $worker)) -or
            (!$Online -and ($null -ne $final.probePassed -or (Get-Service nginx).Status -ne 'Stopped'))) {
            throw 'Unexpected reconciliation receipt.'
        }
        if ($Online) {
            Assert-LiveRoutes $expectedHost $rules.Port $expectedSlot
            if ($ReplaceMaster) {
                Set-Variable -Scope 1 -Name Instance -Value $freshRef
                Set-Variable -Scope 1 -Name endpoint -Value "$native/$freshRef/sites"
            }
            Write-Output "PASS online $($final.outcome) $id, kind=$($request.intent.changes[0].kind) worker=$worker unchanged, CLI and API replay, live proof without reload claim"
        } else {
            Write-Output "PASS Windows $($final.outcome) $id, mismatch denied, idempotent CLI and API replay, unchanged ACL and stopped service"
        }
    }
    $renamed = $original.Replace($rules.First,$rules.Second)
    $reuse = @{ Reader=$null; Attempts=0; Replaced=$false }
    $running = $null
    $savedConfig = [IO.File]::ReadAllBytes($config)
    $reloadPolicy = "$homePath\conf\relaxkonos-reload.json"
    $journal = New-Item -Path $recovery -ItemType Directory
    try {
        Set-Acl -LiteralPath $recovery -AclObject $acl
        if ($tlsMode) {
            $null = New-Item -ItemType Directory -Path $tlsDir
            Set-Acl -LiteralPath $tlsDir -AclObject $acl
            $leaves = @{ ControlSha256=(New-FixtureLeaf 'fallback'); SiteSha256=(New-FixtureLeaf 'site')
                        AlternateSha256=(New-FixtureLeaf 'alternate') }
        }
        [IO.File]::WriteAllText($config, $original)
        $rights = (Get-Acl -LiteralPath $config).Sddl
        if ($Online) {
            foreach ($number in $rules.Port,$rules.AlternatePort) {
                $testPort = [Net.Sockets.TcpListener]::new($ip,$number)
                try { $testPort.Start() } finally { $testPort.Stop() }
            }
            foreach ($name in 'site','fallback') {
                if ($Capacity -and $Capacity -ne 4) { continue } # Reuse both probe roots from the first case.
                $null = New-Item -ItemType Directory -Path "$homePath\$name"
                [IO.File]::WriteAllText("$homePath\$name\relaxkonos-probe",$name)
            }
            $running = Start-Process -WindowStyle Hidden -WorkingDirectory $homePath -FilePath $exe -ArgumentList $arguments -PassThru
            if ($Capacity) {
                # A single early worker can already answer every HTTP probe.
                $deadline = [DateTime]::UtcNow.AddSeconds(20)
                do {
                    $started = @(Get-CimInstance Win32_Process -Filter "Name='nginx.exe' AND ParentProcessId=$($running.Id)").Count
                    if ($started -ge $workerCount -or $running.HasExited) { break }
                    Start-Sleep -Milliseconds 150
                } while ([DateTime]::UtcNow -lt $deadline)
                $null = Get-WorkerGeneration
            }
            for ($index = 0; $index -lt 50; $index++) {
                try { Assert-LiveRoutes $rules.First $rules.Port; break }
                catch { if ($running.HasExited -or $index -eq 49) { throw }; Start-Sleep -Milliseconds 120 }
            }
            $inventory = Invoke-FixtureRequest "$native/discover" @{}
            if ($inventory.summary.outcome -ne 'complete' -or $inventory.items.Count -ne 1) { throw 'Incomplete online inventory.' }
            $Instance = $inventory.items[0].instanceRef
            $endpoint = "$native/$Instance/sites"
        }
        $null = Read-Offer $false
        [IO.File]::WriteAllText($policy, ($rules | ConvertTo-Json -Compress))
        if ($Online) {
            $null = Read-Offer $false
            $markers = @{ Tls=$leaves; ControlSha256=(Get-FileHash "$homePath\fallback\relaxkonos-probe").Hash.ToLowerInvariant()
                          SiteSha256=(Get-FileHash "$homePath\site\relaxkonos-probe").Hash.ToLowerInvariant() }
            [IO.File]::WriteAllText($reloadPolicy, ($markers | ConvertTo-Json -Compress))
        }
        if (!$Capacity) {
            $other = if ($v6) { [Net.IPAddress]::Loopback } else { [Net.IPAddress]::IPv6Loopback }
            $different = $rules.Clone()
            $different.ListenAddress = $other.ToString()
            try {
                [IO.File]::WriteAllText($policy, ($different | ConvertTo-Json -Compress))
                $null = Read-Offer $false
                $different.Remove('ListenAddress')
                [IO.File]::WriteAllText($policy, ($different | ConvertTo-Json -Compress))
                $null = Read-Offer $false
            } finally { [IO.File]::WriteAllText($policy, ($rules | ConvertTo-Json -Compress)) }
            if ($Online) {
                $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $rules.Port,$rules.AlternatePort)
                Write-Output "Observed $workerCount workers, $($listeners.Count) listeners, $(@($listeners | Where-Object LocalAddress -eq $rules.ListenAddress).Count) on $hostLiteral"
            }
            $null = Read-Offer $true
            Write-Output "PASS online=$Online $hostLiteral selected, opposite or missing ListenAddress read-only"
            if ($Online) {
                if ($ExerciseManagement) {
                    $review = New-Review $rules.Second
                    $generation = Get-WorkerGeneration
                }
                $conflict = [Net.Sockets.TcpListener]::new($other,$rules.AlternatePort)
                try {
                    $conflict.Start()
                    $null = Read-Offer $false
                    if ($ExerciseManagement) { Invoke-FixtureRequest $endpoint $review 409 }
                    Assert-LiveRoutes $rules.First $rules.Port
                } finally { $conflict.Stop() }
                $null = Read-Offer $true
                if ($ExerciseManagement) {
                    Invoke-FixtureRequest $endpoint $review 409
                    if ((Get-WorkerGeneration) -cne $generation -or [IO.File]::ReadAllText($config) -cne $original) {
                        throw 'Stale review changed configuration or workers.'
                    }
                    Write-Output "PASS $hostLiteral conflict 409 replayed after release, configuration and workers unchanged"
                }
                Write-Output "PASS $hostLiteral opposite-family listener on alternate port blocked online edits, six routes unchanged, grant restored"
            }
        }
        if ($Capacity) {
            $before = Get-WorkerGeneration
            if ($workerCount -in 4,30) {
                Confirm-LiveEdit (New-Review $rules.Second) $renamed $rules.Second $rules.Port
                Confirm-LiveEdit (New-Review $rules.First) $original $rules.First $rules.Port
                Write-Output "PASS $workerCount workers replaced twice through installed Helper, original routes restored"
            } else {
                $row = Read-Offer $false
                foreach ($patch in @(
                    @{kind='serverName';fieldRef=$row.names[0].fieldRef;name=$rules.Second}
                    @{kind='listenPort';fieldRef=$row.listeners[0].fieldRef;port=$rules.AlternatePort}
                )) {
                    $intent = @{kind='update';siteRef=$row.siteRef;expectedRevision=$row.revision;changes=@($patch)}
                    Invoke-FixtureRequest "$endpoint/preview" $intent 409
                }
                Assert-LiveRoutes $rules.First $rules.Port
                if ((Get-WorkerGeneration) -cne $before -or [IO.File]::ReadAllText($config) -cne $original -or
                    (Get-Acl -LiteralPath $config).Sddl -cne $rights -or (Get-ChildItem -LiteralPath $recovery -Force)) {
                    throw 'Read-only capacity check changed state.'
                }
                Write-Output "PASS $workerCount workers read-only, name and port previews 409, unchanged workers, six routes, configuration, ACL and empty journal"
            }
            return
        }
        if ($Online -and $ExerciseNativeNginxMasterReuse) {
            Test-InterruptedEdit candidate -ReplaceMaster -Certificate:$tlsMode
            $restore = if ($tlsMode) { New-CertificateReview 'primary' } else { New-Review $rules.First }
            Confirm-LiveEdit $restore $original $rules.First $rules.Port
            if (!$reuse.Replaced) { throw "No recycled master PID after $($reuse.Attempts) attempts." }
            return
        }
        if ($Online -and $ExerciseNativeNginxPidReuse) {
            try {
                Test-InterruptedEdit candidate -ReplaceMaster -Certificate:$tlsMode
                if (!$reuse.Reader) { throw 'Windows did not allocate the old PID to the reader.' }
                if ($reuse.Reader.HasExited) { throw 'Reconciliation affected unrelated process.' }
                Write-Output "PASS unrelated sort PID=$($reuse.Reader.Id) still alive after confirmation and replay"
            } finally {
                if ($reuse.Reader) { Close-SortFixture $reuse.Reader }
            }
            $restore = if ($tlsMode) { New-CertificateReview 'primary' } else { New-Review $rules.First }
            Confirm-LiveEdit $restore $original $rules.First $rules.Port
            return
        }
        if ($tlsMode) {
            $null = Read-Offer $true
            $backupPin = $leaves.AlternateSha256
            try {
                $leaves.AlternateSha256 = $null
                [IO.File]::WriteAllText($reloadPolicy, ($markers | ConvertTo-Json -Compress))
                $limited = Read-Offer $true
                if ($limited.certificate -or $limited.actions.action -contains 'previewCertificate') {
                    throw 'Unexpected certificate grant.'
                }
                $leaves.AlternateSha256 = $leaves.SiteSha256
                [IO.File]::WriteAllText($reloadPolicy, ($markers | ConvertTo-Json -Compress))
                $null = Read-Offer $false
            } finally {
                $leaves.AlternateSha256 = $backupPin
                [IO.File]::WriteAllText($reloadPolicy, ($markers | ConvertTo-Json -Compress))
            }
            $saved = $markers.Tls.SiteSha256
            try {
                $markers.Tls.SiteSha256 = 'a' * 64
                [IO.File]::WriteAllText($reloadPolicy, ($markers | ConvertTo-Json -Compress))
                $null = Read-Offer $false
            } finally {
                $markers.Tls.SiteSha256 = $saved
                [IO.File]::WriteAllText($reloadPolicy, ($markers | ConvertTo-Json -Compress))
            }
            $keyFile = "$tlsDir\site.key"
            $keyAcl = Get-Acl -LiteralPath $keyFile
            $broad = Get-Acl -LiteralPath $keyFile
            $broad.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                [Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'),'ReadAttributes','Allow'))
            try {
                Set-Acl -LiteralPath $keyFile -AclObject $broad
                $null = Read-Offer $false
            } finally { Set-Acl -LiteralPath $keyFile -AclObject $keyAcl }
            $review = New-Review $rules.Second
            [IO.File]::Move($keyFile,"$keyFile.saved")
            try {
                [IO.File]::Copy("$tlsDir\fallback.key",$keyFile)
                $null = Read-Offer $false
            } finally {
                [IO.File]::Copy("$keyFile.saved",$keyFile,$true)
            }
            Invoke-FixtureRequest $endpoint $review 409
            [IO.File]::Delete("$keyFile.saved")
            if ([IO.File]::ReadAllText($config) -cne $original) { throw 'Unexpected TLS write.' }
            Assert-LiveRoutes $rules.First $rules.Port
            Write-Output 'PASS TLS wrong pin, excessive key access and mismatched key denied, identical key replacement invalidated review'
        }
        $stale = New-Review $rules.Second
        if (!$ExerciseManagement) {
            Invoke-FixtureRequest $endpoint $stale 403 'webserver.elevation_required'
            Invoke-FixtureRequest "$native/operations/$($stale.operationId)" $null 404
            if ((Get-ChildItem -LiteralPath $recovery -Force) -or [IO.File]::ReadAllText($config) -cne $original) {
                throw 'Ordinary user reached the writer.'
            }
            $sentinel = New-Item -Path "$recovery\fixture" -ItemType File
            try {
                Invoke-FixtureRequest "$native/operations/$([guid]::NewGuid().ToString('D'))" $null 503
                if (Test-Path -LiteralPath "$recovery\.journal.key") { throw 'Read created a replacement key.' }
            } finally { Remove-Item -LiteralPath $sentinel.FullName }
            Write-Output 'PASS ordinary account denied before any journal or configuration write, empty history 404 and unreadable history 503'
            return
        }
        [IO.File]::AppendAllText($config, "`n# changed")
        Invoke-FixtureRequest $endpoint $stale 409
        if (![IO.File]::ReadAllText($config).EndsWith('# changed')) { throw 'External edit overwritten.' }
        [IO.File]::WriteAllText($config, $original)
        $change = New-Review $rules.Second
        $rules.ExecutableSha256 = '0' * 64
        [IO.File]::WriteAllText($policy, ($rules | ConvertTo-Json -Compress))
        $null = Read-Offer $false
        Invoke-FixtureRequest $endpoint $change 403
        $rules.ExecutableSha256 = (Get-FileHash -LiteralPath $exe).Hash.ToLowerInvariant()
        [IO.File]::WriteAllText($policy, ($rules | ConvertTo-Json -Compress))
        Write-Output 'PASS no-policy read-only, stale config conflict and changed binary pin denied'
        $jointReview = New-Review $rules.Second $rules.AlternatePort
        $rules.AllowNamePort = $false
        try {
            [IO.File]::WriteAllText($policy, ($rules | ConvertTo-Json -Compress))
            $singleOnly = Read-Offer $true
            if ($singleOnly.actions.action -contains 'previewNamePort') { throw 'Joint change offered without consent.' }
            Invoke-FixtureRequest "$endpoint/preview" $jointReview.intent 409
            Invoke-FixtureRequest $endpoint $jointReview 403
        } finally {
            $rules.AllowNamePort = $true
            [IO.File]::WriteAllText($policy, ($rules | ConvertTo-Json -Compress))
        }
        Invoke-FixtureRequest $endpoint $jointReview 403
        if ([IO.File]::ReadAllText($config) -cne $original) { throw 'Rejected joint edit changed configuration.' }
        Write-Output "PASS online=$Online joint consent revoked, single offers retained, stale preview 409 and apply 403 replayed after consent restored"
        if ($Online) {
            $option = if ($tlsMode) { ' ssl' } else { '' }
            $move = $renamed.Replace("18280$option; server_name $($rules.Second)", "18281$option; server_name $($rules.Second)")
            if ($workerCount -eq 3) { Test-PartialWorkerChange }
            Confirm-PrivateRoutes initial
            $staleWorker = New-Review $rules.Second
            $prior = Get-WorkerGeneration
            & $exe @arguments -s reload
            if ($LASTEXITCODE) { throw 'External reload failed.' }
            for ($index = 0; $index -lt 60; $index++) {
                Start-Sleep -Milliseconds 125
                try { if ((Get-WorkerGeneration) -ne $prior) { break } } catch {}
            }
            if ($index -eq 60) { throw 'External reload not observed.' }
            Invoke-FixtureRequest $endpoint $staleWorker 409
            Assert-LiveRoutes $rules.First $rules.Port
            $drift = New-Review $rules.Second
            try {
                [IO.File]::WriteAllText("$homePath\site\relaxkonos-probe",'changed')
                Invoke-FixtureRequest $endpoint $drift 409
            } finally { [IO.File]::WriteAllText("$homePath\site\relaxkonos-probe",'site') }
            if ([IO.File]::ReadAllText($config) -cne $original) { throw 'Unexpected change after drift.' }
            Write-Output 'PASS online worker replacement and HTTP response drift both invalidated review'
            if ($ExerciseNativeNginxTls) { Test-LiveRollback -Joint }
            if ($ExerciseNativeNginxRecovery) {
                Test-LiveRollback
                # Retain the original name-change case for HTTP and single-worker runs.
                $purgeCertificate = $PurgeWithLiveNginx -and $tlsMode -and $ExerciseNativeNginxWorkers
                Test-InterruptedEdit candidate -Certificate:$purgeCertificate
                if ($PurgeWithLiveNginx) { return }
                Confirm-LiveEdit (New-Review $rules.First) $original $rules.First $rules.Port
                Test-InterruptedEdit original -ReplaceMaster
                Test-InterruptedEdit candidate -ReplaceMaster
                Confirm-LiveEdit (New-Review $rules.First) $original $rules.First $rules.Port
                if ($tlsMode) {
                    Test-LiveRollback -Certificate
                    Test-InterruptedEdit original -ReplaceMaster -Certificate
                    Test-InterruptedEdit candidate -ReplaceMaster -Certificate
                    Confirm-LiveEdit (New-CertificateReview 'primary') $original $rules.First $rules.Port
                }
            }
            Confirm-LiveEdit (New-Review $rules.Second) $renamed $rules.Second $rules.Port
            Confirm-LiveEdit (New-Review '' 18281) $move $rules.Second $rules.AlternatePort
            Confirm-LiveEdit (New-Review $rules.First $rules.Port) $original $rules.First $rules.Port
            Confirm-LiveEdit (New-Review $rules.Second $rules.AlternatePort) $move $rules.Second $rules.AlternatePort
            Confirm-PrivateRoutes moved
            Write-Output 'PASS joint name and port changes both directions in one review per publication'
            if ($tlsMode) {
                Write-Output 'PASS TLS name and port edits, six SNI leaf fingerprints and bodies verified after each edit'
                $inactive = "$tlsDir\alternate.key"
                $staleSlot = New-CertificateReview 'alternate'
                $unchanged = Get-WorkerGeneration
                [IO.File]::Move($inactive,"$inactive.saved")
                try {
                    [IO.File]::Copy("$tlsDir\site.key",$inactive)
                    $null = Read-Offer $false
                } finally {
                    [IO.File]::Copy("$inactive.saved",$inactive,$true)
                    [IO.File]::Delete("$inactive.saved")
                }
                Invoke-FixtureRequest $endpoint $staleSlot 403
                if ((Get-WorkerGeneration) -ne $unchanged -or [IO.File]::ReadAllText($config) -cne $move) {
                    throw 'Stale certificate review changed state.'
                }
                Assert-LiveRoutes $rules.Second $rules.AlternatePort
                Write-Output 'PASS absent grant, duplicate pin, wrong slot, field, path and swapped inactive key denied without reload'
                $rotated = $move.Replace('/tls/site.', '/tls/alternate.')
                Confirm-LiveEdit (New-CertificateReview 'alternate') $rotated $rules.Second $rules.AlternatePort 'alternate'
                Confirm-PrivateRoutes alternate
                Confirm-LiveEdit (New-CertificateReview 'primary') $move $rules.Second $rules.AlternatePort
                Confirm-PrivateRoutes restored
                Write-Output 'PASS primary to alternate to primary, six pinned SNI handshakes after each switch'
            }
            return
        }
        Confirm-Edit (New-Review $rules.Second) $renamed
        $moved = $renamed.Replace("18280; server_name $($rules.Second)", "18281; server_name $($rules.Second)")
        Confirm-Edit (New-Review '' 18281) $moved
        Confirm-Edit (New-Review $rules.First $rules.Port) $original
        Confirm-Edit (New-Review $rules.Second $rules.AlternatePort) $moved
        Confirm-Edit (New-Review '' 18280) $renamed
        Confirm-Edit (New-Review $rules.First) $original
        if ($ExerciseNativeNginxPrivateStopped) {
            # No private listener is started. The original loopback fixture is restored before teardown.
            $local = @(Get-NetIPAddress -AddressFamily IPv4 -AddressState Preferred |
                Where-Object { $_.IPAddress -match '^(10\.|172\.(1[6-9]|2[0-9]|3[01])\.|192\.168\.)' } |
                Sort-Object InterfaceIndex, IPAddress | Select-Object -ExpandProperty IPAddress -Unique)
            if (!$local.Count -or (Get-Service nginx).Status -ne 'Stopped') { throw 'Missing private stopped fixture.' }
            $private = $local[0]
            $privateOriginal = $original.Replace("${hostLiteral}:", "${private}:")
            $privateMoved = $moved.Replace("${hostLiteral}:", "${private}:")
            if ($privateOriginal -ceq $original -or $privateOriginal -ceq $privateMoved) { throw 'Private fixture mismatch.' }
            [IO.File]::WriteAllText($config, $privateOriginal)
            $null = Read-Offer $false
            $rules.ListenAddress = $private
            [IO.File]::WriteAllText($policy, ($rules | ConvertTo-Json -Compress))
            Confirm-Edit (New-Review $rules.Second $rules.AlternatePort) $privateMoved
            Confirm-Edit (New-Review $rules.First $rules.Port) $privateOriginal
            $rules.ListenAddress = $ip.ToString()
            [IO.File]::WriteAllText($policy, ($rules | ConvertTo-Json -Compress))
            [IO.File]::WriteAllText($config, $original)
            $null = Read-Offer $true
            Write-Output 'PASS stopped private IPv4 mismatch read-only, two joint diskVerified receipts, loopback restored without starting Nginx'
        }
        if ($ExerciseNativeNginxRecovery) {
            Test-InterruptedEdit original
            Test-InterruptedEdit candidate
            if (!$ConfirmNativePurgeAndReinstall) { Confirm-Edit (New-Review $rules.First) $original }
        }
        if ((Test-Path "$recovery\pending") -or (Get-ChildItem $recovery -Directory)) { throw 'Operation still pending.' }
    } finally {
        if ($Online) {
            if ($running -and !$running.HasExited) {
                if ($running.Path -ne $exe -or [int](Get-Content -LiteralPath $pidFile) -ne $running.Id) { throw 'Unverified live master.' }
                & $exe @arguments -s quit
                if ($LASTEXITCODE -or !$running.WaitForExit(15000)) { throw 'Online master did not exit.' }
            }
            if (!(Test-Path "$recovery\pending")) {
                [IO.File]::WriteAllBytes($config, $savedConfig)
                foreach ($file in $policy,$reloadPolicy) {
                    if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
                }
            }
        }
        if ($ExerciseNativeNginxRecovery -and (Test-Path "$recovery\pending")) {
            Write-Warning 'Leaving pending recovery evidence with its stopped fixture.'
        } elseif ($journal.FullName -cne $recovery -or (Test-Path "$recovery\pending") -or
            ((Get-Item -LiteralPath $recovery).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-ChildItem -LiteralPath $recovery -Recurse -Force -Attributes ReparsePoint)) { throw 'Inspect journal before cleanup.' }
        else { Remove-Item -LiteralPath $recovery -Force -Recurse }
    }
}
function Assert-EmptyNginx {
    $inventory = Invoke-FixtureRequest $native
    if ($inventory.summary.outcome -cne 'complete' -or $null -eq $inventory.items -or $inventory.items.Count) {
        throw "Empty Nginx inventory not confirmed $($inventory.summary.outcome) $($inventory.summary.sources.issues.code)"
    }
}
function Read-NativeSites([string]$ExpectedName) {
    $inventory = Invoke-FixtureRequest "$native/discover" @{}
    $instance = $inventory.items[0]
    if ($inventory.summary.outcome -cne 'complete' -or $inventory.items.Count -ne 1 -or
        $instance.processState -cne 'running' -or $instance.sources -notcontains 'MasterProcess' -or
        $instance.instanceRef -cnotmatch '^ni_[0-9a-f]{64}$') {
        throw "Master evidence missing $($inventory.summary.outcome) $($inventory.summary.sources.issues.code) $($instance.processState)"
    }
    $result = Invoke-FixtureRequest "$native/$($instance.instanceRef)/sites"
    if ($result.summary.outcome -cne 'complete' -or !$result.revision -or $result.items.Count -ne 2 -or
        $result.items[1].names[0].value -cne $ExpectedName -or !$result.items[1].names[0].isIncluded -or
        $result.items[1].listeners[0].value -cne "127.0.0.1:$listenPort" -or
        $result.createTargetRef -or (ConvertTo-Json $result -Depth 16) -match 'C:|nginx\.conf\b|site\.conf\b|name\.conf\b|probe-body') {
        throw "Unexpected native projection $($result.summary.outcome) count=$($result.items.Count) included=$($result.items[1].names[0].isIncluded) revision=$([bool]$result.revision)"
    }
    foreach ($row in $result.items) {
        if ($row.revision -cne $result.revision -or $row.PSObject.Properties.Name -cnotcontains 'certificate' -or
            $null -ne $row.certificate -or $row.roots.Count -ne 1 -or $null -ne $row.roots[0].value -or
            @($row.actions | Where-Object { $_.action -ne 'read' -and $_.availability -eq 'allowed' }).Count) {
            throw 'Unexpected disclosure or edit grant.'
        }
    }
    return @{Ref=$instance.instanceRef;Revision=$result.revision}
}
function Assert-Route([string]$Domain, [string]$Body) {
    for ($try = 0; $try -lt 50; $try++) {
        try {
            $response = Invoke-WebRequest -NoProxy -TimeoutSec 2 -MaximumRedirection 0 -Uri "http://127.0.0.1:$listenPort/" -Headers @{Host=$Domain}
            if ([Text.Encoding]::ASCII.GetString($response.RawContentStream.ToArray()) -ceq $Body) { return }
        } catch [System.Net.Http.HttpRequestException] {}
        Start-Sleep -Milliseconds 100
    }
    throw "Route did not converge for $Domain"
}
Assert-EmptyNginx
$unknown = "$native/ni_" + ('0' * 64)
Invoke-FixtureRequest $unknown $null 404
Invoke-FixtureRequest "$unknown/sites" $null 404
Invoke-FixtureRequest "$native/?path=nginx.conf" $null 400
$legacy = 'webservers/retired-check/sites'
Invoke-FixtureRequest $legacy $null 404
Invoke-FixtureRequest $legacy @{name='retired-check'} 404
Invoke-FixtureRequest "$legacy/absent" @{expectedUpdatedAt='2000-01-01T00:00:00Z'} 404 -Delete
Write-Output 'PASS empty WindowsSystem inventory, no-store, path rejection and three retired routes.'
$lease = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$lease.Start()
$listenPort = $lease.LocalEndpoint.Port
$zip = [IO.File]::OpenRead($Archive)
try {
    if ((Get-FileHash -InputStream $zip).Hash -ne 'c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e') {
        throw 'Unpinned archive.'
    }
    $zip.Position = 0
    $archiveFile = [IO.Compression.ZipArchive]::new($zip, [IO.Compression.ZipArchiveMode]::Read, $true)
    $folder = New-Item -ItemType Directory -Path $homePath
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    foreach ($trustee in 'S-1-5-18','S-1-5-32-544') {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            [Security.Principal.SecurityIdentifier]::new($trustee),'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
    }
    Set-Acl -LiteralPath $homePath -AclObject $acl
    [IO.Compression.ZipFileExtensions]::ExtractToFile($archiveFile.GetEntry('nginx-1.30.6/nginx.exe'), $exe)
    New-Item -Path "$homePath\conf","$homePath\logs","$homePath\temp" -ItemType Directory | Out-Null
    $site = "$homePath\conf\name.conf"
    $snippet = "$homePath\conf\site.conf"
    $config = "$homePath\conf\nginx.conf"
    $pidFile = "$homePath\logs\nginx.pid"
    $arguments = @('-p','C:/nginx/','-c','conf/nginx.conf')
    $inline = "server { listen 127.0.0.1:$listenPort; server_name fallback.example.test; root C:/nginx/private; return 200 fallback; }"
    [IO.File]::WriteAllText($config, "worker_processes 1; events {} http { $inline include site.conf; }")
    [IO.File]::WriteAllText($snippet, "server { listen 127.0.0.1:$listenPort; include name.conf; root C:/nginx/private; return 200 probe-body; }")
    $initial = 'server_name first.example.test;'
    [IO.File]::WriteAllText($site, $initial)
    $lease.Stop()
    $validation = & $exe @arguments -t 2>&1
    if ($LASTEXITCODE) { throw "Test nginx -t failed $validation" }
    $master = Start-Process -WindowStyle Hidden -WorkingDirectory $homePath -FilePath $exe -ArgumentList $arguments -PassThru
    for ($attempt = 0; $attempt -lt 70; $attempt++) {
        if ($master.HasExited) { throw "Test master stopped with $($master.ExitCode)." }
        if ((Test-Path -LiteralPath $pidFile) -and [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Where({
            $_.Address.Equals([Net.IPAddress]::Loopback) -and $_.Port -eq $listenPort
        }).Count) { break }
        Start-Sleep -Milliseconds 100
    }
    if ($attempt -eq 70) { throw 'Missing loopback listener.' }
    Assert-Route 'first.example.test' 'probe-body'
    if ($master.HasExited -or [int](Get-Content -LiteralPath $pidFile) -ne $master.Id) { throw 'Unexpected master.' }
    $observed = Read-NativeSites 'first.example.test'
    [IO.File]::WriteAllText($site, $initial.Replace('first.example.test','next.example.test'))
    $changed = Read-NativeSites 'next.example.test'
    if ($observed.Ref -cne $changed.Ref -or $observed.Revision -ceq $changed.Revision) { throw 'Stale revision.' }
    Assert-Route 'first.example.test' 'probe-body'
    Assert-Route 'next.example.test' 'fallback'
    & $exe @arguments -s reload
    if ($LASTEXITCODE) { throw 'Reload failed.' }
    Assert-Route 'next.example.test' 'probe-body'
    Assert-Route 'first.example.test' 'fallback'
    if ((Read-NativeSites 'next.example.test').Revision -cne $changed.Revision -or $master.HasExited) { throw 'Reload drift.' }
    Write-Output 'PASS two unregistered sites, included name changed on disk before traffic, stable master and redacted reads after reload.'
    $saved = [IO.File]::ReadAllBytes($pidFile)
    try {
        [IO.File]::WriteAllText($pidFile, [string]$PID)
        $bad = Invoke-FixtureRequest $native
        if ($bad.summary.outcome -cne 'unavailable' -or $bad.items.Count -or
            $bad.summary.sources.issues.code -notcontains 'nginx.process_unverified') { throw 'Trusted unrelated PID.' }
        Invoke-FixtureRequest "$native/$($observed.Ref)/sites" $null 503
    } finally { [IO.File]::WriteAllBytes($pidFile, $saved) }
    [IO.File]::WriteAllText("$homePath\outside.conf", $initial.Replace('first.example.test','forbidden.example.test'))
    $savedSnippet = [IO.File]::ReadAllText($snippet)
    [IO.File]::WriteAllText($snippet, 'include ../outside.conf;')
    $gap = Invoke-FixtureRequest "$native/$($observed.Ref)/sites"
    if ($gap.summary.outcome -cne 'partial' -or $gap.items.Count -ne 1 -or $gap.revision -or
        (ConvertTo-Json $gap -Depth 16) -match 'forbidden.example.test|outside.conf') { throw 'Escaped the config tree.' }
    [IO.File]::WriteAllText($snippet, $savedSnippet)
    if ((Read-NativeSites 'next.example.test').Revision -cne $changed.Revision) { throw 'Restored config changed.' }
    Assert-Route 'next.example.test' 'probe-body'
    Write-Output 'PASS mismatched PID denied, out-of-root include partial without revision, restored original view and traffic.'
    if ($ConfirmNativePurgeAndReinstall -and !$ExerciseNativeNginxRecovery) {
        if ($initialPid -ne (Assert-FixtureServer) -or $master.HasExited) { throw 'Unexpected process change.' }
        $files = @($exe, $site, $snippet, $config, $pidFile)
        $hashes = (Get-FileHash -LiteralPath $files).Hash
        $rights = (Get-Acl -LiteralPath $homePath).Sddl
        $receipt = Remove-FixturePlatform
        function Assert-IndependentNginx {
            if ($master.HasExited -or $master.Id -ne [int](Get-Content -LiteralPath $pidFile) -or
                (Get-Acl -LiteralPath $homePath).Sddl -cne $rights -or
                ((Get-FileHash -LiteralPath $files).Hash -join ',') -cne ($hashes -join ',')) {
                throw 'Independent Nginx changed.'
            }
            Assert-Route 'first.example.test' 'fallback'
            Assert-Route 'next.example.test' 'probe-body'
        }
        Assert-IndependentNginx
        Write-Output "PASS $($receipt.planId) purged $($receipt.completed.Count) steps, independent master $($master.Id), ACL, five files and both routes intact."
        $newId = Install-FixturePlatform
        Assert-IndependentNginx
        Write-Output "PASS new installation $newId, independent Nginx unchanged."
        Invoke-FixtureRequest $native $null 401
        $newRefresh = Connect-FixtureUser 'Nginx after platform purge'
        try {
            $freshSites = Read-NativeSites 'next.example.test'
            if ($freshSites.Ref -ceq $observed.Ref) { throw 'Old instance reference reused.' }
            Invoke-FixtureRequest "$native/$($observed.Ref)/sites" $null 404
            Write-Output 'PASS former session and reference refused, two sites rediscovered on the new installation.'
        } finally {
            Invoke-FixtureRequest 'auth/logout' @{refreshToken=$newRefresh} 204
            $headers.Clear()
        }
        return
    }
    $otherConfig = "$homePath\conf\other.conf"
    $otherPid = "$homePath\logs\other.pid"
    $extraArgs = @('-p','C:/nginx/','-c','conf/other.conf')
    [IO.File]::WriteAllText($otherConfig, 'pid logs/other.pid; worker_processes 1; events {} http {}')
    $other = Start-Process -FilePath $exe -WindowStyle Hidden -WorkingDirectory $homePath -ArgumentList $extraArgs -PassThru
    try {
        for ($i = 0; $i -lt 50 -and !(Test-Path -LiteralPath $otherPid); $i++) { Start-Sleep -Milliseconds 100 }
        if ($other.HasExited -or [int](Get-Content -LiteralPath $otherPid) -ne $other.Id) { throw 'Missing second master.' }
        $partial = Invoke-FixtureRequest $native
        if ($partial.summary.outcome -cne 'partial' -or $partial.items.Count -ne 1 -or
            $partial.items[0].instanceRef -cne $observed.Ref -or $partial.summary.sources.issues.code -notcontains 'nginx.process_unverified') {
            throw 'Unmatched second master silently omitted.'
        }
        $incomplete = Invoke-FixtureRequest "$native/$($observed.Ref)/sites"
        if ($incomplete.summary.outcome -cne 'partial' -or $incomplete.revision -or $incomplete.items.Count -ne 2) {
            throw 'Incomplete inventory exposed a revision.'
        }
        Invoke-FixtureRequest "$unknown/sites" $null 503
        Assert-Route 'next.example.test' 'probe-body'
    } finally {
        if (!$other.HasExited) {
            if ($other.Path -ne $exe -or [int](Get-Content -LiteralPath $otherPid) -ne $other.Id) { throw 'Unverified second master.' }
            & $exe @extraArgs -s quit
            if ($LASTEXITCODE -or !$other.WaitForExit(15000)) { throw 'Second master did not stop.' }
        }
    }
    if ((Read-NativeSites 'next.example.test').Revision -cne $changed.Revision) { throw 'Second master affected the first.' }
    Write-Output 'PASS second unmatched master from same binary blocked full coverage, existing sites retained without revision.'
    & $exe @arguments -s quit
    if ($LASTEXITCODE -or !$master.WaitForExit(15000)) { throw 'First master did not stop.' }
    $unresolved = Invoke-FixtureRequest $native
    if ($unresolved.summary.outcome -cne 'unavailable' -or $unresolved.items.Count) { throw 'Missing launch evidence treated as empty.' }
    if ($ExerciseNativeNginxCapacity) {
        foreach ($count in 4,30,31,32) { Test-NativeNginxEdits '' $true $count }
    } elseif ($ExerciseNativeNginxWrites) { Test-NativeNginxEdits '' $true }
    if (!$PurgeWithLiveNginx) {
        $definition = '"C:\nginx\nginx.exe" -p C:/nginx/ -c conf/nginx.conf'
        $registration = New-Service -Name nginx -BinaryPathName $definition -StartupType Disabled
        try {
            $stopped = Invoke-FixtureRequest $native
            if ($stopped.summary.outcome -cne 'complete' -or $stopped.items.Count -ne 1 -or
                $stopped.items[0].processState -cne 'stopped' -or $stopped.items[0].sources -notcontains 'StoppedService') {
                throw "Missing stopped service evidence $($stopped.summary.outcome) $($stopped.summary.sources.issues.code)"
            }
            Invoke-FixtureRequest "$native/$($observed.Ref)/sites" $null 404
            $disk = Invoke-FixtureRequest "$native/$($stopped.items[0].instanceRef)/sites"
            if ($disk.items.Count -ne 2 -or !$disk.revision -or $disk.items[1].names[0].value -cne 'next.example.test' -or
                (Get-Process nginx -ErrorAction SilentlyContinue)) { throw 'Stopped definition did not resolve from disk.' }
            Write-Output 'PASS absent launch evidence unavailable, stopped SCM definition verified, stale running reference refused.'
            if ($ExerciseNativeNginxWrites) { Test-NativeNginxEdits $stopped.items[0].instanceRef $false }
        } finally {
            $currentService = Get-CimInstance Win32_Service -Filter "Name='nginx'"
            if ($currentService.PathName -cne $definition -or $currentService.State -ne 'Stopped') { throw 'Test registration changed.' }
            $keepPendingFixture = $ExerciseNativeNginxRecovery -and (Test-Path "$env:ProgramData\RelaxKonOS-NginxNative\pending")
            if (!$keepPendingFixture) { Remove-Service -InputObject $registration }
            $registration.Dispose()
            if (!$keepPendingFixture -and (Get-Service nginx -ErrorAction SilentlyContinue)) { throw 'Test service remains.' }
        }
    }
} finally {
    $lease.Stop()
    if ($archiveFile) { $archiveFile.Dispose() }
    $zip.Dispose()
    if ($master -and !$master.HasExited) {
        if ([int](Get-Content -LiteralPath $pidFile) -ne $master.Id -or $master.Path -ne $exe) { throw 'Master identity changed.' }
        & $exe @arguments -s quit
        if ($LASTEXITCODE -or !$master.WaitForExit(15000)) { throw 'Test master did not stop.' }
    }
    if ($folder -and !$keepPendingFixture) {
        $actual = (Resolve-Path -LiteralPath $folder.FullName).ProviderPath
        if ($actual -cne 'C:\nginx' -or (Get-Process nginx -ErrorAction SilentlyContinue) -or
            ((Get-Item -LiteralPath $actual).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-ChildItem -LiteralPath $actual -Recurse -Force -Attributes ReparsePoint)) { throw 'Unexpected fixture state.' }
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
if ($ConfirmNativePurgeAndReinstall -and $ExerciseNativeNginxRecovery) {
    $cleanupRefresh = Connect-FixtureUser 'Nginx cleanup after platform purge'
    try { Assert-EmptyNginx }
    finally {
        Invoke-FixtureRequest 'auth/logout' @{refreshToken=$cleanupRefresh} 204
        $headers.Clear()
    }
} else { Assert-EmptyNginx }
Write-Output 'PASS independent test Nginx stopped and removed, inventory empty again.'
