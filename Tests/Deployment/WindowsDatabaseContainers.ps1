#requires -Version 7.4
# Local disposable Docker Desktop fixtures. The probe reads the actual Engine catalog.
$ErrorActionPreference = 'Stop'
$probe = Join-Path $PSScriptRoot '../Server/RelaxKonOS.Server.Tests/bin/Debug/net10.0/RelaxKonOS.Server.Tests.exe'
if (!(Test-Path -LiteralPath $probe) -or !$IsWindows -or $env:DOCKER_HOST -or $env:DOCKER_CONTEXT -or
    (docker context show) -cne 'desktop-linux' -or
    (docker context inspect desktop-linux --format '{{.Endpoints.docker.Host}}') -cne 'npipe:////./pipe/dockerDesktopLinuxEngine') {
    throw 'Build Debug tests first and select the local Docker Desktop Linux Engine.'
}
$tag = [guid]::NewGuid().ToString('N')
$created = @()
$prior = $env:POSTGRES_PASSWORD, $env:MYSQL_ROOT_PASSWORD
try {
    $env:POSTGRES_PASSWORD = [guid]::NewGuid().ToString('N')
    $env:MYSQL_ROOT_PASSWORD = [guid]::NewGuid().ToString('N')
    foreach ($image in 'postgres:18-bookworm', 'mysql:8.4') {
        $pg = $image.StartsWith('postgres:')
        $name = if ($pg) { "rk-pg-$tag" } else { "rk-my-$tag" }
        $key = if ($pg) { 'POSTGRES_PASSWORD' } else { 'MYSQL_ROOT_PASSWORD' }
        $id = docker run --pull never --rm --detach --network none --name $name --env $key $image
        if ($LASTEXITCODE -or $id -cnotmatch '^[a-f0-9]{64}$') { throw "Cannot start $image" }
        $created += $id
        $ready = $false
        for ($i = 0; $i -lt 90; $i++) {
            if ($pg) {
                $version = docker exec $id sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" psql -h 127.0.0.1 -U postgres -Atc "SHOW server_version"' 2>$null
            } else {
                $version = docker exec $id sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql --protocol=tcp -h 127.0.0.1 -uroot -Nse "SELECT VERSION()"' 2>$null
            }
            if (!$LASTEXITCODE -and $version -match '^\d+\.\d+') { $ready = $true; break }
            Start-Sleep -Seconds 1
        }
        if (!$ready) { throw "Readiness failed for $image" }
        Write-Output "PASS $name $image SQL version $version"
    }
    & $probe --database-containers-live "rk-pg-$tag" "rk-my-$tag"
    if ($LASTEXITCODE) { throw 'Candidate discovery failed.' }
} finally {
    $env:POSTGRES_PASSWORD, $env:MYSQL_ROOT_PASSWORD = $prior
    foreach ($id in $created) {
        docker stop --time 20 $id | Out-Null
        if ($LASTEXITCODE) { Write-Error "Check fixture $id" -ErrorAction Continue }
    }
    $remaining = docker ps -aq --no-trunc --filter "name=$tag"
    if ($LASTEXITCODE -or $remaining) { throw "Check disposable SQL fixtures $tag" }
    Write-Output "PASS no remaining fixtures $tag"
}
