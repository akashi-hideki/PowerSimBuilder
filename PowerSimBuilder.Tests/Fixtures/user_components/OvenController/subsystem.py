"""Auto-generated subsystem: OvenController"""
from __future__ import annotations
from typing import Any
from python_runtime import Component, SimulationData

from python_runtime.components import OvenChamber
from python_runtime.components import PIDController


class OvenController(Component):
    """Subsystem: OvenController"""

    def __init__(self, comp_id: str, comp_type: str = "OvenController") -> None:
        super().__init__(comp_id, comp_type)

        # Boundary ports
        self.inputs = _BoundaryInputDict()
        self.inputs["PID Controller.setpoint"] = 0.0
        self.inputs["OvenChamber.heater_bottom_duty"] = 0.0
        self.inputs["OvenChamber.fan_duty"] = 0.0
        self.inputs._written.clear()
        self.outputs = {}
        self.outputs["PID Controller.error"] = 0.0
        self.outputs["PID Controller.p_term"] = 0.0
        self.outputs["PID Controller.i_term"] = 0.0
        self.outputs["PID Controller.d_term"] = 0.0
        self.outputs["PID Controller.saturated"] = 0.0
        self.outputs["OvenChamber.thermistor_top"] = 0.0
        self.outputs["OvenChamber.thermistor_middle"] = 0.0
        self.outputs["OvenChamber.thermistor_bottom"] = 0.0
        self.outputs["OvenChamber.heater_power"] = 0.0
        self.parameters = {}

        # Internal components
        self._pid_controller = PIDController("PID Controller")
        self._ovenchamber = OvenChamber("OvenChamber")
        self._init_child_inputs = {
            "pid_controller": dict(self._pid_controller.inputs),
            "ovenchamber": dict(self._ovenchamber.inputs),
        }
        # PID Controller parameters
        self._pid_controller.parameters["kp"] = 0.01
        self._pid_controller.parameters["ki"] = 0.0001
        self._pid_controller.parameters["kd"] = 0
        self._pid_controller.parameters["out_min"] = 0
        self._pid_controller.parameters["out_max"] = 1
        self._pid_controller.parameters["setpoint"] = 200
        self._pid_controller.parameters["anti_windup"] = False
        # OvenChamber parameters
        self._ovenchamber.parameters["thermal_resistance"] = 0.5
        self._ovenchamber.parameters["thermal_capacity"] = 200
        self._ovenchamber.parameters["ambient_temperature"] = 25
        self._ovenchamber.parameters["initial_temperature"] = 25
        self._ovenchamber.parameters["heater_power_max"] = 1000
        self._ovenchamber.parameters["sensor_offset_top"] = 5
        self._ovenchamber.parameters["sensor_offset_bottom"] = -5

    def update(self, t: float, dt: float, sim_data: SimulationData) -> None:
        """Run internal simulation step."""
        # Feed boundary inputs (preserve internal defaults when unwired)
        _written_in = getattr(self.inputs, "_written", None)
        if (_written_in is None or "PID Controller.setpoint" in _written_in) and self.inputs.get("PID Controller.setpoint") is not None:
            self._pid_controller.inputs["setpoint"] = self.inputs["PID Controller.setpoint"]
        if (_written_in is None or "OvenChamber.heater_bottom_duty" in _written_in) and self.inputs.get("OvenChamber.heater_bottom_duty") is not None:
            self._ovenchamber.inputs["heater_bottom_duty"] = self.inputs["OvenChamber.heater_bottom_duty"]
        if (_written_in is None or "OvenChamber.fan_duty" in _written_in) and self.inputs.get("OvenChamber.fan_duty") is not None:
            self._ovenchamber.inputs["fan_duty"] = self.inputs["OvenChamber.fan_duty"]
        # Propagate internal connections (previous step outputs)
        self._ovenchamber.inputs["heater_top_duty"] = self._pid_controller.outputs["control"]
        self._pid_controller.inputs["measured"] = self._ovenchamber.outputs["oven_current_temp"]
        # Run internal components
        self._pid_controller.update(t, dt, sim_data)
        self._ovenchamber.update(t, dt, sim_data)
        # Extract boundary outputs
        self.outputs["PID Controller.error"] = self._pid_controller.outputs["error"]
        self.outputs["PID Controller.p_term"] = self._pid_controller.outputs["p_term"]
        self.outputs["PID Controller.i_term"] = self._pid_controller.outputs["i_term"]
        self.outputs["PID Controller.d_term"] = self._pid_controller.outputs["d_term"]
        self.outputs["PID Controller.saturated"] = self._pid_controller.outputs["saturated"]
        self.outputs["OvenChamber.thermistor_top"] = self._ovenchamber.outputs["thermistor_top"]
        self.outputs["OvenChamber.thermistor_middle"] = self._ovenchamber.outputs["thermistor_middle"]
        self.outputs["OvenChamber.thermistor_bottom"] = self._ovenchamber.outputs["thermistor_bottom"]
        self.outputs["OvenChamber.heater_power"] = self._ovenchamber.outputs["heater_power"]

    def reset(self) -> None:
        """Reset boundary I/O and internal components."""
        for k in list(self.inputs.keys()):
            dict.__setitem__(self.inputs, k, 0.0)
        if hasattr(self.inputs, "_written"):
            self.inputs._written.clear()
        for k in list(self.outputs.keys()):
            self.outputs[k] = 0.0
        self._pid_controller.reset()
        self._ovenchamber.reset()
        if hasattr(self, "_init_child_inputs"):
            self._pid_controller.inputs.clear()
            self._pid_controller.inputs.update(self._init_child_inputs["pid_controller"])
            self._ovenchamber.inputs.clear()
            self._ovenchamber.inputs.update(self._init_child_inputs["ovenchamber"])


class _BoundaryInputDict(dict):
    """Tracks external writes so unwired boundary inputs preserve internal defaults."""

    def __init__(self) -> None:
        super().__init__()
        self._written: set[str] = set()

    def __setitem__(self, key: str, value: Any) -> None:
        super().__setitem__(key, value)
        self._written.add(key)

    def copy(self) -> dict[str, Any]:
        return dict(self)
