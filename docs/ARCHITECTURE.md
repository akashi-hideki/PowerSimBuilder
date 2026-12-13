# Architecture

Internal architecture of PowerSimBuilder (**v1.16.0**, `.NET 10 WinForms x64` + `Python 3.10+`).

For module-level schemas, state flows, and API contracts, see the Detailed Design Documents:
- [Detailed Design Document (English)](DETAILED_DESIGN.en.md)
- [详细设计说明书 (简体中文)](DETAILED_DESIGN.zh.md)

## Layers

```text
┌────────────────────────────────────────────────────────────────────────────┐
│  UI Layer (C# / WinForms, .NET 10)                                         │
│    CanvasForm/     MainForm, DesignCanvas, ComponentControl,               │
│                    ComponentPalette, ParametersEditorForm,                 │
│                    SubsystemLibraryForm, ProjectArchive                    │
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
│   Generator         │   │   ComponentScanner.cs │   │ PsblogParser         │
│ NCalcToPython       │   │ parts/PsblogImport    │   │                      │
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
| `DesignCanvas` / `ComponentControl` | Visual block editing, port hit-testing, signal wiring, internal subsystem double-click/menu dispatch |
| `ComponentPalette` / `SubsystemComponentScanner` | Component scanning, `user_components/*/subsystem.yaml` metadata & `port_metadata` parsing, rich tooltips |
| `SubsystemExporter` / `tools/export_subsystem.py` | Externalized `self.parameters`, port mapping (`--port-map`), versioning (`versions/`), cycle checks, atomic staging + `ast.parse` |
| `tools/package_subsystem.py` / `SubsystemLibraryForm` | Package `.psbsubsystem` archives (with transitive `dependencies/`), import/place/edit subsystems |
| `StaTableCodeGenerator` / `ControllerBoxDescriptorBuilder` | StaTable XML -> `*_powersim.py` preserving `# STABLE_USER_CODE_START..END` blocks |
| `RoleFunctionAssistantForm` / `tools/role_function_assistant.py` | Relocated/missing XML & C source resolution (`.psbrole_paths.json`), C stub detection (`c_stub` vs `c_implemented`), C-to-Py conversion, single-function sandbox `--test-func`, `.psbrole.json` packs |
| `AiPromptAssistantForm` / `tools/ai_prompt_assistant.py` | Free-Plan Web Chat / Gemini API hybrid prompt builder (auto-tracks `I18n.CurrentLanguage`, multi-line Goal modal, 2-pane `2a Raw -> 2b Extracted Python` `ast.parse` preview, last `stderr` capture) |
| `RoleTempPreviewForm` | Selectable Temporary Conversion Review Window (diff, inline edit, `ast.parse` validation, `.py` export, selective apply) |
| `PythonSimulationMainBuilder` / `PythonExecutor` | Builds `demo_main.py` (`user_components.<Name>.subsystem` + `input_globals`/`output_globals`), executes with `MPLBACKEND=Agg` |
| `PsblogParser` / `PsblogImportForm` | Parses `psblog/v1` UART hardware logs, classifies waveforms, places `RecordedSignal` blocks |

## Verification Scope (v1.16.0)

- **`tools/verify_all.ps1`**: Known traps (`check_known_traps.py`), Debug build, `.psbproj`/PID/`psblog` verifiers, FlaUI `PowerSimBuilder.UITests` (`51 passed, 1 skipped` + targeted E2E suites)
- **Python Feature & Quantitative Suites**: `tests/test_subsystem_export_qa.py` + `tests/test_subsystem_quantitative_eval.py` + `tests/test_role_function_assistant.py` (`57 passed`), plus `tests/python/`
- **C# Unit Tests (`PowerSimBuilder.Tests`)**: `786 passed, 2 skipped` when excluding pre-existing modal-blocking `PythonEditorFormPhysicsTests`
