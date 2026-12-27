#requires -Version 7.4
#requires -RunAsAdministrator
# Only the single revoked leaf from WindowsCertificateRevocation.ps1 is eligible.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string] $ExpectedInstallationId,
    [Parameter(Mandatory)][guid] $CertificateId,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-F]{64}$')][string] $LeafFingerprint,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-F]{64}$')][string] $BootstrapFingerprint,
    [Parameter(Mandatory)][pscredential] $Credential,
    [switch] $ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$record = Get-Content -LiteralPath "$data\install-state.json" -Raw | ConvertFrom-Json
if (!$ConfirmMachineChanges -or !$record.installed -or $record.mode -cne 'windowsSystem' -or
    $record.installationId -cne $ExpectedInstallationId -or $record.guardianEnabled -ne $false -or
    $record.dataRoot -ne $data -or $record.listenUrl -cnotmatch '^https://127\.0\.0\.1:[0-9]+$' -or
    $LeafFingerprint -ceq $BootstrapFingerprint) { throw 'Unexpected installation.' }

if (!('CertificateFixtureClient' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Net.Http;
using System.Security.Cryptography;
public static class CertificateFixtureClient {
    public static HttpClient Open(string url, string fingerprint) {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        handler.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
            cert != null && cert.GetCertHashString(HashAlgorithmName.SHA256) == fingerprint;
        return new HttpClient(handler) { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(30) };
    }
}
'@
}
$http = [CertificateFixtureClient]::Open("$($record.listenUrl)/api/v1.0/", $BootstrapFingerprint)
function Invoke-CertificateFixtureRequest([string]$Method, [string]$Route, $Body = $null, [int]$Expected = 200) {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method), $Route)
    $response = $null
    try {
        if ($null -ne $Body) {
            $request.Content = [Net.Http.StringContent]::new((ConvertTo-Json $Body -Compress), [Text.Encoding]::UTF8, 'application/json')
        }
        if ($Method -eq 'DELETE') { $request.Headers.Add('Idempotency-Key', [guid]::NewGuid().ToString('D')) }
        $response = $http.Send($request)
        if ([int]$response.StatusCode -ne $Expected) { throw "Unexpected status at $Route $($response.StatusCode)" }
        if ($Expected -in 200,202) { return $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json }
    } finally {
        if ($response) { $response.Dispose() }
        $request.Dispose()
    }
}
try {
    $login = Invoke-CertificateFixtureRequest POST 'auth/login' @{identifier=$Credential.UserName
        password=$Credential.GetNetworkCredential().Password; clientPlatform='windows'
        deviceName='Revoked test certificate cleanup'; clientVersion='1.0.0'}
    if (!$login.tokens.accessToken -or $login.assignedRole -ne 'controller') { throw 'Missing controller.' }
    $http.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $login.tokens.accessToken)
    try {
        $route = "certificates/$CertificateId"
        $cert = Invoke-CertificateFixtureRequest GET $route
        if ($cert.id -ne $CertificateId -or $cert.kind -ne 'imported' -or $cert.status -ne 'revoked' -or
            $cert.primaryDomain -cne 'baseline.mb05.test' -or $cert.fingerprintSha256.Replace(':','') -cne $LeafFingerprint) {
            throw 'The selected leaf is not the revoked fixture.'
        }
        if ((Invoke-CertificateFixtureRequest GET "$route/deployments/kestrel").registered) { throw 'Still bound.' }
        $grant = Invoke-CertificateFixtureRequest POST 'privileged/elevation' @{capability='CertificateDelete'
            target="$route/delete"; password=$Credential.GetNetworkCredential().Password}
        if (!$grant.elevated) { throw 'Missing operation elevation.' }
        $started = Invoke-CertificateFixtureRequest DELETE $route @{confirmed=$true} 202
        $id = [guid]::Parse($started.operationId)
        for ($i=0; $i -lt 40; $i++) {
            $receipt = Invoke-CertificateFixtureRequest GET "certificates/operations/$id"
            if ($receipt.state -notin 'queued','running') { break }
            Start-Sleep -Milliseconds 250
        }
        if ($receipt.state -ne 'succeeded' -or $receipt.certificateId -ne $CertificateId) { throw 'Deletion failed.' }
        Invoke-CertificateFixtureRequest GET $route $null 404
        Write-Output "PASS removed only the revoked imported certificate $CertificateId with receipt $id"
    } finally {
        Invoke-CertificateFixtureRequest POST 'auth/logout' @{refreshToken=$login.tokens.refreshToken} 204
    }
} finally { $http.Dispose() }
