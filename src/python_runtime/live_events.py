"""Scheduled & Live Interactive Event Dispatcher for PowerSimBuilder simulations.

Supports:
  1. Time-based event schedules (e.g. t=50.0s -> DriverInput:DOOR_OPEN or component input override)
  2. Live interactive events pushed from LivePlotMonitorForm via PSB_EVENT_QUEUE_FILE (JSONL)
"""

from __future__ import annotations

import json
import os
from typing import Any


class LiveEventDispatcher:
    """Dispatches scheduled and live interactive events/inputs into simulation components."""

    def __init__(
        self,
        schedule: list[dict[str, Any]] | None = None,
        queue_file: str | None = None,
    ) -> None:
        sched_items = list(schedule or [])
        sched_file = os.environ.get("PSB_EVENT_SCHEDULE_FILE", "")
        if sched_file and os.path.isfile(sched_file):
            try:
                with open(sched_file, encoding="utf-8") as sf:
                    loaded = json.load(sf)
                if isinstance(loaded, list):
                    sched_items = loaded
            except (OSError, json.JSONDecodeError):
                pass
        self._schedule: list[dict[str, Any]] = sorted(
            [dict(e) for e in sched_items if e.get("enabled", True)],
            key=lambda x: float(x.get("time", 0.0)),
        )
        self._fired_indices: set[int] = set()
        self._queue_file: str = (
            queue_file if queue_file is not None else os.environ.get("PSB_EVENT_QUEUE_FILE", "")
        )
        self._file_offset: int = 0
        self._recent_events: list[dict[str, Any]] = []
        self._latched_inputs: dict[tuple[str, str], float] = {}

    def _poll_queue_file(self) -> list[dict[str, Any]]:
        if not self._queue_file or not os.path.isfile(self._queue_file):
            return []
        cmds: list[dict[str, Any]] = []
        try:
            with open(self._queue_file, "rb") as f:
                f.seek(self._file_offset)
                raw = f.read()
            if not raw:
                return []
            last_nl = raw.rfind(b"\n")
            if last_nl < 0:
                return []
            complete = raw[: last_nl + 1]
            self._file_offset += len(complete)
            chunk = complete.decode("utf-8-sig", errors="replace")
            for line in chunk.splitlines():
                line = line.strip().lstrip("\ufeff")
                if not line:
                    continue
                try:
                    obj = json.loads(line)
                    if isinstance(obj, dict):
                        cmds.append(obj)
                except json.JSONDecodeError:
                    continue
        except OSError:
            pass
        return cmds

    def _inject_controller_event(
        self,
        components: dict[str, Any],
        target: str,
        layer: str,
        event: str,
        t: float,
        source_tag: str,
    ) -> bool:
        injected = False
        for cid, comp in components.items():
            if target and cid.lower() != target.lower():
                continue
            ctrl = comp
            if not hasattr(ctrl, "_runtime") and hasattr(comp, "_comp"):
                ctrl = comp._comp
            if hasattr(ctrl, "_ensure_runtime"):
                try:
                    ctrl._ensure_runtime()
                except Exception:
                    pass
            label = f"[{source_tag}] {layer}:{event}" if layer else f"[{source_tag}] {event}"
            if hasattr(ctrl, "fire_event"):
                try:
                    if ctrl.fire_event(layer, event):
                        injected = True
                        if hasattr(ctrl, "_push_event"):
                            ctrl._push_event(float(t), "irq", label)
                except Exception:
                    pass
            else:
                rt = getattr(ctrl, "_runtime", None)
                if rt is not None and hasattr(rt, "dispatch_event"):
                    try:
                        rt.dispatch_event(layer, event)
                        injected = True
                    except Exception:
                        pass
        if injected or not target:
            self._recent_events.append(
                {
                    "t": float(t),
                    "kind": "irq",
                    "label": f"[{source_tag}] {layer}:{event}"
                    if layer
                    else f"[{source_tag}] {event}",
                }
            )
        return injected

    def _apply_command(
        self, cmd: dict[str, Any], components: dict[str, Any], t: float, source_tag: str
    ) -> None:
        kind = str(cmd.get("kind", "event")).lower()
        target = str(cmd.get("target", "") or "").strip()
        if kind == "input":
            port = str(cmd.get("port", "") or "").strip()
            val = float(cmd.get("value", 0.0))
            if target and port:
                self._latched_inputs[(target, port)] = val
                lbl = f"[{source_tag}] {target}.{port}={val:g}"
                self._recent_events.append({"t": float(t), "kind": "irq", "label": lbl})
                for comp in components.values():
                    ctrl = (
                        comp._comp
                        if (not hasattr(comp, "_push_event") and hasattr(comp, "_comp"))
                        else comp
                    )
                    if hasattr(ctrl, "_push_event"):
                        ctrl._push_event(float(t), "irq", lbl)
                        break
        elif kind == "global":
            var_name = str(cmd.get("port", "") or cmd.get("event", "") or "").strip()
            val = float(cmd.get("value", 0.0))
            if var_name:
                lbl = f"[{source_tag}] [VAR] {var_name}={val:g}"
                for comp in components.values():
                    ctrl = (
                        comp._comp
                        if (not hasattr(comp, "_runtime") and hasattr(comp, "_comp"))
                        else comp
                    )
                    if hasattr(ctrl, "_ensure_runtime"):
                        try:
                            ctrl._ensure_runtime()
                        except Exception:
                            pass
                    rt = getattr(ctrl, "_runtime", None)
                    if rt is not None and hasattr(rt, "globals") and isinstance(rt.globals, dict):
                        rt.globals[var_name] = val
                    if hasattr(ctrl, "inputs") and var_name in ctrl.inputs:
                        ctrl.inputs[var_name] = val
                    if hasattr(ctrl, "_push_event"):
                        ctrl._push_event(float(t), "irq", lbl)
                self._recent_events.append({"t": float(t), "kind": "irq", "label": lbl})
        else:
            layer = str(cmd.get("layer", "") or "").strip()
            event = str(cmd.get("event", "") or "").strip()
            if event:
                self._inject_controller_event(components, target, layer, event, t, source_tag)

    def step(self, t: float, components: dict[str, Any]) -> None:
        """Apply due scheduled events, poll live queue, and maintain latched inputs."""
        for idx, entry in enumerate(self._schedule):
            if idx in self._fired_indices:
                continue
            if float(t) >= float(entry.get("time", 0.0)):
                self._fired_indices.add(idx)
                self._apply_command(entry, components, t, "SCHED")

        for cmd in self._poll_queue_file():
            self._apply_command(cmd, components, t, "LIVE")

        # Apply latched input overrides (and output overrides for source blocks)
        for (target, port), val in self._latched_inputs.items():
            for cid, comp in components.items():
                if cid.lower() == target.lower():
                    if hasattr(comp, "inputs") and port in comp.inputs:
                        comp.inputs[port] = val
                    if hasattr(comp, "outputs") and port in comp.outputs:
                        comp.outputs[port] = val

    def apply_outputs(self, components: dict[str, Any]) -> None:
        """Re-apply latched output-port overrides after comp.update()."""
        for (target, port), val in self._latched_inputs.items():
            for cid, comp in components.items():
                if (
                    cid.lower() == target.lower()
                    and hasattr(comp, "outputs")
                    and port in comp.outputs
                ):
                    comp.outputs[port] = val

    def drain_recent_events(self) -> list[dict[str, Any]]:
        if not self._recent_events:
            return []
        out = list(self._recent_events)
        self._recent_events.clear()
        return out
