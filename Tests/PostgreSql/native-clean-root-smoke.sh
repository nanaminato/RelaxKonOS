#!/usr/bin/env bash
# Only two trusted, disposable, disconnected DB-02 fixtures on the same Docker host.
set -euo pipefail
[[ $# == 2 && "$1" != "$2" && "$1" =~ ^[a-f0-9]{64}$ && "$2" =~ ^[a-f0-9]{64}$ ]] || exit 64
source_id=$1
target_id=$2
script=/opt/native-offline-backup-smoke.py
for id in "$source_id" "$target_id"; do
    [[ $(docker inspect -f '{{.Id}}' "$id") == "$id" ]]
    [[ $(docker inspect -f '{{len .Mounts}}:{{.HostConfig.PidMode}}:{{.HostConfig.Privileged}}' "$id") == '0::false' ]]
    [[ $(docker inspect -f '{{range $name, $_ := .NetworkSettings.Networks}}{{$name}}{{end}}' "$id") =~ ^(none)?$ ]]
    [[ $(docker exec "$id" cat /etc/relaxkonos-db02-disposable) == DB-02 ]]
    [[ $(docker exec "$id" sha256sum "$script" | cut -d' ' -f1) == "$(docker exec "$source_id" sha256sum "$script" | cut -d' ' -f1)" ]]
done
docker exec "$target_id" sh -ec 'test ! -e /var/lib/relaxkonos && test ! -e /opt/server && test ! -e /opt/privileged-helper && test -z "$(pg_lsclusters -h)"'
receipt=$(docker exec "$source_id" python3 -I "$script" --trial-receipt)
read -r instance backup < <(python3 -I -c 'import json,sys
data=json.load(sys.stdin)
print(data["InstanceId"],data["BackupId"])' <<<"$receipt")
[[ "$instance" =~ ^[a-f0-9]{32}$ && "$backup" =~ ^[a-f0-9]{32}$ ]]
docker exec "$target_id" mkdir -m 700 /opt/db07-trial
docker exec "$source_id" tar -C "/var/lib/relaxkonos/postgresql-control/backups/$instance" \
    -cf - "$backup/manifest.json" "$backup/data" "$backup/config" |
    docker exec -i "$target_id" tar -C /opt/db07-trial -xf -
docker exec -i "$target_id" python3 -I "$script" --clean-root <<<"$receipt"
