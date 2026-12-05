"""SimulationData and stimulus injection.

Compliant with SPEC_POWERSIM.md §2.1 + stimulus/logs mechanism for desktop verification.
"""

from __future__ import annotations

from collections.abc import Callable, Iterable
from typing import Any

StimulusSeries = Iterable[tuple[float, Any]]
StimulusSource = Callable[[float], Any] | StimulusSeries


class SimulationData:
    """Hold simulation-wide parameters and stimulus inputs."""

    def __init__(self, time_step: float = 0.001) -> None:
        self.time_step: float = time_step
        self.t: float = 0.0
        self.logs: list[dict[str, Any]] = []
        # path -> ("callable", fn) | ("series", [(t, v), ...])
        self.stimulus: dict[str, tuple[str, Any]] = {}

    # ---- stimulus ----

    def set_stimulus(self, path: str, source: StimulusSource) -> None:
        """Register an input stimulus.

        Args:
            path: in the form "comp_id.inputs.port_name".
            source: callable f(t)->value, or a list of (t, value).
        """
        if callable(source):
            self.stimulus[path] = ("callable", source)
        else:
            series = sorted(source, key=lambda tv: tv[0])
            self.stimulus[path] = ("series", series)

    def get_stimulus_value(self, path: str, t: float) -> Any:
        """Return the stimulus value at time t. None if not registered."""
        if path not in self.stimulus:
            return None
        kind, data = self.stimulus[path]
        if kind == "callable":
            return data(t)
        # series: return the last value <= t (step interpolation)
        value = None
        for tt, vv in data:
            if tt <= t:
                value = vv
            else:
                break
        return value

    def apply_stimulus(self, components: dict[str, Any], t: float) -> None:
        """Apply registered stimuli to the component inputs."""
        for path in self.stimulus:
            parts = path.split(".")
            if len(parts) != 3:
                continue
            cid, section, port = parts
            if section != "inputs":
                continue
            comp = components.get(cid)
            if comp is None:
                continue
            comp.inputs[port] = self.get_stimulus_value(path, t)

    # ---- logging ----

    def log(self, t: float, components: dict[str, Any]) -> None:
        """Record the component state at the current time as a snapshot."""
        self.logs.append(
            {
                "time": t,
                "components": {
                    cid: {
                        "inputs": comp.inputs.copy(),
                        "outputs": comp.outputs.copy(),
                        "parameters": comp.parameters.copy(),
                    }
                    for cid, comp in components.items()
                },
            }
        )

    def clear_logs(self) -> None:
        self.logs.clear()
