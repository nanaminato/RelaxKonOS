#!/bin/sh
# Only for the isolated test container, with a private, empty tmpfs mounted at /run.
set -eu
test -f /.dockerenv
grep -q ' /run tmpfs ' /proc/mounts
test "$(id -u)" != 0
test ! -e /run/systemd
mkdir -p /run/systemd/system
export DOTNET_ENVIRONMENT=Production Server__Mode=system GuardianAgent__Enabled=false
export PrivilegedHelper__SocketPath=/run/absent.sock EventAlerts__Enabled=false
export Observability__InstanceId=1032aa61-4c68-40ef-ae94-7eeea3ea1247
cd /tmp
umask 077
mkdir -p /tmp/data/log
export Observability__LogDirectory=/tmp/data/log Observability__AuditDatabasePath=/tmp/data/audit.db
Observability__AuditHmacKey=$(head -c 32 /dev/urandom | base64)
export Observability__AuditHmacKey
for worker in docker guardian tunnel; do
    dir=/run/relaxkonos-$worker-watch
    mkdir -m 700 "$dir"
    dotnet /test/RelaxKonOS.Server.dll "$worker-watch-worker" >"$worker.log" 2>&1 &
    first=$!
    for i in $(seq 1 80); do
        if grep -q 'Application started' "$worker.log"; then break; fi
        if ! kill -0 "$first" 2>/dev/null; then cat "$worker.log"; wait "$first"; exit 1; fi
        sleep .1
    done
    grep -q 'Application started' "$worker.log" || { cat "$worker.log"; exit 1; }
    test -f "$dir/owner"
    duplicate=0
    timeout 6 dotnet /test/RelaxKonOS.Server.dll "$worker-watch-worker" || duplicate=$?
    test "$duplicate" = 75
    kill -0 "$first"
    mv "$dir/owner" "$dir/previous"
    : > "$dir/owner"
    for i in $(seq 1 100); do
        kill -0 "$first" 2>/dev/null || break
        sleep .1
    done
    if kill -0 "$first" 2>/dev/null; then echo "FAIL $worker still running"; exit 1; fi
    lost=0
    wait "$first" || lost=$?
    test "$lost" = 75
    dotnet /test/RelaxKonOS.Server.dll "$worker-watch-worker" >"$worker-new.log" 2>&1 &
    successor=$!
    for i in $(seq 1 80); do
        if grep -q 'Application started' "$worker-new.log"; then break; fi
        sleep .1
    done
    grep -q 'Application started' "$worker-new.log"
    kill -TERM "$successor"
    wait "$successor"
    echo "PASS $worker duplicate=$duplicate original=$lost successor=0"
done
