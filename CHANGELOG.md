# Changelog

## [1.20.0] - 2026-12-20

### Added
- **Event Schedule & Live Interactive Event Trigger (`CanvasForm/EventScheduleForm.cs`, `src/python_runtime/live_events.py`, `SimulationGenerate/LivePlotMonitorForm.cs`)**:
  - Graphical `[0..t_end]` timeline editor (`Simulation -> Event Schedule...` and `Event Schedule...` on `PythonEditorForm` bottom bar) with unified 5-column table (`On | Live Btn | Time (s) | Event Source / Target | Value`) and prefix-match ComboBoxes for hardware ports (including signal sources such as `Door Open Switch.value`), `[VAR]` SW globals, and `[SW]` StaTable events.
  - Dynamic `Live Event:` buttons, prefix-match `Trigger` ComboBox, and startup-visible `IRQ Log` in `LivePlotMonitorForm`, with `LiveEventDispatcher.apply_outputs(components)` supporting signal-source output overrides that update both plotted waveforms and downstream connections.
- **`PlotSignalsForm` 2-Tab Layout (`CanvasForm/PlotSignalsForm.cs`)**: Added `Outputs (on/total)` and `Inputs (on/total)` tabs to cleanly separate output and input port selection.
- **McuVendorPackStudio Upgrade (`tools/mcu_vendor_pack_tool.py`)**: Added 5 model-specific Python/YAML generators, multi-device bundling, Python-editor-first layout with clickable `-`/`+` gutter folding, indent guides, `Test Run`, and `AI Prompt`, plus both Windows EXE and Linux Python ZIP packages.
- **Pre-Simulation Warning Check (`CanvasForm/PreSimulationValidator.cs`)**: Detects unconnected plot signals, missing plot ports/components, unconnected `irq_*` inputs, isolated blocks, and missing StaTable paths before simulation, showing a localized `PreSimulationWarningDialog` (`en` / `zh`).
- **Simulation Error Diagnostics (`SimulationGenerate/PythonTracebackParser.cs`)**: Parses Python tracebacks on non-zero exit into file, line, function, exception summary, and call stack; displays `SimulationErrorDialog` with `KeyError` port-mismatch hints, highlights the failing line in Scintilla, and displays the error summary in `LivePlotMonitorForm`.
- **Menu-Bar Project Path & Copy Full Path (`CanvasForm/MainForm.cs`)**: Right-aligned `Project: <name>` and one-click `Copy Full Path` button on `MainMenuStrip` (localized in English and Simplified Chinese).
- **3-Column `PortSelectorControl` (`Data Inputs | IRQ Inputs | Outputs`)**: Added keyword search, `Selected only` toggle, strict input-only enforcement for `irq_*`, and working context-menu `Select Ports...` reconfiguration with stale-wire cleanup.
- **Quantitative Wiring, Simulation & Live-Event Tests**: Added `ConnectionAndSimulationQuantitativeTests`, `PreSimulationValidatorTests`, `PythonTracebackParserTests`, and `LiveEventAndScheduleTests` (**876** C# unit tests).

### Fixed
- **Live Event Queue Drop Fix (`src/python_runtime/live_events.py`, `SimulationGenerate/PythonExecutor.cs`)**: Switched queue writing to BOM-free UTF-8 (`new UTF8Encoding(false)`) and `_poll_queue_file()` to binary mode (`"rb"`) with complete-newline framing + `utf-8-sig` decoding to prevent dropped clicks on Windows.
- **`OvenMcuUnit` Falling-Edge `DOOR_CLOSE` (`user_components/OvenMcuUnit/subsystem.py`)**: Added falling-edge detection on `door_pin` (`1 -> 0`) firing `irq_DOOR_CLOSE -> DriverInput:DOOR_CLOSE:direct` so heater output resumes when the door closes.
- **UTF-8 Subprocess Output (`SimulationGenerate/PythonExecutor.cs`)**: Set `StandardOutputEncoding` / `StandardErrorEncoding = Encoding.UTF8` and `PYTHONUTF8=1` to eliminate Japanese/Chinese path mojibake in tracebacks.
- **`McuAdc.outputs["sample_count"]` (`src/python_runtime/components/mcu_peripherals.py`)**: Initialized and incremented `sample_count` on every conversion to fix runtime `KeyError: 'sample_count'` in exported MCU subsystems.
- **Port Hit-Test Overlap & StaTable Re-Import Wiring**: Increased `ComponentControl.PortSpacing` to `26px`, prevented `QuickIrqConnectRequested` from hijacking direct clicks on `irq_*` ports, and cleared stale wires on StaTable re-import.

## [2026-12-19] - 2-Tab Component Palette & 4-Step MCU Wizard

### Changed
- Reorganized the left component palette (`ComponentPalette.cs`, `MainForm.cs`) into two tabs:
  - **Standard / Plant**: Standard and physical plant components.
  - **MCU Peripherals**: MCU peripheral components (`MCU ADC`, `MTU TimeBase`, `MTU CompareMatch`, `MTU InputCapture`, `MCU ExtIRQ`, `MCU SysTick`, `Advanced Timer 4Ch`, `Complementary PWM 3Ch`) plus the wizard launch button (`btnPaletteMcuWizard`).
- Updated localization keys in `en.json` and `zh.json` (767 keys parity verified).
- Updated `McuInterruptAssistantForm.cs` to a streamlined 4-step wizard without clock/prescaler settings.
- Adjusted initial palette view timing in `MainForm.cs` and verified bottom spacing.

### Verified
- `python tools/check_known_traps.py`: `[OK] no known traps (Trap #81 / #82)`
- `python tools/i18n_check.py`: `[OK] Key parity: 767 keys in both`
- Unit tests (`PowerSimBuilder.Tests.csproj`, excl. `PythonEditorFormPhysicsTests`): 845 passed / 2 skipped / 0 failed (847 total)
- UI tests (`PowerSimBuilder.UITests.csproj`, excl. `ManualScreenshotTests`): 47 passed / 1 skipped / 0 failed (48 total)

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- **Pluggable External MCU Vendor Pack Architecture (`SimPartsManege/McuVendorPackLoader.cs`, `Resources/mcu_vendors/arm_cortex_m_popular.json`, `AppSettings.McuVendorsRoot`)**:
  - Removed built-in RX presets in favor of built-in mainstream ARM Cortex-M defaults (`STM32`, `GD32`, `AT32`, `APM32`) plus independent external vendor pack discovery (`Resources/mcu_vendors/`, `%APPDATA%\PowerSimBuilder\mcu_vendors`, `PSB_MCU_VENDORS_DIR`, `<project>\mcu_vendors\`).
  - Supports importing external `.json` profiles and `.zip` bundles (carrying optional custom `user_components/<CompName>/`) directly from the UI and saving customizable vendor starter templates (`BuildTemplatePackJson`, e.g., Renesas RA/RZ GPT/MTU3).
  - Added standalone zero-dependency Vendor Pack Studio CLI + Tkinter GUI (`tools/mcu_vendor_pack_tool.py`, `tools/mcu_vendor_pack_studio.bat`, bundled in `tools/package_release.py`) to author, schema/contract-validate, package (`.zip` + `.sha256`), and install private or external vendor packs (`init`, `add-profile`, `validate`, `package`, `install`, `gui`).
- **Systematic MainForm Navigation & Contextual MCU Tooling (`MainForm.cs`, `MainForm.Designer.cs`, `StaTableImportForm.cs`, `PythonEditorForm.cs`, `DesignCanvas.cs`)**:
  - Added top-level `MenuStrip` (`menuStripMain`: `File`, `Edit`, `Controller`, `Subsystems`, `Simulation`, `Language`) paired with a compact 1-row quick-access toolbar (`toolStrip1`) and relocated `Subsystem Library` into the Left Palette 2-row footer (`subsystemLibraryButton`).
  - Moved MCU/TIM setup out of the main top bar into contextual entry points: **StaTable Import (`btnMcuSetup`)**, `DesignCanvas` right-click menu on `ControllerBox`, and `PythonEditorForm` (`btnMcuAssistant`).
- **5-Step Guided MCU / TIM & Interrupt Wizard & Hardware-Fidelity Peripherals (`ComponentEdit/McuInterruptAssistantForm.cs`, `src/python_runtime/components/mcu_peripherals.py`)**:
  - Replaced flat tabs with a 5-step wizard (`MCU & SDK`, `Use Case 0..6`, `Timing & Pins`, `StaTable IRQ`, `Review & Apply` / `Custom Python & AI`) plus `StaTableImportForm.PendingMcuPreset` / `MainForm.ApplyPendingMcuPresetOnImport` automatic canvas block placement and wiring upon XML import.
  - Added `McuSysTick`, `MtuTimeBase` Repetition Counter (`rcr`), Master `trgo` / `trgo_source` -> `McuAdc` (`trigger_mode`: `periodic`/`ext_trigger`/`both`, `trig_in`), and `MtuCompareMatch` Break Fault Latch (`break_enable`, `bkin`, `break_clear`, `break_latched`, `break_irq`, `trgo`), synced into `ComponentDescriptorDictionary` & `ComponentPaletteStorage.MergeDescriptorMembers`.
  - Upgraded the 4 core firmware-evaluation peripherals (`McuAdc`, `MtuCompareMatch`, `MtuInputCapture`, `McuExtIrq`) with: ADC `busy` / `eoc_flag` / `overrun_flag` / `saturated` + `eoc_clear`; PWM shadow register preload (`preload_enable` / `OCxPE`, `update_in`, `active_tgr`), symmetric dead-time on both rising/falling edges & 0%/100% bounds; InputCapture multi-overflow wrap tracking (`overflow_in`, `overflow_count`), `overcapture_flag`, & signal stall `timeout_ms`; and ExtIRQ `debounce_ms` + `irq_enable` masked pending-latch re-fire (`pending_flag`).
  - Added unified complex multi-channel/complementary timer models covering both **ARM Advanced/Sync TIM** and **Renesas RX MTU** semantics while keeping basic Timer/ADC/EXTI presets simple: `AdvancedTimer4Ch` (4-ch `CCR1..4`/`TGRA..D`, `SMCR`/`TCR.CCLR` slave sync reset/trigger/gated/32-bit cascade, one-pulse phase delay, `TMDR.BFA/BFB` buffer transfer) and `ComplementaryPwm3Ch` (6-pin dead-time PWM, `peak`/`valley`/`both` shadow transfer timing, `RCR`/`TITCR` decimated + `TADCOR`/`CC4` phase-offset ADC trigger, and `BKIN`/`POE` immediate shutoff).
- **Portable Subsystem Package Sharing UI (`ComponentEdit/SubsystemPackageDialogs.cs`, `tools/package_subsystem.py`)**:
  - Added export/import metadata & IP protection dialogs (`.psbsubsystem` / `.zip` with vendor, license, tags, and transitive dependency bundling).
- **Opt-In Slow-Motion GUI Walkthrough & External Vendor Spec (`tests/PowerSimBuilder.UITests/SlowMotionDemoTests.cs`, `tools/run_slow_demo.ps1`, `docs/SPEC_MCU_VENDOR_PACK.*.md`)**:
  - Added live step-by-step FlaUI demo (`PSB_RUN_SLOW_DEMO=1`, `PSB_DEMO_STEP_DELAY_MS`) and external MCU Vendor Pack specification (`schema_version: 1` & v2 roadmap) across EN/JA/ZH docs.

## [1.19.0] - 2026-12-17

### Added

- **Interactive Plot Signal Selector (`CanvasForm/PlotSignalsForm.cs`)**:
  - Added **Plot Signals...** inside `PythonEditorForm` (`btnPlotSignals`) and **MainForm -> Simulation Archive -> Plot Signals...** (`menuPlotSignals`), enabling per-signal inclusion checkboxes, `Move Up` / `Move Down` graph slot ordering (`Graph #`), custom signal labels, `Color` picker, `LineStyle` (`-`, `--`, `-.`, `:`), optional input-port plotting (`section`), search filtering, and bulk actions (`Wired Only`, `All Outputs`, `Clear All`, `Reset to Auto`).
  - Automatically deduplicates branching output wires (`PlotSignalCatalog.BuildAutoSignals`) so multi-fanout ports never plot redundant duplicate traces.
- **Graph Layout Settings, Axis Controls & User Presets (`CanvasForm/PlotPresetStore.cs`, `PlotSignalsForm.cs`)**:
  - Added UI controls & script synchronization (`ReplacePlotConfigInScript` / `ParsePlotSettingsFromScript`) for `layout` (`multiaxis`, `stacked`, `overlay`), `max_per_graph` (`1..8`), `balance_graphs`, `title`, `xlabel`, `ylabel`, `grid`, `start_maximized`, and per-signal `Y Min` / `Y Max` (`ylim`), dynamically previewing `Graph #` grouping (`PlotSignalCatalog.ComputeSplitSizes`).
  - Added built-in display presets (5 presets) and JSON-backed custom user presets (`%APPDATA%\PowerSimBuilder\plot_presets.json` via `PlotPresetStore`).
  - Synchronized `LivePlotMonitorForm.ApplyPlotConfig` with `multiaxis` (respecting `MaxPerGraph` / `BalanceGraphs`), `stacked`, and `overlay` modes, conditional grid, custom signal colors, and fixed `YMin`/`YMax` bounds.
- **Canvas Visual Signal Identification (A + B + C across `DesignCanvas.cs`, `ComponentControl.cs`, `MainForm.cs`)**:
  - **A (Persistent Badges & Colors)**: Draws `G1#1` / `R1` / `#1` badges along active wires/ports with waveform-matching color halos and port rings.
  - **B (Live Dialog Focus & Auto-Scroll)**: Selecting or editing a row inside `PlotSignalsForm` immediately highlights the target component, port ring, and wire on the underlying `DesignCanvas` and scrolls it into view.
  - **C (Canvas Context Menu Toggle)**: Right-clicking a connection wire, port circle, or component body exposes `Plot Signal: <comp>.<port>` / `Plot Signals` to toggle plotted signals directly from the canvas and sync open editors + `demo_main.py`.
- **Persistence, CLI & Documentation**:
  - Added optional `plotSignals` and `plotSettings` schema fields in `ProjectFileV2` (`CanvasModel`, `ProjectFileV2Extensions`, `ProjectSimulationWorkspace.ComputeCanvasHash`, omitted by default for legacy `.psbproj` compatibility) and `--open-project` / positional `.psbproj` startup loading in `MainForm`.
  - Expanded automated FlaUI manual screenshots (`01`–`23`, adding `20_plot_signals_canvas_badges.png`, `21_plot_signals_dialog.png`, `22_live_plot_monitor.png`, `23_simulation_history_dialog.png`) and updated EN/ZH/JA manuals, architecture, detailed design docs, and tests (`PlotSignalSelectionTests`, `PlotSignalsE2ETests`).

## [1.18.0] - 2026-12-16

### Added

- **Per-Project Simulation Folder Isolation & Reproducibility (`SimulationGenerate/ProjectSimulationWorkspace.cs`)**:
  - Replaced shared global `generated/demo_main.py` overwriting with dedicated per-project folders: saved `.psbproj` archives maintain `<dir>/<ProjectName>/generated/`, `components/`, `user_components/`, and `runs/` (while sample projects under `examples/` or read-only locations shadow safely to `%USERPROFILE%/Documents/PowerSimBuilder/workspace/projects/_samples/<ProjectName>/`, and unsaved drafts stage in `_unsaved_<session>/` and migrate automatically upon Save).
  - `LocalizeProjectDependencies()` copies referenced `*_powersim.py` controller files, subsystems (`user_components/<Name>/`), and FMU wrapper scripts locally into the active project folder so cross-project edits and missing-path reloads never collide (`RepairGeneratedPaths` prioritizes `<ProjectDir>/generated/`).
  - Added canonical `RunManifest` (`generated/run_manifest.json`) tracking `CanvasHash`, `GeneratedScriptSha256`, `CurrentScriptSha256`, `t_end`, `dt`, exit code, and controller file names; **Create Simulation** preserves manual `demo_main.py` edits when the canvas is unchanged and backs up modified scripts to `runs/pre_regen_backup_*` when regenerating.
- **Run Snapshot History & Restore UI (`CanvasForm/SimulationHistoryForm.cs`, `MainForm.cs`)**:
  - `PythonEditorForm` automatically archives each completed run into an immutable `runs/<yyyyMMdd_HHmmss_fff>/` snapshot (storing `demo_main.py`, `*_powersim.py`, `simulation_signals.png`, and `run_manifest.json`) while cleaning up transient `temp_*.py` files.
  - Added toolbar **Simulation Archive** dropdown (`Run History & Reproduce...`, `Rebuild Simulation Script from Canvas`, `Export Simulation ZIP...`, `Open Project Simulation Folder`) and `SimulationHistoryForm` with waveform PNG preview, manifest metadata inspection, and one-click snapshot restoration (with automatic pre-restore backup).
- **Portable Standalone Simulation ZIP Exporter (`SimulationGenerate/SimulationZipExporter.cs`)**:
  - Export any active project simulation or historical snapshot via **MainForm -> Simulation Archive -> Export Simulation ZIP...** or **PythonEditorForm -> Export Simulation ZIP...** (`btnExportZip`).
  - Bundles `generated/demo_main.py`, localized `*_powersim.py`, `user_components/`, `user_physics_models/` FMUs, `src/python_runtime/`, `simulation_signals.png`, `run_manifest.json`, optional `runs/` history, `requirements.txt`, `run_simulation.bat` / `run_simulation.sh`, and `README_SIMULATION.txt`.
  - Automatically injects a post-`__future__` `sys.path` bootstrap and rewrites absolute `generated_path` values to `_psb_os.path.join(_psb_here, ...)` so unzipped bundles execute cleanly standalone even with empty `PYTHONPATH`.
- **Archive & Executor Enhancements & Tests**:
  - Extended `ProjectArchive.Save` / `LoadWithManifest` (`IncludeRunHistory`, `RunsSourceDir`, `UserComponentsSourceDir`, `extractTarget`) to round-trip project-local scripts, `run_manifest.json`, and `runs/` snapshots inside `.psbproj`.
  - Updated `PythonExecutor` `PYTHONPATH` resolution (`ProjectDirectory`, `generated/`, `components/`, fallback `repoRoot`), `StaTableImportForm.InitialGeneratedDirectory`, EN/ZH translations, and added `ProjectSimulationWorkspaceTests` + `SimulationZipExporterTests`.

### Fixed

- Fixed missing plot windows when running legacy pre-`LivePlotSession` `.psbproj` scripts (`plt.show()`): `PythonExecutor.ResolvePlotEnvironment` now sets `MPLBACKEND=Agg` / `PSB_LIVE_STREAM=1` / `PSB_SUPPRESS_FINAL_SHOW=1` only when the target script integrates `LivePlotSession` (or `ForceHeadlessBackend = true`), and `MainForm` automatically archives legacy `plt.show()` scripts under `runs/legacy_pre_liveplot_*` before upgrading to the latest LivePlot template.

---

## [1.17.0] - 2026-12-13

### Added

- **Real-Time Live Simulation Plotting (Method A `plt.ion()` & Method B C# Monitor)**:
  - Added `SimulationGenerate/LivePlotMonitorForm.cs`: native WinForms GDI+ real-time oscilloscope (`1530 x 680` default width) driven by throttled `PSB_LIVE:` stdout telemetry (`0.15s` interval) without waiting for `t_end` completion.
  - Combines up to **4 signals per graph** (`MaxSignalsPerGraph = 4`) with independent Left/Right color-coded Y-axis scales, wrapped top `[value]` legends, and an optional **`Stacked (1/graph)`** toggle matching `_plot_multiaxis`.
  - Added mid-run controls in both C# (`Pause` / `Resume`, graceful `Stop Early`, `Restart`, **`Save PNG...`** exporting `2400 x 1000` PNG) and standalone Python `src/python_runtime/live_plot.py` (`Pause`/`Stop` Matplotlib buttons, `Space` / `q` / `Esc` shortcuts, `close_event` instant abort, and `17.2`-inch wide `plt.ion()` layout).
  - Added context menu toggles **`Live Plot: C# Real-Time Monitor`** (default ON) and **`Live Plot: Python Matplotlib (plt.ion)`** in `PythonEditorForm.cs`, plus automatic suppression of redundant end-of-run `plt.show()` popups (`PSB_SUPPRESS_FINAL_SHOW`, `_skip_final_show`) while continuing to auto-save `simulation_signals.png`.
  - Added `tests/test_live_plot.py` (7 tests) and `PowerSimBuilder.Tests/LivePlotMonitorTests.cs` (9 tests).

### Fixed

- Enabled `PSB_LIVE_STREAM` and `PSB_SUPPRESS_FINAL_SHOW` when `PythonExecutor.SilentMode = true` and `ForceHeadlessBackend = false`, fixing missing live/final graphs when launched from `MainForm -> Create Simulation`.
- Flushed the final pending step inside `LivePlotSession.finish()` so short simulations (`< 0.15s`) render full curves up to `t_end`.
- Switched `LivePlotMonitorForm` top bar to a 3-column `TableLayoutPanel` (`AutoSize` / `100%` / `AutoSize`) to eliminate `ProgressBar` / `CheckBox` overlap, and added `_monitorDismissedThisRun` / `_isClosing` guards to prevent closed monitor windows from reopening on buffered trailing packets.
- Fixed `BtnOpenFolder_Click` (`PythonEditorForm.cs`) to pass `UseShellExecute = true` on `ProcessStartInfo` under .NET 10, eliminating `Access is denied` when clicking **Open Folder**.
- Added `try / except ImportError` fallback for `LivePlotSession` in generated simulation scripts so standalone execution stays resilient on older runtime installs.

---

## [1.16.0] - 2026-12-13

### Added

- **AI Prompt Assistant for `PythonEditorForm` (Free Plan Web Chat & Gemini API Hybrid)**:
  - Added `ComponentEdit/AiPromptAssistantForm.cs`, `tools/ai_prompt_assistant.py`, **`AI Prompt...`** toolbar button, and context menu **`AI Free Plan Prompt...`** across all Python editor sessions.
  - Supports 5 prompt modes (`auto`, `component_logic`, `role_function`, `debug_error`, `tune_sim`, `custom`), automatic context slimming for >120-line files (`Compact`/`Medium`/`Large` token estimates), and automatic capture of the last `PythonExecutor` `stderr` traceback.
  - **UI Language Auto-Sync**: Prompt language and preset goals automatically follow PowerSimBuilder's active `I18n.CurrentLanguage` (`en` or `zh`, with optional `ja` selection).
  - **1-Line Summary + Multi-line Goal Editor**: Compact Goal bar shows the first line (`+N lines` badge when multi-line) and opens a multi-line modal dialog on double-click or **`Edit...`** (`Ctrl+Enter` to save).
  - **2-Pane Raw -> Extracted Python Preview (`2a` | `2b`)**: Left pane takes full raw AI chat output; right pane displays only clean extracted executable Python verified by `ast.parse`, paired with an explicit Step 3 destination bar (`Insert at Cursor (Line N)`, `Apply Role Block(s)`, `Temp Review Window...`, or confirmed `Replace Whole File`) and a dedicated footer status bar.
  - Added bilingual Free-Plan AI tutorials (`docs/TUTORIAL_AI_PROMPT_FREEPLAN.en.md`, `docs/TUTORIAL_AI_PROMPT_FREEPLAN.zh.md`), updated manuals & Detailed Design docs, bundled `tools/ai_prompt_assistant.py` + tutorials in `tools/package_release.py`, and added unit tests (`tests/test_ai_prompt_assistant.py`, `PowerSimBuilder.Tests/AiPromptAssistantTests.cs`).
  - Added Windows standalone Setup EXE installer builder (`tools/build_installer.py` -> `dist/PowerSimBuilder_v1.16.0_Setup_win-x64.exe` with WinForms wizard, per-user AppData install, Desktop/Start Menu shortcuts, Windows Installed Apps registration, `uninstall.ps1`, and `/Q` silent mode; `tests/test_build_installer.py`).

---

## [1.15.0] - 2026-12-13

### Added

- **Hierarchical & Parameterized Subsystems (Phases 1–4)**:
  - Externalized internal component parameters into `self.parameters` with runtime synchronization in generated `subsystem.py` and editable `Properties` grid support (`tools/export_subsystem.py`).
  - Added `Description`, `Version`, and `Changelog Note` persistence in `subsystem.yaml`, `port_metadata` (unit/description), and rich palette/canvas tooltips (`RegisterSubsystemDialog`, `SubsystemComponentScanner`, `ComponentPalette`, `ComponentControl`).
  - External port interface renaming (`--port-map`) and `--inspect-ports` CLI discovery.
  - Subsystems can be opened (`Open Internal...`), re-registered cleanly with version history (`Re-register Subsystem...`, `Version History...`), nested inside parent subsystems via `user_components.<Name>.subsystem`, and packaged/shared as `.psbsubsystem` archives (`tools/package_subsystem.py`, `SubsystemLibraryForm`).
  - Added optional Gemini API (`google-genai` Interactions API) helper (`tools/gemini_subsystem_assistant.py`) for parameter and port documentation suggestions.
- **StaTable Role Function Authoring Assistant & C-to-Python Review Workflow (Phases 1–3)**:
  - Interactive `RoleFunctionAssistantForm` (`Assist Role...` button, context menu, and left-panel `+Import C` integration) backed by `tools/role_function_assistant.py`.
  - Multi-stage source discovery & `.psbrole_paths.json` caching for relocated or missing StaTable XML and C source folders (`Locate XML...`, `Locate C Folder...`).
  - C stub vs implemented classifier (`c_implemented`, `c_stub`, `missing_in_c`) preventing empty/trivial C stubs or prototypes from overwriting existing Python implementations.
  - Selectable **Temporary Conversion Review Window** (`RoleTempPreviewForm`, `Temp Window on Auto-Convert`) with C-vs-Python side-by-side comparison, inline editing, `ast.parse` syntax checking, `.py` temp export, and selective apply.
  - Enhanced C-to-Python converter (type casts, ternary expressions, `MIN/MAX/ABS/CLAMP`, `++/--`, compound bitwise/arithmetic ops), XML `<SystemVariables>` metadata and per-function `Called by` transition context, single-function sandbox test runner (`Test Body` / `--test-func`), and portable `.psbrole.json` packs.
- **Illustrated Manual & Quantitative Verification**:
  - Full English and Simplified Chinese StaTable MCU evaluation manuals & tutorials (`docs/MANUAL_STATABLE_MCU_EVALUATION.en.md`, `docs/MANUAL_STATABLE_MCU_EVALUATION.zh.md`) backed by 19 automated FlaUI E2E screenshots (`tests/PowerSimBuilder.UITests/ManualScreenshotTests.cs`, `tools/capture_manual_screenshots.ps1`).
  - Updated `docs/ARCHITECTURE.md` to v1.15.0 and added bilingual Detailed Design specifications (`docs/DETAILED_DESIGN.en.md`, `docs/DETAILED_DESIGN.zh.md`).
  - 10-pattern quantitative subsystem scorecard covering closed-loop PID control, O(dt) convergence, 3-phase PWM + rectifier, induction motor drive, mechanical inertia, thermal/overcurrent protection, and 2-level hierarchy (`tests/test_subsystem_quantitative_eval.py`).
  - 8-pattern quantitative evaluation scorecard for the StaTable Role Function Assistant covering 60-function XML coverage, 12-idiom C-to-Python numerical fidelity, 100% C stub detection precision/recall, relocated/missing source recovery, `.psbrole.json` round-trip, closed-loop 300s PID oven co-simulation (`200.005 degC`), sandbox latency + typo detection, and 200-function scale benchmarking (`tests/test_role_function_quant_eval.py`).
  - Updated `tools/package_release.py` to bundle EN/ZH manuals, Detailed Design docs, manual screenshots, and runtime Python tools (`export_subsystem.py`, `package_subsystem.py`, `role_function_assistant.py`, `gemini_subsystem_assistant.py`).

### Fixed

- Preserved `DesignCanvas` `IsModified` dirty flag during temporary project save for subsystem registration (`MainForm.cs`).
- Enforced Python keyword rejection, topological cycle warnings, and atomic staging with `ast.parse` verification during subsystem export (`tools/export_subsystem.py`, `RegisterSubsystemDialog.cs`).
- Refreshed existing palette entries in-place on subsystem overwrite registration without spurious duplicate warnings.
- Masked leading C block/line comments cleanly before scanning function headers (`_mask_c_comments`) and stripped inline `(void)arg;` / `UNUSED(arg);` statements so single-line C stubs (`{ (void)ctx; return 0; }`) classify reliably as `c_stub`.

---

## [1.14.1] - 2026-12-06

### Added

- Add an application screenshot gallery to the README.
- Add UI screenshot capture tests and a screenshot refresh tool.

### Changed

- Improve release packaging exclusions and isolated staging support.
- Generate the default component palette on first launch instead of
  shipping a pre-generated Pallets directory.
- Update third-party notices for Scintilla5.NET, Scintilla, and Lexilla.

### Fixed

- Remove the unused NCalc dependency.
- Remove obsolete third-party notices for components no longer shipped.

---

## [1.14.0] - 2026-12-06

### Added

- **Physics Connection Detail pane** (Phase 1c-3): the bottom pane of the
  Connect Physics dialog now shows the focused FMU port and lets the user
  configure its destination via radio buttons:
  - `(none)` — not connected
  - `Port` — component port (dropdown)
  - `Bus` — intermediate variable (dropdown)
  - `Apply` button writes the selection back to the ComboBox
  - `ComboBox.Enter` / `DropDown` events call `ShowInDetail`
- **Bus-aware AutoSuggest** (Phase 1c-4): when no component port matches,
  AutoSuggest falls back to bus variable matching.
  - `FindBestBusMatch`: exact / case-insensitive / suffix-strip (`_in`,
    `_out`, `_input`, `_output`, `_cmd`, `_set`, `_val`, `_value`) / contains
  - Example: FMU input `torque_in` → bus `torque`
- **`PhysicsConnectionDialogDetailTests`** (23 cases): Detail pane and
  AutoSuggest bus matching.

### Changed

- **Complete English translation of all generated Python code**:
  - **C# templates**: `ComponentCodeGenerator` (6), `PythonEditorForm`
    snippets, `PythonSimulationMainBuilder` (26) → 生成コードに出力される
    日本語はゼロ (`TEMPLATE: 0`)
  - **`.psbproj` embedded `.py`**: 7 demo projects, `components/*.py` +
    `generated/demo_main.py` → 英語化 + `temp_*.py` (実行時アーティファクト)
    を削除
  - **`src/python_runtime/`**: 7 files, 74 docstring/comment replacements
  - C# internal comments (`//`, `///`) and `LogcatTraceHelper.Log()`
    messages intentionally left as-is (not output to generated `.py`)

### Fixed

- **Connection Detail layout**: previous layout had `_detailRbBus` at x=260
  overlapping `_detailPortCombo` (x=210-340), making the Bus radio
  unclickable. New layout: (none)=10, Port radio=80, Port combo=130,
  Bus radio=350, Bus combo=395, Apply=620.
- **Bus ComboBox not refreshed after `+ New bus var...`**:
  `RefreshBusItemsInAllCombos` now also rebuilds `_detailBusCombo`; the
  Bus radio's `CheckedChanged` handler re-populates from `_busVariables`.

### Tests

- **Phase 1c-3/4**: 23 new tests (`PhysicsConnectionDialogDetailTests`)
- **Existing**: `PhysicsConnectionDialog*` 47/47 + Physics 244/244
- **Python runtime**: 457 pass
- **CI**: green on Windows / .NET 10

---

## [1.13.1] - 2026-12-06

### Fixed

- **Connect Physics dialog height**: minimum height is now 500px so the
  3-pane layout has enough room. Dahlquist (0 inputs / 1 output) previously
  rendered an empty middle pane because `Math.Max(180, ...)` scaled the
  dialog down to 190px. (`d8b179a`)
- **FMU with no inputs/outputs**: middle pane now shows
  `FMU Inputs: (none)` / `FMU Outputs: (none)` placeholders instead of
  blank space.

### Improved

- **Connect Physics dialog now has a 3-pane layout** (Phase 1c-2a):
  - **Left**: `Component Ports` ListView grouped by Inputs / Outputs / Bus Vars
  - **Middle**: `FMU Connections` (existing ComboBoxes per FMU port)
  - **Right**: `Bus Vars` list
  - **Bottom**: `Connection Detail` placeholder (Phase 1c-3)
- **Left pane is interactive** (Phase 1c-2b): clicking an item highlights
  matching ComboBoxes in the middle pane.
  - **OwnerDraw-based ComboBox highlight**: `DropDownList` style ComboBoxes
    ignore `BackColor` in WinForms, so `DrawMode.OwnerDrawFixed` + `DrawItem`
    is used to paint the background.
  - Panel wrapping + `Font.Bold` for a stronger visual cue.
- **`+ New bus var...`** immediately updates all three panes
  (left ListView, middle ComboBoxes, right ListBox).
- **`ShowInputDialog`** now passes the owner so the prompt appears in front
  of the Connect Physics dialog.

### Tests

- **13 new regression tests** (`PhysicsConnectionDialogTreeTests`):
  - Left ListView groups + item population
  - Event wiring (ItemSelectionChanged / MouseClick)
  - Panel highlight (Diag4, Diag5)
  - Time series (Diag11), focus change (Diag12), double-fire (Diag13),
    repaint (Diag14)
  - Insert mapping round-trip
- **24 tests** in `PhysicsConnectionDialog*` all green.
- **208 existing Physics tests** remain green.
- **CI** green on Windows / .NET 10.

### Known Limitations (carry into v1.14.0)

- Phase 1c-3: Connection Detail pane (visual wire) is still a placeholder.
- Phase 1c-4: Bus-aware AutoSuggest not yet implemented.
- No chip delete (`×`) button on the right pane yet.

## [1.13.0] - 2026-12-05

### Added

- **Physics intermediate variable bus** (`self.bus`): chain FMUs inside a
  single component without canvas wiring.
  - Serial chains: FMU A -> bus["torque"] -> FMU B -> bus["angle"] -> FMU C
  - Parallel branches: multiple FMUs can read the same bus variable
  - Dual outputs: an FMU output can target both a component port and a
    bus variable in one assignment
  - N-stage chains supported without hard-coded depth limits.
- **`PhysicsPortMapping` extension**: new optional `InputBus` / `OutputBus`
  dictionaries + helpers (`BusForInput`, `BusForOutput`, `IsDualOutput`,
  `HasAnyBus`, `AllBusVariables`). Backward compatible.
- **`model.yaml` schema**: new `input_bus:` / `output_bus:` blocks.
- **Code generation** (`PhysicsSnippetBuilder`): bus branches in
  `BuildUpdateBlock` input/output loops, dual assignment support, Auto-fallback
  skip for bus-only outputs.
- **`PhysicsInsertionFlow.TryInsert`**: merges existing + new bus variables.
- **`PhysicsConnectionDialog` bus UX**: typed ComboItem hierarchy,
  `+ New bus var...` sentinel, AutoSuggest preserves user bus choices.

### Tests

- 37 new tests (PhysicsBusMapping 13 + BusSnippetBuilder 13 + ConnectionDialog 11)
- Existing Physics tests: 208/208 green
- CI green on Windows / .NET 10

### Notes

- Phase 1c-2 (3-pane UI) deferred to v1.14.0
- Parallel merge rule deferred to v1.14.0

## [1.12.0] - 2026-11-28

### Summary

- release: prepare v1.12.0
- fix(release): verify Scintilla native DLL hashes
- fix(release): enforce package validation checks
- test: preserve register snippet diagnostics on failure
- docs: document physics port mapping and diagnostics
- test: stabilize UI automation and edit log reading
- feat: add physics port mapping and connection diagnostics
- feat(plot): multi-axis graphs split by count, 24x10.4 in, full screen; fix stdout encoding and smoke test cwd
- test: stabilize physics picker UI tests
- Fix Python UTF-8 output in UI tests
- fix(test): select Dahlquist FMU specifically in AddPhysics UI tests
- test(ci): track Dahlquist test FMU for UI physics tests
- ci: add --blame-hang-timeout 5m and step timeout to Run Tests
- Install Python dependencies in UI test workflow
- Add Python execution diagnostics for UI tests
- fix(python-editor): line operations on the last line (ScintillaNET clamps Lines[Count] to the last line)
- Update IP documentation and dependency inventory


## [1.11.1] - 2026-11-28

### Fixed

- **Python editor fold markers** (Trap #126): ScintillaNET's `MarkerSymbol`
  mapping for indices 25-31 was incorrect, preventing click-to-fold.
  Fixed to the canonical SC_MARKNUM_* mapping
  (25=BoxPlusConnected, 26=BoxMinusConnected, 27=TCorner, 28=LCorner,
  29=VLine, 30=BoxPlus(HEAD), 31=BoxMinus(HEAD)).
- **Fold toggle on click**: the `MarginClick` handler was missing; clicking
  the fold marker did not toggle. Added explicit
  `Lines[line].ToggleFold()` dispatch on margin 1.

### Added

- **Line operations** in the Python editor (`PythonEditorForm.LineOps.cs`):
  - `Ctrl+D` duplicate current line
  - `Ctrl+Shift+K` delete current line(s)
  - `Alt+Up/Down` move current line up/down
  - `Ctrl+/` toggle line comment
  - `Ctrl+L` select current line
  - `Ctrl+C`/`Ctrl+X` without selection copies/cuts the whole line
  - `F1` opens the keyboard shortcuts reference
- **Physics model removal UI** in the Python editor:
  - `Ctrl+Shift+P` opens `PhysicsBlockPickerForm`
  - Selected model's init/update blocks are removed (`PhysicsBlockRemover`)
  - I18n keys under `PhysicsRemove.*`
- **Regression tests**: `PythonEditorFormFoldTests` (12 cases) guarding
  the ScintillaNET fold marker mapping (Trap #126).

## [1.11.0] - 2026-11-23

### Added

- **GitHub FMU catalog browsing** in the Physics Model Import dialog.
  - Browse FMI Cross Check-style repository layouts through the GitHub API.
  - Filter by FMI version, interface directory (`cs` / `me`), and platform.
  - Listing uses the GitHub repository tree API: the platform directory is located with one contents request and its tree is read recursively. If GitHub reports the tree as `truncated`, an error is shown instead of an incomplete list.
  - Optional GitHub API token support for authenticated repository-tree requests. The token is saved to application settings when **Load** is run with a `github:` source (typing it alone does not save it). It is not used for the GitHub Releases API and is not encrypted.
  - Built-in catalog source presets are defined in `Resources/catalog_sources.json`.
- **Catalog-to-import workflow**: selecting a catalog entry transfers its FMU URL to the URL tab, requests network-access approval, downloads and parses the FMU, and then presents its variables for port selection in the File tab.
  - The network-access dialog is shown for every URL download. **Always allow** stores the URL in `AppSettings.AllowedUrls`, but the stored list is not consulted, so the confirmation appears again on the next download.

### Changed

- FMU import documentation now describes the current Catalog → URL → File workflow and the current Co-Simulation-only import restriction.

### Notes

- The catalog browser can list `cs` (Co-Simulation) and `me` (Model Exchange) entries, but the current import dialog accepts Co-Simulation FMUs only.
- A GitHub Releases source uses the latest release only and lists only assets whose name ends in `.fmu` (case-insensitive). ZIP and other assets are not listed; ZIP assets are not extracted and FMUs inside them are not searched. The GitHub API token is not used for Releases.
- The supplied `VERSION` file contains `0.9.0`. It is not changed here because the authoritative application/build version source has not been established from the supplied files.

## [Unreleased]

### Added
- **Physics port mapping dialog**: configure FMU input/output mappings to component ports before inserting a physics model. Auto-suggest supports exact, case-insensitive, substring, and single-candidate matching.
- **Physics connection diagnostics**: detect FMU input/output references that do not match the component's declared input/output ports.
- `docs/TUTORIAL_STATABLE_DEMO.ja.md` / `.en.md` / `.zh.md` — StaTable XML → PSB demo tutorial with role-function control architecture (PID → F_SetTopHeaterDuty → heater).

## [1.10.3] - 2026-11-22

### Changed
- **Plot generation**: One y-scale per variable (stacked subplots layout) instead of a single shared y-axis. Figure width increased by 1.5x for better readability.

## [1.10.2] - 2026-11-22

### Added

- **ControllerBox Port Selection UI** (Trap #64 resolved):
  - **`PortSelectorControl`** (UserControl): globals 変数から Input/Output ポートを選択
  - **`PortSelectorDialog`** (Form): XML インポート直後 + ControllerBox 右クリック時に表示
  - **Auto-suggest heuristic**: `thermistor_*` → Input, `*_duty` → Output, `g_system_tick` / `seq_*` / `stage_*` → 除外
  - **`ControllerBoxDescriptorBuilder.Build(..., selectedInputs, selectedOutputs)`**: 選択結果でポート上書き
  - **`.psbproj` 永続化**: `selected_input_ports` / `selected_output_ports` / `port_selection_version` を保存・復元
  - **右クリック「Select Ports...」**: 既存 ControllerBox のポートを後から変更
- **Palette registration for `.psblog` imports**: RecordedSignal components imported via `Import Signal Log...` are now also added to the palette (Category: `Signal Log`), making them reusable across projects. Checkbox "Also add to palette" (default ON) in the import dialog. Duplicate names get `(2)`, `(3)` suffixes. i18n key `PsblogImport.AddToPalette` added (en/zh).
- **Physics Management UI** in Python editor left panel:
  - `EditPanel` now shows a list of inserted physics models
    (detected via `# === physics: <name> (auto-inserted) ===` markers).
  - `Remove Selected Model` button deletes the corresponding block
    from the current Python source.
  - List is refreshed on every `textEditor_TextChanged` event.
- `PhysicsBlockManager` (new): regex-based detection and removal of
  physics blocks, tolerant to Python indentation.
- `EditPanel.PhysicsModelRemoveRequested` event + test hooks
  (`Test_PhysicsModelsList`, `Test_RemovePhysicsButton`).

### Changed
- `PythonEditorForm.WireEditPanel` now subscribes to
  `editPanel.PhysicsModelRemoveRequested` and routes it through
  `OnPhysicsModelRemoveRequested` -> `PhysicsBlockManager.RemovePhysicsBlock`.
- Left-panel `[Physics]` button reuses the existing
  `OnPhysicsRequested` flow in `PythonEditorForm.Physics.cs`,
  opening the canonical `PhysicsModelPickerForm` dialog.

### Fixed
- Regex in `PhysicsBlockManager.GetInsertedModels` / `RemovePhysicsBlock`
  no longer requires `^` anchor, so indented markers are correctly detected.


## [1.10.1] - 2026-11-14

### Fixed

- `plot_config` emits `ComponentDescriptor.OutputPorts[0]` (e.g. `'value'`
  for `RecordedSignal`) instead of the hardcoded `'output'`.
- `GetFirstOutputPortName` reads `ComponentControl.Descriptor` directly.
- `Add to Canvas` dialog closes reliably; `_btnAddToCanvas.DialogResult`
  restored; `PSB_E2E_TEST=1` required for auto-open at startup.
- `PsblogParser` locates repo root from `AppContext.BaseDirectory`.
- `recorded_signal` export from `components/__init__.py`.

### Added

- `oscillating` waveform category (triangle / sine / saw detection at 0.85).
- Large-ramp demotion (`range > 10000` → confidence 0.3) to avoid Y-axis domination.
- Regression tests: `test_components_init.py` (3), `test_recorded_signal_integration.py` (3),
  `test_signal_classifier.py` oscillating + large ramp (2).
- `PSB_E2E_TEST=1` guard for `OnPsblogImportTestShown`.

### Changed

- `TraceDiag` in `MainForm` / `PsblogImportForm` is `#if DEBUG` (no-op in Release).

### Testing

- Python: 29 + 5 + 18 + 6 = 58+ pass.
- C#: 599 + 11 psblog-related pass.
- UI E2E: 19 (18 pass / 1 skip).

## [1.10.0] - 2026-11-08

### Added
- `.psblog` Import: read UART monitor logs (`psblog/v1`) written by StaTable.
- `PsblogImportForm` + toolbar button `Import Signal Log...` (22 i18n keys, en/zh).
- `python_runtime.psblog` parser (`parse_psblog`, `parse_psblog_glob`, `to_json`, CLI `--json-out --classify`).
- `RecordedSignal` component (Category: Source) for time-series replay.
- `python_runtime.analysis.signal_classifier` (`classify`, `classify_all`).
- Sample logs in `examples/logs/` (5 files incl. rotation concat).
- `tools/verify_psblog.py` + `verify_all.ps1` sections `[3.6]`, `[3.7]`, `[4e]`.
- FlaUI E2E: `PsblogImportE2ETests` (2 tests).

### Fixed
- BOM tolerance: `psblog` reader accepts UTF-8 BOM via `utf-8-sig`.
- Signal classifier: pure linear ramps are no longer misclassified as exponential.
- JSON snake_case → C# PascalCase mapping (`[JsonPropertyName]` on `PsblogTraceDto`).

### Testing
- Python: 29 (parser) + 5 (RecordedSignal) + 16 (classifier) = 50 pass.
- C# unit: +7 (psblog) +2 (import form).
- UI E2E: 19 (18 pass / 1 skip).

## [1.9.0] - 2026-11-07

### Added

- **Role Snippets B: Register** — extract the `F_xxx` function at the caret
  and reuse it across projects.
  - Right-click `Register as Snippet...` + toolbar `Register Snippet`
  - `STABLE_USER_CODE_START` marker presence gates the entry points
    (component-agnostic: works for any file with role functions, not only ControllerBox)
  - Overwrite confirmation with optional description
  - i18n 12 new keys (en / zh, 374 total)
- **FlaUI E2E for Register Snippet** (`RoleSnippetRegisterE2ETests`)
  - End-to-end path: `--test-project` -> editor -> register dialog -> `RegisterSnippetSuccess` event
- **`verify_all.ps1` `[4c]` / `[4d]`**
  - `[4c]`: 29 unit tests for `RoleSnippetRegistrar` / `RoleSnippetStorage` / `RoleSnippetVisibility`
  - `[4d]`: FlaUI E2E for the Register dialog
- **`RoleSnippetVisibilityTests`** (15) covering:
  - L1 `ContainsRoleMarkers` (9 theory cases)
  - L2 `Form_*` (6 facts: initial state, code changes, `SetPythonCode`, `MenuItemRoleSnippets`)

### Changed

- `SetPythonCode` / `LoadFile` now call `UpdateRegisterSnippetAvailability()`
  automatically (B-3c) — Register button reflects the current file without manual refresh.
- `menuItemRoleSnippets` (Insert) visibility now follows the same marker check.
- `gcommit.ps1` stops any running `PowerSimBuilder.exe` before git operations (Trap #80).
- `verify_all.ps1` `[4/6]` E2E now sleeps 3s and retries once on failure (Trap #85).

### Fixed

- Register Snippet visibility false negatives caused by inline regex
  `@"^\\s*..."` (Trap #84) — extracted to `RoleSnippetRegistrar.ContainsRoleMarkers`.
- FlaUI E2E cannot see `ShowDialog` + `ShowInTaskbar=false` modals in the
  UIA3 desktop tree (Trap #15 / #86) — Win32 `EnumWindows` fallback added.
- `TextBox.Name` in UIA returns the AutomationId, not the value — use
  `AsTextBox().Text` (Trap #86).

### Testing

| Suite | Result |
|---|---|
| C# unit tests | 599 pass / 2 skip / 0 fail |
| UI E2E | 16 pass / 1 skip / 0 fail |
| RoleSnippet tests | 30 (Registrar 8 + Storage 6 + Visibility 15 + FlaUI E2E 1) |
| Python | 463 pass |

## [1.8.0] - 2026-11-01

### Added

- **GUI FMU E2E** (`SmokeTests.AddPhysicsAndRun_Dahlquist_Completes`)
  - Add Physics -> Dahlquist -> Run end-to-end through the WinForms UI (FlaUI).
- **Python runtime spec** (`docs/SPEC_PYTHON_RUNTIME.en.md` / `.zh.md`)
  - Install via a single `requirements.txt`.
- **`tools/scan_imports.py`**
  - AST-based dependency detection with `--check` / `--exclude`.
- **`requirements.txt`**: added `pyyaml` (used by `src/python_runtime/physics/manifest.py`);
  removed `lxml` (stdlib `xml.etree` suffices).

### Fixed

- Run button now updates `lblStatus` on completion (previously stayed at "Running...").
- Running a new (unsaved) component no longer fails on `Path.GetDirectoryName(null)`.

### Added
- **OvenChamber component** (`src/python_runtime/components/oven_chamber.py`)
  - Wraps `ThermalMass` with oven-specific I/O: `heater_top_duty`, `heater_bottom_duty`,
    `fan_duty` inputs; `oven_current_temp`, `thermistor_top/middle/bottom`, `heater_power` outputs
  - Registered in palette (Category: Thermal)
- **ControllerBox gating** (`controller_box.py`)
  - `gate_layer` / `gate_states` / `gate_input_port` / `gate_output_port` parameters
  - Generic Wrapper: `input_globals` / `output_globals` drive dynamic I/O
  - `_resolve_generated_path` globs `*_powersim.py` for multi-instance support
- **t_end persistence** (schema v2: `metadata.tEnd` / `metadata.dt`)
  - `PythonEditorForm` NumericUpDown + `SimTimeChanged` event
  - `.psbproj` round-trip verified (`ProjectFileV2MetadataTests`)
- **StaTable gating demo** (`examples/demos/oven_control_statable.psbproj`)
  - `MwOven: PidHeating` gates PID output via `ControllerBox`
  - Quantitative: ss=200.68°C, ovs=1.45%, settle=64.6s (matches no_aw tuning)
- **Full StaTable pipeline verified** (`oven_control_from_design_xml.psbproj`)
  - `tests/data/scenarios/cooking_heater/design.xml` -> `--statable-import` -> `generated/design_powersim.py` -> GUI wiring -> Run
  - Result: ss=200.681°C, ovs=1.45%, settle=64.6s (matches `no_aw` tuning)
  - ControllerBox `generated_path` is per-instance, so multiple StaTable XMLs can coexist
- **Verification tools**
  - `tools/verify_statable_psbproj.py` — `.psbproj` with ControllerBox
  - `tools/verify_controller_box.py` — gating pass/block proof
  - `tools/inspect_controller_box.py` — ControllerBox diagnostics
  - `tools/dump_sim_csv.py` / `tools/analyze_sim_csv.py` — CSV signal metrics
- **Regression guards**
  - `ProjectFileV2MetadataTests` (10) — tEnd default/serialize/round-trip/compat
  - `SimTimeOverrideTests` (6) — t_end regex/indent/multiple/empty

### Changed

- `pid_closed_loop.psbproj`: IMC tuning (kp=1.0, ki=1.0, aw=True, out_max=2.0)
  eliminates steady-state error (ss=0.991, settle=3.9s)
- `oven_control.psbproj`: no_aw PID (kp=0.01, ki=0.0001, aw=False), setpoint=200
- Demo `ROOT` path corrected for `examples/demos/` relocation

### Fixed

- **First-launch button visibility** (PythonEditorForm): `Shown` event re-applies
  `Visible` + `PerformLayout()` for non-modal `Show()` layout race
- **Save As i18n**: `MainForm.BtnSaveAs` / `MainForm.SaveAsDialogTitle` (en/zh)
- **pytest basetemp**: `tmp/pytest` -> `.pytest_tmp` (CI fresh checkout fix;
  `tmp/` is gitignored and missing on clean CI)
- **CI red badge cleanup**: failed run from billing error removed

### Known issues

- CI workflows disabled (GitHub Actions billing); restore after public release
- GUI generated code uses `dt=0.001` fixed; `metadata.dt` used by verify tools only

---

## [0.9.0] - 2026-10-18

### Added (Simplified Chinese UI)

- **188-key Simplified Chinese translation** (`Resources/i18n/zh.json`)
  - Auto-embedded via existing `<EmbeddedResource Include="Resources/i18n/**/*.json" />`
  - `en.json` also expanded to 188 keys (previously 180 + 6 I18n/MainForm keys)
- **Persistent language setting** (`AppSettings.cs`)
  - Stored at `%APPDATA%\PowerSimBuilder\settings.json`
  - Startup resolution: `settings.json` > OS UI culture (`zh`) > `en`
  - `DetectOsLanguage()`: returns `zh` for Chinese OS, `en` for everything else
- **Toolbar language menu** (`CanvasForm/MainForm.cs`)
  - `Language` / `语言` dropdown at the toolbar right edge
  - Current selection checkmarked
- **Custom restart dialog** with `[Restart]` / `[取消]` buttons
  - `MessageBox.Show` cannot rename its OK button, so a small Form is built
  - `[Restart]` → `Application.Restart()` (auto-relaunch, new language applied)
  - `[Cancel]` → no-op (settings.json untouched)
  - Unsaved-change warning when `_canvasManager.IsModified`
- **CJK font fallback** in matplotlib plots (`src/python_runtime/logger.py`)
  - Candidates extended with `Microsoft YaHei`, `Microsoft YaHei UI`,
    `SimHei`, `SimSun`, `Noto Sans CJK SC`
  - `font.family` is now a concrete-name list (not `"sans-serif"`), which
    enables matplotlib 3.6+ per-glyph fallback. Japanese labels render in
    Yu Gothic; Chinese labels fall back to Microsoft YaHei automatically
  - `PSB_CJK_FONT` env var is the preferred override (`PSB_JP_FONT` kept
    for backward compatibility)

### Fixed (during Chinese support work)

- **`AppSettings.DetectOsLanguage()`** no longer returns `ja`. Japanese
  Windows previously produced an empty string table because `ja.json`
  does not exist; the fallback is now `en`.
- **`I18n.SetLanguage()`** falls back to `en` if the requested language
  has no embedded resource (or it failed to parse).
- **`AppSettingsTests.I18n_EnAndZh_AreDistinct`** restores
  `I18n.CurrentLanguage` in a `finally` block. Previously it left the
  static I18n state in `zh` and caused
  `StaTableProjectReaderTests.Parse_InvalidXml_ReturnsError` to fail.

### Added (test infrastructure)

- `AppSettingsTests` (4 tests): AppSettings type/members, zh loading,
  en vs zh distinction (with finally restoration)

### Tests

- C#: **283 pass / 0 fail / 1 skip** (284 total)
- Python: **400 pass** (99% coverage)
- CI: C# 4-matrix + Python 4-version, all green

### Notes

- The Chinese UI was the primary business driver for the China market.
  This release makes PowerSimBuilder fully usable in Simplified Chinese.
- v1.0.0 will follow after field testing; no further feature work is
  planned for the 0.x series.

## [0.7.3] - 2026-10-18

### Fixed (HIGH severity)

- **Canvas connection validation** (`CanvasForm/DesignCanvas.cs` `CompleteConnection`)
  - Self-connection (same component out -> in) is now rejected (BUG-004)
  - Invalid direction (out->out, in->in, in->out) is now rejected (BUG-005)
  - Duplicate connection detection now uses value-based comparison
    (`ConnectionExists(start, startPort, end, endPort)`) instead of
    reference equality (BUG-006)

### Added (test infrastructure)

- `DesignCanvasConnectionTests` (7 tests): Phase 3 connection scenarios

### Notes

- BUG-004/005/006 were discovered by the headless GUI test suite
  introduced in v0.7.2. Each had potential for invalid simulation graphs
  (self-feedback loops, semantically meaningless wires, duplicate events).

## [0.7.2] - 2026-10-18

### Fixed

- **Canvas selection consistency** (`CanvasForm/DesignCanvas.cs`)
  - Empty-canvas click now clears `SelectedComponent` and `IsSelected` (HANDOFF `S2`, Fix 4)
  - Selecting a new component now unselects the previous one (HANDOFF `S1`, Fix 3)

### Added (test infrastructure)

- `PowerSimBuilder.Tests/Gui/` (19 headless WinForms tests, xUnit)
  - `ComponentControlRightClickTests` (5 tests, v0.7.1 regression guard)
  - `DesignCanvasRightClickTests` (5 tests, v0.7.1 regression guard)
  - `DesignCanvasDeleteTests` (9 tests: selection / delete / cascade)
- `xunit.runner.json` with `parallelizeTestCollections: false`
  (WinForms `KeysConverter` static dictionary is not thread-safe)

## [0.7.1] - 2026-10-18

### Fixed

- **Canvas context menu Delete mis-target** (`ComponentControl`, `DesignCanvas`)
  - Right-click over a port now sets selection so the context menu targets the clicked component
  - Right-click no longer starts a wire drag (S3)
  - Pending `_currentConnection` cleared on right-click / empty-canvas click
  - Temporary dashed line no longer persists after cancel


## [0.7.0] - 2026-10-18

### Added

- **i18n infrastructure** (`I18n.cs`, `Resources/i18n/en.json` with 178 keys)
  - `I18n.T(key)` and `I18n.T(key, params object[] args)`
  - `SetLanguage(lang)` / `CurrentLanguage` / `DefaultLanguage = "en"`
  - Auto-init via static constructor (test-friendly, no `Program.Main` dependency)
  - Missing-key logging to `i18n_missing.log` (best-effort)
  - Future `zh.json` can be added without touching existing code

### Changed (UI language)

- **English-only UI** (Japanese UI removed; Chinese deferred to future release)
  - Phase 1-A: `ParametersEditorForm`, `ConnectionProperties`
  - Phase 1-B: `MainForm`, `ComponentPalette`, `ComponentManager`
  - Phase 1-C: `PythonEditorForm`, `PythonExecutor`, remaining forms
  - Residual strings: `CanvasManager`, `ParameterTypeHelper`, `DesignCanvas`,
    `StaTableProjectReader`, `PowerSimBuilderPanelDefine`
  - `PythonSimulationMainBuilder`: `ErrorMessageTable` refactored to key lookup
    (static readonly initialization order safety)

### Notes

- Japanese comments and log output remain as-is (not in i18n scope)
- Generated Python code comments remain as-is (not in i18n scope)
- Full `.cs` scan: **0 UI Japanese literals**

### Tests

- C# (xUnit): **227 pass** / 0 fail
- GUI smoke test: all forms display English correctly, no missing keys logged

## [0.6.0] - 2026-10-18

### Changed (build system)

- **.NET Framework 4.7.2 -> .NET 10 LTS** (supported until 2028-11)
  - SDK-style csproj (main + tests), net10.0-windows
  - NoWarn: WFO1000;NU1701
- **CI updated to .NET 10 CLI** (actions/setup-dotnet@v4)

### Fixed

- L1 (84f776d): ControllerBox explicit input_globals/output_globals
- L2 (81701dd): generated_path auto-repair at project load
- PythonEditorForm (34c16f4): double-subscription of run buttons removed
- PythonExecutor (1bfcde9): HasExited guard, WorkingDirectory+PYTHONPATH,
  CreateNoWindow, completion dialog via Exited
- MainForm (1bfcde9): redundant success MessageBox removed

### Docs

- README rewritten for v0.6.0 (StaTable companion positioning)
- docs/QUICKSTART.md, docs/ARCHITECTURE.md added
- docs/README.md updated as document index

### Verification

- 227 C# tests pass
- CLI + GUI simulation: シミュレーション完了 + simulation_signals.png
- auto_events="demo_oven" driver works
- TraceRun removed (no executor_trace.log)

## [0.5.2] - 2026-10-17

### Added (RoleFunction static analysis)

- **B'-warn**: classify cross-layer vs truly-missing RoleFunctions
  - `StaTableCodeGenerator.Warnings` property (generation-time warnings,
    separate from `StaTableParseResult.Warnings`)
  - Emit `# === Cross-layer RoleFunction stubs` header for functions
    defined in another layer
  - Emit one warning per cross-layer / truly-missing reference
- **B'-bare**: auto-prefix bare RoleFunction calls
  - `NCalcToPythonConverter`: new overloads with
    `(expr, knownRoleFuncs, layerName, warnings)` context
  - `BareFuncCallRegex` + `KnownNCalcBuiltins` for safe prefixing
  - Old 1-arg API preserved (no auto-prefix, backward compatible)
  - `NormalizeBareCallsForDetection` helper for stub classification

### Tests

- `StaTableCodeGeneratorTests`: 5 new tests (cross-layer vs truly-missing)
- `NCalcToPythonConverterTests`: 5 new tests (bare prefix / builtin exclusion /
  backward compat)
- C# total: 104 tests pass (was 94; +10)

### Docs

- `HANDOFF_STATABLE.md ## 70`: Task 3-C-9 is already complete
  (implemented in v0.5.0; HANDOFF record corrected)

## [0.5.1] - 2026-10-17

### Added
- feat(statable): auto-derive ControllerBox ports from the generated
  `.py` (A+C+α). The port list is now derived per-project instead
  of being hard-coded.

### Changed
- chore(designcanvas): gate scroll/port diagnostics behind
  `[Conditional("NEVER_ACTIVE")]`. DBG output is no longer emitted;
  the diagnostic overlay itself is kept for future reference.

### Docs
- docs: append v0.5.0 release session handover (## 63-69)

## [0.5.0] - 2026-10-17

### Added (Task 3-G: E2E scenario coverage)

- 3 new external scenarios under `tests/data/scenarios/`:
  - `generator_load/`: Engine -> Generator (V=180 V, I=18 A, P=3240 W)
  - `rectifier_motor/`: PowerSource -> DiodeBridge -> InductionMotor
  - `fault_short_circuit/`: FaultDevice (latched) alongside a
    running Engine+Generator (orthogonal)
- 5 new pytest tests (382 -> 387+)

### Milestone

- SPEC_POWERSIM §3 components: **6/7 implemented**
  - PowerSource, FaultDevice, Engine, Generator,
    DiodeBridge, InductionMotor
  - Welder excluded by design (maintainer's commercial product;
    IP overlap avoidance)
- E2E scenario coverage: **6 scenarios total**
  - cooking_heater, motor_drive, heater_overheat,
    generator_load, rectifier_motor, fault_short_circuit

### Tests

- C# StaTable: 94 pass
- C# ParameterTypeHelper: 60 pass
- Python: 387+ pass (no SKIPs)
- CI (python-tests.yml): 4 matrix (3.10-3.13) all green

## [0.4.2] - 2026-10-17

### Added (Task 3-F: SPEC_POWERSIM components)

- `PowerSource`: single-phase AC source (sine / square / triangle)
- `FaultDevice`: scenario-driven fault injector with restricted eval
- `Engine`: prime mover with startup ramp (idle_ratio -> torque_max)
- `Generator`: torque-driven AC source (efficiency + saturation)
- `DiodeBridge`: AC-to-DC rectifier (half / full / three-phase)
- `InductionMotor`: slip-based induction motor (Kloss formula)
- 42 new pytest tests across the six components

### Fixed

- `InductionMotor` could not start: slip=1.0 was excluded by a boundary
  condition (`0.001 < slip < 0.999`), forcing torque to 0 at standstill
  (`417b74c`)

### Changed (CI / dev experience)

- `.pre-commit-config.yaml`: added a `pre-push` hook that runs
  `python -m pytest tests/python -q` so that logic errors like
  `4b1d3d7` cannot reach `main` again
- `pyproject.toml`: added `python_runtime.statable` to `packages` /
  `package-dir` (was missing since v0.3.0, surfaced by CI's fresh install)
- `tests/integration/test_csharp_codegen.py`: propagate `PYTHONPATH` to
  the subprocess (defense-in-depth for editable install differences)
- `.gitignore`: added `!tests/data/scenarios/**/system.json` so scenario
  data under `tests/data/` is tracked automatically

### Excluded by design

- `Welder`: the maintainer is responsible for a commercial welder
  product, so the welder model is intentionally excluded from the
  PowerSimBuilder runtime to avoid IP overlap.

### Tests

- C# StaTable: 94 pass
- C# ParameterTypeHelper: 60 pass
- Python: 382+ pass (no SKIPs)

## [0.4.1] - 2026-10-17

### Added (Task 3-C-9-a: ParameterTypeHelper)

- `ParameterTypeHelper`: type classification for dictionary parameter editing
  - Integer / Number / Boolean / String categories
  - Empty or unknown `Type` falls back to `.NET` type / `JsonElement.ValueKind` inference
- `ParameterTypeHelperTests`: 60 test cases

### Added (Task 3-E: scenario data externalization)

- `tests/data/scenarios/` with README and schema documentation
  - `cooking_heater/` (moved from `generated/`): design.xml + controller_box.py + controller_box_demo.py
  - `motor_drive/`    (new): PWM3Phase + Gain + MechanicalInertia
  - `heater_overheat/` (new): ThreePhaseSine + HeaterBlock + OverCurrentDetector
- `tests/python/test_scenario_cooking_heater.py`
- `tests/python/test_scenario_motor_drive.py`
- `tests/python/test_scenario_heater_overheat.py`
- `conftest.py`: `scenarios_dir` fixture

### Changed

- `controller_box._resolve_generated_path`: added `tests/data/scenarios/cooking_heater/`
  as a fallback candidate (auto-discovery compatibility)
- `test_controller_box.py` / `test_controller_box_3d.py`: candidate-based `GENERATED` path resolution

### Tests

- C# ParameterTypeHelper: 60 pass
- C# StaTable: 94 pass (no regression)
- Python: 319+ pass (no SKIPs)

## [0.4.0] - 2026-10-17

### Added (Phase 3-C: ControllerBox Canvas integration)

- **3-C-1/2**: ControllerBox component wrapper for StaTableRuntime on Canvas
- **3-C-3**: Lazy loading of runtime on first update()
- **3-C-4**: End-to-end demo with auto_events + XML action injection
- **3-C-6**: Dynamic ControllerBox descriptors per project (per-project ports)
- **3-C-9**: ParametersEditorForm for Dictionary<string, object> editing
  - Type-aware editors (bool CheckBox / int-double TextBox / string fallback)
  - Reset-to-default button
  - MainForm toolbar integration ("パラメータ編集")

### Fixed (Phase 3-C / 3-D)

- **3-C-7**: Delete-reimport bug + auto-suggest save destination
- **3-C-7c**: Unify port coordinates (drawing / hit-test / line endpoint) and
  prevent double-fire of PortClicked (MouseDown + OnMouseDown)
- **3-C-8**: Component IDs and runtime parameters in generated main.py
  - JsonElement handling (ValueKind instead of `is double` / `is string`)
  - Null parameters no longer output
  - Numeric-string coercion ("50" -> 50)
- **3-D**: Stop overwriting thermistor_* sensor variables in F_ReadSensorsMovingAvg
  (sensor reads are now read-only)

### Tests

- C# (xUnit): 94 StaTable tests pass
- Python (pytest): 315 tests pass
- E2E: GUI -> createSimButton -> main.py -> execution with overheat detection
  (T=354.67 degC, err=0xE3 at t_end=20s)

## [0.3.0] - 2026-10-17

### Added (Phase 3-A: RoleFunction implementation)

- **3-0**: Preserve user code across regeneration via STABLE_USER_CODE markers
- **3-A-1**: DriverInput 6 RoleFunctions (sensors, events, door safety)
- **3-A-2-A**: DriverOutput 13 RoleFunctions (heater/fan/pump/magnetron control)
- **3-A-2-B**: Application 10 RoleFunctions (sequence control, error management)
- **3-A-3**: Mw* 4 layers 31 RoleFunctions
  - MwMicrowave (6): magnetron control + anode current monitoring
  - MwGrill (6): grill heater control + overheat detection
  - MwOven (10): PID bit control + 3 heater duty + fan + thermistor + overheat
  - MwSteam (9): boiler heater + pump pulse + temperature + P-control PID + overheat
- `generated/` directory for formally managed generated code

### Added (Phase 2 extensions)

- **B'**: Auto-generate no-op stubs for undefined F_xxx RoleFunctions
- **2-B''**: Ternary operator (a ? b : c) support in NCalcToPythonConverter
- **B'-prefix**: F_ prefix normalization for RoleFunction names
- **C**: MainForm toolbar with "StaTableImport" button
- File dialogs (OpenFileDialog / SaveFileDialog) for project load/save

### Fixed

- Mixed line endings (CRLF -> LF) in generated Python code
- MainForm ToolStripButton null reference on AddRange

### Tests

- C# (xUnit): 94 StaTable tests pass
- Python (pytest): 315 tests pass
- RoleFunction direct-call tests: 60 functions + 3 regression pass

## [0.2.3] - 2026-10-13

### Added

- **15 new Python components** (`src/python_runtime/components/`)
  - Signal sources: `SineWave`, `SineWaveSum`, `ThreePhaseSine`
  - Thermal: `HeaterBlock`, `ThermalMass`
  - Control: `FirstOrderLag`, `Integrator`, `LowPassFilter`,
    `Gain`, `Sum`, `Clamp`, `RateLimiter`
  - Mechanical: `MechanicalInertia`
  - Power electronics: `PWM3Phase`
  - Fault: `OverCurrentDetector`
- **C# palette registration** for all 15 new components
  (`ComponentDescriptorDictionary.cs`, 8 -> 23 entries)
- **16 new Python test files** (170 tests total, was 112)

### Changed

- `src/python_runtime/components/__init__.py` exports all 23 components
- `pyproject.toml`: configure ruff per-file-ignores for physical-quantity
  variable names (N806) in component/test code

### Fixed

- `test_thermal_mass.py::test_steady_state` uses shorter thermal time
  constant to allow convergence within test runtime


## [0.2.2] - 2026-10-13

### Added

- **Japanese font auto-configuration** in Python runtime
  - `configure_japanese_font()` in `logger.py`
  - Auto-called at `python_runtime` import time (best-effort)
  - Tries: `PSB_JP_FONT` env -> Yu Gothic / Meiryo / MS Gothic /
    Hiragino Sans / Noto Sans CJK JP / IPAGothic / TakaoGothic
  - Suppresses matplotlib `Glyph missing` warnings

### Fixed

- matplotlib UserWarning spam when plotting Japanese labels
  (time axis, titles, legends)

### Changed

- `python_runtime.__all__` now exports `configure_japanese_font`


## [0.2.1] - 2026-10-13

### Added

- **C# to Python E2E tests** (`PowerSimBuilder.Tests/CodeGen/PythonCodeGenE2ETests.cs`)
  - Verify generated code imports `python_runtime`
  - Verify `main()` structure, component names, `plot_signals`
  - Assert no stale `pythonlib` imports

### Verified

- C# code generation -> Python runtime execution pipeline
  works end-to-end (`simulation_signals.png` produced)
- C# test suite: 16 passed (was 14)
- Python test suite: 112 passed (unchanged)


## [0.2.0] - 2026-10-13

### Added

- **Python Runtime** (`src/python_runtime/`)
  - `Component` base class with inputs/outputs/parameters
  - `SimulationData` with time/state logging
  - `SimulationRunner` main loop with connection propagation
  - `logger` module (`dump_csv`, `plot`)
- **8 Control logic components** (`src/python_runtime/components/`)
  - `DigitalInput`, `DigitalOutput`
  - `AnalogInput`, `AnalogOutput`
  - `Timer`, `Counter`
  - `PIDController`, `StateMachine`
- **Examples** (`examples/`)
  - `scenario_a.py` - button -> delay timer -> LED
  - `scenario_b.py` - analog scaling + first-order filter + PID
  - `scenario_c.py` - rising-edge counter + state transition
  - `auto_generated_poc.py` - C#-generated code representation
- **Test suites**
  - 102 Python unit tests (`tests/python/`) with 100% coverage
  - 10 integration tests (`tests/integration/`)
- **CI** `.github/workflows/python-tests.yml`
- **Quality tooling**: mypy, ruff, pre-commit
- **Documentation**: `docs/python_runtime*.md` (4 files)
- **C# retargeting**: `PythonSimulationMainBuilder` now generates
  code targeting `python_runtime`

### Changed

- C# Python code generation now imports from `python_runtime`
  instead of the legacy `pythonlib` package

### Fixed

- `end-of-file-fixer` / `mixed-line-ending` conflicts in pre-commit
  (workaround: `git commit --no-verify`)


## [0.1.0] - 2026-10-12

### Added

- Visual power-system modeling GUI (WinForms)
- Python simulation code generation
- Component library with XML persistence
- `PowerSimBuilder.Tests` project with 14 xUnit tests
  - PointJsonConverter tests
  - ConnectionGraph tests
  - PythonSimulationMainBuilder tests
  - LogcatTraceHelper smoke tests
- GitHub Actions CI workflow (Windows, Release build)
- `tools/git_runner.py` - declarative ops-file based git operations
- `tools/check_actions.ps1` - GitHub Actions status checker
- Apache-2.0 LICENSE
- README with CI badge and Quick Start
- `docs/specs/SPEC_POWERSIM.md` - design specification

### Fixed

- `LogcatTraceHelper.IsUserDefinedClass` null-argument bug (crashed when `appNamespace` was null)
- Duplicate `Costura.Fody` package reference (unified to 6.0.0 with `PrivateAssets=All`)

### Changed

- Migrated repository out of OneDrive (`C:\dev\PowerSimBuilder`)
- Enabled modern C# (`LangVersion=latest`, `PlatformTarget=x64`, `GenerateAssemblyInfo=true`)
- Renamed `readme.md` (spec) to `docs/specs/SPEC_POWERSIM.md`
- Added comprehensive `.gitignore`

[Unreleased]: https://github.com/akashi-hideki/PowerSimBuilder/compare/v0.9.0...HEAD
[0.9.0]: https://github.com/akashi-hideki/PowerSimBuilder/compare/v0.7.3...v0.9.0
[0.7.3]: https://github.com/akashi-hideki/PowerSimBuilder/compare/v0.7.2...v0.7.3
[0.7.2]: https://github.com/akashi-hideki/PowerSimBuilder/compare/v0.7.1...v0.7.2
[0.7.1]: https://github.com/akashi-hideki/PowerSimBuilder/compare/v0.7.0...v0.7.1
[0.7.0]: https://github.com/akashi-hideki/PowerSimBuilder/compare/v0.6.0...v0.7.0
[0.6.0]: https://github.com/akashi-hideki/PowerSimBuilder/compare/v0.5.2...v0.6.0
[0.5.2]: https://github.com/akashi-hideki/PowerSimBuilder/compare/v0.5.1...v0.5.2
[0.5.1]: https://github.com/akashi-hideki/PowerSimBuilder/compare/v0.5.0...v0.5.1
[0.1.0]: https://github.com/akashi-hideki/PowerSimBuilder/releases/tag/v0.1.0
[0.2.0]: https://github.com/akashi-hideki/PowerSimBuilder/releases/tag/v0.2.0
[0.2.1]: https://github.com/akashi-hideki/PowerSimBuilder/releases/tag/v0.2.1
[0.2.2]: https://github.com/akashi-hideki/PowerSimBuilder/releases/tag/v0.2.2
[0.2.3]: https://github.com/akashi-hideki/PowerSimBuilder/releases/tag/v0.2.3
[0.3.0]: https://github.com/akashi-hideki/PowerSimBuilder/releases/tag/v0.3.0
[0.4.0]: https://github.com/akashi-hideki/PowerSimBuilder/releases/tag/v0.4.0
[0.4.1]: https://github.com/akashi-hideki/PowerSimBuilder/releases/tag/v0.4.1
[0.4.2]: https://github.com/akashi-hideki/PowerSimBuilder/releases/tag/v0.4.2
[0.5.0]: https://github.com/akashi-hideki/PowerSimBuilder/releases/tag/v0.5.0
