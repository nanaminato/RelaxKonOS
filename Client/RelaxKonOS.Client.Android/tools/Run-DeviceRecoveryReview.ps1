# Requires the isolated process-review APKs and the matching Debug server tests.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('guardian','subscription','deployment')][string]$Kind,
    [Parameter(Mandatory)][string]$Device,
    [Parameter(Mandatory)][ipaddress]$ServerAddress,
    [string]$AdbPath = 'adb'
)

$ErrorActionPreference = 'Stop'
function Invoke-DeviceAdb {
    param([string[]]$AdbArguments)
    $output = @(& $AdbPath -s $Device @AdbArguments 2>&1)
    if ($LASTEXITCODE) { throw 'ADB command failed.' }
    ($output -join [Environment]::NewLine).Trim()
}
if ($Kind -eq 'deployment') { $startup = [Console]::ReadLine() }
if ((Invoke-DeviceAdb @('shell','am','get-current-user')) -ne '0') {
    throw 'Select the test device owner profile.'
}
function Invoke-RecoveryPicker([string]$ready, [string]$test) {
    if ($ready -cnotmatch '^READY ([a-f0-9-]{36}) ([0-9]+) ([0-9]+) ([0-9a-f]{32})$') {
        throw 'Unexpected recovery fixture startup.'
    }
    $id, $source, $target, $review = $Matches[1], $Matches[2], $Matches[3], $Matches[4]
    $case = "app.relaxkonos.mobile.testing.DescriptorPickerReviewTest#$test"
    $route = @($id, $source, $target, $review, $ServerAddress.ToString()) -join ','
    & "$PSScriptRoot/Run-Instrumentation.ps1" -Device $Device -AdbPath $AdbPath -Classes $case -ExpectedTests 1 -IsolatedReview -RecoveryReview $route
}

# The Docker fixture runs on the Linux host. Its caller passes only the
# READY line through stdin, then returns DONE to that host after JUnit passes.
if ($Kind -eq 'deployment') {
    Invoke-RecoveryPicker $startup 'localDocumentRoundTripRequiresConfirmation'
    Write-Output 'DONE'
    return
}

$binary = Resolve-Path (Join-Path $PSScriptRoot '../../../Tests/Server/RelaxKonOS.Server.Tests/bin/Debug/net10.0/RelaxKonOS.Server.Tests.dll')
$fixture = [Diagnostics.Process]::new()
$fixture.StartInfo = [Diagnostics.ProcessStartInfo]::new('dotnet')
$fixture.StartInfo.UseShellExecute = $false
$fixture.StartInfo.CreateNoWindow = $true
$fixture.StartInfo.RedirectStandardInput = $true
$fixture.StartInfo.RedirectStandardOutput = $true
$fixture.StartInfo.ArgumentList.Add($binary.Path)
$Kind = $Kind.ToLowerInvariant()
if ($Kind -eq 'guardian') {
    $agent = Resolve-Path (Join-Path $PSScriptRoot '../../../RelaxKonOS.Guardian.Agent/bin/Debug/net10.0/RelaxKonOS.Guardian.Agent.exe')
    $fixture.StartInfo.ArgumentList.Add('--guardian-recovery-review')
    $fixture.StartInfo.ArgumentList.Add($agent.Path)
    $test = 'guardianRequiresSelectionAndStoppedReadback'
} else {
    $fixture.StartInfo.ArgumentList.Add('--subscription-device-review')
    $test = 'proxyRequiresFreshSourceBeforeRestore'
}
$wifi = Invoke-DeviceAdb @('shell','ip','-4','-o','addr','show','wlan0')
$addresses = [regex]::Matches($wifi, ' inet ([0-9.]+)/')
if ($addresses.Count -ne 1) { throw 'Expected one Wi-Fi IPv4 address.' }
$fixture.StartInfo.ArgumentList.Add($ServerAddress.ToString())
$fixture.StartInfo.ArgumentList.Add($addresses[0].Groups[1].Value)
$started = $false
try {
    $started = $fixture.Start()
    if (!$started) { throw 'Could not start the recovery fixture.' }
    $ready = $fixture.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(30)).GetAwaiter().GetResult()
    Invoke-RecoveryPicker $ready $test
    $fixture.StandardInput.WriteLine('DONE')
    if (!$fixture.WaitForExit(20000) -or $fixture.ExitCode -ne 0) { throw 'Server verification failed.' }
    $result = $fixture.StandardOutput.ReadToEnd().Trim()
    if ($result -cnotmatch "^PASS device $Kind recovery ") { throw 'Missing recovery result.' }
    Write-Host $result
} finally {
    if ($started -and !$fixture.HasExited) {
        $fixture.StandardInput.Close()
        if (!$fixture.WaitForExit(10000)) { $fixture.Kill() }
    }
    $fixture.Dispose()
}
