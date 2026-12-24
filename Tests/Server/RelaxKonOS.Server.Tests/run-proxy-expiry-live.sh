#!/bin/sh
# Invoke through unshare -mnfp --kill-child --mount-proc, passing the parent's mount and net IDs.
set -eu
[ "$(readlink /proc/self/ns/mnt)" != "$1" ]
[ "$(readlink /proc/self/ns/net)" != "$2" ]
[ "$(ip -o link show | wc -l)" -eq 1 ]
[ "$3" -gt 0 ] && [ "$4" -gt 0 ] || exit 64
mount --make-rprivate /
mount -t tmpfs -o mode=1777,nosuid,nodev tmpfs /tmp
mount -t tmpfs -o mode=0700,nosuid,nodev,uid="$3",gid="$4" rk-expiry-fixture /var/lib/relaxkonos/proxy
mount -t tmpfs -o mode=0755,nosuid,nodev tmpfs /etc/relaxkonos
mkdir /etc/relaxkonos/proxy
mount -t tmpfs -o mode=0700,nosuid,nodev,uid="$3",gid="$4" rk-expiry-keys /etc/relaxkonos/proxy
ip link set lo up
export TMPDIR=/tmp HOME=/tmp DOTNET_EnableDiagnostics=0
exec setpriv --reuid="$3" --regid="$4" --clear-groups --no-new-privs \
    dotnet "$5" --proxy-expiry-host-live-only /usr/bin/sing-box "$6"
