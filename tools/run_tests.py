"""Run the game's C# tests from the command line, even while Unity has the project open.

    python tools/run_tests.py            the smoke tests: run these after every change
    python tools/run_tests.py full       every test (what CI does on each push)
    python tools/run_tests.py --import   run Import All first (after changing GameData JSON
                                         that hasn't been imported in Unity yet)

Unity locks an open project, so the tests run in a copy kept in the temp folder. Only
changed files are copied over, and the copy keeps its own Library, so only the very
first run is slow (several minutes). Nothing here ever writes to the project itself.

Set UNITY_EXE if Unity isn't where the Hub puts it.
"""
import argparse
import os
import pathlib
import platform
import re
import shutil
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
COPY = pathlib.Path(tempfile.gettempdir()) / "unnamed-card-game-tests"
MIRRORED = ("Assets", "Packages", "ProjectSettings")
IMPORT_ALL = "Game.Cards.EditorTools.CardPipeline.ImportAll"
TIMEOUT_SECONDS = 30 * 60


def unity_exe() -> pathlib.Path:
    if os.environ.get("UNITY_EXE"):
        return pathlib.Path(os.environ["UNITY_EXE"])
    text = (ROOT / "ProjectSettings/ProjectVersion.txt").read_text(encoding="utf-8")
    version = re.search(r"m_EditorVersion: (\S+)", text).group(1)
    return {
        "Windows": pathlib.Path(f"C:/Program Files/Unity/Hub/Editor/{version}/Editor/Unity.exe"),
        "Darwin": pathlib.Path(f"/Applications/Unity/Hub/Editor/{version}/Unity.app/Contents/MacOS/Unity"),
    }.get(platform.system(), pathlib.Path.home() / f"Unity/Hub/Editor/{version}/Editor/Unity")


def mirror(source: pathlib.Path, target: pathlib.Path) -> int:
    """Makes target match source; returns how many files changed. Only ever called on COPY."""
    changed, wanted = 0, set()
    for path in source.rglob("*"):
        rel = path.relative_to(source)
        wanted.add(rel)
        there = target / rel
        if path.is_dir():
            there.mkdir(parents=True, exist_ok=True)
            continue
        a = path.stat()
        if there.exists():
            b = there.stat()
            if a.st_size == b.st_size and abs(a.st_mtime - b.st_mtime) < 1:
                continue
        there.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(path, there)
        changed += 1
    for path in sorted(target.rglob("*"), reverse=True):   # children before their folder
        if path.relative_to(target) in wanted:
            continue
        if path.is_dir():
            path.rmdir()
        else:
            path.unlink()
            changed += 1
    return changed


def unity(exe: pathlib.Path, log: pathlib.Path, *args: str) -> int:
    log.unlink(missing_ok=True)
    return subprocess.run(
        [str(exe), "-batchmode", "-nographics", "-projectPath", str(COPY), "-logFile", str(log), *args],
        timeout=TIMEOUT_SECONDS).returncode


def explain_failure(log: pathlib.Path) -> None:
    text = log.read_text(encoding="utf-8", errors="replace") if log.exists() else ""
    errors = sorted(set(re.findall(r"^.*error CS\d+.*$", text, re.M)))
    print("\n".join(errors[:20]) if errors else f"Unity stopped before running any test. Its log: {log}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Run the C# tests in a copy of the project.")
    parser.add_argument("suite", nargs="?", choices=("smoke", "full"), default="smoke")
    parser.add_argument("--import", dest="import_all", action="store_true",
                        help="run Import All in the copy first")
    args = parser.parse_args()

    exe = unity_exe()
    if not exe.exists():
        print(f"Unity not found at {exe}. Set UNITY_EXE to its path.")
        return 2

    started = time.time()
    if not (COPY / "Library").exists():
        print("First run: Unity has to import the whole project, which takes several minutes.")
    COPY.mkdir(parents=True, exist_ok=True)
    changed = sum(mirror(ROOT / name, COPY / name) for name in MIRRORED)
    print(f"{changed} file(s) updated in {COPY}", flush=True)

    if args.import_all:
        log = COPY / "import.log"
        if unity(exe, log, "-quit", "-executeMethod", IMPORT_ALL) != 0:
            explain_failure(log)
            return 1

    results, log = COPY / "results.xml", COPY / "tests.log"
    results.unlink(missing_ok=True)
    only_smoke = ["-testCategory", "Smoke"] if args.suite == "smoke" else []
    unity(exe, log, "-runTests", "-testPlatform", "EditMode", "-testResults", str(results), *only_smoke)
    if not results.exists():
        explain_failure(log)
        return 1

    run = ET.parse(results).getroot()
    for case in run.iter("test-case"):
        if case.get("result") == "Failed":
            print(f"\nFAILED  {case.get('fullname')}\n{(case.findtext('failure/message') or '').strip()}")
    print(f"\n{args.suite}: {run.get('passed')} passed, {run.get('failed')} failed, {run.get('skipped')} skipped; "
          f"tests took {float(run.get('duration') or 0):.0f}s, {time.time() - started:.0f}s in all")
    # No tests at all means the category is wrong, which must not look like a pass.
    return 0 if run.get("failed") == "0" and int(run.get("passed") or 0) > 0 else 1


if __name__ == "__main__":
    sys.exit(main())
