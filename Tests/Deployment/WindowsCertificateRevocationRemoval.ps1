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

. "$PSScriptRoot\WindowsCertificateFixtureClient.ps1"
$http = [CertificateFixtureClient]::Open("$($record.listenUrl)/api/v1.0/", $BootstrapFingerprint)
try {
    $refreshToken = Connect-CertificateFixture $Credential
    try {
        $route = "certificates/$CertificateId"
        $cert = Invoke-CertificateFixtureRequest GET $route
        if ($cert.id -ne $CertificateId -or $cert.kind -ne 'imported' -or $cert.status -ne 'revoked' -or
            $cert.primaryDomain -cne 'baseline.mb05.test' -or $cert.fingerprintSha256.Replace(':','') -cne $LeafFingerprint) {
            throw 'The selected leaf is not the revoked fixture.'
        }
        if ((Invoke-CertificateFixtureRequest GET "$route/deployments/kestrel").registered) { throw 'Still bound.' }
        $review = $cert.deletionReview
        if ($review.revision -cnotmatch '^[A-F0-9]{64}$' -or $review.versionCount -ne 1 -or
            $review.registered -or $review.isDefault) { throw 'The removal scope changed.' }
        $grant = Invoke-CertificateFixtureRequest POST 'privileged/elevation' @{capability='CertificateDelete'
            target="$route/delete/$($review.revision)"; password=$Credential.GetNetworkCredential().Password}
        if (!$grant.elevated) { throw 'Missing operation elevation.' }
        $started = Invoke-CertificateFixtureRequest DELETE $route @{confirmed=$true; expectedRevision=$review.revision} 202 ([guid]::NewGuid().ToString("D"))
        $id = [guid]::Parse($started.operationId)
        Wait-CertificateFixtureOperation $CertificateId $id
        Invoke-CertificateFixtureRequest GET $route $null 404
        Write-Output "PASS removed only the revoked imported certificate $CertificateId with receipt $id"
    } finally {
        Invoke-CertificateFixtureRequest POST 'auth/logout' @{refreshToken=$refreshToken} 204
    }
} finally { $http.Dispose() }
