using System.Collections.Generic;

namespace PowerSimBuilder
{
    /// <summary>
    /// Provides default component descriptors for the control-board I/O palette.
    /// </summary>
    public static class ComponentDescriptorDictionary
    {
        /// <summary>
        /// Read-only dictionary of component descriptors.
        /// </summary>
        public static IReadOnlyDictionary<string, ComponentDescriptor> Descriptors { get; }
            = CreateDefaultDescriptors();

        private static Dictionary<string, ComponentDescriptor> CreateDefaultDescriptors()
        {
            return new Dictionary<string, ComponentDescriptor>
            {
                {
                    "Digital Input", new ComponentDescriptor
                    {
                        Name = "Digital Input",
                        Type = "DigitalInput",
                        Category = "Digital I/O",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "debounce_ms", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "initial", Type = "int", DefaultValue = 0 }
                        },
                        InputPorts = new[]
                        {
                            "state"
                        },
                        OutputPorts = new[]
                        {
                            "state",
                            "edge_rising",
                            "edge_falling"
                        }
                    }
                },
                {
                    "Digital Output", new ComponentDescriptor
                    {
                        Name = "Digital Output",
                        Type = "DigitalOutput",
                        Category = "Digital I/O",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "active_low", Type = "bool", DefaultValue = false },
                            new ParameterDescriptor { Name = "on_current_ma", Type = "double", DefaultValue = 20.0 }
                        },
                        InputPorts = new[]
                        {
                            "command"
                        },
                        OutputPorts = new[]
                        {
                            "state",
                            "current_draw"
                        }
                    }
                },
                {
                    "Analog Input", new ComponentDescriptor
                    {
                        Name = "Analog Input",
                        Type = "AnalogInput",
                        Category = "Analog I/O",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "v_min", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "v_max", Type = "double", DefaultValue = 5.0 },
                            new ParameterDescriptor { Name = "resolution", Type = "int", DefaultValue = 12 },
                            new ParameterDescriptor { Name = "filter_alpha", Type = "double", DefaultValue = 0.0 }
                        },
                        InputPorts = new[]
                        {
                            "raw"
                        },
                        OutputPorts = new[]
                        {
                            "raw",
                            "scaled",
                            "filtered"
                        }
                    }
                },
                {
                    "Analog Output", new ComponentDescriptor
                    {
                        Name = "Analog Output",
                        Type = "AnalogOutput",
                        Category = "Analog I/O",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "v_ref", Type = "double", DefaultValue = 5.0 },
                            new ParameterDescriptor { Name = "pwm_freq", Type = "double", DefaultValue = 1000.0 },
                            new ParameterDescriptor { Name = "resolution", Type = "int", DefaultValue = 10 }
                        },
                        InputPorts = new[]
                        {
                            "value"
                        },
                        OutputPorts = new[]
                        {
                            "duty",
                            "voltage",
                            "active"
                        }
                    }
                },
                {
                    "PID Controller", new ComponentDescriptor
                    {
                        Name = "PID Controller",
                        Type = "PIDController",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "kp", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "ki", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "kd", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "out_min", Type = "double", DefaultValue = -1e9 },
                            new ParameterDescriptor { Name = "out_max", Type = "double", DefaultValue = 1e9 },
                            new ParameterDescriptor { Name = "setpoint", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "anti_windup", Type = "bool", DefaultValue = false }
                        },
                        InputPorts = new[]
                        {
                            "measured",
                            "setpoint"
                        },
                        OutputPorts = new[]
                        {
                            "control",
                            "error",
                            "p_term",
                            "i_term",
                            "d_term",
                            "saturated"
                        }
                    }
                },
                {
                    "Timer", new ComponentDescriptor
                    {
                        Name = "Timer",
                        Type = "Timer",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "mode", Type = "string", DefaultValue = "delay" },
                            new ParameterDescriptor { Name = "duration", Type = "double", DefaultValue = 1.0 }
                        },
                        InputPorts = new[]
                        {
                            "trigger",
                            "reset"
                        },
                        OutputPorts = new[]
                        {
                            "done",
                            "running",
                            "elapsed"
                        }
                    }
                },
                {
                    "Counter", new ComponentDescriptor
                    {
                        Name = "Counter",
                        Type = "Counter",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "min_count", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "max_count", Type = "int", DefaultValue = 10 },
                            new ParameterDescriptor { Name = "initial", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "direction", Type = "string", DefaultValue = "up" },
                            new ParameterDescriptor { Name = "wrap", Type = "bool", DefaultValue = false }
                        },
                        InputPorts = new[]
                        {
                            "clock",
                            "reset"
                        },
                        OutputPorts = new[]
                        {
                            "count",
                            "overflow",
                            "underflow"
                        }
                    }
                },
                {
                    "State Machine", new ComponentDescriptor
                    {
                        Name = "State Machine",
                        Type = "StateMachine",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "initial_state", Type = "string", DefaultValue = "IDLE" }
                        },
                        InputPorts = new[]
                        {
                            "event",
                            "reset"
                        },
                        OutputPorts = new[]
                        {
                            "current_state",
                            "prev_state",
                            "transitioned"
                        }
                    }
                },
                // ============================================================
                // Signal Sources
                // ============================================================
                {
                    "Sine Wave", new ComponentDescriptor
                    {
                        Name = "Sine Wave",
                        Type = "SineWave",
                        Category = "Signal Source",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "amplitude", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "frequency", Type = "double", DefaultValue = 50.0 },
                            new ParameterDescriptor { Name = "phase", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "offset", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "start_time", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "stop_time", Type = "double", DefaultValue = -1.0 }
                        },
                        InputPorts = new string[] { },
                        OutputPorts = new[] { "value", "phase_rad" }
                    }
                },
                {
                    "Step / Pulse", new ComponentDescriptor
                    {
                        Name = "Step / Pulse",
                        Type = "StepPulseSource",
                        Category = "Signal Source",
                        Description = "Step or pulse signal source (0 -> 1 at step_time_s) for switches, door sensors, faults, and ExtIRQ triggers.",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "step_time_s", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "duration_s", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "initial_value", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "high_value", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "repeat_period_s", Type = "double", DefaultValue = 0.0 }
                        },
                        InputPorts = new string[] { },
                        OutputPorts = new[] { "value", "active" }
                    }
                },
                {
                    "Sine Wave Sum", new ComponentDescriptor
                    {
                        Name = "Sine Wave Sum",
                        Type = "SineWaveSum",
                        Category = "Signal Source",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "max_channels", Type = "int", DefaultValue = 3 }
                        },
                        InputPorts = new string[] { },
                        OutputPorts = new[] { "value", "channel_1", "channel_2", "channel_3" }
                    }
                },
                {
                    "Three Phase Sine", new ComponentDescriptor
                    {
                        Name = "Three Phase Sine",
                        Type = "ThreePhaseSine",
                        Category = "Signal Source",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "amplitude", Type = "double", DefaultValue = 100.0 },
                            new ParameterDescriptor { Name = "frequency", Type = "double", DefaultValue = 50.0 },
                            new ParameterDescriptor { Name = "phase", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "sequence", Type = "string", DefaultValue = "positive" }
                        },
                        InputPorts = new string[] { },
                        OutputPorts = new[] { "ua", "ub", "uc", "u_alpha", "u_beta" }
                    }
                },
                // ============================================================
                // Thermal
                // ============================================================
                {
                    "Heater Block", new ComponentDescriptor
                    {
                        Name = "Heater Block",
                        Type = "HeaterBlock",
                        Category = "Thermal",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "rated_power", Type = "double", DefaultValue = 1000.0 },
                            new ParameterDescriptor { Name = "rated_voltage", Type = "double", DefaultValue = 200.0 },
                            new ParameterDescriptor { Name = "thermal_resistance", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "thermal_capacity", Type = "double", DefaultValue = 1000.0 },
                            new ParameterDescriptor { Name = "ambient_temperature", Type = "double", DefaultValue = 25.0 },
                            new ParameterDescriptor { Name = "initial_temperature", Type = "double", DefaultValue = 25.0 }
                        },
                        InputPorts = new[] { "voltage" },
                        OutputPorts = new[] { "power", "temperature", "resistance", "current" }
                    }
                },
                {
                    "Thermal Mass", new ComponentDescriptor
                    {
                        Name = "Thermal Mass",
                        Type = "ThermalMass",
                        Category = "Thermal",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "thermal_resistance", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "thermal_capacity", Type = "double", DefaultValue = 1000.0 },
                            new ParameterDescriptor { Name = "ambient_temperature", Type = "double", DefaultValue = 25.0 },
                            new ParameterDescriptor { Name = "initial_temperature", Type = "double", DefaultValue = 25.0 }
                        },
                        InputPorts = new[] { "heat_flow" },
                        OutputPorts = new[] { "temperature", "heat_loss" }
                    }
                },
                {
                    "OvenChamber", new ComponentDescriptor
                    {
                        Name = "OvenChamber",
                        Type = "OvenChamber",
                        Category = "Thermal",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "thermal_resistance", Type = "double", DefaultValue = 0.5 },
                            new ParameterDescriptor { Name = "thermal_capacity", Type = "double", DefaultValue = 200.0 },
                            new ParameterDescriptor { Name = "ambient_temperature", Type = "double", DefaultValue = 25.0 },
                            new ParameterDescriptor { Name = "initial_temperature", Type = "double", DefaultValue = 25.0 },
                            new ParameterDescriptor { Name = "heater_power_max", Type = "double", DefaultValue = 1000.0 },
                            new ParameterDescriptor { Name = "sensor_offset_top", Type = "double", DefaultValue = 5.0 },
                            new ParameterDescriptor { Name = "sensor_offset_bottom", Type = "double", DefaultValue = -5.0 }
                        },
                        InputPorts = new[]
                        {
                            "heater_top_duty",
                            "heater_bottom_duty",
                            "fan_duty"
                        },
                        OutputPorts = new[]
                        {
                            "oven_current_temp",
                            "thermistor_top",
                            "thermistor_middle",
                            "thermistor_bottom",
                            "heater_power"
                        }
                    }
                },
                {
                    "Controller Box", new ComponentDescriptor
                    {
                        Name = "Controller Box",
                        Type = "ControllerBox",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "generated_path", Type = "string", DefaultValue = "" },
                            new ParameterDescriptor { Name = "auto_events", Type = "string", DefaultValue = "" },
                            new ParameterDescriptor { Name = "gate_layer", Type = "string", DefaultValue = "" },
                            new ParameterDescriptor { Name = "gate_states", Type = "string", DefaultValue = "" },
                            new ParameterDescriptor { Name = "gate_input_port", Type = "string", DefaultValue = "" },
                            new ParameterDescriptor { Name = "gate_output_port", Type = "string", DefaultValue = "" },
                            new ParameterDescriptor { Name = "irq_bindings", Type = "string", DefaultValue = "" }
                        },
                        InputPorts = new[]
                        {
                            "oven_target_temp",
                            "oven_current_temp",
                            "heater_command",
                            "door_open"
                        },
                        OutputPorts = new[]
                        {
                            "heater_top_duty",
                            "heater_middle_duty",
                            "heater_bottom_duty",
                            "fan_duty",
                            "error_code"
                        }
                    }
                },
                // ============================================================
                // Control
                // ============================================================
                {
                    "First Order Lag", new ComponentDescriptor
                    {
                        Name = "First Order Lag",
                        Type = "FirstOrderLag",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "time_constant", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "initial_output", Type = "double", DefaultValue = 0.0 }
                        },
                        InputPorts = new[] { "input" },
                        OutputPorts = new[] { "output" }
                    }
                },
                {
                    "Integrator", new ComponentDescriptor
                    {
                        Name = "Integrator",
                        Type = "Integrator",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "initial_output", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "gain", Type = "double", DefaultValue = 1.0 }
                        },
                        InputPorts = new[] { "input", "reset" },
                        OutputPorts = new[] { "output" }
                    }
                },
                {
                    "Low Pass Filter", new ComponentDescriptor
                    {
                        Name = "Low Pass Filter",
                        Type = "LowPassFilter",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "cutoff_frequency", Type = "double", DefaultValue = 10.0 },
                            new ParameterDescriptor { Name = "alpha", Type = "double", DefaultValue = 0.1 },
                            new ParameterDescriptor { Name = "initial_output", Type = "double", DefaultValue = 0.0 }
                        },
                        InputPorts = new[] { "input" },
                        OutputPorts = new[] { "output" }
                    }
                },
                {
                    "Gain", new ComponentDescriptor
                    {
                        Name = "Gain",
                        Type = "Gain",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "gain", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "bias", Type = "double", DefaultValue = 0.0 }
                        },
                        InputPorts = new[] { "input" },
                        OutputPorts = new[] { "output" }
                    }
                },
                {
                    "Sum", new ComponentDescriptor
                    {
                        Name = "Sum",
                        Type = "Sum",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "input_count", Type = "int", DefaultValue = 3 }
                        },
                        InputPorts = new[] { "input_1", "input_2", "input_3" },
                        OutputPorts = new[] { "output" }
                    }
                },
                {
                    "Clamp", new ComponentDescriptor
                    {
                        Name = "Clamp",
                        Type = "Clamp",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "lower", Type = "double", DefaultValue = -1.0 },
                            new ParameterDescriptor { Name = "upper", Type = "double", DefaultValue = 1.0 }
                        },
                        InputPorts = new[] { "input" },
                        OutputPorts = new[] { "output", "active" }
                    }
                },
                {
                    "Rate Limiter", new ComponentDescriptor
                    {
                        Name = "Rate Limiter",
                        Type = "RateLimiter",
                        Category = "Control",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "rising_rate", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "falling_rate", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "initial_output", Type = "double", DefaultValue = 0.0 }
                        },
                        InputPorts = new[] { "input" },
                        OutputPorts = new[] { "output", "saturated" }
                    }
                },
                // ============================================================
                // Mechanical
                // ============================================================
                {
                    "Mechanical Inertia", new ComponentDescriptor
                    {
                        Name = "Mechanical Inertia",
                        Type = "MechanicalInertia",
                        Category = "Mechanical",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "inertia", Type = "double", DefaultValue = 0.01 },
                            new ParameterDescriptor { Name = "viscous_friction", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "initial_speed", Type = "double", DefaultValue = 0.0 }
                        },
                        InputPorts = new[] { "torque_drive", "torque_load" },
                        OutputPorts = new[] { "speed", "speed_rpm", "accel" }
                    }
                },
                // ============================================================
                // Power Electronics
                // ============================================================
                {
                    "PWM 3 Phase", new ComponentDescriptor
                    {
                        Name = "PWM 3 Phase",
                        Type = "PWM3Phase",
                        Category = "Power Electronics",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "amplitude", Type = "double", DefaultValue = 0.9 },
                            new ParameterDescriptor { Name = "frequency", Type = "double", DefaultValue = 50.0 },
                            new ParameterDescriptor { Name = "carrier_frequency", Type = "double", DefaultValue = 10000.0 },
                            new ParameterDescriptor { Name = "common_mode", Type = "bool", DefaultValue = true }
                        },
                        InputPorts = new string[] { },
                        OutputPorts = new[] { "da", "db", "dc", "modulation_index" }
                    }
                },
                // ============================================================
                // Fault Detection
                // ============================================================
                {
                    "Over Current Detector", new ComponentDescriptor
                    {
                        Name = "Over Current Detector",
                        Type = "OverCurrentDetector",
                        Category = "Fault",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "threshold", Type = "double", DefaultValue = 10.0 },
                            new ParameterDescriptor { Name = "hysteresis", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "latch", Type = "bool", DefaultValue = true },
                            new ParameterDescriptor { Name = "initial_tripped", Type = "bool", DefaultValue = false }
                        },
                        InputPorts = new[] { "current", "reset" },
                        OutputPorts = new[] { "tripped", "peak" }
                    }
                },
                {
                    "Recorded Signal", new ComponentDescriptor
                    {
                        Name = "Recorded Signal",
                        Type = "RecordedSignal",
                        Category = "Source",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "psblog_path", Type = "string", DefaultValue = "" },
                            new ParameterDescriptor { Name = "var_name", Type = "string", DefaultValue = "" },
                            new ParameterDescriptor { Name = "loop", Type = "bool", DefaultValue = false },
                            new ParameterDescriptor { Name = "hold_last", Type = "bool", DefaultValue = true }
                        },
                        InputPorts = new string[] { },
                        OutputPorts = new[] { "value" }
                    }
                },
                // ============================================================
                // MCU / Interrupt (Fixed-period ADC, Timer Compare/Capture & EXTI helpers)
                // ============================================================
                {
                    "MCU ADC", new ComponentDescriptor
                    {
                        Name = "MCU ADC",
                        Type = "McuAdc",
                        Category = "MCU / Interrupt",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "sample_period_ms", Type = "double", DefaultValue = 1.0 },
                            new ParameterDescriptor { Name = "bits", Type = "int", DefaultValue = 12 },
                            new ParameterDescriptor { Name = "v_min", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "v_max", Type = "double", DefaultValue = 5.0 },
                            new ParameterDescriptor { Name = "conversion_delay_ms", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "trigger_mode", Type = "string", DefaultValue = "periodic" },
                            new ParameterDescriptor { Name = "ignore_trig_while_busy", Type = "bool", DefaultValue = true },
                            new ParameterDescriptor { Name = "adc_offset_lsb", Type = "int", DefaultValue = 0 }
                        },
                        InputPorts = new[] { "vin", "enable", "trig_in", "eoc_clear" },
                        OutputPorts = new[] { "adc_raw", "adc_volt", "eoc_irq", "eoc_flag", "overrun_flag", "busy", "saturated" }
                    }
                },
                {
                    "MTU TimeBase", new ComponentDescriptor
                    {
                        Name = "MTU TimeBase",
                        Type = "MtuTimeBase",
                        Category = "MCU / Interrupt",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "pclk_hz", Type = "double", DefaultValue = 72000000.0 },
                            new ParameterDescriptor { Name = "prescaler", Type = "int", DefaultValue = 72 },
                            new ParameterDescriptor { Name = "count_mode", Type = "string", DefaultValue = "up" },
                            new ParameterDescriptor { Name = "top_ticks", Type = "int", DefaultValue = 1000 },
                            new ParameterDescriptor { Name = "auto_clear", Type = "bool", DefaultValue = true },
                            new ParameterDescriptor { Name = "rcr", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "trgo_source", Type = "string", DefaultValue = "update" }
                        },
                        InputPorts = new[] { "enable", "clear" },
                        OutputPorts = new[] { "tcnt", "tcnt_norm", "overflow_irq", "valley_irq", "uev_irq", "trgo", "tick_hz" }
                    }
                },
                {
                    "MTU CompareMatch", new ComponentDescriptor
                    {
                        Name = "MTU CompareMatch",
                        Type = "MtuCompareMatch",
                        Category = "MCU / Interrupt",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "tgr_ticks", Type = "int", DefaultValue = 500 },
                            new ParameterDescriptor { Name = "top_ticks", Type = "int", DefaultValue = 1000 },
                            new ParameterDescriptor { Name = "output_action", Type = "string", DefaultValue = "pwm_active_high" },
                            new ParameterDescriptor { Name = "initial_level", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "dead_time_ticks", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "tick_hz", Type = "double", DefaultValue = 1000000.0 },
                            new ParameterDescriptor { Name = "preload_enable", Type = "bool", DefaultValue = false },
                            new ParameterDescriptor { Name = "break_enable", Type = "bool", DefaultValue = false },
                            new ParameterDescriptor { Name = "break_polarity", Type = "string", DefaultValue = "high" },
                            new ParameterDescriptor { Name = "break_idle_state", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "break_comp_idle_state", Type = "int", DefaultValue = 0 }
                        },
                        InputPorts = new[] { "tcnt", "tgr_in", "enable", "bkin", "break_clear", "update_in", "match_clear" },
                        OutputPorts = new[] { "pin_out", "pin_comp_out", "pwm_avg", "match_irq", "match_flag", "match_count", "active_tgr", "shadow_tgr", "break_latched", "break_irq", "trgo" }
                    }
                },
                {
                    "MTU InputCapture", new ComponentDescriptor
                    {
                        Name = "MTU InputCapture",
                        Type = "MtuInputCapture",
                        Category = "MCU / Interrupt",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "edge", Type = "string", DefaultValue = "rising" },
                            new ParameterDescriptor { Name = "threshold", Type = "double", DefaultValue = 0.5 },
                            new ParameterDescriptor { Name = "tick_hz", Type = "double", DefaultValue = 937500.0 },
                            new ParameterDescriptor { Name = "top_ticks", Type = "int", DefaultValue = 65536 },
                            new ParameterDescriptor { Name = "noise_filter_steps", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "timeout_ms", Type = "double", DefaultValue = 0.0 }
                        },
                        InputPorts = new[] { "tcnt", "pin_in", "enable", "overflow_in", "ic_clear" },
                        OutputPorts = new[] { "captured_tcnt", "delta_ticks", "period_ms", "freq_hz", "ic_irq", "ic_flag", "overcapture_flag", "overflow_count", "timeout_flag" }
                    }
                },
                {
                    "MCU ExtIRQ", new ComponentDescriptor
                    {
                        Name = "MCU ExtIRQ",
                        Type = "McuExtIrq",
                        Category = "MCU / Interrupt",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "edge", Type = "string", DefaultValue = "rising" },
                            new ParameterDescriptor { Name = "threshold", Type = "double", DefaultValue = 0.5 },
                            new ParameterDescriptor { Name = "hysteresis", Type = "double", DefaultValue = 0.05 },
                            new ParameterDescriptor { Name = "blanking_ms", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "debounce_ms", Type = "double", DefaultValue = 0.0 },
                            new ParameterDescriptor { Name = "mask_blocks_flag", Type = "bool", DefaultValue = false }
                        },
                        InputPorts = new[] { "pin", "irq_clear", "irq_enable" },
                        OutputPorts = new[] { "irq_pulse", "irq_flag", "pending_flag", "level", "irq_count" }
                    }
                },
                {
                    "MCU SysTick", new ComponentDescriptor
                    {
                        Name = "MCU SysTick",
                        Type = "McuSysTick",
                        Category = "MCU / Interrupt",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "core_clk_hz", Type = "double", DefaultValue = 72000000.0 },
                            new ParameterDescriptor { Name = "reload_ticks", Type = "int", DefaultValue = 72000 },
                            new ParameterDescriptor { Name = "tickint_enable", Type = "bool", DefaultValue = true },
                            new ParameterDescriptor { Name = "clksource", Type = "string", DefaultValue = "core" }
                        },
                        InputPorts = new[] { "enable", "clear" },
                        OutputPorts = new[] { "val", "tick_irq", "elapsed_ms", "tick_count" }
                    }
                },
                {
                    "Advanced Timer 4Ch", new ComponentDescriptor
                    {
                        Name = "Advanced Timer 4Ch",
                        Type = "AdvancedTimer4Ch",
                        Category = "MCU / Interrupt",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "pclk_hz", Type = "double", DefaultValue = 72000000.0 },
                            new ParameterDescriptor { Name = "prescaler", Type = "int", DefaultValue = 72 },
                            new ParameterDescriptor { Name = "count_mode", Type = "string", DefaultValue = "up" },
                            new ParameterDescriptor { Name = "top_ticks", Type = "int", DefaultValue = 1000 },
                            new ParameterDescriptor { Name = "rcr", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "preload_enable", Type = "bool", DefaultValue = true },
                            new ParameterDescriptor { Name = "slave_mode", Type = "string", DefaultValue = "none" },
                            new ParameterDescriptor { Name = "auto_clear_ch", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "ch1_mode", Type = "string", DefaultValue = "pwm" },
                            new ParameterDescriptor { Name = "ch2_mode", Type = "string", DefaultValue = "pwm" },
                            new ParameterDescriptor { Name = "ch3_mode", Type = "string", DefaultValue = "compare_irq" },
                            new ParameterDescriptor { Name = "ch4_mode", Type = "string", DefaultValue = "compare_irq" },
                            new ParameterDescriptor { Name = "ccr1_ticks", Type = "int", DefaultValue = 250 },
                            new ParameterDescriptor { Name = "ccr2_ticks", Type = "int", DefaultValue = 500 },
                            new ParameterDescriptor { Name = "ccr3_ticks", Type = "int", DefaultValue = 750 },
                            new ParameterDescriptor { Name = "ccr4_ticks", Type = "int", DefaultValue = 900 },
                            new ParameterDescriptor { Name = "buffer_ch3_to_ch1", Type = "bool", DefaultValue = false },
                            new ParameterDescriptor { Name = "buffer_ch4_to_ch2", Type = "bool", DefaultValue = false },
                            new ParameterDescriptor { Name = "trgo_source", Type = "string", DefaultValue = "update" }
                        },
                        InputPorts = new[] { "enable", "sync_in", "pin1_in", "pin2_in", "pin3_in", "pin4_in", "ccr1_in", "ccr2_in", "ccr3_in", "ccr4_in" },
                        OutputPorts = new[] { "tcnt", "uev_irq", "overflow_irq", "trgo", "ch1_out", "ch2_out", "ch3_out", "ch4_out", "ch1_irq", "ch2_irq", "ch3_irq", "ch4_irq", "ch1_cap", "ch2_cap", "ch3_cap", "ch4_cap" }
                    }
                },
                {
                    "Complementary PWM 3Ch", new ComponentDescriptor
                    {
                        Name = "Complementary PWM 3Ch",
                        Type = "ComplementaryPwm3Ch",
                        Category = "MCU / Interrupt",
                        Parameters = new List<ParameterDescriptor>
                        {
                            new ParameterDescriptor { Name = "pclk_hz", Type = "double", DefaultValue = 120000000.0 },
                            new ParameterDescriptor { Name = "prescaler", Type = "int", DefaultValue = 1 },
                            new ParameterDescriptor { Name = "count_mode", Type = "string", DefaultValue = "up_down" },
                            new ParameterDescriptor { Name = "top_ticks", Type = "int", DefaultValue = 3000 },
                            new ParameterDescriptor { Name = "dead_time_ticks", Type = "int", DefaultValue = 120 },
                            new ParameterDescriptor { Name = "buffer_transfer", Type = "string", DefaultValue = "valley" },
                            new ParameterDescriptor { Name = "rcr", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "adc_trig_mode", Type = "string", DefaultValue = "uev" },
                            new ParameterDescriptor { Name = "adc_trig_ticks", Type = "int", DefaultValue = 1500 },
                            new ParameterDescriptor { Name = "break_enable", Type = "bool", DefaultValue = true },
                            new ParameterDescriptor { Name = "break_polarity", Type = "string", DefaultValue = "high" },
                            new ParameterDescriptor { Name = "safe_idle_hi", Type = "int", DefaultValue = 0 },
                            new ParameterDescriptor { Name = "safe_idle_lo", Type = "int", DefaultValue = 0 }
                        },
                        InputPorts = new[] { "enable", "u_duty_in", "v_duty_in", "w_duty_in", "bkin", "fault_clear", "clear" },
                        OutputPorts = new[] { "tcnt", "u_hi", "u_lo", "v_hi", "v_lo", "w_hi", "w_lo", "uev_irq", "peak_irq", "valley_irq", "trgo_adc", "fault_latched", "fault_irq", "u_active_duty", "v_active_duty", "w_active_duty" }
                    }
                }
            };
        }
    }
}
