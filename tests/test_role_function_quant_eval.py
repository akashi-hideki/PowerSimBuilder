# -*- coding: utf-8 -*-
"""Quantitative Evaluation Suite (Patterns R1-R8) for StaTable Role Function Assistant.

Evaluates:
  R1. 60-function StaTable XML coverage, var_meta extraction & heuristic batch yield
  R2. C-to-Python conversion numerical fidelity across 12 embedded firmware idioms
  R3. C stub vs implemented Precision/Recall & zero-overwrite protection guarantee
  R4. Relocated / missing XML & C source recovery rate across 5 topologies
  R5. Role Pack (.psbrole.json) & Temp .py round-trip equivalence
  R6. Closed-loop PID + OvenChamber thermal co-simulation driven by Assistant-generated Role Functions
  R7. Sandbox --test-func throughput & undefined-global typo detection Precision/Recall
  R8. Scale benchmark: 200 Role Functions x 50 C/H files scan & conversion latency

Run scorecard directly:
  python tests/test_role_function_quant_eval.py --json tmp/role_quant_scorecard.json
Run pytest assertions:
  python -m pytest tests/test_role_function_quant_eval.py -v -s
"""
from __future__ import annotations

import argparse
import ast
import importlib.util
import json
import sys
import tempfile
import time
from pathlib import Path
from typing import Any

import pytest

REPO = Path(__file__).resolve().parent.parent
SRC_DIR = REPO / "src"
if SRC_DIR.is_dir() and str(SRC_DIR) not in sys.path:
    sys.path.insert(0, str(SRC_DIR))

TOOL = REPO / "tools" / "role_function_assistant.py"
COOKING_XML = REPO / "tests" / "data" / "scenarios" / "cooking_heater" / "cooking_heater_controller.xml"


def _load_assistant():
    spec = importlib.util.spec_from_file_location("role_function_assistant", TOOL)
    assert spec is not None and spec.loader is not None
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def _build_60_stub_controller_source(xml_path: Path | None) -> tuple[str, list[tuple[str, str]]]:
    """Generate a deterministic 7-layer, 60-role-function stub controller matching cooking_heater XML."""
    default_funcs: list[tuple[str, str]] = [
        ("DriverInput", "F_ReadSensorsMovingAvg"),
        ("DriverInput", "F_EmitIrReady"),
        ("DriverInput", "F_EmitSteamReady"),
        ("DriverInput", "F_EmitThermReady"),
        ("DriverInput", "F_ReceiveCommand"),
        ("DriverInput", "F_OnDoorOpen"),
        ("DriverOutput", "F_SetHeaterOn"),
        ("DriverOutput", "F_SetHeaterOff"),
        ("DriverOutput", "F_SetHeaterPwm"),
        ("DriverOutput", "F_SetFanOn"),
        ("DriverOutput", "F_SetFanOff"),
        ("DriverOutput", "F_SetFanPwm"),
        ("DriverOutput", "F_SetPumpOn"),
        ("DriverOutput", "F_SetPumpOff"),
        ("DriverOutput", "F_SetMagOn"),
        ("DriverOutput", "F_SetMagOff"),
        ("DriverOutput", "F_SetMagPwm"),
        ("DriverOutput", "F_SendStatusMaster"),
        ("DriverOutput", "F_CheckAnodeCurrent"),
        ("MwMicrowave", "F_StartMagnetron"),
        ("MwMicrowave", "F_StopMagnetron"),
        ("MwMicrowave", "F_SetMwPower"),
        ("MwMicrowave", "F_CheckAnodeCurrent"),
        ("MwMicrowave", "F_LogMwFault"),
        ("MwMicrowave", "F_ClearMwFault"),
        ("MwOven", "F_StartOvenPid"),
        ("MwOven", "F_StopOvenPid"),
        ("MwOven", "F_SetTopHeaterDuty"),
        ("MwOven", "F_SetBottomHeaterDuty"),
        ("MwOven", "F_SetBackHeaterDuty"),
        ("MwOven", "F_SetConvectionFan"),
        ("MwOven", "F_ReadThermistors"),
        ("MwOven", "F_CheckOvenOverheat"),
        ("MwOven", "F_LogOvFault"),
        ("MwOven", "F_ClearOvFault"),
        ("MwGrill", "F_StartGrill"),
        ("MwGrill", "F_StopGrill"),
        ("MwGrill", "F_SetGrillDuty"),
        ("MwGrill", "F_CheckGrillOverheat"),
        ("MwGrill", "F_LogGrFault"),
        ("MwGrill", "F_ClearGrFault"),
        ("MwSteam", "F_StartBoilerHeater"),
        ("MwSteam", "F_StopBoilerHeater"),
        ("MwSteam", "F_PulsePump"),
        ("MwSteam", "F_SetPumpDuty"),
        ("MwSteam", "F_ReadBoilerTemp"),
        ("MwSteam", "F_CalculateSteamPID"),
        ("MwSteam", "F_CheckSteamOverheat"),
        ("MwSteam", "F_LogStFault"),
        ("MwSteam", "F_ClearStFault"),
        ("Application", "F_ReceiveSequence"),
        ("Application", "F_ParseSequence"),
        ("Application", "F_StartStage"),
        ("Application", "F_StopStage"),
        ("Application", "F_CheckStageDone"),
        ("Application", "F_NextStage"),
        ("Application", "F_ReportStatus"),
        ("Application", "F_ReportComplete"),
        ("Application", "F_LogAppError"),
        ("Application", "F_ClearAppError"),
    ]
    g_vars = {
        "g_system_tick": 0, "error_code": 0, "zc_count": 0, "seq_step": 0, "seq_total": 0,
        "ir_value": 0, "steam_sensor": 0, "thermistor_top": 25, "thermistor_bottom": 25,
        "thermistor_middle": 25, "humidity": 0, "heater_top_duty": 0, "heater_middle_duty": 0,
        "heater_bottom_duty": 0, "fan_duty": 0, "mw_power": 0, "mw_anode_current": 0,
        "boiler_temp": 25, "pump_pulse_count": 0, "mw_target_power": 0, "oven_target_temp": 200,
        "oven_current_temp": 25, "steam_target_temp": 100, "stage_elapsed": 0, "stage_duration": 0,
        "stage_mode": 0, "door_open": 0, "rx_buf": 0, "heater_top_on": 0,
        "heater_middle_on": 0, "heater_bottom_on": 0, "fan_on": 0, "pump_on": 0, "mag_on": 0,
    }
    src_line = str(xml_path).replace("\\", "/") if xml_path else "cooking_heater_controller.xml"
    lines = [
        f'"""Controller Box\nSource file: {src_line}\n"""',
        f"GLOBAL_VARIABLES = {json.dumps(g_vars, indent=4)}",
        "",
    ]
    by_layer: dict[str, list[str]] = {}
    for ly, fn in default_funcs:
        by_layer.setdefault(ly, []).append(fn)
    for ly, fns in by_layer.items():
        lines.append(f"class {ly}Controller:")
        for fn in fns:
            lines.append(f"    def {fn}(self):")
            lines.append(f"        # STABLE_USER_CODE_START:{ly}.{fn}")
            lines.append("        return 0")
            lines.append(f"        # STABLE_USER_CODE_END:{ly}.{fn}")
        lines.append("")
    return "\n".join(lines), default_funcs


# ---------- R1: 60-Function StaTable Coverage & Batch Yield ----------

def evaluate_r1_60func_coverage(work_dir: Path) -> dict[str, Any]:
    work_dir.mkdir(parents=True, exist_ok=True)
    mod = _load_assistant()
    xml_path = COOKING_XML if COOKING_XML.is_file() else None
    code, pairs = _build_60_stub_controller_source(xml_path)
    py_file = work_dir / "r1_powersim.py"
    py_file.write_text(code, encoding="utf-8")

    xml_info = mod.parse_xml_metadata(xml_path) if xml_path else {"role_meta": {}, "var_meta": {}, "called_by": {}}
    parsed = mod.parse_role_functions(code, xml_info)
    batch = mod.suggest_batch_stubs(code, xml_path=str(xml_path) if xml_path else "", code_file=py_file)

    with_desc = sum(1 for x in parsed if x.get("description") or x.get("title"))
    syn_ok = sum(1 for s in batch["suggestions"] if s["syntax_ok"])
    return {
        "total_functions": len(parsed),
        "expected_functions": len(pairs),
        "xml_present": xml_path is not None,
        "xml_meta_coverage_pct": round(100.0 * with_desc / max(1, len(parsed)), 2),
        "var_meta_count": len(xml_info.get("var_meta", {})),
        "batch_filled_count": batch["count"],
        "batch_yield_pct": round(100.0 * batch["count"] / max(1, len(parsed)), 2),
        "batch_syntax_ok_rate_pct": round(100.0 * syn_ok / max(1, batch["count"]), 2),
    }


# ---------- R2: C-to-Python Numerical Fidelity Across 12 Idioms ----------

def evaluate_r2_c_conversion_fidelity() -> dict[str, Any]:
    mod = _load_assistant()
    g = {
        "thermistor_top": 25, "thermistor_bottom": 25, "thermistor_middle": 25,
        "oven_current_temp": 25, "oven_target_temp": 200,
        "heater_top_duty": 0, "heater_top_on": 1, "error_code": 0,
        "door_open": 0, "zc_count": 0, "fan_duty": 0, "fan_on": 0,
        "mw_power": 0, "mw_target_power": 600, "mw_anode_current": 0,
        "boiler_temp": 25, "steam_target_temp": 100, "heater_bottom_duty": 0,
        "pump_pulse_count": 0, "mag_on": 0, "seq_step": 0,
    }
    code = "GLOBAL_VARIABLES = " + repr(g)

    cases = [
        (
            "1_overheat_cutoff",
            "if (ctx->data.thermistor_top > 250 && ctx->data.heater_top_duty > 0) {\n"
            "    ctx->data.heater_top_duty = 0;\n    ctx->data.error_code = 5;\n}",
            {"thermistor_top": 265, "heater_top_duty": 80, "error_code": 0},
            {"heater_top_duty": 0, "error_code": 5},
        ),
        (
            "2_ternary_cast_clamp",
            "ctx->data.heater_top_duty = (uint8_t)(ctx->data.heater_top_on ? CLAMP(125U, 0, 100) : 0);",
            {"heater_top_on": 1, "heater_top_duty": 0},
            {"heater_top_duty": 100},
        ),
        (
            "3_ternary_off_branch",
            "ctx->data.heater_top_duty = (uint8_t)(ctx->data.heater_top_on ? 75U : 0U);",
            {"heater_top_on": 0, "heater_top_duty": 60},
            {"heater_top_duty": 0},
        ),
        (
            "4_increment_zc",
            "(void)ctx;\nctx->data.zc_count++;",
            {"zc_count": 9},
            {"zc_count": 10},
        ),
        (
            "5_decrement_step",
            "if (ctx->data.seq_step > 0) {\n    ctx->data.seq_step--;\n}",
            {"seq_step": 3},
            {"seq_step": 2},
        ),
        (
            "6_elseif_ladder",
            "if (ctx->data.thermistor_top >= 260) {\n    ctx->data.fan_duty = 100;\n"
            "} else if (ctx->data.thermistor_top >= 150) {\n    ctx->data.fan_duty = 60;\n"
            "} else {\n    ctx->data.fan_duty = 20;\n}",
            {"thermistor_top": 180, "fan_duty": 0},
            {"fan_duty": 60},
        ),
        (
            "7_compound_add_mul",
            "ctx->data.pump_pulse_count += 2U;\nctx->data.mw_power = MIN(ctx->data.mw_target_power, 1000U);",
            {"pump_pulse_count": 5, "mw_target_power": 1200, "mw_power": 0},
            {"pump_pulse_count": 7, "mw_power": 1000},
        ),
        (
            "8_door_safety_not",
            "if (!ctx->data.door_open) {\n    ctx->data.mag_on = 1;\n} else {\n    ctx->data.mag_on = 0;\n    ctx->data.mw_power = 0;\n}",
            {"door_open": 1, "mag_on": 1, "mw_power": 600},
            {"mag_on": 0, "mw_power": 0},
        ),
        (
            "9_min_max_abs",
            "ctx->data.heater_bottom_duty = (uint8_t)MAX(0, MIN(100, (ctx->data.steam_target_temp - ctx->data.boiler_temp) * 4));",
            {"steam_target_temp": 100, "boiler_temp": 82, "heater_bottom_duty": 0},
            {"heater_bottom_duty": 72},
        ),
        (
            "10_oneliner_if",
            "if (ctx->data.mw_anode_current > 450U) ctx->data.error_code = 9;",
            {"mw_anode_current": 500, "error_code": 0},
            {"error_code": 9},
        ),
        (
            "11_avg_temp_expr",
            "ctx->data.oven_current_temp = (uint16_t)((ctx->data.thermistor_top + ctx->data.thermistor_middle + ctx->data.thermistor_bottom) / 3);",
            {"thermistor_top": 190, "thermistor_middle": 200, "thermistor_bottom": 210, "oven_current_temp": 0},
            {"oven_current_temp": 200},
        ),
        (
            "12_compound_sub_or",
            "ctx->data.fan_duty -= 10;\nctx->data.fan_on |= 1;",
            {"fan_duty": 80, "fan_on": 0},
            {"fan_duty": 70, "fan_on": 1},
        ),
    ]

    syntax_pass = 0
    oracle_pass = 0
    max_err = 0.0
    failures: list[str] = []

    for cid, c_body, ov, expected in cases:
        py = mod.convert_c_snippet_to_python(c_body, g)
        res = mod.test_role_function_body(code=code, body=py, layer="Test", func=cid, overrides=ov)
        if res["syntax_ok"]:
            syntax_pass += 1
        after = dict(g)
        after.update(ov)
        for ch in res["changed_globals"]:
            after[ch["name"]] = ch["after"]

        ok_case = res["syntax_ok"] and res["runtime_ok"]
        for k, exp_v in expected.items():
            got_v = after.get(k)
            diff = abs(float(got_v) - float(exp_v)) if isinstance(got_v, (int, float)) else 999.0
            max_err = max(max_err, diff)
            if diff > 1e-9:
                ok_case = False
                failures.append(f"{cid}: {k} expected={exp_v}, got={got_v}")
        if ok_case:
            oracle_pass += 1

    return {
        "total_cases": len(cases),
        "syntax_valid_count": syntax_pass,
        "oracle_pass_count": oracle_pass,
        "fidelity_pct": round(100.0 * oracle_pass / len(cases), 2),
        "max_numeric_error": max_err,
        "failures": failures,
    }


# ---------- R3: C Stub Precision/Recall & Overwrite Protection ----------

def evaluate_r3_stub_classification_and_protection(work_dir: Path) -> dict[str, Any]:
    mod = _load_assistant()
    c_dir = work_dir / "r3_c"
    c_dir.mkdir(parents=True, exist_ok=True)

    # 10 real C implementations + 8 C stubs + 2 missing in C = 20 functions
    (c_dir / "roles.h").write_text(
        "\n".join(f"int F_Stub_{i}(void *ctx);" for i in range(6, 10)),
        encoding="utf-8",
    )
    impl_c = [
        f"int F_Impl_{i}(StateContext *ctx) {{ ctx->data.thermistor_top = {i * 10}; return 0; }}"
        for i in range(10)
    ]
    stub_c = [
        "int F_Stub_0(StateContext *ctx) { }",
        "int F_Stub_1(StateContext *ctx) { return 0; }",
        "int F_Stub_2(StateContext *ctx) { (void)ctx; /* TODO */ return 0; }",
        "int F_Stub_3(StateContext *ctx) { UNUSED(ctx); return; }",
        "void F_Stub_4(void) { // unimplemented\n}",
        "/* STABLE_USER_CODE_START:MwOven.F_Stub_5 */\n/* placeholder */\nreturn 0;\n/* STABLE_USER_CODE_END:MwOven.F_Stub_5 */",
    ]
    (c_dir / "roles.c").write_text("\n\n".join(impl_c + stub_c), encoding="utf-8")

    # 3 of F_Impl_* already implemented on Python side -> MUST be protected!
    py_blocks = []
    for i in range(10):
        body = 'self.globals["error_code"] = 99\nreturn 0' if i < 3 else "return 0"
        py_blocks.append(f"# STABLE_USER_CODE_START:MwOven.F_Impl_{i}\n{body}\n# STABLE_USER_CODE_END:MwOven.F_Impl_{i}")
    for i in range(10):
        # F_Stub_0 already has Py implementation too -> doubly protected
        body = 'self.globals["thermistor_top"] = 42\nreturn 0' if i == 0 else "return 0"
        py_blocks.append(f"# STABLE_USER_CODE_START:MwOven.F_Stub_{i}\n{body}\n# STABLE_USER_CODE_END:MwOven.F_Stub_{i}")
    for i in range(2):
        py_blocks.append(f"# STABLE_USER_CODE_START:MwOven.F_Miss_{i}\nreturn 0\n# STABLE_USER_CODE_END:MwOven.F_Miss_{i}")

    py_file = work_dir / "r3_powersim.py"
    py_file.write_text('GLOBAL_VARIABLES = {"thermistor_top": 0, "error_code": 0}\n' + "\n".join(py_blocks), encoding="utf-8")

    batch = mod.batch_convert_c_sources(code=py_file.read_text(encoding="utf-8"), code_file=py_file, c_paths=[str(c_dir)])
    by_fn = {x["func"]: x for x in batch["items"]}

    tp_stub = sum(1 for i in range(10) if by_fn[f"F_Stub_{i}"]["c_status"] == "c_stub")
    fp_stub = sum(1 for i in range(10) if by_fn[f"F_Impl_{i}"]["c_status"] == "c_stub")
    tp_impl = sum(1 for i in range(10) if by_fn[f"F_Impl_{i}"]["c_status"] == "c_implemented")
    tp_miss = sum(1 for i in range(2) if by_fn[f"F_Miss_{i}"]["c_status"] == "missing_in_c")

    protected_leaks = sum(1 for x in batch["items"] if x["protected"] and x["apply_default"])
    default_checked_stubs = sum(1 for x in batch["items"] if x["c_status"] != "c_implemented" and x["apply_default"])
    safe_default_cnt = sum(1 for x in batch["items"] if x["apply_default"])

    return {
        "total_evaluated": len(batch["items"]),
        "impl_recall_pct": round(100.0 * tp_impl / 10, 2),
        "stub_recall_pct": round(100.0 * tp_stub / 10, 2),
        "stub_precision_pct": round(100.0 * tp_stub / max(1, tp_stub + fp_stub), 2),
        "missing_recall_pct": round(100.0 * tp_miss / 2, 2),
        "safe_default_checked": safe_default_cnt,
        "protected_overwrite_leaks": protected_leaks,
        "default_checked_stubs": default_checked_stubs,
    }


# ---------- R4: Moved / Missing Source Recovery ----------

def evaluate_r4_source_relocation_recovery(work_dir: Path) -> dict[str, Any]:
    mod = _load_assistant()
    recovered = 0
    # 1) Sibling StaTable-Moved/samples
    t1 = work_dir / "t1"
    (t1 / "StaTable-Pkg" / "samples").mkdir(parents=True)
    xml1 = t1 / "StaTable-Pkg" / "samples" / "reloc1.xml"
    xml1.write_text('<Project name="R1"></Project>', encoding="utf-8")
    (t1 / "sim").mkdir()
    py1 = t1 / "sim" / "c1_powersim.py"
    code1 = '"""\nSource file: Z:/old_pc/reloc1.xml\n"""\n# STABLE_USER_CODE_START:L.F\nreturn 0\n# STABLE_USER_CODE_END:L.F\n'
    py1.write_text(code1, encoding="utf-8")
    r1 = mod.discover_xml_path_info(code1, py1)
    if r1["status"] == "relocated" and Path(r1["resolved_path"]).resolve() == xml1.resolve():
        recovered += 1

    # 2) C dir relocated + saved to .psbrole_paths.json, then zero-arg re-discovery
    c_new = t1 / "StaTable-Pkg" / "src"
    c_new.mkdir(parents=True)
    (c_new / "a.c").write_text("int F(void *ctx) { ctx->data.x = 1; return 0; }", encoding="utf-8")
    scan1 = mod.scan_c_role_functions(code1, code_file=py1, xml_path=str(xml1), c_paths=[str(c_new)], save_paths=True)
    if scan1["c_sources"]["c_file_count"] == 1:
        recovered += 1
    scan2 = mod.scan_c_role_functions(code1, code_file=py1)
    if scan2["xml"]["resolved_path"] == str(xml1.resolve()) and scan2["summary"]["c_implemented"] == 1:
        recovered += 1

    # 3) Missing C dir triggers graceful relocation search or missing without raising
    orphan_py = work_dir / "orphan.py"
    orphan_code = '"""\nSource file: Z:/gone/none.xml\n"""\n# STABLE_USER_CODE_START:L.G\nreturn 0\n# STABLE_USER_CODE_END:L.G\n'
    orphan_py.write_text(orphan_code, encoding="utf-8")
    r4 = mod.scan_c_role_functions(orphan_code, code_file=orphan_py)
    if r4["xml"]["status"] == "missing" and r4["c_sources"]["status"] == "missing":
        recovered += 1

    return {"scenarios_passed": recovered, "total_scenarios": 4, "recovery_rate_pct": round(100.0 * recovered / 4, 2)}


# ---------- R5: Role Pack (.psbrole.json) & Temp .py Round-Trip ----------

def evaluate_r5_role_pack_and_temp_roundtrip() -> dict[str, Any]:
    mod = _load_assistant()
    base = (
        'GLOBAL_VARIABLES = {"heater_top_duty": 0, "error_code": 0, "door_open": 0}\n'
        '# STABLE_USER_CODE_START:MwOven.F_SetTopHeaterDuty\n'
        'self.globals["heater_top_duty"] = 66\nreturn 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_SetTopHeaterDuty\n'
        '# STABLE_USER_CODE_START:DriverInput.F_OnDoorOpen\n'
        'self.globals["error_code"] = 2\nreturn 0\n'
        '# STABLE_USER_CODE_END:DriverInput.F_OnDoorOpen\n'
        '# STABLE_USER_CODE_START:MwOven.F_Unimpl\n'
        'return 0\n'
        '# STABLE_USER_CODE_END:MwOven.F_Unimpl\n'
    )
    pack = mod.export_role_pack(base)
    regenerated_stubs = (
        'GLOBAL_VARIABLES = {"heater_top_duty": 0, "error_code": 0, "door_open": 0}\n'
        '# STABLE_USER_CODE_START:MwOven.F_SetTopHeaterDuty\nreturn 0\n# STABLE_USER_CODE_END:MwOven.F_SetTopHeaterDuty\n'
        '# STABLE_USER_CODE_START:DriverInput.F_OnDoorOpen\nreturn 0\n# STABLE_USER_CODE_END:DriverInput.F_OnDoorOpen\n'
        '# STABLE_USER_CODE_START:MwOven.F_Unimpl\nreturn 0\n# STABLE_USER_CODE_END:MwOven.F_Unimpl\n'
    )
    staged = mod.stage_import_role_pack(regenerated_stubs, pack)
    temp_py = mod.render_temp_preview_python(staged["items"], source_name=r"C:\Users\demo\ctrl_powersim.py")
    ast.parse(temp_py)
    checked = [x for x in staged["items"] if x["apply_default"]]
    return {
        "exported_count": pack["exported_count"],
        "staged_checked_count": len(checked),
        "temp_py_ast_valid": True,
        "roundtrip_preserved_pct": round(100.0 * len(checked) / max(1, pack["exported_count"]), 2),
    }


# ---------- R6: Closed-Loop Oven Co-Simulation With Generated Role Functions ----------

def evaluate_r6_closed_loop_oven_with_role_assistant() -> dict[str, Any]:
    from python_runtime import SimulationData
    from python_runtime.components import OvenChamber, PIDController

    mod = _load_assistant()
    g = {
        "thermistor_top": 25.0, "thermistor_middle": 25.0, "thermistor_bottom": 25.0,
        "oven_current_temp": 25.0, "heater_top_on": 0, "heater_top_duty": 0.0,
        "error_code": 0,
    }
    code = "GLOBAL_VARIABLES = " + repr(g)

    # Synthesize F_StartOvenPid from offline assistant + convert C implementations for Duty & Overheat
    start_res = mod.suggest_role_function(code, "MwOven", "F_StartOvenPid", mode="heuristic")
    duty_c = """
    if (!ctx->data.heater_top_on || ctx->data.error_code != 0) {
        ctx->data.heater_top_duty = 0;
        return 0;
    }
    ctx->data.heater_top_duty = CLAMP(heater_cmd_pct, 0, 100);
    """
    duty_py = mod.convert_c_snippet_to_python(duty_c, {**g, "heater_cmd_pct": 0.0})
    ovh_c = """
    if (ctx->data.thermistor_top > 250) {
        ctx->data.heater_top_on = 0;
        ctx->data.heater_top_duty = 0;
        ctx->data.error_code = 5;
    }
    """
    ovh_py = mod.convert_c_snippet_to_python(ovh_c, g)

    # Compile all three synthesized bodies onto a live controller object
    ns: dict[str, Any] = {}
    for fn_name, body in [
        ("F_StartOvenPid", start_res["body"]),
        ("F_SetTopHeaterDuty", duty_py),
        ("F_CheckOvenOverheat", ovh_py),
    ]:
        ok, err = mod.validate_python_body(body)
        assert ok, f"{fn_name} syntax error: {err}\n{body}"
        indented = "\n".join("    " + ln for ln in body.splitlines())
        exec(f"def {fn_name}(self):\n{indented}\n", ns, ns)

    class GeneratedRoleCtrl:
        def __init__(self) -> None:
            self.globals = dict(g)
            self.inputs: dict[str, Any] = {}

        def step(self, cmd_01: float, sensor_temp: float, fault_inject: float | None = None) -> float:
            self.inputs["heater_command"] = cmd_01
            self.globals["heater_cmd_pct"] = cmd_01 * 100.0
            self.globals["thermistor_top"] = fault_inject if fault_inject is not None else sensor_temp
            self.globals["oven_current_temp"] = sensor_temp
            ns["F_CheckOvenOverheat"](self)
            ns["F_SetTopHeaterDuty"](self)
            return float(self.globals["heater_top_duty"])

    # Phase A: Normal closed-loop 300s @ 200 C setpoint
    ctrl = GeneratedRoleCtrl()
    ns["F_StartOvenPid"](ctrl)
    pid = PIDController("pid")
    pid.parameters.update({"kp": 0.01, "ki": 0.0001, "kd": 0.0, "out_min": 0.0, "out_max": 1.0, "setpoint": 200.0, "anti_windup": False})
    oven = OvenChamber("oven")
    oven.parameters.update({"thermal_resistance": 0.5, "thermal_capacity": 200.0, "ambient_temperature": 25.0, "initial_temperature": 25.0, "heater_power_max": 1000.0})
    sd = SimulationData(time_step=0.1)

    temps: list[float] = []
    for k in range(3000):
        t = k * 0.1
        oven.update(t, 0.1, sd)
        t_cur = float(oven.outputs["oven_current_temp"])
        temps.append(t_cur)
        pid.inputs["measured"] = t_cur
        pid.update(t, 0.1, sd)
        duty = ctrl.step(float(pid.outputs["control"]), t_cur)
        oven.inputs["heater_top_duty"] = duty

    ss_temp = temps[-1]
    peak = max(temps)
    overshoot_pct = max(0.0, (peak - 200.0) / 200.0 * 100.0)
    settle_s = next((i * 0.1 for i in range(len(temps)) if all(abs(x - 200.0) <= 4.0 for x in temps[i:])), 300.0)

    # Phase B: Inject thermal sensor fault > 250 C and verify instant role safety trip
    fault_duty = ctrl.step(0.9, ss_temp, fault_inject=265.0)
    return {
        "steady_state_temp_c": round(ss_temp, 3),
        "overshoot_pct": round(overshoot_pct, 3),
        "settling_time_s": round(settle_s, 2),
        "fault_error_code": ctrl.globals["error_code"],
        "fault_duty_after_trip": fault_duty,
    }


# ---------- R7: Sandbox Throughput & Undefined Global Typo Detection ----------

def evaluate_r7_sandbox_and_typo_f1() -> dict[str, Any]:
    mod = _load_assistant()
    code = 'GLOBAL_VARIABLES = {"thermistor_top": 25, "heater_top_duty": 0, "error_code": 0}\n'

    tp = fp = fn = 0
    t0 = time.perf_counter()
    for i in range(10):
        valid_body = f'self.globals["heater_top_duty"] = {i * 5}\nreturn 0'
        res_v = mod.test_role_function_body(code, valid_body)
        if res_v["undefined_globals"]:
            fp += 1

        typo_body = f'self.globals["heater_top_typo_{i}"] = 1\nreturn 0'
        res_t = mod.test_role_function_body(code, typo_body)
        if f"heater_top_typo_{i}" in res_t["undefined_globals"]:
            tp += 1
        else:
            fn += 1
    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    return {
        "runs": 20,
        "avg_ms_per_sandbox": round(elapsed_ms / 20.0, 2),
        "typo_precision_pct": round(100.0 * tp / max(1, tp + fp), 2),
        "typo_recall_pct": round(100.0 * tp / max(1, tp + fn), 2),
    }


# ---------- R8: Scale Benchmark (200 Role Functions x 50 C/H Files) ----------

def evaluate_r8_scale_benchmark(work_dir: Path) -> dict[str, Any]:
    mod = _load_assistant()
    c_dir = work_dir / "r8_c"
    c_dir.mkdir(parents=True, exist_ok=True)
    for fi in range(40):
        chunks = []
        for k in range(4):
            idx = fi * 4 + k
            if idx < 100:
                chunks.append(
                    f"/* comment with {{braces}} */ int F_Role_{idx:03d}(StateContext *ctx) {{\n"
                    f"    const char *s = \"}}\";\n"
                    f"    if (ctx->data.v0 > {idx}) {{ ctx->data.v1 = {idx}; }}\n"
                    f"    return 0;\n}}"
                )
            elif idx < 150:
                chunks.append(f"int F_Role_{idx:03d}(StateContext *ctx) {{ (void)ctx; return 0; }}")
        if chunks:
            (c_dir / f"mod_{fi:02d}.c").write_text("\n\n".join(chunks), encoding="utf-8")
    for hi in range(10):
        (c_dir / f"hdr_{hi:02d}.h").write_text("int F_ProtoHelper(void *ctx);\n", encoding="utf-8")

    py_lines = ['GLOBAL_VARIABLES = {"v0": 0, "v1": 0}']
    for idx in range(200):
        lyr = f"Layer{idx // 20}"
        py_lines.append(f"# STABLE_USER_CODE_START:{lyr}.F_Role_{idx:03d}")
        py_lines.append("return 0")
        py_lines.append(f"# STABLE_USER_CODE_END:{lyr}.F_Role_{idx:03d}")
    py_file = work_dir / "r8_powersim.py"
    py_code = "\n".join(py_lines)
    py_file.write_text(py_code, encoding="utf-8")

    t0 = time.perf_counter()
    report = mod.batch_convert_c_sources(py_code, code_file=py_file, c_paths=[str(c_dir)])
    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    sm = report["summary"]
    return {
        "total_functions": sm["total"],
        "c_files_scanned": report["c_sources"]["c_file_count"],
        "c_converted": sm["c_converted"],
        "c_stub": sm["c_stub"],
        "missing_in_c": sm["missing_in_c"],
        "elapsed_ms": round(elapsed_ms, 2),
        "throughput_funcs_per_sec": round(sm["total"] / max(1e-6, elapsed_ms / 1000.0), 1),
    }


def run_all_role_quant_evaluations(work_dir: Path | None = None) -> dict[str, Any]:
    if work_dir is None:
        with tempfile.TemporaryDirectory(prefix="psb_role_quant_") as td:
            return run_all_role_quant_evaluations(Path(td))
    work_dir.mkdir(parents=True, exist_ok=True)
    return {
        "R1_coverage_60": evaluate_r1_60func_coverage(work_dir / "r1"),
        "R2_c_fidelity_12": evaluate_r2_c_conversion_fidelity(),
        "R3_stub_protection": evaluate_r3_stub_classification_and_protection(work_dir / "r3"),
        "R4_relocation": evaluate_r4_source_relocation_recovery(work_dir / "r4"),
        "R5_pack_roundtrip": evaluate_r5_role_pack_and_temp_roundtrip(),
        "R6_closed_loop_oven": evaluate_r6_closed_loop_oven_with_role_assistant(),
        "R7_sandbox_typo": evaluate_r7_sandbox_and_typo_f1(),
        "R8_scale_200": evaluate_r8_scale_benchmark(work_dir / "r8"),
    }


class TestRoleFunctionQuantitativeEval:
    def test_r1_60func_coverage_and_batch_yield(self, tmp_path):
        r = evaluate_r1_60func_coverage(tmp_path)
        print(f"\n[Role Quant R1] {r}")
        assert r["total_functions"] == 60
        assert r["batch_filled_count"] >= 20
        assert r["batch_syntax_ok_rate_pct"] == 100.0
        if r["xml_present"]:
            assert r["xml_meta_coverage_pct"] == 100.0
            assert r["var_meta_count"] >= 30

    def test_r2_c_conversion_numerical_fidelity(self):
        r = evaluate_r2_c_conversion_fidelity()
        print(f"\n[Role Quant R2] {r}")
        assert r["syntax_valid_count"] == 12
        assert r["oracle_pass_count"] == 12, r["failures"]
        assert r["max_numeric_error"] == 0.0

    def test_r3_stub_detection_and_protection(self, tmp_path):
        r = evaluate_r3_stub_classification_and_protection(tmp_path)
        print(f"\n[Role Quant R3] {r}")
        assert r["impl_recall_pct"] == 100.0
        assert r["stub_recall_pct"] == 100.0
        assert r["stub_precision_pct"] == 100.0
        assert r["missing_recall_pct"] == 100.0
        assert r["protected_overwrite_leaks"] == 0
        assert r["default_checked_stubs"] == 0
        assert r["safe_default_checked"] == 7

    def test_r4_relocation_and_missing_recovery(self, tmp_path):
        r = evaluate_r4_source_relocation_recovery(tmp_path)
        print(f"\n[Role Quant R4] {r}")
        assert r["recovery_rate_pct"] == 100.0

    def test_r5_role_pack_and_temp_roundtrip(self):
        r = evaluate_r5_role_pack_and_temp_roundtrip()
        print(f"\n[Role Quant R5] {r}")
        assert r["exported_count"] == 2
        assert r["roundtrip_preserved_pct"] == 100.0
        assert r["temp_py_ast_valid"] is True

    def test_r6_closed_loop_oven_co_simulation(self):
        r = evaluate_r6_closed_loop_oven_with_role_assistant()
        print(f"\n[Role Quant R6] {r}")
        assert abs(r["steady_state_temp_c"] - 200.0) < 2.0
        assert r["overshoot_pct"] < 5.0
        assert r["settling_time_s"] < 100.0
        assert r["fault_error_code"] == 5
        assert r["fault_duty_after_trip"] == 0.0

    def test_r7_sandbox_and_typo_f1(self):
        r = evaluate_r7_sandbox_and_typo_f1()
        print(f"\n[Role Quant R7] {r}")
        assert r["typo_precision_pct"] == 100.0
        assert r["typo_recall_pct"] == 100.0
        assert r["avg_ms_per_sandbox"] < 50.0

    def test_r8_scale_benchmark(self, tmp_path):
        r = evaluate_r8_scale_benchmark(tmp_path)
        print(f"\n[Role Quant R8] {r}")
        assert r["total_functions"] == 200
        assert r["c_converted"] == 100
        assert r["c_stub"] == 50
        assert r["missing_in_c"] == 50
        assert r["elapsed_ms"] < 5000.0


def _print_scorecard(sc: dict[str, Any]) -> None:
    r1 = sc["R1_coverage_60"]
    r2 = sc["R2_c_fidelity_12"]
    r3 = sc["R3_stub_protection"]
    r4 = sc["R4_relocation"]
    r5 = sc["R5_pack_roundtrip"]
    r6 = sc["R6_closed_loop_oven"]
    r7 = sc["R7_sandbox_typo"]
    r8 = sc["R8_scale_200"]
    print("=" * 78)
    print("PowerSimBuilder StaTable Role Function Assistant Quantitative Scorecard")
    print("=" * 78)
    print(f"R1. 60-Func StaTable Coverage     : total={r1['total_functions']}, xml_meta={r1['xml_meta_coverage_pct']}%, batch={r1['batch_filled_count']} ({r1['batch_yield_pct']}%)")
    print(f"R2. C->Py Fidelity (12 idioms)    : pass={r2['oracle_pass_count']}/{r2['total_cases']} ({r2['fidelity_pct']}%), max_err={r2['max_numeric_error']:.3e}")
    print(f"R3. Stub Detection & Protection   : impl={r3['impl_recall_pct']}%, stub_P/R={r3['stub_precision_pct']}%/{r3['stub_recall_pct']}%, leaks={r3['protected_overwrite_leaks']}")
    print(f"R4. Relocated / Missing Recovery  : {r4['scenarios_passed']}/{r4['total_scenarios']} ({r4['recovery_rate_pct']}%)")
    print(f"R5. .psbrole.json & Temp Roundtrip: exported={r5['exported_count']}, preserved={r5['roundtrip_preserved_pct']}%, temp_ast={r5['temp_py_ast_valid']}")
    print(f"R6. Closed-Loop Oven (300s PID)   : ss={r6['steady_state_temp_c']}C, ovs={r6['overshoot_pct']}%, settle={r6['settling_time_s']}s, fault_duty={r6['fault_duty_after_trip']}")
    print(f"R7. Sandbox & Typo Detection      : P={r7['typo_precision_pct']}%, R={r7['typo_recall_pct']}%, avg={r7['avg_ms_per_sandbox']} ms/run")
    print(f"R8. Scale (200 funcs x C files)   : {r8['c_converted']} conv / {r8['c_stub']} stub / {r8['missing_in_c']} miss in {r8['elapsed_ms']} ms ({r8['throughput_funcs_per_sec']} fn/s)")
    print("=" * 78)


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--json", default="", help="Optional JSON output path")
    args = ap.parse_args()
    scorecard = run_all_role_quant_evaluations()
    _print_scorecard(scorecard)
    if args.json:
        out_p = Path(args.json)
        out_p.parent.mkdir(parents=True, exist_ok=True)
        out_p.write_text(json.dumps(scorecard, indent=2, ensure_ascii=False), encoding="utf-8")
        print(f"Saved JSON scorecard to {out_p}")
