"""Run the P1 offline .NET entry points individually. Never deploy to a host."""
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
        "--text-editor-only", "--terminal-lifecycle-only"),
    "Protocol/RelaxKonOS.ServerCenter.Tests": ("--json-contract-only",),
    "ManagedRuntimes": ("component-package-resolution-only",),
    "Tailscale": ("--offline-contracts", "--quiescence-only"),
    "Client/RelaxKonOS.Installation.Tests": (
        "--component-lifecycle-only", "--application-availability-only", "--component-refresh-only",
        "--component-selection-only", "--vsd-install-storage-only"),
    "Client/RelaxKonOS.FileServices.Tests": ("--editor-write-only",),
    "Client/RelaxKonOS.WindowPreviews.Tests": (
        "--notepad-only", "--project-editor-only", "--registry-capability-only", "--welcome-only",
        "--fused-apps-only", "--desktop-actions-only", "--server-installation-dialogs-only", "--roapp-catalog-only"),
    "Client/RelaxKonOS.TaskManager.Tests": ("",),
    "Client/RelaxKonOS.WorkspacePreferences.Tests": ("",),
    "Client/RelaxKonOS.Wallpaper.Tests": ("",),
    "Client/RelaxKonOS.ServerCenter.Tests": (
        "--auth-cancellation-only", "--ssh-cancellation-only", "--uninstall-preview-only"),
}


def command(*args):
    return subprocess.check_output(args, cwd=ROOT, text=True).strip()


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--suite", action="append", choices=SUITES)
    args = parser.parse_args()
    scratch = ROOT / ".tmp"
    scratch.mkdir(exist_ok=True)
    run = Path(tempfile.mkdtemp(prefix="p1-offline-", dir=scratch))
    print(run.relative_to(ROOT), flush=True)
    env = dict(os.environ, TMP=str(run), TEMP=str(run), TMPDIR=str(run), DOTNET_CLI_UI_LANGUAGE="en-US")
    head = command("git", "rev-parse", "HEAD")
    evidence = dict(commit=head, dirty=bool(command("git", "status", "--porcelain")), environment="E0",
                    platform=platform.system(), architecture=platform.machine(), sdk=command("dotnet", "--version"),
                    runner=digest(Path(__file__)), results=[])
    failed = False

    def execute(project, case, argv, artifact=None):
        nonlocal failed
        entry = dict(project=project.relative_to(ROOT).as_posix(), case=case,
                     started=datetime.datetime.now(datetime.timezone.utc).isoformat())
        if artifact:
            entry["testAssembly"] = digest(artifact)
        # Retain only numeric counts and fixed diagnostic identifiers, never raw test logs.
        proc = subprocess.run(argv, env=env, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                              text=True, errors="replace")
        output = proc.stdout
        entry.update(exit=proc.returncode,
                     passLines=len(re.findall(r"(?im)^(?:pass(?:ed)?\b|.*\bchecks? passed\b)", output)),
                     skipLines=len(re.findall(r"(?im)^\s*(?:skip(?:ped)?\b|跳过)", output)),
                     diagnostics=sorted(set(re.findall(r"\b(?:[A-Z]{2,6}\d{4}|[A-Za-z][A-Za-z0-9]+Exception)\b", output))) if proc.returncode else [])
        if "SKIP directory symlink creation: Windows host lacks symlink privilege." in output:
            entry["skipReason"] = "windows.symlink.privilege"
        if "TailscaleQuiescenceChecks" in output and "Win32Exception (5)" in output:
            entry["failureReason"] = "windows.fixture.start.denied"
        evidence["results"].append(entry)
        (run / "results.json").write_text(json.dumps(evidence, indent=2) + "\n", encoding="utf-8")
        print(project.parent.name, case, proc.returncode, entry["passLines"], entry["skipLines"],
              *entry["diagnostics"][:5], flush=True)
        failed |= proc.returncode != 0 or entry["skipLines"] > 0
        return proc.returncode == 0

    for name in args.suite or SUITES:
        folder = ROOT / "Tests" / name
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
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
