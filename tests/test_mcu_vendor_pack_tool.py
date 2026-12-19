"""Tests for tools/mcu_vendor_pack_tool.py (standalone vendor pack builder & validator)."""

from __future__ import annotations

import hashlib
import json
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

import pytest

REPO_ROOT = Path(__file__).resolve().parent.parent
TOOL_PATH = REPO_ROOT / "tools" / "mcu_vendor_pack_tool.py"

sys.path.insert(0, str(REPO_ROOT / "tools"))
import mcu_vendor_pack_tool as vpt  # noqa: E402


def test_validate_builtin_arm_vendor_pack():
    builtin = REPO_ROOT / "Resources" / "mcu_vendors" / "arm_cortex_m_popular.json"
    rep = vpt.validate_target(builtin)
    assert rep.ok, f"Unexpected errors: {rep.errors}"
    assert rep.pack_id == "arm_cortex_m_popular"
    assert rep.profiles_count >= 6


def test_scaffold_add_profile_package_and_install(tmp_path: Path, monkeypatch: pytest.MonkeyPatch):
    ws = tmp_path / "private_ws"
    json_path = vpt.scaffold_workspace(
        out_dir=ws,
        pack_id="acme_private_mcu",
        vendor="ACME Private Team",
        chip_id="acme_m4_160",
        family="ACME-M4",
        clock_hz=160_000_000,
        prescaler=160,
        custom_component="AcmePwmTimer",
    )
    assert json_path.is_file()
    assert (ws / "user_components" / "AcmePwmTimer" / "subsystem.py").is_file()
    assert (ws / "user_components" / "AcmePwmTimer" / "subsystem.yaml").is_file()

    rep_ws = vpt.validate_target(ws)
    assert rep_ws.ok, f"Workspace validation errors: {rep_ws.errors}"
    assert rep_ws.custom_components == ["AcmePwmTimer"]

    # Add a second profile
    p2 = vpt.build_default_profile(
        chip_id="acme_m7_400",
        family="ACME-M7",
        clock_hz=400_000_000,
        default_prescaler=400,
    )
    count = vpt.add_profile_to_json(json_path, p2)
    assert count == 2
    with pytest.raises(ValueError, match="already exists"):
        vpt.add_profile_to_json(json_path, p2, replace=False)
    assert vpt.add_profile_to_json(json_path, p2, replace=True) == 2

    # Package to ZIP + SHA256
    dist_dir = tmp_path / "dist"
    zip_path, sha_path, rep_zip = vpt.package_vendor_pack(ws, dist_dir)
    assert zip_path.is_file()
    assert sha_path.is_file()
    assert rep_zip.ok
    assert rep_zip.profiles_count == 2
    assert rep_zip.custom_components == ["AcmePwmTimer"]

    expected_sha = hashlib.sha256(zip_path.read_bytes()).hexdigest()
    assert sha_path.read_text(encoding="utf-8").startswith(expected_sha)

    # Install into shared user folder via PSB_MCU_VENDORS_DIR
    user_vendors = tmp_path / "user_vendors"
    monkeypatch.setenv("PSB_MCU_VENDORS_DIR", str(user_vendors))
    res_user = vpt.install_vendor_pack(zip_path, scope="user")
    assert res_user["ok"] is True
    assert (user_vendors / "acme_private_mcu.json").is_file()

    # Install into a private project folder (packs + user_components)
    proj_dir = tmp_path / "my_private_project"
    proj_dir.mkdir()
    res_proj = vpt.install_vendor_pack(zip_path, scope="project", project_dir=proj_dir)
    assert res_proj["installed_components"] == ["AcmePwmTimer"]
    assert (proj_dir / "mcu_vendors" / "acme_private_mcu.json").is_file()
    assert (proj_dir / "user_components" / "AcmePwmTimer" / "subsystem.py").is_file()


def test_validation_rejects_bad_schema_and_zip_slip(tmp_path: Path):
    bad_json = tmp_path / "bad.json"
    bad_json.write_text(
        json.dumps(
            {
                "schema_version": 1,
                "pack_id": "123-invalid!",
                "vendor": "",
                "profiles": [
                    {
                        "id": "dup",
                        "clock_hz": -10,
                        "default_prescaler": 0,
                        "count_modes": ["invalid_mode"],
                    },
                    {"id": "dup", "clock_hz": 1000, "default_prescaler": 1},
                ],
            }
        ),
        encoding="utf-8",
    )
    rep = vpt.validate_target(bad_json)
    assert not rep.ok
    fields = {e.field for e in rep.errors}
    assert "pack_id" in fields
    assert "vendor" in fields
    assert "profiles[0].clock_hz" in fields
    assert "profiles[0].default_prescaler" in fields
    assert "profiles[0].count_modes" in fields
    assert "profiles[1].id" in fields

    # Zip-slip detection
    bad_zip = tmp_path / "evil.zip"
    with zipfile.ZipFile(bad_zip, "w") as zf:
        zf.writestr("../escape.json", "{}")
    rep_zip = vpt.validate_target(bad_zip)
    assert not rep_zip.ok
    assert any("traversal" in e.message.lower() for e in rep_zip.errors)


def test_validation_rejects_broken_custom_component():
    issues_kw = vpt.validate_custom_component_source("class", "class x: pass")
    assert issues_kw

    issues_syntax = vpt.validate_custom_component_source("GoodName", "def broken(:")
    assert issues_syntax

    issues_missing_cls = vpt.validate_custom_component_source("ExpectedTimer", "x = 1")
    assert issues_missing_cls


def test_true_standalone_copied_script_runs_outside_repo(tmp_path: Path):
    """Verify copying mcu_vendor_pack_tool.py alone works without repo on PYTHONPATH."""
    isolated_dir = tmp_path / "isolated_vendor_pc"
    isolated_dir.mkdir()
    copied_tool = isolated_dir / "mcu_vendor_pack_tool.py"
    shutil.copy2(TOOL_PATH, copied_tool)

    import os

    full_env = dict(os.environ)
    full_env.pop("PYTHONPATH", None)

    ws = isolated_dir / "vendor_pack_ws"
    subprocess.run(
        [
            sys.executable,
            str(copied_tool),
            "init",
            str(ws),
            "--pack-id",
            "standalone_vendor",
            "--vendor",
            "External Co",
            "--custom-component",
            "ExtTimer",
        ],
        cwd=isolated_dir,
        env=full_env,
        check=True,
    )
    val = subprocess.run(
        [sys.executable, str(copied_tool), "validate", str(ws), "--json"],
        cwd=isolated_dir,
        env=full_env,
        capture_output=True,
        text=True,
        check=True,
    )
    data = json.loads(val.stdout)
    assert data["ok"] is True
    assert data["custom_components"] == ["ExtTimer"]

    pkg = subprocess.run(
        [sys.executable, str(copied_tool), "package", str(ws), "--out", str(isolated_dir / "out")],
        cwd=isolated_dir,
        env=full_env,
        check=True,
    )
    assert pkg.returncode == 0
    assert (isolated_dir / "out" / "standalone_vendor_v1.0.0.zip").is_file()
