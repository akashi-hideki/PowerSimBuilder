# PowerSimBuilder Technical White Paper

**Version**: 1.20
**Date**: 2026-12-19
**Author**: Hideki Akashi
**Status**: Confidential — For Evaluation Purposes Only

---

## 1. Executive Summary

PowerSimBuilder is a **simulation companion for StaTable**. It enables
embedded engineers to verify state machine designs against physical
models (FMU) on a Windows PC before deploying to MCU hardware.

**Key Value Propositions:**
- **StaTable integration & MCU Subsystem** — design in StaTable, wire MCU peripherals (`McuAdc`, `McuExtIrq`, `McuSysTick`, `Mtu*`) to StaTable ISR ports (`irq_*`), and simulate in PowerSimBuilder
- **Multi-vendor MCU Palette & External Vendor Packs** — built-in profiles for China / Europe / USA MCUs (`STM32`, `GD32`, `NXP`, `TI`, `Infineon`, `Nordic`, `Espressif`, etc.) plus JSON Vendor Pack extensibility
- **Pre-Simulation Validation & Error Diagnostics** — pre-flight warning check for unconnected plot/IRQ ports, plus structured Python traceback parsing and editor line highlighting on failure
- **FMI Cross Check catalog** — 226 models accessible in one click
- **Network access control** — explicit consent dialog before any URL fetch
- **Multi-language** — English / Simplified Chinese (with UTF-8 subprocess I/O and menu-bar project path copy)
- **Apache-2.0 licensed** — commercially usable

**Current Status:** v1.20.0 (2026-12-19).
- Python tests: 537 passed
- C# tests: 867 passed (2 skipped)
- UI E2E: 53 passed (1 skipped)
- RoleSnippet tests: 29 passed
- **Simulation execution: operational** (End-to-end `OvenMcuUnit` MCU Subsystem + `OvenChamber` + `PIDController` + `StepPulseSource` door-open IRQ validated quantitatively: 25.0°C -> 196.9°C heating, door-open IRQ cuts heater duty 1.0 -> 0.0, cools to 52.9°C)

---

## 2. Technical Overview

### 2.1 Architecture

- **UI**: .NET 10 WinForms (Windows-only)
- **FMU parsing**: `fmpy` via Python subprocess
- **Catalog**: JSON-based source list (`catalog_sources.json`)
- **i18n**: JSON resources (`Resources/i18n/en.json`, `zh.json`)

### 2.2 Workflow

1. Design state machine in StaTable and import into an MCU Subsystem tab (`ControllerBox` with auto-generated `irq_*` ISR ports and 3-column Port Selector)
2. Wire MCU peripherals (`McuAdc`, `McuExtIrq`, timers) and plant/FMU models on the canvas
3. Run pre-simulation check, execute simulation with Live Plot Monitor (real-time IRQ/state markers, crosshair cursor, event log), and inspect any errors via `SimulationErrorDialog`

### 2.3 Model Catalog

| Source | Content | License |
|--------|---------|---------|
| FMI Cross Check | 226 models (FMI 1.0/2.0/3.0, multiple tools) | Modelica Association |
| Reference-FMUs | 0 models (zip-only distribution) | Modelica Association |
| Custom GitHub repo | User-specified | varies |

---

## 3. Market Background

[To be written — compare with StaTable's version]

---

## 4. Technical Advantages

| Feature | PowerSimBuilder | Typical Competitor |
|---------|-----------------|-------------------|
| StaTable integration | Native | None |
| FMI catalog | 226 models, one click | Manual download |
| Network consent dialog | Built-in | Varies |
| License | Apache-2.0 | Proprietary |

---

## 5. Intellectual Property

### 5.1 Development Timeline

All commits are timestamped via Git. Public release history:
- v1.5.0: 2026-10-24 — Catalog tab UI
- v1.5.1: 2026-10-24 — catalog_probe + sources
- v1.6.0: 2026-10-25 — Sources dropdown + Release asset

### 5.2 OSS License Compliance

- **No GPL/AGPL in runtime dependencies**
- .NET 10 (MIT), fmpy (BSD-2-Clause)
- Full statement: `docs/ip/OSS_COMPLIANCE.md`

### 5.3 Copyright

- **Author**: Hideki Akashi
- **License**: Apache-2.0

---

## 6. Roadmap

| Phase | Content | Status |
|-------|---------|--------|
| MVP-1.2 | Physics model insertion (FMU) | ✅ |
| MVP-β | Model download helper | ✅ |
| MVP-γ | Catalog tab | ✅ v1.6.0 |
| **MVP-2** | **Simulation execution** | **Under development** |
| MVP-3 | Modelica `.mo` source import | Planned |
| MVP-4 | Subprocess isolation | Planned |

---

## 7. Contact

**Author**: Hideki Akashi
**Repository**: https://github.com/akashi-hideki/PowerSimBuilder
**Email**: akashi.hideki@gmail.com

---

*This document is confidential and provided for evaluation purposes only.*


---

## Interactive Event Scheduling & Live Fault/Signal Injection (v1.20.0)

PowerSimBuilder v1.20.0 extends closed-loop MCU + plant simulation with **deterministic time-scheduled events** (`EventScheduleForm`) and **real-time interactive signal/fault injection** (`LivePlotMonitorForm` -> `LiveEventDispatcher`) during live execution. Engineers can inject hardware signal-source changes (e.g. door switch open/close), software global mode changes (`[VAR]`), and StaTable events (`[SW]`) without recompiling or restarting the simulation, while observing live IRQ logs, state transitions, and both output/input port waveforms (`PlotSignalsForm` `Outputs` / `Inputs` tabs).
