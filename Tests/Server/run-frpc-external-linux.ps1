# Run from the repository root after building the Server test project.
$ErrorActionPreference = 'Stop'
$runner=(Resolve-Path Tests/Server/RelaxKonOS.Server.Tests/bin/Debug/net10.0).Path
$archive=(Resolve-Path .codex-scratch/frp-live/frp.tar.gz).Path
docker run --rm --pull never --network none --read-only --user 1656:1656 --cap-drop ALL --security-opt no-new-privileges --tmpfs /tmp:rw,exec,nosuid,nodev,mode=1777 -e HOME=/tmp -v "${runner}:/test:ro" -v "${archive}:/frp.tar.gz:ro" --entrypoint /bin/sh rk-stateless-local:1012-agent -ec ('
umask 077
cd /tmp
echo "84f27e39f11169f7adcef8e8b70c9329de17747b1f14dad9fb95eef5682ea716  /frp.tar.gz" | sha256sum -c -
tar -xzf /frp.tar.gz frp_0.71.0_linux_amd64/frpc frp_0.71.0_linux_amd64/frps
cd frp_0.71.0_linux_amd64
sha256sum frpc frps
./frpc --version
./frps --version
exec dotnet /test/RelaxKonOS.Server.Tests.dll --frpc-external-isolated
'.Replace("`r", ""))
if ($LASTEXITCODE) { throw "FRPC live checks failed ($LASTEXITCODE)" }
