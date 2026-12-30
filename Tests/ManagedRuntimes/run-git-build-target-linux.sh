#!/usr/bin/env bash
# Run against a published ServerModules.Tests assembly. No running Docker engine is required.
set -euo pipefail
umask 077
tests=$(realpath "${1:?ServerModules.Tests.dll}")
root=$(mktemp -d /tmp/rk-git-target.XXXXXXXX)
trap 'rm -rf -- "$root"' EXIT
REAL_DOCKER=$(command -v docker)
export HOME="$root" DOCKER_CONFIG="$root/config" TARGET_ROOT="$root" REAL_DOCKER
mkdir "$root/bin" "$DOCKER_CONFIG"
unset DOCKER_HOST DOCKER_CONTEXT DOCKER_TLS DOCKER_TLS_VERIFY DOCKER_CERT_PATH BUILDX_CONFIG
"$REAL_DOCKER" --host "unix://$root/private.sock" buildx version >/dev/null
touch "$root/private-engine"
cat /proc/sys/kernel/random/uuid > "$root/owner"
# Use an unreachable endpoint in the temporary CLI profile. Never dispatch a build.
"$REAL_DOCKER" context create offhost --docker host=tcp://127.0.0.1:1 >/dev/null
"$REAL_DOCKER" context use offhost >/dev/null
cat > "$root/bin/docker" <<'CLI'
#!/usr/bin/env bash
set -euo pipefail
printf 'invoked\n' >> "$TARGET_ROOT/invocations"
if [[ $1 == context && $2 == inspect && $# == 4 ]]; then
    target=$("$REAL_DOCKER" "$@")
    [[ $target == tcp://127.0.0.1:1 ]]
    echo "$target"
    printf 'context\n' >> "$TARGET_ROOT/commands"
    exit 0
elif [[ $1 == --host && $2 == unix:///proc/"$PPID"/fd/* && $3 == buildx && $4 == inspect && $5 == mb03-live && $# == 5 ]]; then
    [[ $DOCKER_HOST == "$2" && -z ${DOCKER_CONTEXT:-} && -z ${BUILDKIT_HOST:-} && -z ${BUILDX_BUILDER:-} && -z ${DOCKER_TLS_VERIFY:-} ]]
    [[ -S ${2#unix://} && ! ${2#unix://} -ef "$TARGET_ROOT/private.sock" ]]
    mv "$TARGET_ROOT/private.sock" "$TARGET_ROOT/original.sock"
    python3 -c 'import socket, sys; socket.socket(socket.AF_UNIX).bind(sys.argv[1])' "$TARGET_ROOT/private.sock"
    [[ ! ${2#unix://} -ef "$TARGET_ROOT/original.sock" && ! ${2#unix://} -ef "$TARGET_ROOT/private.sock" ]]
    python3 - "${2#unix://}" <<'CLIENT'
import socket, sys
with socket.socket(socket.AF_UNIX) as client:
    client.settimeout(5)
    client.connect(sys.argv[1])
    client.sendall(b"fixture")
    client.shutdown(socket.SHUT_WR)
    with client.makefile('rb') as response:
        assert response.read() == b"original"
CLIENT
    if "$REAL_DOCKER" "$@"; then exit 91; fi
    printf 'private\n' >> "$TARGET_ROOT/commands"
else
    exit 90
fi
exit 1
CLI
chmod 0700 "$root/bin/docker"
export PATH="$root/bin:$PATH"
worker=(dotnet "$tests" --git-build-native-worker refuse "$root")
sha=$(printf 'a%.0s' {1..40})
DOCKER_CONTEXT=offhost DOCKER_HOST="unix://$root/private.sock" "${worker[@]}" explicit "$sha"
DOCKER_HOST=tcp://127.0.0.1:1 "${worker[@]}" remote "$sha"
[[ ! -e $root/invocations ]]
"${worker[@]}" profile "$sha"
[[ $(cat "$root/commands") == context && $(wc -l < "$root/invocations") == 1 ]]
python3 - "$root/private.sock" <<'PY' &
import socket, sys
with socket.socket(socket.AF_UNIX) as listener:
    listener.bind(sys.argv[1])
    listener.listen(4)
    while True:
        with listener.accept()[0] as connection:
            if connection.recv(512).startswith(b"HEAD /_ping "):
                connection.sendall(b"HTTP/1.1 200 OK\r\n\r\n")
                if connection.recv(512) == b"fixture":
                    assert not connection.recv(1)
                    connection.sendall(b"original")
PY
server=$!
trap 'kill "$server" 2>/dev/null || true; wait "$server" || true; rm -rf -- "$root"' EXIT
for attempt in $(seq 1 100); do
    [[ -S "$root/private.sock" ]] && break
    sleep .02
done
[[ -S "$root/private.sock" ]]
DOCKER_HOST="unix://$root/private.sock" BUILDKIT_HOST=tcp://127.0.0.1:1 BUILDX_BUILDER=other DOCKER_TLS_VERIFY=1 \
    "${worker[@]}" private "$sha"
[[ $(cat "$root/commands") == $'context\nprivate' && $(wc -l < "$root/invocations") == 2 ]]
printf 'PASS Git module used only local context inspection and one verified private Buildx relay across socket replacement, no build or cleanup\n'
