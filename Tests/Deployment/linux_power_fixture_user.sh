#!/usr/bin/env bash
# Runs only inside the offline VM, as the newly created unprivileged user.
set -Eeuo pipefail
[[ $EUID == 1100 && $(id -un) == rktest && $HOME == /home/rktest && -O $HOME ]]
grep -qw rkpower=isolated /proc/cmdline
trap 'printf "LinuxUser test step %s failed\n" "$LINENO" >&2' ERR
umask 077
cd "$HOME"
export XDG_DATA_HOME=$HOME/data XDG_STATE_HOME=$HOME/state XDG_CACHE_HOME=$HOME/cache XDG_CONFIG_HOME=$HOME/config
state=$XDG_STATE_HOME/relaxkonos
data=$XDG_DATA_HOME/relaxkonos
config=$XDG_CONFIG_HOME/relaxkonos
engine=/opt/bundle/deployment/user/relaxkon
install_candidate() {
    "$engine" install --bundle /opt/bundle --port 5000 --guardian-enabled false
    "$engine" status
    curl -fsS http://127.0.0.1:5000/healthz >/dev/null
}
identity() {
    python3 -I - "$state/install-state.json" "$config/secrets" <<'PY'
import hashlib, json, pathlib, sys
record, folder = map(pathlib.Path, sys.argv[1:])
state = json.loads(record.read_bytes())
assert state['installed'] and state['mode'] == 'user'
digest = hashlib.sha256()
for name in ('jwt.secret', 'observability.instance-id', 'observability-audit-hmac.key'):
    secret = (folder / name).read_bytes()
    assert secret
    digest.update(hashlib.sha256(secret).digest())
print(state['installationId'], digest.hexdigest())
PY
}
probe() {
    python3 -I - "$state/server" "$1" <<'PY'
import pathlib, sqlite3, sys
root = pathlib.Path(sys.argv[1])
for name in ('relaxkonos.db', 'event-alerts.db', 'security-audit.db'):
    file = root / name
    assert file.is_file() and not file.is_symlink()
    with sqlite3.connect(file.as_uri() + ('?mode=rw' if sys.argv[2] == 'seed' else '?mode=ro'), uri=True) as db:
        if sys.argv[2] == 'seed':
            db.execute('create table acceptance_purge_marker(name text not null)')
            db.execute('insert into acceptance_purge_marker values (?)', (name,))
        assert db.execute('pragma quick_check').fetchall() == [('ok',)]
        assert db.execute('select name from acceptance_purge_marker').fetchall() == [(name,)]
    db.close()
PY
}
interrupt() {
    # Observe os.remove immediately before the one selected unlink. Leave the
    # release files, user's removal order and all other interpreter calls intact.
    mkdir -p hook
    cat >hook/python3 <<'HOOK'
#!/bin/bash
set -eu
if [[ ${1:-} == -I && ${2:-} == - && ${3:-} == purge ]]; then
    exec /usr/bin/python3 -I -c '
import os, pathlib, sys, time
phase = os.environ["RK_POINT"]
state = pathlib.Path(sys.argv[3])
assert phase in ("database","record") and state == pathlib.Path.home() / "state/relaxkonos"
target = state / (".purge-sqlite" if phase == "database" else "install-state.json")
def observe(event, args):
    if event != "os.remove" or args[0] != str(target):
        return
    assert not (state / "server").exists() and target.is_file()
    if phase == "record":
        assert not (state / "install-manifest.json").exists() and not (state / ".purge-sqlite").exists()
    with (pathlib.Path.home() / "ready").open("x") as stream:
        stream.write(phase)
        stream.flush()
        os.fsync(stream.fileno())
    time.sleep(180)
    os._exit(92)
sys.addaudithook(observe)
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<installed user purge>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
HOOK
    chmod 700 hook/python3
    RK_POINT=$1 PATH="$HOME/hook:$PATH" "$engine" uninstall --delete-data --confirm-delete-data
    return 93
}
case $1 in
    initial)
        [[ ! -e $state && ! -e $data ]]
        install_candidate
        identity >original
        "$engine" stop
        probe seed
        interrupt database
        ;;
    database)
        [[ -s $state/.purge-sqlite && ! -e $state/server && ! -e $data/server ]]
        install_candidate
        [[ ! -e $state/.purge-sqlite && $(identity) == "$(cat original)" ]]
        probe check
        interrupt record
        ;;
    record)
        [[ -f $state/install-state.json && ! -e $state/server && ! -e $state/install-manifest.json &&
            ! -e $config/secrets && ! -e $data/server && ! -e $state/.purge-sqlite ]]
        if "$engine" install --bundle /opt/bundle --port 5000 --guardian-enabled false >refusal 2>&1; then exit 94; fi
        grep -Fq 'missing or changed retained installation identity' refusal
        [[ ! -e $config/secrets && ! -e $data/server && ! -e $state/run/server.pid ]]
        ;;
    *) exit 95 ;;
esac
