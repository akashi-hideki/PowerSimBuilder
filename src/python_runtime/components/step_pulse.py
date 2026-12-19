"""Step / Pulse signal source for switches, door sensors, faults, and IRQ triggers."""

from __future__ import annotations

from typing import Any

from ..component_base import Component


class StepPulseSource(Component):
    """Step or rectangular pulse signal source.

    Parameters:
        step_time_s: time [s] at which the output switches from initial_value to high_value.
        duration_s: pulse duration [s]; <= 0 means a permanent step (stays at high_value).
        initial_value: baseline output value (default 0.0).
        high_value: active output value (default 1.0).
        repeat_period_s: optional repeat period [s]; <= 0 means one-shot.

    Inputs: (none)

    Outputs:
        value: instantaneous signal value (initial_value or high_value).
        active: 1.0 while active, 0.0 otherwise.
    """

    def __init__(self, comp_id: str, comp_type: str = "StepPulseSource") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {
            "step_time_s": 1.0,
            "duration_s": 0.0,
            "initial_value": 0.0,
            "high_value": 1.0,
            "repeat_period_s": 0.0,
        }
        self.inputs: dict[str, float] = {}
        self.outputs = {"value": 0.0, "active": 0.0}

    def reset(self) -> None:
        v0 = float(self.parameters.get("initial_value", 0.0))
        self.outputs = {"value": v0, "active": 0.0}

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        t0 = float(self.parameters.get("step_time_s", 1.0))
        dur = float(self.parameters.get("duration_s", 0.0))
        v0 = float(self.parameters.get("initial_value", 0.0))
        v1 = float(self.parameters.get("high_value", 1.0))
        period = float(self.parameters.get("repeat_period_s", 0.0))

        is_active = False
        if t >= t0:
            elapsed = t - t0
            if period > 0.0:
                phase = elapsed % period
                width = dur if dur > 0.0 else (period * 0.5)
                is_active = phase < width
            elif dur <= 0.0:
                is_active = True
            else:
                is_active = elapsed < dur

        self.outputs["value"] = v1 if is_active else v0
        self.outputs["active"] = 1.0 if is_active else 0.0
