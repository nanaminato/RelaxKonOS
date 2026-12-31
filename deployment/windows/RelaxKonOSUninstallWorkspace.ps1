# This process owns one coordinator copy. EOF also occurs when the bootstrap
# exits without running its finally block. Never search for other workspaces.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('windowsUser','windowsSystem')][string]$Mode,
    [Parameter(Mandatory)][ValidatePattern('^RelaxKonOS-Uninstall-[a-f0-9]{32}$')][string]$Name,
    [Parameter(Mandatory)][string]$Source
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'RelaxKonOSDatabaseRecovery.ps1')
$account = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if ($account.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -ne ($Mode -eq 'windowsSystem')) {
    throw 'Unexpected coordinator scope.'
}
$parent = if ($Mode -eq 'windowsSystem') { [Environment]::GetFolderPath('ProgramFiles') }
          else { [Environment]::GetFolderPath('LocalApplicationData') }
$work = Join-Path $parent $Name
$locks = [Collections.Generic.Stack[IDisposable]]::new()
$copies = @{}
function Copy-CoordinatorPayload {
    $sourceLocks = [Collections.Generic.Stack[IDisposable]]::new()
    try {
        Lock-ConfigurationParents (Join-Path $Source 'RelaxKonOS.Server.exe') $sourceLocks
        foreach ($path in [IO.Directory]::GetFiles($Source)) {
            $leaf = [IO.Path]::GetFileName($path)
            if ($leaf -notlike '*.dll' -and $leaf -notin @('RelaxKonOS.Server.exe','RelaxKonOS.Server.deps.json','RelaxKonOS.Server.runtimeconfig.json')) { continue }
            $sourceFile = [RelaxKonOS.StoppedDatabases]::OpenDocument($path)
            if (!$sourceFile) { throw 'Coordinator file disappeared.' }
            try {
                $destination = Join-Path $work $leaf
                $output = [IO.File]::Open($destination,'CreateNew','ReadWrite','None')
                try {
                    $item = @{ Stamp = [RelaxKonOS.StoppedDatabases]::WorkspaceStamp($output.SafeFileHandle,$false)
                        Path = $destination; Held = $null; Digest = $null }
                    $copies.Add($leaf,$item)
                    $item.Digest = [RelaxKonOS.StoppedDatabases]::CopyWorkspaceFile($sourceFile,$output)
                } finally { $output.Dispose() }
                $item.Held = [RelaxKonOS.StoppedDatabases]::OpenVerifiedRecord($destination,$item.Digest)
                if ([RelaxKonOS.StoppedDatabases]::WorkspaceStamp($item.Held.SafeFileHandle,$false) -cne $item.Stamp) {
                    throw 'Coordinator copy changed.'
                }
            } finally { $sourceFile.Dispose() }
        }
        foreach ($leaf in 'RelaxKonOS.Server.exe','RelaxKonOS.Server.deps.json','RelaxKonOS.Server.runtimeconfig.json','RelaxKonOS.Server.dll') {
            if (!$copies.ContainsKey($leaf)) { throw 'Incomplete coordinator payload.' }
        }
        if ([IO.Directory]::GetFileSystemEntries($work).Length -ne $copies.Count) { throw 'Unexpected coordinator files.' }
    } finally { while ($sourceLocks.Count) { $sourceLocks.Pop().Dispose() } }
}

function Remove-CoordinatorCopies {
    foreach ($item in $copies.Values) {
        if ($item.Held) { $item.Held.Dispose() }
    }
    # After a lost pipe the coordinator may still have mapped assemblies.
    # Only retry sharing violations and mappings that have not yet closed.
    # A single long-lived mapping must not prevent unrelated copies from
    # being verified and removed. All retries share one monotonic deadline.
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $pending = @($copies.Values)
    $failure = $null
    while ($pending.Count) {
        $retry = [Collections.Generic.List[object]]::new()
        foreach ($item in $pending) {
            try {
                $file = [RelaxKonOS.StoppedDatabases]::OpenRemovalDocument($item.Path)
                try {
                    if ([RelaxKonOS.StoppedDatabases]::WorkspaceStamp($file.SafeFileHandle,$false) -cne $item.Stamp -or
                        ($item.Digest -and [RelaxKonOS.StoppedDatabases]::Digest($file) -cne $item.Digest)) {
                        throw 'Refusing to remove a changed coordinator copy.'
                    }
                    [RelaxKonOS.StoppedDatabases]::DeleteOnClose($file)
                } finally { $file.Dispose() }
            } catch {
                $errorCode = $_.Exception.GetBaseException()
                if ($errorCode -is [ComponentModel.Win32Exception] -and $errorCode.NativeErrorCode -in 5,32,1224 -and
                    $timer.Elapsed.TotalSeconds -lt 30) {
                    $retry.Add($item)
                } elseif (!$failure) { $failure = $_ }
            }
        }
        $pending = $retry
        if ($pending.Count) { Start-Sleep -Milliseconds 150 }
    }
    if ($failure) { throw $failure }
}

try {
    Lock-ConfigurationParents $work $locks
    [RelaxKonOS.StoppedDatabases]::CreateWorkspace($work)
    $folder = [RelaxKonOS.StoppedDatabases]::LockDirectory($work)
    try {
        $stamp = [RelaxKonOS.StoppedDatabases]::WorkspaceStamp($folder,$true)
        try {
            Copy-CoordinatorPayload
            [Console]::Out.WriteLine("ready $stamp")
            [Console]::Out.Flush()
            $null = [Console]::In.ReadLine()
        } finally { Remove-CoordinatorCopies }
    } finally {
        $folder.Dispose()
        if ($stamp) { [RelaxKonOS.StoppedDatabases]::RemoveEmptyWorkspace($work,$stamp) }
    }
} finally { while ($locks.Count) { $locks.Pop().Dispose() } }
