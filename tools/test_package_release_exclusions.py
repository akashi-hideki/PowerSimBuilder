
from pathlib import Path
import runpy
import shutil
import tempfile

module = runpy.run_path("tools/package_release.py")

stage = Path("tmp/release_stage/PowerSimBuilder_v1.14.0_win-x64")
assert stage.is_dir(), f"Stage not found: {stage}"

ignore = module["ignore"]
is_excluded = module["is_excluded_package_file"]

original_bad = [
    p.relative_to(stage).as_posix()
    for p in stage.rglob("*")
    if p.is_file() and is_excluded(p.name)
]

print(f"Original excluded candidates: {len(original_bad)}")

with tempfile.TemporaryDirectory(
    prefix="psb_pkg_test_",
    dir="tmp",
) as temp_dir:
    destination = Path(temp_dir) / "stage"

    shutil.copytree(stage, destination, ignore=ignore)

    remaining = [
        p.relative_to(destination).as_posix()
        for p in destination.rglob("*")
        if p.is_file() and is_excluded(p.name)
    ]

    file_count = sum(
        1 for p in destination.rglob("*") if p.is_file()
    )

    print(f"Copied package files: {file_count}")
    print(f"Excluded files remaining: {len(remaining)}")

    for name in remaining:
        print(f"ERROR: {name}")

    assert not remaining, remaining

    required = [
        "PowerSimBuilder.exe",
        "LICENSE",
        "THIRD-PARTY-NOTICES.md",
    ]

    for rel in required:
        assert (destination / rel).is_file(), f"Missing: {rel}"
        print(f"KEEP: {rel}")

print("PASS: exclusion and required-file checks")
