#!/usr/bin/env bash
# Use only on the designated system test host. The purge mode destroys the installation and its data.
set -euo pipefail
[[ $EUID == 0 && $# == 3 && ( $3 == --upgrade-only || $3 == --confirm-purge-and-reinstall ) ]] || exit 64
bundle=$(realpath -e -- "${1:?verified unpacked Linux Server bundle}")
expected=${2:?expected active version}
install="$bundle/deployment/bootstrap/install-relaxkonos.sh"
remove="$bundle/deployment/bootstrap/uninstall-relaxkonos.sh"
data=/var/lib/relaxkonos
program=/opt/relaxkonos
units=(relaxkonos-server relaxkonos-proxy-expiry relaxkonos-docker-watch relaxkonos-guardian-watch relaxkonos-tunnel-watch relaxkonos-guardian relaxkonos-privileged-helper)
external=(nginx squid docker relaxkonos-mihomo relaxkonos-sing-box)
snapshot() { systemctl show "${external[@]}" -p MainPID -p ActiveState -p UnitFileState -p Id; }
before=$(snapshot)
version=$(python3 -I "$bundle/deployment/verify-release-inventory.py" "$bundle" server linux-x64)
[[ $version =~ ^0\.3\.0-dev\.stateless[0-9]+$ ]] || exit 65
bash -n "$install"
bash -n "$remove"
bash -n "$bundle/deployment/linux/install-relaxkonos-services.sh"
identity() {
    python3 -I - "$data/install-state.json" "$1" <<'PY'
import hashlib,json,sys
with open(sys.argv[1]) as source:
    state = json.load(source)
if not (state["installed"] and state["mode"] == "linuxSystem" and state["version"] == sys.argv[2]
        and state["installRoot"] == "/opt/relaxkonos" and state["dataRoot"] == "/var/lib/relaxkonos"
        and state["networkProfile"] == "lan" and state["listenUrl"] == "http://0.0.0.0:5000"
        and state["dockerAccess"] and state["guardianEnabled"] and state["autoStart"]):
    raise SystemExit("Unexpected target or configuration")
with open("/etc/relaxkonos/server.env") as env:
    keys = dict(line.strip().split("=",1) for line in env if "=" in line)
print(state["installationId"], *(hashlib.sha256(keys[n].encode()).hexdigest()
    for n in ("Jwt__Secret","Observability__InstanceId","Observability__AuditHmacKey")))
PY
}
healthy() {
    for job in certificate-renewal postgresql-backup subscription-refresh; do
        systemctl is-active --quiet "relaxkonos-$job.timer"
        systemctl is-enabled --quiet "relaxkonos-$job.timer"
    done
    for name in "${units[@]}"; do
        systemctl is-active --quiet "$name"
        systemctl is-enabled --quiet "$name"
    done
    curl --max-time 5 -fsS http://127.0.0.1:5000/healthz >/dev/null
    [[ $(snapshot) == "$before" ]]
}
reinstall() {
    bash "$install" --mode system --non-interactive --bundle "$bundle" --network lan --server-port 5000 \
        --file-access restricted --administrator-file-access restricted --root-file-access restricted \
        --guardian-enabled true --auto-start true --docker-access
    healthy
    [[ $(readlink "$program/current") == "versions/$version" ]]
}
refuse() {
    local code=$1 pids
    shift
    pids=$(systemctl show "${units[@]}" -p MainPID)
    if bash "$remove" --non-interactive "$@"; then exit 1; else test "$?" = "$code"; fi
    [[ $(systemctl show "${units[@]}" -p MainPID) == "$pids" ]]
    healthy
}
verify_removal() {
    python3 -I -c '
import json,re,sys
r, = [json.loads(row.removeprefix("uninstall-execution ")) for row in sys.stdin if row.startswith("uninstall-execution ")]
plan, revision = r["planId"], r["planRevision"]
assert re.fullmatch("uplan-[0-9a-f]{32}",plan) and re.fullmatch("[0-9a-f]{64}",revision)
assert r["succeeded"] and not r["failed"] and not r["notExecuted"]
expected = [("FreezeConflictingWrites",plan),("ReverifyPlanRevision",revision),("VerifyRetainedIndependence",plan),
            ("RemovePrograms","executor.guardian"),("RemovePrograms","platform.binaries")]
if sys.argv[1]=="delete":
    expected.append(("CleanPlatformData","platform.data"))
assert [(s["stage"],s["targetId"],s["status"]) for s in r["completed"]] == [(stage,t,"Completed") for stage,t in expected]
print("PASS system receipt",plan,sys.argv[1],len(expected))
' "$1"
}
purge() {
    bash "$remove" --non-interactive --remove-data --expected-installation-id "$1" | verify_removal delete
    [[ ! -e $program && ! -e $data && ! -e /etc/relaxkonos/server.env && ! -e /etc/relaxkonos/guardian.env ]]
    for job in certificate-renewal postgresql-backup subscription-refresh; do
        [[ ! -e /etc/systemd/system/relaxkonos-$job.timer && ! -e /etc/systemd/system/relaxkonos-$job.service ]]
    done
    for name in "${units[@]}"; do
        [[ ! -e /etc/systemd/system/$name.service ]]
        [[ $(systemctl show "$name" -p LoadState --value) == not-found ]]
    done
    [[ $(snapshot) == "$before" ]]
}
different() {
    local i
    for i in 0 1 2 3; do [[ ${old[i]} != "${current[i]}" ]]; done
}
healthy
[[ $(readlink "$program/current") == "versions/$expected" ]]
initial=$(identity "$expected")
if [[ $3 == --upgrade-only ]]; then
    "$program/current/server/RelaxKonOS.Server" check-data-purge "$data/server"
    echo 'PASS installed state checked before upgrade'
fi
read -ra old <<< "$initial"
if [[ $expected != "$version" ]]; then
    bash "$install" --mode system --action upgrade --non-interactive --bundle "$bundle" --expected-installation-id "${old[0]}"
    healthy
    [[ $(identity "$version") == "$initial" ]]
    echo "PASS upgraded active release and retained installation identity, instance and signing secrets"
fi
cmp "$remove" "$program/current/deployment/bootstrap/uninstall-relaxkonos.sh"
if [[ $3 == --upgrade-only ]]; then
    [[ $(readlink "$program/current") == "versions/$version" ]]
    pid=$(systemctl show -p MainPID --value relaxkonos-server)
    [[ /proc/$pid/exe -ef "$program/current/server/RelaxKonOS.Server" ]]
    "$program/current/server/RelaxKonOS.Server" check-data-purge "$data/server"
    healthy
    echo 'PASS installed version, health, timers, independent services and purge preflight, no uninstall'
    exit 0
fi
[[ $3 == --confirm-purge-and-reinstall ]] || exit 64
refuse 65 --expected-installation-id rki-00000000000000000000000000000000 --remove-data
refuse 66 --keep-guardian --remove-components frp --expected-installation-id "${old[0]}"
echo 'PASS identity mismatch and dependent Guardian refused before stop'
purge "${old[0]}"
reinstall
fresh=$(identity "$version")
read -ra current <<< "$fresh"
different
echo 'PASS original platform purged, independent services unchanged and new system identity healthy'
remove="$program/current/deployment/bootstrap/uninstall-relaxkonos.sh"
# Copy to the verified bundle path for execution so the interpreter can finish after removal.
cmp "$remove" "$bundle/deployment/bootstrap/uninstall-relaxkonos.sh"
remove="$bundle/deployment/bootstrap/uninstall-relaxkonos.sh"
mkdir -p "$data/deployment"
( set -C; : > "$data/deployment/pending-transaction.json" )
refuse 66 --remove-data --expected-installation-id "${current[0]}"
rm -- "$data/deployment/pending-transaction.json"
mkdir "$data/managed-mihomo"
refuse 66 --remove-data --expected-installation-id "${current[0]}"
rmdir "$data/managed-mihomo"
echo 'PASS pending transaction and nested component refused before stop'
printf 'retained\n' > "$data/acceptance-sentinel"
bash "$remove" --non-interactive --expected-installation-id "${current[0]}" | verify_removal retain
[[ ! -e $program && $(wc -l < "$data/deployment/server.env") == 3 && $(stat -c %a "$data/deployment/server.env") == 600 ]]
reinstall
[[ $(identity "$version") == "$fresh" && $(<"$data/acceptance-sentinel") == retained ]]
echo 'PASS retained state, installation ID, JWT and audit keys after reinstall'
old=("${current[@]}")
purge "${old[0]}"
reinstall
final=$(identity "$version")
read -ra current <<< "$final"
different
[[ ! -e "$data/acceptance-sentinel" ]]
echo 'PASS final purge and fresh reinstall, all four identity values changed, external services unchanged'
