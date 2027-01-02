param([Parameter(Mandatory)][string] $Runner)
$ErrorActionPreference = 'Stop'
$binary = 'C:/Program Files/Docker/cli-plugins/docker-compose.exe'
$digest = '15E40BC3EBA1DE5B0C823A8D4C0CAE3022DA5DB9AC5E74ACBF6F1B63602E1A85'
$base = 'sha256:a7dbc319b1438115a207e11930dc4bb3e643dcb3ec0bdd694bb36cd8fad289ec'
if ((Get-FileHash $binary).Hash -ne $digest) { throw 'Unexpected Compose binary' }
function Invoke-FixtureDocker {
    & docker --context desktop-linux @args
    if ($LASTEXITCODE) { throw "Docker failed: $($args[0])" }
}
if ((Invoke-FixtureDocker context inspect desktop-linux --format '{{.Endpoints.docker.Host}}') -ne 'npipe:////./pipe/dockerDesktopLinuxEngine' -or
    (Invoke-FixtureDocker image inspect busybox:1.37 --format '{{.Id}}') -ne $base) { throw 'Expected local Desktop and cached BusyBox 1.37' }
$token = [guid]::NewGuid().ToString('N')
$project = "rkcheck$token"
$image = "${project}:local"
$label = "label=com.docker.compose.project=$project"
$path = Join-Path (Split-Path -Parent (Resolve-Path $Runner)) "$project.yml"
Set-Content -LiteralPath $path -Value "services:`n  probe:`n    image: $image" -Encoding utf8NoBOM
$compose = @('compose','--project-name',$project,'--file',$path)
$seed = $null
$created = $false
$started = $false
try {
    $seed = Invoke-FixtureDocker create --network none --user 65534:65534 $base /bin/sleep 300
    if ($seed -notmatch '^[a-f0-9]{64}$') { throw 'Invalid fixture ID' }
    $id = Invoke-FixtureDocker commit $seed $image
    $created = $true
    Invoke-FixtureDocker rm $seed
    $seed = $null
    $started = $true
    Invoke-FixtureDocker @compose up --detach --no-build --pull never --wait
    $original = Invoke-FixtureDocker @compose ps --quiet --no-trunc probe
    if ($original -notmatch '^[a-f0-9]{64}$') { throw 'No original probe' }
    dotnet $Runner --reviewed-compose-live $token $original $binary $digest
    if ($LASTEXITCODE) { throw 'Live Compose test failed' }
    $replacement = Invoke-FixtureDocker @compose ps --quiet --no-trunc probe
    if ($replacement -notmatch '^[a-f0-9]{64}$' -or $replacement -eq $original -or
        (Invoke-FixtureDocker inspect --format '{{.Image}} {{.State.Running}}' $replacement) -ne "$id true" -or
        (Invoke-FixtureDocker exec $replacement printenv RK_CHECK) -ne 'reviewed') { throw 'Independent check failed' }
    Write-Output 'PASS CLI observed replacement running the test image with reviewed environment.'
}
finally {
    try {
        if ($started) { Invoke-FixtureDocker @compose down --timeout 2 }
    }
    finally {
        if ($seed -match '^[a-f0-9]{64}$') { Invoke-FixtureDocker rm $seed }
        if ($created -and (Invoke-FixtureDocker image inspect $image --format '{{.Id}}') -eq $id) {
            Invoke-FixtureDocker image rm $image
        }
    }
    if ((Invoke-FixtureDocker ps -aq --filter $label) -or (Invoke-FixtureDocker network ls -q --filter $label) -or
        (Invoke-FixtureDocker image ls -q $image)) { throw 'Fixture cleanup failed' }
    Write-Output 'PASS temporary project, network, seed and image removed.'
}
