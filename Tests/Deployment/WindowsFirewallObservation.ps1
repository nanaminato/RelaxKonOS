# Runs inside the isolated system acceptance fixture. No firewall apply requests.
$rulesPath = 'firewall/rules'
$policyPath = 'firewall/policy'
$native = @(Get-CimInstance -Namespace root/StandardCimv2 -ClassName MSFT_NetFirewallRule)
if (!$native.Count) { throw 'Expected native Windows rules.' }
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
        $review = Invoke-FixtureRequest "$rulesPath/preview" $rule
        if (!$review.blockers.Count -or $review.reviewId -or $review.expiresAt) { throw 'Unexpected rule ticket.' }
        Write-Output "PASS rule review blocked by $($review.blockers -join ',')."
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
