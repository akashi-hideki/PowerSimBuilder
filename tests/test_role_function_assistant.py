# -*- coding: utf-8 -*-
"""Tests for tools/role_function_assistant.py (Role Function authoring assistant)."""
from __future__ import annotations

import ast
import importlib.util
import json
import subprocess
import sys
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parent.parent
TOOL = REPO / "tools" / "role_function_assistant.py"
COOKING_PY = REPO / "examples" / "demos" / "CookingHeaterController_powersim.py"
COOKING_XML = REPO / "tests" / "data" / "scenarios" / "cooking_heater" / "cooking_heater_controller.xml"


def _load_tool():
    spec = importlib.util.spec_from_file_location("role_function_assistant", TOOL)
    assert spec is not None and spec.loader is not None
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def test_list_role_functions_and_xml_metadata(tmp_path):
    mod = _load_tool()
    xml_path = COOKING_XML
    if not xml_path.is_file():
        xml_path = tmp_path / "sample.xml"
        xml_path.write_text(
            '<Project name="CookingHeaterController">'
            '<Tab name="MwOven"><StateMachine layer_name="MwOven">'
            '<RoleFunctions>'
            '<RoleFunction name="StartOvenPid" namespace="MwOven" title="Start oven PID control" description="Start oven PID control" />'
            '<RoleFunction name="SetTopHeaterDuty" namespace="MwOven" title="Set top heater duty" description="Set top heater duty" />'
            '</RoleFunctions>'
            '</StateMachine></Tab></Project>',
            encoding="utf-8",
        )
    sample = (
        '"""Controller Box\nSource file: ' + str(xml_path) + '\n"""\n'
        + """GLOBAL_VARIABLES = {
    "oven_current_temp": 25,
    "thermistor_top": 25,
    "heater_top_on": 0,
    "heater_top_duty": 0,
    "error_code": 0,
}

class MwOvenController:
    def F_StartOvenPid(self):
        # STABLE_USER_CODE_START:MwOven.F_StartOvenPid
        return 0
        # STABLE_USER_CODE_END:MwOven.F_StartOvenPid

    def F_SetTopHeaterDuty(self):
        # STABLE_USER_CODE_START:MwOven.F_SetTopHeaterDuty
        self.globals["heater_top_duty"] = 50
        return 0
        # STABLE_USER_CODE_END:MwOven.F_SetTopHeaterDuty
"""
    )
    f = tmp_path / "sample_powersim.py"
    f.write_text(sample, encoding="utf-8")

    res = subprocess.run(
        [sys.executable, str(TOOL), "--list", "--code-file", str(f), "--xml", str(xml_path)],
        capture_output=True, text=True, check=True,
    )
    data = json.loads(res.stdout)
    funcs = {(x["layer"], x["func"]): x for x in data["functions"]}
    assert funcs[("MwOven", "F_StartOvenPid")]["status"] == "stub"
    assert funcs[("MwOven", "F_SetTopHeaterDuty")]["status"] == "implemented"
    assert "Start oven PID" in funcs[("MwOven", "F_StartOvenPid")]["title"]


@pytest.mark.parametrize("layer,func,hint,expected_substr", [
    ("MwOven", "F_ReadThermistors", "", 'self.globals["thermistor_top"]'),
    ("MwOven", "F_StartOvenPid", "", 'self.globals["heater_top_on"] = 1'),
    ("MwOven", "F_SetTopHeaterDuty", "", 'self.globals["heater_top_duty"] = duty'),
    ("MwOven", "F_CheckOvenOverheat", "Trip if temp exceeds 220 degC", "temp > 220:"),
    ("DriverInput", "F_OnDoorOpen", "", 'self.globals["error_code"] = 2'),
    ("MwSteam", "F_CalculateSteamPID", "", 'self.globals["heater_bottom_duty"] = duty'),
])
def test_heuristic_synthesis_valid_python(layer, func, hint, expected_substr):
    mod = _load_tool()
    globals_dict = {
        "oven_current_temp": 25, "thermistor_top": 25, "thermistor_middle": 25, "thermistor_bottom": 25,
        "heater_top_on": 0, "heater_top_duty": 0, "error_code": 0, "door_open": 0,
        "boiler_temp": 25, "steam_target_temp": 100, "heater_bottom_duty": 0,
    }
    res = mod.suggest_role_function(
        code="GLOBAL_VARIABLES = " + repr(globals_dict),
        layer=layer,
        func=func,
        hint=hint,
        mode="heuristic",
    )
    assert res["syntax_ok"], res["syntax_error"]
    assert expected_substr in res["body"]


def test_c_snippet_conversion_executes_correctly():
    mod = _load_tool()
    globals_dict = {"thermistor_top": 0, "heater_top_duty": 50, "error_code": 0}
    c_hint = """
    if (ctx->data.thermistor_top > 260 && ctx->data.heater_top_duty > 0) {
        ctx->data.heater_top_duty = 0;
        ctx->data.error_code = 5;
    }
    """
    res = mod.suggest_role_function(
        code="GLOBAL_VARIABLES = " + repr(globals_dict),
        layer="MwOven",
        func="F_CheckOvenOverheat",
        hint=c_hint,
        mode="heuristic",
    )
    assert res["source"] == "c_convert"
    assert res["syntax_ok"]

    ns = {}
    exec("def _fn(self):\n" + "\n".join("    " + l for l in res["body"].splitlines()), ns)

    class Dummy:
        globals = {"thermistor_top": 270, "heater_top_duty": 80, "error_code": 0}
        inputs = {}

    d = Dummy()
    ns["_fn"](d)
    assert d.globals["heater_top_duty"] == 0
    assert d.globals["error_code"] == 5


def test_batch_draft_fills_core_stubs():
    mod = _load_tool()
    sample = """GLOBAL_VARIABLES = {
    "oven_current_temp": 25, "thermistor_top": 25, "thermistor_middle": 25,
    "thermistor_bottom": 25, "heater_top_on": 0, "heater_top_duty": 0,
    "fan_on": 0, "fan_duty": 0, "error_code": 0, "door_open": 0,
}
""" + "\n".join(
        f"    # STABLE_USER_CODE_START:{lyr}.{fn}\n    return 0\n    # STABLE_USER_CODE_END:{lyr}.{fn}"
        for lyr, fn in [
            ("MwOven", "F_ReadThermistors"),
            ("MwOven", "F_StartOvenPid"),
            ("MwOven", "F_SetTopHeaterDuty"),
            ("MwOven", "F_CheckOvenOverheat"),
            ("DriverInput", "F_OnDoorOpen"),
            ("DriverOutput", "F_SetFanPwm"),
        ]
    )
    batch = mod.suggest_batch_stubs(sample)
    assert batch["count"] == 6
    for s in batch["suggestions"]:
        assert s["syntax_ok"]
        assert "return 0" in s["body"]
def test_scan_c_sources_detects_stubs_and_relocated_paths(tmp_path):
    mod = _load_tool()

    # Simulate moved XML & C sources (expected docstring points to non-existent folder,
    # actual files live in relocated/ sibling folders).
    relocated_dir = tmp_path / "StaTable-Moved" / "samples"
    relocated_dir.mkdir(parents=True)
    xml_file = relocated_dir / "moved_controller.xml"
    xml_file.write_text(
        '<Project name="MovedCtrl">'
        '<Tab name="MwOven"><StateMachine layer_name="MwOven">'
        '<RoleFunctions>'
        '<RoleFunction name="CheckOvenOverheat" namespace="MwOven" title="Overheat" description="Stop heater above 250C" />'
        '<RoleFunction name="StartOvenPid" namespace="MwOven" title="Start PID" description="Start PID control" />'
        '<RoleFunction name="MissingHelper" namespace="MwOven" title="Missing" description="Not in C yet" />'
        '</RoleFunctions></StateMachine></Tab></Project>',
        encoding="utf-8",
    )

    c_src_dir = tmp_path / "StaTable-Moved" / "src"
    c_src_dir.mkdir(parents=True)
    (c_src_dir / "oven_role.h").write_text(
        "int F_MissingHelper(void *ctx);\nint F_ProtoOnly(void *ctx);\n",
        encoding="utf-8",
    )
    (c_src_dir / "oven_role.c").write_text(
        """
        int F_CheckOvenOverheat(StateContext *ctx) {
            if (ctx->data.thermistor_top > 250) {
                ctx->data.heater_top_duty = 0;
                ctx->data.error_code = 5;
            }
            return 0;
        }

        int F_StartOvenPid(StateContext *ctx) {
            (void)ctx;
            /* TODO: not implemented yet on C side */
            return 0;
        }

        void F_ProtoOnly(void *ctx) {
        }
        """,
        encoding="utf-8",
    )

    proj_dir = tmp_path / "sim"
    proj_dir.mkdir()
    py_file = proj_dir / "moved_powersim.py"
    py_code = (
        '"""Controller Box\nSource file: C:/old_pc/missing/moved_controller.xml\n"""\n'
        'GLOBAL_VARIABLES = {\n'
        '    "thermistor_top": 25,\n'
        '    "heater_top_duty": 0,\n'
        '    "error_code": 0,\n'
        '}\n\n'
        'class MwOvenController:\n'
        '    def F_CheckOvenOverheat(self):\n'
        '        # STABLE_USER_CODE_START:MwOven.F_CheckOvenOverheat\n'
        '        return 0\n'
        '        # STABLE_USER_CODE_END:MwOven.F_CheckOvenOverheat\n\n'
        '    def F_StartOvenPid(self):\n'
        '        # STABLE_USER_CODE_START:MwOven.F_StartOvenPid\n'
        '        self.globals["heater_top_duty"] = 40\n'
        '        return 0\n'
        '        # STABLE_USER_CODE_END:MwOven.F_StartOvenPid\n\n'
        '    def F_ProtoOnly(self):\n'
        '        # STABLE_USER_CODE_START:MwOven.F_ProtoOnly\n'
        '        return 0\n'
        '        # STABLE_USER_CODE_END:MwOven.F_ProtoOnly\n\n'
        '    def F_NotFoundAnywhere(self):\n'
        '        # STABLE_USER_CODE_START:MwOven.F_NotFoundAnywhere\n'
        '        return 0\n'
        '        # STABLE_USER_CODE_END:MwOven.F_NotFoundAnywhere\n'
    )
    py_file.write_text(py_code, encoding="utf-8")

    # Relocated XML discovery + C scanning with explicit c_paths saved to cache
    report = mod.scan_c_role_functions(
        code=py_code,
        code_file=py_file,
        xml_path=str(xml_file),
        c_paths=[str(c_src_dir)],
        save_paths=True,
    )
    assert report["xml"]["status"] == "relocated"
    assert report["summary"]["c_implemented"] == 1
    assert report["summary"]["c_stub"] == 2
    assert report["summary"]["missing_in_c"] == 1
    assert report["summary"]["py_implemented"] == 1

    by_fn = {x["func"]: x for x in report["functions"]}
    assert by_fn["F_CheckOvenOverheat"]["c_status"] == "c_implemented"
    assert by_fn["F_CheckOvenOverheat"]["syntax_ok"] is True
    assert 'self.globals["heater_top_duty"] = 0' in by_fn["F_CheckOvenOverheat"]["candidate_python"]
    assert by_fn["F_CheckOvenOverheat"]["protected"] is False

    assert by_fn["F_StartOvenPid"]["c_status"] == "c_stub"
    assert by_fn["F_StartOvenPid"]["protected"] is True
    assert by_fn["F_StartOvenPid"]["candidate_python"] == ""

    assert by_fn["F_ProtoOnly"]["c_status"] == "c_stub"
    assert by_fn["F_NotFoundAnywhere"]["c_status"] == "missing_in_c"

    # Now re-run WITHOUT passing --xml or --c-dir: saved .psbrole_paths.json resolves both automatically!
    res = subprocess.run(
        [sys.executable, str(TOOL), "--scan-c", "--code-file", str(py_file)],
        capture_output=True, text=True, check=True,
    )
    cached_report = json.loads(res.stdout)
    assert cached_report["xml"]["resolved_path"] == str(xml_file.resolve())
    assert cached_report["summary"]["c_implemented"] == 1


def test_scan_c_handles_completely_missing_sources(tmp_path):
    mod = _load_tool()
    py_file = tmp_path / "orphan_powersim.py"
    py_code = (
        '"""Controller Box\nSource file: C:/does/not/exist/ghost.xml\n"""\n'
        'GLOBAL_VARIABLES = {"heater_top_duty": 0}\n'
        '# STABLE_USER_CODE_START:MwOven.F_Ghost\n'
        'return 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_Ghost\n'
    )
    py_file.write_text(py_code, encoding="utf-8")
    report = mod.scan_c_role_functions(code=py_code, code_file=py_file)
    assert report["xml"]["status"] == "missing"
    assert report["c_sources"]["status"] == "missing"
    assert report["summary"]["missing_in_c"] == 1
def test_batch_convert_c_protects_existing_py_and_skips_stubs(tmp_path):
    mod = _load_tool()
    c_dir = tmp_path / "c_src"
    c_dir.mkdir()
    (c_dir / "roles.c").write_text(
        """
        int F_CheckOvenOverheat(StateContext *ctx) {
            if (ctx->data.thermistor_top > 240) {
                ctx->data.heater_top_duty = 0;
            }
            return 0;
        }

        int F_SetTopHeaterDuty(StateContext *ctx) {
            ctx->data.heater_top_duty = 80;
            return 0;
        }

        int F_StartOvenPid(StateContext *ctx) {
            /* TODO */
            return 0;
        }
        """,
        encoding="utf-8",
    )

    py_file = tmp_path / "ctrl_powersim.py"
    py_code = (
        'GLOBAL_VARIABLES = {"thermistor_top": 25, "heater_top_duty": 0}\n'
        '# STABLE_USER_CODE_START:MwOven.F_CheckOvenOverheat\n'
        'return 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_CheckOvenOverheat\n'
        '# STABLE_USER_CODE_START:MwOven.F_SetTopHeaterDuty\n'
        'self.globals["heater_top_duty"] = 55\nreturn 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_SetTopHeaterDuty\n'
        '# STABLE_USER_CODE_START:MwOven.F_StartOvenPid\n'
        'return 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_StartOvenPid\n'
        '# STABLE_USER_CODE_START:MwOven.F_MissingInC\n'
        'return 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_MissingInC\n'
    )
    py_file.write_text(py_code, encoding="utf-8")

    temp_out = tmp_path / "tmp" / "preview.py"
    res = subprocess.run(
        [
            sys.executable, str(TOOL),
            "--batch-convert-c",
            "--code-file", str(py_file),
            "--c-dir", str(c_dir),
            "--write-temp", str(temp_out),
        ],
        capture_output=True, text=True, check=True,
    )
    data = json.loads(res.stdout)
    assert data["summary"]["c_converted"] == 2
    assert data["summary"]["default_checked"] == 1
    assert data["summary"]["c_stub"] == 1
    assert data["summary"]["missing_in_c"] == 1
    assert data["summary"]["protected_existing"] == 1

    by_fn = {x["func"]: x for x in data["items"]}
    # Only unimplemented Python + implemented C is checked by default
    assert by_fn["F_CheckOvenOverheat"]["apply_default"] is True
    assert by_fn["F_CheckOvenOverheat"]["source_kind"] == "c_convert"
    # Existing Python implementation stays protected
    assert by_fn["F_SetTopHeaterDuty"]["apply_default"] is False
    assert by_fn["F_SetTopHeaterDuty"]["source_kind"] == "c_protected"
    # Unimplemented C stub is skipped by default
    assert by_fn["F_StartOvenPid"]["apply_default"] is False
    assert by_fn["F_StartOvenPid"]["source_kind"] == "c_stub_skipped"
    assert by_fn["F_StartOvenPid"]["proposed_python"] == ""
    # Missing in C
    assert by_fn["F_MissingInC"]["apply_default"] is False
    assert by_fn["F_MissingInC"]["source_kind"] == "missing_in_c"

    # Standalone temp .py file must exist and be valid Python AST
    assert temp_out.is_file()
    ast.parse(temp_out.read_text(encoding="utf-8"))


def test_validate_batch_checks_temp_edits():
    mod = _load_tool()
    payload = [
        {"layer": "MwOven", "func": "F_Ok", "body": 'self.globals["x"] = 1\nreturn 0'},
        {"layer": "MwOven", "func": "F_Bad", "body": "if (broken:"},
    ]
    res = mod.validate_python_batch(payload)
    assert res["all_ok"] is False
    assert res["results"][0]["syntax_ok"] is True
    assert res["results"][1]["syntax_ok"] is False
    assert "SyntaxError" in res["results"][1]["syntax_error"]
def test_advanced_c_conversion_casts_ternary_clamp_and_increment():
    mod = _load_tool()
    globals_dict = {"thermistor_top": 25, "heater_top_duty": 0, "zc_count": 0, "heater_top_on": 1}
    c_body = """
    (void)ctx;
    ctx->data.zc_count++;
    ctx->data.heater_top_duty = (uint8_t)(ctx->data.heater_top_on ? CLAMP(120U, 0, 100) : 0);
    """
    py = mod.convert_c_snippet_to_python(c_body, globals_dict)
    ok, err = mod.validate_python_body(py)
    assert ok, f"Invalid Python generated:\n{py}\n{err}"

    res = mod.test_role_function_body(
        code="GLOBAL_VARIABLES = " + repr(globals_dict),
        body=py,
        layer="MwOven",
        func="F_SetTopHeaterDuty",
        overrides={"heater_top_on": 1, "zc_count": 4},
    )
    assert res["syntax_ok"] and res["runtime_ok"], res["error"]
    changed = {c["name"]: c for c in res["changed_globals"]}
    assert changed["zc_count"]["after"] == 5
    assert changed["heater_top_duty"]["after"] == 100


def test_sandbox_execution_and_undefined_global_warning():
    mod = _load_tool()
    code = 'GLOBAL_VARIABLES = {"thermistor_top": 25, "heater_top_duty": 50, "error_code": 0}\n'
    body = (
        'if self.globals.get("thermistor_top", 0) > 250:\n'
        '    self.globals["heater_top_duty"] = 0\n'
        '    self.globals["nonexistent_typo_flag"] = 1\n'
        'return 0\n'
    )
    res = mod.test_role_function_body(
        code=code,
        body=body,
        layer="MwOven",
        func="F_CheckOvenOverheat",
        overrides={"thermistor_top": 270},
    )
    assert res["syntax_ok"] and res["runtime_ok"]
    assert res["return_value"] == 0
    assert "nonexistent_typo_flag" in res["undefined_globals"]
    changed = {c["name"]: (c["before"], c["after"]) for c in res["changed_globals"]}
    assert changed["heater_top_duty"] == (50, 0)


def test_role_pack_export_and_import_staging(tmp_path):
    mod = _load_tool()
    src_code = (
        'GLOBAL_VARIABLES = {"heater_top_duty": 0, "error_code": 0}\n'
        '# STABLE_USER_CODE_START:MwOven.F_SetTopHeaterDuty\n'
        'self.globals["heater_top_duty"] = 75\nreturn 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_SetTopHeaterDuty\n'
        '# STABLE_USER_CODE_START:MwOven.F_StopOvenPid\n'
        'return 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_StopOvenPid\n'
    )
    pack = mod.export_role_pack(src_code)
    assert pack["format"] == "psbrole/v1"
    assert pack["exported_count"] == 1
    assert pack["functions"][0]["func"] == "F_SetTopHeaterDuty"

    # Target file where F_SetTopHeaterDuty is still a stub, and we also import a second implemented item
    target_code = (
        'GLOBAL_VARIABLES = {"heater_top_duty": 0, "error_code": 0}\n'
        '# STABLE_USER_CODE_START:MwOven.F_SetTopHeaterDuty\n'
        'return 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_SetTopHeaterDuty\n'
        '# STABLE_USER_CODE_START:MwOven.F_StopOvenPid\n'
        'self.globals["error_code"] = 0\nreturn 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_StopOvenPid\n'
    )
    pack["functions"].append({
        "layer": "MwOven",
        "func": "F_StopOvenPid",
        "body": 'self.globals["heater_top_duty"] = 0\nreturn 0',
    })
    staged = mod.stage_import_role_pack(target_code, pack)
    by_fn = {x["func"]: x for x in staged["items"]}
    assert by_fn["F_SetTopHeaterDuty"]["apply_default"] is True
    assert by_fn["F_StopOvenPid"]["protected"] is True
    assert by_fn["F_StopOvenPid"]["apply_default"] is False


def test_xml_metadata_collects_var_meta_and_called_by(tmp_path):
    mod = _load_tool()
    xml_p = tmp_path / "meta.xml"
    xml_p.write_text(
        '<Project name="Demo">'
        '<GlobalDefinitions><SystemVariables>'
        '<Variable name="thermistor_top" type="uint16_t" unit="degC" default_value="25" description="Top sensor" />'
        '</SystemVariables></GlobalDefinitions>'
        '<Tab name="MwOven"><StateMachine layer_name="MwOven">'
        '<RoleFunctions><RoleFunction name="SetTopHeaterDuty" namespace="MwOven" title="Duty" description="Set duty" /></RoleFunctions>'
        '<Transitions><Transition source="PidHeating" event="TICK" condition="" action="F_SetTopHeaterDuty();" target="PidHeating" /></Transitions>'
        '</StateMachine></Tab></Project>',
        encoding="utf-8",
    )
    info = mod.parse_xml_metadata(xml_p)
    assert info["var_meta"]["thermistor_top"]["unit"] == "degC"
    assert info["var_meta"]["thermistor_top"]["type"] == "uint16_t"
    assert len(info["called_by"][("MwOven", "F_SetTopHeaterDuty")]) == 1
    assert "PidHeating" in info["called_by"][("MwOven", "F_SetTopHeaterDuty")][0]
