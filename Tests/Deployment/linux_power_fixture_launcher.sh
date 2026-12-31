#!/usr/bin/env bash
# Only in the disposable guest. Exercise the standalone client entry point,
# its installed engine lookup and its durable journal in separate processes.
set -euo pipefail
grep -qw rkpower=isolated /proc/cmdline
[[ $# == 2 && $2 =~ ^rki-[0-9a-f]{32}$ ]]
case "$1:$EUID" in linuxSystem:0|linuxUser:1100) ;; *) exit 97;; esac
umask 077
stage=$(mktemp -d)
cp /mnt/cli.sh "$stage/relaxkonos-deploy.sh"
cd "$stage"
operation=$(cat /proc/sys/kernel/random/uuid)
printf '{"schemaVersion":1,"operationId":"%s","kind":"uninstall","options":{"source":"officialStable","network":"loopback","mode":"%s","retention":"retain","confirmed":true,"expectedInstallationId":"%s"}}' \
    "$operation" "$1" "$2" > request.json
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
python3 -I - "$operation" "$1" "$2" <<'PY'
import json, pathlib, sys
operation,mode,identity=sys.argv[1:]
record=json.loads(pathlib.Path("record").read_bytes())
event=json.loads(pathlib.Path("events").read_text().splitlines()[-1])
for entry in (record,event):
    assert entry["operationId"] == operation and entry["kind"] == "uninstall"
    assert entry["phase"] == "completed" and entry["state"] == "succeeded"
    assert entry["installationId"] == identity
result=record["result"]
assert result["installationId"] == identity and result["mode"] == mode
assert result["dataRetained"] is True and result["healthy"] is False and result["serviceNames"] == []
PY
bash relaxkonos-deploy.sh --diagnostics "$operation"
