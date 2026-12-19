
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parent.parent
VERSION = "1.14.1"
TARGETS = [
    ROOT / "VERSION",
    ROOT / "PowerSimBuilder.csproj",
    ROOT / "CHANGELOG.md",
]


def read_text_preserving_encoding(path: Path):
    raw = path.read_bytes()
    bom = raw.startswith(b"\xef\xbb\xbf")
    newline = "\r\n" if b"\r\n" in raw else "\n"
    text = raw.decode("utf-8-sig")
    return text, bom, newline


def encode_text(text: str, bom: bool) -> bytes:
    data = text.encode("utf-8")
    return (b"\xef\xbb\xbf" + data) if bom else data


def main():
    # Do not overwrite pre-existing edits in release target files.
    for path in TARGETS:
        result = subprocess.run(
            ["git", "diff", "--quiet", "--", str(path.relative_to(ROOT))],
            cwd=ROOT,
        )
        if result.returncode != 0:
            raise RuntimeError(f"既存の変更があるため中止: {path.name}")

    version_text, version_bom, version_nl = read_text_preserving_encoding(
        ROOT / "VERSION"
    )
    csproj_text, csproj_bom, csproj_nl = read_text_preserving_encoding(
        ROOT / "PowerSimBuilder.csproj"
    )
    changelog_text, changelog_bom, changelog_nl = read_text_preserving_encoding(
        ROOT / "CHANGELOG.md"
    )

    if version_text.strip() != "1.14.0":
        raise RuntimeError(f"VERSION が想定外: {version_text.strip()}")

    csproj_text, count = re.subn(
        r"<Version>1\.14\.0</Version>",
        f"<Version>{VERSION}</Version>",
        csproj_text,
    )
    if count != 1:
        raise RuntimeError(f"csproj のバージョン置換数が不正: {count}")

    if "## [1.14.1]" in changelog_text:
        raise RuntimeError("CHANGELOG に v1.14.1 が既に存在します")

    section = [
        f"## [{VERSION}] - 2026-12-06",
        "",
        "### Added",
        "",
        "- Add an application screenshot gallery to the README.",
        "- Add UI screenshot capture tests and a screenshot refresh tool.",
        "",
        "### Changed",
        "",
        "- Improve release packaging exclusions and isolated staging support.",
        "- Generate the default component palette on first launch instead of",
        "  shipping a pre-generated Pallets directory.",
        "- Update third-party notices for Scintilla5.NET, Scintilla, and Lexilla.",
        "",
        "### Fixed",
        "",
        "- Remove the unused NCalc dependency.",
        "- Remove obsolete third-party notices for components no longer shipped.",
        "",
        "---",
        "",
        "",
    ]
    section_text = changelog_nl.join(section)

    marker = re.search(r"(?m)^## \[1\.14\.0\]", changelog_text)
    if not marker:
        raise RuntimeError("CHANGELOG に v1.14.0 の見出しがありません")

    changelog_text = (
        changelog_text[:marker.start()]
        + section_text
        + changelog_text[marker.start():]
    )

    version_text = VERSION + version_nl

    # All validation is complete; write only the three intended files.
    (ROOT / "VERSION").write_bytes(
        encode_text(version_text, version_bom)
    )
    (ROOT / "PowerSimBuilder.csproj").write_bytes(
        encode_text(csproj_text, csproj_bom)
    )
    (ROOT / "CHANGELOG.md").write_bytes(
        encode_text(changelog_text, changelog_bom)
    )

    print(f"[OK] VERSION = {VERSION}")
    print(f"[OK] csproj <Version> = {VERSION}")
    print(f"[OK] CHANGELOG に {VERSION} の項目を追加")
    print("[OK] 変更対象: VERSION / PowerSimBuilder.csproj / CHANGELOG.md")

    check = subprocess.run(
        ["git", "diff", "--check"],
        cwd=ROOT,
        text=True,
    )
    if check.returncode != 0:
        raise RuntimeError("git diff --check に失敗しました")

    print("\n========== RELEASE PREPARATION DIFF ==========")
    subprocess.run(
        ["git", "diff", "--", "VERSION", "PowerSimBuilder.csproj", "CHANGELOG.md"],
        cwd=ROOT,
    )
    print("\n========== WORKTREE STATUS ==========")
    subprocess.run(["git", "status", "--short"], cwd=ROOT)


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print(f"[ERROR] {exc}", file=sys.stderr)
        sys.exit(1)
