# --- lock and idempotency ----------------------------------------------------------------------
# One write operation per account at a time. The lock and records live outside ephemeral staging
# and survive uninstall, so another client and a reconnect observe the same state.
acquire_write_lock() {
  command -v flock >/dev/null || launcher_fail not_supported "flock is required for safe deployment operations"
  exec 8>"$lock_path"
  chmod 600 -- "$lock_path" 2>/dev/null || true
  flock -n 8 || launcher_fail write_lock_held "another deployment operation is already running on this host"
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
  cat -- "$receipt"
  exit 0
}
