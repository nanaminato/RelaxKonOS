#!/usr/bin/env bash
# Sourced by the offline RKPOWER guest only. Never map a pre-existing device.
set -Eeuo pipefail
[[ $EUID == 0 && $step == initial && $PWD == /root ]]
grep -qw rkpower=isolated /proc/cmdline
[[ $(blkid -s LABEL -o value /dev/sda1) == RKPOWER && $(ls /sys/class/net) == lo ]]
[[ $(findmnt -n -o FSTYPE /run) == tmpfs && -f /mnt/fault.sh && ! -e /mnt/cut.id ]]
control=/run/rkpower
image=/run/rkblock/state.img
mkdir -m 700 /run/rkblock
if [[ -f /mnt/user.sh ]]; then
    [[ $home == /home/rktest ]]
    mountpoint=$home/state
    mkdir -m 700 "$mountpoint"
else
    [[ $store == /var/lib/relaxkonos && ! -e $store && ! -e /var/lib/relaxkonos-deployment ]]
    mountpoint=/var/lib
    record=$state
    mkdir -m 700 "$control"
fi
truncate -s 128M "$image"
mkfs.ext4 -q -F -b 4096 -O has_journal,extents,dir_index -E lazy_itable_init=0,lazy_journal_init=0 "$image"
if [[ ! -c /dev/mapper/control ]]; then
    [[ $(cat /sys/class/misc/device-mapper/dev) == 10:236 ]]
    mkdir -p /dev/mapper
    mknod /dev/mapper/control c 10 236
fi
dm() { dmsetup --noudevsync "$@" ; }
verify_mapping() {
    [[ $(cat "/sys/block/${loop##*/}/loop/backing_file") == "$image" ]]
    [[ $(cat /sys/block/dm-0/dm/name) == rk-power-io ]]
}
attach() {
    [[ -f $image && ! -L $image && $(stat -c %h:%s "$image") == 1:134217728 ]]
    if compgen -G '/sys/block/dm-*' >/dev/null; then exit 97; fi
    loop=$(losetup --find --show --nooverlap "$image")
    [[ $loop =~ ^/dev/loop[0-9]+$ && $(cat "/sys/block/${loop##*/}/loop/backing_file") == "$image" ]]
    dm create rk-power-io --table "0 262144 linear $loop 0"
    verify_mapping
    mount -t ext4 -o noatime,errors=remount-ro,commit=60 /dev/dm-0 "$mountpoint"
    [[ $(findmnt -rn -o MAJ:MIN -M "$mountpoint") == "$(cat /sys/block/dm-0/dev)" ]]
}
detach() {
    verify_mapping
    umount "$mountpoint"
    dm remove rk-power-io
    losetup -d "$loop"
}
prepare_system() {
    local override=/run/systemd/system/relaxkonos-server.service.d id status=0
    if [[ $point == database ]]; then
        mkdir -p "$override"
        printf '[Service]\nEnvironment=GitBuilds__RootDirectory=data/custom/git\n' > "$override/power.conf"
        install_candidate
        rm -- "$override/power.conf"
        systemctl daemon-reload
        identity "$envfile" > "$original"
    else
        [[ $(identity "$store/deployment/server.env") == "$(cat "$original")" ]]
        install_candidate
        [[ $(identity "$envfile") == "$(cat "$original")" && ! -e $store/.purge-sqlite ]]
        read -r id _ < "$original"
        sha256sum /var/lib/relaxkonos-deployment/uninstall.json "$state" > before-retry.sha
        bash "$base/uninstall-relaxkonos.sh" --non-interactive --expected-installation-id "$id" \
            --remove-data --resume-plan "$(cat /run/failed-plan)" >/run/retry 2>&1 || status=$?
        [[ $status == 66 ]]
        grep -Fq 'Uninstall authorization or previous receipt could not be verified.' /run/retry
        sha256sum -c before-retry.sha
        systemctl is-active --quiet relaxkonos-server.service
        curl -fsS http://127.0.0.1:5000/healthz >/dev/null
        report 'PASS stale running plan refused after reinstall, service healthy and journal unchanged'
    fi
    verify_record
    if [[ $point == record ]]; then touch "$control/recovered"; fi
    sync -f "$mountpoint"
}
purge_system() {
    local id status=0
    read -r id _ < "$original"
    # Pause only the installed directory sync. Run its unmodified stdin and
    # preserve the interpreter status even when the kernel rejects the write.
    RK_POINT=$point bash -c '
        python3() {
            local status=0 folder=/run/rkpower
            if [[ ${FUNCNAME[1]} == sync_purge_directory && $# == 3 && $1 == -I && $2 == - &&
                  $3 == /var/lib/relaxkonos && ! -e $3/server &&
                  ( ( $RK_POINT == database && -s $3/.purge-sqlite ) ||
                    ( $RK_POINT == record && ! -e $3/install-state.json && ! -e $3/deployment ) ) ]]; then
                printf %s "$RK_POINT" > "$folder/pending"
                mv "$folder/pending" "$folder/ready"
                for i in {1..400}; do
                    if [[ -e $folder/go ]]; then
                        command python3 "$@" 2>"$folder/error" || status=$?
                        sed -nE "s/^OSError: \\[Errno ([0-9]+)\\].*/\\1/p" "$folder/error" > "$folder/errno"
                        cat "$folder/error" >&2
                        return "$status"
                    fi
                    sleep .1
                done
                exit 91
            fi
            command python3 "$@"
        }
        source "$0" "$@"
    ' "$base/uninstall-relaxkonos.sh" --non-interactive --expected-installation-id "$id" --remove-data \
        > /run/purge 2>&1 || status=$?
    [[ $status == 66 && ! -e $program ]]
    grep -Fq 'Uninstall authorization or previous receipt could not be verified.' /run/purge
}
check_journal() {
    python3 -I - <<'PY'
import json, pathlib
lines = pathlib.Path("/run/purge").read_text().splitlines()
receipt, = [json.loads(line.split(" ", 1)[1]) for line in lines if line.startswith("uninstall-execution ")]
assert receipt["succeeded"] is False and not receipt["notExecuted"]
assert receipt["recoveryMaterialPreserved"] is False
failure, = receipt["failed"]
assert failure["stage"] == "CleanPlatformData" and failure["errorCode"] == "uninstall.system_data_failed"
journal = json.loads(pathlib.Path("/var/lib/relaxkonos-deployment/uninstall.json").read_bytes())
assert journal["state"] == "running" and "receipt" not in journal
assert journal["scope"]["planId"] == receipt["planId"]
pathlib.Path("/run/failed-plan").write_text(receipt["planId"])
PY
    report "PASS $point CleanPlatformData uninstall.system_data_failed, journal finish refused exit=66"
    report "PASS $point journal still running with same plan after remount"
}
refuse_system() {
    [[ $(ls -A "$store") == install-state.json ]]
    if bash "$base/install-relaxkonos.sh" --non-interactive --mode system --bundle /opt/bundle \
        --network local --server-port 5000 --guardian-enabled false --auto-start true >/run/refused 2>&1; then exit 96; fi
    grep -Fq 'Missing or changed retained identity.' /run/refused
    [[ $(ls -A "$store") == install-state.json && ! -e $program && ! -e $envfile ]]
    if systemctl is-active --quiet relaxkonos-server.service; then exit 97; fi
}
# Run the release's own recovery code and stop at the parent fsync while
# the snapshot is still linked. No syscall return values are replaced.
fail_restore() {
    local status=0
    mkdir -m 755 /run/rk-restore
    cat >/run/rk-restore/python3 <<'HOOK'
#!/bin/bash
set -eu
if [[ ${1:-} == -I && ${2:-} == - && (
      ( $EUID == 1100 && ${3:-} == reinstall && ${5:-} == /home/rktest/state/relaxkonos ) ||
      ( $EUID == 0 && ${3:-} == /var/lib/relaxkonos && ${4:-} == /opt/relaxkonos && $# == 5 ) ) ]]; then
    exec /usr/bin/python3 -I -c '
import os, pathlib, sys, time
state = pathlib.Path(sys.argv[3] if os.geteuid() else sys.argv[1])
control = pathlib.Path("/run/rkpower")
flush = os.fsync
def watch(fd):
    if not os.path.samefile(fd, state):
        return flush(fd)
    assert (state / ".purge-sqlite").is_file() and (state / "server").is_dir()
    with (control / "pending").open("x") as signal:
        signal.write("restore")
    os.rename(control / "pending", control / "ready")
    for _ in range(400):
        if (control / "go").exists():
            try:
                return flush(fd)
            except OSError as error:
                (control / "errno").write_text(str(error.errno))
                raise
        time.sleep(.1)
    os._exit(91)
os.fsync = watch
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<release recovery>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
HOOK
    chmod 755 /run/rk-restore/python3
    if [[ -f /mnt/user.sh ]]; then
        setpriv --reuid=1100 --regid=1100 --clear-groups env -i PATH=/run/rk-restore:/usr/bin:/usr/sbin \
            HOME="$home" XDG_DATA_HOME="$home/data" XDG_STATE_HOME="$home/state" \
            XDG_CACHE_HOME="$home/cache" XDG_CONFIG_HOME="$home/config" \
            /opt/bundle/deployment/user/relaxkon install --bundle /opt/bundle --port 5000 --guardian-enabled false \
            > /run/failed-restore 2>&1 || status=$?
        [[ $status == 64 && ! -e $home/data/server ]]
        grep -Fq 'database files changed after interrupted purge or recovery failed' /run/failed-restore
    else
        PATH=/run/rk-restore:$PATH bash "$base/install-relaxkonos.sh" --non-interactive --mode system \
            --bundle /opt/bundle --network local --server-port 5000 --guardian-enabled false --auto-start true \
            > /run/failed-restore 2>&1 || status=$?
        [[ $status == 65 && ! -e $program ]]
        grep -Fq 'Interrupted database purge.' /run/failed-restore
    fi
}
run_user() {
    setpriv --reuid=1100 --regid=1100 --clear-groups env -i PATH=/usr/bin:/usr/sbin HOME="$home" \
        RK_BLOCK_ERROR=1 bash /mnt/user.sh "$1"
}
attach
if [[ -f /mnt/user.sh ]]; then
    chown 1100:1100 "$mountpoint"
    chmod 700 "$mountpoint"
else
    chmod 755 "$mountpoint"
    mkdir "$mountpoint/dbus"
fi
report 'PASS isolated ext4 on guest tmpfs'
points=(database restore record)
if [[ -f /mnt/user.sh ]]; then points=(publish "${points[@]}"); fi
for point in "${points[@]}"; do
    dm load rk-power-io --table '0 262144 error'
    if [[ $point == restore ]]; then
        if [[ ! -f /mnt/user.sh ]]; then
            sha256sum /var/lib/relaxkonos-deployment/uninstall.json > journal.sha
        fi
        fail_restore &
    elif [[ -f /mnt/user.sh ]]; then
        run_user "$step" &
    else
        prepare_system
        purge_system &
    fi
    child=$!
    for i in {1..900}; do
        if [[ -s $control/ready ]]; then break; fi
        if ! kill -0 "$child" 2>/dev/null; then wait "$child"; exit 96; fi
        sleep .2
    done
    [[ $(cat "$control/ready") == "$point" && ! -e $control/go && ! -e $control/errno ]]
    if [[ $point == publish ]]; then
        [[ ! -e $mountpoint/relaxkonos/.purge-sqlite && -f $record ]]
        sha256sum "$mountpoint"/relaxkonos/server/{relaxkonos,event-alerts,security-audit}.db > originals.sha
    elif [[ $point == database ]]; then
        if [[ -f /mnt/user.sh ]]; then
            [[ -e $control/publish-recovered ]]
            report 'PASS original identity and three SQLite markers verified before and after reinstall'
        fi
        [[ ! -e $mountpoint/relaxkonos/server ]]
        sha256sum "$record" "$mountpoint/relaxkonos/.purge-sqlite" > snapshot.sha
    elif [[ $point == restore ]]; then
        sha256sum -c snapshot.sha
        [[ -d $mountpoint/relaxkonos/server ]]
        # On remount ext4 may have replayed the old directory. Ensure a
        # pending metadata write even if recovery did not need mkdir.
        mkdir "$mountpoint/relaxkonos/.rk-sync-probe"
        rmdir "$mountpoint/relaxkonos/.rk-sync-probe"
    else
        [[ -e $control/recovered && ! -e $record ]]
        if [[ -f /mnt/user.sh ]]; then
            report 'PASS recovered identity and three SQLite markers after remount'
        else
            report 'PASS recovered identity and registered Git root after remount'
        fi
    fi
    verify_mapping
    trace=/sys/kernel/tracing
    [[ -f $trace/tracing_on ]] || mount -t tracefs tracefs "$trace"
    dm suspend --noflush --nolockfs rk-power-io
    dm resume rk-power-io
    [[ $(dm table rk-power-io) == '0 262144 error'* ]]
    : > "$trace/trace"
    echo 1 > "$trace/tracing_on"
    echo 1 > "$trace/events/block/block_bio_complete/enable"
    touch "$control/go"
    wait "$child"
    result=$(cat "$control/errno")
    echo 0 > "$trace/events/block/block_bio_complete/enable"
    dev=$(tr : , < /sys/block/dm-0/dev)
    report "state directory fsync errno=$result dm-error dev=$dev"
    [[ $result == 5 || $result == 30 ]]
    # Completion counters can stay zero when every write failed. Require a
    # nonempty write with EIO for this exact device during this flush.
    sample=$(grep -Eom1 "block_bio_complete: $dev [A-Z]*W[A-Z]* [0-9]+ \+ [1-9][0-9]* \[-5\]" "$trace/trace")
    report "PASS $point $sample"
    if [[ $point == restore ]]; then
        report 'PASS restore block write failed and reinstall stopped before publication'
    else
        if [[ -f /mnt/user.sh ]]; then
            report "PASS $point CleanPlatformData uninstall.user_data_failed exit=66"
        fi
        report "PASS $point block write failed and uninstall stopped"
    fi
    detach
    attach
    if [[ $point == publish ]]; then
        [[ ! -e $mountpoint/relaxkonos/.purge-sqlite && -f $record ]]
        sha256sum -c originals.sha
        report 'PASS original database files unchanged after remount, no recovery snapshot'
        rm "$control/ready" "$control/go" "$control/errno"
        step=publish
        continue
    elif [[ $point == restore ]]; then
        if [[ ! -f /mnt/user.sh ]]; then sha256sum -c journal.sha; fi
        sha256sum -c snapshot.sha
        report 'PASS recovery snapshot and installation record unchanged after remount'
    elif [[ ! -f /mnt/user.sh ]]; then
        check_journal
    fi
    if [[ $point != record ]]; then
        sha256sum -c snapshot.sha
        rm "$control/ready" "$control/go" "$control/errno"
        step=database
    else
        sha256sum "$record" > record.sha
        if [[ -f /mnt/user.sh ]]; then
            run_user record
        else
            refuse_system
        fi
        sha256sum -c record.sha
        report 'PASS refused incomplete identity after remount, record unchanged'
    fi
done
detach
report DONE
