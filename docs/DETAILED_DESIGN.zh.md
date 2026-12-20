# PowerSimBuilder 详细设计说明书 (v1.17.0)

> **适用版本**：PowerSimBuilder v1.17.0（`.NET 10 WinForms x64` + `Python 3.10+`）
> **关联文档**：[用户手册 (EN)](MANUAL_STATABLE_MCU_EVALUATION.en.md) · [用户手册 (ZH)](MANUAL_STATABLE_MCU_EVALUATION.zh.md) · [架构概览](ARCHITECTURE.md) · [MCU 厂商扩展包规范 (ZH)](SPEC_MCU_VENDOR_PACK.zh.md)

---

## 1. 系统概述与核心设计原则

PowerSimBuilder 是面向 [StaTable](https://github.com/akashi-hideki/StaTable) 的软硬件闭环仿真伴侣工具，打通以下三条核心链路：
1. **离散控制逻辑**：从 StaTable XML 导入的 7 层状态机控制器（`*_powersim.py`），并将手写/转换的角色函数（Role Function）隔离在 `# STABLE_USER_CODE_START..END` 区间内。
2. **物理被控对象动态**：标准 Python 物理组件（`python_runtime.components`）、Co-Simulation FMU（`PhysicsConnectionDialog`）以及实机单片机串口信号日志（`.psblog`）。
3. **可复用层级子系统**：将画布电路编译为参数化 Python 组件（`user_components/<Name>/`），并通过 `.psbsubsystem` 分发包在团队间共享。

关键设计约束：
- **单一事实来源（Single Source of Truth）**：StaTable XML 定义状态转移、事件、`SystemVariables` 与角色函数声明；XML 之外的角色函数实现体统一保存在 `# STABLE_USER_CODE_START:<Layer>.<Func>` ～ `# STABLE_USER_CODE_END:<Layer>.<Func>` 内。
- **零误覆盖保护**：C 转 Python 或启发式生成的批量结果默认进入临时审查窗口（`RoleTempPreviewForm`）；`c_stub`、`missing_in_c` 以及 Python 端已实现的 `protected` 函数默认 `apply_default=False`。
- **原子暂存与语法校验**：子系统导出器与代码助手均先在暂存区校验 Python 标识符（排除关键字）和语法（`ast.parse`），确认无误后再更新目标代码或目录。

---

## 2. 分层软件架构与模块清单

| 层级 | 目录 / 程序集 | 核心类型 / 文件 | 主要职责 |
|---|---|---|---|
| **桌面 UI 层** | `CanvasForm/` | `MainForm`（`menuStripMain` + `toolStrip1`）, `DesignCanvas`, `ComponentControl`, `ComponentPalette`（`subsystemLibraryButton`）, `ParametersEditorForm`, `SubsystemLibraryForm`, `ProjectArchive`, `ProjectFileV2` | 体系化顶部菜单、单行快捷工具栏、面板底部子系统库入口、画布编辑与 `.psbproj` 读写 |
| **编辑器与向导** | `ComponentEdit/` | `PythonEditorForm`, `PythonEditorForm.Physics`, `EditPanel`, `RegisterSubsystemDialog`, `SubsystemPackageDialogs`, `PhysicsConnectionDialog`, `McuInterruptAssistantForm`, `RoleFunctionAssistantForm`, `RoleTempPreviewForm`, `AiPromptAssistantForm` | Scintilla5 编辑、FMU 物理连线、子系统分发包打包、5步 MCU/TIM 与中断向导、角色函数与 AI 助手 |
| **StaTable 集成** | `StaTableIntegration/` | `StaTableProjectReader`, `StaTableImportForm`, `StaTableCodeGenerator`, `NCalcToPythonConverter`, `ControllerBoxDescriptorBuilder`, `PortSelectorDialog` | XML 解析、NCalc 条件/动作转换、I/O 端口挑选、`*_powersim.py` 生成 |
| **组件与打包** | `parts/` | `SubsystemExporter`, `SubsystemComponentScanner`, `PsblogImportForm` | 子系统导出/导入/扫描与 `.psblog` 导入的 C#–Python 桥接 |
| **仿真与解析** | `SimulationGenerate/` | `PythonSimulationMainBuilder`, `PythonExecutor`, `PsblogParser`, `PsblogTraceDto` | 生成 `demo_main.py`、执行仿真（`MPLBACKEND=Agg`）、解析 UART 波形日志 |
| **CLI 与 AI 工具** | `tools/` | `export_subsystem.py`, `package_subsystem.py`, `role_function_assistant.py`, `ai_prompt_assistant.py`, `gemini_subsystem_assistant.py`, `check_known_traps.py`, `verify_all.ps1` | 独立子系统编译器、C 扫描与转换器、单函沙盒运行器、Gemini 辅助与全量回归验证 |

---

## 3. StaTable 集成与非 XML 角色函数编写助手（Phases 1–3）

StaTable XML（`<SharedLibraries><RoleFunctionLibrary>`）仅保存角色函数的声明元数据（`name`、`namespace`、`title`、`description`），不包含 C/Python 函数体。为此设计了由 `tools/role_function_assistant.py`、`RoleFunctionAssistantForm` 与 `RoleTempPreviewForm` 构成的三阶段体系。

### 3.1 控制器契约与代码保留机制
- `StaTableCodeGenerator.GenerateToFile()` 在 XML 重新生成时会提取并保留现有 `# STABLE_USER_CODE_START:<Layer>.<Func>` ～ `# STABLE_USER_CODE_END` 内的用户代码。
- 只要当前打开的文件含有 `# STABLE_USER_CODE_START` 标记，`PythonEditorForm` 即启用右上角 **`Assist Role...`**（`btnRoleAssistant`）、右键菜单 **`Assist Role Function...`** 以及左侧面板 **`+Import C`**（`HandleImportCRequested()`）。

### 3.2 Phase 1 — 移动/缺失源文件定位与 C 端存根判别
1. **多级路径发现（`discover_xml_path_info`, `discover_c_sources`）**：
   - 解决工程跨目录或跨机迁移后，文档头 `Source file:` 或历史 C 目录路径失效的问题。
   - XML 检索顺序：`--xml` 显式路径 → 文档记录路径（`found`）→ `.psbrole_paths.json` 缓存 → `code_file` 上级、`tests/data/scenarios/`、`examples/` 及相邻 `StaTable*/samples/` 有界搜索（`relocated`）。
   - C/H 检索顺序：`--c-dir` / `--c-file` → 缓存的 `c_dirs` → XML 同级及相邻 `src/`、`role/`、`include/`、`common/` → 本地 C 目录（自动跳过 `bin`、`obj`、`.git`、`tmp` 等目录）。
   - 用户通过 **[Locate XML...]** / **[Locate C Folder...]** 手动定位后，传 `--save-paths` 持久化至 `.psbrole_paths.json`。
2. **C 函数解析与存根分类（`extract_c_functions_from_file`, `classify_c_body`）**：
   - 使用忽略注释和字符串字面量的括号配对扫描器 `_extract_balanced_brace_block`，识别 `/* STABLE_USER_CODE_START:Layer.Func */` 块、C 函数定义（`int F_xxx(...) { ... }` / `int Layer_xxx(...) { ... }`）以及 `.h` 原型声明。
   - 精确分类：
     - `c_implemented`：存在有效 C 逻辑语句（可参与转换）。
     - `c_stub`：仅 `.h` 声明（`is_prototype=True`）、空函数体 `{ }`、仅 `return 0;`/`return;`/`return true|false;`、或仅含 `(void)ctx;` / `UNUSED(...)` / `TODO` 注释。
     - `missing_in_c`：存在于 XML/`*_powersim.py`，但在扫描到的 C 文件中未找到。
   - 通过 `--scan-c` 输出结构化 JSON，并在 `RoleFunctionAssistantForm` 顶部状态栏及列表 `C` 列（`c_impl` / `c_stub` / `missing`）直观展示。

### 3.3 Phase 2 — 可选临时转换审查窗口
- `RoleFunctionAssistantForm` 顶部提供 **`Temp Window on Auto-Convert`** 复选框（默认勾选），并在底部提供单函数预览入口 **`Temp Window...`**（`btnOpenTempSingle`）。
- `--batch-convert-c` 生成带有保护标记的候选清单：
  - `c_convert`（`apply_default=true`）：`c_implemented` 且语法通过，同时 Python 端当前为未实现存根。
  - `c_protected`（`apply_default=false`）：Python 端已有实现，默认禁止覆盖（除非指定 `--include-protected` 或用户手动勾选）。
  - `c_stub_skipped` / `missing_in_c`（`apply_default=false`）：默认跳过（若开启 `--fallback-heuristic` 可提供离线草案，仍默认不勾选）。
- `RoleTempPreviewForm` 功能：
  - 左侧带勾选框列表（`Apply | Function | Layer | Source | Py`）及 **`Check Safe Defaults`** / **`Uncheck All`**。
  - 右侧上下分栏：上方只读显示 **原 C 实现 / 现有 Python**，下方可编辑 **临时转换后的 Python**（支持 `--validate-batch` `ast.parse` 语法检查）。
  - **`Save Temp .py...`**（`BuildTempPyFileText` / `--write-temp`，统一将路径反斜杠转为 `/`）可在不修改正式文件的情况下导出独立临时 `.py` 文件；**`Apply Checked (N)`** 仅应用已勾选项。

### 3.4 Phase 3 — 增强 C→Python 转换、XML 上下文、沙盒测试与 `.psbrole.json`
- **C→Python 转换增强（`convert_c_snippet_to_python`）**：
  - 清除 C 类型强转（`(uint8_t)`、`(float)` 等）和整数后缀（`100U`、`0UL`）。
  - 支持括号包裹及嵌套三目运算符（`_convert_c_ternary`：`cond ? a : b` → `(a if cond else b)`）、`MIN`/`MAX`/`ABS`/`CLAMP`、`ctx->data.x++`/`--` 与复合赋值（`+=`、`-=`、`*=`、`/=`、`&=`、`|=`），并将未支持语法（`for`、`switch`、预处理指令）标记为 `# [C-REVIEW]`。
- **XML 上下文与检索**：
  - `parse_xml_metadata()` 提取 `<SystemVariables>` 的类型/单位/描述（`var_meta`）及每个函数的调用方迁移（`called_by`）。
  - `RoleFunctionAssistantForm` 增加关键词搜索、Layer 筛选、`Py Impl / C Impl` 进度统计、`Called by:` 展示与全局变元选中提示。
- **单函数沙盒测试（`--test-func`, `Test Body`）**：
  - `test_role_function_body()` 在隔离 `_SandboxController` 中加载 `GLOBAL_VARIABLES` 默认值并叠加用户输入的参数（`k=v`），返回执行状态、`return_value`、`changed_globals`（前后差分）和 `undefined_globals`（未定义全局变量拼写告警）。
- **可移植角色包（`.psbrole.json`）**：
  - `--export-pack` 导出所有已实现函数体（`psbrole/v1`）；`--import-pack` 导入并送入 `RoleTempPreviewForm` 进行保护性合并。

### 3.5 AI 提示词助手（`AiPromptAssistantForm`, `tools/ai_prompt_assistant.py` — v1.16.0）
- **免费版 Web AI + API 混合工作流**：无需付费 API 密钥即可离线生成紧凑提示词并一键复制到**任意 AI 对话工具**（包括 Qwen、DeepSeek 等国内可用的 AI 服务及各类免费网页版 AI）；在支持的环境中若配置 `GEMINI_API_KEY` 也可直接调用并在限流/失败时自动降级回复制模式。
- **上下文精简与语言自适应**：提示语言自动跟随 `I18n.CurrentLanguage`（`en` / `zh`）；长文件自动保留头部、端口/全局变量与光标窗口，失败运行自动附加 `PythonExecutor` `stderr`；Goal 支持单行摘要与双击打开多行详情编辑窗（`Ctrl+Enter` 保存）。
- **双栏净码提取（`2a` -> `2b`）**：左侧粘贴原始回复，右侧仅展示剔除 Markdown 噪音后的可执行 Python 代码并通过 `ast.parse` 语法检查，Step 3 明确标注目标行号/角色块（`插入到光标处（第 N 行）` / `应用角色函数块` / `临时审查窗口...`）。

---

## 4. 可复用与层级化子系统设计（Phases 1–4）

| 模块/能力 | 相关文件 | 设计契约 |
|---|---|---|
| **参数外部化与重名消歧** | `export_subsystem.py`, `PythonSimulationMainBuilder.cs` | 提取内部组件参数至 `self.parameters`，重名参数按 `<Instance>.<Param>` 消歧，并在每次 `update()` 前同步回内部组件。 |
| **端口重映射与元数据** | `RegisterSubsystemDialog.cs`, `SubsystemExporter.cs`, `export_subsystem.py`, `SubsystemComponentScanner.cs` | 支持 `--inspect-ports` 发现与 `--port-map` 外部重命名，并将 `unit` / `description` (`port_metadata`) 写入 `subsystem.yaml` 用于面板与画布提示。 |
| **安全性与修改标记保护** | `export_subsystem.py`, `RegisterSubsystemDialog.cs`, `MainForm.cs` | 校验 Python 标识符与关键字；拓扑排序检测代数环并输出警告；临时目录生成 + `ast.parse` 原子替换；临时保存 `.psbproj` 时保持 `DesignCanvas.IsModified` 不被清零，覆盖注册时原地刷新面板项。 |
| **内部编辑与版本管理** | `export_subsystem.py`, `ComponentPalette.cs`, `DesignCanvas.cs` | 保存 `source_project.psbproj`、`port_map.json`、`versions/vX.Y.Z/` 与历史记录，支持 `Open Internal...`、`Re-register Subsystem...`、`Version History...` 及 `--restore-version`。 |
| **层级嵌套与包分发** | `export_subsystem.py`, `package_subsystem.py`, `SubsystemLibraryForm` | 子系统通过 `from user_components.<Name>.subsystem import <Name>` 嵌套引用，检测直接/传递循环依赖并在 `subsystem.yaml` 记录 `dependencies`；`package_subsystem.py` 打包含传递依赖的 `.psbsubsystem` 压缩包。 |
| **可选 Gemini AI 辅助** | `tools/gemini_subsystem_assistant.py`, `tools/role_function_assistant.py` | 配置 `GEMINI_API_KEY` 时通过 `google-genai` Interactions API（`gemini-4-hydrogen`、`store=False`）生成结构化建议，不可用时无缝回退至离线启发式引擎。 |

---

## 5. 仿真代码生成、FMU 物理集成与 `.psblog` 日志链路

1. **仿真代码生成（`PythonSimulationMainBuilder`）**：生成 `demo_main.py`，正确区分 `user_components.<Name>.subsystem` 与标准组件，支持带点号的子系统端口名映射、`input_globals` / `output_globals` 传递及加载时 `generated_path` 自动修复。
2. **子进程执行与实时波形监视（`PythonExecutor`, `LivePlotMonitorForm`, `python_runtime.live_plot` — v1.17.0 / v1.18.0）**：
   - **方法 B（C# 实时监视器，默认开启）**：即使画布/编辑器传入 `SilentMode = true`，只要 `!ForceHeadlessBackend` 且脚本包含 `LivePlotSession` / `PSB_LIVE:`，即启用 `PSB_LIVE_STREAM=1`，通过 `0.15s` 节流 JSON 遥测驱动 `1530 x 680` 原生 GDI+ 示波器，每图聚合 **4 路信号与左右 4 色独立 Y 轴**（支持切换 `Stacked (1/图)`）。
   - **方法 A（Python `plt.ion()`，独立脚本运行默认／编辑器右键可选）**：生成 `17.2` 英寸宽的 4 合 1 实时窗口，内置 `Pause` / `Stop` 按钮与 `Space` / `q` / `Esc` 快捷键及 `close_event` 即时中断。
   - **旧脚本与非 LivePlot 脚本兼容**：`PythonExecutor.ResolvePlotEnvironment` 仅在目标脚本集成了 `LivePlotSession` / `PSB_LIVE:`（或 `ForceHeadlessBackend = true`）时启用 `MPLBACKEND=Agg` 与 `PSB_SUPPRESS_FINAL_SHOW=1`，确保传统 `plt.show()` 脚本正常弹出 Matplotlib 图形窗口。
   - 通过 `PSB_CONTROL_FILE` 支持运行中 **暂停 / 继续 / 优雅停止 / 重新运行**，并提供 **`保存PNG...`**（`2400 x 1000`）；`_monitorDismissedThisRun` / `_isClosing` 防止停止后关闭窗口引发重开；`BtnOpenFolder_Click` 使用 `UseShellExecute = true` 适配 .NET 10。
3. **交互式绘图信号选择、预设与画布可视化高亮（`PlotSignalsForm`, `PlotPresetStore`, `DesignCanvas`, `ComponentControl` — v1.19.0）**：
   - `PlotSignalCatalog` 扫描画布组件端口并对多分支输出连线去重（`BuildAutoSignals`），支持 `signals`（含 `section` 与 `'ylim'`）及 `global_settings` 的脚本同步与解析（`ReplacePlotConfigInScript` / `ParsePlotSettingsFromScript`），并提供与 Python 一致的分组计算（`ComputeSplitSizes`）。
   - `PlotSignalsForm` 支持信号启用/排序/颜色/线型/`Y Min`/`Y Max`、`layout`（`multiaxis`/`stacked`/`overlay`）、`max_per_graph`、`balance_graphs` 及内置/自定义 JSON 预设（`PlotPresetStore`），并将非默认 `plotSignals` / `plotSettings` 持久化至 `ProjectFileV2`。
   - `DesignCanvas` / `ComponentControl` 提供常驻 `G1#1` / `R1` / `#1` 徽标与端口/连线着色（**A**）、选行实时焦点高亮与画布自动滚动（**B**）以及右键菜单开关信号（`MenuTogglePlotSignal` / `ToggleSignalSelection`，**C**）；`LivePlotMonitorForm.ApplyPlotConfig` 同步应用布局、均衡分组、网格与固定 Y 轴范围。
4. **按项目文件夹管理、历史复现与便携式 ZIP 导出（`ProjectSimulationWorkspace`, `SimulationHistoryForm`, `SimulationZipExporter`, `ProjectArchive` — v1.18.0）**：
   - 将仿真脚本与运行产物按项目隔离到 `<dir>/<ProjectName>/generated/`、`components/`、`user_components/` 与不可变快照目录 `runs/<yyyyMMdd_HHmmss_fff>/`（`examples/` 只读示例自动映射至 `workspace/projects/_samples/<ProjectName>/`，未保存工程暂存于 `_unsaved_<session>/` 并在保存时通过 `MigrateFrom` 自动迁移）。
   - `RunManifest`（`generated/run_manifest.json`）记录 `CanvasHash` 与脚本 SHA-256：画布未变时 **Create Simulation** 保留 `demo_main.py` 本地编辑；画布变更且存在本地修改时先备份至 `runs/pre_regen_backup_*`；未含 `LivePlotSession` 的历史 `.psbproj` 先备份至 `runs/legacy_pre_liveplot_*` 后再升级生成。
   - `PythonEditorForm` 运行结束后自动调用 `Workspace.RecordRunCompletion` 归档快照并清理临时 `temp_*.py`；`SimulationHistoryForm` 支持波形 PNG 预览、一键恢复历史快照（`RestoreRunSnapshot`）或从画布重建。
   - `SimulationZipExporter.Export` 可导出完全独立的便携 `.zip`：内含注入 `__future__` 后置 `sys.path` 引导与 `_psb_here` 相对 `generated_path` 重写的 `demo_main.py`、本地化 `*_powersim.py`、`user_components/`、`user_physics_models/`、`src/python_runtime/`、`run_manifest.json`、`requirements.txt`、`run_simulation.bat`/`.sh` 与 `README_SIMULATION.txt`。
3. **FMU 物理建模（`PhysicsConnectionDialog.cs`, `PythonEditorForm.Physics.cs`）**：解析 Co-Simulation FMU（`model.yaml`），提供带变量后缀匹配的端口/总线自动推荐，并注入 `# === physics: ... ===` 代码块。
4. **实机 UART 日志比对（`PsblogParser.cs`, `PsblogImportForm.cs`）**：解析 `psblog/v1` 日志、自动分类信号波形（`constant` / `ramp` / `step` / `exponential` / `pwm` / `digital`）并生成 `RecordedSignal` 画布模块。

---

## 6. 工程规范、多语言与自动化测试架构

- **多语言资源（`Resources/i18n/en.json`, `zh.json`）**：UI 文本通过 `I18n.T(key)` 加载，并对未定义键返回 `[key]` 时做安全英文兜底。
- **构建与 WinForms 防护规范**：
  - `tools/check_known_traps.py` 防护 **Trap #81**（`PowerSimBuilder.Tests/` 中同名非 `partial` 测试类冲突）与 **Trap #82**（`.csproj` 嵌套 `<ItemGroup>`）。
  - 使用 `SplitContainer` 时在构造阶段先赋予初始 `Size` 再设置 `SplitterDistance`，并在 `Shown` 事件中重新应用，避免面板被 WinForms 默认夹紧至 `125px`。
  - 主工程保持 `<Nullable>disable</Nullable>`，新增 WinForms 代码避免使用 `#nullable` 注解以防止 `CS8632` 告警。
- **自动化测试结构**：
  - `PowerSimBuilder.Tests/`：C# 单元测试（`parallelizeAssembly=false`）。
  - `tests/PowerSimBuilder.UITests/`：FlaUI UIA3 端到端测试及 `ManualScreenshotTests`（全 23 张手册截图自动抓取，模态按钮统一采用非阻塞 Win32 `BM_CLICK`）。
  - `tests/test_subsystem_export_qa.py`、`tests/test_subsystem_quantitative_eval.py`、`tests/test_role_function_assistant.py`、`tests/test_mcu_peripherals.py`、`tests/test_subsystem_package_sharing.py`、`tests/python/`：执行子系统导出测试前显式清理 `sys.modules['user_components*']` 缓存以确保跨文件连跑隔离；`SlowMotionDemoTests.cs` 在 `PSB_RUN_SLOW_DEMO=1` 时提供慢速可视化演示。

---

## 7. 体系化界面、可插拔 MCU 厂商包与 5 步 TIM / 中断向导设计

1. **体系化主窗口导航（`MainForm.cs`, `MainForm.Designer.cs`）**：
   - 顶部新增 `MenuStrip`（`File` / `Edit` / `Controller` / `Subsystems` / `Simulation` / `Language`）与单行分组工具栏 `toolStrip1`；左侧组件面板底部配置双行脚标，将 `Subsystem Library`（`subsystemLibraryButton`）收归面板入口。
   - MCU / 中断设置仅在相关上下文暴露：`StaTableImportForm`（`btnMcuSetup`）、画布 `ControllerBox` 右键菜单（`MenuMcuInterruptSetup`）以及 `PythonEditorForm`（`btnMcuAssistant`）。
2. **可插拔芯片厂商包（`SimPartsManege/McuVendorPackLoader.cs`, `Resources/mcu_vendors/arm_cortex_m_popular.json`）**：
   - 支持内置 ARM Cortex-M（STM32 / GD32 / AT32 / APM32）、全局目录（`%APPDATA%\PowerSimBuilder\mcu_vendors` / `PSB_MCU_VENDORS_DIR`）与工程本地 `.json` 加载，并可通过向导导入 `.json`/`.zip` 或导出模板（参见 [SPEC_MCU_VENDOR_PACK.zh.md](SPEC_MCU_VENDOR_PACK.zh.md)）。
3. **5 步引导式 MCU / TIM 与中断向导及仿真外设（`McuInterruptAssistantForm.cs`, `src/python_runtime/components/mcu_peripherals.py`）**：
   - 按 `MCU & SDK` → `Use Case 0..6` → `Timing & Pins` → `StaTable IRQ` → `Review & Apply` 分步配置，并通过 `StaTableImportForm.PendingMcuPreset` + `MainForm.ApplyPendingMcuPresetOnImport` 在导入 XML 后自动向画布放置并连接外设块。
   - `mcu_peripherals.py` 在保持基础周期/边沿外设（`McuSysTick`、`McuAdc`、`McuExtIrq`、`MtuTimeBase` 等）简洁易用的同时，新增同时兼容 **ARM TIM 与 Renesas RX MTU** 复杂硬件联动的两个复合模块：`AdvancedTimer4Ch`（4通道 `CCR1-4`/`TGRA-D`、`CCLR`/`SMCR` 同步复位/级联/单脉冲及 `BFA`/`BFB` 缓冲传输）与 `ComplementaryPwm3Ch`（三相六路互补死区 PWM、波峰/波谷缓冲切换、抽样与偏置 ADC 触发及 `BKIN`/`POE` 急停）。

---

## 8. v1.20 架构更新（MCU 子系统、仿真前检查与错误诊断）

1. **MCU 子系统标签页与三列端口选择 (`CanvasForm/MainForm.cs`, `ComponentEdit/PortSelectorControl.cs`, `CanvasForm/ComponentControl.cs`)**：
   - 左侧面板采用 `Standard / Plant` 与 `MCU Peripherals`（中国/欧洲/美国主流 MCU 预设 + 外部 Vendor Pack JSON，无内置 Renesas）双标签页；MCU 标签页自动居中放置 `ControllerBox`。
   - `PortSelectorControl` 升级为 `Data Inputs | IRQ Inputs | Outputs` 三列布局并支持关键字搜索，严格限定 `irq_*` 仅作为输入端口；`ComponentControl.PortSpacing` 提升至 `26px` 消除相邻端口点击重叠。
   - 重新导入 StaTable 时自动清除旧连线；右键 `Select Ports...` 时自动清理已移除端口的连线并同步 `irq_bindings`。
2. **仿真前检查 (`CanvasForm/PreSimulationValidator.cs`)**：
   - 在 `MainForm.BuildPythonSimulationAutoSave` 入口检测未连接的绘图信号、未连接的 `irq_*` 输入、孤立模块及缺失的 StaTable 文件，通过多语言 `PreSimulationWarningDialog` 提示。
3. **Python 错误定位与 UTF-8 子进程 (`SimulationGenerate/PythonTracebackParser.cs`, `SimulationGenerate/PythonExecutor.cs`)**：
   - `PythonExecutor` 统一使用 UTF-8 编码（`PYTHONUTF8=1`），消除非 ASCII 路径乱码。
   - 非零退出时解析 traceback，在 Scintilla 编辑器中高亮出错行、弹出 `SimulationErrorDialog`（含 `KeyError` 端口不匹配提示），并在 `LivePlotMonitorForm` 底部红色显示摘要。
4. **菜单栏项目路径与一键复制 (`CanvasForm/MainForm.cs`, `Resources/i18n/{en,zh}.json`)**：
   - 在 `MainMenuStrip` 右侧常驻显示 `项目: <name>` 与 `复制完整路径`，不占用画布垂直空间。


---

## v1.20.0 补充：事件计划、LiveEventDispatcher 与 PlotSignalsForm 双标签页

- **`LiveEventDispatcher` (`src/python_runtime/live_events.py`)**：
  - `step(t, components)`：触发到期计划事件，以二进制模式（`"rb"`）按完整换行符轮询 `PSB_EVENT_QUEUE_FILE` 并使用 `utf-8-sig` 解码（配合 C# 无 BOM UTF-8 写入），消除 Windows 下的点击丢失。
  - `apply_outputs(components)`：在 `comp.update()` 之后、`ConnectionUpdateCodeTable` 之前执行，使信号源输出覆盖（如 `Door Open Switch.value`）同时体现在实时绘图与下游连接端口上。
- **`EventScheduleForm` (`CanvasForm/EventScheduleForm.cs`)**：
  - 提供 `[0..t_end]` 图形时间轴与统一 5 列表格（`On | Live Btn | Time (s) | Event Source / Target | Value`），支持硬件端口、`[VAR]` 全局变量及 `[SW]` 事件的前缀匹配选择。
- **`PlotSignalsForm` (`CanvasForm/PlotSignalsForm.cs`)**：
  - 通过 `Outputs` / `Inputs` 双标签页分离输出与输入端口，并在标签标题实时显示 `(已选/总数)`。
