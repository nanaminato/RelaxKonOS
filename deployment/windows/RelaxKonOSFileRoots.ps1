function Test-FullyQualifiedWindowsPath([string] $Path) {
    return (-not [string]::IsNullOrWhiteSpace($Path) -and $Path -match '^[a-zA-Z]:[\\/]|^\\\\')
}

function Get-WhitelistedFileRoots([string] $Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw '-FileAccess whitelist requires an existing -FileRootsFile JSON file.'
    }
    try {
        $json = [IO.File]::ReadAllText($Path, [Text.UTF8Encoding]::new($false,$true))
        # Windows PowerShell returns the array as one pipeline object.
        # PowerShell Core enumerates arrays unless explicitly told not to.
        if ($PSVersionTable.PSEdition -eq 'Desktop') {
            $roots = ConvertFrom-Json -InputObject $json -ErrorAction Stop
        } else {
            $roots = ConvertFrom-Json -InputObject $json -NoEnumerate -ErrorAction Stop
        }
    } catch {
        throw "Could not read FileRootsFile as a JSON array: $($_.Exception.Message)"
    }
    if ($roots -isnot [array] -or $roots.Count -eq 0) { throw 'The file-root whitelist must contain at least one path.' }
    foreach ($root in $roots) {
        if ($root -isnot [string] -or -not (Test-FullyQualifiedWindowsPath $root)) {
            throw "Whitelist path must be a fully qualified Windows or UNC path: $root"
        }
    }
    return @($roots | ForEach-Object { $_.Trim() } | Select-Object -Unique)
}
