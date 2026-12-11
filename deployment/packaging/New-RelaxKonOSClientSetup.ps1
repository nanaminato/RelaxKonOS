[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+(\.\d+){1,3}$')] [string] $Version,
    [Parameter(Mandatory)] [string] $RelaxPackCli,
    [Parameter(Mandatory)] [string] $RelaxPackEngine,
    [ValidateSet('win-x64', 'win-arm64')] [string] $Runtime = 'win-x64',
    [string] $OutputDirectory = 'artifacts',
    [string] $PublishDirectory,
    [string] $ContractCheckAssembly,
    [string] $OfficialDesktopCatalogUri,
    [string] $SignTool,
    [string] $CertificateThumbprint,
    [string] $TimestampUri,
    [switch] $FrameworkDependent,
    [switch] $SkipSigning
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'RelaxPack Setup packaging requires Windows.' }
if (-not $SkipSigning -and (-not $SignTool -or -not $CertificateThumbprint)) {
    throw 'Specify SignTool and CertificateThumbprint, or use SkipSigning for validation.'
}
if ($SkipSigning -and ($SignTool -or $CertificateThumbprint -or $TimestampUri)) {
    throw 'Do not pass signing options with SkipSigning.'
}

function Invoke-RelaxPack {
    param([string[]] $Arguments)
    $result = if ([IO.Path]::GetExtension($cli) -eq '.dll') {
        & dotnet $cli @Arguments
    } else {
        & $cli @Arguments
    }
    if ($LASTEXITCODE -ne 0) { throw "RelaxPack $($Arguments[0]) failed ($LASTEXITCODE)." }
    $result | ConvertFrom-Json
}

$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$cli = (Resolve-Path -LiteralPath $RelaxPackCli).Path
$engine = (Resolve-Path -LiteralPath $RelaxPackEngine).Path
$architecture = $Runtime.Substring(4)
$productId = "RelaxKon.RelaxKonOS.Client.$architecture"
$setupSuffix = if ($FrameworkDependent) { 'net10-required-setup' } else { 'setup' }
$output = [IO.Path]::GetFullPath((Join-Path $OutputDirectory "RelaxKonOS-$Version-$Runtime-$setupSuffix"))
if (Test-Path -LiteralPath $output) { throw "Setup output already exists: $output" }
$engineFile = [IO.File]::OpenRead($engine)
try {
    $reader = [IO.BinaryReader]::new($engineFile)
    $engineFile.Position = 0x3c
    $engineFile.Position = $reader.ReadUInt32()
    $expectedMachine = if ($architecture -eq 'arm64') { 0xaa64 } else { 0x8664 }
    if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $expectedMachine) {
        throw "RelaxPack Bootstrapper must target $Runtime."
    }
} finally {
    $engineFile.Dispose()
}

$existingPublish = if ($PublishDirectory) { (Resolve-Path -LiteralPath $PublishDirectory).Path }
$workspace = if ($existingPublish) {
    $parent = Split-Path -Parent $existingPublish
    [IO.Directory]::CreateDirectory((Join-Path $parent ('relaxkonos-setup-' + [guid]::NewGuid().ToString('N'))))
} else {
    [IO.Directory]::CreateTempSubdirectory('relaxkonos-setup-')
}
try {
    $publishArguments = @()
    $verifyArguments = @()
    if ($OfficialDesktopCatalogUri) {
        $publishArguments = @("-p:OfficialDesktopCatalogUri=$OfficialDesktopCatalogUri")
        $verifyArguments = @('--catalog-uri', $OfficialDesktopCatalogUri)
    }
    $publish = if ($existingPublish) { $existingPublish } else {
        Join-Path $workspace.FullName 'publish'
    }
    if (-not $PublishDirectory) {
        $desktop = Join-Path $repo 'Client/RelaxKonOS.Client.Desktop/RelaxKonOS.Client.Desktop.csproj'
        $deploymentMode = if ($FrameworkDependent) { '--no-self-contained' } else { '--self-contained' }
        & dotnet publish $desktop -c Release -r $Runtime $deploymentMode -o $publish -m:1 @publishArguments | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }
    }
    & python (Join-Path $repo 'Tests/Client/verify-desktop-distribution.py') --publish-dir $publish --rid $Runtime @verifyArguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Published desktop distribution validation failed.' }
    $runtimeRequirements = @(Invoke-RelaxPack -Arguments @('inspect', '--runtime-requirements', (Join-Path $publish 'RelaxKonOS.exe')) |
        Where-Object { $null -ne $_ })
    $hasEmbeddedRuntime = Test-Path -LiteralPath (Join-Path $publish 'coreclr.dll')
    if ($FrameworkDependent) {
        if ($hasEmbeddedRuntime -or $runtimeRequirements.Count -eq 0 -or
            @($runtimeRequirements | Where-Object { $_.architecture -ne $architecture -or $_.minimumVersion -notlike '10.*' }).Count -gt 0) {
            throw "Provide a framework-dependent $Runtime publish targeting .NET 10."
        }
    } elseif (-not $hasEmbeddedRuntime -or $runtimeRequirements.Count -gt 0) {
        throw 'Provide a self-contained publish, or set FrameworkDependent.'
    }
    if ($ContractCheckAssembly) {
        $contractCheck = (Resolve-Path -LiteralPath $ContractCheckAssembly).Path
    } else {
        $contractProject = Join-Path $repo 'Tests/ServerModules/RelaxKonOS.ServerModules.Tests.csproj'
        & dotnet build $contractProject -c Release -m:1 | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Desktop module contract test build failed.' }
        $contractCheck = Join-Path (Split-Path -Parent $contractProject) 'bin/Release/net10.0/RelaxKonOS.ServerModules.Tests.dll'
    }
    & dotnet $contractCheck --official-desktop-module-contracts (Join-Path $publish 'OfficialApps') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Published desktop archives do not satisfy the bundled server module contracts.' }

    $metadata = $workspace.CreateSubdirectory('metadata').FullName
    [IO.File]::WriteAllText((Join-Path $metadata 'relaxpack-install.txt'), 'RelaxPack')
    Copy-Item -LiteralPath (Join-Path $repo 'Client/RelaxKonOS.Client/Assets/RelaxKonOS-client-icon.ico') -Destination (Join-Path $workspace.FullName 'setup.ico')
    $project = Join-Path $workspace.FullName 'relaxpack.json'
    $recipe = @{
        schemaVersion = 1
        product = @{ id = $productId; name = 'RelaxKonOS'; version = $Version; publisher = 'RelaxKon' }
        icon = 'setup.ico'
        compression = 'solidBrotliDedup'
        sources = @(
            @{
                directory = [IO.Path]::GetRelativePath($workspace.FullName, $publish)
                exclude = @('**/*.pdb', 'data-location.txt', 'relaxpack-install.txt')
            },
            @{ directory = 'metadata' }
        )
        registerInstalledApp = $true
        installedAppIcon = 'RelaxKonOS.exe'
        launchAfterInstall = 'RelaxKonOS.exe'
        shortcuts = @(@{ name = 'RelaxKonOS'; location = 'startMenu'; target = 'RelaxKonOS.exe' })
    }
    if ($FrameworkDependent) { $recipe.runtimeRequirements = $runtimeRequirements }
    $recipe | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $project -Encoding utf8
    $null = Invoke-RelaxPack -Arguments @('validate', $project)
    $signing = @()
    if (-not $SkipSigning) {
        $signing = @('--sign-tool', (Resolve-Path -LiteralPath $SignTool).Path, '--certificate', $CertificateThumbprint)
        if ($TimestampUri) { $signing += @('--timestamp', $TimestampUri) }
    }
    $result = Invoke-RelaxPack -Arguments (@('compile', $project, $engine, $output) + $signing)
    $setup = @($result.artifactDetails | Where-Object { $_.path -like '*-Setup.exe' })
    if ($setup.Count -ne 1) { throw 'RelaxPack did not return one Setup artifact.' }
    $null = Invoke-RelaxPack -Arguments @('inspect', '--package', $setup[0].path, '--sha256', $setup[0].sha256)
    if (-not $SkipSigning) {
        & $signing[1] verify /pa $setup[0].path | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Setup Authenticode verification failed.' }
    }
    $setup[0]
} finally {
    # This DirectoryInfo refers only to the private directory created above.
    $workspace.Delete($true)
}
