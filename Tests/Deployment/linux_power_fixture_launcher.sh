#!/usr/bin/env bash
# Only in the disposable guest. Exercise the standalone client entry point,
# its installed engine lookup and its durable journal in separate processes.
set -euo pipefail
if ! grep -qw rkpower=isolated /proc/cmdline; then
    [[ $(cat /run/systemd/container) == systemd-nspawn && -f /opt/test-launcher-replay ]]
fi
policy=${3:-retain}
[[ ($# == 2 || $# == 3) && $2 =~ ^rki-[0-9a-f]{32}$ && ($policy == retain || $policy == delete) ]]
case "$1:$EUID" in linuxSystem:0|linuxUser:1100) ;; *) exit 97;; esac
umask 077
stage=$(mktemp -d)
cp /mnt/cli.sh "$stage/relaxkonos-deploy.sh"
cd "$stage"
operation=$(cat /proc/sys/kernel/random/uuid)
printf '{"schemaVersion":1,"operationId":"%s","kind":"uninstall","options":{"source":"officialStable","network":"loopback","mode":"%s","retention":"%s","confirmed":true,"expectedInstallationId":"%s"}}' \
    "$operation" "$1" "$policy" "$2" > request.json
if ! bash relaxkonos-deploy.sh --run >events; then
    python3 -I - <<'PY' >&2
import json
with open('events') as events:
    for line in events:
        item=json.loads(line)
        print("uninstall phase",item.get("phase"),item.get("problemCode"))
PY
    exit 96
fi
bash relaxkonos-deploy.sh --query "$operation" >record
python3 -I - "$operation" "$1" "$2" "$policy" <<'PY'
import json, pathlib, sys
operation,mode,identity,policy=sys.argv[1:]
if policy == "delete":
    identity = None
record=json.loads(pathlib.Path("record").read_bytes())
event=json.loads(pathlib.Path("events").read_text().splitlines()[-1])
for entry in (record,event):
    assert entry["operationId"] == operation and entry["kind"] == "uninstall"
    assert entry["phase"] == "completed" and entry["state"] == "succeeded"
    assert entry["installationId"] == identity
result=record["result"]
assert result["installationId"] == identity and result["mode"] == mode
assert result["dataRetained"] is (policy == "retain") and result["healthy"] is False and result["serviceNames"] == []
PY
# Replay a real removal after the installed engine is gone. Neither a malformed
# request nor a valid change of policy may replace the successful receipt.
cp request.json original.json
opposite=delete
if [[ $policy == delete ]]; then opposite=retain; fi
for change in bogus "$opposite"; do
    sed "s/\"retention\":\"$policy\"/\"retention\":\"$change\"/" original.json >request.json
    if bash relaxkonos-deploy.sh --run >rejected; then exit 96; else [[ $? == 2 ]]; fi
    problem=invalid_request
    if [[ $change == "$opposite" ]]; then problem=idempotency_conflict; fi
    python3 -I - "$operation" "$problem" <<'PY'
import json, sys
with open('rejected') as file:
    row = json.load(file)
assert row['operationId'] == sys.argv[1] and row['problemCode'] == 'server-deployment.' + sys.argv[2]
PY
done
mv original.json request.json
bash relaxkonos-deploy.sh --run >replay
bash relaxkonos-deploy.sh --query "$operation" >after
python3 -I - <<'PY'
from pathlib import Path
assert Path('record').read_bytes() == Path('replay').read_bytes() == Path('after').read_bytes()
PY
bash relaxkonos-deploy.sh --diagnostics "$operation"
