"""Check local log files cited by the stateless acceptance report, without printing their contents."""
import argparse
import hashlib
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[2]
REPORT = ROOT / "docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md"
LOGS = ROOT / "artifacts"


def verify(report, directory, since):
    lines = report.splitlines()
    start = 0
    if since:
        anchor = f'<a id="{since}"></a>'
        if lines.count(anchor) != 1:
            raise ValueError(f"Unknown or ambiguous starting anchor: {since}")
        start = lines.index(anchor)
    counts = dict(verified=0, missing=0, changed=0, invalid=0)
    seen = set()
    for number, line in enumerate(lines[start:], start + 1):
        if not line.startswith("|"):
            continue
        cells = line.split("|")
        label = cells[1].strip()
        if not label.endswith(".log"):
            continue
        # Older tables prefix paths with a description and "artifacts/".
        name = label.split("artifacts/", 1)[-1]
        digest = cells[2].strip() if len(cells) > 2 else ""
        if (not re.fullmatch(r"(?:[\w.-]+/)*[\w.-]+\.log", name)
                or any(part in (".", "..") for part in name.split("/"))
                or not re.fullmatch(r"`[0-9a-f]{64}`", digest) or name in seen):
            counts["invalid"] += 1
            print(f"invalid row {number}")
            continue
        seen.add(name)
        path = directory / name
        try:
            if path.resolve(strict=True) != path or not path.is_file():
                status = "invalid"
            else:
                with path.open("rb") as stream:
                    sha = hashlib.file_digest(stream, "sha256").hexdigest()
                status = "verified" if sha == digest[1:-1] else "changed"
        except FileNotFoundError:
            status = "missing"
        except (OSError, RuntimeError):
            status = "invalid"
        counts[status] += 1
        if status != "verified":
            print(f"{status} {number} {name}")
    print(" ".join(f"{k}={v}" for k, v in counts.items()))
    return counts["verified"] > 0 and counts["verified"] == sum(counts.values())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    selection = parser.add_mutually_exclusive_group(required=True)
    selection.add_argument("--since", help="Start at this report anchor, inclusive")
    selection.add_argument("--all", action="store_true", help="Check all log table rows")
    args = parser.parse_args()
    try:
        sys.exit(0 if verify(REPORT.read_text(encoding="utf-8"), LOGS, args.since) else 1)
    except ValueError as exc:
        parser.error(str(exc))
