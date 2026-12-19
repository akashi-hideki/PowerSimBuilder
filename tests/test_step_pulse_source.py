from __future__ import annotations

from python_runtime.components import McuExtIrq, StepPulseSource


def test_step_pulse_permanent_step():
    src = StepPulseSource("door")
    src.parameters.update({
        "step_time_s": 2.0,
        "duration_s": 0.0,
        "initial_value": 0.0,
        "high_value": 1.0,
        "repeat_period_s": 0.0,
    })
    src.update(1.9, 0.1, None)
    assert src.outputs["value"] == 0.0
    assert src.outputs["active"] == 0.0
    src.update(2.0, 0.1, None)
    assert src.outputs["value"] == 1.0
    assert src.outputs["active"] == 1.0
    src.update(50.0, 0.1, None)
    assert src.outputs["value"] == 1.0


def test_step_pulse_oneshot_and_periodic():
    src = StepPulseSource("pulse")
    src.parameters.update({
        "step_time_s": 1.0,
        "duration_s": 0.5,
        "initial_value": 0.0,
        "high_value": 3.3,
        "repeat_period_s": 2.0,
    })
    src.update(0.5, 0.1, None)
    assert src.outputs["value"] == 0.0
    src.update(1.2, 0.1, None)
    assert src.outputs["value"] == 3.3
    src.update(1.6, 0.1, None)
    assert src.outputs["value"] == 0.0
    src.update(3.1, 0.1, None)
    assert src.outputs["value"] == 3.3


def test_step_pulse_triggers_mcu_ext_irq():
    src = StepPulseSource("door")
    src.parameters.update({"step_time_s": 1.0, "duration_s": 0.0, "initial_value": 0.0, "high_value": 1.0})
    ext = McuExtIrq("ext")
    ext.parameters.update({"edge": "rising", "threshold": 0.5, "blanking_ms": 0.0, "debounce_ms": 0.0})
    fired_times = []
    for i in range(20):
        t = i * 0.1
        src.update(t, 0.1, None)
        ext.inputs["pin"] = src.outputs["value"]
        ext.update(t, 0.1, None)
        if ext.outputs["irq_pulse"]:
            fired_times.append(round(t, 2))
    assert fired_times == [1.0]
