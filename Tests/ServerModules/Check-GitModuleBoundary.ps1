# Run in a fresh PowerShell 7.6+ process with a trusted pre-change Git execution assembly.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PreviousAssembly,
    [string]$HostDirectory = (Join-Path $PSScriptRoot 'bin/Debug/net10.0')
)
$ErrorActionPreference = 'Stop'
$dir = (Resolve-Path -LiteralPath $HostDirectory).Path
$old = (Resolve-Path -LiteralPath $PreviousAssembly).Path
$new = Join-Path $dir 'RelaxKonOS.ServerModule.Git.dll'
foreach ($file in 'RelaxKonOS.Protocol', 'RelaxKonOS.ServerModule.Abstractions', 'RelaxKonOS.ServerModule.Git.Contracts', 'RelaxKonOS.Server') {
    $asm = [System.Runtime.Loader.AssemblyLoadContext]::Default.LoadFromAssemblyPath((Join-Path $dir "$file.dll"))
}
$validator = $asm.GetType('RelaxKonOS.Server.Git.CollectibleGitExecution', $true)
$verify = $validator.GetMethod('VerifyStagedExecution', [Reflection.BindingFlags]'Static,NonPublic')
$verify.Invoke($null, [object[]]@([string]$new))
'PASS current Git assembly admitted by production staging validator'

# A malformed or unrelated file is not evidence that the previous entry was rejected.
$context = [System.Runtime.Loader.AssemblyLoadContext]::new('previous-git', $true)
try {
    $entry = $context.LoadFromAssemblyPath($old).GetType('RelaxKonOS.ServerModule.Git.GitExecutionModule', $true)
    $constructors = $entry.GetConstructors()
    if ($constructors.Length -ne 1 -or $constructors[0].GetParameters().Length -ne 1 -or
        $constructors[0].GetParameters()[0].ParameterType.FullName -ne 'RelaxKonOS.ServerModule.Git.Contracts.GitExecutionContext') {
        throw 'Supply the earlier single-argument execution module.'
    }
} finally {
    $context.Unload()
}
try {
    $verify.Invoke($null, [object[]]@([string]$old))
    throw 'Old single-argument assembly accepted'
} catch {
    $cause = $_.Exception.GetBaseException()
    if ($cause -isnot [IO.InvalidDataException] -or $cause.Message -ne 'Git execution entry does not match its host contract.') { throw }
    'PASS prior single-argument Git assembly rejected by the same staging validator'
}
