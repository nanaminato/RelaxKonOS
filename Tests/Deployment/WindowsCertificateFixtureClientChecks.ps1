# Exercise the HTTPS fixture response handling without a network or a machine installation.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\WindowsCertificateFixtureClient.ps1"
$http = [pscustomobject]@{ Status = 201 }
$http | Add-Member ScriptMethod Send {
    param($Request)
    $response = [Net.Http.HttpResponseMessage]::new([Net.HttpStatusCode]$this.Status)
    $response.Content = [Net.Http.StringContent]::new('{"id":"created","revision":1}')
    return $response
}
foreach ($route in 'proxy/profiles','tunnels/profiles','tunnels') {
    $body = Invoke-CertificateFixtureRequest POST $route '{}' 201 -RawJson
    if ($body -cne '{"id":"created","revision":1}') { throw "Missing record at $route" }
}
$created = Invoke-CertificateFixtureRequest POST 'proxy-server/subscriptions' @{} 201
if ($created.id -cne 'created') { throw 'Missing parsed subscription.' }
foreach ($route in 'browser/bookmarks','browser/history','tunnels/extra') {
    if ($null -ne (Invoke-CertificateFixtureRequest POST $route '{}' 201 -RawJson)) { throw 'Unexpected response output.' }
}
$http.Status = 204
if ($null -ne (Invoke-CertificateFixtureRequest PUT 'tunnels/profiles' '{}' 204 -RawJson)) { throw 'Unexpected empty response output.' }
$refused = $false
try { $null = Invoke-CertificateFixtureRequest POST 'proxy/profiles' '{}' 201 -RawJson }
catch { $refused = $_.Exception.Message -ceq 'Unexpected status at proxy/profiles NoContent' }
if (!$refused) { throw 'Wrong status accepted.' }
Write-Output 'PASS HTTPS fixture record creation bodies, private response suppression and status checks'
