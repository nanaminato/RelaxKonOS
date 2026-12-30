# Dot-source in isolated HTTPS acceptance scripts. The caller owns and disposes $http.
if (!('CertificateFixtureClient' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Net.Http;
using System.Security.Cryptography;
public static class CertificateFixtureClient {
    public static void CheckLeaf(int port, string serverName, string fingerprint) {
        using var client = new System.Net.Sockets.TcpClient { ReceiveTimeout = 5000, SendTimeout = 5000 };
        client.Connect(System.Net.IPAddress.Loopback, port);
        using var tls = new System.Net.Security.SslStream(client.GetStream(), false, (_, cert, chain, errors) =>
            cert != null && cert.GetCertHashString(HashAlgorithmName.SHA256) == fingerprint);
        tls.AuthenticateAsClient(serverName);
    }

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
                                          [string]$OperationKey, [string]$ExpectedProblem, [switch]$RawJson) {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method), $Route)
    $response = $null
    try {
        if ($null -ne $Body) {
            $payload = if ($RawJson) { [string]$Body } else { ConvertTo-Json $Body -Depth 8 -Compress }
            $request.Content = [Net.Http.StringContent]::new($payload, [Text.Encoding]::UTF8, 'application/json')
        }
        if ($OperationKey) { $request.Headers.Add('Idempotency-Key', $OperationKey) }
        $response = $http.Send($request)
        if ([int]$response.StatusCode -ne $Expected) {
            if ($Route -clike 'proxy-subscriptions/*') { throw 'Unexpected anonymous subscription response.' }
            throw "Unexpected status at $Route $($response.StatusCode)"
        }
        if ($ExpectedProblem) {
            $problem = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
            if ($problem.problemCode -cne $ExpectedProblem) { throw "Unexpected problem at $Route" }
        }
        if (($Route -clike '*/uninstall/*' -or $Route -clike 'browser/history/removal/*' -or $Route -clike 'git/builds/*/removal/*') -and $Expected -in 200,204 -and
            (!$response.Headers.CacheControl.NoStore -or 'no-referrer' -notin $response.Headers.GetValues('Referrer-Policy'))) {
            throw 'Missing private response headers.'
        }
        if ($Expected -in 200,202 -or ($Expected -eq 201 -and $Route -cin @(
                'proxy-server/subscriptions', 'proxy/profiles', 'tunnels/profiles', 'tunnels'))) {
            $json = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if ($RawJson) { return $json }
            return $json | ConvertFrom-Json
        }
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

function Wait-CertificateFixtureOperation([guid]$CertificateId, [guid]$Id, [string]$Problem = '') {
    for ($i=0; $i -lt 40; $i++) {
        $receipt = Invoke-CertificateFixtureRequest GET "certificates/operations/$id"
        if ($receipt.state -notin 'queued','running') { break }
        Start-Sleep -Milliseconds 250
    }
    $expected = if ($Problem) { 'failed' } else { 'succeeded' }
    if ($receipt.state -ne $expected -or [string]$receipt.problemCode -cne $Problem -or $receipt.certificateId -ne $CertificateId) { throw 'Certificate operation failed.' }
}
