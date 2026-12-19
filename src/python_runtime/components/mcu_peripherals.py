"""MCU / Interrupt peripheral helper components for PowerSimBuilder.

Provides composable GUI blocks mirroring microcontroller timer & interrupt peripherals
for embedded firmware evaluation:
  - McuAdc         : A/D converter with quantization, delay, busy/EOC/overrun/saturation flags
  - MtuTimeBase    : Timer counter base (prescaler, up/up_down, clear, RCR, UEV/TRGO)
  - MtuCompareMatch: Compare/PWM with preload (OCxPE), symmetric dead-time & BKIN
  - MtuInputCapture: Input capture (multi-overflow wrap, overcapture & stall timeout)
  - McuExtIrq      : External IRQ / EXTI (hysteresis, blanking, debounce & irq_enable latch)
  - McuSysTick     : ARM Cortex-M 24-bit SysTick periodic down-counter & tick interrupt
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
    """A/D converter with quantization, delay, busy, EOC flag, overrun & saturation checks."""

    def __init__(self, comp_id: str, comp_type: str = "McuAdc") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "sample_period_ms": 1.0,
            "bits": 12,
            "v_min": 0.0,
            "v_max": 5.0,
            "conversion_delay_ms": 0.0,
            "trigger_mode": "periodic",  # periodic | ext_trigger | both
            "ignore_trig_while_busy": True,
            "adc_offset_lsb": 0,
        }
        self.inputs = {"vin": 0.0, "enable": 1, "trig_in": 0, "eoc_clear": 0}
        self.outputs = {
            "adc_raw": 0,
            "adc_volt": 0.0,
            "eoc_irq": False,
            "eoc_flag": False,
            "overrun_flag": False,
            "busy": False,
            "saturated": False,
        }
        self._next_sample_t: float = 0.0
        self._pending_eoc_t: float | None = None
        self._latched_raw: int = 0
        self._latched_volt: float = 0.0
        self._latched_sat: bool = False
        self._initialized: bool = False
        self._prev_trig: bool = False
        self._eoc_flag: bool = False
        self._overrun_flag: bool = False

    def reset(self) -> None:
        self.inputs = {"vin": 0.0, "enable": 1, "trig_in": 0, "eoc_clear": 0}
        self.outputs = {
            "adc_raw": 0,
            "adc_volt": 0.0,
            "eoc_irq": False,
            "eoc_flag": False,
            "overrun_flag": False,
            "busy": False,
            "saturated": False,
        }
        self._next_sample_t = 0.0
        self._pending_eoc_t = None
        self._latched_raw = 0
        self._latched_volt = 0.0
        self._latched_sat = False
        self._initialized = False
        self._prev_trig = False
        self._eoc_flag = False
        self._overrun_flag = False

    def _quantize(self, vin: float) -> tuple[int, float, bool]:
        bits = max(1, min(24, int(self.parameters.get("bits", 12))))
        v_min = float(self.parameters.get("v_min", 0.0))
        v_max = float(self.parameters.get("v_max", 5.0))
        offset_lsb = int(self.parameters.get("adc_offset_lsb", 0) or 0)
        levels = (1 << bits) - 1
        if v_max <= v_min:
            return 0, v_min, False
        saturated = (vin < v_min) or (vin > v_max)
        clamped = max(v_min, min(v_max, vin))
        norm = (clamped - v_min) / (v_max - v_min)
        raw = int(round(norm * levels)) + offset_lsb
        raw = max(0, min(levels, raw))
        q_volt = v_min + (raw / levels) * (v_max - v_min)
        return raw, q_volt, saturated

    def _commit_conversion(self, raw: int, volt: float, saturated: bool) -> None:
        if self._eoc_flag:
            self._overrun_flag = True
        self._eoc_flag = True
        self.outputs["adc_raw"] = raw
        self.outputs["adc_volt"] = volt
        self.outputs["saturated"] = saturated
        self.outputs["eoc_irq"] = True

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        self.outputs["eoc_irq"] = False
        if _is_high(self.inputs.get("eoc_clear", 0), 0.5):
            self._eoc_flag = False
            self._overrun_flag = False

        if not _is_high(self.inputs.get("enable", 1), 0.5):
            self.outputs["eoc_flag"] = self._eoc_flag
            self.outputs["overrun_flag"] = self._overrun_flag
            self.outputs["busy"] = False
            return

        period_s = max(0.0, float(self.parameters.get("sample_period_ms", 1.0)) / 1000.0)
        delay_s = max(0.0, float(self.parameters.get("conversion_delay_ms", 0.0)) / 1000.0)
        trig_mode = (
            str(self.parameters.get("trigger_mode", "periodic") or "periodic").strip().lower()
        )
        ignore_busy = bool(self.parameters.get("ignore_trig_while_busy", True))
        vin = float(self.inputs.get("vin", 0.0))

        trig_high = _is_high(self.inputs.get("trig_in", 0), 0.5)
        trig_rising = trig_high and not self._prev_trig
        self._prev_trig = trig_high

        if not self._initialized:
            self._next_sample_t = float(t)
            self._initialized = True

        eps = max(1e-12, dt * 1e-6)
        if self._pending_eoc_t is not None and t + eps >= self._pending_eoc_t:
            self._commit_conversion(self._latched_raw, self._latched_volt, self._latched_sat)
            self._pending_eoc_t = None

        periodic_due = (trig_mode in ("periodic", "both")) and (
            period_s <= 0.0 or t + eps >= self._next_sample_t
        )
        ext_due = (trig_mode in ("ext_trigger", "both")) and trig_rising

        if periodic_due or ext_due:
            if periodic_due and period_s > 0.0:
                while self._next_sample_t <= t + eps:
                    self._next_sample_t += period_s

            is_converting = self._pending_eoc_t is not None
            if is_converting and ignore_busy:
                if ext_due:
                    self._overrun_flag = True
            else:
                if is_converting:
                    self._overrun_flag = True
                raw, volt, sat = self._quantize(vin)
                self._latched_raw = raw
                self._latched_volt = volt
                self._latched_sat = sat
                if delay_s <= 0.0:
                    self._commit_conversion(raw, volt, sat)
                else:
                    self._pending_eoc_t = t + delay_s

        self.outputs["busy"] = self._pending_eoc_t is not None
        self.outputs["eoc_flag"] = self._eoc_flag
        self.outputs["overrun_flag"] = self._overrun_flag


class MtuTimeBase(Component):
    """Composable MTU TCNT counter base with prescaler, clear, RCR, overflow/valley/UEV/TRGO."""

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
    return (target > prev_v and target <= top) or (0.0 <= target <= cur_v)


class MtuCompareMatch(Component):
    """Composable timer compare/PWM unit with preload (OCxPE), symmetric dead-time & BKIN."""

    def __init__(self, comp_id: str, comp_type: str = "MtuCompareMatch") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "tgr_ticks": 500,
            "top_ticks": 1000,
            "output_action": "pwm_active_high",
            "initial_level": 0,
            "dead_time_ticks": 0,
            "tick_hz": 1_000_000.0,
            "preload_enable": False,  # OCxPE shadow register (latch new tgr on Update Event)
            "break_enable": False,
            "break_polarity": "high",
            "break_idle_state": 0,
            "break_comp_idle_state": 0,
        }
        self.inputs = {
            "tcnt": 0,
            "tgr_in": None,
            "enable": 1,
            "bkin": 0,
            "break_clear": 0,
            "update_in": None,
            "match_clear": 0,
        }
        self.outputs = {
            "pin_out": 0,
            "pin_comp_out": 1,
            "pwm_avg": 0.0,
            "match_irq": False,
            "match_flag": False,
            "match_count": 0,
            "active_tgr": 500,
            "shadow_tgr": 500,
            "break_latched": False,
            "break_irq": False,
            "trgo": False,
        }
        self._prev_tcnt: float = 0.0
        self._has_prev: bool = False
        self._pin_state: int = 0
        self._break_latched: bool = False
        self._active_tgr: float | None = None
        self._prev_update_in: bool = False
        self._match_flag: bool = False

    def reset(self) -> None:
        init_lvl = 1 if _is_high(self.parameters.get("initial_level", 0), 0.5) else 0
        top = max(1.0, float(self.parameters.get("top_ticks", 1000)))
        init_tgr = max(0.0, min(top, float(self.parameters.get("tgr_ticks", 500))))
        self.inputs = {
            "tcnt": 0,
            "tgr_in": None,
            "enable": 1,
            "bkin": 0,
            "break_clear": 0,
            "update_in": None,
            "match_clear": 0,
        }
        self.outputs = {
            "pin_out": init_lvl,
            "pin_comp_out": 0 if init_lvl else 1,
            "pwm_avg": float(init_lvl),
            "match_irq": False,
            "match_flag": False,
            "match_count": 0,
            "active_tgr": init_tgr,
            "shadow_tgr": init_tgr,
            "break_latched": False,
            "break_irq": False,
            "trgo": False,
        }
        self._prev_tcnt = 0.0
        self._has_prev = False
        self._pin_state = init_lvl
        self._break_latched = False
        self._active_tgr = None
        self._prev_update_in = False
        self._match_flag = False

    def _compute_pwm_pair(
        self, cur_tcnt: float, top: float, tgr: float, dead: float, active_high: bool
    ) -> tuple[int, int, float]:
        duty = max(0.0, min(1.0, tgr / top))
        if tgr <= 0.0:
            main_hi, comp_hi = 0, 1
        elif tgr >= top:
            main_hi, comp_hi = 1, 0
        elif dead <= 0.0:
            main_hi = 1 if cur_tcnt < tgr else 0
            comp_hi = 0 if main_hi else 1
        else:
            # Symmetric dead-band at both rising (0..dead) and falling (tgr..tgr+dead) edges
            main_hi = 1 if (dead <= cur_tcnt < tgr) else 0
            comp_hi = 1 if cur_tcnt >= min(top, tgr + dead) else 0

        if active_high:
            return main_hi, comp_hi, duty
        return comp_hi, main_hi, 1.0 - duty

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        self.outputs["match_irq"] = False
        self.outputs["break_irq"] = False
        self.outputs["trgo"] = False
        if _is_high(self.inputs.get("match_clear", 0), 0.5):
            self._match_flag = False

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
            self.outputs["match_flag"] = self._match_flag
            return

        if not _is_high(self.inputs.get("enable", 1), 0.5):
            self.outputs["pin_out"] = 0
            self.outputs["pin_comp_out"] = 0
            self.outputs["pwm_avg"] = 0.0
            self.outputs["match_flag"] = self._match_flag
            return

        top = max(1.0, float(self.parameters.get("top_ticks", 1000)))
        dead = max(0.0, float(self.parameters.get("dead_time_ticks", 0)))
        preload = bool(self.parameters.get("preload_enable", False))
        action = (
            str(self.parameters.get("output_action", "pwm_active_high") or "pwm_active_high")
            .strip()
            .lower()
        )

        tgr_override = self.inputs.get("tgr_in", None)
        raw_tgr = (
            float(tgr_override)
            if tgr_override is not None
            else float(self.parameters.get("tgr_ticks", 500))
        )
        shadow_tgr = max(0.0, min(top, raw_tgr))
        self.outputs["shadow_tgr"] = shadow_tgr

        cur_tcnt = float(self.inputs.get("tcnt", 0.0))
        if not self._has_prev:
            self._prev_tcnt = cur_tcnt
            self._has_prev = True
            self._pin_state = 1 if _is_high(self.parameters.get("initial_level", 0), 0.5) else 0
            self._active_tgr = shadow_tgr

        upd_raw = self.inputs.get("update_in", None)
        upd_rising = False
        if upd_raw is not None:
            upd_high = _is_high(upd_raw, 0.5)
            upd_rising = upd_high and not self._prev_update_in
            self._prev_update_in = upd_high

        wrapped = cur_tcnt < self._prev_tcnt
        uev_hit = upd_rising if upd_raw is not None else wrapped
        if not preload or self._active_tgr is None:
            tgr = shadow_tgr
            self._active_tgr = tgr
        else:
            if uev_hit:
                self._active_tgr = shadow_tgr
            tgr = self._active_tgr
        self.outputs["active_tgr"] = tgr

        tick_hz = max(0.0, float(self.parameters.get("tick_hz", 937_500.0)))
        step_ticks = dt * tick_hz if tick_hz > 0.0 else 0.0
        if step_ticks >= top and dt > 0.0 and self._has_prev:
            matched = tgr > 0.0 or cur_tcnt >= 0.0
        elif tgr <= 0.0 or tgr >= top:
            # 0% or 100% boundary duty in continuous PWM avoids spurious mid-cycle compare pulses
            matched = False if action.startswith("pwm_") else wrapped
        else:
            matched = _interval_crossed(self._prev_tcnt, cur_tcnt, top, tgr)

        self._prev_tcnt = cur_tcnt

        if matched:
            self.outputs["match_irq"] = True
            self._match_flag = True
            self.outputs["trgo"] = True
            self.outputs["match_count"] = int(self.outputs.get("match_count", 0)) + 1

        if action == "pwm_active_high":
            p_main, p_comp, p_avg = self._compute_pwm_pair(cur_tcnt, top, tgr, dead, True)
            self._pin_state = p_main
            if matched and step_ticks >= top:
                self._pin_state = 1 if p_avg >= 0.5 else 0
            self.outputs["pin_comp_out"] = p_comp
            self.outputs["pwm_avg"] = p_avg
        elif action == "pwm_active_low":
            p_main, p_comp, p_avg = self._compute_pwm_pair(cur_tcnt, top, tgr, dead, False)
            self._pin_state = p_main
            self.outputs["pin_comp_out"] = p_comp
            self.outputs["pwm_avg"] = p_avg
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
            p_main, p_comp, p_avg = self._compute_pwm_pair(cur_tcnt, top, tgr, dead, True)
            self._pin_state = p_main
            self.outputs["pin_comp_out"] = p_comp
            self.outputs["pwm_avg"] = p_avg

        self.outputs["pin_out"] = self._pin_state
        self.outputs["match_flag"] = self._match_flag


class MtuInputCapture(Component):
    """Input capture with noise filter, multi-overflow wrap, overcapture & stall timeout."""

    def __init__(self, comp_id: str, comp_type: str = "MtuInputCapture") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "edge": "rising",
            "threshold": 0.5,
            "tick_hz": 937_500.0,
            "top_ticks": 65536,
            "noise_filter_steps": 0,
            "timeout_ms": 0.0,
        }
        self.inputs = {"tcnt": 0, "pin_in": 0.0, "enable": 1, "overflow_in": 0, "ic_clear": 0}
        self.outputs = {
            "captured_tcnt": 0,
            "delta_ticks": 0,
            "period_ms": 0.0,
            "freq_hz": 0.0,
            "ic_irq": False,
            "ic_flag": False,
            "overcapture_flag": False,
            "overflow_count": 0,
            "timeout_flag": False,
        }
        self._prev_level: bool | None = None
        self._prev_capture_tcnt: int | None = None
        self._prev_capture_t: float | None = None
        self._stable_count: int = 0
        self._candidate_level: bool | None = None
        self._prev_ovf_in: bool = False
        self._ovf_since_capture: int = 0
        self._ic_flag: bool = False
        self._overcapture_flag: bool = False

    def reset(self) -> None:
        self.inputs = {"tcnt": 0, "pin_in": 0.0, "enable": 1, "overflow_in": 0, "ic_clear": 0}
        self.outputs = {
            "captured_tcnt": 0,
            "delta_ticks": 0,
            "period_ms": 0.0,
            "freq_hz": 0.0,
            "ic_irq": False,
            "ic_flag": False,
            "overcapture_flag": False,
            "overflow_count": 0,
            "timeout_flag": False,
        }
        self._prev_level = None
        self._prev_capture_tcnt = None
        self._prev_capture_t = None
        self._stable_count = 0
        self._candidate_level = None
        self._prev_ovf_in = False
        self._ovf_since_capture = 0
        self._ic_flag = False
        self._overcapture_flag = False

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        self.outputs["ic_irq"] = False
        if _is_high(self.inputs.get("ic_clear", 0), 0.5):
            self._ic_flag = False
            self._overcapture_flag = False

        ovf_high = _is_high(self.inputs.get("overflow_in", 0), 0.5)
        if ovf_high and not self._prev_ovf_in:
            self._ovf_since_capture += 1
        self._prev_ovf_in = ovf_high

        if not _is_high(self.inputs.get("enable", 1), 0.5):
            self.outputs["ic_flag"] = self._ic_flag
            self.outputs["overcapture_flag"] = self._overcapture_flag
            self.outputs["overflow_count"] = self._ovf_since_capture
            return

        thr = float(self.parameters.get("threshold", 0.5))
        raw_level = _is_high(self.inputs.get("pin_in", 0.0), thr)
        req_steps = max(0, int(self.parameters.get("noise_filter_steps", 0)))
        timeout_s = max(0.0, float(self.parameters.get("timeout_ms", 0.0)) / 1000.0)

        if self._prev_level is None:
            self._prev_level = raw_level
            self._candidate_level = raw_level
            self.outputs["ic_flag"] = self._ic_flag
            self.outputs["overcapture_flag"] = self._overcapture_flag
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
            if (
                timeout_s > 0.0
                and self._prev_capture_t is not None
                and (t - self._prev_capture_t + 1e-12 >= timeout_s)
            ):
                self.outputs["timeout_flag"] = True
                self.outputs["freq_hz"] = 0.0
            self.outputs["ic_flag"] = self._ic_flag
            self.outputs["overcapture_flag"] = self._overcapture_flag
            self.outputs["overflow_count"] = self._ovf_since_capture
            return

        tcnt_now = int(round(float(self.inputs.get("tcnt", 0))))
        top_ticks = max(1, int(self.parameters.get("top_ticks", 65536)))
        tick_hz = max(1.0, float(self.parameters.get("tick_hz", 937_500.0)))

        if self._ic_flag:
            self._overcapture_flag = True
        self._ic_flag = True
        self.outputs["timeout_flag"] = False
        self.outputs["captured_tcnt"] = tcnt_now
        self.outputs["ic_irq"] = True

        if self._prev_capture_tcnt is not None:
            raw_mod = (tcnt_now - self._prev_capture_tcnt) % top_ticks
            if self._ovf_since_capture > 0:
                extra_wraps = (
                    self._ovf_since_capture
                    if tcnt_now >= self._prev_capture_tcnt
                    else max(0, self._ovf_since_capture - 1)
                )
                delta_tcnt = extra_wraps * top_ticks + raw_mod
            else:
                delta_tcnt = raw_mod
                if self._prev_capture_t is not None and t > self._prev_capture_t:
                    approx_ticks = (t - self._prev_capture_t) * tick_hz
                    if approx_ticks - raw_mod > 0.5 * top_ticks:
                        wraps = int(round((approx_ticks - raw_mod) / top_ticks))
                        delta_tcnt = raw_mod + wraps * top_ticks
                    elif raw_mod == 0:
                        delta_tcnt = int(round(approx_ticks))

            self.outputs["delta_ticks"] = delta_tcnt
            if self._prev_capture_t is not None and t > self._prev_capture_t:
                period_s = t - self._prev_capture_t
                self.outputs["period_ms"] = period_s * 1000.0
                self.outputs["freq_hz"] = 1.0 / period_s
            elif delta_tcnt > 0:
                period_s = delta_tcnt / tick_hz
                self.outputs["period_ms"] = period_s * 1000.0
                self.outputs["freq_hz"] = 1.0 / period_s

        self.outputs["overflow_count"] = self._ovf_since_capture
        self.outputs["ic_flag"] = self._ic_flag
        self.outputs["overcapture_flag"] = self._overcapture_flag
        self._prev_capture_tcnt = tcnt_now
        self._prev_capture_t = t
        self._ovf_since_capture = 0


class McuExtIrq(Component):
    """External IRQ pin with hysteresis, blanking, debounce & irq_enable pending latch."""

    def __init__(self, comp_id: str, comp_type: str = "McuExtIrq") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "edge": "rising",
            "threshold": 0.5,
            "hysteresis": 0.05,
            "blanking_ms": 0.0,
            "debounce_ms": 0.0,
            "mask_blocks_flag": False,
        }
        self.inputs = {"pin": 0.0, "irq_clear": 0, "irq_enable": 1}
        self.outputs = {
            "irq_pulse": False,
            "irq_flag": False,
            "pending_flag": False,
            "level": 0,
            "irq_count": 0,
        }
        self._level: int | None = None
        self._cand_level: int | None = None
        self._cand_since_t: float = 0.0
        self._last_irq_t: float = -1e9
        self._flag: bool = False
        self._prev_irq_en: bool = True
        self._irq_count: int = 0

    def reset(self) -> None:
        self.inputs = {"pin": 0.0, "irq_clear": 0, "irq_enable": 1}
        self.outputs = {
            "irq_pulse": False,
            "irq_flag": False,
            "pending_flag": False,
            "level": 0,
            "irq_count": 0,
        }
        self._level = None
        self._cand_level = None
        self._cand_since_t = 0.0
        self._last_irq_t = -1e9
        self._flag = False
        self._prev_irq_en = True
        self._irq_count = 0

    def _raw_hysteresis_level(self, val: float, cur_lvl: int, thr: float, hyst: float) -> int:
        if cur_lvl == 0 and val >= thr + hyst * 0.5:
            return 1
        if cur_lvl == 1 and val <= thr - hyst * 0.5:
            return 0
        return cur_lvl

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        self.outputs["irq_pulse"] = False
        if _is_high(self.inputs.get("irq_clear", 0), 0.5):
            self._flag = False

        irq_en = _is_high(self.inputs.get("irq_enable", 1), 0.5)
        unmasked_now = irq_en and not self._prev_irq_en
        self._prev_irq_en = irq_en

        val = float(self.inputs.get("pin", 0.0))
        thr = float(self.parameters.get("threshold", 0.5))
        hyst = max(0.0, float(self.parameters.get("hysteresis", 0.05)))
        blank_s = max(0.0, float(self.parameters.get("blanking_ms", 0.0)) / 1000.0)
        debounce_s = max(0.0, float(self.parameters.get("debounce_ms", 0.0)) / 1000.0)
        mask_blocks = bool(self.parameters.get("mask_blocks_flag", False))

        if self._level is None:
            self._level = 1 if val >= thr else 0
            self._cand_level = self._level
            self._cand_since_t = t
            self.outputs["level"] = self._level
            self.outputs["irq_flag"] = self._flag
            self.outputs["pending_flag"] = self._flag
            return

        cand = self._raw_hysteresis_level(val, self._level, thr, hyst)
        new_level = self._level
        if debounce_s <= 0.0:
            new_level = cand
        else:
            if cand != self._level:
                if self._cand_level != cand:
                    self._cand_level = cand
                    self._cand_since_t = t
                if t - self._cand_since_t + 1e-12 >= debounce_s:
                    new_level = cand
                    self._cand_level = cand
            else:
                self._cand_level = self._level
                self._cand_since_t = t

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

        fired_this_step = False
        if edge_hit and (t - self._last_irq_t + 1e-12 >= blank_s):
            self._last_irq_t = t
            if irq_en or not mask_blocks:
                self._flag = True
            if irq_en:
                fired_this_step = True

        # Re-enabling masked IRQ fires pending latched flag (STM32 EXTI PR / NVIC ISPR)
        if not fired_this_step and unmasked_now and self._flag:
            fired_this_step = True

        if fired_this_step:
            self.outputs["irq_pulse"] = True
            self._irq_count += 1

        self.outputs["irq_flag"] = self._flag
        self.outputs["pending_flag"] = self._flag
        self.outputs["irq_count"] = self._irq_count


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
