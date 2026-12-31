# Pure orchestration fixtures. Never execute the bootstrap or an installed service.
$ErrorActionPreference = 'Stop'
# PS 5.1 exports Get-FileHash as a function when ConvertTo-Json first loads this module.
Import-Module Microsoft.PowerShell.Utility
$tokens = $errors = $null
$bootstrap = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot '../../deployment/bootstrap/Install-RelaxKonOS.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Invalid bootstrap syntax.' }
foreach ($name in @('Get-ActivationRecovery','Restore-PreviousActivation','Switch-InstalledVersion','Get-StateValue','Get-ListenUrl')) {
    $definition = $bootstrap.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $node.Name -eq $name }, $false)
    . ([scriptblock]::Create($definition.Extent.Text))
}
$script:checks = 0
function Check([bool] $Ok, [string] $Why) {
    if (-not $Ok) { throw $Why }
    $script:checks++
}
function Expect-Failure([scriptblock] $Operation, [string] $Pattern) {
    $errorMessage = ''
    try { & $Operation } catch { $errorMessage = $_.Exception.Message }
    Check ($errorMessage -like $Pattern) "Incorrect activation result for $Pattern ($errorMessage)"
}

$DataRoot = 'C:\fixture'
$fixturePfx = Join-Path $DataRoot 'server\certificates\bootstrap.pfx'
function Get-VersionRoot([string]$Version) { "C:\fixture\versions\$Version" }
function Get-Content {
    [CmdletBinding()] param([string] $LiteralPath, [switch] $Raw, [string] $Encoding)
    if ($LiteralPath -ne 'C:\fixture\versions\old\server\appsettings.host.json') { throw 'Unexpected file.' }
    @{ Kestrel = @{ Certificates = @{ Default = @{ Path = $fixturePfx; Password = 'fixture' } } } } | ConvertTo-Json -Depth 6
}
function Test-UsablePfxCertificate([string]$Path,[string]$Password) {
    return $Path -eq $fixturePfx -and $Password -eq 'fixture'
}
function Get-FileHash {
    [CmdletBinding()] param([string]$LiteralPath,[string]$Algorithm)
    if ($LiteralPath -ne $fixturePfx -or $Algorithm -ne 'SHA256') { throw 'Unexpected digest request.' }
    @{ Hash = $script:digest }
}
$trace = [Collections.Generic.List[string]]::new()
function Get-InstallStatePath { 'fixture' }
function Open-ActivationRecord([string] $Digest) {
    if ($fault -eq 'record-changed' -or $Digest -cne ('A' * 64)) { throw 'Changed record.' }
    $script:held = [IO.MemoryStream]::new()
    return $script:held
}
function Write-InstallationFile($Path,$State,$Mode,$PriorDigest) {
    Check ($State.version -ceq 'new' -and $State.previousVersion -ceq 'old' -and
        $State.listenUrl -ceq $newUrl -and $PriorDigest -ceq ('A' * 64)) 'Incorrect pending record.'
    $trace.Add('commit')
    if ($fault -in 'locked','record-changed') { throw 'Unable to publish.' }
}
function Set-PersonalStartup($State) {
    $trace.Add('startup')
    if ($fault -eq 'registry') { throw 'Cannot register startup.' }
}
function Stop-RelaxKonOSServices { $trace.Add('stop') }
function Set-CurrentVersion([string] $Version) {
    $trace.Add("link-$Version")
    if ($fault -eq "link-$Version") { throw 'Junction failure.' }
}
function Invoke-ServicesInstaller([string] $Version,[string] $ListenUrl) {
    $trace.Add("install-$Version")
    if ($fault -eq "install-$Version") { throw 'Activation failure.' }
    if ($Version -eq 'old') {
        Check ($script:held.CanRead) 'Recovery did not hold the previous record.'
        Check ($ListenUrl -eq $original.listenUrl -and $ServerPort -eq 5000) 'Old listener not restored.'
        Check ($GuardianSelected -eq $original.guardianEnabled -and $AutoStartSelected -eq $original.autoStart) 'Wrong service selection.'
        Check ($FileAccess -eq 'whitelist' -and $FileRootsFile -eq 'prior.json') 'Wrong recovered access policy.'
        Check (-not $AddFirewallRule) 'Recovery should not add a new firewall rule.'
        if ($original.certificateMode -eq 'none') {
            Check ($CertificateMode -eq 'none' -and -not $CertificatePath -and -not $CertificatePassword) 'Candidate TLS leaked into rollback.'
        } else {
            Check ($CertificateMode -eq 'custom' -and $CertificatePath -eq $fixturePfx -and $CertificatePassword -eq 'fixture') 'Did not reuse the prior TLS identity.'
        }
    } elseif ($fault -eq 'new-pfx') { $script:digest = 'changed' }
}
function Test-LoopbackHealth([string] $ListenUrl,[string] $Version) {
    $trace.Add("probe-$Version")
    if ($Version -eq 'old') {
        Check ($ListenUrl -eq $original.listenUrl) 'Probed the new endpoint during recovery.'
        return $fault -ne 'unhealthy-old'
    }
    return $fault -in 'none','locked','record-changed','registry'
}

$GuardianSelected = $true; $AutoStartSelected = $false; $ServerPort = 6200
$FileAccess = 'full'; $FileRootsFile = $null; $AddFirewallRule = $true
$CertificateMode = 'self-signed'; $CertificatePath = 'candidate'; $CertificatePassword = 'candidate'
$newUrl = 'https://0.0.0.0:6200'
foreach ($tls in @('none', 'self-signed')) {
    $script:digest = 'original'
    $original = [pscustomobject]@{
        version = 'old'; listenUrl = (Get-ListenUrl local $tls 5000); fileAccess = 'whitelist'
        guardianEnabled = $false; autoStart = $true; certificateMode = $tls; networkProfile = 'local'
    }
    Expect-Failure { Get-ActivationRecovery $original '' } '*Cannot verify*'
    $recovery = Get-ActivationRecovery $original 'prior.json'
    $recovery.RecordDigest = 'A' * 64
    foreach ($fault in @('none','locked','record-changed','registry','link-new','install-new','unhealthy-new','unhealthy-old','install-old','link-old','new-pfx')) {
        $trace.Clear()
        if ($fault -eq 'none') {
            Switch-InstalledVersion new $newUrl $recovery
            Check (($trace -join ',') -eq 'stop,link-new,install-new,probe-new,commit,startup') 'Healthy activation was retried.'
            continue
        }
        if ($fault -in 'registry','record-changed') {
            $reason = if ($fault -eq 'registry') { '*Cannot register startup*' } else { '*Cannot verify previous installation record*' }
            Expect-Failure { Switch-InstalledVersion new $newUrl $recovery } $reason
            Check ($trace.Contains('commit') -and !$trace.Contains('link-old')) 'Unsafe recovery after an uncertain or committed write.'
            continue
        }
        if ($fault -in @('unhealthy-old','install-old','link-old') -or ($fault -eq 'new-pfx' -and $tls -ne 'none')) {
            Expect-Failure { Switch-InstalledVersion new $newUrl $recovery } '*Recovery of old was not verified*'
            if ($fault -eq 'new-pfx') { Check (-not $trace.Contains('install-old')) 'Modified PFX used for recovery.' }
        } else {
            Expect-Failure { Switch-InstalledVersion new $newUrl $recovery } '*Version old passed recovery checks*'
            Check (($trace -join ',').EndsWith('stop,link-old,install-old,probe-old')) 'Recovery skipped a stop or probe.'
        }
        if ($fault -eq 'locked') {
            Check ($trace.Contains('commit') -and !$trace.Contains('startup')) 'Publication fault did not block startup.'
        }
        Check (!$script:held.CanRead) 'Installation record handle leaked.'
        Check ($FileAccess -eq 'full' -and $GuardianSelected -and $ServerPort -eq 6200) 'Recovery state escaped its scope.'
    }
}
Write-Output "PASS: $script:checks Windows activation and recovery checks with simulated services."
