"""Drive a prepared private Ubuntu clients fixture over an authenticated SSH connection."""
import concurrent.futures
from contextlib import ExitStack, contextmanager
import re
import runpy
from pathlib import Path
import stat
import select
import shlex
import socketserver
import subprocess
import threading
import time
import uuid

# An ordinary stdio stream, with exactly one fixed destination per fixture.
REMOTE_STREAM = """
import os, select, socket, sys
with socket.socket(socket.AF_UNIX) as stream:
    stream.connect(sys.argv[1])
    while True:
        ready, _, _ = select.select([0,stream],[],[],90)
        if not ready:
            break
        for source in ready:
            data = os.read(0,65536) if source == 0 else stream.recv(65536)
            if not data: sys.exit(0)
            if source == 0:
                stream.sendall(data)
            else:
                sys.stdout.buffer.write(data)
                sys.stdout.buffer.flush()
"""


def tablet_model(target):
    def call(*args):
        return subprocess.run([*target, *args], check=True, capture_output=True, timeout=10).stdout.strip()
    model = call('shell', 'getprop', 'ro.product.model')
    if not re.fullmatch(rb'[A-Za-z0-9._ -]{1,64}', model) or call('shell', 'am', 'get-current-user') != b'0':
        raise RuntimeError('Use the authorized Android test device and primary user')
    return model


@contextmanager
def tablet_loopback(target, port, expected_model=None):
    def call(*args):
        return subprocess.run([*target, *args], check=True, capture_output=True, timeout=10).stdout.strip()
    model = tablet_model(target)
    if expected_model is not None and model != expected_model:
        raise RuntimeError('Tablet changed before handoff')
    destination = 'tcp:' + port
    assigned = call('reverse', '--no-rebind', 'tcp:0', destination)
    if not assigned.isdigit() or not 1024 <= int(assigned) <= 65535:
        raise RuntimeError('ADB did not allocate a private listener')
    listener = 'tcp:' + assigned.decode()
    pair = [listener.encode(), destination.encode()]

    def matches():
        return any(line.split()[-2:] == pair for line in call('reverse', '--list').splitlines())

    try:
        if not matches():
            raise RuntimeError('Missing test reverse mapping')
        print('PASS Android physical transport', model.decode(), 'private loopback', flush=True)
        yield assigned.decode()
    finally:
        if not matches():
            raise RuntimeError('Test reverse mapping changed')
        call('reverse', '--remove', listener)
        if matches():
            raise RuntimeError('Test reverse mapping still present')
        print('PASS removed test reverse mapping', flush=True)


def stream_handler(ssh, root):
    if not re.fullmatch(r'/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+', root):
        raise ValueError('Invalid private fixture directory')
    class Stream(socketserver.BaseRequestHandler):
        def handle(self):
            with ssh.get_transport().open_session(timeout=10) as channel:
                channel.exec_command('python3 -I -u -c ' + shlex.quote(REMOTE_STREAM) + ' ' + root + '/core.sock')
                while True:
                    readable, _, _ = select.select([channel, self.request], [], [], 90)
                    if not readable:
                        return
                    for source in readable:
                        try:
                            data = source.recv(65536)
                        except ConnectionResetError:
                            return
                        if not data:
                            return
                        (channel if source is self.request else self.request).sendall(data)

    return Stream


def preview_workers(ssh, root, desktop_dll):
    """Verify the installed deployment via the client's pinned SSH.NET transport."""
    _desktop_check(ssh, root, desktop_dll, git=False)


def git_builds(ssh, root, desktop_dll):
    """Drive the project picker against the isolated Core through the existing SSH session."""
    _desktop_check(ssh, root, desktop_dll, git=True)


def _desktop_check(ssh, root, desktop_dll, *, git):
    with socketserver.ThreadingTCPServer(('127.0.0.1', 0), stream_handler(ssh, root)) as relay, ssh.open_sftp() as sftp:
        relay.daemon_threads = True
        threading.Thread(target=relay.serve_forever, daemon=True).start()
        try:
            with sftp.open(root + '/login', 'rb') as login:
                payload = login.read(4096)
            sftp.remove(root + '/login')
            assert re.fullmatch(rb"[a-f0-9]{64}", payload) if git else len(payload) < 4096 and len(payload.split()) == 4
            port = str(relay.server_address[1])
            command = ['--git-build-live', 'http://127.0.0.1:' + port] if git else ['--linux-worker-preview-ssh', port]
            result = subprocess.run(['dotnet', str(desktop_dll), *command],
                                    input=payload + b'\n', capture_output=True, timeout=65)
            del payload
            if result.returncode or not result.stdout.startswith(b'PASS Desktop Git picker' if git else b'PASS Desktop SSH transport'):
                errors = re.findall(rb'\b[A-Za-z]+Exception\b|\w+\.cs:line \d+', result.stderr)
                raise RuntimeError('Desktop fixture failed: ' + str(errors[:8]))
            with sftp.open(root + '/desktop', 'wx'):
                pass
            for _ in range(100):
                try:
                    sftp.stat(root + '/desktop.verified')
                    print(result.stdout.decode().strip(), flush=True)
                    return
                except FileNotFoundError:
                    time.sleep(.1)
            raise RuntimeError('Missing desktop verification')
        except Exception:
            with sftp.open(root + '/abort', 'wx'):
                pass
            raise
        finally:
            relay.shutdown()


def exercise(ssh, root, desktop, adb, device, *, tablet_transport=None, publication=False, tunnels=False, proxy=False, squid=False, subscription=False, docker=False, firewall=False, firewall_defaults=None, firewall_reject=False, smb=False, database=False, subscription_recovery=False, profile=False, smb_removal=False, guardian_recovery=False, deployment_recovery=False, frpc_alert=False, docker_alert=False, docker_probe='network_inspect', nginx_binding='loopback'):
    if nginx_binding not in ('loopback', 'private', 'ula'):
        raise ValueError('Unknown native site binding')
    scenarios = {'ping': '--docker-ping-handoff', 'network_inspect': '--docker-alert-handoff',
                 'container_inspect': '--docker-container-handoff', 'image_inspect': '--docker-image-handoff',
                 'target_network_inspect': '--docker-target-network-handoff',
                 'volume_inspect': '--docker-volume-handoff'}
    if frpc_alert and (tablet_transport is None or desktop is None):
        raise ValueError("FRPC requires a pinned tablet and desktop observer")
    if docker_probe not in scenarios or (docker_probe != 'network_inspect' and not docker_alert):
        raise ValueError('Select a supported Docker alert probe')
    if firewall_reject and (not firewall or firewall_defaults is not None):
        raise ValueError("UFW reject requires a single rule handoff")
    if firewall_defaults is not None and (not firewall or firewall_defaults not in ('incoming', 'outgoing', 'incoming-reject', 'outgoing-reject')):
        raise ValueError("UFW defaults require a firewall scenario and direction")
    if smb_removal and not smb:
        raise ValueError("Samba removal requires the Samba scenario")
    if sum((nginx_binding != 'loopback', publication, tunnels, proxy, squid, subscription, docker, firewall, smb, database, subscription_recovery, profile, guardian_recovery, deployment_recovery, docker_alert, frpc_alert)) > 1:
        raise ValueError("Select one handoff scenario")
    if not re.fullmatch(r'/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+', root):
        raise ValueError('Invalid private fixture directory')
    if tablet_transport is not None:
        if (not adb or device is not None or type(tablet_transport) is not int or tablet_transport < 1
                or not (firewall or database or subscription_recovery or guardian_recovery or deployment_recovery or docker_alert or frpc_alert)):
            raise ValueError('Select one explicit tablet transport for firewall, database or mobile recovery')
        target = [str(adb), '-t', str(tablet_transport)]
    else:
        if (not database or adb is not None or device is not None) and (
                not adb or not re.fullmatch(r'emulator-[0-9]+', device or '')):
            raise ValueError('Use the dedicated emulator')
        target = [str(adb), '-s', device]
    package = 'app.relaxkonos.mobile.statelesscheck'
    if tablet_transport is not None:
        package += '.tablet'

    with ExitStack() as cleanup, ssh.open_sftp() as sftp, socketserver.ThreadingTCPServer(('127.0.0.1', 0), stream_handler(ssh, root)) as relay:
        relay.daemon_threads = True
        threading.Thread(target=relay.serve_forever, daemon=True).start()
        port = str(relay.server_address[1])
        def shell(command, data=None):
            return subprocess.run([*target, 'shell', '-T', command], input=data,
                                  capture_output=True, check=True, timeout=115).stdout

        def mark(step):
            with sftp.open(root + '/' + step, 'wx'):
                pass
        def verify(step):
            mark(step)
            for _ in range(200):
                try:
                    sftp.stat(root + '/' + step + '.verified')
                    return
                except FileNotFoundError:
                    time.sleep(.1)
            raise RuntimeError('Missing independent route evidence for ' + step)
        try:
            expected_model = tablet_model(target) if tablet_transport is not None else None

            def android_endpoint():
                if tablet_transport is None:
                    return port, ''
                return cleanup.enter_context(tablet_loopback(target, port, expected_model)), ' -e useTestLoopback true'

            pinned_tablet = tablet_transport is not None and (guardian_recovery or deployment_recovery or docker_alert or frpc_alert)
            if pinned_tablet:
                clients = runpy.run_path(str(Path(__file__).resolve().parents[1] / 'Deployment/linux_uninstall_clients.py'))
                clients['reserve_tablet'](cleanup)
                kind = ('frpc-alert' if frpc_alert else 'docker-alert' if docker_alert else
                        'guardian-recovery' if guardian_recovery else 'deployment-recovery')
                checked, _, runner, extras = clients['android_target'](tablet_transport, kind)
                if target != checked or runner != package + '.test/androidx.test.runner.AndroidJUnitRunner':
                    raise ValueError('Wrong tablet runner')
                directory, info = sftp.lstat(root), sftp.lstat(root + '/login')
                if (not stat.S_ISDIR(directory.st_mode) or stat.S_IMODE(directory.st_mode) != 0o700
                        or not stat.S_ISREG(info.st_mode) or stat.S_IMODE(info.st_mode) != 0o600
                        or info.st_uid != directory.st_uid or not 129 <= info.st_size <= (2796336 if deployment_recovery else 129)):
                    raise RuntimeError('Unsafe tablet handoff')
            with sftp.open(root + '/login', 'rb') as login:
                secret = login.read(info.st_size + 1) if pinned_tablet else login.read()
                if pinned_tablet and len(secret) != info.st_size:
                    raise RuntimeError('Tablet handoff changed')
            sftp.remove(root + '/login')
            if docker_alert or frpc_alert:
                probe = 'frpc' if frpc_alert else docker_probe
                scenario = '--frpc-alert-handoff' if frpc_alert else scenarios[docker_probe]
                pattern = rb'[0-9a-f]{64}\n[A-F0-9]{64}' if pinned_tablet else rb'[0-9a-f]{64}'
                if not re.fullmatch(pattern, secret):
                    raise RuntimeError('Invalid alert login')
                scheme = 'https' if pinned_tablet else 'http'
                if desktop is not None:
                    observer = cleanup.enter_context(subprocess.Popen(
                        [str(desktop), scenario, scheme + '://127.0.0.1:' + port + '/'],
                        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE))
                    cleanup.callback(observer.kill)
                    observer.stdin.write(secret + b'\n')
                    observer.stdin.flush()
                    ready = observer.stdout.readline().strip()
                    if not re.fullmatch(rb'verified [a-f0-9-]{36}', ready):
                        raise RuntimeError('Desktop failed to read open alert')
                    incident = str(uuid.UUID(ready.split()[1].decode()))
                    print('PASS desktop PAM and initial alert ' + incident, flush=True)
                android_port, options = android_endpoint()
                if pinned_tablet:
                    options = ' ' + ' '.join(extras)
                options += ' -e serviceProbe ' + probe
                prefix = "run-as " + package
                try:
                    shell(prefix + " sh -c 'umask 077; mkdir -p files; cat > files/service-alert'", secret)
                    del secret
                    result = shell("am instrument -w -e class app.relaxkonos.mobile.ui.manage.operations.ServiceAlertLiveTest"
                                   " -e serviceAlertPort " + android_port + options + " " + package +
                                   ".test/androidx.test.runner.AndroidJUnitRunner")
                    if b'OK (1 test)' not in result or b'FAILURES' in result:
                        frames = re.findall(rb'ServiceAlertLiveTest.kt:[0-9]+', result)
                        raise RuntimeError('Android alert test failed at ' + str(frames[:3]))
                    if desktop is not None:
                        output, _ = observer.communicate(b'refresh\n', timeout=25)
                        expected = 'PASS desktop observed Android acknowledgement and Core recovery ' + incident
                        if observer.returncode or output.strip() != expected.encode():
                            raise RuntimeError('Desktop failed to observe recovery, exit ' + str(observer.returncode))
                        print(expected, flush=True)
                    verify('android')
                    failure = 'FRPC disconnect' if frpc_alert else docker_probe + ' timeout'
                    print('PASS Android PAM, filtered ' + failure + ', acknowledgement, stale action rejected, '
                          'two events, automatic resolution and session invalidation', flush=True)
                    return
                finally:
                    shell(prefix + " rm -f files/service-alert")
            if guardian_recovery or deployment_recovery:
                android_port, instrument_options = android_endpoint()
                if pinned_tablet:
                    payload, _, pin = secret.rpartition(b'\n')
                    if not re.fullmatch(rb'[A-F0-9]{64}', pin):
                        raise RuntimeError('Missing recovery TLS pin')
                    instrument_options = ' ' + ' '.join(extras)
                else:
                    payload = secret
                if guardian_recovery:
                    if not re.fullmatch(b'[0-9a-f]{64}', payload):
                        raise RuntimeError('Invalid Guardian login')
                    test, param, name, limit = 'guardian.GuardianRecoveryLiveTest', 'guardianRecoveryPort', 'guardian-recovery', 256 * 1024
                else:
                    if not re.fullmatch(rb'[0-9a-f]{64}\n[A-Za-z0-9+/]{1,2796204}={0,2}', payload):
                        raise RuntimeError('Invalid deployment recovery input')
                    test, param, name, limit = 'deployments.DeploymentRecoveryLiveTest', 'deploymentRecoveryPort', 'deployment-recovery', 2 * 1024 * 1024
                del payload
                prefix = "run-as " + package
                try:
                    shell(prefix + f" sh -c 'umask 077; mkdir -p files; rm -f files/{name}-export files/{name}-taken; cat > files/{name}'", secret)
                    del secret
                    instrument = ("am instrument -w -e class app.relaxkonos.mobile.ui.manage." + test +
                                  " -e " + param + " " + android_port + instrument_options + " " + package +
                                  ".test/androidx.test.runner.AndroidJUnitRunner")
                    if deployment_recovery:
                        with concurrent.futures.ThreadPoolExecutor(1) as pool:
                            pending = pool.submit(shell, instrument)
                            while not pending.done():
                                if (name + '-export').encode() in shell(prefix + " ls files").splitlines():
                                    verify('takeover')
                                    shell(prefix + f" touch files/{name}-taken")
                                    break
                                time.sleep(.2)
                            result = pending.result()
                    else:
                        result = shell(instrument)
                    if b'OK (1 test)' not in result or b'FAILURES' in result:
                        frames = re.findall(rb'(?:Guardian|Deployment)RecoveryLiveTest.kt:[0-9]+', result)
                        raise RuntimeError('Android ' + name + ' failed at ' + str(frames[:3]))
                    backup = shell(prefix + " cat files/" + name + "-export")
                    assert 0 < len(backup) <= limit
                    with sftp.open(root + '/exported', 'wx') as dest:
                        dest.write(backup)
                    if pinned_tablet:
                        print('PASS Android', kind, 'verified the TLS leaf before login', flush=True)
                    if guardian_recovery:
                        print('PASS Android PAM, Guardian export, tamper, overwrite, restore, replay, logout and stale session', flush=True)
                    else:
                        print('PASS Android PAM, two revisions, mounts, replay, changed payload refused, re-export, Linux takeover, observer read, replay and export forbidden, logout', flush=True)
                    verify('android')
                finally:
                    shell(prefix + f" rm -f files/{name} files/{name}-export files/{name}-taken")
                return
            if subscription_recovery:
                android_port, instrument_options = android_endpoint()
                parts = secret.splitlines()
                assert len(parts) == 4 and re.fullmatch(b'[0-9a-f]{64}', parts[0])
                assert all(re.fullmatch(rb'[a-zA-Z0-9+/]{1,22528}={0,2}', item) for item in parts[1:])
                prefix = "run-as " + package
                try:
                    shell(prefix + " sh -c 'umask 077; mkdir -p files; rm -f files/subscription-recovery-export; "
                          "cat > files/subscription-recovery'", secret)
                    del secret, parts
                    result = shell("am instrument -w -e class app.relaxkonos.mobile.ui.manage.proxy.SubscriptionRecoveryLiveTest"
                                   " -e subscriptionRecoveryPort " + android_port + instrument_options + " " + package +
                                   ".test/androidx.test.runner.AndroidJUnitRunner")
                    if b'OK (1 test)' not in result or b'FAILURES' in result:
                        frames = re.findall(rb'SubscriptionRecoveryLiveTest.kt:[0-9]+', result)
                        raise RuntimeError('Android recovery failed at ' + str(frames[:3]))
                    backup = shell(prefix + " cat files/subscription-recovery-export")
                    assert 0 < len(backup) <= 16384
                    with sftp.open(root + '/exported', 'wx') as dest:
                        dest.write(backup)
                    verify('android')
                    print('PASS Android PAM, destination-only restore, duplicate refusal, re-export and logout', flush=True)
                finally:
                    shell(prefix + " rm -f files/subscription-recovery files/subscription-recovery-export")
                return
            assert re.fullmatch(b'[0-9a-f]{64}', secret)
            if database:
                test = subprocess.run([str(desktop), '--database-live', 'http://127.0.0.1:' + port + '/'],
                                      input=secret + b'\n', capture_output=True, timeout=85)
                if test.returncode or not test.stdout.startswith(b'PASS desktop observed both native SQL catalogs'):
                    raise RuntimeError('Desktop SQL observation failed, exit ' + str(test.returncode))
                if device is not None or tablet_transport is not None:
                    android_port, instrument_options = android_endpoint()
                    prefix = "run-as " + package
                    try:
                        shell(prefix + " sh -c 'umask 077; mkdir -p files; cat > files/database-handoff'", secret)
                        result = shell("am instrument -w -e class app.relaxkonos.mobile.ui.manage.database.DatabaseLiveTest"
                                       " -e databaseHandoffPort " + android_port + instrument_options + " " + package +
                                       ".test/androidx.test.runner.AndroidJUnitRunner")
                        if b'OK (1 test)' not in result or b'FAILURES' in result:
                            frames = re.findall(rb'DatabaseLiveTest.kt:[0-9]+', result)
                            raise RuntimeError('Android SQL observation failed at ' + str(frames[:3]))
                        print('PASS Android workspace observed both native SQL catalogs and cleared results after logout',
                              flush=True)
                    finally:
                        shell(prefix + " rm -f files/database-handoff")
                del secret
                verify('desktop')
                print(test.stdout.decode().strip(), flush=True)
                return
            scenario = '--smb-removal-live-handoff' if smb_removal else '--profile-live-handoff' if profile else '--smb-live-handoff' if smb else '--firewall-live-handoff' if firewall else '--docker-live-resolution' if docker else '--subscription-live-handoff' if subscription else '--squid-live-handoff' if squid else '--proxy-live-handoff' if proxy else '--tunnels-live-handoff' if tunnels else (
                '--nginx-live-publication' if publication else '--nginx-live-handoff')
            joint = nginx_binding != 'loopback'
            if joint:
                scenario = '--nginx-' + nginx_binding + '-handoff'
            if firewall_defaults:
                scenario = '--firewall-' + firewall_defaults + '-live-handoff'
            with subprocess.Popen([str(desktop), scenario, 'http://127.0.0.1:' + port + '/'],
                                  stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE) as proc:
                try:
                    proc.stdin.write(secret + b'\n')
                    proc.stdin.flush()
                    line = proc.stdout.readline().strip()
                    if not line.startswith(b'verified '):
                        # The client only reports the failed step and exception type.
                        error = proc.stderr.read(200).decode(errors='replace')
                        raise RuntimeError(error if re.fullmatch(r'Failed at [a-z ]+ \([A-Za-z]+\)\s*', error) else 'Desktop failed, exit ' + str(proc.wait(timeout=5)))
                    ids = [str(uuid.UUID(value.decode())).encode() for value in line.split()[1:]]
                    assert len(ids) == len(set(ids)) == (1 if profile or publication or tunnels or proxy or squid or subscription or docker or firewall or smb else 2)
                    verify('desktop')
                    print('PASS desktop verified ' + ('profile review' if profile else 'Samba removal' if smb_removal else 'Samba access change' if smb else 'UFW ' + firewall_defaults + ' defaults' if firewall_defaults else 'UFW rule creation' if firewall else 'Docker rename and resolution' if docker else 'subscription review' if subscription else 'Squid listener' if squid else 'proxy restart' if proxy else 'tunnel draft' if tunnels else 'publication' if publication else 'host, port and certificate' if joint else 'port and certificate'),
                          *(i.decode() for i in ids), flush=True)
                    # Do not hold a tablet mapping while the desktop is still applying its change.
                    android_port, instrument_options = android_endpoint()
                    if firewall:
                        cleanup.callback(shell, 'run-as ' + package + ' rm -f files/firewall-handoff '
                                         'files/firewall-handoff-updated files/firewall-handoff-next files/firewall-handoff-result')
                    filename = 'profile-handoff' if profile else 'smb-handoff' if smb else 'firewall-handoff' if firewall else 'docker-resolution' if docker else 'subscription-handoff' if subscription else 'squid-handoff' if squid else 'proxy-handoff' if proxy else 'tunnel-handoff' if tunnels else 'nginx-handoff'
                    shell("run-as " + package + " sh -c 'umask 077; mkdir -p files; cat > files/" + filename + "'",
                          b'\n'.join([secret, *ids]) + b'\n')
                    del secret
                    test = ('proxy.ProfileHandoffTest -e profileHandoffPort ' if profile else
                            'smb.SmbHandoffTest -e smbRemoveDefinition ' + str(smb_removal).lower() + ' -e smbHandoffPort ' if smb else
                            'firewall.FirewallHandoffTest -e firewallDefaults ' + firewall_defaults + ' -e firewallHandoffPort ' if firewall_defaults else
                            'firewall.FirewallHandoffTest -e firewallRuleAction reject -e firewallHandoffPort ' if firewall_reject else
                            'firewall.FirewallHandoffTest -e firewallHandoffPort ' if firewall else
                            'docker.DockerResolutionLiveTest -e dockerResolutionPort ' if docker else
                            'proxy.SubscriptionHandoffTest -e subscriptionHandoffPort ' if subscription else
                            'squid.SquidHandoffTest -e squidHandoffPort ' if squid else
                            'proxyserver.ProxyServerHandoffTest -e proxyHandoffPort ' if proxy else
                            'tunnels.TunnelHandoffTest -e tunnelHandoffPort ' if tunnels else
                            'websites.NativeNginxHandoffTest -e nginxPublication ' + str(publication).lower() + ' -e nginxBinding ' + nginx_binding + ' -e nginxHandoffPort ')
                    instrument = ('am instrument -w -e class app.relaxkonos.mobile.ui.manage.' + test + android_port + instrument_options +
                                  ' ' + package + '.test/androidx.test.runner.AndroidJUnitRunner')
                    if joint:
                        prefix = "run-as " + package
                        marker = "files/nginx-takeover"
                        clear = prefix + " rm -f " + marker + " files/nginx-revoked files/nginx-handoff"
                        cleanup.callback(shell, clear)
                        shell(prefix + " rm -f " + marker + " files/nginx-revoked")
                        with concurrent.futures.ThreadPoolExecutor(2) as pool:
                            pending = pool.submit(shell, instrument)
                            while not pending.done():
                                raw = shell(prefix + " sh -c 'if [ -s " + marker + " ]; then cat " + marker + "; fi'")
                                if raw == ids[0]:
                                    proc.stdin.write(b'takeover\n')
                                    proc.stdin.flush()
                                    try:
                                        answer = pool.submit(proc.stdout.readline).result(timeout=30)
                                    except concurrent.futures.TimeoutError:
                                        proc.kill()
                                        raise
                                    if answer.strip() != b'revoked':
                                        raise RuntimeError('Desktop revocation failed, exit ' + str(proc.poll()))
                                    print('PASS both desktop approvals denied before Android altered the configuration', flush=True)
                                    shell(prefix + " sh -c 'umask 077; cat > files/nginx-revoked'", raw)
                                    break
                                time.sleep(.2)
                            result = pending.result()
                    elif firewall and not firewall_defaults:
                        # The operator checks the live rule before approving a second, independent removal.
                        prefix = "run-as " + package
                        marker = "files/firewall-handoff-updated"
                        shell(prefix + " rm -f " + marker)
                        with concurrent.futures.ThreadPoolExecutor(1) as pool:
                            pending = pool.submit(shell, instrument)
                            update = None
                            while not pending.done():
                                raw = shell(prefix + " sh -c 'if [ -s " + marker + " ]; then cat " + marker + "; fi'")
                                if len(raw) == 36:
                                    update = str(uuid.UUID(raw.decode())).encode()
                                    assert update not in ids
                                    verify('android')
                                    shell(prefix + " sh -c 'umask 077; cat > files/firewall-handoff-next'", update)
                                    break
                                time.sleep(.25)
                            result = pending.result()
                    else:
                        result = shell(instrument)
                    if b'OK (1 test)' not in result:
                        for row in result.decode(errors='replace').splitlines():
                            row = row.strip()
                            if row.startswith(('java.lang.IllegalStateException:', 'androidx.compose.ui.test.ComposeTimeoutException:',
                                               'at app.relaxkonos.mobile.ui.manage.docker.DockerResolutionLiveTest',
                                               'at app.relaxkonos.mobile.ui.manage.proxy.SubscriptionHandoffTest',
                                               'at app.relaxkonos.mobile.ui.manage.proxy.ProfileHandoffTest',
                                               'at app.relaxkonos.mobile.ui.manage.smb.SmbHandoffTest',
                                               'at app.relaxkonos.mobile.ui.manage.firewall.FirewallHandoffTest',
                                               'at app.relaxkonos.mobile.ui.manage.squid.SquidHandoffTest',
                                               'at app.relaxkonos.mobile.ui.manage.proxyserver.ProxyServerHandoffTest',
                                               'at app.relaxkonos.mobile.ui.manage.tunnels.TunnelHandoffTest',
                                               'at app.relaxkonos.mobile.ui.manage.websites.NativeNginxHandoffTest')):
                                print(row[:160], flush=True)
                        raise RuntimeError('Android handoff failed')
                    if not firewall or firewall_defaults:
                        verify('android')
                    if docker:
                        result = shell("run-as " + package + " cat files/docker-resolution-result")
                        response = str(uuid.UUID(result.decode())).encode()
                        assert response not in ids
                        print('PASS Android PAM, Docker rename, Compose review and marker release', response.decode(), flush=True)
                    elif profile:
                        response = shell("run-as " + package + " cat files/profile-handoff-result")
                        assert re.fullmatch(b'uplan-[0-9a-f]{32}', response)
                        print('PASS Android PAM and verified profile removal receipt', response.decode(), flush=True)
                    elif subscription:
                        response = shell("run-as " + package + " cat files/subscription-handoff-result")
                        assert re.fullmatch(b'uplan-[0-9a-f]{32}', response)
                        print('PASS Android PAM, matching subscription removal receipt and retained profile', response.decode(), flush=True)
                    elif firewall:
                        result = shell("run-as " + package + " cat files/firewall-handoff-result")
                        operation = str(uuid.UUID(result.decode())).encode()
                        assert operation not in ids
                        if firewall_defaults:
                            print('PASS Android PAM, isolated receipt, UFW ' + firewall_defaults +
                                  ' defaults restored, stale facts rejected, journal clear', operation.decode(), flush=True)
                        else:
                            assert update and operation != update
                            print('PASS Android PAM, isolated receipt, UFW update, stale removal refused and verified removal',
                                  update.decode(), operation.decode(), flush=True)
                        response = b'handoff'
                    elif smb:
                        result = shell("run-as " + package + " cat files/smb-handoff-result")
                        operation = str(uuid.UUID(result.decode())).encode()
                        assert operation not in ids
                        print('PASS Android PAM, isolated SMB receipt, verified removal and marker release' if smb_removal else
                              'PASS Android PAM, isolated SMB receipt, verified read-only restore and marker release',
                              operation.decode(), flush=True)
                        response = b'handoff'
                    elif squid:
                        result = shell("run-as " + package + " cat files/squid-handoff-result")
                        operation = str(uuid.UUID(result.decode())).encode()
                        assert operation not in ids
                        print('PASS Android PAM, isolated receipt and verified Squid listener', operation.decode(), flush=True)
                        response = b'handoff'
                    elif proxy:
                        result = shell("run-as " + package + " cat files/proxy-handoff-result")
                        response = str(uuid.UUID(result.decode())).encode()
                        assert response not in ids
                        print('PASS Android PAM, desktop receipt, export restrictions and restart', response.decode(), flush=True)
                    elif tunnels:
                        print('PASS Android PAM, port update, stale editor rejection, rotation, Compose cancel, pause, definition and profile deletion, selection reset', flush=True)
                        response = b'handoff'
                    elif publication:
                        result = shell("run-as " + package + " cat files/nginx-withdrawal")
                        withdrawal = str(uuid.UUID(result.decode())).encode()
                        assert withdrawal not in ids
                        print('PASS Android PAM, desktop receipt and managed withdrawal', withdrawal.decode(), flush=True)
                        response = withdrawal
                    else:
                        print('PASS Android PAM, both desktop receipts, Compose certificate and joint name and port restore' if joint else
                              'PASS Android PAM, both desktop receipts, Compose certificate and port changes and TLS checks', flush=True)
                        response = b'handoff'
                    output, error = proc.communicate(response + b'\n', timeout=45)
                    if proc.returncode or not output.startswith(b'PASS desktop observed'):
                        raise RuntimeError('Desktop observer check failed, exit ' + str(proc.returncode))
                    print(output.decode().strip(), flush=True)
                    verify('handoff')
                finally:
                    if proc.poll() is None:
                        proc.kill()
                        proc.wait()
        except Exception:
            mark('abort')
            raise
        finally:
            relay.shutdown()
