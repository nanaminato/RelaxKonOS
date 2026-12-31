#requires -Version 7.4
#requires -RunAsAdministrator
# Disposable loopback HTTPS installation. Input is the test key followed by one encrypted envelope.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string] $ExpectedInstallationId,
    [Parameter(Mandatory)][ValidateSet('import','import-revocation')][string] $Action,
    [Parameter(Mandatory)][string] $PinsBase64,
    [Parameter(Mandatory)][string] $Fixture,
    [ValidatePattern('^[0-9A-F]{64}$')][string] $BootstrapFingerprint,
    [switch] $ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$record = Get-Content -LiteralPath "$data\install-state.json" -Raw | ConvertFrom-Json
if (!$ConfirmMachineChanges -or !$record.installed -or $record.mode -cne 'windowsSystem' -or
    $record.installationId -cne $ExpectedInstallationId -or $record.guardianEnabled -ne $false -or
    $record.dataRoot -ne $data -or $record.listenUrl -cnotmatch '^https://127\.0\.0\.1:[0-9]+$' -or
    $record.version -cnotmatch '^[A-Za-z0-9][A-Za-z0-9.-]{0,63}$' -or ![Console]::IsInputRedirected) {
    throw 'Expected the selected loopback test installation.'
}
$server = Join-Path $env:ProgramFiles "RelaxKonOS\versions\$($record.version)\server"
$settings = Get-Content -LiteralPath "$server\appsettings.host.json" -Raw | ConvertFrom-Json
[string[]] $pins = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($PinsBase64)) | ConvertFrom-Json
$storage = "$data\server\managed-certificates"
$binding = $Action -ceq 'import'
if ($pins.Count -ne 8 -or $pins[1] -cne $settings.Observability.InstanceId -or
    $pins[2] -cne ([guid]::ParseExact($pins[2], 'D')).ToString('D') -or $settings.Certificate.StorageRoot -ne $storage -or
    ($binding -and (Get-ChildItem -LiteralPath $storage -Force)) -or (!$binding -and !$BootstrapFingerprint) -or
    !(Test-Path -LiteralPath $Fixture -PathType Leaf)) { throw 'Unexpected certificate test target.' }

function Get-ListenerFingerprint([string]$Name) {
    $port = ([uri]$record.listenUrl).Port
    $service = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'"
    $listener = @(Get-NetTCPConnection -State Listen -LocalPort $port -LocalAddress 127.0.0.1)
    if ($service.State -ne 'Running' -or $listener.Count -ne 1 -or $listener[0].OwningProcess -ne $service.ProcessId) {
        throw 'Not the selected service listener.'
    }
    $tcp = [Net.Sockets.TcpClient]::new()
    try {
        $tcp.Connect('127.0.0.1', $port)
        $tcp.ReceiveTimeout = $tcp.SendTimeout = 8000
        # Probe only this verified loopback service. No application data is sent.
        $tls = [Net.Security.SslStream]::new($tcp.GetStream(), $false, { param($s,$cert,$chain,$errors) $null -ne $cert })
        try {
            $tls.AuthenticateAsClient($Name)
            return $tls.RemoteCertificate.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)
        } finally { $tls.Dispose() }
    } finally { $tcp.Dispose() }
}

$body = [byte[]]::new(2097185)
$services = 'RelaxKonOSCertificateRenewal','RelaxKonOSSubscriptionRefresh', 'RelaxKonOSTunnelWatch','RelaxKonOSProxyExpiry','RelaxKonOSServer'
try {
    $n = [Console]::OpenStandardInput().ReadAtLeast($body, $body.Length, $false)
    if ($n -le 32 -or $n -eq $body.Length -or
        [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([byte[]]$body[0..31])) -cne $pins[7]) {
        throw 'Bad input.'
    }
    $domain = 'baseline.mb05.test'
    $before = Get-ListenerFingerprint $domain
    if ($binding) {
        if ($before -ceq $pins[5]) { throw 'Fixture already selected.' }
        $BootstrapFingerprint = $before
    } elseif ($before -cne $pins[5]) { throw 'Original transferred leaf is no longer served.' }
    Stop-Service -Name $services
    $info = [Diagnostics.ProcessStartInfo]::new("$server\RelaxKonOS.Server.exe")
    $info.WorkingDirectory = $server
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    foreach ($item in (@('certificate-transfer',$Action) + $pins)) { $info.ArgumentList.Add($item) }
    $child = [Diagnostics.Process]::Start($info)
    try {
        $child.StandardInput.BaseStream.Write($body, 0, $n)
        $child.StandardInput.Close()
        if (!$child.WaitForExit(20000)) { $child.Kill(); throw 'Import timed out.' }
        if ($child.ExitCode) { throw "Import failed with exit code $($child.ExitCode)." }
    } finally { $child.Dispose() }
    $metadata = Get-Content -Raw -LiteralPath "$storage\$($pins[2])\current.json" | ConvertFrom-Json
    if ($metadata.fingerprintSha256.Replace(':','') -cne $pins[5] -or
        $metadata.domains.Count -ne 1 -or $metadata.domains[0] -cne $domain) { throw 'Unexpected leaf.' }
    if ($binding) {
        & $Fixture --bind-imported-fixture $ExpectedInstallationId $pins[2] $pins[5]
        if ($LASTEXITCODE) { throw 'Binding failed.' }
    } elseif ($metadata.status -ne 7) { throw 'Missing revoked status.' }
    Start-Service RelaxKonOSServer
    $expected = if ($binding) { $pins[5] } else { $BootstrapFingerprint }
    $until = [datetime]::UtcNow.AddSeconds(50)
    do {
        try {
            foreach ($name in $domain,'127.0.0.1') {
                if ((Get-ListenerFingerprint $name) -cne $expected) { throw 'Unexpected TLS leaf.' }
            }
            break
        } catch { if ([datetime]::UtcNow -ge $until) { throw }; Start-Sleep -Milliseconds 500 }
    } while ($true)
    Write-Output "PASS $Action SNI and default leaf $expected bootstrap $BootstrapFingerprint"
} finally {
    [Array]::Clear($body)
    Start-Service -Name $services
}
