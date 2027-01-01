#requires -Version 7.4
# Local disposable Docker Desktop fixtures. The probe reads the actual Engine catalog.
$ErrorActionPreference = 'Stop'
$probe = Join-Path $PSScriptRoot '../Server/RelaxKonOS.Server.Tests/bin/Debug/net10.0/RelaxKonOS.Server.Tests.exe'
if (!(Test-Path -LiteralPath $probe) -or !$IsWindows -or $env:DOCKER_HOST -or $env:DOCKER_CONTEXT -or
    (docker context show) -cne 'desktop-linux' -or
    (docker context inspect desktop-linux --format '{{.Endpoints.docker.Host}}') -cne 'npipe:////./pipe/dockerDesktopLinuxEngine') {
    throw 'Build Debug tests first and select the local Docker Desktop Linux Engine.'
}
# A single loopback-only binding. The container runs sleep, never a database.
$tag = 'rk-port-' + [guid]::NewGuid().ToString('N')
$id = docker run --pull never --rm --detach --network bridge --name $tag --publish 127.0.0.1::5432 --entrypoint sleep postgres:18-bookworm 180
if ($LASTEXITCODE -or $id -cnotmatch '^[a-f0-9]{64}$') { throw 'Cannot start port fixture.' }
try {
    $binding = docker port $id 5432/tcp
    if ($LASTEXITCODE -or $binding -cnotmatch '^127[.]0[.]0[.]1:([0-9]+)$') { throw 'Unexpected port mapping.' }
    & $probe --docker-bindings-live $id $Matches[1]
    if ($LASTEXITCODE) { throw 'Live Docker binding check failed.' }
} finally {
    docker stop --time 5 $id | Out-Null
    if ($LASTEXITCODE) { throw "Check disposable fixture $tag" }
    $remaining = docker ps -aq --no-trunc --filter "name=$tag"
    if ($LASTEXITCODE -or $remaining) { throw "Check disposable fixture $tag" }
    Write-Output "PASS no remaining fixture $tag"
}
