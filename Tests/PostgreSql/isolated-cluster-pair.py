"""Run physical and logical transfer tests in two disposable, offline Docker Desktop containers."""
import hashlib
from pathlib import Path
import os
import re
import subprocess
import sys
import uuid


if not __debug__ or len(sys.argv) != 4 or sys.argv[3] not in ("physical", "logical", "mysql") or os.getenv("DOCKER_HOST"):
    raise SystemExit("Use isolated-cluster-pair.py <local fixture image> <self-contained linux-x64 server directory> physical|logical|mysql")
image = sys.argv[1]
server = Path(sys.argv[2]).resolve(strict=True)
assert (server / "RelaxKonOS.Server").is_file()
mysql = sys.argv[3] == "mysql"
physical = sys.argv[3] != "logical"
test = Path(__file__).resolve().with_name("cluster-transfer.py" if physical else "portable-transfer.py")
if mysql:
    test = test.parent.parent / "MySql" / "cluster-transfer.py"
assert subprocess.check_output(["docker", "context", "inspect", "--format", "{{.Endpoints.docker.Host}}"]).strip() in (
    b"npipe:////./pipe/dockerDesktopLinuxEngine", b"unix:///var/run/docker.sock")
ids = []
uid = 1654 if mysql else 999
user = ["--user", f"{uid}:{uid}", "--workdir", "/fixture"]
python = ["/opt/harness-lib/ld-linux-x86-64.so.2", "--library-path",
          "/opt/harness-lib:/usr/local/lib", "/usr/local/bin/python3.12", "-IBu"]
if mysql:
    python = ["python3", "-IBu"]


def launch():
    machine = uuid.uuid4().hex
    instance = subprocess.check_output([
        "docker", "run", "--rm", "--detach", "--pull", "never", "--network", "none", "--user", "0",
        "--tmpfs", f"/fixture:rw,exec,nosuid,nodev,mode=0700,uid={uid},gid={uid},size=1600m",
        "--mount", f"type=bind,src={server},dst=/candidate,readonly",
        "--mount", f"type=bind,src={test},dst=/check.py,readonly",
        "--entrypoint", "/bin/sh", image, "-ec",
        'echo "$1" > /etc/machine-id; exec sleep 2400', "sh", machine
    ], text=True).strip()
    assert re.fullmatch("[a-f0-9]{64}", instance)
    ids.append(instance)
    subprocess.run(["docker", "exec", *user, instance, "sh", "-ec",
                    "cp -R /candidate server; chmod u+x server/RelaxKonOS.Server; test -x server/RelaxKonOS.Server"],
                   check=True, timeout=180)
    return instance, hashlib.sha256(machine.encode()).hexdigest().upper()


def run(instance, *args):
    if mysql:
        args += ("/usr",)
    result = subprocess.run(["docker", "exec", *user, instance, *python, "/check.py", *args],
                            check=True, timeout=1200, stdout=subprocess.PIPE if args == ("prepare",) else None)
    if result.stdout:
        return result.stdout.decode("ascii").strip()


def deliver(name, prefix):
    # Stream through separate anonymous pipes. Never mount a shared data/secret directory.
    with subprocess.Popen(["docker", "exec", *user, source, "cat", prefix + name], stdout=subprocess.PIPE) as read:
        subprocess.run(["docker", "exec", "-i", *user, target, "sh", "-ec",
                        'umask 077; set -C; cat > "$1"', "sh", name], stdin=read.stdout, check=True, timeout=180)
        assert read.wait(timeout=10) == 0


try:
    source, sender = launch()
    target, recipient = launch()
    assert sender != recipient
    if physical:
        run(source, "export", recipient)
        files = ("cluster.bin", "arguments.json", "key")
        if mysql:
            files += ("original.id", "admin.cnf")
    else:
        endpoint = run(target, "prepare")
        assert re.fullmatch(r"[0-9]+/[0-9]+/[0-9]+/postgres/rktarget", endpoint)
        run(source, "send", endpoint)
        files = ("bundle.json", "args", "key")
    prefix = "" if physical else "source/"
    for item in files:
        deliver(item, prefix)
    for instance, path in ((source, prefix + files[0]), (target, files[0])):
        digest = subprocess.check_output(["docker", "exec", *user, instance, "sha256sum", path]).split()[0]
        if instance == source:
            original = digest
        else:
            assert original == digest
    subprocess.run(["docker", "stop", "-t", "1", source], check=True, stdout=subprocess.DEVNULL)
    ids.remove(source)
    print("PASS source retired before target recovery", flush=True)
    if physical:
        run(target, "restore", sender)
    else:
        run(target, "receive")
        run(target, "verify")
finally:
    for instance in ids:
        subprocess.run(["docker", "stop", "-t", "1", instance], check=True, stdout=subprocess.DEVNULL)
