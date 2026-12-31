"""Exercise the real workspace process on disposable personal-mode files. No installed service."""
import argparse
import ctypes
import shutil
import os
from pathlib import Path
import stat
import subprocess
import tempfile
import time
from uuid import uuid4

ENGINE = Path(__file__).resolve().parents[2] / 'deployment/windows/RelaxKonOSUninstallWorkspace.ps1'
PAYLOAD = ('RelaxKonOS.Server.exe', 'RelaxKonOS.Server.dll', 'RelaxKonOS.Server.runtimeconfig.json',
           'RelaxKonOS.Server.deps.json', 'native.dll')


def exercise(shell):
    with tempfile.TemporaryDirectory(prefix='rk workspace ') as tmp:
        source = Path(tmp)
        for name in PAYLOAD + ('appsettings.host.json', 'other.exe'):
            (source / name).write_bytes(name.encode())

        for case in ('ready', 'held', 'blocked', 'sibling', 'existing', 'link', 'incomplete'):
            dest = Path(os.environ['LOCALAPPDATA']) / ('RelaxKonOS-Uninstall-' + uuid4().hex)
            assert not dest.exists()
            if case == 'existing':
                dest.mkdir()
                (dest / 'foreign').write_bytes(b'retain')
            if case == 'link':
                os.link(source / 'native.dll', source / 'alias')
            if case == 'incomplete':
                (source / PAYLOAD[0]).unlink()
            worker = subprocess.Popen([shell, '-NoProfile', '-NonInteractive', '-File', ENGINE, '-Mode',
                                       'windowsUser', '-Name', dest.name, '-Source', source],
                                      stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            try:
                if case in ('existing', 'link', 'incomplete'):
                    assert worker.wait(timeout=30) != 0
                else:
                    line = worker.stdout.readline()
                    assert line.startswith(b'ready '), worker.stderr.read(500)
                    assert {p.name for p in dest.iterdir()} == set(PAYLOAD)
                    for name in PAYLOAD:
                        copy = dest / name
                        assert copy.read_bytes() == (source / name).read_bytes() and copy.stat().st_nlink == 1
                        try:
                            copy.write_bytes(b'changed')
                        except PermissionError:
                            pass
                        else:
                            raise AssertionError('A live coordinator file was writable.')
                    if case == 'sibling':
                        (dest / 'foreign').write_bytes(b'retain')
                    if case == 'blocked':
                        # Leave two mappings past the shared deadline. Other copies
                        # should disappear before either conflicting handle closes.
                        locked = {PAYLOAD[0], PAYLOAD[-1]}
                        with (dest / PAYLOAD[0]).open('rb') as exe, (dest / PAYLOAD[-1]).open('rb') as dll:
                            worker.stdin.close()
                            deadline = time.monotonic() + 10
                            while time.monotonic() < deadline and {p.name for p in dest.iterdir()} != locked:
                                time.sleep(.1)
                            isolated = {p.name for p in dest.iterdir()} == locked
                            assert worker.poll() is None
                            assert worker.wait(timeout=40) != 0
                            assert exe.read() == PAYLOAD[0].encode() and dll.read() == PAYLOAD[-1].encode()
                        remaining = {p.name for p in dest.iterdir()}
                        assert locked <= remaining <= set(PAYLOAD)
                        for name in remaining:
                            entry = dest / name
                            assert entry.is_file() and not entry.is_symlink() and entry.stat().st_nlink == 1
                            assert entry.read_bytes() == name.encode()
                            entry.unlink()
                        dest.rmdir()
                        assert isolated and remaining == locked, 'A blocked file left other coordinator copies behind.'
                        print(f'PASS {shell} personal coordinator kept only two locked files and failed cleanup', flush=True)
                        continue
                    if case == 'held':
                        with (dest / PAYLOAD[0]).open('rb') as held:
                            worker.stdin.close()
                            time.sleep(.7)
                            assert worker.poll() is None and held.read()
                    else:
                        worker.stdin.close()
                    assert worker.wait(timeout=45) == (1 if case == 'sibling' else 0), worker.stderr.read(500)
                if case in ('sibling', 'existing'):
                    assert not (dest.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT)
                    assert {p.name for p in dest.iterdir()} == {'foreign'}
                    assert (dest / 'foreign').read_bytes() == b'retain'
                    (dest / 'foreign').unlink()
                    dest.rmdir()
                if case == 'link':
                    (source / 'alias').unlink()
                assert not dest.exists()
                print(f'PASS {shell} personal coordinator workspace {case}', flush=True)
            finally:
                worker.stdin.close()
                worker.wait(timeout=50)
                worker.stdout.close()
                worker.stderr.close()


def exercise_release(shell, bundle):
    """Stop a fixture bootstrap while the real personal coordinator awaits freeze."""
    with tempfile.TemporaryDirectory(prefix='rk workspace parent ') as tmp:
        root = Path(tmp)
        source = bundle / 'payload/windows/server'
        bootstrap = bundle / 'deployment/bootstrap/Uninstall-RelaxKonOS.ps1'
        for file in (bootstrap, bundle / 'deployment/windows' / ENGINE.name,
                     bundle / 'deployment/windows/RelaxKonOSDatabaseRecovery.ps1'):
            assert file.read_bytes() == (ENGINE.parents[2] / file.relative_to(bundle)).read_bytes()
        windows = root / 'windows'
        windows.mkdir()
        for file in (ENGINE.name, 'RelaxKonOSDatabaseRecovery.ps1'):
            shutil.copyfile(bundle / 'deployment/windows' / file, windows / file)
        program = root / 'program'
        program.mkdir()
        (root / 'data/server').mkdir(parents=True)
        parent = program / 'owner.ps1'
        script = bootstrap.read_text(encoding='utf-8-sig')
        functions = [script[script.index('function Quote-Argument'):].splitlines()[0],
                     script[script.index("if (-not ('RelaxKonOS.UninstallDirectory'"):script.index('function Get-FileStamp')],
                     script[script.index('function Close-CoordinatorWorkspace'):script.index('# Windows locks the executable')]]
        parent.write_text("$ErrorActionPreference='Stop'\n" + '\n'.join(functions) + r"""
$work = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) $env:RK_WORKSPACE
$owner = Start-CoordinatorWorkspace $work $env:RK_SOURCE windowsUser
$driver = [Diagnostics.Process]::new()
$start = $driver.StartInfo
$start.FileName = Join-Path $work 'RelaxKonOS.Server.exe'
$start.WorkingDirectory = $work
$start.Arguments = 'coordinate-user-uninstall ' + ('a' * 64) + ' retain absent "' + $PSScriptRoot + '" "' + $env:RK_DATA + '" none none'
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
if (!$driver.Start()) { throw 'Missing coordinator.' }
$driver.BeginErrorReadLine()
if (!$driver.StandardOutput.ReadLine().StartsWith('plan ') -or $driver.StandardOutput.ReadLine() -cne 'freeze' -or
    $owner.HasExited -or $driver.HasExited -or !(Test-Path -LiteralPath $work)) { throw 'No active coordinator.' }
if ($env:RK_HOLD_COPIES -ceq '1') {
    [Console]::Out.WriteLine('workspace ' + $env:RK_WORKSPACE)
    [Console]::Out.Flush()
    if ([Console]::In.ReadLine() -cne 'locked') { throw 'Missing lock confirmation.' }
}
[Environment]::Exit(76)
""", encoding='utf-8-sig')
        wrapper = Path(__file__).with_name('WindowsCoordinatorLockChecks.ps1')
        for held in (False, True):
            dest = Path(os.environ['LOCALAPPDATA']) / ('RelaxKonOS-Uninstall-' + uuid4().hex)
            assert not dest.exists()
            command = [wrapper, '-PersonalFixture', parent] if held else [parent]
            result = subprocess.run([shell, '-NoProfile', '-NonInteractive', '-File', *command],
                                    env={**os.environ, 'RK_WORKSPACE': dest.name, 'RK_SOURCE': str(source),
                                         'RK_HOLD_COPIES': str(int(held)), 'RK_DATA': str(root / 'data')},
                                    timeout=245, capture_output=True)
            assert result.returncode == (0 if held else 76), result.stderr[:600]
            if held:
                lines = result.stdout.decode('ascii').splitlines()
                assert len(lines) == 2 and all(line.startswith('PASS windowsUser ') for line in lines), lines
                for line in lines:
                    print(line, flush=True)
            deadline = time.monotonic() + 60
            while dest.exists() and time.monotonic() < deadline:
                time.sleep(.2)
            assert not dest.exists(), 'Abandoned personal coordinator workspace.'
            print(f'PASS {shell} personal coordinator cleaned after parent exit, locks={held}', flush=True)


if __name__ == '__main__':
    if os.name != 'nt' or not __debug__ or ctypes.windll.shell32.IsUserAnAdmin():
        raise SystemExit('Requires non-elevated Windows, assertions and both PowerShell hosts.')
    parser = argparse.ArgumentParser()
    parser.add_argument('--bundle', type=Path)
    args = parser.parse_args()
    for executable in ('pwsh.exe', 'powershell.exe'):
        exercise(executable)
        if args.bundle:
            exercise_release(executable, args.bundle.resolve())
