# Real temporary files, simulated ACLs. No service changes or elevated filesystem writes.
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $repo 'deployment/windows/RelaxKonOSDeploymentVerification.ps1')
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $repo 'deployment/windows/Install-RelaxKonOSServices.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Invalid service installer.' }
$publish = $ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Publish-GuardianProgram'}, $false)
. ([scriptblock]::Create($publish.Extent.Text))
$acl = [Security.AccessControl.DirectorySecurity]::new()
$acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
function Get-Acl { [CmdletBinding()]param($LiteralPath) $acl }
function Set-Acl { [CmdletBinding()]param($LiteralPath, $AclObject) }
function Reject-Program([scriptblock] $Action, [string] $Expected) {
    try { & $Action } catch { if ($_.Exception.Message -like "*$Expected*") { return }; throw }
    throw "Missing rejection for $Expected"
}
$root = Join-Path $repo ('.tmp\guardian-program-' + [guid]::NewGuid().ToString('N'))
$source = Join-Path $root 'versions\1.0\guardian'
$binary = Join-Path $source 'RelaxKonOS.Guardian.Agent.exe'
$library = Join-Path $source 'Agent.dll'
$extra = Join-Path $source 'sub'
[IO.Directory]::CreateDirectory($source) | Out-Null
try {
    [IO.File]::WriteAllText($binary, 'host')
    [IO.File]::WriteAllText($library, 'library')
    foreach ($bad in @('..','CON','item.','../outside','0\bad','x:y')) {
        Reject-Program { Publish-GuardianProgram $root $bad $source $acl } 'Invalid Guardian version'
    }
    $exe = Publish-GuardianProgram $root '1.0' $source $acl
    if ($exe -ne (Join-Path $root 'guardian-service\1.0\RelaxKonOS.Guardian.Agent.exe')) { throw 'Wrong path' }
    $held = [IO.File]::Open($exe, 'Open', 'Read', 'Read')
    try {
        if ((Publish-GuardianProgram $root '1.0' $source $acl) -ne $exe) { throw 'Broken reuse' }
        [IO.File]::WriteAllText($library, 'different')
        Reject-Program { Publish-GuardianProgram $root '1.0' $source $acl } 'file mismatch'
        [IO.File]::WriteAllText($library, 'library')
        [IO.Directory]::CreateDirectory($extra) | Out-Null
        Reject-Program { Publish-GuardianProgram $root '1.1' $source $acl } 'flat Guardian'
        [IO.Directory]::Delete($extra, $false)
        if ([IO.Directory]::GetFileSystemEntries((Join-Path $root 'guardian-service')).Length -ne 1) { throw 'Staging remained' }
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            [Security.Principal.SecurityIdentifier]::new('S-1-1-0'), 'Modify', 'Allow'))
        Reject-Program { Publish-GuardianProgram $root '1.0' $source $acl } 'Untrusted Guardian access'
    } finally { $held.Dispose() }
    Write-Output 'PASS independent Guardian publication, locked reuse, drift rejection, ACL and staging checks.'
} finally {
    $prefix = [IO.Path]::GetFullPath((Join-Path $repo '.tmp\guardian-program-'))
    if (-not [IO.Path]::GetFullPath($root).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
        (Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe fixture' }
    Remove-Item -LiteralPath $root -Recurse -Force
}
