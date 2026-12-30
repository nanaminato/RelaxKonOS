#!/bin/bash
# Ubuntu test host, root. Private Core and Helper. Only the default mode shares the local Engine.
set -euo pipefail
if [[ $# == 4 && $3 == --private-deployment-tablet ]]; then
    set -- "$1" "$2" --private-deployment-volumes "$4"
    tablet_recovery=1
else
    tablet_recovery=0
fi
release=$(realpath -- "$1")
nspawn=$(realpath -- "$2")
[[ $(id -u) == 0 && -x $release/server/RelaxKonOS.Server && -x $release/privileged-helper/RelaxKonOS.PrivilegedHelper ]]
[[ ${3:-} == --private-ledgers || -x /usr/bin/docker ]]
case ${3:-} in
    --private-exit)
        [[ $# == 3 && -x /usr/bin/dockerd ]]
        engine_args=(--capability=CAP_NET_ADMIN --setenv=RK_PRIVATE_RESOURCES=1 --setenv=RK_PRIVATE_EXIT=1) ;;
    --private-ledgers) engine_args=(--setenv=RK_PRIVATE_LEDGERS=1) ;;
    --private-engine) [[ -x /usr/bin/dockerd ]]; engine_args=(--capability=CAP_NET_ADMIN,CAP_SYS_PTRACE) ;;
    --private-resources|--private-volumes|--private-builds|--private-storage|--private-deployment-alerts|--private-deployment-volumes|--private-deployment-secrets|--private-deployment-template|--private-deployment-compose|--private-deployment-compose-removal|--private-deployment-removal|--private-deployment-handoff|--private-deployment-sites|--private-deployment-detach|--private-deployment-tls)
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
if [[ ${3:-} == --private-deployment-@(alerts|volumes|secrets|template|compose|compose-removal|removal|handoff|sites|detach|tls) ]]; then
    # No host socket. Only volume recovery can accept an SSH-only client bridge.
    [[ $# == 3 || ( $# == 4 && $3 == --private-deployment-volumes ) ]]
    cp "$(dirname "$0")/deployment-alert-live.py" "$work/opt/"
    if [[ $3 == --private-deployment-@(volumes|secrets|sites|detach|tls) ]]; then
        cp "$(dirname "$0")/deployment-volume-live.py" "$work/opt/"
    fi
    if [[ $3 == --private-deployment-secrets ]]; then
        cp "$(dirname "$0")/deployment-secret-live.py" "$work/opt/"
    fi
    if [[ $3 == --private-deployment-@(compose|compose-removal) ]]; then
        # Docker's embedded DNS needs these symlink targets inside the private network namespace.
        mkdir "$work/etc/alternatives"
        cp -P /etc/alternatives/{iptables,ip6tables}{,-save,-restore} "$work/etc/alternatives/"
        if [[ $3 == --private-deployment-compose-removal ]]; then
            touch "$work/opt/test-catalog-handoff"
            cp "$(dirname "$0")/deployment-template-live.py" "$work/opt/handoff.py"
        fi
        cp "$(dirname "$0")/deployment-compose-live.py" "$work/opt/"
        cp "$(dirname "$0")/deployment-site-live.py" "$work/opt/template-worker.py"
    fi
    if [[ $3 == --private-deployment-@(template|removal|handoff) ]]; then
        if [[ $3 == --private-deployment-handoff ]]; then touch "$work/opt/test-catalog-handoff"; fi
        if [[ $3 == --private-deployment-@(removal|handoff) ]]; then touch "$work/opt/test-catalog-removal"; fi
        cp "$(dirname "$0")/deployment-template-live.py" "$work/opt/"
        cp "$(dirname "$0")/deployment-site-live.py" "$work/opt/template-worker.py"
    fi
    if [[ $3 == --private-deployment-@(secrets|sites|detach|tls) ]]; then
        # Certificate issuance and website publication verify the exact Helper through sudo.
        mkdir -p "$work/etc/alternatives"
        if test -L /usr/bin/sudo; then ln -s "$(readlink -f /usr/bin/sudo)" "$work/etc/alternatives/sudo"; fi
        printf 'rktest ALL=(root) /opt/privileged-helper/RelaxKonOS.PrivilegedHelper\n' >"$work/etc/sudoers"
        chmod 0440 "$work/etc/sudoers"
        cp "$work/etc/pam.d/relaxkonos" "$work/etc/pam.d/sudo"
    fi
    if [[ $3 == --private-deployment-@(sites|detach|tls) ]]; then
        [[ -x /usr/sbin/nginx ]]
        if [[ $3 == --private-deployment-detach ]]; then touch "$work/opt/site-removal-only"; fi
        if [[ $3 == --private-deployment-tls ]]; then touch "$work/opt/deployment-tls"; fi
        cp "$(dirname "$0")/deployment-site-live.py" "$work/opt/"
        mkdir -p "$work/etc/systemd/system"
        cat >"$work/etc/systemd/system/nginx.service" <<'UNIT'
[Unit]
DefaultDependencies=no
[Service]
Type=exec
ExecStart=/usr/sbin/nginx -g 'daemon off;'
ExecReload=/bin/sh -ec 'echo request >> /run/route-reloads; if test -f /run/reject-route-reload; then rm /run/reject-route-reload; exit 1; fi; exec /usr/sbin/nginx -s reload'
KillSignal=SIGQUIT
UNIT
    fi
    engine_args=(--capability=CAP_NET_ADMIN,CAP_BPF)
fi
if [[ ${3:-} == --private-builds ]]; then
    # Nested runc must install its cgroup device filter for the fixed /bin/true
    # RUN fixture. No client handoff or host Engine socket is allowed in this mode.
    [[ $# == 3 ]]
    engine_args=(--capability=CAP_NET_ADMIN,CAP_BPF --setenv=RK_PRIVATE_RESOURCES=1 --setenv=RK_PRIVATE_BUILDS=1)
fi
if [[ ${3:-} == --private-storage ]]; then
    # Only the fixed, offline storage writer/reader can run nested runc here.
    [[ $# == 3 ]]
    engine_args=(--capability=CAP_NET_ADMIN,CAP_BPF --setenv=RK_PRIVATE_RESOURCES=1 --setenv=RK_PLUGIN_STORAGE=1)
fi
if [[ ${3:-} == --private-volumes || ${3:-} == --private-storage ]]; then
    cp "$(dirname "$0")/docker_volume_fixture.py" "$work/opt/"
    engine_args+=(--setenv=RK_PLUGIN_VOLUMES=1)
fi
# Optional SSH-only bridge for the two production clients. Only use with the isolated Engine.
if [[ $# -eq 4 ]]; then
    [[ $3 == --private-volumes || $3 == --private-deployment-volumes ]]
    clients=$(realpath -e -- "$4")
    [[ $clients =~ ^/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+$ ]]
    [[ $(stat -c '%u:%a' "$clients") == "$SUDO_UID:700" ]]
    cp "$(dirname "$0")/nginx_client_handoff.py" "$work/opt/"
    engine_args+=(--bind="$clients:/opt/nginx-clients")
    if (( tablet_recovery )); then
        install -D -m 0644 /etc/ssl/openssl.cnf "$work/etc/ssl/openssl.cnf"
        cp "$(dirname "$0")/tablet_fixture_tls.py" "$work/opt/"
        touch "$work/opt/test-recovery-tablet"
    fi
fi
ulimit -c 0
# Resource tests start an isolated daemon. Only the interruption test shares the host Docker socket.
mkdir -p "$work"/{root,home/rktest,run,tmp,usr,dev,proc,sys,var/lib,var/log,opt/local}
chmod 1777 "$work/tmp"
openssl rand -hex 16 >"$work/etc/machine-id"
cp /usr/lib/os-release "$work/etc/os-release"
ln -s /run "$work/var/run"
for dir in lib lib64 bin sbin; do ln -s "usr/$dir" "$work/$dir"; done
if [[ ${3:-} == --private-engine || ${3:-} == --private-deployment-@(alerts|volumes|secrets|template|compose|compose-removal|removal|handoff|sites|detach|tls) ]]; then
    mkdir -p "$work/etc/systemd/system"
    for target in sysinit basic sockets; do
        printf '[Unit]\nDescription=Private %s\nDefaultDependencies=no\n' "$target" >"$work/etc/systemd/system/$target.target"
    done
    cat >"$work/etc/systemd/system/docker.socket" <<'UNIT'
[Unit]
Description=Disposable Docker API
DefaultDependencies=no
[Socket]
ListenStream=/run/docker.sock
SocketMode=0660
SocketGroup=rkserver
RemoveOnStop=yes
UNIT
    cat >"$work/etc/systemd/system/docker.service" <<'UNIT'
[Unit]
Description=Disposable Docker daemon
DefaultDependencies=no
After=docker.socket
Requires=docker.socket
[Service]
Type=notify
Delegate=yes
TimeoutStartSec=30
TimeoutStopSec=20
ExecStart=/usr/bin/dockerd --host=fd:// --group=rkserver --data-root=/var/lib/rk-docker --storage-driver=vfs --bridge=none --iptables=false --ip6tables=false --ip-forward=false --ip-masq=false
UNIT
    if [[ $3 == --private-deployment-@(alerts|volumes|secrets|template|compose|compose-removal|removal|handoff|sites|detach|tls) ]]; then
        sed -i 's/ --bridge=none / /' "$work/etc/systemd/system/docker.service"
    fi
    cat >"$work/etc/systemd/system/rkengine.service" <<'UNIT'
[Unit]
DefaultDependencies=no
SuccessAction=poweroff-force
FailureAction=poweroff-force
[Service]
Type=oneshot
Environment=RK_ENGINE_TEST=1
Environment=DOTNET_EnableDiagnostics=0
TimeoutStartSec=180
ExecStart=/usr/bin/python3 -IBu /opt/container-interruption-live.py
StandardOutput=append:/opt/verify.log
StandardError=inherit
UNIT
    boot_limit=220
    if [[ $3 == --private-deployment-@(alerts|volumes|secrets|template|compose|compose-removal|removal|handoff|sites|detach|tls) ]]; then
        # Multiple complete Core boots and PAM logins in one Engine lifetime.
        sed -i 's/^TimeoutStartSec=180$/TimeoutStartSec=260/' "$work/etc/systemd/system/rkengine.service"
        boot_limit=300
    fi
    timeout -k 10 "$boot_limit" "$nspawn" --quiet --settings=no --machine="rk-engine-$RANDOM-$$" \
        --register=no --link-journal=no --resolv-conf=off --timezone=off --private-network --console=pipe \
        --directory="$work" --bind-ro=/usr --bind="$work/opt/local:/usr/local" "${engine_args[@]}" \
        --boot -- --unit=rkengine.service --show-status=no >"$workroot/boot.log" 2>&1 || { tail -6 "$workroot/boot.log"; exit 1; }
    tail -42 "$work/opt/verify.log"
    if [[ $3 == --private-deployment-secrets ]]; then
        grep -qx 'PASS private deployment secret recovery' "$work/opt/verify.log"
    elif [[ $3 == --private-deployment-@(compose|compose-removal) ]]; then
        if [[ $3 == --private-deployment-compose-removal ]]; then
            grep -q '^PASS managed offline retirement' "$work/opt/verify.log"
        fi
        grep -qx 'PASS private deployment compose recovery' "$work/opt/verify.log"
    elif [[ $3 == --private-deployment-@(template|removal|handoff) ]]; then
        if [[ $3 == --private-deployment-handoff ]]; then
            grep -q '^PASS sealed stage six' "$work/opt/verify.log"
        elif [[ $3 == --private-deployment-removal ]]; then
            grep -q '^PASS detached volume removed alone' "$work/opt/verify.log"
            grep -q '^PASS same-name and same-label replacement before first dispatch' "$work/opt/verify.log"
        fi
        if [[ $3 == --private-deployment-@(removal|handoff) ]]; then
            grep -q '^PASS instance, revisions and encrypted versions retired' "$work/opt/verify.log"
        fi
        grep -qx 'PASS private deployment template recovery' "$work/opt/verify.log"
    elif [[ $3 == --private-deployment-@(sites|detach|tls) ]]; then
        if [[ $3 == --private-deployment-tls ]]; then
            grep -q '^PASS verified two HTTPS sites ' "$work/opt/verify.log"
        fi
        if [[ $3 == --private-deployment-@(detach|tls) ]]; then
            grep -q '^PASS sole registered root ' "$work/opt/verify.log"
            grep -q '^PASS independent descriptor restored active probe ' "$work/opt/verify.log"
            grep -q '^PASS rollback restored original route ' "$work/opt/verify.log"
        fi
        grep -qx 'PASS private deployment site recovery' "$work/opt/verify.log"
    elif [[ $3 == --private-deployment-volumes ]]; then
        if [[ $# == 4 ]]; then
            grep -qx 'PASS Android deployment recovery verified in a second empty catalog' "$work/opt/verify.log"
        fi
        grep -qx 'PASS private deployment volume recovery' "$work/opt/verify.log"
    elif [[ $3 == --private-deployment-alerts ]]; then
        grep -qx 'PASS private deployment alert recovery' "$work/opt/verify.log"
    else
        grep -qx 'PASS private Docker engine lifecycle' "$work/opt/verify.log"
    fi
    exit
fi
"$nspawn" --quiet --settings=no --as-pid2 --machine="rk-container-$RANDOM-$$" \
    --register=no --link-journal=no --resolv-conf=off --timezone=off --private-network --console=pipe \
    --directory="$work" --bind-ro=/usr --bind="$work/opt/local:/usr/local" "${engine_args[@]}" \
    --setenv=DOTNET_EnableDiagnostics=0 -- /usr/bin/python3 -IBu /opt/container-interruption-live.py
