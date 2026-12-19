# チュートリアル: MCU サブシステム（StaTable＋ADC／外部割り込み IRQ）の作成と検証

このチュートリアルでは、マイコン内部の動作（StaTable 状態遷移 ＋ ADC・タイマ・外部割り込み）を **MCU サブシステム** として組み立て、本体シミュレーション（プラント＋外部スイッチ）で動作検証する手順を説明します。

---

## 1. 完成サンプルで動作をすぐ確認する
同梱の完成サンプルを開くと、ドアオープン割り込み（`t = 100.0s`）でオーブン加熱が即時停止する動きを確認できます。

1. `examples/demos/oven_control_mcu_adc_irq.psbproj` を開く。
2. 構成：
   - **`Door Open Switch`**（`Step / Pulse`、`step_time_s = 100.0`、`0 → 1`）→ **`MCU ExtIRQ.pin`**（`threshold = 0.5`、`edge = rising`）
   - **`MCU ExtIRQ.irq_pulse`** → **`Controller Box.irq_ext`**（`irq_ext->MwOven:OV_STOP:direct`）
   - **`MCU ADC`**（`sample_period_ms = 50.0`）: `OvenChamber.oven_current_temp` → `vin`、`eoc_irq` → `Controller Box.irq_eoc`
3. **`Create Simulation` → `Run`** を実行します。
4. リアルタイム波形モニタ上で以下を確認できます：
   - `t = 0 〜 100s`: オーブンが加熱（`MwOven: PidHeating`）
   - `t = 100.0s`: `Door Open Switch` の立ち上がりで `MCU ExtIRQ` が発火し、**波形上の縦破線マーカー**と下部の **IRQ / STATE ログ** に `irq_ext -> MwOven:OV_STOP` / `MwOven: PidHeating -> OvIdle` が表示され、`heater_top_duty` が即座に `0` になって冷却が始まります。

---

## 2. ゼロから GUI だけで MCU サブシステムを作る手順

1. **MCU サブシステムタブを開く**
   - メインメニューの **`MCU Subsystem` → `New MCU Subsystem Tab...`** を選択します。
   - 左パレットが自動で **`MCU Peripherals`** タブに切り替わります。
2. **StaTable データをクイックインポート**
   - タブ上部バナーの **`StaTable Import`** をクリックし、StaTable の XML ファイルを選択します。
   - 自動的にポート選択画面（`PortSelectorDialog`）が開くので、入出力ポートを選んで確定すると、タブ上に **`Controller Box`** が配置されます。
3. **マイコン内蔵機能（ADC / Timer / ExtIRQ / MTU）を配置**
   - 左パレット **`MCU Peripherals`** から `MCU ADC` や `MCU ExtIRQ` を配置（または **`Peripheral / TIM / MTU Wizard...`** を使用）。
4. **IRQ 出力と StaTable ISR を紐づける**
   - `Controller Box` を右クリック → **`Connect Peripheral IRQ -> ISR...`** を開きます。
   - 周辺ブロックの IRQ 出力（例：`MCU ExtIRQ.irq_pulse`）と、StaTable の **Layer / Event**（例：`MwOven : OV_STOP`）をプルダウンから選んで **`Connect & Bind IRQ`** を押します。
5. **単体動作確認（任意）**
   - タブ上部バナーの **`Add Test Inputs`** を押すと、未接続の `MCU ExtIRQ.pin` / `MCU ADC.vin` へ `Step / Pulse` が自動接続され、そのまま単体シミュレーションできます。
6. **サブシステムとして登録し、本体キャンバスで使う**
   - タブ上部バナーの **`Register Subsystem`** で登録すると、メインプロジェクトタブの左パレットから 1 ブロックのマイコンとして配置し、プラントと接続して全体シミュレーションできます。
   - 中身を修正したいときは、本体キャンバス上の MCU サブシステムを **ダブルクリック** すると再び編集タブが開きます。

---

## 3. v1.20 以降の便利な確認・デバッグ機能
- **3列ポート選択 & 右クリック再配置**：`Controller Box` の右クリック → **`Select Ports...`** で `Data Inputs | IRQ Inputs | Outputs` の3列＋検索フィルタでいつでもピン配置をやり直せます（削除ポートの古い接続線も自動整理）。
- **シミュレーション前ワーニングチェック**：`Create Simulation` 実行前に、未接続のプロット対象ポート・未接続の `irq_*` 入力・孤立ブロック・StaTable パス不備を一覧表示します（0件時は非表示）。
- **エラー箇所の自動特定（`SimulationErrorDialog`）**：シミュレーションが `exit 1` 等で終了した場合、Python トレースバックからファイル名・行番号・例外種別を抽出してコールスタック一覧を表示し、エディタ上の該当行を自動ハイライトします。
- **プロジェクト名表示 & フルパスコピー**：上部メニューバー右側のプロジェクト名または **`Copy Full Path`**（中国語時は `复制完整路径`）をクリックすると、現在の `.psbproj` フルパスをワンクリックでコピーできます。
