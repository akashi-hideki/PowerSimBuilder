"""MCU / Interrupt peripheral helper components for PowerSimBuilder.

Provides composable GUI blocks mirroring microcontroller timer & interrupt peripherals:
  - McuAdc         : Fixed-period A/D converter with quantization and EOC IRQ pulse
  - MtuTimeBase    : Timer counter base (prescaler, up/up_down, clear, overflow/valley IRQ)
  - MtuCompareMatch: Compare match / PWM / one-shot / toggle with wrap-safe crossing
  - MtuInputCapture: Input capture (edge latch, period/frequency measurement, IC IRQ)
  - McuExtIrq      : External IRQ / EXTI pin detector (threshold + hysteresis + blanking)
"""

from __future__ import annotations

from typing import Any

from ..component_base import Component


def _is_high(val: Any, threshold: float = 0.5) -> bool:
    if isinstance(val, bool):
        return val
    try:
        return float(val) >= threshold
    except (TypeError, ValueError):
        return False


class McuAdc(Component):
    """Fixed-period A/D converter with bit quantization and EOC interrupt pulse."""

    def __init__(self, comp_id: str, comp_type: str = "McuAdc") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "sample_period_ms": 1.0,
            "bits": 12,
            "v_min": 0.0,
            "v_max": 5.0,
            "conversion_delay_ms": 0.0,
            "trigger_mode": "periodic",  # periodic | ext_trigger | both
        }
        self.inputs = {"vin": 0.0, "enable": 1, "trig_in": 0}
        self.outputs = {"adc_raw": 0, "adc_volt": 0.0, "eoc_irq": False}
        self._next_sample_t: float = 0.0
        self._pending_eoc_t: float | None = None
        self._latched_raw: int = 0
        self._latched_volt: float = 0.0
        self._initialized: bool = False
        self._prev_trig: bool = False

    def reset(self) -> None:
        self.inputs = {"vin": 0.0, "enable": 1, "trig_in": 0}
        self.outputs = {"adc_raw": 0, "adc_volt": 0.0, "eoc_irq": False}
        self._next_sample_t = 0.0
        self._pending_eoc_t = None
        self._latched_raw = 0
        self._latched_volt = 0.0
        self._initialized = False
        self._prev_trig = False

    def _quantize(self, vin: float) -> tuple[int, float]:
        bits = max(1, min(24, int(self.parameters.get("bits", 12))))
        v_min = float(self.parameters.get("v_min", 0.0))
        v_max = float(self.parameters.get("v_max", 5.0))
        levels = (1 << bits) - 1
        if v_max <= v_min:
            return 0, v_min
        clamped = max(v_min, min(v_max, vin))
        norm = (clamped - v_min) / (v_max - v_min)
        raw = int(round(norm * levels))
        raw = max(0, min(levels, raw))
        q_volt = v_min + (raw / levels) * (v_max - v_min)
        return raw, q_volt

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        self.outputs["eoc_irq"] = False
        if not _is_high(self.inputs.get("enable", 1), 0.5):
            return

        period_s = max(0.0, float(self.parameters.get("sample_period_ms", 1.0)) / 1000.0)
        delay_s = max(0.0, float(self.parameters.get("conversion_delay_ms", 0.0)) / 1000.0)
        trig_mode = (
            str(self.parameters.get("trigger_mode", "periodic") or "periodic").strip().lower()
        )
        vin = float(self.inputs.get("vin", 0.0))

        trig_high = _is_high(self.inputs.get("trig_in", 0), 0.5)
        trig_rising = trig_high and not self._prev_trig
        self._prev_trig = trig_high

        if not self._initialized:
            self._next_sample_t = float(t)
            self._initialized = True

        eps = max(1e-12, dt * 1e-6)
        periodic_due = (trig_mode in ("periodic", "both")) and (
            period_s <= 0.0 or t + eps >= self._next_sample_t
        )
        ext_due = (trig_mode in ("ext_trigger", "both")) and trig_rising

        if periodic_due or ext_due:
            raw, volt = self._quantize(vin)
            self._latched_raw = raw
            self._latched_volt = volt
            if delay_s <= 0.0:
                self.outputs["adc_raw"] = raw
                self.outputs["adc_volt"] = volt
                self.outputs["eoc_irq"] = True
            else:
                self._pending_eoc_t = t + delay_s

            if periodic_due and period_s > 0.0:
                while self._next_sample_t <= t + eps:
                    self._next_sample_t += period_s

        if self._pending_eoc_t is not None and t + eps >= self._pending_eoc_t:
            self.outputs["adc_raw"] = self._latched_raw
            self.outputs["adc_volt"] = self._latched_volt
            self.outputs["eoc_irq"] = True
            self._pending_eoc_t = None


class MtuTimeBase(Component):
    """Composable MTU TCNT counter base with prescaler, clear, and overflow/valley IRQs."""

    def __init__(self, comp_id: str, comp_type: str = "MtuTimeBase") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "pclk_hz": 72_000_000.0,
            "prescaler": 72,
            "count_mode": "up",
            "top_ticks": 1000,
            "auto_clear": True,
            "rcr": 0,  # ARM TIM Repetition Counter (0 = every update, N = every N+1 events)
            "trgo_source": "update",  # update | overflow | valley | reset
        }
        self.inputs = {"enable": 1, "clear": 0}
        self.outputs = {
            "tcnt": 0,
            "tcnt_norm": 0.0,
            "overflow_irq": False,
            "valley_irq": False,
            "uev_irq": False,
            "trgo": False,
            "tick_hz": 1_000_000.0,
        }
        self._tick_pos: float = 0.0
        self._dir: int = 1
        self._prev_clear: bool = False
        self._started: bool = False
        self._rcr_counter: int = 0

    def reset(self) -> None:
        self.inputs = {"enable": 1, "clear": 0}
        pclk = float(self.parameters.get("pclk_hz", 72_000_000.0))
        pre = max(1.0, float(self.parameters.get("prescaler", 72)))
        self.outputs = {
            "tcnt": 0,
            "tcnt_norm": 0.0,
            "overflow_irq": False,
            "valley_irq": False,
            "uev_irq": False,
            "trgo": False,
            "tick_hz": pclk / pre,
        }
        self._tick_pos = 0.0
        self._dir = 1
        self._prev_clear = False
        self._started = False
        self._rcr_counter = 0

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        self.outputs["overflow_irq"] = False
        self.outputs["valley_irq"] = False
        self.outputs["uev_irq"] = False
        self.outputs["trgo"] = False

        pclk = max(1.0, float(self.parameters.get("pclk_hz", 72_000_000.0)))
        prescaler = max(1.0, float(self.parameters.get("prescaler", 72)))
        tick_hz = pclk / prescaler
        self.outputs["tick_hz"] = tick_hz

        top = max(1, int(self.parameters.get("top_ticks", 1000) or 65535))
        mode = str(self.parameters.get("count_mode", "up") or "up").strip().lower()
        auto_clear = bool(self.parameters.get("auto_clear", True))
        rcr = max(0, int(self.parameters.get("rcr", 0)))
        trgo_src = str(self.parameters.get("trgo_source", "update") or "update").strip().lower()

        clr = _is_high(self.inputs.get("clear", 0), 0.5)
        clr_rising = clr and not self._prev_clear
        self._prev_clear = clr

        if clr_rising:
            self._tick_pos = 0.0
            self._dir = 1
            self._rcr_counter = 0
            self.outputs["tcnt"] = 0
            self.outputs["tcnt_norm"] = 0.0
            if trgo_src == "reset":
                self.outputs["trgo"] = True
            return

        if not _is_high(self.inputs.get("enable", 1), 0.5):
            return

        if not self._started:
            self._started = True
            self.outputs["tcnt"] = int(self._tick_pos)
            self.outputs["tcnt_norm"] = self._tick_pos / top
            return

        delta = max(0.0, dt) * tick_hz
        raw_update_events = 0
        if mode == "up_down":
            rem = delta
            while rem > 0.0:
                if self._dir > 0:
                    dist = top - self._tick_pos
                    if rem >= dist:
                        rem -= dist
                        self._tick_pos = float(top)
                        self._dir = -1
                        self.outputs["overflow_irq"] = True
                        raw_update_events += 1
                    else:
                        self._tick_pos += rem
                        rem = 0.0
                else:
                    dist = self._tick_pos
                    if rem >= dist:
                        rem -= dist
                        self._tick_pos = 0.0
                        self._dir = 1
                        self.outputs["valley_irq"] = True
                        raw_update_events += 1
                    else:
                        self._tick_pos -= rem
                        rem = 0.0
        else:
            self._tick_pos += delta
            if self._tick_pos >= top:
                raw_update_events = int(self._tick_pos // top) if auto_clear else 1
                self.outputs["overflow_irq"] = True
                if auto_clear:
                    self._tick_pos = self._tick_pos % top
                else:
                    self._tick_pos = float(top)

        if raw_update_events > 0:
            self._rcr_counter += raw_update_events
            if self._rcr_counter >= (rcr + 1):
                self._rcr_counter %= rcr + 1
                self.outputs["uev_irq"] = True

        if trgo_src == "overflow":
            self.outputs["trgo"] = bool(self.outputs["overflow_irq"])
        elif trgo_src == "valley":
            self.outputs["trgo"] = bool(self.outputs["valley_irq"])
        elif trgo_src == "update":
            self.outputs["trgo"] = bool(self.outputs["uev_irq"])

        tcnt_int = int(self._tick_pos)
        self.outputs["tcnt"] = tcnt_int
        self.outputs["tcnt_norm"] = min(1.0, max(0.0, self._tick_pos / float(top)))


def _interval_crossed(prev_v: float, cur_v: float, top: float, target: float) -> bool:
    """Return True if target was crossed along (prev_v, cur_v] modulo top."""
    if top <= 0 or target < 0:
        return False
    if cur_v >= prev_v:
        return prev_v < target <= cur_v
    # Counter wrapped around top -> 0
    return (target > prev_v and target <= top) or (0.0 <= target <= cur_v)


class MtuCompareMatch(Component):
    """Composable timer compare match / PWM / toggle / one-shot unit."""

    def __init__(self, comp_id: str, comp_type: str = "MtuCompareMatch") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "tgr_ticks": 500,
            "top_ticks": 1000,
            "output_action": "pwm_active_high",
            "initial_level": 0,
            "dead_time_ticks": 0,
            "tick_hz": 1_000_000.0,
            "break_enable": False,
            "break_polarity": "high",
            "break_idle_state": 0,
            "break_comp_idle_state": 0,
        }
        self.inputs = {"tcnt": 0, "tgr_in": None, "enable": 1, "bkin": 0, "break_clear": 0}
        self.outputs = {
            "pin_out": 0,
            "pin_comp_out": 1,
            "pwm_avg": 0.0,
            "match_irq": False,
            "match_count": 0,
            "break_latched": False,
            "break_irq": False,
            "trgo": False,
        }
        self._prev_tcnt: float = 0.0
        self._has_prev: bool = False
        self._pin_state: int = 0
        self._break_latched: bool = False

    def reset(self) -> None:
        init_lvl = 1 if _is_high(self.parameters.get("initial_level", 0), 0.5) else 0
        self.inputs = {"tcnt": 0, "tgr_in": None, "enable": 1, "bkin": 0, "break_clear": 0}
        self.outputs = {
            "pin_out": init_lvl,
            "pin_comp_out": 0 if init_lvl else 1,
            "pwm_avg": float(init_lvl),
            "match_irq": False,
            "match_count": 0,
            "break_latched": False,
            "break_irq": False,
            "trgo": False,
        }
        self._prev_tcnt = 0.0
        self._has_prev = False
        self._pin_state = init_lvl
        self._break_latched = False

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        self.outputs["match_irq"] = False
        self.outputs["break_irq"] = False
        self.outputs["trgo"] = False

        break_en = bool(self.parameters.get("break_enable", False))
        if _is_high(self.inputs.get("break_clear", 0), 0.5):
            self._break_latched = False
        if break_en:
            pol = str(self.parameters.get("break_polarity", "high") or "high").strip().lower()
            bkin_high = _is_high(self.inputs.get("bkin", 0), 0.5)
            fault_active = bkin_high if pol != "low" else not bkin_high
            if fault_active:
                if not self._break_latched:
                    self.outputs["break_irq"] = True
                self._break_latched = True
        self.outputs["break_latched"] = self._break_latched

        if self._break_latched:
            idle_main = 1 if _is_high(self.parameters.get("break_idle_state", 0), 0.5) else 0
            idle_comp = 1 if _is_high(self.parameters.get("break_comp_idle_state", 0), 0.5) else 0
            self._pin_state = idle_main
            self.outputs["pin_out"] = idle_main
            self.outputs["pin_comp_out"] = idle_comp
            self.outputs["pwm_avg"] = float(idle_main)
            return

        if not _is_high(self.inputs.get("enable", 1), 0.5):
            self.outputs["pin_out"] = 0
            self.outputs["pin_comp_out"] = 0
            self.outputs["pwm_avg"] = 0.0
            return

        top = max(1.0, float(self.parameters.get("top_ticks", 1000)))
        dead = max(0.0, float(self.parameters.get("dead_time_ticks", 0)))
        action = (
            str(self.parameters.get("output_action", "pwm_active_high") or "pwm_active_high")
            .strip()
            .lower()
        )

        tgr_override = self.inputs.get("tgr_in", None)
        if tgr_override is not None:
            tgr = max(0.0, min(top, float(tgr_override)))
        else:
            tgr = max(0.0, min(top, float(self.parameters.get("tgr_ticks", 500))))

        cur_tcnt = float(self.inputs.get("tcnt", 0.0))
        if not self._has_prev:
            self._prev_tcnt = cur_tcnt
            self._has_prev = True
            self._pin_state = 1 if _is_high(self.parameters.get("initial_level", 0), 0.5) else 0

        # Detect wrap-safe crossing even when dt advances an exact full period
        tick_hz = max(0.0, float(self.parameters.get("tick_hz", 937_500.0)))
        step_ticks = dt * tick_hz if tick_hz > 0.0 else 0.0
        if step_ticks >= top and dt > 0.0 and self._has_prev:
            matched = tgr > 0.0 or cur_tcnt >= 0.0
        else:
            matched = _interval_crossed(self._prev_tcnt, cur_tcnt, top, tgr)

        wrapped = cur_tcnt < self._prev_tcnt
        self._prev_tcnt = cur_tcnt

        if matched:
            self.outputs["match_irq"] = True
            self.outputs["trgo"] = True
            self.outputs["match_count"] = int(self.outputs.get("match_count", 0)) + 1

        duty = max(0.0, min(1.0, tgr / top))
        if action == "pwm_active_high":
            self._pin_state = 1 if cur_tcnt < tgr else 0
            eff_comp = max(0.0, (tgr - dead) / top)
            self.outputs["pin_comp_out"] = 1 if cur_tcnt >= min(top, tgr + dead) else 0
            self.outputs["pwm_avg"] = duty
            if matched and step_ticks >= top:
                self._pin_state = 1 if duty >= 0.5 else 0
            _ = eff_comp
        elif action == "pwm_active_low":
            self._pin_state = 0 if cur_tcnt < tgr else 1
            self.outputs["pin_comp_out"] = 0 if cur_tcnt >= min(top, tgr + dead) else 1
            self.outputs["pwm_avg"] = 1.0 - duty
        elif action == "toggle":
            if matched:
                self._pin_state = 0 if self._pin_state else 1
            self.outputs["pin_comp_out"] = 0 if self._pin_state else 1
            self.outputs["pwm_avg"] = float(self._pin_state)
        elif action == "high_on_match":
            if matched:
                self._pin_state = 1
            self.outputs["pin_comp_out"] = 0 if self._pin_state else 1
            self.outputs["pwm_avg"] = float(self._pin_state)
        elif action == "low_on_match":
            if matched:
                self._pin_state = 0
            self.outputs["pin_comp_out"] = 0 if self._pin_state else 1
            self.outputs["pwm_avg"] = float(self._pin_state)
        elif action == "one_shot_pulse":
            if wrapped:
                self._pin_state = 0
            self._pin_state = 1 if matched else 0
            self.outputs["pin_comp_out"] = 0 if self._pin_state else 1
            self.outputs["pwm_avg"] = float(self._pin_state)
        else:
            self._pin_state = 1 if cur_tcnt < tgr else 0
            self.outputs["pin_comp_out"] = 0 if self._pin_state else 1
            self.outputs["pwm_avg"] = duty

        self.outputs["pin_out"] = self._pin_state


class MtuInputCapture(Component):
    """Composable timer input capture unit: latches counter on edge & computes period/frequency."""

    def __init__(self, comp_id: str, comp_type: str = "MtuInputCapture") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "edge": "rising",
            "threshold": 0.5,
            "tick_hz": 937_500.0,
            "top_ticks": 65536,
            "noise_filter_steps": 0,
        }
        self.inputs = {"tcnt": 0, "pin_in": 0.0}
        self.outputs = {
            "captured_tcnt": 0,
            "delta_ticks": 0,
            "period_ms": 0.0,
            "freq_hz": 0.0,
            "ic_irq": False,
        }
        self._prev_level: bool | None = None
        self._prev_capture_tcnt: int | None = None
        self._prev_capture_t: float | None = None
        self._stable_count: int = 0
        self._candidate_level: bool | None = None

    def reset(self) -> None:
        self.inputs = {"tcnt": 0, "pin_in": 0.0}
        self.outputs = {
            "captured_tcnt": 0,
            "delta_ticks": 0,
            "period_ms": 0.0,
            "freq_hz": 0.0,
            "ic_irq": False,
        }
        self._prev_level = None
        self._prev_capture_tcnt = None
        self._prev_capture_t = None
        self._stable_count = 0
        self._candidate_level = None

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        self.outputs["ic_irq"] = False
        thr = float(self.parameters.get("threshold", 0.5))
        raw_level = _is_high(self.inputs.get("pin_in", 0.0), thr)
        req_steps = max(0, int(self.parameters.get("noise_filter_steps", 0)))

        if self._prev_level is None:
            self._prev_level = raw_level
            self._candidate_level = raw_level
            return

        stable_level = self._prev_level
        if req_steps <= 0:
            stable_level = raw_level
        else:
            if raw_level != self._prev_level:
                if self._candidate_level == raw_level:
                    self._stable_count += 1
                else:
                    self._candidate_level = raw_level
                    self._stable_count = 1
                if self._stable_count >= req_steps:
                    stable_level = raw_level
                    self._stable_count = 0
            else:
                self._candidate_level = raw_level
                self._stable_count = 0

        rising = (not self._prev_level) and stable_level
        falling = self._prev_level and (not stable_level)
        self._prev_level = stable_level

        edge_mode = str(self.parameters.get("edge", "rising") or "rising").strip().lower()
        triggered = (
            (edge_mode == "rising" and rising)
            or (edge_mode == "falling" and falling)
            or (edge_mode == "both" and (rising or falling))
        )
        if not triggered:
            return

        tcnt_now = int(round(float(self.inputs.get("tcnt", 0))))
        top_ticks = max(1, int(self.parameters.get("top_ticks", 65536)))
        tick_hz = max(1.0, float(self.parameters.get("tick_hz", 937_500.0)))

        self.outputs["captured_tcnt"] = tcnt_now
        self.outputs["ic_irq"] = True

        if self._prev_capture_tcnt is not None:
            delta_tcnt = (tcnt_now - self._prev_capture_tcnt) % top_ticks
            if delta_tcnt == 0 and self._prev_capture_t is not None and t > self._prev_capture_t:
                delta_tcnt = int(round((t - self._prev_capture_t) * tick_hz))
            self.outputs["delta_ticks"] = delta_tcnt
            if self._prev_capture_t is not None and t > self._prev_capture_t:
                period_s = t - self._prev_capture_t
                self.outputs["period_ms"] = period_s * 1000.0
                self.outputs["freq_hz"] = 1.0 / period_s
            elif delta_tcnt > 0:
                period_s = delta_tcnt / tick_hz
                self.outputs["period_ms"] = period_s * 1000.0
                self.outputs["freq_hz"] = 1.0 / period_s

        self._prev_capture_tcnt = tcnt_now
        self._prev_capture_t = t


class McuExtIrq(Component):
    """External IRQ pin / zero-cross detector with hysteresis and blanking."""

    def __init__(self, comp_id: str, comp_type: str = "McuExtIrq") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "edge": "rising",
            "threshold": 0.5,
            "hysteresis": 0.05,
            "blanking_ms": 0.0,
        }
        self.inputs = {"pin": 0.0, "irq_clear": 0}
        self.outputs = {"irq_pulse": False, "irq_flag": False, "level": 0}
        self._level: int | None = None
        self._last_irq_t: float = -1e9
        self._flag: bool = False

    def reset(self) -> None:
        self.inputs = {"pin": 0.0, "irq_clear": 0}
        self.outputs = {"irq_pulse": False, "irq_flag": False, "level": 0}
        self._level = None
        self._last_irq_t = -1e9
        self._flag = False

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        self.outputs["irq_pulse"] = False
        if _is_high(self.inputs.get("irq_clear", 0), 0.5):
            self._flag = False

        val = float(self.inputs.get("pin", 0.0))
        thr = float(self.parameters.get("threshold", 0.5))
        hyst = max(0.0, float(self.parameters.get("hysteresis", 0.05)))
        blank_s = max(0.0, float(self.parameters.get("blanking_ms", 0.0)) / 1000.0)

        if self._level is None:
            self._level = 1 if val >= thr else 0
            self.outputs["level"] = self._level
            self.outputs["irq_flag"] = self._flag
            return

        new_level = self._level
        if self._level == 0 and val >= thr + hyst * 0.5:
            new_level = 1
        elif self._level == 1 and val <= thr - hyst * 0.5:
            new_level = 0

        rising = self._level == 0 and new_level == 1
        falling = self._level == 1 and new_level == 0
        self._level = new_level
        self.outputs["level"] = new_level

        edge_mode = str(self.parameters.get("edge", "rising") or "rising").strip().lower()
        edge_hit = (
            (edge_mode == "rising" and rising)
            or (edge_mode == "falling" and falling)
            or (edge_mode == "both" and (rising or falling))
        )
        if edge_hit and (t - self._last_irq_t + 1e-12 >= blank_s):
            self._last_irq_t = t
            self._flag = True
            self.outputs["irq_pulse"] = True

        self.outputs["irq_flag"] = self._flag


class McuSysTick(Component):
    """ARM Cortex-M 24-bit SysTick periodic down-counter & tick interrupt."""

    def __init__(self, comp_id: str, comp_type: str = "McuSysTick") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "core_clk_hz": 72_000_000.0,
            "reload_ticks": 72_000,  # 72,000 ticks @ 72 MHz = 1 ms
            "tickint_enable": True,
            "clksource": "core",  # core | core_div8
        }
        self.inputs = {"enable": 1, "clear": 0}
        self.outputs = {
            "val": 72_000,
            "tick_irq": False,
            "elapsed_ms": 0.0,
            "tick_count": 0,
        }
        self._rem_ticks: float = 72_000.0
        self._prev_clear: bool = False
        self._started: bool = False
        self._ticks_total: int = 0

    def reset(self) -> None:
        reload_v = max(1, min(0xFFFFFF, int(self.parameters.get("reload_ticks", 72_000) or 72_000)))
        self.inputs = {"enable": 1, "clear": 0}
        self.outputs = {
            "val": reload_v,
            "tick_irq": False,
            "elapsed_ms": 0.0,
            "tick_count": 0,
        }
        self._rem_ticks = float(reload_v)
        self._prev_clear = False
        self._started = False
        self._ticks_total = 0

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        self.outputs["tick_irq"] = False

        core_hz = max(1.0, float(self.parameters.get("core_clk_hz", 72_000_000.0)))
        src = str(self.parameters.get("clksource", "core") or "core").strip().lower()
        eff_hz = core_hz / 8.0 if src == "core_div8" else core_hz
        reload_v = max(1, min(0xFFFFFF, int(self.parameters.get("reload_ticks", 72_000) or 72_000)))
        tickint = bool(self.parameters.get("tickint_enable", True))

        clr = _is_high(self.inputs.get("clear", 0), 0.5)
        clr_rising = clr and not self._prev_clear
        self._prev_clear = clr
        if clr_rising:
            self._rem_ticks = float(reload_v)
            self._ticks_total = 0
            self.outputs["val"] = reload_v
            self.outputs["elapsed_ms"] = 0.0
            self.outputs["tick_count"] = 0
            return

        if not _is_high(self.inputs.get("enable", 1), 0.5):
            return

        if not self._started:
            self._started = True
            self._rem_ticks = float(reload_v)
            self.outputs["val"] = reload_v
            return

        delta_ticks = max(0.0, dt) * eff_hz
        eps = 1e-9
        self._rem_ticks -= delta_ticks
        wrapped = 0
        if self._rem_ticks <= eps:
            # Passed 0 -> reload_v one or more times
            overshoot = -self._rem_ticks
            wrapped = 1 + int(overshoot // reload_v)
            self._rem_ticks = float(reload_v) - (overshoot % reload_v)
            if self._rem_ticks <= eps:
                self._rem_ticks = float(reload_v)

        if wrapped > 0:
            self._ticks_total += wrapped
            period_ms = (float(reload_v) / eff_hz) * 1000.0
            self.outputs["tick_count"] = self._ticks_total
            self.outputs["elapsed_ms"] = self._ticks_total * period_ms
            if tickint:
                self.outputs["tick_irq"] = True

        self.outputs["val"] = int(max(0, round(self._rem_ticks)))
