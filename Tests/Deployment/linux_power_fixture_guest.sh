#!/usr/bin/env bash
# Only the dedicated, offline guest with a freshly generated RKPOWER filesystem.
set -Eeuo pipefail
grep -qw rkpower=isolated /proc/cmdline
[[ $EUID == 0 && $(findmnt -n -o SOURCE /) == /dev/sda1 && $(blkid -s LABEL -o value /dev/sda1) == RKPOWER ]]
[[ ! -e /sys/class/net/eth0 && $(ls /sys/class/net) == lo && -f /mnt/server.zip ]]
umask 022
exec 5>/dev/ttyS0
trap 'systemctl poweroff --no-block' EXIT
report() { printf 'RK %s\n' "$*" >&5; }
diagnostics() {
    local code=$? line=$1
    report "FAIL line=$line code=$code"
    if [[ -f /run/check.log ]]; then
        systemctl show relaxkonos-server.service relaxkonos-proxy-expiry.service -p LoadState -p ActiveState -p Result -p ExecMainStatus >&5 || :
        grep -Eo 'LinuxUser test step [0-9]+ failed|command not found|No such file or directory|Required system tool is missing: [a-z0-9]+|permission denied|[a-z0-9.-]+\.sh: line [0-9]+|Failed to [a-z]+ [a-z.-]+|Health check failed|not installed|timed out|No space left on device|read-only file system|unrecognized option' /run/check.log | tail -6 >&5 || :
    fi
}
trap 'diagnostics $LINENO' ERR
report "offline disk verified"
cd /root
exec > /run/check.log 2>&1
if [[ -x /usr/bin/mawk && ! -e /usr/bin/awk ]]; then ln -s mawk /usr/bin/awk; fi
mkdir -p /etc/ssl /var/lib/dbus
[[ -f /etc/ssl/openssl.cnf ]] || printf '[req]\ndistinguished_name=dn\n[dn]\n' > /etc/ssl/openssl.cnf
sha256sum -c /mnt/bundle.sha
if [[ ! -d /opt/bundle ]]; then unzip -qq /mnt/server.zip -d /opt/bundle; fi
if [[ -f /mnt/docker.sh ]]; then
    source /mnt/docker.sh
    report DONE
    exit 0
fi
if [[ -f /mnt/user.sh ]]; then
    home=/home/rktest
    record=$home/state/relaxkonos/install-state.json
    step=initial
    if [[ ! -f phase ]]; then
        printf 'rktest:x:1100:1100:tester:/home/rktest:/bin/bash\n' >> /etc/passwd
        printf 'rktest:x:1100:\n' >> /etc/group
        printf 'rktest:!:20000:0:99999:7:::\n' >> /etc/shadow
        printf 'auth required pam_unix.so\naccount required pam_unix.so\nsession required pam_unix.so\n' > /etc/pam.d/login
        install -d -m 700 -o 1100 -g 1100 "$home"
        chmod -R a+rX /opt/bundle
    else
        step=$(cat phase)
        [[ $(cat previous) != "$(cat /proc/sys/kernel/random/boot_id)" ]]
        sha256sum -c record.sha
    fi
    [[ $(findmnt -n -o FSTYPE /run) == tmpfs && ! -e /run/rkpower ]]
    install -d -m 700 -o 1100 -g 1100 /run/rkpower
    report "begin LinuxUser $step"
    if [[ -f /mnt/fault.sh ]]; then
        [[ $step == initial && ! -e /mnt/cut.id ]]
        source /mnt/fault.sh
        exit 0
    fi
    setpriv --reuid=1100 --regid=1100 --clear-groups env -i PATH=/usr/bin:/usr/sbin HOME="$home" \
        bash /mnt/user.sh "$step" &
    child=$!
    if [[ $step == record ]]; then
        wait "$child"
        sha256sum -c record.sha
        report 'PASS LinuxUser incomplete identity refused on cold boot, record unchanged'
        report DONE
        exit 0
    fi
    for i in {1..900}; do
        if [[ -s /run/rkpower/ready ]]; then
            [[ -f /run/rkpower/ready && ! -L /run/rkpower/ready && -f $record && ! -L $record ]]
            point=$(cat "/run/rkpower/ready")
            if [[ $step == initial ]]; then
                [[ $point == database ]]
                if [[ ! -f /mnt/cut.id ]]; then
                    [[ -f /run/rkpower/retain-recovered && -f /run/rkpower/writer-recovered ]]
                    [[ -f /run/rkpower/active-checked ]]
                    report 'PASS LinuxUser linked lock, empty-store rekey and five mismatched maintenance actions refused, verified repair healthy'
                    report 'PASS LinuxUser orphan WAL refused, missing audit key not regenerated, changed installation root refused'
                    report 'PASS LinuxUser launcher replay and policy conflict verified, changed identity refused, original keys and three markers verified on reinstall'
                    report 'PASS LinuxUser writer exited after anonymous header, no visible snapshot, identity and three databases verified on reinstall'
                fi
                report 'PASS LinuxUser healthy, captured identity and seeded three databases'
            else
                [[ $step == database && $point == record ]]
                report 'PASS LinuxUser new boot, original keys and three SQLite markers recovered, quick_check passed'
            fi
            sha256sum "$record" > record.sha
            cat /proc/sys/kernel/random/boot_id > previous
            printf '%s\n' "$point" >phase
            if [[ -f /mnt/cut.id ]]; then
                # Durably record only the harness phase. The uninstaller must
                # order its own deletes without an extra filesystem-wide flush.
                python3 -I - <<'PY'
import os
for name in ("record.sha", "previous", "phase", "."):
    fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)
PY
                kill -0 "$child"
                report "CUT $point $(cat /mnt/cut.id)"
                sleep 90
                exit 94
            fi
            sync -f /root
            report "SHUTDOWN $point"
            exit 0
        fi
        if ! kill -0 "$child" 2>/dev/null; then wait "$child"; exit 96; fi
        sleep .2
    done
    exit 97
fi
base=/opt/bundle/deployment/bootstrap
store=/var/lib/relaxkonos
state=$store/install-state.json
program=/opt/relaxkonos
original=/root/original
envfile=/etc/relaxkonos/server.env
install_candidate() {
    bash "$base/install-relaxkonos.sh" --non-interactive --mode system --bundle /opt/bundle \
        --network local --server-port 5000 --file-access restricted --administrator-file-access restricted \
        --root-file-access restricted --certificate-mode none --guardian-enabled false --auto-start true
    systemctl is-active --quiet relaxkonos-server.service
    curl -fsS http://127.0.0.1:5000/healthz >/dev/null
}
verify_record() {
    setpriv --reuid=991 --regid=991 --clear-groups python3 -I - "$store/server/relaxkonos.db" <<'PY'
import sqlite3, sys
with sqlite3.connect("file:" + sys.argv[1] + "?mode=ro", uri=True) as db:
    assert db.execute("pragma quick_check").fetchall() == [("ok",)]
    assert db.execute("select relative_path from git_build_roots").fetchall() == [("server/custom/git",)]
PY
}
identity() {
    python3 -I - "$state" "$1" <<'PY'
import hashlib,json,sys,pathlib,re
state=json.loads(pathlib.Path(sys.argv[1]).read_bytes())
assert state['mode']=='linuxSystem' and re.fullmatch('rki-[a-f0-9]{32}',state['installationId'])
lines=[s for s in pathlib.Path(sys.argv[2]).read_bytes().splitlines() if s.startswith(
    (b'Jwt__Secret=',b'Observability__InstanceId=',b'Observability__AuditHmacKey='))]
assert len(lines)==3 and all(len(s.split(b'=',1)[1])>0 for s in lines)
print(state['installationId'], hashlib.sha256(b'\n'.join(lines)).hexdigest())
PY
}
check_orphan_store() {
    local payload=/opt/bundle/payload/linux
    mkdir -p "$store/server"
    printf retained > "$store/server/event-alerts.db-wal"
    if bash "$base/install-relaxkonos.sh" --non-interactive --mode system --bundle /opt/bundle \
        --network local --guardian-enabled false >/run/refused 2>&1; then exit 96; else [[ $? == 65 ]]; fi
    grep -Fq 'Missing or changed retained identity.' /run/refused
    if bash /opt/bundle/deployment/linux/install-relaxkonos-services.sh "$program" \
        "$payload/server/RelaxKonOS.Server" "$payload/guardian/RelaxKonOS.Guardian.Agent" \
        "$payload/privileged-helper/RelaxKonOS.PrivilegedHelper" 5000 http://127.0.0.1:5000 \
        --guardian-enabled false >/run/refused 2>&1; then exit 96; else [[ $? == 65 ]]; fi
    grep -Fq 'Existing platform identity is missing or invalid.' /run/refused
    [[ ! -e $program && ! -e $state && ! -e $envfile && $(cat "$store/server/event-alerts.db-wal") == retained ]]
    rm -- "$store/server/event-alerts.db-wal"
    rmdir "$store/server" "$store"
    report 'PASS LinuxSystem bootstrap and services installer refused orphan WAL without publishing identity'
}
check_active_store() {
    local action pid
    pid=$(systemctl show relaxkonos-server.service -p MainPID --value)
    [[ $pid =~ ^[1-9][0-9]*$ ]]
    cp -p "$state" /run/active.json
    python3 -I - "$state" <<'PY'
import pathlib, sys
path = pathlib.Path(sys.argv[1])
path.write_bytes(b'{"ver\\u0073ion":"wrong",' + path.read_bytes()[1:])
PY
    sha256sum "$state" "$envfile" > active.sha
    for action in upgrade repair rollback configure; do
        if bash "$base/install-relaxkonos.sh" --non-interactive --mode system --action "$action" \
            --expected-installation-id "$id" >/run/refused 2>&1; then exit 96; else [[ $? == 65 ]]; fi
        grep -Fq 'Invalid installation record or active identity.' /run/refused
        sha256sum -c active.sha
        [[ $(systemctl show relaxkonos-server.service -p MainPID --value) == "$pid" ]]
        curl -fsS http://127.0.0.1:5000/healthz >/dev/null
    done
    cp -p /run/active.json "$state"
    rm -- "$program/current"
    bash "$base/install-relaxkonos.sh" --non-interactive --mode system --action repair \
        --expected-installation-id "$id" >/run/repaired 2>&1
    [[ -L $program/current && $(identity "$envfile") == "$(cat "$original")" ]]
    curl -fsS http://127.0.0.1:5000/healthz >/dev/null
    verify_record
    report 'PASS LinuxSystem duplicate record refused for four actions without restart, same identity repaired and healthy'
}
check_retained_store() {
    bash /mnt/retain.sh linuxSystem "$id" >/run/retained
    [[ ! -e $program && ! -e $envfile && $(identity "$store/deployment/server.env") == "$(cat "$original")" ]]
    sha256sum "$state" "$store/deployment/server.env" "$store"/server/{relaxkonos,event-alerts,security-audit}.db > retained.sha
    if bash "$base/install-relaxkonos.sh" --non-interactive --mode system --bundle /opt/bundle \
        --network local --install-root /opt/other --guardian-enabled false >/run/refused 2>&1; then
        exit 96
    else
        [[ $? == 65 ]]
    fi
    grep -Fq 'Missing or changed retained identity.' /run/refused
    [[ ! -e /opt/other && ! -e $program && ! -e $envfile ]]
    sha256sum -c retained.sha
    install_candidate
    [[ $(identity "$envfile") == "$(cat "$original")" ]]
    verify_record
    report 'PASS LinuxSystem launcher replay and policy conflict verified, changed root refused, three databases unchanged, retained identity and custom Git root recovered'
}
remove_at() {
    local stage=$1 id=$2 path=$base/uninstall-relaxkonos.sh
    # Interpose only on the selected rm invocation in the stock uninstaller.
    # Preserve all other invocations and keep the production package byte-identical.
    RK_STOP="$stage" bash -c '
        rm() {
            if [[ $# == 2 && $1 == -- &&
                ( ( $RK_STOP == database && $2 == /var/lib/relaxkonos/.purge-sqlite ) ||
                  ( $RK_STOP == record && $2 == /var/lib/relaxkonos/install-state.json ) ) ]]; then
                [[ ! -e /opt/relaxkonos && ! -e /var/lib/relaxkonos/server ]] || exit 91
                test -f "$2" || exit 92
                if [[ $RK_STOP == record ]]; then test ! -e /var/lib/relaxkonos/deployment || exit 93; fi
                sha256sum /var/lib/relaxkonos/install-state.json > /root/record.sha
                cat /proc/sys/kernel/random/boot_id > /root/previous
                printf "%s\n" "$RK_STOP" > /root/phase
                if [[ -f /mnt/cut.id ]]; then
                    # Flush only our out-of-band test markers. Do not issue a
                    # filesystem sync or request an orderly shutdown before the cut.
                    python3 -I - <<PY
import os
for name in ("original", "record.sha", "previous", "phase", "."):
    fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW)
    os.fsync(fd)
    os.close(fd)
PY
                    printf "RK CUT %s %s\n" "$RK_STOP" "$(cat /mnt/cut.id)" >/dev/ttyS0
                    sleep 90
                    exit 94
                fi
                sync -f /root
                printf "RK SHUTDOWN %s\n" "$RK_STOP" >/dev/ttyS0
                systemctl poweroff --no-block
                sleep 60
                exit 94
            fi
            command rm "$@"
        }
        source "$0" "$@"
    ' "$path" --non-interactive --expected-installation-id "$id" --remove-data
    return 95
}
if [[ -f /mnt/fault.sh ]]; then
    [[ ! -e phase && ! -e $program && ! -e $store && ! -e $original && ! -e /mnt/cut.id ]]
    step=initial
    report "begin LinuxSystem initial"
    source /mnt/fault.sh
    exit 0
fi
if [[ ! -e phase ]]; then
    [[ ! -e $program && ! -e $store && ! -e $original ]]
    report 'begin installed LinuxSystem release'
    if [[ ! -e /mnt/cut.id ]]; then check_orphan_store; fi
    override=/run/systemd/system/relaxkonos-server.service.d
    mkdir -p "$override"
    printf '[Service]\nEnvironment=GitBuilds__RootDirectory=data/custom/git\n' > "$override/power.conf"
    install_candidate
    verify_record
    rm -- "$override/power.conf"
    systemctl daemon-reload
    identity "$envfile" > "$original"
    read -r id _ < "$original"
    report 'PASS LinuxSystem healthy, installation identity captured'
    if [[ ! -e /mnt/cut.id ]]; then check_active_store; check_retained_store; fi
    remove_at database "$id"
fi
[[ $(cat previous) != "$(cat /proc/sys/kernel/random/boot_id)" && ! -e $program && ! -e $store/server ]]
sha256sum -c record.sha
read -r id _ < "$original"
case $(cat phase) in
    database)
        [[ -s $store/.purge-sqlite && $(identity "$store/deployment/server.env") == "$(cat "$original")" ]]
        report 'PASS new boot after database removal, original identity and staged copy present'
        install_candidate
        [[ $(identity "$envfile") == "$(cat "$original")" && ! -e $store/.purge-sqlite ]]
        verify_record
        report 'PASS healthy reinstall recovered original installation, signing identity and registered custom root with SQLite quick_check'
        remove_at record "$id"
        ;;
    record)
        [[ $(ls -A "$store") == install-state.json ]]
        if bash "$base/install-relaxkonos.sh" --non-interactive --mode system --bundle /opt/bundle \
            --network local --server-port 5000 --guardian-enabled false --auto-start true > /run/refused 2>&1; then exit 96; fi
        grep -Fq 'Missing or changed retained identity.' /run/refused
        sha256sum -c record.sha
        [[ $(ls -A "$store") == install-state.json && ! -e $program && ! -e $envfile ]]
        if systemctl is-active --quiet relaxkonos-server.service; then exit 97; fi
        report 'PASS new boot with only installation record, reinstall refused and record unchanged'
        report 'DONE'
        ;;
    *) exit 98 ;;
esac
