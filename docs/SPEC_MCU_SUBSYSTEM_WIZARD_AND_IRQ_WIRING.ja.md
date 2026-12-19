# 仕様書: MCU 周辺ユニット作成 Wizard（3 ステップ）＆ キャンバス IRQ ドラッグ直結

## 1. 役割分担（責務分離）
| 機能 | 役割 |
|---|---|
| **MCU サブシステムタブ** | StaTable（`Controller Box`）を中央に配置し、左パレットの MCU 別周辺ブロックと組み合わせて 1 チップ分のマイコンを構成・登録する場 |
| **Peripheral / TIM / MTU Wizard（3 ステップ）** | 追加の周辺ユニット（単体／連動セット／カスタム Python 周辺）を作成してキャンバスへ配置する専用ツール |
| **キャンバス IRQ ドラッグ直結** | 周辺ブロックの IRQ 出力ポートから `Controller Box` へ線をドラッグするだけで、ISR（StaTable Layer / Event）を紐づけて結線する操作 |
| **右クリック `Connect Peripheral IRQ -> ISR...`** | `Controller Box` に登録済みの全 IRQ 紐づけの一覧確認・削除・まとめて追加を行う管理ダイアログ |

---

## 2. Wizard 仕様（3 ステップ化）
1. **Step 1 (`1. Peripheral`)**: 作成する周辺ユニット／連動パターンを選択
2. **Step 2 (`2. Timing & Behavior`)**: 周期（ms）・タイマ周期（us/tick）・デューティ・デッドタイム・エッジ／しきい値を設定（クロック設定不要）
3. **Step 3 (`3. Review & Place`)**:
   - **GUI ブロック配置**: 選択した周辺ユニットとブロック間配線をキャンバスへ配置（`Controller Box` への自動 IRQ 紐づけは行わず、キャンバス操作へ委譲）
   - **カスタム Python / AI モード**: `user_components/` へカスタム周辺ブロックの雛形を生成

---

## 3. キャンバス IRQ ドラッグ直結仕様
1. ユーザーが周辺ブロックの IRQ 出力ポート（`eoc_irq` / `irq_pulse` / `match_irq` / `ic_irq` / `tick_irq` / `trgo` 等）から接続線のドラッグを開始する。
2. **`Controller Box` 本体上**（特定ポート上でなくても可）でマウスボタンを離す。
3. 自動的に **`StaTableIrqConnectorForm`** が開き、以下が自動入力された状態になる：
   - 送信元周辺ブロック & IRQ 出力ポート（自動選択済み）
   - 提案入力ポート名（例：`irq_eoc` / `irq_ext`）
   - 対象 `Controller Box` の StaTable から抽出した **Layer / Event ドロップダウン**
4. ユーザーが **`Connect & Bind IRQ`** を押すと、入力ポート追加・`irq_bindings` 追記・キャンバス配線が一括完了する。

---

## 4. シミュレーション実行（`update` ロジック）
- 毎ステップで周辺ブロック `update(t, dt, sim_data)` → 配線反映 → `ControllerBox.update(t, dt, sim_data)` が実行される。
- `ControllerBox._dispatch_irq_bindings(t)` が `irq_bindings` の立ち上がりエッジ（`0 → 1`）を検知し、`direct`（即時 `fire_event`）または `queue`（`queue_event`）で StaTable ISR を起動する。
## 5. ポート選択（`Select Ports`）の不変条件
- `irq_*` ポートは **ControllerBox の入力専用（Input only）** とし、`PortSelectorDialog` の Output 候補および `ControllerBox.OutputPorts` には一切表示・出力しない。
- `PortSelectorDialog` でポートを増減した際は、`ApplyUpdatedDescriptor`・接続線再計算・サブシステム境界 `IN`/`OUT` バッジ再計算を必ず連動させ、孤立バッジを残さない。
