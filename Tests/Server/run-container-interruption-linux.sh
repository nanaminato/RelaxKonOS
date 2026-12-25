#!/bin/bash
# Ubuntu test host, root. Private Core and Helper, dedicated test container on the local Engine.
set -euo pipefail
release=$(realpath -- "$1")
nspawn=$(realpath -- "$2")
[[ $(id -u) == 0 && -x $release/server/RelaxKonOS.Server && -x $release/privileged-helper/RelaxKonOS.PrivilegedHelper ]]
[[ -x /usr/bin/docker ]]
case ${3:-} in
    --private-resources)
        [[ -x /usr/bin/dockerd ]]
        engine_args=(--capability=CAP_NET_ADMIN --setenv=RK_PRIVATE_RESOURCES=1) ;;
    '') [[ -S /run/docker.sock ]]; engine_args=(--bind=/run/docker.sock) ;;
    *) exit 64 ;;
esac
workroot=$(mktemp -d /var/tmp/rk-container-check.XXXXXXXX)
trap 'rm -rf -- "$workroot"' EXIT
work=$workroot/root
mkdir -p "$work"/{etc/{pam.d,relaxkonos},opt/{server,privileged-helper}}
cp /etc/{nsswitch.conf,login.defs,shells} "$work/etc/"
printf '127.0.0.1 localhost\n' >"$work/etc/hosts"
printf 'auth required pam_unix.so\naccount required pam_unix.so\n' >"$work/etc/pam.d/relaxkonos"
printf 'root:x:0:0:root:/root:/bin/bash\nnobody:x:65534:65534:nobody:/:/usr/sbin/nologin\nrktest:x:1100:1100:tester:/home/rktest:/bin/bash\nrkserver:x:1101:1101:service:/opt/server:/usr/sbin/nologin\n' >"$work/etc/passwd"
printf 'root:x:0:\nsudo:x:27:rktest\nnogroup:x:65534:\nrktest:x:1100:\nrkserver:x:1101:\n' >"$work/etc/group"
for dir in server privileged-helper; do
    tar -C "$release/$dir" --exclude='./data' -cf - . | tar --warning=no-timestamp -C "$work/opt/$dir" -xf -
done
cp "$(dirname "$0")/container-interruption-live.py" "$work/opt/"
ulimit -c 0
# Resource tests start an isolated daemon. Only the interruption test shares the host Docker socket.
mkdir -p "$work"/{root,home/rktest,run,tmp,usr,dev,proc,sys,var/lib,var/log,opt/local}
chmod 1777 "$work/tmp"
openssl rand -hex 16 >"$work/etc/machine-id"
cp /usr/lib/os-release "$work/etc/os-release"
ln -s /run "$work/var/run"
for dir in lib lib64 bin sbin; do ln -s "usr/$dir" "$work/$dir"; done
"$nspawn" --quiet --settings=no --as-pid2 --machine="rk-container-$RANDOM-$$" \
    --register=no --link-journal=no --resolv-conf=off --timezone=off --private-network --console=pipe \
    --directory="$work" --bind-ro=/usr --bind="$work/opt/local:/usr/local" "${engine_args[@]}" \
    --setenv=DOTNET_EnableDiagnostics=0 -- /usr/bin/python3 -IBu /opt/container-interruption-live.py
