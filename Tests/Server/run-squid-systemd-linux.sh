#!/usr/bin/env bash
# Run as root on the Ubuntu test host. Arguments are extracted Ubuntu systemd-nspawn
# and an installed release directory containing server/ and privileged-helper/.
# Fixture tunnels takes the private handoff directory as its fourth argument.
# For Squid, UFW or proxy profile handoff, pass squid, ufw or identity, then clients and the private handoff directory.
# Append removal after the Samba client directory to exercise two explicitly authorized removals.
# For Samba, pass samba, the extracted packages root and an optional private handoff directory.
# For a transfer handoff, pass transfer, the transfer JSON and the private handoff directory.
# For fixture nginx, use a fresh boot per interruption transport (fourth argument http, https, certificate, publication, clients or publication-clients).
set -euo pipefail
test "$(id -u)" = 0
nspawn=$(realpath -- "$1")
release=$(realpath -- "$2")
fixture=${3:-squid}
[[ $fixture == docker || $fixture == identity || $fixture == squid || $fixture == nginx || $fixture == samba || $fixture == ufw || $fixture == subscription || $fixture == frp || $fixture == transfer || $fixture == tunnels ]]
test -x "$nspawn"
test -x "$release/server/RelaxKonOS.Server"
test -x "$release/privileged-helper/RelaxKonOS.PrivilegedHelper"
work=$(mktemp -d /var/tmp/rk-squid-boot.XXXXXXXX)
trap 'rm -rf -- "$work"' EXIT
root=$work/root
mkdir -p "$root"/{etc/{systemd/system,pam.d,squid/conf.d,relaxkonos},usr,run,dev,proc,sys,root,tmp,var/{lib/dpkg,log/squid,spool/squid,tmp},opt}
chmod 1777 "$root"/{tmp,var/tmp}
for dir in lib lib64 bin sbin; do ln -s "usr/$dir" "$root/$dir"; done
cp /usr/lib/os-release "$root/etc/os-release"
mkdir -p "$root/etc/alternatives" "$root/etc/apparmor.d/"{disable,force-complain}
ln -s "$(readlink -f /usr/sbin/squid)" "$root/etc/alternatives/squid"
for file in /etc/ufw/applications.d/squid /etc/apparmor.d/usr.sbin.squid /etc/init.d/squid /etc/logrotate.d/squid /etc/resolvconf/update-libc.d/squid /etc/apparmor.d/bwrap; do
    if test -f "$file"; then cp --parents "$file" "$root"; fi
done
cp /etc/squid/conf.d/debian.conf "$root/etc/squid/conf.d/"
cp /etc/squid/errorpage.css "$root/etc/squid/"
cp /etc/{nsswitch.conf,login.defs,shells} "$root/etc/"
printf '127.0.0.1 localhost\n' >"$root/etc/hosts"
printf 'auth required pam_unix.so\naccount required pam_unix.so\n' >"$root/etc/pam.d/relaxkonos"
printf 'root:x:0:0:root:/root:/bin/bash\nproxy:x:13:13:proxy:/var/spool/squid:/usr/sbin/nologin\nnobody:x:65534:65534:nobody:/:/usr/sbin/nologin\nrktest:x:1100:1100:tester:/home/rktest:/bin/bash\nrkserver:x:1101:1101:service:/opt/server:/usr/sbin/nologin\n' >"$root/etc/passwd"
printf 'root:x:0:\nproxy:x:13:\nsudo:x:27:rktest\nnogroup:x:65534:\nrktest:x:1100:\nrkserver:x:1101:\n' >"$root/etc/group"
chown 13:13 "$root"/var/{log/squid,spool/squid}
cp "$(dirname "$0")/squid-systemd-live.py" "$root/opt/"
if [[ $fixture == identity ]]; then
    install -d -o 1101 -g 1101 -m 0700 "$root"/{etc/relaxkonos/proxy,var/lib/relaxkonos/proxy,var/log/relaxkonos/proxy}
    cp "$(dirname "$0")/identity-systemd-live.py" "$root/opt/"
fi
if [[ $fixture == docker ]]; then
    test -x /usr/bin/dockerd
    test -x /usr/bin/containerd
    test -x /usr/bin/docker
    cp "$(dirname "$0")/docker-alert-systemd-live.py" "$root/opt/"
    printf 'docker:x:1102:\n' >>"$root/etc/group"
    cat >"$root/etc/systemd/system/docker.socket" <<'UNIT'
[Unit]
DefaultDependencies=no
[Socket]
ListenStream=/run/docker.sock
SocketMode=0660
SocketGroup=docker
UNIT
    # Private boot only. The daemon owns its own containerd and vfs storage.
    cat >"$root/etc/systemd/system/docker.service" <<'UNIT'
[Unit]
DefaultDependencies=no
Requires=docker.socket
After=docker.socket
[Service]
Type=notify
ExecStart=/usr/bin/dockerd -H fd:// --storage-driver=vfs --exec-opt native.cgroupdriver=cgroupfs --bridge=none --iptables=false --ip6tables=false --ip-forward=false --ip-masq=false
StandardOutput=append:/opt/dockerd.log
StandardError=inherit
Delegate=yes
UNIT
fi
payload=$release
# Optional candidate ZIP and digest for subscription checks. Keep the installed
# unit and version check below, but execute the candidate only in the private boot.
if [[ $fixture == subscription && $# != 4 ]]; then
    [[ $# == 6 && $6 =~ ^[0-9a-f]{64}$ ]] || exit 64
    candidate=$(realpath -e -- "$5")
    printf '%s  %s\n' "$6" "$candidate" | sha256sum -c --status
    unzip -qq "$candidate" -d "$work/candidate"
    mapfile -t sources < <(find "$work/candidate" -type d -path '*/payload/linux')
    [[ ${#sources[@]} == 1 ]]
    payload=${sources[0]}
    test -x "$payload/server/RelaxKonOS.Server"
    test -x "$payload/privileged-helper/RelaxKonOS.PrivilegedHelper"
fi
for dir in server privileged-helper; do
    mkdir "$root/opt/$dir"
    tar -C "$payload/$dir" --exclude='./data' -cf - . | tar --warning=no-timestamp -C "$root/opt/$dir" -xf -
done
cat >"$root/etc/squid/squid.conf" <<'CONF'
http_port 127.0.0.1:12345
include /etc/squid/access.conf
CONF
cat >"$root/etc/squid/access.conf" <<'CONF'
visible_hostname relaxkonos-gateway
acl local_client src 127.0.0.1/32
acl local_origin dst 127.0.0.1/32
acl allowed_port port 18081
http_access allow local_client local_origin allowed_port
http_access deny all
cache deny all
access_log stdio:/var/log/squid/access.log squid
CONF
mkdir -p "$root/etc/systemd/system/squid.service.d"
printf '[Unit]\nDefaultDependencies=no\n' >"$root/etc/systemd/system/squid.service.d/private.conf"
clients=
if [[ $fixture == nginx || $fixture == samba || $fixture == frp || $fixture == ufw ]]; then
    if test -L /usr/bin/sudo; then ln -s "$(readlink -f /usr/bin/sudo)" "$root/etc/alternatives/sudo"; fi
    printf 'rktest ALL=(root) /opt/privileged-helper/RelaxKonOS.PrivilegedHelper\n' >"$root/etc/sudoers"
    chmod 0440 "$root/etc/sudoers"
    cp "$root/etc/pam.d/relaxkonos" "$root/etc/pam.d/sudo"
fi
if [[ $fixture == nginx || $fixture == samba ]]; then
    test -x /usr/sbin/nginx
    printf 'www-data:x:33:33:www-data:/var/www:/usr/sbin/nologin\n' >>"$root/etc/passwd"
    printf 'www-data:x:33:\n' >>"$root/etc/group"
    mkdir -p "$root"/{etc/nginx/{conf.d,sites-available,sites-enabled},etc/systemd/system/nginx.service.d,var/{lib/nginx,log/nginx,www/{control,site}}}
    printf '[Unit]\nDefaultDependencies=no\n' >"$root/etc/systemd/system/nginx.service.d/private.conf"
    if [[ $fixture == samba ]]; then
        printf 'session required pam_unix.so\n' >>"$root/etc/pam.d/sudo"
        cp "$root/etc/pam.d/sudo" "$root/etc/pam.d/sudo-rs"
        printf 'rkserver ALL=(root) NOPASSWD: /opt/privileged-helper/RelaxKonOS.PrivilegedHelper --user-execution\n' >>"$root/etc/sudoers"
    else
        touch "$root/opt/nginx-fixture"
        case ${4:-http} in
            http) ;;
            publication) touch "$root/opt/nginx-publication-interrupt" ;;
            certificate) touch "$root/opt/nginx-https-interrupt" "$root/opt/nginx-certificate-interrupt" ;;
            https) touch "$root/opt/nginx-https-interrupt" ;;
            clients|publication-clients)
                if [[ $4 == publication-clients ]]; then touch "$root/opt/nginx-publication-clients"; fi
                clients=$(realpath -e -- "$5")
                [[ $clients =~ ^/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+$ ]]
                [[ $(stat -c '%u:%a' "$clients") == "$SUDO_UID:700" ]]
                cp "$(dirname "$0")/nginx_client_handoff.py" "$root/opt/"
                ;;
            *) exit 64 ;;
        esac
        mkdir -m 0700 "$root/etc/nginx/tls"
        for name in site control unrelated alternate; do
            sans=DNS:original.example.test,DNS:changed.example.test,DNS:control.example.test
            if [[ $name == unrelated ]]; then sans=DNS:original.example.test; fi
            openssl req -x509 -newkey rsa:2048 -sha256 -nodes -days 1 -subj "/CN=$name.example.test" \
                -addext "basicConstraints=critical,CA:FALSE" -addext "extendedKeyUsage=serverAuth" \
                -addext "subjectAltName=$sans" -keyout "$root/etc/nginx/tls/$name.key" \
                -out "$root/etc/nginx/tls/$name.pem" >/dev/null 2>&1
            chmod 0600 "$root/etc/nginx/tls/$name.key"
        done
    fi
fi
usr=/usr
mounts=()
if [[ $fixture == samba && $# == 6 && $6 == removal ]]; then
    touch "$root/opt/samba-removal"
    set -- "$1" "$2" "$3" "$4" "$5"
fi
if [[ $fixture == tunnels || ( ( $fixture == squid || $fixture == ufw || $fixture == identity ) && ${4:-} == clients ) || ( ( $fixture == transfer || $fixture == samba ) && $# == 5 ) ]]; then
    if [[ $fixture == tunnels ]]; then
        clients=$(realpath -e -- "$4")
        touch "$root/opt/tunnel-clients"
    else
        clients=$(realpath -e -- "$5")
    fi
    [[ $clients =~ ^/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+$ ]]
    [[ $(stat -c '%u:%a' "$clients") == "$SUDO_UID:700" ]]
    cp "$(dirname "$0")/nginx_client_handoff.py" "$root/opt/"
fi
if [[ -n $clients ]]; then
    mounts+=(--bind="$clients:/opt/nginx-clients")
fi
if [[ $fixture == samba ]]; then
    # Only the private mount namespace may combine the extracted files and read-only system libraries.
    test "$(readlink /proc/self/ns/mnt)" != "$(readlink /proc/1/ns/mnt)"
    packages=$(realpath -- "$4")
    test -x "$packages/usr/sbin/smbd"
    test -x "$packages/usr/bin/smbclient"
    usr=$work/overlay
    mkdir -p "$usr"
    mount -t overlay overlay -o "lowerdir=$packages/usr:/usr" "$usr"
    trap 'umount -- "$usr" && rm -rf -- "$work"' EXIT
    mkdir -p "$root"/{etc/samba,etc/systemd/system/smbd.service.d,var/{log/samba,cache/samba,lib/samba/{private,usershares},spool/samba},srv/fixture,home/rktest}
    chown 1100:1100 "$root"/{srv/fixture,home/rktest}
    chmod 0700 "$root/var/lib/samba/private"
    cp "$(dirname "$0")/samba-systemd-live.py" "$root/opt/"
    cat >"$root/etc/systemd/system/smbd.service.d/private.conf" <<'UNIT'
[Unit]
DefaultDependencies=no
[Service]
ExecStart=
ExecStart=/usr/sbin/smbd --foreground --no-process-group --configfile=/etc/samba/smb.conf
ExecReload=
ExecReload=/usr/bin/kill -HUP $MAINPID
UNIT
fi
if [[ $fixture == frp ]]; then
    suite=$(realpath -- "$4")
    echo "84f27e39f11169f7adcef8e8b70c9329de17747b1f14dad9fb95eef5682ea716  $suite/frp.tar.gz" | sha256sum -c -
    printf 'relaxkonos-frp:x:991:991:FRP:/var/lib/relaxkonos-components/frp:/usr/sbin/nologin\n' >>"$root/etc/passwd"
    printf 'relaxkonos-frp:x:991:\n' >>"$root/etc/group"
    printf 'auth sufficient pam_rootok.so\naccount required pam_permit.so\nsession required pam_permit.so\n' >"$root/etc/pam.d/runuser"
    printf 'PrivilegedHelper__HelperPath=/opt/privileged-helper/RelaxKonOS.PrivilegedHelper\n' >"$root/etc/relaxkonos/server.env"
    printf '/opt/frp/archive\n' >"$root/etc/relaxkonos/frp-archive-root"
    mkdir -p "$root/opt/frp/archive"
    # No uplink exists in this boot. Do not wait for the distribution's DHCP service.
    ln -s /dev/null "$root/etc/systemd/system/systemd-networkd-wait-online.service"
    for target in sysinit basic network-online; do
        printf '[Unit]\nDescription=Private boot %s\nDefaultDependencies=no\n' "$target" >"$root/etc/systemd/system/$target.target"
    done
    cp "$suite/frp.tar.gz" "$root/opt/frp/frp-linux.tar.gz"
    cp "$suite"/IndependentServices.Acceptance.{dll,deps.json,runtimeconfig.json} "$suite/RelaxKonOS.Protocol.dll" "$root/opt/frp/"
    cp "$(dirname "$0")/frp-systemd-live.py" "$root/opt/"
    cp "$release/deployment/bootstrap/uninstall-relaxkonos.sh" "$root/opt/remove.sh"
    # Never expose the host Helper installation to the private uninstaller.
    mkdir "$root/opt/local"
    mounts+=("--bind=$root/opt/local:/usr/local")
    for unit in relaxkonos-{certificate-renewal,postgresql-backup,subscription-refresh}.{timer,service}; do
        cp "/etc/systemd/system/$unit" "$root/etc/systemd/system/"
    done
    printf '%s\n' "$release" >"$root/opt/release"
fi
if [[ $fixture == transfer ]]; then
    [[ ( $# == 4 || $# == 5 ) && -f $4 && ! -L $4 ]]
    # The system installer provisions these writable roots before starting non-root Core.
    install -d -o 1101 -g 1101 -m 0700 "$root"/{etc/relaxkonos/proxy,var/lib/relaxkonos/proxy,var/log/relaxkonos/proxy}
    install -m 0600 "$4" "$root/opt/transfer.json"
    cp "$(dirname "$0")/transfer-systemd-live.py" "$root/opt/"
    echo 'Ready for private transfer input'
    # Read the one-time test key separately. Do not expose it to the test service environment.
    (umask 077; head -c 32 > "$root/opt/transit.key")
    [[ $(stat --format=%s "$root/opt/transit.key") == 32 ]]
fi
if [[ $fixture == subscription ]]; then
    archive=$(realpath -- "$4")
    echo "cf06ce2c7d1421bdbda14ee4a5b6046672dc35ebf8eecd8e77504ec3c0ed9a84  $archive" | sha256sum -c -
    mkdir -p "$root"/{etc/relaxkonos/proxy,var/lib/relaxkonos/proxy/{engines/mihomo/{data,versions/v1.19.30-linux-x64},state},var/log/relaxkonos/proxy}
    chown -R 1101:1101 "$root"/{etc/relaxkonos/proxy,var/lib/relaxkonos/proxy,var/log/relaxkonos/proxy}
    binary=$root/var/lib/relaxkonos/proxy/engines/mihomo/versions/v1.19.30-linux-x64/mihomo
    gzip -dc "$archive" >"$binary"
    chmod 0755 "$binary"
    printf '{"ActiveVersion":"v1.19.30","PreviousVersion":null,"ActivatedAt":"2026-01-01T00:00:00Z","ExecutableSha256":"%s"}\n' "$(sha256sum "$binary" | cut -d' ' -f1 | tr 'a-f' 'A-F')" >"$root/var/lib/relaxkonos/proxy/state/mihomo-runtime.json"
    printf '192.0.2.9 feed.example.test\n' >>"$root/etc/hosts"
    openssl req -x509 -newkey rsa:2048 -nodes -keyout "$root/opt/feed.key" -out "$root/opt/feed.crt" \
        -days 1 -subj /CN=feed.example.test -addext subjectAltName=DNS:feed.example.test 2>/dev/null
    chmod 0600 "$root/opt/feed.key"
    # Exercise the installed unit under test. Only the identity and installation
    # paths differ. No host environment, proxy settings or secrets enter the boot.
    unit=relaxkonos-subscription-refresh.service
    [[ $release =~ ^/opt/relaxkonos/versions/[a-zA-Z0-9._-]+$ ]]
    grep -Fxq "ExecStart=$release/server/RelaxKonOS.Server subscription-refresh-once" "/etc/systemd/system/$unit"
    sed -e 's|^User=relaxkonos-server$|User=rkserver|' -e 's|^Group=relaxkonos-server$|Group=rkserver|' \
        -e 's|/var/lib/relaxkonos/server-home|/opt/server/data|g' -e 's|/var/lib/relaxkonos/server/|/opt/server/data/|g' \
        -e 's|/opt/relaxkonos/current/|/opt/|g' -e 's|/opt/relaxkonos/versions/[^/]*/|/opt/|g' \
        "/etc/systemd/system/$unit" >"$root/etc/systemd/system/$unit"
    cp /etc/systemd/system/relaxkonos-subscription-refresh.timer "$root/etc/systemd/system/"
    cp "$(dirname "$0")/subscription-systemd-live.py" "$root/opt/"
fi
if [[ $fixture == ufw ]]; then
    # Never bind the host rule set. Use only the distribution defaults, empty sysctl
    # overrides, an unconnected network namespace and a synthetic peer.
    test -x /usr/sbin/ufw
    mkdir -p "$root/etc/default" "$root/etc/ufw/applications.d" "$root/var/log"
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
    cp "$(dirname "$0")/ufw-systemd-live.py" "$root/opt/"
fi
cat >"$root/etc/systemd/system/rkverify.service" <<'UNIT'
[Unit]
DefaultDependencies=no
SuccessAction=poweroff-force
FailureAction=poweroff-force
[Service]
Type=oneshot
ExecStart=/usr/bin/python3 -IBu /opt/squid-systemd-live.py
StandardOutput=append:/opt/verify.log
StandardError=inherit
UNIT
# Start only our fixture. The distribution squid.service is started inside the private boot.
deadline=160
if [[ $fixture == ufw || $fixture == docker ]]; then deadline=260; fi
if [[ $fixture == nginx ]]; then deadline=260; fi
if [[ ( -n $clients && $fixture != tunnels ) || ( $fixture == nginx && ${4:-} == certificate ) ]]; then deadline=450; fi
if ! timeout -k 10 "$deadline" "$nspawn" --quiet --settings=no --machine="rk-squid-$RANDOM-$$" \
    --register=no --link-journal=no --resolv-conf=off --timezone=off --private-network --console=pipe \
    --directory="$root" --bind-ro="$usr:/usr" --bind-ro=/var/lib/dpkg "${mounts[@]}" --boot \
    -- --unit=rkverify.service --show-status=no >"$work/boot.log" 2>&1; then
    tail -10 "$work/boot.log"
    tail -21 "$root/opt/verify.log"
    exit 1
fi
if ! test -f "$root/opt/result"; then tail -10 "$work/boot.log"; tail -21 "$root/opt/verify.log"; exit 1; fi
tail -42 "$root/opt/verify.log"
cat "$root/opt/result"
grep -qx "PASS systemd $fixture acceptance" "$root/opt/result"
