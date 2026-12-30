"""Executed only in the private systemd database fixtures. Never export plaintext to the log."""
import fcntl


def recover_control(kind, key, record, service):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert {item[1] for item in socket.if_nameindex()} == {'lo'}
    original = record.read_bytes()
    marker = record.with_name(record.name + '.authority-key')
    lock = record.parent / 'lock'

    def main_pid():
        value = subprocess.check_output(['systemctl', 'show', '-p', 'MainPID', '--value', service], timeout=10)
        assert int(value) > 1
        return value

    def invoke(action, payload=b'', target=key, expected=0):
        result = subprocess.run([helper, '--database-control', action, kind, target.hex],
                                input=payload, capture_output=True, timeout=25)
        assert result.returncode == expected, (kind, action, result.returncode, expected)
        assert result.stderr.strip() == (b'database.control_unverified' if expected == 65 else b'')
        if action == 'restore' or expected:
            assert not result.stdout
        return result.stdout

    before = main_pid()
    assert not marker.exists()
    with lock.open('r+b') as stream:
        fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
        invoke('export', expected=65)
    assert not marker.exists()
    previous = invoke('export')
    blob = invoke('export')
    assert len(blob) == len(original) + 60 and blob != previous and original not in blob
    assert marker.stat().st_mode & 0o777 == 0o600
    invoke('restore', blob, expected=65)
    assert record.read_bytes() == original
    record.unlink()
    route = 'databases/mysql' if kind == 'mysql' else 'databases/postgresql'
    name = f'MySQL ({service})' if kind == 'mysql' else f'PostgreSQL 16 (rk{key.hex})'
    missing = api(route + '/instances')
    row, = [r for r in missing['items'] if r['displayName'] == name]
    assert row['serviceState'] == 'running' and row['maintenanceEvidence'] == 'none'
    assert row['maintenance']['availability'] == 'denied' and row['backupState'] == 'none'
    assert not row.get('credentialRef') and not record.exists()
    check(kind + ' original native row visible without maintenance, backup authority or credential reference during ledger loss')
    invoke('restore', previous, expected=65)
    invoke('restore', blob[:-1] + bytes([blob[-1] ^ 1]), expected=65)
    invoke('restore', blob, target=uuid.uuid4(), expected=65)
    invoke('restore', b'\0' * 2097213, expected=65)
    marker.chmod(0o644)
    try:
        invoke('restore', blob, expected=65)
    finally:
        marker.chmod(0o600)
    assert not record.exists()
    record.symlink_to(record.parent / 'absent')
    invoke('restore', blob, expected=65)
    assert record.is_symlink() and not record.resolve().exists()
    record.unlink()
    invoke('restore', blob)
    assert record.read_bytes() == original and record.stat().st_mode & 0o777 == 0o600
    recovered = api(route + '/instances')
    row, = [r for r in recovered['items'] if r['displayName'] == name]
    assert row['maintenanceEvidence'] == 'verified' and row['maintenance']['availability'] == 'requiresConfirmation'
    assert before == main_pid()
    check(kind + ' control rejected competing lock, overwrite, stale export, tampering, wrong instance, oversize, public key permissions and dangling link')
    check(kind + ' authenticated missing ledger restored byte-for-byte with unchanged native service PID')
