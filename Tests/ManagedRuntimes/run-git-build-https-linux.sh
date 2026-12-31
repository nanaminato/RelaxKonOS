#!/usr/bin/env bash
# Start with sudo unshare --mount --net --pid --fork --mount-proc.
set -euo pipefail

host_net=${1:?host network namespace}
host_mount=${2:?host mount namespace}
image_archive=${3:?local rootless BuildKit image archive}
image=${4:?rootless BuildKit image tag in the archive}
tests=${5:-}
server=${6:-}
pam_fixture=${7:-}
if [[ -n $server ]]; then [[ $$ == 1 && -f $tests && -f $server && -f $pam_fixture ]]; fi
[[ $(readlink /proc/self/ns/net) != "$host_net" ]]
[[ $(readlink /proc/self/ns/mnt) != "$host_mount" ]]
[[ $(ip -o link show | wc -l) -eq 1 ]]
mount --make-rprivate /
if [[ -n $server ]]; then
    mount -t tmpfs -o mode=1777 tmpfs /dev/shm
    mount -t tmpfs -o mode=0755 tmpfs /run
    mkdir /run/containerd
fi
mount -t tmpfs -o mode=0755,size=8m tmpfs /run/containerd
ip link set lo up

root=$(mktemp -d /tmp/relaxkonos-mb03-https.XXXXXXXX)
daemon_pid=
https_pid=
worker_pid=
private_etc=
cleanup() {
    if [[ -n $worker_pid ]]; then kill -KILL "$worker_pid" 2>/dev/null || :; wait "$worker_pid" || :; fi
    if [[ -n $https_pid ]]; then kill "$https_pid" 2>/dev/null || :; wait "$https_pid" || :; fi
    if [[ -n $daemon_pid ]]; then
        docker buildx rm mb03-live >/dev/null 2>&1 || :
        docker rm -fv mb03-builder >/dev/null 2>&1 || :
        docker rm -fv mb03-git-client >/dev/null 2>&1 || :
        docker network rm mb03-git >/dev/null 2>&1 || :
        kill "$daemon_pid" 2>/dev/null || :
        wait "$daemon_pid" || :
    fi
    if mountpoint -q /etc/hosts; then umount /etc/hosts; fi
    if [[ -n $private_etc ]]; then umount /etc; fi
    if mountpoint -q "$root/data"; then umount --recursive "$root/data"; fi
    rm -rf -- "$root"
}
trap cleanup EXIT
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM

export DOCKER_HOST="unix://$root/docker.sock" DOCKER_CONFIG="$root/docker-client"
unset DOCKER_CONTEXT
if [[ -n $server ]]; then
    mount -t tmpfs -o mode=0755 tmpfs /var/lib
    mount -t tmpfs -o mode=0755 tmpfs /var/log
    mkdir "$root/etc-upper" "$root/etc-work"
    mount -t overlay overlay -o "lowerdir=/etc,upperdir=$root/etc-upper,workdir=$root/etc-work" /etc
    private_etc=1
fi
mkdir "$DOCKER_CONFIG"
printf '{}\n' > "$root/daemon.json"
storage_driver=vfs
if [[ -n $tests ]]; then storage_driver=overlay2; fi
bridge=(--bridge none)
if [[ -n $server ]]; then bridge=(--bip 172.29.62.1/24); fi
dockerd --config-file "$root/daemon.json" --host "$DOCKER_HOST" --pidfile "$root/docker.pid" \
    --data-root "$root/data" --exec-root "$root/exec" --storage-driver "$storage_driver" --exec-opt native.cgroupdriver=cgroupfs \
    "${bridge[@]}" --iptables=false --ip6tables=false --ip-forward=false --ip-masq=false > "$root/daemon.log" 2>&1 &
daemon_pid=$!
for attempt in $(seq 1 100); do
    if [[ $(docker info --format '{{.DockerRootDir}}' 2>/dev/null) == "$root/data" ]]; then break; fi
    if ! kill -0 "$daemon_pid" 2>/dev/null || [[ $attempt == 100 ]]; then cat "$root/daemon.log"; exit 1; fi
    sleep .1
done
docker load -i "$image_archive"
docker network create --internal --subnet 172.29.63.0/24 --gateway 172.29.63.1 mb03-git >/dev/null
address=172.29.63.1
host=repo.mb03.test
url="https://$host/mb03/source.git"
printf '%s %s\n' "$address" "$host" > "$root/hosts"
mount --bind "$root/hosts" /etc/hosts

export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1 GIT_TERMINAL_PROMPT=0
unset GIT_SSL_NO_VERIFY GIT_SSL_CAINFO HTTP_PROXY HTTPS_PROXY ALL_PROXY http_proxy https_proxy all_proxy
mkdir -p "$root/repositories/mb03" "$root/source"
printf 'FROM scratch\nCOPY marker.txt /marker.txt\n' > "$root/source/Dockerfile"
printf 'relaxkonos-mb03\n' > "$root/source/marker.txt"
git -C "$root/source" init -q -b main
git -C "$root/source" add Dockerfile marker.txt
commit() { git -C "$root/source" -c user.name=MB03 -c user.email=mb03@example.invalid commit -qam "$1"; }
commit 'Dedicated MB-03 build context'
expected=$(git -C "$root/source" rev-parse HEAD)
if [[ -n $tests ]]; then
    git -C "$root/source" checkout -qb cancel
    printf 'cancel witness\n' > "$root/source/marker.txt"
    commit 'Cancellation build context'
    cancelled_commit=$(git -C "$root/source" rev-parse HEAD)
    git -C "$root/source" checkout -qb interrupted "$expected"
    printf 'interruption witness\n' > "$root/source/marker.txt"
    commit 'Interruption build context'
    interrupted_commit=$(git -C "$root/source" rev-parse HEAD)
    if [[ -n $server ]]; then
        git -C "$root/source" checkout -qb authenticated "$expected"
        printf 'authenticated witness\n' > "$root/source/marker.txt"
        # The real deployment needs a runnable image. Keep the build offline.
        file /usr/bin/busybox | grep -q 'statically linked'
        cp /usr/bin/busybox "$root/source/busybox"
        git -C "$root/source" add busybox
        printf 'COPY busybox /busybox\nENTRYPOINT ["/busybox","sleep","3600"]\n' >> "$root/source/Dockerfile"
        commit 'Authenticated build context'
        authenticated_commit=$(git -C "$root/source" rev-parse HEAD)
    fi
    git -C "$root/source" checkout -q main
fi
git clone -q --bare "$root/source" "$root/repositories/mb03/source.git"

openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj '/CN=RelaxKonOS MB-03 test CA' \
    -addext 'basicConstraints=critical,CA:TRUE' -keyout "$root/ca.key" -out "$root/ca.crt" 2>/dev/null
openssl req -newkey rsa:2048 -nodes -subj "/CN=$host" -keyout "$root/server.key" -out "$root/server.csr" 2>/dev/null
printf 'subjectAltName=DNS:%s\nextendedKeyUsage=serverAuth\n' "$host" > "$root/extensions"
openssl x509 -req -in "$root/server.csr" -CA "$root/ca.crt" -CAkey "$root/ca.key" \
    -CAcreateserial -days 1 -extfile "$root/extensions" -out "$root/server.crt" 2>/dev/null
python3 "$(dirname "$0")/serve_git_build_fixture.py" "$address" "$root/repositories" "$root/server.crt" "$root/server.key" --gate "$root" &
https_pid=$!
for attempt in $(seq 1 50); do
    if output=$(GIT_SSL_CAINFO="$root/ca.crt" git -c http.followRedirects=false ls-remote --exit-code "$url" refs/heads/main 2>"$root/git.log"); then break; fi
    if ! kill -0 "$https_pid" 2>/dev/null || [[ $attempt == 50 ]]; then cat "$root/git.log"; exit 1; fi
    sleep .1
done
[[ $output == "$expected"$'\trefs/heads/main' ]]
if git ls-remote --exit-code "$url" refs/heads/main >"$root/untrusted.log" 2>&1; then exit 1; fi
grep -Ei 'certificate|issuer' "$root/untrusted.log"
GIT_SSL_CAINFO="$root/ca.crt" git -c http.followRedirects=false clone -q --depth 1 --branch main "$url" "$root/host-clone"
[[ $(git -C "$root/host-clone" rev-parse HEAD) == "$expected" ]]
printf 'PASS MB-03 HOST HTTPS: trust required and depth-one checkout %s\n' "$expected"

docker run -d --name mb03-git-client --network mb03-git --add-host "$host:$address" --memory 1g --cpus 1 --pids-limit 128 \
    --entrypoint /bin/sh "$image" -c 'sleep 60' >/dev/null
[[ $(docker exec mb03-git-client id -u) -ne 0 ]]
# docker cp preserves permissions. Only the public test CA is shared with the non-root client.
chmod 0644 "$root/ca.crt"
docker cp "$root/ca.crt" mb03-git-client:/tmp/mb03-ca.crt
docker exec mb03-git-client test -r /tmp/mb03-ca.crt
if docker exec mb03-git-client git ls-remote --exit-code "$url" refs/heads/main >"$root/untrusted.log" 2>&1; then exit 1; fi
grep -Ei 'certificate|issuer' "$root/untrusted.log"
docker exec -e GIT_SSL_CAINFO=/tmp/mb03-ca.crt mb03-git-client \
    git -c http.followRedirects=false clone -q --depth 1 --branch main "$url" /tmp/mb03-clone
[[ $(docker exec mb03-git-client git -C /tmp/mb03-clone rev-parse HEAD) == "$expected" ]]
[[ $(docker exec mb03-git-client cat /tmp/mb03-clone/marker.txt) == relaxkonos-mb03 ]]
printf 'PASS MB-03 CONTAINER HTTPS: trust required and depth-one checkout %s\n' "$expected"

docker rm -fv mb03-git-client >/dev/null
if [[ -n $tests ]]; then
    docker run -d --name mb03-builder --network mb03-git --add-host "$host:$address" --memory 1g --cpus 1 --pids-limit 128 \
        --security-opt seccomp=unconfined --security-opt apparmor=rootlesskit --security-opt systempaths=unconfined \
        "$image" --oci-worker-snapshotter=native
    docker cp mb03-builder:/etc/ssl/certs/ca-certificates.crt "$root/builder-ca.crt"
    cat "$root/ca.crt" >> "$root/builder-ca.crt"
    chmod 0644 "$root/builder-ca.crt"
    docker cp "$root/builder-ca.crt" mb03-builder:/etc/ssl/certs/ca-certificates.crt
    docker buildx create --name mb03-live --driver remote docker-container://mb03-builder
    timeout 15 docker buildx inspect --bootstrap mb03-live
    printf 'Builder full HostConfig bytes: %s\n' "$(docker inspect --format '{{json .HostConfig}}' mb03-builder | wc -c)"

    touch "$root/private-engine"
    cat /proc/sys/kernel/random/uuid > "$root/owner"
    export MB03_ROOT="$root" MB03_DOCKER="$(command -v docker)"
    export GIT_SSL_CAINFO="$root/ca.crt"
    mkdir "$root/bin"
    cat > "$root/bin/docker" <<'CLI'
#!/usr/bin/env bash
set -euo pipefail
if [[ $0 == "$MB03_ROOT/bin/deployment cli" ]]; then
    [[ $DOCKER_HOST == "unix://$MB03_ROOT/docker.sock" ]]
    case "$1 ${2:-}" in
        'volume create'|'volume rm'|'create '*|'rename '*|'start '*|'stop '*|'rm '*|'build '*)
            /usr/bin/flock -n -E 74 -x /dev/shm/RelaxKonOS.LocalEngineWrites.0.native true && exit 1 || [[ $? == 74 ]]
            echo "$1" >> "$MB03_ROOT/deployment-writes"
            if [[ $1 == stop ]]; then
                [[ $2 == "$(cat "$MB03_ROOT/deployment-id")" ]]
                echo "$$" > "$MB03_ROOT/stopping-cli"
            fi ;;
        'pull '*) exit 1 ;;
    esac
    exec "$MB03_DOCKER" "$@"
fi
if [[ -e $MB03_ROOT/managed-arm ]]; then
    [[ $1 == --host && $2 == "unix://$MB03_ROOT/docker.sock" && -z ${DOCKER_HOST:-} ]]
    if [[ $3 == compose ]]; then
        [[ $4 == --env-file && $5 == /dev/null && $8 == --file && -n ${RK_MANAGED_0:-} ]]
        [[ $9 == "$MB03_ROOT"/compose-data/managed/*/compose.json ]]
        grep -q 'RK_MANAGED_0' "$9"
        if grep -qF 'probe ' "$9"; then exit 1; fi
        if [[ ${10} == up ]]; then
            /usr/bin/flock -n -E 74 -x /dev/shm/RelaxKonOS.LocalEngineWrites.0.native true && exit 1 || [[ $? == 74 ]]
            touch "$MB03_ROOT/managed-held"
        fi
    else
        [[ -z ${RK_MANAGED_0:-} ]]
    fi
    exec "$MB03_DOCKER" "$@"
fi
if [[ $1 == --host ]]; then
    [[ $2 == unix:///proc/"$PPID"/fd/* && -S ${2#unix://} && ! ${2#unix://} -ef "$MB03_ROOT/docker.sock" ]]
    [[ $DOCKER_HOST == "$2" && -z ${DOCKER_CONTEXT:-} && -z ${BUILDKIT_HOST:-} ]]
    command_pair="$3 $4"
else
    command_pair="$1 $2"
    [[ $command_pair != 'buildx build' && $command_pair != 'image rm' ]]
fi
if [[ $command_pair == 'image rm' || $command_pair == 'buildx build' ]]; then
    /usr/bin/flock -n -E 74 -x /dev/shm/RelaxKonOS.LocalEngineWrites.0.native true && exit 1 || [[ $? == 74 ]]
fi
if [[ -e $MB03_ROOT/compose-arm ]]; then
    case "$command_pair" in
        'compose --project-name')
            if [[ ${6:-} == up || ${6:-} == down ]]; then
                /usr/bin/flock -n -E 74 -x /dev/shm/RelaxKonOS.LocalEngineWrites.0.native true && exit 1 || [[ $? == 74 ]]
                echo "$6" >> "$MB03_ROOT/compose-writes"
            fi ;;
        'stop '*)
            echo "$$" > "$MB03_ROOT/stopping-cli" ;;
    esac
fi
case "$command_pair" in
    'buildx build') printf '%s\n' "$$" >> "$MB03_ROOT/dispatches" ;;
    'image rm')
        touch "$MB03_ROOT/cleanup-entered"
        for attempt in $(seq 1 100); do
            if [[ -e $MB03_ROOT/release-cleanup ]]; then break; fi
            sleep .05
        done
        [[ -e $MB03_ROOT/release-cleanup ]]
        # Change the pathname inside the command, after the module's last pre-dispatch check.
        # Restore it before returning so the subsequent absence check can run normally.
        exec python3 - "$@" <<'PY'
import os, pathlib, select, socket, subprocess, sys
root = pathlib.Path(os.environ["MB03_ROOT"])
path, saved = root / "docker.sock", root / "held.sock"
cli = os.environ["MB03_DOCKER"]
assert path.is_socket() and not saved.exists() and not os.path.samefile(sys.argv[2][7:], path)
with socket.socket(socket.AF_UNIX) as other:
    path.rename(saved)
    try:
        other.bind(str(path))
        other.listen(2)
        assert not os.path.samefile(sys.argv[2][7:], path)
        info = subprocess.check_output([cli, *sys.argv[1:3], "info", "--format", "{{.DockerRootDir}}"], timeout=5)
        assert info.decode().strip() == str(root / "data")
        result = subprocess.run([cli, *sys.argv[1:]], timeout=5)
        assert not select.select([other], [], [], 0)[0]
        (root / "cleanup-pinned").touch()
    finally:
        saved.replace(path)
sys.exit(result.returncode)
PY
        ;;
esac
exec "$MB03_DOCKER" "$@"
CLI
    chmod 0700 "$root/bin/docker"
    export PATH="$root/bin:$PATH"
    stop_real_cli() {
        [[ $cli_pid =~ ^[1-9][0-9]*$ && /proc/$cli_pid/exe -ef "$MB03_DOCKER" ]]
        [[ $(awk '/^PPid:/ {print $2}' "/proc/$cli_pid/status") == "$worker_pid" ]]
        kill -STOP "$cli_pid"
        for attempt in $(seq 1 100); do
            if grep -q '^State:.*T (stopped)' "/proc/$cli_pid/status"; then break; fi
            sleep .02
        done
        grep -q '^State:.*T (stopped)' "/proc/$cli_pid/status"
    }
    crash_stopping_worker() {
        local probe=$1
        for attempt in $(seq 1 160); do
            if [[ -s $root/stopping-cli ]] && "$MB03_DOCKER" logs "$probe" | grep -qx stopping; then break; fi
            kill -0 "$worker_pid"
            sleep .05
        done
        "$MB03_DOCKER" logs "$probe" | grep -qx stopping
        cli_pid=$(cat "$root/stopping-cli")
        stop_real_cli
        kill -KILL "$worker_pid"
        wait "$worker_pid" || [[ $? == 137 ]]
        worker_pid=
        python3 "$(dirname "$0")/linux_engine_namespace_checks.py" "$pam_fixture" "$cli_pid"
        [[ $("$MB03_DOCKER" inspect -f '{{.State.Status}}' "$probe") == exited ]]
        rm "$root/stopping-cli"
    }
    worker=(dotnet "$tests" --git-build-native-worker)
    "${worker[@]}" success "$root" main "$expected"
    success_image=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["builds"][0]["operation"]["imageReference"])' "$root/builds/builds.json")
    [[ $success_image =~ ^relaxkonos-git:build-[0-9a-f]{32}$ ]]
    "$MB03_DOCKER" image inspect --format '{{.Id}}' "$success_image"
    "${worker[@]}" remove "$root" main "$expected"
    "${worker[@]}" removed "$root" main "$expected"
    [[ $(wc -l < "$root/dispatches") -eq 1 ]]
    "$MB03_DOCKER" image inspect --format '{{.Id}}' "$success_image"
    printf 'PASS GIT BUILDKIT HISTORY image still present after removal and fresh process lookup\n'
    "$MB03_DOCKER" image rm "$success_image"

    touch "$root/arm-fetch"
    "${worker[@]}" cancel "$root" cancel "$cancelled_commit"
    touch "$root/release-fetch"
    [[ $(wc -l < "$root/dispatches") -eq 2 && -z $(docker image ls -q --filter 'reference=relaxkonos-git:*') ]]
    [[ -f $root/cleanup-pinned ]]
    printf 'PASS GIT BUILDKIT SOCKET: real CLI reached original engine, replacement listener received no cleanup connection\n'
    cancelled_pid=$(tail -n 1 "$root/dispatches")
    [[ ! -e /proc/$cancelled_pid ]]
    printf 'PASS GIT BUILDKIT CLEANUP: cancelled CLI exited and operation tag absent\n'

    dispatch_count=3
    if [[ -n $server ]]; then
        rm -f -- "$root/fetch-entered" "$root/release-fetch"
        # Docker inventory accepts the default local endpoint only. Expose this
        # private daemon there solely in the fixture's otherwise empty /run.
        [[ ! -e /run/docker.sock && ! -L /run/docker.sock ]]
        touch /run/docker.sock
        mount --bind "$root/docker.sock" /run/docker.sock
        [[ /var/run/docker.sock -ef "$root/docker.sock" ]]
        dotnet "$pam_fixture" --engine-write-process-only
        python3 "$(dirname "$0")/linux_engine_namespace_checks.py" "$pam_fixture"
        project=rkcli$(python3 -c 'import uuid;print(uuid.uuid4().hex)')
        target=("$project" "$root/compose-data")
        compose_worker=(dotnet "$pam_fixture" --compose-write-worker)
        "$MB03_DOCKER" tag "$image" mb03-compose-probe:live
        touch "$root/compose-arm"
        "${compose_worker[@]}" deploy "${target[@]}"
        probe=$("$MB03_DOCKER" ps -q --filter "label=com.docker.compose.project=$project")
        [[ $probe =~ ^[0-9a-f]{12}$ ]]
        "$MB03_DOCKER" logs "$probe" | grep -qx ready
        "${compose_worker[@]}" stop "${target[@]}" &
        worker_pid=$!
        crash_stopping_worker "$probe"
        "${compose_worker[@]}" down "${target[@]}"
        [[ $(cat "$root/compose-writes") == $'up\ndown' ]]
        [[ -z $("$MB03_DOCKER" ps -aq --filter "label=com.docker.compose.project=$project") ]]
        [[ -z $("$MB03_DOCKER" network ls -q --filter "label=com.docker.compose.project=$project") ]]
        rm "$root/compose-arm"
        "$MB03_DOCKER" image rm mb03-compose-probe:live >/dev/null
        printf 'PASS real Compose up, stop after SIGTERM and Core SIGKILL, held CLI exclusion, down removed project and network\n'
        # Derive a private, idle fixture from the cached image without
        # contacting a registry or starting the builder's original entrypoint.
        seed=$("$MB03_DOCKER" create --network none --entrypoint /bin/sh "$image" -c 'sleep 120')
        "$MB03_DOCKER" commit "$seed" mb03-managed:live >/dev/null
        if [[ -n ${MB03_PUBLISH_COMPOSE:-} ]]; then
            # Opt-in pinned standalone renderer. The health gate keeps up
            # alive until the test has verified its environment and lock.
            [[ ${MB03_PUBLISH_SHA256:-} =~ ^[a-f0-9]{64}$ ]]
            [[ $(sha256sum "$MB03_PUBLISH_COMPOSE" | cut -d' ' -f1) == "$MB03_PUBLISH_SHA256" ]]
            "$MB03_DOCKER" commit --change 'HEALTHCHECK --interval=1s --timeout=2s --retries=30 CMD test -f /tmp/mb03-ready' \
                "$seed" mb03-isolated:live >/dev/null
            mkdir "$root/publish-tmp"
            for phase in success crash; do
                isolated=rkisolated$(python3 -c 'import uuid;print(uuid.uuid4().hex)')
                DOCKER_HOST=unix:///var/run/docker.sock TMPDIR="$root/publish-tmp" RK_FIXTURE=outside \
                    dotnet "$pam_fixture" --isolated-publish-worker "$isolated" "$MB03_PUBLISH_COMPOSE" "$MB03_PUBLISH_SHA256" &
                worker_pid=$!
                for attempt in $(seq 1 180); do
                    member=$("$MB03_DOCKER" ps --no-trunc -q --filter "label=com.docker.compose.project=$isolated")
                    if [[ -n $member ]]; then break; fi
                    kill -0 "$worker_pid"
                    sleep .1
                done
                [[ $member =~ ^[a-f0-9]{64}$ ]]
                cli_pid=$(python3 - "$worker_pid" "$MB03_PUBLISH_COMPOSE" <<'PY'
from pathlib import Path
import sys
worker, executable = sys.argv[1:]
child, = [p for p in Path("/proc").glob("[0-9]*")
          if p.joinpath("exe").exists() and p.joinpath("exe").samefile(executable)
          and f"PPid:\t{worker}\n" in p.joinpath("status").read_text()]
keys = {v.partition(b"=")[0] for v in (child / "environ").read_bytes().split(b"\0") if v}
assert keys == set(b"HOME USERPROFILE DOCKER_CONFIG TEMP TMP TMPDIR DOCKER_HOST COMPOSE_DISABLE_ENV_FILE".split())
import fcntl, os
args = (child / "cmdline").read_bytes().split(b"\0")
assert b"up" in args
objects = set()
for option in (b"--file", b"--env-file"):
    arg = Path(os.fsdecode(args[args.index(option) + 1]))
    assert arg.parent == child / "fd" and arg.name.isdecimal()
    assert os.readlink(arg) == "/memfd:rk-compose-input (deleted)"
    with arg.open("rb") as handle:
        sealed = fcntl.fcntl(handle, fcntl.F_GET_SEALS)
        assert sealed & 15 == 15
        metadata = os.fstat(handle.fileno())
        assert metadata.st_nlink == 0 and metadata.st_mode & 0o777 == 0o400
        objects.add(metadata.st_ino)
assert len(objects) == 2
print(child.name)
PY
                )
                /usr/bin/flock -n -E 74 -x /dev/shm/RelaxKonOS.LocalEngineWrites.0.native true && exit 1 || [[ $? == 74 ]]
                [[ $("$MB03_DOCKER" exec "$member" printenv SOURCE LEVEL) == $'selected\nexplicit' ]]
                [[ -z $(find "$root/publish-tmp" -path '*/rk-compose-*/*' -print -quit) ]]
                printf 'PASS pinned Compose up has two distinct 0400 sealed anonymous inputs, no staged directory entries\n'
                if [[ $phase == crash ]]; then
                    MB03_DOCKER="$MB03_PUBLISH_COMPOSE" stop_real_cli
                    kill -KILL "$worker_pid"
                    wait "$worker_pid" || [[ $? == 137 ]]
                    worker_pid=
                fi
                "$MB03_DOCKER" exec "$member" touch /tmp/mb03-ready
                if [[ $phase == success ]]; then
                    wait "$worker_pid"
                    worker_pid=
                    [[ $(cat "$root/$isolated.id") == "$member" ]]
                else
                    MB03_DOCKER="$MB03_PUBLISH_COMPOSE" python3 "$(dirname "$0")/linux_engine_namespace_checks.py" "$pam_fixture" "$cli_pid"
                    [[ ! -e $root/$isolated.id ]]
                    [[ -z $(find "$root/publish-tmp" -path '*/rk-compose-*/*' -print -quit) ]]
                    printf 'PASS interrupted standalone up left no staged inputs, no success receipt\n'
                fi
                [[ $("$MB03_DOCKER" inspect -f '{{.State.Health.Status}}' "$member") == healthy ]]
                "$MB03_DOCKER" rm -fv "$member" >/dev/null
                "$MB03_DOCKER" network rm "${isolated}_default" >/dev/null
            done
            "$MB03_DOCKER" image rm mb03-isolated:live >/dev/null
            printf 'PASS standalone Compose pinned executable, exact closed environment, file inputs, native lock and post-crash exclusion\n'
        fi
        "$MB03_DOCKER" rm -v "$seed" >/dev/null
        touch "$root/managed-arm"
        "${compose_worker[@]}" managed "${target[@]}"
        [[ -f $root/managed-held ]]
        rm "$root/managed-arm"
        managed=relaxkonos-ca-${project#rkcli}
        managed_web=$managed-web-1
        [[ $("$MB03_DOCKER" inspect -f '{{.State.Status}}' "$managed_web") == running ]]
        [[ $("$MB03_DOCKER" exec "$managed_web" printenv RK_PROBE) == 'probe "中文" $HOME $(id) & *' ]]
        "$MB03_DOCKER" rm -fv "$managed_web" >/dev/null
        "$MB03_DOCKER" network rm "${managed}_private" >/dev/null
        ln -s docker "$root/bin/deployment cli"
        deploy_worker=(dotnet "$pam_fixture" --deployment-cli-worker)
        "${deploy_worker[@]}" stop "$project" &
        worker_pid=$!
        for attempt in $(seq 1 900); do
            if [[ -s $root/stopping-cli ]]; then break; fi
            kill -0 "$worker_pid"
            sleep .05
        done
        app_container=$(cat "$root/deployment-id")
        [[ $app_container =~ ^[a-f0-9]{64}$ ]]
        crash_stopping_worker "$app_container"
        [[ $("$MB03_DOCKER" inspect -f '{{.Name}}' "$app_container") == "/$project-next" ]]
        "$MB03_DOCKER" inspect -f '{{range .Config.Env}}{{println .}}{{end}}' "$app_container" | grep -Fx 'RK_PROBE=probe "中文" $HOME $(id) & *' >/dev/null
        "${deploy_worker[@]}" remove "$project"
        [[ $(cat "$root/deployment-writes") == $'build\nvolume\ncreate\nrename\nstart\nstop\nrm\nvolume' ]]
        [[ -z $("$MB03_DOCKER" volume ls -q --filter "name=^$project$") ]]
        "$MB03_DOCKER" image rm "$project:built" >/dev/null
        printf 'PASS deployment custom executable path, eight locked writes, literal container input, SIGKILL during stop and fresh cleanup\n'
        "$MB03_DOCKER" image rm mb03-managed:live >/dev/null
        printf 'PASS managed Compose up holds native lock, config uses placeholder, container received exact UTF-8 and shell metacharacters, test project removed\n'
        RELAXKONOS_TEST_PAM_SERVICE=sshd MB03_TEST_IMAGE="$image" python3 "$(dirname "$0")/run-authenticated-git-build-live.py" \
            "$root" "$server" "$pam_fixture" "$authenticated_commit"
        umount /run/docker.sock
        dispatch_count=4
    fi
    rm -f -- "$root/fetch-entered" "$root/release-fetch" "$root/cleanup-entered"
    "${worker[@]}" crash "$root" interrupted "$interrupted_commit" &
    worker_pid=$!
    for attempt in $(seq 1 400); do
        if [[ -s $root/crash-id ]]; then break; fi
        kill -0 "$worker_pid"
        sleep .05
    done
    [[ -s $root/crash-id ]]
    if [[ -n $server ]]; then
        # Stop only the actual CLI launched for this build, after BuildKit
        # began fetching. Its parent's relay will disappear on SIGKILL.
        cli_pid=$(tail -n 1 "$root/dispatches")
        stop_real_cli
    fi
    kill -KILL "$worker_pid"
    wait "$worker_pid" || [[ $? == 137 ]]
    worker_pid=
    if [[ -n $server ]]; then
        python3 "$(dirname "$0")/linux_engine_namespace_checks.py" "$pam_fixture" "$cli_pid"
    fi
    "${worker[@]}" recover "$root" interrupted "$interrupted_commit"
    "${worker[@]}" recover "$root" interrupted "$interrupted_commit"
    [[ $(wc -l < "$root/dispatches") -eq $dispatch_count && ! -e $root/cleanup-entered \
        && -z $(docker image ls -q --filter 'reference=relaxkonos-git:*') ]]
    printf 'PASS GIT BUILDKIT NO REPLAY: %s real dispatches, no restart cleanup dispatch\n' "$dispatch_count"
    docker buildx rm mb03-live >/dev/null 2>&1 || :
    docker rm -fv mb03-builder >/dev/null
    touch "$root/release-fetch"
fi
docker network rm mb03-git >/dev/null
[[ -z $(docker ps -aq) ]]
printf 'PASS MB-03 PRIVATE DOCKER CLEANUP: dedicated container and network removed\n'
