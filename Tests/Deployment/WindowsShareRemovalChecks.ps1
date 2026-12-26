# Run the path guard alone. No share or service is changed.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$file = Join-Path $PSScriptRoot '..\..\deployment\bootstrap\Uninstall-RelaxKonOS.ps1'
$text = [IO.File]::ReadAllText($file)
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($file, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Uninstaller parse failed.' }
$start = $text.IndexOf("if (-not ('RelaxKonOS.UninstallDirectory' -as [type]))")
$end = $text.IndexOf('function Get-PhysicalDirectory', $start)
. ([scriptblock]::Create($text.Substring($start, $end - $start)))
$guard = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $node.Name -eq 'Assert-SharedFoldersDetached' }, $true)
. ([scriptblock]::Create($guard.Extent.Text))
function Get-SharedFolderPaths {
    if ($Mode -ne 'windowsSystem' -or $script:fail) { throw 'unexpected inventory' }
    $script:folders
}
function Assert-Refusal([string]$Code) {
    try { Assert-SharedFoldersDetached @($program,$data); throw 'Reference accepted.' }
    catch { if ($_.Exception.Message -cne $Code) { throw } }
}
$root = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('rk-folders-' + [guid]::NewGuid().ToString('N')))
$program = Join-Path $root.FullName 'program'
$data = Join-Path $root.FullName 'data'
$inside = Join-Path $data 'child'
$outside = Join-Path $root.FullName 'database'
$link = Join-Path $outside 'alias'
try {
    foreach ($path in $program,$data,$inside,$outside) { $null = New-Item -ItemType Directory -Path $path }
    $null = New-Item -ItemType Junction -Path $link -Target $inside
    $Mode = 'windowsSystem'
    $script:fail = $false
    $script:folders = @($outside)
    Assert-SharedFoldersDetached @($program,$data)
    $script:folders = @($inside)
    Assert-SharedFoldersDetached @($program)
    foreach ($shared in $program,$data,$root.FullName,$inside,$link,$inside.ToUpperInvariant()) {
        $script:folders = @($outside,$shared)
        Assert-Refusal 'deployment.smb_path_in_use'
    }
    foreach ($shared in 'relative', '\\invalid\folder', (Join-Path $root.FullName 'unknown')) {
        $script:folders = @($shared)
        Assert-Refusal 'deployment.smb_references_unknown'
    }
    $script:fail = $true
    Assert-Refusal 'deployment.smb_references_unknown'
    $Mode = 'windowsUser'
    Assert-SharedFoldersDetached @($program,$data)
    Write-Output 'PASS Windows SMB parent, child, same path, junction, retain, unrelated, unknown and personal scope.'
} finally {
    foreach ($path in $link,$inside,$data,$outside,$program,$root.FullName) {
        if ([IO.Directory]::Exists($path)) { [IO.Directory]::Delete($path,$false) }
    }
}
