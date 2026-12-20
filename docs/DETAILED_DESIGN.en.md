# PowerSimBuilder Detailed Design Specification (v1.17.0)

> **Target Version**: PowerSimBuilder v1.17.0 (`.NET 10 WinForms x64` + `Python 3.10+`)
> **Related Manuals**: [User Manual (EN)](MANUAL_STATABLE_MCU_EVALUATION.en.md) · [用户手册 (ZH)](MANUAL_STATABLE_MCU_EVALUATION.zh.md) · [Architecture Overview](ARCHITECTURE.md) · [MCU Vendor Pack Spec (EN)](SPEC_MCU_VENDOR_PACK.en.md)

---

## 1. System Overview & Design Principles

PowerSimBuilder is a closed-loop hardware/software co-simulation companion for [StaTable](https://github.com/akashi-hideki/StaTable). It bridges three domains:
1. **Discrete Control Logic**: 7-layer state machine controllers imported from StaTable XML (`*_powersim.py`), augmented with user-editable Role Functions inside `# STABLE_USER_CODE_START..END`.
2. **Physical Plant Dynamics**: Standard Python plant blocks (`python_runtime.components`), Co-Simulation FMUs (`PhysicsConnectionDialog`), and recorded MCU UART logs (`.psblog`).
3. **Reusable Hierarchical Subsystems**: Canvas circuits compiled into parameterized Python components under `user_components/<Name>/` and distributed via `.psbsubsystem` packages.

Design constraints enforced across the codebase:
- **Single Source of Truth**: StaTable XML defines layer state tables, events, `SystemVariables`, and Role Function declarations; non-XML Role Function bodies stay cleanly fenced inside `# STABLE_USER_CODE_START:<Layer>.<Func>` .. `# STABLE_USER_CODE_END:<Layer>.<Func>`.
- **Zero Destructive Overwrites**: Temporary conversions (C-to-Python or heuristic) default to reviewing in `RoleTempPreviewForm` (`apply_default=False` for `c_stub`, `missing_in_c`, and already-implemented `protected` Python functions).
- **Atomic Staging & Validation**: Python code generators and exporters validate identifiers (excluding Python keywords) and syntax (`ast.parse`) in staging directories before touching target files.

---

## 2. Layered Software Architecture

| Layer | Directory / Assembly | Key Types / Files | Responsibilities |
|---|---|---|---|
| **Desktop UI** | `CanvasForm/` | `MainForm` (`menuStripMain` + `toolStrip1`), `DesignCanvas`, `ComponentControl`, `ComponentPalette` (`subsystemLibraryButton`), `ParametersEditorForm`, `SubsystemLibraryForm`, `ProjectArchive`, `ProjectFileV2` | Systematic `File/Edit/Controller/Subsystems/Simulation/Language` menu, grouped quick-access toolbar, palette library footer, schematic editing, `.psbproj` persistence |
| **Editors & Wizards** | `ComponentEdit/` | `PythonEditorForm`, `PythonEditorForm.Physics`, `EditPanel`, `RegisterSubsystemDialog`, `SubsystemPackageDialogs`, `PhysicsConnectionDialog`, `McuInterruptAssistantForm`, `RoleFunctionAssistantForm`, `RoleTempPreviewForm`, `AiPromptAssistantForm` | Scintilla5 Python editing, physics FMU binding, subsystem `.psbsubsystem`/`.zip` packaging, 5-step MCU/TIM & Interrupt Wizard, Role Function authoring & AI assistant |
| **StaTable Bridge** | `StaTableIntegration/` | `StaTableProjectReader`, `StaTableImportForm`, `StaTableCodeGenerator`, `NCalcToPythonConverter`, `ControllerBoxDescriptorBuilder`, `PortSelectorDialog` | XML ingestion, NCalc condition/action translation, I/O port selection, `*_powersim.py` synthesis |
| **Parts & Packaging** | `parts/` | `SubsystemExporter`, `SubsystemComponentScanner`, `PsblogImportForm` | C#–Python CLI bridges for subsystem export/import/scanning and `.psblog` ingestion |
| **Simulation Engine** | `SimulationGenerate/` | `PythonSimulationMainBuilder`, `PythonExecutor`, `LivePlotMonitorForm`, `PsblogParser`, `PsblogTraceDto` | Builds `demo_main.py`, streams live waveforms (`PSB_LIVE:`) & `PSB_CONTROL_FILE` pause/stop control, parses UART signal logs |
| **CLI Tools & AI** | `tools/` | `export_subsystem.py`, `package_subsystem.py`, `role_function_assistant.py`, `ai_prompt_assistant.py`, `gemini_subsystem_assistant.py`, `check_known_traps.py`, `verify_all.ps1` | Standalone compilers, C scanner/converter, sandbox runner, Gemini API integrations, regression verification |

---

## 3. StaTable Integration & Non-XML Role Function Assistant (Phases 1–3)

Because StaTable XML files (`<SharedLibraries><RoleFunctionLibrary>`) declare Role Function metadata (`name`, `namespace`, `title`, `description`) without storing C/Python function bodies, PowerSimBuilder provides a dedicated three-phase authoring and C-migration subsystem around `tools/role_function_assistant.py`, `RoleFunctionAssistantForm`, and `RoleTempPreviewForm`.

### 3.1 Controller Contract & Preservation Boundaries
- `StaTableCodeGenerator.GenerateToFile()` preserves existing implementations inside `# STABLE_USER_CODE_START:<Layer>.<Func>` .. `# STABLE_USER_CODE_END` when regenerating from an updated XML.
- `PythonEditorForm` exposes **`Assist Role...`** (`btnRoleAssistant`), context menu **`Assist Role Function...`**, and left-panel **`+Import C`** (`EditPanel.ImportCRequested` -> `HandleImportCRequested()`) whenever `# STABLE_USER_CODE_START` markers exist.

### 3.2 Phase 1 — Source Relocation Resolution & C Stub Detection
1. **Multi-Stage Discovery (`discover_xml_path_info`, `discover_c_sources`)**:
   - Handles moved/relocated project trees where docstring `Source file:` or cached C directories no longer exist at the original path.
   - Search order for XML: `--xml` override -> recorded path (`status="found"`) -> `.psbrole_paths.json` cache -> bounded relative search (`code_file` parents, `tests/data/scenarios/`, `examples/`, sibling `StaTable*/samples/` -> `status="relocated"`).
   - Search order for C/H sources: `--c-dir` / `--c-file` -> saved `c_dirs` -> `xml` sibling (`src/`, `role/`, `include/`, `common/`) -> `code_file` local C directories, skipping build/temp folders (`bin`, `obj`, `.git`, `tmp`, etc.).
   - Explicit user re-selection via **[Locate XML...]** / **[Locate C Folder...]** passes `--save-paths` to persist paths in `.psbrole_paths.json` keyed per controller file stem.
2. **C Function Extraction & Stub Classification (`extract_c_functions_from_file`, `classify_c_body`)**:
   - Uses brace-balanced C scanning (`_extract_balanced_brace_block`) ignoring comments and string literals, supporting `/* STABLE_USER_CODE_START:Layer.Func */` blocks, C function definitions (`int F_xxx(...) { ... }`, `int Layer_xxx(...) { ... }`), and `.h` prototypes.
   - Classifies every entry cleanly:
     - `c_implemented`: non-trivial C statements found (eligible for conversion).
     - `c_stub`: header prototype only (`is_prototype=True`), empty `{ }`, only `return 0;`/`return;`/`return true|false;`, or only `(void)ctx;` / `UNUSED(...)` / `TODO` comments.
     - `missing_in_c`: declared in `*_powersim.py` / XML, not found in scanned C sources.
   - Exposed via `--scan-c` JSON and visualized in `RoleFunctionAssistantForm`'s Source Status Bar and `C` column (`c_impl` / `c_stub` / `missing`).

### 3.3 Phase 2 — Selectable Temporary Conversion Review Window
- Controlled by checkbox **`Temp Window on Auto-Convert`** (`_chkUseTempWindow`, default `true`) in `RoleFunctionAssistantForm`, plus explicit **`Temp Window...`** (`btnOpenTempSingle`) for single-item inspection.
- CLI command `--batch-convert-c` outputs staged `TempConversionItem` descriptors with strict protection flags:
  - `c_convert` (`apply_default=true`): `c_status == "c_implemented"`, `syntax_ok == true`, and Python side is currently a stub.
  - `c_protected` (`apply_default=false`): Python body already implemented (`protected=true`); never overwritten automatically unless `--include-protected` or manually checked by the user.
  - `c_stub_skipped` / `missing_in_c` (`apply_default=false`): skipped by default (optional `--fallback-heuristic` supplies offline drafts still marked unchecked for review).
- `RoleTempPreviewForm` presents:
  - Left checkable `ListView` (`Apply | Function | Layer | Source | Py`) + **`Check Safe Defaults`** / **`Uncheck All`**.
  - Top/bottom horizontal split showing **Original C / Existing Python** (read-only) vs **Temporary Converted Python** (editable with `ast.parse` validation via `--validate-batch`).
  - **`Save Temp .py...`** (`BuildTempPyFileText` / `--write-temp`, escaping backslashes in headers cleanly) to export a syntax-valid standalone preview script without mutating the editor.
  - **`Apply Checked (N)`** to commit only checked, syntax-valid bodies back into `PythonEditorForm`.

### 3.4 Phase 3 — Enhanced C-to-Python, Context, Sandbox Test & `.psbrole.json` Packs
- **Enhanced C Converter (`convert_c_snippet_to_python`)**:
  - Strips C type casts (`(uint8_t)`, `(float)`, etc.) and integer literal suffixes (`100U`, `0UL`).
  - Converts recursive/parenthesized C ternaries (`cond ? a : b` -> `(a if cond else b)`), `MIN`/`MAX`/`ABS`/`CLAMP`, `ctx->data.x++`/`--`, compound arithmetic/bitwise ops (`+=`, `-=`, `*=`, `/=`, `&=`, `|=`), and annotates unsupported control blocks (`for`, `switch`, preprocessor lines) with `# [C-REVIEW]`.
- **Rich XML Context & Navigation**:
  - `parse_xml_metadata()` indexes `<GlobalDefinitions><SystemVariables>` (`type`, `unit`, `default_value`, `description` in `var_meta`) and per-function caller transitions (`called_by`).
  - `RoleFunctionAssistantForm` provides keyword search (`_txtSearchRole`), layer dropdown (`_cmbLayerFilter`), completion counter (`Py Impl` / `C Impl`), `Called by:` summary, and variable type/unit inspection on global selection.
- **Single-Function Sandbox Test (`--test-func`, `Test Body`)**:
  - `test_role_function_body()` executes an isolated `_SandboxController` initialized with `GLOBAL_VARIABLES` defaults + user `k=v` overrides (`_txtTestInputs`), reporting syntax/runtime status, `return_value`, `changed_globals` (`before -> after`), and AST-detected `undefined_globals` typos. Available in both `RoleFunctionAssistantForm` and `RoleTempPreviewForm`.
- **Portable Role Packs (`.psbrole.json`)**:
  - `--export-pack` saves all `implemented` Role Function bodies in `"psbrole/v1"` JSON; `--import-pack` stages them into `RoleTempPreviewForm` while protecting existing implementations.

### 3.5 AI Prompt Assistant (`AiPromptAssistantForm`, `tools/ai_prompt_assistant.py` — v1.16.0)
- **Free-Plan Hybrid Workflow**: Generates compact prompts offline for clipboard copy into **any AI chat tool** (including locally/domestically available AI services such as Qwen or DeepSeek, as well as web-based free plans), AND optional `GEMINI_API_KEY` direct execution with automatic rate-limit/missing-key fallback where available.
- **Context Slimming & Auto Language**: Automatically selects `en` / `zh` from `I18n.CurrentLanguage`, slims files >120 lines to headers + ports/globals + caret window, attaches the last `PythonExecutor` `stderr` traceback (`debug_error`), and includes a 1-line Goal summary / double-click multi-line Goal modal (`Ctrl+Enter` confirm).
- **Side-by-Side Extraction (`2a` -> `2b`)**: Left pane stores the raw chat reply; right pane (`_txtExtracted`) displays clean Python lines extracted from `# STABLE_USER_CODE_START..END`, `# === PSB_APPLY_START..END ===`, or fenced blocks with `ast.parse` syntax checking and explicit Step 3 destination labels (`Insert at Cursor (Line N)` / `Apply Role Block(s)` / `Temp Review Window...`).

---

## 4. Reusable & Hierarchical Subsystems (Phases 1–4)

| Capability | Components Involved | Design Contract |
|---|---|---|
| **Parameter Externalization & Disambiguation** | `export_subsystem.py`, `PythonSimulationMainBuilder.cs` | Internal parameters are promoted to `self.parameters`; duplicate names across instances are disambiguated as `<Instance>.<Param>` and synchronized into internal components before every `update()` step. |
| **Port Mapping & Metadata** | `RegisterSubsystemDialog.cs`, `SubsystemExporter.cs`, `export_subsystem.py` (`--inspect-ports`, `--port-map`), `SubsystemComponentScanner.cs` | Internal `Instance.Port` signals map to custom external port names (`External Port`), units, and descriptions serialized into `subsystem.yaml` (`port_metadata`) and displayed in palette/canvas tooltips. |
| **Safety, Atomic Export & Dirty-State Protection** | `export_subsystem.py`, `RegisterSubsystemDialog.cs`, `MainForm.cs` | Rejects invalid identifiers and Python `keyword.kwlist` names; emits warnings on algebraic cycles in topological sort; validates output via `ast.parse` in a staging directory before replacing target folder; temporary `.psbproj` save during registration preserves `DesignCanvas.IsModified` and refreshes existing palette entries cleanly. |
| **Internal Editing & Versioning** | `export_subsystem.py` (`--version`, `--bump`, `--changelog`, `--restore-version`), `ComponentPalette.cs`, `DesignCanvas.cs` | Persists `source_project.psbproj`, `port_map.json`, `versions/vX.Y.Z/`, and `version_history` in `subsystem.yaml`; supports `Open Internal...`, `Re-register Subsystem...`, and `Version History...`. |
| **Hierarchical Nesting & `.psbsubsystem` Sharing** | `export_subsystem.py`, `package_subsystem.py`, `SubsystemLibraryForm`, `PythonSimulationMainBuilder.cs` | Child subsystems import via `from user_components.<Name>.subsystem import <Name>` with direct and transitive cycle rejection and recorded `dependencies` in `subsystem.yaml`. `tools/package_subsystem.py` exports `.psbsubsystem` ZIP packages bundling transitive `dependencies/` and imports them cleanly into target projects. |
| **Optional AI Assist** | `tools/gemini_subsystem_assistant.py`, `tools/role_function_assistant.py` | Uses `google-genai` Interactions API (`model="gemini-4-hydrogen"`, structured JSON schema, `store=False`) when `GEMINI_API_KEY` is configured; gracefully falls back to offline heuristics when unavailable. |

---

## 5. Simulation Generation, Physics FMU & Signal Log Flows

1. **Simulation Codegen (`PythonSimulationMainBuilder`)**:
   - Generates `demo_main.py` instantiating components, subsystems (`user_components.<Name>.subsystem`), and StaTable `ControllerBox` (`input_globals` / `output_globals`).
   - Resolves dotted subsystem port names safely without naive `.split('.')` corruption on external/internal port mappings.
   - Auto-repairs relocated `generated_path` references on `.psbproj` load.
2. **Process Execution & Live Plotting (`PythonExecutor`, `LivePlotMonitorForm`, `python_runtime.live_plot` — v1.17.0 / v1.18.0)**:
   - Supports **Method B (C# Real-Time Monitor, default ON)**: throttled `PSB_LIVE:` stdout telemetry (`0.15s`) feeds `LivePlotMonitorForm` (`1530 x 680`, 4 signals per graph with Left/Right independent color-coded Y-axes, toggleable `Stacked (1/graph)`), even when `SilentMode = true` (`!ForceHeadlessBackend`).
   - Supports **Method A (Matplotlib `plt.ion()`, standalone or editor context-menu opt-in)**: renders a `17.2`-inch wide 4-in-1 multi-axis live window with interactive `Pause`/`Stop` buttons (`Space` / `q` / `Esc`) and instant `close_event` abort.
   - `PythonExecutor.ResolvePlotEnvironment` enables `MPLBACKEND=Agg` / `PSB_LIVE_STREAM=1` / `PSB_SUPPRESS_FINAL_SHOW=1` only when the target script uses `LivePlotSession` / `PSB_LIVE:` (or `ForceHeadlessBackend = true`), allowing legacy or custom `plt.show()` scripts to open standard Matplotlib plot windows normally.
   - Mid-run Pause/Resume & graceful Stop communicate via `PSB_CONTROL_FILE` (`pause` / `run` / `stop`), while `LivePlotSession.finish()` flushes the final step so short runs always render full curves and `_monitorDismissedThisRun` / `_isClosing` guards prevent closed windows from reopening. `BtnOpenFolder_Click` uses `UseShellExecute = true` for .NET 10 compatibility.
3. **Interactive Plot Signal Selection, Graph Presets & Canvas Highlights (`PlotSignalsForm`, `PlotPresetStore`, `DesignCanvas`, `ComponentControl` — v1.19.0)**:
   - `PlotSignalCatalog` discovers wired and unwired ports across canvas components, deduplicates branching output wires (`BuildAutoSignals`), synchronizes `signals` and `global_settings` (`ReplacePlotConfigInScript` / `ParsePlotSettingsFromScript`) including `'ylim': (yMin, yMax)` and `section`, and computes balanced or unbalanced multi-axis grouping (`ComputeSplitSizes`).
   - `PlotSignalsForm` exposes signal toggles, ordering, `Y Min`/`Y Max`, `layout` (`multiaxis`/`stacked`/`overlay`), `max_per_graph`, `balance_graphs`, titles/labels, and built-in/custom presets (`PlotPresetStore` in `%APPDATA%\PowerSimBuilder\plot_presets.json`), persisting optional `plotSignals` and `plotSettings` into `ProjectFileV2`.
   - `DesignCanvas` / `ComponentControl` render persistent graph badges (`G1#1` / `R1` / `#1`) with signal-colored halos/port rings (**A**), live row-selection focus rings and `ScrollControlIntoView` (**B**), and right-click port/wire/component toggles (`MenuTogglePlotSignal` / `ToggleSignalSelection`, **C**); `LivePlotMonitorForm.ApplyPlotConfig` honors `layout`, `max_per_graph`, `balance_graphs`, grid visibility, custom colors, and fixed `YMin`/`YMax`.
4. **Per-Project Simulation Workspace, Run History & Portable ZIP Export (`ProjectSimulationWorkspace`, `SimulationHistoryForm`, `SimulationZipExporter`, `ProjectArchive` — v1.18.0)**:
   - Isolates each project's generated code under `<dir>/<ProjectName>/generated/`, `components/`, `user_components/`, and immutable `runs/<yyyyMMdd_HHmmss_fff>/` snapshots (shadowing read-only/sample projects to `workspace/projects/_samples/<ProjectName>/` and staging unsaved drafts in `_unsaved_<session>/` with `MigrateFrom` on Save).
   - `RunManifest` (`generated/run_manifest.json`) tracks `CanvasHash` and script SHA-256 checksums: unchanged canvases preserve local edits to `demo_main.py`, modified scripts are backed up to `runs/pre_regen_backup_*` prior to regeneration, and legacy pre-`LivePlotSession` scripts are backed up to `runs/legacy_pre_liveplot_*` before upgrading.
   - `PythonEditorForm` automatically calls `Workspace.RecordRunCompletion` after execution and removes transient `temp_*.py` files; `SimulationHistoryForm` lets users preview `simulation_signals.png`, restore snapshots (`RestoreRunSnapshot`), or rebuild from Canvas.
   - `SimulationZipExporter.Export` generates standalone `.zip` bundles containing `generated/demo_main.py` (with post-`__future__` `sys.path` bootstrap and `_psb_here` relative `generated_path` rewriting), localized `*_powersim.py`, `user_components/`, `user_physics_models/`, `src/python_runtime/`, `run_manifest.json`, `requirements.txt`, `run_simulation.bat`/`.sh`, and `README_SIMULATION.txt`.
3. **Physics FMUs (`ComponentEdit/PhysicsConnectionDialog.cs`, `PythonEditorForm.Physics.cs`)**:
   - Parses Co-Simulation FMUs (`model.yaml`, inputs/outputs/parameters), assists port/bus mapping with suffix-aware AutoSuggest, and inserts `# === physics: ... ===` blocks into `__init__` and `update()`.
4. **Hardware Signal Logs (`SimulationGenerate/PsblogParser.cs`, `parts/PsblogImportForm.cs`)**:
   - Reads `psblog/v1` UART logs, classifies signal shapes (`constant`, `ramp`, `step`, `exponential`, `pwm`, `digital`), and instantiates `RecordedSignal` blocks on canvas for side-by-side comparison.

---

## 6. Cross-Cutting Engineering & Testing Architecture

- **Localization (`Resources/i18n/en.json`, `Resources/i18n/zh.json`)**: All UI strings resolve via `I18n.T(key)`; dialogs guard missing-key brackets (`[...]`) with English defaults.
- **WinForms & Build Safeguards**:
  - `tools/check_known_traps.py` guards **Trap #81** (duplicate non-partial test classes in `PowerSimBuilder.Tests/`) and **Trap #82** (nested `<ItemGroup>` in `.csproj`).
  - Forms using `SplitContainer` assign an explicit initial `Size` before `SplitterDistance` and re-apply `SplitterDistance` on `Shown` to prevent WinForms from clamping `Panel1` to `125px`.
  - `#nullable` is disabled at project level (`<Nullable>disable</Nullable>`); new WinForms classes avoid `#nullable` annotations (`CS8632`).
- **Automated Test Layout**:
  - `PowerSimBuilder.Tests/` (`.NET 10` xUnit unit tests, `parallelizeAssembly=false`)
  - `tests/PowerSimBuilder.UITests/` (FlaUI UIA3 GUI E2E + `ManualScreenshotTests` capturing `01`–`23` using non-blocking Win32 `BM_CLICK` on modal triggers)
  - `tests/test_subsystem_export_qa.py`, `tests/test_subsystem_quantitative_eval.py`, `tests/test_role_function_assistant.py`, `tests/test_ai_prompt_assistant.py`, `tests/test_role_function_quant_eval.py`, and `tests/python/` (`pytest` suites with explicit `sys.modules['user_components*']` cache isolation across temp test directories).

---

## 7. Systematic UI, Pluggable MCU Vendor Packs & TIM / Interrupt Architecture

1. **Systematic MainForm Navigation (`MainForm.cs`, `MainForm.Designer.cs`)**:
   - Adds a top-level `MenuStrip` (`menuStripMain`: `File`, `Edit`, `Controller`, `Subsystems`, `Simulation`, `Language`) paired with a compact 1-row quick-access `toolStrip1`.
   - Moves `Subsystem Library` into the left Component Palette 2-row footer (`subsystemLibraryButton`) and removes global MCU setup clutter from the main toolbar in favor of contextual entry points (`StaTableImportForm.btnMcuSetup`, `DesignCanvas` right-click `MenuMcuInterruptSetup`, and `PythonEditorForm.btnMcuAssistant` when editing `ControllerBox` / `STABLE_USER_CODE`).
2. **Pluggable MCU Vendor Packs (`SimPartsManege/McuVendorPackLoader.cs`, `Resources/mcu_vendors/arm_cortex_m_popular.json`)**:
   - Loads standalone JSON chip/timer packs (`schema_version: 1`) from bundled `Resources/mcu_vendors/`, shared `%APPDATA%\PowerSimBuilder\mcu_vendors` (`PSB_MCU_VENDORS_DIR` / `AppSettings.McuVendorsRoot`), and `<project>\mcu_vendors\`, plus `.zip` vendor bundles carrying optional `user_components/<CompName>/`.
   - Built-in defaults target mainstream ARM Cortex-M controllers (`STM32`, `GD32`, `AT32`, `APM32`); silicon vendors (e.g., Renesas RA/RZ) can export templates (`BuildTemplatePackJson`) and supply packs externally without rebuilding PowerSimBuilder (see [SPEC_MCU_VENDOR_PACK.en.md](SPEC_MCU_VENDOR_PACK.en.md)).
3. **5-Step Guided MCU / TIM & Interrupt Wizard & Hardware Peripherals (`McuInterruptAssistantForm.cs`, `src/python_runtime/components/mcu_peripherals.py`)**:
   - Guides users through Steps 1–5 (`MCU & SDK`, `Use Case 0..6`, `Timing & Pins`, `StaTable IRQ`, `Review & Apply` / `Custom Python & AI`) and attaches `StaTableImportForm.PendingMcuPreset` so `MainForm.ApplyPendingMcuPresetOnImport` auto-places and wires peripherals when importing StaTable XML.
   - `mcu_peripherals.py` implements firmware-evaluation peripheral blocks exposed in the palette (`ComponentDescriptorDictionary` & `ComponentPaletteStorage.MergeDescriptorMembers`): simple interval/edge blocks (`McuSysTick`, `MtuTimeBase`, `MtuCompareMatch`, `MtuInputCapture`, `McuAdc`, `McuExtIrq`) plus unified complex timer blocks covering both ARM Advanced/Sync `TIM` and Renesas `RX MTU` hardware semantics (`AdvancedTimer4Ch` for 4-ch `CCR`/`TGR`, `CCLR`/`SMCR` sync reset/cascade/one-pulse & `BFA`/`BFB` buffering; `ComplementaryPwm3Ch` for 6-output dead-time PWM, peak/valley buffer transfer timing, decimated/offset `TRGO2`/`TADCOR` ADC triggering & `BKIN`/`POE` shutoff).
4. **Opt-In Live Slow-Motion GUI Walkthrough (`SlowMotionDemoTests.cs`, `tools/run_slow_demo.ps1`)**:
   - End-to-end FlaUI desktop demo (`PSB_RUN_SLOW_DEMO=1`, configurable `PSB_DEMO_STEP_DELAY_MS`) visually exercising StaTable import, GD32F303 TIM `TRGO->ADC` + `RCR=1` wizard configuration, code generation, and live Canvas block wiring while remaining a fast no-op in regular CI runs.

---

## 8. v1.20 Architecture Updates (MCU Subsystem, Pre-Flight Validation & Error Diagnostics)

1. **MCU Subsystem Tab & 3-Column Port Selector (`CanvasForm/MainForm.cs`, `ComponentEdit/PortSelectorControl.cs`, `CanvasForm/ComponentControl.cs`)**:
   - 2-tab Left Palette (`Standard / Plant` vs `MCU Peripherals` with China / Europe / USA MCU profiles + external Vendor Pack JSON, no built-in Renesas), centering `ControllerBox` in MCU Subsystem tabs.
   - 3-column `PortSelectorControl` (`Data Inputs | IRQ Inputs | Outputs`) with search filter and strict input-only enforcement for `irq_*`. `ComponentControl.PortSpacing` increased to `26px` (`>= 2 * HitTestRadius = 24px`) for overlap-free port hit-testing.
   - StaTable re-import clears stale wires; context-menu `Select Ports...` cleans up removed-port wires and syncs `irq_bindings`.
2. **Pre-Simulation Validator (`CanvasForm/PreSimulationValidator.cs`)**:
   - Executed at the start of `MainForm.BuildPythonSimulationAutoSave` to detect unconnected plot signals, unconnected `irq_*` inputs, isolated blocks, and missing StaTable files, presenting a localized `PreSimulationWarningDialog`.
3. **Python Traceback Diagnostics & UTF-8 Subprocess (`SimulationGenerate/PythonTracebackParser.cs`, `SimulationGenerate/PythonExecutor.cs`)**:
   - `PythonExecutor` enforces UTF-8 stdout/stderr (`PYTHONUTF8=1`) to prevent non-ASCII path mojibake.
   - Non-zero exits parse tracebacks via `PythonTracebackParser`, highlight the failing line in Scintilla, display `SimulationErrorDialog` (with `KeyError` port-mismatch hints), and show the error summary in `LivePlotMonitorForm`.
4. **Menu-Bar Project Path & Copy Full Path (`CanvasForm/MainForm.cs`, `Resources/i18n/{en,zh}.json`)**:
   - Right-aligned `Project: <name>` and `Copy Full Path` items on `MainMenuStrip` (localized in English & Simplified Chinese).


---

## v1.20.0 Addendum: Event Schedule, LiveEventDispatcher & PlotSignalsForm 2-Tab Layout

- **`LiveEventDispatcher` (`src/python_runtime/live_events.py`)**:
  - `step(t, components)`: fires due scheduled entries, polls `PSB_EVENT_QUEUE_FILE` in binary mode (`"rb"`) with complete-newline framing + `utf-8-sig` decoding (matching C# BOM-free `new UTF8Encoding(false)` writes), and applies latched overrides.
  - `apply_outputs(components)`: invoked immediately after `comp.update()` and before `ConnectionUpdateCodeTable` so signal-source output overrides (e.g. `Door Open Switch.value`) update both plotted curves and downstream connected inputs.
- **`EventScheduleForm` (`CanvasForm/EventScheduleForm.cs`)**:
  - Graphical `[0..t_end]` timeline paired with a unified 5-column grid (`On | Live Btn | Time (s) | Event Source / Target | Value`) with prefix-match ComboBoxes for HW ports, `[VAR]` globals, and `[SW]` StaTable events.
- **`PlotSignalsForm` (`CanvasForm/PlotSignalsForm.cs`)**:
  - Uses a 2-tab `TabControl` (`Outputs` / `Inputs`) with live `(checked/total)` counters so output and input ports can be selected cleanly without mixing.
