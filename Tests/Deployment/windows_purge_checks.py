"""Windows PowerShell + built apphost. Exercise preflight and pipes only, never run the uninstaller."""
import argparse
import json
import uuid
from contextlib import contextmanager
import os
from pathlib import Path
import runpy
import shutil
import sqlite3
import subprocess
import tempfile
import time

repository = Path(__file__).resolve().parents[2]
build = repository / 'RelaxKonOS.Server/bin/Debug/net10.0'
bootstrap = repository / 'deployment/bootstrap/Uninstall-RelaxKonOS.ps1'
parser = argparse.ArgumentParser()
parser.add_argument('--bundle', type=Path, help='Root of a trusted Windows Server build from this checkout.')
bundle = parser.parse_args().bundle
if bundle:
    build = bundle.resolve()/'payload/windows/server'
    engine = bundle.resolve()/'deployment/bootstrap/Uninstall-RelaxKonOS.ps1'
    assert engine.read_bytes() == bootstrap.read_bytes(), "Uninstall engine differs from this checkout"
    bootstrap = engine
assert (build / 'RelaxKonOS.Server.exe').is_file(), 'Build RelaxKonOS.Server first.'

script = r"""
$ErrorActionPreference = 'Stop'
$tokens = $errors = $null
$parser = [Management.Automation.Language.Parser]
$ast = $parser::ParseFile($env:RK_TEST_BOOTSTRAP, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Invalid uninstall script' }
$guard = @($ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $n.Name -in @('Assert-PurgeSafety','Assert-PurgePaths')}, $false))
if ($guard.Count -ne 2 -or $ast.ParamBlock.Parameters.Name.VariablePath.UserPath -contains 'AllowNestedDataPurge') {
    throw 'Missing purge gate or unsafe override.'
}
foreach ($function in $guard) { . ([scriptblock]::Create($function.Extent.Text)) }
$activePayload = (Get-Location).Path
$DataRoot = Join-Path $activePayload 'data'
$RemoveData = $env:RK_TEST_PURGE -eq 'true'
$selectedComponents = @('mihomo')
try { Assert-PurgeSafety }
catch {
    if ($_.Exception.Message -like '*retained Mihomo files*' -or
        $_.Exception.Message -like '*unresolved proxy ownership*') { exit 68 }
    if ($_.Exception.Message -like '*retained database storage*') { exit 67 }
    if ($_.Exception.Message -like 'purge-blocked *. Data was preserved.') {
        if ($env:RK_EXPECTED_BLOCKERS -and $_.Exception.Message -cne "purge-blocked $env:RK_EXPECTED_BLOCKERS. Data was preserved.") { throw }
        exit 66
    }
    throw
}
exit 0
"""


def verify(delete, expected, blockers=""):
    env = dict(os.environ, RK_TEST_BOOTSTRAP=str(bootstrap), RK_TEST_PURGE=str(delete).lower(), RK_EXPECTED_BLOCKERS=blockers)
    check = subprocess.run(['powershell.exe', '-NonInteractive', '-NoProfile', '-Command', script],
                           env=env, cwd=root, timeout=25)
    assert check.returncode == expected, (delete, expected, check.returncode)


def verify_personal_pipe():
    # Extract just the wire protocol. All platform actions are local fixture
    # functions, including the late write between programs and data.
    exercise = r"""
$ErrorActionPreference = 'Stop'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($env:RK_TEST_BOOTSTRAP,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw 'Invalid bootstrap.' }
foreach ($name in @('Read-PlanLine','Assert-PlanReceipt','Invoke-RemovalPlan','Get-FileStamp','Clear-RetryGrant','Read-RetryGrant','Save-RetryGrant')) {
    $definition = $ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $node.Name -eq $name}, $true)
    . ([scriptblock]::Create($definition.Extent.Text))
}
$dir = (Get-Location).Path
$marker = Join-Path $dir 'data\server\module-management\package-startup.json'
$revision = 'b' * 64
$choice = 'absent'
$Mode = 'windowsUser'
$KeepGuardian = $false
$InstallRoot = Join-Path $dir 'server'
$DataRoot = Join-Path $dir 'data'
$grantPath = Join-Path $InstallRoot 'uninstall-retry.dpapi'
$folder = Join-Path $DataRoot 'server\deployment'
[IO.Directory]::CreateDirectory($folder) | Out-Null
$local = Join-Path $folder 'component-cleanup.json'
[IO.File]::WriteAllText($local,'test')
$initialInstallation = 'initial'
function Get-InstallationStamp { return $initialInstallation }
function Get-PhysicalDirectory([string] $Path) { if ($Path -ne $folder) { throw 'Wrong directory.' } }
function Assert-MaintenanceScope { if ($componentBatch -notin @('nginx,frp','mihomo')) { throw 'Wrong batch.' } }
function Invoke-ManagedComponentCleanup { $calls.Add('components'); return ('cleanup-ok ' + (Get-FileStamp $local)) }
function Complete-Maintenance($confirmation) {
    $calls.Add('verify')
    if ($confirmation -cne ('cleanup-ok ' + (Get-FileStamp $local)) -or $case -eq 'invalid') { throw 'Unverified batch.' }
}
function Stop-PlatformWrites { $calls.Add('freeze') }
function Get-RemovalRevision { $calls.Add('revision'); return $revision }
function Assert-IndependentRemoval { $calls.Add('independence') }
function Assert-RemovalScope([string] $Step) {
    if ($Step -notin @('data','programs')) { throw 'Out of scope.' }
    if ($case -eq 'preapproval' -and $Step -eq 'programs') {
        [IO.Directory]::Move($materials, (Join-Path $dir 'temporarily-moved'))
        [IO.Directory]::CreateDirectory($materials) | Out-Null
    }
}
function Remove-PlatformPrograms {
    $calls.Add('programs')
    if ($case -eq 'cancel') { throw 'Fixture declined authorization.' }
    if ($case -eq 'late') { [IO.File]::WriteAllText($marker, 'fixture') }
    if ($case -eq 'content') { [IO.File]::AppendAllText((Join-Path $dir 'data\server\module-management\state.json'), ' ') }
    if ($case -eq 'replaced') {
        [IO.Directory]::Move($materials, (Join-Path $dir 'original-materials'))
        [IO.Directory]::CreateDirectory($materials) | Out-Null
    }
}
function Remove-PlatformData { $calls.Add('data') }
$materials = Join-Path $dir 'data\server\managed-certificates'
[IO.Directory]::CreateDirectory($materials) | Out-Null
foreach ($case in @('retain','batch','invalid','resume','preapproval','retry-program','cancel','delete','replaced','content','late','blocked')) {
    $retryEligible = $case -in @('invalid','resume','preapproval','retry-program','cancel','late')
    $businessTargets = @()
    $businessSelection = 'none'
    $componentBatch = if ($case -in @('invalid','resume')) { 'mihomo' } elseif ($case -eq 'batch') { 'nginx,frp' } else { 'none' }
    $ResumePlan = if ($case -in @('resume','retry-program')) { $r.planId }
    $RemoveData = $case -ne 'retain'
    $retention = if ($RemoveData) { 'delete' } else { 'retain' }
    $calls = [Collections.Generic.List[string]]::new()
    $records = [Collections.Generic.List[string]]::new()
    $driver = [Diagnostics.Process]::new()
    $start = $driver.StartInfo
    $start.FileName = Join-Path $dir 'server\RelaxKonOS.Server.exe'
    $start.WorkingDirectory = $dir
    $start.Arguments = 'coordinate-user-uninstall ' + $revision + ' ' + $retention + ' absent "' + $dir + '\server" "' + $dir + '\data" ' + $componentBatch + ' none'
    if ($ResumePlan) { $start.Arguments = $start.Arguments.Replace('coordinate-user-', 'resume-user-') }
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    if (-not $driver.Start()) { throw 'Could not start fixture.' }
    $failure = $null
    try {
        Invoke-RemovalPlan $driver | ForEach-Object { $records.Add($_) }
    } catch { $failure = $_.Exception.Message }
    finally {
        if (-not $driver.HasExited) { $driver.Kill(); $driver.WaitForExit() }
        $driver.Dispose()
    }
    if ($records.Count -ne 1 -or -not $records[0].StartsWith('uninstall-execution ')) {
        throw "Missing receipt for $case ($failure)"
    }
    $r = $records[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
    $expected = 'freeze revision independence programs'
    if ($case -in @('delete','retry-program')) { $expected += ' data' }
    if ($case -eq 'preapproval') { $expected = 'freeze revision independence' }
    if ($case -eq 'resume') { $expected = 'freeze revision independence verify programs data' }
    if ($case -eq 'batch') { $expected = 'freeze revision independence components verify programs data' }
    if ($case -eq 'invalid') { $expected = 'freeze revision independence components verify' }
    if ($case -eq 'blocked') { $expected = 'freeze revision' }
    if (($calls -join ' ') -cne $expected) { throw "Unexpected actions for $case ($calls) ($failure)" }
    switch ($case) {
        'resume' {
            if ($failure -or -not $r.succeeded -or $r.completed[3].status -cne 'SkippedAlreadyCompleted' -or
                $r.planId -cne $ResumePlan -or [IO.File]::Exists($grantPath)) { throw 'Retry replayed maintenance or retained its grant.' }
        }
        'invalid' {
            $ResumePlan = $r.planId
            $good = [IO.File]::ReadAllBytes($grantPath)
            [void](Read-RetryGrant)
            foreach ($change in @('proof','revision','grant','id')) {
                if ($change -eq 'proof') { [IO.File]::WriteAllText($local,'altered') }
                if ($change -eq 'revision') { $revision = 'f' * 64 }
                if ($change -eq 'id') { $ResumePlan = 'uplan-' + 'f' * 32 }
                if ($change -eq 'grant') { [IO.File]::WriteAllText($grantPath,'invalid') }
                $rejected = $false
                try { [void](Read-RetryGrant) } catch { $rejected = $true }
                if (-not $rejected) { throw "Trusted changed $change" }
                [IO.File]::WriteAllBytes($grantPath,$good)
                [IO.File]::WriteAllText($local,'test')
                $revision = 'b' * 64
                $ResumePlan = $r.planId
            }
            if ($failure -ne 'Unverified batch.' -or $r.failed[0].stage -ne 'VerifyComponentReceipts' -or
                $r.notExecuted.Count -ne 2) { throw 'Invalid receipt advanced.' }
        }
        'preapproval' {
            if ($failure -ne 'Platform purge safety changed.' -or $r.failed[0].targetId -cne 'platform.binaries' -or
                $r.failed[0].errorCode -ne 'uninstall.user_purge_drift' -or ![IO.File]::Exists($grantPath)) {
                throw 'Expected grant before first personal program removal.'
            }
            [IO.Directory]::Delete($materials, $false)
            [IO.Directory]::Move((Join-Path $dir 'temporarily-moved'), $materials)
        }
        'retry-program' {
            if ($failure -or !$r.succeeded -or $r.planId -cne $ResumePlan -or [IO.File]::Exists($grantPath) -or
                $r.completed[3].status -cne 'Completed') { throw 'Incorrect personal program retry.' }
        }
        'cancel' {
            if ([IO.File]::Exists($grantPath)) { throw 'Unsafe grant after program approval.' }
            if ($failure -ne 'Fixture declined authorization.' -or $r.failed[0].targetId -ne 'platform.binaries' -or
                $r.notExecuted[0].targetId -ne 'platform.data') { throw 'Cancellation did not stop data cleanup.' }
        }
        { $_ -in @('late', 'replaced', 'content') } {
            if ([IO.File]::Exists($grantPath)) { throw 'Unsafe grant after program removal.' }
            if ($failure -ne 'Platform purge safety changed.' -or $r.failed[0].errorCode -ne 'uninstall.user_purge_drift') {
                throw 'Missing personal purge drift receipt.'
            }
        }
        'blocked' {
            if ($failure -ne 'Stopped platform data failed verification.' -or
                $r.failed[0].stage -ne 'ReverifyPlanRevision') { throw 'Missing post-stop refusal.' }
        }
        default { if ($failure -or -not $r.succeeded) { throw "Incomplete fixture $case" } }
    }
}
"""
    env = dict(os.environ, RK_TEST_BOOTSTRAP=str(bootstrap))
    # Let Windows PowerShell discover its own built-in utility modules even
    # when the Python runner was launched by PowerShell 7.
    env.pop('PSMODULEPATH', None)
    marker = root/'data/server/module-management/package-startup.json'
    assert not marker.exists()
    state = marker.with_name('state.json')
    original = state.read_bytes()
    stamp = state.stat()
    result = subprocess.run(['powershell.exe', '-NonInteractive', '-NoProfile', '-Command', exercise],
                            cwd=root, env=env, timeout=60)
    assert result.returncode == 0 and marker.read_bytes() == b'fixture'
    assert os.path.samestat(stamp, state.stat()) and state.read_bytes() == original + b' '
    state.write_bytes(original)
    marker.unlink()
    (root/'original-materials').rmdir()
    (root/'data/server/managed-certificates').rmdir()
    print('PASS personal pre-approval purge refusal and retry, no grant after cancellation or program removal')
    print('PASS personal retry across processes, one-use grant, changed proof, revision, plan and protected bytes rejected')
    print('PASS personal coordinator pipe with simulated actions: retain, cancellation, purge, in-place ledger update, late and post-stop refusal')


@contextmanager
def isolated_payload():
    directory = tempfile.TemporaryDirectory(prefix='rk purge ')
    try:
        yield directory.name
    finally:
        # A short-lived image mapping can outlive the last PowerShell probe.
        for attempt in range(21):
            try:
                directory.cleanup()
                break
            except PermissionError as error:
                if error.winerror != 32 or attempt == 20:
                    raise
                time.sleep(0.1)


with isolated_payload() as temporary:
    root = Path(temporary)
    (root/'server').mkdir()
    for pattern in ('*.dll', 'RelaxKonOS.Server.exe', 'RelaxKonOS.Server.*json'):
        for file in build.glob(pattern):
            shutil.copyfile(file, root/'server'/file.name)
    for library in (build/'runtimes').glob('win-*/native/e_sqlite3.dll'):
        target = root/'server'/library.relative_to(build)
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(library, target)
    server = root/'data/server'
    server.mkdir(parents=True)
    base = [root/'server/RelaxKonOS.Server.exe', '--contentRoot', root/'server']
    runtime = json.loads((root/'server/RelaxKonOS.Server.runtimeconfig.json').read_bytes())
    assert runtime['runtimeOptions']['configProperties']['RelaxKonOS.CertificateRenewalService'] is True
    assert runtime['runtimeOptions']['configProperties']['RelaxKonOS.SubscriptionRefreshService'] is True
    assert runtime['runtimeOptions']['configProperties']['RelaxKonOS.InboundRecoveryPolicy'] is True
    assert runtime['runtimeOptions']['configProperties']['RelaxKonOS.TunnelWatchService'] is True
    assert runtime['runtimeOptions']['configProperties']['RelaxKonOS.DockerServiceAndApiWatch'] is True
    assert runtime['runtimeOptions']['configProperties']['RelaxKonOS.GuardianHeartbeat'] is True
    for command in ('tunnel-watch-worker', 'subscription-refresh-worker', 'subscription-refresh-once', 'certificate-renewal-worker', 'certificate-renewal-once'):
        for extra in ([], ['--contentRoot', str(root)]):
            probe = subprocess.run([base[0], command, *extra], cwd=root, capture_output=True, timeout=15)
            assert probe.returncode == 64 and not list(server.iterdir()) and not (root/'server/data').exists()
    print('PASS Windows worker markers present, interactive and extra-argument launches refused')
    selection = ['--maintenance=remove-managed-components', '--maintenanceDataRoot', root/'data']
    environment = dict(os.environ, DOTNET_ENVIRONMENT='Production', maintenance='remove-managed-components',
                       maintenanceComponents='mihomo', maintenanceDataRoot=str(root/'unselected'))
    for options in ([], ['--maintenance=check-component-state'], selection, [*selection, '--maintenanceComponents', ''],
                    [*selection, '--maintenanceComponents', 'mihomo,'],
                    [*selection, '--maintenanceComponents', 'mihomo', '--maintenanceComponents', 'mihomo']):
        probe = subprocess.run([*base, *options], cwd=root, env=environment, capture_output=True, timeout=15)
        assert probe.returncode == 64 and not (root/'unselected').exists() and not list(server.iterdir())
    print('PASS isolated Windows apphost refused ambient, omitted, empty, malformed and repeated selections')
    probe_script = r"""
$ErrorActionPreference = 'Stop'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($env:RK_TEST_BOOTSTRAP, [ref]$tokens, [ref]$errors)
$guard = $ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $n.Name -eq 'Assert-ComponentState'}, $false)
if ($errors.Count -or !$guard) { throw 'Missing component state check' }
. ([scriptblock]::Create($guard.Extent.Text))
$activePayload = (Get-Location).Path
$DataRoot = Join-Path $activePayload 'data'
$RemoveComponents = $env:RK_TEST_COMPONENTS
try { Assert-ComponentState }
catch {
    if ($_.Exception.Message -like 'Unresolved component transaction*') { exit 67 }
    if ($_.Exception.Message -like 'Module recovery, unreadable state*') { exit 66 }
    throw
}
if ($env:DOTNET_ENVIRONMENT -ne 'Fixture') { throw 'Preflight changed the parent environment.' }
exit 0
"""

    def component_check(expected, mode='normal', selection='frp'):
        env = dict(os.environ, DOTNET_ENVIRONMENT='Fixture', RK_TEST_BOOTSTRAP=str(bootstrap),
                   ModuleManagement__Mode=mode, RK_TEST_COMPONENTS=selection)
        result = subprocess.run(['powershell.exe', '-NonInteractive', '-NoProfile', '-Command', probe_script],
                                cwd=root, env=env, timeout=25)
        assert result.returncode == expected, result.returncode

    modules = root/'server/data/module-management'
    component_check(66)
    assert not modules.exists()
    modules.mkdir(parents=True)
    state = modules/'state.json'
    state.write_text(json.dumps(dict(serviceId=uuid.uuid4().hex, revision='fixture', enabledIds=[],
                                     policies={}, plans=[], operations=[])))
    (modules/'host.lock').touch()
    initial = (state.read_bytes(), state.stat().st_mtime_ns)
    component_check(0)
    component_check(66, 'recovery')
    ledger = modules/'package-operations.json'
    ledger.write_text('{"schemaVersion":1,"operations":[]}')
    component_check(0)
    for source in (state, modules/'host.lock', ledger):
        alias = modules/'fixture-alias'
        os.link(source, alias)
        try:
            component_check(66)
            assert alias.samefile(source)
        finally:
            alias.unlink()
    ledger.write_text('{"schemaVersion":1,"operations":[null],"operations":[]}')
    component_check(66)
    ledger.unlink()
    component_check(0)
    print('PASS component preflight refused aliased lock, policy, package ledger and duplicate fields')
    for folder in (root/'data', server):
        path = folder/'managed-mihomo'
        path.write_bytes(b'retained')
        component_check(66, selection='frp,mihomo')
        component_check(0)
        assert path.read_bytes() == b'retained' and not (server/'deployment').exists()
        path.unlink()
    print('PASS mixed selection refused before dispatch, FRP-only inspection unchanged')
    for parent in (root/'data', server):
        folder = parent/'deployment'
        folder.mkdir()
        intent = folder/'pending-transaction.json'
        intent.write_bytes(b'pending')
        component_check(67)
        assert intent.read_bytes() == b'pending'
        intent.unlink()
        folder.rmdir()
    component_check(0)
    print('PASS Windows component-only preflight preserved unresolved transactions before shutdown')
    marker = modules/'package-startup.json'
    marker.write_bytes(b'preserve')
    component_check(66)
    blocked = subprocess.run([*base, *selection, '--maintenanceComponents', 'mihomo'],
                             cwd=root, env=environment, capture_output=True, timeout=15)
    assert blocked.returncode == 66 and marker.read_bytes() == b'preserve' and not list(server.iterdir())
    assert initial == (state.read_bytes(), state.stat().st_mtime_ns)
    marker.unlink()
    component_check(0)
    print('PASS module state checked without initialization, startup recovery, state writes or cleanup receipt')
    verify(True, 66)
    database = server/'relaxkonos.db'
    assert not database.exists()
    db = sqlite3.connect(database)
    try:
        runpy.run_path(str(Path(__file__).with_name("uninstall_sqlite_revision_checks.py")))["seed_ledger"](db)
        # The purge target is the recorded data root. It must not use the
        # module store under the independent executable fixture above.
        verify(True, 66)
        ledger = server/'module-management'
        assert not ledger.exists()
        ledger.mkdir()
        (ledger/'host.lock').touch()
        (ledger/'state.json').write_bytes(initial[0])
        verify(True, 0)
        for folder, table, resource in (('tailscale-operations', 'operations', 'tailscale.operations'),
                                        ('tailscale-login', 'login_operations', 'tailscale.login')):
            directory = server/folder
            directory.mkdir()
            path = directory/'operations.db'
            verify(False, 0)
            verify(True, 66, 'unresolved=' + resource)
            assert not path.exists()
            index = sqlite3.connect(path)
            try:
                index.execute(f'CREATE TABLE {table}(id TEXT PRIMARY KEY, document BLOB NOT NULL, '
                              'pending INTEGER NOT NULL CHECK(pending IN (0,1)))')
                index.execute(f'INSERT INTO {table} VALUES (?,randomblob(120),1)', (str(uuid.uuid4()),))
                index.commit()
                snapshot = path.read_bytes()
                verify(False, 0)
                verify(True, 66, 'unresolved=' + resource)
                assert path.read_bytes() == snapshot
                assert index.execute(f'UPDATE {table} SET pending=0 WHERE pending=1').rowcount == 1
                index.commit()
                verify(True, 0)
            finally:
                index.close()
            path.unlink()
            directory.rmdir()
            print('PASS Windows PowerShell', resource, 'missing and pending blocked purge only, settled approved')
        for table in ('proxy_profiles', 'proxy_profile_publication'):
            db.execute(f"INSERT INTO {table} VALUES('private-profile')")
            db.commit()
            verify(True, 66, 'retained=proxy.profiles')
            assert db.execute(f'DELETE FROM {table}').rowcount == 1
            db.commit()
            verify(True, 0)
        db.execute("INSERT INTO history_entries VALUES('private-history')")
        db.commit()
        verify(True, 66, 'retained=browser.history')
        verify(False, 0)
        assert db.execute("DELETE FROM history_entries WHERE value='private-history'").rowcount == 1
        db.commit()
        verify(True, 0)
        print('PASS retained history blocked Windows data purge and allowed program removal with retention')
        db.execute("INSERT INTO bookmarks VALUES('private-bookmark')")
        db.commit()
        verify(True, 66, 'retained=browser.bookmarks')
        startup = ledger/'package-startup.json'
        startup.write_bytes(b'fixture')
        verify(True, 66, 'retained=browser.bookmarks unresolved=platform.modules')
        assert startup.read_bytes() == b'fixture'
        startup.unlink()
        verify(False, 0)
        assert db.execute("DELETE FROM bookmarks WHERE value='private-bookmark'").rowcount == 1
        print('PASS retained bookmark blocked Windows data purge and allowed program removal with retention')
        db.commit()
        verify(True, 0)
        db.execute("INSERT INTO proxy_subscriptions(pending_draft_abandoning,pending_draft_identity) VALUES(0,'orphan')")
        db.commit()
        verify(True, 66)
        verify(False, 0)
        assert db.execute("UPDATE proxy_subscriptions SET pending_draft_identity=NULL").rowcount == 1
        for column, value in (('pending_draft_executor', 'mihomo.draft.core'), ('pending_draft_slot', 3600)):
            assert db.execute(f"UPDATE proxy_subscriptions SET {column}=?", (value,)).rowcount == 1
            db.commit()
            result = subprocess.run([base[0], 'check-data-purge', server], capture_output=True, timeout=15)
            assert result.returncode == 66 and b'unresolved=platform.database' in result.stdout, result.returncode
            assert db.execute(f"UPDATE proxy_subscriptions SET {column}=NULL WHERE {column}=?", (value,)).rowcount == 1
        print('PASS Windows orphan subscription writer and slot rejected as unresolved database')
        db.commit()
        verify(True, 66)
        verify(False, 0)
        assert db.execute("DELETE FROM proxy_subscriptions").rowcount == 1
        db.commit()
        verify(True, 0)
        for table in ('tunnel_server_profiles', 'tunnel_definitions', 'tunnel_secrets'):
            db.execute(f"INSERT INTO {table} VALUES('fixture')")
            db.commit()
            verify(True, 66)
            verify(False, 0)
            assert db.execute(f"DELETE FROM {table} WHERE value='fixture'").rowcount == 1
            db.commit()
            verify(True, 0)
        db.executescript("""
            CREATE TABLE frpc_grants(value);
            CREATE TABLE frpc_issuance(value);
            CREATE TABLE frpc_bindings(value);
            CREATE TABLE frpc_publications(State);
            INSERT INTO frpc_publications VALUES('Pending');
        """)
        verify(True, 66)
        verify(False, 0)
        component_check(66)
        db.execute("UPDATE frpc_publications SET State='Restored'")
        db.commit()
        component_check(0)
        verify(True, 0)
        print('PASS FRPC definitions, credentials, unresolved publication, component guard and recovery on Windows')
        deployments = server/'application-deployments'
        deployments.mkdir()
        catalog = deployments/'catalog.json'
        catalog.write_bytes(b'fixture')
        verify(True, 66)
        verify(False, 0)
        assert catalog.read_bytes() == b'fixture'
        catalog.unlink()
        verify(True, 0)
        deployments.rmdir()
        print('PASS settled subscriptions and deployment state each required retention on Windows')
        custom = server/'private-stacks'/'nested'
        db.execute("INSERT INTO docker_compose_roots VALUES(?)", (str(custom.relative_to(server.parent)),))
        db.commit()
        verify(True, 0)
        for kind in ('managed', 'preview'):
            folder = custom/kind
            folder.mkdir(parents=True)
            source = folder/'private-compose.yaml'
            source.write_bytes(b'services: {}')
            verify(False, 0)
            verify(True, 66, 'retained=docker.custom-compose.sources')
            assert source.read_bytes() == b'services: {}'
            source.unlink()
            folder.rmdir()
        invalid = custom/'stack-operations.json'
        invalid.write_bytes(b'incomplete')
        verify(True, 66, 'unresolved=docker.custom-compose')
        assert invalid.read_bytes() == b'incomplete'
        invalid.unlink()
        custom.rmdir()
        custom.parent.rmdir()
        verify(True, 0)
        print('PASS Windows custom managed and preview sources retained and corrupt stack ledger refused')
        sites = server/'custom-site-storage'
        db.execute("INSERT INTO nginx_storage_roots VALUES(?)", (str(sites.relative_to(server.parent)),))
        db.commit()
        verify(True, 0)
        sites.mkdir()
        verify(True, 0)
        private = sites/'site.conf'
        private.write_bytes(b'private')
        verify(False, 0)
        verify(True, 66, 'retained=webserver.nginx')
        assert private.read_bytes() == b'private'
        private.unlink()
        sites.rmdir()
        verify(True, 0)
        print('PASS Windows custom Nginx storage protected, empty or transferred root allowed')
        material = server.parent/'private-certs'/'nested'
        material.mkdir(parents=True)
        db.execute("INSERT INTO certificate_material_roots VALUES(?)", (str(material.relative_to(server.parent)),))
        db.commit()
        verify(True, 0)
        key = material/'nginx-private.key'
        key.write_bytes(b'fixture')
        verify(True, 66)
        verify(False, 0)
        assert key.read_bytes() == b'fixture'
        key.unlink()
        material.rmdir()
        material.parent.rmdir()
        verify(True, 0)
        print('PASS retained custom certificate material blocked purge with empty certificate metadata')
        custom = server/'private'/'nested'
        custom.mkdir(parents=True)
        db.execute("INSERT INTO application_deployment_roots VALUES(?)", (str(custom.relative_to(server.parent)),))
        db.commit()
        verify(True, 0)
        catalog = custom/'catalog.json'
        catalog.write_bytes(b'fixture')
        verify(True, 66)
        verify(False, 0)
        assert catalog.read_bytes() == b'fixture'
        catalog.unlink()
        custom.rmdir()
        custom.parent.rmdir()
        verify(True, 0)
        print('PASS custom deployment catalog blocked data purge only, absence rechecked')
        db.executescript("""
            ALTER TABLE smb_share_operations RENAME TO hidden_smb;
            CREATE VIEW smb_share_operations AS SELECT * FROM hidden_smb;
        """)
        verify(True, 66)
        db.executescript("""
            DROP VIEW smb_share_operations;
            ALTER TABLE hidden_smb RENAME TO smb_share_operations;
        """)
        verify(True, 0)
        print('PASS orphan draft and substituted SMB ledger refused before purge')
        verify_personal_pipe()
        for source in (database, ledger/'state.json', ledger/'host.lock'):
            alias = root/'ledger-alias'
            os.link(source, alias)
            try:
                verify(True, 66)
                assert source.samefile(alias)
            finally:
                alias.unlink()
            verify(True, 0)
        print('PASS published purge check refused database, module state and lock aliases')
        for name in ('compose', 'docker-compose'):
            compose = server.parent/name
            compose.mkdir()
            stack = compose/'stack-operations.json'
            stack.write_text('{"entries":[],"audit":[]}')
            verify(True, 0)
            project = compose/'project'
            project.mkdir()
            verify(True, 66)
            verify(False, 0)
            project.rmdir()
            alias = root/'stack-alias'
            os.link(stack, alias)
            verify(True, 66)
            assert stack.samefile(alias)
            alias.unlink()
            stack.write_text('{"entries":[null],"entries":[],"audit":[]}')
            verify(True, 66)
            stack.unlink()
            compose.rmdir()
        print('PASS system and personal Compose projects, corrupt or linked ledgers refused before purge')
        certificates = server/'managed-certificates'
        certificates.mkdir()
        verify(True, 0)
        account = certificates/'acme'
        account.mkdir()
        verify(True, 66)
        verify(False, 0)
        account.rmdir()
        for table in ('certificate_records','acme_account_records','certificate_deployment_records'):
            db.execute(f"INSERT INTO {table} VALUES(1)")
            db.commit()
            verify(True, 66)
            db.execute(f"DELETE FROM {table}")
            db.commit()
        verify(True, 0)
        print('PASS managed certificate storage and all three retained certificate ledgers block purge')
        for parent in (root/'data', server):
            for relative in ('managed-mihomo', 'Proxy/engines/mihomo', 'Proxy/state/mihomo-runtime.json'):
                location = parent/relative
                proof = location if location.suffix else location/'retained'
                proof.parent.mkdir(parents=True, exist_ok=True)
                proof.write_bytes(b'retained')
                verify(True, 68)
                assert proof.read_bytes() == b'retained'
                proof.unlink()
                if location != proof:
                    location.rmdir()
        verify(True, 0)
        print('PASS published Windows purge checks preserved six runtime paths with Mihomo selected')
        pending = ledger/'package-startup.json'
        pending.write_bytes(b'pending')
        verify(False, 0)
        verify(True, 66)
        assert pending.read_bytes() == b'pending'
        pending.unlink()
        verify(True, 0)
        print('PASS platform purge uses recorded module ledger and preserves startup evidence')
        db.execute("CREATE TABLE p4_task_claims(State)")
        db.commit()
        verify(True, 66)
        db.execute("DROP TABLE p4_task_claims")
        db.execute("CREATE TABLE p4_task_claims(TaskId,SlotUtc,ExecutorId,OperationId,State)")
        task, op = str(uuid.uuid4()), str(uuid.uuid4())
        db.execute("INSERT INTO p4_task_claims VALUES (?,3600,'mihomo.fetch.core',?,'Pending')",
                   (task.upper(), op.upper()))
        db.commit()
        verify(False, 0)
        verify(True, 66)
        db.execute("UPDATE p4_task_claims SET State='Completed'")
        db.commit()
        verify(True, 66)
        db.execute("UPDATE p4_task_claims SET ExecutorId='mihomo.draft.core'")
        db.execute("INSERT INTO proxy_subscriptions(subscription_id,last_draft_refresh_operation_id,last_draft_executor,last_draft_slot,pending_draft_abandoning) VALUES(?,?,'mihomo.draft.offline',3600,0)", (task, op))
        db.commit()
        verify(False, 0)
        verify(True, 66, 'retained=proxy.subscriptions unresolved=platform.database')
        db.execute("UPDATE proxy_subscriptions SET last_draft_executor='manual',last_draft_slot=NULL")
        db.commit()
        verify(True, 66, 'retained=proxy.subscriptions unresolved=platform.database')
        db.execute("UPDATE proxy_subscriptions SET last_draft_refresh_operation_id=?", (str(uuid.uuid4()),))
        db.commit()
        verify(True, 66, 'retained=proxy.subscriptions')
        db.execute("UPDATE proxy_subscriptions SET last_draft_refresh_operation_id=?,last_draft_executor='mihomo.draft.core',last_draft_slot=3600", (op,))
        db.commit()
        verify(True, 66, 'retained=proxy.subscriptions')
        db.execute("UPDATE proxy_subscriptions SET last_draft_refresh_operation_id=?", (str(uuid.uuid4()),))
        db.commit()
        verify(True, 66, 'retained=proxy.subscriptions unresolved=platform.database')
        db.execute("UPDATE proxy_subscriptions SET last_draft_refresh_operation_id=?,last_draft_slot=7200", (op,))
        db.commit()
        verify(True, 66, 'retained=proxy.subscriptions unresolved=platform.database')
        db.execute("UPDATE proxy_subscriptions SET last_draft_slot=3600,last_draft_not_applied_at='2027-01-01T00:00:00.0000000+00:00'")
        db.commit()
        verify(True, 66, 'retained=proxy.subscriptions unresolved=platform.database')
        db.execute("UPDATE p4_task_claims SET State='Failed'")
        db.commit()
        verify(True, 66, 'retained=proxy.subscriptions')
        db.execute("DELETE FROM proxy_subscriptions")
        print('PASS scheduled subscription purge verifies writer, slot, operation and draft outcome')
        schedule, instance, operation = (str(uuid.uuid4()).upper() for _ in range(3))
        db.execute("CREATE TABLE db_backup_claims(ScheduleId TEXT,InstanceId TEXT,DueAtUtc INTEGER,"
                   "OperationId TEXT,State TEXT,ManifestDigest TEXT)")
        db.execute("INSERT INTO db_backup_claims VALUES (?,?,1,?,'Pending',NULL)", (schedule, instance, operation))
        db.execute("CREATE TABLE db_backup_executors(InstanceId TEXT,OperationId TEXT,ExecutorId TEXT,DueAtUtcTicks INTEGER)")
        db.execute("INSERT INTO db_backup_executors VALUES (?,?,'postgresql.offline',621355968010000001)",
                   (instance, operation))
        db.commit()
        verify(True, 66)
        db.execute("UPDATE db_backup_claims SET State='Completed'")
        db.commit()
        verify(True, 66)
        db.execute("UPDATE db_backup_claims SET ManifestDigest=?", ('A'*64+'\0hidden',))
        db.commit()
        verify(True, 66)
        db.execute("UPDATE db_backup_claims SET State='Failed', ManifestDigest=?", ('A'*64,))
        db.commit()
        verify(True, 66)
        db.execute("UPDATE db_backup_claims SET State='Completed'")
        db.commit()
        verify(True, 0)
        print('PASS scheduler claims and missing backup proof blocked purge until settled')
        for mutation in ("UPDATE db_backup_executors SET DueAtUtcTicks=NULL",
                         "UPDATE db_backup_executors SET DueAtUtcTicks=621355968020000001",
                         "UPDATE db_backup_executors SET ExecutorId='unknown'",
                         "UPDATE db_backup_executors SET OperationId='other'",
                         "INSERT INTO db_backup_executors SELECT * FROM db_backup_executors",
                         "DELETE FROM db_backup_executors"):
            db.execute(mutation)
            db.commit()
            verify(True, 66, 'unresolved=platform.database')
            db.execute("DELETE FROM db_backup_executors")
            db.execute("INSERT INTO db_backup_executors VALUES (?,?,'postgresql.offline',621355968010000001)",
                       (instance, operation))
            db.commit()
        db.execute("DROP TABLE db_backup_claims")
        db.commit()
        verify(False, 0)
        verify(True, 66, 'unresolved=platform.database')
        db.execute("DROP TABLE db_backup_executors")
        db.commit()
        verify(True, 0)
        print('PASS Windows purge refused orphan, duplicate, missing, invalid and mismatched PostgreSQL executor evidence')
        operation = uuid.uuid4().hex
        db.execute("INSERT INTO smb_windows_ownership_ledger(share_id,share_name,path_hash,snapshot_hash,"
                   "reconciliation_required,updated_at,creation_operation,creation_snapshot,pending_operation,normalized_name) "
                   "VALUES ('fixture','fixture',?,?,0,'now',?,?,NULL,'FIXTURE')",
                   ('A'*64, 'B'*64, operation, 'C'*64))
        db.commit()
        verify(True, 0)
        db.execute("UPDATE smb_windows_ownership_ledger SET creation_snapshot=?", ('C'*64+'\0hidden',))
        db.commit()
        verify(False, 0)
        verify(True, 66)
        assert db.execute("SELECT creation_operation,creation_snapshot FROM smb_windows_ownership_ledger").fetchall() == [
            (operation, 'C'*64+'\0hidden')]
        db.execute("DELETE FROM smb_windows_ownership_ledger WHERE creation_operation=?", (operation,))
        db.commit()
        verify(True, 0)
        print('PASS Windows SMB invalid creation receipt blocked purge and survived retention unchanged')
        for folder in (root/'data', server):
            nested = folder/'databases'
            nested.mkdir()
            sentinel = nested/'retained'
            sentinel.write_bytes(b'retained')
            verify(False, 0)
            verify(True, 67)
            assert sentinel.read_bytes() == b'retained'
            sentinel.unlink()
            nested.rmdir()
            verify(True, 0)
        print('PASS both retained database locations rejected purge and retained their original bytes')
        db.execute("INSERT INTO firewall_rule_responsibilities VALUES ('private-binding','private-receipt',2,zeroblob(32))")
        db.commit()
        verify(False, 0)
        verify(True, 66, 'retained=firewall.responsibilities')
        assert db.execute("DELETE FROM firewall_rule_responsibilities WHERE receipt_id='private-receipt'").rowcount == 1
        db.commit()
        verify(True, 0)
        print("PASS firewall responsibility retained independently of pending operations")
        for ledger in ("docker_container_operations", "firewall_rule_operations", "firewall_rule_responsibilities"):
            db.executescript(f"BEGIN; ALTER TABLE {ledger} RENAME TO held; "
                             f"CREATE VIEW {ledger} AS SELECT * FROM held WHERE 0; COMMIT;")
            verify(False, 0)
            verify(True, 66)
            db.executescript(f"BEGIN; DROP VIEW {ledger}; ALTER TABLE held RENAME TO {ledger}; COMMIT;")
            verify(True, 0)
        print("PASS Docker and firewall require ordinary tables for purge, retention unaffected")
        for kind in ("compose", "container", "network", "network_creation", "volume", "image", "image_pull", "container_creation", "image_import", "image_build", "engine", "proxy"):
            table = f"docker_{kind}_operations"
            db.execute(f"INSERT INTO {table} VALUES(1)")
            db.commit()
            verify(False, 0)
            verify(True, 66)
            db.execute(f"UPDATE {table} SET pending=0")
            db.commit()
            verify(True, 0)
    finally:
        db.close()
    database.write_bytes(b'invalid database')
    verify(True, 66)
print('PASS Windows PowerShell purge guard, missing/corrupt database, WAL, twelve pending Docker operations, retention and completion')
