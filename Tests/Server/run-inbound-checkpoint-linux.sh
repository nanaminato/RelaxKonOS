#!/usr/bin/env bash
# Run an isolated copy of the actual CLI. No access to host service data, sockets or network.
set -euo pipefail
dir=$(realpath -- "$1")
server=$(realpath -- "$2")
fixture=$(realpath -e -- "$(dirname "$0")/inbound-checkpoint-source.py")
test -f "$dir/RelaxKonOS.Server.Tests.dll"
test -f "$server/RelaxKonOS.Server.dll"
test -f "$server/RelaxKonOS.Server.deps.json"
exec bwrap --unshare-all --die-with-parent --clearenv --setenv PATH /usr/bin \
    --ro-bind /usr /usr --symlink usr/bin /bin --symlink usr/lib /lib --symlink usr/lib64 /lib64 \
    --dev /dev --proc /proc --tmpfs /tmp --dir /etc --dir /var --dir /run --dir /work/home \
    --ro-bind "$fixture" /source.py --ro-bind "$dir" /test --ro-bind "$server" /server --chdir /work --setenv HOME /work/home --setenv DOTNET_PROCESSOR_COUNT 1 \
    --setenv Observability__InstanceId "$(cat /proc/sys/kernel/random/uuid)" \
    /bin/bash -euo pipefail <<'CHECK'
umask 077
trap 'echo "FAIL inbound checkpoint at line $LINENO, status $?" >&2' ERR
dotnet /test/RelaxKonOS.Server.Tests.dll --inbound-checkpoint-fixture
echo "PASS created isolated protected fixtures"
cli() { dotnet /server/RelaxKonOS.Server.dll inbound-checkpoint "$@"; }
refuse() {
    local rc=0
    cli "$@" >reply || rc=$?
    if [[ $rc != 66 || -s reply ]]; then
        echo "FAIL expected refusal at line ${BASH_LINENO[0]}, status $rc, output bytes $(wc -c <reply)" >&2
        exit 1
    fi
}
restore() {
    mkdir -p /var/lib/relaxkonos/proxy/state /etc/relaxkonos/proxy
    cp "$1"/state/* /var/lib/relaxkonos/proxy/state/
    cp "$1"/config/* /etc/relaxkonos/proxy/
}
snapshot() { find /var/lib/relaxkonos /etc/relaxkonos home -type f -exec sha256sum {} + | sort; }
refuse export
restore latest
snapshot >before
cli export >reference
grep -Exq 'RK-INBOUND-1-[A-F0-9]{64}' reference
cli verify <reference >reply
test ! -s reply
cat reference reference | refuse verify
Server__Mode=user refuse export
Observability__InstanceId=$(cat /proc/sys/kernel/random/uuid) refuse verify <reference
snapshot >after
cmp before after
echo 'PASS production checkpoint checked original authority without writing state, refused duplicate input, personal mode and foreign identity'
ln /var/lib/relaxkonos/proxy/state/proxy-server.protected alias
refuse export
unlink alias
cli verify <reference
echo 'PASS refused hard-linked ledger and accepted original after alias removal'
reject_start() {
    local rc=0
    RELAXKONOS_INBOUND_RECOVERY_CHECKPOINT="$1" timeout 12 dotnet /server/RelaxKonOS.Server.dll "${@:2}" >reply || rc=$?
    test "$rc" = 66 && test ! -s reply || exit 1
}
reject_start ''
reject_start 'bad'
restore old
reject_start "$(cat reference)"
echo 'PASS Core refused empty, malformed and superseded recovery references before normal startup'
cli export >earlier
refuse verify <reference
cli verify <earlier
restore latest
refuse verify <earlier
cli verify <reference
echo 'PASS Linux isolated Server rejected coherent pre-revocation restoration, accepted latest protected files under original keys'
# Resolve only the synthetic service identity, never mount the host account database.
printf 'rk-check:x:%s:%s::/work/home:/bin/false\n' "$(id -u)" "$(id -g)" >/etc/passwd
python3 -IB /source.py
snapshot >after
cmp before after
CHECK
