# Requires the isolated process-review APKs and the matching Debug server tests.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('guardian','subscription','deployment')][string]$Kind,
    [Parameter(Mandatory)][string]$Device,
    [Parameter(Mandatory)][ipaddress]$ServerAddress,
    [ValidatePattern('^sha256:[0-9a-f]{64}$')][string]$DeploymentImageId,
    [ValidateSet('system','user')][string]$DeploymentMode,
    [switch]$Emulator,
    [string]$AdbPath = 'adb'
)

$ErrorActionPreference = 'Stop'
function Invoke-DeviceAdb {
    param([string[]]$AdbArguments)
    $output = @(& $AdbPath -s $Device @AdbArguments 2>&1)
    if ($LASTEXITCODE) { throw 'ADB command failed.' }
    ($output -join [Environment]::NewLine).Trim()
}
if ($DeploymentImageId -and $Kind -ne 'deployment') { throw 'An image is only valid for deployment review.' }
if ([bool]$DeploymentImageId -ne [bool]$DeploymentMode) {
    throw 'Local deployment review requires both the image and mode. Remote review takes neither.'
}
$remoteDeployment = $Kind -eq 'deployment' -and !$DeploymentImageId
if ($Emulator -and ($remoteDeployment -or $Device -notmatch '^emulator-[0-9]+$' -or
    $ServerAddress.ToString() -ne '10.0.2.2' -or (Invoke-DeviceAdb @('shell','getprop','ro.kernel.qemu')) -ne '1')) {
    throw 'Emulator review requires a local fixture, a running Android emulator and 10.0.2.2.'
}
if ($Emulator) {
    # AVD boot completion does not guarantee the virtual network is ready.
    $ready = $false
    foreach ($attempt in 1..15) {
        $routeInfo = & $AdbPath -s $Device shell ip route get 10.0.2.2 2>&1
        if (!$LASTEXITCODE -and $routeInfo -match '^10\.0\.2\.2 .*dev ') { $ready = $true; break }
        Start-Sleep -Seconds 1
    }
    if (!$ready) { throw 'Emulator cannot route to the test host. Check the virtual network before starting recovery.' }
}
if ($remoteDeployment) { $startup = [Console]::ReadLine() }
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

# For an external Docker host the caller passes only the
# READY line through stdin, then returns DONE to that host after JUnit passes.
if ($remoteDeployment) {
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
    if ($Emulator) { $fixture.StartInfo.ArgumentList.Add('--emulator-picker') }
    $test = 'guardianRequiresSelectionAndStoppedReadback'
} elseif ($Kind -eq 'deployment') {
    if ($Emulator) { $fixture.StartInfo.ArgumentList.Add('--deployment-emulator-review') }
    else { $fixture.StartInfo.ArgumentList.Add('--deployment-device-review') }
    $fixture.StartInfo.ArgumentList.Add($DeploymentMode.ToLowerInvariant())
    $fixture.StartInfo.ArgumentList.Add($DeploymentImageId)
    $test = 'localDocumentRoundTripRequiresConfirmation'
} else {
    if ($Emulator) { $fixture.StartInfo.ArgumentList.Add('--subscription-picker-review') }
    else { $fixture.StartInfo.ArgumentList.Add('--subscription-device-review') }
    $test = 'proxyRequiresFreshSourceBeforeRestore'
}
if (!$Emulator) {
    $wifi = Invoke-DeviceAdb @('shell','ip','-4','-o','addr','show','wlan0')
    $addresses = [regex]::Matches($wifi, ' inet ([0-9.]+)/')
    if ($addresses.Count -ne 1) { throw 'Expected one Wi-Fi IPv4 address.' }
    $fixture.StartInfo.ArgumentList.Add($ServerAddress.ToString())
    $fixture.StartInfo.ArgumentList.Add($addresses[0].Groups[1].Value)
}
$started = $false
try {
    $started = $fixture.Start()
    if (!$started) { throw 'Could not start the recovery fixture.' }
    # Docker readiness and Data Protection diagnostics precede the one-use READY line.
    # Keep startup output private and allow the host to clean up its own workload.
    $budget = if ($DeploymentImageId) { 180 } else { 30 }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $remaining = [TimeSpan]::FromSeconds($budget) - $timer.Elapsed
        if ($remaining.TotalSeconds -le 0) { throw 'Recovery fixture readiness timed out.' }
        $ready = $fixture.StandardOutput.ReadLineAsync().WaitAsync($remaining).GetAwaiter().GetResult()
        if ($null -eq $ready) { throw 'Recovery fixture exited before readiness.' }
    } while (!$ready.StartsWith('READY ', [StringComparison]::Ordinal))
    Invoke-RecoveryPicker $ready $test
    $fixture.StandardInput.WriteLine('DONE')
    $tail = $fixture.StandardOutput.ReadToEndAsync()
    $wait = if ($DeploymentImageId) { 180000 } else { 20000 }
    if (!$fixture.WaitForExit($wait) -or $fixture.ExitCode -ne 0) { throw 'Server verification failed.' }
    $results = $tail.GetAwaiter().GetResult() -split '\r?\n'
    if (!($results -cmatch "^PASS device $Kind recovery(,| )")) { throw 'Missing recovery result.' }
    $results | Where-Object { $_ -cmatch '^PASS ' } | ForEach-Object { Write-Host $_ }
} finally {
    if ($started -and !$fixture.HasExited) {
        $fixture.StandardInput.Close()
        if ($DeploymentImageId) { $fixture.WaitForExit() }
        elseif (!$fixture.WaitForExit(10000)) { $fixture.Kill() }
    }
    $fixture.Dispose()
}
