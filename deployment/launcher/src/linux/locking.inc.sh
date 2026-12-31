# --- lock and idempotency ----------------------------------------------------------------------
# One write operation per account at a time. The lock and records live outside ephemeral staging
# and survive uninstall, so another client and a reconnect observe the same state.
acquire_write_lock() {
  command -v flock >/dev/null || launcher_fail not_supported "flock is required for safe deployment operations"
  exec 8>"$lock_path"
  chmod 600 -- "$lock_path" 2>/dev/null || true
  flock -n 8 || launcher_fail write_lock_held "another deployment operation is already running on this host"
}
# Only phases published after acquiring deploy.lock prove that an unlocked
# journal has lost its writer. The engine runs with fd 8 closed and may outlive it.
read_operation_receipt() {
  python3 -I - "$(record_path)" "$operation_id" "$lock_path" <<'PY'
import datetime, fcntl, json, os, stat, sys, tempfile

path, operation, lock = sys.argv[1:]
flags = os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK

def unique(pairs):
    fields = dict(pairs)
    if len(fields) != len(pairs):
        raise ValueError()
    return fields

def owned(info):
    return stat.S_ISREG(info.st_mode) and info.st_uid == os.geteuid() and info.st_nlink == 1

def read():
    # A concurrent atomic replacement may unlink the opened inode before fstat.
    for _ in range(3):
        with os.fdopen(os.open(path, flags), 'rb') as f:
            info = os.fstat(f.fileno())
            if info.st_nlink == 0:
                continue
            if not owned(info):
                raise ValueError()
            raw = f.read(1048577)
            break
    else:
        raise ValueError()
    if len(raw) > 1048576:
        raise ValueError()
    item = json.loads(raw.decode('utf-8'), object_pairs_hook=unique)
    if (not isinstance(item, dict) or item.get('operationId') != operation or
            type(item.get('schemaVersion')) is not int or item['schemaVersion'] != 1 or
            type(item.get('sequence')) is not int or not 0 <= item['sequence'] <= 2**63 - 1):
        raise ValueError()
    return raw, item, info

def unfinished(item):
    return (item.get('kind') == 'uninstall' and item.get('state') == 'running' and
            item.get('phase') in ('preflight', 'snapshotting', 'stopping', 'finalizing'))

def current():
    raw, item, _ = read()
    if not unfinished(item):
        return raw
    try:
        fd = os.open(lock, flags)
    except FileNotFoundError:
        return raw
    with os.fdopen(fd, 'rb') as lease:
        held = os.fstat(lease.fileno())
        if not owned(held):
            raise ValueError()
        try:
            fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            return raw
        # A final receipt may have won the race between the first read and lock.
        raw, item, info = read()
        if not unfinished(item):
            return raw
        if (item['sequence'] > 2**63 - 3 or not item.get('startedAtUtc') or item.get('completedAtUtc') is not None
                or item.get('result') is not None or item.get('problemCode') is not None):
            raise ValueError()
        now = datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
        # emit_event may have published one further event before saving its record.
        item.update(state='interrupted', phase='interrupted', sequence=item['sequence'] + 2,
                    timestampUtc=now, completedAtUtc=now, progress=None, result=None, cancellable=False,
                    problemCode='server-deployment.interrupted',
                    safeMessage='Uninstall launcher stopped. Check the engine and host state before taking further action.')
        data = (json.dumps(item, ensure_ascii=False, separators=(',', ':'), allow_nan=False) + '\n').encode()
        if len(data) > 1048576:
            raise ValueError()
        parent = os.path.dirname(path)
        temp_fd, name = tempfile.mkstemp(dir=parent, suffix='.new')
        try:
            with os.fdopen(temp_fd, 'wb') as output:
                output.write(data)
                output.flush()
                os.fsync(output.fileno())
            if not os.path.samestat(held, os.lstat(lock)) or not os.path.samestat(info, os.lstat(path)):
                raise ValueError()
            os.replace(name, path)
            directory = os.open(parent, os.O_RDONLY | os.O_DIRECTORY)
            try:
                os.fsync(directory)
            finally:
                os.close(directory)
        finally:
            if os.path.lexists(name):
                os.unlink(name)
        return data

try:
    sys.stdout.buffer.write(current())
except FileNotFoundError:
    sys.exit(66)
except (OSError, ValueError, RecursionError):
    sys.exit(65)
PY
}

# Publish a complete digest without replacing a concurrent writer's claim.
# Validation errors and replays never own the journal, even after a clear.
register_operation_request() {
  local digest_file current_digest existing_digest receipt outcome
  digest_file=$(digest_path)
  receipt=$(record_path)
  current_digest=$(request_digest)
  outcome=$(python3 -I - "$digest_file" "$current_digest" <<'PY'
import os, sys, tempfile
from pathlib import Path

path = Path(sys.argv[1])
if not os.path.lexists(path):
    for suffix in ('.json', '.jsonl', '.log'):
        if os.path.lexists(path.with_suffix(suffix)) and not os.path.lexists(path):
            sys.exit(1)
    fd, temp = tempfile.mkstemp(dir=path.parent, suffix='.new')
    try:
        with os.fdopen(fd, 'wb') as output:
            output.write(sys.argv[2].encode('ascii') + b'\n')
            output.flush()
            os.fsync(output.fileno())
        try:
            os.link(temp, path)
        except FileExistsError:
            pass
        else:
            directory = os.open(path.parent, os.O_DIRECTORY | os.O_RDONLY)
            try:
                os.fsync(directory)
            finally:
                os.close(directory)
            print('claimed')
    finally:
        os.unlink(temp)
PY
  ) || launcher_fail recovery_unknown "Cannot safely register this operation. Inspect the deployment journal."
  if [[ $outcome == claimed ]]; then
    owns_request=true
    return 0
  fi
  [[ -f $digest_file && ! -L $digest_file ]] || launcher_fail recovery_unknown "Invalid operation digest file."
  existing_digest=$(<"$digest_file")
  [[ $existing_digest =~ ^[0-9a-f]{64}$ ]] || launcher_fail recovery_unknown "Incomplete operation digest."
  [[ $existing_digest == "$current_digest" ]] || launcher_fail idempotency_conflict "operationId was already used for a different request"
  [[ -f $receipt && ! -L $receipt ]] || launcher_fail recovery_unknown "The earlier operation has no durable receipt. Inspect host state before retrying."
  read_operation_receipt
  exit 0
}
