"""Exercise the LinuxSystem activation preflight with a published, read-only bundle."""
import json
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile

bundle = Path(sys.argv[1]).resolve()
deployment = bundle / "deployment"
verifier = deployment / "verify-release-inventory.py"
bootstrap = deployment / "bootstrap/install-relaxkonos.sh"
engine = deployment / "linux/install-relaxkonos-services.sh"
server = bundle / "payload/linux/server"
runtime = "RelaxKonOS.Server.runtimeconfig.json"
inventory = runpy.run_path(str(verifier))
print("PASS inventory", inventory["verify"](bundle, "server", "linux-x64"))
for file in (bootstrap, engine):
    subprocess.run(["bash", "-n", str(file)], check=True)
subprocess.run([sys.executable, "-I", str(verifier), "--linux-system-workers", str(server), str(engine)], check=True)
source = bootstrap.read_text()
start = source.index("check_system_workers() {")
check = source[start:source.index("\n}", start) + 2]
assert source.index("check_system_workers || exit 65") < source.index('    publish_payload "$BUNDLE_PATH"')
repair = source[source.index("Repair package must match"):]
assert repair.index("check_system_workers || exit 65") < repair.index("quiesce_offline_timers")
assert "systemctl disable relaxkonos-" not in source
print("PASS published worker capabilities, Bash syntax and pre-stop ordering")

with tempfile.TemporaryDirectory() as directory:
    root = Path(directory)
    harness = root / "deployment/bootstrap/check.sh"
    harness.parent.mkdir(parents=True)
    shutil.copyfile(verifier, root / "deployment/verify-release-inventory.py")
    harness.write_text('''set -euo pipefail
version_root() { printf '%s/%s' "$PWD" "$1"; }
ACTION=$1
BUNDLE_PATH=$2
RECORDED_VERSION=active
TARGET_VERSION=target
''' + check + "\ncheck_system_workers\n")
    settings = json.loads((server / runtime).read_bytes())
    original = (server / runtime).read_bytes()
    for location in ("active", "target", "candidate"):
        base = root / location
        folder = base / ("payload/linux/server" if location == "candidate" else "server")
        folder.mkdir(parents=True)
        (folder / "RelaxKonOS.Server").touch()
        (folder / runtime).write_bytes(original)
        script = base / "deployment/linux" / engine.name
        script.parent.mkdir(parents=True)
        shutil.copyfile(engine, script)

    def action(name, expected=0, repair_bundle=False):
        package = name in ("install", "upgrade") or repair_bundle
        result = subprocess.run(["bash", str(harness), name, str(root / "candidate") if package else ""],
                                cwd=root, capture_output=True, timeout=10)
        assert result.returncode == expected, (name, result.returncode, result.stderr)
        assert b"private-fixture" not in result.stderr + result.stdout

    for name in ("install", "upgrade", "repair", "configure", "rollback"):
        action(name)
    action("repair", repair_bundle=True)
    print("PASS install, upgrade, configure, repair with and without bundle, rollback")
    active = root / "active/server" / runtime
    target = root / "target/server" / runtime
    candidate = root / "candidate/payload/linux/server" / runtime
    active.write_text("{}")
    action("upgrade", 65)
    action("rollback", 65)
    action("install")
    active.write_bytes(original)
    target.write_text("{}")
    for name in ("repair", "configure", "rollback"):
        action(name, 65)
    action("repair", repair_bundle=True)
    target.write_bytes(original)
    stale = root / "target/deployment/linux" / engine.name
    stale.write_text(engine.read_text().replace("tunnel-watch-worker", "removed-worker"))
    action("repair", 65, repair_bundle=True)
    action("rollback", 65)
    print("PASS invalid fallback, installed runtime, retained repair engine and rollback engine rejected")
    props = settings["runtimeOptions"]["configProperties"]
    capabilities = ("InboundRecoveryPolicy", "DockerServiceAndApiWatch", "GuardianHeartbeat",
                    "TunnelWatchService", "CertificateRenewalService", "PostgreSqlBackupService",
                    "SubscriptionRefreshService")
    for item in capabilities:
        key = "RelaxKonOS." + item
        assert props.pop(key) is True
        candidate.write_text(json.dumps(settings))
        action("upgrade", 65)
        for value in (False, 1, "true"):
            props[key] = value
            candidate.write_text(json.dumps(settings))
            action("install", 65)
        props[key] = True
        print("PASS missing, false, numeric and string refused", key)
    candidate.write_text('{"runtimeOptions":{},' + json.dumps(settings)[1:])
    action("upgrade", 65)
    candidate.unlink()
    candidate.symlink_to(active)
    action("install", 65)
    print("PASS duplicate properties and symlink rejected")
    etc = root / "etc"
    for path in ("relaxkonos/server.env", "systemd/system/relaxkonos-server.service",
                 "systemd/system/relaxkonos-proxy-expiry.service"):
        file = etc / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text("RELAXKONOS_INBOUND_RECOVERY_CHECKPOINT=private-fixture")
        try:
            inventory["check_system_workers"](server, engine, etc)
        except ValueError:
            assert file.read_text().endswith("private-fixture")
        else:
            raise AssertionError(path)
        file.unlink()
    dropin = etc / "systemd/system/relaxkonos-server.service.d/recovery.conf"
    dropin.parent.mkdir()
    dropin.write_text("Environment=RELAXKONOS_INBOUND_RECOVERY_URL=private-fixture")
    inventory["check_system_workers"](server, engine, etc)
    print("PASS recovery in generated files blocked, external drop-in untouched")

# Exercise the published systemctl dispatch without touching a host service.
units = engine.read_text().split("systemctl daemon-reload\nunits=(", 1)[1]
units = "units=(" + units.split('if [[ "$DOCKER_ACCESS" == true ]]', 1)[0]
mock = """set -eu
AUTO_START=$1; GUARDIAN_ENABLED=$2; failure=$3
systemctl() {
    printf '%s\\n' "$*" >> calls
    case $1 in
        enable) boot=enabled ;;
        disable) boot=disabled ;;
        start|restart) ;;
        is-active) [[ "$3" != "$failure" ]] ;;
        show)
            [[ $3 == -p && $4 == UnitFileState && $5 == --value ]]
            if [[ $failure == "boot:$2" ]]; then echo masked; else echo "$boot"; fi ;;
        *) exit 91 ;;
    esac
}
"""
expected = {"relaxkonos-" + role + ".service" for role in
            ("privileged-helper", "proxy-expiry", "docker-watch", "guardian-watch", "tunnel-watch", "server")}
expected.update("relaxkonos-" + job + ".timer" for job in
                ("certificate-renewal", "postgresql-backup", "subscription-refresh"))
with tempfile.TemporaryDirectory() as directory:
    calls = Path(directory) / "calls"
    for boot in ("true", "false"):
        for guardian in ("true", "false"):
            current = expected | ({"relaxkonos-guardian.service"} if guardian == "true" else set())
            calls.write_text("")
            subprocess.run(["bash", "-c", mock + units, "test", boot, guardian, ""], cwd=directory, check=True)
            log = calls.read_text().splitlines()
            assert log[0].split()[0] == ("enable" if boot == "true" else "disable")
            assert set(log[0].split()[1:]) == current
            assert [entry for entry in log if entry.startswith("start ")] == ["start " + log[0].split(" ", 1)[1]]
            assert not any(entry.startswith("stop ") for entry in log)
            for unit in current:
                assert "is-active --quiet " + unit in log
                assert "show " + unit + " -p UnitFileState --value" in log
            print("PASS activation and persistence", boot, "Guardian", guardian, len(current), "units")
        for unit in sorted(expected):
            for fault in (unit, "boot:" + unit):
                result = subprocess.run(["bash", "-c", mock + units, "test", boot, "false", fault],
                                        cwd=directory, capture_output=True, text=True)
                assert result.returncode == 70 and unit in result.stderr, (fault, result.stderr)
    print("PASS 36 inactive and boot policy mismatch cases")
