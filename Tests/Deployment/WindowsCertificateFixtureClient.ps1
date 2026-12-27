# Dot-source in isolated HTTPS acceptance scripts. The caller owns and disposes $http.
if (!('CertificateFixtureClient' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Net.Http;
using System.Security.Cryptography;
public static class CertificateFixtureClient {
    public static HttpClient Open(string url, string fingerprint, string fallback = null) {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        handler.ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
            cert != null && cert.GetCertHashString(HashAlgorithmName.SHA256) is string hash &&
            (hash == fingerprint || hash == fallback);
        return new HttpClient(handler) { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(30) };
    }
}
'@
}
function Invoke-CertificateFixtureRequest([string]$Method, [string]$Route, $Body = $null, [int]$Expected = 200,
                                          [string]$OperationKey) {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method), $Route)
    $response = $null
    try {
        if ($null -ne $Body) {
            $request.Content = [Net.Http.StringContent]::new((ConvertTo-Json $Body -Compress), [Text.Encoding]::UTF8, 'application/json')
        }
        if ($OperationKey) { $request.Headers.Add('Idempotency-Key', $OperationKey) }
        $response = $http.Send($request)
        if ([int]$response.StatusCode -ne $Expected) { throw "Unexpected status at $Route $($response.StatusCode)" }
        if ($Expected -in 200,202) { return $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json }
    } finally {
        if ($response) { $response.Dispose() }
        $request.Dispose()
    }
}

function Connect-CertificateFixture([pscredential]$Credential) {
    $login = Invoke-CertificateFixtureRequest POST 'auth/login' @{identifier=$Credential.UserName
        password=$Credential.GetNetworkCredential().Password; clientPlatform='windows'
        deviceName='Disposable certificate acceptance'; clientVersion='1.0.0'}
    if (!$login.tokens.accessToken -or $login.assignedRole -ne 'controller') { throw 'Missing controller.' }
    $http.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $login.tokens.accessToken)
    return $login.tokens.refreshToken
}

function Wait-CertificateFixtureOperation([guid]$CertificateId, [guid]$Id) {
    for ($i=0; $i -lt 40; $i++) {
        $receipt = Invoke-CertificateFixtureRequest GET "certificates/operations/$id"
        if ($receipt.state -notin 'queued','running') { break }
        Start-Sleep -Milliseconds 250
    }
    if ($receipt.state -ne 'succeeded' -or $receipt.certificateId -ne $CertificateId) { throw 'Certificate operation failed.' }
}
