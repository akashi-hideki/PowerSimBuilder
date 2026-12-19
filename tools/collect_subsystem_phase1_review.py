
#!/usr/bin/env python3
"""
Collect PowerSimBuilder Phase 1 subsystem review sources.

Run from repository root:
    python .\tools\collect_subsystem_phase1_review.py

Output:
    tmp\subsystem_phase1_review_YYYYMMDD_HHMMSS.zip

Repository files are read-only. Existing output files are never overwritten.
"""

from __future__ import annotations

import argparse
import datetime
import fnmatch
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import zipfile


MAX_FILE_SIZE = 2 * 1024 * 1024

SOURCE_DIRECTORIES = [
    "CanvasForm",
    "ComponentEdit",
    "parts",
    "python_runtime",
    "src/python_runtime",
]

FIXED_FILES = [
    "PowerSimBuilder.csproj",
    "Directory.Build.props",
    "Directory.Build.targets",
    "global.json",
    "tools/export_subsystem.py",
    "tools/package_subsystem.py",
    "tools/package_release.py",
    "tests/test_subsystem_export_qa.py",
    "tests/PowerSimBuilder.UITests/Collections.cs",
    "tests/PowerSimBuilder.UITests/SubsystemRegisterQ1ToQ6Tests.cs",
    "tests/PowerSimBuilder.UITests/SubsystemRegisterSmokeTests.cs",
    "tests/PowerSimBuilder.UITests/SubsystemRegisterE2ETests.cs",
]

EXCLUDED_DIRS = {
    ".git", ".vs", "bin", "obj",
    "__pycache__", ".pytest_cache",
    "node_modules", ".venv", "venv",
    "tmp", "dist", "artifacts",
    "Pallets", "user_components",
    "user_physics_models",
}

EXCLUDED_PATTERNS = [
    "*.dll", "*.exe", "*.pdb",
    "*.zip", "*.7z", "*.rar",
    "*.pyc", "*.pyd",
    "*.log", "*.cache",
    "*.db", "*.sqlite",
    "*.bak", "*.user", "*.suo",
    "*.pem", "*.key", "*.pfx",
    "*.p12",
]

ALLOWED_SUFFIXES = {
    ".cs", ".py", ".json", ".yaml", ".yml",
    ".xml", ".csproj", ".props", ".targets",
    ".toml", ".md", ".txt",
}


def git(root: Path, *args: str) -> tuple[int, str]:
    try:
        result = subprocess.run(
            ["git", *args],
            cwd=root,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=60,
        )
        return result.returncode, result.stdout
    except Exception as exc:
        return 1, f"ERROR: {exc}\n"


def excluded(path: Path) -> bool:
    if any(part.lower() in EXCLUDED_DIRS for part in path.parts):
        return True

    return any(
        fnmatch.fnmatch(path.name.lower(), pattern.lower())
        for pattern in EXCLUDED_PATTERNS
    )


def read_file(path: Path):
    try:
        if path.is_symlink() or not path.is_file():
            return None

        if path.stat().st_size > MAX_FILE_SIZE:
            return None

        return path.read_bytes()

    except OSError:
        return None


def collect_sources(root: Path):
    candidates = set(FIXED_FILES)
    scanned_directories = []

    for directory in SOURCE_DIRECTORIES:
        base = root / directory

        if not base.is_dir():
            continue

        scanned_directories.append(directory)

        for path in base.rglob("*"):
            relative = path.relative_to(root)

            if excluded(relative):
                continue

            if not path.is_file():
                continue

            if path.suffix.lower() not in ALLOWED_SUFFIXES:
                continue

            candidates.add(relative.as_posix())

    collected = {}
    missing = []
    skipped = []

    for relative in sorted(candidates):
        path = root / relative

        if excluded(Path(relative)):
            continue

        data = read_file(path)

        if data is None:
            if path.is_file():
                skipped.append(relative)
            elif relative in FIXED_FILES:
                missing.append(relative)
            continue

        collected[relative] = data

    return collected, missing, skipped, scanned_directories


def collect_git(root: Path):
    commands = {
        "git/status.txt": (
            "status", "--short", "--branch"
        ),
        "git/head.txt": (
            "rev-parse", "HEAD"
        ),
        "git/branch.txt": (
            "branch", "--show-current"
        ),
        "git/recent_log.txt": (
            "log", "-20", "--oneline", "--decorate"
        ),
        "git/tracked_files.txt": (
            "ls-files"
        ),
        "git/staged_diff.patch": (
            "diff", "--cached", "--no-ext-diff"
        ),
        "git/unstaged_diff.patch": (
            "diff", "--no-ext-diff"
        ),
        "git/diff_stat.txt": (
            "diff", "HEAD", "--stat"
        ),
        "git/untracked_files.txt": (
            "ls-files", "--others", "--exclude-standard"
        ),
    }

    results = {}

    for filename, command in commands.items():
        code, output = git(root, *command)

        results[filename] = (
            f"$ git {' '.join(command)}\n"
            f"[exit={code}]\n{output}"
        )

    return results


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root",
        default=".",
        help="Repository root",
    )
    parser.add_argument(
        "--output",
        default=None,
        help="Optional ZIP output path",
    )

    args = parser.parse_args()

    root = Path(args.root).resolve()

    if not (root / ".git").exists():
        print("ERROR: Git repository not found.")
        return 2

    timestamp = datetime.datetime.now().strftime(
        "%Y%m%d_%H%M%S"
    )

    output = (
        Path(args.output).resolve()
        if args.output
        else root / "tmp" /
        f"subsystem_phase1_review_{timestamp}.zip"
    )

    if output.exists():
        print(f"ERROR: Output already exists: {output}")
        return 2

    output.parent.mkdir(parents=True, exist_ok=True)

    print("Collecting source files...")

    sources, missing, skipped, scanned = collect_sources(root)
    metadata = collect_git(root)

    metadata["collection/environment.txt"] = (
        f"Timestamp: {datetime.datetime.now().isoformat()}\n"
        f"Repository: {root}\n"
        f"Python: {sys.version}\n"
        f"Platform: {sys.platform}\n"
        f"Maximum file size: {MAX_FILE_SIZE}\n"
    )

    metadata["collection/notes.txt"] = """
PowerSimBuilder Phase 1 subsystem review.

Main review subjects:
1. External subsystem parameter management.
2. ComponentDescriptor and ParameterDescriptor.
3. ParametersEditorForm.
4. Python runtime component update behavior.
5. Description persistence.
6. Project IsModified preservation.
7. Safe subsystem overwrite.
8. Generated Python/YAML compatibility.
9. Release package inclusion.

This archive excludes binaries, build outputs, local user data,
Git internals and common secret-file extensions.

Review all contents before external sharing.
Git diffs may contain sensitive source information.
"""

    manifest = [
        "PowerSimBuilder Phase 1 Review",
        f"Created: {timestamp}",
        f"Repository: {root}",
        f"Source files: {len(sources)}",
        "",
        "=== Scanned directories ===",
        *scanned,
        "",
        "=== Included files ===",
        *sorted(sources),
        "",
        "=== Missing fixed files ===",
        *(missing or ["None"]),
        "",
        "=== Skipped files ===",
        *(skipped or ["None"]),
        "",
        "=== Git metadata ===",
        *sorted(metadata),
    ]

    metadata["MANIFEST.txt"] = "\n".join(manifest) + "\n"

    print(f"Source files: {len(sources)}")
    print(f"Missing fixed files: {len(missing)}")
    print(f"Skipped files: {len(skipped)}")

    print("Creating ZIP...")

    try:
        with zipfile.ZipFile(
            output,
            "x",
            compression=zipfile.ZIP_DEFLATED,
            compresslevel=6,
        ) as archive:

            for relative, data in sorted(sources.items()):
                archive.writestr(
                    f"source/{relative}",
                    data,
                )

            for relative, content in sorted(metadata.items()):
                archive.writestr(
                    relative,
                    content.encode("utf-8"),
                )

    except Exception:
        if output.exists():
            output.unlink()
        raise

    digest = hashlib.sha256(output.read_bytes()).hexdigest()

    print()
    print("========== COMPLETE ==========")
    print(f"ZIP: {output}")
    print(f"Size: {output.stat().st_size:,} bytes")
    print(f"SHA256: {digest}")
    print()
    print("Please inspect MANIFEST.txt before sharing.")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
