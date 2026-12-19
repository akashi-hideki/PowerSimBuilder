"""
First Order Lag component
Auto-generated code
Generated at: 2026/10/25 15:33:59
"""

import math
from typing import Dict, List, Tuple, Any
from dataclasses import dataclass
from enum import Enum
from abc import ABC, abstractmethod
from python_runtime.fmu_wrapper import load_fmu

# --- physics helper (auto-inserted once) ---
def _psb_resolve_fmu(relative_path: str) -> str:
    """Resolve an FMU path under user_physics_models."""
    from pathlib import Path
    here = Path(__file__).resolve()
    for base in [here.parent, *here.parents]:
        candidate = base / "user_physics_models" / relative_path
        if candidate.is_file():
            return str(candidate)
    raise FileNotFoundError(
        "FMU not found under user_physics_models: " + relative_path
    )
# --- /physics helper ---

try:
    from component_base import Component
except ImportError:
    # Fallback definition
    class Component:
        def __init__(self, comp_id: str, comp_type: str):
            self.id = comp_id
            self.type = comp_type
            self.inputs = {}
            self.outputs = {}
            self.parameters = {}

        def update(self, t: float, dt: float, sim_data: Any = None):
            pass

@dataclass
class FirstOrderLagParameters:
    """First Order Lag parameter dataclass"""
    time_constant: float = 1
    initial_output: float = 0

class FirstOrderLag(Component):
    """First Order Lag component"""

    def __init__(self, comp_id: str, params: FirstOrderLagParameters = None):
        super().__init__(comp_id, "FirstOrderLag")
        self.params = params if params else FirstOrderLagParameters()

        # Input port definitions
        self.inputs = {
            'input': 0.0,
        }

        # Output port definitions
        self.outputs = {
            'output': 0.0,
        }

        # Parameter settings
        self.parameters = {
            'time_constant': self.params.time_constant,
            'initial_output': self.params.initial_output,
        }

        # Internal state variables
        self._last_update_time = 0.0

        # === physics: Dahlquist (auto-inserted) ===
        # model     : Dahlquist
        # fmu_file  : Dahlquist.fmu
        # source    : user_physics_models/Dahlquist/source/Dahlquist.fmu
        # fmi       : 2.0 (CoSimulation)
        # inputs    : (none)
        # outputs   : x:Real
        # parameters: k=1
        # timing    : start=0, stop=10, step=0.1
        self.dahlquist = load_fmu(_psb_resolve_fmu("Dahlquist/source/Dahlquist.fmu"))
        self.dahlquist.enter_initialization_mode()
        self.dahlquist.set("k", 1)
        self.dahlquist.exit_initialization_mode()
        self._dahlquist_time = 0.0
        # === /physics: Dahlquist ===


    def update(self, t: float, dt: float, sim_data: Any = None) -> None:
        """Update component state."""
        # Read inputs
        input = self.inputs['input']
        # STABLE_USER_CODE_START
        # ここにコンポーネントのロジックを実装
        # 例: 簡単な計算や状態更新
        # ユーザーコードはこのマーカー内に記述してください
        # STABLE_USER_CODE_END

        # Set outputs
        self.outputs['output'] = 0.0  # 実際の計算結果に置き換える

        self._last_update_time = t

        # === physics: Dahlquist (auto-inserted in update) ===
        # inputs -> FMU, FMU -> outputs
        # timing check: FMU stepSize=0.1
        if abs(dt - 0.1) > 1e-9:
            import warnings
            warnings.warn(
                "physics: dt (%.6g) differs from FMU stepSize (%.6g)"
                % (dt, 0.1), RuntimeWarning)
        self.dahlquist.doStep(self._dahlquist_time, dt)
        self._dahlquist_time += dt
        self.outputs["x"] = float(self.dahlquist.get("x"))
        # Auto-fallback: expose FMU output under standard name 'output'
        self.outputs["output"] = self.outputs["x"]
        # === /physics: Dahlquist ===


    def reset(self):
        """Reset state."""
        self._last_update_time = 0.0

        # Initialize outputs
        for key in self.outputs:
            if isinstance(self.outputs[key], list):
                self.outputs[key] = [0.0] * len(self.outputs[key])
            else:
                self.outputs[key] = 0.0

# Usage example
if __name__ == "__main__":
    # Create an instance of First Order Lag
    component = FirstOrderLag("firstorderlag")

    # Set inputs
    component.inputs['input'] = 0.0  # 適切な値に設定

    # Simulation loop example
    dt = 0.001  # 時間ステップ
    for t in range(100):
        component.update(t * dt, dt)
        # Use results
        # output: {component.outputs['output']}
