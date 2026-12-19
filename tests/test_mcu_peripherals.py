"""Unit and closed-loop tests for MCU / Interrupt helper blocks and AI MCU prompt mode."""

from __future__ import annotations

import os
import sys
import types

import pytest

REPO_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
SRC_DIR = os.path.join(REPO_ROOT, "src")
TOOLS_DIR = os.path.join(REPO_ROOT, "tools")
for _p in (SRC_DIR, TOOLS_DIR):
    if _p not in sys.path:
        sys.path.insert(0, _p)

from python_runtime.components import (  # noqa: E402
    ControllerBox,
    McuAdc,
    McuExtIrq,
    McuSysTick,
    MtuCompareMatch,
    MtuInputCapture,
    MtuTimeBase,
)
import ai_prompt_assistant  # noqa: E402


class _FakeSimData:
    logs: list = []


def test_mcu_adc_fixed_period_quantization_and_delay():
    adc = McuAdc("adc1")
    adc.parameters["sample_period_ms"] = 2.0
    adc.parameters["bits"] = 10
    adc.parameters["v_min"] = 0.0
    adc.parameters["v_max"] = 5.0
    adc.parameters["conversion_delay_ms"] = 0.5
    adc.reset()

    sim = _FakeSimData()
    irq_times: list[float] = []
    dt = 0.0005  # 0.5 ms
    for step in range(11):  # t = 0.0 .. 5.0 ms
        t = step * dt
        adc.inputs["vin"] = 2.5 if t < 0.0018 else 5.0
        adc.update(t, dt, sim)
        if adc.outputs["eoc_irq"]:
            irq_times.append(round(t * 1000.0, 4))

    # Samples taken at t=0.0, 2.0, 4.0 ms; delayed EOC fires 0.5 ms later at 0.5, 2.5, 4.5 ms
    assert irq_times == [0.5, 2.5, 4.5]
    assert adc.outputs["adc_raw"] == 1023
    assert adc.outputs["adc_volt"] == pytest.approx(5.0, abs=1e-6)


def test_mtu_timebase_and_compare_match_up_and_wrap():
    tb = MtuTimeBase("tb0")
    tb.parameters.update({
        "pclk_hz": 1_000_000.0,
        "prescaler": 1,
        "count_mode": "up",
        "top_ticks": 100,
        "auto_clear": True,
    })
    tb.reset()

    cm = MtuCompareMatch("cm0")
    cm.parameters.update({
        "tgr_ticks": 30,
        "top_ticks": 100,
        "output_action": "pwm_active_high",
        "tick_hz": 1_000_000.0,
    })
    cm.reset()

    sim = _FakeSimData()
    dt = 10e-6  # 10 ticks per step
    matches = 0
    overflows = 0
    pin_high_steps = 0

    for i in range(21):  # 200 ticks -> 2 full periods
        t = i * dt
        tb.update(t, dt, sim)
        cm.inputs["tcnt"] = tb.outputs["tcnt"]
        cm.update(t, dt, sim)
        if tb.outputs["overflow_irq"]:
            overflows += 1
        if cm.outputs["match_irq"]:
            matches += 1
        if cm.outputs["pin_out"]:
            pin_high_steps += 1

    assert overflows == 2
    assert matches == 2
    assert cm.outputs["match_count"] == 2
    assert 4 <= pin_high_steps <= 8
    assert cm.outputs["pwm_avg"] == pytest.approx(0.3, abs=1e-6)


def test_mtu_timebase_up_down_valley_and_toggle():
    tb = MtuTimeBase("tb_ud")
    tb.parameters.update({
        "pclk_hz": 1_000_000.0,
        "prescaler": 1,
        "count_mode": "up_down",
        "top_ticks": 40,
    })
    tb.reset()

    cm = MtuCompareMatch("cm_tog")
    cm.parameters.update({
        "tgr_ticks": 20,
        "top_ticks": 40,
        "output_action": "toggle",
        "tick_hz": 1_000_000.0,
    })
    cm.reset()

    sim = _FakeSimData()
    dt = 10e-6  # 10 ticks/step -> peak at step 4, valley at step 8
    ovf = 0
    val = 0
    for i in range(10):
        tb.update(i * dt, dt, sim)
        cm.inputs["tcnt"] = tb.outputs["tcnt"]
        cm.update(i * dt, dt, sim)
        if tb.outputs["overflow_irq"]:
            ovf += 1
        if tb.outputs["valley_irq"]:
            val += 1

    assert ovf >= 1
    assert val >= 1
    assert cm.outputs["match_count"] >= 2


def test_mtu_input_capture_measures_period_and_frequency():
    tb = MtuTimeBase("tb_ic")
    tb.parameters.update({
        "pclk_hz": 1_000_000.0,
        "prescaler": 1,
        "top_ticks": 10_000,
    })
    tb.reset()

    ic = MtuInputCapture("ic0")
    ic.parameters.update({
        "edge": "rising",
        "threshold": 0.5,
        "tick_hz": 1_000_000.0,
        "top_ticks": 10_000,
    })
    ic.reset()

    sim = _FakeSimData()
    dt = 0.0005  # 0.5 ms -> 200 Hz signal has period 5 ms (10 steps)
    ic_count = 0
    for i in range(25):
        t = i * dt
        tb.update(t, dt, sim)
        ic.inputs["tcnt"] = tb.outputs["tcnt"]
        # 200 Hz square wave: high on steps 2..6, 12..16, 22..24
        phase = i % 10
        ic.inputs["pin_in"] = 3.3 if 2 <= phase <= 6 else 0.0
        ic.update(t, dt, sim)
        if ic.outputs["ic_irq"]:
            ic_count += 1

    assert ic_count >= 2
    assert ic.outputs["period_ms"] == pytest.approx(5.0, abs=1e-4)
    assert ic.outputs["freq_hz"] == pytest.approx(200.0, abs=1e-3)
    assert ic.outputs["delta_ticks"] == 5000


def test_mcu_ext_irq_hysteresis_blanking_and_clear():
    ext = McuExtIrq("ext0")
    ext.parameters.update({
        "edge": "rising",
        "threshold": 1.5,
        "hysteresis": 0.4,
        "blanking_ms": 2.0,
    })
    ext.reset()

    sim = _FakeSimData()
    pulses: list[int] = []
    # Trace crosses 1.7V at step 1 -> pulse, chatters inside hysteresis at step 2,
    # falls low at step 3, tries another rise at step 4 (within 2ms blanking -> suppressed),
    # rises cleanly at step 8 (>= 2ms later -> pulse).
    trace = [0.0, 2.0, 1.4, 0.2, 2.0, 0.2, 0.2, 0.2, 2.0]
    for i, vin in enumerate(trace):
        ext.inputs["pin"] = vin
        ext.inputs["irq_clear"] = 1 if i == 5 else 0
        ext.update(i * 0.0005, 0.0005, sim)
        if ext.outputs["irq_pulse"]:
            pulses.append(i)

    assert pulses == [1, 8]
    assert ext.outputs["irq_flag"] is True


def test_controller_box_irq_bindings_dispatch_to_runtime():
    class _StubRuntime:
        def __init__(self) -> None:
            self.globals = {"heater_duty": 0.0}
            self.queued: list[tuple[str, str]] = []
            self.direct: list[tuple[str, str]] = []
            self.ticks = 0

        def queue_event(self, layer: str, event: str) -> None:
            self.queued.append((layer, event))

        def fire_event(self, layer: str, event: str) -> None:
            self.direct.append((layer, event))

        def tick(self, t: float, dt: float, sim_data: object) -> None:
            self.ticks += 1

    rt = _StubRuntime()
    mod = types.ModuleType("fake_cb_mod")
    mod.build_runtime = lambda: rt

    cb = ControllerBox(
        "cb0",
        input_globals=["irq_mtu", "irq_eoc"],
        output_globals=["heater_duty"],
    )
    cb._module = mod
    cb._runtime = rt
    cb._globals = rt.globals
    cb.parameters["irq_bindings"] = "irq_mtu->MwOven:EV_MTU_MATCH:queue, irq_eoc->MwOven:EV_ADC_EOC:direct"

    sim = _FakeSimData()
    # Step 0: IRQ low -> no dispatch
    cb.inputs["irq_mtu"] = False
    cb.inputs["irq_eoc"] = False
    cb.update(0.0, 0.001, sim)
    assert rt.queued == []
    assert rt.direct == []

    # Step 1: Rising edges on both -> dispatched once
    cb.inputs["irq_mtu"] = True
    cb.inputs["irq_eoc"] = 1.0
    cb.update(0.001, 0.001, sim)
    assert rt.queued == [("MwOven", "EV_MTU_MATCH")]
    assert rt.direct == [("MwOven", "EV_ADC_EOC")]

    # Step 2: Held high -> must NOT re-trigger until falling edge
    cb.update(0.002, 0.001, sim)
    assert len(rt.queued) == 1
    assert len(rt.direct) == 1


def test_ai_prompt_assistant_supports_mcu_interrupt_mode():
    res = ai_prompt_assistant.build_prompt(
        code="class CustomTimPwm(Component):\n    pass\n",
        mode="mcu_interrupt",
        goal="Implement STM32/GD32 TIM1 complementary PWM with EXTI zero-cross blanking",
        lang="en",
    )
    assert res["mode_used"] == "mcu_interrupt"
    assert "MtuTimeBase" in res["prompt_text"]
    assert "STM32" in res["prompt_text"]
    assert "GD32" in res["prompt_text"]
    assert "irq_bindings" in res["prompt_text"]


def test_arm_tim_arbitrary_integer_prescaler_1mhz_tick():
    tb = MtuTimeBase("arm_tim1")
    tb.parameters.update({
        "pclk_hz": 72_000_000.0,
        "prescaler": 72,  # STM32/GD32 PSC = 71 -> divide by 72 -> 1 MHz tick
        "count_mode": "up",
        "top_ticks": 1000,  # ARR = 999 -> 1 ms period (1 kHz)
        "auto_clear": True,
    })
    tb.reset()
    assert tb.outputs["tick_hz"] == pytest.approx(1_000_000.0, abs=1e-6)

    sim = _FakeSimData()
    ovf = 0
    for i in range(11):  # 0.0 .. 1.0 ms at dt=0.1 ms
        tb.update(i * 0.0001, 0.0001, sim)
        if tb.outputs["overflow_irq"]:
            ovf += 1
    assert ovf == 1


def test_mtu_rcr_decimation_and_trgo_triggers_adc():
    tb = MtuTimeBase("arm_tim1")
    tb.parameters.update({
        "pclk_hz": 1_000_000.0,
        "prescaler": 1,
        "count_mode": "up",
        "top_ticks": 100,   # 0.1 ms period
        "auto_clear": True,
        "rcr": 2,           # UEV/TRGO once every 3 periods (0.3 ms)
        "trgo_source": "update",
    })
    tb.reset()

    adc = McuAdc("adc_sync")
    adc.parameters.update({
        "sample_period_ms": 10.0,  # ignored in ext_trigger mode
        "bits": 12,
        "v_min": 0.0,
        "v_max": 3.3,
        "trigger_mode": "ext_trigger",
    })
    adc.reset()

    sim = _FakeSimData()
    dt = 0.00005  # 50 us -> 6 periods over 13 steps (0 .. 0.6 ms)
    ovfs = 0
    uevs = 0
    eocs = 0
    for i in range(13):
        t = i * dt
        tb.update(t, dt, sim)
        adc.inputs["vin"] = 1.65
        adc.inputs["trig_in"] = tb.outputs["trgo"]
        adc.update(t, dt, sim)
        if tb.outputs["overflow_irq"]:
            ovfs += 1
        if tb.outputs["uev_irq"]:
            uevs += 1
        if adc.outputs["eoc_irq"]:
            eocs += 1

    assert ovfs == 6
    assert uevs == 2
    assert eocs == 2
    assert adc.outputs["adc_volt"] == pytest.approx(1.65, abs=0.01)


def test_mtu_compare_match_bkin_fault_latches_safe_state():
    cm = MtuCompareMatch("pwm_ch1")
    cm.parameters.update({
        "tgr_ticks": 800,
        "top_ticks": 1000,
        "output_action": "pwm_active_high",
        "break_enable": True,
        "break_polarity": "high",
        "break_idle_state": 0,
        "break_comp_idle_state": 1,
    })
    cm.reset()

    sim = _FakeSimData()
    # Normal active state: tcnt=100 < 800 -> pin_out=1
    cm.inputs["tcnt"] = 100
    cm.inputs["bkin"] = 0
    cm.update(0.0, 0.0001, sim)
    assert cm.outputs["pin_out"] == 1
    assert cm.outputs["break_latched"] is False

    # Break fault asserted -> safe state immediately + 1-step break_irq
    cm.inputs["bkin"] = 1
    cm.update(0.0001, 0.0001, sim)
    assert cm.outputs["pin_out"] == 0
    assert cm.outputs["pin_comp_out"] == 1
    assert cm.outputs["break_latched"] is True
    assert cm.outputs["break_irq"] is True

    # Break clears only on break_clear=1
    cm.inputs["bkin"] = 0
    cm.update(0.0002, 0.0001, sim)
    assert cm.outputs["break_latched"] is True
    assert cm.outputs["break_irq"] is False
    assert cm.outputs["pin_out"] == 0

    cm.inputs["break_clear"] = 1
    cm.update(0.0003, 0.0001, sim)
    assert cm.outputs["break_latched"] is False
    assert cm.outputs["pin_out"] == 1


def test_mcu_systick_periodic_downcounter():
    st = McuSysTick("systick0")
    st.parameters.update({
        "core_clk_hz": 72_000_000.0,
        "reload_ticks": 72_000,  # 1.0 ms
        "tickint_enable": True,
        "clksource": "core",
    })
    st.reset()

    sim = _FakeSimData()
    irq_hits: list[int] = []
    dt = 0.0005  # 0.5 ms
    for i in range(7):  # 0.0 .. 3.0 ms
        st.update(i * dt, dt, sim)
        if st.outputs["tick_irq"]:
            irq_hits.append(i)

    assert irq_hits == [2, 4, 6]
    assert st.outputs["tick_count"] == 3
    assert st.outputs["elapsed_ms"] == pytest.approx(3.0, abs=1e-6)
