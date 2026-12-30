# Only execute selection parsing and receipt validation. No installation,
# credentials, Docker endpoint or administrator privileges are needed.
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path (Join-Path $PSScriptRoot '../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1')).Path
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw 'Invalid uninstall script.' }
$definition = $ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $node.Name -eq 'Assert-PlanReceipt'},$false)
. ([scriptblock]::Create($definition.Extent.Text))
$body = $ast.Extent.Text
$end = $body.IndexOf('$Language = Select-Language')
if ($end -lt 1) { throw 'Missing selection parser.' }
$select = [scriptblock]::Create($body.Substring(0,$end) + [Environment]::NewLine +
    '[pscustomobject]@{Targets=$businessTargets; Selection=$businessSelection}')
$index = 'a'*32
$ordered = @(('bkm-' + ('a'*64)), ('hst-' + ('b'*64)))
$ordered += @('sub','prf','tpf','tdf','bdf','cps','dpl','crt','inp','ngx') | ForEach-Object { "$_-$index-" + ('b'*64) }
$flags = [ordered]@{
    NginxRetentionAuthorization=$ordered[11]; InboundAuthorization=$ordered[10]; CertificateAuthorizations=$ordered[9]
    DeploymentAuthorization=$ordered[8]; ComposeAuthorizations=$ordered[7]
    BackupAuthorizations=$ordered[6]; TunnelAuthorizations=($ordered[4..5] -join ',')
    ProxyAuthorizations=($ordered[2..3] -join ','); HistoryAuthorization=$ordered[1]; BookmarkAuthorization=$ordered[0]
}
$combined = & $select @flags
if ($combined.Selection -cne ($ordered -join ',') -or $combined.Targets.Count -ne 12) { throw 'Changed business order.' }
Write-Output 'PASS Windows canonical selection across all business categories with caller order within each batch'
$code = "cps-$index-" + ('b'*64)
$target = "docker.compose-sources.$index"
$previous = "bdf-$index-" + ('c'*64)
$prior = "application-deployments.definition-backup.$index"
$selection = & $select -BackupAuthorizations $previous -ComposeAuthorizations $code
$businessTargets = $selection.Targets
if ($selection.Selection -cne "$previous,$code" -or ($businessTargets -join ',') -cne "$prior,$target") {
    throw 'Approval ordering changed.'
}
$profiles = 0..15 | ForEach-Object { 'prf-' + $_.ToString('x32') + '-' + ('b'*64) }
$gitPair = "gcr-$index-" + ('a'*64) + ",ghr-$index-" + ('b'*64)
foreach ($installMode in 'windowsUser','windowsSystem') {
    $git = & $select -Mode $installMode -GitAuthorizations $gitPair -ProxyAuthorizations $ordered[2] -HistoryAuthorization $ordered[1]
    if ($git.Selection -cne "$($ordered[1]),$gitPair,$($ordered[2])" -or
        ($git.Targets -join ',') -cne "browser.history,git.credentials.$index,git.history.$index,proxy.subscriptions.$index") {
        throw 'Unexpected Git approval order.'
    }
    foreach ($badGit in @(
        @{GitAuthorizations=$gitPair; RemoveData=$true},
        @{GitAuthorizations=$gitPair; ResumePlan="uplan-$index"},
        @{GitAuthorizations=$gitPair; ProxyAuthorizations=($profiles -join ',')},
        @{GitAuthorizations=($gitPair + ",ghr-$index-" + ('d'*64))},
        @{GitAuthorizations=$gitPair.ToUpperInvariant()},
        @{GitAuthorizations=$ordered[2]}
    )) {
        try { & $select -Mode $installMode @badGit | Out-Null; throw 'Invalid Git selection accepted.' }
        catch { if ($_.Exception.Message -notin @('Duplicate Git record.', 'Invalid Git approvals or uninstall mode.', 'Too many selected records.')) { throw } }
    }
}
Write-Output 'PASS Windows Git retain-only selection, order, invalid IDs, duplicate, retry and shared limit'
$proxyPair = $ordered[2..3] -join ','
$personalProxy = & $select -Mode windowsUser -BookmarkAuthorization $ordered[0] -ProxyAuthorizations $proxyPair -RemoveData
if ($personalProxy.Selection -cne "$($ordered[0]),$proxyPair" -or
    ($personalProxy.Targets -join ',') -cne "browser.bookmarks,proxy.subscriptions.$index,proxy.profiles.$index") {
    throw 'Wrong personal proxy order.'
}
foreach ($badProxy in @(
    @{ProxyAuthorizations="$proxyPair,$($ordered[2])"}, @{ProxyAuthorizations=$proxyPair; ResumePlan=('uplan-' + ('a'*32))},
    @{ProxyAuthorizations=($profiles -join ','); BackupAuthorizations=$previous}
)) {
    try { & $select -Mode windowsUser @badProxy | Out-Null; throw 'Invalid personal proxy selection accepted.' }
    catch { if ($_.Exception.Message -notin @('Duplicate proxy record.', 'Invalid proxy approvals or uninstall mode.', 'Too many selected records.')) { throw } }
}
Write-Output 'PASS Windows personal proxy order, duplicate, resume and combined limit'
$tunnelPair = $ordered[4..5] -join ','
$personalTunnel = & $select -Mode windowsUser -BackupAuthorizations $previous -TunnelAuthorizations $tunnelPair -ProxyAuthorizations $proxyPair
if ($personalTunnel.Selection -cne "$proxyPair,$tunnelPair,$previous" -or
    ($personalTunnel.Targets -join ',') -cne "proxy.subscriptions.$index,proxy.profiles.$index,tunnels.profiles.$index,tunnels.definitions.$index,$prior") {
    throw 'Wrong personal tunnel order.'
}
foreach ($badTunnel in @(
    @{TunnelAuthorizations="$tunnelPair,$($ordered[4])"}, @{TunnelAuthorizations=$tunnelPair; ResumePlan=('uplan-' + ('a'*32))},
    @{ProxyAuthorizations=($profiles -join ','); TunnelAuthorizations=$tunnelPair}
)) {
    try { & $select -Mode windowsUser @badTunnel | Out-Null; throw 'Invalid personal tunnel selection accepted.' }
    catch { if ($_.Exception.Message -notin @('Duplicate tunnel record.', 'Invalid tunnel approvals or uninstall mode.', 'Too many selected records.')) { throw } }
}
Write-Output 'PASS Windows personal tunnel order, duplicate, resume and combined limit'
$personalSources = & $select -Mode windowsUser -BackupAuthorizations $previous -ComposeAuthorizations $code
if ($personalSources.Selection -cne "$previous,$code" -or ($personalSources.Targets -join ',') -cne "$prior,$target") {
    throw 'Wrong personal backup and Compose order.'
}
foreach ($bad in @(
    @{Mode='windowsUser'; RemoveData=$true}, @{Mode='windowsUser'; ResumePlan=('uplan-' + ('d'*32))},
    @{Mode='windowsUser'; ComposeAuthorizations="$code,cps-$index-$('a'*64)"}, @{RemoveData=$true}, @{ResumePlan=('uplan-' + ('d'*32))},
    @{ComposeAuthorizations=$code.ToUpperInvariant()}, @{ComposeAuthorizations="$code,$code"},
    @{ComposeAuthorizations="$code,cps-$index-$('a'*64)"}, @{ComposeAuthorizations="$code,"}
    @{ComposeAuthorizations=$previous}, @{ProxyAuthorizations=($profiles -join ',')}
)) {
    if (!$bad.ComposeAuthorizations) { $bad.ComposeAuthorizations = $code }
    try { & $select @bad | Out-Null; throw 'Invalid selection accepted.' }
    catch { if ($_.Exception.Message -notin @('Invalid Compose source approval or uninstall mode.', 'Duplicate Compose project.', 'Too many selected records.')) { throw } }
}
$backups = 16..1 | ForEach-Object { 'bdf-' + $_.ToString('x32') + '-' + ('f'*64) }
$backupBatch = & $select -BackupAuthorizations ($backups -join ',')
if ($backupBatch.Selection -cne ($backups -join ',') -or $backupBatch.Targets.Count -ne 16 -or
    ($backupBatch.Targets -join ',') -cne (($backups | ForEach-Object { 'application-deployments.definition-backup.' + $_.Substring(4,32) }) -join ',')) {
    throw 'Wrong definition backup order.'
}
$personal = & $select -Mode windowsUser -BookmarkAuthorization $ordered[0] -HistoryAuthorization $ordered[1] -BackupAuthorizations ($backups -join ',')
if ($personal.Selection -cne ((@($ordered[0],$ordered[1]) + $backups) -join ',') -or
    ($personal.Targets -join ',') -cne ('browser.bookmarks,browser.history,' + ($backupBatch.Targets -join ','))) {
    throw 'Wrong Windows personal backup order.'
}
foreach ($bad in @(
    @{BackupAuthorizations="$previous,bdf-$index-$('a'*64)"}, @{BackupAuthorizations="$previous,"},
    @{BackupAuthorizations=$previous; RemoveData=$true}, @{BackupAuthorizations=$previous; Mode='windowsUser'; RemoveData=$true},
    @{BackupAuthorizations=$previous; Mode='windowsUser'; ResumePlan=('uplan-' + ('a'*32))},
    @{BackupAuthorizations="$previous,bdf-$index-$('a'*64)"; Mode='windowsUser'},
    @{BackupAuthorizations=($backups -join ','); ComposeAuthorizations=$code; Mode='windowsUser'},
    @{BackupAuthorizations=($backups -join ','); ComposeAuthorizations=$code}
)) {
    try { & $select @bad | Out-Null; throw 'Invalid backup selection accepted.' }
    catch { if ($_.Exception.Message -notin @('Duplicate definition backup.', 'Invalid definition backup approval or uninstall mode.', 'Too many selected records.')) { throw } }
}
Write-Output 'PASS Windows backup batch order, duplicate backup, scope and shared limit'
$projects = 1..16 | ForEach-Object { 'cps-' + $_.ToString('x32') + '-' + ('a'*64) }
$many = & $select -ComposeAuthorizations ($projects -join ',')
if ($many.Selection -cne ($projects -join ',') -or $many.Targets.Count -ne 16 -or
    ($many.Targets -join ',') -cne (($projects | ForEach-Object { 'docker.compose-sources.' + $_.Substring(4,32) }) -join ',')) {
    throw 'Wrong Compose project order.'
}
Write-Output 'PASS Windows Compose batch keeps caller order for sixteen distinct projects'
Write-Output 'PASS Windows Compose retain-only selection, system and personal modes, grammar, no retry, order and shared limit'
$plan = @{planId='plan'; revision='revision'}
$steps = @($prior,$target,'programs')
$receipt = @{planId='plan'; revision='revision'; planRevision='revision'; succeeded=$true; recoveryMaterialPreserved=$true; failed=@(); notExecuted=@()
    completed=@(
        @{stage='ProcessExplicitBusinessData';targetId=$prior;status='Completed'},
        @{stage='ProcessExplicitBusinessData';targetId=$target;status='Completed'},
        @{stage='RemovePrograms';targetId='platform.binaries';status='Completed'}
    )
}
Assert-PlanReceipt $receipt $plan $steps 3
$receipt.completed[1].targetId = $prior
try { Assert-PlanReceipt $receipt $plan $steps 3; throw 'Unrelated target accepted.' }
catch { if ($_.Exception.Message -ne 'Unexpected uninstall checkpoint.') { throw } }
Write-Output 'PASS Windows Compose stage 6 receipt matched and substituted target rejected'

$deployment = "dpl-$index-" + ('e'*64)
$expected = "application-deployments.instances.$index"
$selection = & $select -ComposeAuthorizations $code -DeploymentAuthorization $deployment
$businessTargets = $selection.Targets
if ($selection.Selection -cne "$code,$deployment" -or ($businessTargets -join ',') -cne "$target,$expected") {
    throw 'Unexpected retained deployment handoff order.'
}
$personal = & $select -Mode windowsUser -DeploymentAuthorization $deployment -ComposeAuthorizations $code -BackupAuthorizations $previous
if ($personal.Selection -cne "$previous,$code,$deployment" -or ($personal.Targets -join ',') -cne "$prior,$target,$expected") {
    throw 'Wrong Windows personal deployment order.'
}
foreach ($bad in @(
    @{Mode='windowsUser'; RemoveData=$true}, @{Mode='windowsUser'; ResumePlan=('uplan-' + ('a'*32))},
    @{Mode='windowsUser'; ComposeAuthorizations=($projects -join ',')},
    @{Mode='windowsUser'; DeploymentAuthorization="$deployment,$deployment"},
    @{RemoveData=$true}, @{ResumePlan=('uplan-' + ('a'*32))},
    @{DeploymentAuthorization=$deployment.ToUpperInvariant()}, @{DeploymentAuthorization="$deployment,$deployment"},
    @{DeploymentAuthorization=$code}, @{ProxyAuthorizations=($profiles -join ',')}
)) {
    if (!$bad.DeploymentAuthorization) { $bad.DeploymentAuthorization = $deployment }
    try { & $select @bad | Out-Null; throw 'Invalid deployment approval accepted.' }
    catch { if ($_.Exception.Message -notin @('Invalid retained deployment approval or uninstall mode.', 'Too many selected records.')) { throw } }
}
$receipt.completed[0].targetId = $target
$receipt.completed[1].targetId = $expected
$steps = @($target,$expected,'programs')
Assert-PlanReceipt $receipt $plan $steps 3
$receipt.completed[1].targetId = $prior
try { Assert-PlanReceipt $receipt $plan $steps 3; throw 'Substituted deployment accepted.' }
catch { if ($_.Exception.Message -ne 'Unexpected uninstall checkpoint.') { throw } }
Write-Output 'PASS Windows retained deployment personal and system selection, order, shared limit and exact stage six receipt'

$leaf = "crt-$index-" + ('d'*64)
$expected = "certificates.leaves.$index"
$leafIds = @(1..16 | ForEach-Object { $_.ToString('x32') })
$leaves = @($leafIds | ForEach-Object { "crt-$_-" + ('c'*64) })
$items = & $select -CertificateAuthorizations ($leaves -join ',')
if ($items.Selection -cne ($leaves -join ',') -or ($items.Targets -join ',') -cne (($leafIds | ForEach-Object { "certificates.leaves.$_" }) -join ',')) {
    throw 'Unexpected certificate batch order.'
}
$personal = & $select -Mode windowsUser -CertificateAuthorizations ($leaves -join ',')
if ($personal.Selection -cne $items.Selection -or ($personal.Targets -join ',') -cne ($items.Targets -join ',')) {
    throw 'Unexpected personal certificate batch order.'
}
$personal = & $select -Mode windowsUser -DeploymentAuthorization $deployment -CertificateAuthorizations $leaf
if ($personal.Selection -cne "$deployment,$leaf" -or $personal.Targets[1] -cne $expected) {
    throw 'Unexpected personal deployment and certificate order.'
}
Write-Output 'PASS Windows ordered certificate selection up to 16 distinct leaves'
$selection = & $select -ComposeAuthorizations $code -CertificateAuthorizations $leaf
$businessTargets = $selection.Targets
if ($selection.Selection -cne "$code,$leaf" -or ($businessTargets -join ',') -cne "$target,$expected") {
    throw 'Unexpected certificate handoff order.'
}
foreach ($bad in @(
    @{Mode='windowsUser'; RemoveData=$true}, @{Mode='windowsUser'; ResumePlan=('uplan-' + ('d'*32))},
    @{Mode='windowsUser'; CertificateAuthorizations=($leaves -join ','); DeploymentAuthorization=$deployment},
    @{Mode='windowsUser'; CertificateAuthorizations="$leaf,crt-$index-$('f'*64)"},
    @{RemoveData=$true}, @{ResumePlan=('uplan-' + ('d'*32))},
    @{CertificateAuthorizations="$leaf,crt-$index-$('f'*64)"}, @{CertificateAuthorizations="$leaf,"},
    @{CertificateAuthorizations=($leaves -join ','); ComposeAuthorizations=$code},
    @{CertificateAuthorizations=$leaf.ToUpperInvariant()}, @{CertificateAuthorizations="$leaf,$leaf"},
    @{CertificateAuthorizations=$previous}, @{ProxyAuthorizations=($profiles -join ',')}
)) {
    if (!$bad.CertificateAuthorizations) { $bad.CertificateAuthorizations = $leaf }
    try { & $select @bad | Out-Null; throw 'Invalid selection accepted.' }
    catch { if ($_.Exception.Message -notin @('Invalid certificate approval or uninstall mode.', 'Duplicate certificate.', 'Too many selected records.')) { throw } }
}
$receipt.completed[0].targetId = $target
$receipt.completed[1].targetId = $expected
$steps = @($target,$expected,'programs')
Assert-PlanReceipt $receipt $plan $steps 3
$receipt.completed[1].targetId = $target
try { Assert-PlanReceipt $receipt $plan $steps 3; throw 'Unrelated certificate accepted.' }
catch { if ($_.Exception.Message -ne 'Unexpected uninstall checkpoint.') { throw } }
Write-Output 'PASS Windows certificate personal and system retain-only selection, order, shared limit and exact stage six receipt'

$inbound = "inc-$index-" + ('d'*64)
$expected = "proxy.inbound.$index"
$selection = & $select -ComposeAuthorizations $code -InboundAuthorization $inbound
$businessTargets = $selection.Targets
if ($selection.Selection -cne "$code,$inbound" -or ($businessTargets -join ',') -cne "$target,$expected") {
    throw 'Unexpected inbound credential handoff order.'
}
$principal = "inp-$index-" + ('e'*64)
$chosen = & $select -InboundAuthorization $principal
if ($chosen.Selection -cne $principal -or ($chosen.Targets -join ',') -cne "proxy.principals.$index") {
    throw 'Unexpected inbound principal selection.'
}
$subscription = "ins-$index-" + ('f'*64)
$chosen = & $select -InboundAuthorization $subscription -ComposeAuthorizations $code
if ($chosen.Selection -cne "$code,$subscription" -or ($chosen.Targets -join ',') -cne "$target,proxy.inbound-subscriptions.$index") {
    throw 'Unexpected inbound subscription selection.'
}
$draft = "ind-$index-" + ('f'*64)
$chosen = & $select -InboundAuthorization $draft -ComposeAuthorizations $code
if ($chosen.Selection -cne "$code,$draft" -or ($chosen.Targets -join ',') -cne "$target,proxy.inbound-drafts.$index") {
    throw 'Unexpected inbound draft selection.'
}
$retire = "inr-$index-" + ('b'*64)
$chosen = & $select -InboundAuthorization $retire -ComposeAuthorizations $code
if ($chosen.Selection -cne "$code,$retire" -or ($chosen.Targets -join ',') -cne "$target,proxy.inbound-retirement.$index") {
    throw 'Unexpected inbound retirement selection.'
}
foreach ($bad in @(
    @{Mode='windowsUser'}, @{RemoveData=$true}, @{ResumePlan=('uplan-' + ('d'*32))},
    @{InboundAuthorization=$retire;Mode='windowsUser'}, @{InboundAuthorization=$retire;RemoveData=$true},
    @{InboundAuthorization=$retire;ResumePlan=('uplan-' + ('d'*32))},
    @{InboundAuthorization=$retire.ToUpperInvariant()}, @{InboundAuthorization="$retire,$draft"},
    @{InboundAuthorization=$draft;Mode='windowsUser'}, @{InboundAuthorization=$draft;RemoveData=$true},
    @{InboundAuthorization=$draft;ResumePlan=('uplan-' + ('d'*32))},
    @{InboundAuthorization=$draft.ToUpperInvariant()}, @{InboundAuthorization="$draft,$subscription"},
    @{InboundAuthorization=$subscription;Mode='windowsUser'}, @{InboundAuthorization=$subscription;RemoveData=$true},
    @{InboundAuthorization=$subscription;ResumePlan=('uplan-' + ('d'*32))},
    @{InboundAuthorization=$subscription.ToUpperInvariant()}, @{InboundAuthorization="$subscription,$principal"},
    @{InboundAuthorization=$principal;Mode='windowsUser'}, @{InboundAuthorization=$principal;RemoveData=$true},
    @{InboundAuthorization=$principal.ToUpperInvariant()}, @{InboundAuthorization="$principal,$inbound"},
    @{InboundAuthorization=$inbound.ToUpperInvariant()}, @{InboundAuthorization="$inbound,$inbound"},
    @{InboundAuthorization=$previous}, @{ProxyAuthorizations=($profiles -join ',')}
)) {
    if (!$bad.InboundAuthorization) { $bad.InboundAuthorization = $inbound }
    try { & $select @bad | Out-Null; throw 'Invalid selection accepted.' }
    catch { if ($_.Exception.Message -notin @('Invalid inbound approval or uninstall mode.', 'Too many selected records.')) { throw } }
}
Write-Output 'PASS Windows disabled draft and revoked subscription selection, cross-kind rejection and retention rules'
$receipt.completed[0].targetId = $target
$receipt.completed[1].targetId = $expected
$steps = @($target,$expected,'programs')
Assert-PlanReceipt $receipt $plan $steps 3
$receipt.completed[1].targetId = $target
try { Assert-PlanReceipt $receipt $plan $steps 3; throw 'Unrelated inbound credential accepted.' }
catch { if ($_.Exception.Message -ne 'Unexpected uninstall checkpoint.') { throw } }
Write-Output 'PASS Windows inbound credential system retain-only selection, order, shared limit and exact stage six receipt'
Write-Output 'PASS Windows empty inbound retirement selection, ordering, retain-only and cross-kind restrictions'
$nginx = "ngx-$index-" + ('a'*64)
$chosen = & $select -NginxRetentionAuthorization $nginx -InboundAuthorization $retire
if ($chosen.Selection -cne "$retire,$nginx" -or $chosen.Targets[1] -cne "webserver.nginx-retained.$index") {
    throw 'Unexpected Nginx retained data selection.'
}
$personal = & $select -Mode windowsUser -NginxRetentionAuthorization $nginx -CertificateAuthorizations $leaf
if ($personal.Selection -cne "$leaf,$nginx" -or $personal.Targets[1] -cne "webserver.nginx-retained.$index") {
    throw 'Unexpected personal Nginx ordering.'
}
foreach ($bad in @(
    @{Mode='windowsUser'; RemoveData=$true}, @{Mode='windowsUser'; ResumePlan=('uplan-' + ('d'*32))},
    @{Mode='windowsUser'; CertificateAuthorizations=($leaves -join ',')},
    @{RemoveData=$true}, @{ResumePlan=('uplan-' + ('d'*32))},
    @{NginxRetentionAuthorization=$nginx.ToUpperInvariant()}, @{NginxRetentionAuthorization=$retire},
    @{NginxRetentionAuthorization="$nginx,$nginx"}, @{ProxyAuthorizations=($profiles -join ',')}
)) {
    if (!$bad.NginxRetentionAuthorization) { $bad.NginxRetentionAuthorization = $nginx }
    try { & $select @bad | Out-Null; throw 'Unsafe retained Nginx selection.' }
    catch { if ($_.Exception.Message -notin @('Invalid retained Nginx approval or uninstall mode.', 'Too many selected records.')) { throw } }
}
Write-Output 'PASS Windows retained Nginx selection, retain-only personal and system modes, ordering, cross-kind rejection and shared limit'
