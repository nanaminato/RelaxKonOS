# Fixed Windows PowerShell 5.1 checks. All external strings are data only.
function Assert-Fact($ok) { if (-not $ok) { throw 'Unverified installation' } }

function Get-LocalPath([string] $path) {
    Assert-Fact ($path -match '^[a-z]:[\\/]' -and $path.Length -le 4096)
    $path = $path.Replace('/', '\').TrimEnd('\')
    Assert-Fact ($path.Length -gt 3 -and $path.Substring(3) -notmatch '[:*?"<>|\x00-\x1f]')
    foreach ($segment in $path.Substring(3).Split('\')) {
        Assert-Fact ($segment -and $segment -notmatch '[. ]$' -and $segment -notmatch '^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)')
    }
    Assert-Fact ([IO.DriveInfo]::new($path.Substring(0,3)).DriveType -eq [IO.DriveType]::Fixed)
    return $path
}

function Get-Entry([string] $path, [bool] $leafLink = $false) {
    $path = Get-LocalPath $path
    $cursor = $path.Substring(0,3)
    foreach ($part in $path.Substring(3).Split('\')) {
        $cursor = [IO.Path]::Combine($cursor, $part)
        try { $attr = [IO.File]::GetAttributes($cursor) }
        catch [IO.FileNotFoundException] { return $null }
        catch [IO.DirectoryNotFoundException] { return $null }
        if ($attr -band [IO.FileAttributes]::ReparsePoint) {
            Assert-Fact ($leafLink -and $cursor -eq $path)
            return 'link'
        }
        Assert-Fact ($cursor -eq $path -or ($attr -band [IO.FileAttributes]::Directory))
    }
    if ($attr -band [IO.FileAttributes]::Directory) { return 'directory' }
    return 'file'
}

function Read-Bounded([string] $path) {
    Assert-Fact ((Get-Entry $path) -eq 'file')
    $stream = [IO.File]::OpenRead($path)
    try {
        Assert-Fact ($stream.Length -gt 0 -and $stream.Length -le 262144)
        $reader = [IO.BinaryReader]::new($stream)
        $bytes = $reader.ReadBytes([int]$stream.Length)
        Assert-Fact ($bytes.Length -eq $stream.Length)
        return ,$bytes
    } finally { $stream.Dispose() }
}

function Read-Object([string] $path) {
    $raw = [Text.UTF8Encoding]::new($false,$true).GetString((Read-Bounded $path)).TrimStart([char]0xfeff)
    return ConvertFrom-StrictJsonObject $raw
}

function Get-Roots {
    if ($personal) {
        $base = [Environment]::GetFolderPath('LocalApplicationData', 'DoNotVerify')
        Assert-Fact ($base -and $base -eq $env:LOCALAPPDATA)
        return @((Get-LocalPath "$base\RelaxKonOS-Personal\program"), (Get-LocalPath "$base\RelaxKonOS-Personal\data"))
    }
    $locator = "$env:ProgramData\RelaxKonOS-Deployment\roots.json"
    $config = @{}
    if (Get-Entry $locator) { $config = Read-Object $locator }
    $p = "$env:ProgramFiles\RelaxKonOS"
    $d = "$env:ProgramData\RelaxKonOS"
    if ($config.Contains('installRoot')) { Assert-Fact ($config.installRoot -is [string]); $p = $config.installRoot }
    if ($config.Contains('dataRoot')) { Assert-Fact ($config.dataRoot -is [string]); $d = $config.dataRoot }
    return @((Get-LocalPath $p), (Get-LocalPath $d))
}

function Check-Identity {
    $who = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        Assert-Fact ($who.Name -eq $expected.account -or $who.Name.Split('\')[-1] -eq $expected.account)
        if ($personal) {
            Assert-Fact (-not [Security.Principal.WindowsPrincipal]::new($who).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))
        }
        return $who.User.Value
    } finally { $who.Dispose() }
}

function Check-State {
    $found = Get-Roots
    Assert-Fact ($found[0] -eq $program -and $found[1] -eq $data)
    Assert-Fact ((Get-Entry $program) -eq 'directory' -and (Get-Entry $data) -eq 'directory')
    $record = Read-Object "$data\install-state.json"
    Assert-Fact ($record.schemaVersion -eq 1 -and $record.installed -is [bool] -and $record.installed)
    Assert-Fact ($record.mode -eq $expected.mode -and $record.installationId -ceq $expected.id -and $record.version -ceq $expected.version)
    Assert-Fact ((Get-LocalPath $record.installRoot) -eq $program -and (Get-LocalPath $record.dataRoot) -eq $data)
    if (!$personal -and $record.Contains('listenUrl')) { return $record.listenUrl }
}

function Get-Digest {
    $path = "$program\deployment\bootstrap\Uninstall-RelaxKonOS.ps1"
    if (-not (Get-Entry $path)) { return '' }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash((Read-Bounded $path))).Replace('-','') }
    finally { $sha.Dispose() }
}

function New-Row([string] $kind, [string] $path) {
    return @{ kind = $kind; path = $path; volume = $path.Substring(0,2).ToUpperInvariant() }
}

function Get-Configuration {
    $source = $false
    $retained = $null
    try {
        $folders = @("$program\versions\$($expected.version)", $active, "$program\runtime", $program)
        if ($personal) { $folders = @("$program\versions\$($expected.version)") }
        foreach ($folder in $folders) {
            $entry = Get-Entry "$folder\server\appsettings.host.json"
            if ($entry -eq 'directory') { $source = $null; break }
            if ($entry -eq 'file') { $source = $true; break }
        }
    } catch { $source = $null }
    try {
        $entry = Get-Entry "$data\deployment\appsettings.host.json"
        if ($entry -ne 'directory') { $retained = $entry -eq 'file' }
    } catch { }
    return @{ source = $source; retained = $retained }
}

function Test-RecoveryScope {
    try { return $null -eq (Get-Entry "$data\deployment\.purge-sqlite" $true) }
    catch { return $null }
}

function Test-InvalidLedgerPath {
    foreach ($suffix in @('', '-wal', '-shm', '-journal')) {
        $entry = Get-Entry "$data\server\relaxkonos.db$suffix" $true
        if ($null -eq $entry -and $suffix) { continue }
        if ($entry -ne 'file') { return $true }
    }
    return $false
}

function Test-PersonalNginxRemoval {
    if (!$personal) { return $false }
    $path = "$env:ProgramFiles\RelaxKonOS-Personal\$sid\webserver"
    $kind = Get-Entry $path $true
    if ($null -eq $kind) { return $false }
    if ($kind -ne 'directory') { return $true }
    foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($path)) {
        $name = [IO.Path]::GetFileName($entry)
        if ($name.StartsWith('nginx-removing-', [StringComparison]::OrdinalIgnoreCase) -or
            $name.StartsWith('.removing-', [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}
function Test-RetainedDirectory([string] $path) {
    $kind = Get-Entry $path $true
    return $null -ne $kind -and ($kind -ne 'directory' -or
        [Linq.Enumerable]::Any([IO.Directory]::EnumerateFileSystemEntries($path)))
}
function Test-ProxyArtifacts([string] $base) {
    $archive = $false
    $seal = $false
    foreach ($name in 'Proxy\state','Proxy\config','Proxy\state\inbound','Proxy\config\inbound') {
        $path = [IO.Path]::Combine($base,$name)
        $kind = Get-Entry $path $true
        if ($null -eq $kind) { continue }
        if ($kind -ne 'directory') { return $true }
        foreach ($child in [IO.Directory]::EnumerateFileSystemEntries($path)) {
            $leaf = [IO.Path]::GetFileName($child)
            if ($leaf -like 'proxy-server.receipts*') {
                if ((Get-Entry $child $true) -ne 'file') { return $true }
                if ($name -eq 'Proxy\state\inbound' -and $leaf -eq 'proxy-server.receipts' -and !$archive) { $archive = $true }
                elseif ($name -eq 'Proxy\config\inbound' -and $leaf -eq 'proxy-server.receipts.seal' -and !$seal) { $seal = $true }
                else { return $true }
            }
            if ($leaf -in @('proxy-operations.json.new','mihomo-version-probe.pending') -or
                ($name -ne 'Proxy\state' -and $leaf -eq 'mihomo-runtime.json') -or
                $leaf -like 'proxy-server.protected*' -or $leaf -like 'proxy-server.head*' -or
                $leaf -like 'proxy-tun-recovery.json*' -or $leaf -like 'mihomo-publication.protected*' -or
                $leaf -like '*.publication' -or $leaf -like 'active.yaml*' -or $leaf -like '.apply-*' -or
                $leaf -like 'backup-*.yaml') { return $true }
        }
    }
    return $archive -ne $seal
}
function Test-ComposeMaterial([string] $path) {
    $entry = Get-Entry $path $true
    if ($null -eq $entry) { return $false }
    if ($entry -ne 'directory') { return $true }
    foreach ($child in [IO.Directory]::EnumerateFileSystemEntries($path)) {
        $leaf = [IO.Path]::GetFileName($child)
        if ($leaf -ceq 'stack-operations.json') {
            if ((Get-Entry $child $true) -ne 'file') { return $true }
        } elseif ($leaf -cin @('managed', 'preview')) {
            if ((Get-Entry $child $true) -ne 'directory' -or
                [Linq.Enumerable]::Any([IO.Directory]::EnumerateFileSystemEntries($child))) { return $true }
        } else { return $true }
    }
    return $false
}

function Test-ShareOverlap([string] $folder, [string] $root) {
    if ($folder.Length -gt 4096 -or $folder -notmatch '^[a-z]:\\' -or $folder.Substring(2).Contains(':')) { return $false }
    $left = [IO.Path]::GetFullPath($folder).TrimEnd('\') + '\'
    $right = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
    return $left.StartsWith($right, [StringComparison]::OrdinalIgnoreCase) -or $right.StartsWith($left, [StringComparison]::OrdinalIgnoreCase)
}

function Add-ActiveShareConflicts([hashtable] $hits) {
    if ($personal) { return }
    try {
        $shares = Get-CimInstance -Namespace root/Microsoft/Windows/SMB -ClassName MSFT_SmbShare -Property Name,Path,ShareType,Special,ScopeName,Temporary -OperationTimeoutSec 2 -ErrorAction Stop |
            Select-Object -First 256
        foreach ($share in $shares) {
            if ($null -eq $share.ShareType -or $share.ShareType -ne 0 -or !$share.Path) { continue }
            if ($share.Special -and $share.Temporary -eq $false -and $share.ScopeName -eq '*' -and
                $share.Name -match '^[A-Za-z]\$$' -and $share.Path -eq ($share.Name.Substring(0,1) + ':\')) { continue }
            if (Test-ShareOverlap $share.Path $program) { $hits.program = $true }
            if (Test-ShareOverlap $share.Path $data) { $hits.data = $true }
        }
    } catch { } # Only positive evidence is conclusive at preview time.
}

function Get-ShareConflicts {
    $hits = @{ program = $null; data = $null }
    if ($personal) { return $hits }
    Add-ActiveShareConflicts $hits
    try {
        $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Services\LanmanServer\Shares')
        if (!$key) { return $hits }
        try {
            if ($key.ValueCount -gt 256) { return $hits }
            foreach ($name in $key.GetValueNames()) {
                if ($key.GetValueKind($name) -ne 'MultiString') { continue }
                $paths = @($key.GetValue($name) | Where-Object { $_ -match '^Path=' })
                if ($paths.Count -ne 1) { continue }
                $folder = $paths[0].Substring(5)
                if (Test-ShareOverlap $folder $program) { $hits.program = $true }
                if (Test-ShareOverlap $folder $data) { $hits.data = $true }
            }
        } finally { $key.Dispose() }
    } catch { } # A registry error must not discard a known active conflict.
    return $hits
}

function Test-OfflinePolicy($machine) {
    $policy = $machine.OpenSubKey('SOFTWARE\RelaxKonOS')
    try { if ($policy -and $policy.GetValueNames() -contains 'InboundRecovery') { return $true } }
    finally { if ($policy) { $policy.Dispose() } }
    $policy = $machine.OpenSubKey('SOFTWARE\Policies\RelaxKonOS')
    try { return $null -ne $policy -and $policy.GetValueNames() -contains 'SubscriptionRefresh' }
    finally { if ($policy) { $policy.Dispose() } }
}
function Get-Blockers {
    $offlineJobBlocked = $null
    if (-not $personal) {
        try {
            $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
            try {
                $offlineJobBlocked = Test-OfflinePolicy $machine
            } finally { $machine.Dispose() }
        } catch { $offlineJobBlocked = $null }
    }
    function Get-GuardianBusy([string] $file) {
        if ($personal) { return $null }
        try {
            $path = "$data\guardian\$file"
            $snapshot = Get-Entry $path
            if ($file -eq 'scripts.json') {
                $journal = Get-Entry "$data\guardian\script-claims.db"
                $key = Get-Entry "$data\guardian\script-claims.key"
                $incomplete = ($journal -ne 'file' -or $key -ne 'file') -and ($snapshot -or $journal -or $key)
            } else { $incomplete = $false }
            if (!$snapshot) {
                if ($incomplete) { return $null }
                return $false
            }
            $raw = [Text.UTF8Encoding]::new($false,$true).GetString((Read-Bounded $path)).TrimStart([char]0xfeff)
            Assert-Fact ($raw.TrimStart().StartsWith('['))
            $tasks = ConvertFrom-Json -InputObject $raw -ErrorAction Stop
            Assert-Fact ($null -ne $tasks -or $raw -match '^\s*\[\s*\]\s*$')
            foreach ($task in $tasks) {
                if ($file -eq 'workloads.json' -or $task.state -cnotin @('cancelled','succeeded','failed','timedOut','interrupted')) {
                    return $true
                }
            }
            if ($incomplete) { return $null }
            return $false
        } catch { return $null }
    }
    $workloads = Get-GuardianBusy 'workloads.json'
    $scriptsBusy = Get-GuardianBusy 'scripts.json'
    try {
        $blocked = (Test-RetainedDirectory "$data\server\managed-certificates") -or
            (Test-RetainedDirectory "$data\webserver") -or (Test-PersonalNginxRemoval) -or
            (Test-RetainedDirectory "$data\server\application-deployments") -or
            (Test-RetainedDirectory "$data\server\backup-recovery") -or
            (Test-RetainedDirectory "$data\server\tunnels\frp") -or
            (Test-RetainedDirectory "$data\server\tunnels\recovery") -or
            (Test-RetainedDirectory "$data\server\runtimes\frp\frps") -or
            (Test-RetainedDirectory "$data\privileged-runtimes\frp") -or
            (Test-RetainedDirectory "$data\runtimes\frp") -or
            (Test-RetainedDirectory "$data\Proxy\config\profiles") -or
            $null -ne (Get-Entry "$data\databases" $true) -or
            $null -ne (Get-Entry "$data\server\databases" $true) -or
            $null -ne (Get-Entry "$data\managed-mihomo") -or
            (Test-ProxyArtifacts $data) -or
            $null -ne (Get-Entry "$data\server\deployment\pending-transaction.json") -or
            $null -ne (Get-Entry "$data\deployment\pending-transaction.json") -or
            $null -ne (Get-Entry "$data\server\tunnels\frpc-publication.journal.json") -or
            (Test-ComposeMaterial "$data\compose") -or (Test-ComposeMaterial "$data\docker-compose") -or
            (Test-InvalidLedgerPath)
    } catch { $blocked = $null }
    try {
        $nested = $false
        foreach ($base in @($data, "$data\server")) {
            if ($null -ne (Get-Entry "$base\managed-mihomo" $true) -or
                $null -ne (Get-Entry "$base\Proxy\state\mihomo-runtime.json" $true) -or
                $null -ne (Get-Entry "$base\Proxy\engines\mihomo" $true)) {
                $nested = $true
                break
            }
        }
    } catch { $nested = $null }
    $registered = $null
    if (-not $personal) {
        try {
            $services = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Services')
            try { $registered = [bool]($services.GetSubKeyNames() -match '^RelaxKonOSComponent-SingBox-') }
            finally { if ($services) { $services.Dispose() } }
        } catch { $registered = $null }
    }
    try {
        $cleanupPending = $null -ne (Get-Entry "$data\server\deployment\pending-transaction.json") -or
            $null -ne (Get-Entry "$data\deployment\pending-transaction.json")
    } catch { $cleanupPending = $null }
    $shares = Get-ShareConflicts
    return @{ programShareConflict = $shares.program; dataShareConflict = $shares.data
        offlineJobBlocked = $offlineJobBlocked; cleanupPending = $cleanupPending; proxyServerRegistered = $registered; guardianWorkloads = $workloads; guardianScriptsBusy = $scriptsBusy; dataBlocked = $blocked; nestedMihomo = $nested }
}

function Get-Active {
    $current = "$program\current"
    $entry = Get-Entry $current $true
    Assert-Fact ($entry -ne 'file')
    if ($entry -ne 'link') { return $current }
    $dest = Get-LocalPath ([string](Get-Item -LiteralPath $current -Force).Target)
    Assert-Fact ($dest -eq "$program\versions\$($expected.version)" -and (Get-Entry $dest) -eq 'directory')
    return $dest
}

function Get-Links {
    $seen = 'None'
    $folders = @($program, "$program\runtime", $active)
    if ((Get-Entry "$program\versions") -eq 'directory') {
        foreach ($dir in [IO.Directory]::EnumerateDirectories("$program\versions")) {
            Assert-Fact ($folders.Count -lt 64)
            $folders += $dir
        }
    }
    foreach ($dir in $folders) {
        $link = "$dir\server\data"
        if ((Get-Entry $link $true) -ne 'link') { continue }
        $dest = Get-LocalPath ([string](Get-Item -LiteralPath $link -Force).Target)
        if ($dest -ne "$data\server") {
            if ($dest.StartsWith($data + '\', [StringComparison]::OrdinalIgnoreCase) -and (Get-Entry $dest) -eq 'directory') { return 'Foreign' }
            return 'Unknown'
        }
        if ((Get-Entry $dest) -ne 'directory') { return 'Broken' }
        $seen = 'Expected'
    }
    return $seen
}

function Test-IntegrationRegistration($kind, $payload, $cmd, $account, $data, $listenUrl) {
    $owner = if ($kind -in 'Guardian','Helper') { 'LocalSystem' } else { 'NT AUTHORITY\LocalService' }
    if ($account -isnot [string] -or $account -ne $owner -or $cmd -isnot [string]) { return $false }
    $argument = switch ($kind) {
        'Guardian' { '--config "' + $data + '\guardian\guardian.json"' }
        'Helper' { '--windows-service --config "' + $data + '\privileged-helper\helper.json"' }
        'Server' {
            $uri = $null
            if ($listenUrl -isnot [string] -or ![Uri]::TryCreate($listenUrl, 'Absolute', [ref]$uri) -or
                $uri.Scheme -notin 'http','https') { return $false }
            '--urls "' + $uri.AbsoluteUri.TrimEnd('/') + '"'
        }
        'CertificateRenewalService' { 'certificate-renewal-worker' }
        'TunnelWatch' { 'tunnel-watch-worker' }
        'SubscriptionRefreshService' { 'subscription-refresh-worker' }
        'ProxyExpiry' { 'proxy-expiry-worker' }
        default { return $false }
    }
    return $cmd -ceq ('"' + $payload + '" ' + $argument)
}

function Read-Integration([string] $kind, [string] $name, [string] $suffix) {
    $row = @{ kind = $kind; installed = $null; associated = $null; running = $null }
    try {
        if ($kind -eq 'Startup') {
            $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run', $false)
            if ($null -eq $key) { $row.installed = $false; return $row }
            try { $cmd = $key.GetValue('RelaxKonOSPersonal', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
            finally { $key.Dispose() }
            $row.installed = $null -ne $cmd
            if ($row.installed -and $cmd -is [string] -and $cmd.EndsWith('"' + $program + '\Start-PersonalServer.ps1"', [StringComparison]::OrdinalIgnoreCase)) {
                $row.associated = $true
            }
        } elseif ($personal) {
            $record = Read-Object "$data\runtime.json"
            Assert-Fact ($record.pid -is [long] -and $record.pid -gt 0)
            Assert-Fact ($record.executable -eq "$program\versions\$($expected.version)\$suffix" -and (Get-Entry $record.executable) -eq 'file')
            $process = [Diagnostics.Process]::GetProcessById([int]$record.pid)
            try {
                $exe = $process.MainModule.FileName
                Assert-Fact ($exe -eq "$program\versions\$($expected.version)\$suffix" -and $exe -eq $record.executable)
                Assert-Fact ($process.StartTime.ToUniversalTime().ToString('O') -ceq $record.startedAtUtc)
                $row.installed = $true
                $row.associated = $true
                $row.running = -not $process.HasExited
            } finally { $process.Dispose() }
        } else {
            $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SYSTEM\CurrentControlSet\Services\$name", $false)
            if ($null -eq $key) { $row.installed = $false; return $row }
            try {
                $cmd = $key.GetValue('ImagePath', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                $account = $key.GetValue('ObjectName', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            }
            finally { $key.Dispose() }
            $service = Get-Service -Name $name -ErrorAction Stop
            try {
                $row.installed = $true
                if ($service.Status -eq 'Running') { $row.running = $true }
                if ($service.Status -eq 'Stopped') { $row.running = $false }
            } finally { $service.Dispose() }
            if ($cmd -is [string] -and $cmd -match '^"([^"]+)"(?:\s|$)') {
                $exe = Get-LocalPath $Matches[1]
                $payload = if ($kind -eq 'Guardian') { "$program\guardian-service\$($expected.version)\$suffix" }
                    else { "$program\versions\$($expected.version)\$suffix" }
                if ((Test-IntegrationRegistration $kind $payload $cmd $account $data $serviceUrl) -and
                    (Get-Entry $exe) -eq 'file') {
                    $row.associated = $true
                }
            }
        }
    } catch { }
    return $row
}

function Read-WindowsFacts {
    $personal = $expected.mode -ceq 'WindowsUser'
    Assert-Fact ($personal -or $expected.mode -ceq 'WindowsSystem')
    Assert-Fact ($expected.version -cmatch '^[0-9a-zA-Z][0-9a-zA-Z._-]{0,63}$')
    $sid = Check-Identity
    $program,$data = Get-Roots
    Assert-Fact ($program -ne $data -and -not $program.StartsWith($data + '\',[StringComparison]::OrdinalIgnoreCase) -and -not $data.StartsWith($program + '\',[StringComparison]::OrdinalIgnoreCase))
    $serviceUrl = Check-State
    $scope = Test-RecoveryScope
    $active = Get-Active
    $hash = Get-Digest
    $payload = ((Get-Entry "$program\versions") -eq 'directory' -or $null -ne (Get-Entry "$program\current" $true) -or
        (Get-Entry "$program\server\RelaxKonOS.Server.exe") -eq 'file' -or
        (Get-Entry "$program\guardian\RelaxKonOS.Guardian.Agent.exe") -eq 'file' -or
        (Get-Entry "$program\privileged-helper\RelaxKonOS.PrivilegedHelper.exe") -eq 'file')
    $cleanup = (Get-Entry "$program\versions\$($expected.version)\server\RelaxKonOS.Server.exe") -eq 'file'
    try { $links = Get-Links } catch { $links = 'Unknown' }
    $locations = @{ PlatformDatabase = "$data\server\relaxkonos.db"; Credentials = "$data\server\database-secrets" }
    if ($personal) {
        $locations.Deployment = "$data\compose"
        $locations.Proxy = "$data\Proxy"
        $locations.Helper = "$env:ProgramFiles\RelaxKonOS-Personal\$sid\helper.json"
    } else {
        $locations.Deployment = "$data\docker-compose"
        $locations.Proxy = "$env:ProgramData\RelaxKonOS\Proxy"
        $locations.Helper = "$data\privileged-helper\helper.json"
    }
    if ($payload) { $locations.Program = $program }
    $configuration = Get-Configuration
    $blockers = Get-Blockers
    $resources = @()
    $unverified = @()
    $locations.PlatformDatabase = @($locations.PlatformDatabase, "$data\server\event-alerts.db")
    if (!$personal) { $locations.PlatformDatabase += @("$data\guardian\workload-events.db", "$data\guardian\script-claims.db", "$data\guardian\workload-runs.db") }
    $logs = if ($personal) { "$data\logs" } else { "$data\logs\runtime" }
    foreach ($item in @(
        if (!$personal) { @{ kind = 'Credentials'; path = "$data\guardian\script-claims.key"; type = 'file' } }
        @{ kind = 'Certificate'; path = "$data\server\certificates\bootstrap.pfx"; type = 'file' },
        @{ kind = 'Certificate'; path = "$data\server\managed-certificates"; type = 'directory' },
        @{ kind = 'Audit'; path = "$data\server\security-audit.db"; type = 'file' },
        @{ kind = 'Audit'; path = $logs; type = 'directory' }
    )) {
        try {
            $entry = Get-Entry $item.path
            if ($entry -eq $item.type) { $resources += New-Row $item.kind $item.path }
            elseif ($entry) { $unverified += $item.kind }
        } catch { $unverified += $item.kind }
    }
    foreach ($key in $locations.Keys) {
        foreach ($location in @($locations[$key])) {
            try {
                $entry = Get-Entry $location
                $type = if ($key -in @('PlatformDatabase', 'Helper')) { 'file' } else { 'directory' }
                if ($entry -eq $type) { $resources += New-Row $key $location }
                elseif ($entry) { $unverified += $key }
            } catch { $unverified += $key }
        }
    }
    $proxy = $locations.Proxy
    try {
        $marker = Get-Entry "$proxy\state\mihomo-runtime.json"
        Assert-Fact ($marker -ne 'directory')
        $remnants = $marker -eq 'file'
        foreach ($path in @("$proxy\engines\mihomo", ([IO.Path]::Combine([IO.Path]::GetDirectoryName($proxy),'managed-mihomo')))) {
            if ($remnants) { break }
            $entry = Get-Entry $path
            Assert-Fact ($entry -ne 'file')
            $remnants = $entry -eq 'directory'
        }
    } catch { $remnants = $null }
    $integrations = @(
        Read-Integration 'Server' 'RelaxKonOSServer' 'server\RelaxKonOS.Server.exe'
        if ($personal) {
            Read-Integration 'Startup' '' ''
        } else {
            Read-Integration 'CertificateRenewalService' 'RelaxKonOSCertificateRenewal' 'server\RelaxKonOS.Server.exe'
            Read-Integration 'TunnelWatch' 'RelaxKonOSTunnelWatch' 'server\RelaxKonOS.Server.exe'
            Read-Integration 'SubscriptionRefreshService' 'RelaxKonOSSubscriptionRefresh' 'server\RelaxKonOS.Server.exe'
            Read-Integration 'ProxyExpiry' 'RelaxKonOSProxyExpiry' 'server\RelaxKonOS.Server.exe'
            Read-Integration 'Guardian' 'RelaxKonOSGuardian' 'RelaxKonOS.Guardian.Agent.exe'
            Read-Integration 'Helper' 'RelaxKonOSPrivilegedHelper' 'privileged-helper\RelaxKonOS.PrivilegedHelper.exe'
        }
    )
    Assert-Fact ([object]::Equals($serviceUrl, (Check-State)))
    Assert-Fact ((Check-Identity) -eq $sid -and (Get-Active) -eq $active -and (Get-Digest) -eq $hash)
    if ($links -ne 'Unknown') { Assert-Fact ((Get-Links) -eq $links) }
    Assert-Fact ([object]::Equals($scope, (Test-RecoveryScope)))
    $after = Get-Configuration
    $currentBlockers = Get-Blockers
    foreach ($key in $blockers.Keys) { Assert-Fact ([object]::Equals($blockers[$key], $currentBlockers[$key])) }
    Assert-Fact ($after.source -eq $configuration.source -and $after.retained -eq $configuration.retained)
    return @{ mode = $expected.mode; id = $expected.id; version = $expected.version
        windowsConfiguration = $configuration
        unverified = @($unverified | Sort-Object -Unique); truncated = $false
        programShareConflict = $blockers.programShareConflict; dataShareConflict = $blockers.dataShareConflict
        cleanupPending = $blockers.cleanupPending
        offlineJobBlocked = $blockers.offlineJobBlocked
        proxyServerRegistered = $blockers.proxyServerRegistered
        guardianWorkloads = $blockers.guardianWorkloads; guardianScriptsBusy = $blockers.guardianScriptsBusy
        dataBlocked = $blockers.dataBlocked; nestedMihomo = $blockers.nestedMihomo
        mounted = $null; deployment = $null; integrations = $integrations
        roots = @((New-Row 'Data' $data), (New-Row 'Program' $program)); resources = $resources
        engine = $hash; cleanup = $cleanup; manifest = $scope; remnants = $remnants; payload = $payload; junction = $links }
}
