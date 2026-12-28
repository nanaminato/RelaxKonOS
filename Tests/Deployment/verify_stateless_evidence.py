"""Check local logs or repository copies cited by the stateless acceptance report, without printing their contents."""
import argparse
import hashlib
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[2]
REPORT = ROOT / "docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md"
LOGS = ROOT / "artifacts"


def verify(report, directory, since, *, tracked=False):
    lines = report.splitlines()
    start = 0
    if since:
        anchor = f'<a id="{since}"></a>'
        if lines.count(anchor) != 1:
            raise ValueError(f"Unknown or ambiguous starting anchor: {since}")
        start = lines.index(anchor)
    counts = dict(verified=0, missing=0, changed=0, invalid=0)
    seen = set()
    has_copies = False
    for number, line in enumerate(lines[start:], start + 1):
        if not line.startswith("|"):
            has_copies = False
            continue
        cells = line.split("|")
        label = cells[1].strip()
        if tracked and not has_copies:
            has_copies = [cell.strip() for cell in cells[1:4]] == ["本地记录", "SHA-256", "仓库副本"]
            continue
        if label == "---" or (not tracked and not label.endswith(".log")):
            continue
        # Older tables prefix paths with a description and "artifacts/".
        name = label.split("artifacts/", 1)[-1]
        filename = name
        if tracked:
            # Only an explicit link beside the digest identifies a published copy.
            # Local logs and repository copies are verified independently.
            link = cells[3].strip() if len(cells) > 3 else ""
            if link == "—":
                continue
            filename = name.removesuffix(".log") + ".txt"
            if (not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]*\.txt", filename)
                    or link != f"[原始输出](evidence/{filename})"):
                counts["invalid"] += 1
                print(f"invalid link {number}")
                continue
        digest = cells[2].strip() if len(cells) > 2 else ""
        if (not re.fullmatch(r"(?:[\w.-]+/)*[\w.-]+\.log", name)
                or any(part in (".", "..") for part in name.split("/"))
                or not re.fullmatch(r"`[0-9a-f]{64}`", digest) or name in seen):
            counts["invalid"] += 1
            print(f"invalid row {number}")
            continue
        seen.add(name)
        path = directory / filename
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
    selection.add_argument("--tracked", action="store_true", help="Check only explicitly linked repository copies")
    args = parser.parse_args()
    try:
        directory = REPORT.parent / "evidence" if args.tracked else LOGS
        sys.exit(0 if verify(REPORT.read_text(encoding="utf-8"), directory, args.since, tracked=args.tracked) else 1)
    except ValueError as exc:
        parser.error(str(exc))
