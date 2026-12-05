# SPEC: Physics Intermediate Variable Bus

> **対象**: PowerSimBuilder v1.13.0 以降
> **目的**: 1 コンポーネント内で FMU 間を直接接続（直列・分岐・N 段チェーン）
> **背景**: 現状はキャンバス配線経由のみ。FMU A → FMU B 直結ができない
> **最終更新**: 2026-12-05

## 1. 背景

### 1.1 現状の限界

```
ComponentInputPort → FMU A → ComponentOutputPort
                              ↓ (キャンバス配線)
ComponentInputPort → FMU B → ComponentOutputPort
```

FMU A の出力を FMU B の入力に直結する方法がない。

### 1.2 解決策: 中間変数バス `self.bus`

```python
# __init__
self.bus = {"torque": 0.0, "angle": 0.0}

# update() - 直列チェーン A → B → C
self.pmsm.set("u_d", float(self.inputs.get("voltage_d", 0.0)))
self.pmsm.doStep(...)
self.bus["torque"] = float(self.pmsm.get("torque"))      # A 出力 → bus

self.torsion.set("torque_in", float(self.bus.get("torque", 0.0)))  # bus → B 入力
self.torsion.doStep(...)
self.outputs["angle"] = float(self.torsion.get("angle"))  # B 出力 → ポート
```

## 2. データモデル

### 2.1 `PhysicsPortMapping` 拡張（後方互換）

```csharp
public sealed record PhysicsPortMapping(
    Dictionary<string,string> Inputs,        // 既存: fmu input → component input
    Dictionary<string,string> Outputs,       // 既存: fmu output → component output
    Dictionary<string,string> InputBus,      // 新規: fmu input ← bus var
    Dictionary<string,string> OutputBus)     // 新規: fmu output → bus var
{
    public string ComponentPortFor(string fmuPort);   // 既存
    public string ComponentOutputFor(string fmuPort); // 既存
    public string BusForInput(string fmuPort);        // 新規
    public string BusForOutput(string fmuPort);       // 新規
    public bool IsDualOutput(string fmuPort);         // 新規: Outputs と OutputBus 両方に存在
}
```

### 2.2 YAML スキーマ（`model.yaml`）

```yaml
interface:
  inputs:
    u_d: voltage_d        # 既存: FMU input ← component port
  outputs:
    angle: angle          # 既存: FMU output → component port
  input_bus:
    torque_in: torque     # 新規: FMU input ← bus var
  output_bus:
    torque: torque        # 新規: FMU output → bus var
    angle: angle          # (Dual の場合は outputs にも同じキー)
```

旧 YAML（`input_bus` / `output_bus` なし）は**そのまま読める**（後方互換）。

## 3. UI 設計（3 ペイン）

```
┌─ Connect Physics: Chain ─────────────────────────────────────┐
│ ┌─ Component Ports ─┐ ┌─ FMU Connections ─┐ ┌─ Bus Vars ─┐  │
│ │ Inputs:            │ │ [1] PMSM          │ │ ⚡torque    │  │
│ │  ▸ voltage_d       │ │   IN: u_d, u_q    │ │ ⚡angle     │  │
│ │  ▸ voltage_q       │ │   OUT: torque ────┼─┼→ torque   │  │
│ │ Outputs:           │ │ [2] TorsionBar    │ │            │  │
│ │  ▸ angle           │ │   IN: torque_in ←─┼─┼→ torque   │  │
│ │                    │ │   OUT: angle ─────┼─┼→ angle    │  │
│ └────────────────────┘ └───────────────────┘ └────────────┘  │
│ ┌─ Connection Detail (selected port) ─────────────────────┐  │
│ │ PMSM.torque (output)                                     │  │
│ │ Destination:  ( ) Component Port: [angle      ▼]        │  │
│ │               (•) Bus Variable:   [⚡torque    ▼] [+New] │  │
│ │               ( ) Both (dual)                            │  │
│ └──────────────────────────────────────────────────────────┘  │
│                              [Auto-connect] [Insert] [Cancel] │
└───────────────────────────────────────────────────────────────┘
```

### 3.1 操作フロー

1. 左ペイン: コンポーネントポート一覧（読み取り専用）
2. 中ペイン: FMU ごとに IN/OUT ピン表示
3. **FMU 出力ピンクリック** → 下ペインに Connection Detail
4. 下ペインで「Bus Variable: + New...」→ 名前入力 → 右ペインにチップ追加
5. **別 FMU の入力ピンクリック** → 下ペインで bus 選択
6. 中ペインに `OUT[torque] → bus[torque] → IN[torque_in]` の**対応表**表示
7. `[Insert]` → コード生成

### 3.2 入力の選択肢（ComboBox）

| 選択肢 | 意味 |
|---|---|
| `(none)` | 未接続（値を 0.0 で無視） |
| `<component port>` | 既存: コンポーネントポートから |
| `⚡<bus var>` | 中間変数から |
| `+ New bus var...` | 新規 bus 変数を作成 |

### 3.3 出力の宛先（ラジオボタン）

| 選択肢 | 意味 |
|---|---|
| `(none)` | 未接続 |
| `Component Port: [...]` | コンポーネントポートのみ |
| `Bus Variable: [...]` | bus のみ |
| `Both (dual)` | 両方（ポートと bus に同時出力） |

## 4. コード生成

### 4.1 `__init__` バス宣言ブロック

```python
# === physics bus (auto-inserted) ===
self.bus = {"torque": 0.0, "angle": 0.0}
# === /physics bus ===
```

FMU ロードブロックの**前**に挿入。bus 変数が 0 個なら挿入しない。

### 4.2 `update()` 入力側

```python
# bus から読む場合
self.torsion.set("torque_in", float(self.bus.get("torque", 0.0)))

# component port から読む場合（既存）
self.pmsm.set("u_d", float(self.inputs.get("voltage_d", 0.0)))
```

### 4.3 `update()` 出力側

```python
# bus のみ
self.bus["torque"] = float(self.pmsm.get("torque"))

# component port のみ（既存）
self.outputs["angle"] = float(self.torsion.get("angle"))

# dual（両方）
self.outputs["angle"] = self.bus["angle"] = float(self.torsion.get("angle"))
```

## 5. 診断（`PhysicsConnectionDiagnostics` 拡張）

| 検出項目 | 重大度 |
|---|---|
| bus 変数が宣言されているが誰も読まない | warning |
| bus 変数が誰も書かないのに読まれている | warning |
| 複数 FMU が同じ bus 変数に書く（合流） | warning（段階 2 で合流規則） |
| 循環依存（A → B → A） | warning（段階 2 で 1step 遅延） |

## 6. 実行順（段階 1 は挿入順そのまま）

- **段階 1**: ユーザーの挿入順 = 実行順（逆順なら診断で警告）
- **段階 2**: 依存グラフから自動並べ替え

## 7. テスト計画

| # | テスト | 内容 |
|:---:|---|---|
| 1 | `Bus_EmptyCode_NoChange` | 空コード |
| 2 | `Bus_SerialChain_Generates3Blocks` | A→B→C 直列 |
| 3 | `Bus_DualOutput_BothEmitted` | dual 出力 |
| 4 | `Bus_InputFromBus_UsesGetDefault` | `bus.get(..., 0.0)` |
| 5 | `Bus_Yaml_RoundTrip` | `input_bus`/`output_bus` 保存・復元 |
| 6 | `Bus_Yaml_BackwardCompat` | 旧 YAML 読み込み |
| 7 | `Diag_UnreadBusVar_Warns` | 未使用 bus |
| 8 | `Diag_UnwrittenBusVar_Warns` | 未定義 bus |
| 9 | `Diag_MultipleWriters_Warns` | 複数書き込み |
| 10 | `Dialog_NewBusVar_AddsChip` | UI: bus 追加 |
| 11 | `Dialog_DualSelection_SetsBoth` | UI: dual 選択 |
| 12 | `Dialog_AutoConnect_MatchesByPattern` | Auto-connect |

## 8. 実装段階

| 段階 | 内容 | 所要 |
|:---:|---|---|
| **1a** | `PhysicsPortMapping` 拡張 + YAML シリアライズ | 1h |
| **1b** | `PhysicsSnippetBuilder` の bus 分岐 + `__init__` 宣言 | 1.5h |
| **1c** | `PhysicsConnectionDialog` の 3 ペイン UI | 3h |
| **1d** | `PhysicsConnectionDiagnostics` の bus 診断 | 1h |
| **1e** | 単体テスト 12 ケース | 1.5h |
| **合計** | | **~8h** |
