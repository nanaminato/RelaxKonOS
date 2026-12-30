"""Check live, independent FRP services through a complete system uninstall and reinstall."""
import hashlib
import json
from pathlib import Path
import re
import secrets
import socket
import subprocess
import time


def verify(program, data, identity, pid, remove, install):
    assert {name for _, name in socket.if_nameindex()} == {'lo'}
    base = Path('/var/lib/relaxkonos-components')
    root = base / 'frp'
    assert not root.exists() and not list(base.glob('frp-retained-*'))

    def invoke(action):
        result = subprocess.run(['/opt/frp/IndependentServices.Acceptance', action, '--confirm-isolated-host'],
                                capture_output=True, timeout=80, text=True)
        assert result.returncode == 0, (action, result.returncode, re.findall(r'ManagedRuntime/\w+/\w+: \w+', result.stderr))

    def configs(directory):
        return {key: hashlib.sha256((directory/'instances'/key/'active.toml').read_bytes()).digest() for key in keys}

    def probe():
        for port in (19090, 19091):
            for attempt in range(20):
                try:
                    with socket.create_connection(('127.0.0.1', port), 1) as client:
                        challenge = secrets.token_bytes(24)
                        client.sendall(challenge)
                        with listener.accept()[0] as endpoint:
                            endpoint.settimeout(1)
                            assert endpoint.recv(24, socket.MSG_WAITALL) == challenge
                            endpoint.sendall(challenge[::-1])
                        assert client.recv(24, socket.MSG_WAITALL) == challenge[::-1]
                    break
                except OSError:
                    if attempt == 19:
                        raise
                    time.sleep(.2)
        assert pids == [pid(key) for key in keys] and configs(root) == initial

    audit = Path('/var/lib/relaxkonos-deployment/component-cleanup.json')

    def receipt(component):
        assert audit.read_bytes() == (data/'server/deployment/component-cleanup.json').read_bytes()
        result = json.loads(audit.read_bytes())
        row, = result['Components']
        assert result['Succeeded'] and row['Succeeded'] and row['Component'] == component
        execution = result['Execution']
        assert execution['planId'] == result['OperationId'] and execution['succeeded']
        assert [(step['stage'], step['targetId'], step['status']) for step in execution['completed'][3:]] == [
            (stage, component, 'Completed') for stage in ('ProcessExplicitComponents', 'VerifyComponentReceipts')]

    with socket.socket() as listener:
        listener.bind(('127.0.0.1', 19999))
        listener.settimeout(1)
        listener.listen()
        invoke('setup-frp')
        keys = sorted(p.name for p in (root/'instances').iterdir())
        assert len(keys) == 3 and keys[-1] == 'frps' and all(
            re.fullmatch(r'frpc-[a-f0-9]{32}', key) for key in keys[:2])
        pids = [pid(key) for key in keys]
        assert all(pids) and len(set(pids)) == 3
        initial = configs(root)
        probe()
        invoke('status')
        print('PASS production Helper started FRPS and two connected FRPC instances with loopback traffic')
        remove('--remove-components', 'mihomo')
        assert not program.exists() and not any(pid(name) for name in ('server', 'guardian', 'privileged-helper'))
        receipt('mihomo')
        probe()
        print('PASS unrelated Mihomo check and platform removal preserved both tunnels, three PIDs and configurations')
        assert install() == identity
        invoke('status')
        probe()
        print('PASS same identity reinstall observed independent FRP services without restarting them')
        remove('--remove-data')
        assert not program.exists() and not data.exists() and not any(
            pid(name) for name in ('server', 'guardian', 'privileged-helper'))
        probe()
        fresh = install()
        assert fresh != identity
        invoke('status')
        probe()
        print('PASS platform purge preserved both tunnels, fresh installation rediscovered the same three processes')
        remove('--remove-components', 'frp', installation=fresh)
        receipt('frp')
        assert not program.exists() and not root.exists() and not (base/'frp-removal.json').exists()
        archive, = base.glob('frp-retained-*')
        assert archive.stat().st_mode & 0o777 == 0o700 and (archive/'completed.json').is_file()
        assert configs(archive/'payload') == initial
        for key in keys:
            assert not pid(key) and not (Path('/etc/systemd/system')/f'relaxkonos-{key}.service').exists()
        for name in ['frpc', 'frps']:
            assert not (archive/'payload/versions/v0.71.0'/name).exists()
        print('PASS explicit FRP receipt, three units and programs removed, three private configurations retained')
        assert install() == fresh
        remove('--remove-data', installation=fresh)
        assert not program.exists() and not data.exists() and configs(archive/'payload') == initial
        print('PASS LinuxSystem running FRP selective uninstall and cleanup')
