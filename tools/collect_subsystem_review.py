#!/usr/bin/env python3
"""
Collect a focused PowerSimBuilder subsystem-registration review bundle.

Run from the repository root:
    python .\tools\collect_subsystem_review.py

Optional:
    python .\tools\collect_subsystem_review.py --output .\tmp\subsystem_review.zip
    python .\tools\collect_subsystem_review.py --include-worktree-diff

The script is read-only with respect to the repository. It writes only the ZIP
and a temporary staging directory under --output's parent (the staging
directory is removed after a successful ZIP).
"""
from __future__ import annotations

import argparse
import datetime as dt
import fnmatch
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import zipfile


FIXED_FILES = [
    # Subsystem registration/export path
    "CanvasForm/MainForm.cs",
    "ComponentEdit/RegisterSubsystemDialog.cs",
    "ComponentEdit/ComponentScanner.cs",
    "parts/SubsystemExporter.cs",
    "parts/SubsystemComponentScanner.cs",
    "tools/export_subsystem.py",
    "tools/package_subsystem.py",
    # Relevant tests
    "tests/PowerSimBuilder.UITests/Collections.cs",
    "tests/PowerSimBuilder.UITests/SubsystemRegisterQ1ToQ6Tests.cs",
    "tests/PowerSimBuilder.UITests/SubsystemRegisterSmokeTests.cs",
    "tests/PowerSimBuilder.UITests/SubsystemRegisterE2ETests.cs",
    "tests/test_subsystem_export_qa.py",
    # Project/build and localization context
    "PowerSimBuilder.csproj",
    "Directory.Build.props",
    "Directory.Build.targets",
    "global.json",
    "pyproject.toml",
    "requirements.txt",
    "Resources/i18n/en.json",
    "Resources/i18n/zh.json",
]

# These directories often contain the component APIs and runtime contracts
# needed to assess generated subsystem behavior. Only source/config files are
# included; build outputs, user data, binaries, and generated files are omitted.
SOURCE_DIRS = [
    "parts",
    "ComponentEdit",
    "python_runtime",
    "tests",
]

ALLOWED_SUFFIXES = {
    ".cs", ".py", ".json", ".yaml", ".yml", ".xml", ".csproj",
    ".props", ".targets", ".toml", ".md",
}
EXCLUDED_DIR_NAMES = {
    ".git", ".vs", "bin", "obj", "__pycache__", ".pytest_cache",
    "node_modules", "venv", ".venv", "user_components", "user_physics_models",
    "Pallets", "dist", "tmp", "artifacts",
}
EXCLUDED_NAME_PATTERNS = [
    "*.user", "*.suo", "*.cache", "*.pyc", "*.pyd", "*.dll", "*.exe",
    "*.zip", "*.7z", "*.db", "*.sqlite", "*.log", "*.bak", "*.pem",
    "*.key", "*.pfx", "*.p12", "*secret*", "*credential*", "*token*",
]
MAX_FILE_BYTES = 2 * 1024 * 1024


def run_git(root: Path, *args: str) -> tuple[int, str]:
    try:
        p = subprocess.run(
            ["git", *args], cwd=root, text=True,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
            encoding="utf-8", errors="replace", timeout=30,
        )
        return p.returncode, p.stdout
    except (OSError, subprocess.TimeoutExpired) as exc:
        return 127, f"[git command unavailable/failed: {exc}]\n"


def is_excluded(path: Path) -> bool:
    if any(part in EXCLUDED_DIR_NAMES for part in path.parts):
        return True
    name = path.name.lower()
    return any(fnmatch.fnmatch(name, pat.lower()) for pat in EXCLUDED_NAME_PATTERNS)


def safe_read(path: Path) -> bytes | None:
    try:
        if path.is_symlink() or not path.is_file():
            return None
        if path.stat().st_size > MAX_FILE_BYTES:
            return None
        return path.read_bytes()
    except OSError:
        return None


def add_bytes(zf: zipfile.ZipFile, archive_name: str, data: bytes) -> None:
    zf.writestr(archive_name.replace("\\", "/"), data)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", default=".", help="Repository root (default: current directory)")
    parser.add_argument("--output", help="ZIP output path (default: tmp/subsystem_review_<timestamp>.zip)")
    parser.add_argument(
        "--include-worktree-diff", action="store_true",
        help="Also include unstaged diff; staged diff and status are always collected.",
    )
    parser.add_argument(
        "--no-source-directories", action="store_true",
        help="Collect only the fixed files and Git/project metadata.",
    )
    args = parser.parse_args()

    root = Path(args.root).resolve()
    if not (root / ".git").exists() and not (root / ".git").is_file():
        print(f"ERROR: {root} does not look like a Git working tree.", file=sys.stderr)
        return 2

    stamp = dt.datetime.now().strftime("%Y%m%d_%H%M%S")
    output = Path(args.output).resolve() if args.output else root / "tmp" / f"subsystem_review_{stamp}.zip"
    output.parent.mkdir(parents=True, exist_ok=True)
    if output.exists():
        print(f"ERROR: output already exists; refusing to overwrite: {output}", file=sys.stderr)
        return 2

    files: dict[str, bytes] = {}
    missing: list[str] = []
    skipped_large: list[str] = []

    candidates = set(FIXED_FILES)
    if not args.no_source_directories:
        for rel_dir in SOURCE_DIRS:
            base = root / rel_dir
            if not base.exists():
                continue
            for p in base.rglob("*"):
                rel = p.relative_to(root)
                if is_excluded(rel):
                    continue
                if p.is_file() and p.suffix.lower() in ALLOWED_SUFFIXES:
                    candidates.add(rel.as_posix())

    for rel in sorted(candidates):
        path = root / rel
        data = safe_read(path)
        if data is None:
            if path.exists() and path.is_file() and path.stat().st_size > MAX_FILE_BYTES:
                skipped_large.append(rel)
            elif rel in FIXED_FILES:
                missing.append(rel)
            continue
        files[rel] = data

    # Git and environment facts are captured as text, not by copying the .git folder.
    metadata: dict[str, str] = {}
    commands = {
        "git/status_short.txt": ("status", "--short", "--branch"),
        "git/head.txt": ("rev-parse", "HEAD"),
        "git/branch.txt": ("branch", "--show-current"),
        "git/recent_log.txt": ("log", "-12", "--oneline", "--decorate"),
        "git/staged_diff.patch": ("diff", "--cached", "--no-ext-diff", "--no-renames"),
        "git/tracked_diff_stat.txt": ("diff", "--stat", "HEAD"),
        "git/tags_recent.txt": ("tag", "--sort=-creatordate", "--list"),
    }
    if args.include_worktree_diff:
        commands["git/unstaged_diff.patch"] = ("diff", "--no-ext-diff", "--no-renames")

    for name, cmd in commands.items():
        rc, output_text = run_git(root, *cmd)
        metadata[name] = f"$ git {' '.join(cmd)}\n[exit={rc}]\n{output_text}"

    metadata["environment.txt"] = (
        f"Collected: {dt.datetime.now().isoformat(timespec='seconds')}\n"
        f"Repository root: {root}\n"
        f"Python: {sys.version}\n"
        f"Platform: {sys.platform}\n"
        f"Include worktree diff: {args.include_worktree_diff}\n"
        f"Source directories scanned: {', '.join(SOURCE_DIRS) if not args.no_source_directories else '(disabled)'}\n"
        f"Maximum individual file size: {MAX_FILE_BYTES} bytes\n"
    )
    metadata["collection_notes.txt"] = (
        "This bundle is intended for reviewing subsystem registration/export.\n"
        "It contains selected source/configuration files and Git metadata.\n"
        "It deliberately excludes .git internals, binaries, build outputs, logs,\n"
        "local user component/model folders, and files matching secret-like names.\n"
        "Review the manifest before sharing. Git diffs may contain code or comments\n"
        "that should not be shared outside the intended review group.\n"
    )

    manifest_lines = [
        "PowerSimBuilder subsystem review bundle",
        f"Created: {dt.datetime.now().isoformat(timespec='seconds')}",
        f"Repository: {root}",
        f"Files collected: {len(files)}",
        "",
        "[Included source/configuration files]",
        *sorted(files),
        "",
        "[Git/environment metadata]",
        *sorted(metadata),
        "",
        "[Fixed files not found]",
        *(missing or ["(none)"]),
        "",
        "[Files skipped because they exceeded the size limit]",
        *(skipped_large or ["(none)"]),
    ]
    metadata["MANIFEST.txt"] = "\n".join(manifest_lines) + "\n"

    with zipfile.ZipFile(output, "x", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as zf:
        for rel, data in sorted(files.items()):
            add_bytes(zf, f"source/{rel}", data)
        for rel, text in sorted(metadata.items()):
            add_bytes(zf, rel, text.encode("utf-8"))

    digest = hashlib.sha256(output.read_bytes()).hexdigest()
    print(f"Created: {output}")
    print(f"Size: {output.stat().st_size:,} bytes")
    print(f"SHA256: {digest}")
    print(f"Source/config files: {len(files)}")
    print(f"Missing fixed files: {len(missing)}")
    print(f"Skipped large files: {len(skipped_large)}")
    print("Review MANIFEST.txt before sharing.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
