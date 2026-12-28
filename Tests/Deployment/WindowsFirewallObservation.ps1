# Runs inside the isolated system acceptance fixture. No firewall apply requests.
$rulesPath = 'firewall/rules'
$policyPath = 'firewall/policy'
$native = @(Get-CimInstance -Namespace root/StandardCimv2 -ClassName MSFT_NetFirewallRule)
if (!$native.Count) { throw 'Expected native Windows rules.' }
function Assert-FilterRange($Observed, $Expected) {
    if (!$Observed -or !$Expected) { throw 'Missing native or projected range.' }
    $values = [string[]]@($Expected)
    [Array]::Sort($values, [StringComparer]::Ordinal)
    if ($Observed.Count -ne $values.Length) { throw 'Unexpected range size.' }
    for ($i = 0; $i -lt $values.Length; $i++) {
        if ($Observed[$i] -cne $values[$i]) { throw 'Projected value differs from Windows.' }
    }
}

function Assert-WindowsRanges($Rows) {
    # Helper publishes rules in ordinal InstanceID order, never by display name.
    $ids = [string[]]$native.InstanceID
    [Array]::Sort($ids, [StringComparer]::Ordinal)
    $ports = @{}
    $addresses = @{}
    $interfaces = @{}
    foreach ($entry in Get-NetFirewallPortFilter) { $ports.Add($entry.InstanceID, $entry) }
    foreach ($entry in Get-NetFirewallAddressFilter) { $addresses.Add($entry.InstanceID, $entry) }
    foreach ($entry in Get-NetFirewallInterfaceFilter) { $interfaces.Add($entry.InstanceID, $entry) }
    $unknown = 0
    for ($i = 0; $i -lt $ids.Length; $i++) {
        $id = $ids[$i]
        $w = $Rows[$i].value.windows
        if (!$Rows[$i].revision -or $w.ports.protocol -cne $ports[$id].Protocol) { throw 'Missing rule or protocol.' }
        Assert-FilterRange $w.ports.local $ports[$id].LocalPort
        Assert-FilterRange $w.ports.remote $ports[$id].RemotePort
        Assert-FilterRange $w.addresses.local $addresses[$id].LocalAddress
        Assert-FilterRange $w.addresses.remote $addresses[$id].RemoteAddress
        Assert-FilterRange $w.interfaces.aliases $interfaces[$id].InterfaceAlias
        if ($null -eq $ports[$id].CimInstanceProperties['IsNegated'].Value) {
            if ($null -ne $w.ports.negated -or ($Rows[$i].actions | Where-Object availability -ne 'denied')) {
                throw 'Unknown negation widened rule scope.'
            }
            $unknown++
        }
    }
    Write-Output "PASS matched $($ids.Length) protocols and $($ids.Length * 5) Windows ranges. Unknown port negation on $unknown rules remained read only."
}

function Read-FirewallView([bool]$Controller) {
    $set = Invoke-FixtureRequest $rulesPath
    $policy = Invoke-FixtureRequest $policyPath
    $rows = $set.rules.items
    $summary = $set.rules.summary
    $gaps = @($summary.sources | ForEach-Object { $_.issues } | ForEach-Object { "$($_.sourceId)=$($_.code)" })
    if ($rows.Count -ne $native.Count -or $summary.sources.Count -ne 8 -or
        $summary.outcome -notin 'complete','partial' -or $policy.summary.outcome -ne $summary.outcome -or
        ($policy.profiles.profile | Sort-Object) -join ',' -cne 'domain,private,public' -or
        ($rows | Where-Object { $_.providerId -cne 'firewall.windows' -or !$_.resourceKey })) {
        throw "Unexpected Windows observation native $($native.Count) observed $($rows.Count) sources $($summary.sources.Count) rules $($summary.outcome) policy $($policy.summary.outcome) profiles $($policy.profiles.Count) gaps $($gaps.Count)"
    }
    foreach ($profile in Get-NetFirewallProfile) {
        $item = $policy.profiles | Where-Object profile -eq $profile.Name
        $enabled = switch ([string]$profile.Enabled) { 'True' { $true } 'False' { $false } default { $null } }
        if (!$item -or ($null -eq $item.enabled) -ne ($null -eq $enabled) -or $item.enabled -ne $enabled) {
            throw 'Profile enabled state differs from Windows.'
        }
        foreach ($direction in 'Incoming','Outgoing') {
            $action = if ($direction -eq 'Incoming') { $profile.DefaultInboundAction } else { $profile.DefaultOutboundAction }
            $expectedAction = switch ([string]$action) { 'Allow' { 'allow' } 'Block' { 'deny' } default { $null } }
            if ($item.$direction -cne $expectedAction) { throw 'Profile default action differs from Windows.' }
        }
    }
    if ($summary.outcome -eq 'partial' -and (!$gaps.Count -or $set.ruleSetRevision -or $policy.revision -or
        ($rows | Where-Object revision))) { throw 'Partial evidence issued a revision.' }
    if (!$Controller -or $summary.outcome -eq 'partial') {
        if ($set.create.availability -ne 'denied' -or $policy.canReview -or
            ($rows.actions | Where-Object availability -ne 'denied')) { throw 'Unexpected controller action.' }
    } elseif (!$set.ruleSetRevision -or $set.create.availability -ne 'requiresConfirmation') {
        throw 'Missing controller decision.'
    }
    return @{ Set=$set; Policy=$policy; Gaps=$gaps }
}

$refresh = Connect-FixtureUser 'Firewall first'
try {
    $first = $headers.Authorization
    $initial = Read-FirewallView $true
    $revision = $initial.Set.ruleSetRevision
    Write-Output "PASS Windows native rules=$($native.Count), profiles=3 match Windows enabled and defaults, coverage=$($initial.Set.rules.summary.outcome), gaps=$($initial.Gaps -join ',')."
    $expected = if ($revision) { $revision } else { 'A' * 64 }
    $rule = @{kind='create';expectedRuleSetRevision=$expected
        desired=@{action='deny';direction='in';protocol='tcp';source='192.0.2.1';destination='any';port='49251'}}
    $intent = @{action='setEnabled';enabled=$true;expectedRevision=$expected}
    if ($revision) {
        Assert-WindowsRanges $initial.Set.rules.items
        $review = Invoke-FixtureRequest "$rulesPath/preview" $rule
        if (!$review.blockers.Count -or $review.reviewId -or $review.expiresAt) { throw 'Unexpected rule ticket.' }
        Write-Output "PASS rule review blocked by $($review.blockers -join ',')."
        $target = $initial.Set.rules.items | Where-Object { $null -eq $_.value.windows.ports.negated } | Select-Object -First 1
        if ($target) {
            $remove = @{kind='remove';expectedRuleSetRevision=$revision;ruleRef=$target.resourceKey;expectedRevision=$target.revision}
            $denied = Invoke-FixtureRequest "$rulesPath/preview" $remove
            if ('unsupported_scope' -notin $denied.blockers -or $denied.reviewId -or $denied.expiresAt) {
                throw 'Unknown native scope received removal approval.'
            }
            Write-Output 'PASS removal preview refused unknown negation.'
        }
    } else {
        Invoke-FixtureRequest "$rulesPath/preview" $rule 409
        Write-Output 'PASS missing native revision, rule review refused with conflict.'
    }
    $review = Invoke-FixtureRequest "$policyPath/preview" $intent
    if (!$review.blockers.Count -or $review.reviewId -or $review.expiresAt -or
        (!$revision -and 'incomplete_policy' -notin $review.blockers)) { throw 'Unexpected policy ticket.' }
    Write-Output "PASS policy review blocked by $($review.blockers -join ',')."
    $secondRefresh = Connect-FixtureUser 'Firewall second'
    $second = $headers.Authorization
    try {
        $next = Read-FirewallView $true
        $oldKeys = [Collections.Generic.HashSet[string]]::new([string[]]$initial.Set.rules.items.resourceKey)
        if ($oldKeys.Overlaps([string[]]$next.Set.rules.items.resourceKey)) { throw 'Session reused rule identities.' }
        Invoke-FixtureRequest "$rulesPath/preview" $rule 409
        if ($revision) {
            if (!$next.Set.ruleSetRevision -or $revision -eq $next.Set.ruleSetRevision) { throw 'Missing fresh revision.' }
            if ($target) {
                $remove.expectedRuleSetRevision = $next.Set.ruleSetRevision
                Invoke-FixtureRequest "$rulesPath/preview" $remove 409
                Write-Output 'PASS old target refused with new controller revision.'
            }
        }
        $headers.Authorization = $first
        $null = Read-FirewallView $false
        Invoke-FixtureRequest "$rulesPath/preview" $rule 403
        Invoke-FixtureRequest "$policyPath/preview" $intent 403
        if ((Assert-FixtureServer) -ne $initialPid) { throw 'Core restarted.' }
        Write-Output 'PASS separate rule references, second controller rejects previous request, first reads but both previews forbidden.'
    } finally {
        $headers.Authorization = $second
        Invoke-FixtureRequest 'auth/logout' @{refreshToken=$secondRefresh} 204
    }
} finally {
    $headers.Authorization = $first
    Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204
}
