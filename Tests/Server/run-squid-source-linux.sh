#!/usr/bin/env bash
# Pass a Linux Server.Tests publish directory. Only the disposable container gets a Squid tree.
set -euo pipefail
publish=$(realpath -- "${1:?Linux Server.Tests publish directory required}")
test -f "$publish/RelaxKonOS.Server.Tests.dll"
docker run --rm --network none --read-only --user 0:0 --cap-drop ALL \
  --security-opt no-new-privileges --tmpfs /tmp:rw,nosuid,nodev,mode=1777 \
  --tmpfs /etc/squid:rw,nosuid,nodev,noexec,mode=0755 \
  --mount "type=bind,source=$publish,target=/tests,readonly" \
  -e DOTNET_EnableDiagnostics=0 --entrypoint /bin/sh mcr.microsoft.com/dotnet/aspnet:10.0 -ec '
    cd /etc/squid
    umask 022
    mkdir d
    printf "http_port 3128\ninclude /etc/squid/d/*.conf\n" > squid.conf
    printf "acl clients src 192.0.2.0/24\n" > d/b.conf
    printf "http_access deny all\n" > d/c.conf
    ln -s squid.conf linked.conf
    ln -s d linked-dir
    cp d/b.conf alias.conf
    ln alias.conf hardlink.conf
    cp squid.conf writable.conf
    chmod 0664 writable.conf
    mkfifo pipe.conf
    before=$(find . -printf "%p %i %s %m %T@ %C@\n" | sort)
    timeout 30 dotnet /tests/RelaxKonOS.Server.Tests.dll --squid-linux-source-only
    test "$before" = "$(find . -printf "%p %i %s %m %T@ %C@\n" | sort)"
  '
