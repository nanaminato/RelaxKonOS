# --- actions -------------------------------------------------------------------------------------
function Invoke-ProbeAction {
    Write-Event 'validatingRequest' 'running' 5 '' '正在校验请求'
    $probe = Get-ProbeJson
    $state = Get-ExistingInstallationState
    $script:record.installationId = Get-StateField $state 'installationId'
    $script:record.probe = $probe
    Write-Event 'preflight' 'running' $null '' '正在读取宿主能力'
    $script:record.startedAtUtc = Get-NowUtc
    $script:record.completedAtUtc = $script:record.startedAtUtc
    Write-Event 'completed' 'succeeded' 100 '' '宿主预检完成'
}

function Invoke-StatusAction {
    Write-Event 'validatingRequest' 'running' 5 '' '正在校验请求'
    $state = Read-InstallState (Get-ModeInstallState $script:optionsMode)
    $installed = Get-StateFlag $state 'installed'
    $script:record.installationId = Get-StateField $state 'installationId'
    Write-Event 'preflight' 'running' $null '' '正在核验服务状态'
    $healthy = Test-LoopbackHealth $script:optionsMode $state
    if (-not $installed) { $healthy = $false }
    $script:record.snapshot = Get-SnapshotJson $script:optionsMode $state $healthy $installed $null
    $script:record.result = Get-ResultJson $script:optionsMode $state $healthy $null
    $script:record.startedAtUtc = Get-NowUtc
    $script:record.completedAtUtc = $script:record.startedAtUtc
    Write-Event 'completed' 'succeeded' 100 '' '状态查询完成'
}

function Invoke-FirewallAction {
    Enter-WriteLock
    Invoke-Preflight
    Assert-ExpectedInstallationId
    $state = Read-InstallState (Get-ModeInstallState $script:optionsMode)
    $script:record.installationId = Get-StateField $state 'installationId'
    if ($script:optionsMode -eq 'windowsUser') {
        $engine = Join-Path (Get-ModeInstallRoot $script:optionsMode) 'deployment\windows\RelaxKonOSPersonalPrivileges.ps1'
        . $engine
        if ($script:optionsRemoveFirewallRules) {
            Set-PersonalPrivileges (Get-ModeInstallRoot $script:optionsMode) (Get-ModeDataRoot $script:optionsMode) (Get-StateField $state 'version') -Action firewall -ListenUrl (Get-StateField $state 'listenUrl') -RemoveFirewallRules $true
            $script:firewallStatus = 'rulesRemoved'
        } else {
            Apply-FirewallChoice $state
            if ($script:firewallStatus -eq 'ruleAdded') {
                Set-PersonalPrivileges (Get-ModeInstallRoot $script:optionsMode) (Get-ModeDataRoot $script:optionsMode) (Get-StateField $state 'version') -Action firewall -ListenUrl (Get-StateField $state 'listenUrl') -AddFirewallRule $true
            }
        }
    } else { Apply-FirewallChoice $state }
    $healthy = Test-LoopbackHealth $script:optionsMode $state
    $script:record.result = Get-ResultJson $script:optionsMode $state $healthy $null
    $script:record.completedAtUtc = Get-NowUtc
    Write-Event 'completed' 'succeeded' 100 '' '防火墙操作完成'
}

# Called under the deployment write lock. Use a unique local rule per port.
# Neither an existing group nor a display name confers any rights to a rule.
function Update-ServerFirewallReference([string]$Installation, [int]$Port, [string[]]$Profiles, [switch]$Release) {
    if ($Installation -cnotmatch '\Arki-[0-9a-f]{32}\z') { throw 'Invalid firewall installation identity.' }
    if (!$Release -and ($Port -lt 1 -or $Port -gt 65535 -or !$Profiles -or
        @($Profiles | Where-Object { $_ -cnotin @('Private','Public','Domain') }).Count)) { throw 'Invalid firewall scope.' }

    function Get-RuleRevision($Name) {
        # Read the entire local filter definition, including restrictions not shown by Get-NetFirewallRule.
        $raw = $native.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($null -eq $raw) { return $null }
        if ($raw -isnot [string] -or !$raw -or $native.GetValueKind($Name) -ne 'String') { throw 'Unexpected firewall rule format.' }
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::Unicode.GetBytes($raw))).Replace('-', '')
        } finally { $sha.Dispose() }
    }
    $observed = @{}
    function Get-ReceiptText([string]$Key) {
        $raw = $ledger.GetValue($Key, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($raw -isnot [string] -or $ledger.GetValueKind($Key) -ne 'String') { throw 'Invalid firewall receipt type.' }
        return $raw
    }
    function Assert-CurrentReference([string]$Key) {
        if ($observed.ContainsKey($Key)) {
            if ([string]::Equals($observed[$Key], (Get-ReceiptText $Key), [StringComparison]::Ordinal)) { return }
        } elseif ($ledger.GetValueNames() -notcontains $Key) { return }
        throw 'Firewall receipt changed during operation.'
    }
    function Save-Reference($Entry) {
        $key = [string]$Entry.port
        $raw = $Entry | ConvertTo-Json -Depth 4 -Compress
        Assert-CurrentReference $key
        $ledger.SetValue($key, $raw, [Microsoft.Win32.RegistryValueKind]::String)
        $ledger.Flush()
        $observed[$key] = $raw
        Assert-CurrentReference $key
    }
    function Read-Reference([string]$Key) {
        $raw = Get-ReceiptText $Key
        try { $entry = ConvertFrom-Json -InputObject $raw -ErrorAction Stop }
        catch { throw 'Invalid firewall receipt JSON.' }
        # Only accept the compact record written by Save-Reference, including a single JSON root and unique keys.
        if ($entry -isnot [pscustomobject] -or
            ![string]::Equals($raw, ($entry | ConvertTo-Json -Depth 4 -Compress), [StringComparison]::Ordinal) -or
            ($entry.PSObject.Properties.Name | Sort-Object) -join ',' -cne 'creator,name,phase,port,profiles,references,revision,witness' -or
            $Key -cnotmatch '\A[1-9][0-9]{0,4}\z' -or [int]$Key -gt 65535 -or
            ($entry.port -isnot [long] -and $entry.port -isnot [int]) -or [string]$entry.port -cne $Key -or
            $entry.profiles -isnot [string] -or $entry.profiles -cnotmatch '\A(Domain(,Private)?(,Public)?|Private(,Public)?|Public)\z' -or
            $entry.name -isnot [string] -or $entry.name -cnotmatch '\ARelaxKonOS-Server-[0-9a-f]{32}\z' -or
            $entry.witness -isnot [string] -or $entry.witness -cnotmatch '\A[0-9a-f]{32}\z' -or
            $entry.creator -isnot [string] -or $entry.creator -cnotmatch '\Arki-[0-9a-f]{32}\z' -or
            $entry.references -isnot [array] -or !$entry.references.Count -or
            @($entry.references | Where-Object { $_ -isnot [string] -or $_ -cnotmatch '\Arki-[0-9a-f]{32}\z' }).Count -or
            @($entry.references | Select-Object -Unique).Count -ne $entry.references.Count -or
            $entry.phase -isnot [string] -or $entry.phase -cnotin @('held','removing') -or
            $entry.revision -isnot [string] -or $entry.revision -cnotmatch '\A[0-9A-F]{64}\z' -or
            ($entry.phase -eq 'removing' -and $entry.references.Count -ne 1)) {
            throw 'Incomplete or invalid firewall receipt. Inspect the local policy before continuing.'
        }
        $observed[$Key] = $raw
        return $entry
    }
    function Get-VerifiedRule($Entry) {
        $revision = Get-RuleRevision $Entry.name
        if (!$revision -and $Entry.phase -eq 'removing') { return $null }
        if ($revision -cne $Entry.revision) { throw 'Local firewall definition changed.' }
        $rules = @(Get-NetFirewallRule -PolicyStore PersistentStore -Name $Entry.name -ErrorAction Stop)
        if ($rules.Count -ne 1 -or $rules[0].Name -cne $Entry.name -or $rules[0].Group -cne 'RelaxKonOS' -or
            $rules[0].Description -cne ('RelaxKonOS ' + $Entry.witness) -or
            (Get-RuleRevision $Entry.name) -cne $Entry.revision) { throw 'Local firewall identity changed.' }
        $rule = $rules[0]
        $filter = @($rule | Get-NetFirewallPortFilter -ErrorAction Stop)
        $actualScope = (([string]$rule.Profile -split ',\s*') | Sort-Object -Unique) -join ','
        if ($actualScope -cne $Entry.profiles -or $rule.Enabled -ne 'True' -or $rule.Direction -ne 'Inbound' -or $rule.Action -ne 'Allow' -or
            $filter.Count -ne 1 -or $filter[0].Protocol -ne 'TCP' -or ($filter[0].LocalPort -join ',') -ne [string]$Entry.port -or
            (Get-RuleRevision $Entry.name) -cne $Entry.revision) { throw 'Local firewall scope or definition changed.' }
        Assert-CurrentReference $Entry.port
        return $rule
    }

    $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    $ledger = $null
    $native = $null
    try {
        $path = 'SOFTWARE\RelaxKonOS.Server.Firewall'
        $ledger = $machine.OpenSubKey($path, $true)
        if (!$ledger) {
            if ($Release) { return }
            $ledger = $machine.CreateSubKey($path)
        }
        $acl = $ledger.GetAccessControl()
        $trusted = @('S-1-5-18','S-1-5-32-544')
        if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $trusted) {
            throw 'Untrusted firewall receipt owner.'
        }
        foreach ($ace in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])) {
            # SetValue, Delete, ChangePermissions or TakeOwnership on the ledger itself.
            if ($ace.AccessControlType -eq 'Allow' -and !($ace.PropagationFlags -band 2) -and
                ($ace.RegistryRights -band 0x000D0002) -and $ace.IdentityReference.Value -notin $trusted) {
                throw 'Untrusted firewall receipt permissions.'
            }
        }
        $native = $machine.OpenSubKey('SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules')
        if (!$native) { throw 'Local firewall policy store unavailable.' }
        if ($Release) {
            $seen = @{}
            $owned = @(foreach ($key in $ledger.GetValueNames()) {
                $entry = Read-Reference $key
                if ($seen.ContainsKey($entry.name)) { throw 'Invalid firewall receipt alias.' }
                $seen[$entry.name] = $true
                if ($entry.references -ccontains $Installation) {
                    $rule = Get-VerifiedRule $entry
                    if ($rule -and $entry.phase -eq 'removing') { throw 'Firewall removal not confirmed. Inspect local policy.' }
                    $entry
                }
            })
            foreach ($entry in $owned) {
                if ($owned.Count -gt 1) { $null = Get-VerifiedRule $entry }
                $remaining = @($entry.references | Where-Object { $_ -cne $Installation })
                if ($remaining.Count) {
                    $entry.references = $remaining
                    Save-Reference $entry
                    continue
                }
                if ($entry.phase -eq 'held') {
                    $entry.phase = 'removing'
                    Save-Reference $entry
                    $rule = Get-VerifiedRule $entry
                    if ($rule) { $rule | Remove-NetFirewallRule -ErrorAction Stop }
                }
                if (Get-RuleRevision $entry.name) { throw 'Firewall removal not confirmed. Inspect local policy.' }
                Assert-CurrentReference $entry.port
                $ledger.DeleteValue([string]$entry.port)
                $ledger.Flush()
            }
            return
        }

        $scope = ($Profiles | Sort-Object -Unique) -join ','
        if ($ledger.GetValueNames() -contains [string]$Port) {
            $entry = Read-Reference ([string]$Port)
            if ($entry.phase -ne 'held' -or $entry.profiles -cne $scope) { throw 'Firewall scope or pending operation requires review.' }
            $null = Get-VerifiedRule $entry
            if ($entry.references -cnotcontains $Installation) {
                $entry.references += $Installation
                Save-Reference $entry
            }
            return
        }
        $entry = [pscustomobject]@{
            name = 'RelaxKonOS-Server-' + [Guid]::NewGuid().ToString('N')
            witness = [Guid]::NewGuid().ToString('N')
            port = $Port
            profiles = $scope
            creator = $Installation
            references = @($Installation)
            phase = 'creating'
            revision = $null
        }
        if (Get-RuleRevision $entry.name) { throw 'Existing firewall identity.' }
        Save-Reference $entry
        $created = New-NetFirewallRule -Name $entry.name -DisplayName ('RelaxKonOS Server TCP ' + $Port) -Description ('RelaxKonOS ' + $entry.witness) -Group 'RelaxKonOS' -PolicyStore PersistentStore -Enabled True -Profile $Profiles -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port -ErrorAction Stop
        $entry.revision = Get-RuleRevision $entry.name
        if (!$entry.revision -or $created.Name -cne $entry.name) { throw 'Creation of local firewall rule not confirmed.' }
        $null = Get-VerifiedRule $entry
        $entry.phase = 'held'
        Save-Reference $entry
    } finally {
        if ($native) { $native.Dispose() }
        if ($ledger) { $ledger.Dispose() }
        $machine.Dispose()
    }
}

function Apply-FirewallChoice($State) {
    if ($script:optionsRemoveFirewallRules) {
        Update-ServerFirewallReference -Installation (Get-StateField $State 'installationId') -Release
        $script:firewallStatus = 'rulesRemoved'
        return
    }
    $script:firewallStatus = 'notRequested'
    $endpoint = [Uri](Get-StateField $State 'listenUrl')
    if ($endpoint.IsLoopback) { $script:firewallStatus = 'notApplicable'; return }
    $activeProfiles = @(Get-NetConnectionProfile -ErrorAction Stop | ForEach-Object {
        if ($_.NetworkCategory -eq 'DomainAuthenticated') { 'Domain' } else { [string]$_.NetworkCategory }
    } | Select-Object -Unique)
    if ($activeProfiles.Count -eq 0) { throw 'Unable to determine active network firewall profiles.' }
    $enabledProfiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore -ErrorAction Stop |
        Where-Object { $_.Enabled -eq $true -and $activeProfiles -contains [string]$_.Name } |
        ForEach-Object { [string]$_.Name })
    if ($script:optionsMode -eq 'windowsUser') { $enabledProfiles = @($enabledProfiles | Where-Object { $_ -in @('Domain','Private') }) }
    if ($enabledProfiles.Count -eq 0) {
        $script:firewallStatus = 'disabled'
        Write-Note 'The host firewall is disabled on the active networks; no firewall rule was added.'
        return
    }
    if (-not $script:optionsAddFirewallRule) { return }
    if ($script:optionsMode -eq 'windowsUser') { $script:firewallStatus = 'ruleAdded'; return }
    Update-ServerFirewallReference -Installation (Get-StateField $State 'installationId') -Port $endpoint.Port -Profiles $enabledProfiles
    $script:firewallStatus = 'ruleAdded'
}

function Invoke-InstallLikeAction {
    Write-Event 'validatingRequest' 'running' 5 '' '正在校验请求'
    Write-Event 'acquiringLock' 'running' $null '' '正在获取独占操作锁'
    Enter-WriteLock
    Write-Event 'preflight' 'running' $null '' '正在执行权限与宿主预检'
    Invoke-Preflight
    Assert-ExpectedInstallationId

    # Install and upgrade require a package; repair consumes one only when explicitly supplied.
    $needsPackage = ($script:record.kind -in @('install', 'upgrade')) -or
        ($script:record.kind -eq 'repair' -and ($script:optionsStagedName -or $script:optionsRemotePath))
    if ($needsPackage) {
        Write-Event 'verifyingPackage' 'running' $null '' '正在校验暂存包'
        Test-PackageAvailable
    }
    Write-Event 'activating' 'running' $null '' '正在执行部署动作'

    $engine = Get-InstallEnginePath
    if (-not $engine) { Stop-Launcher 'server-deployment.not_supported' 'no System Mode deployment engine is available on this host' }

    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $engine, '-NonInteractive', '-Action', $script:record.kind, '-Mode', $script:optionsMode)
    if ($null -ne $script:optionsAutoStart) { $arguments += @('-AutoStart', $script:optionsAutoStart.ToString().ToLowerInvariant()) }
    if ($null -ne $script:optionsGuardianEnabled) { $arguments += @('-GuardianEnabled', $script:optionsGuardianEnabled.ToString().ToLowerInvariant()) }
    $arguments += @('-Language', $script:optionsLanguage, '-InstallRoot', (Get-ModeInstallRoot $script:optionsMode), '-DataRoot', (Get-ModeDataRoot $script:optionsMode))
    if ($needsPackage) {
        $arguments += @('-BundlePath', $packageRoot)
        if ($script:record.kind -eq 'repair') { $arguments += @('-RestorePayload') }
    }
    if ($null -ne $script:optionsServerPort) { $arguments += @('-ServerPort', [string]$script:optionsServerPort) }
    if ($script:optionsNetwork -and $script:record.kind -in @('install', 'upgrade', 'configure')) { $arguments += @('-NetworkProfile', (Get-EngineNetworkProfile $script:optionsNetwork)) }
    if ($script:optionsFileAccess) { $arguments += @('-FileAccess', $script:optionsFileAccess) }
    if ($Personal -and $script:optionsAddFirewallRule) { $arguments += @('-AddFirewallRule') }
    $roots = Get-LiteralOption 'fileRoots'
    if ($null -ne $roots -and $roots.Count -gt 0) {
        if ($script:optionsFileAccess -ne 'whitelist') { Stop-Launcher 'server-deployment.invalid_request' 'roots require whitelist access' }
        $rootsFile = Join-Path $stagingRoot 'file-roots.json'
        [IO.File]::WriteAllText($rootsFile, (ConvertTo-Json -InputObject @($roots) -Compress), [Text.UTF8Encoding]::new($false))
        $arguments += @('-FileRootsFile', $rootsFile)
    }
    if ($needsPackage -and $script:optionsCertificateMode -eq 'none') { $arguments += @('-CertificateMode', 'none') }
    if ($script:optionsCertificateMode -eq 'custom') {
        $certificate = Join-Path $stagingRoot 'certificate.pfx'; $password = Join-Path $stagingRoot 'certificate-password.txt'
        if (-not (Test-Path -LiteralPath $certificate -PathType Leaf) -or -not (Test-Path -LiteralPath $password -PathType Leaf)) {
            Stop-Launcher 'server-deployment.invalid_request' 'custom certificate files are unavailable'
        }
        $arguments += @('-CertificateMode', 'custom', '-CertificatePath', $certificate, '-CertificatePasswordFile', $password)
    }
    if ($script:optionsCertificateMode -eq 'selfSigned') {
        if (-not $script:optionsSelfSignedIdentities) { Stop-Launcher 'server-deployment.invalid_request' 'self-signed certificate names are required' }
        if ($script:record.kind -eq 'repair' -and
            -not ([IO.File]::ReadAllText($engine).Contains("`$Action -eq 'repair' -and `$PSBoundParameters.ContainsKey('CertificateMode') -and `$CertificateMode -eq 'self-signed'"))) {
            Stop-Launcher 'server-deployment.not_supported' 'installed deployment scripts cannot regenerate certificates during repair; upgrade the server first'
        }
        $arguments += @('-CertificateMode', 'self-signed', '-SelfSignedIdentities', $script:optionsSelfSignedIdentities)
    }
    if ($script:optionsExpectedInstallationId) { $arguments += @('-ExpectedInstallationId', $script:optionsExpectedInstallationId) }

    $status = Invoke-Engine (Get-PowerShellHost) $arguments
    if ($status -ne 0) {
        $script:record.completedAtUtc = Get-NowUtc
        Write-Event 'failed' 'failed' $null 'server-deployment.failed' '部署动作未成功，请查看操作记录'
        exit 1
    }

    $state = Read-InstallState (Get-ModeInstallState $script:optionsMode)
    $installed = Get-StateFlag $state 'installed'
    Save-ManagedRoots
    $script:record.installationId = Get-StateField $state 'installationId'
    Write-Event 'healthChecking' 'running' $null '' '正在核验 loopback 健康'
    $healthy = Test-LoopbackHealth $script:optionsMode $state
    if (-not $installed -or -not $healthy) {
        $script:record.completedAtUtc = Get-NowUtc
        Write-Event 'failed' 'failed' $null 'server-deployment.health_check_failed' '服务未通过健康核验'
        exit 1
    }
    Apply-FirewallChoice $state
    $script:record.snapshot = Get-SnapshotJson $script:optionsMode $state $healthy $installed $null
    $script:record.result = Get-ResultJson $script:optionsMode $state $healthy $null
    Write-Event 'finalizing' 'running' $null '' '正在整理部署结果'
    $script:record.completedAtUtc = Get-NowUtc
    Write-Event 'completed' 'succeeded' 100 '' '部署动作完成'
}

function Invoke-UninstallAction {
    Write-Event 'validatingRequest' 'running' 5 '' '正在校验请求'
    Write-Event 'acquiringLock' 'running' $null '' '正在获取独占操作锁'
    Enter-WriteLock
    Write-Event 'preflight' 'running' $null '' '正在执行权限与宿主预检'
    Invoke-Preflight
    $before = Read-InstallState (Get-ModeInstallState $script:optionsMode)
    if (!$before -or !$before.installed) { Stop-Launcher 'server-deployment.not_installed' 'No active installation.' }
    if ($script:optionsExpectedInstallationId -and $before.installationId -cne $script:optionsExpectedInstallationId) {
        Stop-Launcher 'server-deployment.installation_id_mismatch' 'The installation changed before removal.'
    }
    Write-Event 'snapshotting' 'running' $null '' '正在确认可保留的数据范围'
    Write-Event 'stopping' 'running' $null '' '正在停止服务'

    $engine = Get-UninstallEnginePath
    if (-not $engine) { Stop-Launcher 'server-deployment.not_supported' 'no System Mode uninstall engine is available on this host' }

    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $engine, '-NonInteractive', '-Mode', $script:optionsMode, '-Language', $script:optionsLanguage, '-InstallRoot', (Get-ModeInstallRoot $script:optionsMode), '-DataRoot', (Get-ModeDataRoot $script:optionsMode))
    if ($script:optionsGuardianEnabled) { $arguments += '-KeepGuardian' }
    if ($script:optionsRemoveComponents) { $arguments += @('-RemoveComponents', $script:optionsRemoveComponents) }
    if ($script:optionsRetention -eq 'delete') {
        $arguments += @('-RemoveData', '-ConfirmRemoveData')
    }
    $arguments += @('-ExpectedInstallationId', $before.installationId)

    $status = Invoke-Engine (Get-PowerShellHost) $arguments
    if ($status -ne 0) {
        $script:record.completedAtUtc = Get-NowUtc
        Write-Event 'failed' 'failed' $null 'server-deployment.uninstall_incomplete' '卸载动作未完成，安装状态未被静默清除'
        exit 1
    }

    $state = Read-InstallState (Get-ModeInstallState $script:optionsMode)
    if ($script:optionsRetention -eq 'retain') {
        if (!$state -or $state.installed -or $state.installationId -cne $before.installationId -or
            $state.version -cne $before.version -or $null -ne $state.purgeDatabaseSha256) {
            Stop-Launcher 'server-deployment.uninstall_incomplete' 'The retained installation record does not match the removed installation.'
        }
    } elseif ($null -ne $state) {
        Stop-Launcher 'server-deployment.uninstall_incomplete' 'The installation record remains after data cleanup.'
    }
    # With retained data the receipt stays on the host so a reinstall can reuse the installation id.
    $script:record.installationId = Get-StateField $state 'installationId'
    Write-Event 'finalizing' 'running' $null '' '正在整理卸载结果'
    $script:record.completedAtUtc = Get-NowUtc
    $script:record.result = Get-ResultJson $script:optionsMode $state $false ($script:optionsRetention -eq 'retain')
    Write-Event 'completed' 'succeeded' 100 '' '卸载完成'
}

