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

    def coverage(self, report, expected, message, since=None):
        output = io.StringIO()
        with redirect_stdout(output):
            result = verify(report, self.root, since, copies=self.root)
        self.assertEqual(result, expected)
        self.assertIn(message, output.getvalue())
        self.assertNotIn("private fixture bytes", output.getvalue())

    def test_coverage_requires_valid_evidence_for_each_row(self):
        report = self.table + self.row
        self.coverage(report, True, "both=1")
        self.local.unlink()
        self.coverage(report, True, "archive_only=1")
        self.coverage(report.replace("[原始输出](evidence/case.txt)", "—"), False, "missing=1")
        self.copy.unlink()
        self.coverage(report, False, "archive_error=1")
        self.local.write_bytes(self.content)
        self.coverage(report, False, "local_only=1")
        self.copy.write_bytes(b"wrong")
        self.coverage(report, False, "archive-changed")
        self.copy.write_bytes(self.content)
        self.local.write_bytes(b"wrong")
        self.coverage(report, False, "changed=1")
        self.coverage(report.replace("case.txt", "../case.txt"), False, "invalid link")

    def test_coverage_counts_unlinked_rows_and_honors_anchor(self):
        earlier = self.table + self.row.replace("case.", "earlier.")
        legacy = '| Other | SHA-256 |\n| --- | --- |\n' + self.row.split("[")[0]
        report = earlier + '\n\n<a id="recent"></a>\n\n' + legacy
        self.coverage(report, False, "missing=1")
        self.coverage(report, True, "local_only=1", "recent")
        self.coverage(self.table + self.row + "\n" + self.row, False, "invalid row")
        self.coverage("", False, "both=0")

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
