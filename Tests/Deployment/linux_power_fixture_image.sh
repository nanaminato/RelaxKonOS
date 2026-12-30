#!/usr/bin/env bash
# Build a new regular-file image only. No host mounts, block devices or service changes.
set -euo pipefail
[[ $# == 1 && $EUID == 0 && $1 =~ ^/var/tmp/rk-power\.[a-zA-Z0-9]{8}$ ]]
cd "$1"
[[ $(pwd -P) == "$1" && $(stat -c %u:%a .) == 0:700 && -z $(ls -A) ]]
# The staging parent stays private. Guest system directories must be traversable by service accounts.
umask 022
kernel=$(uname -r)
[[ $kernel =~ ^[0-9.-]+-generic$ ]]
for driver in ata_piix sd_mod sr_mod ext4; do
    [[ $(modprobe --show-depends "$driver") == "builtin $driver" ]]
done
root=$PWD/root
mkdir -p "$root"/{boot,usr,tmp,dev,run,sys,proc,root,mnt,var/{lib,log,tmp,spool},opt/local,etc/{alternatives,systemd/system,pam.d,sudoers.d}}
chmod 1777 "$root"/{tmp,var/tmp}
for dir in lib lib64 bin sbin; do ln -s "usr/$dir" "$root/$dir"; done
# Include only distribution files, never copy home, /etc, /var, /usr/local or the host initramfs.
python3 -I - "$root" <<'PY'
import os, pathlib, shutil, stat, sys
root = pathlib.Path(sys.argv[1])
seen = set()
for package in pathlib.Path('/var/lib/dpkg/info').glob('*.list'):
    for name in package.read_text().splitlines():
        if not name.startswith(('/usr/bin/', '/usr/sbin/', '/usr/lib/', '/usr/lib64/', '/usr/libexec/',
                                '/usr/share/zoneinfo/', '/usr/share/perl', '/usr/share/python',
                                '/usr/share/common-licenses/', '/usr/share/ca-certificates/')):
            continue
        if name.startswith(('/usr/lib/modules/', '/usr/lib/firmware/', '/usr/lib/debug/', '/usr/lib/llvm')) or name in seen:
            continue
        seen.add(name)
        src = pathlib.Path(name)
        if '..' in src.parts or src.parent.resolve() != src.parent:
            continue
        try:
            meta = src.lstat()
        except FileNotFoundError:
            continue
        dst = root / name[1:]
        if stat.S_ISLNK(meta.st_mode):
            dst.parent.mkdir(parents=True, exist_ok=True)
            dst.symlink_to(os.readlink(src))
        elif stat.S_ISREG(meta.st_mode) and meta.st_mode & stat.S_IROTH and meta.st_uid == 0:
            dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src, dst)
            dst.chmod(meta.st_mode & 0o755)
PY
cp /boot/vmlinuz-"$kernel" "$root/boot/vmlinuz"
cp /lib/modules/"$kernel"/kernel/fs/isofs/isofs.ko.zst "$root/boot/"
ln -sf bash "$root/usr/bin/sh"
ln -sf /usr/lib/systemd/systemd "$root/usr/sbin/init"
for bin in /usr/bin/sudo /usr/sbin/visudo; do
    ln -sf "$(readlink -f "$bin")" "$root$bin"
done
cp /usr/lib/os-release "$root/etc/os-release"
printf 'root:x:0:0:root:/root:/bin/bash\nnobody:x:65534:65534:nobody:/:/usr/sbin/nologin\nrelaxkonos-server:x:991:991:server:/var/lib/relaxkonos:/usr/sbin/nologin\n' >"$root/etc/passwd"
printf 'root:x:0:\nsudo:x:27:\nnogroup:x:65534:\nrelaxkonos-server:x:991:\n' >"$root/etc/group"
printf 'root:!:20000:0:99999:7:::\nrelaxkonos-server:!:20000:0:99999:7:::\n' >"$root/etc/shadow"
chmod 600 "$root/etc/shadow"
printf '127.0.0.1 localhost\n' >"$root/etc/hosts"
printf 'hosts: files\npasswd: files\ngroup: files\nshadow: files\n' >"$root/etc/nsswitch.conf"
printf 'auth sufficient pam_rootok.so\naccount required pam_permit.so\nsession required pam_permit.so\n' >"$root/etc/pam.d/runuser"
cp "$root/etc/pam.d/runuser" "$root/etc/pam.d/runuser-l"
touch "$root/etc/machine-id"
for target in sysinit basic network-online; do
    printf '[Unit]\nDescription=Offline test %s\nDefaultDependencies=no\n' "$target" >"$root/etc/systemd/system/$target.target"
done
cat > "$root/etc/systemd/system/rkpower.service" <<'UNIT'
[Unit]
Description=Isolated offline power test
DefaultDependencies=no
After=basic.target
Wants=basic.target
[Service]
Type=oneshot
TimeoutStartSec=15min
StandardOutput=tty
StandardError=tty
TTYPath=/dev/ttyS0
ExecStart=/usr/bin/bash /boot/prepare.sh
UNIT
cat > "$root/boot/prepare.sh" <<'BOOT'
set -euo pipefail
echo "RK Boot $(cat /proc/sys/kernel/random/boot_id)"
ip link set lo up
insmod /boot/isofs.ko.zst
for i in {1..20}; do [[ -b /dev/sr0 ]] && break; sleep .25; done
mount -t iso9660 -o ro /dev/sr0 /mnt
exec bash /mnt/test.sh
BOOT
printf 'serial --unit=0 --speed=115200\nterminal_output serial\nset root=(hd0,msdos1)\nlinux /boot/vmlinuz root=/dev/sda1 rw console=ttyS0,115200 quiet systemd.unit=rkpower.service systemd.show_status=no rkpower=isolated panic=0\nboot\n' >grub.cfg
grub-mkstandalone -O i386-pc-eltorito --locales="" --fonts="" --themes="" --install-modules="biosdisk part_msdos ext2 normal linux serial terminal configfile test echo memdisk tar" --modules="biosdisk part_msdos ext2 serial linux" -o boot.img "boot/grub/grub.cfg=grub.cfg"
truncate -s 6G disk.ext4
mkfs.ext4 -q -F -L RKPOWER -E lazy_itable_init=0,lazy_journal_init=0 -d "$root" disk.ext4
gzip -1 <disk.ext4 >disk.gz
sha256sum boot.img disk.gz >sha256
