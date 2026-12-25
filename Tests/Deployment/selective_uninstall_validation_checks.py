"""Exercise Linux uninstall selection parsers without staging a deployment or invoking an engine."""
import json, os, shlex, shutil, subprocess, tempfile, unittest, uuid, sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
BASH = shutil.which('bash') if os.name != 'nt' else r'C:\Program Files\Git\bin\bash.exe'

def shell_path(path):
    value = Path(path).resolve().as_posix()
    return '/' + value[0].lower() + value[2:] if os.name == 'nt' else value


COMPONENTS = ('smb', 'nginx', 'frp', 'mihomo')
BOOTSTRAP = (REPO / 'deployment/bootstrap/uninstall-relaxkonos.sh').read_text(encoding='utf-8')
LAUNCHER = (REPO / 'deployment/launcher/relaxkonos-deploy.sh').read_text(encoding='utf-8')


def before(source, marker):
    if source.count(marker) != 1:
        raise AssertionError('Review parser boundary: ' + marker)
    return source.split(marker)[0]


def execute(stage, source, *args):
    script = stage / 'validation.sh'
    script.write_bytes(source.encode('utf-8'))
    env = {key: value for key, value in os.environ.items()
           if key.upper() not in ('BASH_ENV', 'ENV', 'PYTHONPATH', 'PYTHONHOME')}
    return subprocess.run([BASH, '--noprofile', '--norc', shell_path(script), *args],
                          cwd=stage, env=env, capture_output=True, text=True, timeout=60)


def engine(stage, selection, purge):
    # End the temporary copy before elevation, installation lookup and any host operation.
    source = before(BOOTSTRAP, '\nif [[ $EUID -ne 0 ]]; then')
    args = ['--non-interactive']
    if selection:
        args += ['--remove-components', selection]
    if '\n' in selection:
        # Construct the exact argument in Bash. MSYS may strip trailing newlines
        # from a Windows process command line before Bash sees the argument.
        source = 'set -- ' + shlex.join(args) + '\n' + source
        args = []
    if purge:
        args.append('--remove-data')
    return execute(stage, source + '\nprintf "accepted:%s\\n" "$REMOVE_COMPONENTS"\n', *args)


def launcher(stage, selection, retention, mode='linuxSystem', confirmed=True, kind='uninstall', guardian=None):
    tools = stage / 'bin'
    tools.mkdir(exist_ok=True)
    if os.name == 'nt':
        (tools / 'python3').write_bytes(('#!/bin/bash\nexec "' + Path(sys.executable).as_posix() + '" "$@"\n').encode())
    options = dict(source='officialStable', network='loopback', mode=mode,
                   retention=retention, confirmed=confirmed)
    if selection:
        options['removeComponents'] = selection
    if guardian is not None:
        options['guardianEnabled'] = guardian
    request = dict(schemaVersion=1, operationId=str(uuid.uuid4()), kind=kind, options=options)
    (stage / 'request.json').write_text(json.dumps(request), encoding='utf-8')
    # Only invoke request parsing. No journal initialization, lock, lookup or action code.
    source = 'export PATH="' + shell_path(tools) + ':/usr/bin:$PATH"\n'
    source += before(LAUNCHER, '\n# --- host facts ')
    source += '\nread_request\nparse_request\nprintf "accepted:%s\\n" "$options_remove_components"\n'
    return execute(stage, source)


class SelectionValidation(unittest.TestCase):
    def test_guardian_retention_is_explicit_and_linux_only(self):
        for mode, value in [('linuxSystem', False), ('linuxUser', False)]:
            with tempfile.TemporaryDirectory() as temp:
                self.assert_rejected(launcher(Path(temp), '', 'delete', mode, guardian=value))
        for mode in ('linuxUser', 'linuxSystem'):
            for retention in ('retain', 'delete'):
                with tempfile.TemporaryDirectory() as temp:
                    result = launcher(Path(temp), '', retention, mode, guardian=True)
                    self.assertEqual(result.returncode, 0, result.stderr)
                    self.assert_rejected(launcher(Path(temp), 'frp', retention, mode, guardian=True))

    def test_explicit_empty_or_repeated_selection_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            source = before(BOOTSTRAP, '\nif [[ $EUID -ne 0 ]]; then')
            for args in ([""], ["nginx", "--remove-components", "frp"]):
                result = execute(Path(temp), source, "--remove-components", *args)
                self.assertEqual(result.returncode, 64)

    def test_invalid_selection_fails_before_installation_lookup(self):
        for selection, purge in [('nginx,nginx', False), ('docker', False), ('frp,', False), ('docker', True),
                                 ('frp\nmihomo', False), ('nginx\n', True)]:
            with self.subTest(selection=selection), tempfile.TemporaryDirectory() as temp:
                result = engine(Path(temp), selection, purge)
                self.assertEqual(result.returncode, 64, result.stderr)

    def test_launcher_rejects_invalid_requests(self):
        cases = [('frp,frp', 'retain'), ('docker', 'retain'), ('frp,', 'retain'),
                 ('frp', 'retain', 'linuxSystem', False), ('frp', 'retain', 'linuxSystem', True, 'probe')]
        for case in cases:
            with self.subTest(case=case), tempfile.TemporaryDirectory() as temp:
                self.assert_rejected(launcher(Path(temp), *case))

    def assert_rejected(self, result):
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('server-deployment.invalid_request', result.stdout, result.stderr)
        self.assertNotIn('"phase":"stopping"', result.stdout)

    def test_system_engine_normalization(self):
        with tempfile.TemporaryDirectory() as temp:
            for mask in range(16):
                selected = [c for i, c in enumerate(COMPONENTS) if mask & (1 << i)]
                for purge in (False, True):
                    with self.subTest(mask=mask, purge=purge):
                        result = engine(Path(temp), ','.join(reversed(selected)), purge)
                        # P5: deleting platform data never implicitly selects any component and allows any explicit subset.
                        self.assertEqual(result.returncode, 0, result.stderr)
                        self.assertEqual(result.stdout.strip(), 'accepted:' + ','.join(selected))

    def test_linux_launcher_selection(self):
        with tempfile.TemporaryDirectory() as temp:
            for mode in ('linuxSystem', 'linuxUser'):
                for retention in ('retain', 'delete'):
                    for mask in range(16):
                        with self.subTest(mode=mode, retention=retention, mask=mask):
                            selected = ','.join(c for i, c in enumerate(COMPONENTS) if mask & (1 << i))
                            result = launcher(Path(temp), selected, retention, mode)
                            if mask and mode == 'linuxUser':
                                self.assert_rejected(result)
                            else:
                                self.assertEqual(result.returncode, 0, result.stderr)
                                self.assertEqual(result.stdout.strip(), 'accepted:' + selected)


if __name__ == '__main__':
    unittest.main()
