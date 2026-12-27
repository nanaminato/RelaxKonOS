#!/usr/bin/env bash
# Run as root on a designated test host. Restarts Core twice using a transient
# override and publishes only a random, private Compose project with no ports.
set -euo pipefail
[[ $EUID == 0 && ( ( $# == 4 && $4 == --confirm-temporary-project ) ||
    ( $# == 6 && $4 == --confirm-tablet-review ) ) ]] || exit 64
version=${1:?installed version}
user=${2:?login name}
digest=${3:?independently reviewed Compose digest}
[[ $digest =~ ^[a-fA-F0-9]{64}$ && $version =~ ^0\.3\.0-dev\.stateless[0-9]+$ ]]
[[ $(readlink /opt/relaxkonos/current) == "versions/$version" ]]
tool=/usr/libexec/docker/cli-plugins/docker-compose
[[ $(stat -c %u:%g:%a "$tool") == 0:0:755 && ! -L $tool ]]
printf '%s  %s\n' "$digest" "$tool" | sha256sum -c --status
[[ $(dpkg-query -S "$tool") == "docker-compose-plugin: $tool" ]]
[[ -z $(dpkg --verify docker-compose-plugin) ]]
if [[ $4 == --confirm-temporary-project ]]; then docker image inspect redis:8-alpine >/dev/null; fi
auth=$(dirname "$(realpath -e "$0")")/linux_system_authenticated.py
[[ -f $auth && ! -L $auth ]]
project=rktest$(openssl rand -hex 8)
root=/var/tmp/$project
dir=/run/systemd/system/relaxkonos-server.service.d
drop=$dir/$project.conf
configured=false
mode=$4
independent() { systemctl show nginx squid docker relaxkonos-guardian relaxkonos-privileged-helper -p MainPID -p ActiveState -p Id; }
before=$(independent)
original=$(docker ps -aq --no-trunc | sort)
healthy() {
    for attempt in {1..60}; do
        if curl --max-time 2 -fs http://127.0.0.1:5000/healthz >/dev/null; then return 0; fi
        sleep 1
    done
    return 1
}
compose() { docker compose -p "$project" -f "$root/compose.yaml" "$@"; }
cleanup() {
    local rc=$?
    trap - EXIT
    if [[ $configured == true && -f "$drop" && ! -L "$drop" ]]; then
        rm -- "$drop"
        systemctl daemon-reload
        systemctl restart relaxkonos-server
        healthy
    fi
    if [[ $mode == --confirm-temporary-project && -f "$root/compose.yaml" ]]; then
        compose down -v --timeout 5
        rm -- "$root/compose.yaml"
    fi
    rmdir "$root"
    [[ $(independent) == "$before" && $(docker ps -aq --no-trunc | sort) == "$original" ]]
    [[ -z $(docker volume ls -q --filter "label=com.docker.compose.project=$project") ]]
    [[ -z $(docker network ls -q --filter "label=com.docker.compose.project=$project") ]]
    echo 'PASS test project removed, Core healthy, original containers and independent services unchanged'
    exit "$rc"
}
healthy
mkdir -m 0755 "$root"
trap cleanup EXIT
if [[ $4 == --confirm-temporary-project ]]; then
cat > "$root/compose.yaml" <<'YAML'
services:
  cache:
    image: redis:8-alpine
    environment:
      ACCEPTANCE: A
    volumes:
      - store:/data
volumes:
  store: {}
YAML
chmod 0644 "$root/compose.yaml"
compose up --detach --pull never --no-build --wait --wait-timeout 30
fi
mkdir -p "$dir"
( set -C; printf '[Service]\nEnvironment="DockerCompose__ReviewedExecutablePath=%s"\nEnvironment="DockerCompose__ReviewedExecutableSha256=%s"\n' "$tool" "${digest^^}" > "$drop" )
configured=true
systemctl daemon-reload
systemctl restart relaxkonos-server
healthy
if [[ $4 == --confirm-tablet-review ]]; then
    # The tablet branch creates a stopped, network-isolated fixture and never applies a change.
    python3 -IBu "$auth" "$version" "$user" --docker-tablet "$5" "$6" --compose-review-fixture
    exit 0
fi
python3 -I -B "$auth" "$version" "$user" "$project" "$root"
rm -- "$drop"
systemctl daemon-reload
systemctl restart relaxkonos-server
healthy
python3 -I -B "$auth" "$version" "$user" --verify-receipt
