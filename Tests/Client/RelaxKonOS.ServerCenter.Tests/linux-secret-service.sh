#!/usr/bin/env bash
# Run the compiled test on Ubuntu with an ephemeral session bus and no existing keyring.
set -euo pipefail
[[ $EUID != 0 ]]
tests=$(realpath -e "${1:?path to RelaxKonOS.ServerCenter.Tests.dll}")
[[ -f $tests && $(basename "$tests") == RelaxKonOS.ServerCenter.Tests.dll ]]
umask 077
work=$(mktemp -d /var/tmp/rk-keyring.XXXXXXXX)
trap 'rm -rf -- "$work"' EXIT
cd "$work"
export HOME=$work/home XDG_RUNTIME_DIR=$work/run XDG_CONFIG_HOME=$work/config XDG_DATA_HOME=$work/data XDG_CACHE_HOME=$work/cache
mkdir "$HOME" "$XDG_RUNTIME_DIR" "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_CACHE_HOME"
unset DBUS_SESSION_BUS_ADDRESS DBUS_STARTER_ADDRESS GNOME_KEYRING_CONTROL DISPLAY WAYLAND_DISPLAY
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_EnableDiagnostics=0
ulimit -c 0
if [[ ${2:-} == --extract-ubuntu-packages ]]; then
    apt-get -qq download gnome-keyring libsecret-1-0 libgck-1-0 libgcr-base-3-1
    for file in *.deb; do dpkg-deb -x "$file" local; done
    libs=("$work"/local/usr/lib/*/libsecret-1.so.0)
    [[ ${#libs[@]} == 1 && -f ${libs[0]} ]]
    export LD_LIBRARY_PATH="${libs[0]%/*}"
    export PATH="$work/local/usr/bin:/usr/bin:/bin"
fi
dbus-run-session -- bash -seu -o pipefail -- "$tests" <<'SESSION'
[[ -n $DBUS_SESSION_BUS_ADDRESS ]]
openssl rand -hex 32 | gnome-keyring-daemon --foreground --unlock --components=secrets >keyring.log 2>&1 &
daemon=$!
trap 'kill "$daemon" 2>/dev/null || true; wait "$daemon" || true' EXIT
timeout 15 gdbus wait --session org.freedesktop.secrets
owner=$(busctl --user call org.freedesktop.DBus /org/freedesktop/DBus org.freedesktop.DBus GetConnectionUnixProcessID s org.freedesktop.secrets)
[[ $owner == "u $daemon" ]]
timeout 30 dotnet "$1" --linux-secret-service-only
SESSION
