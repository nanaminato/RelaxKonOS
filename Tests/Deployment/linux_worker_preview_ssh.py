"""Run only in the LinuxSystem boot with a private network and disposable host identity."""
import base64
import os
from pathlib import Path
import runpy
import socket
import subprocess
import sys
import time


def serve(identity, version):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert {item[1] for item in socket.if_nameindex()} == {'lo'}
    assert os.getuid() == 0 and Path('/opt/test-docker-watch').is_file()
    root = Path('/opt/preview-ssh')
    root.mkdir(mode=0o700)
    Path('/run/sshd').mkdir(mode=0o755, exist_ok=True)
    for key in ('host', 'client'):
        subprocess.run(['/usr/bin/ssh-keygen', '-q', '-t', 'ed25519', '-N', '', '-f', root/key], check=True)
    pin = subprocess.check_output(['/usr/bin/ssh-keygen', '-lf', root/'host.pub'], text=True).split()[1]
    public = (root/'client.pub').read_text()
    private = base64.b64encode((root/'client').read_bytes()).decode('ascii')
    (root/'client').unlink()
    (root/'allowed').write_text('restrict,command="/usr/bin/python3 -IBS /opt/linux_worker_preview_ssh.py" ' + public)
    (root/'config').write_text("""ListenAddress 127.0.0.1
Port 15514
HostKey /opt/preview-ssh/host
AuthorizedKeysFile /opt/preview-ssh/allowed
PidFile /opt/preview-ssh/daemon.pid
PermitRootLogin forced-commands-only
AuthenticationMethods publickey
PasswordAuthentication no
KbdInteractiveAuthentication no
PermitTTY no
DisableForwarding yes
UsePAM no
""")
    daemon = subprocess.Popen(['/usr/sbin/sshd', '-D', '-e', '-f', root/'config'])
    try:
        for _ in range(100):
            assert daemon.poll() is None
            if (root/'daemon.pid').is_file():
                break
            time.sleep(.1)
        assert int((root/'daemon.pid').read_text()) == daemon.pid

        def completed(stage):
            assert stage == 'desktop' and daemon.poll() is None
            print('PASS two client previews through isolated pinned OpenSSH', flush=True)

        runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](
            ' '.join([identity, version, pin, private]), completed, by_stage=True, desktop_only=True)
    finally:
        daemon.terminate()
        daemon.wait(timeout=10)


if __name__ == '__main__':
    # The disposable key cannot run arbitrary commands, start a shell or transfer files.
    source = Path('/opt/LinuxUninstallFacts.py').read_text(encoding='utf-8-sig')
    expected = "/usr/bin/python3 -I -B -S -c '" + source.replace("'", "'\\''") + "'"
    if os.environ.get('SSH_ORIGINAL_COMMAND') != expected:
        sys.exit(64)
    os.execv('/usr/bin/python3', ['python3', '-I', '-B', '-S', '-c', source])
