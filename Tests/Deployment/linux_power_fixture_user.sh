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
reject_orphan_store() {
    # A second, never-installed XDG tree with a lone SQLite log must remain unclaimed.
    local orphan=$HOME/orphan
    mkdir -p "$orphan/state/relaxkonos/server"
    printf retained > "$orphan/state/relaxkonos/server/event-alerts.db-wal"
    if XDG_STATE_HOME="$orphan/state" "$engine" install --bundle /opt/bundle --port 5000 --guardian-enabled false >orphan.log 2>&1; then
        exit 94
    else
        [[ $? == 64 ]]
    fi
    grep -Fq 'missing or changed retained installation identity' orphan.log
    [[ ! -e $data/server && ! -e $config/secrets && ! -e $orphan/state/relaxkonos/install-state.json &&
        ! -e $orphan/state/relaxkonos/install-manifest.json &&
        $(cat "$orphan/state/relaxkonos/server/event-alerts.db-wal") == retained ]]
}
reject_auxiliary_rekey() {
    local key=$config/secrets/observability-audit-hmac.key
    sha256sum "$state"/server/{event-alerts,security-audit}.db >auxiliary.sha
    mv "$state/server/relaxkonos.db" original-main
    mv "$key" original-hmac
    if "$engine" start >auxiliary.log 2>&1; then
        exit 94
    else
        [[ $? == 64 ]]
    fi
    grep -Fq 'missing identity file: observability-audit-hmac.key' auxiliary.log
    [[ ! -e $key && ! -e $state/server/relaxkonos.db && ! -e $state/run/server.pid ]]
    sha256sum -c auxiliary.sha
    mv original-main "$state/server/relaxkonos.db"
    mv original-hmac "$key"
    probe check
}
active_checks() {
    local lock=$state/run/launcher.lock record=$state/install-state.json manifest=$state/install-manifest.json
    local key=$config/secrets/observability-audit-hmac.key program=$data/server/current
    sha256sum "$record" "$manifest" "$key" "$config/appsettings.user.json" "$state"/server/*.db >active.sha
    # A misplaced link must never truncate or chmod an identity file, even for stop.
    mv "$lock" original-lock
    ln -s "$key" "$lock"
    if "$engine" stop >refused 2>&1; then exit 94; else [[ $? == 64 ]]; fi
    grep -Fq 'unsafe lifecycle lock' refused
    sha256sum -c active.sha
    unlink "$lock"
    mv original-lock "$lock"

    # Empty storage is insufficient to authorize creation of a replacement key.
    mv "$state/server" original-server
    mv "$key" original-key
    if "$engine" start >refused 2>&1; then exit 94; else [[ $? == 64 ]]; fi
    grep -Fq 'missing identity file: observability-audit-hmac.key' refused
    [[ ! -e $key && ! -e $state/server && ! -e $state/run/server.pid ]]
    mv original-key "$key"
    mv original-server "$state/server"
    sha256sum -c active.sha

    mv "$manifest" original-manifest
    python3 -I - "$manifest" <<'PY'
import json, pathlib, sys
saved = json.loads(pathlib.Path('original-manifest').read_bytes())
saved['stateRoot'] += '-other'
pathlib.Path(sys.argv[1]).write_text(json.dumps(saved))
PY
    for action in start configure repair rollback upgrade; do
        args=()
        if [[ $action == upgrade ]]; then args=(--bundle /opt/bundle); fi
        if "$engine" "$action" "${args[@]}" >refused 2>&1; then exit 94; else [[ $? == 64 ]]; fi
        grep -Fq 'invalid active installation' refused
        [[ ! -e $state/run/server.pid && -L $program ]]
    done
    mv original-manifest "$manifest"
    sha256sum -c active.sha
    # Repair can recreate a missing link for a verified active version.
    unlink "$program"
    "$engine" repair
    "$engine" status
    [[ $(identity) == "$(cat original)" ]]
    "$engine" stop
    probe check
    touch /run/rkpower/active-checked
}
retain_and_reinstall() {
    local active_id
    read -r active_id _ <original
    bash /mnt/retain.sh linuxUser "$active_id" >retained
    [[ ! -e $data/server && ! -e $data/bin && ! -e $state/.purge-sqlite ]]
    python3 -I - "$state" <<'PY'
import json, pathlib, stat, sys
state = pathlib.Path(sys.argv[1])
lines = pathlib.Path("retained").read_text().splitlines()
receipt, = [json.loads(line.split(" ", 1)[1]) for line in lines if line.startswith("uninstall-execution ")]
assert receipt["succeeded"] is True and receipt["recoveryMaterialPreserved"] is True
assert receipt["completed"][-1]["targetId"] == "platform.binaries"
assert all(item["stage"] != "CleanPlatformData" for item in receipt["completed"])
identifier, digest = pathlib.Path("original").read_text().split()
for name in ("install-state.json", "install-manifest.json"):
    path = state / name
    info = path.lstat()
    assert stat.S_ISREG(info.st_mode) and stat.S_IMODE(info.st_mode) == 0o600 and info.st_nlink == 1
    document = json.loads(path.read_bytes())
    assert document["mode"] == "user" and document["installationId"] == identifier
    if name == "install-state.json":
        assert document["installed"] is False and document["purgeDatabaseSha256"] is None
        assert document["retainedIdentitySha256"] == digest
PY
    probe check
    sha256sum "$state"/install-{state,manifest}.json "$state"/server/{relaxkonos,event-alerts,security-audit}.db > retained.sha
    # The ID and secrets are intact. A different data root must still be refused.
    if "$engine" install --bundle /opt/bundle --port 5000 --guardian-enabled false --data-root "$HOME/other" >scope.log 2>&1; then
        exit 94
    else
        [[ $? == 64 ]]
    fi
    grep -Fq 'missing or changed retained installation identity' scope.log
    [[ ! -e $HOME/other/server && ! -e $data/server && ! -e $state/run/server.pid ]]
    sha256sum -c retained.sha
    # Replace just one private file in this disposable user's stopped installation.
    local key=$config/secrets/observability.instance-id
    mv "$key" original-id
    cat /proc/sys/kernel/random/uuid >"$key"
    if "$engine" install --bundle /opt/bundle --port 5000 --guardian-enabled false >changed 2>&1; then
        exit 94
    else
        [[ $? == 64 ]]
    fi
    grep -Fq 'missing or changed retained installation identity' changed
    [[ ! -e $data/server && ! -e $state/run/server.pid ]]
    sha256sum -c retained.sha
    mv original-id "$key"
    install_candidate
    [[ $(identity) == "$(cat original)" ]]
    "$engine" stop
    probe check
    touch /run/rkpower/retain-recovered
}
interrupt() {
    # Observe a selected unlink for reboot tests or the subsequent directory
    # flush for block failures. Never change a syscall result.
    mkdir -p hook
    cat >hook/python3 <<'HOOK'
#!/bin/bash
set -eu
if [[ ${1:-} == -I && ${2:-} == - && ${3:-} == purge ]]; then
    exec /usr/bin/python3 -I -c '
import os, pathlib, sys, time
phase = os.environ["RK_POINT"]
state = pathlib.Path(sys.argv[3])
assert phase in ("publish","database","record","writer") and state == pathlib.Path.home() / "state/relaxkonos"
target = state / (".purge-sqlite" if phase == "database" else "install-state.json")
def observe(event, args):
    if event != "os.remove" or args[0] != str(target):
        return
    assert not (state / "server").exists() and target.is_file()
    if phase == "record":
        assert not (state / "install-manifest.json").exists() and not (state / ".purge-sqlite").exists()
    if phase == "database":
        assert target.stat().st_size and target.stat().st_nlink == 1 and target.stat().st_mode & 0o777 == 0o600
        assert (state / "install-manifest.json").is_file()
    signal()
    time.sleep(180)
    os._exit(92)

def signal():
    # Publish the breakpoint atomically in volatile memory only.
    ready = pathlib.Path("/run/rkpower/ready")
    pending = ready.with_suffix(".pending")
    with pending.open("x") as stream:
        stream.write(phase)
    os.rename(pending, ready)
    return ready.parent

if phase == "writer":
    fdopen = os.fdopen
    def hook(fd, mode="r", *args, **kwargs):
        stream = fdopen(fd, mode, *args, **kwargs)
        if mode == "wb":
            write = stream.write
            def partial(data):
                count = write(data)
                if data.startswith(b"RKSQL2"):
                    stream.flush()
                    assert os.fstat(fd).st_nlink == 0 and not (state / ".purge-sqlite").exists()
                    pathlib.Path("/run/rkpower/anonymous").touch(exist_ok=False)
                    os._exit(92)
                return count
            stream.write = partial
        return stream
    os.fdopen = hook
elif os.getenv("RK_BLOCK_ERROR"):
    flush = os.fsync
    def watch(fd):
        if not os.path.samefile(fd, state) or (state / "server").exists() != (phase == "publish"):
            return flush(fd)
        if phase == "record" and target.exists():
            return flush(fd)
        if phase == "publish":
            import json
            saved = json.loads(target.read_bytes())
            assert saved["installed"] is False and saved["purgeDatabaseSha256"]
            assert not (state / ".purge-sqlite").exists()
        elif phase == "database":
            assert target.stat().st_size and (state / "install-manifest.json").is_file()
        else:
            assert not (state / "install-manifest.json").exists() and not (state / ".purge-sqlite").exists()
        folder = signal()
        for _ in range(400):
            if (folder / "go").exists():
                try:
                    return flush(fd)
                except OSError as error:
                    (folder / "errno").write_text(str(error.errno))
                    raise
            time.sleep(.1)
        os._exit(91)
    os.fsync = watch
else:
    sys.addaudithook(observe)
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<installed user purge>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
HOOK
    chmod 700 hook/python3
    # Stabilize the pre-uninstall fixture, including the comparison identity.
    # No fixture sync of the user filesystem occurs at the actual breakpoint.
    sync -f "$HOME"
    if [[ -n ${RK_BLOCK_ERROR:-} || $1 == writer ]]; then
        sync -f "$state"
        if RK_POINT=$1 PATH="$HOME/hook:$PATH" "$engine" uninstall --delete-data --confirm-delete-data >failure 2>&1; then
            exit 96
        else
            [[ $? == 66 ]]
        fi
        if [[ $1 == writer ]]; then
            [[ -f /run/rkpower/anonymous && ! -e $state/.purge-sqlite && ! -e $data/server ]]
        else
            grep -Fq 'Data removal stopped. Inspect remaining data and identity before reinstalling.' failure
        fi
        python3 -I - <<'PY'
import json, pathlib
lines = pathlib.Path("failure").read_text().splitlines()
receipt, = [json.loads(line.split(" ", 1)[1]) for line in lines if line.startswith("uninstall-execution ")]
assert receipt["succeeded"] is False and not receipt["notExecuted"]
assert receipt["recoveryMaterialPreserved"] is False
failure, = receipt["failed"]
assert failure["stage"] == "CleanPlatformData" and failure["errorCode"] == "uninstall.user_data_failed"
PY
        return
    fi
    RK_POINT=$1 PATH="$HOME/hook:$PATH" "$engine" uninstall --delete-data --confirm-delete-data
    return 93
}
case $1 in
    initial)
        [[ ! -e $state && ! -e $data ]]
        if [[ -z ${RK_BLOCK_ERROR:-} && ! -e /mnt/cut.id ]]; then reject_orphan_store; fi
        install_candidate
        identity >original
        "$engine" stop
        probe seed
        if [[ -z ${RK_BLOCK_ERROR:-} && ! -e /mnt/cut.id ]]; then
            active_checks
            reject_auxiliary_rekey
            retain_and_reinstall
            interrupt writer
            probe check
            install_candidate
            [[ $(identity) == "$(cat original)" && ! -e $state/.purge-sqlite ]]
            "$engine" stop
            probe check
            touch /run/rkpower/writer-recovered
        fi
        if [[ -n ${RK_BLOCK_ERROR:-} ]]; then interrupt publish; else interrupt database; fi
        ;;
    publish)
        [[ -n ${RK_BLOCK_ERROR:-} && ! -e $data/server && ! -e $state/.purge-sqlite ]]
        [[ $(identity) == "$(cat original)" ]]
        probe check
        install_candidate
        [[ $(identity) == "$(cat original)" ]]
        "$engine" stop
        probe check
        touch /run/rkpower/publish-recovered
        interrupt database
        ;;
    database)
        [[ -s $state/.purge-sqlite && ! -e $data/server ]]
        [[ -n ${RK_BLOCK_ERROR:-} || ! -e $state/server ]]
        install_candidate
        [[ ! -e $state/.purge-sqlite && $(identity) == "$(cat original)" ]]
        probe check
        if [[ -n ${RK_BLOCK_ERROR:-} ]]; then touch /run/rkpower/recovered; fi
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
