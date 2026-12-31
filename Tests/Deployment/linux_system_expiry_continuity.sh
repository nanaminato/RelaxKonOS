#!/usr/bin/env bash
# Runs only on a designated system acceptance installation. Core is unavailable for up to 75s.
set -euo pipefail
[[ $EUID == 0 && ${2:-} == --confirm-core-stop && $1 =~ ^[0-9a-zA-Z._-]+$ ]]
[[ $(readlink /opt/relaxkonos/current) == "versions/$1" ]]
health() { curl --noproxy '*' --max-time 2 -fsS http://127.0.0.1:5000/healthz >/dev/null 2>&1; }
pid() { systemctl show "$1" -p MainPID --value; }
stable=(relaxkonos-proxy-expiry relaxkonos-docker-watch relaxkonos-guardian-watch relaxkonos-tunnel-watch relaxkonos-guardian relaxkonos-privileged-helper docker nginx squid)
snapshot() { systemctl show "${stable[@]}" -p Id,MainPID,ActiveState,NRestarts; }
for service in "${stable[@]}" relaxkonos-server; do systemctl is-active --quiet "$service"; done
health
worker=$(pid relaxkonos-proxy-expiry)
server=$(pid relaxkonos-server)
[[ $worker -gt 1 && $server -gt 1 && $worker != "$server" ]]
[[ $(readlink "/proc/$worker/exe") == "/opt/relaxkonos/versions/$1/server/RelaxKonOS.Server" ]]
grep -Fxq proxy-expiry-worker < <(tr '\0' '\n' <"/proc/$worker/cmdline")
verify_renewal() {
  local since
  since=$(date +%s)
  systemctl start relaxkonos-certificate-renewal.service
  [[ $(systemctl show relaxkonos-certificate-renewal.service -p Result --value) == success ]]
  journalctl --sync
  journalctl -u relaxkonos-certificate-renewal.service --since="@$since" -o cat --no-pager | grep -Ex "certificate.renewal_($1)"
}
verify_backup() {
  local since
  since=$(date +%s)
  systemctl start relaxkonos-postgresql-backup.service
  [[ $(systemctl show relaxkonos-postgresql-backup.service -p Result --value) == success ]]
  journalctl --sync
  journalctl -u relaxkonos-postgresql-backup.service --since="@$since" -o cat --no-pager | grep -Ex "database.backup_($1)"
}
if [[ ${3:-} == --check-renewal || ${3:-} == --check-backup ]]; then
  systemctl is-active --quiet relaxkonos-certificate-renewal.timer
  systemctl is-enabled --quiet relaxkonos-certificate-renewal.timer
  [[ $(systemctl show relaxkonos-certificate-renewal.timer -p Unit --value) == relaxkonos-certificate-renewal.service ]]
  [[ -z $(find /var/lib/relaxkonos/server/managed-certificates -type f -print -quit) ]]
  verify_renewal owner_busy
  if [[ $3 == --check-backup ]]; then
    systemctl is-active --quiet relaxkonos-postgresql-backup.timer
    systemctl is-enabled --quiet relaxkonos-postgresql-backup.timer
    [[ $(systemctl show relaxkonos-postgresql-backup.timer -p Unit --value) == relaxkonos-postgresql-backup.service ]]
    verify_backup owner_busy
  fi
fi
before=$(snapshot)
trap 'systemctl start relaxkonos-server' EXIT
systemctl stop relaxkonos-server
[[ $(pid relaxkonos-server) == 0 ]] && ! health || exit 1
start=$SECONDS
if [[ ${3:-} == --check-renewal || ${3:-} == --check-backup ]]; then
  verify_renewal 'not_due|scan_completed'
  if [[ $3 == --check-backup ]]; then verify_backup not_due; fi
  [[ $(pid relaxkonos-server) == 0 ]] && ! health || exit 1
fi
while (( SECONDS - start < 75 )); do
  [[ $(snapshot) == "$before" ]]
  if health; then
    new=$(pid relaxkonos-server)
    [[ $new -gt 1 && "$new" != "$server" ]]
    echo "PASS Core stopped and automatically recovered in $((SECONDS-start))s, unchanged expiry, Guardian, Helper, Docker, Nginx and Squid processes"
    trap - EXIT
    exit 0
  fi
  sleep 1
done
echo 'Guardian did not restore Core in time, starting it explicitly.' >&2
exit 1
