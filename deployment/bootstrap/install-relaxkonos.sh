#!/usr/bin/env bash
set -euo pipefail
AUTO_START=true
RESTORE_PAYLOAD=false
AUTO_START_SET=false
GUARDIAN_ENABLED=true
GUARDIAN_ENABLED_SET=false

is_supported_linux_system() {
  case "$1-$2" in
    debian-12|debian-13|linuxmint-21|linuxmint-21.1|linuxmint-21.2|linuxmint-21.3|linuxmint-22|linuxmint-22.1|linuxmint-22.2|linuxmint-22.3|ubuntu-22.04|ubuntu-24.04|ubuntu-26.04) return 0;;
    *) return 1;;
  esac
}

LANGUAGE=auto
ACTION=install
BUNDLE_PATH=
RELEASE_URI=
RELEASE_SHA256=
SKIP_FILE_CHECKS=false
RELEASE_CATALOG_BASE=https://downloads.relaxkon.com/relaxkonos/stable/latest
INSTALL_ROOT=/opt/relaxkonos
DATA_ROOT=/var/lib/relaxkonos
NETWORK_PROFILE=local
NETWORK_PROFILE_SET=false
SERVER_PORT=5000
SERVER_PORT_SET=false
FILE_ACCESS=restricted
FILE_ACCESS_SET=false
FILE_ROOTS_FILE=
ADMINISTRATOR_FILE_ACCESS=restricted
ADMINISTRATOR_FILE_ACCESS_SET=false
ADMINISTRATOR_FILE_ROOTS_FILE=
ROOT_FILE_ACCESS=restricted
ROOT_FILE_ACCESS_SET=false
ROOT_FILE_ROOTS_FILE=
CERTIFICATE_MODE=none
CERTIFICATE_MODE_SET=false
CERTIFICATE_PATH=
CERTIFICATE_PASSWORD="${RELAXKONOS_CERTIFICATE_PASSWORD:-}"
CERTIFICATE_PASSWORD_FILE=
SELF_SIGNED_IDENTITIES=
DOCKER_ACCESS=false
DOCKER_ACCESS_SET=false
ALLOW_UNSUPPORTED_SYSTEM=false
EXPECTED_INSTALLATION_ID=
NON_INTERACTIVE=false
ORIGINAL_ARGUMENTS=("$@")
MODE=

usage() {
  echo "usage: install-relaxkonos.sh --mode system [--action install|upgrade|configure|repair|rollback] [--bundle PATH | --release-uri HTTPS_URL --release-sha256 SHA256] [--expected-installation-id rki-...] [system options] | --mode user [--bundle PATH | --release-uri HTTPS_URL --release-sha256 SHA256]" >&2
  exit 64
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --mode) MODE="${2:-}"; shift 2 ;;
    --action) ACTION="${2:-}"; shift 2 ;;
    --language) LANGUAGE="${2:-}"; shift 2 ;;
    --bundle) BUNDLE_PATH="${2:-}"; shift 2 ;;
    --release-uri) RELEASE_URI="${2:-}"; shift 2 ;;
    --skip-file-checks) SKIP_FILE_CHECKS=true; shift ;;
    --release-sha256) RELEASE_SHA256="${2:-}"; shift 2 ;;
    --release-catalog-base) RELEASE_CATALOG_BASE="${2:-}"; shift 2 ;;
    --install-root) INSTALL_ROOT="${2:-}"; shift 2 ;;
    --data-root) DATA_ROOT="${2:-}"; shift 2 ;;
    --restore-payload) RESTORE_PAYLOAD=true; shift ;;
    --auto-start) AUTO_START="${2:-}"; AUTO_START_SET=true; shift 2 ;;
    --guardian-enabled) GUARDIAN_ENABLED="${2:-}"; GUARDIAN_ENABLED_SET=true; shift 2 ;;
    --network) NETWORK_PROFILE="${2:-}"; NETWORK_PROFILE_SET=true; shift 2 ;;
    --server-port) SERVER_PORT="${2:-}"; SERVER_PORT_SET=true; shift 2 ;;
    --certificate-mode) CERTIFICATE_MODE="${2:-}"; CERTIFICATE_MODE_SET=true; shift 2 ;;
    --certificate-path) CERTIFICATE_PATH="${2:-}"; shift 2 ;;
    --certificate-password-file) CERTIFICATE_PASSWORD_FILE="${2:-}"; shift 2 ;;
    --self-signed-identities) SELF_SIGNED_IDENTITIES="${2:-}"; shift 2 ;;
    --file-access) FILE_ACCESS="${2:-}"; FILE_ACCESS_SET=true; shift 2 ;;
    --file-roots) FILE_ROOTS_FILE="${2:-}"; shift 2 ;;
    --administrator-file-access) ADMINISTRATOR_FILE_ACCESS="${2:-}"; ADMINISTRATOR_FILE_ACCESS_SET=true; shift 2 ;;
    --administrator-file-roots) ADMINISTRATOR_FILE_ROOTS_FILE="${2:-}"; shift 2 ;;
    --root-file-access) ROOT_FILE_ACCESS="${2:-}"; ROOT_FILE_ACCESS_SET=true; shift 2 ;;
    --root-file-roots) ROOT_FILE_ROOTS_FILE="${2:-}"; shift 2 ;;
    --expected-installation-id) EXPECTED_INSTALLATION_ID="${2:-}"; shift 2 ;;
    --docker-access) DOCKER_ACCESS=true; DOCKER_ACCESS_SET=true; shift ;;
    --allow-unsupported-system) ALLOW_UNSUPPORTED_SYSTEM=true; shift ;;
    --non-interactive) NON_INTERACTIVE=true; shift ;;
    -h|--help) usage ;;
    *) usage ;;
  esac
done

case "$MODE" in
  user)
    [[ $EUID -ne 0 ]] || { echo 'User Mode must not be installed as root.' >&2; exit 77; }
    [[ "$DOCKER_ACCESS" == false ]] || { echo '--docker-access is available only in System Mode.' >&2; exit 64; }
    launcher="$(cd -- "$(dirname -- "$0")/../user" && pwd)/install-relaxkonos-user.sh"
    [[ -x $launcher ]] || { echo 'This bundle does not contain the User Mode installer.' >&2; exit 65; }
    user_args=()
    for arg in "${ORIGINAL_ARGUMENTS[@]}"; do [[ $arg != --mode && $arg != user ]] && user_args+=("$arg"); done
    exec "$launcher" "${user_args[@]}"
    ;;
  system) [[ $EUID -eq 0 ]] || { echo 'System Mode requires a root caller; re-run explicitly with sudo.' >&2; exit 77; } ;;
  *) echo '--mode user or --mode system is required.' >&2; exit 64 ;;
esac

case "$ACTION" in
  install|upgrade|repair|rollback|configure) ;;
  *) echo 'Invalid --action; expected install, upgrade, configure, repair or rollback.' >&2; exit 64 ;;
esac
command -v curl >/dev/null || { echo 'curl is required before any deployment changes are made.' >&2; exit 69; }
# Upgrade, repair and rollback continue an existing installation and are only driven by the
# deployment launcher, which cannot answer an interactive prompt.
if [[ "$ACTION" != install && "$NON_INTERACTIVE" != true ]]; then
  echo "--action $ACTION requires --non-interactive; the deployment launcher drives upgrade, repair and rollback." >&2
  exit 64
fi

if [[ "$LANGUAGE" == auto ]]; then
  case "${LC_ALL:-${LANG:-}}" in ja*) LANGUAGE=ja-JP ;; zh*) LANGUAGE=zh-CN ;; *) LANGUAGE=en-US ;; esac
fi
case "$LANGUAGE" in zh-CN|en-US|ja-JP) ;; *) usage ;; esac

say() {
  local key="$1"
  case "$LANGUAGE:$key" in
    zh-CN:title) echo 'RelaxKonOS 服务端安装器' ;; en-US:title) echo 'RelaxKonOS Server Installer' ;; ja-JP:title) echo 'RelaxKonOS サーバー インストーラー' ;;
    zh-CN:source) echo '选择安装来源：1) 官方稳定版（默认）  2) 本地发布目录  3) 自定义发布 ZIP URL' ;; en-US:source) echo 'Select source: 1) official stable release (default)  2) local release directory  3) custom release ZIP URL' ;; ja-JP:source) echo 'インストール元: 1) 公式安定版（既定） 2) ローカル リリース ディレクトリ 3) カスタム ZIP URL' ;;
    zh-CN:network) echo '网络模式：1) 仅本机（推荐）  2) 局域网 HTTP' ;; en-US:network) echo 'Network: 1) local only (recommended)  2) LAN HTTP' ;; ja-JP:network) echo 'ネットワーク: 1) ローカルのみ（推奨） 2) LAN HTTP' ;;
    zh-CN:certificate) echo '证书模式：1) 不使用证书（默认）  2) 使用自己的 PFX 证书  3) 生成自签名证书' ;; en-US:certificate) echo 'TLS certificate: 1) no certificate (default)  2) use your PFX certificate  3) generate a self-signed certificate' ;; ja-JP:certificate) echo '証明書: 1) 使用しない（既定） 2) 自分の PFX 証明書 3) 自己署名証明書を生成' ;;
    zh-CN:certificate_path) echo 'PFX 证书文件路径' ;; en-US:certificate_path) echo 'PFX certificate file path' ;; ja-JP:certificate_path) echo 'PFX 証明書ファイルのパス' ;;
    zh-CN:certificate_password) echo 'PFX 证书密码（如无密码直接回车）' ;; en-US:certificate_password) echo 'PFX password (press Enter when there is no password)' ;; ja-JP:certificate_password) echo 'PFX パスワード（パスワードなしの場合は Enter）' ;;
    zh-CN:certificate_invalid) echo '证书无效、已过期、没有私钥或密码不正确，请重新选择证书文件。' ;; en-US:certificate_invalid) echo 'The certificate is invalid, expired, missing its private key, or the password is incorrect. Choose the certificate again.' ;; ja-JP:certificate_invalid) echo '証明書が無効、期限切れ、秘密鍵なし、またはパスワードが違います。証明書を選び直してください。' ;;
    zh-CN:self_signed_names) echo '自签名证书名称（用逗号分隔，默认 localhost,127.0.0.1）' ;; en-US:self_signed_names) echo 'Self-signed certificate names, comma-separated (default: localhost,127.0.0.1)' ;; ja-JP:self_signed_names) echo '自己署名証明書名（カンマ区切り、既定: localhost,127.0.0.1）' ;;
    zh-CN:file) echo '权限助手文件范围：1) 仅数据目录（推荐）  2) 白名单  3) 所有本地磁盘' ;; en-US:file) echo 'Privileged file access: 1) data directory only (recommended) 2) whitelist 3) all local disks' ;; ja-JP:file) echo '特権ヘルパーのファイル範囲: 1) データのみ（推奨）2) ホワイトリスト 3) 全ディスク' ;;
    zh-CN:done) echo '安装完成。' ;; en-US:done) echo 'Installation completed.' ;; ja-JP:done) echo 'インストールが完了しました。' ;;
  esac
}

TEMPORARY_DIRECTORY=
RUNTIME_STAGING_DIRECTORY=
cleanup() {
  [[ -z "$RUNTIME_STAGING_DIRECTORY" || ! -e "$RUNTIME_STAGING_DIRECTORY" ]] || rm -rf -- "$RUNTIME_STAGING_DIRECTORY"
  [[ -z "$TEMPORARY_DIRECTORY" ]] || rm -rf -- "$TEMPORARY_DIRECTORY"
}
trap cleanup EXIT
validate_custom_certificate() {
  [[ -f "$CERTIFICATE_PATH" ]] || return 1
  openssl pkcs12 -in "$CERTIFICATE_PATH" -passin "pass:$CERTIFICATE_PASSWORD" -clcerts -nokeys -out /dev/null 2>/dev/null || return 1
  openssl pkcs12 -in "$CERTIFICATE_PATH" -passin "pass:$CERTIFICATE_PASSWORD" -nocerts -nodes 2>/dev/null | openssl pkey -noout >/dev/null 2>&1 || return 1
  openssl pkcs12 -in "$CERTIFICATE_PATH" -passin "pass:$CERTIFICATE_PASSWORD" -clcerts -nokeys 2>/dev/null | openssl x509 -checkend 0 -noout >/dev/null 2>&1
}
select_certificate_mode() {
  while true; do
    echo "$(say certificate)"; read -r certificate_choice
    case "${certificate_choice:-1}" in
      1) CERTIFICATE_MODE=none; return ;;
      2)
        CERTIFICATE_MODE=custom
        read -r -p "$(say certificate_path): " CERTIFICATE_PATH
        read -r -s -p "$(say certificate_password): " CERTIFICATE_PASSWORD; echo
        if validate_custom_certificate; then return; fi
        echo "$(say certificate_invalid)" >&2
        ;;
      3)
        CERTIFICATE_MODE=self-signed
        read -r -p "$(say self_signed_names): " SELF_SIGNED_IDENTITIES
        SELF_SIGNED_IDENTITIES="${SELF_SIGNED_IDENTITIES:-localhost,127.0.0.1}"
        return
        ;;
      *) echo 'Invalid certificate selection.' >&2 ;;
    esac
  done
}
if [[ "$NON_INTERACTIVE" == false && ( "$ACTION" == install || "$ACTION" == upgrade ) ]]; then
  command -v openssl >/dev/null || { echo 'openssl is required for certificate validation.' >&2; exit 69; }
  select_certificate_mode
fi
if [[ -z "$BUNDLE_PATH" && -z "$RELEASE_URI" && "$NON_INTERACTIVE" == false && ( "$ACTION" == install || "$ACTION" == upgrade ) ]]; then
  echo "$(say source)"; read -r source
  case "${source:-1}" in
    1) ;;
    2) read -r -p 'Bundle directory: ' BUNDLE_PATH ;;
    3) read -r -p 'Release ZIP URL: ' RELEASE_URI; read -r -p 'Release ZIP SHA-256: ' RELEASE_SHA256 ;;
    *) echo 'Invalid source selection.' >&2; exit 64 ;;
  esac
fi
case "$(uname -m)" in x86_64|amd64) CURRENT_RUNTIME=linux-x64 ;; aarch64|arm64) CURRENT_RUNTIME=linux-arm64 ;; *) echo 'Unsupported Linux architecture.' >&2; exit 64 ;; esac

[[ "$INSTALL_ROOT" == /* && "$INSTALL_ROOT" != / && "$DATA_ROOT" == /* && "$DATA_ROOT" != / ]] || { echo 'Install and data paths must be absolute, non-root paths.' >&2; exit 64; }
# The launcher also serializes its own requests. Direct invocations must
# exclude other system bootstrap engines, including those using custom roots.
exec {deployment_lock}>>/run/relaxkonos-bootstrap.lock
flock -n "$deployment_lock" || { echo 'System deployment lock unavailable.' >&2; exit 66; }

INSTALL_ROOT="$(realpath -m -- "$INSTALL_ROOT")"
DATA_ROOT="$(realpath -m -- "$DATA_ROOT")"
[[ "$INSTALL_ROOT" != "$DATA_ROOT" && "$INSTALL_ROOT" != "$DATA_ROOT"/* && "$DATA_ROOT" != "$INSTALL_ROOT"/* ]] || { echo 'Install and data paths must not overlap.' >&2; exit 64; }
[[ "$SERVER_PORT" =~ ^[0-9]+$ ]] && (( SERVER_PORT >= 1 && SERVER_PORT <= 65535 )) || { echo 'Invalid server port.' >&2; exit 64; }

# --- installation identity and state -------------------------------------------------------------
# The installation id is issued once by the first installation and then reused for the lifetime of
# the data root, so a client's managed tunnel keeps the same login identity across upgrades,
# repairs, rollbacks and a reinstall over retained data.
new_installation_id() { printf 'rki-%s\n' "$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')"; }
declare -A recorded=()
state_field() { printf '%s' "${recorded[$1]-}"; }
state_flag() { printf '%s' "${recorded[$1]-}"; }
write_install_state() { # version previousVersion
  install -d -o root -g root -m 0755 "$DATA_ROOT"
  umask 077
  python3 -I - "$DATA_ROOT" "$INSTALL_ROOT" "$INSTALLATION_ID" "$1" "$2" "$(date -u +%FT%TZ)" \
    "$NETWORK_PROFILE" "$LISTEN_URL" "$CERTIFICATE_MODE" "$FILE_ACCESS" "$ADMINISTRATOR_FILE_ACCESS" \
    "$ROOT_FILE_ACCESS" "$DOCKER_ACCESS" "$GUARDIAN_ENABLED" "$AUTO_START" <<'PY'
import json, os, sys
(root, program, identifier, version, previous, timestamp, network, url, certificate,
 access, admin, privileged, docker, guardian, automatic) = sys.argv[1:]
boolean = {"true": True, "false": False}
state = dict(schemaVersion=2, installed=True, mode="linuxSystem", installationId=identifier, version=version,
             previousVersion=previous or None, installedAtUtc=timestamp, installRoot=program, dataRoot=root,
             networkProfile=network, listenUrl=url, certificateMode=certificate, fileAccess=access,
             administratorFileAccess=admin, rootFileAccess=privileged, dockerAccess=boolean[docker],
             guardianEnabled=boolean[guardian], autoStart=boolean[automatic])
parent = os.open(root, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
try:
    directory = os.fstat(parent)
    if directory.st_uid or directory.st_mode & 0o022:
        sys.exit("Unsafe installation record directory.")
    name = ".install-state." + os.urandom(16).hex()
    fd = os.open(name, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600, dir_fd=parent)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as output:
            json.dump(state, output, separators=(",", ":"), ensure_ascii=False)
            output.write("\n")
            output.flush()
            os.fsync(fd)
        if not os.path.samestat(directory, os.lstat(root)):
            raise ValueError("Installation directory changed.")
        os.replace(name, "install-state.json", src_dir_fd=parent, dst_dir_fd=parent)
    except BaseException:
        os.unlink(name, dir_fd=parent)
        raise
    os.fsync(parent)
finally:
    os.close(parent)
PY
}

# --- versioned payload ---------------------------------------------------------------------------
versions_root() { printf '%s/versions' "$INSTALL_ROOT"; }
version_root() { printf '%s/%s' "$(versions_root)" "$1"; }
current_link() { printf '%s/current' "$INSTALL_ROOT"; }

# The live payload is reached through one symlink, so switching versions is a single rename instead
# of a copy that can be interrupted half way.
activate_version() { # version
  local version=$1 link target
  link="$(current_link)"; target="$(version_root "$version")"
  [[ -d $target ]] || { echo "The payload for version $version is not present on this host." >&2; exit 65; }
  [[ ! -e $link || -L $link ]] || { echo "Refusing to replace $link because it is not a RelaxKonOS version link." >&2; exit 65; }
  ln -sfn -- "versions/$version" "$link.new"
  mv -Tf -- "$link.new" "$link"
}
publish_payload() { # bundle version
  local bundle=$1 version=$2 root
  root="$(version_root "$version")"
  if [[ -e $root ]]; then
    if [[ -L $(current_link) && "$(readlink "$(current_link)")" == "versions/$version" ]]; then
      echo "Version $version is already the published version on this host; use --action repair to re-apply it." >&2
      exit 65
    fi
    rm -rf -- "$root"
  fi
  install -d -o root -g root -m 0755 "$(versions_root)" "$root" "$root/server" "$root/guardian" "$root/privileged-helper"
  cp -a "$bundle/payload/linux/server/." "$root/server/"
  cp -a "$bundle/payload/linux/guardian/." "$root/guardian/"
  cp -a "$bundle/payload/linux/privileged-helper/." "$root/privileged-helper/"
  # Deployment logic is versioned with the payload it understands. A rollback must never run an old
  # binary set through the installer from the release that just failed.
  [[ -d "$bundle/deployment" ]] || { echo 'The release bundle has no deployment engine.' >&2; exit 65; }
  cp -a "$bundle/deployment" "$root/deployment"
  cp -- "$bundle/manifest.json" "$root/manifest.json"
  chmod 0644 "$root/manifest.json"
  # ZIP extraction on Windows-produced bundles may not preserve executable bits.
  chmod 0755 "$root/deployment/bootstrap/install-relaxkonos.sh" "$root/deployment/bootstrap/uninstall-relaxkonos.sh" "$root/deployment/linux/install-relaxkonos-services.sh"
  chown -R root:root "$root"
  # Private SSH extraction uses 0700/0600. Published binaries must be readable and
  # traversable by the service account, while remaining writable only by root.
  chmod 0755 "$INSTALL_ROOT" "$(versions_root)"
  chmod -R u=rwX,go=rX "$root"
  chmod 0755 "$root/server/RelaxKonOS.Server" "$root/guardian/RelaxKonOS.Guardian.Agent" "$root/privileged-helper/RelaxKonOS.PrivilegedHelper"
  chmod 0755 "$root/server/Assets/SevenZip/linux-x64/7zz" "$root/server/Assets/SevenZip/linux-arm64/7zz"
}

# Refuse an interrupted final purge before copying programs or issuing a new
# installation ID. A retained record and its exact private key file travel together.
# Read one bounded record under the deployment lock. Emit only fixed keys and
# single-line values. Never evaluate document contents as shell syntax.
installation_snapshot() {
  python3 -I - "$DATA_ROOT" "$INSTALL_ROOT" "$ACTION" <<'PY'
import base64, hashlib, json, os, re, stat, sys, uuid
root, program, action = sys.argv[1:]
record = os.path.join(root, "install-state.json")
directory = os.path.join(root, "deployment")
retained = os.path.join(directory, "server.env")
active = "/etc/relaxkonos/server.env"
recovery = os.path.join(root, ".purge-sqlite")

def read(path):
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as stream:
        info = os.fstat(stream.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_uid or info.st_nlink != 1 or stat.S_IMODE(info.st_mode) != 0o600:
            raise ValueError()
        data = stream.read(65537)
        if len(data) > 65536 or not os.path.samestat(info, os.lstat(path)):
            raise ValueError()
        return data

def unique(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError()
    return result

def check_folder(path):
    info = os.lstat(path)
    if not stat.S_ISDIR(info.st_mode) or info.st_uid or info.st_mode & 0o022:
        raise ValueError()

def check_identity(data):
    keys = unique([line.split("=", 1) for line in data.decode().splitlines() if "=" in line])
    if not uuid.UUID(keys["Observability__InstanceId"]).int:
        raise ValueError()
    for name in ("Jwt__Secret", "Observability__AuditHmacKey"):
        if len(base64.b64decode(keys[name], validate=True)) < 32:
            raise ValueError()

def check_settings(state):
    for key in ("installed", "guardianEnabled", "autoStart", "dockerAccess"):
        if type(state[key]) is not bool:
            raise ValueError()
    for key in ("fileAccess", "administratorFileAccess", "rootFileAccess"):
        if state[key] not in ("restricted", "full", "whitelist"):
            raise ValueError()
    host = {"local": "127.0.0.1", "lan": "0.0.0.0"}[state["networkProfile"]]
    scheme = {"none": "http", "custom": "https", "self-signed": "https"}[state["certificateMode"]]
    if not isinstance(state["listenUrl"], str):
        raise ValueError()
    address, _, port = state["listenUrl"].rpartition(":")
    if address != scheme + "://" + host or not re.fullmatch("[0-9]{1,5}", port) or not 1 <= int(port) <= 65535:
        raise ValueError()
    version = r"[0-9A-Za-z][0-9A-Za-z._-]{0,63}"
    if not re.fullmatch(version, state["version"]) or (
            state["previousVersion"] is not None and not re.fullmatch(version, state["previousVersion"])):
        raise ValueError()

try:
    if os.path.lexists(root):
        check_folder(root)
    if not os.path.lexists(record):
        if action != "install":
            sys.exit(0)
        if any(os.path.lexists(path) for path in (active, retained, recovery)):
            raise ValueError()
        try:
            store = os.open(root + "/server", os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        except FileNotFoundError:
            sys.exit(0)
        try:
            with os.scandir(store) as entries:
                if next(entries, None) is not None:
                    raise ValueError()
        finally:
            os.close(store)
        sys.exit(0)
    raw = read(record)
    state = json.loads(raw, object_pairs_hook=unique)
    if (type(state["schemaVersion"]) is not int or state["schemaVersion"] != 2 or
            state["mode"] != "linuxSystem" or state["dataRoot"] != root or state["installRoot"] != program or
            not re.fullmatch(r"rki-[0-9a-f]{32}", state["installationId"])):
        raise ValueError()
    check_settings(state)
    if state["installed"]:
        if os.path.lexists(recovery) or "purgeDatabase" in state or "retainedIdentitySha256" in state:
            raise ValueError()
        check_folder(program)
        check_folder(program + "/versions")
        check_folder(program + "/versions/" + state["version"])
        link = program + "/current"
        if action != "repair" or os.path.lexists(link):
            if os.readlink(link) != "versions/" + state["version"]:
                raise ValueError()
        if action == "rollback" and state["previousVersion"] is not None:
            check_folder(program + "/versions/" + state["previousVersion"])
        identity = read(active)
    else:
        check_folder(directory)
        if state["purgeDatabase"] is None and os.path.lexists(recovery):
            raise ValueError()
        identity = read(retained)
        if hashlib.sha256(identity).hexdigest() != state["retainedIdentitySha256"]:
            raise ValueError()
        # A failed program removal can leave the service configuration in place.
        if os.path.lexists(active):
            prefixes = (b"Jwt__Secret=", b"Observability__InstanceId=", b"Observability__AuditHmacKey=")
            if [line for line in read(active).splitlines() if line.startswith(prefixes)] != identity.splitlines():
                raise ValueError()
    check_identity(identity)
    print("recordHash=" + hashlib.sha256(raw).hexdigest())
    print("identityHash=" + hashlib.sha256(identity).hexdigest())
    for key in ("installationId", "installed", "installRoot", "dataRoot", "version", "previousVersion",
                "guardianEnabled", "autoStart", "networkProfile", "fileAccess", "administratorFileAccess",
                "rootFileAccess", "certificateMode", "listenUrl", "dockerAccess"):
        value = state[key]
        if value is None:
            continue
        if type(value) is bool:
            value = json.dumps(value)
        if not isinstance(value, str) or any(ord(c) < 32 for c in value):
            raise ValueError()
        print(key + "=" + value)
except (OSError, ValueError, TypeError, KeyError, RecursionError):
    message = ("Missing or changed retained identity." if action == "install" else
               "Invalid installation record or active identity.")
    sys.exit(message + " Restore the matching installation record and server.env.")
PY
}

# Invoked after release verification and before publishing any binaries.
# The root-owned uninstall record fixes the service identity, file set and
# digests. Only fixed leaves can be created, never overwritten.
restore_purge_databases() {
  python3 -I - "$DATA_ROOT" "$INSTALL_ROOT" "$INSTALLATION_ID" <<'PY'
import fcntl, hashlib, json, os, pwd, re, stat, sys
root, program, identity = sys.argv[1:]
name = ".purge-sqlite"
flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW

def require(ok):
    if not ok:
        raise ValueError()

def mount(fd):
    with open("/proc/self/fdinfo/%d" % fd, encoding="ascii") as meta:
        for line in meta:
            if line.startswith("mnt_id:"):
                return int(line.split()[1])
    raise ValueError()

def transfer(source, size, output=None):
    digest = hashlib.sha256()
    while size:
        block = source.read(min(size, 1024 * 1024))
        require(block)
        digest.update(block)
        if output is not None:
            output.write(block)
        size -= len(block)
    return digest.hexdigest()

def recover():
    parent = os.open(root, flags)
    folder = os.fstat(parent)
    require(folder.st_uid == 0 and not folder.st_mode & 0o022)
    boundary = mount(parent)

    def private(leaf, directory=parent):
        fd = os.open(leaf, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=directory)
        info = os.fstat(fd)
        require(stat.S_ISREG(info.st_mode) and not info.st_uid and info.st_nlink == 1
                and not info.st_mode & 0o077 and mount(fd) == boundary)
        return os.fdopen(fd, "rb")

    with private("install-state.json") as record:
        original = record.read()
        saved = json.loads(original)
    require(saved["installed"] is False and saved["mode"] == "linuxSystem"
            and saved["installationId"] == identity)
    claim = saved["purgeDatabase"]
    require(saved["dataRoot"] == root and saved["installRoot"] == program)
    if claim is None:
        require(not os.path.lexists(root + "/" + name))
        return
    account = pwd.getpwnam("relaxkonos-server")
    uid, gid = account.pw_uid, account.pw_gid
    require(uid > 0 and gid > 0 and claim["owner"] == [uid, gid])
    bases = ("relaxkonos.db", "security-audit.db", "event-alerts.db")
    names = [base + suffix for base in bases for suffix in ("", "-wal", "-journal")]
    files = claim["files"]
    require(isinstance(files, dict) and bases[0] in files and files.keys() <= set(names))
    for leaf, (size, digest) in files.items():
        require(type(size) is int and size >= 0 and re.fullmatch("[a-f0-9]{64}", digest))
        require(leaf.removesuffix("-wal").removesuffix("-journal") in files)

    # Hold every database until the recovery stream is durably removed.
    # Reuse the same descriptor for verification: closing any file handle
    # for a locked inode can release this process's POSIX byte-range lock.
    locked = {}
    def hold(leaf, fd):
        fcntl.lockf(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        locked[leaf] = fd

    def inspect(server):
        folder = os.fstat(server)
        require(folder.st_uid == uid and folder.st_gid == gid and not folder.st_mode & 0o022
                and mount(server) == boundary)
        missing = []
        for leaf in names:
            try:
                fd = locked[leaf] if leaf in locked else os.open(leaf, os.O_PATH | os.O_NOFOLLOW, dir_fd=server)
            except FileNotFoundError:
                if leaf in files:
                    missing.append(leaf)
                continue
            info = os.fstat(fd)
            require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and mount(fd) == boundary
                    and info.st_uid == uid and info.st_gid == gid and not info.st_mode & 0o022)
            if leaf not in files:
                require(not leaf.endswith(".db") and not info.st_size)
            else:
                size, digest = files[leaf]
                require(info.st_size == size)
                if leaf in bases:
                    if leaf not in locked:
                        handle = os.open("/proc/self/fd/%d" % fd, os.O_RDWR)
                        os.close(fd)
                        hold(leaf, handle)
                    os.lseek(locked[leaf], 0, os.SEEK_SET)
                    stream = os.fdopen(locked[leaf], "rb", closefd=False)
                else:
                    stream = open("/proc/self/fd/%d" % fd, "rb")
                with stream:
                    require(transfer(stream, size) == digest)
            if leaf not in locked:
                os.close(fd)
            current = os.stat(leaf, dir_fd=server, follow_symlinks=False)
            require(os.path.samestat(info, current) and info.st_ctime_ns == current.st_ctime_ns)
        require(os.path.samestat(folder, os.stat("server", dir_fd=parent, follow_symlinks=False)))
        return missing

    # Without a snapshot, only an independently restored, complete set qualifies.
    try:
        source = private(name)
    except FileNotFoundError:
        require(not inspect(os.open("server", flags, dir_fd=parent)))
        return
    with source:
        stamp = os.fstat(source.fileno())
        prefix = (identity + saved["retainedIdentitySha256"]).encode("ascii")
        require(source.read(len(prefix)) == prefix)
        offsets = {}
        for leaf in names:
            if leaf in files:
                size, digest = files[leaf]
                offsets[leaf] = source.tell()
                require(transfer(source, size) == digest)
        require(not source.read(1))
        try:
            server = os.open("server", flags, dir_fd=parent)
        except FileNotFoundError:
            os.mkdir("server", mode=0o750, dir_fd=parent)
            server = os.open("server", flags, dir_fd=parent)
            os.fchown(server, uid, gid)
        missing = inspect(server)
        # An existing directory may be left by a failed parent sync. Require
        # a successful retry before restoring members or removing the snapshot.
        os.fsync(parent)
        for leaf in missing:
            size, digest = files[leaf]
            source.seek(offsets[leaf])
            fd = os.open(".", os.O_TMPFILE | os.O_RDWR, 0o600, dir_fd=server)
            with os.fdopen(fd, "wb", closefd=leaf not in bases) as output:
                require(transfer(source, size, output) == digest)
                output.flush()
                os.fchown(fd, uid, gid)
                os.fsync(fd)
                if leaf in bases:
                    hold(leaf, fd)
                os.link("/proc/self/fd/%d" % fd, leaf, dst_dir_fd=server)
        os.fsync(server)
        require(not inspect(server))
        with private("install-state.json") as record:
            require(original == record.read())
        deployment = os.open("deployment", flags, dir_fd=parent)
        retained = os.fstat(deployment)
        require(not retained.st_uid and not retained.st_mode & 0o022)
        with private("server.env", deployment) as keys:
            require(hashlib.sha256(keys.read(65537)).hexdigest() == saved["retainedIdentitySha256"])
        require(os.path.samestat(retained, os.stat("deployment", dir_fd=parent, follow_symlinks=False)))
        require(os.path.samestat(folder, os.lstat(root)))
        now = os.stat(name, dir_fd=parent, follow_symlinks=False)
        require(os.path.samestat(stamp, now) and stamp.st_ctime_ns == now.st_ctime_ns)
        os.unlink(name, dir_fd=parent)
        os.fsync(parent)

try:
    recover()
except (OSError, ValueError, KeyError, TypeError, RecursionError):
    sys.exit(65)
PY
}

# --- action eligibility --------------------------------------------------------------------------
snapshot="$(installation_snapshot)" || exit 65
while IFS= read -r entry; do
  [[ -z "$entry" ]] || recorded[${entry%%=*}]=${entry#*=}
done <<< "$snapshot"
RECORDED_VERSION="$(state_field version)"
RECORDED_PREVIOUS_VERSION="$(state_field previousVersion)"
if [[ "$ACTION" == install ]]; then
  [[ "$(state_flag installed)" != true ]] || { echo 'RelaxKonOS is already installed on this host; use --action upgrade or --action repair.' >&2; exit 65; }
  retained_id="$(state_field installationId)"
else
  [[ "$(state_flag installed)" == true ]] || { echo "RelaxKonOS is not installed on this host; --action $ACTION is not available." >&2; exit 65; }
  [[ "$(state_field installRoot)" == "$INSTALL_ROOT" && "$(state_field dataRoot)" == "$DATA_ROOT" ]] || {
    echo 'The installation record belongs to different install/data directories; pass the recorded directories explicitly.' >&2
    exit 65
  }
  if [[ -n "$EXPECTED_INSTALLATION_ID" ]]; then
    recorded_id="$(state_field installationId)"
    [[ -n "$recorded_id" ]] || { echo 'The host has no managed installation id to compare against.' >&2; exit 65; }
    [[ "$recorded_id" == "$EXPECTED_INSTALLATION_ID" ]] || { echo 'The host installation id does not match the request.' >&2; exit 65; }
  fi
fi
if [[ "$GUARDIAN_ENABLED_SET" != true && -n "$snapshot" ]]; then
  GUARDIAN_ENABLED="$(state_flag guardianEnabled)"
  [[ -n "$GUARDIAN_ENABLED" ]] || { echo "Installation record lacks Guardian selection; upgrade the deployment record." >&2; exit 65; }
fi
case "$GUARDIAN_ENABLED" in true|false) ;; *) echo "Invalid Guardian selection." >&2; exit 64 ;; esac
if [[ "$AUTO_START_SET" != true && -n "$snapshot" ]]; then AUTO_START="$(state_flag autoStart)"; fi
case "$AUTO_START" in true|false) ;; *) echo "Installation record lacks automatic startup selection." >&2; exit 65 ;; esac
# Settings the caller did not explicitly pass are inherited from the recorded installation instead
# of silently reset to defaults, so repair and rollback keep the verified configuration.
[[ "$NETWORK_PROFILE_SET" == true ]] || NETWORK_PROFILE="$(state_field networkProfile)"
NETWORK_PROFILE="${NETWORK_PROFILE:-local}"
[[ "$FILE_ACCESS_SET" == true ]] || FILE_ACCESS="$(state_field fileAccess)"
FILE_ACCESS="${FILE_ACCESS:-restricted}"
[[ "$ADMINISTRATOR_FILE_ACCESS_SET" == true ]] || ADMINISTRATOR_FILE_ACCESS="$(state_field administratorFileAccess)"
ADMINISTRATOR_FILE_ACCESS="${ADMINISTRATOR_FILE_ACCESS:-restricted}"
[[ "$ROOT_FILE_ACCESS_SET" == true ]] || ROOT_FILE_ACCESS="$(state_field rootFileAccess)"
ROOT_FILE_ACCESS="${ROOT_FILE_ACCESS:-restricted}"
[[ "$CERTIFICATE_MODE_SET" == true ]] || CERTIFICATE_MODE="$(state_field certificateMode)"
CERTIFICATE_MODE="${CERTIFICATE_MODE:-none}"
if [[ "$SERVER_PORT_SET" != true ]]; then
  recorded_listen="$(state_field listenUrl)"
  if [[ "$recorded_listen" =~ :([0-9]+)$ ]]; then SERVER_PORT="${BASH_REMATCH[1]}"; fi
fi
if [[ "$DOCKER_ACCESS_SET" != true ]]; then
  [[ "$(state_flag dockerAccess)" == true ]] && DOCKER_ACCESS=true || DOCKER_ACCESS=false
fi

case "$NETWORK_PROFILE" in local|lan) ;; *) usage ;; esac
for access in "$FILE_ACCESS" "$ADMINISTRATOR_FILE_ACCESS" "$ROOT_FILE_ACCESS"; do
  case "$access" in restricted|full|whitelist) ;; *) usage ;; esac
done
case "$CERTIFICATE_MODE" in none|custom|self-signed) ;; *) usage ;; esac
if [[ "$FILE_ACCESS" == whitelist && -z "$FILE_ROOTS_FILE" && ( "$ACTION" == repair || "$ACTION" == configure || "$ACTION" == rollback ) ]]; then
  # The effective whitelist is already installed; reuse it instead of asking for the source file.
  FILE_ROOTS_FILE=/etc/relaxkonos/privileged-helper-roots
fi
[[ "$FILE_ACCESS" != whitelist || -f "$FILE_ROOTS_FILE" ]] || { echo '--file-roots is required for whitelist access.' >&2; exit 64; }
if [[ "$ADMINISTRATOR_FILE_ACCESS" == whitelist && -z "$ADMINISTRATOR_FILE_ROOTS_FILE" ]]; then
  ADMINISTRATOR_FILE_ROOTS_FILE=/etc/relaxkonos/privileged-helper-roots-administrator
fi
if [[ "$ROOT_FILE_ACCESS" == whitelist && -z "$ROOT_FILE_ROOTS_FILE" ]]; then
  ROOT_FILE_ROOTS_FILE=/etc/relaxkonos/privileged-helper-roots-root
fi
[[ "$ADMINISTRATOR_FILE_ACCESS" != whitelist || -f "$ADMINISTRATOR_FILE_ROOTS_FILE" ]] || { echo '--administrator-file-roots is required for whitelist access.' >&2; exit 64; }
[[ "$ROOT_FILE_ACCESS" != whitelist || -f "$ROOT_FILE_ROOTS_FILE" ]] || { echo '--root-file-roots is required for whitelist access.' >&2; exit 64; }
if [[ "$CERTIFICATE_MODE" == custom && ( "$ACTION" == install || -n "$CERTIFICATE_PATH" ) ]]; then
  [[ -f "$CERTIFICATE_PATH" ]] || { echo '--certificate-path must be an existing PFX file for custom certificates.' >&2; exit 64; }
  if [[ -n "$CERTIFICATE_PASSWORD_FILE" ]]; then
    [[ -f "$CERTIFICATE_PASSWORD_FILE" ]] || { echo '--certificate-password-file must exist.' >&2; exit 64; }
    CERTIFICATE_PASSWORD="$(<"$CERTIFICATE_PASSWORD_FILE")"
  fi
elif [[ -n "$CERTIFICATE_PATH$CERTIFICATE_PASSWORD_FILE" ]]; then
  echo 'Certificate path and password options are valid only with --certificate-mode custom.' >&2; exit 64
fi
if [[ "$CERTIFICATE_MODE" == self-signed ]]; then SELF_SIGNED_IDENTITIES="${SELF_SIGNED_IDENTITIES:-localhost,127.0.0.1}"; fi

# Upgrade, repair and rollback keep the installed TLS identity unless repair explicitly rotates it.
# The existing PFX is re-imported through the custom-certificate path so the certificate identity a
# client already saw stays stable.
SERVICES_CERTIFICATE_MODE="$CERTIFICATE_MODE"
if [[ "$ACTION" != install && "$CERTIFICATE_MODE" != none && -z "$CERTIFICATE_PATH" &&
      !( "$ACTION" == repair && "$CERTIFICATE_MODE_SET" == true && "$CERTIFICATE_MODE" == self-signed ) ]]; then
  installed_certificate="$DATA_ROOT/server/certificates/bootstrap.pfx"
  [[ -f "$installed_certificate" ]] || { echo 'The installed TLS certificate is missing; reinstall is required.' >&2; exit 65; }
  recorded_certificate_password="$(sed -nE 's/^Kestrel__Certificates__Default__Password=(.*)$/\1/p' /etc/relaxkonos/server.env 2>/dev/null | head -n1)"
  [[ -n "$recorded_certificate_password" ]] || { echo 'The installed TLS certificate password is missing; reinstall is required.' >&2; exit 65; }
  [[ -n "$TEMPORARY_DIRECTORY" ]] || TEMPORARY_DIRECTORY="$(mktemp -d)"
  cp -- "$installed_certificate" "$TEMPORARY_DIRECTORY/bootstrap.pfx"
  CERTIFICATE_PATH="$TEMPORARY_DIRECTORY/bootstrap.pfx"
  CERTIFICATE_PASSWORD_FILE="$TEMPORARY_DIRECTORY/certificate-password"
  (umask 077; printf '%s' "$recorded_certificate_password" > "$CERTIFICATE_PASSWORD_FILE")
  SERVICES_CERTIFICATE_MODE=custom
fi

# --- release bundle ------------------------------------------------------------------------------
MANIFEST_VERSION=
if [[ "$ACTION" == install || "$ACTION" == upgrade ]]; then
  if [[ -z "$BUNDLE_PATH" && -z "$RELEASE_URI" ]]; then
    RUNTIME="$CURRENT_RUNTIME"
    command -v curl >/dev/null || { echo 'curl is required to load the official release descriptor.' >&2; exit 69; }
    [[ -n "$TEMPORARY_DIRECTORY" ]] || TEMPORARY_DIRECTORY="$(mktemp -d)"
    descriptor="$TEMPORARY_DIRECTORY/$RUNTIME.json"
    curl --fail --location --silent --show-error "${RELEASE_CATALOG_BASE%/}/$RUNTIME.json" --output "$descriptor"
    RELEASE_URI="$(sed -nE 's/.*"url"[[:space:]]*:[[:space:]]*"([^"]+)".*/\1/p' "$descriptor" | head -n1)"
    RELEASE_SHA256="$(sed -nE 's/.*"sha256"[[:space:]]*:[[:space:]]*"([A-Fa-f0-9]{64})".*/\1/p' "$descriptor" | head -n1)"
    grep -Eq '"schemaVersion"[[:space:]]*:[[:space:]]*1' "$descriptor" && grep -Eq '"packageKind"[[:space:]]*:[[:space:]]*"server"' "$descriptor" && grep -Eq "\"runtime\"[[:space:]]*:[[:space:]]*\"$RUNTIME\"" "$descriptor" && [[ "$RELEASE_URI" =~ ^https:// ]] && [[ "$RELEASE_SHA256" =~ ^[A-Fa-f0-9]{64}$ ]] || { echo 'The official release descriptor is invalid.' >&2; exit 65; }
  fi
  [[ -n "$BUNDLE_PATH" && -z "$RELEASE_URI" || -z "$BUNDLE_PATH" && -n "$RELEASE_URI" ]] || { echo 'Specify exactly one release source.' >&2; exit 64; }

  if [[ -n "$RELEASE_URI" ]]; then
    SKIP_FILE_CHECKS=false
    [[ "$RELEASE_SHA256" =~ ^[A-Fa-f0-9]{64}$ ]] || { echo 'Online installs require a SHA-256 release checksum.' >&2; exit 64; }
    command -v curl >/dev/null || { echo 'curl is required for an online install.' >&2; exit 69; }
    command -v unzip >/dev/null || { echo 'unzip is required for an online install.' >&2; exit 69; }
    if [[ -z "$TEMPORARY_DIRECTORY" ]]; then TEMPORARY_DIRECTORY="$(mktemp -d)"; fi
    curl --fail --location --silent --show-error "$RELEASE_URI" --output "$TEMPORARY_DIRECTORY/release.zip"
    echo "$RELEASE_SHA256  $TEMPORARY_DIRECTORY/release.zip" | sha256sum --check --status || { echo 'Release ZIP SHA-256 verification failed.' >&2; exit 65; }
    BUNDLE_PATH="$TEMPORARY_DIRECTORY/bundle"; mkdir "$BUNDLE_PATH"; unzip -q "$TEMPORARY_DIRECTORY/release.zip" -d "$BUNDLE_PATH"
  fi

  if [[ -f "$BUNDLE_PATH" ]]; then
    [[ "$BUNDLE_PATH" == *.zip ]] || { echo 'A local release file must be a ZIP archive.' >&2; exit 64; }
    command -v unzip >/dev/null || { echo 'unzip is required for a local ZIP release.' >&2; exit 69; }
    if [[ -z "$TEMPORARY_DIRECTORY" ]]; then TEMPORARY_DIRECTORY="$(mktemp -d)"; fi
    offline_bundle="$TEMPORARY_DIRECTORY/bundle"; mkdir -p "$offline_bundle"; unzip -q "$BUNDLE_PATH" -d "$offline_bundle"; BUNDLE_PATH="$offline_bundle"
  fi
  [[ -d "$BUNDLE_PATH" ]] || { echo 'Bundle path must be a release directory or ZIP archive.' >&2; exit 64; }

  MANIFEST="$BUNDLE_PATH/manifest.json"
  [[ -f "$(dirname -- "${BASH_SOURCE[0]}")/../verify-release-inventory.py" ]] || { echo 'Release bundle is incomplete: deployment/verify-release-inventory.py is missing. Rebuild the release package.' >&2; exit 65; }
  [[ -f "$MANIFEST" && -f "$BUNDLE_PATH/payload/linux/server/RelaxKonOS.Server" && -f "$BUNDLE_PATH/payload/linux/guardian/RelaxKonOS.Guardian.Agent" && -f "$BUNDLE_PATH/payload/linux/privileged-helper/RelaxKonOS.PrivilegedHelper" && -f "$BUNDLE_PATH/deployment/bootstrap/install-relaxkonos.sh" && -f "$BUNDLE_PATH/deployment/bootstrap/uninstall-relaxkonos.sh" && -f "$BUNDLE_PATH/deployment/linux/install-relaxkonos-services.sh" ]] || { echo 'Release bundle is incomplete or has an unsupported layout.' >&2; exit 65; }
  [[ -f "$BUNDLE_PATH/payload/linux/server/module-host/RelaxKonOS.ServerModuleHost" && -f "$BUNDLE_PATH/deployment/linux/install-relaxkonos-module-host.sh" ]] || { echo 'Release bundle is missing the v2 ModuleHost payload.' >&2; exit 65; }
  # The ZIP checksum only covers transport. The extracted bundle is additionally checked against the
  # packaged inventory, so a tampered or partially copied local bundle is rejected before staging.
  if [[ -n "$(find "$BUNDLE_PATH" -mindepth 1 \( -type l -o \( ! -type d -a ! -type f \) \) -print -quit)" ]]; then
    echo 'Release bundle contains a symbolic link or unsupported filesystem entry.' >&2
    exit 65
  fi
  command -v python3 >/dev/null || { echo 'Python 3 is required to verify the release manifest.' >&2; exit 69; }
  inventory_arguments=()
  [[ "$SKIP_FILE_CHECKS" != true ]] || inventory_arguments+=(--skip-checks)
  MANIFEST_VERSION="$(python3 "$(dirname -- "${BASH_SOURCE[0]}")/../verify-release-inventory.py" "$BUNDLE_PATH" server "$CURRENT_RUNTIME" "${inventory_arguments[@]}")" || exit 65
fi

command -v systemctl >/dev/null && [[ -d /run/systemd/system ]] || { echo 'RelaxKonOS requires a systemd host.' >&2; exit 69; }
for tool in sudo visudo openssl; do command -v "$tool" >/dev/null || { echo "Required system tool is missing: $tool" >&2; exit 69; }; done
if [[ "$CERTIFICATE_MODE" == custom && -z "$TEMPORARY_DIRECTORY" ]] && ! validate_custom_certificate; then
  echo 'The supplied PFX certificate is invalid, expired, missing a private key, or its password is incorrect.' >&2
  exit 65
fi
source /etc/os-release 2>/dev/null || { echo 'Cannot identify the Linux distribution.' >&2; exit 69; }
if ! is_supported_linux_system "${ID:-}" "${VERSION_ID:-}"; then
  [[ "$ALLOW_UNSUPPORTED_SYSTEM" == true ]] || { echo "Unsupported Linux system: ${ID:-unknown} ${VERSION_ID:-unknown}. Use --allow-unsupported-system only after validating host compatibility." >&2; exit 65; }
  echo "WARNING: continuing on unsupported Linux system: ${ID:-unknown} ${VERSION_ID:-unknown}." >&2
fi

if [[ "$NON_INTERACTIVE" == false && ( "$ACTION" == install || "$ACTION" == upgrade ) ]]; then
  echo "$(say network)"; read -r network
  case "${network:-1}" in 1) NETWORK_PROFILE=local ;; 2) NETWORK_PROFILE=lan ;; *) exit 64 ;; esac
  echo "$(say file)"; read -r access
  case "${access:-1}" in 1) FILE_ACCESS=restricted ;; 2) FILE_ACCESS=whitelist; [[ -n "$FILE_ROOTS_FILE" ]] || read -r -p 'Whitelist file: ' FILE_ROOTS_FILE ;; 3) FILE_ACCESS=full ;; *) exit 64 ;; esac
  [[ "$FILE_ACCESS" != whitelist || -f "$FILE_ROOTS_FILE" ]] || { echo 'Whitelist file is required.' >&2; exit 64; }
fi
case "$NETWORK_PROFILE" in lan) LISTEN_HOST=0.0.0.0; echo 'LAN mode does not open the firewall automatically.' >&2 ;; *) LISTEN_HOST=127.0.0.1 ;; esac
[[ "$FILE_ACCESS" != full ]] || echo 'WARNING: full file access is enabled.' >&2
LISTEN_SCHEME=http
[[ "$CERTIFICATE_MODE" == none ]] || LISTEN_SCHEME=https
LISTEN_URL="$LISTEN_SCHEME://$LISTEN_HOST:$SERVER_PORT"

# --- resolve the target version ------------------------------------------------------------------
case "$ACTION" in
  install) TARGET_VERSION="$MANIFEST_VERSION"; PREVIOUS_VERSION= ;;
  upgrade) TARGET_VERSION="$MANIFEST_VERSION"; PREVIOUS_VERSION="$RECORDED_VERSION" ;;
  repair|configure)
    TARGET_VERSION="$RECORDED_VERSION"
    [[ -n "$TARGET_VERSION" ]] || { echo 'There is no recorded version for --action repair.' >&2; exit 65; }
    PREVIOUS_VERSION="$RECORDED_PREVIOUS_VERSION"
    ;;
  rollback)
    TARGET_VERSION="$RECORDED_PREVIOUS_VERSION"
    FROM_VERSION="$RECORDED_VERSION"
    PREVIOUS_VERSION="$RECORDED_VERSION"
    [[ -n "$TARGET_VERSION" ]] || { echo 'There is no recorded previous version to roll back to.' >&2; exit 65; }
    ;;
esac
[[ -d "$(version_root "$TARGET_VERSION")" ]] || [[ "$ACTION" == install || "$ACTION" == upgrade ]] || { echo "The payload for version $TARGET_VERSION is missing on this host." >&2; exit 65; }
if [[ $ACTION == install ]]; then
  INSTALLATION_ID=${retained_id:-$(new_installation_id)}
else
  INSTALLATION_ID="$(state_field installationId)"
fi
[[ $INSTALLATION_ID =~ ^rki-[0-9a-f]{32}$ ]] || { echo 'Invalid installation identity.' >&2; exit 65; }

# --- activate ------------------------------------------------------------------------------------
# The engine only ever passes its own versioned paths to the services installer; no caller-supplied
# path, service name or command reaches the system service manager.
copy_host_config() { # fromVersion toVersion
  local from=$1 to=$2 source destination
  [[ -n "$from" && "$from" != "$to" ]] || return 0
  source="$(version_root "$from")/server/appsettings.host.json"
  destination="$(version_root "$to")/server/appsettings.host.json"
  # Host policy belongs to the installation, not the release payload. Never follow
  # links while carrying administrator/source policy across version directories.
  [[ ! -L "$source" && ! -L "$destination" ]] || { echo 'Host configuration must not be a symbolic link.' >&2; return 1; }
  [[ -e "$source" ]] || return 0
  [[ -f "$source" ]] || { echo 'Host configuration must be a regular file.' >&2; return 1; }
  cp --preserve=mode,ownership -- "$source" "$destination"
}
run_services_installer() { # version listenUrl
  local version=$1 listen=$2 root engine status=0
  root="$(version_root "$version")"
  engine="$root/deployment/linux/install-relaxkonos-services.sh"
  [[ -f "$engine" ]] || { echo 'The installed RelaxKonOS deployment scripts are missing; reinstall or repair is required.' >&2; exit 65; }
  local server="$root/server/RelaxKonOS.Server" guardian="$root/guardian/RelaxKonOS.Guardian.Agent" helper="$root/privileged-helper/RelaxKonOS.PrivilegedHelper"
  local file
  local required_payload=("$server" "$helper")
  [[ "$GUARDIAN_ENABLED" != true ]] || required_payload+=("$guardian")
  for file in "${required_payload[@]}"; do
    [[ -f "$file" ]] || { echo "The payload for version $version is incomplete: $file" >&2; exit 65; }
  done
  local arguments=("$INSTALL_ROOT" "$server" "$guardian" "$helper" "$SERVER_PORT" "$listen" relaxkonos-server --data-root "$DATA_ROOT" --file-access "$FILE_ACCESS" --administrator-file-access "$ADMINISTRATOR_FILE_ACCESS" --root-file-access "$ROOT_FILE_ACCESS" --certificate-mode "$SERVICES_CERTIFICATE_MODE" --guardian-enabled "$GUARDIAN_ENABLED" --auto-start "$AUTO_START")
  [[ "$DOCKER_ACCESS" == true ]] && arguments+=(--docker-access)
  [[ -n "$FILE_ROOTS_FILE" ]] && arguments+=(--file-roots "$FILE_ROOTS_FILE")
  [[ -n "$ADMINISTRATOR_FILE_ROOTS_FILE" ]] && arguments+=(--administrator-file-roots "$ADMINISTRATOR_FILE_ROOTS_FILE")
  [[ -n "$ROOT_FILE_ROOTS_FILE" ]] && arguments+=(--root-file-roots "$ROOT_FILE_ROOTS_FILE")
  case "$SERVICES_CERTIFICATE_MODE" in
    custom) arguments+=(--certificate-path "$CERTIFICATE_PATH" --certificate-password-file "$CERTIFICATE_PASSWORD_FILE") ;;
    self-signed) arguments+=(--self-signed-identities "$SELF_SIGNED_IDENTITIES") ;;
  esac
  local overrides watch=/etc/systemd/system/relaxkonos-docker-watch.service
  if [[ -e "$watch" || -L "$watch" ]]; then
    [[ -f "$watch" && ! -L "$watch" ]] && grep -Fxq '# RelaxKonOS offline Docker watch' "$watch" || return 65
    [[ $(systemctl show relaxkonos-docker-watch.service -p FragmentPath --value) == "$watch" ]] || return 65
    overrides=$(systemctl show relaxkonos-docker-watch.service -p DropInPaths --value) || return 65
    [[ -z "$overrides" ]] || return 65
    systemctl stop relaxkonos-docker-watch.service || return 1
    if ! grep -Fq 'docker-watch-worker' "$engine"; then
      systemctl disable relaxkonos-docker-watch.service || return 1
      rm -f -- "$watch"
      systemctl daemon-reload || return 1
    fi
  fi
  watch=/etc/systemd/system/relaxkonos-guardian-watch.service
  if [[ -e "$watch" || -L "$watch" ]]; then
    [[ -f "$watch" && ! -L "$watch" ]] && grep -Fxq '# RelaxKonOS offline Guardian watch' "$watch" || return 65
    [[ $(systemctl show relaxkonos-guardian-watch.service -p FragmentPath --value) == "$watch" ]] || return 65
    overrides=$(systemctl show relaxkonos-guardian-watch.service -p DropInPaths --value) || return 65
    [[ -z "$overrides" ]] || return 65
    systemctl stop relaxkonos-guardian-watch.service || return 1
    if ! grep -Fq 'guardian-watch-worker' "$engine"; then
      systemctl disable relaxkonos-guardian-watch.service || return 1
      rm -f -- "$watch"
      systemctl daemon-reload || return 1
    fi
  fi
  watch=/etc/systemd/system/relaxkonos-tunnel-watch.service
  if [[ -e "$watch" || -L "$watch" ]]; then
    [[ -f "$watch" && ! -L "$watch" ]] && grep -Fxq '# RelaxKonOS offline FRPC watch' "$watch" || return 65
    [[ $(systemctl show relaxkonos-tunnel-watch.service -p FragmentPath --value) == "$watch" ]] || return 65
    overrides=$(systemctl show relaxkonos-tunnel-watch.service -p DropInPaths --value) || return 65
    [[ -z "$overrides" ]] || return 65
    systemctl stop relaxkonos-tunnel-watch.service || return 1
    if ! grep -Fq 'tunnel-watch-worker' "$engine"; then
      systemctl disable relaxkonos-tunnel-watch.service || return 1
      rm -f -- "$watch"
      systemctl daemon-reload || return 1
    fi
  fi
  if [[ -f /etc/systemd/system/relaxkonos-certificate-renewal.timer ]] && ! grep -Fq 'certificate-renewal-once' "$engine"; then
    systemctl disable relaxkonos-certificate-renewal.timer || return 1
    rm -f -- /etc/systemd/system/relaxkonos-certificate-renewal.{timer,service}
    systemctl daemon-reload || return 1
  fi
  if [[ -f /etc/systemd/system/relaxkonos-postgresql-backup.timer ]] && ! grep -Fq 'postgresql-backup-once' "$engine"; then
    systemctl disable relaxkonos-postgresql-backup.timer || return 1
    rm -f -- /etc/systemd/system/relaxkonos-postgresql-backup.{timer,service}
    systemctl daemon-reload || return 1
  fi
  if [[ -f /etc/systemd/system/relaxkonos-subscription-refresh.timer ]] && ! grep -Fq 'subscription-refresh-once' "$engine"; then
    systemctl disable relaxkonos-subscription-refresh.timer || return 1
    rm -f -- /etc/systemd/system/relaxkonos-subscription-refresh.{timer,service}
    systemctl daemon-reload || return 1
  fi
  bash "$engine" "${arguments[@]}" || status=$?
  return $status
}
verify_service_payload() { # unit expected executable
  local unit=$1 expected=$2 pid actual
  pid="$(systemctl show "$unit" --property=MainPID --value)" || return 1
  [[ "$pid" =~ ^[1-9][0-9]*$ ]] || { echo "$unit has no running main process." >&2; return 1; }
  actual="$(readlink -f -- "/proc/$pid/exe")" || return 1
  expected="$(readlink -f -- "$expected")" || return 1
  if [[ "$actual" != "$expected" ]]; then
    echo "$unit is running an unexpected executable: $actual; expected: $expected. Inspect systemd ExecStart/WorkingDirectory overrides before retrying deployment." >&2
    return 1
  fi
}
verify_health() {
  local deadline=$((SECONDS + 60)) arguments=(--fail --silent --max-time 2)
  [[ "$LISTEN_SCHEME" != https ]] || arguments+=(--insecure)
  command -v curl >/dev/null || { echo 'curl is required to verify server health.' >&2; return 1; }
  while (( SECONDS < deadline )); do
    if curl "${arguments[@]}" "${LISTEN_SCHEME}://127.0.0.1:$SERVER_PORT/healthz" >/dev/null; then
      verify_service_payload relaxkonos-server.service "$(version_root "$TARGET_VERSION")/server/RelaxKonOS.Server" || return 1
      verify_service_payload relaxkonos-proxy-expiry.service "$(version_root "$TARGET_VERSION")/server/RelaxKonOS.Server" || return 1
      if grep -Fq 'docker-watch-worker' "$(version_root "$TARGET_VERSION")/deployment/linux/install-relaxkonos-services.sh"; then
        verify_service_payload relaxkonos-docker-watch.service "$(version_root "$TARGET_VERSION")/server/RelaxKonOS.Server" || return 1
      fi
      if grep -Fq 'guardian-watch-worker' "$(version_root "$TARGET_VERSION")/deployment/linux/install-relaxkonos-services.sh"; then
        verify_service_payload relaxkonos-guardian-watch.service "$(version_root "$TARGET_VERSION")/server/RelaxKonOS.Server" || return 1
      fi
      if grep -Fq 'tunnel-watch-worker' "$(version_root "$TARGET_VERSION")/deployment/linux/install-relaxkonos-services.sh"; then
        verify_service_payload relaxkonos-tunnel-watch.service "$(version_root "$TARGET_VERSION")/server/RelaxKonOS.Server" || return 1
      fi
      if [[ "$GUARDIAN_ENABLED" == true ]]; then
        verify_service_payload relaxkonos-guardian.service "$DATA_ROOT/guardian/program/RelaxKonOS.Guardian.Agent" || return 1
      fi
      if [[ "$GUARDIAN_ENABLED" != true ]] || "$(version_root "$TARGET_VERSION")/server/RelaxKonOS.Server" guardian-health --environment-file /etc/relaxkonos/server.env; then return 0; fi
    fi
    sleep 1
  done
  echo 'Server health endpoint did not respond successfully within 60 seconds.' >&2
  systemctl show relaxkonos-server.service --property=ActiveState --property=SubState --property=ExecMainStatus >&2 || true
  return 1
}

# Never interrupt an in-flight CA order to replace its executable. Freeze the timer
# before stopping Core and remove the owned pair if a rollback target lacks the worker.
quiesce_offline_timers() {
  local unit file marker
  local -a timers=()
  for unit in relaxkonos-certificate-renewal relaxkonos-postgresql-backup relaxkonos-subscription-refresh; do
    marker='# RelaxKonOS offline certificate renewal'
    [[ $unit != relaxkonos-postgresql-backup ]] || marker='# RelaxKonOS offline PostgreSQL backup'
    [[ $unit != relaxkonos-subscription-refresh ]] || marker='# RelaxKonOS offline subscription refresh'
    for file in /etc/systemd/system/"$unit".{service,timer}; do
      [[ ! -L "$file" && ( ! -e "$file" || -f "$file" ) ]] || exit 65
      [[ ! -f "$file" ]] || grep -Fxq "$marker" "$file" || exit 65
    done
    [[ -f /etc/systemd/system/"$unit".timer || -f /etc/systemd/system/"$unit".service ]] || continue
    [[ -f /etc/systemd/system/"$unit".timer && -f /etc/systemd/system/"$unit".service ]] || exit 65
    [[ $(systemctl show "$unit.service" -p ActiveState --value) =~ ^(inactive|failed)$ ]] || {
      echo "Offline job still running ($unit). Retry after it finishes." >&2; exit 66;
    }
    if systemctl is-active --quiet "$unit.timer"; then timers+=("$unit.timer"); fi
  done
  (( ${#timers[@]} )) || return 0
  systemctl stop "${timers[@]}"
  for unit in "${timers[@]}"; do
    if [[ ! $(systemctl show "${unit%.timer}.service" -p ActiveState --value) =~ ^(inactive|failed)$ ]]; then
      systemctl start "${timers[@]}"
      exit 66
    fi
  done
}

reattach=false
if [[ -e /etc/relaxkonos/guardian.detached || -L /etc/relaxkonos/guardian.detached ]]; then
  [[ "$ACTION" == install && "$GUARDIAN_ENABLED" == true && "$AUTO_START" == true ]] || exit 66
  reattach=true
fi

checked_snapshot="$(installation_snapshot)" || exit 65
[[ "$checked_snapshot" == "$snapshot" ]] || { echo 'Installation identity changed during release verification.' >&2; exit 65; }
case "$ACTION" in
  install)
    if [[ -n "$retained_id" ]]; then
      restore_purge_databases || {
        echo 'Interrupted database purge. Verify the stopped databases and private recovery file before reinstalling.' >&2
        exit 65
      }
    fi
    publish_payload "$BUNDLE_PATH" "$TARGET_VERSION"
    if [[ "$reattach" == true ]]; then
      published="$(version_root "$TARGET_VERSION")"
      bash "$published/deployment/linux/install-relaxkonos-services.sh" --verify-retained-guardian \
        "$DATA_ROOT" "$published/guardian/RelaxKonOS.Guardian.Agent" "$INSTALL_ROOT" "$LISTEN_URL"
    fi
    quiesce_offline_timers
    if [[ "$reattach" != true ]]; then
      systemctl stop relaxkonos-server.service relaxkonos-guardian.service 2>/dev/null || true
    fi
    activate_version "$TARGET_VERSION"
    run_services_installer "$TARGET_VERSION" "$LISTEN_URL"
    verify_health || { echo 'The server did not pass its health check.' >&2; exit 70; }
    ;;
  upgrade)
    publish_payload "$BUNDLE_PATH" "$TARGET_VERSION"
    copy_host_config "$PREVIOUS_VERSION" "$TARGET_VERSION"
    quiesce_offline_timers
    systemctl stop relaxkonos-server.service relaxkonos-guardian.service 2>/dev/null || true
    activate_version "$TARGET_VERSION"
    if ! { run_services_installer "$TARGET_VERSION" "$LISTEN_URL" && verify_health; }; then
      # A failed activation must not leave the host on a half-published version.
      echo "Activation of version $TARGET_VERSION failed; restoring version $PREVIOUS_VERSION." >&2
      quiesce_offline_timers
      systemctl stop relaxkonos-server.service relaxkonos-guardian.service 2>/dev/null || true
      if [[ -n "$PREVIOUS_VERSION" ]]; then
        activate_version "$PREVIOUS_VERSION"
        run_services_installer "$PREVIOUS_VERSION" "$LISTEN_URL" || true
      fi
      exit 70
    fi
    ;;
  configure)
    [[ -n "$TEMPORARY_DIRECTORY" ]] || TEMPORARY_DIRECTORY=$(mktemp -d)
    for policy_suffix in '' '-administrator' '-root'; do
      cp -- "/etc/relaxkonos/privileged-helper-roots$policy_suffix" "$TEMPORARY_DIRECTORY/roots$policy_suffix"
    done
    quiesce_offline_timers
    systemctl stop relaxkonos-server.service relaxkonos-guardian.service 2>/dev/null || true
    if ! { run_services_installer "$TARGET_VERSION" "$LISTEN_URL" && verify_health; }; then
      GUARDIAN_ENABLED="$(state_flag guardianEnabled)"
      AUTO_START="$(state_flag autoStart)"
      FILE_ACCESS="$(state_field fileAccess)"
      FILE_ROOTS_FILE="$TEMPORARY_DIRECTORY/roots"
      ADMINISTRATOR_FILE_ROOTS_FILE="$TEMPORARY_DIRECTORY/roots-administrator"
      ROOT_FILE_ROOTS_FILE="$TEMPORARY_DIRECTORY/roots-root"
      [[ "$FILE_ACCESS" == whitelist ]] || FILE_ROOTS_FILE=
      [[ "$ADMINISTRATOR_FILE_ACCESS" == whitelist ]] || ADMINISTRATOR_FILE_ROOTS_FILE=
      [[ "$ROOT_FILE_ACCESS" == whitelist ]] || ROOT_FILE_ROOTS_FILE=
      LISTEN_URL="$(state_field listenUrl)"
      SERVER_PORT="${LISTEN_URL##*:}"
      LISTEN_SCHEME="${LISTEN_URL%%:*}"
      quiesce_offline_timers
      systemctl stop relaxkonos-server.service relaxkonos-guardian.service 2>/dev/null || true
      if ! { run_services_installer "$TARGET_VERSION" "$LISTEN_URL" && verify_health; }; then
        echo 'Configuration failed and recovery requires attention.' >&2; exit 70
      fi
      echo 'Configuration failed; previous settings restored.' >&2; exit 70
    fi
    ;;
  repair)
    if [[ -n "$BUNDLE_PATH" ]]; then
      if [[ -f "$BUNDLE_PATH" ]]; then
        [[ "$BUNDLE_PATH" == *.zip ]] || { echo 'Repair package must be ZIP.' >&2; exit 65; }
        [[ -n "$TEMPORARY_DIRECTORY" ]] || TEMPORARY_DIRECTORY=$(mktemp -d)
        mkdir "$TEMPORARY_DIRECTORY/repair-package"
        python3 - "$BUNDLE_PATH" "$TEMPORARY_DIRECTORY/repair-package" <<'REPAIR_ZIP'
import pathlib,stat,sys,zipfile
root=pathlib.Path(sys.argv[2])
with zipfile.ZipFile(sys.argv[1]) as archive:
    seen=set(); total=0
    if len(archive.infolist())>20000: raise ValueError('Repair ZIP contains too many entries')
    for entry in archive.infolist():
        name=entry.filename.rstrip('/')
        total+=entry.file_size
        if total>8*1024**3 or name in seen or '\\' in name or ':' in name or any(ord(c)<32 for c in name) or not name or name.startswith('/') or any(p in ('','.','..') for p in name.split('/')) or (entry.external_attr>>16)&0o170000 not in (0,stat.S_IFREG,stat.S_IFDIR): raise ValueError('Unsafe repair ZIP')
        seen.add(name)
    archive.extractall(root)
REPAIR_ZIP
        BUNDLE_PATH="$TEMPORARY_DIRECTORY/repair-package"
      fi
      [[ "$RESTORE_PAYLOAD" == true ]] || { echo 'Explicit payload repair is required when a repair package is supplied.' >&2; exit 65; }
      repaired_version=$(python3 "$(dirname "$0")/../verify-release-inventory.py" "$BUNDLE_PATH" server "$CURRENT_RUNTIME")
      [[ "$repaired_version" == "$TARGET_VERSION" ]] || { echo 'Repair package must match the installed version.' >&2; exit 65; }
    fi
    quiesce_offline_timers
    systemctl stop relaxkonos-server.service relaxkonos-guardian.service 2>/dev/null || true
    if [[ -n "$BUNDLE_PATH" ]]; then
      for component in server guardian privileged-helper; do
        destination="$(version_root "$TARGET_VERSION")/$component"
        [[ -d "$destination" && ! -L "$destination" ]] || { echo 'Unsafe repair destination.' >&2; exit 65; }
        # Copy only declared payload files; never traverse the persistent data link.
        python3 - "$BUNDLE_PATH" "$(version_root "$TARGET_VERSION")" "$component" <<'REPAIR_FILES'
import json,pathlib,shutil,sys
bundle,version,component=pathlib.Path(sys.argv[1]),pathlib.Path(sys.argv[2]),sys.argv[3]
for item in json.loads((bundle/'manifest.json').read_text())['files']:
    prefix='payload/linux/'+component+'/'
    if not item['path'].startswith(prefix): continue
    relative=item['path'][len(prefix):]; target=version/component/relative
    if target.is_symlink() or not target.resolve().is_relative_to((version/component).resolve()): raise ValueError('Repair path escaped payload')
    executable=(target.name.startswith('RelaxKonOS.') and target.suffix not in ('.dll','.json','.pdb')) or relative in ('Assets/SevenZip/linux-x64/7zz','Assets/SevenZip/linux-arm64/7zz')
    target.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(bundle/item['path'],target);target.chmod(0o755 if executable else 0o644)
shutil.copyfile(bundle/'manifest.json',version/'manifest.json')
REPAIR_FILES
      done
    fi
    activate_version "$TARGET_VERSION"
    run_services_installer "$TARGET_VERSION" "$LISTEN_URL"
    verify_health || { echo 'The repaired installation did not pass its health check.' >&2; exit 70; }
    ;;
  rollback)
    copy_host_config "$FROM_VERSION" "$TARGET_VERSION"
    quiesce_offline_timers
    systemctl stop relaxkonos-server.service relaxkonos-guardian.service 2>/dev/null || true
    activate_version "$TARGET_VERSION"
    if ! { run_services_installer "$TARGET_VERSION" "$LISTEN_URL" && verify_health; }; then
      echo "Rollback to version $TARGET_VERSION failed; restoring version $FROM_VERSION." >&2
      quiesce_offline_timers
      systemctl stop relaxkonos-server.service relaxkonos-guardian.service 2>/dev/null || true
      if [[ -n "$FROM_VERSION" ]]; then
        activate_version "$FROM_VERSION"
        run_services_installer "$FROM_VERSION" "$LISTEN_URL" || true
      fi
      exit 70
    fi
    ;;
esac

write_install_state "$TARGET_VERSION" "$PREVIOUS_VERSION"
if [[ "$reattach" == true ]]; then rm -- /etc/relaxkonos/guardian.detached; fi
echo "$(say done) $LISTEN_URL"
