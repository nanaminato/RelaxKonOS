#!/usr/bin/env bash
set -euo pipefail

VERSION=${1:?usage: package-relaxkonos.sh VERSION [linux-x64|linux-arm64] [Release|Debug] [OUTPUT_DIRECTORY] [all|client|server] [EXTERNAL_MODULES] [OFFICIAL_DESKTOP_CATALOG_URI]}
RUNTIME=${2:-linux-x64}
CONFIGURATION=${3:-Release}
OUTPUT_DIRECTORY=${4:-"$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)/artifacts"}
PACKAGE_KIND=${5:-all}
EXTERNAL_MODULES=${6:-}
OFFICIAL_DESKTOP_CATALOG_URI=${7:-}
case "$RUNTIME" in linux-x64|linux-arm64) ;; *) echo 'Linux package script supports linux-x64 and linux-arm64.' >&2; exit 64 ;; esac
case "$CONFIGURATION" in Release|Debug) ;; *) echo 'Configuration must be Release or Debug.' >&2; exit 64 ;; esac
case "$PACKAGE_KIND" in all|client|server) ;; *) echo 'Package kind must be all, client, or server.' >&2; exit 64 ;; esac
if [[ $PACKAGE_KIND == client && -n $EXTERNAL_MODULES ]]; then
  echo 'External modules require a Server release.' >&2
  exit 64
fi
if [[ $PACKAGE_KIND == server && -n $OFFICIAL_DESKTOP_CATALOG_URI ]]; then
  echo 'Official desktop catalog URI requires a Client release.' >&2
  exit 64
fi
[[ "$VERSION" =~ ^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$ ]] || { echo 'Invalid version.' >&2; exit 64; }

SCRIPT_DIRECTORY="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_ROOT="$(cd -- "$SCRIPT_DIRECTORY/../.." && pwd)"
external_modules=()
if [[ -n $EXTERNAL_MODULES ]]; then
  python3 "$SCRIPT_DIRECTORY/externalize-server-modules.py" --validate "$EXTERNAL_MODULES" "$RUNTIME" || exit 64
  IFS=, read -r -a external_modules <<< "$EXTERNAL_MODULES"
fi
OUTPUT_DIRECTORY="$(mkdir -p -- "$OUTPUT_DIRECTORY" && cd -- "$OUTPUT_DIRECTORY" && pwd)"

new_package() {
  local kind="$1" name
  name="RelaxKonOS-$VERSION-$RUNTIME-$kind"
  BUNDLE="$OUTPUT_DIRECTORY/$name"
  ARCHIVE="$OUTPUT_DIRECTORY/$name.zip"
  rm -rf -- "$BUNDLE"
  rm -f -- "$ARCHIVE" "$ARCHIVE.sha256" "$ARCHIVE.json" "$ARCHIVE.json.sig"
  mkdir -p -- "$BUNDLE"
}

publish_component() {
  local project="$1" name="$2" executable="$3" destination required
  shift 3
  destination="$BUNDLE/payload/linux/$name"
  dotnet publish "$PROJECT_ROOT/$project" --configuration "$CONFIGURATION" "-p:RuntimeIdentifier=$RUNTIME" --self-contained true --output "$destination" "-p:InformationalVersion=$VERSION" "$@"
  for required in "$executable" "$executable.dll" "$executable.deps.json" "$executable.runtimeconfig.json"; do
    if [[ ! -f "$destination/$required" || ! -s "$destination/$required" ]]; then
      echo "Publish output for $project is missing a non-empty $required." >&2
      exit 1
    fi
  done
}

publish_deployment_tools() {
  # Export scripts for manual SSH use; clients bundle their own copies.
  local tools="$OUTPUT_DIRECTORY/launcher"
  mkdir -p -- "$tools"
  python3 "$PROJECT_ROOT/deployment/launcher/build_launchers.py" --output "$tools"

}

copy_linux_deployment_files() {
  # Ship the registry CLI, never the independent keeper project or its build tree.
  local source=$1 destination=$2 name
  mkdir -p "$destination"
  for name in inbound_checkpoint_registry.py install-relaxkonos-module-host.sh \
      install-relaxkonos-privileged-helper-development.sh install-relaxkonos-services.sh \
      privileged-helper-administrators.example privileged-helper-roots.example; do
    cp -a -- "$source/$name" "$destination/"
  done
}

complete_package() {
  local kind="$1" payload="$2" hash files path length digest separator=
  if [[ $kind == server ]]; then
    for path in payload/linux/server/RelaxKonOS.Server payload/linux/guardian/RelaxKonOS.Guardian.Agent \
      payload/linux/privileged-helper/RelaxKonOS.PrivilegedHelper payload/linux/server/module-host/RelaxKonOS.ServerModuleHost deployment/user/relaxkon \
      deployment/verify-release-inventory.py deployment/bootstrap/install-relaxkonos.sh \
      deployment/bootstrap/uninstall-relaxkonos.sh deployment/linux/install-relaxkonos-services.sh deployment/linux/install-relaxkonos-module-host.sh; do
      [[ -f "$BUNDLE/$path" && ! -L "$BUNDLE/$path" ]] \
        || { echo "Incomplete release package: missing or unsafe $path" >&2; return 65; }
    done
  fi
  # A bundle is never trusted based on its top-level archive checksum alone: installers also
  # verify this deterministic inventory after extraction, so a partially copied local bundle is
  # rejected before it can become the active version.
  files='['
  while IFS= read -r -d '' path; do
    path=${path#./}
    [[ $path =~ ^[A-Za-z0-9._/+\-]+$ && $path != *..* ]] \
      || { echo 'The release contains a path that cannot be represented safely in the manifest.' >&2; exit 65; }
    digest=$(sha256sum -- "$BUNDLE/$path" | cut -d' ' -f1)
    length=$(stat -c %s -- "$BUNDLE/$path")
    files+="${separator}{\"path\":\"$path\",\"length\":$length,\"sha256\":\"$digest\"}"
    separator=,
  done < <(cd "$BUNDLE" && find . -type f ! -name manifest.json -print0 | LC_ALL=C sort -z)
  files+=']'
  printf '{"schemaVersion":1,"packageKind":"%s","version":"%s","runtime":"%s","supportedSystems":["debian-12","debian-13","linuxmint-21","linuxmint-21.1","linuxmint-21.2","linuxmint-21.3","linuxmint-22","linuxmint-22.1","linuxmint-22.2","linuxmint-22.3","ubuntu-22.04","ubuntu-24.04","ubuntu-26.04"],"payload":{"linux":{%s}},"files":%s}\n' \
    "$kind" "$VERSION" "$RUNTIME" "$payload" "$files" > "$BUNDLE/manifest.json"
  (cd "$BUNDLE" && zip -qr "$ARCHIVE" .)
  hash="$(sha256sum "$ARCHIVE" | awk '{print $1}')"
  printf '%s  %s\n' "$hash" "$(basename -- "$ARCHIVE")" > "$ARCHIVE.sha256"
  printf '{"schemaVersion":1,"packageKind":"%s","version":"%s","runtime":"%s","url":"https://downloads.relaxkon.com/relaxkonos/stable/%s/%s/%s/%s","sha256":"%s"}\n' \
    "$kind" "$VERSION" "$RUNTIME" "$VERSION" "$RUNTIME" "$kind" "$(basename -- "$ARCHIVE")" "$hash" > "$ARCHIVE.json"
  printf '%s bundle: %s\nSHA-256: %s\n' "$kind" "$ARCHIVE" "$hash"
}

# This directory accompanies the release packages. It is uploaded by the client as fixed
# deployment tooling and is deliberately not extracted from a host-selected package.
publish_deployment_tools

if [[ $PACKAGE_KIND == all || $PACKAGE_KIND == client ]]; then
  new_package client
  catalog_publish_arguments=()
  catalog_verify_arguments=()
  if [[ -n $OFFICIAL_DESKTOP_CATALOG_URI ]]; then
    catalog_publish_arguments=("-p:OfficialDesktopCatalogUri=$OFFICIAL_DESKTOP_CATALOG_URI")
    catalog_verify_arguments=(--catalog-uri "$OFFICIAL_DESKTOP_CATALOG_URI")
  fi
  publish_component 'Client/RelaxKonOS.Client.Desktop/RelaxKonOS.Client.Desktop.csproj' client RelaxKonOS "${catalog_publish_arguments[@]}"
  python3 "$PROJECT_ROOT/Tests/Client/verify-desktop-distribution.py" \
    --publish-dir "$BUNDLE/payload/linux/client" --rid "$RUNTIME" "${catalog_verify_arguments[@]}"
  dotnet run --project "$PROJECT_ROOT/Tests/ServerModules/RelaxKonOS.ServerModules.Tests.csproj" \
    --configuration "$CONFIGURATION" --no-launch-profile -- \
    --official-desktop-module-contracts "$BUNDLE/payload/linux/client/OfficialApps"
  complete_package client '"client":"payload/linux/client/RelaxKonOS"'
fi

if [[ $PACKAGE_KIND == all || $PACKAGE_KIND == server ]]; then
  new_package server
  publish_component 'RelaxKonOS.Server/RelaxKonOS.Server.csproj' server RelaxKonOS.Server
  publish_component 'RelaxKonOS.ServerModuleHost/RelaxKonOS.ServerModuleHost.csproj' server/module-host RelaxKonOS.ServerModuleHost
  publish_component 'RelaxKonOS.Guardian.Agent/RelaxKonOS.Guardian.Agent.csproj' guardian RelaxKonOS.Guardian.Agent
  publish_component 'RelaxKonOS.PrivilegedHelper/RelaxKonOS.PrivilegedHelper.csproj' privileged-helper RelaxKonOS.PrivilegedHelper
  mkdir -p "$BUNDLE/deployment"
  cp -- "$PROJECT_ROOT/deployment/verify-release-inventory.py" "$BUNDLE/deployment/verify-release-inventory.py"
  cp -a "$PROJECT_ROOT/deployment/bootstrap" "$BUNDLE/deployment/bootstrap"
  copy_linux_deployment_files "$PROJECT_ROOT/deployment/linux" "$BUNDLE/deployment/linux"
  cp -a "$PROJECT_ROOT/deployment/user" "$BUNDLE/deployment/user"
  (
    new_package database-module-publish
    database_project="$PROJECT_ROOT/ServerModules/RelaxKonOS.ServerModule.DatabaseObservation"
    dotnet publish "$database_project/RelaxKonOS.ServerModule.DatabaseObservation.csproj" \
      --configuration "$CONFIGURATION" --runtime "$RUNTIME" --self-contained false \
      --output "$BUNDLE" "-p:InformationalVersion=$VERSION"
    [[ -f "$BUNDLE/RelaxKonOS.ServerModule.DatabaseObservation.dll" ]]
    printf 'Databases module signing input: %s\n' "$BUNDLE"
  )
  (
    source_assembly="$BUNDLE/payload/linux/server/Modules/ApplicationDeployments/RelaxKonOS.ServerModule.ApplicationDeployments.dll"
    new_package application-deployments-module-publish
    cp -- "$source_assembly" "$BUNDLE/"
    printf 'Application Deployments module signing input: %s\n' "$BUNDLE"
  )
  if [[ -n $EXTERNAL_MODULES ]]; then
    for module in "${external_modules[@]}"; do
      if [[ $module != application-deployments && $module != database ]]; then (new_package "$module-module-publish"); fi
    done
    python3 "$SCRIPT_DIRECTORY/externalize-server-modules.py" "$BUNDLE/payload/linux/server" \
      "$OUTPUT_DIRECTORY/RelaxKonOS-$VERSION-$RUNTIME" "$EXTERNAL_MODULES" "$RUNTIME"
  fi
  complete_package server '"server":"payload/linux/server/RelaxKonOS.Server","guardian":"payload/linux/guardian/RelaxKonOS.Guardian.Agent","privilegedHelper":"payload/linux/privileged-helper/RelaxKonOS.PrivilegedHelper","launcher":"deployment/user/relaxkon"'
fi
