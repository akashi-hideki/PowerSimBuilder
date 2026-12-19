#!/usr/bin/env python3
"""Tests for portable .zip / .psbsubsystem subsystem package sharing & 3rd-party safety."""

from __future__ import annotations

import json
import sys
import zipfile
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parent.parent
TOOLS = REPO / "tools"
SRC = REPO / "src"
for p in (str(TOOLS), str(SRC)):
    if p not in sys.path:
        sys.path.insert(0, p)

import package_subsystem as pkg  # noqa: E402
from python_runtime import SimulationData  # noqa: E402
from python_runtime.components.controller_box import ControllerBox  # noqa: E402


def _make_sample_subsystem(uc_dir: Path, name: str = "DemoGainSub", controller_path: str = "") -> Path:
    sub_dir = uc_dir / name
    sub_dir.mkdir(parents=True, exist_ok=True)

    extra_ctrl = ""
    if controller_path:
        extra_ctrl = f'\n        self.parameters["generated_path"] = {json.dumps(controller_path)}'

    (sub_dir / "subsystem.py").write_text(
        f'''"""Sample subsystem: {name}"""
from __future__ import annotations
from python_runtime import Component, SimulationData


class {name}(Component):
    def __init__(self, comp_id: str, comp_type: str = "{name}") -> None:
        super().__init__(comp_id, comp_type)
        self.inputs = {{"u": 0.0}}
        self.outputs = {{"y": 0.0}}
        self.parameters = {{"gain": 2.5}}{extra_ctrl}

    def update(self, t: float, dt: float, sim_data: SimulationData) -> None:
        self.outputs["y"] = float(self.inputs.get("u", 0.0)) * float(self.parameters.get("gain", 2.5))
''',
        encoding="utf-8",
    )
    (sub_dir / "subsystem.yaml").write_text(
        f'''name: {name}
version: "1.2.0"
description: "Reusable 3rd-party gain block"
''',
        encoding="utf-8",
    )
    (sub_dir / "source_project.psbproj").write_bytes(b"PK\x03\x04dummy_psbproj")
    (sub_dir / "demo_main.py").write_text("# demo main\n", encoding="utf-8")
    return sub_dir


def test_export_zip_with_vendor_manifest_and_runtime_only_mode(tmp_path: Path) -> None:
    uc_src = tmp_path / "src" / "user_components"
    _make_sample_subsystem(uc_src, "AcmeGain")

    out_zip = tmp_path / "dist" / "AcmeGain.zip"
    pkg.export_package(
        "AcmeGain",
        out_zip.parent,
        user_components_dir=uc_src,
        output_file=out_zip,
        include_source=False,
        vendor="Acme Controls",
        pkg_license="MIT",
        homepage="https://example.invalid/acme",
        tags=["thermal", "pid"],
    )
    assert out_zip.is_file()

    with zipfile.ZipFile(out_zip, "r") as zf:
        names = set(zf.namelist())
        assert "manifest.json" in names
        assert "subsystem.py" in names
        assert "source_project.psbproj" not in names
        assert "demo_main.py" not in names
        man = json.loads(zf.read("manifest.json").decode("utf-8"))
        assert man["vendor"] == "Acme Controls"
        assert man["license"] == "MIT"
        assert man["ip_mode"] == "runtime_only"
        assert man["tags"] == ["thermal", "pid"]
        assert man["safety_scan"]["level"] == "clean"
        assert "subsystem.py" in man["files"]

    report = pkg.inspect_package(out_zip)
    assert report["checksum_status"] == "verified"
    assert report["safety_level"] == "clean"
    assert report["has_source_project"] is False
    assert report["inputs"] == ["u"]
    assert report["outputs"] == ["y"]

    uc_dst = tmp_path / "dst" / "user_components"
    installed = pkg.import_package(out_zip, user_components_dir=uc_dst)
    assert (installed / "subsystem.py").is_file()
    assert (installed / "manifest.json").is_file()
    assert not (installed / "source_project.psbproj").exists()


def test_import_alias_avoids_collision_and_remains_executable(tmp_path: Path) -> None:
    uc_src = tmp_path / "src" / "user_components"
    _make_sample_subsystem(uc_src, "FilterBlock")
    archive = tmp_path / "FilterBlock.zip"
    pkg.export_package(
        "FilterBlock",
        archive.parent,
        user_components_dir=uc_src,
        output_file=archive,
        vendor="PartnerB",
        pkg_license="Apache-2.0",
    )

    uc_dst = tmp_path / "dst" / "user_components"
    _make_sample_subsystem(uc_dst, "FilterBlock")  # local block already exists!

    with pytest.raises(FileExistsError):
        pkg.import_package(archive, user_components_dir=uc_dst, overwrite=False)

    aliased_dir = pkg.import_package(
        archive, user_components_dir=uc_dst, alias="PartnerB_FilterBlock"
    )
    assert aliased_dir.name == "PartnerB_FilterBlock"

    sys.path.insert(0, str(tmp_path / "dst"))
    try:
        mod = __import__(
            "user_components.PartnerB_FilterBlock.subsystem",
            fromlist=["PartnerB_FilterBlock"],
        )
        cls = getattr(mod, "PartnerB_FilterBlock")
        inst = cls("fb1")
        inst.inputs["u"] = 4.0
        inst.update(0.0, 0.01, SimulationData(0.01))
        assert inst.outputs["y"] == pytest.approx(10.0)
    finally:
        sys.path.remove(str(tmp_path / "dst"))


def test_tampered_zip_rejected_and_ast_safety_flags_risky_calls(tmp_path: Path) -> None:
    uc_src = tmp_path / "src" / "user_components"
    sub_dir = _make_sample_subsystem(uc_src, "RiskySub")
    (sub_dir / "subsystem.py").write_text(
        '''import subprocess
from python_runtime import Component

class RiskySub(Component):
    def __init__(self, comp_id: str, comp_type: str = "RiskySub") -> None:
        super().__init__(comp_id, comp_type)
        self.inputs = {}
        self.outputs = {}
        self.parameters = {}

    def update(self, t, dt, sim_data):
        eval("1 + 1")
''',
        encoding="utf-8",
    )
    archive = tmp_path / "RiskySub.psbsubsystem"
    pkg.export_package("RiskySub", archive.parent, user_components_dir=uc_src, output_file=archive)

    report = pkg.inspect_package(archive)
    assert report["checksum_status"] == "verified"
    assert report["safety_level"] == "caution"
    symbols = {w["symbol"] for w in report["safety_warnings"]}
    assert "subprocess" in symbols
    assert "eval" in symbols

    # Tamper with subsystem.py inside archive without updating manifest.json
    tampered = tmp_path / "RiskySub_tampered.psbsubsystem"
    with zipfile.ZipFile(archive, "r") as zin, zipfile.ZipFile(tampered, "w") as zout:
        for item in zin.infolist():
            data = zin.read(item.filename)
            if item.filename == "subsystem.py":
                data += b"\n# tampered\n"
            zout.writestr(item, data)

    t_report = pkg.inspect_package(tampered)
    assert t_report["checksum_status"] == "mismatch"
    assert "subsystem.py" in t_report["mismatched_files"]

    with pytest.raises(ValueError, match="checksum"):
        pkg.import_package(tampered, user_components_dir=tmp_path / "dst_uc")


def test_controller_box_module_bundled_and_portable_across_pcs(tmp_path: Path, monkeypatch) -> None:
    proj_a = tmp_path / "alice_pc"
    gen_a = proj_a / "generated"
    gen_a.mkdir(parents=True)
    ctrl_file = gen_a / "my_ctrl_powersim.py"
    ctrl_file.write_text(
        """def build_runtime():
    class _RT:
        layers_by_name = {}
        def tick(self, t, dt, sim_data): pass
        def fire_event(self, *a): return False
        def get_layer_states(self): return {}
    return _RT()
""",
        encoding="utf-8",
    )

    uc_a = proj_a / "user_components"
    _make_sample_subsystem(uc_a, "CtrlSub", controller_path=str(ctrl_file.resolve()))
    pkg_zip = tmp_path / "CtrlSub.zip"
    pkg.export_package("CtrlSub", pkg_zip.parent, user_components_dir=uc_a, output_file=pkg_zip)

    with zipfile.ZipFile(pkg_zip, "r") as zf:
        assert "controllers/my_ctrl_powersim.py" in zf.namelist()

    # Delete Alice's directory to prove no dependency on original absolute path!
    ctrl_file.unlink()

    proj_b = tmp_path / "bob_pc"
    (proj_b / "generated").mkdir(parents=True)
    uc_b = proj_b / "user_components"
    installed = pkg.import_package(pkg_zip, user_components_dir=uc_b)
    assert (installed / "controllers" / "my_ctrl_powersim.py").is_file()
    assert (proj_b / "generated" / "my_ctrl_powersim.py").is_file()

    monkeypatch.chdir(proj_b / "generated")
    resolved = ControllerBox._resolve_generated_path("controllers/my_ctrl_powersim.py")
    assert resolved.is_file()
    assert resolved.name == "my_ctrl_powersim.py"
