#!/usr/bin/env bash
# Run as root on a designated test host. Restarts Core twice using a transient
# override and publishes only a random, private Compose project with no ports.
set -euo pipefail
[[ $EUID == 0 && ${4:-} == --confirm-temporary-project ]]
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
docker image inspect redis:8-alpine >/dev/null
auth=$(dirname "$(realpath -e "$0")")/linux_system_authenticated.py
[[ -f $auth && ! -L $auth ]]
project=rktest$(openssl rand -hex 8)
root=/var/tmp/$project
dir=/run/systemd/system/relaxkonos-server.service.d
drop=$dir/$project.conf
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
    if [[ -f "$drop" && ! -L "$drop" ]]; then
        rm -- "$drop"
        systemctl daemon-reload
        systemctl restart relaxkonos-server
        healthy
    fi
    if [[ -f "$root/compose.yaml" ]]; then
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
mkdir -p "$dir"
( set -C; printf '[Service]\nEnvironment="DockerCompose__ReviewedExecutablePath=%s"\nEnvironment="DockerCompose__ReviewedExecutableSha256=%s"\n' "$tool" "${digest^^}" > "$drop" )
systemctl daemon-reload
systemctl restart relaxkonos-server
healthy
python3 -I -B "$auth" "$version" "$user" "$project" "$root"
rm -- "$drop"
systemctl daemon-reload
systemctl restart relaxkonos-server
healthy
python3 -I -B "$auth" "$version" "$user" --verify-receipt
