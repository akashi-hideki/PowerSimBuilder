# PowerSimBuilder 全功能手册 & StaTable 单片机软件仿真评估教程

> **目的**：本指南介绍如何将 StaTable 设计的 7 层状态机 XML 导入 PowerSimBuilder，并与物理被控对象（标准模块 / FMU）组成闭环，**在烧录固件到实机单片机之前，定量评估控制逻辑、状态迁移、瞬态响应以及与实机串口日志的一致性**。
> **自动更新手册截图**：运行 `tools\capture_manual_screenshots.ps1` 即可从真实 WinForms 界面重新抓取本手册引用的全部 23 张截图（输出至 `docs/screenshots/manual/`）。

---

## 目录

- [第 1 部分：总体概述与工作流](#第-1-部分总体概述与工作流)
- [第 2 部分：主界面布局参考](#第-2-部分主界面布局参考)
- [第 3 部分：实战教程 — 评估 StaTable 单片机软件](#第-3-部分实战教程--评估-statable-单片机软件)
  - [Step 1：启动与工作区确认](#step-1启动与工作区确认)
  - [Step 2：导入 StaTable XML](#step-2导入-statable-xml)
  - [Step 3：选择输入/输出端口（globals）](#step-3选择输入输出端口globals)
  - [Step 4：编写角色函数 (`F_xxx`) 与代码片段复用](#step-4编写角色函数-f_xxx-与代码片段复用)
  - [Step 5：连接被控对象模型并构建闭环电路](#step-5连接被控对象模型并构建闭环电路)
  - [Step 6：配置 Controller Box 与控制参数](#step-6配置-controller-box-与控制参数)
  - [Step 7：生成仿真脚本 (`demo_main.py`)、运行与波形评估](#step-7生成仿真脚本-demo_mainpy运行与波形评估)
  - [Step 8：与实机单片机 UART 日志 (`.psblog`) 对比评估](#step-8与实机单片机-uart-日志-psblog-对比评估)
  - [Step 9：将验证通过的电路注册为子系统并共享](#step-9将验证通过的电路注册为子系统并共享)
- [第 4 部分：CLI 定量评估与常见问题排查](#第-4-部分cli-定量评估与常见问题排查)

---

## 第 1 部分：总体概述与工作流

### 1.1 可以评估什么

仅在 StaTable 中只能验证 C 代码生成与编译是否通过，无法验证 **“与物理系统（温度、转速、电流、保护动作）形成闭环时是否严格满足控制规格”**。PowerSimBuilder 以同一份 StaTable XML 作为 **单一事实来源（Single Source of Truth）** 执行 Python 闭环仿真，实现上板前的软件逻辑验证。

```text
StaTable（状态设计）
   │  design.xml（例如: cooking_heater_controller.xml）
   ▼
[1] StaTable Import ──→ Select Ports（globals → 确定输入/输出端口）
   │                    └→ *_powersim.py (ControllerBox)
   ▼
[2] Python Editor ────→ 在 # STABLE_USER_CODE_START..END 内实现角色函数 F_xxx
   │                    └→ 使用 Role Function Assistant 与 Role Snippets 复用逻辑
   ▼
[3] Design Canvas ────→ 连接 Controller Box ＋ 物理模块 / FMU
   │                    └→ Edit Parameters (auto_events / kp, ki / 热时间常数 等)
   ▼
[4] Create Simulation → 自动生成 demo_main.py → Run
   │                    └→ simulation_signals.png（温度、占空比、电流波形）
   ▼
[5] Import Signal Log ─→ 导入实机 .psblog (UART 日志) 进行波形对比与回归校验
   │
   └─→ [6] Register Subsystem & Subsystem Library (.psbsubsystem) 团队共享与分层设计
```

### 1.2 运行环境与启动

| 项目 | 要求 | 检查命令 / 路径 |
|---|---|---|
| 操作系统 | Windows 10 / 11 | WinForms (.NET 10 LTS) |
| Python | 3.10 及以上（需加入 `PATH`） | `python --version` / `python -m pip install -e .` |
| 编译与启动 | Debug / Release | `dotnet build -c Debug` → `.\bin\Debug\net10.0-windows\PowerSimBuilder.exe` |
| 示例工程 | 烤箱加热闭环控制 | `examples\demos\oven_control_statable.psbproj` |
| 示例 StaTable XML | 7 层烹饪加热控制器 | `C:\dev\StaTable-CookingHeater-Package-v3.4.3\samples\cooking_heater_controller.xml`（仓库内置副本：`tests\data\scenarios\cooking_heater\cooking_heater_controller.xml`） |
| 示例实机日志 | PID 响应 UART 日志 | `examples\logs\sample_pid_tuning.psblog` |

---

## 第 2 部分：主界面布局参考

### 2.1 主窗口

![PowerSimBuilder 主窗口](screenshots/manual/01_app_initial.png)

| 区域 | 控件名称 | 主要功能 |
|---|---|---|
| 顶部工具栏 | `ToolStrip` | `New Project` / `Save` / `Save As...` / `Load` / `Undo` / `Redo` / `Create Simulation` / `Arrange Layout` / **`StaTable Import`** / `Language` / `Edit Parameters` / `Import Signal Log...` / **`Register Subsystem`** / **`Subsystem Library`** |
| 左侧面板 | 组件面板 | 列出标准控制、电源、电机、热学与保护模块、StaTable `ControllerBox` 以及已注册子系统；支持拖拽或双击放置，底部 `Add` / `Edit` / `Delete` 管理自定义组件 |
| 中央面板 | 设计画布 | 点击蓝色圆点（输入端口）和绿色圆点（输出端口）进行连线；右键菜单支持查看子系统内部结构、编辑代码或删除 |
| 右侧面板 | 属性网格 | 查看并编辑当前选中组件或连线的参数；也可通过 `Import Physics Model` 接入 FMU 物理模型 |

---

## 第 3 部分：实战教程 — 评估 StaTable 单片机软件

本教程将导入 7 层状态机 XML（`cooking_heater_controller.xml`），并与烤箱热模型（`OvenChamber`）连接成闭环，评估目标温度 200 °C 下的阶跃控制性能。

---

### Step 1：启动与工作区确认

1. 启动 `PowerSimBuilder.exe`（如需清空当前画布，点击工具栏 **New Project** 或按 `Ctrl+N`）。
2. 确认中央画布为空、左侧显示标准组件面板，且工具栏中存在 **StaTable Import** 按钮。

![启动后的初始工作区](screenshots/manual/01_app_initial.png)

---

### Step 2：导入 StaTable XML

1. 点击工具栏的 **StaTable Import**。
2. 点击 **XML File:** 右侧的 **[Browse...]**，选择导出的 `cooking_heater_controller.xml`（例如 `C:\dev\StaTable-CookingHeater-Package-v3.4.3\samples\cooking_heater_controller.xml`）。
3. 确认下方 **Preview:** 区域显示以下信息：
   - 工程名、SHA-256 校验值，以及 7 个层级的状态/迁移统计（`DriverInput`, `DriverOutput`, `MwMicrowave`, `MwOven`, `MwGrill`, `MwSteam`, `Application`）
   - 自动生成的 `CookingHeaterController_powersim.py` 预览代码
4. 确认右下角 **[Generate...]** 按钮处于可用状态。

![StaTable XML 导入对话框](screenshots/manual/10_statable_import_dialog.png)

---

### Step 3：选择输入/输出端口（`globals`）

1. 点击 **[Generate...]** 并指定保存路径（默认 `generated\CookingHeaterController_powersim.py`）。
2. 系统自动弹出 **`Select Ports`** 对话框。
3. 从 StaTable 全局变量列表中仅勾选需要在画布上与外部模块连线的变量作为 **Input Ports / Output Ports**，点击 **[OK]**。
   - **Auto-suggest 规则**：`thermistor_*`、`oven_current_temp`、`door_open` 等自动建议为输入端口；`heater_top_duty`、`fan_duty`、`error_code` 等自动建议为输出端口。
   - *提示*：导入后随时可 **右键画布上的 `Controller Box` → `Select Ports...`** 重新增减端口（配置自动保存到 `.psbproj`）。

![Select Ports 对话框](screenshots/manual/11_statable_port_selector.png)

---

### Step 4：编写角色函数 (`F_xxx`) 与代码片段复用

端口确认后会自动打开 **Python Code Editor**（之后也可随时双击画布上的 `Controller Box` 打开）。

![Controller Box 用 Python 代码编辑器](screenshots/manual/12_controller_box_python_editor.png)

1. 在左侧 **File Structure (this file)** 中展开 `CookingHeaterController` 各层（如 `MwOven`），点击未实现存根（⚠️）或已实现函数（✅）即可跳转。
2. **使用 `Assist Role...` 辅助编写 XML 中不包含的实现体（推荐）**：
   打开 StaTable 生成的 `*_powersim.py` 时，编辑器右上角会显示 **`Assist Role...`** 按钮（右键菜单 `Assist Role Function...` 与左侧面板 **`+Import C`** 亦可直接调起）。
   - **移动或缺失源文件的定位 (`Locate XML...` / `Locate C Folder...`)**：即使工程迁移导致原始 XML 或 C 源码路径失效，助手也会自动在相邻目录检索，并支持在界面顶部手动重新指定路径，自动记忆至 `.psbrole_paths.json`。
   - **C 端未实现存根识别 & 临时审查窗口 (`Temp Window on Auto-Convert`)**：执行 **`Convert from C...`** 或 **`Auto-Fill Core Stubs...`** 时，可通过顶部复选框选择是否输出到临时审查窗口。**C 端仍为空存根 (`c_stub`)、C 中未找到 (`missing_in_c`) 以及 Python 端已有实现的函数 (`Protected`) 会默认取消勾选**，防止误覆盖已有 Python 逻辑；在临时窗口中可左右/上下对照原 C 代码与转换结果、直接修改、通过 `ast.parse` 校验语法、导出独立临时 `.py` 文件，并仅应用已勾选项。
   - **C 未实现时的手动/AI 辅助编写 ＋ 沙盒单测 (`Test Body`)**：支持按层级/关键字筛选函数列表、查看 XML 中的调用方迁移 (`Called by`) 与 `<SystemVariables>` 类型/单位元数据、粘贴 C 代码自动转换、在界面内输入 `k=v` 参数点击 **`Test Body`** 立即查看单个函数的 `self.globals` 前后差分与未定义变量警告，以及通过 **`.psbrole.json`（Role Pack Export/Import）** 在不同版本 XML 之间迁移已编写的角色实现。
   - **Gemini AI 生成（可选）**：若配置了 `GEMINI_API_KEY` 与 `google-genai`，可使用 `auto` / `gemini` 模式进行上下文生成。
   - 点击 **[Apply to Editor]**（或临时窗口中的 **[Apply Checked]**），即可安全写入对应的 `# STABLE_USER_CODE_START:<Layer>.<Func>` ～ `# STABLE_USER_CODE_END` 标记区间。

![Role Function Assistant 对话框](screenshots/manual/18_role_function_assistant.png)

![临时转换审查窗口](screenshots/manual/19_role_temp_preview_window.png)

3. 手动微调时，请编辑 `# STABLE_USER_CODE_START:<Layer>.<Func>` 与 `# STABLE_USER_CODE_END:<Layer>.<Func>` 之间的代码（重新导入新版 XML 时该区间代码会自动保留并继承）：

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

4. 对于常用算法（热敏电阻换算、占空比限幅、过温保护等），将光标置于函数内部后点击工具栏 **Register Snippet** 注册，即可在其他工程中通过 **Role Snippets...** 指定目标层级与函数名复用插入。
5. **免费版 AI 提示词助手 (`AI Prompt...`)**：详见 [快速教程：使用免费版 AI 辅助编辑 Python](TUTORIAL_AI_PROMPT_FREEPLAN.zh.md)。
   - 点击右上角 **`AI Prompt...`**（提示语言自动跟随软件当前的 `en` / `zh` 模式）。可**双击目标框 (`编辑...`)** 输入多行需求，复制生成的提示词到任意 AI 对话工具（包括 Qwen、DeepSeek 等国内可用的 AI 服务及各类免费网页版 AI），粘贴回复后左侧 **`2a`** 显示原文，右侧 **`2b`** 仅提取可执行的纯净 Python 代码并通过 `ast.parse` 校验，最后点击 **`插入到光标处（第 N 行）`** 或 **`应用角色函数块`**。

![Role Snippets 插入对话框](screenshots/manual/13_role_snippets_dialog.png)

---

### Step 5：连接被控对象模型并构建闭环电路

从左侧面板将 `Controller Box` 与物理模型拖放至画布，按绿点（输出）→ 蓝点（输入）顺序连线（完整示例见 `examples\demos\oven_control_statable.psbproj`）。

| 源端（输出） | 目标端（输入） | 作用 |
|---|---|---|
| `PID Controller.control` | `Controller Box.heater_command`（或门控输入） | PID 控制指令 (0.0–1.0) |
| `Controller Box.heater_top_duty` | `OvenChamber.heater_top_duty` | 加热器 PWM 输出 (%) |
| `OvenChamber.oven_current_temp` | `Controller Box.oven_current_temp` | 腔体温度反馈 (°C) |
| `OvenChamber.oven_current_temp` | `PID Controller.measured` | PID 测量反馈 (°C) |

![StaTable 闭环控制系统电路图](screenshots/manual/03_demo_canvas.png)

---

### Step 6：配置 Controller Box 与控制参数

1. 在画布上选中 `Controller Box`，点击工具栏 **Edit Parameters**。
2. 检查并配置以下参数：
   - **`generated_path`**：`CookingHeaterController_powersim.py` 路径（加载工程时支持自动路径修复）。
   - **`auto_events`**：`"demo_oven"`（在仿真开始阶段自动注入加热启动事件）。
   - **`gate_layer` / `gate_states`**：若采用状态机输出门控评估，可设置为 `"MwOven"` / `"PidHeating"`（若完全由角色函数控制则留空）。
3. 根据需要同步调整 `PID Controller`（`kp=0.01`, `ki=0.0001`, `setpoint=200.0`）和 `OvenChamber`（`thermal_resistance=0.5`, `thermal_capacity=200` 等）参数。

![Parameters Editor 对话框](screenshots/manual/14_edit_parameters_dialog.png)

---

### Step 7：生成仿真脚本 (`demo_main.py`)、运行与波形评估

1. 点击工具栏 **Create Simulation**。
   - 自动生成 `generated\demo_main.py` 并以非模态方式打开 **Python Code Editor**。
2. 确认顶部 **`t_end (s):`**（配合烤箱热时间常数设为 `300` 秒），点击 **[Run]**。
   - 运行期间会自动弹出宽屏 **实时仿真波形监视器**（`1530 x 680`），每 `0.15s` 刷新一次（每张图聚合显示最多 4 路信号与左右 4 色独立坐标轴）。可随时操作 **`Pause` / `Resume`（暂停/继续）**、**`Stop Early`（提前停止）**、**`Restart`（重新运行）**、**`Stacked (1/图)`** 或 **`Save PNG...`**；单独执行 `python demo_main.py` 也会自动开启带 `Pause` / `Stop` 按钮（`Space` / `Esc` 快捷键）的 `plt.ion()` 实时窗口，且不会重复弹出完成画像。
3. 状态变为 `Completed` 后，`generated\simulation_signals.png` 会自动保存到脚本目录（可点击编辑器 **[Open Folder]** 直接打开）。

![Create Simulation 与运行完成后的编辑器](screenshots/manual/15_create_simulation_editor.png)

4. 查看生成的 **`simulation_signals.png`**，确认：
   - `oven_current_temp` 从室温 25 °C 平稳升温并收敛至目标 200 °C（稳态约 200.68 °C，超调量约 1.45%，调节时间约 64.6 秒）。
   - `heater_top_duty` 未因故障状态或状态迁移异常出现失控或持续满占空比锁死。

![仿真波形图 simulation_signals.png](screenshots/manual/16_simulation_waveform_plot.png)

---

### Step 8：与实机单片机 UART 日志 (`.psblog`) 对比评估

支持读取实机单片机采样的 `.psblog`（`psblog/v1` 格式 UART 日志），并与仿真预期波形进行叠加对比。

1. 通过菜单或工具栏打开 **Import Signal Log...**，选择 `.psblog` 文件（如 `examples\logs\sample_pid_tuning.psblog`）。
2. 在变量列表中查看自动**波形分类**（`constant` / `ramp` / `step` / `exponential` / `pwm` / `digital`）与推荐组件，点击 **[Add to Canvas]** 作为 `RecordedSignal` 模块放置到画布中参与同图对比。

![Import Signal Log 对话框](screenshots/manual/17_psblog_import_dialog.png)

---

### Step 9：将验证通过的电路注册为子系统并共享

经过验证的控制回路（如 PID 调速模块、带保护的加热驱动、滤波＋比较器等）可以注册为 **可复用子系统**，纳入左侧组件库并在团队内共享。

1. 在画布上准备要封装的电路（例如 `examples\demos\pid_closed_loop.psbproj`）。

![PID 闭环电路](screenshots/manual/04_manual_pid_canvas.png)

2. 点击工具栏 **Register Subsystem**，查看自动识别的边界端口。

![注册子系统对话框（初始界面）](screenshots/manual/05_manual_register_dialog.png)

3. 填写 **`Name`**、**`Description`**、**`Version`** 与 **`Note`**，通过 **[Shorten Names]** 或手动编辑优化外部端口名（`External Port`）和单位（`Unit`），然后点击 **[Register]**。

![注册子系统对话框（已整理端口与信息）](screenshots/manual/06_manual_register_filled.png)

4. 注册成功后，左侧组件面板与 `[Editing Subsystem: ...]` 标题栏会立即刷新，同时保留原工程未保存状态 `IsModified` 不被误清除。

![注册完成后的主界面](screenshots/manual/07_manual_palette_updated.png)

5. 点击工具栏 **Subsystem Library**，可查看所有已注册子系统的版本、端口数、参数数和嵌套依赖关系，并执行 **[Place on Canvas]** / **[Open Internal...]** / **[Export .psbsubsystem...]** / **[Import .psbsubsystem...]。

![Subsystem Library 对话框](screenshots/manual/08_manual_subsystem_library.png)

6. 通过 **[Place on Canvas]** 将子系统作为层级模块放置到上级系统画布中，并按实例调整外部化参数。

![放置到上级画布的子系统](screenshots/manual/09_manual_subsystem_on_canvas.png)

> 💡 若需直接查看或覆写单个标准模块的 Python 代码，可在画布上右键组件 → `Edit Python Code`。
> ![Python 代码编辑器（单组件）](screenshots/manual/02_python_editor.png)

---

### Step 10（v1.18.0）：按项目保存仿真代码、历史复现与便携式 ZIP 导出

1. **按项目目录隔离管理**：每个工程都会将各自生成的 `generated/demo_main.py`、本地化的 `*_powersim.py`、`user_components/`、`simulation_signals.png`、`run_manifest.json` 及 `runs/` 快照保存在 `<工程目录>\<ProjectName>\`（`examples\` 只读示例映射至 `%USERPROFILE%\Documents\PowerSimBuilder\workspace\projects\_samples\<ProjectName>\`），不同项目互不覆盖。
2. **实时监视器与历史复现**：当画布未变化时，点击 **Create Simulation** 将直接打开本项目已保存的 `demo_main.py`。运行期间可在 **Live Simulation Monitor** 中实时查看波形、执行暂停/继续/提前停止/保存 PNG；完成后通过工具栏 **Simulation Archive → Run History & Reproduce...** 查看运行记录与波形预览，并一键恢复或重跑历史版本。

![实时仿真监视器](screenshots/manual/22_live_plot_monitor.png)

![项目仿真历史与复现对话框](screenshots/manual/23_simulation_history_dialog.png)

3. **导出便携式仿真 ZIP**：在编辑器左下角点击 **Export Simulation ZIP...**（或主界面 **Simulation Archive** 菜单），可将 `demo_main.py`、控制脚本、`python_runtime`、波形图与 `run_simulation.bat` 打包为独立 `.zip`，解压后直接运行 `python generated/demo_main.py` 即可完整复现。

---

### Step 11（v1.19.0）：交互式绘图信号选择、布局预设与画布高亮联动

1. **画布信号徽标与连线着色**：当前启用的绘图信号会自动在画布对应端口圆环、连线晕影与 `G1#1` / `R1` / `#1` 徽标上以同色显示，从电路图即可直观分辨哪条连线对应哪条波形曲线。

![画布上的绘图信号徽标与连线高亮](screenshots/manual/20_plot_signals_canvas_badges.png)

2. **绘图信号选择与布局预设对话框**：在 **Create Simulation → Plot Signals...**（或 **Simulation Archive → Plot Signals...**）中，可自由勾选输入/输出端口、调整绘制顺序（`Move Up`/`Down`）、设置单信号 `Y Min`/`Y Max` 范围，并配置 `Layout`（`multiaxis` / `stacked` / `overlay`）、`Max/Graph`、`Balance`、网格/标题/坐标轴标签以及自定义 JSON 预设（`plot_presets.json`）。点击表格行时，背景画布会实时高亮并滚动定位至对应组件、端口和连线。

![绘图信号选择与布局设置对话框](screenshots/manual/21_plot_signals_dialog.png)

3. **画布右键一键开关信号**：在画布上右键点击连线、端口圆环或组件模块，通过 **Plot Signal: \<comp\>.\<port\>**（或 **Plot Signals → \<port\>**）即可直接开启或关闭该信号的绘图输出，并同步更新画布徽标、`.psbproj`（`plotSignals` / `plotSettings`）与 `demo_main.py`。

---

### Step 12：5步 MCU / TIM 与中断向导、厂商扩展包及慢速自动演示

1. **体系化顶部菜单与左侧面板库入口**：
   - 主窗口通过顶部菜单栏（`File` / `Edit` / `Controller` / `Subsystems` / `Simulation` / `Language`）+ 单行快捷工具栏统一导航；**Subsystem Library**（支持 `.psbsubsystem` / `.zip` 共享分发包）归位至左侧组件面板底部。
2. **在控制器上下文启动 5 步引导式 MCU / TIM 向导**：
   - 从 **StaTable Import → `MCU / TIM & IRQ...`**、画布 `ControllerBox` 右键菜单，或控制器的 `PythonEditorForm` 内按需启动向导：
     1. **MCU & SDK**：选择内置 ARM Cortex-M（`STM32` / `GD32` / `AT32` / `APM32`），或通过 **`Import Vendor Pack (.json/.zip)...`** 导入外部芯片厂商包（规范见 [SPEC_MCU_VENDOR_PACK.zh.md](SPEC_MCU_VENDOR_PACK.zh.md)）。
     2. **Use Case**：选择 `Compare / PWM`、`Input Capture`、`Fixed-Period ADC`、**`TIM TRGO -> ADC` 同步触发 + `RCR`**、`EXTI` 或 `SysTick`。
     3. **Timing & Pins**：配置 `PCLK`、分频、重复计数器 `RCR`、`TRGO` 源、`BKIN` 刹车故障锁存等硬件参数。
     4. **StaTable IRQ / Custom Python & AI**：将定时器/ADC/刹车中断信号连接至 StaTable 全局变量，或借助自定义 Python 与 AI 提示构建专用硬件外设。
     5. **Review & Apply**：一键完成 `ControllerBox` 与 `MtuTimeBase` / `McuAdc`（`ext_trigger`） / `McuSysTick` 在画布上的自动放置与连线。
3. **慢速可视化自动演示**：
   - 运行 `.\tools\run_slow_demo.ps1`（可通过 `-StepDelayMs 2500` 调整停顿时间），可慢速观摩从 StaTable XML 加载、GD32F303 `TIM TRGO -> ADC` 配置、代码生成到画布自动连线的完整过程。

---

## 第 4 部分：CLI 定量评估与常见问题排查

### 4.1 CLI 自动定量评估与截图重生成命令

```powershell
# 1. StaTable 烤箱闭环演示定量评估 (ss, ovs%, settle)
python tools\verify_statable_psbproj.py examples\demos\oven_control_statable.psbproj

# 2. 多组 PID 增益对比评估
python tools\verify_pid.py

# 3. 子系统生成代码定量评估记分卡（10 种场景）
python tests\test_subsystem_quantitative_eval.py --json tmp\quant_scorecard.json
python -m pytest tests\test_subsystem_quantitative_eval.py -v -s

# 3b. AI 提示词助手单元测试
python -m pytest tests\test_ai_prompt_assistant.py -v

# 4. 通过 FlaUI E2E 自动重拍全部 23 张手册截图 (01..23)
.\tools\capture_manual_screenshots.ps1

# 5. 运行 MCU 外设测试与慢速 GUI 自动演示
python -m pytest tests\test_mcu_peripherals.py -v
.\tools\run_slow_demo.ps1 -StepDelayMs 1300
```

### 4.2 常见问题与排查

| 现象 | 常见原因 | 解决方法 |
|---|---|---|
| **Create Simulation** 始终为灰色 | `PATH` 中未找到 Python | 确认 `python --version` 与 `python -m pip install -e .` 后重启应用 |
| 修改了角色函数但输出无变化 | StaTable XML 迁移动作 `action` 为空 | 在 XML 中为迁移绑定 `F_xxx()`，或在 `update()` 中显式调用 |
| 报错 `AttributeError: has no build_runtime()` | 工程迁移后 `generated_path` 失效 | 重新加载 `.psbproj`（支持自动修复）或在 `Edit Parameters` 中重新指定 `*_powersim.py` |
| 嵌套子系统出现 `ImportError` | `user_components/` 不在 `PYTHONPATH` 中 | 在工程根目录运行（Phase 4 生成脚本会自动补充路径解析） |
| 测试期间波形窗口卡死阻塞 | 等待交互式 matplotlib 后端关闭 | `PythonExecutor` 默认强制 `MPLBACKEND=Agg`，无阻塞输出 `simulation_signals.png` |

## 5. v1.20 新增功能（MCU 子系统、仿真前检查与错误诊断）

1. **MCU 子系统标签页与三列端口选择 (`PortSelectorDialog`)**
   - 通过 `MCU Subsystem` -> `New MCU Subsystem Tab...` 打开专用标签页，并点击顶部 `StaTable...` 按钮直接导入 XML。
   - 端口选择采用 **`Data Inputs | IRQ Inputs | Outputs`** 三列布局并支持关键字搜索（`irq_*` 严格限定为输入端口）。右键已放置的 `ControllerBox` -> `Select Ports...` 可随时重新配置端口，并自动清理失效连线。
2. **仿真前警告检查 (`PreSimulationValidator`)**
   - 在执行 `Create Simulation` 前自动检测未连接的绘图信号、未连接的 `irq_*` 输入、孤立模块及缺失的 StaTable 路径，并在发现问题时弹出警告列表对话框（0 条警告时不弹窗）。
3. **仿真失败定位 (`SimulationErrorDialog`)**
   - 当 Python 进程以非零退出码结束时，自动以 UTF-8 解析 traceback，展示文件名、行号、函数名、异常摘要与调用栈，并在编辑器中高亮出错行。
4. **菜单栏项目名与一键复制完整路径**
   - 顶部菜单栏右侧常驻显示当前项目名称及 **`复制完整路径`** 按钮，点击即可将 `.psbproj` 完整路径复制到剪贴板。


---

## 事件计划、实时交互事件触发与 Plot Signals 双标签页（v1.20.0 新增）

### 1. 事件计划（`Simulation -> Event Schedule...` 或 `PythonEditorForm` 底部栏）
- 可在 `[0 .. t_end]` 图形时间轴上横向拖动标记调整触发时间，双击时间轴添加新事件。
- 统一的 5 列表格（`On | Live Btn | Time (s) | Event Source / Target | Value`）支持前缀匹配下拉框：
  - **硬件信号源 / 端口**（如 `Door Open Switch.value`、`OvenMcuUnit.door_pin`）
  - **软件全局变量**（如 `[VAR] stage_mode`、`[VAR] oven_target_temp`）
  - **StaTable 软件事件**（如 `[SW] DriverInput:DOOR_OPEN`）
- 勾选 `Live Btn` 的行会在实时监视器底部的 `Live Event:` 栏自动生成可点击按钮。

### 2. 实时监视器（Live Simulation Monitor）交互触发
- 仿真运行过程中，点击 `Live Event:` 按钮或使用前缀匹配下拉框 + `Trigger` 即可实时注入信号或事件。
- 操作信号源（如 `Door Open Switch.value`）时，绘图波形与下游连接端口（`OvenMcuUnit.door_pin` → `DOOR_OPEN` / `DOOR_CLOSE` → 加热器占空比）同步联动。
- `IRQ Log` 面板默认在启动时展开，实时记录 `[LIVE]` / `[SCHED]` 操作、IRQ 与 StaTable 状态迁移。

### 3. Plot Signals 的 `Outputs` / `Inputs` 双标签页
- **Plot Signals...** 将信号选择拆分为 `Outputs (已选/总数)` 与 `Inputs (已选/总数)` 两个标签页，方便分别勾选输出端口与输入端口。

### 4. McuVendorPackStudio（Windows EXE 与 Linux Python 包）
- 提供 5 种外设模型的 Python/YAML 生成器、多器件打包以及带 `-`/`+` 代码折叠、缩进参考线、`Test Run` 与 `AI Prompt` 的 Python 编辑器。
