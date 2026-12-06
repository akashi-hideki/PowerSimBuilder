
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[1]

PROJECT = ROOT / "tests" / "PowerSimBuilder.UITests" / "PowerSimBuilder.UITests.csproj"

SOURCE = (
    ROOT / "tests" / "PowerSimBuilder.UITests"
    / "bin" / "Debug" / "net10.0-windows" / "Screenshots"
)

SCREENSHOTS = {
    "01_app_initial": "01_app_initial.png",
    "02_python_editor": "02_python_editor.png",
    "03_demo_canvas": "03_demo_canvas.png",
}

PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"


def main():
    # Read the version from the repository.
    version = (ROOT / "VERSION").read_text(
        encoding="utf-8-sig"
    ).strip()

    if not re.fullmatch(r"v?\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?", version):
        raise SystemExit(f"[ERROR] Invalid VERSION: {version!r}")

    version = version.removeprefix("v")
    destination = ROOT / "docs" / "screenshots" / f"v{version}"

    print(f"[INFO] Screenshot version: v{version}")

    # Remember existing files so stale screenshots are not copied.
    existing = {
        p.name for p in SOURCE.glob("*.png")
    } if SOURCE.exists() else set()

    started = time.time_ns()

    # Build and execute only the screenshot tests.
    command = [
        "dotnet",
        "test",
        str(PROJECT),
        "-c", "Debug",
        "--filter", "Category=Screenshot",
        "--logger", "console;verbosity=minimal",
    ]

    print("[INFO] Running screenshot tests...")
    result = subprocess.run(command, cwd=ROOT)

    if result.returncode != 0:
        raise SystemExit(
            f"[ERROR] Screenshot tests failed: {result.returncode}"
        )

    # Find the newest newly-generated image for each screenshot.
    selected = {}

    for prefix, filename in SCREENSHOTS.items():
        candidates = [
            p for p in SOURCE.glob(f"{prefix}_*.png")
            if p.name not in existing
            and p.stat().st_mtime_ns >= started - 2_000_000_000
        ]

        if not candidates:
            raise SystemExit(
                f"[ERROR] New screenshot not found: {prefix}"
            )

        selected[filename] = max(
            candidates,
            key=lambda p: p.stat().st_mtime_ns,
        )

    # Validate all images before copying anything.
    for filename, source in selected.items():
        if source.read_bytes()[:8] != PNG_SIGNATURE:
            raise SystemExit(f"[ERROR] Invalid PNG: {source}")

    destination.mkdir(parents=True, exist_ok=True)

    for filename, source in selected.items():
        target = destination / filename
        shutil.copy2(source, target)
        print(
            f"[OK] {target.relative_to(ROOT)} "
            f"({target.stat().st_size:,} bytes)"
        )

    print()
    print(f"[OK] Updated {len(selected)} screenshots for v{version}")
    print("[INFO] Original test output was preserved.")


if __name__ == "__main__":
    main()
