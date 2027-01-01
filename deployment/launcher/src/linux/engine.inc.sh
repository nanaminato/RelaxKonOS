# --- engine ------------------------------------------------------------------------------------
# The launcher maps a fixed action onto the existing deployment engine. It never passes a caller
# supplied path, service name or command; only the package directory it staged itself.
require_package() {
  local archive= architecture kind
  case "$(uname -m)" in
    x86_64) architecture=linux-x64;;
    aarch64) architecture=linux-arm64;;
    *) launcher_fail package_runtime_mismatch "this Linux architecture is unsupported";;
  esac
  kind=server
  case "$options_source" in
    localBundle) archive=$staging_root/$options_staged_name;;
    remoteBundle) archive=$options_remote_path;;
  esac
  package_root=$staging_root/package-$operation_id
  local extract_status=0
  deployment_python extract "$options_source" "$architecture" "$kind" "$package_root" "$archive" "$request_path" >>"$(diagnostics_path)" 2>&1 || extract_status=$?
  case "$extract_status" in
    0) ;;
    75) launcher_fail package_manifest_invalid "服务器发布 ZIP 缺少必需的部署组件（包括 deployment/user/relaxkon）；请使用当前打包脚本重新生成完整服务器发布包。";;
    73) launcher_fail disk_quota_exceeded "服务器当前 SSH 用户的存储配额已耗尽，请清理本应用的安装暂存文件或调整配额后重试。";;
    74) launcher_fail disk_space_insufficient "服务器安装暂存分区空间不足，请释放空间后重试。";;
    *) launcher_fail package_manifest_invalid "the release could not be downloaded, checked or safely extracted";;
  esac
}

cleanup_staged_payload() {
  # Keep account-wide receipts and logs; remove only payloads from this validated staging directory.
  [[ $staging_root =~ ^/tmp/relaxkonos-deploy\.[A-Za-z0-9]{8,32}$ && -O $staging_root && ! -L $staging_root ]] || return 0
  rm -rf -- "$staging_root/package-$operation_id"
  rm -f -- "$staging_root/package-$operation_id.zip" "$staging_root/package-$operation_id.json" \
    "$staging_root/certificate.pfx" "$staging_root/certificate-password.txt"
  if [[ $options_source == localBundle && $options_staged_name == server.zip ]]; then
    rm -f -- "$staging_root/server.zip"
  fi
}

user_engine_path() {
  [[ -n $package_root && -x $package_root/deployment/user/relaxkon ]] && { printf '%s/deployment/user/relaxkon' "$package_root"; return; }
  local installed; installed="$(user_data_root)/server/current/user/relaxkon"
  [[ -x $installed ]] && { printf '%s' "$installed"; return; }
  launcher_fail not_supported "no User Mode deployment engine is available on this host"
}
system_engine_supports() {
  local file=$1 requirement=$2
  # Match the current invocation, not just a declaration or a comment. This
  # rejects outdated engines; release inventory verification remains separate.
  if [[ $sudo_requested == true && $options_mode == linuxSystem && $EUID -ne 0 ]]; then
    run_privileged test -f "$file" && run_privileged grep -Fxq -- "$requirement" "$file"
  else
    [[ -f $file ]] && grep -Fxq -- "$requirement" "$file"
  fi
}
system_engine_path() {
  local root=$package_root
  if [[ -z $root ]]; then root="$(system_install_root)/current" || return 1; fi
  local file="$root/deployment/bootstrap/install-relaxkonos.sh"
  system_engine_supports "$file" 'if [[ "$ACTION" != repair ]]; then check_system_workers || exit 65; fi' || return 1
  printf '%s' "$file"
}
system_uninstall_engine_path() {
  local root=$package_root
  if [[ -z $root ]]; then root="$(system_install_root)/current" || return 1; fi
  local file="$root/deployment/bootstrap/uninstall-relaxkonos.sh"
  system_engine_supports "$file" '        require_inbound_detached()' || return 1
  printf '%s' "$file"
}

run_engine() { # command...
  local diagnostics; diagnostics=$(diagnostics_path)
  umask 077
  launcher_note "running deployment engine: $1"
  set +e
  if [[ $sudo_requested == true && $options_mode == linuxSystem && $EUID -ne 0 ]]; then
    run_privileged "$@" > "$diagnostics" 2>&1 8>&-
  else
    # The launcher owns the deployment lock. Daemons started by the engine must
    # not inherit it and keep all future maintenance locked out.
    "$@" > "$diagnostics" 2>&1 8>&-
  fi
  local status=$?
  set -e
  printf '\nDeployment engine exit status: %s\n' "$status" >> "$diagnostics"
  chmod 600 -- "$diagnostics" 2>/dev/null || true
  return $status
}

