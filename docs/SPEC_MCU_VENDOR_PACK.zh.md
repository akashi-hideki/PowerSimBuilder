# PowerSimBuilder MCU / TIM 外部芯片厂商扩展包规范（Schema v1 与 v2 路线图）

> **适用版本**：PowerSimBuilder v1.19.0+（`McuVendorPackLoader`，`schema_version: 1`）
> **关联文档**：[详细设计说明书 (ZH)](DETAILED_DESIGN.zh.md) · [用户手册 (ZH)](MANUAL_STATABLE_MCU_EVALUATION.zh.md) · [SPEC (EN)](SPEC_MCU_VENDOR_PACK.en.md)

---

## 1. 概述与外部供包可行性评估

PowerSimBuilder 通过 `SimPartsManege/McuVendorPackLoader.cs` 将单片机时钟树、定时器（`TIM` / `TIMER` / `TMR` / `GPT` / `MTU`）、ADC 与 HAL 提示从主程序解耦，支持芯片厂商或第三方团队**无需重新编译 PowerSimBuilder** 即可交付扩展包。

### 1.1 当前已支持由外部厂商直接提供的部分（Schema v1）
1. **`.json` 时钟 / 定时器 / ADC 配置包**：
   - 可独立定义芯片主频（`clock_hz`）、默认分频（`default_prescaler`）、计数模式（`count_modes`）、周期/比较寄存器初值、ADC 分辨率及 HAL 提示信息。
   - 终端用户只需复制 JSON 到扫描目录，或在向导 Step 1 点击 **`Import Vendor Pack (.json/.zip)...`** 即可生效。
2. **`.zip` 打包附带自定义 Python 外设组件**：
   - 在 `.zip` 中同时放入 `.json` 配置与 `user_components/<CompName>/subsystem.py`（继承 `Component` 基类），导入时会自动注册厂商芯片并展开自定义外设模块到组件面板。
3. **内置厂商模板导出**：
   - 点击向导 Step 1 的 **`Save Vendor Pack Template...`**（`McuVendorPackLoader.BuildTemplatePackJson`）即可导出标准模板（含 Renesas RA6M5 / RZ/T2M GPT/MTU3 示例）。

### 1.2 面向芯片厂商全面交付前的已知边界与规划（v2 扩展点）
| 领域 | 当前行为（v1） | 建议的 v2 增强方向 |
|---|---|---|
| **向导控件约束联动** | UI 自动带入 `clock_hz`、`default_prescaler`、`default_top_ticks`、`default_tgr_ticks`、`default_adc_period_ms` 及寄存器标签/HAL 提示 | 按 `allowed_prescalers` 限制分频下拉选项，动态过滤 `count_modes` 与 `adc_bits_options` |
| **自定义 `.zip` 组件作用域** | `.json` 安装至全局 `%APPDATA%\PowerSimBuilder\mcu_vendors`，但 `.zip` 中的 `user_components/` 安装在当前打开工程目录下 | 增加跨工程共享外设目录（如 `%APPDATA%\PowerSimBuilder\vendor_components`） |
| **向导自动布局 (`BuildAndPlacePreset`)** | 场景 `0..6` 固定映射并连线 6 个内置标准外设块（`McuSysTick`、`MtuTimeBase`、`MtuCompareMatch`、`McuAdc`、`MtuInputCapture`、`McuExtIrq`） | 支持由厂商 JSON 声明专属 UseCase 及自定义组件的自动连线规则 |
| **结构化校验诊断** | 解析失败时 `TryParsePackJson` 返回 `null` | 提供字段级错误定位提示与独立校验脚本（`validate_vendor_pack.py`） |

---

## 2. 扫描路径与优先级

`McuVendorPackLoader.LoadAllPacks` 按以下顺序加载 `*.json`：
1. **内置包**：`<AppDir>\Resources\mcu_vendors\*.json`（默认含 `arm_cortex_m_popular.json`：STM32 / GD32 / AT32 / APM32）
2. **共享厂商目录**：环境变量 `PSB_MCU_VENDORS_DIR` → `AppSettings.McuVendorsRoot`（默认 `%APPDATA%\PowerSimBuilder\mcu_vendors`）
3. **工程本地目录**：`<ProjectDir>\mcu_vendors\*.json`

- 相同 `pack_id` 后加载者覆盖前者（`last-wins`）；各包内的 `profiles[].id` 采用先到优先去重（`first-wins`），建议为芯片 ID 添加厂商前缀。

---

## 3. JSON 字段规范（`schema_version: 1`）

### 3.1 顶层结构（`McuVendorPack`）
| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `schema_version` | `integer` | 推荐 | 当前固定为 `1` |
| `pack_id` | `string` | 必填 | 符合 `^[A-Za-z_][A-Za-z0-9_-]*$`（缺失时回退为文件名） |
| `vendor` | `string` | 必填 | 芯片厂商 / 系列显示名称 |
| `pack_version` | `string` | 推荐 | 语义化版本号（如 `"1.0.0"`） |
| `description` | `string` | 可选 | 扩展包说明 |
| `homepage` | `string` | 可选 | 官方文档 / SDK 链接 |
| `ai_hal_hints` | `string[]` | 可选 | 供 AI 提示词助手参考的 SDK/HAL 库名称列表 |
| `profiles` | `McuChipProfile[]` | **必填** | 至少包含 1 个芯片配置（空列表将被忽略） |

### 3.2 芯片配置（`McuChipProfile`）
| 字段 | 类型 | 默认值 | 说明 |
|---|---|---|---|
| `id` | `string` | `""` | 唯一芯片 ID（如 `"gd32f303_120mhz"`） |
| `display_name` | `string` | 自动生成 | Step 1 下拉列表文本 |
| `family` | `string` | `""` | MCU 型号系列名 |
| `clock_hz` | `number` | `72000000` | 定时器基准时钟频率 `PCLK` [Hz] |
| `default_prescaler` | `integer` | `72` | 默认预分频系数（最小为 `1`） |
| `allowed_prescalers` | `integer[]` | `[]` | 硬件允许的分频列表（元数据/后续扩展约束） |
| `count_modes` | `string[]` | `["up","up_down"]` | 支持的计数模式 |
| `default_top_ticks` | `integer` | `1000` | 默认周期重装载值（ARR / CAR / PR / GTPR） |
| `default_tgr_ticks` | `integer` | `500` | 默认比较阈值（CCR / CHxCV） |
| `adc_bits_options` | `integer[]` | `[10, 12]` | ADC 分辨率可选项 |
| `default_adc_period_ms` | `number` | `1.0` | 默认 ADC 采样周期 [ms] |
| `timer_label` | `string` | `"TIM (PSC / ARR / CCR)"` | 厂商定时器寄存器命名提示 |
| `ext_irq_label` | `string` | `"EXTI"` | 外部中断名称（`EXTI` / `EXINT` / `ICU IRQ`） |
| `hal_hint` | `string` | `""` | 单芯片 HAL/SDK API 提示（留空时自动拼接 `ai_hal_hints`） |

---

## 4. `.zip` 打包发布结构

```text
VendorMcuPack_v1.0.0.zip
├─ mcu_vendors/
│  └─ vendor_family.json          # 或直接位于 ZIP 根目录
└─ user_components/
   └─ VendorCustomTimer/          # 须符合 Python 标识符 ^[A-Za-z_][A-Za-z0-9_]*$
      ├─ subsystem.py             # 实现 class VendorCustomTimer(Component)
      └─ subsystem.yaml           # 可选端口元数据
```

- 包含 `..` 或绝对路径的 ZIP 条目会被安全机制忽略（防止 Zip-Slip）。
- 自定义模块须继承 `python_runtime.component_base.Component`，并遵循 `self.inputs`、`self.outputs`、`self.parameters` 及 `update(self, t, dt, sim_data)` 契约。

---

## 5. 独立制作与校验工具（`tools/mcu_vendor_pack_tool.py`）与验收流程

针对内部私有包或外部芯片厂商离线供包，项目内置了零第三方依赖的独立工具（仅使用 Python 3.10+ 标准库，单独复制 `tools/mcu_vendor_pack_tool.py` 亦可脱离主工程独立运行）：

- **启动独立 GUI 工具**（也可双击 `tools/mcu_vendor_pack_studio.bat`）：
  ```powershell
  python tools\mcu_vendor_pack_tool.py
  ```
- **命令行流程（`init` → `validate` → `package` → `install`）**：
  ```powershell
  python tools\mcu_vendor_pack_tool.py init my_private_pack --pack-id acme_m4 --vendor "Private Team" --custom-component AcmePwmTimer
  python tools\mcu_vendor_pack_tool.py validate my_private_pack
  python tools\mcu_vendor_pack_tool.py package my_private_pack --out dist\
  python tools\mcu_vendor_pack_tool.py install dist\acme_m4_v1.0.0.zip --scope user
  ```

### GUI 验收测试流程
1. 打开 **StaTable Import → `MCU / TIM & IRQ...`**（或右键 `ControllerBox` → **MCU / TIM & Interrupt Assistant...**）。
2. 通过 **`Import Vendor Pack (.json/.zip)...`** 导入厂商 `.json` 或 `.zip`。
3. 选中导入的芯片配置，验证主频/分频/标签切换正常、画布模块自动放置连线与全流程仿真运行通过。
