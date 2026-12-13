#!/usr/bin/env python3
"""Tests for tools/build_installer.py (SED format, silent install extraction, uninstall script, iexpress)."""
from __future__ import annotations

import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
TOOLS = ROOT / "tools"
if str(TOOLS) not in sys.path:
    sys.path.insert(0, str(TOOLS))

import build_installer as bi  # noqa: E402


def test_render_sed_includes_long_filenames_and_quiet_cmds(tmp_path: Path):
    sed = bi.render_sed(
        source_dir=tmp_path,
        target_exe=tmp_path / "PowerSimBuilder_v1.16.0_Setup_win-x64.exe",
        friendly_name="PowerSimBuilder v1.16.0 Setup",
        files=["install_gui.ps1", "payload.zip"],
    )
    assert "UseLongFileName=1" in sed
    assert "AdminQuietInstCmd=" in sed
    assert "install_gui.ps1" in sed
    assert "payload.zip" in sed


def test_silent_install_extracts_nested_layout_and_writes_uninstaller(tmp_path: Path):
    pkg = tmp_path / "pkg"
    pkg.mkdir()
    zpath = pkg / "payload.zip"
    root_prefix = "PowerSimBuilder_v1.16.0_win-x64"
    with zipfile.ZipFile(zpath, "w") as zf:
        zf.writestr(f"{root_prefix}/PowerSimBuilder.exe", "MZ-DUMMY-EXE")
        zf.writestr(f"{root_prefix}/runtimes/win-x64/native/Scintilla.dll", "DLL-BYTES")
        zf.writestr(f"{root_prefix}/docs/TUTORIAL_AI_PROMPT_FREEPLAN.en.md", "# Tutorial")

    ps1 = pkg / "install_gui.ps1"
    ps1.write_text(bi.INSTALL_GUI_PS1.replace("__VERSION__", "1.16.0"), encoding="utf-8-sig")

    dest = tmp_path / "installed"
    r = subprocess.run(
        [
            "powershell.exe",
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            str(ps1),
            "-Silent",
            "-InstallDir",
            str(dest),
            "-SkipPythonSetup",
            "-SkipShortcuts",
            "-SkipRegistry",
            "-SkipLaunch",
        ],
        capture_output=True,
        text=True,
        check=True,
    )
    assert r.returncode == 0
    assert (dest / "PowerSimBuilder.exe").read_text(encoding="utf-8") == "MZ-DUMMY-EXE"
    assert (dest / "runtimes" / "win-x64" / "native" / "Scintilla.dll").is_file()
    assert (dest / "docs" / "TUTORIAL_AI_PROMPT_FREEPLAN.en.md").is_file()
    assert (dest / "uninstall.ps1").is_file()


def test_create_setup_exe_builds_standalone_exe_via_iexpress(tmp_path: Path):
    if not (shutil.which("iexpress") or shutil.which("iexpress.exe")):
        return
    zpath = tmp_path / "PowerSimBuilder_v1.16.0_win-x64.zip"
    with zipfile.ZipFile(zpath, "w") as zf:
        zf.writestr("PowerSimBuilder_v1.16.0_win-x64/PowerSimBuilder.exe", "MZ-DUMMY")

    out_exe = tmp_path / "dist" / "PowerSimBuilder_v1.16.0_Setup_win-x64.exe"
    res = bi.create_setup_exe(zpath, out_exe, "1.16.0")
    assert res.is_file()
    assert res.stat().st_size > 100000
    assert (out_exe.parent / f"{out_exe.name}.sha256").is_file()
