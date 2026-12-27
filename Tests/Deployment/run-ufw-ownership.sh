#!/usr/bin/env bash
# Use only the distribution defaults in a new root and a private network namespace.
set -euo pipefail
test "$(id -u)" = 0
nspawn=$(realpath -- "$1")
launcher=$(realpath -- "$2")
test -x "$nspawn"
test -x /usr/sbin/ufw
root=$(mktemp -d /var/tmp/rk-ufw.XXXXXXXX)
trap 'rm -rf -- "$root"' EXIT
mkdir -p "$root"/{usr,run,dev,proc,sys,root,tmp,var/{log,tmp},opt,etc/{alternatives,default,ufw/applications.d,relaxkonos}}
for dir in lib lib64 bin sbin; do ln -s "usr/$dir" "$root/$dir"; done
cp /usr/lib/os-release "$root/etc/os-release"
cp /usr/share/ufw/{before,after,user}{,6}.rules "$root/etc/ufw/"
cp /usr/share/ufw/{before.init,after.init,ufw.conf} "$root/etc/ufw/"
: >"$root/etc/ufw/sysctl.conf"
printf '%s\n' 'IPV6=yes' 'DEFAULT_INPUT_POLICY="DROP"' 'DEFAULT_OUTPUT_POLICY="ACCEPT"' \
    'DEFAULT_FORWARD_POLICY="DROP"' 'DEFAULT_APPLICATION_POLICY="SKIP"' 'MANAGE_BUILTINS=no' \
    'IPT_SYSCTL=/etc/ufw/sysctl.conf' 'IPT_MODULES=""' >"$root/etc/default/ufw"
for tool in {ip,ip6}tables{,-save,-restore}; do
    test -x "/usr/sbin/${tool/tables/tables-nft}"
    ln -s "/usr/sbin/${tool/tables/tables-nft}" "$root/etc/alternatives/$tool"
done
readlink /proc/self/ns/net >"$root/opt/host-network"
cp "$launcher" "$root/opt/launcher.sh"
cp "$(dirname "$0")/ufw_ownership_live.py" "$root/opt/"
timeout -k 10 150 "$nspawn" --quiet --settings=no --machine="rk-ufw-$RANDOM-$$" \
    --register=no --link-journal=no --resolv-conf=off --timezone=off --private-network --console=pipe \
    --directory="$root" --bind-ro=/usr -- /usr/bin/python3 -IBu /opt/ufw_ownership_live.py
