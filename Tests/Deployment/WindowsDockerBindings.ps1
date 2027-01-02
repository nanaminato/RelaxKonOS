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
$network = $null
$peer = $null
try {
    $base = 'sha256:a7dbc319b1438115a207e11930dc4bb3e643dcb3ec0bdd694bb36cd8fad289ec'
    if ((docker image inspect busybox:1.37 --format '{{.Id}}') -cne $base) { throw 'Expected cached BusyBox 1.37' }
    $network = docker network create --internal "$tag-net"
    if ($LASTEXITCODE -or $network -cnotmatch '^[a-f0-9]{64}$') { throw 'Cannot create internal network' }
    $peer = docker run --pull never --rm --detach --network "$tag-net" --read-only --cap-drop ALL --user 65534:65534 --name "$tag-peer" $base sleep 180
    if ($LASTEXITCODE -or $peer -cnotmatch '^[a-f0-9]{64}$') { throw 'Cannot start binding-free fixture' }
    if ((docker inspect --format '{{.State.Running}} {{len .NetworkSettings.Ports}}' $peer) -cne 'true 0') {
        throw 'Expected running neighbor without ports'
    }
    Write-Output 'PASS isolated running neighbor without published ports.'
    $binding = docker port $id 5432/tcp
    if ($LASTEXITCODE -or $binding -cnotmatch '^127[.]0[.]0[.]1:([0-9]+)$') { throw 'Unexpected port mapping.' }
    & $probe --docker-bindings-live $id $Matches[1]
    if ($LASTEXITCODE) { throw 'Live Docker binding check failed.' }
} finally {
    if ($peer -cmatch '^[a-f0-9]{64}$') {
        docker stop --time 1 $peer | Out-Null
        if ($LASTEXITCODE) { Write-Error 'Check neighbor cleanup' -ErrorAction Continue }
    }
    if ($network -cmatch '^[a-f0-9]{64}$') {
        docker network rm $network | Out-Null
        if ($LASTEXITCODE) { Write-Error 'Check fixture network cleanup' -ErrorAction Continue }
    }
    docker stop --time 5 $id | Out-Null
    if ($LASTEXITCODE) { throw "Check disposable fixture $tag" }
    $remaining = docker ps -aq --no-trunc --filter "name=$tag"
    if ($LASTEXITCODE -or $remaining) { throw "Check disposable fixture $tag" }
    $remainingNetworks = docker network ls -q --filter "name=$tag"
    if ($LASTEXITCODE -or $remainingNetworks) { throw "Check disposable network $tag" }
    Write-Output "PASS no remaining fixture or network $tag"
}
