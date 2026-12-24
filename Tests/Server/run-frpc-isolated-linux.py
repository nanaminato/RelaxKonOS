"""Run in an empty root-private staging directory with the test DLLs and
helper/RelaxKonOS.PrivilegedHelper. Uses the installed managed release. Never
selects an existing client, changes its config, or uninstalls the component.
"""
import hashlib
import json
import os
from pathlib import Path
import pwd
import secrets
import socket
import subprocess
import threading
import time
import uuid

os.umask(0o077)
root = Path.cwd()
if os.geteuid() != 0 or root.stat().st_uid != 0 or root.stat().st_mode & 0o077:
    raise RuntimeError("Private staging directory required")
base = Path("/var/lib/relaxkonos-components/frp")
version = base / "versions/v0.71.0"
account = pwd.getpwnam("relaxkonos-frp")
if account.pw_uid == 0:
    raise RuntimeError("Expected unprivileged runtime identity")
integrity = json.loads((version / ".helper-integrity.json").read_text())
for name in ("frpc", "frps"):
    binary = version / name
    if binary.resolve() != binary or binary.stat().st_uid != 0 or binary.stat().st_mode & 0o022:
        raise RuntimeError("Unexpected release ownership")
    with binary.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest().upper() != integrity[name]:
            raise RuntimeError("Release integrity mismatch")
target = uuid.uuid4().hex
service = "relaxkonos-frpc-" + target + ".service"
unit = Path("/etc/systemd/system") / service
folder = base / "instances" / ("frpc-" + target)
if any(path.resolve() != path or os.path.lexists(path) for path in (unit, folder, root / "target")):
    raise RuntimeError("Existing target")
(root / "target").write_text(target)
(root / "scope").write_bytes(secrets.token_bytes(32))
token = secrets.token_hex(32)
(root / "auth").write_text(token)
ipc = root / "ipc/helper.sock"
(root / "helper.json").write_text(json.dumps(dict(socketPath=str(ipc), socketGroupId=0, allowedUids=[0])))


def listen():
    sock = socket.socket()
    sock.bind(("127.0.0.1", 0))
    sock.listen()
    return sock


def respond(sock, label):
    while True:
        conn, _ = sock.accept()
        with conn:
            conn.settimeout(3)
            try:
                conn.sendall(label + conn.recv(128))
            except OSError:
                pass


def check_flow(port, label):
    for _ in range(50):
        challenge = secrets.token_bytes(32)
        try:
            with socket.create_connection(("127.0.0.1", port), timeout=1) as stream:
                stream.sendall(challenge)
                if stream.recv(128) == label + challenge:
                    return
        except OSError:
            pass
        time.sleep(.2)
    raise RuntimeError("No correlated tunnel reply")


def stop(proc):
    if proc and proc.poll() is None:
        proc.terminate()
        try:
            proc.wait(5)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()


def cleanup():
    if unit.is_symlink() or folder.is_symlink() or folder.resolve() != folder:
        raise RuntimeError("Unexpected target link")
    if unit.exists():
        if f"ExecStart={version}/frpc -c {folder}/active.toml\n" not in unit.read_text():
            raise RuntimeError("Unexpected test unit")
        subprocess.run(["systemctl", "disable", "--now", service], check=True)
        unit.unlink()
        subprocess.run(["systemctl", "daemon-reload"], check=True)
    if folder.exists():
        for file in folder.iterdir():
            if file.name not in ("instance.json", "active.toml", "candidate.toml") or file.is_symlink():
                raise RuntimeError("Unexpected test data")
            file.unlink()
        folder.rmdir()
    if subprocess.run(["systemctl", "is-active", "--quiet", service]).returncode == 0:
        raise RuntimeError("Test service still running")
    print("PASS removed only the temporary systemd client and its configuration", flush=True)


origin_a, origin_b, ctl, tunnel = (listen() for _ in range(4))
control, remote = ctl.getsockname()[1], tunnel.getsockname()[1]
frps_dir = root / "loopback"
frps_dir.mkdir()
config = frps_dir / "frps.toml"
config.write_text(f'''bindAddr = "127.0.0.1"
proxyBindAddr = "127.0.0.1"
bindPort = {control}
allowPorts = [{{ single = {remote} }}]
[auth]
method = "token"
token = "{token}"
''')
for path in (config, frps_dir):
    os.chown(path, 0, account.pw_gid)
    path.chmod(0o640 if path == config else 0o750)
helper = frps = None
try:
    helper = subprocess.Popen(["helper/RelaxKonOS.PrivilegedHelper", "--linux-service", "--config", str(root / "helper.json")],
                              stdout=subprocess.DEVNULL, stderr=open("helper.log", "wb"))
    for _ in range(100):
        if ipc.is_socket() or helper.poll() is not None:
            break
        time.sleep(.05)
    if not ipc.is_socket():
        raise RuntimeError("Private Helper did not start")
    ctl.close()
    frps = subprocess.Popen([version / "frps", "-c", "frps.toml"], cwd=frps_dir, user=account.pw_uid,
                            group=account.pw_gid, extra_groups=[], env={"PATH": "/usr/bin:/bin"},
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(.6)
    if frps.poll() is not None:
        raise RuntimeError("Loopback frps did not start")
    tunnel.close()
    previous = None
    for origin, label in ((origin_a, b"A"), (origin_b, b"B")):
        threading.Thread(target=respond, args=(origin, label), daemon=True).start()
        subprocess.run(["dotnet", "RelaxKonOS.Server.Tests.dll", "--frpc-linux-live", target, str(control),
                        str(origin.getsockname()[1]), str(remote)], check=True, timeout=55)
        assert subprocess.run(["systemctl", "is-active", "--quiet", service]).returncode == 0
        generation = subprocess.check_output(["systemctl", "show", service, "-p", "InvocationID", "--value"]).strip()
        if not generation or previous == generation:
            raise RuntimeError("Service generation unchanged")
        previous = generation
        check_flow(remote, label)
        print("PASS independent client after caller exit, correlated TCP origin", label.decode(), flush=True)
    stop(helper)
    check_flow(remote, b"B")
    print("PASS independent client forwards after the private Helper stops", flush=True)
finally:
    stop(helper)
    stop(frps)
    cleanup()
