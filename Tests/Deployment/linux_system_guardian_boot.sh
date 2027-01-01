#!/bin/bash
# Requires root on Ubuntu. Run only the supplied release in a disposable private boot.
set -euo pipefail
nginx_retention=0
nginx_component=0
nginx_client=
nginx_receipt=0
if [[ $# == 5 && $4 == --nginx-android-desktop ]]; then
    nginx_receipt=1
    set -- "$1" "$2" "$3" --nginx-android "$5"
fi
if [[ $# == 5 && ( $4 == --nginx-desktop || $4 == --nginx-android ) ]]; then
    nginx_client=${4#--nginx-}
    nginx_channel=$(realpath -e -- "$5")
    [[ $nginx_channel =~ ^/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+$ ]]
    [[ $(stat -c '%u:%a' "$nginx_channel") == "$SUDO_UID:700" ]]
    set -- "$1" "$2" "$3" --nginx-component
fi
if [[ $# == 4 && ( $4 == --nginx-retention || $4 == --nginx-component ) ]]; then
    if [[ $4 == --nginx-component ]]; then nginx_component=1; fi
    nginx_retention=1
    # Reuse the private PAM and TLS bootstrap.
    set -- "$1" "$2" "$3" --certificate-removal
fi
frp_suite=
if [[ $# == 5 && $4 == --running-frp-uninstall ]]; then
    frp_suite=$(realpath -e -- "$5")
    [[ -d $frp_suite && -f $frp_suite/IndependentServices.Acceptance ]]
    echo "84f27e39f11169f7adcef8e8b70c9329de17747b1f14dad9fb95eef5682ea716  $frp_suite/frp-linux.tar.gz" | sha256sum -c --status
    set -- "$1" "$2" "$3" --component-uninstall
fi
batch_certificate=0
if [[ $# == 5 && ( $4 == --certificate-batch-desktop || $4 == --certificate-batch-android ) ]]; then
    batch_certificate=1
    set -- "$1" "$2" "$3" "--certificate-${4##*-}" "$5"
fi
tablet_guardian=0
if [[ $# == 5 && $4 == --guardian-tablet ]]; then
    tablet_guardian=1
    set -- "$1" "$2" "$3" --guardian-mobile "$5"
fi
git_uninstall=0
if [[ $# == 4 && $4 == --git-uninstall ]]; then
    git_uninstall=1
    set -- "$1" "$2" "$3" --storage-only
fi
git_channel=
if [[ $# == 5 && $4 == --git-desktop ]]; then
    git_channel=$(realpath -e -- "$5")
    [[ $git_channel =~ ^/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+$ ]]
    [[ $(stat -c '%u:%a' "$git_channel") == "$SUDO_UID:700" ]]
    set -- "$1" "$2" "$3" --storage-only
fi
tablet_records=0
if [[ $# == 5 ]]; then
    case "$4" in
        --tunnel-definition-tablet|--tunnel-profile-tablet|--proxy-tablet|--proxy-retained-tablet)
            tablet_records=1
            set -- "$1" "$2" "$3" "${4%-tablet}-android" "$5"
            ;;
    esac
fi
tablet_backup=0
if [[ $# == 5 && $4 == --backup-batch-tablet ]]; then
    tablet_backup=1
    set -- "$1" "$2" "$3" --backup-batch-android "$5"
fi
batch_backup=0
if [[ $# == 4 && $4 == --backup-batch ]]; then
    batch_backup=1
    set -- "$1" "$2" "$3" --backup-custom
elif [[ $# == 5 && ( $4 == --backup-batch-desktop || $4 == --backup-batch-android ) ]]; then
    batch_backup=1
    set -- "$1" "$2" "$3" "--backup-custom-${4##*-}" "$5"
fi
tablet_compose=0
if [[ $# == 5 && ( $4 == --compose-batch-tablet || $4 == --compose-batch-custom-tablet ) ]]; then
    tablet_compose=1
    set -- "$1" "$2" "$3" "${4%-tablet}-android" "$5"
fi
batch_compose=0
if [[ $# == 4 && $4 == --compose-batch-uninstall ]]; then
    batch_compose=1
    set -- "$1" "$2" "$3" --compose-uninstall
elif [[ $# == 5 && ( $4 == --compose-batch-desktop || $4 == --compose-batch-android || $4 == --compose-batch-custom-android ) ]]; then
    batch_compose=1
    set -- "$1" "$2" "$3" "--compose-${4#--compose-batch-}" "$5"
fi
tablet_deployment=0
if [[ $# == 5 && ( $4 == --deployment-tablet || $4 == --deployment-volume-tablet ||
                    $4 == --deployment-managed-tablet || $4 == --deployment-managed-volume-tablet ) ]]; then
    tablet_deployment=1
    set -- "$1" "$2" "$3" "${4%-tablet}-android" "$5"
fi
deployment_fault=
if [[ $# == 4 && ( $4 == --deployment-managed-write-failure || $4 == --deployment-managed-settle-failure ) ]]; then
    deployment_fault=${4#--deployment-managed-}
    set -- "$1" "$2" "$3" --deployment-split-custom-managed-uninstall
elif [[ $# == 4 && ( $4 == --deployment-mounted-uninstall || $4 == --deployment-write-failure ) ]]; then
    deployment_fault=${4#--deployment-}
    set -- "$1" "$2" "$3" --deployment-split-uninstall
fi
batch_deployment=0
if [[ ${4:-} == --deployment-batch-uninstall || ${4:-} == --deployment-batch-write-failure ]]; then
    if [[ $4 == --deployment-batch-write-failure ]]; then
        deployment_fault=write-failure
    fi
    batch_deployment=1
    set -- "$1" "$2" "$3" --deployment-split-custom-managed-uninstall "${@:5}"
fi
split_deployment=0
case ${4:-} in
    --deployment-split-uninstall|--deployment-split-managed-uninstall|--deployment-split-custom-uninstall|--deployment-split-custom-managed-uninstall)
        split_deployment=1
        set -- "$1" "$2" "$3" "--deployment-${4#--deployment-split-}" "${@:5}"
        ;;
esac
custom_deployment=0
case ${4:-} in
    --deployment-custom-uninstall|--deployment-custom-managed-uninstall)
        custom_deployment=1
        set -- "$1" "$2" "$3" "--deployment-${4#--deployment-custom-}" "${@:5}"
        ;;
esac
managed_deployment=0
case ${4:-} in
    --deployment-managed-uninstall|--deployment-managed-desktop|--deployment-managed-android|--deployment-managed-volume-desktop|--deployment-managed-volume-android)
        managed_deployment=1
        set -- "$1" "$2" "$3" "--deployment-${4#--deployment-managed-}" "${@:5}"
        ;;
esac
launcher_mode=
if [[ $# == 6 && $4 == --launcher-replay ]]; then
    [[ $5 == linuxSystem || $5 == linuxUser ]] || exit 64
    launcher_mode=$5
    launcher_file=$(realpath -e -- "$6")
    set -- "$1" "$2" "$3"
fi
guardian_user_stream=0
if [[ $# == 5 && $4 == --guardian-stream-user ]]; then
    guardian_user_stream=1
    set -- "$1" "$2" "$3" --guardian-stream "$5"
fi
[[ $# == 3 || ( $# == 5 && ( $4 == --docker-watch || $4 == --guardian-stream ) ) || ( $# == 4 && ( $4 == --native-services || $4 == --native-services-user || $4 == --storage-only || $4 == --recovery-roles || $4 == --guardian-reboot || $4 == --certificate-removal || $4 == --certificate-uninstall || $4 == --inbound-uninstall || $4 == --retire-uninstall || $4 == --tailscale-disable || $4 == --tunnel-uninstall || $4 == --proxy-uninstall || $4 == --bookmark-uninstall || $4 == --backup-removal || $4 == --backup-custom || $4 == --deployment-uninstall || $4 == --compose-discard || $4 == --compose-uninstall || $4 == --compose-uninstall-custom || $4 == --component-uninstall || $4 == --database-recovery || $4 == --guardian-watch || $4 == --docker-watch ) ) || ( $# == 5 && ( $4 == --inbound-runtime || $4 == --certificate-import || $4 == --certificate-transfer || $4 == --component-center || $4 == --component-cancel || $4 == --external-mihomo || $4 == --samba || $4 == --task-purge || $4 == --guardian-mobile || $4 == --deployment-desktop || $4 == --deployment-android || $4 == --deployment-volume-desktop || $4 == --deployment-volume-android || $4 == --compose-android || $4 == --compose-desktop || $4 == --compose-custom-android || $4 == --compose-custom-desktop || $4 == --backup-android || $4 == --backup-desktop || $4 == --backup-custom-android || $4 == --backup-custom-desktop || $4 == --bookmark-desktop || $4 == --history-desktop || $4 == --certificate-desktop || $4 == --certificate-android || $4 == --retire-uninstall-desktop || $4 == --retire-uninstall-android || $4 == --retire-android || $4 == --retire-desktop || $4 == --draft-android || $4 == --draft-desktop || $4 == --subscription-android || $4 == --subscription-desktop || $4 == --principal-android || $4 == --principal-desktop || $4 == --inbound-android || $4 == --inbound-desktop || $4 == --proxy-desktop || $4 == --proxy-android || $4 == --proxy-retained-android || $4 == --tunnel-definition-android || $4 == --tunnel-profile-android ) ) || ( $# == 7 && $4 == --managed-expiry ) || ( $# == 6 && ( $4 == --managed-expiry || $4 == --expiry-replay || $4 == --guardian-mismatch || $4 == --docker-watch-rollback ) ) ]] || exit 64
nspawn=$(realpath -- "$1")
bundle=$(realpath -- "$2")
[[ $(id -u) == 0 && -x $nspawn && -f $bundle && $3 =~ ^[0-9a-f]{64}$ ]]
echo "$3  $bundle" | sha256sum -c --status
work=$(mktemp -d /var/tmp/rk-guardian-boot.XXXXXXXX)
trap 'rm -rf -- "$work"' EXIT
root=$work/root
# Guest system paths must be traversable by the installed service user.
# The enclosing mktemp directory remains private.
if [[ ${4:-} == --samba ]]; then umask 022; fi
mkdir -p "$root"/{usr,tmp,dev,run,sys,proc,root,var/{lib,log,tmp,spool},opt/{local,bundle},etc/{alternatives,systemd/system,pam.d,sudoers.d},home/rktest}
chmod 1777 "$root"/{tmp,var/tmp}
for dir in lib lib64 bin sbin; do ln -s "usr/$dir" "$root/$dir"; done
cp /usr/lib/os-release "$root/etc/os-release"
cp /etc/{nsswitch.conf,login.defs,shells} "$root/etc/"
for bin in /usr/bin/sudo /usr/sbin/visudo; do
    if [[ -L "$bin" && $(readlink "$bin") == /etc/alternatives/* ]]; then
        ln -s "$(readlink -f "$bin")" "$root$(readlink "$bin")"
    fi
done
printf '127.0.0.1 localhost\n' >"$root/etc/hosts"
printf 'root:x:0:0:root:/root:/bin/bash\nnobody:x:65534:65534:nobody:/:/usr/sbin/nologin\nrktest:x:1100:1100:tester:/home/rktest:/bin/bash\nrelaxkonos-server:x:991:991:server:/var/lib/relaxkonos:/usr/sbin/nologin\n' >"$root/etc/passwd"
printf 'root:x:0:\nsudo:x:27:\nnogroup:x:65534:\nrktest:x:1100:\nrelaxkonos-server:x:991:\n' >"$root/etc/group"
printf 'root:!:20000:0:99999:7:::\nrktest:!:20000:0:99999:7:::\nrelaxkonos-server:!:20000:0:99999:7:::\n' >"$root/etc/shadow"
chmod 0600 "$root/etc/shadow"
printf 'auth sufficient pam_rootok.so\naccount required pam_permit.so\nsession required pam_permit.so\n' >"$root/etc/pam.d/runuser"
cp "$root/etc/pam.d/runuser" "$root/etc/pam.d/runuser-l"
chown 1100:1100 "$root/home/rktest"
ln -s /dev/null "$root/etc/systemd/system/systemd-networkd-wait-online.service"
for target in sysinit basic network-online; do
    printf '[Unit]\nDescription=Private boot %s\nDefaultDependencies=no\n' "$target" >"$root/etc/systemd/system/$target.target"
done
unzip -qq "$bundle" -d "$root/opt/bundle"
# The system uninstaller verifies both workers' cross-UID /proc/PID/exe
# inside the private PID namespace, including on the second Guardian boot.
capabilities=(--capability=CAP_SYS_PTRACE)
success='PASS independent system Guardian'
if [[ ${4:-} == --native-services || ${4:-} == --native-services-user ]]; then
    [[ -x /usr/sbin/nginx && -x /usr/sbin/squid ]]
    mkdir -p "$root"/{etc/alternatives,var/log/squid,var/spool/squid,srv}
    if [[ -L /usr/sbin/squid ]]; then
        ln -s "$(readlink -f /usr/sbin/squid)" "$root/etc/alternatives/squid"
    fi
    printf 'proxy:x:13:13:proxy:/var/spool/squid:/usr/sbin/nologin\n' >>"$root/etc/passwd"
    printf 'proxy:x:13:\n' >>"$root/etc/group"
    chown 13:13 "$root"/var/{log/squid,spool/squid}
    cp "$(dirname "$0")/linux_native_services.py" "$root/opt/"
    success='PASS LinuxSystem independent Nginx and Squid lifecycle'
    if [[ $4 == --native-services-user ]]; then
        # The personal launcher uses the host login policy, never the system installer.
        printf 'auth required pam_unix.so\naccount required pam_unix.so\n' >"$root/etc/pam.d/login"
        touch "$root/opt/test-native-user"
        success='PASS LinuxUser independent Nginx and Squid lifecycle'
    fi
fi
if [[ ${4:-} == --storage-only ]]; then
    if [[ -n $git_channel ]]; then
        capabilities+=("--bind=$git_channel:/opt/nginx-clients")
        cp "$(dirname "$0")/../Server/nginx_client_handoff.py" "$root/opt/"
    fi
    touch "$root/opt/test-storage-only"
    if (( git_uninstall )); then touch "$root/opt/test-git-uninstall"; fi
    echo 'auth required pam_unix.so' >"$root/etc/pam.d/common-auth"
    echo 'account required pam_unix.so' >"$root/etc/pam.d/common-account"
    echo 'password required pam_unix.so' >"$root/etc/pam.d/chpasswd"
    cp "$(dirname "$0")/linux_system_authenticated.py" "$root/opt/git-storage.py"
    success='PASS LinuxSystem registered storage and final purge'
fi
if [[ ${4:-} == --database-recovery ]]; then
    cp "$(dirname "$0")/linux_purge_sqlite_probe.py" "$root/opt/"
    touch "$root/opt/test-database-recovery"
    success='PASS LinuxSystem journal recovery and fresh purge'
fi
if [[ -n $frp_suite ]]; then
    cp -r -- "$frp_suite" "$root/opt/frp"
    chmod 755 "$root/opt/frp/IndependentServices.Acceptance"
    cp "$(dirname "$0")/linux_system_frp_live.py" "$root/opt/"
    success='PASS LinuxSystem running FRP selective uninstall and cleanup'
elif [[ ${4:-} == --component-uninstall ]]; then
    touch "$root/opt/test-component-uninstall"
    success='PASS LinuxSystem staged component uninstall and cleanup'
fi
if [[ ${4:-} == --guardian-watch ]]; then
    touch "$root/opt/test-guardian-watch"
    success='PASS LinuxSystem Guardian heartbeat handoff and cleanup'
fi
if [[ ${4:-} == --docker-watch ]]; then
    touch "$root/opt/test-docker-watch"
    if [[ ${5:-} == --preview-stream ]]; then
        touch "$root/opt/test-preview-stream"
    elif [[ $# == 5 ]]; then
        clients=$(realpath -e -- "$5")
        [[ $clients =~ ^/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+$ ]]
        [[ $(stat -c '%u:%a' "$clients") == "$SUDO_UID:700" ]]
        [[ -x /usr/sbin/sshd && -x /usr/bin/ssh-keygen ]]
        # No password authentication. Only the fixed read-only probe is accepted.
        sed -i 's/^root:!:/root:*:/' "$root/etc/shadow"
        printf 'sshd:x:983:65534:sshd:/run/sshd:/usr/sbin/nologin\n' >>"$root/etc/passwd"
        cp "$(dirname "$0")"/{linux_worker_preview_ssh.py,../Server/nginx_client_handoff.py} "$root/opt/"
        capabilities+=("--bind=$clients:/opt/nginx-clients")
    fi
    cp "$(dirname "$0")/../../Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/LinuxUninstallFacts.py" "$root/opt/"
    success='PASS LinuxSystem Docker standby registration and removal'
fi
if [[ ${4:-} == --tailscale-disable ]]; then
    printf '@include common-auth\n@include common-account\n' >"$root/etc/pam.d/sudo"
    touch "$root/opt/test-tailscale-disable"
fi
if [[ ${4:-} == --task-purge ]]; then
    mkdir "$root/opt/task-fixtures"
    cp -- "$5"/{Queued,Running,Cancelling,NeedsRecovery,Cancelled}.db "$root/opt/task-fixtures/"
    cp -- "$(dirname "$0")/linux_task_purge.py" "$root/opt/"
    success='PASS LinuxSystem cancelled run allowed final purge'
fi
usr=/usr
if [[ ${4:-} == --samba ]]; then
    success='PASS isolated Samba uninstall'
    # Only the private mount namespace may combine the extracted files and read-only system libraries.
    test "$(readlink /proc/self/ns/mnt)" != "$(readlink /proc/1/ns/mnt)"
    packages=$(realpath -e -- "$5")
    test -x "$packages/usr/sbin/smbd"
    test -x "$packages/usr/bin/smbclient"
    usr=$work/overlay
    mkdir -p "$usr"
    mount -t overlay overlay -o "lowerdir=$packages/usr:/usr" "$usr"
    trap 'umount -- "$usr" && rm -rf -- "$work"' EXIT
    mkdir -p "$root"/{etc/samba,etc/systemd/system/smbd.service.d,var/{log/samba,cache/samba,lib/samba/{private,usershares},spool/samba},srv/fixture,home/rktest}
    chown 1100:1100 "$root"/{srv/fixture,home/rktest}
    chmod 0700 "$root/var/lib/samba/private"
    cp "$(dirname "$0")/linux_system_samba_live.py" "$root/opt/"
    cp "$(dirname "$0")/linux_system_authenticated.py" "$root/opt/samba-host.py"
    echo 'auth required pam_unix.so' >"$root/etc/pam.d/common-auth"
    echo 'account required pam_unix.so' >"$root/etc/pam.d/common-account"
    echo 'password required pam_unix.so' >"$root/etc/pam.d/chpasswd"
    printf '@include common-auth\n@include common-account\n' >"$root/etc/pam.d/sudo"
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
if [[ -n $launcher_mode ]]; then
    mkdir "$root/mnt"
    printf '%s\n' "$launcher_mode" >"$root/opt/test-launcher-replay"
    printf 'auth required pam_unix.so\naccount required pam_unix.so\n' >"$root/etc/pam.d/login"
    install -m 0644 "$launcher_file" "$root/mnt/cli.sh"
    install -m 0644 "$(dirname "$0")/linux_power_fixture_launcher.sh" "$root/mnt/retain.sh"
    cp "$(dirname "$0")/linux_launcher_replay_live.py" "$root/opt/verify.py"
    success="PASS $launcher_mode installed launcher policy replay"
elif [[ ${4:-} == --guardian-stream ]]; then
    # Private nspawn network plus an independent client network namespace.
    capabilities=(--capability=CAP_SYS_PTRACE,CAP_NET_ADMIN)
    [[ -x /usr/bin/dotnet && -x /usr/bin/ip && -x /usr/bin/ss ]]
    cp "$(dirname "$0")/linux_system_guardian_live.py" "$root/opt/verify.py"
    cp "$(dirname "$0")/linux_guardian_stream.py" "$root/opt/"
    cp "$5" "$root/opt/peer.tgz"
    echo 'auth required pam_unix.so' >"$root/etc/pam.d/common-auth"
    echo 'account required pam_unix.so' >"$root/etc/pam.d/common-account"
    echo 'password required pam_unix.so' >"$root/etc/pam.d/chpasswd"
    success='PASS isolated LinuxSystem Guardian stream and final purge'
    if (( guardian_user_stream )); then
        touch "$root/opt/test-guardian-stream-user"
        printf 'auth required pam_unix.so\naccount required pam_unix.so\n' >"$root/etc/pam.d/login"
        # Match the setgid PAM helper on the read-only /usr mount.
        if [[ -g /usr/sbin/unix_chkpwd ]]; then
            shadow_gid=$(stat -c %g /usr/sbin/unix_chkpwd)
            [[ $shadow_gid -gt 0 && $shadow_gid -lt 100 ]]
            printf 'shadow:x:%s:\n' "$shadow_gid" >>"$root/etc/group"
            chgrp "$shadow_gid" "$root/etc/shadow"
            chmod 0640 "$root/etc/shadow"
        fi
        success='PASS isolated LinuxUser Guardian stream and final purge'
    fi
elif [[ ${4:-} == --component-center || ${4:-} == --component-cancel ]]; then
    if [[ $4 == --component-cancel ]]; then touch "$root/opt/check-cancellation"; fi
    capabilities=(--capability=CAP_SYS_PTRACE,CAP_NET_ADMIN)
    cp "$5" "$root/opt/component.tar.gz"
    cp "$(dirname "$0")/linux_system_component_boot.py" "$root/opt/verify.py"
    success='PASS isolated component lifecycle'
elif [[ ${4:-} == --external-mihomo ]]; then
    # The test client verifies its peer socket through the Server account's /proc entries.
    echo "ba3ce607747a07f948fc35780e108a4a7c7f552a38b9bd4d115f313ebcb89c20  $5" | sha256sum -c --status
    gzip -dc -- "$5" >"$root/opt/mihomo"
    chmod 755 "$root/opt/mihomo"
    cp "$(dirname "$0")/linux_system_mihomo_boot.py" "$root/opt/verify.py"
    cp "$(dirname "$0")/linux_system_authenticated.py" "$root/opt/activation.py"
    echo 'auth required pam_unix.so' >"$root/etc/pam.d/common-auth"
    echo 'account required pam_unix.so' >"$root/etc/pam.d/common-account"
    echo 'password required pam_unix.so' >"$root/etc/pam.d/chpasswd"
    success='PASS independent external Mihomo'
elif [[ ${4:-} == --managed-expiry || ${4:-} == --expiry-replay ]]; then
    # Only inside this fresh PID/network namespace. The service host checks /proc/<DynamicUser pid>/root.
    capabilities=(--capability=CAP_SYS_PTRACE,CAP_NET_ADMIN)
    echo "e2bdf179c15a3652955dc44867e33ca0965c9c9b91b34267dcc5a5d639a5feee  $6" | sha256sum -c --status
    tar xOf "$6" sing-box-1.14.3-linux-amd64/sing-box >"$root/opt/sing-box"
    cp "$5" "$root/opt/check.tar.gz"
    chmod 755 "$root/opt/sing-box"
    cp "$(dirname "$0")/linux_system_expiry_boot.py" "$root/opt/verify.py"
    cp "$(dirname "$0")/linux_system_authenticated.py" "$root/opt/activation.py"
    echo 'auth required pam_unix.so' >"$root/etc/pam.d/common-auth"
    echo 'account required pam_unix.so' >"$root/etc/pam.d/common-account"
    echo 'password required pam_unix.so' >"$root/etc/pam.d/chpasswd"
    if [[ $# == 7 ]]; then
        clients=$(realpath -e -- "$7")
        [[ $clients =~ ^/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+$ ]]
        [[ $(stat -c '%u:%a' "$clients") == "$SUDO_UID:700" ]]
        cp "$(dirname "$0")/nginx_client_handoff.py" "$root/opt/"
        capabilities+=("--bind=$clients:/opt/nginx-clients")
    fi
    success='PASS independent managed expiry'
else
    if [[ ${4:-} == --deployment-volume-desktop || ${4:-} == --deployment-volume-android ]]; then
        touch "$root/opt/test-deployment-volume"
        set -- "$1" "$2" "$3" "--deployment-${4##*-}" "$5"
    fi
    if [[ ${4:-} == --deployment-desktop || ${4:-} == --deployment-android ]]; then
        printf '%s' "${4##*-}" >"$root/opt/test-deployment-client"
        set -- "$1" "$2" "$3" --deployment-uninstall "$5"
    elif [[ ${4:-} == --certificate-desktop || ${4:-} == --certificate-android ]]; then
        printf '%s' "${4##*-}" >"$root/opt/test-certificate-client"
        if (( batch_certificate )); then touch "$root/opt/test-certificate-batch"; fi
        touch "$root/opt/test-certificate-uninstall"
        set -- "$1" "$2" "$3" --certificate-removal "$5"
    elif [[ ${4:-} == --retire-uninstall-desktop || ${4:-} == --retire-uninstall-android || ${4:-} == --retire-desktop || ${4:-} == --retire-android || ${4:-} == --draft-desktop || ${4:-} == --draft-android || ${4:-} == --subscription-desktop || ${4:-} == --subscription-android || ${4:-} == --principal-desktop || ${4:-} == --principal-android || ${4:-} == --inbound-desktop || ${4:-} == --inbound-android ]]; then
        if [[ $4 == --retire-uninstall-* ]]; then touch "$root/opt/test-retire-uninstall"; fi
        if [[ $4 == --retire-* ]]; then touch "$root/opt/test-inbound-retire"; fi
        if [[ $4 == --draft-* ]]; then touch "$root/opt/test-inbound-draft"; fi
        if [[ $4 == --subscription-* ]]; then touch "$root/opt/test-inbound-subscription"; fi
        if [[ $4 == --principal-* ]]; then touch "$root/opt/test-inbound-principal"; fi
        printf '%s' "${4##*-}" >"$root/opt/test-inbound-client"
        touch "$root/opt/test-inbound-uninstall"
        set -- "$1" "$2" "$3" --certificate-removal "$5"
    elif [[ ${4:-} == --inbound-runtime ]]; then
        echo "e2bdf179c15a3652955dc44867e33ca0965c9c9b91b34267dcc5a5d639a5feee  $5" | sha256sum -c --status
        install -m 0600 "$5" "$root/opt/test-inbound-runtime"
        touch "$root/opt/test-inbound-uninstall"
        set -- "$1" "$2" "$3" --certificate-removal
    elif [[ ${4:-} == --retire-uninstall ]]; then
        touch "$root/opt/test-inbound-retire" "$root/opt/test-inbound-uninstall" "$root/opt/test-retire-uninstall"
        set -- "$1" "$2" "$3" --certificate-removal
    elif [[ ${4:-} == --inbound-uninstall ]]; then
        touch "$root/opt/test-inbound-uninstall" "$root/opt/test-checkpoint-boot"
        set -- "$1" "$2" "$3" --certificate-removal
    elif [[ ${4:-} == --certificate-uninstall ]]; then
        touch "$root/opt/test-certificate-uninstall"
        set -- "$1" "$2" "$3" --certificate-removal
    fi
    if [[ ${4:-} == --compose-android || ${4:-} == --compose-desktop || ${4:-} == --compose-custom-android || ${4:-} == --compose-custom-desktop ]]; then
        printf '%s' "${4##*-}" >"$root/opt/test-compose-client"
        if [[ $4 == --compose-custom-* ]]; then
            set -- "$1" "$2" "$3" --compose-uninstall-custom "$5"
        else
            set -- "$1" "$2" "$3" --compose-uninstall "$5"
        fi
    elif [[ ${4:-} == --bookmark-desktop || ${4:-} == --history-desktop ]]; then
        printf '%s' "${4%-desktop}" >"$root/opt/test-browser-client"
        set -- "$1" "$2" "$3" --bookmark-uninstall "$5"
    elif [[ ${4:-} == --proxy-desktop || ${4:-} == --proxy-android || ${4:-} == --proxy-retained-android ]]; then
        printf '%s' "$4" >"$root/opt/test-proxy-client"
        set -- "$1" "$2" "$3" --proxy-uninstall "$5"
    elif [[ ${4:-} == --tunnel-*-android ]]; then
        case "$4" in
            --tunnel-definition-android) echo definition >"$root/opt/test-tunnel-client" ;;
            --tunnel-profile-android) echo profile >"$root/opt/test-tunnel-client" ;;
            *) exit 64 ;;
        esac
        set -- "$1" "$2" "$3" --tunnel-uninstall "$5"
    elif [[ ${4:-} == --backup-*-android || ${4:-} == --backup-*-desktop || ${4:-} == --backup-android || ${4:-} == --backup-desktop ]]; then
        printf '%s' "${4##*-}" >"$root/opt/test-backup-client"
        if [[ $4 == --backup-custom-* ]]; then touch "$root/opt/test-backup-custom"; fi
        set -- "$1" "$2" "$3" --backup-removal "$5"
    fi
    if [[ ${4:-} == --tunnel-uninstall || ${4:-} == --proxy-uninstall || ${4:-} == --bookmark-uninstall || ${4:-} == --backup-removal || ${4:-} == --backup-custom || ${4:-} == --deployment-uninstall || ${4:-} == --compose-discard || ${4:-} == --compose-uninstall || ${4:-} == --compose-uninstall-custom || ${4:-} == --certificate-removal || ${4:-} == --tailscale-disable || ${4:-} == --recovery-roles || ${4:-} == --guardian-mobile || ${4:-} == --certificate-transfer || ${4:-} == --certificate-import ]]; then
        # The installed PAM service includes these files. Only the private
        # boot's rktest account gets a password. No host accounts are mounted.
        echo 'auth required pam_unix.so' >"$root/etc/pam.d/common-auth"
        echo 'account required pam_unix.so' >"$root/etc/pam.d/common-account"
        echo 'password required pam_unix.so' >"$root/etc/pam.d/chpasswd"
        cp "$(dirname "$0")/linux_system_authenticated.py" "$root/opt/recovery-roles.py"
        if [[ -f $root/opt/test-inbound-uninstall ]]; then
            cp "$(dirname "$0")/linux_inbound_source.py" "$root/opt/"
            cp "$(dirname "$0")/../../deployment/linux/inbound_checkpoint_registry.py" "$root/opt/"
        fi
        success='PASS isolated recovery roles'
        if (( tablet_records )); then
            install -D -m 0644 /etc/ssl/openssl.cnf "$root/etc/ssl/openssl.cnf"
            touch "$root/opt/test-records-tablet"
        fi
        if [[ $4 == --deployment-uninstall ]]; then
            # Match the private deployment fixture. Nested runc installs a cgroup
            # device filter and dockerd manages its bridge inside this network.
            capabilities=(--capability=CAP_SYS_PTRACE,CAP_NET_ADMIN,CAP_BPF)
            # Create a daemon and registry entirely inside the boot's private network.
            cp "$(dirname "$0")/linux_system_deployment_live.py" "$root/opt/"
            if (( tablet_deployment )); then
                install -D -m 0644 /etc/ssl/openssl.cnf "$root/etc/ssl/openssl.cnf"
                touch "$root/opt/test-deployment-tablet"
            fi
            if [[ -n $deployment_fault ]]; then
                touch "$root/opt/test-deployment-$deployment_fault"
            fi
            if [[ $batch_deployment == 1 ]]; then
                touch "$root/opt/test-deployment-batch"
            fi
            if [[ $split_deployment == 1 ]]; then
                touch "$root/opt/test-deployment-split"
            fi
            if [[ $custom_deployment == 1 ]]; then
                touch "$root/opt/test-deployment-custom"
            fi
            if [[ $managed_deployment == 1 ]]; then
                touch "$root/opt/test-deployment-managed"
                cp "$(dirname "$0")/../Server/deployment-compose-live.py" "$root/opt/managed-worker.py"
                cp -P /etc/alternatives/{iptables,ip6tables}{,-save,-restore} "$root/etc/alternatives/"
            fi
            cp "$(dirname "$0")/../Server/deployment-site-live.py" "$root/opt/template-worker.py"
            echo 'docker:x:993:' >>"$root/etc/group"
            ln -s /run "$root/var/run"
            printf '[Unit]\nDefaultDependencies=no\n' >"$root/etc/systemd/system/sockets.target"
            cat >"$root/etc/systemd/system/docker.service" <<'UNIT'
[Unit]
Description=Private deployment test Docker
DefaultDependencies=no
[Service]
Type=notify
Delegate=yes
TimeoutStartSec=30
ExecStart=/usr/bin/dockerd --host=unix:///run/docker.sock --group=docker --data-root=/var/lib/rk-docker --storage-driver=vfs --iptables=false --ip6tables=false --ip-forward=false --ip-masq=false
UNIT
            success='PASS LinuxSystem retained deployment uninstall and reinstall'
            if [[ $deployment_fault == mounted-uninstall ]]; then
                success='PASS LinuxSystem mounted deployment refused authorization with HTTP 409 before stop'
            fi
        fi
        if [[ $4 == --compose-discard || $4 == --compose-uninstall || $4 == --compose-uninstall-custom ]]; then
            if [[ $4 == --compose-uninstall || $4 == --compose-uninstall-custom ]]; then touch "$root/opt/test-compose-uninstall"; fi
            if [[ $4 == --compose-uninstall-custom ]]; then touch "$root/opt/test-compose-custom"; fi
            # A private daemon shares no socket, state, PID or network namespace
            # with the machine's Engine. Import only the pre-existing test image.
            [[ -x /usr/bin/dockerd && -S /run/docker.sock ]]
            host=(docker --host unix:///run/docker.sock)
            image=redis:8-alpine
            image_id=$("${host[@]}" image inspect "$image" --format '{{.Id}}')
            [[ "$image_id" =~ ^sha256:[0-9a-f]{64}$ ]]
            [[ $("${host[@]}" image inspect "$image" --format '{{len .Config.Volumes}}') == 0 ]]
            "${host[@]}" ps -a --no-trunc --format '{{.ID}} {{.State}}' | sort >"$work/before"
            service_group=$(stat -c %g /run/docker.sock)
            [[ $service_group -gt 0 && $(getent group docker | cut -d: -f3) == "$service_group" ]]
            printf 'docker:x:%s:\n' "$service_group" >>"$root/etc/group"
            socket=$work/engine.sock
            engine=(docker --host "unix://$socket")
            printf '{}\n' >"$work/daemon.json"
            unshare --net --mount --propagation private --pid --mount-proc --fork --kill-child=KILL \
                bash -euc '
                    mount -t tmpfs tmpfs /run
                    ip link set lo up
                    exec dockerd --config-file "$1/daemon.json" --host "unix://$1/engine.sock" \
                        --group docker --data-root "$1/engine-data" --exec-root /run/rk-engine \
                        --pidfile /run/rk-engine.pid --exec-opt native.cgroupdriver=cgroupfs \
                        --feature containerd-snapshotter=false --storage-driver=vfs --bridge=none \
                        --iptables=false --ip6tables=false --ip-masq=false --ip-forward=false
                ' _ "$work" >"$work/engine.log" 2>&1 &
            namespace=$!
            stop_engine() {
                if [[ -r /proc/$namespace/task/$namespace/children ]]; then
                    local child
                    child=$(xargs </proc/"$namespace"/task/"$namespace"/children) || child=
                    if [[ $child =~ ^[0-9]+$ && -e /proc/$child/exe && /proc/$child/exe -ef /usr/bin/dockerd &&
                          $(awk '/^PPid:/{print $2}' /proc/"$child"/status) == "$namespace" ]]; then
                        kill -TERM "$child" || true
                    fi
                fi
                for _ in {1..100}; do kill -0 "$namespace" 2>/dev/null || break; sleep .1; done
                kill -TERM "$namespace" 2>/dev/null || true
                wait "$namespace" || true
                rm -rf -- "$work"
            }
            trap stop_engine EXIT
            for _ in {1..150}; do
                kill -0 "$namespace" 2>/dev/null || { echo 'FAIL isolated Docker startup'; exit 1; }
                if [[ -S $socket ]] && "${engine[@]}" info >/dev/null 2>&1; then break; fi
                sleep .1
            done
            [[ -S $socket && ! $socket -ef /run/docker.sock ]]
            [[ $("${engine[@]}" info --format '{{.DockerRootDir}}') == "$work/engine-data" ]]
            [[ -z $("${engine[@]}" ps -aq) ]]
            # Host containerd may report the OCI index ID. VFS reports the
            # image config ID, which covers the ordered uncompressed layers.
            "${host[@]}" image save "$image" -o "$work/image.tar"
            [[ $("${host[@]}" image inspect "$image" --format '{{.Id}}') == "$image_id" ]]
            config=$(tar -xOf "$work/image.tar" manifest.json | python3 -c 'import json,sys; item, = json.load(sys.stdin); print(item["Config"])')
            [[ $config =~ ^blobs/sha256/[0-9a-f]{64}$ ]]
            config_id=$(tar -xOf "$work/image.tar" "$config" | sha256sum | cut -d" " -f1)
            [[ $config_id == "${config##*/}" ]]
            "${engine[@]}" image load -i "$work/image.tar" >/dev/null
            [[ $("${engine[@]}" image inspect "$image" --format '{{.Id}}') == "sha256:$config_id" ]]
            capabilities+=("--bind=$socket:/run/docker.sock")
            if (( batch_compose )); then touch "$root/opt/test-compose-batch"; fi
            if (( tablet_compose )); then
                install -D -m 0644 /etc/ssl/openssl.cnf "$root/etc/ssl/openssl.cnf"
                touch "$root/opt/test-compose-tablet"
            fi
            touch "$root/opt/test-compose-discard"
            success='PASS LinuxSystem Compose discard, reinstall and purge'
            echo 'PASS isolated Engine with separate state, socket and verified fixture image'
        fi
        if [[ $4 == --backup-removal || $4 == --backup-custom ]]; then
            if [[ $4 == --backup-custom ]]; then touch "$root/opt/test-backup-custom"; fi
            if (( batch_backup )); then touch "$root/opt/test-backup-batch"; fi
            if (( tablet_backup )); then
                install -D -m 0644 /etc/ssl/openssl.cnf "$root/etc/ssl/openssl.cnf"
                touch "$root/opt/test-backup-tablet"
            fi
            touch "$root/opt/test-backup-removal"
            success='PASS LinuxSystem definition backup retention and removal'
        fi
        if [[ -f $root/opt/test-browser-client ]]; then
            case $(<"$root/opt/test-browser-client") in
                --history) success='PASS LinuxSystem history client uninstall and cleanup' ;;
                --bookmark) success='PASS LinuxSystem bookmark client uninstall and cleanup' ;;
                *) exit 64 ;;
            esac
        elif [[ -f $root/opt/test-proxy-client ]]; then
            success='PASS LinuxSystem proxy client uninstall and cleanup'
        elif [[ -f $root/opt/test-tunnel-client ]]; then
            success='PASS LinuxSystem tunnel client uninstall and cleanup'
        elif [[ $4 == --tunnel-uninstall || $4 == --proxy-uninstall || $4 == --bookmark-uninstall ]]; then
            if [[ $4 == --tunnel-uninstall ]]; then touch "$root/opt/test-tunnel-uninstall"; fi
            if [[ $4 != --bookmark-uninstall ]]; then touch "$root/opt/test-proxy-uninstall"; fi
            touch "$root/opt/test-bookmark-uninstall"
            success='PASS LinuxSystem account bookmark uninstall and cleanup'
        fi
        if [[ $4 == --certificate-removal ]]; then
            printf '@include common-auth\n@include common-account\n' >"$root/etc/pam.d/sudo"
            mkdir "$root/etc/ssl"
            install -m 0644 /etc/ssl/openssl.cnf "$root/etc/ssl/openssl.cnf"
            touch "$root/opt/test-certificate-removal"
            success='PASS LinuxSystem certificate removal and final purge'
            if [[ -f $root/opt/test-inbound-runtime ]]; then
                success='PASS LinuxSystem published ledger retirement, identity, retained replay history and platform purge'
            elif [[ -f $root/opt/test-retire-uninstall ]]; then
                success='PASS LinuxSystem stage six retirement, retained replay protection and final purge'
            elif [[ -f $root/opt/test-inbound-retire ]]; then
                success='PASS LinuxSystem client retirement, retained replay protection and final purge'
            elif [[ -f $root/opt/test-inbound-draft ]]; then
                success='PASS LinuxSystem receipt pair only, original identity, empty ledger retirement and final platform purge'
            elif [[ -f $root/opt/test-inbound-uninstall ]]; then
                success='PASS LinuxSystem inbound handoff, identity, replay and final retained uninstall'
            fi
            if [[ -f $root/opt/test-certificate-uninstall ]]; then success='PASS LinuxSystem certificate handoff and cleanup'; fi
        fi
        if [[ $4 == --tailscale-disable ]]; then
            success='PASS LinuxSystem Tailscale disabled startup checks and final purge'
        fi
        if [[ ${4:-} == --guardian-mobile || -f $root/opt/test-deployment-client || -f $root/opt/test-compose-client || -f $root/opt/test-backup-client || -f $root/opt/test-tunnel-client || -f $root/opt/test-proxy-client || -f $root/opt/test-browser-client || -f $root/opt/test-certificate-client || -f $root/opt/test-inbound-client ]]; then
            clients=$(realpath -e -- "$5")
            [[ $clients =~ ^/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+$ ]]
            [[ $(stat -c '%u:%a' "$clients") == "$SUDO_UID:700" ]]
            capabilities+=("--bind=$clients:/opt/nginx-clients")
            cp "$(dirname "$0")/../Server/nginx_client_handoff.py" "$root/opt/"
        fi
        if [[ ${4:-} == --guardian-mobile ]]; then
            if (( tablet_guardian )); then
                install -D -m 0644 /etc/ssl/openssl.cnf "$root/etc/ssl/openssl.cnf"
                touch "$root/opt/test-guardian-tablet"
            fi
            cp "$(dirname "$0")/linux_guardian_mobile.py" "$root/opt/"
            success='PASS isolated Guardian mobile recovery'
        fi
        if [[ $4 == --certificate-transfer || $4 == --certificate-import ]]; then
            [[ -d $5 && $(stat -c %a "$5") == 700 && $(stat -c %u "$5") == 0 ]]
            [[ ! -e $5/transfer.bin && ! -e $5/pins.json ]]
            printf '@include common-auth\n@include common-account\n' >"$root/etc/pam.d/sudo"
            if [[ $4 == --certificate-import ]]; then
                [[ ! -e $5/target && ! -e $5/incoming && ! -e $5/deployed && ! -e $5/notice ]]
                mkdir "$root/opt/exchange" "$root/etc/ssl"
                install -m 0644 /etc/ssl/openssl.cnf "$root/etc/ssl/openssl.cnf"
                capabilities+=("--bind=$(realpath -e -- "$5"):/opt/exchange")
                success='PASS isolated certificate import'
            else
                install -m 0600 "$5/input.bin" "$root/opt/input.bin"
                success='PASS isolated certificate export'
            fi
        fi
    fi
    if [[ ${4:-} == --guardian-reboot ]]; then
        echo first >"$root/opt/boot-phase"
        success='PASS isolated Guardian boot recovery'
    fi
    if [[ ${4:-} == --docker-watch-rollback ]]; then
        touch "$root/opt/test-docker-watch-rollback"
        success='PASS LinuxSystem Docker watch upgrade and rollback'
    fi
    if [[ ${4:-} == --guardian-mismatch || ${4:-} == --docker-watch-rollback ]]; then
        [[ $6 =~ ^[0-9a-f]{64}$ ]]
        other=$(realpath -e -- "$5")
        printf '%s  %s\n' "$6" "$other" | sha256sum -c --status
        unzip -qq "$other" -d "$root/opt/alternate"
    fi
    cp "$(dirname "$0")/linux_system_guardian_live.py" "$root/opt/verify.py"
fi
usr_binding="--bind-ro=$usr:/usr"
if [[ $nginx_retention == 1 ]]; then
    # A private overlay receives the real dpkg operation, with an isolated
    # database for nginx and, for component ownership checks, nginx-common.
    test "$(readlink /proc/self/ns/mnt)" != "$(readlink /proc/1/ns/mnt)"
    [[ $work =~ ^/var/tmp/rk-guardian-boot\.[A-Za-z0-9]{8}$ && $(realpath "$work") == "$work" ]]
    test "$(dpkg-query -W -f='${Status}' nginx)" = 'install ok installed'
    test "$(dpkg-query -S /usr/sbin/nginx)" = 'nginx: /usr/sbin/nginx'
    [[ -f /usr/sbin/nginx && ! -L /usr/sbin/nginx ]]
    usr=$work/private-usr
    mkdir "$usr" "$work/upper" "$work/cow"
    mount -t overlay overlay -o "lowerdir=/usr,upperdir=$work/upper,workdir=$work/cow" "$usr"
    trap 'umount -- "$usr" && rm -rf -- "$work"' EXIT
    [[ $(findmnt -rn -o FSTYPE -M "$usr") == overlay ]]
    usr_binding="--bind=$usr:/usr"
    mkdir -p "$root"/{etc/nginx,var/{lib/dpkg/{info,updates,triggers,parts},log/nginx,lib/nginx}}
    dpkg-query -s nginx >"$root/var/lib/dpkg/status"
    cp -- /var/lib/dpkg/info/nginx.* "$root/var/lib/dpkg/info/"
    if [[ $nginx_component == 1 ]]; then
        # The packaged systemd unit belongs to nginx-common on Ubuntu.
        test "$(dpkg-query -W -f='${Status}' nginx-common)" = 'install ok installed'
        echo >>"$root/var/lib/dpkg/status"
        dpkg-query -s nginx-common >>"$root/var/lib/dpkg/status"
        cp -- /var/lib/dpkg/info/nginx-common.* "$root/var/lib/dpkg/info/"
        mkdir -p "$root"/{etc/apt/{sources.list.d,apt.conf.d,preferences.d},var/{lib/apt/lists/partial,cache/apt/archives/partial}}
        touch "$root/opt/test-nginx-component"
        if [[ -n $nginx_client ]]; then
            capabilities+=("--bind=$nginx_channel:/opt/nginx-clients")
            cp "$(dirname "$0")/../Server/nginx_client_handoff.py" "$root/opt/"
            echo "$nginx_client" >"$root/opt/test-nginx-client"
            if [[ $nginx_receipt == 1 ]]; then touch "$root/opt/test-nginx-receipt"; fi
        fi
    fi
    cp /var/lib/dpkg/info/format "$root/var/lib/dpkg/info/format"
    : >"$root/var/lib/dpkg/available"
    cp "$(dirname "$0")/linux_nginx_retention_live.py" "$root/opt/"
    success='PASS LinuxSystem Nginx package and separate retained content removal'
fi
cat >"$root/etc/systemd/system/rkguardian.service" <<'UNIT'
[Unit]
DefaultDependencies=no
SuccessAction=poweroff-force
FailureAction=poweroff-force
[Service]
Type=oneshot
TimeoutStartSec=400
ExecStart=/usr/bin/python3 -IBu /opt/verify.py
StandardOutput=append:/opt/verify.log
StandardError=inherit
UNIT
run_boot() {
    timeout -k 10 420 "$nspawn" --quiet --settings=no --machine="rk-guardian-$RANDOM-$$" \
        --register=no --link-journal=no --resolv-conf=off --timezone=off --private-network --console=pipe \
        "${capabilities[@]}" --directory="$root" "$usr_binding" --bind="$root/opt/local:/usr/local" --boot \
        -- --unit=rkguardian.service --show-status=no >"$work/boot.log" 2>&1 || {
            tail -6 "$work/boot.log"
            if [[ ${4:-} == --samba || ${4:-} == --guardian-reboot ]]; then tail -15 "$root/opt/verify.log"; fi
            exit 1
        }
}
if [[ ${4:-} == --expiry-replay ]]; then
    # Both installations start from a clean tree, before any keys or host
    # identities exist. The destination never mounts the source file system.
    cp -a -- "$root" "$work/destination"
    touch "$root/opt/replay-source"
fi
run_boot "$@"
if [[ -f $root/opt/test-checkpoint-boot ]]; then
    grep -qx 'PASS LinuxSystem persistent recovery settings prepared for second boot' "$root/opt/verify.log" || {
        tail -15 "$root/opt/verify.log"; exit 1;
    }
    echo next >"$root/opt/boot-phase"
    run_boot "$@"
    grep -qx 'PASS LinuxSystem second boot enforced independent recovery before startup' "$root/opt/verify.log" || {
        tail -15 "$root/opt/verify.log"; exit 1;
    }
fi
if [[ ${4:-} == --compose-discard || ${4:-} == --compose-uninstall || ${4:-} == --compose-uninstall-custom ]]; then
    "${host[@]}" ps -a --no-trunc --format '{{.ID}} {{.State}}' | sort >"$work/after"
    cmp -s "$work/before" "$work/after"
    [[ -z $("${engine[@]}" ps -aq) && -z $("${engine[@]}" volume ls -q) ]]
    echo 'PASS host container IDs and states unchanged, isolated Engine containers and volumes empty'
fi
if [[ ${4:-} == --expiry-replay ]]; then
    grep -qx "$success" "$root/opt/verify.log" || { tail -20 "$root/opt/verify.log"; exit 1; }
    grep '^PASS ' "$root/opt/verify.log"
    source_id="$root/opt/source-id"
    source_instance="$root/opt/proxy-instance"
    # Only keys created in this run's throwaway private boot. They stay
    # under the root-only temporary directory and never enter test output.
    source_keys="$root/var/lib/relaxkonos/server-home/.aspnet/DataProtection-Keys"
    [[ $(realpath -e "$source_keys") == "$source_keys" && $(stat -c %u "$source_keys") == 991 ]]
    [[ -f $source_instance && ! -L $source_instance ]]
    source_dir="$root/var/lib/relaxkonos/server-home/replay-source"
    root="$work/destination"
    install -d -m 0700 "$root/opt/foreign"
    install -m 0600 "$source_id" "$root/opt/foreign/source-id"
    install -m 0644 "$source_instance" "$root/opt/source-instance"
    install -d -m 0700 "$root/opt/foreign/keys"
    for key in "$source_keys"/key-*.xml; do
        [[ -f $key && ! -L $key && $(stat -c '%u:%h' "$key") == 991:1 ]]
        install -m 0600 "$key" "$root/opt/foreign/keys/"
    done
    for file in proxy-server.protected proxy-server.protected.expiry proxy-server.head grant-id; do
        [[ -s "$source_dir/$file" && ! -L "$source_dir/$file" ]]
        install -m 0600 "$source_dir/$file" "$root/opt/foreign/$file"
    done
    success='PASS independent destination refused foreign ledger'
    run_boot "$@"
fi
if [[ ${4:-} == --guardian-reboot ]]; then
    grep -qx 'PASS interrupted Guardian launch retained' "$root/opt/verify.log" || { tail -15 "$root/opt/verify.log"; exit 1; }
    echo next >"$root/opt/boot-phase"
    run_boot "$@"
fi
if [[ ${4:-} == --guardian-watch ]]; then
    grep -E '^(PASS |FAIL |Traceback|  File |[a-zA-Z.]+(Error|Exception):|relaxkonos-.* has no running main process)' "$root/opt/verify.log" || true
elif [[ -f $root/opt/test-checkpoint-boot || $# == 3 || ( $# == 5 && $4 == --docker-watch && $5 == --preview-stream ) || ${4:-} == --component-center || ${4:-} == --component-cancel ]] && grep -qx "$success" "$root/opt/verify.log"; then
    # A successful full run now exceeds 25 lines. Retain all its named checks.
    grep '^PASS ' "$root/opt/verify.log"
else
    tail -25 "$root/opt/verify.log"
fi
grep -qx "$success" "$root/opt/verify.log"
if [[ ${4:-} == --certificate-transfer ]]; then
    install -m 0600 "$root/opt/transfer.bin" "$root/opt/pins.json" "$5/"
fi
# Keep raw read-only evidence on the caller's private channel, separate from test logs.
if [[ ${4:-} == --docker-watch && ${5:-} == --preview-stream ]]; then
    stream="$root/opt/preview-samples"
    [[ ! -L $stream && -f $stream && $(stat -c '%u:%a:%h' "$stream") == 0:600:1 ]]
    cat "$stream" >&3
fi
