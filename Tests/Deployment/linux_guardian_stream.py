"""Two private network namespaces, a published Core/Agent and the production desktop stream."""
import hashlib
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import tarfile
import time


def run(*args):
    return subprocess.check_output(args, timeout=10, text=True)


def install_personal(bundle):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    home = Path('/home/rktest')
    state = home / 'state/relaxkonos'
    data = home / 'data/relaxkonos'
    guardian = data / 'guardian'
    assert home.stat().st_uid == 1100 and not state.exists() and not data.exists()
    env = dict(PATH='/usr/sbin:/usr/bin:/sbin:/bin', USER='rktest', LOGNAME='rktest', HOME=str(home),
               XDG_CONFIG_HOME=str(home / 'config'), XDG_STATE_HOME=str(home / 'state'),
               XDG_CACHE_HOME=str(home / 'cache'), XDG_DATA_HOME=str(home / 'data'))

    def engine(*args):
        result = subprocess.run([bundle / 'deployment/user/relaxkon', *args], env=env, cwd=home,
                                user=1100, group=1100, extra_groups=[], capture_output=True, timeout=100)
        assert result.returncode == 0, ('LinuxUser', args[0], result.returncode)

    def pid(name):
        directory, binary = {
            'server': (state, data / 'server/current/server/RelaxKonOS.Server'),
            'guardian': (guardian, guardian / 'program/RelaxKonOS.Guardian.Agent')
        }[name]
        process = int((directory / 'run' / (name + '.pid')).read_text())
        proc = Path(f'/proc/{process}')
        assert process > 1 and proc.stat().st_uid == 1100 and (proc/'exe').samefile(binary)
        stamp = (directory / 'run' / (name + '.starttime')).read_bytes().strip()
        assert stamp == (proc/'stat').read_bytes().rsplit(b') ', 1)[1].split()[19]
        return process

    engine('install', '--bundle', str(bundle), '--port', '5000', '--guardian-enabled', 'true')
    engine('configure', '--network', 'lan')
    record = json.loads((state/'install-state.json').read_bytes())
    assert record['mode'] == 'user' and record['guardianEnabled'] and record['listenUrl'] == 'http://0.0.0.0:5000'
    core, agent = pid('server'), pid('guardian')
    print('PASS LinuxUser launcher, LAN configuration and both original processes owned by UID 1100')

    def purge():
        assert pid('server') == core and pid('guardian') == agent
        engine('uninstall', '--delete-data', '--confirm-delete-data')
        assert not state.exists() and not guardian.exists() and not (data/'server').exists()
        assert all(not Path(f'/proc/{p}/exe').exists() for p in (core, agent))

    scope = hashlib.sha256(os.fsencode(state)).hexdigest()[:24]
    return pid, 'relaxkonos-guardian-1100-' + scope, (guardian/'ipc.secret').read_text().strip(), purge


def exercise(request, pid):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert {name for _, name in socket.if_nameindex()} == {'lo'}
    assert 'rktest:!:' in Path('/etc/shadow').read_text()
    password = secrets.token_hex(32)
    subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=10)
    folder = Path('/opt/peer')
    folder.mkdir()
    with tarfile.open('/opt/peer.tgz') as bundle:
        for item in bundle:
            assert item.isfile() and Path(item.name).name == item.name and item.name.endswith(('.dll', '.json'))
            bundle.extract(item, folder, filter='data')
    for name in ('RelaxKonOS.Client.dll', 'RelaxKonOS.WindowPreviews.Tests.dll'):
        print('INFO', name, hashlib.sha256((folder/name).read_bytes()).hexdigest())
    core, agent = pid('server'), pid('guardian')
    assert core and agent
    with subprocess.Popen(['unshare', '--net', 'sleep', '200']) as peer:
        try:
            ns = Path(f'/proc/{peer.pid}/ns/net')
            for _ in range(100):
                if not ns.samefile('/proc/self/ns/net'):
                    break
                time.sleep(.05)
            assert peer.poll() is None and not ns.samefile('/proc/self/ns/net')
            enter = ['nsenter', '--net=' + str(ns)]
            run('ip', 'link', 'add', 'rkcore', 'type', 'veth', 'peer', 'name', 'rkpeer')
            run('ip', 'link', 'set', 'rkpeer', 'netns', str(peer.pid))
            run('ip', 'addr', 'add', '10.87.7.1/30', 'dev', 'rkcore')
            run('ip', 'link', 'set', 'rkcore', 'up')
            run(*enter, 'ip', 'addr', 'add', '10.87.7.2/30', 'dev', 'rkpeer')
            run(*enter, 'ip', 'link', 'set', 'lo', 'up')
            run(*enter, 'ip', 'link', 'set', 'rkpeer', 'up')
            assert not run('ip', 'route', 'show', 'default') and not run(*enter, 'ip', 'route', 'show', 'default')
            print('PASS private veth pair 10.87.7.1 and 10.87.7.2, separate namespaces without default routes')
            probe(request, enter, password)
            assert pid('server') == core and pid('guardian') == agent
            print('PASS original Core and Guardian PIDs survived link loss and session revocation')
        finally:
            peer.terminate()


def probe(request, enter, password):
    key = 'network-probe'
    marker = Path('/home/rktest/marker')
    marker.write_text('before-link-down')
    script = """import time
from pathlib import Path
last = None
while True:
    current = Path('marker').read_text()
    if current and current != last:
        print(current, flush=True)
        last = current
    time.sleep(.1)
"""
    request('upsert', definition=dict(id=key, name='Network probe', enabledOnBoot=False,
            executablePath='/usr/bin/python3', workingDirectory='/home/rktest', runAs='rktest',
            runAsIdentity='1100', arguments=['-c', script]))
    request('start', workloadId=key)
    with subprocess.Popen([*enter, 'runuser', '-u', 'rktest', '--', 'env', '-i', 'HOME=/home/rktest',
                           'PATH=/usr/bin:/bin', 'DOTNET_NOLOGO=1', 'DOTNET_CLI_TELEMETRY_OPTOUT=1',
                           'dotnet', '/opt/peer/RelaxKonOS.WindowPreviews.Tests.dll', '--guardian-linux-live'],
                          cwd='/home/rktest', text=True, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as client:
        try:
            client.stdin.write(password + '\n')
            client.stdin.close()

            def expect(name):
                for line in client.stdout:
                    if line.startswith(('PASS ', 'STOP ')):
                        print(line.strip())
                    if line.strip() == 'READY ' + name:
                        return
                raise AssertionError('Client exited before ' + name)

            def ports():
                sockets = run('ss', '-Hnt', 'state', 'established', 'sport', '=', ':5000')
                return {int(s.split()[-1].split(':')[-1]) for s in sockets.splitlines() if '10.87.7.2:' in s}

            expect('subscribed')
            original = ports()
            assert original
            run(*enter, 'ip', 'link', 'set', 'rkpeer', 'down')
            assert 'state DOWN' in run(*enter, 'ip', 'link', 'show', 'dev', 'rkpeer')
            assert not run(*enter, 'ip', 'route', 'show', '10.87.7.0/30')
            marker.write_text('during-outage')
            # The SignalR peer timeout is 30s. Keep the link down through the first retries.
            time.sleep(36)
            assert client.poll() is None
            logs = request('logs', workloadId=key)['logs']
            assert any(line['message'] == 'during-outage' for line in logs)
            assert 'state DOWN' in run(*enter, 'ip', 'link', 'show', 'dev', 'rkpeer')
            print('PASS Agent captured the new marker while the peer link was still down')
            run(*enter, 'ip', 'link', 'set', 'rkpeer', 'up')
            expect('reconnected')
            current = ports()
            assert current - original
            print('PASS peer link down for 36s, new TCP connection after link up', sorted(original), sorted(current))
            marker.write_text('after-reconnect')
            expect('revoked')
            marker.write_text('after-revocation')
            for line in client.stdout:
                if line.startswith(('PASS ', 'STOP ')):
                    print(line.strip())
            assert client.wait(timeout=10) == 0
        finally:
            if client.poll() is None:
                client.terminate()
    request('delete', workloadId=key)
