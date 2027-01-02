# Run after a Debug build of RelaxKonOS.Server.Tests. Only loopback is available.
$ErrorActionPreference = 'Stop'
$runner = (Resolve-Path "$PSScriptRoot/RelaxKonOS.Server.Tests/bin/Debug/net10.0").Path
$tools = (Resolve-Path "$PSScriptRoot/../../.codex-scratch/pebble-live").Path
$checks = (Resolve-Path "$PSScriptRoot/RelaxKonOS.Server.Tests").Path
docker run --rm --pull never --network none --read-only --user 1656:1656 --cap-drop ALL `
    --security-opt no-new-privileges --tmpfs /tmp:rw,exec,nosuid,nodev,mode=1777 -e HOME=/tmp `
    -v "${runner}:/test:ro" -v "${tools}/pebble:/ca:ro" -v "${tools}/pebble-challtestsrv:/dns:ro" `
    -v "${checks}/run-acme-live.sh:/fixture.sh:ro" -v "${checks}/acme-response-loss-relay.py:/relay.py:ro" `
    --entrypoint /bin/sh rk-stateless-local:1012-agent -ec ('
umask 077
cd /tmp
cp /ca pebble
cp /dns pebble-challtestsrv
echo "4e35cad137f20f62a8e71fd104b98417daa592e901bb01ab4227074ee1990e3c  pebble" | sha256sum -c -
echo "00ec0f9680d5eecb23cb4073868a547db635775a52ba14e0392ed15c8004f1ed  pebble-challtestsrv" | sha256sum -c -
chmod 700 pebble pebble-challtestsrv
tr -d "\r" </fixture.sh >run-acme-live.sh
cp /relay.py acme-response-loss-relay.py
exec sh /tmp/run-acme-live.sh docker-none /test/RelaxKonOS.Server.Tests.dll /tmp/pebble /tmp/pebble-challtestsrv
'.Replace("`r", ""))
if ($LASTEXITCODE) { throw "Isolated ACME acceptance failed ($LASTEXITCODE)." }
