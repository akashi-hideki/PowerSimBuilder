# PowerSimBuilder MCU / TIM External Vendor Pack Specification (Schema v1 & v2 Roadmap)

> **Target Version**: PowerSimBuilder v1.19.0+ (`McuVendorPackLoader`, `schema_version: 1`)
> **Related Docs**: [Detailed Design (EN)](DETAILED_DESIGN.en.md) · [User Manual (EN)](MANUAL_STATABLE_MCU_EVALUATION.en.md) · [规范文档 (ZH)](SPEC_MCU_VENDOR_PACK.zh.md)

---

## 1. Overview & External Readiness Assessment

PowerSimBuilder decouples silicon-specific MCU clock trees, timers (`TIM` / `TIMER` / `TMR` / `GPT` / `MTU`), ADC timing, and HAL hints from the core application binary via `SimPartsManege/McuVendorPackLoader.cs`, allowing third parties to deliver MCU packs **without rebuilding PowerSimBuilder**.

### 1.1 What CPU Vendors Can Provide Today (Schema v1)
1. **Standalone `.json` Clock / Timer / ADC Profile Packs**:
   - Define `clock_hz`, `default_prescaler`, `count_modes`, `default_top_ticks`, `default_tgr_ticks`, `adc_bits_options`, `default_adc_period_ms`, register naming (`timer_label`, `ext_irq_label`), and AI HAL hints in JSON.
   - Install simply by copying into a discovery directory or clicking **`Import Vendor Pack (.json/.zip)...`** in Step 1 of the MCU / TIM & Interrupt Wizard.
2. **Bundled `.zip` Packs with Custom Python Peripheral Blocks**:
   - Package `.json` profiles alongside `user_components/<CompName>/subsystem.py` (`class <CompName>(Component):`) inside one `.zip`; `McuVendorPackLoader.ImportVendorPack` extracts both and triggers palette rescanning.
3. **Built-in Starter Template**:
   - Click **`Save Vendor Pack Template...`** (`McuVendorPackLoader.BuildTemplatePackJson`) in Wizard Step 1 to generate a customizable template (including Renesas RA6M5 / RZ/T2M GPT/MTU3 examples).

### 1.2 Known Boundaries & Roadmap Before Full Turnkey Silicon-Vendor Autonomy
| Area | Current Behavior (v1) | Recommended v2 Enhancement for Silicon Vendors |
|---|---|---|
| **Wizard Control Binding** | `ApplyVendorProfileAtIndex` applies `clock_hz`, `default_prescaler`, `default_top_ticks`, `default_tgr_ticks`, `default_adc_period_ms`, and labels/HAL hints to UI inputs | Enforce `allowed_prescalers`, filter `count_modes` / `adc_bits_options` dynamically in the Wizard UI |
| **Custom ZIP Component Scope** | `.json` installs globally (`%APPDATA%\PowerSimBuilder\mcu_vendors`), while ZIP `user_components/` installs into the currently open project's `_projectDir\user_components` | Shared user/vendor peripheral repository (`%APPDATA%\PowerSimBuilder\vendor_components`) loaded across all projects |
| **Wizard Auto-Placement (`BuildAndPlacePreset`)** | Maps Use Cases `0..6` onto the 6 built-in generic blocks (`McuSysTick`, `MtuTimeBase`, `MtuCompareMatch`, `McuAdc`, `MtuInputCapture`, `McuExtIrq`) | Declarative vendor UseCase templates mapping directly to vendor-specific custom components |
| **Schema Validation Diagnostics** | `TryParsePackJson` returns `null` on parse failures | Structured field-level validation errors and a standalone CLI validator (`validate_vendor_pack.py`) |

---

## 2. Pack Discovery Order & Precedence

`McuVendorPackLoader.LoadAllPacks` scans directories in order:
1. **Bundled**: `<AppDir>\Resources\mcu_vendors\*.json` (default: `arm_cortex_m_popular.json` covering STM32 / GD32 / AT32 / APM32)
2. **Shared Vendor Root**: `PSB_MCU_VENDORS_DIR` env var -> `AppSettings.McuVendorsRoot` (default: `%APPDATA%\PowerSimBuilder\mcu_vendors`)
3. **Project Local**: `<ProjectDir>\mcu_vendors\*.json`

- **Conflict rules**: Matching `pack_id` values discovered later override earlier packs (`last-wins`). Individual `profiles[].id` entries are deduplicated on a `first-wins` basis; prefix chip IDs with the vendor/family name to guarantee uniqueness.

---

## 3. JSON Schema Reference (`schema_version: 1`)

### 3.1 Top-Level `McuVendorPack`
| Field | Type | Required | Notes |
|---|---|---|---|
| `schema_version` | `integer` | Recommended | Use `1` |
| `pack_id` | `string` | Required | Matches `^[A-Za-z_][A-Za-z0-9_-]*$` (defaults to file stem) |
| `vendor` | `string` | Required | Vendor / family display label |
| `pack_version` | `string` | Recommended | Semantic version string (e.g., `"1.0.0"`) |
| `description` | `string` | Optional | Summary shown in docs / tooling |
| `homepage` | `string` | Optional | Vendor SDK or product URL |
| `ai_hal_hints` | `string[]` | Optional | Vendor SDK / HAL API hints merged into AI prompts |
| `profiles` | `McuChipProfile[]` | **Required** | Must contain at least 1 entry (empty packs are ignored) |

### 3.2 `McuChipProfile`
| Field | Type | Default | Description |
|---|---|---|---|
| `id` | `string` | `""` | Unique chip profile ID (e.g., `"gd32f303_120mhz"`) |
| `display_name` | `string` | Auto | ComboBox display text (`"{family} ({ClockHz/1e6} MHz)"` if omitted) |
| `family` | `string` | `""` | Silicon family / series label |
| `clock_hz` | `number` | `72000000` | Timer peripheral clock `PCLK` in Hz (`<= 0` falls back to `72000000`) |
| `default_prescaler` | `integer` | `72` | Initial prescaler value (`< 1` clamped to `1`) |
| `allowed_prescalers` | `integer[]` | `[]` | Allowed hardware prescaler dividers (metadata / v2 enforcement) |
| `count_modes` | `string[]` | `["up","up_down"]` | Supported counter modes |
| `default_top_ticks` | `integer` | `1000` | Default period ticks (`ARR` / `CAR` / `PR` / `GTPR`) |
| `default_tgr_ticks` | `integer` | `500` | Default compare threshold ticks (`CCR` / `CHxCV`) |
| `adc_bits_options` | `integer[]` | `[10, 12]` | Supported ADC bit resolutions |
| `default_adc_period_ms` | `number` | `1.0` | Default ADC sampling period (ms) |
| `timer_label` | `string` | `"TIM (PSC / ARR / CCR)"` | Vendor register terminology label |
| `ext_irq_label` | `string` | `"EXTI"` | External interrupt controller label |
| `hal_hint` | `string` | `""` | Chip-specific HAL API hint (falls back to `ai_hal_hints`) |

---

## 4. `.zip` Distribution Bundle Layout

```text
VendorMcuPack_v1.0.0.zip
├─ mcu_vendors/
│  └─ vendor_family.json          # Or at archive root
└─ user_components/
   └─ VendorCustomTimer/          # Must match ^[A-Za-z_][A-Za-z0-9_]*$
      ├─ subsystem.py             # Implements class VendorCustomTimer(Component)
      └─ subsystem.yaml           # Optional port metadata
```

- Paths containing `..` or rooted paths are ignored (zip-slip safe).
- Custom Python components must inherit `Component` from `python_runtime.component_base` and maintain `self.inputs`, `self.outputs`, `self.parameters`, and `update(self, t, dt, sim_data)`.

---

## 5. Standalone Pack Builder Tool (`tools/mcu_vendor_pack_tool.py`) & Acceptance

For private/in-house MCU packs or offline external silicon-vendor authoring, PowerSimBuilder includes a zero-dependency standalone builder (Python 3.10+ stdlib only — `tools/mcu_vendor_pack_tool.py` also runs standalone when copied outside the repository):

- **Launch Standalone GUI Studio** (or double-click `tools/mcu_vendor_pack_studio.bat`):
  ```powershell
  python tools\mcu_vendor_pack_tool.py
  ```
- **CLI Workflow (`init` -> `validate` -> `package` -> `install`)**:
  ```powershell
  python tools\mcu_vendor_pack_tool.py init my_private_pack --pack-id acme_m4 --vendor "Private Team" --custom-component AcmePwmTimer
  python tools\mcu_vendor_pack_tool.py validate my_private_pack
  python tools\mcu_vendor_pack_tool.py package my_private_pack --out dist\
  python tools\mcu_vendor_pack_tool.py install dist\acme_m4_v1.0.0.zip --scope user
  ```

### GUI Acceptance Checklist
1. Open **StaTable Import -> `MCU / TIM & IRQ...`** (or right-click `ControllerBox` -> **MCU / TIM & Interrupt Assistant...**).
2. Import the vendor `.json` or `.zip` via **`Import Vendor Pack (.json/.zip)...`**.
3. Select the imported chip profile and verify clock/prescaler/label updates, block auto-placement, and clean end-to-end simulation execution.
