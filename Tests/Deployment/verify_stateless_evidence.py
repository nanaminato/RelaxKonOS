"""Check local logs or repository copies cited by the stateless acceptance report, without printing their contents."""
import argparse
import hashlib
from pathlib import Path
import re
import stat
import sys

ROOT = Path(__file__).resolve().parents[2]
REPORT = ROOT / "docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md"
LOGS = ROOT / "artifacts"


def file_status(path, digest):
    try:
        if path.resolve(strict=False) != path or not stat.S_ISREG(path.stat().st_mode):
            return "invalid"
        with path.open("rb") as stream:
            sha = hashlib.file_digest(stream, "sha256").hexdigest()
        return "verified" if sha == digest[1:-1] else "changed"
    except FileNotFoundError:
        return "missing"
    except (OSError, RuntimeError):
        return "invalid"


def verify(report, directory, since, *, tracked=False, copies=None):
    if tracked and copies is not None:
        raise ValueError("Coverage requires a local log selection")
    lines = report.splitlines()
    start = 0
    if since:
        anchor = f'<a id="{since}"></a>'
        if lines.count(anchor) != 1:
            raise ValueError(f"Unknown or ambiguous starting anchor: {since}")
        start = lines.index(anchor)
    counts = dict(verified=0, missing=0, changed=0, invalid=0)
    if copies is not None:
        counts = dict(both=0, local_only=0, archive_only=0, missing=0, changed=0, invalid=0, archive_error=0)
    seen = set()
    has_copies = False
    for number, line in enumerate(lines[start:], start + 1):
        if not line.startswith("|"):
            has_copies = False
            continue
        cells = line.split("|")
        label = cells[1].strip()
        if [cell.strip() for cell in cells[1:4]] == ["本地记录", "SHA-256", "仓库副本"]:
            has_copies = True
            continue
        if tracked and not has_copies:
            continue
        check_link = has_copies and (tracked or copies is not None)
        if label == "---" or (not check_link and not label.endswith(".log")):
            continue
        # Older tables prefix paths with a description and "artifacts/".
        name = label.split("artifacts/", 1)[-1]
        filename = name
        copy_name = None
        if check_link:
            # Only an explicit link beside the digest identifies a published copy.
            # Local logs and repository copies are verified independently.
            link = cells[3].strip() if len(cells) > 3 else ""
            if link == "—":
                if tracked:
                    continue
            else:
                copy_name = name.removesuffix(".log") + ".txt"
                if (not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]*\.txt", copy_name)
                        or link != f"[原始输出](evidence/{copy_name})"):
                    counts["invalid"] += 1
                    print(f"invalid link {number}")
                    continue
                if tracked:
                    filename = copy_name
        digest = cells[2].strip() if len(cells) > 2 else ""
        if (not re.fullmatch(r"(?:[\w.-]+/)*[\w.-]+\.log", name)
                or any(part in (".", "..") for part in name.split("/"))
                or not re.fullmatch(r"`[0-9a-f]{64}`", digest) or name in seen):
            counts["invalid"] += 1
            print(f"invalid row {number}")
            continue
        seen.add(name)
        status = file_status(directory / filename, digest)
        if copies is not None:
            archive = file_status(copies / copy_name, digest) if copy_name else None
            if archive is not None and archive != "verified":
                print(f"archive-{archive} {number} {name}")
                counts["archive_error"] += 1
            if status == "verified":
                status = "both" if archive == "verified" else "local_only"
            elif status == "missing" and archive == "verified":
                status = "archive_only"
        counts[status] += 1
        if status not in ("verified", "both", "local_only", "archive_only"):
            print(f"{status} {number} {name}")
    print(" ".join(f"{k}={v}" for k, v in counts.items()))
    if copies is not None:
        return bool(seen) and not any(counts[key] for key in ("missing", "changed", "invalid", "archive_error"))
    return counts["verified"] > 0 and counts["verified"] == sum(counts.values())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    selection = parser.add_mutually_exclusive_group(required=True)
    selection.add_argument("--since", help="Start at this report anchor, inclusive")
    selection.add_argument("--all", action="store_true", help="Check all log table rows")
    selection.add_argument("--tracked", action="store_true", help="Check only explicitly linked repository copies")
    parser.add_argument("--coverage", action="store_true",
                        help="With --since or --all, check both locations and list rows without valid evidence")
    args = parser.parse_args()
    if args.tracked and args.coverage:
        parser.error("Use --coverage with --since or --all")
    try:
        directory = REPORT.parent / "evidence" if args.tracked else LOGS
        sys.exit(0 if verify(REPORT.read_text(encoding="utf-8"), directory, args.since, tracked=args.tracked,
                          copies=REPORT.parent / "evidence" if args.coverage else None) else 1)
    except ValueError as exc:
        parser.error(str(exc))
