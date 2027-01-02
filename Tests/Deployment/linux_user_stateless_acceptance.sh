#!/usr/bin/env bash
# Use a disposable, private home and only the engine included in the candidate release.
set -euo pipefail
[[ $EUID != 0 ]]
zip=$(realpath -e -- "${1:?server zip required}")
digest=${2:?expected SHA-256 required}
[[ $digest =~ ^[0-9a-f]{64}$ ]]
printf '%s  %s\n' "$digest" "$zip" | sha256sum -c --status
work=$(mktemp -d /var/tmp/rk-user-check.XXXXXXXX)
export HOME="$work/home" XDG_CONFIG_HOME="$work/config" XDG_STATE_HOME="$work/state"
export XDG_CACHE_HOME="$work/cache" XDG_DATA_HOME="$work/data"
unset RELAXKONOS_USER_DATA_ROOT RELAXKONOS_USER_STATE_ROOT RELAXKONOS_USER_CONFIG_ROOT RELAXKONOS_USER_CACHE_ROOT
unset RELAXKONOS_PORT RELAXKONOS_GUARDIAN_ENABLED
guardian=${3:-false}
sqlite_probe=$(dirname "$(realpath -e -- "$0")")/linux_purge_sqlite_probe.py
auth_check=$(dirname "$(realpath -e -- "$0")")/linux_user_authenticated.py
[[ $guardian == true || $guardian == false ]]
mkdir "$HOME"
receive=false
if [[ ${4:-} == --task-purge ]]; then
    [[ $# == 5 && $guardian == false ]]
    fixtures=$(realpath -e -- "$5")
elif [[ ${4:-} == --receive-bookmarks || ${4:-} == --receive-subscription ]]; then
    receive=true
    [[ $# == 5 && $guardian == false ]]
    cp -- "$(realpath -e -- "$5")" "$work/transfer.json"
elif [[ ${4:-} == --send-bookmarks ]]; then
    [[ $# == 4 && $guardian == false ]]
elif [[ -n ${5:-} ]]; then
    mkdir -m 700 "$work/launcher"
    cp -- "$(realpath -e -- "$5")" "$work/launcher/relaxkonos-deploy.sh"
fi
bundle="$work/bundle"
engine="$bundle/deployment/user/relaxkon"
state="$work/state/relaxkonos"
data="$work/data/relaxkonos"
cleanup() {
    if [[ -e "$state/run/server.pid" || -e "$data/guardian/run/guardian.pid" ]]; then
        "$engine" stop 8>&- || { echo "Stop failed. Retained $work for inspection." >&2; return 1; }
    fi
    [[ "$work" == /var/tmp/rk-user-check.???????? && -O "$work" && ! -L "$work" ]]
    rm -rf -- "$work"
}
trap cleanup EXIT
unzip -q "$zip" -d "$bundle"
if (( $# > 5 )); then
    [[ $# == 7 && $guardian == true && $4 != --desktop-files && $7 =~ ^[0-9a-f]{64}$ ]]
    other=$(realpath -e -- "$6")
    printf '%s  %s\n' "$7" "$other" | sha256sum -c --status
    unzip -q "$other" -d "$work/alternate"
    python3 -I - "$bundle" "$work/alternate" <<'PY'
import json, pathlib, sys
first, other = map(pathlib.Path,sys.argv[1:])
def version(root):
    return json.loads((root/"manifest.json").read_text(encoding="utf-8-sig"))["version"]
agent = "payload/linux/guardian/RelaxKonOS.Guardian.Agent.dll"
assert version(first) != version(other)
assert (first/agent).read_bytes() != (other/agent).read_bytes()
PY
fi
cd "$work"
port=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')
installation_id() { python3 -c 'import sys,json; print(json.load(open(sys.argv[1]))["installationId"])' "$state/install-state.json"; }
identity_digest() { sha256sum "$work/config/relaxkonos/secrets/"* | sha256sum; }
install_candidate() {
    "$engine" install --bundle "$bundle" --port "$port" --guardian-enabled "$guardian"
    "$engine" status
    curl -fsS --max-time 5 "http://127.0.0.1:$port/healthz" >/dev/null
    for route in native/status native/configuration; do
        code=$(curl -sS --max-time 5 -o /dev/null -w '%{http_code}' "http://127.0.0.1:$port/api/v1.0/gateway-proxy/squid/$route")
        echo "Anonymous $route HTTP $code"
        [[ "$code" == 401 ]]
    done
}
printf 'keep\n' > "$work/business.txt"
if [[ ${4:-} == --authenticated || ${4:-} == --send-bookmarks || $receive == true ]]; then
    if [[ $receive == true ]]; then
        read -r host_id subject_id < <(python3 -I - "$work/transfer.json" <<'PY'
import json, sys, uuid
with open(sys.argv[1]) as stream:
    fixture = json.load(stream)
print(uuid.UUID(fixture["destination"]), uuid.UUID(fixture["recipient"]))
PY
)
    else
        host_id=$(cat /proc/sys/kernel/random/uuid)
        subject_id=$(cat /proc/sys/kernel/random/uuid)
    fi
    export BusinessRecovery__HostId="$host_id"
    binding="BusinessRecovery__Subjects__Linux__${EUID}__"
    export "${binding}Username=$(id -un)" "${binding}SubjectId=$subject_id" "${binding}KeyFile=$work/recovery.key"
    (umask 077; head -c 32 /dev/urandom > "$work/recovery.key")
fi
if [[ ${4:-} == --git-removal || ${4:-} == --git-history || ${4:-} == --git-uninstall ]]; then
    [[ $# == 4 && $guardian == false ]]
    install_candidate
    before=$(installation_id)
    keys=$(identity_digest)
    python3 -I -B "$auth_check" "$state" "$data" "$work" git-remove
    if [[ $4 == --git-history || $4 == --git-uninstall ]]; then
        "$engine" stop
        ledger="$state/server/git-builds/builds.json"
        python3 -I - "$ledger" <<'PY'
import hashlib, json, pathlib, sys, uuid
path = pathlib.Path(sys.argv[1])
ledger = json.loads(path.read_bytes())
assert not ledger['builds'] and not ledger['credentials']
owner, = {r['owner'] for r in ledger['credentialRemovals']}
key = hashlib.sha256((owner + '\nremoved-build-test').encode()).hexdigest()
op = dict(id=str(uuid.uuid4()), repositoryUrl='https://github.com/example/project.git', reference='refs/heads/main',
          commitSha='a'*40, contextDirectory='.', dockerfile='Dockerfile', state='cancelled',
          problemCode='git-build.cancelled', imageReference=None, imageId=None, createdAt='2026-01-01T00:00:00Z',
          finishedAt='2026-01-01T00:01:00Z', logs=['fixture-output'])
ledger['builds'].append(dict(owner=owner, keyHash=key, requestHash='a'*64, operation=op, dispatchStarted=True))
path.write_text(json.dumps(ledger))
PY
        "$engine" start
        curl -fsS --retry 40 --retry-delay 1 --retry-connrefused --max-time 3 "http://127.0.0.1:$port/healthz" >/dev/null
        pid=$(cat "$state/run/server.pid")
        sha256sum "$ledger" > seeded
        if "$engine" uninstall --delete-data --confirm-delete-data 2>refusal; then exit 1; else test "$?" = 66; fi
        grep -Fxq 'purge-blocked retained=git.history. Data was preserved.' refusal
        [[ $(cat "$state/run/server.pid") == "$pid" ]]
        kill -0 "$pid"
        sha256sum --check --status seeded
        echo 'PASS LinuxUser seeded Git history blocked purge before shutdown'
        if [[ $4 == --git-history ]]; then
            python3 -I -B "$auth_check" "$state" "$data" "$work" git-history-remove
        fi
    fi
    if [[ $4 == --git-uninstall ]]; then
        python3 -I -B "$auth_check" "$state" "$data" "$work" git-authorize
        pair=$(<"$work/git-codes")
        sha256sum "$ledger" > approved
        if "$engine" uninstall --git-authorizations "$pair" --delete-data --confirm-delete-data 2>refusal; then exit 1; fi
        if "$engine" uninstall --git-authorizations "$pair,$pair" 2>refusal; then exit 1; fi
        [[ $(cat "$state/run/server.pid") == "$pid" ]]
        sha256sum --check --status approved
        "$engine" uninstall --retain-data --git-authorizations "$pair" > retained
        python3 -I - "$ledger" "$work/git-codes" <<'PY'
import json, pathlib, sys
ledger, grants = map(pathlib.Path, sys.argv[1:])
saved = json.loads(ledger.read_bytes())
assert not saved['builds'] and not saved['credentials']
assert len(saved['credentialRemovals']) == 4 and len(saved['historyRemovals']) == 1
assert ledger.stat().st_mode & 0o077 == 0
lines = pathlib.Path('retained').read_text()
assert 'gcr-' not in lines and 'ghr-' not in lines
receipt, = [json.loads(x.split(' ',1)[1]) for x in lines.splitlines() if x.startswith('uninstall-execution ')]
assert receipt['succeeded'] and not receipt['failed'] and not receipt['notExecuted']
assert [x['targetId'] for x in receipt['completed'] if x['stage'] == 'ProcessExplicitBusinessData'] == [
    kind + code[4:36] for kind, code in zip(('git.history.', 'git.credentials.'), grants.read_text().split(','), strict=True)]
PY
        echo 'PASS LinuxUser Git reverse-order two stage 6 receipts, retained sibling receipts and private ledger'
        sha256sum "$ledger" > original
    else
        sha256sum "$state/server/git-builds/builds.json" > original
        "$engine" uninstall --retain-data > retained
    fi
    install_candidate
    [[ $(installation_id) == "$before" && $(identity_digest) == "$keys" ]]
    if [[ $4 == --git-uninstall ]]; then
        pid=$(cat "$state/run/server.pid")
        if "$engine" uninstall --git-authorizations "$pair" 2>refusal; then exit 1; fi
        [[ $(cat "$state/run/server.pid") == "$pid" ]]
    fi
    python3 -I -B "$auth_check" "$state" "$data" "$work" git-receipts
    if [[ $4 == --git-history || $4 == --git-uninstall ]]; then
        python3 -I -B "$auth_check" "$state" "$data" "$work" git-history-receipt
    fi
    sha256sum --check --status original
    "$engine" uninstall --delete-data --confirm-delete-data > purged
    [[ ! -e "$state" && ! -e "$data/server" ]]
    echo 'PASS LinuxUser Git receipts alone allowed confirmed purge with no manual file transfer'
    exit 0
fi
if [[ ${4:-} == --git-storage ]]; then
    [[ $# == 4 && $guardian == false ]]
    storage="$state/server/alternate/git"
    GitBuilds__RootDirectory=data/alternate/git install_candidate
    unset GitBuilds__RootDirectory
    before=$(installation_id)
    keys=$(identity_digest)
    python3 -I -B "$auth_check" "$state" "$data" "$work" git-create
    sha256sum "$storage/builds.json" > original
    check_git() {
        local pid
        pid=$(cat "$state/run/server.pid")
        python3 -I - "$state/server/relaxkonos.db" <<'PY'
import pathlib, sqlite3, sys
with sqlite3.connect(pathlib.Path(sys.argv[1]).as_uri() + "?mode=ro", uri=True) as db:
    assert db.execute("SELECT relative_path FROM git_build_roots").fetchall() == [('server/alternate/git',)]
PY
        if "$engine" uninstall --delete-data --confirm-delete-data 2>refusal; then exit 1; else test "$?" = 66; fi
        grep -Fxq 'purge-blocked retained=git.credentials. Data was preserved.' refusal
        [[ $(cat "$state/run/server.pid") == "$pid" && $(installation_id) == "$before" && $(identity_digest) == "$keys" ]]
        kill -0 "$pid"
        sha256sum --check --status original
    }
    "$engine" stop
    "$engine" start
    curl -fsS --retry 40 --retry-delay 1 --retry-connrefused --max-time 3 "http://127.0.0.1:$port/healthz" >/dev/null
    python3 -I -B "$auth_check" "$state" "$data" "$work" git-reset
    check_git
    echo 'PASS LinuxUser previous Git ledger blocked purge before shutdown after configuration reset'
    "$engine" uninstall --retain-data > retained
    sha256sum --check --status original
    GitBuilds__RootDirectory=data/alternate/git install_candidate
    unset GitBuilds__RootDirectory
    python3 -I -B "$auth_check" "$state" "$data" "$work" git-reopen
    check_git
    echo 'PASS LinuxUser same installation identity, keys, owner, credential ID and ledger bytes after reinstall'
    "$engine" stop
    mv -- "$storage" "$work/transferred"
    "$engine" uninstall --delete-data --confirm-delete-data > purged
    [[ ! -e "$state" && ! -e "$data/server" ]]
    [[ $(sha256sum "$work/transferred/builds.json" | cut -d' ' -f1) == $(cut -d' ' -f1 original) ]]
    echo 'PASS LinuxUser confirmed purge only after moving the fixture ledger outside the data tree'
    exit 0
fi
if [[ ${4:-} == --nginx-storage ]]; then
    [[ $# == 4 && $guardian == false ]]
    storage="$state/server/alternate/sites"
    NginxManaged__InstallationRoot="$storage" install_candidate
    unset NginxManaged__InstallationRoot
    before=$(installation_id)
    keys=$(identity_digest)
    "$engine" stop
    python3 -I - "$state/server/relaxkonos.db" <<'PY'
import pathlib, sqlite3, sys
with sqlite3.connect(pathlib.Path(sys.argv[1]).as_uri() + "?mode=ro", uri=True) as db:
    assert db.execute("SELECT relative_path FROM nginx_storage_roots").fetchall() == [('server/alternate/sites',)]
PY
    mkdir -p -- "$storage"
    (set -C; printf 'private site fixture\n' > "$storage/site.conf")
    sha256sum "$storage/site.conf" > original
    check_site() {
        local pid
        pid=$(cat "$state/run/server.pid")
        if "$engine" uninstall --delete-data --confirm-delete-data 2>refusal; then exit 1; else test "$?" = 66; fi
        grep -Fxq 'purge-blocked retained=webserver.nginx. Data was preserved.' refusal
        [[ $(cat "$state/run/server.pid") == "$pid" && $(installation_id) == "$before" && $(identity_digest) == "$keys" ]]
        kill -0 "$pid"
        sha256sum --check --status original
    }
    "$engine" start
    curl -fsS --retry 40 --retry-delay 1 --retry-connrefused --max-time 3 "http://127.0.0.1:$port/healthz" >/dev/null
    check_site
    echo 'PASS LinuxUser registered custom Nginx directory blocked purge with unchanged PID and site after configuration reset'
    "$engine" uninstall --retain-data > retained
    sha256sum --check --status original
    install_candidate
    check_site
    echo 'PASS LinuxUser original registered Nginx root, identity, keys and site survived reinstall'
    "$engine" stop
    mv -- "$storage" "$work/transferred"
    "$engine" uninstall --delete-data --confirm-delete-data > purged
    [[ ! -e "$state" && ! -e "$data/server" && $(cat "$work/transferred/site.conf") == 'private site fixture' ]]
    echo 'PASS LinuxUser confirmed purge after transferring custom Nginx storage, external copy intact'
    exit 0
fi
if [[ ${4:-} == --compose-storage ]]; then
    [[ $# == 4 && $guardian == false ]]
    compose="$state/server/alternate/stacks"
    DockerCompose__DataDirectory="$compose" install_candidate
    unset DockerCompose__DataDirectory
    before=$(installation_id)
    keys=$(identity_digest)
    "$engine" stop
    python3 -I - "$state/server/relaxkonos.db" <<'PY'
import pathlib, sqlite3, sys
with sqlite3.connect(pathlib.Path(sys.argv[1]).as_uri() + "?mode=ro", uri=True) as db:
    assert db.execute("SELECT relative_path FROM docker_compose_roots").fetchall() == [('server/alternate/stacks',)]
PY
    mkdir -p -- "$compose/managed/example"
    draft="$compose/managed/example/compose.yml"
    (set -C; printf 'services: {}\n' > "$draft")
    sha256sum "$draft" > original
    check_source() {
        local pid
        pid=$(cat "$state/run/server.pid")
        if "$engine" uninstall --delete-data --confirm-delete-data 2>refusal; then exit 1; else test "$?" = 66; fi
        grep -Fx 'purge-blocked retained=docker.custom-compose.sources. Data was preserved.' refusal
        [[ $(cat "$state/run/server.pid") == "$pid" && $(installation_id) == "$before" && $(identity_digest) == "$keys" ]]
        kill -0 "$pid"
        sha256sum --check --status original
    }
    DockerCompose__DataDirectory="$state/compose" "$engine" start
    curl -fsS --retry 40 --retry-delay 1 --retry-connrefused --max-time 3 "http://127.0.0.1:$port/healthz" >/dev/null
    check_source
    echo 'PASS LinuxUser custom Compose source retained before stopping Core after switching to default directory'
    "$engine" uninstall --retain-data > retained
    sha256sum --check --status original
    DockerCompose__DataDirectory="$state/compose" install_candidate
    check_source
    echo 'PASS LinuxUser original registered Compose root blocked purge after same-identity reinstall'
    "$engine" stop
    mv -- "$compose" "$work/transferred"
    "$engine" uninstall --delete-data --confirm-delete-data > purged
    [[ ! -e "$state" && ! -e "$data/server" && $(cat "$work/transferred/managed/example/compose.yml") == 'services: {}' ]]
    echo 'PASS LinuxUser confirmed purge after transferring custom Compose source, external copy intact'
    exit 0
fi
ApplicationDeployments__RootDirectory=data/custom/history BackupRecovery__RootDirectory=data/custom/backups install_candidate
unset ApplicationDeployments__RootDirectory BackupRecovery__RootDirectory
if [[ ${4:-} == --backup-orphans ]]; then
    [[ $# == 4 && $guardian == false ]]
    before=$(installation_id)
    keys=$(identity_digest)
    "$engine" stop
    backup="$state/server/backup-recovery"
    id=$(cat /proc/sys/kernel/random/uuid)
    obj="$backup/objects/${id//-/}/definition.rkbr"
    tmp="$backup/staging/interrupted/definition.tmp"
    [[ ! -e "$backup/manifests.json" ]]
    mkdir -p -- "$(dirname "$obj")" "$(dirname "$tmp")"
    head -c 1024 /dev/urandom > "$work/sample"
    ( set -C; cp --no-clobber "$work/sample" "$obj"; printf 'incomplete' > "$tmp" )
    sha256sum "$obj" "$tmp" > "$work/original"
    check_backup_retained() {
        [[ ! -e "$backup/manifests.json" && $(installation_id) == "$before" && $(identity_digest) == "$keys" ]]
        sha256sum --check --status "$work/original"
        local pid=$(cat "$state/run/server.pid")
        local url="http://127.0.0.1:$port/api/v1.0/backup-recovery/availability"
        local code
        code=$(curl -sS --max-time 5 -o /dev/null -w '%{http_code}' "$url")
        echo "Anonymous backup availability HTTP $code"
        [[ $code == 401 ]]
        if "$engine" uninstall --delete-data --confirm-delete-data 2>refusal; then exit 1; else test "$?" = 66; fi
        grep -Fx 'purge-blocked retained=application-deployments.state. Data was preserved.' refusal
        [[ $(cat "$state/run/server.pid") == "$pid" ]]
        kill -0 "$pid"
        sha256sum --check --status "$work/original"
    }
    "$engine" start
    curl -fsS --retry 30 --retry-delay 1 --retry-connrefused --max-time 3 "http://127.0.0.1:$port/healthz" >/dev/null
    check_backup_retained
    echo 'PASS LinuxUser missing ledger, orphan and staging intact after restart, backup route 401, purge refused before shutdown'
    "$engine" uninstall --retain-data > retained
    [[ ! -e "$data/server" && ! -e "$data/bin" ]]
    sha256sum --check --status "$work/original"
    install_candidate
    check_backup_retained
    echo 'PASS LinuxUser retained uninstall and reinstall preserved orphan, staging, identity and purge blocker'
    "$engine" stop
    mv -- "$backup" "$work/independent-backup"
    "$engine" uninstall --delete-data --confirm-delete-data > purged
    [[ ! -e "$state" && ! -e "$data/server" ]]
    cmp "$work/sample" "$work/independent-backup/objects/${id//-/}/definition.rkbr"
    echo 'PASS LinuxUser confirmed purge after separate fixture transfer left independent copy unchanged'
    exit 0
fi
if [[ ${4:-} == --partial-program ]]; then
    [[ $# == 4 && $guardian == false ]]
    before=$(installation_id)
    keys=$(identity_digest)
    payload=$(realpath -e "$data/server/current")
    [[ $payload == "$data/server/versions/"* && -d $payload/guardian ]]
    "$engine" stop
    printf retained > "$state/server/acceptance-marker"
    # An actual non-writable subdirectory leaves part of the version behind.
    chmod 500 "$payload/guardian"
    status=0
    "$engine" uninstall --delete-data --confirm-delete-data > failed 2> reason || status=$?
    chmod 700 "$payload/guardian"
    [[ $status == 66 && ! -e $payload/user/relaxkon && ! -e $payload/verify-release-inventory.py &&
       -e $payload/guardian/RelaxKonOS.Guardian.Agent && -f $state/server/relaxkonos.db ]]
    python3 -I - <<'PY'
import json, pathlib
receipt, = [json.loads(line.split(" ",1)[1]) for line in pathlib.Path("failed").read_text().splitlines() if line.startswith("uninstall-execution ")]
assert not receipt["succeeded"] and receipt["recoveryMaterialPreserved"] is True
failure, = receipt["failed"]
assert failure["stage"] == "RemovePrograms" and failure["errorCode"] == "uninstall.user_programs_failed"
assert failure["targetId"] == "platform.binaries"
assert [item["stage"] for item in receipt["notExecuted"]] == ["CleanPlatformData"]
print("PASS LinuxUser real program directory unlink denied, launcher and verifier gone, data cleanup skipped", receipt["planId"])
PY
    # Refuse to follow a redirected repair destination. Replacing an ordinary
    # hard link must leave its other name and contents untouched.
    mkdir "$work/foreign"
    ln -s "$work/foreign" "$payload/user"
    if "$engine" repair --bundle "$bundle" > first 2>&1; then exit 1; fi
    grep -Fxq 'Unsafe repair destination' first
    [[ ! -e $work/foreign/relaxkon ]]
    unlink "$payload/user"
    mkdir "$payload/user"
    ln "$work/business.txt" "$payload/user/relaxkon"
    "$engine" repair --bundle "$bundle"
    [[ $(installation_id) == "$before" && $(identity_digest) == "$keys" && $(cat "$work/business.txt") == keep &&
       $(cat "$state/server/acceptance-marker") == retained && -x $data/bin/relaxkon ]]
    cmp "$data/bin/relaxkon" "$engine"
    cmp "$payload/verify-release-inventory.py" "$bundle/deployment/verify-release-inventory.py"
    "$data/bin/relaxkon" status
    curl -fsS --max-time 5 "http://127.0.0.1:$port/healthz" >/dev/null
    echo 'PASS LinuxUser redirected launcher refused, hard link intact, same-version repair restored launcher, verifier, original identity and healthy service'
    "$data/bin/relaxkon" uninstall --delete-data --confirm-delete-data
    [[ ! -e $state && ! -e $data/server && $(cat "$work/business.txt") == keep ]]
    echo 'PASS repaired LinuxUser launcher completed fresh purge, independent file unchanged'
    exit 0
fi
if [[ ${4:-} == --partial-data || ${4:-} == --partial-database || ${4:-} == --sync-failure ]]; then
    [[ $# == 4 && $guardian == false ]]
    before=$(installation_id)
    keys=$(identity_digest)
    "$engine" stop
    db="$state/server/relaxkonos.db"
    if [[ $4 == --partial-database || $4 == --sync-failure ]]; then
        locked="$state/server"
        [[ -d $locked && ! -L $locked && -O $locked && -f $db && ! -L $db ]]
        database_probe() {
            python3 -I - "$db" "$before" "$1" <<'PY'
import pathlib, sqlite3, sys
path, identity, action = sys.argv[1:]
mode = "rw" if action == "seed" else "ro"
for name in ("relaxkonos.db", "security-audit.db", "event-alerts.db"):
    if action == "stopped" and name != "relaxkonos.db":
        continue  # Do not consume either hot log before the reinstall.
    target = pathlib.Path(path).with_name(name)
    assert target.is_file() and not target.is_symlink(), name
    with sqlite3.connect(target.as_uri()+"?mode="+mode, uri=True) as db:
        marker = identity + "/" + name
        if action == "seed":
            db.execute("CREATE TABLE acceptance_purge_marker(value TEXT NOT NULL)")
            db.execute("INSERT INTO acceptance_purge_marker VALUES (?)", (marker,))
        assert db.execute("PRAGMA quick_check").fetchall() == [("ok",)]
        assert db.execute("SELECT value FROM acceptance_purge_marker").fetchall() == [(marker,)]
        if action == "check" and name == "event-alerts.db":
            assert db.execute("SELECT v FROM acceptance_wal").fetchall() == [(17,)]
        if action == "check" and name == "security-audit.db":
            assert db.execute("SELECT count(*),min(v),max(v) FROM acceptance_rollback").fetchone() == (180,7,7)
    db.close()
PY
        }
        database_probe seed
        if [[ $4 == --sync-failure ]]; then
            # The first two state-directory flushes publish the record and
            # snapshot. Fail only the one following actual server removal.
            command -v strace >/dev/null
            mkdir "$work/probes"
            cat > "$work/probes/python3" <<'SH'
#!/bin/bash
if [[ $1 == -I && $2 == - && $3 == purge ]]; then
    exec /usr/bin/strace -qq -y -o "$HOME/flush.trace" -P "$5" -e trace=fsync -e inject=fsync:error=EIO:when=3 /usr/bin/python3 "$@"
fi
exec /usr/bin/python3 "$@"
SH
            chmod 700 "$work/probes/python3"
            status=0
            PATH="$work/probes:$PATH" "$engine" uninstall --delete-data --confirm-delete-data > failed 2> reason || status=$?
            [[ $status == 66 && ! -e $data/server && ! -e $data/bin && ! -e $state/server ]]
            grep -Fq 'EIO' "$HOME/flush.trace"
            [[ $(installation_id) == "$before" && $(identity_digest) == "$keys" ]]
            [[ $(stat -c '%a:%h' "$state/.purge-sqlite") == 600:1 ]]
            check_purge_failure() {
                python3 -I - "$state" "$1" "${2:-staged}" <<'PY'
import json, pathlib, sys
state = pathlib.Path(sys.argv[1])
record = json.loads((state/'install-state.json').read_bytes())
assert record['installed'] is False
if sys.argv[3] == 'busy':
    assert record['purgeDatabaseSha256'] is None
else:
    assert record['purgeDatabaseSha256']
receipt, = [json.loads(line.split(' ',1)[1]) for line in pathlib.Path('failed').read_text().splitlines() if line.startswith('uninstall-execution ')]
assert not receipt['succeeded'] and not receipt['notExecuted'] and receipt['recoveryMaterialPreserved'] is False
failure, = receipt['failed']
assert failure['stage'] == 'CleanPlatformData' and failure['errorCode'] == 'uninstall.user_data_failed'
print(sys.argv[2], receipt['planId'])
PY
            }
            check_purge_failure 'PASS LinuxUser fsync EIO after real database directory removal, snapshot and identity intact, purge failure receipt'
            install_candidate
            [[ $(installation_id) == "$before" && $(identity_digest) == "$keys" && ! -e $state/.purge-sqlite ]]
            database_probe recovered
            echo 'PASS LinuxUser original installation and keys, three database markers and quick_check verified after reinstall'
            "$engine" stop
            cat > "$work/probes/python3" <<'SH'
#!/bin/bash
if [[ $1 == -I && $2 == - && $3 == purge ]]; then
    exec /usr/bin/python3 -I -c '
import os, sys
publish = os.link
def inject(src, dst, **kwargs):
    publish(src, dst, **kwargs)
    if dst == ".purge-sqlite":
        if os.environ.get("RK_TEST_SWAP_RECORD") == "1":
            record = sys.argv[3] + "/install-state.json"
            with open(record, "rb") as source, open(record + ".new", "xb") as output:
                output.write(source.read())
            os.chmod(record + ".new", 0o600)
            os.replace(record + ".new", record)
            open(os.environ["HOME"] + "/record-swapped", "xb").close()
        else:
            with open(sys.argv[3] + "/server/event-alerts.db-journal", "xb") as stream:
                stream.write(b"late journal")
os.link = inject
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<purge>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
SH
            status=0
            PATH="$work/probes:$PATH" "$engine" uninstall --delete-data --confirm-delete-data > failed 2> reason || status=$?
            [[ $status == 66 && ! -e $data/server && ! -e $data/bin && -d $state/server ]]
            grep -Fq 'Data removal stopped' reason
            late="$state/server/event-alerts.db-journal"
            printf 'late journal' | cmp - "$late"
            check_purge_failure 'PASS LinuxUser late event journal stopped purge before database directory removal'
            files=("$state/install-state.json" "$state/.purge-sqlite" "$late" "$db" "$state/server/"{event-alerts,security-audit}.db)
            retained=$(sha256sum "${files[@]}")
            status=0
            "$engine" install --bundle "$bundle" --port "$port" --guardian-enabled false > refused 2>&1 || status=$?
            [[ $status == 64 && ! -e $data/server && ! -e $data/bin && $(sha256sum "${files[@]}") == "$retained" ]]
            grep -Fq 'database files changed after interrupted purge' refused
            rm -- "$late"
            install_candidate
            [[ $(installation_id) == "$before" && $(identity_digest) == "$keys" && ! -e $state/.purge-sqlite ]]
            database_probe recovered
            echo 'PASS LinuxUser conflict refused with both copies intact, original keys and three markers recovered after resolution'
            "$engine" stop
            status=0
            RK_TEST_SWAP_RECORD=1 PATH="$work/probes:$PATH" "$engine" uninstall --delete-data --confirm-delete-data > failed 2> reason || status=$?
            [[ $status == 66 && -f $HOME/record-swapped && -s $state/.purge-sqlite && ! -e $data/server && ! -e $data/bin ]]
            grep -Fq 'Data removal stopped' reason
            database_probe recovered
            check_purge_failure 'PASS LinuxUser same-content registration replacement stopped purge with all three original markers intact'
            install_candidate
            [[ $(installation_id) == "$before" && $(identity_digest) == "$keys" && ! -e $state/.purge-sqlite ]]
            database_probe recovered
            echo 'PASS LinuxUser registration revalidated on reinstall, original identity and all three databases recovered'
            cp -- "$sqlite_probe" "$HOME/writer.py"
            cat > "$work/probes/python3" <<'SH'
#!/bin/bash
if [[ $1 == -I && $2 == - && $3 == purge ]]; then
    if [[ $RK_TEST_WRITER == active ]]; then
        exec /usr/bin/python3 -I "$HOME/writer.py" active "$5/server" "$HOME/active" "$@"
    fi
    exec /usr/bin/python3 -I -c '
import os, shutil, subprocess, sys
original = shutil.rmtree
def intercept(path):
    home = os.environ["HOME"]
    if path == sys.argv[3] + "/server":
        subprocess.run([sys.executable, "-I", home + "/writer.py", path, home + "/late"], timeout=10)
        raise OSError()
    original(path)
intercept.avoids_symlink_attacks = original.avoids_symlink_attacks
shutil.rmtree = intercept
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<purge>", "exec"), {})
' "${@:3}"
elif [[ $1 == -I && $2 == - && $3 == reinstall ]]; then
    exec /usr/bin/python3 -I -c '
import os, subprocess, sys
unlink = os.unlink
def intercept(path, **kwargs):
    home, state = os.environ["HOME"], sys.argv[3]
    if path == state + "/.purge-sqlite":
        subprocess.run([sys.executable, "-I", home + "/writer.py", state + "/server",
                        home + "/restore-blocked"], check=True, timeout=10)
    unlink(path, **kwargs)
os.unlink = intercept
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<restore>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
SH
            for phase in active late; do
                "$engine" stop
                status=0
                RK_TEST_WRITER="$phase" PATH="$work/probes:$PATH" "$engine" uninstall --delete-data --confirm-delete-data > failed 2> reason || status=$?
                [[ $status == 66 && -f $HOME/$phase && ! -e $data/server && ! -e $data/bin ]]
                if [[ $phase == active ]]; then
                    [[ ! -e $state/.purge-sqlite ]]
                    check_purge_failure 'PASS LinuxUser busy event transaction stopped purge before snapshot' busy
                    install_candidate
                else
                    [[ -s $state/.purge-sqlite ]]
                    check_purge_failure 'PASS LinuxUser SQLITE_BUSY on all three databases at rmtree'
                    mv -- "$db" "$HOME/main.before"
                    python3 -I - "$state" "$engine" "$bundle" "$port" <<'PY'
from contextlib import closing
from pathlib import Path
import hashlib, sqlite3, subprocess, sys
state = Path(sys.argv[1])
root = state / "server"
def retained():
    return [hashlib.sha256(path.read_bytes()).digest() for path in (
        state / ".purge-sqlite", state / "install-state.json", root / "event-alerts.db", root / "security-audit.db")]
original = retained()
with closing(sqlite3.connect((root/"event-alerts.db").as_uri() + "?mode=ro", uri=True)) as db:
    db.execute("BEGIN")
    assert db.execute("SELECT * FROM accepted_writer").fetchall() == [(17,)]
    result = subprocess.run([sys.argv[2], "install", "--bundle", sys.argv[3], "--port", sys.argv[4],
                             "--guardian-enabled", "false"], capture_output=True, text=True, timeout=50)
    assert result.returncode == 64 and "database files changed after interrupted purge" in result.stdout + result.stderr
    assert not (root/"relaxkonos.db").exists()
assert retained() == original
PY
                    [[ ! -e $data/server && ! -e $data/bin ]]
                    echo 'PASS LinuxUser event reader blocked restore before main publication, registration and originals intact'
                    PATH="$work/probes:$PATH" install_candidate
                    [[ -f $HOME/restore-blocked ]]
                    echo 'PASS LinuxUser SQLITE_BUSY on restored main and both existing databases at snapshot discard'
                fi
                [[ $(installation_id) == "$before" && $(identity_digest) == "$keys" && ! -e $state/.purge-sqlite ]]
                database_probe recovered
                python3 -I - "$state/server/event-alerts.db" <<'PY'
import sqlite3, sys
with sqlite3.connect("file:" + sys.argv[1] + "?mode=ro", uri=True) as db:
    assert db.execute("SELECT * FROM accepted_writer").fetchall() == [(17,)]
PY
                echo "PASS LinuxUser $phase writer reinstall retained commit, original keys and three database markers"
            done
            "$engine" uninstall --delete-data --confirm-delete-data > purged
            [[ ! -e $state && ! -e $data/server && ! -e $XDG_CONFIG_HOME/relaxkonos && $(cat "$work/business.txt") == keep ]]
            echo 'PASS LinuxUser subsequent confirmed purge completed with independent file intact'
            exit 0
        fi
        audit="$state/server/security-audit.db"
        events="$state/server/event-alerts.db"
        # Exit with a committed event in WAL and uncommitted audit pages on disk.
        python3 -I - "$audit" "$events" <<'PY'
import os, sqlite3, sys
audit, events = [sqlite3.connect(path) for path in sys.argv[1:]]
assert events.execute("PRAGMA journal_mode=WAL").fetchone() == ("wal",)
events.execute("CREATE TABLE acceptance_wal(v INTEGER)")
assert events.execute("PRAGMA wal_checkpoint(TRUNCATE)").fetchone()[0] == 0
events.execute("INSERT INTO acceptance_wal VALUES (17)")
events.commit()
assert audit.execute("PRAGMA journal_mode=DELETE").fetchone() == ("delete",)
audit.execute("PRAGMA cache_size=5")
audit.execute("CREATE TABLE acceptance_rollback(v INTEGER, payload BLOB)")
audit.executemany("INSERT INTO acceptance_rollback VALUES (7,zeroblob(3000))", [()] * 180)
audit.commit()
audit.execute("BEGIN IMMEDIATE")
audit.execute("UPDATE acceptance_rollback SET v=99")
os._exit(0)
PY
        python3 -I - "$audit" "$events" <<'PY'
import pathlib, sqlite3, sys
audit, events = [sqlite3.connect(pathlib.Path(p).as_uri()+"?immutable=1", uri=True) for p in sys.argv[1:]]
assert events.execute("SELECT count(*) FROM acceptance_wal").fetchone() == (0,)
assert audit.execute("SELECT count(*) FROM acceptance_rollback WHERE v=99").fetchone()[0] > 0
PY
        [[ -s $events-wal && -s $audit-journal ]]
        log_hash=$(sha256sum "$events-wal" "$audit-journal")
        echo "PASS LinuxUser committed event only in WAL and uncommitted audit pages on disk before purge"
    else
        locked="$XDG_CACHE_HOME/relaxkonos/.locked"
        mkdir -m 700 "$locked"
        printf pending > "$locked/item"
    fi
    db_hash=$(sha256sum "$db")
    chmod 500 "$locked"
    status=0
    "$engine" uninstall --delete-data --confirm-delete-data > failed 2> reason || status=$?
    chmod 700 "$locked"
    [[ $status == 66 && ! -e $data/server && ! -e $data/bin ]]
    if [[ $4 == --partial-database ]]; then
        [[ ! -e $XDG_CACHE_HOME/relaxkonos ]]
        database_probe stopped
        [[ $(sha256sum "$events-wal" "$audit-journal") == "$log_hash" ]]
    else
        [[ $(cat "$locked/item") == pending ]]
    fi
    [[ $(installation_id) == "$before" && $(identity_digest) == "$keys" && $(sha256sum "$db") == "$db_hash" ]]
    grep -Fxq 'Data removal stopped. Inspect remaining data and identity before reinstalling.' reason
    plan=$(python3 -I - "$state" <<'PY'
import json, pathlib, sqlite3, sys
state = pathlib.Path(sys.argv[1])
receipt, = [json.loads(line.split(" ",1)[1]) for line in pathlib.Path("failed").read_text().splitlines() if line.startswith("uninstall-execution ")]
assert not receipt["succeeded"] and not receipt["notExecuted"] and receipt["recoveryMaterialPreserved"] is False
assert receipt["completed"][-1]["targetId"] == "platform.binaries"
failure, = receipt["failed"]
assert failure["stage"] == "CleanPlatformData" and failure["errorCode"] == "uninstall.user_data_failed"
record = json.loads((state/"install-state.json").read_text())
assert record["installed"] is False and record["installationId"] == json.loads((state/"install-manifest.json").read_text())["installationId"]
with sqlite3.connect((state/"server/relaxkonos.db").as_uri()+"?mode=ro", uri=True) as db:
    assert db.execute("PRAGMA quick_check").fetchone() == ("ok",)
print(receipt["planId"])
PY
    )
    if [[ $4 == --partial-database ]]; then
        echo "PASS LinuxUser server directory unlink denied after cache removal, recovery unconfirmed, database hash, marker, identity and keys intact $plan"
        identity_dir="$XDG_CONFIG_HOME/relaxkonos/secrets"
        record_hash=$(sha256sum "$state/install-state.json" "$state/install-manifest.json")
        verify_refusal() {
            local result=0
            "$engine" install --bundle "$bundle" --port "$port" --guardian-enabled false > refused 2>&1 || result=$?
            [[ $result == 64 && ! -e $data/server && ! -e $data/bin ]]
            grep -Fq "${1:-missing or changed retained installation identity}" refused
            [[ $(sha256sum "$state/install-state.json" "$state/install-manifest.json") == "$record_hash" ]]
        }
        for field in jwt.secret observability.instance-id observability-audit-hmac.key; do
            mv "$identity_dir/$field" "$identity_dir/$field.original"
            verify_refusal
            [[ ! -e $identity_dir/$field ]]
            (umask 077; cat "$identity_dir/$field.original" > "$identity_dir/$field"; printf '\n' >> "$identity_dir/$field")
            verify_refusal
            mv -f "$identity_dir/$field.original" "$identity_dir/$field"
        done
        [[ $(identity_digest) == "$keys" && $(sha256sum "$db") == "$db_hash" ]]
        echo "PASS LinuxUser missing and substituted JWT, instance and audit files refused, both records and database unchanged"
        mismatch='database files changed after interrupted purge'
        recovery="$state/.purge-sqlite"
        [[ -f $recovery && ! -L $recovery && -O $recovery && $(stat -c '%a:%h' "$recovery") == 600:1 ]]
        mv "$db" "$work/db.original"
        mv "$recovery" "$work/held"
        verify_refusal "$mismatch"
        [[ ! -e $db ]]
        (umask 077; head -c -1 "$work/held" > "$recovery")
        verify_refusal "$mismatch"
        [[ ! -e $db ]]
        mv -f "$work/held" "$recovery"
        recovery_hash=$(sha256sum "$recovery")
        head -c 4096 "$work/db.original" > "$db"
        verify_refusal "$mismatch"
        [[ $(stat -c %s "$db") == 4096 ]]
        mv -f "$work/db.original" "$db"
        for suffix in -wal -journal; do
            if [[ -e $db$suffix ]]; then mv "$db$suffix" "$db$suffix.original"; fi
            printf unexpected > "$db$suffix"
            verify_refusal "$mismatch"
            [[ $(cat "$db$suffix") == unexpected ]]
            rm -- "$db$suffix"
            if [[ -e $db$suffix.original ]]; then mv "$db$suffix.original" "$db$suffix"; fi
        done
        [[ $(sha256sum "$db") == "$db_hash" && $(sha256sum "$recovery") == "$recovery_hash" ]]
        echo "PASS LinuxUser missing database with absent or truncated recovery refused, existing changes to database and journals never overwritten"
        [[ $(sha256sum "$events-wal" "$audit-journal") == "$log_hash" ]]
        rm -- "$db" "$audit" "$events" "$audit-journal" "$events-wal"
        rm -f -- "$events-shm"
        printf conflict > "$events"
        verify_refusal "$mismatch"
        [[ ! -e $db && ! -e $audit && $(cat "$events") == conflict && $(sha256sum "$recovery") == "$recovery_hash" ]]
        rm -- "$events"
        echo "PASS LinuxUser event database conflict refused before restoring main and audit databases"
    else
        [[ ! -e $state/.purge-sqlite ]]
        echo "PASS LinuxUser real cache unlink denied after data approval, program gone, recovery unconfirmed, database hash, identity and keys intact $plan"
    fi
    install_candidate
    if [[ $4 == --partial-database ]]; then
        database_probe check
        [[ ! -e $recovery ]]
        for member in "$db" "$audit" "$events"; do
            [[ $(stat -c '%a:%h' "$member") == 600:1 ]]
        done
        echo "PASS LinuxUser missing WAL and hot journal recovered, event commit present and 180 audit rows rolled back"
        echo "PASS LinuxUser main, audit and event databases recovered, private snapshot removed, quick_check and distinct markers verified after reinstall"
        "$engine" uninstall --retain-data > retained
        install_candidate
        [[ $(installation_id) == "$before" && $(identity_digest) == "$keys" ]]
        database_probe check
        echo "PASS LinuxUser regular retention and reinstall retained the same database and identity files"
    fi
    [[ $(installation_id) == "$before" && $(identity_digest) == "$keys" ]]
    "$engine" uninstall --delete-data --confirm-delete-data > complete
    python3 -I - "$plan" <<'PY'
import json, pathlib, sys
receipt, = [json.loads(line.split(" ",1)[1]) for line in pathlib.Path("complete").read_text().splitlines() if line.startswith("uninstall-execution ")]
assert receipt["succeeded"] and receipt["recoveryMaterialPreserved"] is False and receipt["planId"] != sys.argv[1]
assert receipt["completed"][-1]["stage"] == "CleanPlatformData"
print("PASS LinuxUser same-identity reinstall and fresh confirmed purge", receipt["planId"])
PY
    [[ ! -e $state && ! -e $data/server && ! -e $XDG_CONFIG_HOME/relaxkonos && ! -e $XDG_CACHE_HOME/relaxkonos ]]
    exit 0
fi
if [[ ${4:-} == --program-retry ]]; then
    [[ $# == 4 ]]
    mkdir -m 700 "$work/hook"
    # Inject a site after the stopped snapshot, just before first approval.
    cat > "$work/hook/python3" <<'HOOK'
#!/bin/bash
set -eu
/usr/bin/python3 "$@"
if [[ $# == 13 && $1 == -I && $2 == - && $3 == "$XDG_DATA_HOME/relaxkonos" &&
      $7 == delete && -n ${10} && ${12} == installed ]]; then
    printf x >> "$HOME/reviews"
    if [[ $(cat "$HOME/reviews") == xxx ]]; then
        site="$XDG_STATE_HOME/relaxkonos/webserver/nginx"
        mkdir -m 700 -- "$(dirname "$site")" "$site"
        printf fixture > "$site/site.conf"
    fi
fi
HOOK
    chmod 700 "$work/hook/python3"
    purge=(uninstall --delete-data --confirm-delete-data)
    if PATH="$work/hook:$PATH" "$engine" "${purge[@]}" > first; then exit 1; else test "$?" = 66; fi
    record="$state/run/uninstall-retry.json"
    [[ -d $data/server/current && -f $record && $(stat -c %a "$record") == 600 ]]
    [[ $guardian == false || -d $data/guardian/program ]]
    plan=$(python3 -I - "$record" "$guardian" <<'PY'
import json, pathlib, sys
line, = [v.split(" ",1)[1] for v in pathlib.Path("first").read_text().splitlines() if v.startswith("uninstall-execution ")]
assert pathlib.Path(sys.argv[1]).read_text() == line
receipt = json.loads(line)
failed, = receipt["failed"]
assert failed["targetId"] == ("executor.guardian" if sys.argv[2]=="true" else "platform.binaries")
assert failed["errorCode"] == "uninstall.user_purge_drift" and len(receipt["completed"]) == 3
print(receipt["planId"])
PY
    )
    cp "$record" prior
    purge+=(--resume-plan "$plan")
    if "$engine" "${purge[@]}" 2>refusal; then exit 1; else test "$?" = 66; fi
    grep -Fxq 'purge-blocked retained=webserver.nginx. Data was preserved.' refusal
    cmp "$record" prior
    [[ $(cat "$state/webserver/nginx/site.conf") == fixture ]]
    rm -- "$state/webserver/nginx/site.conf"
    rmdir "$state/webserver/nginx" "$state/webserver"
    "$engine" "${purge[@]}" > final
    [[ ! -e $state && ! -e $data/server && ! -e $data/guardian ]]
    python3 -I - "$guardian" <<'PY'
import json, pathlib, sys
prior = json.loads(pathlib.Path("prior").read_text())
receipt, = [json.loads(v.split(" ",1)[1]) for v in pathlib.Path("final").read_text().splitlines() if v.startswith("uninstall-execution ")]
assert receipt["planId"] == prior["planId"] and receipt["planRevision"] == prior["planRevision"]
assert receipt["succeeded"] and not receipt["failed"] and not receipt["notExecuted"]
count = len(receipt["completed"])
assert count == (6 if sys.argv[1]=="true" else 5)
print("PASS LinuxUser Guardian="+sys.argv[1], prior["failed"][0]["targetId"], "refused before removal, site blocked retry, same plan completed", count, receipt["planId"])
PY
    exit 0
fi
if [[ ${4:-} == --tailscale-disable ]]; then
    [[ $# == 4 && $guardian == false ]]
    ulimit -c 0
    "$engine" stop
    python3 -I -B - "$engine" "$state" "$port" <<'PY'
import hashlib, http.client, os, sqlite3, subprocess, sys, time, uuid
from pathlib import Path
engine, state, port = sys.argv[1], Path(sys.argv[2]), int(sys.argv[3])
def start(enabled):
    env = dict(os.environ, Modules__Tailscale__Enabled=str(enabled).lower())
    subprocess.run([engine, 'start'], env=env, capture_output=True, check=True, timeout=20)
    for _ in range(80):
        try:
            client = http.client.HTTPConnection('127.0.0.1', port, timeout=2)
            client.request('GET', '/healthz')
            if client.getresponse().status == 200:
                break
        except OSError:
            pass
        finally:
            client.close()
        time.sleep(.25)
    else:
        raise AssertionError('Core did not become healthy')
    op = str(uuid.uuid4())
    reads = ['status', 'control', 'login/operations/' + op + '/challenge']
    writes = []
    for base in ('operations', 'login/operations'):
        operation = base + '/' + op
        reads.extend((operation, operation + '/recovery'))
        writes.extend((base, operation + '/execute', operation + '/recovery/close'))
    expected = 401 if enabled else 404
    for method, paths in [('GET', reads), ('POST', writes)]:
        for path in paths:
            client = http.client.HTTPConnection('127.0.0.1', port, timeout=2)
            try:
                client.request(method, '/api/v1.0/tailscale/' + path)
                status = client.getresponse().status
                assert status == expected, (method, path, status, expected)
            finally:
                client.close()
    print('PASS LinuxUser Tailscale seven GET and six POST routes, HTTP', expected)
    subprocess.run([engine, 'stop'], check=True, capture_output=True, timeout=45)

def refused(reason):
    attempt = subprocess.run([engine, 'start', '--foreground'], timeout=25, capture_output=True,
                             env=dict(os.environ, Modules__Tailscale__Enabled='false'))
    output = attempt.stdout + attempt.stderr
    assert attempt.returncode != 0 and b'relaxkonos.tailscale is disabled' in output and reason in output, attempt.returncode
    assert not (state/'run/server.pid').exists()

start(False)
for folder, table, kind in (('tailscale-operations', 'operations', 'control'),
                            ('tailscale-login', 'login_operations', 'login')):
    directory = state/'server'/folder
    directory.mkdir(mode=0o700)
    path = directory/'operations.db'
    reason = f'Tailscale {kind} receipts require verification.'.encode()
    refused(reason)
    assert not path.exists()
    db = sqlite3.connect(path)
    try:
        db.execute(f'CREATE TABLE {table}(id TEXT PRIMARY KEY, document BLOB NOT NULL, '
                   'pending INTEGER NOT NULL CHECK(pending IN (0,1)))')
        db.execute(f'INSERT INTO {table} VALUES (?,randomblob(120),1)', (str(uuid.uuid4()),))
        db.commit()
        before = hashlib.sha256(path.read_bytes()).digest()
        refused(reason)
        start(True)
        assert hashlib.sha256(path.read_bytes()).digest() == before
        assert db.execute(f'UPDATE {table} SET pending=0 WHERE pending=1').rowcount == 1
        db.commit()
    finally:
        db.close()
    start(False)
    print('PASS LinuxUser', kind, 'missing and pending ledger refused disabled startup, enabled HTTP 401 with unchanged ledger, settled disabled HTTP 404')
PY
    "$engine" uninstall --delete-data --confirm-delete-data
    [[ ! -e "$state" && ! -e "$data/server" ]]
    echo "PASS LinuxUser Tailscale disabled startup checks and final purge"
    exit 0
fi
if [[ ${4:-} == --bookmark-uninstall ]]; then
    [[ $# == 4 && $guardian == false ]]
    pid=$(cat "$state/run/server.pid")
    mkdir "$state/webserver" "$state/webserver/nginx"
    printf 'fixture' > "$state/webserver/nginx/site.conf"
    if "$engine" uninstall --delete-data --confirm-delete-data 2>"$work/refusal"; then exit 1; else test "$?" = 66; fi
    grep -Fx 'purge-blocked retained=webserver.nginx. Data was preserved.' "$work/refusal"
    [[ $(cat "$state/run/server.pid") == "$pid" && $(cat "$state/webserver/nginx/site.conf") == fixture ]]
    kill -0 "$pid"
    rm -- "$state/webserver/nginx/site.conf"
    rmdir "$state/webserver/nginx" "$state/webserver"
    echo "PASS LinuxUser unmarked Nginx file blocked purge before Core stopped"
    python3 -I -B "$auth_check" "$state" "$data" "$work" bookmark-logout
    "$engine" start
    curl -fsS --unix-socket "$state/run/server.sock" --retry 30 --retry-delay 1 --retry-connrefused --retry-all-errors \
        --max-time 3 http://localhost/healthz >/dev/null 2>&1
    python3 -I -B "$auth_check" "$state" "$data" "$work" bookmark-retain
    [[ -e "$state" && ! -e "$data/server" ]]
    install_candidate
    python3 -I -B "$auth_check" "$state" "$data" "$work" bookmark-purge
    [[ ! -e "$state" && ! -e "$work/config/relaxkonos" && ! -e "$work/cache/relaxkonos" && ! -e "$data/server" ]]
    echo "PASS LinuxUser bookmark uninstall and cleanup"
    exit 0
fi
if [[ ${4:-} == --proxy-profile ]]; then
    [[ $# == 4 && $guardian == false ]]
    python3 -I -B "$auth_check" "$state" "$data" "$work" profile
    "$engine" uninstall --delete-data --confirm-delete-data
    [[ ! -e "$state" && ! -e "$work/config/relaxkonos" && ! -e "$work/cache/relaxkonos" && ! -e "$data/server" ]]
    echo "PASS LinuxUser profile fixture purged"
    exit 0
fi
if [[ ${4:-} == --task-purge ]]; then
    python3 -I "$(dirname "$auth_check")/linux_task_purge.py" "$fixtures" "$engine" "$data" "$state"
    "$engine" uninstall --delete-data --confirm-delete-data
    [[ ! -e "$state" && ! -e "$data/server" ]]
    echo "PASS LinuxUser cancelled run allowed final purge"
    exit 0
fi
if [[ $receive == true || ${4:-} == --send-bookmarks ]]; then
    phase=transfer
    [[ $4 != --send-bookmarks ]] || phase=send
    [[ $4 != --receive-subscription ]] || phase=subscription
    python3 -I -B "$auth_check" "$state" "$data" "$work" "$phase"
    "$engine" uninstall --delete-data --confirm-delete-data
    [[ ! -e "$state" && ! -e "$work/config/relaxkonos" && ! -e "$work/cache/relaxkonos" && ! -e "$data/server" ]]
    if [[ $phase != send ]]; then echo "PASS transfer target purged"
    else echo "PASS transfer source purged"; fi
    exit 0
fi
first=$(installation_id)
first_identity=$(identity_digest)
python3 -I - "$engine" "$data" "$state" <<'PY'
import itertools, json, os, pathlib, subprocess, sys
engine, data, state = map(pathlib.Path, sys.argv[1:])
pid = (state/"run/server.pid").read_bytes()
def denied(*options, env=None, code=64):
    result = subprocess.run([engine,"uninstall",*options], env=env, capture_output=True, timeout=20)
    assert result.returncode == code, (result.returncode, options)
    assert (state/"run/server.pid").read_bytes() == pid
    os.kill(int(pid), 0)
for left, right in itertools.combinations(("DATA","CACHE","STATE","CONFIG"), 2):
    target = str(data.parent.parent / "alias")
    env = dict(os.environ)
    env["RELAXKONOS_USER_"+left+"_ROOT"] = target
    env["RELAXKONOS_USER_"+right+"_ROOT"] = target + "/../alias"
    denied("--retain-data", env=env)
    assert not pathlib.Path(target).exists()
denied("--retain-data", "--delete-data", "--confirm-delete-data")
denied("--delete-data", "--confirm-delete-data", "--retain-data")
denied("--confirm-delete-data")
denied("--keep-guardian", "--keep-guardian")
manifest = state/"install-manifest.json"
record = state/"install-state.json"
saved = [(path, path.read_bytes()) for path in (record, manifest)]
try:
    # Both metadata files agree, but the running version has not changed.
    for path, original in saved:
        path.write_text(json.dumps(dict(json.loads(original),version="different")))
    denied("--retain-data", code=66)
    denied("--delete-data", "--confirm-delete-data", code=66)
finally:
    for path, original in saved:
        path.write_bytes(original)
print("PASS equal canonical roots, conflicting options and mismatched active version refused before stop")
PY
[[ "$first" =~ ^rki-[a-f0-9]{32}$ ]]
if [[ ${4:-} == --desktop-files ]]; then
    previous=$(mktemp /dev/shm/rk-session.XXXXXXXX)
    exec 8<>"$previous"
    unlink "$previous"
    python3 -I -B "$auth_check" "$state" "$data" "$work" desktop-first
    "$engine" uninstall --delete-data --confirm-delete-data 8>&-
    (install_candidate) 8>&-
    [[ $(installation_id) != "$first" && $(identity_digest) != "$first_identity" ]]
    python3 -I -B "$auth_check" "$state" "$data" "$work" desktop-fresh
    "$engine" uninstall --delete-data --confirm-delete-data
    echo "PASS desktop sessions across purge"
    exit 0
fi
if [[ ${4:-} == --authenticated ]]; then
    # Carry the old session only in an unlinked, private tmpfs file. The
    # bearer never enters command arguments, the environment or test output.
    previous=$(mktemp /dev/shm/rk-session.XXXXXXXX)
    exec 8<>"$previous"
    unlink "$previous"
    python3 -I -B "$auth_check" "$state" "$data" "$work" "$guardian"
fi
# Do not let any restarted service inherit the session descriptor.
{
if [[ $guardian == true ]]; then
    cat > "$work/check-agent.py" <<'PY'
import fcntl, hashlib, json, os, pathlib, pwd, signal, socket, struct, subprocess, sys, time, uuid
state,engine,work,data = map(pathlib.Path,sys.argv[1:5])
independent = data/"guardian"
purge = sys.argv[6] == "purge"
def pid(name):
    directory = independent if name == "guardian" else state
    return int((directory/"run"/(name+".pid")).read_text())
def executable(process):
    return pathlib.Path(f"/proc/{process}/exe")
agent,server = pid("guardian"),pid("server")
assert executable(agent).samefile(independent/"program/RelaxKonOS.Guardian.Agent")
assert pathlib.Path(f"/proc/{agent}/cwd").samefile(independent)
assert not any(v.startswith((b"Jwt__",b"Observability__",b"BusinessRecovery__",b"Storage__"))
               for v in pathlib.Path(f"/proc/{agent}/environ").read_bytes().split(b"\0"))
assert executable(server).samefile(data/"server/current/server/RelaxKonOS.Server")
with (independent/"state/.owner.lock").open("r") as file:
    try:
        fcntl.flock(file,fcntl.LOCK_EX|fcntl.LOCK_NB)
        raise AssertionError("Guardian state is not exclusively owned")
    except BlockingIOError:
        pass
uid = os.getuid()
pipe = f"/tmp/CoreFxPipe_relaxkonos-guardian-{uid}-"+hashlib.sha256(str(state).encode()).hexdigest()[:24]
def request(command, expected=None, **fields):
    with socket.socket(socket.AF_UNIX) as channel:
        channel.settimeout(10)
        # Only retry connection setup, never replay a command after sending any bytes.
        for attempt in range(50):
            try:
                channel.connect(pipe)
                break
            except (FileNotFoundError, ConnectionRefusedError):
                if attempt == 49: raise
                time.sleep(.02)
        assert struct.unpack("3i",channel.getsockopt(socket.SOL_SOCKET,socket.SO_PEERCRED,12))[:2] == (agent,uid)
        message = dict(sharedSecret=(independent/"ipc.secret").read_text().strip(),
                       command=command,correlation=dict(correlationId=str(uuid.uuid4())),**fields)
        channel.sendall(json.dumps(message).encode()+b"\n")
        result = json.loads(channel.makefile("rb").readline(1048576))
        if expected is None:
            assert result["success"], (command,result.get("problemCode"))
        else:
            assert not result["success"] and result.get("problemCode") == expected
        return result
def blocked(*flags):
    assert subprocess.run([engine,"uninstall","--retain-data",*flags]).returncode == 66
    assert pid("guardian") == agent and pid("server") == server
    subprocess.run([engine,"status"],check=True)
def wait_for(predicate):
    for _ in range(300):
        if predicate(): return
        time.sleep(.1)
    raise AssertionError("Guardian continuity timeout")
from concurrent.futures import ThreadPoolExecutor
with socket.socket(socket.AF_UNIX) as abandoned:
    abandoned.settimeout(5)
    abandoned.connect(pipe)
with ThreadPoolExecutor(max_workers=4) as clients:
    checks = list(clients.map(lambda _: request("status"), range(64)))
assert len(checks) == 64 and all(check["status"]["isRunning"] for check in checks)
assert pid("guardian") == agent
print("PASS Guardian retained its listener after peer disconnect and 64 overlapping reads")
heartbeat = work/("heartbeat-purge" if purge else "heartbeat")
runner = work/"heartbeat.py"
runner.write_text('import os,time\nassert not any(k.startswith(("RELAXKONOS_GUARDIAN_","Jwt__","GuardianAgent__","Observability__","BusinessRecovery__")) for k in os.environ)\nfor i in range(900):\n with open(' + repr(heartbeat.name) + ',"a") as f: print(os.getpid(),file=f)\n time.sleep(.2)\n')
launch = dict(executablePath="/usr/bin/python3",workingDirectory=str(work),runAs=pwd.getpwuid(uid).pw_name,runAsIdentity=str(uid))
request("upsert",definition=dict(id="dependent",name="Dependent",arguments=[str(data/"server/current")],**launch))
blocked("--keep-guardian")
request("delete",workloadId="dependent")
request("upsert",definition=dict(id="clock",name="Clock",arguments=[str(runner)],enabledOnBoot=True,**launch))
request("start",workloadId="clock")
wait_for(lambda: heartbeat.exists() and heartbeat.stat().st_size)
blocked()
snapshot = independent/"state/workloads.json"
saved = snapshot.read_bytes()
try:
    snapshot.write_bytes(b"[]")
    blocked()
    blocked("--keep-guardian")
    changed = json.loads(saved)
    next(d for d in changed if d["id"] == "clock")["name"] = "changed"
    snapshot.write_text(json.dumps(changed))
    blocked("--keep-guardian")
finally:
    snapshot.write_bytes(saved)
import base64, hmac, sqlite3
claim = str(uuid.uuid4())
boot = uuid.UUID(pathlib.Path("/proc/sys/kernel/random/boot_id").read_text().strip()).hex
with sqlite3.connect(independent/"state/script-claims.db") as db:
    # Model a current-boot claim that has not yet been published to the worker.
    queue, executor = db.execute("SELECT id,executor FROM queue WHERE singleton=1").fetchone()
    signature = bytes(32)
    payload = dict(Domain="guardian.script.boot.v1", queue=queue, id=claim,
                   signature=base64.b64encode(signature).decode(), executor=executor, boot=boot)
    proof = hmac.digest((independent/"ipc.secret").read_bytes().strip(),
                        json.dumps(payload, separators=(",", ":")).encode(), "sha256")
    assert db.execute("INSERT INTO claims(id,signature,executor,state,boot,boot_proof) VALUES(?,?,?,'claimed',?,?)",
                      (claim, signature, executor, boot, proof)).rowcount == 1
try:
    blocked("--keep-guardian")
finally:
    with db:
        assert db.execute("DELETE FROM claims WHERE id=? AND state='claimed'", (claim,)).rowcount == 1
    db.close()
print("PASS Guardian blocked hidden and changed live workload and unpublished script claim before stopping services")
def detach():
    key = (independent/"ipc.secret").read_bytes()
    initial = json.loads((state/"install-state.json").read_text())["installationId"]
    flags = ["--delete-data","--confirm-delete-data"] if purge else ["--retain-data"]
    launcher = work/"launcher/relaxkonos-deploy.sh"
    if launcher.is_file():
        operation = str(uuid.uuid4())
        selection = dict(schemaVersion=1, operationId=operation, kind="uninstall", options=dict(
            source="officialStable", network="loopback", mode="linuxUser", confirmed=True, guardianEnabled=True,
            retention="delete" if purge else "retain", expectedInstallationId=initial))
        path = launcher.with_name("request.json")
        path.write_text(json.dumps(selection))
        path.chmod(0o600)
        def query():
            return json.loads(subprocess.check_output(["bash",launcher,"--query",operation]))
        action = subprocess.run(["bash",launcher,"--run"],stdout=subprocess.PIPE)
        receipt = query()
        assert action.returncode == 0 and receipt["state"] == "succeeded", receipt.get("problemCode")
        assert receipt["result"]["dataRetained"] != purge and receipt["operationId"] == operation
    else:
        subprocess.run([engine,"uninstall","--keep-guardian",*flags],check=True)
    assert not (data/"server").exists() and not (data/"bin").exists() and not executable(server).exists()
    assert state.exists() != purge and (work/"config/relaxkonos").exists() != purge
    assert executable(agent).samefile(independent/"program/RelaxKonOS.Guardian.Agent")
    assert request("status")["status"]["isRunning"]
    before = len(heartbeat.read_text().splitlines())
    wait_for(lambda: len(heartbeat.read_text().splitlines()) >= before+5)
    alternate = work/"alternate"
    if alternate.is_dir():
        def snapshot():
            # A lifecycle invocation may recreate run/launcher.lock even after purge.
            roots = (state/"install-state.json", independent/"owner", independent/"ipc.secret")
            paths = [*roots, *(independent/"program").rglob("*"), *(work/"config/relaxkonos").rglob("*")]
            return {path: hashlib.sha256(path.read_bytes()).digest() for path in paths if path.is_file()}
        retained = snapshot()
        refusal = subprocess.run([engine,"install","--bundle",alternate,"--port",sys.argv[5],
                                  "--guardian-enabled","true"],capture_output=True)
        assert refusal.returncode == 64 and b"retained Guardian differs from this release" in refusal.stderr
        assert not (data/"server").exists() and not (state/"run/server.pid").exists()
        assert snapshot() == retained and pid("guardian") == agent
        assert request("status")["status"]["isRunning"]
        after = heartbeat.stat().st_size
        wait_for(lambda: heartbeat.stat().st_size > after)
        assert len(set(heartbeat.read_text().splitlines())) == 1
        print("PASS mismatched Guardian refused before activation, same child running, purge =",purge)
    subprocess.run([engine,"install","--bundle",work/"bundle","--port",sys.argv[5],"--guardian-enabled","true"],check=True)
    assert pid("guardian") == agent and pid("server") != server
    assert (independent/"ipc.secret").read_bytes() == key and len(set(heartbeat.read_text().splitlines())) == 1
    assert (json.loads((state/"install-state.json").read_text())["installationId"] != initial) == purge
    if launcher.is_file():
        new_server = pid("server")
        subprocess.run(["bash",launcher,"--run"],stdout=subprocess.PIPE,check=True)
        assert query() == receipt and pid("server") == new_server and pid("guardian") == agent
        print("PASS remote launcher retention receipt and replay without a second uninstall")
    print("PASS independent Agent and same child across uninstall and reinstall, purge =",purge)
def check_detached_recovery():
    global agent, server
    import sqlite3
    key = "offline-recovery"
    ledger = independent/"state/workload-runs.db"
    binary = independent/"program/RelaxKonOS.Guardian.Agent"
    source = work/"offline.py"
    source.write_text('''import os, pathlib, subprocess, sys, time
def wait_for(name):
    for _ in range(600):
        if pathlib.Path(name).exists(): return
        time.sleep(.1)
if len(sys.argv) > 1:
    pathlib.Path("leaf").write_text(str(os.getpid()))
    wait_for("release-leaf")
else:
    with open("starts","a") as log: print(os.getpid(), file=log)
    if pathlib.Path("release-parent").exists():
        wait_for("finish")
    else:
        subprocess.Popen([sys.executable, __file__, "leaf"])
        wait_for("release-parent")
''')
    def query(sql):
        with sqlite3.connect(ledger.as_uri()+"?mode=ro", uri=True) as db:
            return db.execute(sql).fetchall()

    def snapshot():
        return query("SELECT task,generation,run,pid,boot FROM supervisor,runs WHERE state='running' "
                     "AND observed=executor AND workload='offline-recovery'")

    def offline(*args, code=0):
        result = subprocess.run([binary,*args],capture_output=True,timeout=10,
            env={"RELAXKONOS_GUARDIAN_MODE":"system","RELAXKONOS_GUARDIAN_DATA_DIR":str(work/"unused"),
                 "RELAXKONOS_GUARDIAN_SHARED_SECRET":"unused"})
        assert not (work/"unused").exists()
        assert (independent/"ipc.secret").read_bytes().strip() not in result.stdout+result.stderr
        assert result.returncode == code, (args[0], result.returncode, result.stderr[-120:])
        if not code: return json.loads(result.stdout)
        assert not result.stdout

    request("upsert",definition=dict(id=key,name="Detached",arguments=[str(source)],enabledOnBoot=True,**launch))
    request("start",workloadId=key)
    wait_for(lambda: snapshot() and (work/"leaf").exists() and (work/"leaf").stat().st_size)
    original, = snapshot()
    task, generation, run, parent, boot = original
    leaf = int((work/"leaf").read_text())
    holder = os.getsid(parent)
    assert holder == os.getpgid(parent) == os.getpgid(leaf) == os.getsid(leaf)
    assert holder != agent and executable(holder).samefile(binary)
    assert pathlib.Path(f"/proc/{holder}/stat").read_text().rsplit(')',1)[1].split()[1] == str(agent)
    assert pathlib.Path(f"/proc/{parent}/stat").read_text().rsplit(')',1)[1].split()[1] == str(holder)
    assert pathlib.Path(f"/proc/{holder}/cmdline").read_bytes().split(b"\0")[1:] == [b"--workload-host", b""]
    assert (work/"starts").read_text().splitlines() == [str(parent)]
    inspect = "--inspect-interrupted-workloads"
    retire = "--retire-interrupted-workload"
    confirm = "--verified-exit-and-effects"
    offline(retire, run, confirm, code=66)
    server = pid("server")
    subprocess.run([engine,"uninstall","--keep-guardian","--delete-data","--confirm-delete-data"],check=True)
    assert not state.exists() and not (data/"server").exists() and not executable(server).exists()
    assert pid("guardian") == agent and executable(agent).samefile(binary) and snapshot() == [original]
    assert os.getpgid(leaf) == holder and os.getpgid(parent) == holder
    print("PASS detached independent user Agent and process group after platform purge", task, generation, run, flush=True)
    os.kill(agent, signal.SIGKILL)
    wait_for(lambda: not pathlib.Path(f"/proc/{agent}").exists())
    offline(retire,run,confirm,code=66)
    assert executable(holder).samefile(binary) and os.getsid(parent) == holder
    os.kill(holder, signal.SIGKILL)
    wait_for(lambda: not pathlib.Path(f"/proc/{holder}").exists())
    offline(retire,run,confirm,code=66)
    (work/"release-parent").touch()
    wait_for(lambda: not pathlib.Path(f"/proc/{parent}").exists())
    offline(retire,run,confirm,code=66)
    assert os.getpgid(leaf) == holder
    (work/"release-leaf").touch()
    wait_for(lambda: not pathlib.Path(f"/proc/{leaf}").exists())
    print("PASS controller, holder, live user process and surviving process group blocked retirement", holder, parent, leaf, flush=True)
    review = offline(inspect)
    assert review == [dict(workload=key,run=run,launcherPid=parent,enabledOnBoot=True)]
    offline(retire,run,code=64)
    offline(retire,uuid.uuid4().hex,confirm,code=66)
    seal = independent/"state"/(".run-"+run)
    assert seal.stat().st_size == 36
    with seal.open("r+b") as stream:
        fcntl.flock(stream,fcntl.LOCK_EX|fcntl.LOCK_NB)
        offline(retire,run,confirm,code=66)
    for path, changed in [(seal, bytes(36)), (independent/"owner", b"0"*64+b"\n"),
                          (independent/"run/guardian.pid", f"{os.getpid()}\n".encode())]:
        saved = path.read_bytes()
        try:
            path.write_bytes(changed)
            offline(retire,run,confirm,code=66)
        finally: path.write_bytes(saved)
    secret = independent/"ipc.secret"
    try:
        secret.chmod(0o640)
        offline(retire,run,confirm,code=66)
    finally: secret.chmod(0o600)
    assert offline(inspect) == review and snapshot() == [original]
    assert offline(retire,run,confirm) == review and offline(inspect) == []
    offline(retire,run,confirm,code=66)
    assert query("SELECT run,workload,boot,supervisor_task,generation,length(proof) FROM retirements") == [
        (run,key,boot,task,generation,32)]
    assert not state.exists() and (work/"starts").read_text().splitlines() == [str(parent)]
    print("PASS detached LinuxUser retirement without Core, changed owner, secret mode, live PID, group proof and replay refused", flush=True)
    subprocess.run([engine,"install","--bundle",work/"bundle","--port",sys.argv[5],"--guardian-enabled","true"],check=True)
    agent, server = pid("guardian"), pid("server")
    assert executable(agent).samefile(binary) and executable(server).samefile(data/"server/current/server/RelaxKonOS.Server")
    wait_for(lambda: snapshot() and len((work/"starts").read_text().splitlines()) >= 2)
    recovered, = snapshot()
    assert recovered[:2] == (task,generation+1) and recovered[2] != run and recovered[4] == boot
    request("start",workloadId=key)
    time.sleep(.5)
    assert snapshot() == [recovered] and (work/"starts").read_text().splitlines() == [str(parent),str(recovered[3])]
    request("delete",workloadId=key)
    wait_for(lambda: not pathlib.Path(f"/proc/{recovered[3]}").exists())
    assert not snapshot()
    print("PASS LinuxUser single configured recovery after reinstall",task,generation,recovered[1],recovered[2],flush=True)

if purge:
    detach()
    request("delete",workloadId="clock")
    check_detached_recovery()
    sys.exit(0)
script_id = str(uuid.uuid4())
script = dict(id=script_id,ownerIdentity=str(uid),environment={},timeoutSeconds=45,
              arguments=["-c",'import time; time.sleep(5); open("script-done","a").write("done")'],**launch)
request("script-submit",ownerIdentity=str(uid),script=script)
assert executable(server).samefile(data/"server/current/server/RelaxKonOS.Server")
os.kill(server,signal.SIGTERM)
wait_for(lambda: not executable(server).exists())
def batch():
    return request("events-read-v1",eventCursor=dict(source=str(uuid.UUID(int=0)),sequence=0))["events"]
assert not batch()["items"]
failed = str(uuid.uuid4())
request("upsert",definition=dict(id=failed,name="Outage",arguments=["-c","raise SystemExit(7)"],
                                 maxRestartAttempts=0,**launch))
request("start",workloadId=failed)
wait_for(lambda: len(batch()["items"]) == 1)
first_event = batch()
assert first_event["items"][0]["workload"] == failed and first_event["items"][0]["recovered"] is False
assert batch() == first_event
request("delete",workloadId=failed)
request("upsert",definition=dict(id=failed,name="Outage",arguments=["-c","import time; time.sleep(60)"],
                                healthCheck=dict(type="process",intervalSeconds=1),**launch))
request("start",workloadId=failed)
wait_for(lambda: len(batch()["items"]) == 2)
recovered = batch()
assert recovered["source"] == first_event["source"] and recovered["items"][1]["workload"] == failed
assert recovered["items"][1]["recovered"] is True and recovered["items"][1]["sequence"] == 2
request("delete",workloadId=failed)
print("PASS Guardian closed workload failure and recovery recorded while Core was offline")
before = len(heartbeat.read_text().splitlines())
wait_for(lambda: len(heartbeat.read_text().splitlines()) >= before+6 and (work/"script-done").exists())
def succeeded():
    return request("script-get",ownerIdentity=str(uid),workloadId=script_id)["scriptTask"]["state"]=="succeeded"
wait_for(succeeded)
assert not (state/"run/server.sock").exists() or not executable(server).exists()
subprocess.run([engine,"start"],check=True)
wait_for(lambda: subprocess.run([engine,"status"],stdout=subprocess.DEVNULL).returncode==0)
assert pid("guardian") == agent and pid("server") != server
wait_for(lambda: batch()["acknowledgedThrough"] == 2)
assert not batch()["items"] and batch()["source"] == first_event["source"]
print("PASS Core consumed both Guardian events and acknowledged the committed sequence")
request("script-submit",ownerIdentity=str(uid),script=script)
assert succeeded() and (work/"script-done").read_text()=="done"
request("script-submit", expected="guardian.script_conflict", ownerIdentity=str(uid),
        script=dict(script, arguments=["-c","raise SystemExit(1)"]))
# Force real output eviction. The durable claim must still bar re-execution.
for _ in range(201):
    filler = dict(script, id=str(uuid.uuid4()), executablePath="/usr/bin/true", arguments=[])
    request("script-submit", ownerIdentity=str(uid), script=filler)
    wait_for(lambda: request("script-get", ownerIdentity=str(uid), workloadId=filler["id"])["scriptTask"]["state"]=="succeeded")
request("script-get", expected="guardian.script_not_found", ownerIdentity=str(uid), workloadId=script_id)
request("script-submit", expected="guardian.script_result_unavailable", ownerIdentity=str(uid), script=script)
request("script-submit", expected="guardian.script_conflict", ownerIdentity=str(uid),
        script=dict(script, environment={"RK_CHANGED":"different"}))
assert (work/"script-done").read_text()=="done"
import sqlite3
claims = independent/"state/script-claims.db"
with sqlite3.connect(claims.as_uri()+"?mode=ro", uri=True) as ledger:
    assert ledger.execute("select state,length(signature),length(closure) from claims where id=?", (script_id,)).fetchall()==[("settled",32,32)]
    assert ledger.execute("select count(*) from claims").fetchone()[0]>=202
assert b"script-done" not in claims.read_bytes()
keyfile = independent/"state/script-claims.key"
assert keyfile.stat().st_mode & 0o777 == 0o600 and keyfile.stat().st_size == 32
checker = independent/"program/RelaxKonOS.Guardian.Agent"
def check_claims(expected):
    check = subprocess.run([checker,"--check-uninstall","keep",independent/"state"],capture_output=True,timeout=15)
    assert check.returncode == expected, check.returncode
    if expected == 0: assert check.stdout == b"guardian-uninstall-ok\n"
check_claims(0)
with sqlite3.connect(claims) as ledger:
    original, = ledger.execute("SELECT closure FROM claims WHERE id=?", (script_id,)).fetchone()
    ledger.execute("UPDATE claims SET closure=zeroblob(32) WHERE id=?", (script_id,))
try:
    check_claims(66)
finally:
    with ledger:
        ledger.execute("UPDATE claims SET closure=? WHERE id=?", (original,script_id))
    ledger.close()
keyfile.rename(work/"held-key")
try:
    check_claims(66)
    assert not keyfile.exists()
finally:
    (work/"held-key").rename(keyfile)
check_claims(0)
print("PASS LinuxUser installed Guardian rejected corrupted closure and missing key, restored evidence accepted",flush=True)
assert len(json.loads((independent/"state/scripts.json").read_bytes()))==200
print("PASS script identity survived 201 real completions and bounded result eviction without another execution",script_id,flush=True)
assert len(set(heartbeat.read_text().splitlines()))==1
server = pid("server")
detach()
request("delete",workloadId="clock")
print("PASS Guardian exclusive lock, two pre-stop blockers, heartbeat and one-shot completion across Server outage, same worker after restart")
# Replace both processes only after verifying continuous operation and removing the clock.
def observer():
    path = independent/"state/workload-events.db"
    with sqlite3.connect(path.as_uri()+"?mode=ro", uri=True) as db:
        return db.execute("SELECT instance,executor,previous,generation,acknowledged,delivered,latest "
                          "FROM source JOIN observer ON instance=observer.source").fetchone()
prior = observer()
assert prior[0] == uuid.UUID(first_event["source"]).hex and prior[4:] == (2,2,2)
def controller():
    path = independent/"state/workload-runs.db"
    with sqlite3.connect(path.as_uri()+"?mode=ro", uri=True) as db:
        return db.execute("SELECT task,executor,previous,generation,run,pid FROM supervisor,runs "
                          "WHERE workload='continuous' AND state='running' AND executor=observed").fetchone()
def entries():
    return request("logs", workloadId="continuous")["logs"]
request("upsert", definition=dict(id="continuous", name="Continuous", enabledOnBoot=True,
    arguments=["-u","-c",'import time,os; [(print("probe-output",os.getpid(),i,"token=private-marker"),time.sleep(.2)) for i in range(450)]'],**launch))
request("start", workloadId="continuous")
wait_for(lambda: len(entries()) >= 2)
before = controller()
child = before[5]
birth = pathlib.Path(f"/proc/{child}/stat").read_text().split()[21]
first_line = entries()[0]
assert "private-marker" not in first_line["message"] and "probe-output" in first_line["message"]
assert b"probe-output" not in (independent/"state/workload-runs.db").read_bytes()
old_agent = agent
assert pid("guardian") == agent and executable(agent).samefile(independent/"program/RelaxKonOS.Guardian.Agent")
assert pathlib.Path(f"/proc/{agent}/cwd").samefile(independent)
os.kill(agent,signal.SIGKILL)
wait_for(lambda: not pathlib.Path(f"/proc/{agent}").exists())
subprocess.run([engine,"stop"],check=True)
subprocess.run([engine,"start"],check=True)
wait_for(lambda: subprocess.run([engine,"status"],stdout=subprocess.DEVNULL).returncode==0)
agent = pid("guardian")
assert agent != old_agent and executable(agent).samefile(independent/"program/RelaxKonOS.Guardian.Agent")
request("start",workloadId="continuous")
after = controller()
assert after[0] == before[0] and after[1] != before[1] and after[2] == before[1]
assert after[3] == before[3]+1 and after[4:] == before[4:]
assert pathlib.Path(f"/proc/{child}/stat").read_text().split()[21] == birth
count = len(entries())
wait_for(lambda: len(entries()) > count)
assert entries()[0] == first_line
request("delete",workloadId="continuous")
wait_for(lambda: not pathlib.Path(f"/proc/{child}").exists())
print("PASS LinuxUser controller SIGKILL, continuous PID and logs, redacted encrypted output, delete",
      before[0],before[3],after[3],child,birth,flush=True)
assert not batch()["items"] and batch()["acknowledgedThrough"] == 2
current = observer()
assert current[0] == prior[0] and current[1] != prior[1] and current[2] == prior[1]
assert current[3] == prior[3]+1 and current[4:] == prior[4:]
request("script-submit", expected="guardian.script_result_unavailable", ownerIdentity=str(uid), script=script)
assert (work/"script-done").read_text()=="done"
print("PASS LinuxUser observer restart retained committed cursor and evicted claim",
      current[0],old_agent,agent,prior[3],current[3],current[4],flush=True)

# Simulate an incomplete restore in the disposable user home. Reuse the
# boot-bound intent only after the original workload and its host are gone.
journal = independent/"state/workload-runs.db"
starts = work/"pending-starts"
key = "pending-restore"
request("upsert", definition=dict(id=key, name="Pending restore", enabledOnBoot=True,
    arguments=["-c", 'import os,time\nwith open("pending-starts","a") as f: print(os.getpid(),file=f)\ntime.sleep(180)'],
    **launch))
request("start", workloadId=key)
wait_for(lambda: starts.exists() and starts.stat().st_size)
def ledger_rows(sql):
    with sqlite3.connect(journal.as_uri()+"?mode=ro", uri=True) as db:
        return db.execute(sql).fetchall()
supervisor = "SELECT task,executor,previous,generation FROM supervisor"
pending = "SELECT workload,run,intent,restarts,boot FROM runs WHERE state='pending' AND proof IS NULL"
running = "SELECT workload,run,intent,restarts,boot,pid FROM supervisor,runs WHERE state='running' AND executor=observed"
previous, = ledger_rows(supervisor)
active, = ledger_rows(running)
assert active[0] == key and len(active[2]) == 32 and starts.read_text() == f"{active[5]}\n"
host = os.getsid(active[5])
assert host != agent and executable(host).samefile(independent/"program/RelaxKonOS.Guardian.Agent")
request("stop", workloadId=key)
wait_for(lambda: all(not pathlib.Path(f"/proc/{p}").exists() for p in (active[5],host)))
original = starts.read_bytes()
for inject in (True, False):
    subprocess.run([engine,"stop"], check=True, timeout=45)
    assert not executable(agent).exists() and not (independent/"state"/(".run-"+active[1])).exists()
    with sqlite3.connect(journal.as_uri()+"?mode=rw", uri=True) as db:
        if inject:
            assert not db.execute("SELECT 1 FROM runs").fetchall()
            db.execute("INSERT INTO runs(workload,run,intent,restarts,boot,state) VALUES(?,?,?,?,?,'pending')", active[:5])
        else:
            assert db.execute(pending).fetchall() == [active[:5]]
            assert db.execute("DELETE FROM runs WHERE workload=? AND run=? AND state='pending' AND proof IS NULL",
                              active[:2]).rowcount == 1
    subprocess.run([engine,"start"], check=True, timeout=45)
    wait_for(lambda: subprocess.run([engine,"status"], stdout=subprocess.DEVNULL).returncode == 0)
    agent, server = pid("guardian"), pid("server")
    if inject:
        for command in ("list", "start", "stop", "restart", "delete"):
            request(command, expected="guardian.workload_ledger_unavailable", workloadId=key)
        blocked()
        blocked("--keep-guardian")
        assert starts.read_bytes() == original and ledger_rows(pending) == [active[:5]]
        assert ledger_rows(supervisor) == [previous] and not ledger_rows(running)
        print("PASS LinuxUser partial restore blocked five actions and both uninstall paths without transfer or launch",
              previous[3],active[1],flush=True)
wait_for(lambda: ledger_rows(running) and starts.read_bytes() != original)
new, = ledger_rows(supervisor)
resumed, = ledger_rows(running)
assert new[0] == previous[0] and new[1] != previous[1] and new[2:] == (previous[1],previous[3]+1)
assert resumed[0] == key and resumed[1] != active[1] and resumed[4] == active[4]
assert starts.read_bytes() == original + f"{resumed[5]}\n".encode() and not ledger_rows(pending)
request("delete", workloadId=key)
wait_for(lambda: not executable(resumed[5]).exists())
assert not ledger_rows(running) and starts.read_bytes() == original + f"{resumed[5]}\n".encode()
print("PASS LinuxUser offline fixture removed, one new executor generation and one new launch",new[3],resumed[1],flush=True)
PY
    python3 -I -B "$work/check-agent.py" "$state" "$engine" "$work" "$data" "$port" retain
if [[ ${4:-} == --authenticated ]]; then
    python3 -I -B "$auth_check" "$state" "$data" "$work" outage
fi
fi
printf 'keep\n' > "$state/server/retention-test"
if "$engine" uninstall --delete-data; then exit 1; fi
"$engine" status
echo "PASS unconfirmed data removal refused before shutdown"
mkdir -p "$state/server/proxy/state"
( set -C; printf 'fixture\n' > "$state/server/proxy/state/mihomo-runtime.json" )
if "$engine" uninstall --delete-data --confirm-delete-data; then exit 1; else test "$?" = 66; fi
[[ $(cat "$state/server/proxy/state/mihomo-runtime.json") == fixture ]]
rm -- "$state/server/proxy/state/mihomo-runtime.json"
"$engine" status
echo "PASS nested Mihomo ledger blocked before shutdown"
mkdir "$state/server/managed-mihomo"
if "$engine" uninstall --delete-data --confirm-delete-data; then exit 1; else test "$?" = 66; fi
rmdir "$state/server/managed-mihomo"
mkdir -p "$state/server/deployment"
touch "$state/server/deployment/pending-transaction.json"
if "$engine" uninstall --delete-data --confirm-delete-data; then exit 1; else test "$?" = 66; fi
rm "$state/server/deployment/pending-transaction.json"
"$engine" status
echo "PASS nested component and pending transaction blocked before shutdown"
startup="$state/server/module-management/package-startup.json"
[[ ! -e $startup && ! -L $startup ]]
( set -C; printf 'fixture\n' > "$startup" )
if "$engine" uninstall --delete-data --confirm-delete-data 2>"$work/refusal"; then exit 1; else test "$?" = 66; fi
grep -Fx 'purge-blocked unresolved=platform.modules. Data was preserved.' "$work/refusal"
"$engine" status
[[ $(cat "$startup") == fixture ]]
rm -- "$startup"
echo "PASS pending module startup blocked user purge before shutdown"
python3 -I - "$state" "$engine" <<'PY'
import os, sqlite3, subprocess, sys, uuid
from pathlib import Path
state = Path(sys.argv[1])
server = state/'run/server.pid'
pid = server.read_bytes()
receipt = uuid.uuid4().hex
db = sqlite3.connect((state/'server/relaxkonos.db').as_uri() + '?mode=rw', uri=True)
try:
    assert not db.execute('SELECT 1 FROM firewall_rule_responsibilities').fetchone()
    db.execute('INSERT INTO firewall_rule_responsibilities VALUES (?,?,2,zeroblob(32))', (receipt, receipt))
    db.commit()
    result = subprocess.run([sys.argv[2], 'uninstall', '--delete-data', '--confirm-delete-data'],
                            capture_output=True, text=True, timeout=90)
    assert result.returncode == 66
    assert 'purge-blocked retained=firewall.responsibilities. Data was preserved.' in result.stderr.splitlines()
    assert server.read_bytes() == pid
    os.kill(int(pid), 0)
    assert db.execute('DELETE FROM firewall_rule_responsibilities WHERE binding_hash=? AND receipt_id=? '
                      'AND generation=2 AND protected_record=zeroblob(32)', (receipt, receipt)).rowcount == 1
    db.commit()
finally:
    db.close()
print('PASS firewall responsibility alone blocked user purge before stop')
for folder, table, resource in (('tailscale-operations', 'operations', 'tailscale.operations'),
                                ('tailscale-login', 'login_operations', 'tailscale.login')):
    directory = state/'server'/folder
    directory.mkdir(mode=0o700)
    db = sqlite3.connect(directory/'operations.db')
    try:
        db.execute(f'CREATE TABLE {table}(id TEXT PRIMARY KEY, document BLOB NOT NULL, '
                   'pending INTEGER NOT NULL CHECK(pending IN (0,1)))')
        db.execute(f'INSERT INTO {table} VALUES (?,randomblob(120),1)', (str(uuid.uuid4()),))
        db.commit()
        result = subprocess.run([sys.argv[2], 'uninstall', '--delete-data', '--confirm-delete-data'],
                                capture_output=True, text=True, timeout=90)
        assert result.returncode == 66 and f'purge-blocked unresolved={resource}. Data was preserved.' in result.stderr.splitlines()
        assert server.read_bytes() == pid
        os.kill(int(pid), 0)
        assert db.execute(f'UPDATE {table} SET pending=0 WHERE pending=1').rowcount == 1
        db.commit()
    finally:
        db.close()
    print('PASS', resource, 'blocked user purge before stop, retained settled fixture for later purge')
PY
mkdir -p "$state/server/managed-certificates/acme"
if "$engine" uninstall --delete-data --confirm-delete-data; then exit 1; else test "$?" = 66; fi
"$engine" status
rmdir "$state/server/managed-certificates/acme"
echo "PASS retained ACME material blocked user purge before shutdown"
custom="$state/server/custom/history"
python3 -I - "$state/server/relaxkonos.db" <<'PY'
import sqlite3, sys
db = sqlite3.connect("file:" + sys.argv[1] + "?mode=ro", uri=True)
assert db.execute("SELECT relative_path FROM application_deployment_roots ORDER BY relative_path").fetchall() == [
    ('server/custom/backups',), ('server/custom/history',)]
db.close()
PY
mkdir -p "$custom"
( set -C; printf 'fixture\n' > "$custom/catalog.json" )
if "$engine" uninstall --delete-data --confirm-delete-data; then exit 1; else test "$?" = 66; fi
"$engine" status
[[ $(cat "$custom/catalog.json") == fixture ]]
rm -- "$custom/catalog.json"
rmdir "$custom"
echo "PASS user host registered custom deployment root and blocked purge without ambient configuration"
pid=$(cat "$state/run/server.pid")
for backup in "$state/server/custom/backups" "$state/server/backup-recovery"; do
    mkdir -p "$backup"
    ( set -C; printf 'fixture' > "$backup/manifests.json" )
    if "$engine" uninstall --delete-data --confirm-delete-data 2>"$work/refusal"; then exit 1; else test "$?" = 66; fi
    grep -Fx 'purge-blocked retained=application-deployments.state. Data was preserved.' "$work/refusal"
    "$engine" status
    [[ $(cat "$backup/manifests.json") == fixture && $(cat "$state/run/server.pid") == "$pid" ]]
    rm -- "$backup/manifests.json"
    rmdir "$backup"
done
rmdir "$state/server/custom"
echo "PASS default and previous backup roots independently blocked user purge before shutdown"
deployments="$state/server/application-deployments"
mkdir "$deployments"
( set -C; printf 'fixture\n' > "$deployments/catalog.json" )
if "$engine" uninstall --delete-data --confirm-delete-data; then exit 1; else test "$?" = 66; fi
"$engine" status
[[ $(cat "$deployments/catalog.json") == fixture ]]
rm -- "$deployments/catalog.json"
rmdir "$deployments"
echo "PASS retained deployment catalog blocked user purge before shutdown"
for directory in "$state/compose" "$state/docker-compose"; do
    mkdir "$directory"
    ( set -C; printf 'fixture\n' > "$directory/.draft" )
    if "$engine" uninstall --delete-data --confirm-delete-data; then exit 1; else test "$?" = 66; fi
    "$engine" status
    [[ $(cat "$directory/.draft") == fixture ]]
    rm -- "$directory/.draft"
    ln -s "$directory/missing" "$directory/stack-operations.json"
    if "$engine" uninstall --delete-data --confirm-delete-data; then exit 1; else test "$?" = 66; fi
    "$engine" status
    [[ -L "$directory/stack-operations.json" ]]
    rm -- "$directory/stack-operations.json"
    rmdir "$directory"
done
echo "PASS both Compose paths preserved hidden sources and dangling ledgers before shutdown"
python3 -IB - "$state/server/relaxkonos.db" "$engine" <<'PY'
import sqlite3, subprocess, sys, uuid
with sqlite3.connect(sys.argv[1]) as db:
    record = uuid.uuid4().hex
    db.execute("INSERT INTO tunnel_secrets(Id,ServerProfileId,Purpose,ProtectedValue,CreatedAt,UpdatedAt) "
               "VALUES(?,?,'token','fixture',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)", (record, record))
    db.commit()
    assert subprocess.run([sys.argv[2], "uninstall", "--delete-data", "--confirm-delete-data"], timeout=75).returncode == 66
    subprocess.run([sys.argv[2], "status"], check=True, timeout=30)
    assert db.execute("DELETE FROM tunnel_secrets WHERE Id=? AND ServerProfileId=? AND ProtectedValue='fixture'",
                      (record, record)).rowcount == 1
    db.commit()
    print("PASS orphan tunnel credential blocked purge before shutdown")
    def refused_proxy_purge():
        assert subprocess.run([sys.argv[2], "uninstall", "--delete-data", "--confirm-delete-data"], timeout=75).returncode == 66
        subprocess.run([sys.argv[2], "status"], check=True, timeout=30)

    import json
    from pathlib import Path
    data = Path(sys.argv[1]).parents[1]
    server_pid = data / "run/server.pid"
    original_pid = server_pid.read_bytes()
    created = not db.execute("SELECT 1 FROM sqlite_schema WHERE name='db_backup_claims'").fetchone()
    if created:
        db.execute("CREATE TABLE db_backup_claims(ScheduleId TEXT,InstanceId TEXT,DueAtUtc INTEGER,"
                   "OperationId TEXT,State TEXT,ManifestDigest TEXT)")
    executor_created = not db.execute("SELECT 1 FROM sqlite_schema WHERE name='db_backup_executors'").fetchone()
    if executor_created:
        db.execute("CREATE TABLE db_backup_executors(InstanceId TEXT,OperationId TEXT,ExecutorId TEXT,DueAtUtcTicks INTEGER)")
    for state, digest, tick in (("Completed", "A"*64 + "\0suffix", 621355968010000001),
                                ("Failed", "A"*64, 621355968010000001),
                                ("Completed", "A"*64, 621355968020000001),
                                ("Failed", None, None)):
        op = str(uuid.uuid4()).upper()
        instance = str(uuid.uuid4()).upper()
        db.execute("INSERT INTO db_backup_claims VALUES (?,?,?,?,?,?)",
                   (str(uuid.uuid4()).upper(), instance, 1, op, state, digest))
        db.execute("INSERT INTO db_backup_executors(InstanceId,OperationId,ExecutorId,DueAtUtcTicks) VALUES (?,?,'postgresql.core',?)",
                   (instance, op, tick))
        db.commit()
        result = subprocess.run([sys.argv[2], "uninstall", "--delete-data", "--confirm-delete-data"],
                                capture_output=True, timeout=75)
        assert result.returncode == 66 and b"purge-blocked unresolved=platform.database. Data was preserved." in result.stderr
        assert server_pid.read_bytes() == original_pid
        subprocess.run([sys.argv[2], "status"], check=True, timeout=30)
        assert db.execute("SELECT State, ManifestDigest FROM db_backup_claims WHERE OperationId=?", (op,)).fetchall() == [(state, digest)]
        assert db.execute("SELECT DueAtUtcTicks FROM db_backup_executors WHERE OperationId=?", (op,)).fetchall() == [(tick,)]
        assert db.execute("DELETE FROM db_backup_executors WHERE OperationId=?", (op,)).rowcount == 1
        assert db.execute("DELETE FROM db_backup_claims WHERE OperationId=?", (op,)).rowcount == 1
        db.commit()
    if executor_created:
        assert not db.execute("SELECT 1 FROM db_backup_executors").fetchone()
        db.execute("DROP TABLE db_backup_executors")
        db.commit()
    if created:
        assert not db.execute("SELECT 1 FROM db_backup_claims").fetchone()
        db.execute("DROP TABLE db_backup_claims")
        db.commit()
    print("PASS LinuxUser PostgreSQL missing and mismatched executor time blocked purge, PID and ledgers unchanged", flush=True)
    print("PASS LinuxUser PostgreSQL embedded NUL and failed-with-digest claims blocked purge before shutdown", flush=True)
    db.execute("INSERT INTO proxy_profiles VALUES (?,?,'mihomo',0,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)", (record, record))
    db.commit()
    refused_proxy_purge()
    assert db.execute("DELETE FROM proxy_profiles WHERE profile_id=? AND name=? AND is_active=0 AND revision=1",
                      (record, record)).rowcount == 1
    db.commit()
    proxy_state = data/'proxy/state'
    assert not (data/'proxy').is_symlink() and not proxy_state.is_symlink()
    proxy_state.mkdir(parents=True, exist_ok=True)
    operation = dict(OperationId=str(uuid.uuid4()), Kind="proxy_server.runtime.action.start", State=1,
                     Stage="running", ProblemCode="", StartedAt=None, CompletedAt=None)
    running = json.dumps([dict(IdempotencyKey=record, Operation=operation)])
    for name, content in (("proxy-operations.json", running), ("proxy-tun-recovery.json.new", record),
                          ("mihomo-publication.protected", record)):
        probe = proxy_state/name
        with probe.open("x") as output:
            output.write(content)
        refused_proxy_purge()
        assert not probe.is_symlink() and probe.read_text() == content
        probe.unlink()
    print("PASS proxy profile, running operation, TUN staging and publication independently blocked purge before shutdown")
    for kind in ("compose", "container", "network", "network_creation", "volume", "image", "image_pull", "container_creation", "image_import", "image_build", "engine", "proxy"):
        operation = uuid.uuid4().hex
        table = f"docker_{kind}_operations"
        if kind == "compose":
            db.execute(f"INSERT INTO {table} VALUES (?,'test','engine',?,1,0,randomblob(32))", (operation, operation))
        else:
            db.execute(f"INSERT INTO {table} VALUES (?,'test','target',1,randomblob(32))", (operation,))
        db.commit()
        assert subprocess.run([sys.argv[2], "uninstall", "--delete-data", "--confirm-delete-data"]).returncode == 66
        subprocess.run([sys.argv[2], "status"], check=True)
        assert db.execute(f"DELETE FROM {table} WHERE operation_id=? AND pending=1", (operation,)).rowcount == 1
        db.commit()
    record = str(uuid.uuid4())
    db.execute("""INSERT INTO proxy_subscriptions(subscription_id,name,profile_id,protected_url,created_at,
                updated_at,pending_draft_previous_identity)
                VALUES(?,?,?,'fixture',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,'orphan')""", (record, record, record))
    db.commit()
    assert subprocess.run([sys.argv[2], "uninstall", "--delete-data", "--confirm-delete-data"]).returncode == 66
    subprocess.run([sys.argv[2], "status"], check=True)
    for column, value in (("pending_draft_executor", "mihomo.draft.offline"), ("pending_draft_slot", 3600)):
        assert db.execute(f"UPDATE proxy_subscriptions SET pending_draft_previous_identity=NULL,{column}=? "
                          "WHERE subscription_id=?", (value, record)).rowcount == 1
        db.commit()
        blocked = subprocess.run([sys.argv[2], "uninstall", "--delete-data", "--confirm-delete-data"],
                                 capture_output=True, timeout=75)
        assert blocked.returncode == 66 and blocked.stderr.startswith(b"purge-blocked ")
        assert set(blocked.stderr.removesuffix(b". Data was preserved.\n").split()[1:]) == {
            b"unresolved=platform.database", b"retained=proxy.subscriptions"}, blocked.stderr
        assert server_pid.read_bytes() == original_pid
        subprocess.run([sys.argv[2], "status"], check=True, timeout=30)
        assert db.execute(f"UPDATE proxy_subscriptions SET pending_draft_previous_identity='orphan',{column}=NULL "
                          f"WHERE subscription_id=? AND {column}=?", (record, value)).rowcount == 1
        db.commit()
    print("PASS LinuxUser orphan subscription writer and slot blocked purge before shutdown", flush=True)
    assert db.execute("UPDATE proxy_subscriptions SET pending_draft_previous_identity=NULL "
                      "WHERE subscription_id=? AND pending_draft_previous_identity='orphan'", (record,)).rowcount == 1
    db.commit()
    assert subprocess.run([sys.argv[2], "uninstall", "--delete-data", "--confirm-delete-data"]).returncode == 66
    subprocess.run([sys.argv[2], "status"], check=True)
    created = not db.execute("SELECT 1 FROM sqlite_schema WHERE name='p4_task_claims'").fetchone()
    if created:
        db.execute("CREATE TABLE p4_task_claims(TaskId TEXT,SlotUtc INTEGER,ExecutorId TEXT,OperationId TEXT,State TEXT)")
    operation = str(uuid.uuid4())
    db.execute("INSERT INTO p4_task_claims VALUES (?,3600,'mihomo.draft.core',?,'Completed')",
               (record.upper(), operation.upper()))
    for writer, slot, expected in (("mihomo.draft.offline", 3600, False), ("mihomo.draft.core", 7200, False),
                                   ("mihomo.draft.core", 3600, True)):
        assert db.execute("""UPDATE proxy_subscriptions SET last_draft_executor=?,last_draft_slot=?,
                           last_draft_refresh_operation_id=? WHERE subscription_id=?""",
                          (writer, slot, operation, record)).rowcount == 1
        db.commit()
        blocked = subprocess.run([sys.argv[2], "uninstall", "--delete-data", "--confirm-delete-data"],
                                 capture_output=True, timeout=75)
        reasons = {b"retained=proxy.subscriptions"}
        if not expected:
            reasons.add(b"unresolved=platform.database")
        assert blocked.returncode == 66 and blocked.stderr.startswith(b"purge-blocked ")
        assert set(blocked.stderr.removesuffix(b". Data was preserved.\n").split()[1:]) == reasons, blocked.stderr
        assert server_pid.read_bytes() == original_pid
        subprocess.run([sys.argv[2], "status"], check=True, timeout=30)
    assert db.execute("DELETE FROM p4_task_claims WHERE OperationId=?", (operation.upper(),)).rowcount == 1
    if created:
        db.execute("DROP TABLE p4_task_claims")
    db.execute("""UPDATE proxy_subscriptions SET last_draft_executor=NULL,last_draft_slot=NULL,
                  last_draft_refresh_operation_id=NULL WHERE subscription_id=?""", (record,))
    print("PASS LinuxUser subscription writer and slot conflicts distinguished from settled retention before shutdown", flush=True)
    db.execute("INSERT INTO proxy_profiles VALUES (?,?,'mihomo',0,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)", (record, record))
    db.commit()
    blocked = subprocess.run([sys.argv[2], "uninstall", "--delete-data", "--confirm-delete-data"], capture_output=True, timeout=75)
    assert blocked.returncode == 66 and blocked.stderr == (
        b"purge-blocked retained=proxy.profiles retained=proxy.subscriptions. Data was preserved.\n")
    subprocess.run([sys.argv[2], "status"], check=True)
    print("PASS LinuxUser reported both retained subscription and profile before stop")
    assert db.execute("DELETE FROM proxy_profiles WHERE profile_id=? AND name=? AND is_active=0 AND revision=1",
                      (record, record)).rowcount == 1
    assert db.execute("DELETE FROM proxy_subscriptions WHERE subscription_id=? AND pending_draft_previous_identity IS NULL "
                      "AND protected_url='fixture'", (record,)).rowcount == 1
    db.commit()
db.close()
print("PASS all twelve pending Docker operations and both orphan and settled subscription states blocked user purge before shutdown")
PY
verify_execution() {
    python3 -I - "$work/execution.out" "$guardian" "$1" <<'PY'
import json, pathlib, re, sys
output, guardian, retention = sys.argv[1:]
records = [json.loads(row.removeprefix("uninstall-execution ")) for row in pathlib.Path(output).read_text().splitlines()
           if row.startswith("uninstall-execution ")]
execution, = records
plan, revision = execution["planId"], execution["planRevision"]
assert re.fullmatch("uplan-[0-9a-f]{32}", plan) and re.fullmatch("[0-9a-f]{64}", revision)
assert execution["succeeded"] and not execution["failed"] and not execution["notExecuted"]
expected = [("FreezeConflictingWrites",plan),("ReverifyPlanRevision",revision),("VerifyRetainedIndependence",plan)]
if guardian == "true":
    expected.append(("RemovePrograms","executor.guardian"))
expected.append(("RemovePrograms","platform.binaries"))
if retention == "delete":
    expected.append(("CleanPlatformData","platform.data"))
assert [(row["stage"],row["targetId"],row["status"]) for row in execution["completed"]] == [
    (stage,target,"Completed") for stage,target in expected]
print("PASS user uninstall receipt", plan, retention, "guardian", guardian, len(expected))
PY
}
if [[ ${4:-} == --authenticated ]]; then
    python3 -I -B "$auth_check" "$state" "$data" "$work" bookmark-keep
    pid=$(cat "$state/run/server.pid")
    if "$engine" uninstall --delete-data --confirm-delete-data 2>"$work/refusal"; then exit 1; else test "$?" = 66; fi
    grep -Fx 'purge-blocked retained=browser.bookmarks. Data was preserved.' "$work/refusal"
    [[ $(cat "$state/run/server.pid") == "$pid" && $(installation_id) == "$first" ]]
    kill -0 "$pid"
    curl -fsS --max-time 5 "http://127.0.0.1:$port/healthz" >/dev/null
    echo "PASS bookmark blocked platform data removal before stopping Core"
fi
recovery="$state/server/tunnels/recovery"
mkdir -p -- "$recovery"
( set -C; cat "$work/business.txt" > "$recovery/retention-test" )
"$engine" uninstall --retain-data > "$work/execution.out"
verify_execution retain
[[ ! -e "$data/server" && ! -e "$data/bin" && $(installation_id) == "$first" ]]
cmp "$work/business.txt" "$state/server/retention-test"
install_candidate
[[ $(installation_id) == "$first" && $(identity_digest) == "$first_identity" ]]
cmp "$work/business.txt" "$state/server/retention-test"
echo "PASS retained identity and state after reinstall"
if [[ ${4:-} == --authenticated ]]; then
    python3 -I -B "$auth_check" "$state" "$data" "$work" bookmark-release
fi
cmp "$work/business.txt" "$recovery/retention-test"
pid=$(cat "$state/run/server.pid")
if "$engine" uninstall --delete-data --confirm-delete-data; then exit 1; else test "$?" = 66; fi
[[ $(cat "$state/run/server.pid") == "$pid" && $(installation_id) == "$first" ]]
kill -0 "$pid"
cmp "$work/business.txt" "$recovery/retention-test"
rm -- "$recovery/retention-test"
echo "PASS FRPC recovery file survived retain and reinstall and blocked user purge before shutdown"
if [[ $guardian == true && ${4:-} == --authenticated ]]; then
    python3 -I -B "$auth_check" "$state" "$data" "$work" alerts
    echo "PASS Guardian alert projection retained after reinstall"
fi
if [[ $guardian == true ]]; then
    python3 -I -B "$work/check-agent.py" "$state" "$engine" "$work" "$data" "$port" purge
fi
"$engine" uninstall --delete-data --confirm-delete-data > "$work/execution.out"
verify_execution delete
[[ ! -e "$state" && ! -e "$work/config/relaxkonos" && ! -e "$work/cache/relaxkonos" && ! -e "$data/server" ]]
[[ ! -e "$data/guardian" ]]
install_candidate
[[ $(installation_id) != "$first" && $(identity_digest) != "$first_identity" && ! -e "$state/server/retention-test" && $(cat "$work/business.txt") == keep ]]
echo "PASS fresh identity after explicit purge and independent data retained"
} 8>&-
if [[ ${4:-} == --authenticated ]]; then
    python3 -I -B "$auth_check" "$state" "$data" "$work" restore
    exec 8>&-
fi
if [[ $guardian == false && $# == 3 ]]; then
    # Hold only this fixture's Core until the real stop signal is pending.
    # Replace the manifest with identical bytes on a different inode before
    # the coordinator can reverify the host. Keep the original for cleanup.
    python3 -I - "$engine" "$state" "$data" <<'PY'
import json, os, pathlib, signal, subprocess, sys, time
engine, state, data = map(pathlib.Path, sys.argv[1:])
pid = int((state/"run/server.pid").read_text())
handle = os.pidfd_open(pid)
proc = pathlib.Path("/proc", str(pid))
binary = data/"server/current/server/RelaxKonOS.Server"
assert proc.owner() == binary.owner() and (proc/"exe").samefile(binary)
assert (proc/"stat").read_text().rsplit(") ",1)[1].split()[19] == (state/"run/server.starttime").read_text().strip()
manifest = state/"install-manifest.json"
saved = manifest.with_suffix(".original")
copy = manifest.with_suffix(".replacement")
with copy.open("xb") as target:
    target.write(manifest.read_bytes())
copy.chmod(0o600)
try:
    signal.pidfd_send_signal(handle,signal.SIGSTOP)
    try:
        command = subprocess.Popen([engine,"uninstall","--delete-data","--confirm-delete-data"],stdout=subprocess.PIPE)
        for _ in range(1500):
            if any(int(line.split()[1],16) & (1 << (signal.SIGTERM-1))
                   for line in (proc/"status").read_text().splitlines() if line.startswith(("SigPnd:", "ShdPnd:"))):
                break
            assert command.poll() is None, "uninstall ended before stopping Core"
            time.sleep(.01)
        else:
            raise AssertionError("missing stop signal")
        manifest.rename(saved)
        copy.rename(manifest)
    finally:
        signal.pidfd_send_signal(handle,signal.SIGCONT)
    out, _ = command.communicate(timeout=50)
    assert command.returncode == 66 and not (state/"run/server.pid").exists()
    receipt, = [json.loads(row.removeprefix(b"uninstall-execution ")) for row in out.splitlines() if row.startswith(b"uninstall-execution ")]
    assert not receipt["succeeded"] and [item["stage"] for item in receipt["completed"]] == ["FreezeConflictingWrites"]
    assert [item["stage"] for item in receipt["failed"]] == ["ReverifyPlanRevision"]
    assert [item["stage"] for item in receipt["notExecuted"]] == ["VerifyRetainedIndependence","RemovePrograms","CleanPlatformData"]
    assert binary.is_file() and (state/"server/relaxkonos.db").is_file() and manifest.read_bytes() == saved.read_bytes()
    print("PASS manifest replacement during stop prevented removal",receipt["planId"])
finally:
    os.close(handle)
    if saved.exists():
        saved.replace(manifest)
PY
    # After the real engine has removed its own CLI, change the stopped snapshot
    # before the final data request. Exercise transaction, identity and in-place changes separately.
    before=$(installation_id)
    before_keys=$(identity_digest)
    mkdir -m 700 "$work/commands"
    cat > "$work/commands/rm" <<'HOOK'
#!/bin/bash
set -eu
data="$XDG_DATA_HOME/relaxkonos"
state="$XDG_STATE_HOME/relaxkonos"
[[ $PWD == /var/tmp/rk-user-check.???????? && $data == "$PWD/data/relaxkonos" && $state == "$PWD/state/relaxkonos" ]]
if [[ $# == 4 && $1 == -rf && $2 == -- && $3 == "$data/server" && $4 == "$data/bin" ]]; then
    /usr/bin/rm -rf -- "$data/server" "$data/bin"
    if [[ $RK_TEST_CHANGE == directory ]]; then
        mv -- "$state/server/managed-certificates" "$PWD/original-certificates"
        mkdir -m 700 "$state/server/managed-certificates"
        exit 0
    fi
    if [[ $RK_TEST_CHANGE == content ]]; then
        python3 -I - "$state/server/module-management/state.json" <<'PY'
import hashlib,json,os,pathlib,stat,sys
path = pathlib.Path(sys.argv[1])
with os.fdopen(os.open(path, os.O_RDWR | os.O_NOFOLLOW), "r+b") as f:
    original = f.read()
    info = os.fstat(f.fileno())
    assert stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and isinstance(json.loads(original), dict)
    with open("ledger-before", "x") as record:
        print(info.st_dev, info.st_ino, hashlib.sha256(original).hexdigest(), file=record)
    f.write(b" ")
    f.flush()
    os.fsync(f.fileno())
PY
        exit 0
    fi
    if [[ $RK_TEST_CHANGE == sqlite ]]; then
        python3 -I - "$state/server/relaxkonos.db" <<'PY'
import hashlib, os, pathlib, sqlite3, sys
path = pathlib.Path(sys.argv[1])
def evidence():
    files = [pathlib.Path(str(path) + suffix) for suffix in ("", "-wal", "-shm", "-journal")]
    return {p: (p.stat().st_dev, p.stat().st_ino, p.stat().st_size) for p in files if p.exists()}
before = evidence()
original = hashlib.sha256(path.read_bytes()).digest()
db = sqlite3.connect("file:"+str(path)+"?mode=rw", uri=True)
try:
    # Preserve the cold read's sidecars on close. Change only application
    # metadata, without introducing an unsettled transaction or retained item.
    db.setconfig(sqlite3.SQLITE_DBCONFIG_NO_CKPT_ON_CLOSE, True)
    version, = db.execute("PRAGMA user_version").fetchone()
    db.execute(f"PRAGMA user_version={version ^ 1}")
    db.commit()
    assert db.execute("PRAGMA wal_checkpoint(TRUNCATE)").fetchone()[0] == 0
finally:
    db.close()
assert before == evidence() and hashlib.sha256(path.read_bytes()).digest() != original
with open("sqlite-version", "x") as record:
    print(version, file=record)
PY
        exit 0
    fi
    [[ $RK_TEST_CHANGE == operation ]]
    python3 -I - "$state/server/relaxkonos.db" <<'PY'
import sqlite3,sys,uuid
with sqlite3.connect("file:"+sys.argv[1]+"?mode=rw",uri=True) as db:
    operation = uuid.uuid4().hex
    db.execute("INSERT INTO docker_container_operations VALUES (?,'test','target',1,randomblob(32))",(operation,))
    db.commit()
    with open("pending-id","x") as output:
        print(operation,file=output)
PY
else
    exec /usr/bin/rm "$@"
fi
HOOK
    chmod 700 "$work/commands/rm"
    for change in operation directory content sqlite; do
        mkdir -p "$state/server/managed-certificates"
        if RK_TEST_CHANGE=$change PATH="$work/commands:$PATH" "$engine" uninstall --delete-data --confirm-delete-data > "$work/late.out"; then
            exit 1
        else
            test "$?" = 66
        fi
        [[ ! -e "$data/server" && ! -e "$data/bin" && $(installation_id) == "$before" && $(identity_digest) == "$before_keys" ]]
        python3 -I - "$state/server/relaxkonos.db" "$change" <<'PY'
import json,pathlib,sqlite3,sys
rows = pathlib.Path("late.out").read_text().splitlines()
receipt, = [json.loads(row.removeprefix("uninstall-execution ")) for row in rows if row.startswith("uninstall-execution ")]
assert not receipt["succeeded"] and not receipt["notExecuted"]
assert receipt["completed"][-1]["targetId"] == "platform.binaries"
failed, = receipt["failed"]
assert failed["stage"] == "CleanPlatformData" and failed["errorCode"] == "uninstall.user_purge_drift"
if sys.argv[2] == "directory":
    original = pathlib.Path("original-certificates")
    current = pathlib.Path(sys.argv[1]).parent / "managed-certificates"
    assert not original.samefile(current) and not any(current.iterdir())
    original.rmdir()
elif sys.argv[2] == "content":
    import hashlib,os
    path = pathlib.Path(sys.argv[1]).parent / "module-management/state.json"
    device, inode, digest = pathlib.Path("ledger-before").read_text().split()
    with os.fdopen(os.open(path, os.O_RDWR | os.O_NOFOLLOW), "r+b") as f:
        info = os.fstat(f.fileno())
        assert (info.st_dev, info.st_ino, info.st_nlink) == (int(device), int(inode), 1)
        data = f.read()
        assert data.endswith(b" ") and hashlib.sha256(data[:-1]).hexdigest() == digest
        assert isinstance(json.loads(data), dict)
        f.truncate(len(data)-1)
elif sys.argv[2] == "sqlite":
    version = int(pathlib.Path("sqlite-version").read_text())
    with sqlite3.connect("file:"+sys.argv[1]+"?mode=rw",uri=True) as db:
        assert db.execute("PRAGMA user_version").fetchone() == (version ^ 1,)
        assert db.execute("PRAGMA quick_check").fetchone() == ("ok",)
        db.execute(f"PRAGMA user_version={version}")
else:
    with sqlite3.connect("file:"+sys.argv[1]+"?mode=rw",uri=True) as db:
        operation = pathlib.Path("pending-id").read_text().strip()
        assert db.execute("DELETE FROM docker_container_operations WHERE operation_id=? AND pending=1",(operation,)).rowcount == 1
print("PASS change after program removal prevented data purge",sys.argv[2],receipt["planId"])
PY
        install_candidate
        [[ $(installation_id) == "$before" && $(identity_digest) == "$before_keys" ]]
        echo "PASS repaired installation after incomplete purge preserved identity"
    done
fi
"$engine" uninstall --delete-data --confirm-delete-data
