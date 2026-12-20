"""Oven MCU Subsystem (StaTable ControllerBox + MCU ADC + MCU ExtIRQ)"""
from __future__ import annotations
from typing import Any
from python_runtime import Component, SimulationData

from python_runtime.components import ControllerBox
from python_runtime.components import McuAdc
from python_runtime.components import McuExtIrq

__version__ = "1.0.3"


class OvenMcuUnit(Component):
    """Subsystem: OvenMcuUnit (v1.0.3) - Oven MCU Subsystem (StaTable ControllerBox + MCU ADC + MCU ExtIRQ)"""

    def __init__(self, comp_id: str, comp_type: str = "OvenMcuUnit") -> None:
        super().__init__(comp_id, comp_type)

        # Boundary ports
        self.inputs = _BoundaryInputDict()
        self.inputs["MCU ADC.vin"] = 0.0
        self.inputs["MCU ADC.trig_in"] = 0.0
        self.inputs["MCU ADC.enable"] = 0.0
        self.inputs["door_pin"] = 0.0
        self.inputs["heater_command"] = 0.0
        self.inputs["oven_current_temp"] = 0.0
        self.inputs["MCU ExtIRQ.irq_clear"] = 0.0
        self.inputs["MCU ExtIRQ.irq_enable"] = 0.0
        self.inputs["comp.mw_anode_current"] = 0.0
        self.inputs["comp.mw_target_power"] = 0.0
        self.inputs["comp.oven_current_temp"] = 0.0
        self.inputs["comp.steam_sensor"] = 0.0
        self.inputs["comp.steam_target_temp"] = 0.0
        self.inputs["comp.thermistor_bottom"] = 0.0
        self.inputs["comp.thermistor_middle"] = 0.0
        self.inputs["comp.thermistor_top"] = 0.0
        self.inputs["comp.irq_DOOR_OPEN"] = 0.0
        self.inputs._written.clear()
        self.outputs = {}
        self.outputs["MCU ADC.adc_raw"] = 0.0
        self.outputs["MCU ADC.eoc_irq"] = 0.0
        self.outputs["MCU ADC.sample_count"] = 0.0
        self.outputs["MCU ExtIRQ.pending_flag"] = 0.0
        self.outputs["MCU ExtIRQ.irq_count"] = 0.0
        self.outputs["comp.fan_duty"] = 0.0
        self.outputs["comp.heater_bottom_duty"] = 0.0
        self.outputs["comp.heater_middle_duty"] = 0.0
        self.outputs["comp.heater_top_duty"] = 0.0
        self.outputs["heater_top_duty"] = 0.0
        self.outputs["adc_volt"] = 0.0
        self.outputs["ext_irq_pulse"] = 0.0
        # Port metadata (description / unit)
        self.port_metadata = {
            "inputs": {
                "door_pin": {"internal": "MCU ExtIRQ.pin", "description": "Door open external IRQ pin", "unit": "V"},
            },
            "outputs": {
            },
        }
        # Externalized parameters
        self.parameters = {
            "sample_period_ms": 50.0,
            "bits": 12,
            "vref": 3.3,
            "trigger_mode": "periodic",
            "edge": "rising",
            "threshold": 0.5,
            "blanking_ms": 0.0,
            "debounce_ms": 0.0,
            "generated_path": "C:\\Users\\user\\OneDrive\\ドキュメント\\PowerSimBuilder\\workspace\\projects\\_subsystems\\OvenMcuUnit\\generated\\CookingHeaterController_powersim.py",
            "auto_events": "demo_oven",
            "gate_layer": "DriverInput",
            "gate_states": "InIdle",
            "gate_input_port": "heater_command",
            "gate_output_port": "heater_top_duty",
            "irq_bindings": "irq_DOOR_OPEN->DriverInput:DOOR_OPEN:direct,irq_DOOR_CLOSE->DriverInput:DOOR_CLOSE:direct",
            "selected_input_ports": "door_open,mw_anode_current,mw_target_power,oven_current_temp,oven_target_temp,irq_DOOR_OPEN,irq_DOOR_CLOSE",
            "selected_output_ports": "fan_duty,heater_bottom_duty,heater_middle_duty,heater_top_duty,mag_on,pump_on",
            "port_selection_version": "1",
        }

        # Internal components
        self._mcu_adc = McuAdc("MCU ADC")
        self._mcu_extirq = McuExtIrq("MCU ExtIRQ")
        self._comp = ControllerBox("comp")
        self._init_child_inputs = {
            "mcu_adc": dict(self._mcu_adc.inputs),
            "mcu_extirq": dict(self._mcu_extirq.inputs),
            "comp": dict(self._comp.inputs),
        }
        # MCU ADC parameters
        self._mcu_adc.parameters["sample_period_ms"] = 50.0
        self._mcu_adc.parameters["bits"] = 12
        self._mcu_adc.parameters["vref"] = 3.3
        self._mcu_adc.parameters["trigger_mode"] = "periodic"
        # MCU ExtIRQ parameters
        self._mcu_extirq.parameters["edge"] = "rising"
        self._mcu_extirq.parameters["threshold"] = 0.5
        self._mcu_extirq.parameters["blanking_ms"] = 0.0
        self._mcu_extirq.parameters["debounce_ms"] = 0.0
        # comp parameters
        self._comp.parameters["generated_path"] = "C:\\Users\\user\\OneDrive\\ドキュメント\\PowerSimBuilder\\workspace\\projects\\_subsystems\\OvenMcuUnit\\generated\\CookingHeaterController_powersim.py"
        self._comp.parameters["auto_events"] = ""
        self._comp.parameters["irq_bindings"] = "irq_DOOR_OPEN->DriverInput:DOOR_OPEN:direct,irq_DOOR_CLOSE->DriverInput:DOOR_CLOSE:direct"
        self._comp.parameters["selected_input_ports"] = "door_open,mw_anode_current,mw_target_power,oven_current_temp,oven_target_temp,irq_DOOR_OPEN,irq_DOOR_CLOSE"
        self._comp.parameters["selected_output_ports"] = "fan_duty,heater_bottom_duty,heater_middle_duty,heater_top_duty,mag_on,pump_on"
        self._comp.parameters["port_selection_version"] = "1"
        self._prev_door_pin: float = 0.0

    def drain_recent_events(self) -> list[dict[str, Any]]:
        """Forward IRQ and StaTable state-transition events from internal components."""
        events: list[dict[str, Any]] = []
        for _sub in self.__dict__.values():
            _drain = getattr(_sub, "drain_recent_events", None)
            if callable(_drain):
                _evs = _drain()
                if _evs:
                    events.extend(_evs)
        return events

    def update(self, t: float, dt: float, sim_data: SimulationData) -> None:
        """Run internal simulation step."""
        # Sync external parameters to internal components
        self._mcu_adc.parameters["sample_period_ms"] = self.parameters.get("sample_period_ms", 50.0)
        self._mcu_adc.parameters["bits"] = self.parameters.get("bits", 12)
        self._mcu_adc.parameters["vref"] = self.parameters.get("vref", 3.3)
        self._mcu_adc.parameters["trigger_mode"] = self.parameters.get("trigger_mode", "periodic")
        self._mcu_extirq.parameters["edge"] = self.parameters.get("edge", "rising")
        self._mcu_extirq.parameters["threshold"] = self.parameters.get("threshold", 0.5)
        self._mcu_extirq.parameters["blanking_ms"] = self.parameters.get("blanking_ms", 0.0)
        self._mcu_extirq.parameters["debounce_ms"] = self.parameters.get("debounce_ms", 0.0)
        self._comp.parameters["generated_path"] = self.parameters.get("generated_path", "C:\\Users\\user\\OneDrive\\ドキュメント\\PowerSimBuilder\\workspace\\projects\\_subsystems\\OvenMcuUnit\\generated\\CookingHeaterController_powersim.py")
        self._comp.parameters["auto_events"] = self.parameters.get("auto_events", "demo_oven")
        self._comp.parameters["gate_layer"] = self.parameters.get("gate_layer", "DriverInput")
        self._comp.parameters["gate_states"] = self.parameters.get("gate_states", "InIdle")
        self._comp.parameters["gate_input_port"] = self.parameters.get("gate_input_port", "heater_command")
        self._comp.parameters["gate_output_port"] = self.parameters.get("gate_output_port", "heater_top_duty")
        self._comp.parameters["irq_bindings"] = self.parameters.get("irq_bindings", "irq_DOOR_OPEN->DriverInput:DOOR_OPEN:direct,irq_DOOR_CLOSE->DriverInput:DOOR_CLOSE:direct")
        self._comp.parameters["selected_input_ports"] = self.parameters.get("selected_input_ports", "door_open,mw_anode_current,mw_target_power,oven_current_temp,oven_target_temp,irq_DOOR_OPEN,irq_DOOR_CLOSE")
        self._comp.parameters["selected_output_ports"] = self.parameters.get("selected_output_ports", "fan_duty,heater_bottom_duty,heater_middle_duty,heater_top_duty,mag_on,pump_on")
        self._comp.parameters["port_selection_version"] = self.parameters.get("port_selection_version", "1")
        # Feed boundary inputs (preserve internal defaults when unwired)
        _written_in = getattr(self.inputs, "_written", None)
        if (_written_in is None or "MCU ADC.vin" in _written_in) and self.inputs.get("MCU ADC.vin") is not None:
            self._mcu_adc.inputs["vin"] = self.inputs["MCU ADC.vin"]
        if (_written_in is None or "MCU ADC.trig_in" in _written_in) and self.inputs.get("MCU ADC.trig_in") is not None:
            self._mcu_adc.inputs["trig_in"] = self.inputs["MCU ADC.trig_in"]
        if (_written_in is None or "MCU ADC.enable" in _written_in) and self.inputs.get("MCU ADC.enable") is not None:
            self._mcu_adc.inputs["enable"] = self.inputs["MCU ADC.enable"]
        if (_written_in is None or "door_pin" in _written_in) and self.inputs.get("door_pin") is not None:
            self._mcu_extirq.inputs["pin"] = self.inputs["door_pin"]
        if (_written_in is None or "MCU ExtIRQ.irq_clear" in _written_in) and self.inputs.get("MCU ExtIRQ.irq_clear") is not None:
            self._mcu_extirq.inputs["irq_clear"] = self.inputs["MCU ExtIRQ.irq_clear"]
        if (_written_in is None or "MCU ExtIRQ.irq_enable" in _written_in) and self.inputs.get("MCU ExtIRQ.irq_enable") is not None:
            self._mcu_extirq.inputs["irq_enable"] = self.inputs["MCU ExtIRQ.irq_enable"]
        if (_written_in is None or "comp.mw_anode_current" in _written_in) and self.inputs.get("comp.mw_anode_current") is not None:
            self._comp.inputs["mw_anode_current"] = self.inputs["comp.mw_anode_current"]
        if (_written_in is None or "comp.mw_target_power" in _written_in) and self.inputs.get("comp.mw_target_power") is not None:
            self._comp.inputs["mw_target_power"] = self.inputs["comp.mw_target_power"]
        if (_written_in is None or "comp.oven_current_temp" in _written_in) and self.inputs.get("comp.oven_current_temp") is not None:
            self._comp.inputs["oven_current_temp"] = self.inputs["comp.oven_current_temp"]
        if (_written_in is None or "comp.steam_sensor" in _written_in) and self.inputs.get("comp.steam_sensor") is not None:
            self._comp.inputs["steam_sensor"] = self.inputs["comp.steam_sensor"]
        if (_written_in is None or "comp.steam_target_temp" in _written_in) and self.inputs.get("comp.steam_target_temp") is not None:
            self._comp.inputs["steam_target_temp"] = self.inputs["comp.steam_target_temp"]
        if (_written_in is None or "comp.thermistor_bottom" in _written_in) and self.inputs.get("comp.thermistor_bottom") is not None:
            self._comp.inputs["thermistor_bottom"] = self.inputs["comp.thermistor_bottom"]
        if (_written_in is None or "comp.thermistor_middle" in _written_in) and self.inputs.get("comp.thermistor_middle") is not None:
            self._comp.inputs["thermistor_middle"] = self.inputs["comp.thermistor_middle"]
        if (_written_in is None or "comp.thermistor_top" in _written_in) and self.inputs.get("comp.thermistor_top") is not None:
            self._comp.inputs["thermistor_top"] = self.inputs["comp.thermistor_top"]
        if (_written_in is None or "comp.irq_DOOR_OPEN" in _written_in) and self.inputs.get("comp.irq_DOOR_OPEN") is not None:
            self._comp.inputs["irq_DOOR_OPEN"] = self.inputs["comp.irq_DOOR_OPEN"]
        if (_written_in is None or "heater_command" in _written_in) and self.inputs.get("heater_command") is not None:
            self._comp.inputs["heater_command"] = self.inputs["heater_command"]
        if (_written_in is None or "oven_current_temp" in _written_in) and self.inputs.get("oven_current_temp") is not None:
            self._comp.inputs["oven_current_temp"] = self.inputs["oven_current_temp"]
        # Propagate internal connections (previous step outputs)
        self._mcu_extirq.inputs["irq_enable"] = 1.0
        self._comp.inputs["door_open"] = self._mcu_extirq.outputs["irq_pulse"]
        self._comp.inputs["irq_DOOR_OPEN"] = self._mcu_extirq.outputs["irq_pulse"]
        _cur_door = float(self.inputs.get("door_pin", 0.0) or 0.0)
        _thr = float(self.parameters.get("threshold", 0.5))
        _door_close_pulse = 1.0 if (self._prev_door_pin >= _thr and _cur_door < _thr) else 0.0
        self._prev_door_pin = _cur_door
        self._comp.inputs["irq_DOOR_CLOSE"] = _door_close_pulse
        self._comp.inputs["oven_target_temp"] = self._mcu_adc.outputs["adc_volt"]
        # Run internal components
        self._mcu_adc.update(t, dt, sim_data)
        self._mcu_extirq.update(t, dt, sim_data)
        self._comp.update(t, dt, sim_data)
        # Extract boundary outputs
        self.outputs["MCU ADC.adc_raw"] = self._mcu_adc.outputs["adc_raw"]
        self.outputs["MCU ADC.eoc_irq"] = self._mcu_adc.outputs["eoc_irq"]
        self.outputs["MCU ADC.sample_count"] = self._mcu_adc.outputs["sample_count"]
        self.outputs["MCU ExtIRQ.pending_flag"] = self._mcu_extirq.outputs["pending_flag"]
        self.outputs["MCU ExtIRQ.irq_count"] = self._mcu_extirq.outputs["irq_count"]
        self.outputs["comp.fan_duty"] = self._comp.outputs["fan_duty"]
        self.outputs["comp.heater_bottom_duty"] = self._comp.outputs["heater_bottom_duty"]
        self.outputs["comp.heater_middle_duty"] = self._comp.outputs["heater_middle_duty"]
        self.outputs["comp.heater_top_duty"] = self._comp.outputs["heater_top_duty"]
        self.outputs["heater_top_duty"] = self._comp.outputs["heater_top_duty"]
        self.outputs["adc_volt"] = self._mcu_adc.outputs["adc_volt"]
        self.outputs["ext_irq_pulse"] = self._mcu_extirq.outputs["irq_pulse"]

    def reset(self) -> None:
        """Reset boundary I/O and internal components."""
        for k in list(self.inputs.keys()):
            dict.__setitem__(self.inputs, k, 0.0)
        if hasattr(self.inputs, "_written"):
            self.inputs._written.clear()
        for k in list(self.outputs.keys()):
            self.outputs[k] = 0.0
        self._mcu_adc.reset()
        if hasattr(self, '_init_child_inputs') and "mcu_adc" in self._init_child_inputs:
            self._mcu_adc.inputs.clear()
            self._mcu_adc.inputs.update(self._init_child_inputs["mcu_adc"])
        self._mcu_extirq.reset()
        if hasattr(self, '_init_child_inputs') and "mcu_extirq" in self._init_child_inputs:
            self._mcu_extirq.inputs.clear()
            self._mcu_extirq.inputs.update(self._init_child_inputs["mcu_extirq"])
        self._prev_door_pin = 0.0
        self._comp.reset()
        if hasattr(self, '_init_child_inputs') and "comp" in self._init_child_inputs:
            self._comp.inputs.clear()
            self._comp.inputs.update(self._init_child_inputs["comp"])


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
