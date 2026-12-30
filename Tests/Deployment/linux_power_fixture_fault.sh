#!/usr/bin/env bash
# Sourced by the offline RKPOWER guest only. Never map a pre-existing device.
set -Eeuo pipefail
[[ $EUID == 0 && $home == /home/rktest && $step == initial && $PWD == /root ]]
grep -qw rkpower=isolated /proc/cmdline
[[ $(blkid -s LABEL -o value /dev/sda1) == RKPOWER && $(ls /sys/class/net) == lo ]]
[[ $(findmnt -n -o FSTYPE /run) == tmpfs && -f /mnt/fault.sh && ! -e /mnt/cut.id ]]
control=/run/rkpower
image=/run/rkblock/state.img
mountpoint=$home/state
mkdir -m 700 /run/rkblock "$mountpoint"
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
run_user() {
    setpriv --reuid=1100 --regid=1100 --clear-groups env -i PATH=/usr/bin:/usr/sbin HOME="$home" \
        RK_BLOCK_ERROR=1 bash /mnt/user.sh "$1"
}
attach
chown 1100:1100 "$mountpoint"
chmod 700 "$mountpoint"
report 'PASS isolated ext4 on guest tmpfs'
for point in database record; do
    dm load rk-power-io --table '0 262144 error'
    run_user "$step" &
    child=$!
    for i in {1..900}; do
        if [[ -s $control/ready ]]; then break; fi
        if ! kill -0 "$child" 2>/dev/null; then wait "$child"; exit 96; fi
        sleep .2
    done
    [[ $(cat "$control/ready") == "$point" && ! -e $control/go && ! -e $control/errno ]]
    if [[ $point == database ]]; then
        [[ ! -e $mountpoint/relaxkonos/server ]]
        sha256sum "$record" "$mountpoint/relaxkonos/.purge-sqlite" > snapshot.sha
    else
        [[ -e $control/recovered && ! -e $record ]]
        report 'PASS recovered identity and three SQLite markers after remount'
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
    report "PASS $point CleanPlatformData uninstall.user_data_failed exit=66"
    report "PASS $point block write failed and uninstall stopped"
    detach
    attach
    if [[ $point == database ]]; then
        sha256sum -c snapshot.sha
        rm "$control/ready" "$control/go" "$control/errno"
        step=database
    else
        sha256sum "$record" > record.sha
        run_user record
        sha256sum -c record.sha
        report 'PASS refused incomplete identity after remount, record unchanged'
    fi
done
detach
report DONE
