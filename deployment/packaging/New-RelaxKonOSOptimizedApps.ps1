[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $DevCli,
    [Parameter(Mandatory)] [string] $HostPublishDirectory,
    [Parameter(Mandatory)] [string] $ArchiveDirectory,
    [Parameter(Mandatory)] [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$cli = (Resolve-Path -LiteralPath $DevCli).Path
$publish = (Resolve-Path -LiteralPath $HostPublishDirectory).Path
$archives = (Resolve-Path -LiteralPath $ArchiveDirectory).Path
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Choose a new output directory: $output" }
$inputs = @(Get-ChildItem -LiteralPath $archives -File -Filter '*.roapp')
if ($inputs.Count -eq 0) { throw 'No .roapp archives were found.' }
$staging = [IO.Directory]::CreateDirectory($output + '.' + [guid]::NewGuid().ToString('N') + '.tmp')

try {
    $report = foreach ($inputArchive in $inputs) {
        $zip = [IO.Compression.ZipFile]::OpenRead($inputArchive.FullName)
        try {
            $reader = [IO.StreamReader]::new($zip.GetEntry('manifest.json').Open())
            try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json }
            finally { $reader.Dispose() }
        }
        finally { $zip.Dispose() }
        if ($manifest.id -cne $inputArchive.BaseName) { throw "The application ID differs from $($inputArchive.Name)." }
        $version = [version]$manifest.version
        $next = [version]::new($version.Major, $version.Minor, ($version.Build + 1)).ToString()
        $candidate = Join-Path $staging.FullName $inputArchive.Name
        & dotnet $cli optimize-roapp $inputArchive.FullName --host $publish --version $next --output $candidate | Out-Host
        if ($LASTEXITCODE) { throw "Optimization failed for $($manifest.id)." }
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $candidate).Hash.ToLowerInvariant()
        Set-Content -LiteralPath ($candidate + '.sha256') -Value $hash -Encoding utf8
        [pscustomobject]@{
            appId = $manifest.id
            originalVersion = $manifest.version
            optimizedVersion = $next
            originalBytes = $inputArchive.Length
            optimizedBytes = (Get-Item -LiteralPath $candidate).Length
            sha256 = $hash
        }
    }
    ConvertTo-Json -InputObject @($report) -Depth 4 | Set-Content -LiteralPath (Join-Path $staging.FullName 'sizes.json') -Encoding utf8
    [IO.Directory]::Move($staging.FullName, $output)
}
finally {
    if ($staging.Exists -and [IO.Directory]::Exists($staging.FullName)) { $staging.Delete($true) }
}
