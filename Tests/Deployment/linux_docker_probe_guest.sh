#!/usr/bin/env bash
# Sourced only after linux_power_fixture_guest.sh verified the newly created
# disk, the read-only ISO and the Server archive. No nested host mounts.
[[ $EUID == 0 && $(ls /sys/class/net) == lo && $(blkid -s LABEL -o value /dev/sda1) == RKPOWER ]]
grep -qw rkpower=isolated /proc/cmdline
[[ ! -e /run/docker.sock && ! -e /var/lib/docker && ! -e /opt/server && -e /mnt/docker.tar ]]
for program in docker dockerd containerd runc; do
    if ! command -v "$program"; then report "FAIL missing $program"; exit 1; fi
done
[[ -L /var/run ]] || ln -s /run /var/run
mkdir -p /etc/relaxkonos /etc/docker /home/rktest
printf 'rktest:x:1100:1100:fixture:/home/rktest:/bin/bash\nrkserver:x:1101:1101:server:/opt/server:/usr/sbin/nologin\n' >> /etc/passwd
printf 'rktest:x:1100:\nrkserver:x:1101:\ndocker:x:1102:rkserver\n' >> /etc/group
printf 'rktest:!:20000:0:99999:7:::\nrkserver:!:20000:0:99999:7:::\n' >> /etc/shadow
printf 'auth required pam_unix.so\naccount required pam_unix.so\n' >/etc/pam.d/relaxkonos
tar -C /opt -xf /mnt/docker.tar
for dir in server privileged-helper; do
    mv "/opt/bundle/payload/linux/$dir" /opt/
done
cat >/etc/systemd/system/docker.socket <<'UNIT'
[Unit]
DefaultDependencies=no
[Socket]
ListenStream=/run/docker.sock
SocketMode=0660
SocketGroup=docker
UNIT
cat >/etc/systemd/system/docker.service <<'UNIT'
[Unit]
DefaultDependencies=no
Requires=docker.socket
After=docker.socket
[Service]
Type=notify
ExecStart=/usr/bin/dockerd --authorization-plugin=rk-latency -H fd:// --storage-driver=vfs --exec-opt native.cgroupdriver=cgroupfs --bridge=none --iptables=false --ip6tables=false --ip-forward=false --ip-masq=false
StandardOutput=append:/opt/dockerd.log
StandardError=inherit
Delegate=yes
UNIT
sed -n '/^# RelaxKonOS offline Docker watch$/,/^EOF$/p' /opt/bundle/deployment/linux/install-relaxkonos-services.sh | sed \
    -e '/^EOF$/d' -e '/^\[Unit\]$/a DefaultDependencies=no' \
    -e 's|[$]DATA_ROOT/server-home|/opt/server/data|g' \
    -e 's|[$]SERVICE_USER|rkserver|g' -e 's|[$]SERVICE_GROUP|rkserver|g' \
    -e 's|[$](dirname "$SERVER_EXECUTABLE")|/opt/server|g' \
    -e 's|[$]SERVER_EXECUTABLE|/opt/server/RelaxKonOS.Server|g' \
    >/etc/systemd/system/relaxkonos-docker-watch.service
systemctl daemon-reload
report 'PASS private LinuxSystem disk, loopback only, local Docker fixture'
result=0
python3 -IBu /opt/squid-systemd-live.py >/run/docker-check.log 2>&1 || result=$?
if [[ -f /opt/result ]]; then
    while IFS= read -r line; do report "$line"; done </opt/result
fi
if (( result != 0 )); then
    grep -E 'File ".+\.py", line|^[A-Za-z]+Error:|^Error response from daemon|^docker:|No such file|Permission denied' /run/docker-check.log |
        sed -E 's/[a-zA-Z0-9_+=\/-]{32,}/.../g' | tail -10 |
        while IFS= read -r line; do report "begin $line"; done || :
    report 'FAIL isolated Docker probe run'
    exit 1
fi
grep -qx 'PASS systemd docker acceptance' /opt/result
systemctl stop docker.socket docker.service
sync
