# Architecture

Internal architecture of PowerSimBuilder (**v1.19.0**, `.NET 10 WinForms x64` + `Python 3.10+`).

For module-level schemas, state flows, and API contracts, see the Detailed Design Documents:
- [Detailed Design Document (English)](DETAILED_DESIGN.en.md)
- [详细设计说明书 (简体中文)](DETAILED_DESIGN.zh.md)

## Layers

```text
┌────────────────────────────────────────────────────────────────────────────┐
│  UI Layer (C# / WinForms, .NET 10)                                         │
│    CanvasForm/     MainForm, DesignCanvas, ComponentControl,               │
│                    ComponentPalette, ParametersEditorForm,                 │
│                    SubsystemLibraryForm, SimulationHistoryForm,            │
│                    PlotSignalsForm, PlotPresetStore, ProjectArchive        │
│    ComponentEdit/  PythonEditorForm (+Physics), EditPanel,                 │
│                    RegisterSubsystemDialog, PhysicsConnectionDialog,       │
│                    RoleFunctionAssistantForm, RoleTempPreviewForm,
│                    AiPromptAssistantForm          │
└────────────────────────────────────┬───────────────────────────────────────┘
                                     │
         ┌───────────────────────────┼───────────────────────────┐
         ▼                           ▼                           ▼
┌─────────────────────┐   ┌───────────────────────┐   ┌──────────────────────┐
│ StaTableIntegration │   │ Subsystem & Physics   │   │ SimulationGenerate   │
│ StaTableProject     │   │ parts/Subsystem       │   │ PythonSimulation     │
│   Reader            │   │   Exporter.cs         │   │   MainBuilder        │
│ StaTableCode        │   │ parts/Subsystem       │   │ PythonExecutor       │
│   Generator         │   │   ComponentScanner.cs │   │ LivePlotMonitorForm  │
│ NCalcToPython       │   │ parts/PsblogImport    │   │ PsblogParser         │
│   Converter         │   │   Form.cs             │   │                      │
│ PortSelectorDialog  │   └───────────┬───────────┘   └──────────┬───────────┘
└────────┬────────────┘               │                          │
         │ generates *_powersim.py    │ exports / packages       │ generates demo_main.py
         ▼                            ▼                          ▼
┌────────────────────────────────────────────────────────────────────────────┐
│  Python Tools & Runtime Layer (Python 3.10+)                               │
│    python_runtime.statable    7-layer state machine runtime                │
│    python_runtime.components  Control/power/motor/thermal/RecordedSignal   │
│    user_components/<Name>/    Hierarchical subsystems (subsystem.py/yaml)  │
│    python_runtime.live_plot   4-in-1 plt.ion() & PSB_LIVE:/PSB_CONTROL_FILE │
│    tools/export_subsystem.py  Parameter/port/versioning subsystem compiler │
│    tools/package_subsystem.py .psbsubsystem ZIP packager w/ transitive deps│
│    tools/role_function_assistant.py  C-to-Py, source locator, sandbox test │
│    tools/ai_prompt_assistant.py  Free-Plan prompt slimming & AST reply check│
│    tools/gemini_subsystem_assistant.py Optional Gemini Interactions helper   │
└────────────────────────────────────────────────────────────────────────────┘
```

## Key Modules & Responsibilities

| Module | Responsibility |
|---|---|
| `DesignCanvas` / `ComponentControl` | Visual block editing, port hit-testing, signal wiring, internal subsystem dispatch, persistent `G1#1` plot badges/color rings, live signal focus highlight, right-click `MenuTogglePlotSignal` |
| `ComponentPalette` / `SubsystemComponentScanner` | Component scanning, `user_components/*/subsystem.yaml` metadata & `port_metadata` parsing, rich tooltips |
| `SubsystemExporter` / `tools/export_subsystem.py` | Externalized `self.parameters`, port mapping (`--port-map`), versioning (`versions/`), cycle checks, atomic staging + `ast.parse` |
| `tools/package_subsystem.py` / `SubsystemLibraryForm` | Package `.psbsubsystem` archives (with transitive `dependencies/`), import/place/edit subsystems |
| `StaTableCodeGenerator` / `ControllerBoxDescriptorBuilder` | StaTable XML -> `*_powersim.py` preserving `# STABLE_USER_CODE_START..END` blocks |
| `RoleFunctionAssistantForm` / `tools/role_function_assistant.py` | Relocated/missing XML & C source resolution (`.psbrole_paths.json`), C stub detection (`c_stub` vs `c_implemented`), C-to-Py conversion, single-function sandbox `--test-func`, `.psbrole.json` packs |
| `AiPromptAssistantForm` / `tools/ai_prompt_assistant.py` | Free-Plan Web Chat / Gemini API hybrid prompt builder (auto-tracks `I18n.CurrentLanguage`, multi-line Goal modal, 2-pane `2a Raw -> 2b Extracted Python` `ast.parse` preview, last `stderr` capture) |
| `RoleTempPreviewForm` | Selectable Temporary Conversion Review Window (diff, inline edit, `ast.parse` validation, `.py` export, selective apply) |
| `PlotSignalsForm` / `PlotPresetStore` | Interactive plot signal selector (branching-wire deduplication, inputs/outputs, ordering, colors, `YMin`/`YMax`), layout presets (`multiaxis`/`stacked`/`overlay`, `MaxPerGraph`, balanced splitting, JSON presets), script sync & `.psbproj` persistence |
| `PythonSimulationMainBuilder` / `PythonExecutor` / `LivePlotMonitorForm` | Builds `demo_main.py`, streams throttled `PSB_LIVE:` telemetry to `LivePlotMonitorForm` (layout-aware multiaxis/stacked/overlay, Pause/Resume/Stop/Restart, `Save PNG...`), supports `plt.ion()` (`live_plot.py`), keeps interactive Matplotlib for legacy `plt.show()` scripts |
| `ProjectSimulationWorkspace` / `SimulationZipExporter` / `SimulationHistoryForm` | Manages per-project `generated/`, `components/`, `user_components/`, and immutable `runs/` snapshot folders, tracks `CanvasHash` and SHA-256 edit state via `run_manifest.json`, restores past runs, and exports standalone executable simulation `.zip` bundles |
| `PsblogParser` / `PsblogImportForm` | Parses `psblog/v1` UART hardware logs, classifies waveforms, places `RecordedSignal` blocks |

## Verification Scope (v1.19.0)

- **`tools/verify_all.ps1` & FlaUI `PowerSimBuilder.UITests`**: Known traps (`check_known_traps.py`), Debug build, `.psbproj`/PID/`psblog` verifiers, FlaUI `PowerSimBuilder.UITests` (`53 passed, 1 skipped` + `Capture_01..23`)
- **Python Feature & Quantitative Suites**: `tests/test_subsystem_export_qa.py` + `tests/test_subsystem_quantitative_eval.py` + `tests/test_role_function_assistant.py` + `tests/test_role_function_quant_eval.py` + `tests/test_ai_prompt_assistant.py` + `tests/test_live_plot.py` + `tests/test_build_installer.py` (`86 passed`), plus `tests/python/` (`537 passed`)
- **C# Unit Tests (`PowerSimBuilder.Tests`)**: `827 passed, 2 skipped` (`FullyQualifiedName!~PythonEditorFormPhysicsTests`), including `PlotSignalSelectionTests`, `ProjectSimulationWorkspaceTests`, `SimulationZipExporterTests`, and `LivePlotMonitorTests`
