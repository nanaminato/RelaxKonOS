"""Exercise the stateless report verifier with disposable local and repository files."""
from contextlib import redirect_stdout
import hashlib
import io
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from verify_stateless_evidence import verify


class EvidenceChecks(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.local = self.root / "case.log"
        self.copy = self.root / "case.txt"
        self.content = b"private fixture bytes\r\n"
        self.local.write_bytes(self.content)
        self.copy.write_bytes(self.content)
        digest = hashlib.sha256(self.content).hexdigest()
        self.row = f"| case.log | `{digest}` | [原始输出](evidence/case.txt) |"
        self.table = "| 本地记录 | SHA-256 | 仓库副本 |\n| --- | --- | --- |\n"

    def accepted(self, rows, *, tracked=True):
        output = io.StringIO()
        with redirect_stdout(output):
            result = verify(self.table + rows, self.root, None, tracked=tracked)
        self.assertNotIn("private fixture bytes", output.getvalue())
        return result

    def test_independent_files(self):
        self.assertTrue(self.accepted(self.row))
        self.assertTrue(self.accepted(self.row, tracked=False))
        self.copy.write_bytes(self.content.replace(b"\r", b""))
        self.assertFalse(self.accepted(self.row))
        self.assertTrue(self.accepted(self.row, tracked=False))
        self.copy.write_bytes(self.content)
        self.local.unlink()
        self.assertTrue(self.accepted(self.row))
        self.assertFalse(self.accepted(self.row, tracked=False))
        self.copy.unlink()
        self.assertFalse(self.accepted(self.row))

    def test_links_and_duplicates(self):
        for target in ("other.txt", "../case.txt", "/case.txt"):
            self.assertFalse(self.accepted(self.row.replace("case.txt", target)))
        self.assertFalse(self.accepted(self.row + "\n" + self.row))
        self.assertFalse(self.accepted(self.row.replace("case.log", "../case.log")))
        self.assertFalse(self.accepted(self.row + "\n| bad.log | invalid | |"))
        self.assertFalse(self.accepted("| local.log | ignored | — |"))
        self.assertTrue(self.accepted(self.row + "\n| local.log | ignored | — |"))


if __name__ == "__main__":
    unittest.main()
