"""Only run inside the disposable boot created by linux_system_guardian_boot.sh."""
import errno
import fcntl
import json
import os
from pathlib import Path
import re
import socket
import sqlite3
import struct
import sys
import subprocess
import time
import uuid


assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}
phase_file = Path('/opt/boot-phase')
phase = phase_file.read_text().strip() if phase_file.exists() else ''
assert phase in ('', 'first', 'next')
assert Path('/usr/local').samefile('/opt/local') and (phase == 'next' or not any(Path('/usr/local').iterdir()))
bundle, = [file.parent for file in Path('/opt/bundle').rglob('manifest.json')
           if (file.parent/'deployment/bootstrap/install-relaxkonos.sh').is_file()]
program = Path('/opt/relaxkonos')
data = Path('/var/lib/relaxkonos')
assert program.exists() == data.exists() == (phase == 'next')
guardian = data/'guardian'
marker = Path('/etc/relaxkonos/guardian.detached')
home = Path('/home/rktest')
heartbeat = home/'beats'


deployment_fixture = Path('/opt/linux_system_deployment_live.py')


def run(script, *args, expect=0):
    result = subprocess.run(['bash', bundle/'deployment/bootstrap'/script, '--non-interactive', *args],
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=100, text=True)
    if result.returncode != expect:
        if (Path('/opt/test-guardian-watch').is_file() or Path('/opt/test-backup-removal').is_file() or Path('/opt/test-inbound-uninstall').is_file()
                or Path('/opt/test-proxy-uninstall').is_file() or Path('/opt/test-compose-uninstall').is_file()
                or Path('/opt/test-certificate-uninstall').is_file() or Path('/opt/linux_nginx_retention_live.py').is_file()):
            print('FAIL business uninstall checkpoint', result.returncode, 'expected', expect)
            for line in result.stdout.splitlines():
                if line.startswith('uninstall-execution '):
                    outcome = json.loads(line.removeprefix('uninstall-execution '))
                    print('FAIL stage', [(row['stage'],row['errorCode']) for row in outcome['failed']])
                elif line.startswith(('Business approval', 'Installation or retained', 'Uninstall authorization', 'purge-blocked')):
                    print('FAIL gate', line[:80])
        if Path('/opt/test-guardian-watch').is_file():
            for role in ('guardian-watch', 'tunnel-watch', 'docker-watch', 'server', 'guardian'):
                key = 'relaxkonos-' + role + '.service'
                status = subprocess.check_output(['systemctl', 'show', key, '-p',
                    'MainPID,ExecMainCode,ExecMainStatus,ActiveState,SubState,NRestarts'], text=True)
                print('FAIL', key, ' '.join(status.splitlines()))
        if deployment_fixture.is_file() or Path('/opt/linux_nginx_retention_live.py').is_file():
            raise AssertionError((script, result.returncode, expect))
        for line in result.stdout.splitlines()[-12:]:
            if re.search(r"(?:gcr|ghr)-", line):
                continue
            if not re.search('secret|password|token|key|credential|authorization', line, re.I):
                print(('FAIL deploy ' if Path('/opt/test-guardian-watch').is_file() else '') + line[:180])
        raise AssertionError((script, result.returncode, expect))
    return result.stdout


def pid(service):
    return int(subprocess.check_output(['systemctl', 'show', 'relaxkonos-' + service + '.service',
                                        '-p', 'MainPID', '--value']))


def install(port=5000, expect=0, source=bundle, tls=False, *, network='local'):
    output = run('install-relaxkonos.sh', '--mode', 'system', '--bundle', str(source), '--network', network,
        '--server-port', str(port), '--file-access', 'restricted', '--administrator-file-access', 'restricted',
        '--root-file-access', 'restricted', '--guardian-enabled', 'true', '--auto-start', 'true',
        *(['--docker-access'] if deployment_fixture.is_file() or Path('/opt/test-compose-discard').is_file() else []),
        *(['--certificate-mode', 'self-signed'] if tls else []), expect=expect)
    if expect:
        return output
    assert not marker.exists() and pid('server') and pid('guardian')
    return json.loads((data/'install-state.json').read_bytes())['installationId']


def remove(*options, expect=0, installation=None):
    output = run('uninstall-relaxkonos.sh', '--expected-installation-id', installation or identity, *options, expect=expect)
    if expect:
        return output
    receipt, = [json.loads(line.removeprefix("uninstall-execution ")) for line in output.splitlines()
                if line.startswith("uninstall-execution ")]
    plan, revision = receipt["planId"], receipt["planRevision"]
    assert re.fullmatch("uplan-[0-9a-f]{32}", plan) and re.fullmatch("[0-9a-f]{64}", revision)
    expected = [("FreezeConflictingWrites",plan),("ReverifyPlanRevision",revision),("VerifyRetainedIndependence",plan)]
    if "--remove-components" in options:
        selected = options[options.index("--remove-components") + 1].split(",")
        target = "batch." + ",".join(name for name in ("smb", "nginx", "frp", "mihomo") if name in selected)
        expected.extend([("ProcessExplicitComponents", target), ("VerifyComponentReceipts", target)])
    if "--bookmark-authorization" in options:
        expected.append(("ProcessExplicitBusinessData", "browser.bookmarks"))
    if "--history-authorization" in options:
        expected.append(("ProcessExplicitBusinessData", "browser.history"))
        assert not re.search(r"(hst|bkm)-[a-f0-9]{64}", output)
    if "--git-authorizations" in options:
        assert "gcr-" not in output and "ghr-" not in output
        for code in options[options.index("--git-authorizations") + 1].split(","):
            kind, resource, _ = code.split("-")
            target = {"gcr": "git.credentials.", "ghr": "git.history."}[kind] + resource
            expected.append(("ProcessExplicitBusinessData", target))
    if "--proxy-authorizations" in options:
        for code in options[options.index("--proxy-authorizations") + 1].split(","):
            kind, resource, _ = code.split("-")
            target = ("proxy.profiles." if kind == "prf" else "proxy.subscriptions.") + resource
            expected.append(("ProcessExplicitBusinessData", target))
    if "--tunnel-authorizations" in options:
        for code in options[options.index("--tunnel-authorizations") + 1].split(","):
            kind, resource, _ = code.split("-")
            target = ("tunnels.profiles." if kind == "tpf" else "tunnels.definitions.") + resource
            expected.append(("ProcessExplicitBusinessData", target))
    if "--backup-authorizations" in options:
        assert "bdf-" not in output
        for approval in options[options.index("--backup-authorizations") + 1].split(","):
            expected.append(("ProcessExplicitBusinessData", "application-deployments.definition-backup." + approval.split("-")[1]))
    if "--compose-authorizations" in options:
        assert "cps-" not in output
        for approval in options[options.index("--compose-authorizations") + 1].split(","):
            expected.append(("ProcessExplicitBusinessData", "docker.compose-sources." + approval.split("-")[1]))
    if "--deployment-authorization" in options:
        approval = options[options.index("--deployment-authorization") + 1]
        assert "dpl-" not in output
        expected.append(("ProcessExplicitBusinessData", "application-deployments.instances." + approval.split("-")[1]))
    if "--certificate-authorizations" in options:
        for approval in options[options.index("--certificate-authorizations") + 1].split(","):
            expected.append(("ProcessExplicitBusinessData", "certificates.leaves." + approval.split("-")[1]))
        assert "crt-" not in output
    if "--nginx-retention-authorization" in options:
        code = options[options.index("--nginx-retention-authorization") + 1]
        expected.append(("ProcessExplicitBusinessData", "webserver.nginx-retained." + code.split("-")[1]))
        assert "ngx-" not in output
    if "--inbound-authorization" in options:
        approval = options[options.index("--inbound-authorization") + 1]
        prefix = {"inp": "proxy.principals.", "inc": "proxy.inbound.",
                  "ind": "proxy.inbound-drafts.", "ins": "proxy.inbound-subscriptions.",
                  "inr": "proxy.inbound-retirement."}[approval.split("-")[0]]
        expected.append(("ProcessExplicitBusinessData", prefix + approval.split("-")[1]))
        assert "inc-" not in output and "inp-" not in output and "ins-" not in output and "ind-" not in output and "inr-" not in output
    if "--keep-guardian" not in options:
        expected.append(("RemovePrograms","executor.guardian"))
    expected.append(("RemovePrograms","platform.binaries"))
    if "--remove-data" in options:
        expected.append(("CleanPlatformData","platform.data"))
    assert receipt["succeeded"] and not receipt["failed"] and not receipt["notExecuted"]
    resumed = "--resume-plan" in options
    if resumed:
        assert plan == options[options.index("--resume-plan") + 1]
    assert [(s["stage"], s["targetId"], s["status"]) for s in receipt["completed"]] == [
        (stage,target,"SkippedAlreadyCompleted" if resumed and stage == "ProcessExplicitComponents" else "Completed")
        for stage,target in expected]
    print("PASS system uninstall", plan, "steps", len(expected), "keep", "--keep-guardian" in options,
          "purge", "--remove-data" in options)


def request(command, expected=None, *, pipe='relaxkonos-guardian', agent_uid=0, **fields):
    with socket.socket(socket.AF_UNIX) as channel:
        channel.settimeout(8)
        # A SIGKILL can leave the old socket path present until the new listener binds.
        # Only retry connect before sending any bytes. Still verify the exact Agent PID.
        for attempt in range(80):
            try:
                channel.connect('/tmp/CoreFxPipe_' + pipe)
                break
            except (FileNotFoundError, ConnectionRefusedError):
                if attempt == 79: raise
                time.sleep(.1)
        assert struct.unpack('3i', channel.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))[:2] == (agent, agent_uid)
        message = dict(sharedSecret=secret, command=command, correlation=dict(correlationId=str(uuid.uuid4())), **fields)
        channel.sendall(json.dumps(message).encode() + b'\n')
        response = json.loads(channel.makefile('rb').readline(1048576))
        if expected is None:
            assert response['success'], (command, response.get('problemCode'))
        else:
            assert not response['success'] and response['problemCode'] == expected
        return response


def check_beats():
    assert pid('guardian') == agent and Path(f'/proc/{agent}/exe').samefile(guardian/'program/RelaxKonOS.Guardian.Agent')
    initial = heartbeat.stat().st_size if heartbeat.exists() else 0
    for _ in range(80):
        if heartbeat.exists() and heartbeat.stat().st_size > initial + 24:
            break
        time.sleep(.1)
    assert heartbeat.stat().st_size > initial + 24 and len(set(heartbeat.read_text().splitlines())) == 1


def check_script_takeover(core):
    launch = dict(executablePath='/usr/bin/python3', workingDirectory=str(home), runAs='rktest', runAsIdentity='1100')
    global agent
    unit = 'relaxkonos-guardian.service'
    identity = str(uuid.uuid4())
    path = home/'script-runs'
    assert not path.exists()
    job = dict(id=identity, ownerIdentity='1100', timeoutSeconds=90, environment={'RK_B':'b','RK_A':'a'},
               arguments=['-c', 'import os,time; assert os.getuid()==1100; open("script-runs","a").write("x"); time.sleep(75)'], **launch)

    def submit(task, error=None):
        return request('script-submit', expected=error, ownerIdentity='1100', script=task)

    def read_queue():
        db = sqlite3.connect('file:/var/lib/relaxkonos/guardian/script-claims.db?mode=ro', uri=True)
        try:
            return db.execute('SELECT id,executor,previous,generation,length(binding) FROM queue').fetchone(), db.execute(
                'SELECT executor,state,length(signature),length(closure) FROM claims WHERE id=?', (identity,)).fetchall()
        finally:
            db.close()

    assert submit(job)['scriptTask']['id'] == identity
    for _ in range(200):
        if path.exists() and path.read_text() == 'x': break
        time.sleep(.05)
    else: raise AssertionError('Script did not write the first marker.')
    original, claimed = read_queue()
    key = (guardian/'script-claims.key').stat()
    assert key.st_size == 32 and key.st_mode & 0o777 == 0o600
    assert original[4] == 32 and claimed == [(original[1], 'claimed', 32, None)]
    assert submit(dict(job, environment={'RK_A':'a','RK_B':'b'}))['scriptTask']['state'] == 'running'
    submit(dict(job, timeoutSeconds=89), 'guardian.script_conflict')
    assert pid('guardian') == agent and pid('server') == core and not heartbeat.exists()
    subprocess.run(['systemctl','kill','--kill-who=all','--signal=SIGKILL',unit],check=True,timeout=15)
    for _ in range(100):
        if pid('guardian') != agent: break
        time.sleep(.05)
    else: raise AssertionError('Original Agent still active.')
    subprocess.run(['systemctl','start',unit],check=True,timeout=30)
    agent = pid('guardian')
    assert agent and pid('server') == core
    for _ in range(100):
        current, records = read_queue()
        if current[1] != original[1] and Path('/tmp/CoreFxPipe_relaxkonos-guardian').exists(): break
        time.sleep(.1)
    assert current[0] == original[0] and current[1] != original[1] and current[2] == original[1]
    assert current[3] == original[3] + 1 and records == [(original[1], 'interrupted', 32, None)]
    item = request('script-get', ownerIdentity='1100', workloadId=identity)['scriptTask']
    assert item['state'] == 'interrupted' and item['problemCode'] == 'guardian.script_agent_restarted'
    assert submit(job)['scriptTask'] == item
    submit(dict(job, arguments=['-c','raise SystemExit(0)']), 'guardian.script_conflict')
    follow = dict(job, id=str(uuid.uuid4()), arguments=['-c','open("script-runs","a").write("y")'])
    assert submit(follow)['scriptTask']['id'] == follow['id']
    for _ in range(100):
        if request('script-get', ownerIdentity='1100', workloadId=follow['id'])['scriptTask']['state'] == 'succeeded': break
        time.sleep(.1)
    else: raise AssertionError('Successor did not accept new work.')
    assert path.read_text() == 'xy'
    print('PASS script queue SIGKILL takeover, one interrupted execution, changed command refused, successor ran once',
          current[0], original[3], current[3], identity, flush=True)

    # An ambiguous snapshot must not dispatch even the first auto-start entry.
    definitions = guardian/'workloads.json'
    proof = home/'ambiguous-runs'
    assert not definitions.exists() and not proof.exists()
    candidate = dict(id=str(uuid.uuid4()), name='Ambiguous', enabledOnBoot=True,
                     arguments=['-c', 'open("ambiguous-runs","a").write("x")'], **launch)
    payload = json.dumps([candidate, dict(candidate, id=uuid.UUID(candidate['id']).hex)])
    subprocess.run(['systemctl', 'stop', unit], check=True, timeout=30)
    with definitions.open('x') as out:
        os.fchmod(out.fileno(), 0o600)
        out.write(payload)
    subprocess.run(['systemctl', 'start', unit], check=True, timeout=30)
    agent = pid('guardian')
    request('list', expected='guardian.definition_conflict')
    request('upsert', expected='guardian.definition_conflict', definition=candidate)
    assert submit(job)['scriptTask'] == item and definitions.read_text() == payload
    time.sleep(1)
    assert not proof.exists() and pid('server') == core
    subprocess.run(['systemctl', 'stop', unit], check=True, timeout=30)
    assert definitions.read_text() == payload and not proof.exists()
    definitions.unlink()
    subprocess.run(['systemctl', 'start', unit], check=True, timeout=30)
    agent = pid('guardian')
    assert agent and pid('server') == core and not request('list')['workloads']
    assert submit(job)['scriptTask'] == item and path.read_text() == 'xy'
    print('PASS equivalent workload IDs blocked before launch, same script receipt and Core through repair',
          candidate['id'], core, flush=True)

    for mode in ('keep', 'remove'):
        result = subprocess.run([guardian/'program/RelaxKonOS.Guardian.Agent', '--check-uninstall', mode, guardian],
                                capture_output=True, timeout=15)
        assert result.returncode == 66 and result.stderr.strip() == b'guardian.uninstall_unverified'
    remove('--keep-guardian', expect=66)
    remove(expect=66)
    assert pid('guardian') == agent and pid('server') == core and not marker.exists()
    print('PASS interrupted script blocked both uninstall choices before service shutdown')
    return identity


def verify_boot_recovery():
    global agent, secret, identity
    key = 'boot-recovery'
    unit = 'relaxkonos-guardian.service'
    launches = home/'boot-launches'
    evidence = Path('/opt/interrupted.json')
    boot = uuid.UUID(Path('/proc/sys/kernel/random/boot_id').read_text().strip()).hex
    if phase == 'first':
        identity = install()
        # Hold the service stopped after SIGKILL so that no controller can
        # acknowledge the old launch before we inspect the on-disk evidence.
        override = Path('/run/systemd/system')/(unit+'.d')
        override.mkdir(parents=True, exist_ok=True)
        (override/'no-restart.conf').write_text('[Service]\nRestart=no\n')
        subprocess.run(['systemctl', 'daemon-reload'], check=True)
        assert subprocess.check_output(['systemctl', 'show', unit, '-p', 'Restart', '--value']).strip() == b'no'
    else:
        identity, prior = json.loads(evidence.read_bytes())
        assert identity == json.loads((data/'install-state.json').read_bytes())['installationId'] and prior[6] != boot
        subprocess.run(['systemctl', 'start', unit], check=True, timeout=45)
    agent = pid('guardian')
    assert agent and Path(f'/proc/{agent}/exe').samefile(guardian/'program/RelaxKonOS.Guardian.Agent')
    secret = dict(line.split('=', 1) for line in Path('/etc/relaxkonos/guardian.env').read_text().splitlines())[
        'RELAXKONOS_GUARDIAN_SHARED_SECRET']
    script_evidence = Path('/opt/interrupted-script-id')
    if phase == 'first':
        script_evidence.write_text(check_script_takeover(pid('server')))
    else:
        job = script_evidence.read_text()
        assert request('script-get', ownerIdentity='1100', workloadId=job)['scriptTask']['state'] == 'interrupted'
        with sqlite3.connect((guardian/'script-claims.db').as_uri()+'?mode=ro', uri=True) as db:
            assert db.execute("SELECT state,boot,length(boot_proof),length(closure) FROM claims WHERE id=?", (job,)).fetchone() == (
                'retired', prior[6], 32, 32)
        assert (home/'script-runs').read_text() == 'xy'
        print('PASS verified next boot retired script claim without replay or changing interruption result')
    if phase == 'first':
        script = ('import os,time; f=open("boot-launches","a"); print(os.getpid(),file=f,flush=True); '
                  'print("ready",flush=True); time.sleep(180)')
        request('upsert', definition=dict(id=key, name='Boot test', enabledOnBoot=True,
                executablePath='/usr/bin/python3', workingDirectory=str(home), runAs='rktest',
                runAsIdentity='1100', arguments=['-c', script]))
        request('start', workloadId=key)

    def snapshot():
        with sqlite3.connect((guardian/'workload-runs.db').as_uri()+'?mode=ro', uri=True) as db:
            return db.execute("SELECT task,executor,previous,generation,run,pid,boot FROM supervisor,runs "
                              "WHERE workload=? AND state='running' AND executor=observed", (key,)).fetchone()

    def active_run():
        for _ in range(150):
            current = snapshot()
            if current and current[6] == boot and request('logs', workloadId=key)['logs']:
                break
            time.sleep(.1)
        else:
            raise AssertionError('No healthy workload for this boot')
        # The Agent owns runuser. The unprivileged Python workload is its child.
        assert Path(f'/proc/{current[5]}/exe').samefile('/usr/sbin/runuser')
        child = int(launches.read_text().splitlines()[-1])
        status = Path(f'/proc/{child}/status').read_text()
        assert re.search(rf'^PPid:\s+{current[5]}$', status, re.M)
        assert re.search(r'^Uid:\s+1100\s+1100\s+1100\s+1100$', status, re.M)
        assert Path(f'/proc/{child}/cmdline').read_bytes().split(b'\0')[:2] == [b'/usr/bin/python3', b'-c']
        return current, child

    def interrupt():
        subprocess.run(['systemctl', 'kill', '--kill-who=all', '--signal=SIGKILL', unit], check=True)
        for _ in range(100):
            if not pid('guardian') and all(not Path(f'/proc/{p}').exists() for p in (current[5], child)):
                break
            time.sleep(.1)
        assert not pid('guardian') and not Path(f'/proc/{current[5]}').exists() and snapshot() == current
        assert not Path(f'/proc/{child}').exists()

    def offline(*args, code=0):
        # Ambient values must not redirect offline maintenance or supply its key.
        settings = {'RELAXKONOS_GUARDIAN_DATA_DIR': '/opt/unused-guardian',
                    'RELAXKONOS_GUARDIAN_SHARED_SECRET': 'unused'}
        result = subprocess.run([guardian/'program/RelaxKonOS.Guardian.Agent', *args],
                                env=settings, capture_output=True, timeout=20)
        assert not Path('/opt/unused-guardian').exists()
        assert secret.encode() not in result.stdout + result.stderr
        assert result.returncode == code, (args[0], result.returncode, result.stderr[-160:])
        if not code:
            return json.loads(result.stdout)
        assert not result.stdout

    current, child = active_run()
    if phase == 'first':
        assert launches.read_text().splitlines() == [str(child)]
        inspect = '--inspect-interrupted-workloads'
        retire = '--retire-interrupted-workload'
        confirm = '--verified-exit-and-effects'
        run_id = current[4]
        offline(retire, run_id, confirm, code=66)
        assert snapshot() == current
        interrupt()
        reviewed = offline(inspect)
        assert reviewed == [dict(workload=key, run=run_id, launcherPid=current[5], enabledOnBoot=True)]
        offline(retire, run_id, code=64)
        offline(retire, uuid.uuid4().hex, confirm, code=66)
        with (guardian/('.run-'+run_id)).open('r+b') as held:
            fcntl.flock(held, fcntl.LOCK_EX | fcntl.LOCK_NB)
            offline(retire, run_id, confirm, code=66)
        with sqlite3.connect(guardian/'workload-runs.db') as db:
            proof, = db.execute('SELECT proof FROM runs WHERE run=?', (run_id,)).fetchone()
            db.execute('UPDATE runs SET proof=zeroblob(32) WHERE run=?', (run_id,))
            db.commit()
            offline(retire, run_id, confirm, code=66)
            db.execute('UPDATE runs SET proof=? WHERE run=?', (proof, run_id))
        registration = guardian/'registration.sha256'
        original = registration.read_bytes()
        for index in (0, 65):
            changed = bytearray(original)
            changed[index] = ord('a') if changed[index] != ord('a') else ord('b')
            try:
                registration.write_bytes(changed)
                offline(retire, run_id, confirm, code=66)
            finally:
                registration.write_bytes(original)
        assert snapshot() == current and offline(inspect) == reviewed
        print('PASS active service, missing confirmation, wrong run, held lock and altered proof blocked retirement')
        print('PASS foreign environment ignored, mismatched settings and unit registration blocked retirement')
        # Ensure automatic same-boot takeover does not replay a lost host.
        subprocess.run(['systemctl', 'start', unit], check=True, timeout=45)
        agent = pid('guardian')
        request('start', expected='guardian.workload_unverified', workloadId=key)
        with sqlite3.connect((guardian/'workload-runs.db').as_uri()+'?mode=ro', uri=True) as db:
            replacement = db.execute('SELECT task,executor,previous,generation,run,pid,boot FROM supervisor,runs '
                                     'WHERE workload=? AND state=?', (key, 'running')).fetchone()
        assert replacement[0] == current[0] and replacement[2] == current[1] and replacement[3] == current[3]+1
        assert replacement[4:] == current[4:] and launches.read_text().splitlines() == [str(child)]
        print('PASS same boot takeover with no holder refused a duplicate launch', current[0], current[3], replacement[3])
        current = replacement
        subprocess.run(['systemctl', 'kill', '--kill-who=all', '--signal=SIGKILL', unit], check=True)
        for _ in range(100):
            if not pid('guardian'): break
            time.sleep(.1)
        assert not pid('guardian') and offline(inspect) == reviewed
        assert offline(retire, run_id, confirm) == reviewed and not snapshot()
        assert offline(inspect) == []
        offline(retire, run_id, confirm, code=66)
        with sqlite3.connect((guardian/'workload-runs.db').as_uri()+'?mode=ro', uri=True) as db:
            assert db.execute('SELECT run,workload,boot,supervisor_task,generation,length(proof) FROM retirements'
                              ).fetchall() == [(run_id,key,boot,current[0],current[3],32)]
        assert not pid('guardian') and launches.read_text().splitlines() == [str(child)]
        previous, first_child = current, child
        subprocess.run(['systemctl', 'start', unit], check=True, timeout=45)
        agent = pid('guardian')
        current, child = active_run()
        assert current[0] == previous[0] and current[2] == previous[1] and current[3] == previous[3]+1
        assert current[4] != run_id and current[6] == previous[6]
        request('start', workloadId=key)
        time.sleep(1)
        assert launches.read_text().splitlines() == [str(first_child), str(child)] and snapshot() == current
        print('PASS verified same boot retirement, replay refused, single configured restart',
              current[0], previous[3], current[3], run_id, current[4])
        interrupt()
        evidence.write_text(json.dumps([identity, [*current, child, first_child]]))
        print('PASS interrupted Guardian launch retained')
        return
    assert current[0] == prior[0] and current[2] == prior[1]
    assert current[3] == prior[3]+1 and current[4] != prior[4]
    request('start', workloadId=key)
    time.sleep(1)
    assert launches.read_text().splitlines() == [str(prior[8]), str(prior[7]), str(child)] and snapshot() == current
    print('PASS new private boot, stable task, generation, single new run', current[0],
          prior[3], current[3], prior[4], current[4])
    # Reproduce a partial restore only after both launcher and child are gone.
    # Preserve the original boot-bound intent, without a pending authorization.
    journal = guardian/'workload-runs.db'
    with sqlite3.connect(journal.as_uri()+'?mode=ro', uri=True) as db:
        row = db.execute('SELECT workload,run,intent,restarts,boot FROM runs WHERE run=?', (current[4],)).fetchone()
    assert row[0] == key and row[4] == boot and len(row[2]) == 32
    request('stop', workloadId=key)
    assert not snapshot() and all(not Path(f'/proc/{p}').exists() for p in (current[5], child))
    command = "SELECT workload,run,intent,restarts,boot FROM runs WHERE state='pending' AND proof IS NULL"
    before = launches.read_bytes()
    for inject in (True, False):
        subprocess.run(['systemctl', 'stop', unit], check=True, timeout=45)
        assert not pid('guardian') and not (guardian/('.run-'+current[4])).exists()
        with sqlite3.connect(journal.as_uri()+'?mode=rw', uri=True) as db:
            if inject:
                assert not db.execute('SELECT 1 FROM runs').fetchall()
                db.execute("INSERT INTO runs(workload,run,intent,restarts,boot,state) VALUES(?,?,?,?,?,'pending')", row)
            else:
                assert db.execute(command).fetchall() == [row]
                removed = db.execute("DELETE FROM runs WHERE workload=? AND run=? AND state='pending' AND proof IS NULL",
                                     row[:2])
                assert removed.rowcount == 1
        subprocess.run(['systemctl', 'start', unit], check=True, timeout=45)
        agent = pid('guardian')
        if inject:
            for action in ('list', 'start', 'stop', 'restart', 'delete'):
                request(action, expected='guardian.workload_ledger_unavailable', workloadId=key)
            with sqlite3.connect(journal.as_uri()+'?mode=ro', uri=True) as db:
                assert db.execute(command).fetchall() == [row]
                assert db.execute('SELECT task,executor,previous,generation FROM supervisor').fetchone() == current[:4]
            assert launches.read_bytes() == before
            print('PASS invalid pending restore blocked five actions without a launch or transfer', current[3], current[4])
    replacement, child = active_run()
    assert replacement[0] == current[0] and replacement[2] == current[1] and replacement[3] == current[3]+1
    assert replacement[4] != current[4] and launches.read_bytes() == before + f'{child}\n'.encode()
    print('PASS offline fixture removal followed by one launch', replacement[3], replacement[4])
    request('delete', workloadId=key)
    assert not snapshot() and all(not Path(f'/proc/{p}').exists() for p in (replacement[5], child))
    remove('--remove-data')
    assert not program.exists() and not data.exists()
    print('PASS isolated Guardian boot recovery')


checkpoint_boot = Path('/opt/test-checkpoint-boot').is_file()
if phase and not checkpoint_boot:
    verify_boot_recovery()
    raise SystemExit(0)


receiving = Path("/opt/exchange").is_dir()
if Path('/opt/test-docker-watch-rollback').is_file():
    current = bundle
    bundle = Path('/opt/alternate')
    old = json.loads((bundle/'manifest.json').read_bytes())['version']
    new = json.loads((current/'manifest.json').read_bytes())['version']
    assert old != new
    identity = install(source=bundle)
    roles = ['docker-watch', 'guardian-watch', 'tunnel-watch']

    def check_version(version):
        record = json.loads((data/'install-state.json').read_bytes())
        assert record['installed'] and record['version'] == version and record['installationId'] == identity
        active = program/'versions'/version
        assert (program/'current').samefile(active)
        assert (Path('/proc')/str(pid('server'))/'exe').samefile(active/'server/RelaxKonOS.Server')
        helper = Path('/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper')
        assert (Path('/proc')/str(pid('privileged-helper'))/'exe').samefile(helper)
        assert helper.read_bytes() == (active/'privileged-helper'/helper.name).read_bytes()
        assert Path(str(helper)+'.dll').read_bytes() == (active/'privileged-helper'/(helper.name+'.dll')).read_bytes()
        subprocess.run(['curl', '-fsS', '--max-time', '4', '-o', '/dev/null',
                        'http://127.0.0.1:5000/healthz'], check=True)
        for role in roles:
            unit = f'relaxkonos-{role}.service'
            fragment = Path('/etc/systemd/system')/unit
            owner = Path('/run')/f'relaxkonos-{role}'/'owner'
            link = fragment.parent/'multi-user.target.wants'/unit
            assert link.samefile(fragment) and owner.is_file()
            worker = pid(role)
            assert (Path('/proc')/str(worker)/'exe').samefile(active/'server/RelaxKonOS.Server')
        for job in ('certificate-renewal', 'postgresql-backup', 'subscription-refresh'):
            subprocess.run(['systemctl', 'is-active', '--quiet', 'relaxkonos-' + job + '.timer'], check=True)
        print('PASS active Core and Helper, stable installation, healthy HTTP', version, 'monitors', ', '.join(roles))

    check_version(old)
    for cycle in range(2):
        bundle = current
        run('install-relaxkonos.sh', '--mode', 'system', '--action', 'upgrade', '--bundle', str(current),
            '--expected-installation-id', identity)
        check_version(new)
        if cycle == 0:
            workers = [pid(role) for role in roles]
            bundle = program/'current'
            run('install-relaxkonos.sh', '--mode', 'system', '--action', 'rollback',
                '--expected-installation-id', identity)
            check_version(old)
            assert all(not Path(f'/proc/{worker}').exists() for worker in workers)
    remove('--remove-data')
    assert not program.exists() and not data.exists()
    assert all(not Path(f'/etc/systemd/system/relaxkonos-{role}.service').exists() for role in roles)
    print('PASS LinuxSystem Docker watch upgrade and rollback')
    raise SystemExit(0)

def tablet_bootstrap():
    # Trust only the installed bootstrap certificate. The key never leaves Core's host.
    cfg = dict(line.split('=', 1) for line in Path('/etc/relaxkonos/server.env').read_text().splitlines() if '=' in line)
    public = subprocess.run(['openssl', 'pkcs12', '-in', cfg['Kestrel__Certificates__Default__Path'],
                             '-nokeys', '-clcerts', '-passin', 'stdin'], check=True, capture_output=True,
                            input=cfg['Kestrel__Certificates__Default__Password'] + '\n', text=True).stdout
    return public[public.index('-----BEGIN CERTIFICATE-----'):].strip()


def inbound_checks(units, before_handoff):
    import http.client
    import ssl

    roles = ('guardian', 'proxy-expiry', 'server')

    def start_checked():
        # Guardian stays offline even when Core normally wants it.
        subprocess.run(['systemctl', '--job-mode=ignore-dependencies', 'start', *units],
                       check=True, timeout=35)
        assert not pid('guardian')

    def stop_checked():
        subprocess.run(['systemctl', 'stop', *units], check=True, timeout=35)
        assert not any(pid(role) for role in roles)

    def expect_rejection():
        start_checked()
        deadline = time.monotonic() + 25
        for unit in units:
            while True:
                status = subprocess.check_output(['systemctl', 'show', unit,
                    '-p', 'ActiveState,ExecMainStatus,MainPID'], text=True).splitlines()
                if {'ActiveState=failed', 'MainPID=0', 'ExecMainStatus=66'}.issubset(status):
                    break
                assert time.monotonic() < deadline, 'Expected recovery refusal from ' + unit
                time.sleep(.25)
        assert before_handoff == {file: file.read_bytes() for file in before_handoff}

    def expect_healthy():
        start_checked()
        expiry_pid = pid('proxy-expiry')
        assert expiry_pid
        tls = ssl.create_default_context(cadata=tablet_bootstrap())
        for attempt in range(100):
            health = http.client.HTTPSConnection('127.0.0.1', 5000, timeout=2, context=tls)
            try:
                health.request('GET', '/healthz')
                if health.getresponse().status == 200:
                    break
            except (OSError, http.client.HTTPException):
                pass
            finally:
                health.close()
            time.sleep(.3)
        else:
            raise AssertionError('Matching checkpoint did not restore service health')
        assert pid('proxy-expiry') == expiry_pid and pid('server') and not pid('guardian')

    return stop_checked, expect_rejection, expect_healthy


def boot_id():
    return uuid.UUID(Path('/proc/sys/kernel/random/boot_id').read_text().strip()).hex


if Path('/opt/test-inbound-uninstall').is_file():
    import runpy
    inbound_custodian = runpy.run_path('/opt/linux_inbound_source.py')['custodian']
    recovery_units = ['relaxkonos-' + role + '.service' for role in ('server', 'proxy-expiry')]
    recovery_dropins = [Path('/etc/systemd/system')/(unit + '.d')/'checkpoint.conf' for unit in recovery_units]
    resume_info = Path('/opt/checkpoint-restart.json')


if checkpoint_boot and phase == 'next':
    identity, instance, previous_boot = json.loads(resume_info.read_bytes())
    assert previous_boot != boot_id()
    assert identity == json.loads((data/'install-state.json').read_bytes())['installationId']
    assert not any(pid(role) for role in ('server', 'proxy-expiry', 'guardian'))
    assert not Path('/run/relaxkonos-inbound-checkpoint.sock').exists()
    assert all(setting.is_file() for setting in recovery_dropins)
    files = [Path('/etc/relaxkonos/proxy/proxy-server.head'), data/'proxy/state/proxy-server.protected']
    stop_checked, expect_rejection, expect_healthy = inbound_checks(
        recovery_units, {file: file.read_bytes() for file in files})
    subprocess.run(['systemctl', 'start', 'relaxkonos-privileged-helper.service'], check=True, timeout=30)
    expect_rejection()
    stop_checked()
    print('PASS LinuxSystem fresh boot refused both services with exit 66 while relay offline, original files intact')
    with inbound_custodian(instance, None, None, recovery_dropins, resume=True) as seen:
        try:
            expect_healthy()
            assert len(seen) == 2
            print('PASS LinuxSystem second boot enforced independent recovery before startup')
        finally:
            stop_checked()
    resume_info.unlink()
    remove()
    assert not program.exists() and data.exists()
    print('PASS LinuxSystem inbound handoff, identity, replay and final retained uninstall')
    raise SystemExit(0)


def tablet_pin():
    import hashlib
    import ssl
    return hashlib.sha256(ssl.PEM_cert_to_DER_cert(tablet_bootstrap())).hexdigest().upper()


def receive_approval(client_kind, login, size, *, count=2, after_android=False):
    import runpy
    import stat
    channels = Path('/opt/nginx-clients')
    assert client_kind in ('android', 'desktop')
    fields = []

    def receive(stage):
        assert stage == client_kind
        with open(channels/stage, 'rb', opener=lambda p, f: os.open(p, f | os.O_NOFOLLOW | os.O_NONBLOCK)) as stream:
            info = os.fstat(stream.fileno())
            assert stat.S_ISREG(info.st_mode) and stat.S_IMODE(info.st_mode) == 0o600
            assert info.st_uid == channels.stat().st_uid and info.st_nlink == 1 and info.st_size == size
            fields.extend(stream.read(size + 1).decode('ascii').split(' '))
        assert len(set(fields)) == len(fields) == count

    runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](
        login, receive, core_port=5000, by_stage=True,
        android_only=client_kind == 'android', desktop_only=client_kind == 'desktop', after_android=after_android)
    return fields


def confirm_client_closed():
    channels = Path('/opt/nginx-clients')
    assert not pid('server')
    with (channels/'removed').open('xb'):
        pass
    deadline = time.monotonic() + 35
    while not (channels/'closed').exists():
        assert time.monotonic() < deadline and not (channels/'abort').exists()
        time.sleep(.1)


certificate_removal = Path('/opt/test-certificate-removal').is_file()
if deployment_fixture.is_file():
    assert not Path('/run/docker.sock').exists()
    subprocess.run(['systemctl', 'start', 'docker.service'], check=True, timeout=40)
if Path('/opt/linux_guardian_stream.py').is_file():
    import runpy
    stream = runpy.run_path('/opt/linux_guardian_stream.py')
    if Path('/opt/test-guardian-stream-user').is_file():
        from functools import partial
        user_pid, pipe, secret, purge = stream['install_personal'](bundle)
        agent = user_pid('guardian')
        stream['exercise'](partial(request, pipe=pipe, agent_uid=1100), user_pid)
        purge()
        print('PASS isolated LinuxUser Guardian stream and final purge')
        sys.exit(0)
    identity = install(network='lan')
    agent = pid('guardian')
    secret = dict(line.split('=', 1) for line in Path('/etc/relaxkonos/guardian.env').read_text().splitlines())[
        'RELAXKONOS_GUARDIAN_SHARED_SECRET']
    stream['exercise'](request, pid)
    remove('--remove-data')
    assert not program.exists() and not data.exists()
    print('PASS isolated LinuxSystem Guardian stream and final purge')
    sys.exit(0)

if Path('/opt/linux_native_services.py').is_file():
    import runpy
    runpy.run_path('/opt/linux_native_services.py')['exercise'](install, remove, program, data, pid, bundle)
    sys.exit(0)

tablet_compose = Path('/opt/test-compose-tablet').is_file()
tablet_backup = Path('/opt/test-backup-tablet').is_file()
tablet_deployment = Path('/opt/test-deployment-tablet').is_file()
tablet_records = Path('/opt/test-records-tablet').is_file()
tablet_guardian = Path('/opt/test-guardian-tablet').is_file()
identity = install(tls=receiving or certificate_removal or tablet_compose or tablet_backup or
                   tablet_deployment or tablet_records or tablet_guardian)
if deployment_fixture.is_file():
    import runpy
    runpy.run_path(str(deployment_fixture))['verify'](program, data, identity, pid, remove, install,
                                                     receive_approval, confirm_client_closed,
                                                     tablet_bootstrap if tablet_deployment else None, tablet_pin)
    sys.exit(0)
if certificate_removal:
    import secrets
    helper = Path(f'/proc/{pid("privileged-helper")}/exe').resolve(strict=True)
    assert helper.samefile('/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper')
    with Path('/etc/sudoers').open('x') as policy:
        os.fchmod(policy.fileno(), 0o440)
        policy.write(f'rktest ALL=(root) {helper}\n@includedir /etc/sudoers.d\n')
    password = secrets.token_urlsafe(32)
    subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)
    version = Path(f'/proc/{pid("server")}/exe').resolve(strict=True).parent.parent.name

    def exercise(action):
        subprocess.run([sys.executable, '/opt/recovery-roles.py', version, 'rktest', action],
                       input=password + '\n', text=True, check=True, timeout=190 if action == '--inbound-runtime' else 100)

    if Path('/opt/linux_nginx_retention_live.py').is_file():
        import runpy

        def nginx_handoff(kind, item, *, receipt=False):
            return receive_approval(kind, f"{password} {tablet_pin()} {item}",
                                    8 if receipt else 242, count=1 if receipt else 3, after_android=receipt)

        runpy.run_path('/opt/linux_nginx_retention_live.py')['exercise'](
            install, remove, exercise, identity, data, pid, nginx_handoff, confirm_client_closed)
        sys.exit(0)
    if Path('/opt/test-inbound-uninstall').is_file():
        if Path('/opt/test-inbound-runtime').is_file():
            import hashlib
            runtime = data/'proxy-server'
            assert not runtime.exists() or (runtime.resolve(strict=True) == runtime and not any(runtime.iterdir()))
            runtime.mkdir(mode=0o711, exist_ok=True)
            run_cache = runtime/'runtime.archive'
            subprocess.run(['install', '-m', '0600', '/opt/test-inbound-runtime', run_cache], check=True)
            assert hashlib.sha256(run_cache.read_bytes()).hexdigest() == 'e2bdf179c15a3652955dc44867e33ca0965c9c9b91b34267dcc5a5d639a5feee'
            exercise('--inbound-runtime')
            def pair():
                state = data/'proxy/state'
                assert not list(state.glob('proxy-server.protected*'))
                assert not list(Path('/etc/relaxkonos/proxy').glob('proxy-server.head*'))
                assert (data/'proxy/config/proxy-server.receipts.seal').read_bytes() == hashlib.sha256(
                    (state/'proxy-server.receipts').read_bytes()).digest()
            pair()
            remove()
            assert not program.exists() and data.exists()
            pair()
            assert identity == install(tls=True)
            exercise('--inbound-runtime-replay')
            pair()
            # Only the fixed runtime's empty, idle instance lock may remain.
            import fcntl
            import stat
            state_dir = runtime/'state'
            lock_path = state_dir/'instance.lock'
            assert runtime.resolve(strict=True) == runtime and list(runtime.iterdir()) == [state_dir]
            assert state_dir.resolve(strict=True) == state_dir and list(state_dir.iterdir()) == [lock_path]
            stamp = lock_path.lstat()
            assert stat.S_ISREG(stamp.st_mode) and stamp.st_size == 0 and stamp.st_nlink == 1 and stamp.st_uid == 0
            print('PASS LinuxSystem only the fixed runtime instance lock remains after explicit file removal', flush=True)
            roles = ('server', 'privileged-helper', 'proxy-expiry')
            original_pids = [pid(role) for role in roles]
            assert all(original_pids)

            def blocked():
                remove('--remove-data', expect=66)
                assert [pid(role) for role in roles] == original_pids and os.path.samestat(stamp, lock_path.lstat())
                pair()

            with lock_path.open('rb') as lock:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                blocked()
            retained = runtime/'config.json'
            marker_bytes = os.urandom(32)
            with retained.open('xb') as pending:
                pending.write(marker_bytes)
            blocked()
            assert retained.read_bytes() == marker_bytes
            retained.unlink()
            extra = state_dir/'archive-state.json'
            extra.symlink_to(lock_path)
            blocked()
            assert extra.is_symlink() and extra.readlink() == lock_path
            extra.unlink()
            link = Path('/opt/test-instance-link')
            os.link(lock_path, link)
            blocked()
            assert link.samefile(lock_path)
            link.unlink()
            print('PASS LinuxSystem held lock, retained runtime configuration, extra state link and shared lock blocked before stop', flush=True)
            Path('/opt/inbound-control').unlink()
            remove('--remove-data')
            assert not program.exists() and not data.exists()
            print('PASS LinuxSystem published ledger retirement, identity, retained replay history and platform purge')
            raise SystemExit(0)
        if not Path('/opt/test-inbound-client').exists() and not Path('/opt/test-retire-uninstall').exists():
            roles = ('server', 'guardian', 'privileged-helper', 'proxy-expiry')
            before = [pid(role) for role in roles]
            assert all(before)
            # Use synthetic IDs and a missing state directory. Exit 64 means
            # invalid selection, 66 means the parser reached inventory review.
            coordinator = Path(f'/proc/{before[0]}/exe').resolve(strict=True)
            probe = Path('/opt/uninstall-order-probe')
            assert not probe.exists()
            suffix = '-' + 'a' * 32 + '-' + 'b' * 64
            for order, expected in ((('crt', 'inc'), 66), (('inc', 'crt'), 64),
                                    (('tdf', 'sub'), 64), (('sub', 'sub'), 64)):
                selection = ','.join(kind + suffix for kind in order)[:-1] + 'c'
                result = subprocess.run([coordinator, 'coordinate-system-uninstall', 'a' * 64, 'retain',
                                         'absent', probe/'program', probe/'data', 'none', selection],
                                        input=b'', capture_output=True, timeout=15)
                assert result.returncode == expected and not result.stdout and not result.stderr
            assert not probe.exists() and [pid(role) for role in roles] == before
            print('PASS LinuxSystem coordinator refused category inversions and repeated record before inventory or stop')
            head = Path('/etc/relaxkonos/proxy/proxy-server.head')
            ledger = data/'proxy/state/proxy-server.protected'
            assert not head.exists() and not ledger.exists()
            for orphan in (head.with_suffix('.head.uninstall'), head.with_suffix('.head.new'), head,
                           ledger.with_suffix('.protected.uninstall'), ledger.with_suffix('.protected.expiry')):
                assert orphan.parent.resolve(strict=True) == orphan.parent
                evidence = os.urandom(32)
                with orphan.open('xb') as probe:
                    probe.write(evidence)
                    stamp = os.fstat(probe.fileno())
                try:
                    if orphan.name == 'proxy-server.head.uninstall':
                        exercise('--inbound-orphan')
                    denied = remove('--remove-data', expect=66)
                    assert 'purge-blocked retained=proxy.inbound. Data was preserved.' in denied.splitlines()
                    assert [pid(role) for role in roles] == before and not ledger.exists()
                finally:
                    assert os.path.samestat(stamp, orphan.lstat()) and orphan.read_bytes() == evidence
                    orphan.unlink()
                print('PASS LinuxSystem isolated', orphan.name, 'blocked purge before stop')
        if Path('/opt/test-inbound-retire').is_file():
            import hashlib
            offline = Path('/opt/test-retire-uninstall').is_file()
            control = Path('/opt/inbound-control')
            exercise('--inbound-retire-start')
            saved = json.loads(control.read_bytes())
            denied = remove('--remove-data', expect=66)
            assert 'retained=proxy.inbound' in denied and pid('server')
            option = '--inbound-authorization'
            if offline:
                roles = ('server', 'guardian', 'privileged-helper', 'proxy-expiry')
                before = [pid(role) for role in roles]
                assert all(before)
                client_file = Path('/opt/test-inbound-client')
                if client_file.exists():
                    client = client_file.read_text()
                    plan, revoked, grant = receive_approval(
                        client, f"{password} {saved['pin']} retire-uninstall:1", 242, count=3)
                    assert re.fullmatch('uplan-[0-9a-f]{32}', plan) and plan != saved['plan']
                    assert re.fullmatch('inr-[0-9a-f]{32}-[0-9a-f]{64}', revoked)
                    assert re.fullmatch('inr-' + plan[6:] + '-[0-9a-f]{64}', grant)
                    assert revoked[4:36] != plan[6:]
                    remove(option, saved['grant'], expect=66)
                    saved.update(plan=plan, cancelled='uplan-' + revoked[4:36], revoked=revoked, grant=grant)
                    control.write_text(json.dumps(saved))
                    print('PASS LinuxSystem', client, 'retirement grant superseded previous approval')
                remove(option, saved['revoked'], expect=66)
                remove(option, saved['grant'], '--remove-data', expect=64)
                assert before == [pid(role) for role in roles]
                assert (data/'proxy/state/proxy-server.protected').is_file()
                print('PASS LinuxSystem cancelled retirement and combined purge blocked before stop, live ledger retained')
                remove(option, saved['grant'])
                if client_file.exists():
                    confirm_client_closed()
            else:
                client = Path('/opt/test-inbound-client').read_text()
                cancelled, plan = receive_approval(client, f"{password} {saved['pin']} retire:1", 77)
                assert all(re.fullmatch('uplan-[0-9a-f]{32}', value) for value in (cancelled, plan))
                control.write_text(json.dumps(dict(saved, cancelled=cancelled, plan=plan)))
            def verify_pair():
                state = data/'proxy/state'
                assert not list(state.glob('proxy-server.protected*'))
                assert not list(Path('/etc/relaxkonos/proxy').glob('proxy-server.head*'))
                assert (data/'proxy/config/proxy-server.receipts.seal').read_bytes() == hashlib.sha256(
                    (state/'proxy-server.receipts').read_bytes()).digest()
            verify_pair()
            if not offline:
                print('PASS LinuxSystem', client, 'cancelled first review then confirmed a distinct retirement plan')
                remove()
            assert not program.exists() and data.exists()
            verify_pair()
            assert identity == install(tls=True)
            if offline:
                remove(option, saved['grant'], expect=66)
                print('PASS LinuxSystem stage six retirement sealed receipt verified, spent grant rejected after reinstall')
            exercise('--inbound-retire-check')
            verify_pair()
            control.unlink()
            remove('--remove-data')
            assert not program.exists() and not data.exists()
            print('PASS LinuxSystem', 'stage six' if offline else 'client', 'retirement, retained replay protection and final purge')
            raise SystemExit(0)
        exercise('--inbound-handoff')
        original = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
        control = Path('/opt/inbound-control')
        approved = json.loads(control.read_bytes())
        option = '--inbound-authorization'
        client = Path('/opt/test-inbound-client')
        if client.exists():
            kind = client.read_text()
            plan, revoked, grant = receive_approval(kind, f"{password} {approved['pin']} {approved['removed']}", 242, count=3)
            assert re.fullmatch('uplan-[a-f0-9]{32}', plan) and plan != approved['plan']
            kind_code = ('ind' if 'keptInbound' in approved else 'ins' if 'keptSubscription' in approved
                         else 'inp' if 'retainedDraft' in approved else 'inc')
            prefix = kind_code + '-' + approved['removed'].replace('-', '') + '-'
            assert all(re.fullmatch(prefix + '[a-f0-9]{64}', code) for code in (revoked, grant))
            remove(option, approved['grant'], expect=66)
            approved.update(plan=plan, revoked=revoked, grant=grant)
            control.write_text(json.dumps(approved))
            print('PASS LinuxSystem inbound', kind, 'handoff and previous grant refusal')
        certificate = []
        if not client.exists():
            before_handoff = {file: file.read_bytes() for file in (ledger, head, Path(str(ledger) + '.expiry'))}
            certificate = ['--certificate-authorizations', approved['certificate']['authorizationId']]
            remove('--certificate-authorizations', approved['stale'], option, approved['grant'], expect=66)
            remove(*certificate, option, approved['revoked'], expect=66)
            print('PASS LinuxSystem changed inbound generation or revoked credential blocked the entire pair')
        remove(option, approved['revoked'], expect=66)
        remove(option, approved['grant'], '--remove-data', expect=64)
        assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
        print('PASS LinuxSystem inbound revocation and purge blocked before stop')
        remove(*certificate, option, approved['grant'])
        assert data.exists() and not program.exists()
        if client.exists():
            confirm_client_closed()
        first_identity = identity
        identity = install(tls=True)
        assert identity == first_identity
        remove(option, approved['grant'], expect=66)
        if certificate:
            remove(*certificate, expect=66)
        exercise('--inbound-receipt')
        if 'keptInbound' in approved:
            import hashlib
            state = data/'proxy/state'
            archive = state/'proxy-server.receipts'
            seal = data/'proxy/config/proxy-server.receipts.seal'
            def retired():
                assert not list(state.glob('proxy-server.protected*'))
                assert not list(Path('/etc/relaxkonos/proxy').glob('proxy-server.head*'))
                assert archive.is_file() and seal.is_file() and seal.read_bytes() == hashlib.sha256(archive.read_bytes()).digest()
            retired()
            remove()
            assert not program.exists() and data.exists()
            retired()
            identity = install(tls=True)
            assert identity == first_identity
            exercise('--inbound-retired')
            retired()
            control.unlink()
            remove('--remove-data')
            assert not program.exists() and not data.exists()
            print('PASS LinuxSystem receipt pair only, original identity, empty ledger retirement and final platform purge')
            raise SystemExit(0)
        if certificate:
            approved = json.loads(control.read_bytes())
            grant = approved['principal']['authorizationId']
            original = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
            remove(option, approved['cancelled'], expect=66)
            remove(option, grant, '--remove-data', expect=64)
            # Only the disposable nspawn database, after the first receipt exists.
            assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
            def receipt_schema(sql):
                db = sqlite3.connect((data/'server/relaxkonos.db').as_uri() + '?mode=rw', uri=True)
                try:
                    db.execute(sql)
                    db.commit()
                finally:
                    db.close()
            for change, undo in [
                ('CREATE TRIGGER fixture_receipt AFTER INSERT ON inbound_removal_receipts BEGIN SELECT 1; END',
                 'DROP TRIGGER fixture_receipt'),
                ('CREATE TABLE fixture_link (ref TEXT REFERENCES inbound_removal_receipts(plan_id))',
                 'DROP TABLE fixture_link')
            ]:
                receipt_schema(change)
                try:
                    remove(option, grant, expect=66)
                    assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
                finally:
                    receipt_schema(undo)
            print('PASS LinuxSystem receipt trigger and foreign key each blocked principal removal before stop')
            assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
            remove(option, grant)
            assert data.exists() and not program.exists()
            identity = install(tls=True)
            assert identity == first_identity
            remove(option, grant, expect=66)
            exercise('--inbound-receipt')
            print('PASS LinuxSystem principal cancellation, purge refusal, stage six identity and replay')
            approved = json.loads(control.read_bytes())
            grant = approved['subscription']['authorizationId']
            original = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
            remove(option, approved['cancelled'], expect=66)
            remove(option, grant, '--remove-data', expect=64)
            assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
            remove(option, grant)
            assert data.exists() and not program.exists()
            identity = install(tls=True)
            assert identity == first_identity
            remove(option, grant, expect=66)
            exercise('--inbound-receipt')
            print('PASS LinuxSystem subscription cancellation, purge refusal, stage six identity and replay')

            # Only synthetic credentials in this isolated nspawn boot. Keep the
            # reference outside the restored files and never pass it via argv.
            exe = Path(f'/proc/{pid("server")}/exe').resolve(strict=True)
            roles = ('guardian', 'proxy-expiry', 'server')
            subprocess.run(['systemctl', 'stop', *('relaxkonos-' + role for role in roles)], check=True, timeout=60)
            assert not any(pid(role) for role in roles)
            instance, = [line.split('=', 1)[1] for line in Path('/etc/relaxkonos/server.env').read_text().splitlines()
                         if line.startswith('Observability__InstanceId=')]
            account = 'relaxkonos-server'
            assert exe.is_relative_to(program) and uuid.UUID(instance).int

            def checkpoint(reference=None, expected=0):
                result = subprocess.run([exe, 'inbound-checkpoint', 'export' if reference is None else 'verify'],
                                        input=reference or b'', capture_output=True, timeout=25, cwd=exe.parent,
                                        env={'HOME': str(data/'server-home'), 'PATH': '/usr/bin',
                                             'Observability__InstanceId': instance},
                                        user=account, group=account, extra_groups=[])
                if result.returncode != expected or result.stderr:
                    print('FAIL isolated checkpoint exit', result.returncode, 'expected', expected,
                          'stderr bytes', len(result.stderr))
                    raise AssertionError()
                if reference is None:
                    assert re.fullmatch(rb'RK-INBOUND-1-[0-9A-F]{64}\n', result.stdout)
                    return result.stdout
                assert not result.stdout

            def restore_inbound(snapshot):
                assert not any(pid(role) for role in roles)
                for file, content in snapshot.items():
                    # Preserve installed ownership and mode. Restore the latest
                    # version even on failure, before any service can restart.
                    assert file.resolve(strict=True) == file and file.stat().st_nlink == 1
                    file.write_bytes(content)

            latest = {file: file.read_bytes() for file in before_handoff}
            assert all(latest[file] != before_handoff[file] for file in (ledger, head))
            current = checkpoint()
            checkpoint(current)
            try:
                restore_inbound(before_handoff)
                previous = checkpoint()
                assert previous != current
                checkpoint(current, 66)
                checkpoint(previous)
            finally:
                restore_inbound(latest)
            checkpoint(previous, 66)
            checkpoint(current)
            assert latest == {file: file.read_bytes() for file in latest}
            print('PASS LinuxSystem installed service account rejected pre-handoff rollback and verified post-reinstall checkpoint')

            # Supply the same separately held reference to both installed
            # processes. No appsettings, service executable or key-ring edits.
            units = recovery_units
            dropins = [Path('/run/systemd/system')/(unit + '.d')/'checkpoint.conf' for unit in units]
            for dropin in dropins:
                dropin.parent.mkdir(exist_ok=True)
                with dropin.open('xb') as stream:
                    stream.write(b'[Service]\nRestart=no\nEnvironment=RELAXKONOS_INBOUND_RECOVERY_CHECKPOINT=' + current)
            subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=20)

            stop_checked, expect_rejection, expect_healthy = inbound_checks(units, before_handoff)

            try:
                restore_inbound(before_handoff)
                expect_rejection()
                print('PASS LinuxSystem Core and expiry service refused coherent old files at startup with exit 66')
                stop_checked()
                restore_inbound(latest)
                expect_healthy()
                print('PASS LinuxSystem matching reference restored HTTPS health with independent expiry service running')
            finally:
                stop_checked()
                restore_inbound(latest)
                for dropin in dropins:
                    dropin.unlink()
                subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=20)

            for setting in recovery_dropins:
                setting.parent.mkdir()
            with inbound_custodian(instance, previous, current, recovery_dropins, persist=checkpoint_boot) as seen:
                try:
                    restore_inbound(before_handoff)
                    expect_rejection()
                    assert len(seen) == 2
                    print('PASS LinuxSystem two distinct HTTPS challenges, both installed processes rejected pre-handoff ledger')
                    stop_checked()
                    restore_inbound(latest)
                    expect_healthy()
                    assert len(seen) == 4
                    print('PASS LinuxSystem HTTPS health and independent expiry restored via pinned custodian, AF_UNIX and PrivateNetwork retained')
                finally:
                    stop_checked()
                    restore_inbound(latest)
            if checkpoint_boot:
                control.unlink()
                resume_info.write_text(json.dumps([identity, instance, boot_id()]))
                print('PASS LinuxSystem persistent recovery settings prepared for second boot')
                raise SystemExit(0)
        control.unlink()
        remove()
        assert not program.exists() and data.exists()
        print('PASS LinuxSystem inbound handoff, identity, replay and final retained uninstall')
        raise SystemExit(0)
    exercise('--certificate-create')
    original = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    denied = remove('--remove-data', expect=66)
    assert 'certificates.metadata' in denied and 'certificates.material' in denied
    assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    print('PASS LinuxSystem certificate metadata and material blocked purge before stop')
    if Path('/opt/test-certificate-uninstall').exists():
        exercise('--certificate-handoff')
        control = Path('/opt/leaf-control')
        approved = json.loads(control.read_bytes())
        option = '--certificate-authorizations'
        clients = Path('/opt/test-certificate-client')
        batch = not clients.is_file() or Path('/opt/test-certificate-batch').is_file()
        if clients.is_file():
            kind = clients.read_text()
            import hashlib
            import ssl
            leaf = data/'server/managed-certificates'/approved['leaf']/'nginx-fullchain.pem'
            pin = hashlib.sha256(ssl.PEM_cert_to_DER_cert(leaf.read_text())).hexdigest().upper()
            ids = [approved['extra']['certificateId'], approved['leaf']] if batch else [approved['leaf']]
            response = receive_approval(kind, f"{password} {pin} {','.join(ids)}", 485 if batch else 242, count=3)
            plans, revoked, grants = [field.split(',') for field in response]
            assert len(set(plans + revoked + grants)) == 3 * len(ids)
            old = [approved['plan']] + ([approved['extra']['planId']] if batch else [])
            for cid, plan, cancelled, issued in zip(ids, plans, revoked, grants, strict=True):
                assert re.fullmatch('uplan-[a-f0-9]{32}', plan) and plan not in old
                prefix = 'crt-' + cid.replace('-', '') + '-'
                assert all(re.fullmatch(prefix + '[a-f0-9]{64}', code) for code in (cancelled, issued))
            remove(option, approved['grant'], expect=66)
            if batch:
                remove(option, approved['extra']['authorizationId'], expect=66)
                remove(option, revoked[0], expect=66)
                approved['extra'].update(planId=plans[0], authorizationId=grants[0])
                print('PASS LinuxSystem certificate', kind, 'two new plans and exact ordered leaves, previous approvals refused')
            approved.update(plan=plans[-1], revoked=revoked[-1], grant=grants[-1])
            control.write_text(json.dumps(approved))
            print('PASS LinuxSystem certificate', kind, 'handoff and prior session approval refused')
        remove(option, approved['revoked'], expect=66)
        remove(option, approved['grant'], '--remove-data', expect=64)
        assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
        print('PASS LinuxSystem revoked certificate approval and purge refused before stop')
        material = data/'server/managed-certificates'
        sibling = material/approved['retained']/'nginx-private.key'
        stamp = sibling.stat().st_ino
        original_sibling = sibling.read_bytes()
        codes = approved['grant']
        if batch:
            extra = approved['extra']
            other = material/extra['certificateId']/'nginx-private.key'
            before = other.read_bytes()
            assert other.stat().st_ino != stamp and before != original_sibling
            codes = extra['authorizationId'] + ',' + approved['grant']
            remove(option, approved['grant'] + ',' + approved['revoked'], expect=64)
            remove(option, extra['authorizationId'] + ',' + approved['revoked'], expect=66)
            marker = material/approved['leaf']/'unexpected-file'
            with marker.open('xb') as stream:
                stream.write(b'keep')
            try:
                remove(option, codes, expect=66)
                assert marker.read_bytes() == b'keep' and other.read_bytes() == before
                assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
            finally:
                marker.unlink()
            print('PASS LinuxSystem duplicate certificate, revoked last grant and final directory drift refused before stop')
        remove(option, codes)
        assert data.exists() and not program.exists() and not (material/approved['leaf']).exists()
        if batch:
            assert not other.parent.exists()
            print('PASS LinuxSystem two authorized leaf directories removed in caller order, retained third key unchanged')
        assert sibling.stat().st_ino == stamp and sibling.read_bytes() == original_sibling
        if clients.is_file():
            confirm_client_closed()
        print('PASS LinuxSystem certificate stage six removed only the authorized material and retained platform data')
        first_identity = identity
        identity = install(tls=True)
        assert identity == first_identity
        remove(option, approved['grant'], expect=66)
        if batch:
            remove(option, extra['authorizationId'], expect=66)
            remove(option, codes, expect=66)
            assert sibling.stat().st_ino == stamp and sibling.read_bytes() == original_sibling
            print('PASS LinuxSystem both certificate grants and combined replay refused after reinstall')
        print('PASS LinuxSystem certificate approval replay refused under original installation identity')
        exercise('--certificate-receipt')
        control.unlink()
        remove('--remove-data')
        assert not data.exists() and not program.exists()
        print('PASS LinuxSystem certificate handoff and cleanup')
        raise SystemExit(0)
    exercise('--certificate-remove')
    assert pid('server') != original[0] and original[1:] == [pid(role) for role in ('guardian', 'privileged-helper')]
    remove('--remove-data')
    assert not data.exists() and not program.exists()
    print('PASS LinuxSystem certificate removal and final purge')
    raise SystemExit(0)
if Path('/opt/test-compose-discard').is_file():
    import secrets
    import hashlib
    password = secrets.token_urlsafe(32)
    subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)
    custom = Path('/opt/test-compose-custom').is_file()
    root = data/('server/custom-compose' if custom else 'docker-compose')
    def configure_root():
        if not custom:
            return
        import http.client
        drop = Path('/run/systemd/system/relaxkonos-server.service.d')
        drop.mkdir(parents=True, exist_ok=True)
        settings = drop/'source.env'
        override = drop/'source.conf'
        settings.write_text(f'DockerCompose__DataDirectory={root}\n')
        override.write_text(f'[Service]\nEnvironmentFile={settings}\n')
        try:
            subprocess.run(['systemctl', 'daemon-reload'], check=True)
            subprocess.run(['systemctl', 'restart', 'relaxkonos-server'], check=True, timeout=45)
            tls = None
            if tablet_compose:
                import ssl
                tls = ssl.create_default_context(cadata=tablet_bootstrap())
            for _ in range(200):
                health = (http.client.HTTPSConnection('127.0.0.1', 5000, timeout=2, context=tls) if tls
                          else http.client.HTTPConnection('127.0.0.1', 5000, timeout=2))
                try:
                    health.request('GET', '/healthz')
                    if health.getresponse().status == 200:
                        break
                except OSError:
                    pass
                finally:
                    health.close()
                time.sleep(.15)
            else:
                raise AssertionError('Server startup timeout')
        finally:
            override.unlink()
            settings.unlink()
            subprocess.run(['systemctl', 'daemon-reload'], check=True)
        with sqlite3.connect(f'file:{data}/server/relaxkonos.db?mode=ro', uri=True) as db:
            assert db.execute("SELECT count(*) FROM docker_compose_roots WHERE relative_path='server/custom-compose'").fetchone() == (1,)
        db.close()
    def session(flag):
        configure_root()
        current = Path(f'/proc/{pid("server")}/exe').resolve(strict=True)
        assert (program/'current/server/RelaxKonOS.Server').samefile(current)
        assert json.loads((data/'install-state.json').read_bytes())['dockerAccess'] is True
        subprocess.run([sys.executable, '/opt/recovery-roles.py', current.parent.parent.name, 'rktest', flag],
                       input=password + '\n', text=True, check=True, timeout=130)
    def snapshot():
        return {p.relative_to(root): (p.stat().st_ino, hashlib.sha256(p.read_bytes()).digest())
                for p in root.rglob('*') if p.is_file()}
    def blocked():
        before = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
        assert all(before)
        denial = remove('--remove-data', expect=66)
        assert ('retained=docker.custom-compose.sources' if custom else 'retained=docker.docker-compose.sources') in denial
        assert [pid(role) for role in ('server', 'guardian', 'privileged-helper')] == before
        assert snapshot() == saved
    batch = Path('/opt/test-compose-batch').is_file()
    if batch:
        def prepare_retained(label):
            session('--compose-retain')
            record = Path('/opt/compose-' + label)
            Path('/opt/compose-review').rename(record)
            name = json.loads(record.read_bytes())['name']
            assert re.fullmatch('rkhttp[a-f0-9]{32}', name)
            return name
        sibling = prepare_retained('sibling')
        second = prepare_retained('second')
    session('--compose-retain')
    saved = snapshot()
    assert len(saved) == (10 if batch else 4) and Path('stack-operations.json') in saved
    blocked()
    remove()
    assert not program.exists() and snapshot() == saved
    if tablet_compose:
        assert batch and Path('/opt/test-compose-client').read_text() == 'android'
    identity = install(tls=tablet_compose)
    blocked()
    print('PASS installed Compose source and receipt ledger blocked purge before shutdown, survived keep and reinstall')
    if Path('/opt/test-compose-uninstall').is_file():
        project = json.loads(Path('/opt/compose-review').read_bytes())['name']
        client_flag = Path('/opt/test-compose-client')
        client_kind = client_flag.read_text() if client_flag.is_file() else None
        assert client_kind in (None, 'android', 'desktop')
        if client_kind:
            assert re.fullmatch('rkhttp[a-f0-9]{32}', project)
            if custom:
                # Reinstall uses the default configuration. First verify the
                # retained registration, then serve the same custom root again.
                configure_root()
                for name in ([project, second, sibling] if batch else [project]):
                    assert not (data/'docker-compose'/name).exists()
                print(f'PASS {client_kind} LinuxSystem reactivated registered custom Compose root after default reinstall')
            assert (root/project/'compose.source.yaml').is_file() and snapshot() == saved
            targets = [second, project] if batch else [project]
            selection = ','.join(targets)
            if tablet_compose:
                selection = tablet_pin() + ' ' + selection
            revoked, active = receive_approval(client_kind, password + ' ' + selection, 204 * len(targets) - 1)
            pairs = [value.split(',') for value in (revoked, active)]
            assert all(len(codes) == len(targets) for codes in pairs)
            for name, old, new in zip(targets, *pairs):
                prefix = 'cps-' + hashlib.sha256(name.encode()).hexdigest()[:32] + '-'
                assert old != new and all(re.fullmatch(prefix + '[a-f0-9]{64}', code) for code in (old, new))
        else:
            session('--compose-handoff')
            revoked, prior, active = json.loads(Path('/opt/compose-handoff').read_bytes())
        def deny(approval, *more, code=66):
            before = pid('server')
            remove('--compose-authorizations', approval, *more, expect=code)
            assert before == pid('server') and snapshot() == saved
        deny(revoked)
        if not client_kind:
            deny(prior)
        if batch:
            first_code, last_code = active.split(',')
            assert len({project, second, sibling}) == 3
            assert first_code.startswith('cps-' + hashlib.sha256(second.encode()).hexdigest()[:32] + '-')
            assert last_code.startswith('cps-' + hashlib.sha256(project.encode()).hexdigest()[:32] + '-')
            revoked_last = revoked.split(',')[-1]
            deny(first_code + ',' + revoked_last)
            if not client_kind:
                deny(first_code + ',' + prior)
            deny(last_code + ',' + revoked_last, code=64)
            print('PASS invalid last approval and repeated Compose project refused before stop, three source sets intact')
        deny(active, '--remove-data', code=64)
        deny(active, '--compose-authorizations', active, code=64)
        policy = Path('/etc/relaxkonos/docker-access-user')
        held = policy.with_suffix('.test')
        policy.rename(held)
        try:
            deny(active, code=65)  # Installation policy unreadable.
        finally:
            held.rename(policy)
        volume = 'fixture-' + project
        subprocess.run(['docker', 'volume', 'create', '--label', 'com.docker.compose.project=' + project, volume],
                       check=True, stdout=subprocess.DEVNULL, timeout=10)
        try:
            deny(active)
        finally:
            subprocess.run(['docker', 'volume', 'rm', volume], check=True, stdout=subprocess.DEVNULL, timeout=10)
        if client_kind:
            print(f'PASS LinuxSystem refused {client_kind} revoked code, conflicting purge, duplicate, lost Docker policy and new volume')
        else:
            print('PASS before freeze refused cancelled and superseded approvals, conflicting purge, duplicate, lost Docker policy and new volume')
        if custom and not client_kind:
            # Alter the Engine only after the installed Core has drained and
            # exited. The first post-stop verification must abort the freeze.
            hook = Path('/opt/late-compose-volume')
            hook.mkdir(mode=0o700)
            wrapper = hook/'systemctl'
            wrapper.write_text("""#!/bin/bash
set -eu
/usr/bin/systemctl "$@"
if [[ $# == 2 && $1 == stop && $2 == relaxkonos-server.service ]]; then
    [[ $(/usr/bin/systemctl show "$2" -p MainPID --value) == 0 ]]
    /usr/bin/docker volume create --label com.docker.compose.project="$TEST_PROJECT" "fixture-$TEST_PROJECT" >/dev/null
fi
""")
            wrapper.chmod(0o700)
            refusal = subprocess.run(['bash', bundle/'deployment/bootstrap/uninstall-relaxkonos.sh',
                '--non-interactive', '--expected-installation-id', identity, '--compose-authorizations', active],
                env=dict(os.environ, PATH=str(hook)+':'+os.environ['PATH'], TEST_PROJECT=project),
                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=110)
            assert refusal.returncode == 66 and not pid('server') and snapshot() == saved
            assert subprocess.check_output(['docker', 'volume', 'ls', '-q'], text=True).splitlines() == [volume]
            failed, = [json.loads(row.removeprefix('uninstall-execution ')) for row in refusal.stdout.splitlines()
                       if row.startswith('uninstall-execution ')]
            assert not failed['completed'] and failed['failed'][0]['stage'] == 'FreezeConflictingWrites'
            assert any(row['stage'] == 'ProcessExplicitBusinessData' for row in failed['notExecuted'])
            assert program.exists() and (guardian/'program').exists()
            subprocess.run(['docker', 'volume', 'rm', volume], check=True, stdout=subprocess.DEVNULL, timeout=10)
            Path('/opt/compose-handoff').unlink()
            old = active
            session('--compose-handoff')
            _, _, active = json.loads(Path('/opt/compose-handoff').read_bytes())
            deny(old)
            print('PASS registered custom root, new volume after Core stop blocked stage 6 and preserved programs, old grant refused on restart')
        remove('--compose-authorizations', active)
        remaining = {Path('stack-operations.json'): saved[Path('stack-operations.json')]}
        if batch:
            assert not (root/second).exists()
            remaining.update((p, v) for p, v in saved.items() if p.parts[0] == sibling)
            assert len(remaining) == 4
        assert not program.exists() and data.is_dir() and snapshot() == remaining
        assert not (root/project).exists()
        if client_kind:
            confirm_client_closed()
        retained = identity
        identity = install(tls=tablet_compose)
        assert identity == retained and snapshot() == remaining
        if client_kind:
            print(f'PASS {client_kind} LinuxSystem stage 6 selected source removed, original identity and ledger verified on reinstall')
        before = pid('server')
        remove('--compose-authorizations', active, expect=66)
        assert before == pid('server')
        if batch:
            for approval in (first_code, last_code):
                remove('--compose-authorizations', approval, expect=66)
            assert before == pid('server') and snapshot() == remaining
            saved = remaining
            blocked()
            print('PASS LinuxSystem two Compose removals in caller order, individual replay denied and sibling protected after reinstall')
            # The last project still needs its own review, independently of the batch.
            Path('/opt/compose-sibling').replace('/opt/compose-review')
            session('--compose-discard')
            print('PASS independent online review required to discard the preserved third project')
        else:
            print('PASS LinuxSystem stage 6 removed only the authorized Compose source, preserved ledger and refused replay after reinstall')
    else:
        session('--compose-discard')
    assert {entry.name for entry in root.iterdir()} == {'stack-operations.json', 'preview'}
    assert (root/'preview').is_dir() and not (root/'preview').is_symlink() and not any((root/'preview').iterdir())
    assert (root/'stack-operations.json').is_file()
    print('PASS discard kept only the terminal ledger and empty preview workspace')
    remove('--remove-data')
    assert not data.exists() and not program.exists()
    print('PASS LinuxSystem Compose discard, reinstall and purge')
    raise SystemExit(0)
if Path('/opt/test-backup-removal').is_file():
    import base64
    import secrets
    import http.client
    password = secrets.token_urlsafe(32)
    subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)
    directory = Path('/run/systemd/system/relaxkonos-server.service.d')
    directory.mkdir(parents=True, exist_ok=True)
    settings = directory/'backup.env'
    override = directory/'backup.conf'
    custom = Path('/opt/test-backup-custom').is_file()
    batch = Path('/opt/test-backup-batch').is_file()
    store = 'custom/backups' if custom else 'backup-recovery'
    if tablet_backup:
        assert batch and custom and Path('/opt/test-backup-client').read_text() == 'android'

    def verify_backup():
        version = Path(f'/proc/{pid("server")}/exe').resolve(strict=True).parent.parent.name
        subprocess.run([sys.executable, '/opt/recovery-roles.py', version, 'rktest', '--backup-removal'],
                       input=password + '\n', text=True, check=True, timeout=80)
    def check_configured_store(with_key):
        with settings.open('x') as config:
            os.fchmod(config.fileno(), 0o600)
            if custom:
                config.write('BackupRecovery__RootDirectory=data/custom/backups\n')
            if with_key:
                limit = 3 if batch else 2 if custom and Path('/opt/test-backup-client').is_file() else 1
                config.write(f'BackupRecovery__MaximumVerifiedBackupsPerApplication={limit}\nBackupRecovery__KeyEncryptionKeyBase64=' +
                             base64.b64encode(secrets.token_bytes(32)).decode() + '\n')
        override.write_text(f'[Service]\nEnvironmentFile={settings}\n')
        try:
            subprocess.run(['systemctl', 'daemon-reload'], check=True)
            subprocess.run(['systemctl', 'restart', 'relaxkonos-server'], check=True, timeout=45)
            tls = None
            if tablet_backup:
                import ssl
                tls = ssl.create_default_context(cadata=tablet_bootstrap())
            for _ in range(200):
                health = (http.client.HTTPSConnection('127.0.0.1', 5000, timeout=2, context=tls) if tls
                          else http.client.HTTPConnection('127.0.0.1', 5000, timeout=2))
                try:
                    health.request('GET', '/healthz')
                    if health.getresponse().status == 200:
                        break
                except OSError:
                    pass
                finally:
                    health.close()
                time.sleep(.15)
            else:
                raise AssertionError('Server startup timeout')
            verify_backup()
        finally:
            override.unlink()
            settings.unlink()
            subprocess.run(['systemctl', 'daemon-reload'], check=True)
    check_configured_store(True)
    original = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    denial = remove('--remove-data', expect=66)
    assert 'purge-blocked retained=application-deployments.state. Data was preserved.' in denial.splitlines()
    assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    print('PASS LinuxSystem retained application and ledger blocked purge before shutdown')
    control = Path('/opt/backup-receipt')
    handoff = json.loads(control.read_text())
    approved = handoff['authorization']
    client_flag = Path('/opt/test-backup-client')
    if client_flag.is_file():
        client_kind = client_flag.read_text()
        application = str(uuid.UUID(handoff['application']))
        backup = str(uuid.UUID(handoff['offlineId']))
        targets = [str(uuid.UUID(handoff['firstId'])), backup] if batch else [backup]
        selection = application + ' ' + ','.join(targets)
        if tablet_backup:
            selection = tablet_pin() + ' ' + selection
        plans, approvals = receive_approval(client_kind, password + ' ' + selection, 281 if batch else 140)
        old_plans = {handoff['offlinePlan'], handoff.get('firstPlan')}
        old_codes = {approved, handoff['revoked'], handoff.get('firstApproval')}
        assert len(set(plans.split(','))) == len(targets)
        for backup_id, plan, issued in zip(targets, plans.split(','), approvals.split(','), strict=True):
            assert re.fullmatch('uplan-[0-9a-f]{32}', plan) and plan not in old_plans
            assert re.fullmatch('bdf-' + uuid.UUID(backup_id).hex + '-[a-f0-9]{64}', issued) and issued not in old_codes
        remove('--backup-authorizations', approved, expect=66)
        if batch:
            remove('--backup-authorizations', handoff['firstApproval'], expect=66)
            first_plan, plan = plans.split(',')
            first_code, issued = approvals.split(',')
            handoff.update(firstPlan=first_plan, firstApproval=first_code,
                           firstLookup='backup-recovery/backups/' + targets[0] + '/removal/receipts/' + first_plan)
            print(f'PASS {client_kind} ordered backup batch, both revoked fixture codes rejected, two fresh plans')
        else:
            plan, issued = plans, approvals
        approved = issued
        handoff.update(offlinePlan=plan, offlineLookup='backup-recovery/backups/' + backup + '/removal/receipts/' + plan)
        del handoff['authorization']
        control.write_text(json.dumps(handoff))
        print(f'PASS {client_kind} backup handoff replaced revoked fixture grant with a new plan for the retained object')
    ciphertext = data/'server'/store/'objects'/uuid.UUID(handoff['offlineId']).hex/'definition.rkbr'
    if custom:
        import sqlite3
        with sqlite3.connect((data/'server/relaxkonos.db').as_uri() + '?mode=ro', uri=True) as db:
            assert db.execute("SELECT COUNT(*) FROM application_deployment_roots WHERE relative_path='server/custom/backups'").fetchone() == (1,)
        db.close()
        assert not (data/'server/backup-recovery/objects'/uuid.UUID(handoff['offlineId']).hex).exists()
        print('PASS LinuxSystem registered custom backup root, no default copy')
    if batch:
        assert custom
        first = data/'server'/store/'objects'/uuid.UUID(handoff['firstId']).hex/'definition.rkbr'
        first_bytes = first.read_bytes()
        assert first_bytes.startswith(b'RKBR1')
        remove('--backup-authorizations', approved + ',' + handoff['revoked'], expect=64)
        remove('--backup-authorizations', handoff['firstApproval'] + ',' + handoff['revoked'], expect=66)
        approved = handoff['firstApproval'] + ',' + approved
    original_bytes = ciphertext.read_bytes()
    if batch or (custom and client_flag.is_file()):
        sibling = data/'server'/store/'objects'/uuid.UUID(handoff['otherManifest']['backupId']).hex/'definition.rkbr'
        assert not sibling.samefile(ciphertext) and not sibling.is_symlink()
        untouched = sibling.read_bytes()
        pinned = sibling.stat().st_ino
        assert untouched.startswith(b'RKBR1') and untouched != original_bytes and b'backup-fixture' not in untouched
    remove('--backup-authorizations', handoff['revoked'], expect=66)
    remove('--backup-authorizations', approved, '--remove-data', expect=64)
    ciphertext.write_bytes(original_bytes + b'changed')
    remove('--backup-authorizations', approved, expect=66)
    assert ciphertext.read_bytes() == original_bytes + b'changed'
    assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    if batch:
        assert first.read_bytes() == first_bytes and sibling.read_bytes() == untouched
        print('PASS backup duplicate, revoked last grant and last ciphertext drift blocked the entire batch')
    ciphertext.write_bytes(original_bytes)
    print('PASS LinuxSystem revoked, purge combination and ciphertext drift refused before shutdown')
    try:
        remove('--backup-authorizations', approved)
    except AssertionError:
        if batch:
            print('FAIL business backup files and active services', first.is_file(), ciphertext.is_file(),
                  [bool(pid(role)) for role in ('server','guardian','privileged-helper')], flush=True)
        raise
    assert not ciphertext.exists()
    if batch or (custom and client_flag.is_file()):
        assert not sibling.is_symlink() and sibling.stat().st_ino == pinned and sibling.read_bytes() == untouched
        if batch:
            assert not first.exists()
            print('PASS LinuxSystem removed two authorized backups in order and retained the unselected ciphertext')
        else:
            print('PASS selected older backup removed and adjacent encrypted object retained byte for byte')
    print('PASS LinuxSystem stage six removed selected definition backup before program removal')
    if client_flag.is_file():
        confirm_client_closed()
    assert install(tls=tablet_backup) == identity
    if batch or client_flag.is_file():
        running = pid('server')
        remove('--backup-authorizations', approved, expect=66)
        if batch:
            for grant in approved.split(','):
                remove('--backup-authorizations', grant, expect=66)
        assert running and running == pid('server')
        print('PASS LinuxSystem original installation identity and client grant replay refused without stopping Core')
    if custom:
        check_configured_store(False)
        if batch or client_flag.is_file():
            assert not ciphertext.exists() and not sibling.is_symlink()
            assert sibling.stat().st_ino == pinned and sibling.read_bytes() == untouched
            print('PASS original adjacent ciphertext and file identity survived reinstall without recovery key')
    else:
        verify_backup()
    remove()
    if custom:
        print('PASS LinuxSystem custom backup receipt from original directory without recovery key')
    print('PASS LinuxSystem definition backup retention and removal')
    sys.exit(0)

def record_login(password, profile, target):
    return password + ' ' + (tablet_pin() + ' ' if tablet_records else '') + profile + ' ' + target


if Path('/opt/test-tunnel-client').is_file():
    import secrets
    kind = Path('/opt/test-tunnel-client').read_text().strip()
    assert kind in ('profile', 'definition')
    password = secrets.token_urlsafe(32)
    subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)
    control = Path('/opt/tunnel-client.json')

    def check_tunnels():
        version = Path(f'/proc/{pid("server")}/exe').resolve(strict=True).parent.parent.name
        subprocess.run([sys.executable, '/opt/recovery-roles.py', version, 'rktest', '--tunnel-client'],
                       input=password + '\n', text=True, check=True, timeout=60)

    def encrypted_rows():
        db = sqlite3.connect((data/'server/relaxkonos.db').as_uri() + '?mode=ro', uri=True)
        try:
            rows = db.execute('SELECT ServerProfileId, ProtectedValue FROM tunnel_secrets').fetchall()
            assert all(value for _, value in rows)
            return {str(uuid.UUID(key)): value for key, value in rows}
        finally:
            db.close()

    check_tunnels()
    state = json.loads(control.read_text())
    profile, record = str(uuid.UUID(state['profile'])), str(uuid.UUID(state['record']))
    assert (profile == record) == (kind == 'profile')
    original = encrypted_rows()
    assert set(original) == {profile, state['keep']}
    before = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    operation, revoked, issued = receive_approval('android', record_login(password, profile, record), 240, count=3)
    assert str(uuid.UUID(operation)) == operation
    pattern = ('tpf-' if kind == 'profile' else 'tdf-') + uuid.UUID(record).hex + '-[a-f0-9]{64}'
    assert re.fullmatch(pattern, revoked) and re.fullmatch(pattern, issued)
    remove('--tunnel-authorizations', revoked, expect=66)
    remove('--tunnel-authorizations', issued, '--remove-data', expect=66)
    assert before == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    assert original == encrypted_rows()
    print('PASS LinuxSystem rejected Android revoked code and incomplete purge with original processes intact')
    remove('--tunnel-authorizations', issued)
    confirm_client_closed()
    assert encrypted_rows() == {state['keep']: original[state['keep']]}
    print('PASS Android ' + kind + ' stage 6 matched target and only expected encrypted rows remain byte for byte')
    state['operation'] = operation
    control.write_text(json.dumps(state))
    assert install(tls=tablet_records) == identity
    running = pid('server')
    remove('--tunnel-authorizations', issued, expect=66)
    assert running and pid('server') == running
    print('PASS LinuxSystem original identity and Android tunnel replay refused without stopping Core')
    check_tunnels()
    assert not encrypted_rows()
    remove('--remove-data')
    print('PASS LinuxSystem tunnel client uninstall and cleanup')
    sys.exit(0)


def seed_proxy_orphan():
    key = str(uuid.uuid4())
    # A disconnected definition, never fetched or decrypted. Profile creation and
    # every approval use the production HTTP pipeline.
    db = sqlite3.connect((data/'server/relaxkonos.db').as_uri()+'?mode=rw', uri=True)
    try:
        db.execute("""INSERT INTO proxy_subscriptions(subscription_id,name,profile_id,protected_url,created_at,updated_at)
                    VALUES(?,'Disposable orphan',?,'fixture',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)""",
                   (key, str(uuid.uuid4())))
        db.commit()
    finally:
        db.close()
    return key


if Path('/opt/test-proxy-client').is_file():
    import secrets
    password = secrets.token_urlsafe(32)
    subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)
    control = Path('/opt/test-proxy-rows')

    def check_proxy():
        version = Path(f'/proc/{pid("server")}/exe').resolve(strict=True).parent.parent.name
        subprocess.run([sys.executable, '/opt/recovery-roles.py', version, 'rktest', '--proxy-client'],
                       input=password + '\n', text=True, check=True, timeout=60)

    control.write_text(json.dumps(dict(orphan=seed_proxy_orphan())))
    check_proxy()
    state = json.loads(control.read_text())
    profile, orphan_id = state['selected'], state['orphan']
    before = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    runtime = data/'managed-mihomo'
    case = Path('/opt/test-proxy-client').read_text()
    assert case in ('--proxy-retained-android', '--proxy-android', '--proxy-desktop')
    registered = case == '--proxy-retained-android'
    client_kind = 'desktop' if case == '--proxy-desktop' else 'android'
    if registered:
        import hashlib
        ledger = runtime/'state/archive-state.json'
        def fingerprint():
            assert ledger.is_file() and not ledger.is_symlink()
            return ledger.stat().st_ino, hashlib.sha256(ledger.read_bytes()).digest()
        original = fingerprint()
    else:
        assert not runtime.exists()
    fields = receive_approval(client_kind, record_login(password, profile, orphan_id), 485, count=6)
    plans, revoked, issued = fields[:2], fields[2:4], fields[4:]
    assert all(re.fullmatch('uplan-[a-f0-9]{32}', plan) for plan in plans)
    for pair in (revoked, issued):
        assert re.fullmatch('sub-' + uuid.UUID(orphan_id).hex + '-[a-f0-9]{64}', pair[0])
        assert re.fullmatch('prf-' + uuid.UUID(profile).hex + '-[a-f0-9]{64}', pair[1])
    if registered:
        assert original == fingerprint()
        print('PASS proxy inventory and handoff preserved existing installation identity and bytes')
    else:
        assert not runtime.exists()
        print('PASS proxy inventory and handoff did not register an installation')
    for code in revoked:
        remove('--proxy-authorizations', code, expect=66)
    remove('--proxy-authorizations', ','.join(issued), '--remove-data', expect=66)
    assert before == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    print('PASS LinuxSystem refused both revoked codes and incomplete purge before stopping any service')
    remove('--proxy-authorizations', ','.join(issued))
    confirm_client_closed()
    assert data.exists() and not program.exists()
    audit = [json.loads(line) for line in (data/'proxy/state/proxy-audit.jsonl').read_text().splitlines()]
    assert [(e['planId'], e['result']) for e in audit if e.get('planId') in plans] == [
        (plan, result) for plan in plans for result in ('started', 'succeeded')]
    print('PASS ' + client_kind.capitalize() + ' orphan then profile received ordered started and succeeded audits')
    control.write_text(json.dumps(dict(state, plans=plans)))
    assert install(tls=tablet_records) == identity
    running = pid('server')
    remove('--proxy-authorizations', ','.join(issued), expect=66)
    assert running and pid('server') == running
    print('PASS original installation identity and proxy batch replay refused without stopping Core')
    check_proxy()
    if registered:
        assert original == fingerprint()
        denial = remove('--remove-data', expect=66)
        assert 'Unresolved transaction, workload, mount or retained component dependency.' in denial.splitlines()
        assert running == pid('server') and original == fingerprint()
        removal = remove('--remove-components', 'mihomo', '--remove-data', expect=66)
        assert 'Module recovery, unreadable state or retained runtime files prevent component cleanup.' in removal.splitlines()
        assert running == pid('server') and original == fingerprint()
        remove()
        assert not program.exists() and original == fingerprint()
        print('PASS managed Mihomo ledger protected from both purge attempts and unchanged after retained uninstall')
    else:
        assert not runtime.exists()
        remove('--remove-data')
        assert not data.exists() and not program.exists()
        print('PASS LinuxSystem clean proxy fixture purged without runtime remnants')
    print('PASS LinuxSystem proxy client uninstall and cleanup')
    sys.exit(0)

if Path('/opt/test-browser-client').is_file():
    scenario = Path('/opt/test-browser-client').read_text()
    assert scenario in ('--bookmark', '--history')
    history = scenario == '--history'
    name = scenario[2:]
    flag = scenario + '-authorization'
    import secrets
    password = secrets.token_urlsafe(32)
    subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)
    roles = ('server', 'guardian', 'privileged-helper')
    before = [pid(role) for role in roles]
    if history:
        retained, plan, revoked, issued = receive_approval('desktop', password + ' browser.history', 209, count=4)
        assert re.fullmatch('[0-9a-f]{32}', retained) and int(retained, 16)
        print('PASS LinuxSystem native history HWND, same URL drift, cancel, masked reveal, revoke and fresh handoff')
    else:
        plan, revoked, issued = receive_approval('desktop', password + ' browser.bookmarks', 176, count=3)
    assert re.fullmatch('uplan-[a-f0-9]{32}', plan)
    assert all(re.fullmatch(('hst-' if history else 'bkm-') + '[a-f0-9]{64}', code) for code in (revoked, issued))
    remove(flag, revoked, expect=66)
    remove('--remove-data', expect=66)
    if history:
        remove(flag, issued, '--remove-data', expect=66)
        print('PASS LinuxSystem retained bookmark blocked history-only purge')
    assert before == [pid(role) for role in roles]
    print(f'PASS LinuxSystem revoked desktop {name} approval and unapproved purge both blocked before stop')
    remove(flag, issued)
    confirm_client_closed()
    assert data.exists() and not program.exists()
    print(f'PASS LinuxSystem account {name} records removed at stage six, platform data retained')
    assert install() == identity
    running = pid('server')
    remove(flag, issued, expect=66)
    assert running and pid('server') == running
    print(f'PASS LinuxSystem original installation identity and desktop {name} replay refused')
    version = Path(f'/proc/{running}/exe').resolve(strict=True).parent.parent.name
    subprocess.run([sys.executable, '/opt/recovery-roles.py', version, 'rktest', scenario + '-client', plan, *([retained] if history else [])],
                   input=password + '\n', text=True, check=True, timeout=60)
    remove('--remove-data')
    assert not data.exists() and not program.exists()
    print(f'PASS LinuxSystem {name} client uninstall and cleanup')
    sys.exit(0)

if Path('/opt/test-bookmark-uninstall').is_file():
    import secrets
    password = secrets.token_urlsafe(32)
    subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)
    control = Path('/opt/bookmark-test')

    def review_bookmarks(action):
        version = Path(f'/proc/{pid("server")}/exe').resolve(strict=True).parent.parent.name
        subprocess.run([sys.executable, '/opt/recovery-roles.py', version, 'rktest', action],
                       input=password + '\n', text=True, check=True, timeout=60)
        return json.loads(control.read_text())

    original = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    nginx = data / 'webserver/nginx'
    assert nginx.is_dir() and not nginx.is_symlink() and not any(nginx.iterdir())
    site = nginx / 'fixture.conf'
    with site.open('xb') as stream:
        stream.write(b'private site')
    denial = remove('--remove-data', expect=66)
    assert 'purge-blocked retained=webserver.nginx. Data was preserved.' in denial.splitlines()
    assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    assert site.read_bytes() == b'private site'
    site.unlink()
    print('PASS LinuxSystem unmarked Nginx site blocked purge before any service stopped')
    invalid = review_bookmarks('--bookmark-uninstall')
    remove('--remove-data', expect=66)
    for kind, value in invalid.items():
        remove('--history-authorization' if kind == 'history' else '--bookmark-authorization', value, expect=66)
    if 'history' in invalid:
        print('PASS LinuxSystem stale history uninstall grant blocked before stop')
    assert original == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    print('PASS unapproved purge, revoked and changed bookmark sets blocked before stop')
    # Reauthenticate after a clean restart to discard the first session.
    subprocess.run(['systemctl', 'restart', 'relaxkonos-server'], check=True, timeout=45)
    for _ in range(120):
        if subprocess.run(['curl', '-fsS', '--max-time', '2', '-o', '/dev/null',
                           'http://127.0.0.1:5000/healthz'], stderr=subprocess.DEVNULL).returncode == 0:
            break
        time.sleep(.25)
    proxy_test = Path('/opt/test-proxy-uninstall').is_file()

    def orphan(previous=None):
        if not proxy_test:
            return
        key = seed_proxy_orphan()
        rows = dict(orphan=key)
        if previous:
            rows['previous'] = {k: {field: v[field] for field in ('planId', 'recordId', 'property')}
                                for k, v in previous['proxy'].items()}
        Path('/opt/test-proxy-rows').write_text(json.dumps(rows))

    def selections(approved):
        if not proxy_test:
            before = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
            remove('--bookmark-authorization', approved['authorizationId'], '--remove-data', expect=66)
            remove('--history-authorization', approved['history']['authorizationId'], '--remove-data', expect=66)
            assert before == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
            print('PASS LinuxSystem omitted history or bookmarks blocked purge with unchanged service PIDs')
            return ['--history-authorization', approved['history']['authorizationId']]
        ids = [item['authorizationId'] for item in approved['proxy'].values()]
        base = ['--bookmark-authorization', approved['authorizationId'], '--proxy-authorizations']
        before = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
        remove(*base, ids[0], '--remove-data', expect=66)
        remove(*base, ids[1], '--remove-data', expect=66)
        remove(*base, ids[0] + ',' + ids[0], expect=64)
        assert before == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
        print('PASS unselected subscriptions, unselected profiles and duplicate targets blocked before stop')
        args = ['--proxy-authorizations', ','.join(ids)]
        if 'tunnels' in approved:
            codes = [x['authorizationId'] for x in approved['tunnels']]
            args.extend(['--tunnel-authorizations', ','.join(codes)])
            remove(*base, ','.join(ids), '--tunnel-authorizations', codes[0]+','+codes[0], expect=64)
            remove(*base, ','.join(ids), '--remove-data', expect=66)
            if len(codes) == 2:
                remove(*base[:2], *args, '--remove-data', expect=66)
            assert before == [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
            print('PASS tunnel duplicate, omitted or incomplete purge refused before stop')
        return args

    orphan()
    approved = review_bookmarks('--bookmark-refresh')
    remove('--bookmark-authorization', approved['authorizationId'], *selections(approved))
    assert data.exists() and not program.exists()
    if proxy_test:
        audit = [json.loads(line) for line in (data/'proxy/state/proxy-audit.jsonl').read_text().splitlines()]
        for item in approved['proxy'].values():
            assert [event['result'] for event in audit if event.get('planId') == item['planId']] == ['started','succeeded']
        print('PASS per-record proxy audit started and succeeded in retained installation')
    identity = install()
    orphan(approved)
    approved = review_bookmarks('--bookmark-uninstall')
    remove('--remove-components', 'mihomo', '--bookmark-authorization', approved['authorizationId'], *selections(approved), '--remove-data')
    assert not data.exists() and not program.exists()
    print('PASS LinuxSystem account bookmark uninstall and cleanup')
    raise SystemExit(0)
if Path('/opt/test-database-recovery').is_file():
    import hashlib
    import pwd
    owner = pwd.getpwnam("relaxkonos-server")
    directory = data/'server'
    main = directory/'relaxkonos.db'
    alerts, audit = directory/'event-alerts.db', directory/'security-audit.db'
    wal, rollback = directory/'event-alerts.db-wal', directory/'security-audit.db-journal'
    # Let the installed writers release all three databases. The test
    # connections exit with dirty state before the actual purge preflight.
    subprocess.run(['systemctl', 'stop', 'relaxkonos-docker-watch.service', 'relaxkonos-guardian-watch.service', 'relaxkonos-tunnel-watch.service',
                    'relaxkonos-proxy-expiry.service', 'relaxkonos-certificate-renewal.timer',
                    'relaxkonos-postgresql-backup.timer', 'relaxkonos-subscription-refresh.timer'], check=True)
    subprocess.run(['systemctl', 'stop', 'relaxkonos-server.service'], check=True)
    assert not pid('server') and all(file.is_file() for file in [main, audit, alerts])
    def service_sql(script):
        subprocess.run([sys.executable, '-I', '-c', script, alerts, audit], cwd='/',
                       user=owner.pw_uid, group=owner.pw_gid, extra_groups=[], check=True, timeout=25)
    service_sql("""
import os, sqlite3, sys
events, audit = [sqlite3.connect(path) for path in sys.argv[1:]]
assert events.execute("pragma journal_mode=wal").fetchone()==("wal",)
events.execute("create table recovery_probe(v integer)")
events.commit()
assert events.execute("pragma wal_checkpoint(truncate)").fetchone()[0]==0
events.execute("insert into recovery_probe values (42)")
events.commit()
assert audit.execute("pragma journal_mode=delete").fetchone()==("delete",)
audit.execute("pragma synchronous=full")
audit.execute("pragma cache_size=8")
audit.execute("create table recovery_probe(v integer, payload blob)")
audit.executemany("insert into recovery_probe values (7, zeroblob(3500))", [()] * 180)
audit.commit()
audit.execute("begin immediate")
audit.execute("update recovery_probe set v=99")
os._exit(0)
""")
    assert wal.stat().st_size > 32 and rollback.stat().st_size > 512
    def raw_count(db, value):
        con = sqlite3.connect(db.as_uri()+'?immutable=1', uri=True)
        try:
            return con.execute('select count(*) from recovery_probe where v=?', (value,)).fetchone()[0]
        finally:
            con.close()
    assert raw_count(alerts, 42) == 0 and raw_count(audit, 99) > 0
    print('PASS service account committed only to WAL and spilled uncommitted changes to the audit database')
    def digest(path):
        return hashlib.sha256(path.read_bytes()).hexdigest()
    initial = {path.name: digest(path) for path in (alerts, audit, wal, rollback)}
    hook = Path('/opt/database-journal-failure')
    hook.mkdir(mode=0o700)
    script = hook/'rm'
    script.write_text("""#!/bin/bash
set -eu
if [[ $# == 3 && $1 == -rf && $2 == -- && $3 == /var/lib/relaxkonos/server ]]; then
    cd /var/lib/relaxkonos/server
    test -f ../.purge-sqlite
    /usr/bin/rm -- event-alerts.db-wal security-audit.db-journal
    exit 1
fi
exec /usr/bin/rm "$@"
""")
    script.chmod(0o700)
    def interrupted_purge():
        result = subprocess.run(['bash', bundle/'deployment/bootstrap/uninstall-relaxkonos.sh',
                                 '--non-interactive', '--expected-installation-id', identity, '--remove-data'],
                                env=dict(os.environ, PATH=str(hook)+':'+os.environ['PATH']),
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=110)
        assert result.returncode == 70, result.returncode
        receipt, = [json.loads(row.removeprefix('uninstall-execution ')) for row in result.stdout.splitlines()
                    if row.startswith('uninstall-execution ')]
        failure, = receipt['failed']
        assert failure['stage'] == 'CleanPlatformData' and failure['errorCode'] == 'uninstall.system_data_failed'
        assert not receipt['succeeded'] and not receipt['recoveryMaterialPreserved']
        return receipt

    receipt = interrupted_purge()
    claim = json.loads((data/'install-state.json').read_bytes())['purgeDatabase']
    assert not wal.exists() and not rollback.exists() and not program.exists()
    assert all(claim['files'][key][1] == value for key, value in initial.items())
    assert all(digest(path) == initial[path.name] for path in (alerts, audit))
    print('PASS approved removal lost only the two nonempty journals and preserved matching database files', receipt['planId'])
    # Reject a replacement of the later member before publishing the earlier one.
    rollback.write_bytes(b'wrong')
    os.chown(rollback, owner.pw_uid, owner.pw_gid)
    assert 'Interrupted database purge.' in install(expect=65)
    assert rollback.read_bytes() == b'wrong' and not wal.exists() and not program.exists()
    rollback.unlink()
    assert install() == identity and not (data/'.purge-sqlite').exists()
    recovered = """
import sqlite3, sys
events, audit = [sqlite3.connect('file:' + path + '?mode=ro', uri=True) for path in sys.argv[1:]]
assert events.execute("select v from recovery_probe").fetchall()==[(42,)]
assert audit.execute("select v,count(*) from recovery_probe group by v").fetchall()==[(7,180)]
for db in (events,audit):
    assert db.execute("pragma quick_check").fetchall()==[("ok",)]
    db.close()
"""
    service_sql(recovered)
    print('PASS replacement journal blocked both writes, reinstall recovered committed WAL row and rolled back all 180 audit rows')
    # Fail the actual directory fsync after removal of the complete server
    # tree. Restrict tracing to the one directory, after the backup is durable.
    script.unlink()
    probe = hook/'python3'
    probe.write_text("""#!/bin/bash
if [[ $# == 3 && $1 == -I && $2 == - && $3 == /var/lib/relaxkonos &&
      ! -e $3/server && -f $3/.purge-sqlite ]]; then
    exec /usr/bin/strace -qq -y -o /opt/flush.trace -P "$3" -e trace=fsync -e inject=fsync:error=EIO:when=1 /usr/bin/python3 "$@"
fi
exec /usr/bin/python3 "$@"
""")
    probe.chmod(0o700)
    receipt = interrupted_purge()
    assert 'EIO' in Path('/opt/flush.trace').read_text()
    assert not directory.exists() and not program.exists()
    record = json.loads((data/'install-state.json').read_bytes())
    assert not record['installed'] and record['installationId'] == identity
    assert {main.name, audit.name, alerts.name} <= record['purgeDatabase']['files'].keys()
    assert (data/'deployment/server.env').is_file()
    snapshot = (data/'.purge-sqlite').stat()
    assert snapshot.st_uid == 0 and snapshot.st_nlink == 1 and snapshot.st_mode & 0o777 == 0o600
    print('PASS LinuxSystem fsync EIO after server directory removal, original identity and private recovery stream retained', receipt['planId'])
    assert install() == identity and not (data/'.purge-sqlite').exists()
    service_sql(recovered)
    print('PASS LinuxSystem second reinstall recovered three database files, verified event and audit rows and service startup')
    # Publish a new nonempty side file after the snapshot has been registered.
    probe.write_text("""#!/bin/bash
if [[ $# == 4 && $1 == -I && $2 == - && $3 == /var/lib/relaxkonos/install-state.json && $4 == stage ]]; then
    exec /usr/bin/python3 -I -c '
import os, pwd, sys
publish = os.replace
def inject(src, dst, **kwargs):
    publish(src, dst, **kwargs)
    if dst == sys.argv[1]:
        user = pwd.getpwnam("relaxkonos-server")
        with open("/var/lib/relaxkonos/server/event-alerts.db-journal", "xb") as stream:
            os.fchown(stream.fileno(), user.pw_uid, user.pw_gid)
            stream.write(b"late journal")
os.replace = inject
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<stage>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
""")
    receipt = interrupted_purge()
    late = directory/'event-alerts.db-journal'
    snapshot = data/'.purge-sqlite'
    registration = data/'install-state.json'
    record = json.loads(registration.read_bytes())
    assert not record['installed'] and record['installationId'] == identity and not program.exists()
    parts = record['purgeDatabase']['files']
    assert late.name not in parts and late.read_bytes() == b'late journal'
    assert all(parts[file.name][1] == digest(file) for file in (main, audit, alerts))
    before = {file: digest(file) for file in (main, audit, alerts, snapshot, registration, late, data/'deployment/server.env')}
    assert 'Interrupted database purge.' in install(expect=65)
    assert not program.exists() and all(digest(file) == value for file, value in before.items())
    print('PASS LinuxSystem late event journal stopped purge and reinstall with original databases and snapshot intact', receipt['planId'])
    late.unlink()
    assert install() == identity and not snapshot.exists()
    service_sql(recovered)
    print('PASS LinuxSystem third reinstall retained identity, committed event and 180 audit rows after resolving conflict')
    # Stop only the staging interpreter on either side of the durable claim.
    # No database directory removal is permitted at either point.
    for point in ("replace", "link"):
        exit_marker = hook/point
        probe.write_text("""#!/bin/bash
if [[ $# == 4 && $1 == -I && $2 == - && $3 == /var/lib/relaxkonos/install-state.json && $4 == stage ]]; then
    exec /usr/bin/python3 -I -c '
import os, sys
from pathlib import Path
point = "%s"
def stop(src, dst, **kwargs):
    assert dst == (sys.argv[1] if point == "replace" else ".purge-sqlite")
    Path("/opt/database-journal-failure", point).touch(exist_ok=False)
    os._exit(92)
setattr(os, point, stop)
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<stage>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
""" % point)
        receipt = interrupted_purge()
        assert exit_marker.is_file() and not os.path.lexists(snapshot) and not program.exists()
        record = json.loads(registration.read_bytes())
        assert not record["installed"] and record["installationId"] == identity
        assert digest(data/'deployment/server.env') == record["retainedIdentitySha256"]
        assert all(file.is_file() for file in (main, audit, alerts))
        if point == "replace":
            assert record["purgeDatabase"] is None
        else:
            parts = record["purgeDatabase"]["files"]
            assert all(parts[file.name][1] == digest(file) for file in (main, audit, alerts))
        assert install() == identity and not snapshot.exists()
        service_sql(recovered)
        print("PASS LinuxSystem stage exit before", point, "left no orphan snapshot, original databases and identity reinstalled", receipt["planId"])
    probe.write_text("""#!/bin/bash
if [[ $# == 4 && $1 == -I && $2 == - && $3 == /var/lib/relaxkonos/install-state.json && $4 == stage ]]; then
    exec /usr/bin/python3 -I /opt/linux_purge_sqlite_probe.py active /var/lib/relaxkonos/server /opt/busy-writer "$@"
fi
exec /usr/bin/python3 "$@"
""")
    receipt = interrupted_purge()
    assert Path('/opt/busy-writer').is_file() and not snapshot.exists() and not program.exists()
    record = json.loads(registration.read_bytes())
    assert record["purgeDatabase"] is None and not record["installed"]
    assert install() == identity
    recovered += """
with sqlite3.connect('file:' + sys.argv[1] + '?mode=ro', uri=True) as db:
    assert db.execute("select * from accepted_writer").fetchall() == [(17,)]
"""
    service_sql(recovered)
    print("PASS LinuxSystem busy event transaction stopped purge, commit survived reinstall", receipt["planId"])
    probe.unlink()
    script.write_text("""#!/bin/bash
if [[ $# == 3 && $1 == -rf && $2 == -- && $3 == /var/lib/relaxkonos/server ]]; then
    /usr/bin/python3 -I /opt/linux_purge_sqlite_probe.py "$3" /opt/blocked-writers
    exit 1
fi
exec /usr/bin/rm "$@"
""")
    script.chmod(0o700)
    receipt = interrupted_purge()
    assert Path('/opt/blocked-writers').is_file() and snapshot.exists() and not program.exists()
    script.unlink()
    main.unlink()
    retained = {file: digest(file) for file in (registration, snapshot, audit, alerts)}
    with subprocess.Popen([sys.executable, '-I', '/opt/linux_purge_sqlite_probe.py', 'reader', alerts],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, cwd='/',
                          user=owner.pw_uid, group=owner.pw_gid, extra_groups=[]) as reader:
        try:
            assert reader.stdout.readline() == 'ready\n'
            assert 'Interrupted database purge.' in install(expect=65)
            assert not main.exists() and not program.exists()
            assert all(digest(file) == value for file, value in retained.items())
        finally:
            reader.communicate('release\n', timeout=10)
        assert reader.returncode == 0
    print("PASS LinuxSystem event reader blocked restore before main publication, registration and originals intact")
    probe.write_text("""#!/bin/bash
if [[ $# == 5 && $1 == -I && $2 == - && $3 == /var/lib/relaxkonos && $4 == /opt/relaxkonos && $5 == rki-* ]]; then
    exec /usr/bin/python3 -I -c '
import os, subprocess, sys
unlink = os.unlink
def intercept(path, **kwargs):
    if path == ".purge-sqlite":
        subprocess.run([sys.executable, "-I", "/opt/linux_purge_sqlite_probe.py",
                        "/var/lib/relaxkonos/server", "/opt/restore-blocked"], check=True, timeout=10)
    unlink(path, **kwargs)
os.unlink = intercept
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<restore>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
""")
    probe.chmod(0o700)
    previous = os.environ['PATH']
    try:
        os.environ['PATH'] = str(hook) + ':' + previous
        assert install() == identity and not snapshot.exists()
    finally:
        os.environ['PATH'] = previous
    assert Path('/opt/restore-blocked').is_file()
    print("PASS LinuxSystem SQLITE_BUSY on restored main and both existing databases at snapshot discard")
    service_sql(recovered)
    print("PASS LinuxSystem SQLITE_BUSY on all three databases at rm, identity and committed rows reinstalled", receipt["planId"])
    remove('--remove-data')
    assert not program.exists() and not data.exists()
    print('PASS LinuxSystem journal recovery and fresh purge')
    raise SystemExit(0)
if Path('/opt/linux_system_frp_live.py').is_file():
    import runpy
    runpy.run_path('/opt/linux_system_frp_live.py')['verify'](program, data, identity, pid, remove, install)
    sys.exit(0)

if Path('/opt/test-component-uninstall').is_file():
    audit = Path('/var/lib/relaxkonos-deployment/component-cleanup.json')
    pending = data/'server/deployment/pending-transaction.json'
    assert not audit.exists() and not pending.exists()
    pending.parent.mkdir(exist_ok=True)
    pending.write_bytes(b'{}')
    original = [pid(role) for role in ('server', 'guardian', 'privileged-helper')]
    assert all(original)
    remove('--remove-components', 'mihomo', expect=66)
    assert pending.read_bytes() == b'{}' and not audit.exists()
    assert [pid(role) for role in ('server', 'guardian', 'privileged-helper')] == original
    pending.unlink()
    print('PASS outstanding maintenance blocked before stopping services')
    operations = set()
    for purge in (False, True):
        remove('--remove-components', 'mihomo,frp', *(['--remove-data'] if purge else []))
        receipt = json.loads(audit.read_bytes())
        assert receipt['Succeeded'] and not program.exists() and data.exists() != purge
        operation = receipt['OperationId']
        assert uuid.UUID(operation).int and operation not in operations
        operations.add(operation)
        execution = receipt['Execution']
        assert execution['planId'] == operation and execution['succeeded']
        assert [(row['Component'], row['Succeeded']) for row in receipt['Components']] == [('frp', True), ('mihomo', True)]
        assert [(row['stage'], row['targetId'], row['status']) for row in execution['completed'][3:]] == [
            (stage, target, 'Completed') for target in ('frp', 'mihomo')
            for stage in ('ProcessExplicitComponents', 'VerifyComponentReceipts')]
        assert not pending.exists()
        if not purge:
            assert audit.read_bytes() == (data/'server/deployment/component-cleanup.json').read_bytes()
            assert install() == identity
            print('PASS retained nested receipts and reinstalled with same identity')
    journal = audit.with_name('uninstall.json')
    assert json.loads(journal.read_bytes())['receipt']['succeeded']
    assert (journal.stat().st_mode & 0o777) == 0o600 and journal.stat().st_uid == 0
    identity = install()
    audit.rename(audit.with_name('first-batch.json'))
    audit.mkdir()
    options = ('--remove-data', '--remove-components', 'mihomo')
    first = remove(*options, expect=70)
    failure, = [json.loads(row.removeprefix('uninstall-execution ')) for row in first.splitlines()
                if row.startswith('uninstall-execution ')]
    assert failure['failed'][0]['stage'] == 'VerifyComponentReceipts'
    assert failure['completed'][3]['stage'] == 'ProcessExplicitComponents'
    assert [r['targetId'] for r in failure['notExecuted']] == ['executor.guardian', 'platform.binaries', 'platform.data']
    assert program.exists() and data.exists() and pid('privileged-helper')
    stored = journal.read_bytes()
    assert json.loads(stored)['receipt'] == failure
    local = data/'server/deployment/component-cleanup.json'
    proof = local.read_bytes()
    assert json.loads(proof)['Succeeded'] and not pending.exists()
    retry = ('--resume-plan', failure['planId'])
    assert {p.name for p in audit.parent.iterdir()} == {'uninstall.json', 'first-batch.json', 'component-cleanup.json'}
    print('PASS failed archive left no temporary receipt')
    audit.rmdir()
    remove('--remove-components', 'mihomo', *retry, expect=66)
    local.write_bytes(proof + b' ')
    remove(*options, *retry, expect=66)
    assert journal.read_bytes() == stored and local.read_bytes() == proof + b' ' and not audit.exists()
    local.write_bytes(proof)
    print('PASS failed archive preserved platform, changed selection and altered local receipt refused')
    remove(*options, *retry)
    final = json.loads(journal.read_bytes())
    assert final['state'] == 'finished' and final['receipt']['succeeded']
    assert final['receipt']['planId'] == failure['planId'] and audit.read_bytes() == proof
    assert not program.exists() and not data.exists()
    print('PASS same plan and original component operation verified in another process without redispatch')
    identity = install()
    hook = Path('/opt/program-refusal')
    hook.mkdir(mode=0o700)
    # Change an empty directory identity after the batch receipt is archived,
    # before the first irreversible program step can receive approval.
    wrapper = hook/'systemctl'
    wrapper.write_text("""#!/bin/bash
set -eu
/usr/bin/systemctl "$@"
if [[ $# == 2 && $1 == stop && $2 == relaxkonos-privileged-helper.service ]]; then
    cd /var/lib/relaxkonos/server
    [[ -d managed-certificates && ! -L managed-certificates && ! -e original-certificates ]]
    mv managed-certificates original-certificates
    mkdir managed-certificates
    chown --reference=original-certificates managed-certificates
    chmod --reference=original-certificates managed-certificates
fi
""")
    wrapper.chmod(0o700)
    result = subprocess.run(['bash', bundle/'deployment/bootstrap/uninstall-relaxkonos.sh',
                             '--non-interactive', '--expected-installation-id', identity, *options],
                            env=dict(os.environ, PATH=str(hook)+':'+os.environ['PATH']),
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=110)
    assert result.returncode == 66, result.returncode
    stopped, = [json.loads(row.removeprefix('uninstall-execution ')) for row in result.stdout.splitlines()
                if row.startswith('uninstall-execution ')]
    refusal, = stopped['failed']
    assert refusal['targetId'] == 'executor.guardian' and refusal['errorCode'] == 'uninstall.system_purge_drift', refusal
    assert len(stopped['completed']) == 5 and stopped['completed'][-1]['stage'] == 'VerifyComponentReceipts'
    assert program.exists() and (guardian/'program').exists() and json.loads(journal.read_bytes())['receipt'] == stopped
    original = data/'server/original-certificates'
    current = data/'server/managed-certificates'
    assert not current.samefile(original) and not any(current.iterdir()) and not any(original.iterdir())
    current.rmdir()
    original.rename(current)
    proof = audit.read_bytes()
    assert proof == local.read_bytes()
    retry = ('--resume-plan', stopped['planId'])
    remove('--remove-data', *retry, expect=66)
    assert json.loads(journal.read_bytes())['receipt'] == stopped
    remove(*options, *retry)
    resumed = json.loads(journal.read_bytes())['receipt']
    assert resumed['planId'] == stopped['planId'] and resumed['succeeded'] and audit.read_bytes() == proof
    assert not program.exists() and not data.exists()
    print('PASS refused first program approval retained Guardian and Core, changed selection denied, same plan resumed with original receipt')
    # Inject one failed filesystem operation after approval, without
    # changing the engine, the host PATH, or any system binary.
    identity = install()
    environment = Path('/etc/relaxkonos/server.env')
    keys = {line for line in environment.read_text().splitlines() if line.startswith(
        ("Jwt__Secret=", "Observability__InstanceId=", "Observability__AuditHmacKey="))}
    assert len(keys) == 3
    scratch = data/'.purge-test'
    scratch.write_bytes(b'fixture')
    hook = Path('/opt/data-failure')
    hook.mkdir(mode=0o700)
    wrapper = hook/'rm'
    wrapper.write_text("""#!/bin/bash
set -eu
if [[ $# == 3 && $1 == -rf && $2 == -- && $3 == /var/lib/relaxkonos/server ]]; then
    [[ ! -e /var/lib/relaxkonos/.purge-test ]]
    sha256sum /var/lib/relaxkonos/server/relaxkonos.db > /opt/data-failure/check
    exit 1
fi
exec /usr/bin/rm "$@"
""")
    wrapper.chmod(0o700)
    result = subprocess.run(['bash', bundle/'deployment/bootstrap/uninstall-relaxkonos.sh',
                             '--non-interactive', '--expected-installation-id', identity, '--remove-data'],
                            env=dict(os.environ, PATH=str(hook)+':'+os.environ['PATH']),
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=110)
    assert result.returncode == 70, result.returncode
    stopped, = [json.loads(row.removeprefix('uninstall-execution ')) for row in result.stdout.splitlines()
                if row.startswith('uninstall-execution ')]
    failure, = stopped['failed']
    assert failure['stage'] == 'CleanPlatformData' and failure['errorCode'] == 'uninstall.system_data_failed'
    assert not stopped['succeeded'] and stopped['recoveryMaterialPreserved'] is False
    assert stopped['completed'][-1]['targetId'] == 'platform.binaries' and not stopped['notExecuted']
    assert not scratch.exists() and not program.exists() and json.loads(journal.read_bytes())['receipt'] == stopped
    assert json.loads((data/'install-state.json').read_bytes())['installed'] is False
    retained = data/'deployment/server.env'
    assert set(retained.read_text().splitlines()) == keys and retained.stat().st_mode & 0o777 == 0o600
    subprocess.run(['sha256sum', '--status', '-c', hook/'check'], check=True)
    print('PASS LinuxSystem injected server directory removal failure after approval, unconfirmed recovery, original database, retained identity and private keys', stopped['planId'])
    snapshot = (data/'install-state.json').read_bytes()
    saved_identity = retained.with_suffix('.original')
    retained.rename(saved_identity)
    try:
        for missing in (True, False):
            if not missing:
                with retained.open('xb') as stream:
                    os.fchmod(stream.fileno(), 0o600)
                    stream.write(saved_identity.read_bytes() + b'\n')
            assert 'Missing or changed retained identity.' in install(expect=65)
            assert not program.exists() and not environment.exists()
            assert (data/'install-state.json').read_bytes() == snapshot
            subprocess.run(['sha256sum', '--status', '-c', hook/'check'], check=True)
    finally:
        saved_identity.replace(retained)
    print('PASS LinuxSystem missing and substituted retained identity refused, program absent and record and database unchanged')
    # Only the test rm wrapper failed. Exercise an incomplete deletion
    # separately, with the real root-owned snapshot and service account.
    import hashlib
    import pwd
    recovery = data/'.purge-sqlite'
    assert recovery.is_file() and not recovery.is_symlink()
    meta = recovery.stat()
    assert meta.st_uid == 0 and meta.st_nlink == 1 and meta.st_mode & 0o777 == 0o600
    owner = pwd.getpwnam('relaxkonos-server')
    claim = json.loads(snapshot)['purgeDatabase']
    assert claim['owner'] == [owner.pw_uid, owner.pw_gid] and owner.pw_uid > 0
    original = recovery.read_bytes()
    directory = data/'server'
    db = directory/'relaxkonos.db'
    members = claim['files']
    assert 'relaxkonos.db' in members
    for leaf, (size, digest) in members.items():
        path = directory/leaf
        assert path.stat().st_size == size and hashlib.sha256(path.read_bytes()).hexdigest() == digest
    print('PASS LinuxSystem private stopped snapshot, matching owner and database digests', sorted(members))

    def refuse():
        assert 'Interrupted database purge.' in install(expect=65)
        assert not program.exists() and not environment.exists()
        assert (data/'install-state.json').read_bytes() == snapshot and not pid('server')
    db.unlink()
    recovery.write_bytes(original[:-1])
    refuse()
    assert not db.exists()
    recovery.write_bytes(original)
    recovery.chmod(0o640)
    refuse()
    recovery.chmod(0o600)
    assert not db.exists()
    os.link(recovery, data/'.test-purge-alias')
    refuse()
    (data/'.test-purge-alias').unlink()
    recovery.rename(data/'.test-purge-held')
    refuse()
    assert not db.exists()
    (data/'.test-purge-held').rename(recovery)
    db.symlink_to(hook/'outside')
    refuse()
    assert db.is_symlink() and not (hook/'outside').exists()
    db.unlink()
    db.write_bytes(b'truncated')
    os.chown(db, owner.pw_uid, owner.pw_gid)
    refuse()
    assert db.read_bytes() == b'truncated'
    db.unlink()
    print('PASS LinuxSystem missing, shortened, public or aliased snapshot and redirected or changed database refused before publication')
    for leaf in members:
        if leaf != 'relaxkonos.db':
            (directory/leaf).unlink()
    assert recovery.read_bytes() == original
    assert install() == identity and keys.issubset(environment.read_text().splitlines())
    assert not recovery.exists() and pid('server')
    for leaf in members:
        if not leaf.endswith('.db'):
            continue
        path = directory/leaf
        info = path.stat()
        assert info.st_uid == owner.pw_uid and info.st_gid == owner.pw_gid and info.st_mode & 0o777 == 0o600
        subprocess.run([sys.executable, '-I', '-c',
            'import sqlite3,sys; con=sqlite3.connect(sys.argv[1], uri=True); '
            'assert con.execute("pragma quick_check").fetchall()==[("ok",)]; con.close()',
            path.as_uri()+'?mode=ro'], user=owner.pw_uid, group=owner.pw_gid, extra_groups=[], check=True, timeout=20)
    print('PASS LinuxSystem missing database set restored for the service account, quick_check and health verified, snapshot removed')
    remove('--remove-data')
    completed = json.loads(journal.read_bytes())['receipt']
    assert completed['planId'] != stopped['planId'] and completed['succeeded'] and not completed['recoveryMaterialPreserved']
    assert not data.exists() and not program.exists()
    print('PASS LinuxSystem same-identity reinstall and fresh confirmed purge', completed['planId'])
    identity = install()
    keys = {line for line in environment.read_text().splitlines() if line.startswith(
        ("Jwt__Secret=", "Observability__InstanceId=", "Observability__AuditHmacKey="))}
    assert len(keys) == 3
    wrapper.write_text("""#!/bin/bash
set -eu
if [[ $# == 3 && $1 == -rf && $2 == -- && $3 == /opt/relaxkonos ]]; then
    [[ ! -e /opt/relaxkonos/current && ! -L /opt/relaxkonos/current ]]
    files=(/opt/relaxkonos/versions/*/server/RelaxKonOS.Server.dll)
    [[ ${#files[@]} == 1 && -f $files && ! -L $files ]]
    /usr/bin/rm -- "$files"
    sha256sum /var/lib/relaxkonos/server/relaxkonos.db > /opt/data-failure/program-check
    exit 1
fi
exec /usr/bin/rm "$@"
""")
    result = subprocess.run(['bash', bundle/'deployment/bootstrap/uninstall-relaxkonos.sh',
                             '--non-interactive', '--expected-installation-id', identity, '--remove-data'],
                            env=dict(os.environ, PATH=str(hook)+':'+os.environ['PATH']),
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=110)
    assert result.returncode == 70, result.returncode
    stopped, = [json.loads(row.removeprefix('uninstall-execution ')) for row in result.stdout.splitlines()
                if row.startswith('uninstall-execution ')]
    failure, = stopped['failed']
    assert failure['stage'] == 'RemovePrograms' and failure['errorCode'] == 'uninstall.system_programs_failed'
    assert not stopped['succeeded'] and stopped['recoveryMaterialPreserved'] is True
    assert [row['stage'] for row in stopped['notExecuted']] == ['CleanPlatformData']
    assert not (program/'current').is_symlink() and program.is_dir() and json.loads(journal.read_bytes())['receipt'] == stopped
    assert json.loads((data/'install-state.json').read_bytes())['installed'] is False
    assert set(retained.read_text().splitlines()) == keys
    subprocess.run(['sha256sum', '--status', '-c', hook/'program-check'], check=True)
    print('PASS LinuxSystem release detached, injected failure after deleting Server assembly, cleanup skipped and database preserved', stopped['planId'])
    assert install() == identity and keys.issubset(environment.read_text().splitlines())
    remove('--remove-data')
    assert not data.exists() and not program.exists()
    print('PASS LinuxSystem same version and identity replaced incomplete release, healthy install and fresh purge')
    print('PASS LinuxSystem staged component uninstall and cleanup')
    raise SystemExit(0)
if Path('/opt/test-guardian-watch').is_file():
    from contextlib import closing
    unit = 'relaxkonos-guardian-watch.service'
    fragment = Path('/etc/systemd/system')/unit
    worker = pid('guardian-watch')
    agent = pid('guardian')
    core = pid('server')
    assert worker > 1 and len({worker, agent, core}) == 3
    proc = Path('/proc')/str(worker)
    assert proc.stat().st_uid == (Path('/proc')/str(core)).stat().st_uid != 0
    assert (proc/'exe').samefile(Path('/proc')/str(core)/'exe')
    assert (proc/'cmdline').read_bytes().split(b'\0')[1:] == [b'guardian-watch-worker', b'']
    assert fragment.is_file() and not fragment.is_symlink()
    assert subprocess.run(['systemctl', 'is-enabled', '--quiet', unit]).returncode == 0
    assert (proc/'ns/net').stat().st_ino != Path('/proc/self/ns/net').stat().st_ino
    keys = {entry.partition(b'=')[0].lower() for entry in (proc/'environ').read_bytes().split(b'\0')}
    assert not keys.intersection({b'jwt__secret', b'kestrel__certificates__default__password', b'observability__audithmackey'})
    dbpath = data/'server/event-alerts.db'
    owner = Path('/run/relaxkonos-guardian-watch/owner')

    def control(*args):
        subprocess.run(['systemctl', *args], check=True, capture_output=True, timeout=45)

    def state():
        if not dbpath.is_file():
            return None
        with closing(sqlite3.connect(dbpath.as_uri() + '?mode=ro', uri=True)) as db:
            seq = db.execute("SELECT sequence FROM event_source_checkpoints WHERE source_name='guardian-heartbeat'").fetchall()
            rows = db.execute("SELECT status,occurrence_count FROM operational_alerts WHERE type='guardian.agent_unavailable'").fetchall()
            count, = db.execute("SELECT COUNT(*) FROM operational_events WHERE source_event_key LIKE 'guardian-heartbeat:%'").fetchone()
            return seq, rows, count

    def expect(expected, online, limit=45):
        deadline = time.monotonic() + limit
        while time.monotonic() < deadline:
            assert pid('guardian-watch') == worker and bool(pid('server')) == online
            if state() == expected:
                return
            time.sleep(.5)
        raise AssertionError(('heartbeat', state(), expected))

    expect(([(0,)], [], 0), True)
    assert owner.is_file()
    with owner.open('rb') as stream:
        try:
            fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
            raise AssertionError('missing singleton lock')
        except BlockingIOError:
            pass
    print('PASS LinuxSystem independent Guardian watch pinned executable, non-root role, singleton and healthy Core baseline')
    # Prevent the real Agent watchdog from starting Core during the offline checks.
    drop = Path('/run/systemd/system/relaxkonos-server.service.d')
    drop.mkdir(parents=True)
    lockout = drop/'test.conf'
    lockout.write_text('[Unit]\nConditionPathExists=/run/rk-offline-fixture-ready\n')
    control('daemon-reload')
    control('stop', 'relaxkonos-server.service')
    assert pid('guardian') == agent
    control('stop', 'relaxkonos-guardian.service')
    # Match the actual watcher and host lock inode, then acquire it before releasing SQLite.
    writer = sqlite3.connect(dbpath.as_uri() + '?mode=rw', uri=True)
    try:
        writer.execute('BEGIN IMMEDIATE')
        with (data/'server/module-management/host.lock').open('r+b') as lease:
            inode = os.fstat(lease.fileno())
            key = f'{os.major(inode.st_dev):02x}:{os.minor(inode.st_dev):02x}:{inode.st_ino}'
            deadline = time.monotonic() + 40
            started = None
            while True:
                now = time.monotonic()
                assert now < deadline, 'no blocked Guardian heartbeat'
                held = any(row.split()[1:6] == ['FLOCK', 'ADVISORY', 'WRITE', str(worker), key]
                           for row in Path('/proc/locks').read_text().splitlines())
                if held:
                    if started is None:
                        started = now
                    assert now - started < 2, 'Guardian held ownership past deadline'
                elif started is not None:
                    if now - started > .65:
                        fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
                        elapsed = time.monotonic() - started
                        assert writer.in_transaction and elapsed < 2 and pid('guardian-watch') == worker
                        assert state() == ([(0,)], [], 0)
                        print(f'PASS Guardian released host lock in {elapsed:.3f}s while event writer remained active, no alert')
                        break
                    started = None
                time.sleep(.025)
    finally:
        writer.rollback()
        writer.close()
    expect(([(1,)], [(0, 1)], 1), False)
    print('PASS stopped Core and Agent, exactly one Guardian incident persisted while both were down')
    control('restart', unit)
    previous, worker = worker, pid('guardian-watch')
    assert previous != worker and worker > 1
    time.sleep(26)
    expect(([(1,)], [(0, 1)], 1), False)
    control('start', 'relaxkonos-guardian.service')
    expect(([(2,)], [(2, 1)], 2), False)
    print('PASS standby restart deduplicated outage, real Agent recovery committed while Core stayed offline')
    lockout.unlink()
    drop.rmdir()
    control('daemon-reload')
    control('start', 'relaxkonos-server.service')
    time.sleep(12)
    expect(([(2,)], [(2, 1)], 2), True)
    print('PASS Core reacquired heartbeat without duplicate alert or recovery')
    agent = pid('guardian')
    assert agent > 1
    remove('--keep-guardian')
    assert marker.is_file() and not program.exists() and pid('guardian') == agent
    assert not fragment.exists() and not owner.parent.exists() and not Path('/proc', str(worker)).exists()
    assert install() == identity and pid('guardian') == agent
    previous, worker = worker, pid('guardian-watch')
    assert previous != worker and worker > 1
    time.sleep(12)
    expect(([(2,)], [(2, 1)], 2), True)
    print('PASS retained Agent PID, removed watch, reattached identical installation and preserved resolved incident')
    # Keep exactly one reader open across the actual uninstall. A connection's
    # context manager ends its transaction but does not close the SQLite handle.
    with closing(sqlite3.connect(dbpath.as_uri() + '?mode=ro', uri=True)) as reader:
        reader.execute('BEGIN')
        query = "SELECT status,occurrence_count FROM operational_alerts WHERE type='guardian.agent_unavailable'"
        assert reader.execute(query).fetchall() == [(2, 1)]
        output = remove('--remove-data', expect=70)
        receipt, = [json.loads(line.removeprefix('uninstall-execution ')) for line in output.splitlines()
                    if line.startswith('uninstall-execution ')]
        failure, = receipt['failed']
        assert failure['stage'] == 'CleanPlatformData' and failure['errorCode'] == 'uninstall.system_data_failed'
        assert 'Database removal refused.' in output and not receipt['succeeded']
        record = json.loads((data/'install-state.json').read_bytes())
        assert record['installationId'] == identity and not record['installed'] and record['purgeDatabase'] is None
        assert not (data/'.purge-sqlite').exists() and not program.exists()
        assert all((data/'server'/name).is_file() for name in ('relaxkonos.db','security-audit.db','event-alerts.db'))
        assert reader.execute(query).fetchall() == [(2, 1)]
    print('PASS open event reader blocked database removal with three originals intact and no published snapshot')
    assert install() == identity
    worker = pid('guardian-watch')
    assert worker > 1
    expect(([(2,)], [(2, 1)], 2), True)
    print('PASS released reader, same installation identity and resolved Guardian incident after reinstall')
    remove('--remove-data')
    assert not fragment.exists() and not owner.parent.exists() and not Path('/proc', str(worker)).exists()
    assert not program.exists() and not data.exists()
    print('PASS LinuxSystem Guardian heartbeat handoff and cleanup')
    raise SystemExit(0)
if Path('/opt/test-docker-watch').is_file():
    unit = 'relaxkonos-docker-watch.service'
    fragment = Path('/etc/systemd/system')/unit
    owner = Path('/run/relaxkonos-docker-watch/owner')

    def require_standby():
        subprocess.run(['systemctl', 'is-enabled', '--quiet', unit], check=True)
        process = pid('docker-watch')
        assert process > 1 and process != pid('server')
        proc = Path('/proc')/str(process)
        assert (proc/'exe').samefile(Path('/proc')/str(pid('server'))/'exe')
        assert (proc/'cmdline').read_bytes().split(b'\0')[1:] == [b'docker-watch-worker', b'']
        assert fragment.is_file() and not fragment.is_symlink()
        for _ in range(50):
            if owner.exists():
                break
            time.sleep(.2)
        assert owner.stat().st_uid == proc.stat().st_uid == 991
        assert (proc/'ns/net').stat().st_ino != Path('/proc/self/ns/net').stat().st_ino
        return process

    def preview(watch, proxy=True):
        version = json.loads((data/'install-state.json').read_bytes())['version']
        request = dict(mode='LinuxSystem', id=identity, version=version)
        snapshot = subprocess.check_output(['python3', '-I', '-B', '-S', '/opt/LinuxUninstallFacts.py'],
                                           input=json.dumps(request).encode(), timeout=20)
        response = json.loads(snapshot)
        assert response['id'] == identity and response['version'] == version
        rows = response['integrations']
        assert len(rows) == len({r['kind'] for r in rows}) == 10
        for kind, active in [('DockerWatch', watch), ('GuardianWatch', True), ('TunnelWatch', True), ('ProxyExpiry', proxy)]:
            row, = [r for r in rows if r['kind'] == kind]
            known = True if active is not None else None
            assert row == dict(kind=kind, installed=known, associated=known, running=active), (kind, active, row)
        assert b'tunnel-watch-worker' not in snapshot and b'guardian-watch-worker' not in snapshot and b'docker-watch-worker' not in snapshot and b'proxy-expiry-worker' not in snapshot
        if Path('/opt/test-preview-stream').is_file():
            private = Path('/opt/preview-samples')
            if not private.exists():
                with private.open('xb') as channel:
                    os.fchmod(channel.fileno(), 0o600)
                    channel.write(f'{identity} {version}\n'.encode())
            with private.open('ab') as channel:
                channel.write(snapshot.rstrip() + b'\n')
        print('PASS LinuxSystem preview DockerWatch', watch, 'GuardianWatch', True, 'TunnelWatch', True, 'ProxyExpiry', proxy)

    for purge in (False, True):
        standby = require_standby()
        preview(True)
        if not purge:
            core = pid('server')
            if Path('/opt/linux_worker_preview_ssh.py').is_file():
                import runpy
                version = json.loads((data/'install-state.json').read_bytes())['version']
                runpy.run_path('/opt/linux_worker_preview_ssh.py')['serve'](identity, version)
                assert (core, standby) == (pid('server'), pid('docker-watch'))
            services = ['server', 'guardian', 'privileged-helper', 'docker-watch', 'guardian-watch', 'tunnel-watch', 'proxy-expiry']
            before = [pid(name) for name in services]
            assert min(before) > 1
            state = (data/'install-state.json').read_bytes()
            expiry = fragment.with_name('relaxkonos-proxy-expiry.service')
            for target, old, new, options in [
                    (fragment, b'# RelaxKonOS offline Docker watch', b'# foreign', ()),
                    (fragment.with_name('relaxkonos-guardian-watch.service'), b'guardian-watch-worker',
                     b'docker-watch-worker', ('--keep-guardian',)),
                    (fragment.with_name('relaxkonos-tunnel-watch.service'), b'tunnel-watch-worker',
                     b'guardian-watch-worker', ()),
                    (expiry, b'User=relaxkonos-server', b'User=root', ('--remove-data',))]:
                original = target.read_bytes()
                assert original.count(old) == 1
                modified = original.replace(old, new)
                try:
                    target.write_bytes(modified)
                    subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=40)
                    result = remove(*options, expect=65)
                    assert 'Installation identity or ownership could not be verified.' in result
                    assert target.read_bytes() == modified
                    assert before == [pid(name) for name in services]
                    assert not marker.exists() and (data/'install-state.json').read_bytes() == state
                finally:
                    target.write_bytes(original)
                    subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=40)
                print('PASS rejected modified', target.name, 'before any stop, detach or data change', before)
            directory = Path('/run/systemd/system')/(unit + '.d')
            directory.mkdir()
            drop = directory/'preview.conf'
            drop.write_text('[Service]\nEnvironment=RK_PREVIEW_TEST=1\n')
            subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=40)
            preview(None)
            drop.unlink()
            directory.rmdir()
            subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=40)
            assert pid('docker-watch') == standby
            subprocess.run(['systemctl', 'stop', unit], check=True, timeout=40)
            preview(False)
            subprocess.run(['systemctl', 'start', unit], check=True, timeout=40)
            standby = require_standby()
            assert pid('server') == core
            preview(True)
        helper = pid('privileged-helper')
        assert helper > 1
        subprocess.run(['systemctl', 'stop', 'relaxkonos-server'], check=True, timeout=40)
        assert not pid('server') and standby == pid('docker-watch') and helper == pid('privileged-helper')
        subprocess.run(['systemctl', 'start', 'relaxkonos-server'], check=True, timeout=40)
        for _ in range(80):
            if subprocess.run(['curl', '-fsS', '--max-time', '2', '-o', '/dev/null',
                               'http://127.0.0.1:5000/healthz'], stderr=subprocess.DEVNULL).returncode == 0:
                break
            time.sleep(.25)
        else:
            raise AssertionError('Core did not resume serving requests')
        assert standby == require_standby()
        print('PASS non-root private Docker watch and Helper survived Core stop and start', standby, helper)
        if purge:
            remove('--remove-data')
        else:
            remove()
        assert not fragment.exists() and not owner.parent.exists() and not Path(f'/proc/{standby}').exists()
        assert not program.exists() and data.exists() != purge
        if not purge:
            assert install() == identity
            print('PASS platform retention and reinstall preserved installation ID')
    print('PASS LinuxSystem Docker standby registration and removal')
    raise SystemExit(0)

if Path('/opt/test-tailscale-disable').is_file():
    import hashlib
    import http.client
    unit = 'relaxkonos-server.service'
    agent = pid('guardian')
    helper = pid('privileged-helper')
    assert agent and helper
    drop = Path('/run/systemd/system/relaxkonos-server.service.d')
    drop.mkdir(parents=True)
    config = drop/'test.conf'
    output = Path('/opt/tailscale-server.log')

    def control(*args):
        subprocess.run(['systemctl', *args], check=True, timeout=40, capture_output=True)

    def start(enabled, rejection=None):
        control('stop', unit)
        output.write_bytes(b'')
        config.write_text('[Service]\nRestart=no\nLimitCORE=0\nStandardError=append:/opt/tailscale-server.log\n'
                          f'Environment=Modules__Tailscale__Enabled={str(enabled).lower()}\n')
        control('daemon-reload')
        control('reset-failed', unit)
        control('start', unit)
        for _ in range(100):
            if rejection:
                if not pid('server') and rejection in output.read_bytes():
                    assert b'relaxkonos.tailscale is disabled' in output.read_bytes()
                    break
            else:
                client = http.client.HTTPConnection('127.0.0.1', 5000, timeout=2)
                try:
                    client.request('GET', '/api/v1.0/tailscale/status')
                    status = client.getresponse().status
                    assert status == (401 if enabled else 404), (enabled, status)
                    break
                except OSError:
                    pass
                finally:
                    client.close()
            time.sleep(.25)
        else:
            raise AssertionError(('unexpected disabled startup result', enabled, bool(rejection), pid('server')))
        assert agent == pid('guardian') and helper == pid('privileged-helper')

    import secrets
    assert os.getuid() == 0 and home.stat().st_uid == 1100 and 'rktest:!:' in Path('/etc/shadow').read_text()
    # HostNetworkChange checks sudo permission for the exact running Helper.
    executable = Path(f'/proc/{helper}/exe').resolve(strict=True)
    assert executable.samefile('/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper')
    with Path('/etc/sudoers').open('x') as policy:
        os.fchmod(policy.fileno(), 0o440)
        policy.write(f'rktest ALL=(root) {executable}\n@includedir /etc/sudoers.d\n')
    password = secrets.token_hex(32)
    subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)
    for enabled in (False, True):
        start(enabled)
        version = Path(f'/proc/{pid("server")}/exe').resolve(strict=True).parent.parent.name
        option = '--tailscale-reviewed' if enabled else '--tailscale-disabled'
        subprocess.run(['python3', '-IBu', '/opt/recovery-roles.py', version, 'rktest', option],
                       input=password + '\n' if enabled else '', text=True, check=True, timeout=90)
        assert not any((data/'server'/folder).exists() for folder in ('tailscale-operations', 'tailscale-login'))
    start(False)
    owner = (data/'server/relaxkonos.db').stat()
    assert owner.st_uid != 0
    for folder, table, kind in (('tailscale-operations', 'operations', 'control'),
                                ('tailscale-login', 'login_operations', 'login')):
        directory = data/'server'/folder
        directory.mkdir(mode=0o700)
        os.chown(directory, owner.st_uid, owner.st_gid)
        path = directory/'operations.db'
        reason = f'Tailscale {kind} receipts require verification.'.encode()
        start(False, reason)
        assert not path.exists()
        db = sqlite3.connect(path)
        try:
            db.execute(f'CREATE TABLE {table}(id TEXT PRIMARY KEY, document BLOB NOT NULL, '
                       'pending INTEGER NOT NULL CHECK(pending IN (0,1)))')
            db.execute(f'INSERT INTO {table} VALUES (?,randomblob(120),1)', (str(uuid.uuid4()),))
            db.commit()
            path.chmod(0o600)
            os.chown(path, owner.st_uid, owner.st_gid)
            before = hashlib.sha256(path.read_bytes()).digest()
            start(False, reason)
            start(True)
            assert hashlib.sha256(path.read_bytes()).digest() == before
            assert db.execute(f'UPDATE {table} SET pending=0 WHERE pending=1').rowcount == 1
            db.commit()
        finally:
            db.close()
        start(False)
        print('PASS LinuxSystem', kind, 'missing and pending ledger refused disabled startup, enabled HTTP 401 with unchanged ledger, settled disabled HTTP 404')
    config.unlink()
    drop.rmdir()
    control('daemon-reload')
    assert agent == pid('guardian') and helper == pid('privileged-helper')
    print('PASS Guardian and Helper retained original PIDs across Core restarts')
    remove('--remove-data')
    assert not data.exists() and not program.exists()
    print('PASS LinuxSystem Tailscale disabled startup checks and final purge')
    raise SystemExit(0)
if Path('/opt/task-fixtures').is_dir():
    import runpy
    core, agent = pid('server'), pid('guardian')

    def refuse_system():
        result = remove('--remove-data', '--keep-guardian', expect=66)
        assert 'purge-blocked unresolved=tasks.runs. Data was preserved.' in result.splitlines()
        assert pid('server') == core and pid('guardian') == agent and not marker.exists()

    runpy.run_path('/opt/linux_task_purge.py')['verify'](
        Path('/opt/task-fixtures'), data/'server', program/'current/server/RelaxKonOS.Server', refuse_system)
    remove('--remove-data')
    assert not program.exists() and not data.exists()
    print('PASS LinuxSystem cancelled run allowed final purge')
    raise SystemExit(0)
if Path('/opt/recovery-roles.py').is_file():
    import secrets
    assert os.getuid() == 0 and home.stat().st_uid == 1100
    assert Path('/etc/passwd').read_text().count('rktest:x:1100:1100:') == 1
    assert 'rktest:!:' in Path('/etc/shadow').read_text()
    mobile = Path('/opt/linux_guardian_mobile.py').is_file()
    password = secrets.token_hex(32) if mobile else secrets.token_urlsafe(32)
    subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)
    version = Path(f'/proc/{pid("server")}/exe').resolve(strict=True).parent.parent.name
    if mobile:
        key = Path('/opt/mobile.key')
        with key.open('xb') as file:
            os.fchmod(file.fileno(), 0o600)
            file.write(secrets.token_bytes(32))
        os.chown(key, 991, 991)
        binding = 'BusinessRecovery__Subjects__Linux__1100__'
        settings = {'BusinessRecovery__HostId': uuid.uuid4(), binding+'SubjectId': uuid.uuid4(),
                    binding+'Username': 'rktest', binding+'KeyFile': key}

        def start_for_recovery(restart_agent=False):
            if restart_agent:
                subprocess.run(['systemctl', 'restart', 'relaxkonos-guardian'], check=True, timeout=45)
            subprocess.run(['systemctl', 'restart', 'relaxkonos-server'], check=True, timeout=45)
            import http.client
            tls = None
            if tablet_guardian:
                import ssl
                tls = ssl.create_default_context(cadata=tablet_bootstrap())
            for _ in range(200):
                health = (http.client.HTTPSConnection('127.0.0.1', 5000, timeout=2, context=tls) if tls
                          else http.client.HTTPConnection('127.0.0.1', 5000, timeout=2))
                try:
                    health.request('GET', '/healthz')
                    if health.getresponse().status == 200:
                        break
                except OSError:
                    pass
                finally:
                    health.close()
                time.sleep(.15)
            else:
                raise AssertionError('Core recovery settings startup failed')

        def verify_mobile(action):
            subprocess.run(['python3', '-IBu', '/opt/recovery-roles.py', version, 'rktest', action],
                           input=password + '\n', text=True, check=True, timeout=175)

        def controller_snapshot():
            # A recovered, boot-disabled definition must not even reserve a run.
            with sqlite3.connect((guardian/'workload-runs.db').as_uri()+'?mode=ro', uri=True) as db:
                assert db.execute('SELECT count(*) FROM runs').fetchone() == (0,)
                row, = db.execute('SELECT task,executor,previous,generation FROM supervisor').fetchall()
                return row

        for fresh in (False, True):
            if fresh:
                previous = identity
                identity = install(tls=tablet_guardian)
                assert identity != previous
                print('PASS clean installation with new platform identity')
            directory = Path('/etc/systemd/system/relaxkonos-server.service.d')
            directory.mkdir(exist_ok=True)
            override = directory/'mobile-recovery.conf'
            with override.open('x') as file:
                file.write('[Service]\n' + ''.join(f'Environment={k}={v}\n' for k, v in settings.items()))
            subprocess.run(['systemctl', 'daemon-reload'], check=True)
            start_for_recovery()
            verify_mobile('--guardian-reinstall' if fresh else '--guardian-mobile')
            if fresh:
                before = (pid('server'), pid('guardian'))
                task, executor, _, generation = controller_snapshot()
                start_for_recovery(restart_agent=True)
                assert pid('server') != before[0] and pid('guardian') != before[1]
                next_task, successor, previous, revision = controller_snapshot()
                assert next_task == task and previous == executor and successor != executor and revision == generation + 1
                print('PASS Guardian takeover retained task, replaced executor and advanced one generation, zero reservations')
                verify_mobile('--guardian-restart')
            override.unlink()
            subprocess.run(['systemctl', 'daemon-reload'], check=True)
            remove('--remove-data')
            assert not data.exists() and not program.exists() and key.is_file()
        del password
        for path in [key, Path('/opt/mobile.backup'), Path('/opt/mobile.digest')]:
            path.unlink()
        print('PASS isolated Guardian mobile recovery')
        raise SystemExit(0)
    transferring = receiving or Path('/opt/input.bin').is_file()
    if transferring:
        helper = Path(f'/proc/{pid("privileged-helper")}/exe').resolve(strict=True)
        assert helper.samefile('/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper')
        Path('/etc/sudoers').write_text(f'root ALL=(ALL) ALL\nrktest ALL=(root) {helper}\n@includedir /etc/sudoers.d\n')
        Path('/etc/sudoers').chmod(0o440)
    action = '--certificate-transfer' if transferring else '--recovery-roles'
    if receiving:
        action = '--certificate-import'
    subprocess.run(['python3', '-IBu', '/opt/recovery-roles.py', version, 'rktest', action,
                    *(['--bookmark-removal'] if action == '--recovery-roles' else [])],
                   input=password + '\n', text=True, check=True, timeout=325 if receiving else 100)
    del password
    if transferring:
        cid = str(uuid.UUID(json.loads(Path('/opt/pins.json').read_bytes())[2]))
        index = data/'server/managed-certificates'/cid/'current.json'
        before = index.read_bytes()
        original_pid = pid('server')
        remove('--remove-data', expect=66)
        assert original_pid and pid('server') == original_pid and index.read_bytes() == before
        remove()
        assert index.read_bytes() == before and not program.exists()
        print('PASS isolated certificate import' if receiving else 'PASS isolated certificate export')
    else:
        remove('--remove-data')
        assert not data.exists() and not program.exists()
        print('PASS isolated recovery roles')
    raise SystemExit(0)
if Path('/opt/linux_system_samba_live.py').is_file():
    exec(compile(Path('/opt/linux_system_samba_live.py').read_bytes(), 'linux_system_samba_live.py', 'exec'))
    raise SystemExit(0)
def verify_custom_deployment_root():
    import http.client
    # Limit this override to the private boot. Restore the default and restart
    # before probing so the uninstall process cannot depend on Core's environment.
    directory = Path('/run/systemd/system/relaxkonos-server.service.d')
    directory.mkdir(parents=True, exist_ok=True)
    override = directory/'deployment-root.conf'
    service = 'relaxkonos-server.service'
    startup = data/'server/module-management/package-startup.json'
    previous_guardian = pid('guardian')

    def restart():
        old = pid('server')
        subprocess.run(['systemctl', 'daemon-reload'], check=True)
        subprocess.run(['systemctl', 'restart', service], check=True, timeout=45)
        running = pid('server')
        assert running and running != old
        for _ in range(200):
            health = http.client.HTTPConnection('127.0.0.1', 5000, timeout=2)
            try:
                health.request('GET', '/healthz')
                if health.getresponse().status == 200 and not startup.exists():
                    assert running == pid('server') and previous_guardian == pid('guardian')
                    return
            except OSError:
                pass
            finally:
                health.close()
            time.sleep(.15)
        raise AssertionError('Deployment storage restart timeout')

    git_fixture = Path('/opt/test-storage-only').is_file()
    if git_fixture:
        import secrets
        password = secrets.token_hex(32)
        subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)

        def git_action(action):
            version = Path(f'/proc/{pid("server")}/exe').resolve(strict=True).parent.parent.name
            subprocess.run([sys.executable, '/opt/git-storage.py', version, 'rktest', action],
                           input=password + '\n', text=True, check=True, timeout=65)

    settings = directory/'deployment-root.env'
    with settings.open('x') as stream:
        stream.write('ApplicationDeployments__RootDirectory=data/custom/history\n'
                     'BackupRecovery__RootDirectory=data/custom/backups\n'
                     'GitBuilds__RootDirectory=data/custom/git\n'
                     f'NginxManaged__InstallationRoot={data}/server/custom/nginx\n'
                     f'DockerCompose__DataDirectory={data}/server/custom/stacks\n')
    with override.open('x') as stream:
        stream.write(f'[Service]\nEnvironmentFile={settings}\n')
    try:
        restart()
        db = sqlite3.connect('file:/var/lib/relaxkonos/server/relaxkonos.db?mode=ro', uri=True)
        try:
            assert db.execute('SELECT relative_path FROM application_deployment_roots ORDER BY relative_path').fetchall() == [
                ('server/custom/backups',), ('server/custom/history',)]
            assert db.execute('SELECT relative_path FROM nginx_storage_roots').fetchall() == [('server/custom/nginx',)]
            assert db.execute('SELECT relative_path FROM git_build_roots').fetchall() == [('server/custom/git',)]
            if git_fixture:
                git_action('--git-store')
                ledger = data/'server/custom/git/builds.json'
                original = ledger.read_bytes()
            assert db.execute('SELECT relative_path FROM docker_compose_roots').fetchall() == [('server/custom/stacks',)]
        finally:
            db.close()
    finally:
        override.unlink()
        settings.unlink()
        restart()
    if git_fixture:
        git_action('--git-reset')
        running = pid('server')
        denial = remove('--remove-data', '--keep-guardian', expect=66)
        assert 'purge-blocked retained=git.credentials. Data was preserved.' in denial.splitlines()
        assert pid('server') == running and pid('guardian') == previous_guardian and not marker.exists()
        assert ledger.read_bytes() == original
        print('PASS LinuxSystem authenticated Git build credential stored protected, absent from reset profile and preserved before shutdown')
        # Core is using the default store. Seed one terminal entry in the inactive
        # custom ledger. The separate private BuildKit test uses a real build.
        import hashlib
        fixture = json.loads(original)
        assert fixture['builds'] == []
        owner = fixture['credentials'][0]['owner']
        key = hashlib.sha256((owner + '\nremoved-build-test').encode()).hexdigest()
        operation = dict(id=str(uuid.uuid4()), repositoryUrl='https://github.com/example/project.git',
                         reference='refs/heads/main', commitSha='a'*40, contextDirectory='.', dockerfile='Dockerfile',
                         state='cancelled', problemCode='git-build.cancelled', imageReference=None, imageId=None,
                         createdAt='2026-01-01T00:00:00Z', finishedAt='2026-01-01T00:01:00Z', logs=['fixture-output'])
        fixture['builds'].append(dict(owner=owner, keyHash=key, requestHash='a'*64, operation=operation, dispatchStarted=True))
        ledger.write_text(json.dumps(fixture))
        if Path('/opt/test-git-uninstall').is_file():
            def activate_git():
                with override.open('x') as stream:
                    stream.write('[Service]\nEnvironment=GitBuilds__RootDirectory=data/custom/git\n')
                try:
                    restart()
                finally:
                    override.unlink()
                    subprocess.run(['systemctl', 'daemon-reload'], check=True)

            activate_git()
            checkpoint = Path('/run/private-git-review.json')
            git_action('--git-authorize')
            approvals = json.loads(checkpoint.read_bytes())
            checkpoint.unlink()
            grants = approvals['grants']
            csv = ','.join(g['authorizationId'] for g in grants)
            saved = ledger.read_bytes()
            running = pid('server')
            remove('--git-authorizations', approvals['cancelled'], expect=66)
            remove('--git-authorizations', csv, '--remove-data', expect=64)
            remove('--git-authorizations', csv + ',' + csv, expect=64)
            assert pid('server') == running and pid('guardian') == previous_guardian and ledger.read_bytes() == saved
            print('PASS LinuxSystem Git wrong purpose, query, wrong target, replay, revoked, duplicate and purge mix denied')
            remove('--git-authorizations', csv)
            assert not program.exists() and data.is_dir()
            removed = ledger.read_bytes()
            result = json.loads(removed)
            assert not result['credentials'] and not result['builds']
            assert b'fixture-output' not in removed and b'github.com' not in removed
            credential, = result['credentialRemovals']
            history, = result['historyRemovals']
            assert credential['owner'] == history['owner'] == owner and credential['workspace'] == history['workspace']
            assert credential['credentialId'] == fixture['credentials'][0]['id'] and credential['planId'] == grants[0]['planId']
            assert history['operationId'] == operation['id'] and history['keyHash'] == key and history['planId'] == grants[1]['planId']
            print('PASS LinuxSystem Git two stage 6 receipts match grants and retained custom ledger, old key retired')
            assert install() == identity and ledger.read_bytes() == removed
            previous_guardian = pid('guardian')
            running = pid('server')
            remove('--git-authorizations', csv, expect=66)
            assert pid('server') == running
            activate_git()
            for kind, action, field, row in [('credentials', '--git-receipt', 'credentialId', credential),
                                             ('history', '--git-history-receipt', 'operationId', history)]:
                with checkpoint.open('x') as stream:
                    os.fchmod(stream.fileno(), 0o600)
                    json.dump({'planId': row['planId'], 'dataId': 'git.' + kind, field: row[field]}, stream)
                git_action(action)
            assert ledger.read_bytes() == removed
            print('PASS LinuxSystem Git retained reinstall refused grants, returned both receipts and refused old build key')
            restart()
        elif Path('/opt/nginx-clients').is_dir():
            import runpy
            with override.open('x') as stream:
                stream.write('[Service]\nEnvironment=GitBuilds__RootDirectory=data/custom/git\n')
            try:
                restart()
                checkpoint = Path('/run/private-git-review.json')

                def verify(stage):
                    assert stage == 'desktop'
                    db = sqlite3.connect('file:/var/lib/relaxkonos/server/relaxkonos.db?mode=ro', uri=True)
                    try:
                        rows = db.execute("SELECT resource, state, length(document) FROM business_uninstall_grants").fetchall()
                        assert sorted(rows) == [
                            ('git.credentials.' + fixture['credentials'][0]['id'].replace('-', ''), 2, 0),
                            ('git.history.' + operation['id'].replace('-', ''), 2, 0)]
                    finally:
                        db.close()
                    print('PASS Desktop Git handoff selected both records and closed with both grants revoked and documents cleared')
                    result = json.loads(ledger.read_bytes())
                    assert not result['credentials'] and not result['builds']
                    credential, = result['credentialRemovals']
                    history, = result['historyRemovals']
                    assert credential['owner'] == history['owner'] == owner and credential['workspace'] == history['workspace']
                    assert credential['credentialId'] == fixture['credentials'][0]['id']
                    assert history['operationId'] == operation['id'] and history['keyHash'] == key
                    assert credential['planId'] != history['planId']

                runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](
                    password, verify, core_port=5000, by_stage=True, desktop_only=True)
                saved = ledger.read_bytes()
                result = json.loads(saved)
                restart()
                for kind, action, field in [('credentials', '--git-receipt', 'credentialId'),
                                            ('history', '--git-history-receipt', 'operationId')]:
                    row = result['credentialRemovals' if kind == 'credentials' else 'historyRemovals'][0]
                    checkpoint.write_text(json.dumps({'planId': row['planId'], 'dataId': 'git.' + kind, field: row[field]}))
                    git_action(action)
                assert ledger.read_bytes() == saved
                print('PASS LinuxSystem desktop Git credential and history receipts matched disk, reopened after restart, old key refused')
            finally:
                override.unlink()
                restart()
        else:
            with override.open('x') as stream:
                stream.write('[Service]\nEnvironment=GitBuilds__RootDirectory=data/custom/git\n')
            try:
                restart()
                git_action('--git-remove')
                saved = ledger.read_bytes()
                assert json.loads(saved)['credentials'] == [] and len(json.loads(saved)['credentialRemovals']) == 1
                restart()
                git_action('--git-receipt')
                assert ledger.read_bytes() == saved
            finally:
                override.unlink()
                restart()
            running = pid('server')
            denial = remove('--remove-data', '--keep-guardian', expect=66)
            assert 'purge-blocked retained=git.history. Data was preserved.' in denial.splitlines()
            assert pid('server') == running and pid('guardian') == previous_guardian and ledger.read_bytes() == saved
            with override.open('x') as stream:
                stream.write('[Service]\nEnvironment=GitBuilds__RootDirectory=data/custom/git\n')
            try:
                restart()
                git_action('--git-history')
                removed = ledger.read_bytes()
                state = json.loads(removed)
                assert not state['builds'] and not state['credentials'] and len(state['credentialRemovals']) == 1
                assert len(state['historyRemovals']) == 1 and state['historyRemovals'][0]['keyHash'] == key
                assert b'fixture-output' not in removed and b'github.com' not in removed
                restart()
                git_action('--git-history-receipt')
                assert ledger.read_bytes() == removed
                print('PASS LinuxSystem seeded Git history blocked purge, scoped removal, receipt after restart and retired key refused')
            finally:
                override.unlink()
                restart()
            print('PASS LinuxSystem old Git review refused, new removal and original receipt after Core restart')
    root = data/'server/custom/history'
    root.mkdir(parents=True, exist_ok=True)
    catalog = root/'catalog.json'
    with catalog.open('xb') as stream:
        stream.write(b'fixture')
    running = pid('server')
    remove('--remove-data', '--keep-guardian', expect=66)
    assert pid('server') == running and pid('guardian') == previous_guardian and not marker.exists()
    assert catalog.read_bytes() == b'fixture'
    catalog.unlink()
    root.rmdir()
    print('PASS Core registered custom deployment root, retained after config reset, rejected purge before stop')
    for backup in (data/'server/custom/backups', data/'server/backup-recovery'):
        objects = backup/'objects'
        objects.mkdir(parents=True)
        fixture = objects/'private.rkbr'
        with fixture.open('xb') as stream:
            stream.write(b'fixture')
        denial = remove('--remove-data', '--keep-guardian', expect=66)
        assert 'purge-blocked retained=application-deployments.state. Data was preserved.' in denial.splitlines()
        assert pid('server') == running and pid('guardian') == previous_guardian and not marker.exists()
        assert fixture.read_bytes() == b'fixture'
        fixture.unlink()
        objects.rmdir()
        backup.rmdir()
    nginx = data/'server/custom/nginx'
    nginx.mkdir(parents=True, exist_ok=True)
    site = nginx/'site.conf'
    with site.open('xb') as stream:
        stream.write(b'private site')
    denial = remove('--remove-data', '--keep-guardian', expect=66)
    assert 'purge-blocked retained=webserver.nginx. Data was preserved.' in denial.splitlines()
    assert pid('server') == running and pid('guardian') == previous_guardian and not marker.exists()
    assert site.read_bytes() == b'private site'
    site.unlink()
    nginx.rmdir()
    print('PASS LinuxSystem registered Nginx site survived reset and blocked purge with Core and Guardian unchanged')
    stacks = data/'server/custom/stacks'
    managed = stacks/'managed'
    managed.mkdir(parents=True, exist_ok=True)
    project = managed/'fixture.yml'
    with project.open('xb') as stream:
        stream.write(b'services: {}\n')
    denial = remove('--remove-data', '--keep-guardian', expect=66)
    assert 'purge-blocked retained=docker.custom-compose.sources. Data was preserved.' in denial.splitlines()
    assert pid('server') == running and pid('guardian') == previous_guardian and not marker.exists()
    assert project.read_bytes() == b'services: {}\n'
    project.unlink()
    managed.rmdir()
    if (stacks/'preview').exists():
        (stacks/'preview').rmdir()
    stacks.rmdir()
    print('PASS LinuxSystem previous Compose source after reset blocked purge before Core and Guardian shutdown')
    if not git_fixture:
        root.parent.rmdir()
    print('PASS default and previous backup roots independently blocked purge before Core and Guardian shutdown')


verify_custom_deployment_root()
if Path('/opt/test-storage-only').is_file():
    remove('--remove-data')
    assert not data.exists() and not program.exists() and not pid('server') and not pid('guardian')
    print('PASS LinuxSystem registered storage and final purge')
    sys.exit(0)
agent = pid('guardian')
core = pid('server')
with open('/run/relaxkonos-bootstrap.lock', 'a') as lock:
    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    install(expect=66)
    remove('--remove-data', expect=66)
    assert pid('server') == core and pid('guardian') == agent and not marker.exists()
print('PASS competing install and purge rejected under system deployment lock')
secret = dict(line.split('=', 1) for line in Path('/etc/relaxkonos/guardian.env').read_text().splitlines())[
    'RELAXKONOS_GUARDIAN_SHARED_SECRET']
print('PASS release installation and independent systemd Agent')
health_cli = program/'current/server/RelaxKonOS.Server'
env_file = Path('/etc/relaxkonos/server.env')
# Only the private boot may exercise the privileged maintenance CLI.
receipt_path = data/'server/deployment/component-cleanup.json'
outside = Path('/run/unselected-cleanup')
assert not receipt_path.exists() and not outside.exists()
env = dict(PATH='/usr/bin:/bin', DOTNET_ENVIRONMENT='Production', maintenanceComponents='frp',
           maintenanceDataRoot=str(outside), maintenance='remove-managed-components')
base = [health_cli, '--contentRoot', health_cli.parent]
selection = ['--maintenance=remove-managed-components', '--maintenanceDataRoot', data]
for args in ([], ['--maintenance=check-component-state'], selection, [*selection, '--maintenanceComponents', ''],
             [*selection, '--maintenanceComponents', 'frp,'],
             [*selection, '--maintenanceComponents', 'frp', '--maintenanceComponents', 'nginx']):
    result = subprocess.run([*base, *args], env=env, timeout=15, capture_output=True)
    assert result.returncode == 64 and not receipt_path.exists() and not outside.exists(), result.returncode
    assert pid('server') == core and pid('guardian') == agent
print('PASS ambient, omitted, empty, malformed and repeated cleanup selections rejected before host startup')
# An orphan dedicated include cannot establish that its definitions are ours.
reserved = Path('/etc/samba/relaxkonos.conf')
reserved.parent.mkdir(exist_ok=True)
with reserved.open('x') as stream:
    stream.write('[Orphan]\npath = /srv/private\n')
for flags in [('--remove-components', 'smb'), ('--remove-data', '--remove-components', 'frp,smb')]:
    remove(*flags, expect=66)
    assert pid('server') == core and pid('guardian') == agent
    assert not marker.exists() and not receipt_path.exists()
    assert subprocess.run(['systemctl', 'is-active', '--quiet', 'relaxkonos-subscription-refresh.timer']).returncode == 0
reserved.unlink()
print('PASS unverifiable SMB retain and purge rejected before stop, detach or cleanup')
certificates = data/'server/managed-certificates'
assert certificates.is_dir() and not any(certificates.iterdir())
account = certificates/'acme'
account.mkdir()
try:
    remove('--remove-data', '--keep-guardian', expect=66)
    assert pid('server') == core and pid('guardian') == agent and account.is_dir() and not marker.exists()
finally:
    account.rmdir()
certificates.rmdir()
certificates.symlink_to('/run/not-a-certificate-directory')
try:
    remove('--remove-data', expect=66)
    assert pid('server') == core and pid('guardian') == agent and certificates.is_symlink()
finally:
    certificates.unlink()
    certificates.mkdir(mode=0o700)
    os.chown(certificates, (data/'server').stat().st_uid, (data/'server').stat().st_gid)
print('PASS managed ACME directory and dangling certificate root both refused before stop')
for base_path in (data, data/'server'):
    for key in ('postgresql-control', 'mysql-control'):
        control = base_path/key
        create = not control.exists()
        control.mkdir(mode=0o700, exist_ok=True)
        proof = control/('instance-' + uuid.uuid4().hex + '.json')
        with proof.open('xb') as test:
            test.write(b'retained')
        try:
            remove('--remove-data', '--keep-guardian', expect=66)
            assert proof.read_bytes() == b'retained' and pid('server') == core and pid('guardian') == agent
            assert not marker.exists()
        finally:
            proof.unlink()
            if create:
                control.rmdir()
print('PASS control-only database records preserved before stop, detach and purge')
for root in (data, data/'server'):
    for path in (root/'managed-mihomo', root/'proxy/engines/mihomo', root/'proxy/state/mihomo-runtime.json'):
        assert not path.exists() and not path.is_symlink()
        path.parent.mkdir(parents=True, exist_ok=True)
        if path.suffix:
            proof = path
        else:
            path.mkdir()
            proof = path/'test-owned'
        with proof.open('xb') as f:
            f.write(b'retained')
        try:
            remove('--remove-components', 'frp,mihomo', expect=66)
            remove('--remove-data', '--remove-components', 'frp,mihomo', expect=66)
            assert proof.read_bytes() == b'retained' and pid('server') == core and pid('guardian') == agent
            assert not marker.exists() and not receipt_path.exists()
        finally:
            proof.unlink()
            if proof != path:
                path.rmdir()
print('PASS explicit Mihomo selection did not bypass six runtime data guards')
alias = Path('/opt/published directory')
alias.mkdir()
subprocess.run(['mount', '--bind', data/'server', alias], check=True)
try:
    remove('--remove-data', '--keep-guardian', expect=66)
    assert pid('server') == core and pid('guardian') == agent
    assert not marker.exists() and not receipt_path.exists()
    assert (alias/'relaxkonos.db').samefile(data/'server/relaxkonos.db')
finally:
    subprocess.run(['umount', alias], check=True)
    alias.rmdir()
print('PASS reverse bind alias blocked before stop, detach or purge')
for parent in (data, data/'server'):
    folder = parent/'deployment'
    folder.mkdir(exist_ok=True)
    transaction = folder/'pending-transaction.json'
    with transaction.open('xb') as f:
        f.write(b'interrupted')
    try:
        remove('--remove-components', 'mihomo', expect=66)
        remove('--remove-data', '--remove-components', 'frp', expect=66)
        assert transaction.read_bytes() == b'interrupted' and not receipt_path.exists()
        assert pid('server') == core and pid('guardian') == agent
    finally:
        transaction.unlink()
print('PASS interrupted component transactions blocked both retention and purge before shutdown')
modules = data/'server/module-management'
state = modules/'state.json'
startup = modules/'package-startup.json'
assert state.is_file() and not startup.exists()
original = state.read_bytes()
startup.write_text('fixture')
try:
    remove('--remove-components', 'mihomo', expect=66)
    remove('--remove-data', '--remove-components', 'mihomo', expect=66)
    for flags in ((), ('--keep-guardian',)):
        denial = remove('--remove-data', *flags, expect=66)
        assert 'purge-blocked unresolved=platform.modules. Data was preserved.' in denial.splitlines()
    assert not marker.exists()
    assert pid('server') == core and pid('guardian') == agent and not receipt_path.exists()
    assert startup.read_text() == 'fixture' and state.read_bytes() == original
finally:
    startup.unlink()
print('PASS pending module startup rejected before stop and preserved for Core')
bad_file = Path('/run/unselected-guardian.env')
bad_file.write_text('GuardianAgent__Enabled=false\n')
try:
    for path, code in ((env_file, 0), (bad_file, 70)):
        probe = subprocess.run([health_cli, 'guardian-health', '--environment-file', path],
                               env={'PATH': '/usr/bin:/bin', 'GuardianAgent__Enabled': 'false',
                                    'GuardianAgent__PipeName': 'wrong-pipe'}, timeout=12, capture_output=True)
        assert probe.returncode == code and not probe.stdout and not probe.stderr
finally:
    bad_file.unlink()
print('PASS explicit Guardian health input excludes inherited environment and refuses disabled endpoint')
# Exercise the published CLI directly so outer installer checks cannot mask an alias.
def purge_probe(directory, expected):
    result = subprocess.run([health_cli, 'check-data-purge', directory], cwd='/', env={'PATH': '/usr/bin:/bin'},
                            capture_output=True, timeout=20)
    assert result.returncode == expected, (result.returncode, expected)
    if expected == 0:
        assert result.stdout == b'purge-check-ok\n'
    else:
        assert re.fullmatch(rb'purge-blocked( (retained|unresolved)=[a-z.-]{1,64}){1,64}\n', result.stdout)


purge_probe(data/'server', 0)
compose = data/'docker-compose'
assert compose.is_dir() and not any(compose.iterdir())
stack = compose/'stack-operations.json'
stack.write_text('{"entries":[],"audit":[]}')
stack.chmod(0o644)
purge_probe(data/'server', 0)
try:
    for link in ('hard', 'dangling', 'duplicate', 'source', 'scratch'):
        extra = data/'compose-alias'
        if link == 'hard':
            os.link(stack, extra)
        elif link == 'dangling':
            stack.unlink()
            stack.symlink_to(extra)
        elif link == 'duplicate':
            stack.write_text('{"entries":[null],"entries":[],"audit":[]}')
        elif link == 'source':
            extra = compose/'.hidden-project'
            extra.mkdir()
        else:
            extra = compose/'preview'
            extra.mkdir()
            (extra/'compose.yml').write_text('fixture')
        try:
            purge_probe(data/'server', 66)
            remove('--remove-data', '--keep-guardian', expect=66)
            assert pid('server') == core and pid('guardian') == agent and not marker.exists()
            if link == 'scratch':
                assert (extra/'compose.yml').read_text() == 'fixture'
        finally:
            if link == 'hard':
                extra.unlink()
            if link == 'dangling':
                stack.unlink()
            if link == 'scratch':
                (extra/'compose.yml').unlink()
            if link in ('source', 'scratch'):
                extra.rmdir()
            stack.write_text('{"entries":[],"audit":[]}')
            stack.chmod(0o644)
finally:
    stack.unlink()
purge_probe(data/'server', 0)
print('PASS Compose source, temporary project, ambiguous receipts and linked ledgers blocked before shutdown')
deployments = data/'server/application-deployments'
deployments.mkdir()
catalog = deployments/'catalog.json'
catalog.write_text('fixture')
denial = remove('--remove-data', '--keep-guardian', expect=66)
assert 'purge-blocked retained=application-deployments.state. Data was preserved.' in denial.splitlines()
assert pid('server') == core and pid('guardian') == agent and not marker.exists()
assert catalog.read_text() == 'fixture'
catalog.unlink()
deployments.rmdir()
purge_probe(data/'server', 0)
print('PASS retained deployment catalog blocked before either service stopped')
alias = Path('/run/aliased-server-root')
alias.symlink_to(data)
try:
    purge_probe(alias/'server', 66)
finally:
    alias.unlink()
for source in (data/'server/relaxkonos.db', state, modules/'host.lock'):
    alias = data/'purge-probe-alias'
    os.link(source, alias)
    try:
        purge_probe(data/'server', 66)
        assert alias.samefile(source) and pid('server') == core and pid('guardian') == agent
    finally:
        alias.unlink()
purge_probe(data/'server', 0)
print('PASS published purge check rejected redirected ancestor and database, module state and lock aliases')
# Seed a pending reservation only in the disposable boot's fresh database.
with sqlite3.connect(data/'server/relaxkonos.db') as db:
    record = uuid.uuid4().hex
    db.execute("INSERT INTO tunnel_secrets(Id,ServerProfileId,Purpose,ProtectedValue,CreatedAt,UpdatedAt) "
               "VALUES(?,?,'token','fixture',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)", (record, record))
    db.commit()
    remove('--remove-data', '--keep-guardian', expect=66)
    assert pid('server') == core and pid('guardian') == agent and not marker.exists()
    assert db.execute("DELETE FROM tunnel_secrets WHERE Id=? AND ServerProfileId=? AND ProtectedValue='fixture'",
                      (record, record)).rowcount == 1
    db.commit()
    print("PASS orphan tunnel credential blocked purge before shutdown")
    def refused_proxy_purge():
        remove('--remove-data', '--keep-guardian', expect=66)
        assert pid('server') == core and pid('guardian') == agent and not marker.exists()

    db.execute("INSERT INTO proxy_profiles VALUES (?,?,'mihomo',0,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)", (record, record))
    db.commit()
    refused_proxy_purge()
    assert db.execute("DELETE FROM proxy_profiles WHERE profile_id=? AND name=? AND is_active=0 AND revision=1",
                      (record, record)).rowcount == 1
    db.commit()
    proxy_state = data/'proxy/state'
    assert not (data/'proxy').is_symlink() and not proxy_state.is_symlink()
    proxy_state.mkdir(parents=True, exist_ok=True)
    operation = dict(OperationId=str(uuid.uuid4()), Kind="proxy_server.runtime.action.start", State=1,
                     Stage="running", ProblemCode="", StartedAt=None, CompletedAt=None)
    running = json.dumps([dict(IdempotencyKey=record, Operation=operation)])
    for name, content in (("proxy-operations.json", running), ("proxy-tun-recovery.json.new", record),
                          ("mihomo-publication.protected", record)):
        probe = proxy_state/name
        with probe.open("x") as output:
            output.write(content)
        refused_proxy_purge()
        assert not probe.is_symlink() and probe.read_text() == content
        probe.unlink()
    print("PASS proxy profile, running operation, TUN staging and publication independently blocked purge before shutdown")
    purge_probe(data/'server', 0)
    purge_probe(data/'server', 0)
    db.execute("INSERT INTO frpc_publications(Id,Principal,Generation,Owner,Service,ProfileId,ReviewHash,Expires,State) "
               "VALUES(?,'fixture',?,0,'fixture',?,'fixture',0,'Pending')", (record, record, record))
    db.commit()
    purge_probe(data/'server', 66)
    remove('--remove-components', 'frp', expect=66)
    remove('--remove-data', '--keep-guardian', expect=66)
    assert pid('server') == core and pid('guardian') == agent and not marker.exists()
    assert db.execute("UPDATE frpc_publications SET State='Restored' WHERE Id=? AND State='Pending'",
                      (record,)).rowcount == 1
    db.commit()
    purge_probe(data/'server', 0)
    assert db.execute("DELETE FROM frpc_publications WHERE Id=? AND State='Restored'", (record,)).rowcount == 1
    db.commit()
    print('PASS expired FRPC publication blocked component and data removal until restored')
    for kind in ("compose", "container", "network", "network_creation", "volume", "image", "image_pull", "container_creation", "image_import", "image_build", "engine", "proxy"):
        operation = uuid.uuid4().hex
        table = f"docker_{kind}_operations"
        if kind == "compose":
            db.execute(f"INSERT INTO {table} VALUES (?,'test','engine',?,1,0,randomblob(32))", (operation, operation))
        else:
            db.execute(f"INSERT INTO {table} VALUES (?,'test','target',1,randomblob(32))", (operation,))
        db.commit()
        remove('--remove-data', '--keep-guardian', expect=66)
        assert pid('server') == core and pid('guardian') == agent and not marker.exists()
        assert db.execute(f"DELETE FROM {table} WHERE operation_id=? AND pending=1", (operation,)).rowcount == 1
        db.commit()
    print("PASS all twelve pending Docker operations blocked system purge before shutdown")
    receipt = uuid.uuid4().hex
    assert not db.execute('SELECT 1 FROM firewall_rule_responsibilities').fetchone()
    db.execute('INSERT INTO firewall_rule_responsibilities VALUES (?,?,2,zeroblob(32))', (receipt, receipt))
    db.commit()
    denial = remove('--remove-data', '--keep-guardian', expect=66)
    assert 'purge-blocked retained=firewall.responsibilities. Data was preserved.' in denial.splitlines()
    assert pid('server') == core and pid('guardian') == agent and not marker.exists()
    assert db.execute('DELETE FROM firewall_rule_responsibilities WHERE binding_hash=? AND receipt_id=? '
                      'AND generation=2 AND protected_record=zeroblob(32)', (receipt, receipt)).rowcount == 1
    db.commit()
    purge_probe(data/'server', 0)
    print("PASS firewall responsibility alone blocked system purge, Server and Guardian unchanged")
    for folder, ledger, resource in (('tailscale-operations', 'operations', 'tailscale.operations'),
                                     ('tailscale-login', 'login_operations', 'tailscale.login')):
        # Offline status projection only. Never start a login or change the node.
        directory = data/'server'/folder
        directory.mkdir(mode=0o700)
        database = directory/'operations.db'
        index = sqlite3.connect(database)
        try:
            index.execute(f'CREATE TABLE {ledger}(id TEXT PRIMARY KEY, document BLOB NOT NULL, '
                          'pending INTEGER NOT NULL CHECK(pending IN (0,1)))')
            index.execute(f'INSERT INTO {ledger} VALUES (?,randomblob(120),1)', (str(uuid.uuid4()),))
            index.commit()
            denial = remove('--remove-data', '--keep-guardian', expect=66)
            assert f'purge-blocked unresolved={resource}. Data was preserved.' in denial.splitlines()
            assert pid('server') == core and pid('guardian') == agent and not marker.exists()
            assert index.execute(f'UPDATE {ledger} SET pending=0 WHERE pending=1').rowcount == 1
            index.commit()
            purge_probe(data/'server', 0)
        finally:
            index.close()
        database.unlink()
        directory.rmdir()
        print('PASS', resource, 'pending index blocked system purge before shutdown, settled index allowed review')
    record = uuid.uuid4().hex
    db.execute("""INSERT INTO proxy_subscriptions(subscription_id,name,profile_id,protected_url,created_at,
                updated_at,pending_draft_retrieved_at)
                VALUES(?,?,?,'fixture',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)""", (record, record, record))
    db.commit()
    remove('--remove-data', '--keep-guardian', expect=66)
    assert pid('server') == core and pid('guardian') == agent and not marker.exists()
    assert db.execute("UPDATE proxy_subscriptions SET pending_draft_retrieved_at=NULL "
                      "WHERE subscription_id=? AND pending_draft_retrieved_at IS NOT NULL", (record,)).rowcount == 1
    db.commit()
    remove('--remove-data', '--keep-guardian', expect=66)
    assert pid('server') == core and pid('guardian') == agent and not marker.exists()
    assert db.execute("DELETE FROM proxy_subscriptions WHERE subscription_id=? AND pending_draft_retrieved_at IS NULL "
                      "AND protected_url='fixture'", (record,)).rowcount == 1
    db.commit()
    print("PASS orphan draft and settled subscription blocked before either service stopped")
    # Isolated, no scheduled work. Leave existing scheduler tables in place.
    for table, columns, values in (
        ("p4_task_claims", "TaskId TEXT,SlotUtc INTEGER,ExecutorId TEXT,OperationId TEXT,State TEXT",
         (str(uuid.uuid4()), 0, 'mihomo.draft.offline', str(uuid.uuid4()), 'Pending')),
        ("db_backup_claims", "ScheduleId TEXT,InstanceId TEXT,DueAtUtc INTEGER,OperationId TEXT,State TEXT,ManifestDigest TEXT",
         (str(uuid.uuid4()).upper(), str(uuid.uuid4()).upper(), 0, str(uuid.uuid4()).upper(), 'Pending', None))
    ):
        created = not db.execute("SELECT 1 FROM sqlite_schema WHERE name=?", (table,)).fetchone()
        if created:
            db.execute(f"CREATE TABLE {table} ({columns})")
        db.execute(f"INSERT INTO {table} VALUES ({','.join('?' for _ in values)})", values)
        if table == "db_backup_claims":
            new_owner = not db.execute("SELECT 1 FROM sqlite_schema WHERE name='db_backup_executors'").fetchone()
            if new_owner:
                db.execute("CREATE TABLE db_backup_executors(InstanceId TEXT,OperationId TEXT,ExecutorId TEXT,DueAtUtcTicks INTEGER)")
            db.execute("INSERT INTO db_backup_executors(InstanceId,OperationId,ExecutorId,DueAtUtcTicks) "
                       "VALUES (?,?,'postgresql.core',621355968000000001)", (values[1], values[3]))
        db.commit()
        remove('--remove-data', '--keep-guardian', expect=66)
        assert pid('server') == core and pid('guardian') == agent and not marker.exists()
        if table == "db_backup_claims":
            assert db.execute("DELETE FROM db_backup_executors WHERE OperationId=?", (values[3],)).rowcount == 1
            if new_owner:
                assert not db.execute("SELECT 1 FROM db_backup_executors").fetchone()
                db.execute("DROP TABLE db_backup_executors")
        assert db.execute(f"DELETE FROM {table} WHERE OperationId=? AND State='Pending'", (values[3],)).rowcount == 1
        if created:
            assert not db.execute(f"SELECT 1 FROM {table}").fetchone()
            db.execute(f"DROP TABLE {table}")
        db.commit()
db.close()
print("PASS pending subscription and PostgreSQL backup claims blocked purge before shutdown")
runner = home/'worker.py'
runner.write_text('import os,time\nassert os.getuid()==1100\nassert not any(k.startswith(("RELAXKONOS_GUARDIAN_",'
                  '"Jwt__","GuardianAgent__","Observability__")) for k in os.environ)\n'
                  'for _ in range(2400):\n with open("beats","a") as f: print(os.getpid(),file=f)\n time.sleep(.15)\n')
launch = dict(executablePath='/usr/bin/python3', workingDirectory=str(home), runAs='rktest', runAsIdentity='1100')
# Exercise a real queue takeover before registering persistent workloads.
def check_workload_takeover():
    global agent
    unit = "relaxkonos-guardian.service"
    path = home/"handoff-pids"
    assert not path.exists()
    script = ('import os,time; f=open("handoff-pids","a"); print(os.getpid(),file=f,flush=True); '
              '[(print(os.getpid(),i,flush=True),time.sleep(.2)) for i in range(450)]')
    key = "controller-handoff"
    request("upsert", definition=dict(id=key, name="Controller", enabledOnBoot=True,
            maxRestartAttempts=2, arguments=["-c", script], **launch))

    def snapshot():
        with sqlite3.connect((guardian/"workload-runs.db").as_uri()+"?mode=ro", uri=True) as db:
            return db.execute("SELECT task,executor,previous,generation,run,pid FROM supervisor,runs "
                              "WHERE workload=? AND state='running' AND executor=observed", (key,)).fetchone()

    def reported():
        for _ in range(140):
            if snapshot() and request("logs", workloadId=key)["logs"]:
                return snapshot()
            time.sleep(.1)
        raise AssertionError("No authenticated running workload after service restart")

    request("start", workloadId=key)
    prior = reported()
    assert len(path.read_text().splitlines()) == 1
    for crash in (False, True):
        previous = agent
        assert pid("guardian") == agent and Path(f"/proc/{agent}/exe").samefile(guardian/"program/RelaxKonOS.Guardian.Agent")
        if crash:
            subprocess.run(["systemctl","kill","--kill-who=main","--signal=SIGKILL",unit],check=True,timeout=15)
        else:
            subprocess.run(["systemctl","restart",unit],check=True,timeout=45)
        for _ in range(200):
            agent = pid("guardian")
            if agent and agent != previous: break
            time.sleep(.1)
        assert agent and agent != previous and pid("server") == core
        current = reported()
        assert current[0] == prior[0] and current[2] == prior[1] and current[3] == prior[3]+1
        request("start",workloadId=key)
        time.sleep(1)
        assert snapshot() == current
        launches = [int(line) for line in path.read_text().splitlines()]
        assert len(launches) == (2 if not crash or prior[4] == current[4] else 3)
        assert [p for p in launches if Path(f"/proc/{p}/exe").exists()] == [launches[-1]]
        print("PASS LinuxSystem controller", "SIGKILL" if crash else "restart", previous, agent,
              prior[0], prior[3], current[3], "same run", prior[4] == current[4], "children", launches, flush=True)
        prior = current
    request("delete",workloadId=key)
    assert not snapshot() and not Path(f"/proc/{launches[-1]}/exe").exists()

check_workload_takeover()

def check_event_takeover():
    global agent, core
    db_path = guardian/'workload-events.db'
    service = 'relaxkonos-server.service'
    failed = str(uuid.uuid4())
    zero = dict(source=str(uuid.UUID(int=0)), sequence=0)

    def events():
        return request('events-read-v1', eventCursor=zero)['events']

    def snapshot():
        with sqlite3.connect(db_path.as_uri()+'?mode=ro', uri=True) as db:
            return db.execute('''SELECT instance,executor,previous,generation,acknowledged,delivered,latest
                FROM source JOIN observer ON source.instance=observer.source''').fetchone()

    subprocess.run(['systemctl', 'stop', service], check=True, timeout=40)
    assert pid('server') == 0
    initial = events()
    assert not initial['items']
    seq = initial['acknowledgedThrough']
    request('upsert', definition=dict(id=failed, name='Event takeover', maxRestartAttempts=0,
            arguments=['-c', 'raise SystemExit(17)'], **launch))
    request('start', workloadId=failed)
    for _ in range(100):
        sent = events()
        if sent['items']: break
        time.sleep(.1)
    assert len(sent['items']) == 1 and sent['items'][0]['sequence'] == seq+1
    assert sent['items'][0]['workload'] == failed and sent['items'][0]['recovered'] is False
    request('delete', workloadId=failed)
    old, old_pid = snapshot(), agent
    assert old[4:] == (seq, seq+1, seq+1) and old[0] == uuid.UUID(sent['source']).hex
    subprocess.run(['systemctl', 'restart', 'relaxkonos-guardian.service'], check=True, timeout=40)
    agent = pid('guardian')
    assert agent and agent != old_pid and events() == sent and pid('server') == 0
    new = snapshot()
    assert new[0] == old[0] and new[1] != old[1] and new[2] == old[1]
    assert new[3] == old[3]+1 and new[4:] == old[4:]
    request('events-read-v1', expected='guardian.event_journal_unavailable',
            eventCursor=dict(source=sent['source'], sequence=seq+2))
    assert events() == sent
    request('upsert', definition=dict(id=failed, name='Recovered', arguments=['-c','import time; time.sleep(60)'],
            healthCheck=dict(type='process', intervalSeconds=1), **launch))
    request('start', workloadId=failed)
    for _ in range(100):
        pair = events()
        if len(pair['items']) == 2: break
        time.sleep(.1)
    assert pair['items'][:1] == sent['items'] and len(pair['items']) == 2
    recovered = pair['items'][1]
    assert recovered['sequence'] == seq+2 and recovered['workload'] == failed and recovered['recovered'] is True
    request('delete', workloadId=failed)
    assert pid('server') == 0 and snapshot()[4:] == (seq, seq+2, seq+2)
    subprocess.run(['systemctl', 'start', service], check=True, timeout=40)
    core = pid('server')
    for _ in range(300):
        if snapshot()[4:] == (seq+2,)*3: break
        time.sleep(.1)
    assert core and pid('server') == core and pid('guardian') == agent and snapshot()[4:] == (seq+2,)*3
    assert not events()['items']
    alert_db = data/'server/event-alerts.db'
    with sqlite3.connect(alert_db.as_uri()+'?mode=ro', uri=True) as db:
        assert db.execute("SELECT sequence FROM event_source_checkpoints WHERE source_name='guardian' AND source_instance_id=?",
                          (new[0],)).fetchall() == [(seq+2,)]
        assert db.execute('SELECT source_event_key,is_recovery FROM operational_events WHERE lower(target_resource_id)=? ORDER BY is_recovery',
                          (failed,)).fetchall() == [(f'guardian:{new[0]}:{seq+1}', 0), (f'guardian:{new[0]}:{seq+2}', 1)]
        assert db.execute('SELECT occurrence_count,resolution_reason FROM operational_alerts WHERE lower(target_resource_id)=?',
                          (failed,)).fetchall() == [(1, 'source-recovered')]
    print('PASS Guardian event takeover during Core outage, exact replay, two committed events and one resolved alert',
          new[0], failed, old_pid, agent, old[3], new[3], seq, seq+2, flush=True)


check_event_takeover()
request('upsert', definition=dict(id='dependent', name='Dependent', arguments=[str(program/'current')], **launch))
remove('--keep-guardian', expect=66)
assert pid('server') == core and pid('guardian') == agent and not marker.exists()
request('delete', workloadId='dependent')
request('upsert', definition=dict(id='clock', name='Clock', arguments=[str(runner)], enabledOnBoot=True, **launch))
request('start', workloadId='clock')
check_beats()
remove(expect=66)
snapshot = guardian/'workloads.json'
saved = snapshot.read_bytes()
try:
    snapshot.write_bytes(b'[]')
    remove(expect=66)
    remove('--keep-guardian', expect=66)
    changed = json.loads(saved)
    next(d for d in changed if d['id'] == 'clock')['name'] = 'changed'
    snapshot.write_text(json.dumps(changed))
    remove('--keep-guardian', expect=66)
finally:
    snapshot.write_bytes(saved)
assert pid('server') == core and not marker.exists()
check_beats()
print('PASS Guardian blocked hidden and changed live workload before stopping services')
remove('--keep-guardian', '--remove-components', 'frp', expect=66)
assert pid('server') == core and not marker.exists()
print('PASS dependent workload, implicit stop and mixed removal blocked before service stop')
unit = Path('/etc/systemd/system/relaxkonos-guardian.service')
original = unit.read_bytes()
unit.write_bytes(original + b'# unexpected drift\n')
subprocess.run(['systemctl', 'daemon-reload'], check=True)
remove('--keep-guardian', expect=66)
assert pid('server') == core and not marker.exists()
unit.write_bytes(original)
subprocess.run(['systemctl', 'daemon-reload'], check=True)
print('PASS changed systemd unit blocked before service stop')
for purge in (False, True):
    old = identity
    remove('--keep-guardian', *(['--remove-data'] if purge else []))
    assert not program.exists() and marker.is_file() and not Path('/etc/relaxkonos/server.env').exists()
    assert (data/'install-state.json').exists() != purge
    if purge:
        assert list(data.iterdir()) == [guardian]
    check_beats()
    if not purge:
        time.sleep(51)
        assert not program.exists() and pid('server') == 0
        check_beats()
        print('PASS workload continued across three watchdog intervals')
    else:
        install(5001, expect=66)
        assert marker.exists() and not os.path.lexists(program/'current')
        check_beats()
        print('PASS changed endpoint rejected before activation')
    alternate = Path('/opt/alternate')
    if alternate.is_dir():
        dll = 'payload/linux/guardian/RelaxKonOS.Guardian.Agent.dll'
        assert (alternate/dll).read_bytes() != (bundle/dll).read_bytes()
        assert json.loads((alternate/'manifest.json').read_bytes())['version'] != json.loads(
            (bundle/'manifest.json').read_bytes())['version']
        protected = [marker, unit, Path('/etc/relaxkonos/guardian.env'), guardian/'program.sha256',
                     guardian/'registration.sha256', data/'install-state.json']
        def snapshot():
            return {path: path.read_bytes() for path in protected if path.is_file()}
        retained = snapshot()
        output = install(expect=66, source=alternate)
        assert 'Cannot verify independent Guardian' in output
        assert snapshot() == retained and not os.path.lexists(program/'current') and not pid('server')
        request('status')
        check_beats()
        print('PASS mismatched release rejected before activation, purge =', purge)
    identity = install()
    assert (identity != old) == purge and core != pid('server')
    check_beats()
    print('PASS reattach running workload and Agent, purge =', purge)
request('stop', workloadId='clock')
request('delete', workloadId='clock')
# Interrupt only our own maintenance child, immediately after the exclusive intent is flushed.
# This boot has no managed Mihomo instance. Its only step is a read-only footprint check.
import ctypes
import select
import signal

transaction = receipt_path.with_name('pending-transaction.json')
receipt_path.parent.mkdir(exist_ok=True)
assert not transaction.exists() and not receipt_path.exists()
subprocess.run(['systemctl', 'stop', 'relaxkonos-server.service'], check=True, timeout=40)
assert not pid('server')
# The real installer uses a data link. Exercise both its unprivileged systemd
# execution context and the existing durable schedule, with no CA configured.
renewal = 'relaxkonos-certificate-renewal'
subprocess.run(['systemctl', 'is-active', '--quiet', renewal + '.timer'], check=True)
schedule = data/'server/certificate-renewal-runs.json'
assert not schedule.exists() and (program/'current/server/data').samefile(data/'server')
ledger = modules/'package-operations.json'
assert not ledger.exists() and not ledger.is_symlink()
offline_state = state.read_bytes()


def refused_offline(unit):
    result = subprocess.run(['systemctl', 'start', unit + '.service'], capture_output=True, timeout=25)
    assert result.returncode != 0, unit
    code = subprocess.check_output(['systemctl', 'show', '-p', 'ExecMainStatus', '--value',
                                    unit + '.service'], text=True).strip()
    assert code == '78', (unit, code)
    assert not schedule.exists() and not pid('server') and pid('guardian') == agent
    assert state.read_bytes() == offline_state
    subprocess.run(['systemctl', 'reset-failed', unit + '.service'], check=True)


grants = Path('/etc/relaxkonos/subscription-refresh.json')
assert not os.path.lexists(grants)
grants.write_text(json.dumps([str(uuid.uuid4())]))
grants.chmod(0o644)
pending = dict(operationId=str(uuid.uuid4()), action='install', moduleId='example', version='1.0.0',
               releaseId='release', artifactSha256='a'*64, state='Applying',
               createdAt='2026-01-01T00:00:00Z', updatedAt='2026-01-01T00:00:00Z')
intent_bytes = json.dumps(dict(schemaVersion=1, operations=[pending])).encode()
ledger.write_bytes(intent_bytes)
ledger.chmod(0o644)
try:
    for unit_name in (renewal, 'relaxkonos-postgresql-backup', 'relaxkonos-subscription-refresh'):
        refused_offline(unit_name)
        assert ledger.read_bytes() == intent_bytes
    key_env = dict(line.split('=', 1) for line in env_file.read_text().splitlines() if '=' in line)
    key_env.update(PATH='/usr/bin:/bin', DOTNET_ENVIRONMENT='Production', ASPNETCORE_ENVIRONMENT='Production')
    for command in (['acme-account-key', 'export'], ['certificate-key', 'export', str(uuid.uuid4())]):
        denied = subprocess.run([health_cli, *command], cwd=health_cli.parent, env=key_env, input=os.urandom(32),
                                capture_output=True, timeout=20)
        assert denied.returncode == 66 and not denied.stdout, (command[0], denied.returncode)
        assert ledger.read_bytes() == intent_bytes and state.read_bytes() == offline_state
finally:
    ledger.unlink()
    grants.unlink()
print('PASS pending package blocked renewal, PostgreSQL backup, subscription refresh and both key commands')
for blocker, source in [(startup, None), (ledger, None), (modules/'lock-alias', modules/'host.lock'),
                        (modules/'state-alias', state)]:
    if source:
        os.link(source, blocker)
    else:
        blocker.symlink_to('absent')
    try:
        refused_offline(renewal)
        assert blocker.samefile(source) if source else blocker.is_symlink()
    finally:
        blocker.unlink()
print('PASS unprivileged offline renewal rejected dangling package files and aliased lock and policy without a scan')
for attempt in range(2):
    subprocess.run(['systemctl', 'start', renewal + '.service'], check=True, timeout=25)
    assert not pid('server') and pid('guardian') == agent
    assert schedule.stat().st_uid == (data/'server').stat().st_uid and schedule.stat().st_mode & 0o777 == 0o600
    if not attempt:
        snapshot = schedule.read_bytes()
        record, = json.loads(snapshot)
        assert record['Scheduled'] and record['CompletedAt'] and record['Operations'] == []
    else:
        assert schedule.read_bytes() == snapshot
print('PASS installed certificate service wrote one protected scan through the data link while Core stayed offline')
maintenance_env = dict(line.split('=', 1) for line in env_file.read_text().splitlines() if '=' in line)
maintenance_env.update(PATH='/usr/bin:/bin', DOTNET_ENVIRONMENT='Production', ASPNETCORE_ENVIRONMENT='Production')
# A new blocker after preflight must prevent even the first FRP step.
obstruction = data/'server/managed-mihomo'
assert not obstruction.exists() and not obstruction.is_symlink()
obstruction.symlink_to('unavailable-target')
try:
    denied = subprocess.run([*base, *selection, '--maintenanceComponents', 'frp,mihomo'], env=maintenance_env,
                            capture_output=True, timeout=20)
    assert denied.returncode == 66 and not receipt_path.exists() and not transaction.exists()
    assert obstruction.is_symlink()
finally:
    obstruction.unlink()
print('PASS late dangling runtime link blocked all mixed cleanup before dispatch')
libc = ctypes.CDLL('libc.so.6', use_errno=True)


def receipt_watch(mask):
    assert receipt_path.parent.is_dir() and not receipt_path.parent.is_symlink()
    watch = libc.inotify_init1(os.O_CLOEXEC | os.O_NONBLOCK)
    if watch < 0:
        error = ctypes.get_errno()
        raise OSError(error, 'inotify_init1: ' + os.strerror(error))
    # Reserve a watch before spawning maintenance. Never run an unobserved mutation
    # or retry a maintenance command if the shared kernel cannot allocate a watch.
    deadline = time.monotonic() + 10
    while libc.inotify_add_watch(watch, os.fsencode(receipt_path.parent), mask) < 0:
        error = ctypes.get_errno()
        if error != errno.ENOSPC or time.monotonic() >= deadline:
            os.close(watch)
            raise OSError(error, 'inotify_add_watch: ' + os.strerror(error))
        time.sleep(.25)
    return watch


# Substitute the receipt after its first publication. The maintenance process must
# stop even when the bytes are identical. This probe has no native removal target.
def verify_checkpoint_identity():
    watch = receipt_watch(0x80)
    with subprocess.Popen([*base, *selection, '--maintenanceComponents', 'mihomo'], env=maintenance_env,
                          stdout=subprocess.PIPE, stderr=subprocess.DEVNULL) as child:
        try:
            assert select.select([watch], [], [], 20)[0], child.poll()
            assert receipt_path.name.encode() + b'\0' in os.read(watch, 65536)
            child.send_signal(signal.SIGSTOP)
            _, status = os.waitpid(child.pid, os.WUNTRACED)
            assert os.WIFSTOPPED(status)
            current = transaction.read_bytes()
            initial = receipt_path.read_bytes()
            record = json.loads(initial)
            assert record['OperationId'] == json.loads(current)['OperationId']
            assert not record['Succeeded'] and record['Components'] == []
            receipt_path.rename(receipt_path.with_name('original-checkpoint.json'))
            with receipt_path.open('xb') as replacement:
                replacement.write(initial)
            receipt_path.chmod(0o600)
            child.send_signal(signal.SIGCONT)
            output, _ = child.communicate(timeout=20)
            assert child.returncode != 0 and b'cleanup-ok' not in output
            assert transaction.read_bytes() == current and receipt_path.read_bytes() == initial
        finally:
            os.close(watch)
            if child.poll() is None:
                child.kill()
    # Only this disposable, read-only probe can be settled without a runtime repair.
    assert json.loads(current)['Components'] == ['mihomo']
    assert not (data/'managed-mihomo').exists() and not (data/'server/proxy/state/mihomo-runtime.json').exists()
    transaction.rename(transaction.with_name('drift-probe-intent.json'))
    receipt_path.rename(receipt_path.with_name('drift-probe-copy.json'))
    print('PASS substituted component checkpoint blocked completion and retained both files')


verify_checkpoint_identity()
watch = receipt_watch(8)
with subprocess.Popen([*base, *selection, '--maintenanceComponents', 'mihomo'], env=maintenance_env,
                      stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as child:
    try:
        assert select.select([watch], [], [], 20)[0], child.poll()
        assert transaction.name.encode() + b'\0' in os.read(watch, 65536)
        child.kill()
        assert child.wait(timeout=10) == -signal.SIGKILL
    finally:
        os.close(watch)
        if child.poll() is None:
            child.kill()
intent = transaction.read_bytes()
assert json.loads(intent)['Components'] == ['mihomo']
assert (transaction.stat().st_mode & 0o777) == 0o600
assert not receipt_path.exists() or not json.loads(receipt_path.read_bytes())['Succeeded']
subprocess.run(['systemctl', 'start', 'relaxkonos-server.service'], check=True, timeout=40)
import http.client
running = pid('server')
assert running and pid('guardian')
for _ in range(200):
    health = http.client.HTTPConnection('127.0.0.1', 5000, timeout=2)
    try:
        health.request('GET', '/healthz')
        if health.getresponse().status == 200 and not startup.exists():
            break
    except OSError:
        pass
    finally:
        health.close()
    time.sleep(.15)
else:
    raise AssertionError(('Core after interrupted maintenance', running == pid('server'), startup.exists(),
                          state.stat().st_uid, (modules/'host.lock').stat().st_uid))
assert running == pid('server')
for flags in [('--remove-components', 'frp'), ('--remove-components', 'mihomo'), ('--remove-data',)]:
    remove(*flags, expect=66)
    assert pid('server') == running and transaction.read_bytes() == intent
# Archive the test intent manually only after checking the installed fixture is still empty.
assert not (data/'managed-mihomo').exists() and not (data/'server/proxy/state/mihomo-runtime.json').exists()
transaction.rename(transaction.with_name('verified-mihomo-check.json'))
print('PASS real maintenance SIGKILL, preserved intent, same and different selection and purge refused before stop')
# No managed runtime is installed. Only the explicitly selected footprint check should run.
os.environ.update(maintenanceComponents='frp', maintenanceDataRoot=str(outside))
original = state.read_bytes()
prior = state.stat()
remove('--remove-components', 'mihomo')
after = state.stat()
assert not startup.exists() and state.read_bytes() == original
assert (after.st_uid, after.st_mode, after.st_ino, after.st_mtime_ns) == (prior.st_uid, prior.st_mode, prior.st_ino, prior.st_mtime_ns)
assert install() == identity and pid('server') and pid('guardian')
print('PASS retained component check preserved module state, ownership and restart')
remove('--remove-data', '--remove-components', 'mihomo')
receipt = json.loads(Path('/var/lib/relaxkonos-deployment/component-cleanup.json').read_bytes())
item, = receipt['Components']
execution = receipt['Execution']
assert execution['planId'] == receipt['OperationId'] and execution['succeeded']
assert [(step['stage'], step['targetId']) for step in execution['completed']] == [
    ('FreezeConflictingWrites', receipt['OperationId']), ('ReverifyPlanRevision', execution['planRevision']),
    ('VerifyRetainedIndependence', receipt['OperationId']), ('ProcessExplicitComponents', 'mihomo'),
    ('VerifyComponentReceipts', 'mihomo')]
assert uuid.UUID(receipt['OperationId']).int and receipt['OperationId'] != json.loads(intent)['OperationId']
assert receipt['Succeeded'] and item['Component'] == 'mihomo' and item['Succeeded'] and not outside.exists()
print('PASS explicit Mihomo footprint check only, no ambient FRP or data root override')
assert not data.exists() and not program.exists() and not marker.exists()
# The actual programs are already gone when the last platform-data approval
# is requested. Change the ledger and directory identity in separate private runs.
identity = install()
before = {line for line in env_file.read_text().splitlines() if line.startswith(
    ("Jwt__Secret=", "Observability__InstanceId=", "Observability__AuditHmacKey="))}
assert len(before) == 3
hook = Path('/opt/late-transaction')
hook.mkdir(mode=0o700)
(hook/'rm').write_text("""#!/bin/bash
set -eu
[[ $(cat /run/systemd/container) == systemd-nspawn ]]
if [[ $# == 3 && $1 == -rf && $2 == -- && $3 == /opt/relaxkonos ]]; then
    /usr/bin/rm -rf -- /opt/relaxkonos
    if [[ $RK_TEST_CHANGE == directory ]]; then
        cd /var/lib/relaxkonos/server
        mv -- managed-certificates original-certificates
        mkdir -m 700 managed-certificates
        chown --reference=original-certificates managed-certificates
        exit 0
    fi
    if [[ $RK_TEST_CHANGE == content ]]; then
        cd /var/lib/relaxkonos/server/module-management
        [[ -f state.json && ! -L state.json && $(stat -c %h state.json) == 1 ]]
        stat -c '%d:%i' state.json > /opt/late-transaction/id
        sha256sum state.json > /opt/late-transaction/sha
        printf ' ' >> state.json
        exit 0
    fi
    if [[ $RK_TEST_CHANGE == sqlite ]]; then
        /usr/bin/python3 -I - <<'PY'
from pathlib import Path
import hashlib, sqlite3
main = Path('/var/lib/relaxkonos/server/relaxkonos.db')
def evidence():
    files = [Path(str(main) + suffix) for suffix in ('', '-wal', '-shm', '-journal')]
    return {p: (p.stat().st_dev, p.stat().st_ino, p.stat().st_size) for p in files if p.exists()}
before = evidence()
original = hashlib.sha256(main.read_bytes()).digest()
db = sqlite3.connect(main.as_uri()+'?mode=rw', uri=True)
try:
    db.setconfig(sqlite3.SQLITE_DBCONFIG_NO_CKPT_ON_CLOSE, True)
    version, = db.execute('PRAGMA user_version').fetchone()
    db.execute(f'PRAGMA user_version={version ^ 1}')
    db.commit()
    assert db.execute('PRAGMA wal_checkpoint(TRUNCATE)').fetchone()[0] == 0
finally:
    db.close()
assert before == evidence() and hashlib.sha256(main.read_bytes()).digest() != original
Path('/opt/late-transaction/sqlite-version').write_text(str(version))
PY
        exit 0
    fi
    [[ $RK_TEST_CHANGE == operation ]]
    /usr/bin/python3 -I - <<'PY'
import sqlite3
with sqlite3.connect('file:/var/lib/relaxkonos/server/relaxkonos.db?mode=rw',uri=True) as db:
    db.execute("INSERT INTO docker_container_operations VALUES ('late-test','test','target',1,randomblob(32))")
PY
else
    exec /usr/bin/rm "$@"
fi
""")
(hook/'rm').chmod(0o700)
for change in ('operation', 'directory', 'content', 'sqlite'):
    result = subprocess.run(['bash',bundle/'deployment/bootstrap/uninstall-relaxkonos.sh',
                             '--expected-installation-id', identity, '--non-interactive', '--remove-data'],
                            env=dict(os.environ,PATH=str(hook)+':'+os.environ['PATH'],RK_TEST_CHANGE=change),
                            capture_output=True, text=True, timeout=100)
    assert result.returncode == 66 and not program.exists(), result.returncode
    late, = [json.loads(row.removeprefix('uninstall-execution ')) for row in result.stdout.splitlines()
             if row.startswith('uninstall-execution ')]
    assert not late['succeeded'] and late['completed'][-1]['targetId'] == 'platform.binaries'
    failed, = late['failed']
    assert failed['targetId'] == 'platform.data' and failed['errorCode'] == 'uninstall.system_purge_drift'
    assert json.loads((data/'install-state.json').read_bytes())['installed'] is False
    retained = data/'deployment/server.env'
    assert set(retained.read_text().splitlines()) == before and retained.stat().st_mode & 0o777 == 0o600
    if change == 'directory':
        old = data/'server/original-certificates'
        assert not old.samefile(certificates) and not any(certificates.iterdir())
        old.rmdir()
    elif change == 'content':
        import hashlib
        state = data/'server/module-management/state.json'
        with os.fdopen(os.open(state, os.O_RDWR | os.O_NOFOLLOW), 'r+b') as f:
            info = os.fstat(f.fileno())
            assert info.st_nlink == 1 and (hook/'id').read_text().strip() == f'{info.st_dev}:{info.st_ino}'
            updated = f.read()
            assert isinstance(json.loads(updated), dict) and updated.endswith(b' ')
            assert hashlib.sha256(updated[:-1]).hexdigest() == (hook/'sha').read_text().split()[0]
            f.truncate(len(updated)-1)
    elif change == 'sqlite':
        version = int((hook/'sqlite-version').read_text())
        with sqlite3.connect((data/'server/relaxkonos.db').as_uri()+'?mode=rw',uri=True) as db:
            assert db.execute('PRAGMA user_version').fetchone() == (version ^ 1,)
            assert db.execute('PRAGMA quick_check').fetchone() == ('ok',)
            db.execute(f'PRAGMA user_version={version}')
        db.close()
    else:
        with sqlite3.connect('file:/var/lib/relaxkonos/server/relaxkonos.db?mode=rw',uri=True) as db:
            assert db.execute("DELETE FROM docker_container_operations WHERE operation_id='late-test' AND pending=1").rowcount == 1
        db.close()
    assert install() == identity and before.issubset(env_file.read_text().splitlines())
    print('PASS late system purge refused and identity recovered',change,late['planId'])
remove('--remove-data')
assert not data.exists() and not program.exists()
print('PASS independent system Guardian')
