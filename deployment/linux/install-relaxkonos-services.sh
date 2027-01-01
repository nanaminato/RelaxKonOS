#!/usr/bin/env bash
set -euo pipefail

# Called by the signed package installer, not by RelaxKonOS HTTP endpoints. It registers
# the selected units and generates authenticated local IPC configuration.
if [[ ${EUID} -ne 0 ]]; then
  echo "Run as root through the host's approved elevation flow." >&2
  exit 1
fi

# Validate a retained Agent before activating the version link, and again before starting services.
guardian_program() {
  python3 -I - "$@" <<'GUARDIAN_PROGRAM' || exit 66
import hashlib, json, os, re, shutil, stat, subprocess, sys, tempfile
from pathlib import Path
root, executable = map(Path, sys.argv[1:3])
source = executable.parent
dest = root/'program'
receipt = root/'program.sha256'
unit = 'relaxkonos-guardian.service'
def check(ok):
    if not ok:
        sys.exit("Cannot verify independent Guardian ownership, configuration or executable.")
def trusted(path, directory=False):
    info = path.lstat()
    check((stat.S_ISDIR if directory else stat.S_ISREG)(info.st_mode) and info.st_uid == 0 and
          not info.st_mode & 0o022 and (directory or info.st_nlink == 1))
def digest(folder):
    trusted(folder, True)
    items = []
    for base, dirs, files in os.walk(folder, onerror=lambda _: check(False)):
        for name in dirs:
            trusted(Path(base)/name, True)
        for name in files:
            file = Path(base)/name
            trusted(file)
            with file.open('rb') as stream:
                value = hashlib.sha256()
                for chunk in iter(lambda: stream.read(1048576), b''):
                    value.update(chunk)
                items.append([str(file.relative_to(folder)), value.hexdigest()])
    return hashlib.sha256(json.dumps(sorted(items), separators=(',', ':')).encode()).hexdigest()
trusted(root, True)
check(root.resolve() == root and source.resolve() == source and os.access(executable, os.X_OK))
check(root.stat().st_mode & 0o777 == 0o700)
with open('/proc/self/mountinfo') as mounts:
    for line in mounts:
        target = re.sub(r'\\([0-7]{3})', lambda m: chr(int(m[1], 8)), line.split()[4])
        check(target != str(root) and not target.startswith(str(root) + '/'))
desired = digest(source)
exists = os.path.lexists(dest)
if exists:
    trusted(receipt)
    current = digest(dest)
    check(receipt.read_text().strip() == current)
else:
    check(not os.path.lexists(receipt))
if sys.argv[3] == 'true':
    marker = Path('/etc/relaxkonos/guardian.detached')
    trusted(marker)
    handoff = json.loads(marker.read_bytes())
    check(exists and desired == current and handoff['digest'] == desired and handoff['program'] == sys.argv[4]
          and handoff['data'] == str(root.parent) and handoff['listen'] == sys.argv[5])
    registration = root/'registration.sha256'
    trusted(registration)
    check(registration.read_text().splitlines() == [handoff["env"], handoff["unit"]])
    for name, path in [('env','/etc/relaxkonos/guardian.env'), ('unit','/etc/systemd/system/'+unit)]:
        file = Path(path)
        trusted(file)
        check(hashlib.sha256(file.read_bytes()).hexdigest() == handoff[name])
    def prop(name):
        return subprocess.check_output(['systemctl','show',unit,'-p',name,'--value'],text=True).strip()
    pid = prop('MainPID')
    check(pid.isdigit() and int(pid)>1 and prop('ActiveState') == 'active' and not prop('DropInPaths')
          and prop('UnitFileState') == 'enabled' and prop('NeedDaemonReload') == 'no' and prop('FragmentPath') == '/etc/systemd/system/'+unit
          and os.path.samefile('/proc/'+pid+'/exe',dest/executable.name))
elif not exists or current != desired:
    check(subprocess.run(['systemctl','is-active','--quiet',unit]).returncode in (3,4))
    stage = Path(tempfile.mkdtemp(prefix='.program-',dir=root))
    shutil.copytree(source,stage,dirs_exist_ok=True,symlinks=True)
    check(digest(stage) == desired)
    previous = stage.with_suffix('.previous')
    check(not os.path.lexists(previous))
    if exists:
        dest.rename(previous)
    stage.rename(dest)
    with tempfile.NamedTemporaryFile(mode='w',dir=root,delete=False) as stream:
        stream.write(desired+'\n')
        stream.flush()
        os.fsync(stream.fileno())
    os.replace(stream.name, receipt)
    if exists:
        shutil.rmtree(previous)
GUARDIAN_PROGRAM
}
if [[ ${1:-} == --verify-retained-guardian ]]; then
  [[ $# == 5 ]] || exit 64
  guardian_program "$2/guardian" "$3" true "$4" "$5"
  exit 0
fi

usage() {
  echo "usage: install-relaxkonos-services.sh INSTALL_ROOT SERVER_EXECUTABLE GUARDIAN_EXECUTABLE PRIVILEGED_HELPER_EXECUTABLE SERVER_PORT SERVER_LISTEN_URL [SERVICE_USER] [--data-root PATH] [--certificate-mode none|custom|self-signed] [--certificate-path PFX_PATH] [--certificate-password-file PATH] [--self-signed-identities NAMES] [--file-access restricted|full|whitelist] [--file-roots PATH] [--administrator-file-access restricted|full|whitelist] [--administrator-file-roots PATH] [--root-file-access restricted|full|whitelist] [--root-file-roots PATH] [--docker-access] [--reset-watch-policy]" >&2
  exit 1
}

INSTALL_ROOT="${1:-}"
SERVER_EXECUTABLE="${2:?missing SERVER_EXECUTABLE}"
GUARDIAN_EXECUTABLE="${3:?missing GUARDIAN_EXECUTABLE}"
PRIVILEGED_HELPER_EXECUTABLE="${4:?missing PRIVILEGED_HELPER_EXECUTABLE}"
SERVER_PORT="${5:?missing SERVER_PORT}"
SERVER_LISTEN_URL="${6:?missing SERVER_LISTEN_URL}"
[[ -n "$INSTALL_ROOT" ]] || usage
shift 6

SERVICE_USER=relaxkonos-server
if [[ $# -gt 0 && "$1" != --* ]]; then
  SERVICE_USER="$1"
  shift
fi
FILE_ACCESS=restricted
FILE_ROOTS_FILE=
ADMINISTRATOR_FILE_ACCESS=restricted
ADMINISTRATOR_FILE_ROOTS_FILE=
ROOT_FILE_ACCESS=restricted
ROOT_FILE_ROOTS_FILE=
DATA_ROOT=/var/lib/relaxkonos
CERTIFICATE_MODE=none
CERTIFICATE_PATH=
CERTIFICATE_PASSWORD_FILE=
SELF_SIGNED_IDENTITIES=
DOCKER_ACCESS=false
RESET_WATCH_POLICY=false
GUARDIAN_ENABLED=true
AUTO_START=true
while [[ $# -gt 0 ]]; do
  case "$1" in
    --reset-watch-policy)
      RESET_WATCH_POLICY=true
      shift
      ;;
    --file-access)
      [[ $# -ge 2 ]] || usage
      FILE_ACCESS="$2"
      shift 2
      ;;
    --file-roots)
      [[ $# -ge 2 ]] || usage
      FILE_ROOTS_FILE="$2"
      shift 2
      ;;
    --administrator-file-access)
      [[ $# -ge 2 ]] || usage
      ADMINISTRATOR_FILE_ACCESS="$2"
      shift 2
      ;;
    --administrator-file-roots)
      [[ $# -ge 2 ]] || usage
      ADMINISTRATOR_FILE_ROOTS_FILE="$2"
      shift 2
      ;;
    --root-file-access)
      [[ $# -ge 2 ]] || usage
      ROOT_FILE_ACCESS="$2"
      shift 2
      ;;
    --root-file-roots)
      [[ $# -ge 2 ]] || usage
      ROOT_FILE_ROOTS_FILE="$2"
      shift 2
      ;;
    --data-root)
      [[ $# -ge 2 ]] || usage
      DATA_ROOT="$2"
      shift 2
      ;;
    --certificate-mode)
      [[ $# -ge 2 ]] || usage
      CERTIFICATE_MODE="$2"
      shift 2
      ;;
    --certificate-path)
      [[ $# -ge 2 ]] || usage
      CERTIFICATE_PATH="$2"
      shift 2
      ;;
    --certificate-password-file)
      [[ $# -ge 2 ]] || usage
      CERTIFICATE_PASSWORD_FILE="$2"
      shift 2
      ;;
    --self-signed-identities)
      [[ $# -ge 2 ]] || usage
      SELF_SIGNED_IDENTITIES="$2"
      shift 2
      ;;
    --auto-start) AUTO_START="${2:-}"; shift 2 ;;
    --guardian-enabled) GUARDIAN_ENABLED="${2:-}"; shift 2 ;;
    --docker-access)
      DOCKER_ACCESS=true
      shift
      ;;
    *)
      echo "Unknown option: $1" >&2
      usage
      ;;
  esac
done

case "$AUTO_START" in true|false) ;; *) echo "Invalid automatic startup selection." >&2; exit 64 ;; esac
case "$GUARDIAN_ENABLED" in true|false) ;; *) echo "Invalid Guardian selection." >&2; exit 64 ;; esac
for access in "$FILE_ACCESS" "$ADMINISTRATOR_FILE_ACCESS" "$ROOT_FILE_ACCESS"; do
  case "$access" in restricted|full|whitelist) ;; *) echo "Invalid file access value: $access" >&2; usage ;; esac
done
case "$CERTIFICATE_MODE" in
  none|custom|self-signed) ;;
  *) echo "Invalid --certificate-mode value: $CERTIFICATE_MODE" >&2; usage ;;
esac
case "$CERTIFICATE_MODE" in
  custom)
    [[ -f "$CERTIFICATE_PATH" && -f "$CERTIFICATE_PASSWORD_FILE" ]] || { echo "Custom certificates require existing --certificate-path and --certificate-password-file files." >&2; exit 1; }
    [[ -z "$SELF_SIGNED_IDENTITIES" ]] || { echo 'Self-signed identities are valid only with --certificate-mode self-signed.' >&2; usage; }
    ;;
  self-signed)
    [[ -z "$CERTIFICATE_PATH$CERTIFICATE_PASSWORD_FILE" ]] || { echo 'Certificate path and password options are valid only with --certificate-mode custom.' >&2; usage; }
    ;;
  none)
    [[ -z "$CERTIFICATE_PATH$CERTIFICATE_PASSWORD_FILE$SELF_SIGNED_IDENTITIES" ]] || { echo 'Certificate options require --certificate-mode custom or self-signed.' >&2; usage; }
    ;;
esac
validate_mode_roots() {
  local access="$1" roots="$2" label="$3"
  if [[ "$access" == whitelist ]]; then
    [[ -n "$roots" && -f "$roots" ]] || { echo "$label whitelist requires an existing roots file." >&2; exit 1; }
  elif [[ -n "$roots" ]]; then
    echo "$label roots file is valid only with whitelist access." >&2
    usage
  fi
}
validate_mode_roots "$FILE_ACCESS" "$FILE_ROOTS_FILE" manual
validate_mode_roots "$ADMINISTRATOR_FILE_ACCESS" "$ADMINISTRATOR_FILE_ROOTS_FILE" administrator
validate_mode_roots "$ROOT_FILE_ACCESS" "$ROOT_FILE_ROOTS_FILE" root

validate_file_roots() {
  local roots_file="$1" raw root count=0
  while IFS= read -r raw || [[ -n "$raw" ]]; do
    root="${raw#"${raw%%[![:space:]]*}"}"
    root="${root%"${root##*[![:space:]]}"}"
    [[ -z "$root" || "${root:0:1}" == "#" ]] && continue
    [[ "$root" == /* ]] || { echo "Whitelist path must be absolute: $root" >&2; exit 1; }
    ((count += 1))
  done < "$roots_file"
  (( count > 0 )) || { echo "Whitelist contains no paths." >&2; exit 1; }
}

write_file_root_policy() {
  local access="$1" roots_file="$2" destination="$3" temporary_policy
  temporary_policy="$(mktemp /etc/relaxkonos/privileged-helper-roots.XXXXXX)"
  case "$access" in
    restricted)
      cat >"$temporary_policy" <<EOF
/etc/relaxkonos
$DATA_ROOT
EOF
      if [[ "$destination" == /etc/relaxkonos/privileged-helper-roots-root ]]; then
        printf '/root\n' >>"$temporary_policy"
      fi
      ;;
    full)
      # '/' is intentional and means every absolute Linux path. This profile is unsafe for
      # untrusted users because FileRead can return private keys and other root-readable data.
      printf '/\n' >"$temporary_policy"
      ;;
    whitelist)
      validate_file_roots "$roots_file"
      cp -- "$roots_file" "$temporary_policy"
      ;;
  esac
  chown root:root "$temporary_policy"
  chmod 0600 "$temporary_policy"
  mv -f -- "$temporary_policy" "$destination"
}

install_file_root_policy() {
  write_file_root_policy "$FILE_ACCESS" "$FILE_ROOTS_FILE" /etc/relaxkonos/privileged-helper-roots
  write_file_root_policy "$ADMINISTRATOR_FILE_ACCESS" "$ADMINISTRATOR_FILE_ROOTS_FILE" /etc/relaxkonos/privileged-helper-roots-administrator
  write_file_root_policy "$ROOT_FILE_ACCESS" "$ROOT_FILE_ROOTS_FILE" /etc/relaxkonos/privileged-helper-roots-root
}

install_pam_service() {
  local pam_service=/etc/pam.d/relaxkonos temporary_pam
  # Never replace a configuration owned by an administrator or another package. The marker also
  # lets uninstall remove only the file created by this installer.
  if [[ -e "$pam_service" ]] && ! grep -Fqx '# Managed by RelaxKonOS PAM authentication service.' "$pam_service"; then
    echo "Refusing to replace unmanaged PAM configuration: $pam_service" >&2
    exit 65
  fi
  temporary_pam="$(mktemp /etc/pam.d/.relaxkonos.XXXXXX)"
  cat >"$temporary_pam" <<'EOF'
# Managed by RelaxKonOS PAM authentication service.
# Authentication and account policy only. Deliberately no login/session stack.
@include common-auth
@include common-account
EOF
  chown root:root "$temporary_pam"
  chmod 0644 "$temporary_pam"
  mv -f -- "$temporary_pam" "$pam_service"
}

PRIVILEGED_HELPER_SOURCE_DIR="$(realpath -e -- "$(dirname -- "$PRIVILEGED_HELPER_EXECUTABLE")")"
PRIVILEGED_HELPER_INSTALL_DIR=/usr/local/lib/relaxkonos/privileged-helper
PRIVILEGED_HELPER="$PRIVILEGED_HELPER_INSTALL_DIR/$(basename -- "$PRIVILEGED_HELPER_EXECUTABLE")"
SUDOERS_FILE=/etc/sudoers.d/relaxkonos-helpers

required_payload=("$SERVER_EXECUTABLE" "$PRIVILEGED_HELPER_EXECUTABLE")
[[ "$GUARDIAN_ENABLED" != true ]] || required_payload+=("$GUARDIAN_EXECUTABLE")
for file in "${required_payload[@]}"; do
  [[ -f "$file" ]] || { echo "Missing executable: $file" >&2; exit 1; }
done
[[ "$SERVER_PORT" =~ ^[0-9]+$ ]] && (( SERVER_PORT >= 1 && SERVER_PORT <= 65535 )) || { echo "Invalid server port." >&2; exit 1; }
[[ "$SERVER_LISTEN_URL" =~ ^https?://[^[:space:]]+$ ]] || { echo "SERVER_LISTEN_URL must be an absolute HTTP or HTTPS URL." >&2; exit 1; }
if { [[ "$CERTIFICATE_MODE" == none && "$SERVER_LISTEN_URL" != http://* ]] || [[ "$CERTIFICATE_MODE" != none && "$SERVER_LISTEN_URL" != https://* ]]; }; then
  echo 'Certificate mode and SERVER_LISTEN_URL scheme must agree: none uses HTTP; custom and self-signed use HTTPS.' >&2; exit 1
fi
[[ "$INSTALL_ROOT" == /* && "$INSTALL_ROOT" != / && "$DATA_ROOT" == /* && "$DATA_ROOT" != / ]] || { echo "INSTALL_ROOT and --data-root must be absolute, non-root paths." >&2; exit 1; }
INSTALL_ROOT="$(realpath -m -- "$INSTALL_ROOT")"
DATA_ROOT="$(realpath -m -- "$DATA_ROOT")"
[[ "$INSTALL_ROOT" != "$DATA_ROOT" && "$INSTALL_ROOT" != "$DATA_ROOT"/* && "$DATA_ROOT" != "$INSTALL_ROOT"/* ]] || { echo "INSTALL_ROOT and --data-root must not overlap." >&2; exit 1; }
[[ "$SERVICE_USER" =~ ^[a-z_][a-z0-9_-]*$ ]] || { echo "Invalid service user." >&2; exit 1; }
command -v sudo >/dev/null || { echo "sudo is required for the privileged helper." >&2; exit 1; }
command -v visudo >/dev/null || { echo "visudo is required for validating the privileged-helper sudoers rule." >&2; exit 1; }

[[ $(basename -- "$SERVER_EXECUTABLE") == RelaxKonOS.Server ]] || exit 65
python3 -I "$(dirname -- "${BASH_SOURCE[0]}")/../verify-release-inventory.py" --linux-system-workers \
  "$(dirname -- "$SERVER_EXECUTABLE")" "${BASH_SOURCE[0]}" || exit 65

# Check before creating the service account or populating certificate directories.
# The direct service installer also runs outside the release bootstrap.
SERVER_DATA="$DATA_ROOT/server"
RETAINED_SERVER_ENV="$DATA_ROOT/deployment/server.env"
IDENTITY_SERVER_ENV=/etc/relaxkonos/server.env
if [[ ! -e "$IDENTITY_SERVER_ENV" && ! -L "$IDENTITY_SERVER_ENV" ]]; then
  IDENTITY_SERVER_ENV="$RETAINED_SERVER_ENV"
fi
IDENTITY_REQUIRED=true
if [[ ! -e "$IDENTITY_SERVER_ENV" && ! -L "$IDENTITY_SERVER_ENV" ]]; then
  IDENTITY_REQUIRED=false
  if [[ -L "$SERVER_DATA" || -e "$DATA_ROOT/install-state.json" || -L "$DATA_ROOT/install-state.json" ||
        -e "$DATA_ROOT/.purge-sqlite" || -L "$DATA_ROOT/.purge-sqlite" ]]; then
    echo 'Existing platform identity is missing or invalid. Restore the original keys.' >&2; exit 65
  fi
  if [[ -e "$SERVER_DATA" ]]; then
    first_entry=$(find "$SERVER_DATA" -mindepth 1 -maxdepth 1 -printf x -quit) || exit 65
    [[ -d "$SERVER_DATA" && -z "$first_entry" ]] || {
      echo 'Existing platform identity is missing or invalid. Restore the original keys.' >&2; exit 65
    }
  fi
fi

if ! id -u "$SERVICE_USER" >/dev/null 2>&1; then
  useradd --system --user-group --home-dir "$DATA_ROOT" --shell /usr/sbin/nologin "$SERVICE_USER"
fi
SERVICE_GROUP="$(id -gn "$SERVICE_USER")"

GUARDIAN_DATA="$DATA_ROOT/guardian"
COMPOSE_DATA="$DATA_ROOT/docker-compose"
install -d -o root -g root -m 0755 /etc/relaxkonos
printf '%s\n' "$SERVER_DATA/runtimes/frp" > /etc/relaxkonos/frp-archive-root
chown root:root /etc/relaxkonos/frp-archive-root
chmod 0600 /etc/relaxkonos/frp-archive-root
WEBSERVER_DATA="$DATA_ROOT/webserver/nginx"
CERTIFICATE_DATA="$SERVER_DATA/certificates"
MANAGED_CERTIFICATE_DATA="$SERVER_DATA/managed-certificates"
install -d -o root -g "$SERVICE_GROUP" -m 0710 /etc/relaxkonos
# Nginx workers must traverse this parent to reach RelaxKonOS-owned public static sites, but
# must never be able to enumerate the platform data root.
install -d -o root -g "$SERVICE_GROUP" -m 0711 "$DATA_ROOT" /var/lib/relaxkonos
[[ ! -L "$GUARDIAN_DATA" && "$(realpath -m -- "$GUARDIAN_DATA")" == "$GUARDIAN_DATA" ]] || exit 66
if [[ -e "$GUARDIAN_DATA" ]]; then
  [[ -d "$GUARDIAN_DATA" && $(stat -c '%u:%a' "$GUARDIAN_DATA") == 0:700 ]] || exit 66
else
  install -d -o root -g root -m 0700 "$GUARDIAN_DATA"
fi
# The Agent must remain bootable without the release tree, Server or Helper.
# Reattach only an identical, still-running independent executor.
GUARDIAN_REATTACH=false
guardian_marker=/etc/relaxkonos/guardian.detached
if [[ -e "$guardian_marker" || -L "$guardian_marker" ]]; then
  GUARDIAN_REATTACH=true
  [[ "$GUARDIAN_ENABLED" == true && "$AUTO_START" == true && ! -L "$guardian_marker" ]] || exit 66
fi
if [[ "$GUARDIAN_ENABLED" == true ]]; then
  guardian_program "$GUARDIAN_DATA" "$GUARDIAN_EXECUTABLE" "$GUARDIAN_REATTACH" "$INSTALL_ROOT" "$SERVER_LISTEN_URL"
  GUARDIAN_EXECUTABLE="$GUARDIAN_DATA/program/RelaxKonOS.Guardian.Agent"
fi
install -d -o "$SERVICE_USER" -g "$SERVICE_GROUP" -m 0750 "$COMPOSE_DATA"
install -d -o "$SERVICE_USER" -g "$SERVICE_GROUP" -m 0750 "$SERVER_DATA"
# Certificate Manager owns its PEM store; bootstrap.pfx stays root-owned and read-only.
install -d -o "$SERVICE_USER" -g "$SERVICE_GROUP" -m 0700 "$MANAGED_CERTIFICATE_DATA"
install -d -o "$SERVICE_USER" -g "$SERVICE_GROUP" -m 0700 "$DATA_ROOT/server-home"
# Stores with ContentRoot-relative defaults share the persistent service data root.
SERVER_DATA_LINK="$(dirname "$SERVER_EXECUTABLE")/data"
if [[ -L "$SERVER_DATA_LINK" ]]; then
  [[ $(readlink "$SERVER_DATA_LINK") == "$SERVER_DATA" ]] || { echo 'Server data link points outside the configured data root.' >&2; exit 65; }
elif [[ -e "$SERVER_DATA_LINK" ]]; then
  echo 'Server payload data path must be a link to the configured persistent data root.' >&2; exit 65
else
  ln -s -- "$SERVER_DATA" "$SERVER_DATA_LINK"
fi
# The Server writes only its Nginx ownership marker here; Nginx itself remains configured by
# the distribution-owned /etc/nginx/nginx.conf and nginx.service.
# A package marker does not establish ownership of pre-existing data. Only
# attest a new, still-private directory underneath the fixed service root.
if [[ "$DATA_ROOT" == /var/lib/relaxkonos ]]; then
  python3 -I - "$DATA_ROOT" "$SERVICE_USER" <<'NGINX_STORAGE' || exit 66
import ctypes, os, pwd, stat, struct, sys

base, account = sys.argv[1:]
user = pwd.getpwnam(account)
uid, gid = user.pw_uid, user.pw_gid
proof = ".nginx-storage"
directory = os.O_DIRECTORY | os.O_NOFOLLOW | os.O_RDONLY | os.O_CLOEXEC

def require(ok):
    if not ok:
        raise SystemExit("Unexpected Nginx storage ownership or directory identity.")

def trusted(fd):
    info = os.fstat(fd)
    require(info.st_uid == 0 and not info.st_mode & 0o022)

def identity(fd):
    # Linux statx via AT_EMPTY_PATH. Never infer creation time from ctime.
    call = getattr(ctypes.CDLL(None), "statx", None)
    buf = ctypes.create_string_buffer(256)
    if call is None or call(fd, b"", 0x1000, 0xfff, buf) or struct.unpack_from("=I", buf)[0] & 0x900 != 0x900:
        return None
    sec, ns = struct.unpack_from("=qI", buf, 80)
    info = os.fstat(fd)
    if not info.st_ino or sec <= 0 or ns >= 1000000000:
        return None
    return f"{uid}:{gid}:{os.major(info.st_dev)}:{os.minor(info.st_dev)}:{info.st_ino}:{sec}:{ns}\n".encode("ascii")

require(os.path.realpath(base) == base)
root = os.open(base, directory)
trusted(root)
try:
    os.mkdir("webserver", 0o700, dir_fd=root)
except FileExistsError:
    pass
parent = os.open("webserver", directory, dir_fd=root)
trusted(parent)
require(os.fstat(parent).st_dev == os.fstat(root).st_dev)
try:
    receipt = os.open(proof, os.O_NOFOLLOW | os.O_NONBLOCK | os.O_RDONLY, dir_fd=parent)
except FileNotFoundError:
    receipt = None
fresh = False
if receipt is None:
    try:
        os.mkdir("nginx", 0o700, dir_fd=parent)
        fresh = True
    except FileExistsError:
        pass
child = os.open("nginx", directory, dir_fd=parent)
entry = os.fstat(child)
require(entry.st_dev == os.fstat(parent).st_dev)
if fresh:
    require(entry.st_uid == 0 and not os.listdir(child))
else:
    require((entry.st_uid, entry.st_gid) == (uid, gid) and not entry.st_mode & 0o022)
stamp = identity(child)
if receipt is not None:
    info = os.fstat(receipt)
    require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and info.st_uid == 0
            and info.st_gid == gid and stat.S_IMODE(info.st_mode) == 0o440
            and info.st_dev == entry.st_dev and stamp and os.read(receipt, 256) == stamp)
elif fresh and uid and gid and stamp:
    receipt = os.open(proof, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=parent)
    require(os.write(receipt, stamp) == len(stamp))
    os.fchown(receipt, 0, gid)
    os.fchmod(receipt, 0o440)
    os.fsync(receipt)
    os.fsync(parent)
if fresh:
    os.fchown(child, uid, gid)
    os.fchmod(child, 0o750)
    os.fsync(child)
os.fchown(parent, 0, gid)
os.fchmod(parent, 0o710)
os.fsync(parent)
os.fsync(root)
NGINX_STORAGE
else
  install -d -o root -g "$SERVICE_GROUP" -m 0710 "$DATA_ROOT/webserver"
  install -d -o "$SERVICE_USER" -g "$SERVICE_GROUP" -m 0750 "$WEBSERVER_DATA"
fi

install_docker_access_policy() {
  if [[ "$DOCKER_ACCESS" != true ]]; then
    # Do not retain a previous deployment's authorization for a later Helper-driven install.
    rm -f -- /etc/relaxkonos/docker-access-user
    return
  fi
  local temporary_policy
  temporary_policy="$(mktemp /etc/relaxkonos/docker-access-user.XXXXXX)"
  printf '%s\n' "$SERVICE_USER" >"$temporary_policy"
  chown root:root "$temporary_policy"
  chmod 0600 "$temporary_policy"
  mv -f -- "$temporary_policy" /etc/relaxkonos/docker-access-user
  # Prepare membership before Server starts, including for later Docker installs.
  # Docker packages reuse this system group and the running Server keeps its GID.
  if ! getent group docker >/dev/null; then
    groupadd --system docker
  fi
  usermod --append --groups docker "$SERVICE_USER"
}
install_docker_access_policy

install_bootstrap_certificate() {
  local password certificate_path temporary_directory temporary_key temporary_certificate raw identity subject=localhost san=() san_value
  case "$CERTIFICATE_MODE" in
    none) return ;;
    custom)
      password="$(<"$CERTIFICATE_PASSWORD_FILE")"
      certificate_path="$CERTIFICATE_PATH"
      openssl pkcs12 -in "$CERTIFICATE_PATH" -passin "pass:$password" -clcerts -nokeys -out /dev/null 2>/dev/null || { echo 'Custom PFX certificate is invalid.' >&2; exit 65; }
      openssl pkcs12 -in "$CERTIFICATE_PATH" -passin "pass:$password" -nocerts -nodes 2>/dev/null | openssl pkey -noout >/dev/null 2>&1 || { echo 'Custom PFX certificate has no usable private key.' >&2; exit 65; }
      openssl pkcs12 -in "$CERTIFICATE_PATH" -passin "pass:$password" -clcerts -nokeys 2>/dev/null | openssl x509 -checkend 0 -noout >/dev/null 2>&1 || { echo 'Custom PFX certificate is expired.' >&2; exit 65; }
      ;;
    self-signed)
      password="$(openssl rand -base64 48)"
      IFS=',' read -r -a identities <<<"${SELF_SIGNED_IDENTITIES:-localhost,127.0.0.1}"
      for raw in "${identities[@]}"; do
        identity="${raw#"${raw%%[![:space:]]*}"}"; identity="${identity%"${identity##*[![:space:]]}"}"
        [[ -n "$identity" ]] || continue
        if [[ "$identity" =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ || "$identity" == *:* ]]; then
          san+=("IP:$identity")
        elif [[ "$identity" =~ ^[A-Za-z0-9][A-Za-z0-9.-]*$ ]]; then
          san+=("DNS:$identity")
          [[ "$subject" == localhost ]] && subject="$identity"
        else
          echo "Invalid self-signed certificate identity: $identity" >&2; exit 64
        fi
      done
      (( ${#san[@]} > 0 )) || { echo 'At least one self-signed certificate identity is required.' >&2; exit 64; }
      san_value="$(IFS=,; echo "${san[*]}")"
      temporary_directory="$(mktemp -d)"
      temporary_key="$temporary_directory/server.key"
      temporary_certificate="$temporary_directory/server.crt"
      openssl req -x509 -newkey rsa:3072 -sha256 -days 1825 -nodes -keyout "$temporary_key" -out "$temporary_certificate" -subj "/CN=$subject" -addext "subjectAltName=$san_value" >/dev/null 2>&1 || { rm -rf -- "$temporary_directory"; echo 'Could not generate the self-signed certificate.' >&2; exit 65; }
      certificate_path="$temporary_directory/server.pfx"
      openssl pkcs12 -export -out "$certificate_path" -inkey "$temporary_key" -in "$temporary_certificate" -passout "pass:$password" >/dev/null 2>&1 || { rm -rf -- "$temporary_directory"; echo 'Could not package the self-signed certificate.' >&2; exit 65; }
      ;;
  esac
  install -d -o root -g "$SERVICE_GROUP" -m 0750 "$CERTIFICATE_DATA"
  install -o root -g "$SERVICE_GROUP" -m 0640 "$certificate_path" "$CERTIFICATE_DATA/bootstrap.pfx"
  [[ -z "${temporary_directory:-}" ]] || rm -rf -- "$temporary_directory"
  BOOTSTRAP_CERTIFICATE_PATH="$CERTIFICATE_DATA/bootstrap.pfx"
  BOOTSTRAP_CERTIFICATE_PASSWORD="$password"
}
install_bootstrap_certificate
# The Server owns the fixed Mihomo directories.  These paths are part of the platform
# contract, so they remain stable even if the general data root is customized.
install -d -o "$SERVICE_USER" -g "$SERVICE_GROUP" -m 0700 /var/lib/relaxkonos/proxy /etc/relaxkonos/proxy
install -d -o root -g "$SERVICE_GROUP" -m 0710 /var/log/relaxkonos
install -d -o "$SERVICE_USER" -g "$SERVICE_GROUP" -m 0750 /var/log/relaxkonos/runtime
install -d -o "$SERVICE_USER" -g "$SERVICE_GROUP" -m 0700 /var/log/relaxkonos/proxy
install -d -o "$SERVICE_USER" -g "$SERVICE_GROUP" -m 0750 "$INSTALL_ROOT/data"
if [[ "$GUARDIAN_REATTACH" == true ]]; then
  SECRET="$(sed -n 's/^RELAXKONOS_GUARDIAN_SHARED_SECRET=//p' /etc/relaxkonos/guardian.env)"
  [[ "$SECRET" =~ ^[a-zA-Z0-9+/]{64}$ ]] || exit 66
elif [[ "$GUARDIAN_ENABLED" == true ]]; then
  SECRET="$(openssl rand -base64 48)"
else
  SECRET=
fi
JWT_SECRET=
WATCH_POLICY=
OBSERVABILITY_INSTANCE_ID=
OBSERVABILITY_AUDIT_HMAC_KEY=
if [[ "$IDENTITY_REQUIRED" == true || -e "$SERVER_DATA/relaxkonos.db" ||
      -e "$SERVER_DATA/security-audit.db" || -e "$SERVER_DATA/event-alerts.db" ||
      -e "$IDENTITY_SERVER_ENV" || -L "$IDENTITY_SERVER_ENV" ]]; then
  policy_reader=
  if [[ "$IDENTITY_SERVER_ENV" != "$RETAINED_SERVER_ENV" && "${RESET_WATCH_POLICY:-false}" == false ]]; then
    policy_reader="$(dirname -- "${BASH_SOURCE[0]}")/../verify-release-inventory.py"
  fi
  identity="$(python3 -I - "$IDENTITY_SERVER_ENV" "$policy_reader" <<'PY'
import base64, os, runpy, stat, sys, uuid
try:
    fd = os.open(sys.argv[1], os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, encoding="utf-8") as source:
        info = os.fstat(fd)
        if not stat.S_ISREG(info.st_mode) or info.st_uid != 0 or info.st_nlink != 1 or info.st_mode & 0o077:
            sys.exit(65)
        text = source.read(65537)
        if len(text.encode()) > 65536:
            sys.exit(65)
        pairs = [line.split("=", 1) for line in text.splitlines() if "=" in line]
    if any(key.strip().startswith("RELAXKONOS_INBOUND_RECOVERY_") for key, _ in pairs):
        sys.exit(65)
    keys = dict(pairs)
    if len(keys) != len(pairs) or not uuid.UUID(keys["Observability__InstanceId"]).int:
        sys.exit(65)
    for name in ("Jwt__Secret", "Observability__AuditHmacKey"):
        if len(base64.b64decode(keys[name], validate=True)) < 32:
            sys.exit(65)
    policy = runpy.run_path(sys.argv[2])["linux_watch_policy"](text) if sys.argv[2] else []
    print(keys["Jwt__Secret"], keys["Observability__InstanceId"], keys["Observability__AuditHmacKey"])
    for setting in policy:
        print(setting)
except (OSError, KeyError, ValueError):
    sys.exit(65)
PY
)" || { echo 'Invalid installation identity or monitoring policy. Check the original server.env.' >&2; exit 65; }
  read -r JWT_SECRET OBSERVABILITY_INSTANCE_ID OBSERVABILITY_AUDIT_HMAC_KEY <<< "$identity"
  if [[ "$identity" == *$'\n'* ]]; then WATCH_POLICY="${identity#*$'\n'}"; fi
  unset identity
else
  JWT_SECRET="$(openssl rand -base64 48)"
  OBSERVABILITY_INSTANCE_ID="$(cat /proc/sys/kernel/random/uuid)"
  OBSERVABILITY_AUDIT_HMAC_KEY="$(openssl rand -base64 48)"
fi

previous_umask="$(umask)"
umask 077
# The absent Guardian has no removal step. Do not mint an unowned
# registration that would invalidate the platform uninstall revision.
if [[ "$GUARDIAN_ENABLED" == true && "$GUARDIAN_REATTACH" != true ]]; then
cat >/etc/relaxkonos/guardian.env <<EOF
RELAXKONOS_GUARDIAN_SHARED_SECRET=$SECRET
RELAXKONOS_GUARDIAN_PIPE=relaxkonos-guardian
RELAXKONOS_GUARDIAN_DATA_DIR=$GUARDIAN_DATA
RELAXKONOS_GUARDIAN_SERVER_SERVICE=relaxkonos-server.service
RELAXKONOS_GUARDIAN_SERVER_HEALTH_URL=${SERVER_LISTEN_URL%%://*}://127.0.0.1:$SERVER_PORT/healthz
EOF
chmod 0600 /etc/relaxkonos/guardian.env
fi
# Publish the identity and the validated monitoring policy in a single replacement.
server_env="$(mktemp /etc/relaxkonos/server.env.XXXXXXXX)"
trap 'rm -f -- "$server_env"' EXIT
cat >"$server_env" <<EOF
Jwt__Secret=$JWT_SECRET
GuardianAgent__Enabled=$GUARDIAN_ENABLED
GuardianAgent__SharedSecret=$SECRET
GuardianAgent__PipeName=relaxkonos-guardian
Storage__DatabasePath=$SERVER_DATA/relaxkonos.db
Storage__WallpaperPath=$SERVER_DATA/wallpapers
Certificate__StorageRoot=$MANAGED_CERTIFICATE_DATA
EventAlerts__DatabasePath=$(realpath -m --relative-to="$(dirname "$SERVER_EXECUTABLE")" "$SERVER_DATA/event-alerts.db")
BackupRecovery__RootDirectory=$SERVER_DATA/backup-recovery
DockerCompose__DataDirectory=$COMPOSE_DATA
PrivilegedHelper__HelperPath=$PRIVILEGED_HELPER
PrivilegedHelper__SudoPath=$(command -v sudo)
PrivilegedHelper__SocketPath=/run/relaxkonos/privileged.sock
Observability__InstanceId=$OBSERVABILITY_INSTANCE_ID
Observability__LogDirectory=/var/log/relaxkonos/runtime
Observability__AuditDatabasePath=$SERVER_DATA/security-audit.db
Observability__AuditHmacKey=$OBSERVABILITY_AUDIT_HMAC_KEY
EOF
if [[ "$CERTIFICATE_MODE" != none ]]; then
  cat >>"$server_env" <<EOF
Kestrel__Certificates__Default__Path=$BOOTSTRAP_CERTIFICATE_PATH
Kestrel__Certificates__Default__Password=$BOOTSTRAP_CERTIFICATE_PASSWORD
EOF
fi
if [[ -n "$WATCH_POLICY" ]]; then
  printf '%s\n' "$WATCH_POLICY" >>"$server_env"
fi
chmod 0600 "$server_env"
mv -fT -- "$server_env" /etc/relaxkonos/server.env
trap - EXIT
umask "$previous_umask"

# This is a Helper policy, not Server configuration. The caller selects the access profile;
# restricted remains the secure default and full access is explicitly opt-in.
install_file_root_policy
install_pam_service
cat >/etc/relaxkonos/privileged-services <<EOF
relaxkonos-server.service
relaxkonos-guardian.service
relaxkonos-mihomo.service
EOF
chown root:root /etc/relaxkonos/privileged-services
chmod 0600 /etc/relaxkonos/privileged-services

# Helpers are root-owned and have no writable parent for the service account. Privileged
# operations use the persistent socket service below. Sudo now covers only the two transitional
# user-execution entry points, whose migration follows in a separate change; it never grants the
# no-argument privileged-operation protocol any more.
install -d -o root -g root -m 0755 /usr/local/lib/relaxkonos
# The published .NET helper has a companion runtimeconfig/deps file (and may have managed
# assemblies). Stage its whole publish directory and rename the complete snapshot into place;
# copying over the prior version would retain deleted DLLs. The fourth installer argument must
# therefore point at the helper apphost from `dotnet publish`, not merely the build .dll.
if [[ "$(realpath -m -- "$PRIVILEGED_HELPER_INSTALL_DIR")" != "$PRIVILEGED_HELPER_SOURCE_DIR" ]]; then
  HELPER_BACKUP_DIRECTORY=/usr/local/lib/relaxkonos/.privileged-helper.previous
  if [[ -e "$HELPER_BACKUP_DIRECTORY" ]]; then
    [[ ! -e "$PRIVILEGED_HELPER_INSTALL_DIR" ]] || rm -rf -- "$PRIVILEGED_HELPER_INSTALL_DIR"
    mv -T -- "$HELPER_BACKUP_DIRECTORY" "$PRIVILEGED_HELPER_INSTALL_DIR"
  fi
  for stale_stage in /usr/local/lib/relaxkonos/.privileged-helper.installing.*; do
    [[ -d "$stale_stage" && ! -L "$stale_stage" ]] || continue
    rm -rf -- "$stale_stage"
  done
  HELPER_STAGING_DIRECTORY="$(mktemp -d /usr/local/lib/relaxkonos/.privileged-helper.installing.XXXXXX)"
  chmod 0755 "$HELPER_STAGING_DIRECTORY"
  cp -a "$PRIVILEGED_HELPER_SOURCE_DIR/." "$HELPER_STAGING_DIRECTORY/"
  chown -R root:root "$HELPER_STAGING_DIRECTORY"
  chmod -R go-w "$HELPER_STAGING_DIRECTORY"
  [[ -f "$HELPER_STAGING_DIRECTORY/$(basename -- "$PRIVILEGED_HELPER_EXECUTABLE")" ]] || { echo 'Staged privileged Helper is incomplete.' >&2; exit 65; }
  if [[ -e "$PRIVILEGED_HELPER_INSTALL_DIR" ]]; then mv -T -- "$PRIVILEGED_HELPER_INSTALL_DIR" "$HELPER_BACKUP_DIRECTORY"; fi
  if ! mv -T -- "$HELPER_STAGING_DIRECTORY" "$PRIVILEGED_HELPER_INSTALL_DIR"; then
    [[ ! -e "$HELPER_BACKUP_DIRECTORY" ]] || mv -T -- "$HELPER_BACKUP_DIRECTORY" "$PRIVILEGED_HELPER_INSTALL_DIR"
    exit 1
  fi
  rm -rf -- "$HELPER_BACKUP_DIRECTORY"
else
  chown -R root:root "$PRIVILEGED_HELPER_INSTALL_DIR"
  chmod -R go-w "$PRIVILEGED_HELPER_INSTALL_DIR"
fi
chmod 0755 "$PRIVILEGED_HELPER"
# Root-owned transport configuration: the socket path, the Server group that may traverse the
# runtime directory, and the exact Server uid authorized by SO_PEERCRED. The Helper re-checks
# that this file is root-owned and not writable by another account before it starts.
PRIVILEGED_HELPER_CONFIG=/etc/relaxkonos/privileged-helper.json
PRIVILEGED_HELPER_SOCKET=/run/relaxkonos/privileged.sock
cat >"$PRIVILEGED_HELPER_CONFIG" <<EOF
{
  "socketPath": "$PRIVILEGED_HELPER_SOCKET",
  "socketGroupId": $(id -g "$SERVICE_GROUP"),
  "allowedUids": [$(id -u "$SERVICE_USER")],
  "maximumConcurrentRequests": 8
}
EOF
chown root:root "$PRIVILEGED_HELPER_CONFIG"
chmod 0600 "$PRIVILEGED_HELPER_CONFIG"
SUDOERS_TEMP="$(mktemp /etc/sudoers.d/relaxkonos-helpers.XXXXXX)"
trap 'rm -f "$SUDOERS_TEMP"' EXIT
cat >"$SUDOERS_TEMP" <<EOF
# Managed by RelaxKonOS. Do not edit: reinstall to regenerate.
# Transitional: privileged operations use relaxkonos-privileged-helper.service, not sudo.
$SERVICE_USER ALL=(root) NOPASSWD: $PRIVILEGED_HELPER --user-execution, $PRIVILEGED_HELPER --user-terminal
EOF
chmod 0440 "$SUDOERS_TEMP"
visudo -cf "$SUDOERS_TEMP"
install -o root -g root -m 0440 "$SUDOERS_TEMP" "$SUDOERS_FILE"
rm -f "$SUDOERS_TEMP"
trap - EXIT

# The persistent Helper is a local-only root service. It is not a network listener and exposes
# only the closed operation dispatcher over its 0660 socket.
cat >/etc/systemd/system/relaxkonos-privileged-helper.service <<EOF
[Unit]
Description=RelaxKonOS Privileged Helper
Before=relaxkonos-server.service

[Service]
Type=simple
ExecStart=$PRIVILEGED_HELPER --linux-service --config $PRIVILEGED_HELPER_CONFIG
User=root
Group=root
# systemd owns /run/relaxkonos. The Helper narrows traversal for the Server group and creates
# the socket with 0660, so the Server account can connect but cannot list the directory.
RuntimeDirectory=relaxkonos
RuntimeDirectoryMode=0750
Restart=on-failure
RestartSec=2s

[Install]
WantedBy=multi-user.target
EOF

GUARDIAN_DEPENDENCY=
if [[ "$GUARDIAN_ENABLED" == true ]]; then
GUARDIAN_DEPENDENCY=relaxkonos-guardian.service
if [[ "$GUARDIAN_REATTACH" != true ]]; then
cat >/etc/systemd/system/relaxkonos-guardian.service <<EOF
[Unit]
Description=RelaxKonOS Guardian Agent
After=network-online.target
Wants=network-online.target

[Service]
Type=notify
Group=$SERVICE_GROUP
# The root Agent owns the Unix pipe; only its Server group may connect.
UMask=0007
EnvironmentFile=/etc/relaxkonos/guardian.env
ExecStart=$GUARDIAN_EXECUTABLE
Restart=always
RestartSec=5

[Install]
WantedBy=multi-user.target
EOF
fi
else
  systemctl disable --now relaxkonos-guardian.service 2>/dev/null || true
  rm -f -- /etc/systemd/system/relaxkonos-guardian.service
fi
# A separate process drains credential expiry even when Core is down. It has no HTTP endpoint.
expiry_unit=/etc/systemd/system/relaxkonos-proxy-expiry.service
if [[ -L "$expiry_unit" ]] || { [[ -e "$expiry_unit" ]] && ! grep -Fxq '# RelaxKonOS proxy credential expiry' "$expiry_unit"; }; then
  echo 'Unrecognized proxy expiry service registration.' >&2
  exit 65
fi
cat >"$expiry_unit" <<EOF
# RelaxKonOS proxy credential expiry
[Unit]
Description=RelaxKonOS proxy credential expiry
After=relaxkonos-privileged-helper.service
Wants=relaxkonos-privileged-helper.service

[Service]
Type=exec
EnvironmentFile=/etc/relaxkonos/server.env
UnsetEnvironment=Jwt__Secret GuardianAgent__SharedSecret Kestrel__Certificates__Default__Password
Environment=HOME=$DATA_ROOT/server-home
User=$SERVICE_USER
Group=$SERVICE_GROUP
WorkingDirectory=$(dirname "$SERVER_EXECUTABLE")
ExecStart=$SERVER_EXECUTABLE proxy-expiry-worker
NoNewPrivileges=yes
PrivateTmp=yes
PrivateNetwork=yes
RestrictAddressFamilies=AF_UNIX
UMask=0077
Restart=always
RestartSec=2

[Install]
WantedBy=multi-user.target
EOF
chown root:root "$expiry_unit"
chmod 0644 "$expiry_unit"

# The standby samples only the service through Helper. Core owns the online watcher.
watch_unit=/etc/systemd/system/relaxkonos-docker-watch.service
if [[ -L "$watch_unit" ]] || { [[ -e "$watch_unit" ]] && ! grep -Fxq '# RelaxKonOS offline Docker watch' "$watch_unit"; }; then
  echo 'Unrecognized Docker watch registration.' >&2
  exit 65
fi
cat >"$watch_unit" <<EOF
# RelaxKonOS offline Docker watch
[Unit]
Description=RelaxKonOS offline Docker service monitor
After=relaxkonos-privileged-helper.service
Wants=relaxkonos-privileged-helper.service

[Service]
Type=exec
EnvironmentFile=/etc/relaxkonos/server.env
UnsetEnvironment=Jwt__Secret GuardianAgent__SharedSecret Kestrel__Certificates__Default__Password
Environment=HOME=$DATA_ROOT/server-home
User=$SERVICE_USER
Group=$SERVICE_GROUP
WorkingDirectory=$(dirname "$SERVER_EXECUTABLE")
ExecStart=$SERVER_EXECUTABLE docker-watch-worker
RuntimeDirectory=relaxkonos-docker-watch
RuntimeDirectoryMode=0700
NoNewPrivileges=yes
PrivateTmp=yes
PrivateNetwork=yes
RestrictAddressFamilies=AF_UNIX
UMask=0077
Restart=on-failure
RestartSec=5

[Install]
WantedBy=multi-user.target
EOF
chown root:root "$watch_unit"
chmod 0644 "$watch_unit"

# Keep the Guardian pipe on the host filesystem. No network or dependency that starts the Agent.
watch_unit=/etc/systemd/system/relaxkonos-guardian-watch.service
if [[ -L "$watch_unit" ]] || { [[ -e "$watch_unit" ]] && ! grep -Fxq '# RelaxKonOS offline Guardian watch' "$watch_unit"; }; then
  echo 'Unrecognized Guardian watch registration.' >&2
  exit 65
fi
cat >"$watch_unit" <<EOF
# RelaxKonOS offline Guardian watch
[Unit]
Description=RelaxKonOS offline Guardian service monitor
After=relaxkonos-guardian.service

[Service]
Type=exec
EnvironmentFile=/etc/relaxkonos/server.env
UnsetEnvironment=Jwt__Secret Kestrel__Certificates__Default__Password Observability__AuditHmacKey
Environment=HOME=$DATA_ROOT/server-home
User=$SERVICE_USER
Group=$SERVICE_GROUP
WorkingDirectory=$(dirname "$SERVER_EXECUTABLE")
ExecStart=$SERVER_EXECUTABLE guardian-watch-worker
RuntimeDirectory=relaxkonos-guardian-watch
RuntimeDirectoryMode=0700
NoNewPrivileges=yes
PrivateNetwork=yes
ProtectHome=yes
ProtectSystem=strict
ReadWritePaths=$SERVER_DATA
RestrictAddressFamilies=AF_UNIX
UMask=0077
Restart=on-failure
RestartSec=5

[Install]
WantedBy=multi-user.target
EOF
chown root:root "$watch_unit"
chmod 0644 "$watch_unit"

# Only the local Helper socket is needed to sample an explicitly selected FRPC service.
watch_unit=/etc/systemd/system/relaxkonos-tunnel-watch.service
if [[ -L "$watch_unit" ]] || { [[ -e "$watch_unit" ]] && ! grep -Fxq '# RelaxKonOS offline FRPC watch' "$watch_unit"; }; then
  echo 'Unrecognized FRPC watch registration.' >&2
  exit 65
fi
cat >"$watch_unit" <<EOF
# RelaxKonOS offline FRPC watch
[Unit]
Description=RelaxKonOS offline FRPC service monitor
After=relaxkonos-privileged-helper.service
Wants=relaxkonos-privileged-helper.service

[Service]
Type=exec
EnvironmentFile=/etc/relaxkonos/server.env
UnsetEnvironment=Jwt__Secret GuardianAgent__SharedSecret Kestrel__Certificates__Default__Password Observability__AuditHmacKey
Environment=HOME=$DATA_ROOT/server-home
User=$SERVICE_USER
Group=$SERVICE_GROUP
WorkingDirectory=$(dirname "$SERVER_EXECUTABLE")
ExecStart=$SERVER_EXECUTABLE tunnel-watch-worker
RuntimeDirectory=relaxkonos-tunnel-watch
RuntimeDirectoryMode=0700
NoNewPrivileges=yes
PrivateNetwork=yes
ProtectHome=yes
ProtectSystem=strict
ReadWritePaths=$SERVER_DATA
RestrictAddressFamilies=AF_UNIX
UMask=0077
Restart=on-failure
RestartSec=5

[Install]
WantedBy=multi-user.target
EOF
chown root:root "$watch_unit"
chmod 0644 "$watch_unit"

# The timer invokes the same scheduled scan only while no Core owns this installation.
renewal=/etc/systemd/system/relaxkonos-certificate-renewal
for file in "$renewal.service" "$renewal.timer"; do
  if [[ -L "$file" ]] || { [[ -e "$file" ]] && ! grep -Fxq '# RelaxKonOS offline certificate renewal' "$file"; }; then
    echo 'Unrecognized certificate renewal registration.' >&2
    exit 65
  fi
done
cat >"$renewal.service" <<EOF
# RelaxKonOS offline certificate renewal
[Unit]
Description=RelaxKonOS offline certificate renewal
After=network-online.target
Before=relaxkonos-server.service
ConditionPathExists=$SERVER_DATA/module-management/host.lock

[Service]
Type=oneshot
User=$SERVICE_USER
Group=$SERVICE_GROUP
Environment=HOME=$DATA_ROOT/server-home
Environment=Storage__DatabasePath=$SERVER_DATA/relaxkonos.db
Environment=Certificate__StorageRoot=$MANAGED_CERTIFICATE_DATA
Environment=DOTNET_ENVIRONMENT=Production
WorkingDirectory=$(dirname "$SERVER_EXECUTABLE")
ExecCondition=/usr/bin/test $INSTALL_ROOT/current/server/RelaxKonOS.Server -ef $SERVER_EXECUTABLE
ExecStart=$SERVER_EXECUTABLE certificate-renewal-once
TimeoutStartSec=10min
NoNewPrivileges=yes
PrivateTmp=yes
UMask=0077
EOF
cat >"$renewal.timer" <<EOF
# RelaxKonOS offline certificate renewal
[Unit]
Description=Check for due RelaxKonOS certificate renewal during Core downtime

[Timer]
OnActiveSec=15min
OnUnitActiveSec=15min
Unit=relaxkonos-certificate-renewal.service

[Install]
WantedBy=timers.target
EOF
chown root:root "$renewal.service" "$renewal.timer"
chmod 0644 "$renewal.service" "$renewal.timer"

backup=/etc/systemd/system/relaxkonos-postgresql-backup
for file in "$backup.service" "$backup.timer"; do
  if [[ -L "$file" ]] || { [[ -e "$file" ]] && ! grep -Fxq '# RelaxKonOS offline PostgreSQL backup' "$file"; }; then
    echo 'Unrecognized PostgreSQL backup registration.' >&2
    exit 65
  fi
done
cat >"$backup.service" <<EOF
# RelaxKonOS offline PostgreSQL backup
[Unit]
Description=RelaxKonOS offline PostgreSQL backup
After=relaxkonos-privileged-helper.service
Wants=relaxkonos-privileged-helper.service
Before=relaxkonos-server.service
ConditionPathExists=$SERVER_DATA/module-management/host.lock

[Service]
Type=oneshot
User=$SERVICE_USER
Group=$SERVICE_GROUP
Environment=HOME=$DATA_ROOT/server-home
EnvironmentFile=/etc/relaxkonos/server.env
UnsetEnvironment=Jwt__Secret GuardianAgent__SharedSecret Kestrel__Certificates__Default__Password
Environment=DOTNET_ENVIRONMENT=Production
WorkingDirectory=$(dirname "$SERVER_EXECUTABLE")
ExecCondition=/usr/bin/test $INSTALL_ROOT/current/server/RelaxKonOS.Server -ef $SERVER_EXECUTABLE
ExecStart=$SERVER_EXECUTABLE postgresql-backup-once
TimeoutStartSec=45min
PrivateNetwork=yes
RestrictAddressFamilies=AF_UNIX
NoNewPrivileges=yes
PrivateTmp=yes
UMask=0077
EOF
cat >"$backup.timer" <<EOF
# RelaxKonOS offline PostgreSQL backup
[Unit]
Description=Check for due RelaxKonOS PostgreSQL backup during Core downtime

[Timer]
OnActiveSec=5min
OnUnitActiveSec=5min
Unit=relaxkonos-postgresql-backup.service

[Install]
WantedBy=timers.target
EOF
chown root:root "$backup.service" "$backup.timer"
chmod 0644 "$backup.service" "$backup.timer"

refresh=/etc/systemd/system/relaxkonos-subscription-refresh
for file in "$refresh.service" "$refresh.timer"; do
  if [[ -L "$file" ]] || { [[ -e "$file" ]] && ! grep -Fxq '# RelaxKonOS offline subscription refresh' "$file"; }; then
    echo 'Unrecognized subscription refresh registration.' >&2
    exit 65
  fi
done
cat >"$refresh.service" <<EOF
# RelaxKonOS offline subscription refresh
[Unit]
Description=RelaxKonOS offline subscription refresh
After=network.target
Before=relaxkonos-server.service
ConditionPathExists=$SERVER_DATA/module-management/host.lock
ConditionPathExists=/etc/relaxkonos/subscription-refresh.json

[Service]
Type=oneshot
User=$SERVICE_USER
Group=$SERVICE_GROUP
Environment=HOME=$DATA_ROOT/server-home
EnvironmentFile=/etc/relaxkonos/server.env
UnsetEnvironment=Jwt__Secret GuardianAgent__SharedSecret Kestrel__Certificates__Default__Password
Environment=DOTNET_ENVIRONMENT=Production
WorkingDirectory=$(dirname "$SERVER_EXECUTABLE")
ExecCondition=/usr/bin/test $INSTALL_ROOT/current/server/RelaxKonOS.Server -ef $SERVER_EXECUTABLE
ExecStart=$SERVER_EXECUTABLE subscription-refresh-once
TimeoutStartSec=6min
RestrictAddressFamilies=AF_UNIX AF_INET AF_INET6 AF_NETLINK
NoNewPrivileges=yes
PrivateTmp=yes
UMask=0077
EOF
cat >"$refresh.timer" <<EOF
# RelaxKonOS offline subscription refresh
[Unit]
Description=Check for due RelaxKonOS subscription refresh during Core downtime

[Timer]
OnActiveSec=5min
OnUnitActiveSec=15min
Unit=relaxkonos-subscription-refresh.service

[Install]
WantedBy=timers.target
EOF
chown root:root "$refresh.service" "$refresh.timer"
chmod 0644 "$refresh.service" "$refresh.timer"

cat >/etc/systemd/system/relaxkonos-server.service <<EOF
[Unit]
Description=RelaxKonOS Server
# Ordering, not a hard dependency: an unavailable Helper degrades privileged features while
# ordinary Server functionality keeps running.
After=network-online.target relaxkonos-privileged-helper.service $GUARDIAN_DEPENDENCY
Wants=network-online.target relaxkonos-privileged-helper.service $GUARDIAN_DEPENDENCY

[Service]
Type=simple
EnvironmentFile=/etc/relaxkonos/server.env
Environment=HOME=$DATA_ROOT/server-home
Environment=ASPNETCORE_URLS=$SERVER_LISTEN_URL
User=$SERVICE_USER
Group=$SERVICE_GROUP
WorkingDirectory=$(dirname "$SERVER_EXECUTABLE")
ExecStart=$SERVER_EXECUTABLE
Restart=on-failure
RestartSec=5

[Install]
WantedBy=multi-user.target
EOF

chown root:root /etc/systemd/system/relaxkonos-server.service /etc/systemd/system/relaxkonos-privileged-helper.service
chmod 0644 /etc/systemd/system/relaxkonos-server.service /etc/systemd/system/relaxkonos-privileged-helper.service
if [[ "$GUARDIAN_ENABLED" == true ]]; then
  chown root:root /etc/systemd/system/relaxkonos-guardian.service
  chmod 0644 /etc/systemd/system/relaxkonos-guardian.service
  if [[ "$GUARDIAN_REATTACH" != true ]]; then
    registration="$(mktemp "$GUARDIAN_DATA/.registration.XXXXXXXX")"
    sha256sum /etc/relaxkonos/guardian.env /etc/systemd/system/relaxkonos-guardian.service | cut -d ' ' -f 1 > "$registration"
    mv -fT -- "$registration" "$GUARDIAN_DATA/registration.sha256"
  fi
fi
MODULE_HOST="$(dirname "$SERVER_EXECUTABLE")/module-host/RelaxKonOS.ServerModuleHost"
MODULE_HOST_INSTALLER="$(dirname "${BASH_SOURCE[0]}")/install-relaxkonos-module-host.sh"
[[ -f "$MODULE_HOST" && -f "$MODULE_HOST_INSTALLER" ]] || { echo 'Release is missing the v2 ModuleHost runtime or provisioner.' >&2; exit 65; }
chmod 0755 "$MODULE_HOST"
install -d -o "$SERVICE_USER" -g "$SERVICE_GROUP" -m 0700 "$SERVER_DATA/module-management"
bash "$MODULE_HOST_INSTALLER" "$MODULE_HOST" "$SERVER_DATA/module-management/packages" "$SERVICE_USER"

systemctl daemon-reload
units=(relaxkonos-privileged-helper.service relaxkonos-proxy-expiry.service relaxkonos-docker-watch.service relaxkonos-guardian-watch.service relaxkonos-tunnel-watch.service relaxkonos-server.service relaxkonos-certificate-renewal.timer relaxkonos-postgresql-backup.timer relaxkonos-subscription-refresh.timer)
[[ "$GUARDIAN_ENABLED" != true ]] || units+=(relaxkonos-guardian.service)
# Startup preference affects the next boot. Both settings must leave the
# current installation healthy, including independent workers and timers.
if [[ "$AUTO_START" == true ]]; then
  systemctl enable "${units[@]}"
  expected_state=enabled
else
  systemctl disable "${units[@]}"
  expected_state=disabled
fi
for role in privileged-helper proxy-expiry docker-watch guardian-watch tunnel-watch; do
  systemctl restart "relaxkonos-$role.service"
done
systemctl start "${units[@]}"
for unit in "${units[@]}"; do
  systemctl is-active --quiet "$unit" &&
    [[ $(systemctl show "$unit" -p UnitFileState --value) == "$expected_state" ]] || {
      echo "Service activation or boot policy mismatch: $unit" >&2
      exit 70
    }
done
if [[ "$DOCKER_ACCESS" == true ]]; then
  # Supplementary groups are captured when systemd spawns the process. A restart is required
  # even when the account was already present in the docker group before this deployment.
  systemctl restart relaxkonos-server.service
fi
echo "Installed RelaxKonOS Server, Guardian and Privileged Helper services (Server user: $SERVICE_USER; listening on $SERVER_LISTEN_URL)."
