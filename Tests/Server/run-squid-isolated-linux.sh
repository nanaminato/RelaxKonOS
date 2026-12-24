#!/usr/bin/env bash
# Run as root on a Debian/Ubuntu test host with Squid and bubblewrap installed.
set -euo pipefail
tests=$(realpath -- "${1:?Server.Tests output directory required}")
test -f "$tests/RelaxKonOS.Server.Tests.dll"
exec unshare --mount --propagation private --net --pid --fork --mount-proc --kill-child bash -seu -- "$tests" <<'ISOLATED'
set -o pipefail
ip link set lo up
exec 8</etc/squid/conf.d/debian.conf 9</etc/squid/errorpage.css
for root in /run /etc/squid /var/log/squid /var/spool/squid; do
    mount -t tmpfs -o mode=0755,nosuid,nodev,noexec tmpfs "$root"
done
# Keep the distribution files available for dpkg --verify. Neither is included by our fixture.
mkdir /run/dpkg
mount --bind /var/lib/dpkg /run/dpkg
mount -t tmpfs -o mode=0755,nosuid,nodev,noexec tmpfs /var/lib
mkdir /var/lib/dpkg
mount --bind /run/dpkg /var/lib/dpkg
mount -o remount,bind,ro /var/lib/dpkg
umount /run/dpkg
mkdir /etc/squid/conf.d
cat <&8 >/etc/squid/conf.d/debian.conf
cat <&9 >/etc/squid/errorpage.css
exec 8<&- 9<&-
chown proxy:proxy /var/log/squid /var/spool/squid
touch /etc/squid/.rk-test-namespace
printf 'http_port 127.0.0.1:3128\ninclude /etc/squid/access.conf\n' >/etc/squid/squid.conf
chgrp proxy /etc/squid/squid.conf
chmod 0640 /etc/squid/squid.conf
cat >/etc/squid/access.conf <<'CONFIG'
visible_hostname relaxkonos-gateway
acl local_client src 127.0.0.1/32
acl local_origin dst 127.0.0.1/32
acl allowed_port port 18081
http_access allow local_client local_origin allowed_port
http_access deny all
cache deny all
access_log stdio:/var/log/squid/access.log squid
CONFIG
umask 077
ulimit -c 0
export DOTNET_EnableDiagnostics=0
timeout 90 dotnet "$1/RelaxKonOS.Server.Tests.dll" --squid-linux-isolated
test "$(stat -c '%a:%U:%G' /etc/squid/squid.conf)" = 640:root:proxy
test -z "$(find /run -maxdepth 1 -name 'squid-check-*' -print -quit)"
umask 022
cd /var/spool/squid
for mode in plain challenge; do
    if [ "$mode" = challenge ]; then
        test -x /usr/lib/squid/basic_ncsa_auth
        touch /etc/squid/relaxkonos.passwd
        cat >/etc/squid/access.conf <<'AUTH'
visible_hostname relaxkonos-gateway
auth_param basic program /usr/lib/squid/basic_ncsa_auth /etc/squid/relaxkonos.passwd
auth_param basic realm isolated
acl authenticated proxy_auth REQUIRED
http_access allow authenticated
http_access deny all
cache deny all
access_log stdio:/var/log/squid/access.log squid
AUTH
    fi
    /usr/sbin/squid -N -f /etc/squid/squid.conf &
    proxy_pid=$!
    timeout 20 dotnet "$1/RelaxKonOS.Server.Tests.dll" --squid-traffic-isolated "$mode"
    if [ "$mode" = plain ]; then
        cat /proc/sys/kernel/random/uuid > /run/rk-squid-generation
        test ! -e /var/lib/relaxkonos-squid-recovery
        timeout 75 dotnet "$1/RelaxKonOS.Server.Tests.dll" --squid-reload-isolated "$proxy_pid" normal
        for stage in receipt pending; do
            rc=0
            timeout 45 dotnet "$1/RelaxKonOS.Server.Tests.dll" --squid-reload-isolated "$proxy_pid" "$stage" || rc=$?
            test "$rc" = 137
            kill -0 "$proxy_pid"
        done
        timeout 25 dotnet "$1/RelaxKonOS.Server.Tests.dll" --squid-reload-isolated "$proxy_pid" verify
    fi
    kill -INT "$proxy_pid"
    wait "$proxy_pid"
done
ISOLATED
