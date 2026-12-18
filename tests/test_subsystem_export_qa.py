# -*- coding: utf-8 -*-
"""
Automated QA tests for subsystem export behavior.

Covers 6 questions:
  Q1. Recursive subsystem support
  Q2. Parameter name collision behavior
  Q3. t_end propagation from project.json
  Q4. Internal connection 1-step delay (Jacobi)
  Q5. Boundary input initialization to 0.0
  Q6. Single-component -> all ports become boundary

Run:
    python -m pytest tests/test_subsystem_export_qa.py -v -s
"""
import json
import re
import subprocess
import sys
import zipfile
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parent.parent
EXPORTER = REPO / "tools" / "export_subsystem.py"
USER_COMPONENTS = REPO / "user_components"


# ---------- helpers ----------

def _write_psbproj(path, components, connections=None, t_end=5.0, name=None):
    project = {
        "schemaVersion": "2.0",
        "metadata": {
            "name": name or path.stem,
            "description": "",
            "createdAt": "2026-12-12T00:00:00Z",
            "createdBy": "test",
            "dt": 0.001,
            "tEnd": t_end,
        },
        "components": components,
        "connections": connections or [],
    }
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("project.json", json.dumps(project))
    return path


def _component(instance, type_, inputs, outputs, params=None):
    return {
        "instanceName": instance,
        "descriptor": {
            "Name": instance,
            "Type": type_,
            "Category": "Test",
            "Parameters": [
                {"Name": k, "Type": "double", "DefaultValue": v}
                for k, v in (params or {}).items()
            ],
            "InputPorts": list(inputs),
            "OutputPorts": list(outputs),
        },
        "parameters": dict(params or {}),
        "location": {"x": 0, "y": 0},
    }


def _connection(src, sport, dst, dport):
    """psbproj connection format: {"from": "Instance.Port", "to": "Instance.Port"}."""
    return {
        "from": f"{src}.{sport}",
        "to":   f"{dst}.{dport}",
    }


def _run_export(psbproj, subsystem_name, outdir):
    result = subprocess.run(
        [sys.executable, str(EXPORTER),
         str(psbproj), "--name", subsystem_name, "--output", str(outdir)],
        capture_output=True, text=True,
    )
    if result.returncode != 0:
        raise RuntimeError(
            f"export failed (exit={result.returncode})\n"
            f"STDOUT:\n{result.stdout}\nSTDERR:\n{result.stderr}")
    return result


def _yaml_value(yaml_text, key):
    """Extract a top-level scalar value from generated YAML."""
    m = re.search(rf'^{re.escape(key)}:\s*(.+)$', yaml_text, re.MULTILINE)
    return m.group(1).strip() if m else None


def _yaml_section_keys(yaml_text, section):
    """Return the keys of a 2-space-indented YAML section."""
    m = re.search(rf'^{re.escape(section)}:\s*$((?:\n[ \t]+.+)*)',
                  yaml_text, re.MULTILINE)
    if not m:
        return []
    block = m.group(1)
    keys = []
    for line in block.split("\n"):
        mm = re.match(r'^  (\S[^:]*):', line)
        if mm:
            keys.append(mm.group(1).strip())
    return keys


# ---------- Q1: recursive subsystem ----------

class TestQ1_RecursiveSubsystem:
    """Does exporting a project that CONTAINS a user-registered subsystem
    generate an import of that subsystem?"""

    def test_import_path_for_registered_subsystem(self, tmp_path):
        # OvenController is a registered subsystem (user_components/OvenController/)
        registered = (USER_COMPONENTS / "OvenController" / "subsystem.py").exists()
        if not registered:
            pytest.skip("OvenController not registered — cannot test")

        comps = [
            _component("OvenController1", "OvenController",
                       ["PID Controller.setpoint"],
                       ["OvenChamber.heater_power"]),
            _component("Gain1", "Gain", ["in"], ["out"]),
        ]
        conns = [_connection("OvenController1",
                             "OvenChamber.heater_power", "Gain1", "in")]
        proj = tmp_path / "recursive.psbproj"
        _write_psbproj(proj, comps, conns)
        outdir = tmp_path / "out"
        _run_export(proj, "Recursive", outdir)

        py = (outdir / "subsystem.py").read_text(encoding="utf-8")
        import_lines = [l for l in py.split("\n") if "import" in l and "OvenController" in l]
        print("\n[Q1] generated imports mentioning OvenController:")
        for l in import_lines:
            print(f"   {l.strip()}")

        # KEY OBSERVATION: what path does the generated code use?
        has_python_runtime = any("python_runtime.components" in l for l in import_lines)
        has_user_components = any("user_components" in l for l in import_lines)

        print(f"[Q1] uses python_runtime.components? {has_python_runtime}")
        print(f"[Q1] uses user_components?           {has_user_components}")

        # Phase 4: nested subsystems import from user_components.<Name>.subsystem
        assert has_user_components and not has_python_runtime, (
            f"Expected user_components import for OvenController, got: {import_lines}"
        )


# ---------- Q2: parameter name collision ----------

class TestQ2_ParameterCollision:
    """Two internal components with the same parameter name but different
    defaults — what does the exported yaml + py contain?"""

    def test_collision_two_pids(self, tmp_path):
        comps = [
            _component("PID_A", "PIDController",
                       ["setpoint", "measured"], ["control"],
                       params={"kp": 0.01, "ki": 0.0001}),
            _component("PID_B", "PIDController",
                       ["setpoint", "measured"], ["control"],
                       params={"kp": 0.99, "ki": 0.5}),
        ]
        proj = tmp_path / "collision.psbproj"
        _write_psbproj(proj, comps, [])
        outdir = tmp_path / "out"
        _run_export(proj, "Collision", outdir)

        yaml_text = (outdir / "subsystem.yaml").read_text(encoding="utf-8")
        py_text = (outdir / "subsystem.py").read_text(encoding="utf-8")

        # yaml: colliding "kp" parameters are disambiguated per component
        m_a = re.search(r'^  PID_A\.kp:\s*\n    default:\s*(.+)$', yaml_text, re.MULTILINE)
        m_b = re.search(r'^  PID_B\.kp:\s*\n    default:\s*(.+)$', yaml_text, re.MULTILINE)
        assert m_a is not None, "PID_A.kp missing from yaml"
        assert m_b is not None, "PID_B.kp missing from yaml"
        assert float(m_a.group(1).strip()) == pytest.approx(0.01)
        assert float(m_b.group(1).strip()) == pytest.approx(0.99)

        # py: each internal component keeps its original value AND binds to self.parameters
        kp_assignments = re.findall(
            r'self\._(\w+)\.parameters\["kp"\]\s*=\s*([0-9.]+)', py_text)
        values_by_comp = dict(kp_assignments)
        assert values_by_comp.get("pid_a") == "0.01", \
            f"PID_A kp lost: {values_by_comp.get('pid_a')}"
        assert values_by_comp.get("pid_b") == "0.99", \
            f"PID_B kp lost: {values_by_comp.get('pid_b')}"
        assert '"PID_A.kp": 0.01' in py_text
        assert '"PID_B.kp": 0.99' in py_text


# ---------- Q3: t_end propagation ----------

class TestQ3_TEndPropagation:
    """Does the exported yaml t_end match project.json metadata.tEnd?"""

    @pytest.mark.parametrize("t_end", [1.0, 5.0, 42.5, 300.0])
    def test_t_end_matches(self, tmp_path, t_end):
        comps = [_component("G", "Gain", ["in"], ["out"])]
        proj = tmp_path / f"te_{t_end}.psbproj"
        _write_psbproj(proj, comps, [], t_end=t_end)
        outdir = tmp_path / "out"
        _run_export(proj, "TE", outdir)
        yaml_text = (outdir / "subsystem.yaml").read_text(encoding="utf-8")
        yaml_t_end = _yaml_value(yaml_text, "t_end")
        print(f"\n[Q3] project tEnd={t_end} -> yaml t_end={yaml_t_end}")
        assert yaml_t_end is not None, "t_end missing in yaml"
        assert float(yaml_t_end) == t_end, \
            f"t_end mismatch: project={t_end}, yaml={yaml_t_end}"


# ---------- Q4: internal connection 1-step delay ----------

class TestQ4_JacobiDelay:
    """Internal connections in update() must read PREVIOUS-step outputs.
    Pattern: self._<dst>.inputs[<p>] = self._<src>.outputs[<q>]
    BEFORE either component's update() is called."""

    def test_internal_connection_reads_outputs_before_updates(self, tmp_path):
        comps = [
            _component("A", "Gain", ["inA"], ["outA"]),
            _component("B", "Gain", ["inB"], ["outB"]),
        ]
        conns = [_connection("A", "outA", "B", "inB")]
        proj = tmp_path / "jacobi.psbproj"
        _write_psbproj(proj, comps, conns)
        outdir = tmp_path / "out"
        _run_export(proj, "Jacobi", outdir)
        py = (outdir / "subsystem.py").read_text(encoding="utf-8")

        lines = py.split("\n")
        update_start = next(i for i, l in enumerate(lines) if "def update" in l)

        # End of update(): first line AFTER update_start that is
        #   (a) a next class method  ("    def "), or
        #   (b) module-level (starts at column 0) — but not update_start itself.
        # If neither appears before EOF, use len(lines).
        update_end = len(lines)
        for i in range(update_start + 1, len(lines)):
            s = lines[i]
            if s.startswith("    def "):
                update_end = i; break
            if s and not s.startswith(" ") and not s.startswith("\t"):
                update_end = i; break

        # find internal connection assignment inside update()
        conn_line = None
        for i in range(update_start, update_end):
            if 'inputs["inB"]' in lines[i] and 'outputs["outA"]' in lines[i]:
                conn_line = i
                break
        assert conn_line is not None, "internal connection assignment not found"
        print(f"\n[Q4] internal connection at L{conn_line}: {lines[conn_line].strip()}")

        # find update() calls for A and B
        update_calls = [i for i in range(update_start, update_end)
                        if re.search(r'self\._[ab]\.update\(', lines[i])]
        assert update_calls, "no internal update() calls found"
        print(f"[Q4] internal update() calls at: {update_calls}")

        # Jacobi invariant: connection assignment must precede BOTH update() calls
        assert conn_line < min(update_calls), (
            f"internal connection at L{conn_line} is AFTER an update() at "
            f"L{min(update_calls)} — would cause sequential (Gauss-Seidel) "
            f"not parallel (Jacobi) semantics")


# ---------- Q5: boundary input initialization ----------

class TestQ5_BoundaryInit:
    """All boundary inputs (and outputs) must be initialized to 0.0 in __init__."""

    def test_boundary_init_zero(self, tmp_path):
        comps = [_component("C1", "Gain", ["inA", "inB"], ["outX"])]
        proj = tmp_path / "init.psbproj"
        _write_psbproj(proj, comps, [])
        outdir = tmp_path / "out"
        _run_export(proj, "Init", outdir)
        py = (outdir / "subsystem.py").read_text(encoding="utf-8")

        # expected keys per boundary
        expected_in = ['"C1.inA"', '"C1.inB"']
        expected_out = ['"C1.outX"']

        print("\n[Q5] boundary initialization lines:")
        for key in expected_in + expected_out:
            m = re.search(rf'self\.(inputs|outputs)\[{re.escape(key)}\]\s*=\s*(\S+)', py)
            assert m, f"missing initialization for {key}"
            side, value = m.group(1), m.group(2)
            print(f"   self.{side}[{key}] = {value}")
            assert value.rstrip(";") == "0.0", \
                f"{key} initialized to {value}, expected 0.0"

        print(f"[Q5] RESULT: all boundary I/O initialized to 0.0")


# ---------- Q6: single component = all ports boundary ----------

class TestQ6_SingleComponent:
    """A project with exactly one component and zero connections should
    promote ALL its input ports to boundary inputs and ALL its output ports
    to boundary outputs."""

    def test_single_component_all_ports_boundary(self, tmp_path):
        comps = [_component("Solo", "Gain",
                            ["inA", "inB", "inC"],
                            ["outX", "outY"])]
        proj = tmp_path / "solo.psbproj"
        _write_psbproj(proj, comps, [])
        outdir = tmp_path / "out"
        _run_export(proj, "Solo", outdir)
        yaml_text = (outdir / "subsystem.yaml").read_text(encoding="utf-8")

        input_keys = _yaml_section_keys(yaml_text, "inputs")
        output_keys = _yaml_section_keys(yaml_text, "outputs")
        print(f"\n[Q6] boundary inputs  ({len(input_keys)}): {input_keys}")
        print(f"[Q6] boundary outputs ({len(output_keys)}): {output_keys}")

        assert len(input_keys) == 3, \
            f"expected 3 boundary inputs, got {input_keys}"
        assert len(output_keys) == 2, \
            f"expected 2 boundary outputs, got {output_keys}"

        # every port must appear exactly once with instance-qualified name
        for p in ("Solo.inA", "Solo.inB", "Solo.inC"):
            assert any(p in k for k in input_keys), f"missing {p}"
        for p in ("Solo.outX", "Solo.outY"):
            assert any(p in k for k in output_keys), f"missing {p}"


# ---------- Q7-Q12: Phase 1 & reliability tests ----------

def _import_subsystem_class(out_dir: Path, class_name: str):
    """Dynamically load generated subsystem.py with src/ on sys.path."""
    import importlib.util
    src_root = str(REPO / "src")
    if src_root not in sys.path:
        sys.path.insert(0, src_root)
    spec = importlib.util.spec_from_file_location(
        f"test_sub_{class_name}_{id(out_dir)}", out_dir / "subsystem.py"
    )
    mod = importlib.util.module_from_spec(spec)
    assert spec is not None and spec.loader is not None
    spec.loader.exec_module(mod)
    return getattr(mod, class_name)


class TestQ7_ExternalParametersAndSimulation:
    """Q7: Externalized parameters can be changed and affect live simulation."""

    def test_single_component_parameter_exposed_and_live_update(self, tmp_path):
        from python_runtime import SimulationData

        comps = [_component("Gain1", "Gain", ["input"], ["output"], params={"gain": 2.0, "bias": 0.0})]
        proj = tmp_path / "gain_param.psbproj"
        _write_psbproj(proj, comps, [])
        outdir = tmp_path / "GainSub"
        _run_export(proj, "GainSub", outdir)

        cls = _import_subsystem_class(outdir, "GainSub")
        sub = cls("sub1")
        assert sub.parameters["gain"] == 2.0

        sim_data = SimulationData(time_step=0.01)
        sub.inputs["Gain1.input"] = 3.0
        sub.update(0.0, 0.01, sim_data)
        assert sub.outputs["Gain1.output"] == pytest.approx(6.0)

        # Modify parameter externally and verify runtime output updates
        sub.parameters["gain"] = 5.0
        sub.update(0.01, 0.01, sim_data)
        assert sub.outputs["Gain1.output"] == pytest.approx(15.0)

    def test_colliding_parameters_disambiguated_and_independent(self, tmp_path):
        from python_runtime import SimulationData

        comps = [
            _component("G_A", "Gain", ["input"], ["output"], params={"gain": 2.0}),
            _component("G_B", "Gain", ["input"], ["output"], params={"gain": 4.0}),
        ]
        proj = tmp_path / "two_gains.psbproj"
        _write_psbproj(proj, comps, [])
        outdir = tmp_path / "TwoGains"
        _run_export(proj, "TwoGains", outdir)

        cls = _import_subsystem_class(outdir, "TwoGains")
        sub = cls("tg1")
        assert sub.parameters["G_A.gain"] == 2.0
        assert sub.parameters["G_B.gain"] == 4.0

        sub.parameters["G_A.gain"] = 10.0
        sim_data = SimulationData(time_step=0.01)
        sub.inputs["G_A.input"] = 1.5
        sub.inputs["G_B.input"] = 1.5
        sub.update(0.0, 0.01, sim_data)
        assert sub.outputs["G_A.output"] == pytest.approx(15.0)
        assert sub.outputs["G_B.output"] == pytest.approx(6.0)


class TestQ8_DescriptionSaved:
    """Q8: Description passed via --description is saved in subsystem.yaml."""

    def test_description_saved_with_special_chars(self, tmp_path):
        comps = [_component("G1", "Gain", ["input"], ["output"], params={"gain": 1.0})]
        proj = tmp_path / "desc.psbproj"
        _write_psbproj(proj, comps, [])
        outdir = tmp_path / "DescSub"
        desc_text = '2段PID制御: "High-Gain" #v1'

        res = subprocess.run(
            [sys.executable, str(EXPORTER), str(proj),
             "--name", "DescSub", "--description", desc_text, "--output", str(outdir)],
            capture_output=True, text=True,
        )
        assert res.returncode == 0, res.stderr
        yaml_text = (outdir / "subsystem.yaml").read_text(encoding="utf-8")
        assert "2段PID制御" in yaml_text
        assert "High-Gain" in yaml_text


class TestQ9_CycleDetection:
    """Q9: Algebraic/feedback cycles trigger an explicit warning and remain valid."""

    def test_feedback_cycle_warns_and_runs(self, tmp_path):
        from python_runtime import SimulationData

        comps = [
            _component("A", "Gain", ["input"], ["output"], params={"gain": 0.5}),
            _component("B", "Gain", ["input"], ["output"], params={"gain": 2.0}),
        ]
        conns = [
            _connection("A", "output", "B", "input"),
            _connection("B", "output", "A", "input"),
        ]
        proj = tmp_path / "cycle.psbproj"
        _write_psbproj(proj, comps, conns)
        outdir = tmp_path / "CycleSub"
        res = _run_export(proj, "CycleSub", outdir)

        assert "[WARN]" in res.stdout
        assert "cycle" in res.stdout.lower()
        yaml_text = (outdir / "subsystem.yaml").read_text(encoding="utf-8")
        assert "has_cycle: true" in yaml_text

        cls = _import_subsystem_class(outdir, "CycleSub")
        sub = cls("c1")
        sub.update(0.0, 0.01, SimulationData(time_step=0.01))


class TestQ10_KeywordAndIdentifierRejection:
    """Q10: Python reserved keywords and invalid identifiers must be rejected."""

    @pytest.mark.parametrize("bad_name", ["class", "def", "import", "return", "True", "None", "123abc", "foo-bar"])
    def test_rejects_invalid_or_keyword_names(self, tmp_path, bad_name):
        comps = [_component("G1", "Gain", ["input"], ["output"])]
        proj = tmp_path / "badname.psbproj"
        _write_psbproj(proj, comps, [])
        outdir = tmp_path / "BadOut"
        res = subprocess.run(
            [sys.executable, str(EXPORTER), str(proj),
             "--name", bad_name, "--output", str(outdir)],
            capture_output=True, text=True,
        )
        assert res.returncode != 0
        assert not outdir.exists()


class TestQ11_SafeAtomicOverwrite:
    """Q11: Overwriting removes stale files and preserves existing dir on failure."""

    def test_overwrite_removes_stale_files(self, tmp_path):
        comps = [_component("G1", "Gain", ["input"], ["output"], params={"gain": 2.0})]
        proj = tmp_path / "ow.psbproj"
        _write_psbproj(proj, comps, [])
        outdir = tmp_path / "OverwriteSub"
        outdir.mkdir(parents=True)
        stale = outdir / "stale_old_file.txt"
        stale.write_text("old", encoding="utf-8")

        _run_export(proj, "OverwriteSub", outdir)
        assert not stale.exists()
        assert (outdir / "subsystem.py").is_file()
        assert (outdir / "subsystem.yaml").is_file()

    def test_failed_export_preserves_existing_directory(self, tmp_path):
        outdir = tmp_path / "KeepMe"
        outdir.mkdir(parents=True)
        sentinel = outdir / "subsystem.py"
        sentinel.write_text("# existing valid subsystem", encoding="utf-8")

        bad_proj = tmp_path / "corrupt.psbproj"
        bad_proj.write_text("not a zip", encoding="utf-8")
        res = subprocess.run(
            [sys.executable, str(EXPORTER), str(bad_proj),
             "--name", "KeepMe", "--output", str(outdir)],
            capture_output=True, text=True,
        )
        assert res.returncode != 0
        assert sentinel.read_text(encoding="utf-8") == "# existing valid subsystem"


class TestQ12_SpecialCharEscaping:
    """Q12: Special characters in port/parameter names yield valid Python syntax."""

    def test_special_chars_in_ports_and_params_parse_cleanly(self, tmp_path):
        import ast

        comps = [
            _component(
                "Comp-1",
                "Gain",
                ['in "quoted"'],
                ["out\nline"],
                params={'p"1': 3.5},
            )
        ]
        proj = tmp_path / "special.psbproj"
        _write_psbproj(proj, comps, [])
        outdir = tmp_path / "SpecialSub"
        _run_export(proj, "SpecialSub", outdir)
        py_text = (outdir / "subsystem.py").read_text(encoding="utf-8")
        ast.parse(py_text)


# ---------- Phase 2: Port renaming, metadata & inspect-ports tests ----------

class TestP2_PortRenamingAndMetadata:
    """Phase 2: External port renaming, description/unit persistence, and validation."""

    def test_port_renaming_metadata_and_live_simulation(self, tmp_path):
        from python_runtime import SimulationData

        comps = [
            _component("Lag1", "FirstOrderLag", ["input"], ["output"],
                       params={"time_constant": 0.5, "gain": 1.0, "initial_output": 0.0}),
            _component("Gain1", "Gain", ["input"], ["output"], params={"gain": 3.0, "bias": 0.0}),
        ]
        conns = [_connection("Lag1", "output", "Gain1", "input")]
        proj = tmp_path / "p2_rename.psbproj"
        _write_psbproj(proj, comps, conns)

        port_map_path = tmp_path / "port_map.json"
        port_map_path.write_text(json.dumps({
            "inputs": [
                {"internal": "Lag1.input", "external": "Setpoint", "unit": "V", "description": "Command voltage"}
            ],
            "outputs": [
                {"internal": "Gain1.output", "external": "Feedback", "unit": "A", "description": "Scaled feedback"}
            ],
        }), encoding="utf-8")

        outdir = tmp_path / "MotorBlock"
        res = subprocess.run(
            [sys.executable, str(EXPORTER), str(proj),
             "--name", "MotorBlock",
             "--description", "Motor plant + feedback gain",
             "--port-map", str(port_map_path),
             "--output", str(outdir)],
            capture_output=True, text=True,
        )
        assert res.returncode == 0, res.stderr

        py_text = (outdir / "subsystem.py").read_text(encoding="utf-8")
        yaml_text = (outdir / "subsystem.yaml").read_text(encoding="utf-8")

        assert 'self.inputs["Setpoint"] = 0.0' in py_text
        assert 'self.outputs["Feedback"] = 0.0' in py_text
        assert 'self.inputs["Lag1.input"]' not in py_text
        assert "Setpoint: Lag1.input" in yaml_text
        assert "Feedback: Gain1.output" in yaml_text
        assert "port_metadata:" in yaml_text
        assert "unit: V" in yaml_text
        assert "Command voltage" in yaml_text

        cls = _import_subsystem_class(outdir, "MotorBlock")
        sub = cls("mb1")
        assert list(sub.inputs.keys()) == ["Setpoint"]
        assert list(sub.outputs.keys()) == ["Feedback"]

        sim_data = SimulationData(time_step=0.01)
        sub.inputs["Setpoint"] = 1.0
        for step in range(5):
            sub.update(step * 0.01, 0.01, sim_data)
        assert sub.outputs["Feedback"] > 0.0

    def test_unwired_boundary_input_preserves_internal_default_setpoint(self, tmp_path):
        comps = [
            _component(
                "pid",
                "PIDController",
                ["measured", "setpoint"],
                ["control", "error", "p_term", "i_term", "d_term", "saturated"],
                params={"kp": 0.05, "ki": 0.0, "kd": 0.0, "out_min": 0.0, "out_max": 1.0, "setpoint": 200.0},
            ),
            _component(
                "oven",
                "OvenChamber",
                ["heater_top_duty", "heater_bottom_duty", "fan_duty"],
                ["oven_current_temp", "thermistor_top"],
                params={"initial_temperature": 25.0, "ambient_temperature": 25.0},
            ),
        ]
        conns = [
            _connection("pid", "control", "oven", "heater_top_duty"),
            _connection("oven", "oven_current_temp", "pid", "measured"),
        ]
        proj = tmp_path / "oven_pid.psbproj"
        _write_psbproj(proj, comps, conns)
        outdir = tmp_path / "OvenLoopSub"
        _run_export(proj, "OvenLoopSub", outdir)

        from python_runtime import SimulationData

        cls = _import_subsystem_class(outdir, "OvenLoopSub")
        sim_data = SimulationData(time_step=0.01)

        # Case 1: Unwired on Main Canvas -> internal PID parameter setpoint=200 drives positive error/heating
        sub_unwired = cls("s_unwired")
        for step in range(50):
            sub_unwired.update(step * 0.01, 0.01, sim_data)
        assert sub_unwired.outputs["pid.error"] > 100.0
        assert sub_unwired._oven.outputs["oven_current_temp"] > 25.0
        assert sub_unwired.outputs["oven.thermistor_top"] > 25.0

        # Case 2: Explicitly wired/written 0.0 overrides setpoint to 0.0 (error becomes negative -25)
        sub_zero = cls("s_zero")
        sub_zero.inputs["pid.setpoint"] = 0.0
        sub_zero.update(0.0, 0.01, sim_data)
        assert sub_zero.outputs["pid.error"] == pytest.approx(-25.0)

        # Case 3: reset() clears driven state so unwired default applies again
        sub_zero.reset()
        sub_zero.update(0.0, 0.01, sim_data)
        assert sub_zero.outputs["pid.error"] > 100.0

    def test_rejects_duplicate_and_empty_external_port_names(self, tmp_path):
        comps = [
            _component("G1", "Gain", ["input"], ["output"]),
            _component("G2", "Gain", ["input"], ["output"]),
        ]
        proj = tmp_path / "p2_dup.psbproj"
        _write_psbproj(proj, comps, [])

        dup_map = tmp_path / "dup.json"
        dup_map.write_text(json.dumps({
            "inputs": [
                {"internal": "G1.input", "external": "In"},
                {"internal": "G2.input", "external": "In"},
            ],
            "outputs": [],
        }), encoding="utf-8")

        res_dup = subprocess.run(
            [sys.executable, str(EXPORTER), str(proj),
             "--name", "DupSub", "--port-map", str(dup_map),
             "--output", str(tmp_path / "DupOut")],
            capture_output=True, text=True,
        )
        assert res_dup.returncode != 0

        empty_map = tmp_path / "empty.json"
        empty_map.write_text(json.dumps({
            "inputs": [{"internal": "G1.input", "external": "   "}],
            "outputs": [],
        }), encoding="utf-8")

        res_empty = subprocess.run(
            [sys.executable, str(EXPORTER), str(proj),
             "--name", "EmptySub", "--port-map", str(empty_map),
             "--output", str(tmp_path / "EmptyOut")],
            capture_output=True, text=True,
        )
        assert res_empty.returncode != 0

    def test_inspect_ports_cli(self, tmp_path):
        comps = [
            _component("A", "Gain", ["inA"], ["outA"]),
            _component("B", "Gain", ["inB"], ["outB"]),
        ]
        conns = [_connection("A", "outA", "B", "inB")]
        proj = tmp_path / "inspect.psbproj"
        _write_psbproj(proj, comps, conns)

        res = subprocess.run(
            [sys.executable, str(EXPORTER), str(proj), "--inspect-ports"],
            capture_output=True, text=True,
        )
        assert res.returncode == 0, res.stderr
        parsed = json.loads(res.stdout)
        assert parsed == {"inputs": ["A.inA"], "outputs": ["B.outB"]}


# ---------- Phase 3: Versioning, source preservation & rollback tests ----------

class TestP3_VersioningAndEditing:
    """Phase 3: Versioning, source_project.psbproj persistence, history, and rollback."""

    def test_version_bump_history_source_and_restore(self, tmp_path):
        from python_runtime import SimulationData

        outdir = tmp_path / "VerSub"

        # 1) Initial export (v1.0.0)
        proj1 = tmp_path / "v1.psbproj"
        _write_psbproj(
            proj1,
            [_component("G1", "Gain", ["input"], ["output"], params={"gain": 2.0})],
            [],
        )
        res1 = subprocess.run(
            [sys.executable, str(EXPORTER), str(proj1),
             "--name", "VerSub", "--description", "v1 desc",
             "--changelog", "Initial version", "--output", str(outdir)],
            capture_output=True, text=True,
        )
        assert res1.returncode == 0, res1.stderr
        assert (outdir / "source_project.psbproj").is_file()
        assert (outdir / "port_map.json").is_file()
        assert '__version__ = "1.0.0"' in (outdir / "subsystem.py").read_text(encoding="utf-8")
        yaml1 = (outdir / "subsystem.yaml").read_text(encoding="utf-8")
        assert "version: 1.0.0" in yaml1
        assert "Initial version" in yaml1

        # 2) Re-register with updated gain (auto-bumps to 1.0.1 & archives v1.0.0)
        proj2 = tmp_path / "v2.psbproj"
        _write_psbproj(
            proj2,
            [_component("G1", "Gain", ["input"], ["output"], params={"gain": 7.0})],
            [],
        )
        res2 = subprocess.run(
            [sys.executable, str(EXPORTER), str(proj2),
             "--name", "VerSub", "--description", "v2 desc",
             "--changelog", "Bumped gain to 7", "--output", str(outdir)],
            capture_output=True, text=True,
        )
        assert res2.returncode == 0, res2.stderr
        assert '__version__ = "1.0.1"' in (outdir / "subsystem.py").read_text(encoding="utf-8")
        yaml2 = (outdir / "subsystem.yaml").read_text(encoding="utf-8")
        assert "version: 1.0.1" in yaml2
        assert "Bumped gain to 7" in yaml2
        assert (outdir / "versions" / "v1.0.0" / "subsystem.py").is_file()
        assert (outdir / "versions" / "v1.0.0" / "source_project.psbproj").is_file()

        # Verify v1.0.1 runtime gain is 7.0
        cls2 = _import_subsystem_class(outdir, "VerSub")
        s2 = cls2("s2")
        s2.inputs["G1.input"] = 3.0
        s2.update(0.0, 0.01, SimulationData(time_step=0.01))
        assert s2.outputs["G1.output"] == pytest.approx(21.0)

        # 3) Rollback to v1.0.0 via --restore-version
        res_restore = subprocess.run(
            [sys.executable, str(EXPORTER), "--restore-version", "1.0.0", "--output", str(outdir)],
            capture_output=True, text=True,
        )
        assert res_restore.returncode == 0, res_restore.stderr
        assert '__version__ = "1.0.0"' in (outdir / "subsystem.py").read_text(encoding="utf-8")
        yaml_r = (outdir / "subsystem.yaml").read_text(encoding="utf-8")
        assert "Restored from v1.0.0" in yaml_r

        cls1 = _import_subsystem_class(outdir, "VerSub")
        s1 = cls1("s1")
        s1.inputs["G1.input"] = 3.0
        s1.update(0.0, 0.01, SimulationData(time_step=0.01))
        assert s1.outputs["G1.output"] == pytest.approx(6.0)


# ---------- Q13-Q14: Phase 4 hierarchical subsystems & .psbsubsystem packaging ----------

class TestQ13_HierarchicalNestedSubsystems:
    """Q13: Hierarchical nested subsystems (PowerConversion -> Inverter + Controller)."""

    def test_nested_subsystem_live_simulation_and_self_cycle_guard(self, tmp_path):
        from python_runtime import SimulationData

        uc_dir = tmp_path / "user_components"
        uc_dir.mkdir(parents=True)
        (uc_dir / "__init__.py").write_text("", encoding="utf-8")

        # 1) Child subsystem: Inverter (Gain=2.0)
        inv_proj = tmp_path / "inverter.psbproj"
        _write_psbproj(
            inv_proj,
            [_component("Stage", "Gain", ["input"], ["output"], params={"gain": 2.0, "bias": 0.0})],
            [],
        )
        inv_pm = tmp_path / "inv_pm.json"
        inv_pm.write_text(json.dumps({
            "inputs": [{"internal": "Stage.input", "external": "Cmd"}],
            "outputs": [{"internal": "Stage.output", "external": "Vout"}],
        }), encoding="utf-8")
        subprocess.run(
            [sys.executable, str(EXPORTER), str(inv_proj),
             "--name", "Inverter", "--port-map", str(inv_pm),
             "--output", str(uc_dir / "Inverter")],
            check=True, capture_output=True, text=True,
        )

        # 2) Child subsystem: Controller (Gain=3.0)
        ctrl_proj = tmp_path / "controller.psbproj"
        _write_psbproj(
            ctrl_proj,
            [_component("Law", "Gain", ["input"], ["output"], params={"gain": 3.0, "bias": 0.0})],
            [],
        )
        ctrl_pm = tmp_path / "ctrl_pm.json"
        ctrl_pm.write_text(json.dumps({
            "inputs": [{"internal": "Law.input", "external": "Ref"}],
            "outputs": [{"internal": "Law.output", "external": "Duty"}],
        }), encoding="utf-8")
        subprocess.run(
            [sys.executable, str(EXPORTER), str(ctrl_proj),
             "--name", "Controller", "--port-map", str(ctrl_pm),
             "--output", str(uc_dir / "Controller")],
            check=True, capture_output=True, text=True,
        )

        # 3) Parent subsystem: PowerConversionSystem containing Controller -> Inverter
        pcs_proj = tmp_path / "pcs.psbproj"
        pcs_comps = [
            {
                "instanceName": "Ctrl1",
                "descriptor": {
                    "Name": "Controller",
                    "Type": "Subsystem",
                    "Category": "Subsystem",
                    "Parameters": [{"Name": "gain", "Type": "double", "DefaultValue": 3.0}],
                    "InputPorts": ["Ref"],
                    "OutputPorts": ["Duty"],
                },
                "parameters": {"gain": 3.0},
                "location": {"x": 0, "y": 0},
            },
            {
                "instanceName": "Inv1",
                "descriptor": {
                    "Name": "Inverter",
                    "Type": "Subsystem",
                    "Category": "Subsystem",
                    "Parameters": [{"Name": "gain", "Type": "double", "DefaultValue": 2.0}],
                    "InputPorts": ["Cmd"],
                    "OutputPorts": ["Vout"],
                },
                "parameters": {"gain": 2.0},
                "location": {"x": 200, "y": 0},
            },
        ]
        pcs_conns = [_connection("Ctrl1", "Duty", "Inv1", "Cmd")]
        _write_psbproj(pcs_proj, pcs_comps, pcs_conns)

        pcs_dir = uc_dir / "PowerConversionSystem"
        res = subprocess.run(
            [sys.executable, str(EXPORTER), str(pcs_proj),
             "--name", "PowerConversionSystem",
             "--user-components-dir", str(uc_dir),
             "--output", str(pcs_dir)],
            capture_output=True, text=True,
        )
        assert res.returncode == 0, res.stderr

        py_text = (pcs_dir / "subsystem.py").read_text(encoding="utf-8")
        yaml_text = (pcs_dir / "subsystem.yaml").read_text(encoding="utf-8")
        assert "from user_components.Controller.subsystem import Controller" in py_text
        assert "from user_components.Inverter.subsystem import Inverter" in py_text
        assert "dependencies:" in yaml_text
        assert "- Controller" in yaml_text
        assert "- Inverter" in yaml_text

        # Execute live simulation with tmp_path on sys.path so user_components resolves
        for _m in list(sys.modules):
            if _m == 'user_components' or _m.startswith('user_components.'):
                sys.modules.pop(_m, None)
        import importlib
        importlib.invalidate_caches()
        sys.path.insert(0, str(tmp_path))
        try:
            cls = _import_subsystem_class(pcs_dir, "PowerConversionSystem")
            pcs = cls("pcs1")
            sim_data = SimulationData(time_step=0.01)
            pcs.inputs["Ctrl1.Ref"] = 2.0
            # Step 0: Ctrl1 outputs 2.0*3.0=6.0; Step 1: Inv1 sees 6.0 and outputs 12.0
            pcs.update(0.0, 0.01, sim_data)
            pcs.update(0.01, 0.01, sim_data)
            assert pcs.outputs["Inv1.Vout"] == pytest.approx(12.0)
        finally:
            if str(tmp_path) in sys.path:
                sys.path.remove(str(tmp_path))
            for _m in list(sys.modules):
                if _m == 'user_components' or _m.startswith('user_components.'):
                    sys.modules.pop(_m, None)

        # 4) Direct self-recursion must be rejected
        self_proj = tmp_path / "self_loop.psbproj"
        _write_psbproj(self_proj, [pcs_comps[0]], [])
        bad_res = subprocess.run(
            [sys.executable, str(EXPORTER), str(self_proj),
             "--name", "Controller",
             "--user-components-dir", str(uc_dir),
             "--output", str(uc_dir / "Controller")],
            capture_output=True, text=True,
        )
        assert bad_res.returncode != 0


class TestQ14_PackageDistributionAndDependencies:
    """Q14: .psbsubsystem packaging bundles transitive deps and imports cleanly."""

    def test_package_export_and_import_with_dependencies(self, tmp_path):
        packager = REPO / "tools" / "package_subsystem.py"
        uc_src = tmp_path / "src_uc"
        uc_src.mkdir()

        # Child + Parent
        child_proj = tmp_path / "child.psbproj"
        _write_psbproj(child_proj, [_component("G1", "Gain", ["input"], ["output"], params={"gain": 4.0})], [])
        subprocess.run(
            [sys.executable, str(EXPORTER), str(child_proj),
             "--name", "ChildGain", "--output", str(uc_src / "ChildGain")],
            check=True, capture_output=True, text=True,
        )

        parent_proj = tmp_path / "parent.psbproj"
        _write_psbproj(
            parent_proj,
            [{
                "instanceName": "C1",
                "descriptor": {
                    "Name": "ChildGain",
                    "Type": "Subsystem",
                    "InputPorts": ["G1.input"],
                    "OutputPorts": ["G1.output"],
                },
                "parameters": {},
            }],
            [],
        )
        subprocess.run(
            [sys.executable, str(EXPORTER), str(parent_proj),
             "--name", "ParentSub",
             "--user-components-dir", str(uc_src),
             "--output", str(uc_src / "ParentSub")],
            check=True, capture_output=True, text=True,
        )

        pkg_file = tmp_path / "dist" / "ParentSub.psbsubsystem"
        res_pkg = subprocess.run(
            [sys.executable, str(packager), "ParentSub",
             "--user-components-dir", str(uc_src),
             "--output", str(pkg_file)],
            capture_output=True, text=True,
        )
        assert res_pkg.returncode == 0, res_pkg.stderr
        assert pkg_file.is_file()

        with zipfile.ZipFile(pkg_file, "r") as zf:
            names = set(zf.namelist())
            assert "subsystem.py" in names
            assert "subsystem.yaml" in names
            assert "source_project.psbproj" in names
            assert "dependencies/ChildGain/subsystem.py" in names

        # Import into clean target project user_components/
        uc_dst = tmp_path / "dst_uc"
        res_imp = subprocess.run(
            [sys.executable, str(packager), str(pkg_file),
             "--import", "--user-components-dir", str(uc_dst)],
            capture_output=True, text=True,
        )
        assert res_imp.returncode == 0, res_imp.stderr
        assert (uc_dst / "ParentSub" / "subsystem.py").is_file()
        assert (uc_dst / "ParentSub" / "subsystem.yaml").is_file()
        assert (uc_dst / "ChildGain" / "subsystem.py").is_file()


# ---------- summary report ----------

if __name__ == "__main__":
    pytest.main([__file__, "-v", "-s"])
