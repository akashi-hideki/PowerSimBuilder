"""StaTableControllerBase - per-layer (Tab) state machine.

Represents a StaTable XML StateMachine element as one class.
Each layer inherits from Component and is called by StaTableRuntime in priority order
via update().
"""

from __future__ import annotations

from typing import Any

from ..component_base import Component

# builtins available to eval()/exec() for condition/action expressions (sandbox)
_SAFE_BUILTINS = {
    "abs": abs,
    "min": min,
    "max": max,
    "round": round,
    "int": int,
    "float": float,
    "bool": bool,
    "str": str,
    "len": len,
    "True": True,
    "False": False,
    "None": None,
}


class StaTableControllerBase(Component):
    """Base class representing one StaTable layer (Tab).

    Subclasses must define the following class attributes:
        LAYER_NAME: str
        LAYER_PRIORITY: int
        INITIAL_STATE: str
        TRANSITIONS: list[tuple[src, evt, condition, action, target]]
        EVENTS: dict[event_name, dict]
    """

    LAYER_NAME: str = ""
    LAYER_PRIORITY: int = 5
    INITIAL_STATE: str = ""
    TRANSITIONS: list[tuple] = []
    EVENTS: dict = {}

    def __init__(
        self,
        comp_id: str,
        comp_type: str,
        layer_name: str,
        layer_priority: int,
        initial_state: str,
        transitions: list[tuple],
        events: dict,
    ) -> None:
        super().__init__(comp_id, comp_type)
        self.layer_name = layer_name
        self.layer_priority = layer_priority
        self._initial_state = initial_state
        self.transitions = list(transitions)
        self.events = dict(events)

        self.state: str = initial_state
        self.pending_events: list[tuple[str, Any]] = []
        self._initialized: bool = False

        self.inputs: dict[str, Any] = {}
        self.outputs: dict[str, Any] = {"current_state": initial_state}

        # Phase 2-B-2: global variables referenced from condition/action expressions
        # (local when runtime is unattached; _bind_runtime shares runtime.globals)
        self.globals: dict[str, Any] = {}

        # Phase 2-B-2: accumulate warnings when eval/exec fails
        self.warnings: list[str] = []

        # set by StaTableRuntime via _bind_runtime()
        self._runtime: Any = None

    # ------------------------------------------------------------------
    # Runtime binding
    # ------------------------------------------------------------------

    def _bind_runtime(self, runtime: Any) -> None:
        """Called from StaTableRuntime.

        Used for resolving queue_event targets and sharing global variables.
        """
        self._runtime = runtime
        # share runtime.globals by reference (same dict object)
        self.globals = runtime.globals

    # ------------------------------------------------------------------
    # Component API
    # ------------------------------------------------------------------

    def reset(self) -> None:
        """Return to the initial state."""
        self.state = self._initial_state
        self.pending_events = []
        self._initialized = False
        self.inputs.clear()
        self.outputs = {"current_state": self._initial_state}
        self.warnings.clear()

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        """Update for one step.

        Set the initialization flag only on the first call.
        Since state is already initialized in __init__, it is not changed here
        (to preserve state transitions made by queue dispatch).
        Process pending_events as a fallback when runtime is unattached.
        """
        if not self._initialized:
            self.outputs["current_state"] = self.state
            self._initialized = True

        # fallback processing when runtime is unattached
        if self.pending_events:
            pending = self.pending_events
            self.pending_events = []
            for evt_name, data in pending:
                self._dispatch(evt_name, data)

    # ------------------------------------------------------------------
    # Event dispatch
    # ------------------------------------------------------------------

    def fire_event(self, event_name: str, data: Any = None) -> bool:
        """Process a direct event immediately.

        Returns:
            True if a transition occurred.
        """
        return self._dispatch(event_name, data)

    def queue_event(
        self,
        event_name: str,
        data: Any = None,
        target_layer: str | None = None,
    ) -> None:
        """Enqueue a queue event into the dispatch queue.

        Args:
            event_name: event name.
            data: event data.
            target_layer: target layer name.
                None          : self (pending_events when runtime is unattached).
                "*"           : broadcast to all layers except the source.
                other string  : only that layer.

        Raises:
            RuntimeError: runtime unattached and target_layer is not self.
        """
        if target_layer is None:
            target_layer = self.layer_name

        if self._runtime is None:
            if target_layer == self.layer_name:
                self.pending_events.append((event_name, data))
                return
            raise RuntimeError(
                f"queue_event(target_layer={target_layer!r}) requires runtime binding "
                "(StaTableRuntime)"
            )

        self._runtime.enqueue(self.layer_name, event_name, data, target_layer)

    def _dispatch(self, event_name: str, data: Any = None) -> bool:
        """Find and execute the transition matching event_name in the current state."""
        for entry in self.transitions:
            src, evt, condition, action, target = entry
            if src != self.state:
                continue
            if evt != event_name:
                continue
            if not self._evaluate_condition(condition, data):
                continue
            self._execute_action(action, data)
            self.state = target
            self.outputs["current_state"] = target
            return True
        return False

    # ------------------------------------------------------------------
    # Condition / Action evaluation (Phase 2-B-2)
    # ------------------------------------------------------------------

    def _evaluate_condition(self, condition: Any, data: Any) -> bool:
        """Evaluate a condition expression as a Python expression.

        Phase 2-B-2: evaluation via eval(). For sandboxing,
        builtins are limited to _SAFE_BUILTINS and only self is exposed.

        - None / empty string is True (unconditional transition)
        - On evaluation error, return False (safe side) and record a warning
        """
        if condition is None:
            return True
        if isinstance(condition, str) and condition.strip() == "":
            return True

        scope = {"__builtins__": _SAFE_BUILTINS, "self": self}
        try:
            return bool(eval(condition, scope))  # noqa: S307
        except Exception as exc:  # noqa: BLE001
            self.warnings.append(f"condition eval failed: {condition!r}: {exc}")
            return False

    def _execute_action(self, action: Any, data: Any) -> None:
        """Execute an action expression as a Python statement.

        Phase 2-B-2: execution via exec(). Same sandbox as condition.
        On error, record a warning but continue the transition.
        """
        if action is None:
            return
        if isinstance(action, str) and action.strip() == "":
            return

        scope = {"__builtins__": _SAFE_BUILTINS, "self": self}
        try:
            exec(action, scope)  # noqa: S102
        except Exception as exc:  # noqa: BLE001
            self.warnings.append(f"action exec failed: {action!r}: {exc}")

    # ------------------------------------------------------------------
    # Introspection
    # ------------------------------------------------------------------

    def get_state(self) -> str:
        return self.state

    def get_available_events(self) -> list[str]:
        """List of event names that can fire in the current state."""
        result: list[str] = []
        for entry in self.transitions:
            src, evt, _cond, _act, _tgt = entry
            if src == self.state and evt not in result:
                result.append(evt)
        return result

    def __repr__(self) -> str:  # pragma: no cover
        return f"{self.type}(id={self.id!r}, layer={self.layer_name!r}, state={self.state!r})"
