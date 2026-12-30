#!/usr/bin/env bash
# Root on the Ubuntu acceptance host. Use an offline, disposable Ubuntu 24.04 amd64
# debootstrap root with systemd-sysv, python3, openssl, procps, libicu74, libkrb5-3, dbus,
# postgresql-16, mysql-server-core-8.0 and mysql-client-core-8.0. Do not bind host data.
# --mysql-maintenance uses a clean Noble base without either database. Keep signed
# noble{,-updates,-security} main + universe APT lists and the dependencies of
# the three pinned Oracle core packages installed. Put those .debs in ../mysql/ (relative to base).
set -euo pipefail
# --mysql-init-recover adds a temporary permission failure, restart and repair.
# --mysql-init-interrupt terminates the fixture Helper during a real initialization.
# --mysql-init-denied requires a host that independently blocks mysqld initialization.
mysql_test=
expected='PASS systemd database acceptance'
modules=
system_install=false
personal=false
database_test=database-systemd-live.py
if [[ ${1:-} == --personal ]]; then
    personal=true
    shift
elif [[ ${1:-} == --mysql-maintenance || ${1:-} == --mysql-init-recover || ${1:-} == --mysql-init-denied || ${1:-} == --mysql-init-interrupt ]]; then
    if [[ $1 == --mysql-init-* ]]; then mysql_test=${1#--mysql-init-}; fi
    if [[ $mysql_test == interrupt ]]; then expected='PASS systemd database initialization uncertain'; fi
    if [[ $mysql_test == denied ]]; then expected='PASS systemd database initialization refusal'; fi
    database_test=mysql-maintenance-live.py
    shift
elif [[ ${1:-} == --maintenance ]]; then
    database_test=database-maintenance-live.py
    shift
elif [[ ${1:-} == --system-install ]]; then
    system_install=true
    shift
elif [[ ${1:-} == --modules ]]; then
    modules=$(realpath -e "$2")
    shift 2
fi
[[ ( $# == 3 || $# == 4 ) && $(id -u) == 0 ]]
nspawn=$(realpath -e "$1")
release=$(realpath -e "$2")
base=$(realpath -e "$3")
[[ $base == /var/tmp/rk-db-noble-*/base && $(stat -c %u:%a "$(dirname "$base")") == 0:700 ]]
grep -qx 'VERSION_ID="24.04"' "$base/usr/lib/os-release"
test -x "$nspawn"
if [[ $database_test == mysql-maintenance-live.py ]]; then
    [[ $# == 3 && ! -e "$base/usr/sbin/mysqld" && ! -e "$base/usr/bin/mysql" ]]
else
    test -x "$base/usr/sbin/mysqld" && test -x "$base/usr/lib/postgresql/16/bin/postgres"
fi
test -x "$base/usr/bin/dbus-daemon"
test ! -e "$base/var/lib/relaxkonos"
test ! -e "$base/opt/server"
work=$(mktemp -d /var/tmp/rk-database-boot.XXXXXXXX)
trap 'rm -rf -- "$work"' EXIT
root=$work/system
cp -a --reflink=auto "$base" "$root"
mkdir -p "$root/etc/relaxkonos"
for dir in server privileged-helper; do
    mkdir "$root/opt/$dir"
    tar -C "$release/$dir" --exclude='./data' -cf - . | tar --warning=no-timestamp -C "$root/opt/$dir" -xf -
done
for account in rktest:1100 rkserver:1101 dbmysql:1102; do
    chroot "$root" useradd -M -U -u "${account#*:}" -s /bin/bash "${account%:*}"
done
chroot "$root" usermod -aG sudo rktest
printf 'auth required pam_unix.so\naccount required pam_unix.so\n' >"$root/etc/pam.d/relaxkonos"
cp "$(dirname "$0")/squid-systemd-live.py" "$root/opt/"
cp "$(dirname "$0")/database-control-live.py" "$root/opt/"
cp "$(dirname "$0")/$database_test" "$root/opt/database-systemd-live.py"
if [[ $database_test == mysql-maintenance-live.py ]]; then
    if [[ -n $mysql_test ]]; then echo "$mysql_test" >"$root/opt/mysql-initialization-test"; fi
    cache="$(dirname "$base")/mysql"
    [[ -d $cache && ! -L $cache ]]
    mkdir -m 700 "$root/opt/archives"
    for package in server-core client-core client-plugins; do
        file="$cache/mysql-community-${package}_8.4.13-1ubuntu24.04_amd64.deb"
        [[ -f $file && ! -L $file ]]
        cp -- "$file" "$root/opt/archives/"
    done
fi
if [[ $personal == true ]]; then
    test -x "$root/usr/bin/curl"
    test -x "$release/../../deployment/user/relaxkon"
    cp "$(dirname "$0")/database-user-live.py" "$root/opt/"
    cp -R "$release/../.." "$root/opt/user-bundle"
    chroot "$root" gpasswd -d rktest sudo >/dev/null
fi
if [[ $system_install == true ]]; then
    test -x "$root/usr/bin/curl" && test -x "$root/usr/bin/sudo" || exit 1
    test -f "$release/../../deployment/bootstrap/install-relaxkonos.sh"
    cp "$(dirname "$0")/database-install-live.py" "$root/opt/"
    cp -R "$release/../.." "$root/opt/system-bundle"
fi
if [[ -n $modules ]]; then
    test -x "$root/usr/bin/sudo"
    test -x "$root/opt/server/module-host/RelaxKonOS.ServerModuleHost"
    cp "$(dirname "$0")/database-module-live.py" "$root/opt/"
    cp "$modules/install-relaxkonos-module-host.sh" "$root/opt/"
    for version in 1.0.0 1.0.1; do
        test -f "$modules/$version/RelaxKonOS.ServerModule.DatabaseObservation.dll"
        cp -R "$modules/$version" "$root/opt/$version"
    done
    test -f "$modules/1.0.2/HostFixture.dll"
    cp -R "$modules/1.0.2" "$root/opt/1.0.2"
    cp "$modules/source-commit" "$root/opt/"
fi
mounts=()
if [[ $# == 4 ]]; then
    clients=$(realpath -e -- "$4")
    [[ $clients =~ ^/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+$ ]]
    [[ $(stat -c '%u:%a' "$clients") == "$SUDO_UID:700" ]]
    cp "$(dirname "$0")/nginx_client_handoff.py" "$root/opt/"
    mounts+=(--bind="$clients:/opt/nginx-clients")
fi
cat >"$root/etc/systemd/system/rkverify.service" <<'UNIT'
[Unit]
DefaultDependencies=no
SuccessAction=poweroff-force
FailureAction=poweroff-force
[Service]
Type=oneshot
ExecStart=/usr/bin/python3 -IBu /opt/squid-systemd-live.py
TimeoutStartSec=300
StandardOutput=append:/opt/verify.log
StandardError=inherit
UNIT
timeout -k 10 360 "$nspawn" --quiet --settings=no --machine="rk-database-$RANDOM-$$" \
    --register=no --link-journal=no --resolv-conf=off --timezone=off --private-network --console=pipe \
    "${mounts[@]}" --directory="$root" --boot -- --unit=rkverify.service --show-status=no >"$work/boot.log" 2>&1 || {
        tail -8 "$work/boot.log"
        tail -20 "$root/opt/verify.log"
        exit 1
    }
if [[ -e $root/opt/result ]]; then cat "$root/opt/result"; fi
if ! grep -qx "$expected" "$root/opt/result"; then
    tail -20 "$root/opt/verify.log"
    exit 1
fi
