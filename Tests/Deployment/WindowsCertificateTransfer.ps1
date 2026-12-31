#Requires -Version 7.6
#Requires -RunAsAdministrator
# Isolated WindowsSystem VM only. Supply the 32-byte test key then the ciphertext via binary stdin.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string] $ExpectedInstallationId,
    [Parameter(Mandatory)][string] $PinsBase64,
    [Parameter(Mandatory)][string] $Fixture,
    [switch] $ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$record = Get-Content -LiteralPath "$data\install-state.json" -Raw | ConvertFrom-Json
if (!$ConfirmMachineChanges -or !$record.installed -or $record.mode -ne 'windowsSystem' -or
    $record.installationId -cne $ExpectedInstallationId -or $record.guardianEnabled -ne $false -or
    $record.dataRoot -ne $data -or $record.listenUrl -cnotmatch '^https://127\.0\.0\.1:[0-9]+$' -or
    $record.version -cnotmatch '^[A-Za-z0-9][A-Za-z0-9.-]{0,63}$' -or ![Console]::IsInputRedirected) {
    throw 'Expected a fresh isolated Windows system installation.'
}
$server = Join-Path $env:ProgramFiles "RelaxKonOS\versions\$($record.version)\server"
$storage = "$data\server\managed-certificates"
$settings = Get-Content -LiteralPath "$server\appsettings.host.json" -Raw | ConvertFrom-Json
[string[]] $pins = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($PinsBase64)) | ConvertFrom-Json
if ($pins.Count -ne 8 -or $pins[1] -ne $settings.Observability.InstanceId -or
    $pins[2] -cne ([guid]::ParseExact($pins[2], 'D')).ToString('D') -or $settings.Certificate.StorageRoot -ne $storage -or
    (Get-ChildItem -LiteralPath $storage -Force) -or !(Test-Path -LiteralPath $Fixture -PathType Leaf)) {
    throw 'Wrong target or nonempty store.'
}
$body = [byte[]]::new(2097185)
$n = [Console]::OpenStandardInput().ReadAtLeast($body, $body.Length, $false)
if ($n -le 32 -or $n -eq $body.Length -or
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([byte[]]$body[0..31])) -cne $pins[7]) {
    throw 'Invalid transfer input.'
}

function Invoke-CertificateImport([int] $Expected, [string[]] $Review = $pins) {
    $start = [Diagnostics.ProcessStartInfo]::new("$server\RelaxKonOS.Server.exe")
    $start.WorkingDirectory = $server
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    foreach ($item in (@('certificate-transfer','import') + $Review)) { $start.ArgumentList.Add($item) }
    $child = [Diagnostics.Process]::Start($start)
    try {
        $child.StandardInput.BaseStream.Write($body, 0, $n)
        $child.StandardInput.Close()
        if (!$child.WaitForExit(20000)) { $child.Kill(); throw 'Timed out' }
        if ($child.ExitCode -ne $Expected -or $child.StandardOutput.ReadToEnd().Length -gt 0) {
            throw "Import returned $($child.ExitCode), expected $Expected."
        }
    } finally { $child.Dispose() }
}

function Assert-ImportedListener {
    foreach ($target in 'localhost','127.0.0.1') {
        $client = [Net.Sockets.TcpClient]::new()
        try {
            $client.Connect('127.0.0.1', ([uri]$record.listenUrl).Port)
            $client.ReceiveTimeout = $client.SendTimeout = 8000
            $tls = [Net.Security.SslStream]::new($client.GetStream(), $false, {
                param($sender,$presented,$chain,$errors)
                return ($presented.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256) -ceq $pins[5] -and
                    !($errors -band [Net.Security.SslPolicyErrors]::RemoteCertificateNameMismatch))
            })
            try {
                $tls.AuthenticateAsClient($target)
                $tls.Write([Text.Encoding]::ASCII.GetBytes("GET /healthz HTTP/1.1`r`nHost: 127.0.0.1`r`nConnection: close`r`n`r`n"))
                if (([IO.StreamReader]::new($tls)).ReadLine() -notmatch '^HTTP/1.1 200 ') { throw 'Health response failed.' }
            } finally { $tls.Dispose() }
        } finally { $client.Dispose() }
    }
    Write-Output 'PASS exact source leaf and HTTPS health over SNI and default listeners'
}

$services = 'RelaxKonOSCertificateRenewal','RelaxKonOSSubscriptionRefresh', 'RelaxKonOSTunnelWatch','RelaxKonOSServer'
try {
    Invoke-CertificateImport 75
    Stop-Service -Name $services
    foreach ($i in 0,1,2,3,4,5,6,7) {
        $other = $pins.Clone()
        $other[$i] = if ($i -lt 3) { [guid]::NewGuid().ToString('D') } elseif ($i -eq 3) { [guid]::NewGuid().ToString('N') }
            elseif ($i -eq 4) { [string]([long]$pins[4] + 1) } else { '0' * 64 }
        Invoke-CertificateImport 66 $other
    }
    $body[0] = $body[0] -bxor 1
    Invoke-CertificateImport 66
    $body[0] = $body[0] -bxor 1
    $envelope = [Text.Encoding]::UTF8.GetString($body, 32, $n - 32)
    $marker = '"Ciphertext":"'
    $start = $envelope.IndexOf($marker, [StringComparison]::Ordinal)
    if ($start -lt 0) { throw 'Missing ciphertext.' }
    $offset = 32 + $start + $marker.Length
    $original = $body[$offset]
    $body[$offset] = if ($original -eq 65) { 66 } else { 65 }
    Invoke-CertificateImport 66
    $body[$offset] = $original
    if (Get-ChildItem -LiteralPath $storage -Force) { throw 'Rejected transfer left files.' }
    Write-Output 'PASS busy, eight wrong pins, wrong key and damaged ciphertext refused'
    Invoke-CertificateImport 0
    $index = "$storage\$($pins[2])\current.json"
    $before = (Get-FileHash -LiteralPath $index).Hash
    Invoke-CertificateImport 66
    if ((Get-FileHash -LiteralPath $index).Hash -ne $before) { throw 'Replay changed the index.' }
    Write-Output 'PASS encrypted import and replay refusal'
    & $Fixture --bind-imported-fixture $ExpectedInstallationId $pins[2] $pins[5]
    if ($LASTEXITCODE) { throw 'Binding verification failed.' }
    foreach ($cycle in 1,2) {
        Start-Service RelaxKonOSServer
        $until = [datetime]::UtcNow.AddSeconds(40)
        do {
            try { Assert-ImportedListener; break }
            catch { if ([datetime]::UtcNow -ge $until) { throw }; Start-Sleep -Milliseconds 500 }
        } while ($true)
        if ($cycle -eq 1) { Stop-Service RelaxKonOSServer }
    }
    Stop-Service RelaxKonOSServer
    & $Fixture --remove-imported-fixture $ExpectedInstallationId $pins[2] $pins[5]
    if ($LASTEXITCODE) { throw 'Fixture removal failed.' }
    Invoke-CertificateImport 66
    if (Get-ChildItem -LiteralPath $storage -Force) { throw 'Replay recreated deleted material.' }
    Write-Output 'PASS transfer receipt blocked replay after deletion'
} finally {
    [Array]::Clear($body)
    Start-Service -Name $services
}
