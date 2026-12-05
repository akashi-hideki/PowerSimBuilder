"""StaTableRuntime - runtime bundling all layers.

Updates layers in priority order and dispatches queue events between layers.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Any

from .controller_base import StaTableControllerBase


@dataclass
class _QueuedEvent:
    """Queue events pending dispatch by the runtime."""

    source_layer: str
    event_name: str
    data: Any = None
    target_layer: str | None = None


class StaTableRuntime:
    """Runtime state for a StaTable project.

    Attributes:
        layers: layer list sorted by priority (ascending).
        globals: values from GlobalDefinitions.SystemVariables.
        layers_by_name: layer name -> layer instance.
    """

    def __init__(
        self,
        layers: list[StaTableControllerBase],
        global_variables: dict[str, Any] | None = None,
    ) -> None:
        # sort by priority ascending (stable sort)
        self.layers: list[StaTableControllerBase] = sorted(
            layers, key=lambda layer: layer.layer_priority
        )
        self.globals: dict[str, Any] = dict(global_variables or {})
        self.layers_by_name: dict[str, StaTableControllerBase] = {
            layer.layer_name: layer for layer in self.layers
        }
        # queue event dispatch queue (drained at the head of the next tick)
        self._event_queue: list[_QueuedEvent] = []
        # back-reference runtime in each layer (to resolve queue_event targets)
        for layer in self.layers:
            layer._bind_runtime(self)

    # ------------------------------------------------------------------
    # Tick
    # ------------------------------------------------------------------

    def tick(self, t: float, dt: float, sim_data: Any) -> None:
        """Update all layers for one step, in priority order.

        First dispatch queue events accumulated up to the previous tick,
        then update each layer (same order as a PLC scan cycle).
        """
        # 1. dispatch queue events (enqueued during the previous tick)
        self._drain_event_queue()
        # 2. update each layer
        for layer in self.layers:
            layer.update(t, dt, sim_data)

    def reset(self) -> None:
        """Reset all layers and the queue."""
        self._event_queue = []
        for layer in self.layers:
            layer.reset()

    # ------------------------------------------------------------------
    # Event dispatch
    # ------------------------------------------------------------------

    def fire_event(self, layer_name: str, event_name: str, data: Any = None) -> bool:
        """Fire the specified event of the specified layer immediately (equivalent to direct)."""
        layer = self.layers_by_name.get(layer_name)
        if layer is None:
            return False
        return layer.fire_event(event_name, data)

    def queue_event(self, layer_name: str, event_name: str, data: Any = None) -> bool:
        """Enqueue a queue event with the specified layer as source.

        Actual dispatch happens at the head of the next tick.
        """
        layer = self.layers_by_name.get(layer_name)
        if layer is None:
            return False
        self.enqueue(layer_name, event_name, data, layer_name)
        return True

    def enqueue(
        self,
        source_layer: str,
        event_name: str,
        data: Any = None,
        target_layer: str | None = None,
    ) -> None:
        """Enqueue a queue event into the dispatch queue.

        Args:
            source_layer: source layer name.
            event_name: event name.
            data: event data.
            target_layer: target layer name.
                None: the source itself.
                "*": all layers except the source.
                otherwise: only that layer.
        """
        self._event_queue.append(_QueuedEvent(source_layer, event_name, data, target_layer))

    # ------------------------------------------------------------------
    # Internal
    # ------------------------------------------------------------------

    def _drain_event_queue(self) -> None:
        if not self._event_queue:
            return
        pending = self._event_queue
        self._event_queue = []
        # stable sort by source-layer priority ascending
        pending.sort(key=self._source_priority)
        for ev in pending:
            self._deliver(ev)

    def _source_priority(self, ev: _QueuedEvent) -> int:
        src = self.layers_by_name.get(ev.source_layer)
        return src.layer_priority if src is not None else 10**9

    def _deliver(self, ev: _QueuedEvent) -> None:
        if ev.target_layer == "*":
            # broadcast: all layers except the source
            for layer in self.layers:
                if layer.layer_name == ev.source_layer:
                    continue
                layer.fire_event(ev.event_name, ev.data)
            return
        # specific layer (None = the source itself)
        target_name = ev.target_layer if ev.target_layer is not None else ev.source_layer
        target = self.layers_by_name.get(target_name)
        if target is None:
            return
        target.fire_event(ev.event_name, ev.data)

    # ------------------------------------------------------------------
    # Introspection
    # ------------------------------------------------------------------

    @property
    def pending_event_count(self) -> int:
        """Number of queue events pending dispatch (for tests)."""
        return len(self._event_queue)

    def get_layer_states(self) -> dict[str, str]:
        """Return the current state of all layers."""
        return {layer.layer_name: layer.state for layer in self.layers}

    def __repr__(self) -> str:  # pragma: no cover
        return f"StaTableRuntime(layers={len(self.layers)})"
