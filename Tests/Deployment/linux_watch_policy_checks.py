"""Linux root inside an isolated test container. Use only temporary files and no systemd."""
import base64
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import uuid

bundle = Path(sys.argv[1])
deployment = bundle / "deployment"
engine = deployment / "linux/install-relaxkonos-services.sh"
source = engine.read_text()
bootstrap = (deployment / "bootstrap/install-relaxkonos.sh").read_text()
uninstall = (deployment / "bootstrap/uninstall-relaxkonos.sh").read_text()
verify = deployment / "verify-release-inventory.py"
inventory = runpy.run_path(str(verify))
server = bundle / "payload/linux/server"
assert os.getuid() == 0
assert inventory["verify"](bundle, "server", "linux-x64")
assert bootstrap.index("check_system_workers || exit 65") < bootstrap.index('    publish_payload "$BUNDLE_PATH"')


def section(script, start, end):
    i = script.index(start)
    return script[i:script.index(end, i)]


switches = ["EventAlerts__Docker" + name + "ProbeEnabled=true" for name in (
    "Service", "Api", "Inventory", "Ping", "Version", "NetworkInspect", "ContainerList",
    "ImageList", "NetworkList", "VolumeList")]
policy = switches + ["EventAlerts__Enabled=true", "EventAlerts__DockerSampleSeconds=5",
    "EventAlerts__DockerStoppedSamples=10", "EventAlerts__DockerVolumeInspectName=private-fixture",
    "EventAlerts__DockerImageInspectId=sha256:" + "b" * 64, "EventAlerts__TunnelSampleSeconds=60",
    "EventAlerts__TunnelDefinitionId=" + str(uuid.uuid4()), "EventAlerts__TunnelServiceId=" + str(uuid.uuid4())]
policy += ["EventAlerts__Docker" + name + "Id=" + "a" * 64 for name in
           ("ContainerInspect", "ContainerStats", "ContainerLogs", "TargetNetworkInspect")]
identity = ["Jwt__Secret=" + base64.b64encode(os.urandom(48)).decode(),
            "Observability__InstanceId=" + str(uuid.uuid4()),
            "Observability__AuditHmacKey=" + base64.b64encode(os.urandom(48)).decode()]

with tempfile.TemporaryDirectory() as temp:
    root = Path(temp)
    etc = root / "etc"
    env = etc / "relaxkonos/server.env"
    env.parent.mkdir(parents=True)
    retained = root / "data/deployment/server.env"
    retained.parent.mkdir(parents=True)
    harness = root / "deployment/linux/activate"
    harness.parent.mkdir(parents=True)
    shutil.copyfile(verify, root / "deployment" / verify.name)
    script = """set -euo pipefail
DATA_ROOT=$PWD/data
GUARDIAN_ENABLED=false
SECRET=
SERVER_EXECUTABLE=$PWD/server
MANAGED_CERTIFICATE_DATA=$PWD/certs
COMPOSE_DATA=$PWD/compose
PRIVILEGED_HELPER=$PWD/helper
CERTIFICATE_MODE=none
RESET_WATCH_POLICY=false
ACTION=$1
retained_id=$2
arguments=()
""" + section(bootstrap, '  if [[ "$ACTION" == install && -n "${retained_id:-}"', '  [[ -n "$FILE_ROOTS_FILE"') + """
set -- "${arguments[@]}"
if [[ $# != 0 ]]; then
  case "$1" in
""" + section(source, '    --reset-watch-policy)', '    --file-access)') + """
    *) exit 91 ;;
  esac
fi
""" + section(source, 'SERVER_DATA="$DATA_ROOT/server"', 'if ! id -u "$SERVICE_USER"') + section(
        source, 'JWT_SECRET=\n', '# The absent Guardian') + section(
        source, 'server_env="$(mktemp ', '# This is a Helper policy')
    harness.write_text(script.replace("/etc/relaxkonos", str(env.parent)))

    def write(lines):
        env.write_text("\n".join(identity + lines) + "\n")
        env.chmod(0o600)

    def invoke(action, code=0, fail_move=False):
        prefix = 'mv() { return 98; }\n' if fail_move else ''
        attempt = harness.with_name("test")
        attempt.write_text(prefix + harness.read_text())
        result = subprocess.run(["bash", str(attempt), action, "reinstall" if action == "install" else ""],
                                cwd=root, capture_output=True, timeout=10)
        assert result.returncode == code, (action, result.returncode)
        assert not any(value.encode() in result.stdout + result.stderr for value in
                       ["private-fixture", *[line.split("=", 1)[1] for line in identity]])
        assert not list(env.parent.glob("server.env.*"))

    def check(expected):
        assert env.stat().st_mode & 0o777 == 0o600
        lines = env.read_text().splitlines()
        assert all(lines.count(key) == 1 for key in identity)
        assert [s for s in lines if s.startswith("EventAlerts__") and
                not s.startswith("EventAlerts__DatabasePath=")] == expected
        assert not any("ForeignSetting" in line for line in lines)

    write(policy + ["ForeignSetting=omit"])
    for action in ("upgrade", "repair", "configure", "rollback"):
        inventory["check_system_workers"](server, engine, etc)
        before = env.stat()
        invoke(action)
        assert not os.path.samestat(before, env.stat())
        check(policy)
    print("PASS published installer kept 22 typed monitoring settings and original identity across four maintenance actions.")
    disabled = ["EventAlerts__Enabled=false", "EventAlerts__DockerVolumeListProbeEnabled=false"]
    write(disabled)
    invoke("configure")
    check(disabled)
    before = env.read_bytes()
    invoke("repair", 98, fail_move=True)
    assert env.read_bytes() == before
    print("PASS disabled settings preserved, failed publication kept prior file and removed temporary output.")

    for line in ("DockerContainerListProbeEnabled=1", "DockerVolumeListProbeEnabled=True",
                 "DockerImageInspectId=bad", "DockerSampleSeconds=4", "DockerStoppedSamples=11",
                 "DockerHost=tcp://private-fixture", "DockerVolumeInspectName=../private-fixture",
                 "TunnelServiceId=" + str(uuid.uuid4()), "TunnelSampleSeconds=61", "DockerApiProbeEnabled=true\n" + switches[1],
                 "DockerNetworkListProbeEnabled=true\nother=continued\\", "DockerApiProbeEnabled=true\nother='open",
                 "dockerApiProbeEnabled=true", "DockerVolumeListProbeEnabled=$(false)"):
        write(["EventAlerts__" + line])
        old = env.read_bytes()
        try:
            inventory["check_system_workers"](server, engine, etc)
        except ValueError:
            pass
        else:
            raise AssertionError("preflight accepted malformed watch configuration")
        invoke("repair", 65)
        assert env.read_bytes() == old
    write(policy)
    stale = harness.with_name("stale")
    stale.write_text(source.replace('["linux_watch_policy"]', '["missing"]'))
    try:
        inventory["check_system_workers"](server, stale, etc)
    except ValueError:
        pass
    else:
        raise AssertionError("worker installer would silently discard settings")
    print("PASS 14 invalid policies refused before activation and on direct read, incompatible installer rejected.")
    keep = section(uninstall, '  retained="$(mktemp "$DATA_ROOT/deployment/server.env.', '  systemctl disable "')
    subprocess.run(["bash", "-ec", 'DATA_ROOT=$PWD/data\n' + keep.replace("/etc/relaxkonos", str(env.parent))],
                   cwd=root, check=True, timeout=10)
    assert retained.read_text().splitlines() == identity
    invoke("install")
    check([])
    env.unlink()
    invoke("install")
    check([])
    print("PASS program removal retained only identity. Normal and interrupted reinstall both dropped old monitor targets.")
