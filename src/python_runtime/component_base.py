"""Component base class.

Compliant with SPEC_POWERSIM.md §2.2. Base for all I/O components.
"""

from __future__ import annotations

from typing import Any


class Component:
    """Base class for all components.

    Attributes:
        id: component identifier.
        type: component type name.
        parameters: static parameter dictionary.
        inputs: input port dictionary.
        outputs: output port dictionary.
    """

    def __init__(self, comp_id: str, comp_type: str) -> None:
        self.id: str = comp_id
        self.type: str = comp_type
        self.parameters: dict[str, Any] = {}
        self.inputs: dict[str, Any] = {}
        self.outputs: dict[str, Any] = {}

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        """Update state for one step.

        Subclasses override this. Does nothing by default.
        """
        return None

    def reset(self) -> None:
        """Initialize internal state and I/O."""
        self.inputs.clear()
        self.outputs.clear()

    def __repr__(self) -> str:  # pragma: no cover - display only
        return f"{self.type}(id={self.id!r})"
