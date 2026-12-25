# Build fresh packages and check the installed editors with a temporary Windows file service.
[CmdletBinding()]
param(
    [string]$OutputDirectory = "artifacts/editor-check-$([guid]::NewGuid().ToString('N'))"
)
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Windows desktop required.' }
function Invoke-EditorCheckDotnet([string[]]$CommandArguments) {
    & dotnet @CommandArguments
    if ($LASTEXITCODE -ne 0) { throw "Editor check failed (exit $LASTEXITCODE)." }
}
Push-Location -LiteralPath (Join-Path $PSScriptRoot '../..')
try {
    if (Test-Path -LiteralPath $OutputDirectory) { throw "Choose a new directory for the packages." }
    $outDir = (New-Item -Path $OutputDirectory -ItemType Directory).FullName
    $preview = 'Tests/Client/RelaxKonOS.WindowPreviews.Tests'
    $server = 'Tests/Server/RelaxKonOS.Server.Tests'
    Invoke-EditorCheckDotnet @('build', $preview, '-c', 'Release', '-v:q', '-m:4')
    Invoke-EditorCheckDotnet @('build', $server, '-c', 'Debug', '-v:q', '-m:4')
    foreach ($app in @('Notepad', 'CodeEditor', 'Git')) {
        $file = Join-Path $outDir ("relaxkonos." + $app.ToLowerInvariant() + ".roapp")
        Invoke-EditorCheckDotnet @('run', '--project', 'Tools/RelaxKonOS.DevCli', '-c', 'Release', '--',
            'pack', "Applications/RelaxKonOS.App.$app", '--configuration', 'Release', '--output', $file)
        $digest = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        Set-Content -LiteralPath ($file + '.sha256') -Value $digest -Encoding ascii
        Write-Output "$app SHA-256 $digest"
    }
    Invoke-EditorCheckDotnet @("$server/bin/Debug/net10.0/RelaxKonOS.Server.Tests.dll", '--installed-editor-loopback', $outDir)
}
finally { Pop-Location }
