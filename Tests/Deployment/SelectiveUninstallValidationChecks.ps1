# PowerShell 7. Execute only the request parser and the bootstrap selection statements.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$protocolVersion = 1
$requestParser = Join-Path $repository 'deployment/launcher/src/windows/request.inc.ps1'

function Stop-Launcher([string]$Code, [string]$Message) {
    throw "$Code $Message"
}

$bootstrap = [IO.File]::ReadAllText((Join-Path $repository 'deployment/bootstrap/Uninstall-RelaxKonOS.ps1'))
$start = $bootstrap.IndexOf('$selectedComponents = @($RemoveComponents -split', [StringComparison]::Ordinal)
$end = $bootstrap.IndexOf('if ($RemoveData -and -not $ConfirmRemoveData)', [StringComparison]::Ordinal)
if ($start -lt 0 -or $end -le $start) { throw 'Review bootstrap selection boundaries.' }
$selectionParser = [scriptblock]::Create($bootstrap.Substring($start, $end - $start))
$commands = $selectionParser.Ast.FindAll({param($node) $node -is [Management.Automation.Language.CommandAst]}, $true)
foreach ($command in $commands) {
    if ($command.GetCommandName() -notin @('Where-Object','Select-Object')) { throw 'Unexpected bootstrap dependency.' }
}

$guardStart = $bootstrap.IndexOf('# Explicit SMB maintenance', $end, [StringComparison]::Ordinal)
$guardEnd = $bootstrap.IndexOf('function Assert-PurgePaths', $guardStart, [StringComparison]::Ordinal)
if ($guardStart -le $end -or $guardEnd -le $guardStart) { throw 'Review preflight boundaries.' }
$preflight = [scriptblock]::Create($bootstrap.Substring($guardStart, $guardEnd - $guardStart))
$InstallRoot = 'program'
$DataRoot = 'data'
function Assert-SharedFoldersDetached([string[]]$Roots) {
    if (!$inspectShares -or ($Roots -join ',') -cne 'program,data') { throw 'Wrong SMB maintenance scope.' }
    $script:checkedFolders = $true
}
$ConfirmRemoveData = $true

function Test-Selection([string]$Mode, [string]$Retention, [string]$Selection, [bool]$Allowed,
                        [bool]$Confirmed = $true, [string]$Kind = 'uninstall', $Guardian = $null, [bool]$WithId = $true) {
    $options = @{ source = 'officialStable'; network = 'loopback'; mode = $Mode; retention = $Retention; confirmed = $Confirmed }
    if ($null -ne $Guardian) { $options.guardianEnabled = $Guardian }
    if ($WithId) { $options.expectedInstallationId = 'rki-' + [guid]::NewGuid().ToString('N') }
    if ($Selection) { $options.removeComponents = $Selection }
    $request = @{ schemaVersion = 1; operationId = [guid]::NewGuid().ToString(); kind = $Kind; options = $options }
    $script:record = @{}
    try {
        Parse-Request
        if (-not $Allowed) { throw "Accepted invalid selection $Mode $Retention $Selection $Kind" }
        if ($script:optionsGuardianEnabled -ne $Guardian) { throw 'Parser changed Guardian selection.' }
        if ($script:optionsRemoveComponents -cne $Selection -or $script:optionsMode -cne $Mode -or
            $script:optionsRetention -cne $Retention) { throw 'Parser changed selection or target.' }
    } catch {
        if ($Allowed -or $_.Exception.Message -notlike 'server-deployment.invalid_request *') { throw }
    }
}

$components = @('smb','nginx','frp','mihomo')
foreach ($mask in 0..15) {
    $items = @(foreach ($i in 0..3) { if ($mask -band (1 -shl $i)) { $components[$i] } })
    $canonical = $items -join ','
    [array]::Reverse($items)
    foreach ($retention in 'retain','delete') {
        $RemoveData = $retention -eq 'delete'
        $allowed = $true
        foreach ($mode in 'windowsSystem','windowsUser') {
            # Initialize script-scoped options for each standalone request.
            . $requestParser
            Test-Selection $mode $retention ($items -join ',') $allowed
        }
        $RemoveComponents = $items -join ','
        try {
            . $selectionParser
            $expected = $canonical
            if ($RemoveComponents -cne $expected) { throw "Unexpected selection for mask $mask and $retention" }
            foreach ($Mode in 'windowsSystem','windowsUser') {
                $inspectShares = $Mode -eq 'windowsSystem' -and ($mask -band 1)
                $script:checkedFolders = $false
                $removalRoots = @('program')
                . $preflight
                if ($script:checkedFolders -ne $inspectShares -or
                    ($inspectShares -and ($removalRoots -join ',') -cne 'program,data')) {
                    throw 'SMB maintenance must check both roots, including retain mode.'
                }
            }
        } catch {
            if ($allowed -or $_.Exception.Message -notlike 'Invalid component selection*') { throw }
        }
    }
}
foreach ($bad in 'frp,frp','docker','nginx,') {
    . $requestParser
    Test-Selection windowsSystem retain $bad $false
}
. $requestParser
Test-Selection windowsSystem retain frp $false $false
. $requestParser
Test-Selection windowsSystem retain frp $false $true probe
Write-Output 'PASS: 64 Windows launcher selections, 32 bootstrap normalizations, 64 SMB preflight decisions and 5 malformed requests.'

foreach ($retention in 'retain','delete') {
    . $requestParser
    Test-Selection windowsSystem $retention '' $true -Guardian $true
    . $requestParser
    Test-Selection windowsSystem $retention '' $false -Guardian $false
    . $requestParser
    Test-Selection windowsSystem $retention 'frp' $false -Guardian $true
    . $requestParser
    Test-Selection windowsSystem $retention '' $false -Guardian $true -WithId $false
    . $requestParser
    Test-Selection windowsSystem $retention '' $false -Guardian $true -Confirmed $false
}
Write-Output 'PASS Windows Guardian selection requires explicit retention, identity, confirmation and no third-party cleanup.'
