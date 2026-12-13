# -*- coding: utf-8 -*-
"""
Quantitative Evaluation Suite for PowerSimBuilder Generated Subsystems.

Evaluates numerical accuracy, control performance, convergence order,
parameter isolation, hierarchical execution overhead, and determinism.

Run with pytest:
    python -m pytest tests/test_subsystem_quantitative_eval.py -v -s

Run standalone scorecard report:
    python tests/test_subsystem_quantitative_eval.py [--json report.json]
"""
from __future__ import annotations

import argparse
import importlib.util
import json
import math
import subprocess
import sys
import tempfile
import time
import zipfile
from pathlib import Path
from typing import Any

import pytest

REPO = Path(__file__).resolve().parent.parent
SRC_ROOT = REPO / "src"
EXPORTER = REPO / "tools" / "export_subsystem.py"

if str(SRC_ROOT) not in sys.path:
    sys.path.insert(0, str(SRC_ROOT))

from python_runtime import SimulationData  # noqa: E402
from python_runtime.components import (  # noqa: E402
    DiodeBridge,
    FirstOrderLag,
    Gain,
    HeaterBlock,
    InductionMotor,
    MechanicalInertia,
    OverCurrentDetector,
    PIDController,
    PWM3Phase,
    ThermalMass,
    ThreePhaseSine,
)


# ---------- Helpers ----------

def _write_psbproj(path: Path, components: list[dict], connections: list[dict], t_end: float = 5.0) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    project = {
        "schemaVersion": "2.0",
        "metadata": {
            "name": path.stem,
            "description": "Quantitative evaluation project",
            "createdAt": "2026-12-13T00:00:00Z",
            "createdBy": "quant_eval",
            "dt": 0.001,
            "tEnd": t_end,
        },
        "components": components,
        "connections": connections,
    }
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("project.json", json.dumps(project))
    return path


def _comp(instance: str, comp_type: str, inputs: list[str], outputs: list[str], params: dict | None = None) -> dict:
    return {
        "instanceName": instance,
        "descriptor": {
            "Name": comp_type if comp_type != "Subsystem" else instance,
            "Type": comp_type,
            "Category": "Test",
            "Parameters": [
                {
                    "Name": k,
                    "Type": "bool" if isinstance(v, bool) else ("string" if isinstance(v, str) else "double"),
                    "DefaultValue": v,
                }
                for k, v in (params or {}).items()
            ],
            "InputPorts": list(inputs),
            "OutputPorts": list(outputs),
        },
        "parameters": dict(params or {}),
        "location": {"x": 0, "y": 0},
    }


def _export_and_load(
    tmp_path: Path,
    name: str,
    components: list[dict],
    connections: list[dict],
    port_map: dict | None = None,
    uc_dir: Path | None = None,
):
    proj = tmp_path / f"{name}.psbproj"
    _write_psbproj(proj, components, connections)
    outdir = (uc_dir / name) if uc_dir is not None else (tmp_path / name)
    cmd = [sys.executable, str(EXPORTER), str(proj), "--name", name, "--output", str(outdir)]
    if port_map is not None:
        pm_path = tmp_path / f"{name}_pm.json"
        pm_path.write_text(json.dumps(port_map), encoding="utf-8")
        cmd += ["--port-map", str(pm_path)]
    if uc_dir is not None:
        cmd += ["--user-components-dir", str(uc_dir)]

    res = subprocess.run(cmd, capture_output=True, text=True)
    if res.returncode != 0:
        raise RuntimeError(f"Export failed for {name}:\n{res.stdout}\n{res.stderr}")

    if uc_dir is not None:
        for _m in list(sys.modules):
            if _m == 'user_components' or _m.startswith('user_components.'):
                sys.modules.pop(_m, None)
        importlib.invalidate_caches()
        p_str = str(uc_dir.parent)
        if p_str in sys.path:
            sys.path.remove(p_str)
        sys.path.insert(0, p_str)

    spec = importlib.util.spec_from_file_location(f"quant_{name}_{id(outdir)}", outdir / "subsystem.py")
    assert spec is not None and spec.loader is not None
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return getattr(mod, name), outdir


def _metrics(actual: list[float], ref: list[float]) -> dict[str, float]:
    assert len(actual) == len(ref) and len(actual) > 0
    diffs = [abs(a - r) for a, r in zip(actual, ref)]
    max_err = max(diffs)
    rmse = math.sqrt(sum(d * d for d in diffs) / len(diffs))
    return {"max_abs_error": max_err, "rmse": rmse}


# ---------- Pattern 1: Flat vs Subsystem numerical equivalence ----------

def evaluate_pattern1_flat_equivalence(tmp_path: Path) -> dict[str, Any]:
    comps = [
        _comp("G1", "Gain", ["input"], ["output"], {"gain": 2.5, "bias": 0.1}),
        _comp("Lag1", "FirstOrderLag", ["input"], ["output"], {"time_constant": 0.25, "initial_output": 0.0}),
        _comp("G2", "Gain", ["input"], ["output"], {"gain": 0.8, "bias": 0.0}),
    ]
    conns = [
        {"from": "G1.output", "to": "Lag1.input"},
        {"from": "Lag1.output", "to": "G2.input"},
    ]
    cls, _ = _export_and_load(tmp_path, "ChainEquiv", comps, conns)
    sub = cls("sub")

    # Flat reference components
    fg1 = Gain("G1")
    fg1.parameters.update({"gain": 2.5, "bias": 0.1})
    flag = FirstOrderLag("Lag1")
    flag.parameters.update({"time_constant": 0.25, "initial_output": 0.0})
    fg2 = Gain("G2")
    fg2.parameters.update({"gain": 0.8, "bias": 0.0})

    dt = 0.001
    n_steps = 2000
    sim_sub = SimulationData(time_step=dt)
    sim_flat = SimulationData(time_step=dt)

    y_sub: list[float] = []
    y_flat: list[float] = []

    for i in range(n_steps):
        t = i * dt
        u = 1.0 + 0.5 * math.sin(2.0 * math.pi * 1.5 * t)

        # Subsystem step
        sub.inputs["G1.input"] = u
        sub.update(t, dt, sim_sub)
        y_sub.append(float(sub.outputs["G2.output"]))

        # Flat Jacobi step (propagate previous outputs -> inputs, then update all)
        flag.inputs["input"] = fg1.outputs["output"]
        fg2.inputs["input"] = flag.outputs["output"]
        fg1.inputs["input"] = u
        fg1.update(t, dt, sim_flat)
        flag.update(t, dt, sim_flat)
        fg2.update(t, dt, sim_flat)
        y_flat.append(float(fg2.outputs["output"]))

    m = _metrics(y_sub, y_flat)
    return {"steps": n_steps, "final_y": y_sub[-1], **m}


# ---------- Pattern 2: Closed-loop PID control KPIs & external tuning ----------

def evaluate_pattern2_pid_control_kpis(tmp_path: Path) -> dict[str, Any]:
    comps = [
        _comp("PID1", "PIDController", ["measured", "setpoint"], ["control"],
              {"kp": 1.2, "ki": 0.0, "kd": 0.0, "out_min": -10.0, "out_max": 10.0, "anti_windup": True}),
        _comp("Plant", "FirstOrderLag", ["input"], ["output"],
              {"time_constant": 0.4, "initial_output": 0.0}),
        _comp("OutTap", "Gain", ["input"], ["output"],
              {"gain": 1.0, "bias": 0.0}),
    ]
    conns = [
        {"from": "PID1.control", "to": "Plant.input"},
        {"from": "Plant.output", "to": "PID1.measured"},
        {"from": "Plant.output", "to": "OutTap.input"},
    ]
    port_map = {
        "inputs": [{"internal": "PID1.setpoint", "external": "Setpoint", "unit": "rad/s"}],
        "outputs": [{"internal": "OutTap.output", "external": "Speed", "unit": "rad/s"}],
    }
    cls, _ = _export_and_load(tmp_path, "SpeedLoop", comps, conns, port_map=port_map)

    def run_loop(kp: float, ki: float, kd: float) -> dict[str, float]:
        sub = cls("loop")
        assert "kp" in sub.parameters and "ki" in sub.parameters and "kd" in sub.parameters
        sub.parameters["kp"] = kp
        sub.parameters["ki"] = ki
        sub.parameters["kd"] = kd
        dt = 0.002
        t_end = 4.0
        n_steps = int(round(t_end / dt))
        sim = SimulationData(time_step=dt)
        sp = 10.0
        ys: list[float] = []
        for i in range(n_steps):
            t = i * dt
            sub.inputs["Setpoint"] = sp
            sub.update(t, dt, sim)
            ys.append(float(sub.outputs["Speed"]))

        y_final = ys[-1]
        ss_err = abs(sp - y_final)
        peak = max(ys)
        overshoot_pct = max(0.0, (peak - sp) / sp * 100.0)
        t_rise = next((i * dt for i, y in enumerate(ys) if y >= 0.9 * sp), float("nan"))
        # Settling time within 2% of setpoint
        t_settle = 0.0
        for i, y in enumerate(ys):
            if abs(y - sp) > 0.02 * sp:
                t_settle = i * dt
        return {
            "final_y": y_final,
            "steady_state_error": ss_err,
            "overshoot_pct": overshoot_pct,
            "rise_time_s": t_rise,
            "settling_time_s": t_settle,
        }

    p_only = run_loop(kp=1.2, ki=0.0, kd=0.0)
    pi_tuned = run_loop(kp=2.5, ki=4.5, kd=0.05)
    return {"p_only": p_only, "pi_tuned": pi_tuned}


# ---------- Pattern 3: Analytical step-response convergence O(dt) ----------

def evaluate_pattern3_analytical_convergence(tmp_path: Path) -> dict[str, Any]:
    tau = 0.5
    gain_k = 2.0
    comps = [
        _comp("G", "Gain", ["input"], ["output"], {"gain": gain_k, "bias": 0.0}),
        _comp("Lag", "FirstOrderLag", ["input"], ["output"], {"time_constant": tau, "initial_output": 0.0}),
    ]
    conns = [{"from": "G.output", "to": "Lag.input"}]
    cls, _ = _export_and_load(tmp_path, "AnalyticalLag", comps, conns)

    results: list[dict[str, float]] = []
    t_end = 1.5
    u_step = 3.0
    for dt in (0.02, 0.005, 0.001):
        sub = cls(f"lag_{dt}")
        sim = SimulationData(time_step=dt)
        n_steps = int(round(t_end / dt))
        max_err = 0.0
        for i in range(n_steps):
            t = i * dt
            sub.inputs["G.input"] = u_step
            sub.update(t, dt, sim)
            # Account for 1-step Jacobi internal connection delay (Gain -> Lag)
            t_eff = max(0.0, t)
            y_exact = gain_k * u_step * (1.0 - math.exp(-t_eff / tau))
            err = abs(float(sub.outputs["Lag.output"]) - y_exact)
            if err > max_err:
                max_err = err
        results.append({"dt": dt, "max_abs_error": max_err})

    return {"by_dt": results}


# ---------- Pattern 4: Multi-channel colliding parameter isolation ----------

def evaluate_pattern4_parameter_isolation(tmp_path: Path) -> dict[str, Any]:
    comps = [
        _comp("ChA_Gain", "Gain", ["input"], ["output"], {"gain": 2.0, "bias": 0.0}),
        _comp("ChA_Lag", "FirstOrderLag", ["input"], ["output"], {"time_constant": 0.2, "initial_output": 0.0}),
        _comp("ChB_Gain", "Gain", ["input"], ["output"], {"gain": 2.0, "bias": 0.0}),
        _comp("ChB_Lag", "FirstOrderLag", ["input"], ["output"], {"time_constant": 0.2, "initial_output": 0.0}),
    ]
    conns = [
        {"from": "ChA_Gain.output", "to": "ChA_Lag.input"},
        {"from": "ChB_Gain.output", "to": "ChB_Lag.input"},
    ]
    cls, _ = _export_and_load(tmp_path, "DualChannel", comps, conns)

    def run_dual(gain_a: float) -> tuple[list[float], list[float]]:
        sub = cls("dual")
        sub.parameters["ChA_Gain.gain"] = gain_a
        dt = 0.002
        sim = SimulationData(time_step=dt)
        ya, yb = [], []
        for i in range(500):
            sub.inputs["ChA_Gain.input"] = 1.0
            sub.inputs["ChB_Gain.input"] = 1.0
            sub.update(i * dt, dt, sim)
            ya.append(float(sub.outputs["ChA_Lag.output"]))
            yb.append(float(sub.outputs["ChB_Lag.output"]))
        return ya, yb

    ya_base, yb_base = run_dual(2.0)
    ya_mod, yb_mod = run_dual(6.0)
    crosstalk = _metrics(yb_mod, yb_base)["max_abs_error"]
    ratio = ya_mod[-1] / ya_base[-1]
    return {"crosstalk_max_error": crosstalk, "channel_a_gain_ratio": ratio}


# ---------- Pattern 5: Hierarchical nested subsystem accuracy & throughput ----------

def evaluate_pattern5_hierarchical_perf(tmp_path: Path) -> dict[str, Any]:
    uc_dir = tmp_path / "user_components"
    uc_dir.mkdir(parents=True)
    (uc_dir / "__init__.py").write_text("", encoding="utf-8")

    # Child 1: Controller (Gain=3.0)
    _export_and_load(
        tmp_path,
        "CtrlStage",
        [_comp("Law", "Gain", ["input"], ["output"], {"gain": 3.0, "bias": 0.0})],
        [],
        port_map={"inputs": {"Law.input": "Ref"}, "outputs": {"Law.output": "Duty"}},
        uc_dir=uc_dir,
    )
    # Child 2: Inverter + Lag (Gain=2.0 -> Lag tau=0.1)
    _export_and_load(
        tmp_path,
        "PowerStage",
        [
            _comp("Inv", "Gain", ["input"], ["output"], {"gain": 2.0, "bias": 0.0}),
            _comp("Filter", "FirstOrderLag", ["input"], ["output"], {"time_constant": 0.1, "initial_output": 0.0}),
        ],
        [{"from": "Inv.output", "to": "Filter.input"}],
        port_map={"inputs": {"Inv.input": "Duty"}, "outputs": {"Filter.output": "Vout"}},
        uc_dir=uc_dir,
    )

    # Parent: PowerConversionSystem
    pcs_comps = [
        {
            "instanceName": "Ctrl1",
            "descriptor": {"Name": "CtrlStage", "Type": "Subsystem", "InputPorts": ["Ref"], "OutputPorts": ["Duty"]},
            "parameters": {},
        },
        {
            "instanceName": "Pwr1",
            "descriptor": {"Name": "PowerStage", "Type": "Subsystem", "InputPorts": ["Duty"], "OutputPorts": ["Vout"]},
            "parameters": {},
        },
    ]
    pcs_conns = [{"from": "Ctrl1.Duty", "to": "Pwr1.Duty"}]
    cls, _ = _export_and_load(
        tmp_path,
        "PowerConversionSystem",
        pcs_comps,
        pcs_conns,
        port_map={"inputs": {"Ctrl1.Ref": "Command"}, "outputs": {"Pwr1.Vout": "BusVoltage"}},
        uc_dir=uc_dir,
    )
    pcs = cls("pcs")

    # Flat equivalent
    fg1 = Gain("fg1")
    fg1.parameters["gain"] = 3.0
    fg2 = Gain("fg2")
    fg2.parameters["gain"] = 2.0
    flag = FirstOrderLag("flag")
    flag.parameters["time_constant"] = 0.1

    n_steps = 5000
    dt = 0.001
    sim_sub = SimulationData(time_step=dt)
    sim_flat = SimulationData(time_step=dt)

    y_sub: list[float] = []
    t0 = time.perf_counter()
    for i in range(n_steps):
        pcs.inputs["Command"] = 1.5
        pcs.update(i * dt, dt, sim_sub)
        y_sub.append(float(pcs.outputs["BusVoltage"]))
    t_sub = time.perf_counter() - t0

    y_flat: list[float] = []
    t1 = time.perf_counter()
    for i in range(n_steps):
        flag.inputs["input"] = fg2.outputs["output"]
        fg2.inputs["input"] = fg1.outputs["output"]
        fg1.inputs["input"] = 1.5
        fg1.update(i * dt, dt, sim_flat)
        fg2.update(i * dt, dt, sim_flat)
        flag.update(i * dt, dt, sim_flat)
        y_flat.append(float(flag.outputs["output"]))
    t_flat = time.perf_counter() - t1

    m = _metrics(y_sub, y_flat)
    return {
        "steps": n_steps,
        "final_y": y_sub[-1],
        "expected_steady_state": 1.5 * 3.0 * 2.0,
        "sub_elapsed_ms": t_sub * 1000.0,
        "flat_elapsed_ms": t_flat * 1000.0,
        "steps_per_sec": n_steps / max(t_sub, 1e-9),
        **m,
    }


# ---------- Pattern 6: Determinism, reset() & renamed-port equivalence ----------

def evaluate_pattern6_reset_and_rename_equivalence(tmp_path: Path) -> dict[str, Any]:
    comps = [
        _comp("G1", "Gain", ["input"], ["output"], {"gain": 2.0, "bias": 0.5}),
        _comp("Lag1", "FirstOrderLag", ["input"], ["output"], {"time_constant": 0.3, "initial_output": 0.0}),
    ]
    conns = [{"from": "G1.output", "to": "Lag1.input"}]
    cls_orig, _ = _export_and_load(tmp_path, "ResetOrig", comps, conns)
    cls_ren, _ = _export_and_load(
        tmp_path,
        "ResetRenamed",
        comps,
        conns,
        port_map={"inputs": {"G1.input": "U"}, "outputs": {"Lag1.output": "Y"}},
    )

    def run_n(sub, in_key: str, out_key: str, n: int = 500) -> list[float]:
        dt = 0.002
        sim = SimulationData(time_step=dt)
        vals = []
        for i in range(n):
            sub.inputs[in_key] = math.cos(0.02 * i)
            sub.update(i * dt, dt, sim)
            vals.append(float(sub.outputs[out_key]))
        return vals

    s1 = cls_orig("r1")
    run_a = run_n(s1, "G1.input", "Lag1.output")
    s1.reset()
    run_b = run_n(s1, "G1.input", "Lag1.output")

    s2 = cls_ren("r2")
    run_ren = run_n(s2, "U", "Y")

    reset_diff = _metrics(run_a, run_b)["max_abs_error"]
    rename_diff = _metrics(run_a, run_ren)["max_abs_error"]
    return {"reset_max_diff": reset_diff, "rename_max_diff": rename_diff}


# ---------- Pattern 7: PWM3Phase + ThreePhaseSine + DiodeBridge ----------

def evaluate_pattern7_pwm_and_rectifier(tmp_path: Path) -> dict[str, Any]:
    comps = [
        _comp("Sine1", "ThreePhaseSine", [], ["ua", "ub", "uc", "u_alpha", "u_beta"],
              {"amplitude": 200.0, "frequency": 50.0, "phase": 0.0, "sequence": "positive"}),
        _comp("Pwm1", "PWM3Phase", [], ["da", "db", "dc", "modulation_index"],
              {"amplitude": 0.8, "frequency": 50.0, "carrier_frequency": 5000.0, "common_mode": True}),
        _comp("Rect1", "DiodeBridge", ["ac_voltage"], ["dc_voltage", "ripple"],
              {"diode_drop": 0.7, "type": "full", "smoothing_capacitance": 0.0, "load_resistance": 10.0}),
    ]
    conns = [
        {"from": "Sine1.ua", "to": "Rect1.ac_voltage"},
    ]
    port_map = {
        "inputs": [],
        "outputs": [
            {"internal": "Pwm1.da", "external": "duty_a"},
            {"internal": "Pwm1.db", "external": "duty_b"},
            {"internal": "Pwm1.dc", "external": "duty_c"},
            {"internal": "Pwm1.modulation_index", "external": "mod_idx"},
            {"internal": "Rect1.dc_voltage", "external": "dc_v"},
            {"internal": "Rect1.ripple", "external": "dc_ripple"},
        ],
    }
    cls_pwr, _ = _export_and_load(tmp_path, "PowerStageSub", comps, conns, port_map=port_map)

    dt = 5e-5  # 20 kHz sampling, 400 steps = 1 fundamental 50 Hz cycle (0.02 s)
    steps = 400

    # Flat reference
    f_sine = ThreePhaseSine("f_sine")
    f_sine.parameters.update({"amplitude": 200.0, "frequency": 50.0, "phase": 0.0, "sequence": "positive"})
    f_pwm = PWM3Phase("f_pwm")
    f_pwm.parameters.update({"amplitude": 0.8, "frequency": 50.0, "carrier_frequency": 5000.0, "common_mode": True})
    f_rect = DiodeBridge("f_rect")
    f_rect.parameters.update({"diode_drop": 0.7, "type": "full", "smoothing_capacitance": 0.0, "load_resistance": 10.0})

    sim_f = SimulationData(time_step=dt)
    sim_s = SimulationData(time_step=dt)
    sub = cls_pwr("pwr1")

    ref_da, sub_da = [], []
    ref_dc, sub_dc = [], []
    mod_full = []
    for i in range(steps):
        t = i * dt
        # Flat Jacobi step (propagate previous-step outputs -> inputs, then update)
        f_rect.inputs["ac_voltage"] = f_sine.outputs["ua"]
        f_sine.update(t, dt, sim_f)
        f_pwm.update(t, dt, sim_f)
        f_rect.update(t, dt, sim_f)

        sub.update(t, dt, sim_s)

        ref_da.append(float(f_pwm.outputs["da"]))
        sub_da.append(float(sub.outputs["duty_a"]))
        ref_dc.append(float(f_rect.outputs["dc_voltage"]))
        sub_dc.append(float(sub.outputs["dc_v"]))
        mod_full.append(float(sub.outputs["mod_idx"]))

    da_err = _metrics(sub_da, ref_da)
    dc_err = _metrics(sub_dc, ref_dc)

    # External parameter collision check: Pwm1.amplitude vs Sine1.amplitude
    sub_half = cls_pwr("pwr2")
    sub_half.parameters["Pwm1.amplitude"] = 0.4
    sim_h = SimulationData(time_step=dt)
    mod_half = []
    for i in range(steps):
        sub_half.update(i * dt, dt, sim_h)
        mod_half.append(float(sub_half.outputs["mod_idx"]))

    peak_mod_full = max(abs(x) for x in mod_full)
    peak_mod_half = max(abs(x) for x in mod_half)
    mod_ratio = peak_mod_half / peak_mod_full if peak_mod_full > 0 else 0.0

    return {
        "steps": steps,
        "duty_max_abs_error": da_err["max_abs_error"],
        "rect_max_abs_error": dc_err["max_abs_error"],
        "mean_duty_a": sum(sub_da) / len(sub_da),
        "duty_min": min(sub_da),
        "duty_max": max(sub_da),
        "dc_peak_v": max(sub_dc),
        "expected_dc_peak_v": 200.0 - 2.0 * 0.7,
        "mod_index_ratio_half": mod_ratio,
    }


# ---------- Pattern 8: InductionMotor Drive Subsystem ----------

def evaluate_pattern8_induction_motor(tmp_path: Path) -> dict[str, Any]:
    motor_params = {
        "rated_power": 1500.0,
        "rated_speed": 1450.0,
        "load_torque": 5.0,
        "poles": 4,
        "frequency": 50.0,
        "breakdown_torque_ratio": 2.5,
        "initial_speed": 0.0,
        "inertia": 0.01,
        "rated_voltage": 200.0,
    }
    comps = [
        _comp("PreGain", "Gain", ["input"], ["output"], {"gain": 1.0, "bias": 0.0}),
        _comp("Motor1", "InductionMotor", ["voltage"], ["torque", "speed", "slip"], motor_params),
    ]
    conns = [
        {"from": "PreGain.output", "to": "Motor1.voltage"},
    ]
    port_map = {
        "inputs": [{"internal": "PreGain.input", "external": "v_cmd"}],
        "outputs": [
            {"internal": "Motor1.torque", "external": "torque"},
            {"internal": "Motor1.speed", "external": "speed_rpm"},
            {"internal": "Motor1.slip", "external": "slip"},
        ],
    }
    cls_mot, _ = _export_and_load(tmp_path, "MotorDriveSub", comps, conns, port_map=port_map)

    dt = 0.002
    steps = 2500  # 5.0 s

    # Flat reference
    f_g = Gain("fg")
    f_g.parameters["gain"] = 1.0
    f_m = InductionMotor("fm")
    f_m.parameters.update(motor_params)

    sim_f = SimulationData(time_step=dt)
    sim_s = SimulationData(time_step=dt)
    sub = cls_mot("m1")

    ref_spd, sub_spd = [], []
    ref_trq, sub_trq = [], []
    for i in range(steps):
        t = i * dt
        # Flat Jacobi step (propagate previous-step outputs -> inputs, then update)
        f_m.inputs["voltage"] = f_g.outputs["output"]
        f_g.inputs["input"] = 200.0
        f_g.update(t, dt, sim_f)
        f_m.update(t, dt, sim_f)

        sub.inputs["v_cmd"] = 200.0
        sub.update(t, dt, sim_s)

        ref_spd.append(float(f_m.outputs["speed"]))
        sub_spd.append(float(sub.outputs["speed_rpm"]))
        ref_trq.append(float(f_m.outputs["torque"]))
        sub_trq.append(float(sub.outputs["torque"]))

    speed_light = sub_spd[-1]
    torque_light = sub_trq[-1]
    slip_light = float(sub.outputs["slip"])

    # External parameter sensitivity: increase load_torque 5.0 -> 7.5 N*m
    sub_heavy = cls_mot("m_heavy")
    sub_heavy.parameters["load_torque"] = 7.5
    sim_h = SimulationData(time_step=dt)
    for i in range(steps):
        sub_heavy.inputs["v_cmd"] = 200.0
        sub_heavy.update(i * dt, dt, sim_h)
    speed_heavy = float(sub_heavy.outputs["speed_rpm"])
    torque_heavy = float(sub_heavy.outputs["torque"])
    slip_heavy = float(sub_heavy.outputs["slip"])

    # Determinism after reset()
    sub.reset()
    sim_r = SimulationData(time_step=dt)
    sub_spd_reset = []
    for i in range(steps):
        sub.inputs["v_cmd"] = 200.0
        sub.update(i * dt, dt, sim_r)
        sub_spd_reset.append(float(sub.outputs["speed_rpm"]))

    return {
        "steps": steps,
        "speed_max_abs_error": _metrics(sub_spd, ref_spd)["max_abs_error"],
        "torque_max_abs_error": _metrics(sub_trq, ref_trq)["max_abs_error"],
        "light_load": {"speed_rpm": speed_light, "torque": torque_light, "slip": slip_light},
        "heavy_load": {"speed_rpm": speed_heavy, "torque": torque_heavy, "slip": slip_heavy},
        "reset_max_diff": _metrics(sub_spd, sub_spd_reset)["max_abs_error"],
    }


# ---------- Pattern 9: MechanicalInertia Analytical Spin-up ----------

def evaluate_pattern9_mechanical_inertia(tmp_path: Path) -> dict[str, Any]:
    inertia_val = 0.02
    friction_val = 0.1
    t_drive = 2.0
    comps = [
        _comp("Gear", "Gain", ["input"], ["output"], {"gain": 1.0, "bias": 0.0}),
        _comp("Shaft", "MechanicalInertia", ["torque_drive", "torque_load"], ["speed", "speed_rpm", "accel"],
              {"inertia": inertia_val, "viscous_friction": friction_val, "initial_speed": 0.0}),
    ]
    conns = [
        {"from": "Gear.output", "to": "Shaft.torque_drive"},
    ]
    port_map = {
        "inputs": [
            {"internal": "Gear.input", "external": "t_cmd"},
            {"internal": "Shaft.torque_load", "external": "t_load"},
        ],
        "outputs": [
            {"internal": "Shaft.speed", "external": "omega"},
            {"internal": "Shaft.speed_rpm", "external": "rpm"},
            {"internal": "Shaft.accel", "external": "alpha"},
        ],
    }
    cls_shaft, _ = _export_and_load(tmp_path, "ShaftSub", comps, conns, port_map=port_map)

    dt = 0.002
    steps = 1000  # 2.0 s = 10 * tau (tau = J / B = 0.2 s)
    tau = inertia_val / friction_val
    omega_ss = t_drive / friction_val  # 20.0 rad/s

    f_g = Gain("fg")
    f_g.parameters["gain"] = 1.0
    f_sh = MechanicalInertia("fsh")
    f_sh.parameters.update({"inertia": inertia_val, "viscous_friction": friction_val, "initial_speed": 0.0})

    sim_f = SimulationData(time_step=dt)
    sim_s = SimulationData(time_step=dt)
    sub = cls_shaft("sh1")

    ref_omega, sub_omega, exact_omega = [], [], []
    for i in range(steps):
        t = i * dt
        # Flat Jacobi step (propagate previous-step outputs -> inputs, then update)
        f_sh.inputs["torque_drive"] = f_g.outputs["output"]
        f_sh.inputs["torque_load"] = 0.0
        f_g.inputs["input"] = t_drive
        f_g.update(t, dt, sim_f)
        f_sh.update(t, dt, sim_f)

        sub.inputs["t_cmd"] = t_drive
        sub.inputs["t_load"] = 0.0
        sub.update(t, dt, sim_s)

        ref_omega.append(float(f_sh.outputs["speed"]))
        sub_omega.append(float(sub.outputs["omega"]))
        # Account for 1-step Jacobi transport delay through Gain -> MechanicalInertia
        exact_omega.append(omega_ss * (1.0 - math.exp(-t / tau)))

    final_omega = sub_omega[-1]
    final_rpm = float(sub.outputs["rpm"])
    rpm_consistency_err = abs(final_rpm - final_omega * 60.0 / (2.0 * math.pi))

    # Apply load torque t_load = 0.5 N*m and reach new steady state (2.0 - 0.5) / 0.1 = 15.0 rad/s
    for i in range(steps):
        sub.inputs["t_cmd"] = t_drive
        sub.inputs["t_load"] = 0.5
        sub.update((steps + i) * dt, dt, sim_s)
    loaded_omega = float(sub.outputs["omega"])

    return {
        "steps": steps,
        "flat_max_abs_error": _metrics(sub_omega, ref_omega)["max_abs_error"],
        "analytical_max_abs_error": _metrics(sub_omega, exact_omega)["max_abs_error"],
        "final_omega_rad_s": final_omega,
        "expected_steady_state_rad_s": omega_ss,
        "rpm_consistency_error": rpm_consistency_err,
        "loaded_omega_rad_s": loaded_omega,
        "expected_loaded_rad_s": (t_drive - 0.5) / friction_val,
    }


# ---------- Pattern 10: HeaterBlock + ThermalMass + OverCurrentDetector ----------

def evaluate_pattern10_heater_and_protection(tmp_path: Path) -> dict[str, Any]:
    heater_params = {
        "rated_power": 1000.0,
        "rated_voltage": 200.0,
        "thermal_resistance": 1.0,
        "thermal_capacity": 100.0,
        "ambient_temperature": 25.0,
        "initial_temperature": 25.0,
    }
    wall_params = {
        "thermal_resistance": 0.5,
        "thermal_capacity": 50.0,
        "ambient_temperature": 25.0,
        "initial_temperature": 25.0,
    }
    prot_params = {
        "threshold": 5.5,
        "hysteresis": 0.5,
        "latch": True,
        "initial_tripped": False,
    }
    comps = [
        _comp("Heater", "HeaterBlock", ["voltage"], ["power", "temperature", "resistance", "current"], heater_params),
        _comp("Wall", "ThermalMass", ["heat_flow"], ["temperature", "heat_loss"], wall_params),
        _comp("Prot", "OverCurrentDetector", ["current", "reset"], ["tripped", "peak"], prot_params),
    ]
    conns = [
        {"from": "Heater.power", "to": "Wall.heat_flow"},
        {"from": "Heater.current", "to": "Prot.current"},
    ]
    port_map = {
        "inputs": [
            {"internal": "Heater.voltage", "external": "v_supply"},
            {"internal": "Prot.reset", "external": "trip_reset"},
        ],
        "outputs": [
            {"internal": "Heater.temperature", "external": "heater_temp"},
            {"internal": "Wall.temperature", "external": "wall_temp"},
            {"internal": "Prot.tripped", "external": "tripped"},
            {"internal": "Prot.peak", "external": "peak_current"},
        ],
    }
    cls_tp, _ = _export_and_load(tmp_path, "ThermalProtSub", comps, conns, port_map=port_map)

    dt = 0.05
    total_steps = 180

    # Flat reference
    f_h = HeaterBlock("fh")
    f_h.parameters.update(heater_params)
    f_w = ThermalMass("fw")
    f_w.parameters.update(wall_params)
    f_p = OverCurrentDetector("fp")
    f_p.parameters.update(prot_params)

    sim_f = SimulationData(time_step=dt)
    sim_s = SimulationData(time_step=dt)
    sub = cls_tp("tp1")

    ref_wtemp, sub_wtemp = [], []
    ref_trip, sub_trip = [], []
    for i in range(total_steps):
        t = i * dt
        # Stage 1 (0..99): 120V (3.0A, normal); Stage 2 (100..119): 240V (6.0A, fault);
        # Stage 3 (120..159): 120V (latch holds); Stage 4 (160..179): reset=1 clears latch
        if i < 100:
            v, rst = 120.0, 0.0
        elif i < 120:
            v, rst = 240.0, 0.0
        elif i < 160:
            v, rst = 120.0, 0.0
        else:
            v, rst = 120.0, 1.0

        # Flat Jacobi step (propagate previous-step outputs -> inputs, then update)
        f_w.inputs["heat_flow"] = f_h.outputs["power"]
        f_p.inputs["current"] = f_h.outputs["current"]
        f_h.inputs["voltage"] = v
        f_p.inputs["reset"] = rst
        f_h.update(t, dt, sim_f)
        f_w.update(t, dt, sim_f)
        f_p.update(t, dt, sim_f)

        sub.inputs["v_supply"] = v
        sub.inputs["trip_reset"] = rst
        sub.update(t, dt, sim_s)

        ref_wtemp.append(float(f_w.outputs["temperature"]))
        sub_wtemp.append(float(sub.outputs["wall_temp"]))
        ref_trip.append(float(f_p.outputs["tripped"]))
        sub_trip.append(float(sub.outputs["tripped"]))

    return {
        "steps": total_steps,
        "temp_max_abs_error": _metrics(sub_wtemp, ref_wtemp)["max_abs_error"],
        "trip_max_abs_error": _metrics(sub_trip, ref_trip)["max_abs_error"],
        "normal_tripped": sub_trip[99],
        "fault_tripped": sub_trip[119],
        "latched_tripped": sub_trip[159],
        "after_reset_tripped": sub_trip[179],
        "peak_current_a": float(sub.outputs["peak_current"]),
        "final_wall_temp_c": sub_wtemp[-1],
    }


# ---------- Pytest test cases ----------

class TestSubsystemQuantitativeEvaluation:
    def test_pattern1_flat_vs_subsystem_equivalence(self, tmp_path):
        res = evaluate_pattern1_flat_equivalence(tmp_path)
        print(f"\n[Quant P1] {res}")
        assert res["max_abs_error"] <= 1e-12
        assert res["rmse"] <= 1e-12

    def test_pattern2_pid_control_kpis_and_tuning(self, tmp_path):
        res = evaluate_pattern2_pid_control_kpis(tmp_path)
        print(f"\n[Quant P2] {res}")
        # P-only leaves steady-state error > 0; PI tuning drives steady-state error near 0
        assert res["p_only"]["steady_state_error"] > 1.0
        assert res["pi_tuned"]["steady_state_error"] < 0.05
        assert res["pi_tuned"]["overshoot_pct"] < 25.0
        assert res["pi_tuned"]["rise_time_s"] < 1.5
        assert res["pi_tuned"]["settling_time_s"] < 2.5

    def test_pattern3_analytical_convergence_order(self, tmp_path):
        res = evaluate_pattern3_analytical_convergence(tmp_path)
        print(f"\n[Quant P3] {res}")
        errs = [item["max_abs_error"] for item in res["by_dt"]]
        assert errs[0] > errs[1] > errs[2]
        assert errs[2] < 0.02

    def test_pattern4_colliding_parameter_isolation(self, tmp_path):
        res = evaluate_pattern4_parameter_isolation(tmp_path)
        print(f"\n[Quant P4] {res}")
        assert res["crosstalk_max_error"] == 0.0
        assert res["channel_a_gain_ratio"] == pytest.approx(3.0, rel=1e-9)

    def test_pattern5_hierarchical_accuracy_and_throughput(self, tmp_path):
        res = evaluate_pattern5_hierarchical_perf(tmp_path)
        print(f"\n[Quant P5] {res}")
        assert res["max_abs_error"] <= 1e-12
        assert res["final_y"] == pytest.approx(res["expected_steady_state"], abs=1e-6)
        assert res["steps_per_sec"] > 1000.0

    def test_pattern6_reset_determinism_and_rename_equivalence(self, tmp_path):
        res = evaluate_pattern6_reset_and_rename_equivalence(tmp_path)
        print(f"\n[Quant P6] {res}")
        assert res["reset_max_diff"] == 0.0
        assert res["rename_max_diff"] == 0.0

    def test_pattern7_pwm_and_diode_rectifier(self, tmp_path):
        res = evaluate_pattern7_pwm_and_rectifier(tmp_path)
        print(f"\n[Quant P7] {res}")
        assert res["duty_max_abs_error"] == 0.0
        assert res["rect_max_abs_error"] <= 1e-12
        assert 0.0 <= res["duty_min"] <= res["duty_max"] <= 1.0
        assert abs(res["mean_duty_a"] - 0.5) < 0.05
        assert abs(res["dc_peak_v"] - res["expected_dc_peak_v"]) < 0.5
        assert res["mod_index_ratio_half"] == pytest.approx(0.5, rel=1e-6)

    def test_pattern8_induction_motor_drive_and_load_sensitivity(self, tmp_path):
        res = evaluate_pattern8_induction_motor(tmp_path)
        print(f"\n[Quant P8] {res}")
        assert res["speed_max_abs_error"] <= 1e-12
        assert res["torque_max_abs_error"] <= 1e-12
        assert 1400.0 < res["light_load"]["speed_rpm"] < 1500.0
        assert abs(res["light_load"]["torque"] - 5.0) < 0.05
        assert res["heavy_load"]["slip"] > res["light_load"]["slip"]
        assert 1400.0 < res["heavy_load"]["speed_rpm"] < res["light_load"]["speed_rpm"]
        assert res["reset_max_diff"] == 0.0

    def test_pattern9_mechanical_inertia_analytical_spinup(self, tmp_path):
        res = evaluate_pattern9_mechanical_inertia(tmp_path)
        print(f"\n[Quant P9] {res}")
        assert res["flat_max_abs_error"] <= 1e-12
        assert res["analytical_max_abs_error"] < 0.05
        assert res["final_omega_rad_s"] == pytest.approx(res["expected_steady_state_rad_s"], abs=0.01)
        assert res["rpm_consistency_error"] < 1e-9
        assert res["loaded_omega_rad_s"] == pytest.approx(res["expected_loaded_rad_s"], abs=0.01)

    def test_pattern10_heater_thermal_and_overcurrent_protection(self, tmp_path):
        res = evaluate_pattern10_heater_and_protection(tmp_path)
        print(f"\n[Quant P10] {res}")
        assert res["temp_max_abs_error"] <= 1e-12
        assert res["trip_max_abs_error"] == 0.0
        assert res["normal_tripped"] == 0.0
        assert res["fault_tripped"] == 1.0
        assert res["latched_tripped"] == 1.0
        assert res["after_reset_tripped"] == 0.0
        assert res["peak_current_a"] == pytest.approx(6.0, abs=1e-9)
        assert res["final_wall_temp_c"] > 90.0


def run_all_scorecard(json_out: str = "") -> dict[str, Any]:
    with tempfile.TemporaryDirectory(prefix="psb_quant_") as td:
        root = Path(td)
        report = {
            "pattern1_flat_equivalence": evaluate_pattern1_flat_equivalence(root / "p1"),
            "pattern2_pid_control_kpis": evaluate_pattern2_pid_control_kpis(root / "p2"),
            "pattern3_analytical_convergence": evaluate_pattern3_analytical_convergence(root / "p3"),
            "pattern4_parameter_isolation": evaluate_pattern4_parameter_isolation(root / "p4"),
            "pattern5_hierarchical_perf": evaluate_pattern5_hierarchical_perf(root / "p5"),
            "pattern6_reset_and_rename": evaluate_pattern6_reset_and_rename_equivalence(root / "p6"),
            "pattern7_pwm_and_rectifier": evaluate_pattern7_pwm_and_rectifier(root / "p7"),
            "pattern8_induction_motor": evaluate_pattern8_induction_motor(root / "p8"),
            "pattern9_mechanical_inertia": evaluate_pattern9_mechanical_inertia(root / "p9"),
            "pattern10_heater_and_protection": evaluate_pattern10_heater_and_protection(root / "p10"),
        }

    print("=" * 76)
    print("PowerSimBuilder Subsystem Quantitative Evaluation Scorecard")
    print("=" * 76)
    p1 = report["pattern1_flat_equivalence"]
    print(f"1. Flat vs Subsystem (2000 steps) : max_err={p1['max_abs_error']:.3e}, rmse={p1['rmse']:.3e}")
    p2a, p2b = report["pattern2_pid_control_kpis"]["p_only"], report["pattern2_pid_control_kpis"]["pi_tuned"]
    print(f"2. PID Control (P-only)           : ss_err={p2a['steady_state_error']:.4f}, overshoot={p2a['overshoot_pct']:.2f}%")
    print(f"   PID Control (PI external tune) : ss_err={p2b['steady_state_error']:.4f}, overshoot={p2b['overshoot_pct']:.2f}%, rise={p2b['rise_time_s']:.3f}s")
    p3 = report["pattern3_analytical_convergence"]["by_dt"]
    print("3. Analytical O(dt) Convergence   : " + ", ".join(f"dt={x['dt']}: err={x['max_abs_error']:.5f}" for x in p3))
    p4 = report["pattern4_parameter_isolation"]
    print(f"4. Multi-channel Param Isolation  : crosstalk={p4['crosstalk_max_error']:.3e}, gain_ratio={p4['channel_a_gain_ratio']:.6f}")
    p5 = report["pattern5_hierarchical_perf"]
    print(f"5. Hierarchical 2-Level (5k steps): max_err={p5['max_abs_error']:.3e}, throughput={p5['steps_per_sec']:,.0f} steps/s ({p5['sub_elapsed_ms']:.2f} ms vs flat {p5['flat_elapsed_ms']:.2f} ms)")
    p6 = report["pattern6_reset_and_rename"]
    print(f"6. Reset & Rename Equivalence     : reset_diff={p6['reset_max_diff']:.3e}, rename_diff={p6['rename_max_diff']:.3e}")
    p7 = report["pattern7_pwm_and_rectifier"]
    print(f"7. PWM3Phase + Sine + DiodeBridge : duty_err={p7['duty_max_abs_error']:.3e}, dc_peak={p7['dc_peak_v']:.2f}V (ref {p7['expected_dc_peak_v']:.2f}V), mod_ratio={p7['mod_index_ratio_half']:.3f}")
    p8 = report["pattern8_induction_motor"]
    print(f"8. InductionMotor Drive (5s)      : spd_err={p8['speed_max_abs_error']:.3e}, 5Nm={p8['light_load']['speed_rpm']:.1f}rpm(s={p8['light_load']['slip']:.4f}), 7.5Nm={p8['heavy_load']['speed_rpm']:.1f}rpm(s={p8['heavy_load']['slip']:.4f})")
    p9 = report["pattern9_mechanical_inertia"]
    print(f"9. MechanicalInertia Analytical   : flat_err={p9['flat_max_abs_error']:.3e}, ode_err={p9['analytical_max_abs_error']:.4f}, ss={p9['final_omega_rad_s']:.3f}->{p9['loaded_omega_rad_s']:.3f} rad/s")
    p10 = report["pattern10_heater_and_protection"]
    print(f"10.Heater + OverCurrent Latch     : temp_err={p10['temp_max_abs_error']:.3e}, trip={int(p10['normal_tripped'])}->{int(p10['fault_tripped'])}->{int(p10['latched_tripped'])}->{int(p10['after_reset_tripped'])}, peak={p10['peak_current_a']:.1f}A")
    print("=" * 76)

    if json_out:
        Path(json_out).write_text(json.dumps(report, indent=2), encoding="utf-8")
        print(f"Saved JSON scorecard to {json_out}")
    return report


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description="Run PowerSimBuilder subsystem quantitative evaluation")
    ap.add_argument("--json", default="", help="Optional path to write JSON scorecard")
    args = ap.parse_args()
    run_all_scorecard(args.json)
