# Tutorial: Building & Verifying an MCU Subsystem (StaTable + ADC / External IRQ)

This tutorial walks through building MCU firmware + internal peripherals (StaTable state machine + ADC / Timer / ExtIRQ / MTU) inside an **MCU Subsystem Tab**, then running full plant + MCU simulation.

---

## 1. Try the Ready-to-Run Sample
1. Open `examples/demos/oven_control_mcu_adc_irq.psbproj`.
2. Signal flow:
   - **`Door Open Switch`** (`Step / Pulse`, `step_time_s = 100.0`, `0 -> 1`) -> **`MCU ExtIRQ.pin`** (`threshold = 0.5`, `edge = rising`)
   - **`MCU ExtIRQ.irq_pulse`** -> **`Controller Box.irq_ext`** (`irq_ext->MwOven:OV_STOP:direct`)
   - **`MCU ADC`** (`sample_period_ms = 50.0`): `OvenChamber.oven_current_temp` -> `vin`, `eoc_irq` -> `Controller Box.irq_eoc`
3. Click **`Create Simulation` -> `Run`**.
4. In the Live Plot Monitor:
   - `t = 0..100 s`: `MwOven` heats in `PidHeating`.
   - `t = 100.0 s`: `Door Open Switch` triggers `MCU ExtIRQ`; vertical dashed **IRQ / STATE markers** and the bottom **event log** show `irq_ext -> MwOven:OV_STOP` and `MwOven: PidHeating -> OvIdle`, dropping `heater_top_duty` immediately to `0`.

---

## 2. Build an MCU Subsystem from Scratch in the GUI
1. Click **`MCU Subsystem` -> `New MCU Subsystem Tab...`** (the Left Palette automatically switches to **`MCU Peripherals`**).
2. Click **`StaTable Import`** in the top banner, pick your StaTable XML, and choose ports in `PortSelectorDialog` to place `Controller Box` directly on the tab.
3. Drag peripherals (`MCU ADC`, `MCU ExtIRQ`, `MTU`, etc.) from **`MCU Peripherals`** (or use **`Peripheral / TIM / MTU Wizard...`**).
4. Right-click `Controller Box` -> **`Connect Peripheral IRQ -> ISR...`**, pick the peripheral IRQ output and StaTable **Layer / Event** from the dropdowns, and click **`Connect & Bind IRQ`**.
5. *(Optional standalone test)* Click **`Add Test Inputs`** in the top banner to attach `Step / Pulse` test sources to unconnected `ExtIRQ.pin` / `ADC.vin` ports and run standalone simulation.
6. Click **`Register Subsystem`** to place the MCU as a single block on the Main Project canvas alongside plant models. Double-click it anytime to reopen its internal tab.

---

## 3. v1.20+ Verification & Diagnostics
- **3-Column Port Selector & Right-Click Reconfiguration**: Right-click any placed `Controller Box` -> **`Select Ports...`** to adjust `Data Inputs | IRQ Inputs | Outputs` with keyword search; stale wires referencing removed ports are cleaned up automatically.
- **Pre-Simulation Warning Check**: Before generating/running a simulation, PowerSimBuilder checks for unconnected plot signals, unconnected `irq_*` inputs, isolated blocks, and missing StaTable files, showing a warning dialog only when issues are found.
- **Simulation Error Diagnostics (`SimulationErrorDialog`)**: On non-zero exit (e.g. `exit 1`), Python tracebacks are parsed into a summary, call stack, and full log, while automatically highlighting the failing line in the Python editor.
- **Menu-Bar Project Path & Copy Full Path**: Click the project name or **`Copy Full Path`** on the right side of the top menu bar to copy the current `.psbproj` full path to the clipboard (localized in English & Simplified Chinese).
