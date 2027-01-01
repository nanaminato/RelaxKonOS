"""Exercise each registry command as a separate Linux operator process."""
from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import uuid


def exercise(script):
    instance = str(uuid.uuid4())
    a, b, c, d = (b'RK-INBOUND-1-' + letter * 64 + b'\n' for letter in (b'A', b'B', b'C', b'D'))
    with tempfile.TemporaryDirectory() as scratch:
        path = Path(scratch).resolve() / 'register.db'

        def call(action, data=b'', identity=instance, target=path, expected=0):
            result = subprocess.run([sys.executable, '-I', str(script), action, str(target), identity],
                                    input=data, capture_output=True, timeout=15)
            assert result.returncode in (0, 66) and not result.stderr
            if expected is not None:
                assert result.returncode == expected
            if action not in ('latest', 'at-head') or result.returncode:
                assert not result.stdout
            return result.returncode if expected is None else result.stdout

        call('latest', expected=66)
        call('advance', a + b, expected=66)
        for data in (b'', a[:-1], a.rstrip() + b'\r\n', a + b, a.lower()):
            call('enroll', data, expected=66)
        assert not path.exists()
        call('enroll', a)
        assert call('at-head', b'0000000000000000001\n') == a
        for invalid in (b'', b'1\n', b'0000000000000000002\n', b'0000000000000000001\r\n'):
            call('at-head', invalid, expected=66)
        call('enroll', b, expected=66)
        call('latest', identity=str(uuid.uuid4()), expected=66)
        call('advance', a + b, identity=str(uuid.uuid4()), expected=66)
        assert call('latest') == a
        print('PASS registry requires explicit enrollment, exact framing and original instance')
        call('advance', a + b)
        for data in (b + a, a + c, b + b, b, b + d + c):
            call('advance', data, expected=66)
        assert call('latest') == b
        with ThreadPoolExecutor(2) as pool:
            results = list(pool.map(lambda value: call('advance', b + value, expected=None), (c, d)))
        assert sorted(results) == [0, 66]
        winner = (c, d)[results.index(0)]
        assert call('latest') == winner
        call('advance', winner + a, expected=66)
        assert call('latest') == winner
        print('PASS competing updates have one winner, stale, repeated and previously registered values refused')
        alias = path.with_suffix('.alias')
        alias.symlink_to(path)
        call('latest', target=alias, expected=66)
        alias.unlink()
        os.link(path, alias)
        call('advance', winner + a, expected=66)
        call('latest', expected=66)
        alias.unlink()
        path.chmod(0o644)
        call('latest', expected=66)
        path.chmod(0o600)
        path.parent.chmod(0o755)
        call('latest', expected=66)
        path.parent.chmod(0o700)
        assert call('latest') == winner
        db = sqlite3.connect(path)
        with db:
            db.execute('DELETE FROM history WHERE revision=2')
        db.close()
        call('latest', expected=66)
        call('advance', winner + d, expected=66)
        path.write_bytes(b'')
        call('latest', expected=66)
        call('advance', a + b, expected=66)
        assert not path.stat().st_size
        print('PASS wrong permissions, aliases, history gap and empty register blocked across process restarts')


if __name__ == '__main__':
    exercise(Path(__file__).resolve().parents[2] / 'deployment/linux/inbound_checkpoint_registry.py')
