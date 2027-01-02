"""Run fixed P1 offline .NET and Python checks individually. Never deploy to a host."""
import argparse
import datetime
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
# Project paths disambiguate the two ServerCenter runners. No user-supplied test arguments.
SUITES = {
    "Server/RelaxKonOS.Server.Tests": (
        "--observations-only", "--session-valid-only", "--components-only", "--registry-access-only",
        "--uploads-only", "--terminal-contract-only", "--user-execution-only", "--settings-only",
        "--text-editor-only", "--terminal-lifecycle-only", "--media-leases-only", "--file-operations-only", "--postgresql-only"),
    "Protocol/RelaxKonOS.ServerCenter.Tests": ("--json-contract-only",),
    "ManagedRuntimes": ("component-package-resolution-only",),
    "Tailscale": ("--offline-contracts", "--quiescence-only"),
    "Client/RelaxKonOS.Installation.Tests": (
        "--component-lifecycle-only", "--application-availability-only", "--component-refresh-only",
        "--component-selection-only", "--vsd-install-storage-only"),
    "Client/RelaxKonOS.FileServices.Tests": ("--editor-write-only",),
    "Client/RelaxKonOS.Explorer.Tests": ("",),
    "Client/RelaxKonOS.ApplicationLayout.Tests": (
        "--registry-only", "--task-manager-only", "--file-progress-only"),
    "Client/RelaxKonOS.WindowPreviews.Tests": (
        "--settings-only", "--settings-window-only", "--device-settings-only", "--workspace-environment-only",
        "--notepad-only", "--editor-capacity-only", "--project-editor-only", "--registry-capability-only", "--welcome-only",
        "--fused-apps-only", "--desktop-actions-only", "--server-installation-dialogs-only", "--roapp-catalog-only",
        "--readiness-only", "--component-installs-only", "--component-center-only", "--ssh-files-only",
        "--terminal-tabs-only", "--terminal-disconnect-only", "--server-monitor-only", "--file-capability-only"),
    "Client/RelaxKonOS.TaskManager.Tests": ("",),
    "Client/RelaxKonOS.WorkspacePreferences.Tests": ("",),
    "Client/RelaxKonOS.Wallpaper.Tests": ("",),
    "Client/RelaxKonOS.ServerCenter.Tests": (
        "--auth-cancellation-only", "--ssh-cancellation-only", "--uninstall-preview-only"),
}


PYTHON_SUITE = "Deployment/uninstall_preview_linux_checks.py"


def offline_environment(run):
    # Several desktop fixtures opt into deployment or remote sessions via the parent environment.
    excluded = ("RK_TEST_", "RK_REVIEW_", "RK_CA_", "RK_FORWARD_", "RELAXKONOS_TEST_")
    roots = {"RELAXKONOS_FILE_JOB_SECONDARY_ROOT", "RELAXKONOS_USER_EXECUTION_SECONDARY_ROOT"}
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(excluded) and k.upper() not in roots}
    env.update(TMP=str(run), TEMP=str(run), TMPDIR=str(run), DOTNET_CLI_UI_LANGUAGE="en-US")
    return env


def command(*args):
    return subprocess.check_output(args, cwd=ROOT, text=True).strip()


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def probe_digests(assembly):
    directory = assembly.parent / "QuiescenceProbe"
    host = "tailscale.exe" if os.name == "nt" else "tailscale"
    return {name: digest(directory / name) for name in
            (host, "tailscale.dll", "tailscale.deps.json", "tailscale.runtimeconfig.json")}


def capacity_evidence(output, entry):
    # Rebuild the fixture bytes independently of the .NET encoder and HTTP transport.
    def checksum(size, fmt, changed):
        if size == 0:
            return hashlib.sha256(b"").hexdigest()
        prefix = ("新" if changed else "旧").encode() if fmt == "chinese" else (b"B" if changed else b"A")
        if fmt == "bom":
            prefix = b"\xef\xbb\xbf" + prefix
        line = b"x" * 126 + (b"\r\n" if fmt == "crlf" else b"\n")
        count, tail = divmod(size - len(prefix), len(line))
        return hashlib.sha256(prefix + line * count + b"x" * tail).hexdigest()

    apps = ("A02", "A03")
    expected = []
    for app in apps:
        for size in (0, 1, 262143, 262144, 262145, 524288, 1048576):
            for fmt in (("ascii",) if size < 3 else ("ascii", "chinese", "bom", "crlf")):
                expected.append(f"{app},{fmt},{size},3,0,2,{checksum(size, fmt, False)},{checksum(size, fmt, True)}")
    winner = hashlib.sha256(b"first").hexdigest()
    conflicts = [f"CONCURRENCY {a} -> {b} conflict sha256={winner}" for a in apps for b in apps]
    lines = output.splitlines()
    rows = [line for line in lines if line.startswith(("A02,", "A03,"))]
    pairs = [line for line in lines if line.startswith("CONCURRENCY ")]
    entry.update(capacityRows=len(rows), conflictPairs=len(pairs))
    return (sorted(rows) == sorted(expected) and sorted(pairs) == sorted(conflicts)
            and lines.count(f"Measured editor HTTP fixture: {len(expected)} cases") == 1)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    choices = [*SUITES, PYTHON_SUITE]
    parser.add_argument("--suite", action="append", choices=choices)
    args = parser.parse_args()
    selected = list(dict.fromkeys(args.suite or choices))
    scratch = ROOT / ".tmp"
    scratch.mkdir(exist_ok=True)
    run = Path(tempfile.mkdtemp(prefix="p1-offline-", dir=scratch))
    print(run.relative_to(ROOT), flush=True)
    env = offline_environment(run)
    head = command("git", "rev-parse", "HEAD")
    evidence = dict(commit=head, dirty=bool(command("git", "status", "--porcelain")), environment="E0",
                    platform=platform.system(), architecture=platform.machine(), sdk=command("dotnet", "--version"),
                    runner=digest(Path(__file__)), python=platform.python_version(), suites=selected,
                    fullMatrix=set(selected) == set(choices), completed=False, results=[])
    failed = False

    def persist():
        report = run / "results.json"
        pending = report.with_suffix(".tmp")
        pending.write_text(json.dumps(evidence, indent=2) + "\n", encoding="utf-8")
        pending.replace(report)

    persist()

    def execute(project, case, argv, artifact=None):
        nonlocal failed
        entry = dict(project=project.relative_to(ROOT).as_posix(), case=case,
                     started=datetime.datetime.now(datetime.timezone.utc).isoformat())
        if artifact:
            entry["testAssembly"] = digest(artifact)
        if case == "--quiescence-only":
            entry["probeFiles"] = probe_digests(artifact)
        if case == "unittest":
            entry["testSource"] = digest(project)
        # Retain only numeric counts and fixed diagnostic identifiers, never raw test logs.
        proc = subprocess.run(argv, env=env, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                              text=True, errors="replace")
        output = proc.stdout
        if artifact and entry["testAssembly"] != digest(artifact):
            raise RuntimeError("Test assembly changed during execution")
        if case == "--quiescence-only" and entry["probeFiles"] != probe_digests(artifact):
            raise RuntimeError("Quiescence probe changed during execution")
        if case == "unittest" and entry["testSource"] != digest(project):
            raise RuntimeError("Test script changed during execution")
        entry.update(exit=proc.returncode,
                     passLines=len(re.findall(r"(?im)^(?:pass(?:ed)?\b|.*\bchecks? passed\b)", output)),
                     skipLines=len(re.findall(r"(?im)^\s*(?:skip(?:ped)?\b|跳过)", output)),
                     diagnostics=sorted(set(re.findall(r"\b(?:[A-Z]{2,6}\d{4}|[A-Za-z][A-Za-z0-9]+Exception)\b", output))) if proc.returncode else [])
        if case == "--editor-capacity-only":
            observed = capacity_evidence(output, entry)
        elif case == "--quiescence-only":
            observed = output.splitlines().count("2 Tailscale native process-quiescence checks passed.") == 1
        elif case == "unittest":
            count = re.search(r"(?m)^Ran (\d+) tests? in ", output)
            entry["testsRun"] = int(count[1]) if count else 0
            skipped = re.search(r"\bskipped=(\d+)", output)
            entry["skipLines"] += int(skipped[1]) if skipped else 0
            observed = entry["testsRun"] > 0 and bool(re.search(r"(?m)^OK(?: |$)", output))
        else:
            observed = case == "build" or entry["passLines"] > 0
        entry["status"] = ("failed" if proc.returncode else "skipped" if entry["skipLines"]
                           else "passed" if observed else "unconfirmed")
        if "SKIP directory symlink creation: Windows host lacks symlink privilege." in output:
            entry["skipReason"] = "windows.symlink.privilege"
        if "TailscaleQuiescenceChecks" in output and "Win32Exception (5)" in output:
            entry["failureReason"] = "windows.fixture.start.denied"
        evidence["results"].append(entry)
        persist()
        print(project.parent.name, case, entry["status"], proc.returncode, entry.get("testsRun", entry["passLines"]), entry["skipLines"],
              *entry["diagnostics"][:5], flush=True)
        failed |= entry["status"] != "passed"
        return entry["status"] == "passed"

    for name in selected:
        folder = ROOT / "Tests" / name
        if name == PYTHON_SUITE:
            execute(folder, "unittest", [sys.executable, "-I", "-B", str(folder)])
            continue
        project, = folder.glob("*.csproj")
        source = (folder / "Program.cs").read_text(encoding="utf-8-sig")
        if not execute(project, "build", ["dotnet", "build", str(project), "-m:1", "-v:q", "-p:NuGetAudit=false"]):
            continue
        assembly = folder / "bin" / "Debug" / "net10.0" / (project.stem + ".dll")
        if not assembly.is_file():
            raise FileNotFoundError(assembly)
        for option in SUITES[name]:
            if option and '"' + option + '"' not in source:
                raise RuntimeError("Unrecognized runner filter: " + option)
            argv = ["dotnet", "run", "--no-build", "--project", str(project)]
            if option:
                argv.extend(["--", option])
            execute(project, option or "default", argv, assembly)
    if not evidence["dirty"] and command("git", "status", "--porcelain"):
        raise RuntimeError("Worktree changed during run")
    if head != command("git", "rev-parse", "HEAD"):
        raise RuntimeError("Candidate changed during run")
    evidence.update(completed=True, passed=not failed)
    persist()
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
