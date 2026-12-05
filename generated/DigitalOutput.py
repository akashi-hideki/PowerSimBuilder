"""
Digital Output component
Auto-generated code
Generated at: 2026/10/20 21:18:07
"""

import math
from typing import Dict, List, Tuple, Any
from dataclasses import dataclass
from enum import Enum
from abc import ABC, abstractmethod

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
class DigitalOutputParameters:
    """Digital Output parameter dataclass"""
    active_low: bool = False
    on_current_ma: float = 20

class DigitalOutput(Component):
    """Digital Output component"""

    def __init__(self, comp_id: str, params: DigitalOutputParameters = None):
        super().__init__(comp_id, "DigitalOutput")
        self.params = params if params else DigitalOutputParameters()

        # Input port definitions
        self.inputs = {
            'command': 0.0,
        }

        # Output port definitions
        self.outputs = {
            'state': 0.0,
            'current_draw': 0.0,
        }

        # Parameter settings
        self.parameters = {
            'active_low': self.params.active_low,
            'on_current_ma': self.params.on_current_ma,
        }

        # Internal state variables
        self._last_update_time = 0.0

    def update(self, t: float, dt: float, sim_data: Any = None) -> None:
        """Update component state."""
        # Read inputs
        command = self.inputs['command']
        # STABLE_USER_CODE_START
        # ここにコンポーネントのロジックを実装
        # 例: 簡単な計算や状態更新
        # ユーザーコードはこのマーカー内に記述してください
        # STABLE_USER_CODE_END

        # Set outputs
        self.outputs['state'] = 0.0  # 実際の計算結果に置き換える
        self.outputs['current_draw'] = 0.0  # 実際の計算結果に置き換える

        self._last_update_time = t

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
    # Create an instance of Digital Output
    component = DigitalOutput("digitaloutput")

    # Set inputs
    component.inputs['command'] = 0.0  # 適切な値に設定

    # Simulation loop example
    dt = 0.001  # 時間ステップ
    for t in range(100):
        component.update(t * dt, dt)
        # Use results
        # state: {component.outputs['state']}
        # current_draw: {component.outputs['current_draw']}
