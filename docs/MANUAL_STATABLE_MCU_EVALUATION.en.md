# PowerSimBuilder User Manual & StaTable MCU Software Evaluation Tutorial

> **Purpose**: A complete guide to importing a 7-layer state machine XML designed in StaTable into PowerSimBuilder, coupling it with physical plant models (standard blocks or FMUs), and **quantitatively evaluating control logic, state transitions, transient response, and real-hardware UART logs before flashing firmware to an MCU**.
> **Refreshing Screenshots**: Run `tools\capture_manual_screenshots.ps1` to automatically recapture all 23 screenshots referenced in this manual (`docs/screenshots/manual/`) from the live WinForms UI.

---

## Table of Contents

- [Part 1: Overview and Workflow](#part-1-overview-and-workflow)
- [Part 2: UI Layout Reference](#part-2-ui-layout-reference)
- [Part 3: Hands-On Tutorial — Evaluating StaTable MCU Software](#part-3-hands-on-tutorial--evaluating-statable-mcu-software)
  - [Step 1: Launch & Workspace Check](#step-1-launch--workspace-check)
  - [Step 2: Import StaTable XML](#step-2-import-statable-xml)
  - [Step 3: Select Input / Output Ports (globals)](#step-3-select-input--output-ports-globals)
  - [Step 4: Implement Role Functions (`F_xxx`) & Reuse Snippets](#step-4-implement-role-functions-f_xxx--reuse-snippets)
  - [Step 5: Wire Plant Models on the Design Canvas](#step-5-wire-plant-models-on-the-design-canvas)
  - [Step 6: Configure Controller Box & Control Parameters](#step-6-configure-controller-box--control-parameters)
  - [Step 7: Generate Simulation (`demo_main.py`), Run & Evaluate Waveforms](#step-7-generate-simulation-demo_mainpy-run--evaluate-waveforms)
  - [Step 8: Compare Against Real MCU UART Logs (`.psblog`)](#step-8-compare-against-real-mcu-uart-logs-psblog)
  - [Step 9: Register Reusable Subsystems & Share via Library](#step-9-register-reusable-subsystems--share-via-library)
- [Part 4: CLI Quantitative Evaluation & Troubleshooting](#part-4-cli-quantitative-evaluation--troubleshooting)

---

## Part 1: Overview and Workflow

### 1.1 What You Can Evaluate

In StaTable alone, you can verify C code generation and compilation, but you cannot validate **whether the firmware behaves as specified in closed loop with physical dynamics (temperature, motor speed, current, and safety cutoffs)**. PowerSimBuilder treats the exact same StaTable XML as the **Single Source of Truth**, enabling pre-silicon Python closed-loop verification of software behavior.

```text
StaTable (State Design)
   │  design.xml (e.g., cooking_heater_controller.xml)
   ▼
[1] StaTable Import ──→ Select Ports (globals → I/O ports)
   │                    └→ *_powersim.py (ControllerBox)
   ▼
[2] Python Editor ────→ Implement Role Functions F_xxx inside # STABLE_USER_CODE_START..END
   │                    └→ Reuse verified logic with Role Function Assistant & Role Snippets
   ▼
[3] Design Canvas ────→ Wire Controller Box + physical blocks / FMUs
   │                    └→ Edit Parameters (auto_events / kp, ki / thermal constants, etc.)
   ▼
[4] Create Simulation → Auto-generate demo_main.py → Run
   │                    └→ simulation_signals.png (temperature, duty, current plots)
   ▼
[5] Import Signal Log ─→ Load hardware .psblog (UART log) for waveform comparison & regression
   │
   └─→ [6] Register Subsystem & Subsystem Library (.psbsubsystem) for sharing & hierarchy
```

### 1.2 Prerequisites and Launch

| Item | Requirement | Verification Command / Path |
|---|---|---|
| OS | Windows 10 / 11 | WinForms (.NET 10 LTS) |
| Python | 3.10 or higher (on `PATH`) | `python --version` / `python -m pip install -e .` |
| Build & Launch | Debug / Release | `dotnet build -c Debug` → `.\bin\Debug\net10.0-windows\PowerSimBuilder.exe` |
| Target Demo Project | Cooking oven control | `examples\demos\oven_control_statable.psbproj` |
| Sample StaTable XML | 7-layer cooking heater controller | `C:\dev\StaTable-CookingHeater-Package-v3.4.3\samples\cooking_heater_controller.xml` (bundled copy: `tests\data\scenarios\cooking_heater\cooking_heater_controller.xml`) |
| Sample Hardware Log | PID response UART log | `examples\logs\sample_pid_tuning.psblog` |

---

## Part 2: UI Layout Reference

### 2.1 Main Window

![PowerSimBuilder Main Window](screenshots/manual/01_app_initial.png)

| Region | Control | Primary Functions |
|---|---|---|
| Top Toolbar | `ToolStrip` | `New Project` / `Save` / `Save As...` / `Load` / `Undo` / `Redo` / `Create Simulation` / `Arrange Layout` / **`StaTable Import`** / `Language` / `Edit Parameters` / `Import Signal Log...` / **`Register Subsystem`** / **`Subsystem Library`** |
| Left Pane | Component Palette | Lists standard control, power, motor, thermal, and protection blocks, StaTable `ControllerBox`, and registered subsystems. Drag & drop or double-click to place; manage via `Add` / `Edit` / `Delete`. |
| Center Pane | Design Canvas | Click blue circles (input ports) and green circles (output ports) to wire signals. Right-click components to inspect internals, edit code, or remove blocks. |
| Right Pane | Property Grid | Inspect and edit parameters of the selected component or connection. Also supports FMU integration via `Import Physics Model`. |

---

## Part 3: Hands-On Tutorial — Evaluating StaTable MCU Software

In this tutorial, you will import a 7-layer StaTable XML (`cooking_heater_controller.xml`), wire it in closed loop with a thermal plant (`OvenChamber`), and evaluate the step response to a 200 °C setpoint.

---

### Step 1: Launch & Workspace Check

1. Launch `PowerSimBuilder.exe` (or click **New Project** / press `Ctrl+N` to start on a clean canvas).
2. Confirm that the empty design canvas, standard component palette on the left, and **StaTable Import** on the top toolbar are visible.

![Initial Workbench](screenshots/manual/01_app_initial.png)

---

### Step 2: Import StaTable XML

1. Click **StaTable Import** on the toolbar.
2. Next to **XML File:**, click **[Browse...]** and choose `cooking_heater_controller.xml` (e.g., `C:\dev\StaTable-CookingHeater-Package-v3.4.3\samples\cooking_heater_controller.xml`).
3. Verify the **Preview:** pane displays:
   - Project name, SHA-256 checksum, and state/transition counts across all 7 layers (`DriverInput`, `DriverOutput`, `MwMicrowave`, `MwOven`, `MwGrill`, `MwSteam`, `Application`).
   - Generated Python preview for `CookingHeaterController_powersim.py`.
4. Confirm **[Generate...]** is enabled at the bottom right.

![StaTable XML Import Dialog](screenshots/manual/10_statable_import_dialog.png)

---

### Step 3: Select Input / Output Ports (`globals`)

1. Click **[Generate...]** and choose the output file path (default: `generated\CookingHeaterController_powersim.py`).
2. The **`Select Ports`** dialog opens automatically.
3. Select only the StaTable global variables you want to wire on the canvas as **Input Ports** or **Output Ports**, then click **[OK]**.
   - **Auto-suggest rules**: Signals such as `thermistor_*`, `oven_current_temp`, and `door_open` are suggested as inputs; signals such as `heater_top_duty`, `fan_duty`, and `error_code` are suggested as outputs.
   - *Tip*: You can revisit port selections anytime by **right-clicking `Controller Box` on the canvas → `Select Ports...`** (selections persist in `.psbproj`).

![Select Ports Dialog](screenshots/manual/11_statable_port_selector.png)

---

### Step 4: Implement Role Functions (`F_xxx`) & Reuse Snippets

After confirming ports, **Python Code Editor** opens automatically (later, double-click `Controller Box` on the canvas to reopen it).

![Python Code Editor for Controller Box](screenshots/manual/12_controller_box_python_editor.png)

1. In the left **File Structure (this file)** pane, expand each layer under `CookingHeaterController` (e.g., `MwOven`) and click an unimplemented stub (⚠️) or implemented function (✅) to jump directly to it.
2. **Use `Assist Role...` to Author Non-XML Implementations (Recommended)**:
   When editing a StaTable-generated `*_powersim.py` file, the **`Assist Role...`** button appears at the top right (also accessible via right-click `Assist Role Function...` or left-panel **`+Import C`**).
   - **Relocated / Missing Source Resolution (`Locate XML...` / `Locate C Folder...`)**: Even if the original XML or C source folder moved to another directory or PC, PowerSimBuilder automatically searches nearby folders and lets you re-locate files interactively, caching paths in `.psbrole_paths.json`.
   - **C Stub Detection & Temporary Review Window (`Temp Window on Auto-Convert`)**: Before running **`Convert from C...`** or **`Auto-Fill Core Stubs...`**, toggle the checkbox at the top to send auto-converted output to a temporary review window instead of editing immediately. **Unimplemented C stubs (`c_stub`), functions missing from C (`missing_in_c`), and functions already implemented in Python (`Protected`) are automatically unchecked by default** so existing Python logic is never overwritten accidentally. Inside the temporary window you can compare C vs Python, edit, validate syntax via `ast.parse`, export a standalone temporary `.py` review file, and apply only checked items.
   - **Authoring Helpers When C Is Missing / Unimplemented + Sandbox Testing (`Test Body`)**: Filter the list by layer or keyword, inspect caller transitions (`Called by`) and `<SystemVariables>` types/units from XML, paste C expressions for automatic translation, run single-function sandbox tests with `k=v` overrides (**`Test Body`**) to inspect `self.globals` diffs and unknown-key warnings, and export/import portable **`.psbrole.json` Role Packs** across XML updates.
   - **Optional Gemini AI Generation**: When `GEMINI_API_KEY` and `google-genai` are configured, `auto` / `gemini` mode can synthesize context-aware implementations.
   - Click **[Apply to Editor]** (or **[Apply Checked]** in the temporary review window) to safely insert code inside `# STABLE_USER_CODE_START:<Layer>.<Func>` .. `# STABLE_USER_CODE_END`.

![Role Function Assistant Dialog](screenshots/manual/18_role_function_assistant.png)

![Temporary Conversion Review Window](screenshots/manual/19_role_temp_preview_window.png)

3. For manual fine-tuning, edit between `# STABLE_USER_CODE_START:<Layer>.<Func>` and `# STABLE_USER_CODE_END:<Layer>.<Func>` (contents inside markers are preserved across XML re-imports):

```python
def F_SetTopHeaterDuty(self):
    # STABLE_USER_CODE_START:MwOven.F_SetTopHeaterDuty
    if not self.globals.get("heater_top_on", 0):
        self.globals["heater_top_duty"] = 0
        return 0
    cmd = float(self.inputs.get("heater_command", 0.0))
    self.globals["heater_top_duty"] = int(max(0, min(100, cmd * 100)))
    return 0
    # STABLE_USER_CODE_END:MwOven.F_SetTopHeaterDuty
```

4. For reusable logic (thermistor scaling, duty clamping, overheat cutoffs, etc.), place the caret inside a function, click **Register Snippet**, and insert it into target layers/functions in other projects via **Role Snippets...**.
5. **Free-Plan AI Prompt Assistance (`AI Prompt...`)**: See [Quick Tutorial: Editing Python with Free-Plan AI](TUTORIAL_AI_PROMPT_FREEPLAN.en.md).
   - Click **`AI Prompt...`** on the top-right toolbar (Prompt Lang auto-matches active UI language `en` or `zh`). Double-click **Goal** (or click **`Edit...`**) for multi-line specs, copy the generated prompt into any AI chat tool (including locally/domestically available AI services such as Qwen or DeepSeek, or web-based free plans), then click **`Paste Clipboard & Extract`** so left pane **`2a`** keeps the raw reply while right pane **`2b`** previews only clean AST-verified Python lines to apply via **`Insert at Cursor (Line N)`** or **`Apply Role Block(s)`**.

![Role Snippets Dialog](screenshots/manual/13_role_snippets_dialog.png)

---

### Step 5: Wire Plant Models on the Design Canvas

Drag `Controller Box` and physical plant blocks from the left palette onto the canvas and connect green output ports to blue input ports (completed reference: `examples\demos\oven_control_statable.psbproj`).

| Source (Output) | Target (Input) | Role |
|---|---|---|
| `PID Controller.control` | `Controller Box.heater_command` (or gated control) | PID command (0.0–1.0) |
| `Controller Box.heater_top_duty` | `OvenChamber.heater_top_duty` | Heater PWM output (%) |
| `OvenChamber.oven_current_temp` | `Controller Box.oven_current_temp` | Cavity temperature feedback (°C) |
| `OvenChamber.oven_current_temp` | `PID Controller.measured` | PID feedback (°C) |

![Completed StaTable Closed-Loop Circuit](screenshots/manual/03_demo_canvas.png)

---

### Step 6: Configure Controller Box & Control Parameters

1. Click `Controller Box` on the canvas and click **Edit Parameters** on the toolbar.
2. Verify / configure:
   - **`generated_path`**: Path to `CookingHeaterController_powersim.py` (automatically repaired on load if relocated).
   - **`auto_events`**: `"demo_oven"` (automatically injects heating start events during simulation).
   - **`gate_layer` / `gate_states`**: Set e.g. `"MwOven"` / `"PidHeating"` when evaluating state-machine output gating (leave empty when evaluating pure Role Function control).
3. Adjust `PID Controller` (`kp=0.01`, `ki=0.0001`, `setpoint=200.0`) and `OvenChamber` (`thermal_resistance=0.5`, `thermal_capacity=200`, etc.) as needed.

![Parameters Editor Dialog](screenshots/manual/14_edit_parameters_dialog.png)

---

### Step 7: Generate Simulation (`demo_main.py`), Run & Evaluate Waveforms

1. Click **Create Simulation** on the toolbar.
   - `generated\demo_main.py` is generated and opens in a modeless **Python Code Editor**.
2. Verify **`t_end (s):`** (e.g., `300` seconds to match the oven thermal time constant) and click **[Run]**.
   - During execution, the **Live Simulation Monitor** (`1530 x 680`) opens immediately and streams waveforms every `0.15s` (combining up to 4 signals per graph with 4 independent color-coded scales). Use **`Pause` / `Resume`**, **`Stop Early`**, **`Restart`**, **`Stacked (1/graph)`**, or **`Save PNG...`** anytime; standalone `python demo_main.py` runs also show a `plt.ion()` window with `Pause` / `Stop` (`Space` / `Esc`) controls without popping up a duplicate completion figure.
3. Once status becomes `Completed`, `generated\simulation_signals.png` is automatically saved (accessible via **[Open Folder]**).

![Create Simulation and Completed Run Editor](screenshots/manual/15_create_simulation_editor.png)

4. Open **`simulation_signals.png`** and verify:
   - `oven_current_temp` rises smoothly from 25 °C ambient to the 200 °C target (steady state ≈ 200.68 °C, overshoot ≈ 1.45%, settling time ≈ 64.6 s).
   - `heater_top_duty` shows no runaway or stuck-on behavior caused by fault states or transition errors.

![Simulation Signal Plot](screenshots/manual/16_simulation_waveform_plot.png)

---

### Step 8: Compare Against Real MCU UART Logs (`.psblog`)

You can import `.psblog` (`psblog/v1` UART logs) captured from physical MCU hardware and compare them against simulated signals.

1. Open **Import Signal Log...** from the toolbar/menu and choose a `.psblog` file (e.g., `examples\logs\sample_pid_tuning.psblog`).
2. Review the detected **waveform classifications** (`constant`, `ramp`, `step`, `exponential`, `pwm`, `digital`) and suggested blocks, then click **[Add to Canvas]** to place a `RecordedSignal` block for side-by-side comparison on the simulation plot.

![Import Signal Log Dialog](screenshots/manual/17_psblog_import_dialog.png)

---

### Step 9: Register Reusable Subsystems & Share via Library

Validated control loops (PID speed loops, protected heater drivers, filter + comparator stages, etc.) can be packaged as **reusable subsystems** on the palette and shared across projects.

1. Build the circuit to encapsulate on the canvas (e.g., `examples\demos\pid_closed_loop.psbproj`).

![PID Closed-Loop Canvas](screenshots/manual/04_manual_pid_canvas.png)

2. Click **Register Subsystem** on the toolbar and review detected boundary ports.

![Register Subsystem Dialog (Initial)](screenshots/manual/05_manual_register_dialog.png)

3. Enter **`Name`**, **`Description`**, **`Version`**, and **`Note`**, refine external port names (`External Port`) and units (`Unit`) using **[Shorten Names]** or inline editing, and click **[Register]**.

![Register Subsystem Dialog (Configured)](screenshots/manual/06_manual_register_filled.png)

4. The left palette and `[Editing Subsystem: ...]` header update immediately without clearing your project's unsaved `IsModified` dirty flag.

![Main Window After Registration](screenshots/manual/07_manual_palette_updated.png)

5. Open **Subsystem Library** on the toolbar to inspect registered subsystems, versions, port/parameter counts, and nested dependencies, or run **[Place on Canvas]**, **[Open Internal...]**, **[Export .psbsubsystem...]**, and **[Import .psbsubsystem...]**.

![Subsystem Library Dialog](screenshots/manual/08_manual_subsystem_library.png)

6. Use **[Place on Canvas]** to embed the subsystem hierarchically in higher-level designs and tune externalized parameters per instance.

![Subsystem Placed on Parent Canvas](screenshots/manual/09_manual_subsystem_on_canvas.png)

> 💡 To inspect or override a single standard component's Python implementation directly, right-click it on the canvas and select `Edit Python Code`.
> ![Python Code Editor (Single Component)](screenshots/manual/02_python_editor.png)

---

### Step 10 (v1.18.0): Per-Project Simulation History Reproduction & Portable ZIP Export

1. **Per-Project Folders**: Each project stores its own `generated/demo_main.py`, localized `*_powersim.py`, `user_components/`, `simulation_signals.png`, `run_manifest.json`, and `runs/` history snapshots under `<ProjectDir>/<ProjectName>/` (sample projects under `examples/` shadow into `%USERPROFILE%\Documents\PowerSimBuilder\workspace\projects\_samples\<ProjectName>\`), preventing cross-project overwrites.
2. **Preserve Edits & Browse History**: Clicking **Create Simulation** reuses your saved `demo_main.py` when the canvas is unchanged. Watch waveforms stream in real time inside **Live Simulation Monitor** (`Pause` / `Resume`, `Stop Early`, `Restart`, `Save PNG...`), then open toolbar **Simulation Archive -> Run History & Reproduce...** to inspect past runs, preview `simulation_signals.png`, and click **Reproduce / Open Selected** to restore and re-run any prior snapshot.

![Live Simulation Monitor](screenshots/manual/22_live_plot_monitor.png)

![Project Simulation History and Reproduce Dialog](screenshots/manual/23_simulation_history_dialog.png)

3. **Export Standalone ZIP**: Click **Export Simulation ZIP...** in the bottom-left bar of `PythonEditorForm` (or via **Simulation Archive**) to bundle `demo_main.py`, localized controllers, `python_runtime`, plots, and `run_simulation.bat` into a portable `.zip` runnable anywhere with `python generated/demo_main.py`.

---

### Step 11 (v1.19.0): Interactive Signal Selection, Graph Presets & Canvas Identification

1. **Canvas Plot Badges & Wire Highlighting**: Enabled signals automatically appear on the Canvas with color-matched port rings, wire halos, and `G1#1` / `R1` / `#1` badges so you can trace waveform colors back to blocks at a glance.

![Canvas with Plot Signal Badges](screenshots/manual/20_plot_signals_canvas_badges.png)

2. **Plot Signals & Graph Settings Dialog**: Inside **Create Simulation -> Plot Signals...** (or **Simulation Archive -> Plot Signals...**), check/uncheck outputs or inputs (`Include Input Ports`), reorder traces (`Move Up`/`Down`), set custom `Y Min`/`Y Max` bounds, pick `Layout` (`multiaxis`, `stacked`, `overlay`), adjust `Max/Graph` and `Balance`, toggle `Grid`/`Start Maximized`, or apply/save JSON display presets (`plot_presets.json`). Selecting any row live-highlights and scrolls the matching block/port/wire on the underlying Canvas.

![Select Plot Signals and Graph Settings Dialog](screenshots/manual/21_plot_signals_dialog.png)

3. **Direct Canvas Right-Click Toggle**: Right-click any wire, port circle, or component block on the Canvas and choose **Plot Signal: \<comp\>.\<port\>** (or **Plot Signals -> \<port\>**) to toggle plotted waveforms without opening a dialog; changes sync immediately to the Canvas badges, `.psbproj` (`plotSignals` / `plotSettings`), and `demo_main.py`.

---

### Step 12: Guided MCU / TIM & Interrupt Wizard, Vendor Packs & Slow-Motion Demo

1. **Systematic Navigation (`MenuStrip` + 1-Row Toolbar + Left Palette)**:
   - Use the top menu bar (`File`, `Edit`, `Controller`, `Subsystems`, `Simulation`, `Language`) and the single-row quick toolbar for everyday actions. **Subsystem Library** now sits in the left Component Palette footer (with `.psbsubsystem`/`.zip` package import/export).
2. **Contextual 5-Step MCU / TIM & Interrupt Wizard**:
   - Open the wizard right where MCU context lives: inside **StaTable Import -> `MCU / TIM & IRQ...`**, by right-clicking a `ControllerBox` on the Canvas -> **MCU / TIM & Interrupt Assistant...**, or inside `PythonEditorForm` (`btnMcuAssistant`).
   - Walk through **Steps 1–5**:
     1. **MCU & SDK**: Choose a built-in ARM Cortex-M profile (`STM32` / `GD32` / `AT32` / `APM32`), or load external `.json`/`.zip` vendor packs via **`Import Vendor Pack (.json/.zip)...`** (see [MCU Vendor Pack Spec](SPEC_MCU_VENDOR_PACK.en.md)).
     2. **Use Case**: Pick `Compare / PWM`, `Input Capture`, `Fixed-Period ADC`, **`TIM TRGO -> ADC Synchronous Trigger + RCR`**, `External IRQ`, or `SysTick / OS Tick`.
     3. **Timing & Pins**: Configure `PCLK`, `Prescaler`, `TOP/ARR`, `TGR/CCR`, Repetition Counter (`rcr`), `trgo_source`, `break_enable` (`BKIN` fault latch), or `McuSysTick` interval.
     4. **StaTable IRQ / Custom Python & AI**: Bind timer/ADC/fault interrupts (`irq_*`) to `ControllerBox` globals, or generate custom peripheral/AI logic when specialized hardware behavior is needed.
     5. **Review & Apply**: Click finish/attach so importing or updating the `ControllerBox` automatically places and wires `MtuTimeBase`, `MtuCompareMatch`, `McuAdc` (`ext_trigger`), `McuSysTick`, or `McuExtIrq` on the Canvas.
3. **Slow-Motion Automated GUI Walkthrough**:
   - Run `.\tools\run_slow_demo.ps1` (adjust speed with `-StepDelayMs 2000`) to watch the entire MenuBar -> StaTable XML -> `GD32F303` / `TIM TRGO -> ADC` + `RCR=1` Wizard -> Code Generation -> Auto-Wired Canvas flow execute slowly step by step.

---

## Part 4: CLI Quantitative Evaluation & Troubleshooting

### 4.1 CLI Evaluation & Screenshot Regeneration Commands

```powershell
# 1. Quantitative evaluation of StaTable oven demo (ss, ovs%, settle)
python tools\verify_statable_psbproj.py examples\demos\oven_control_statable.psbproj

# 2. Multi-gain PID comparison
python tools\verify_pid.py

# 3. Subsystem quantitative scorecard (10 patterns)
python tests\test_subsystem_quantitative_eval.py --json tmp\quant_scorecard.json
python -m pytest tests\test_subsystem_quantitative_eval.py -v -s

# 3b. AI Prompt Assistant Free-Plan verification
python -m pytest tests\test_ai_prompt_assistant.py -v

# 4. Recapture all 23 manual screenshots (01..23) via FlaUI E2E tests
.\tools\capture_manual_screenshots.ps1

# 5. Run MCU peripheral tests + slow-motion live walkthrough demo
python -m pytest tests\test_mcu_peripherals.py -v
.\tools\run_slow_demo.ps1 -StepDelayMs 1300
```

### 4.2 Common Issues & Fixes

| Symptom | Likely Cause | Resolution |
|---|---|---|
| **Create Simulation** stays disabled | Python is not on `PATH` | Verify `python --version` and `python -m pip install -e .`, then restart the app |
| Role function edits have no effect | StaTable XML transition `action` is empty | Bind `F_xxx()` in the XML transition action or invoke it explicitly inside `update()` |
| `AttributeError: has no build_runtime()` | Stale `generated_path` after moving folders | Reload `.psbproj` (auto-repaired) or set a valid `*_powersim.py` in `Edit Parameters` |
| Nested subsystem raises `ImportError` | `user_components/` outside `PYTHONPATH` | Run from the project root directory (Phase 4 generated code resolves paths automatically) |
| Plot window hangs headless test runs | Interactive matplotlib backend waiting | `PythonExecutor` forces `MPLBACKEND=Agg` and saves `simulation_signals.png` non-interactively |

## 5. v1.20 Additions (MCU Subsystem, Pre-Flight Check & Error Diagnostics)

1. **MCU Subsystem Tab & 3-Column Port Selector (`PortSelectorDialog`)**
   - Open an MCU tab via `MCU Subsystem` -> `New MCU Subsystem Tab...` and import StaTable XML directly via the `StaTable...` banner button.
   - Ports are organized into **`Data Inputs | IRQ Inputs | Outputs`** with keyword search (`irq_*` is strictly Input-only). Right-click any placed `ControllerBox` -> `Select Ports...` to reconfigure ports at any time with automatic stale-wire cleanup.
2. **Pre-Simulation Warning Check (`PreSimulationValidator`)**
   - Before generating/running a simulation, unconnected plot targets, unconnected `irq_*` inputs, isolated blocks, and missing StaTable paths are reported in `PreSimulationWarningDialog` (silent when 0 warnings).
3. **Simulation Error Diagnostics (`SimulationErrorDialog`)**
   - On non-zero Python exit (e.g. `exit 1`), UTF-8 stderr tracebacks are parsed into file, line, function, exception summary, and call stack, with automatic editor line highlighting and port-mismatch hints.
4. **Menu-Bar Project Name & Copy Full Path**
   - The right side of the top menu bar displays the active project name and a one-click **`Copy Full Path`** button (localized in English and Simplified Chinese).


---

## Event Schedule, Live Interactive Events & Plot Signals 2-Tab Layout (v1.20.0)

### 1. Event Schedule (`Simulation -> Event Schedule...` or `PythonEditorForm` bottom bar)
- Drag pins horizontally on the `[0 .. t_end]` graphical timeline to adjust trigger times, or double-click to add a new event.
- Unified 5-column table (`On | Live Btn | Time (s) | Event Source / Target | Value`) with prefix-match ComboBoxes for:
  - **Hardware signal sources / ports** (e.g. `Door Open Switch.value`, `OvenMcuUnit.door_pin`)
  - **Software globals** (e.g. `[VAR] stage_mode`, `[VAR] oven_target_temp`)
  - **StaTable events** (e.g. `[SW] DriverInput:DOOR_OPEN`)
- Rows with `Live Btn` checked automatically appear as clickable buttons in the Live Simulation Monitor's `Live Event:` bar.

### 2. Live Simulation Monitor Interactive Triggers
- Click any generated `Live Event:` button or use the prefix-match `Trigger` ComboBox during a live run to inject signal/event overrides without restarting.
- Overriding a signal source (e.g. `Door Open Switch.value`) updates both the plotted waveform and downstream connected ports (`OvenMcuUnit.door_pin` -> `DOOR_OPEN` / `DOOR_CLOSE` -> heater duty).
- The `IRQ Log` pane is visible on startup and records `[LIVE]` / `[SCHED]` commands, IRQs, and StaTable state transitions in real time.

### 3. Plot Signals `Outputs` / `Inputs` Tabs
- **Plot Signals...** separates selectable signals into `Outputs (on/total)` and `Inputs (on/total)` tabs for clear inspection and selection of both output and input ports.

### 4. McuVendorPackStudio (Windows EXE & Linux Python Package)
- Includes 5 model-specific Python/YAML generators (`McuAdc`, `MtuCompareMatch`, `MtuInputCapture`, `McuExtIrq`, `McuSysTick`), multi-device bundling, and a Python-editor-first UI with `-`/`+` gutter folding, indent guides, `Test Run`, and `AI Prompt`.
