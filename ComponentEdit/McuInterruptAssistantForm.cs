// ComponentEdit/McuInterruptAssistantForm.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PowerSimBuilder.ComponentEdit
{
    /// <summary>
    /// Interactive MCU / Interrupt Assembly & Python/AI Assistant Form.
    ///
    /// Tab 1 (GUI Block Assembler):
    ///   Loads vendor-extensible MCU clock/timer packs via McuVendorPackLoader (e.g. STM32 / GD32 / AT32,
    ///   or future manufacturer packs such as Renesas RA / RZ), lets users compose fixed-period ADC,
    ///   Timer TimeBase / CompareMatch / InputCapture, and EXTI blocks onto CanvasManager, and binds IRQs
    ///   to ControllerBox StaTable events via irq_bindings.
    ///
    /// Tab 2 (Custom Python & AI Fallback):
    ///   When built-in GUI blocks are insufficient, scaffold an editable Python component
    ///   in user_components/&lt;Name&gt;/subsystem.py, open it in PythonEditorForm, or launch
    ///   AiPromptAssistantForm pre-configured in "mcu_interrupt" mode.
    /// </summary>
    public sealed class McuInterruptAssistantForm : Form
    {
        public sealed class McuPresetSpec
        {
            public string PresetKey { get; set; } = "mtu_compare_match";
            public double PclkHz { get; set; } = 72_000_000.0;
            public int Prescaler { get; set; } = 72;
            public string CountMode { get; set; } = "up";
            public int TopTicks { get; set; } = 1000;
            public int TgrTicks { get; set; } = 500;
            public string OutputAction { get; set; } = "pwm_active_high";
            public string CaptureEdge { get; set; } = "rising";
            public int NoiseFilterSteps { get; set; } = 0;
            public double AdcSamplePeriodMs { get; set; } = 1.0;
            public int AdcBits { get; set; } = 12;
            public string ExtIrqEdge { get; set; } = "rising";
            public double ExtIrqThreshold { get; set; } = 0.5;
            public double ExtIrqBlankingMs { get; set; } = 0.0;
            public int Rcr { get; set; } = 0;
            public string TrgoSource { get; set; } = "update";
            public bool BreakEnable { get; set; } = false;
            public int DeadTimeTicks { get; set; } = 0;
            public bool PreloadEnable { get; set; } = false;
            public double CaptureTimeoutMs { get; set; } = 0.0;
            public double ExtIrqDebounceMs { get; set; } = 0.0;
            public string AdcTriggerMode { get; set; } = "periodic";
            public double SysTickPeriodMs { get; set; } = 1.0;
            public bool BindToControllerBox { get; set; } = true;
            public string IrqPortName { get; set; } = "irq_mtu_match";
            public string IrqLayer { get; set; } = "MwOven";
            public string IrqEvent { get; set; } = "EV_MTU_MATCH";
            public string IrqMode { get; set; } = "queue";
        }

        public sealed class AssemblyPlacementResult
        {
            public List<ComponentControl> PlacedComponents { get; } = new List<ComponentControl>();
            public int ConnectionsAdded { get; set; }
            public bool BoundControllerIrq { get; set; }
            public string Summary { get; set; } = "";
        }

        private static readonly Regex ValidIdentifierRegex = new Regex(
            @"^[A-Za-z_][A-Za-z0-9_]*$",
            RegexOptions.Compiled);

        private readonly CanvasManager _canvasManager;
        private readonly string _projectDir;
        private readonly Action<string> _onSubsystemCreated;

        // Wizard Chrome
        private readonly Panel _wizardHost;
        private readonly Button[] _stepNavButtons = new Button[5];
        private readonly Panel[] _stepPanels = new Panel[5];
        private readonly Label _lblStepHeadline;
        private readonly Button _btnBack;
        private readonly Button _btnNext;
        private int _currentStep = 0;

        // Step 1 controls (MCU & Vendor Pack)
        private readonly ComboBox _cmbMcuProfile;
        private readonly Label _lblVendorDetails;
        private readonly Button _btnImportVendorPack;
        private readonly Button _btnExportVendorTemplate;
        private List<McuChipProfile> _loadedProfiles = new List<McuChipProfile>();
        private bool _applyingVendorProfile;

        // Step 2 controls (Use Case Cards + synced ComboBox)
        private readonly ComboBox _cmbPreset;
        private readonly RadioButton[] _rbUseCases = new RadioButton[9];

        // Step 3 controls (Timing & Peripherals)
        private readonly TextBox _txtPclkHz;
        private readonly NumericUpDown _numPrescaler;
        private readonly ComboBox _cmbCountMode;
        private readonly NumericUpDown _numTopTicks;
        private readonly NumericUpDown _numTgrTicks;
        private readonly ComboBox _cmbOutputAction;
        private readonly NumericUpDown _numRcr;
        private readonly ComboBox _cmbTrgoSource;
        private readonly CheckBox _chkBreakEnable;
        private readonly NumericUpDown _numDeadTimeTicks;
        private readonly CheckBox _chkPreloadEnable;
        private readonly ComboBox _cmbCaptureEdge;
        private readonly NumericUpDown _numNoiseFilter;
        private readonly TextBox _txtCaptureTimeoutMs;
        private readonly NumericUpDown _numAdcPeriodMs;
        private readonly ComboBox _cmbAdcBits;
        private readonly ComboBox _cmbAdcTriggerMode;
        private readonly NumericUpDown _numSysTickPeriodMs;
        private readonly ComboBox _cmbExtEdge;
        private readonly TextBox _txtExtThreshold;
        private readonly TextBox _txtExtBlankingMs;
        private readonly TextBox _txtExtDebounceMs;
        private readonly GroupBox _grpMtu;
        private readonly GroupBox _grpOther;

        // Step 4 controls (StaTable IRQ)
        private readonly CheckBox _chkBindController;
        private readonly ComboBox _cmbControllerTarget;
        private readonly TextBox _txtIrqPort;
        private readonly TextBox _txtIrqLayer;
        private readonly TextBox _txtIrqEvent;
        private readonly ComboBox _cmbIrqMode;

        // Step 5 controls (Review / Place + Custom Python / AI)
        private readonly Label _lblTimingPreview;
        private readonly Button _btnPlaceOnCanvas;
        private readonly Panel _pnlGuiFinish;
        private readonly Panel _pnlCustomFinish;
        private readonly RadioButton _rbFinishGui;
        private readonly RadioButton _rbFinishCustom;
        private readonly TextBox _txtCustomName;
        private readonly ComboBox _cmbCustomTemplate;
        private readonly TextBox _txtCustomInputs;
        private readonly TextBox _txtCustomOutputs;
        private readonly TextBox _txtCustomParams;
        private readonly CheckBox _chkPlaceScaffolded;
        private readonly TextBox _txtPythonPreview;
        private readonly Button _btnScaffoldOnly;
        private readonly Button _btnOpenPythonEditor;
        private readonly Button _btnOpenAiPrompt;

        private readonly Label _lblStatus;
        private readonly Button _btnClose;

        public int CurrentStep => _currentStep + 1;
        public string LastScaffoldedPyPath { get; private set; } = "";
        public AssemblyPlacementResult LastPlacementResult { get; private set; }
        public McuPresetSpec ConfirmedPresetSpec { get; private set; }

        public McuInterruptAssistantForm(
            CanvasManager canvasManager,
            string projectDir,
            Action<string> onSubsystemCreated = null,
            ComponentControl preferredController = null,
            string initialIrqLayer = null,
            string initialIrqEvent = null)
        {
            _canvasManager = canvasManager;
            _projectDir = string.IsNullOrWhiteSpace(projectDir) ? Directory.GetCurrentDirectory() : projectDir;
            _onSubsystemCreated = onSubsystemCreated;

            Text = T("McuAssist.Title", "MCU / TIM & Interrupt Wizard");
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(940, 680);
            MinimumSize = new Size(800, 560);
            ShowInTaskbar = false;
            Font = new Font("Yu Gothic UI", 9F);

            // Top Wizard Stepper Header
            var wizardHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 82,
                BackColor = Color.FromArgb(240, 245, 252),
                Padding = new Padding(12, 8, 12, 6),
            };
            var stepperRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 32,
                ColumnCount = 5,
                RowCount = 1,
            };
            string[] stepTitles =
            {
                T("McuWizard.Step1Tab", "1. MCU & SDK"),
                T("McuWizard.Step2Tab", "2. Use Case"),
                T("McuWizard.Step3Tab", "3. Timing & Pins"),
                T("McuWizard.Step4Tab", "4. StaTable IRQ"),
                T("McuWizard.Step5Tab", "5. Review & Apply"),
            };
            for (int i = 0; i < 5; i++)
            {
                int idx = i;
                stepperRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20F));
                var sbBtn = new Button
                {
                    Name = $"btnWizardStep{i + 1}",
                    Text = stepTitles[i],
                    Dock = DockStyle.Fill,
                    FlatStyle = FlatStyle.Flat,
                    Margin = new Padding(2, 0, 2, 0),
                };
                sbBtn.FlatAppearance.BorderColor = Color.FromArgb(180, 196, 220);
                sbBtn.Click += (_, __) => GoToStep(idx);
                _stepNavButtons[i] = sbBtn;
                stepperRow.Controls.Add(sbBtn, i, 0);
            }
            _lblStepHeadline = new Label
            {
                Name = "lblWizardHeadline",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.BottomLeft,
                Font = new Font("Yu Gothic UI", 9.5F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 58, 95),
            };
            wizardHeader.Controls.Add(_lblStepHeadline);
            wizardHeader.Controls.Add(stepperRow);

            _wizardHost = new Panel
            {
                Name = "pnlWizardHost",
                Dock = DockStyle.Fill,
                Padding = new Padding(14, 10, 14, 8),
                BackColor = SystemColors.Window,
            };

            // ============================================================
            // Step 1: MCU Clock Profile & Vendor Pack
            // ============================================================
            var p1 = new Panel { Name = "pnlWizardStep1", Dock = DockStyle.Fill };
            var grpStep1 = new GroupBox
            {
                Text = T("McuWizard.Step1Group", "Select Silicon Vendor Pack & MCU Clock Profile"),
                Dock = DockStyle.Top,
                Height = 270,
                Padding = new Padding(12),
            };
            var s1Grid = CreateFormGrid();
            s1Grid.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute, 175F);
            s1Grid.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, 100F);

            _cmbMcuProfile = new ComboBox { Name = "cmbMcuClockProfile", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _lblVendorDetails = new Label
            {
                Name = "lblMcuVendorDetails",
                AutoSize = false,
                Height = 95,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9F),
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(248, 250, 253),
                Padding = new Padding(6),
            };
            var vendorBtnBar = new FlowLayoutPanel { Dock = DockStyle.Fill, Height = 36, FlowDirection = FlowDirection.LeftToRight };
            _btnImportVendorPack = new Button
            {
                Name = "btnMcuImportVendorPack",
                Text = T("McuAssist.BtnImportVendor", "Import Vendor Pack (.json/.zip)..."),
                AutoSize = true,
                MinimumSize = new Size(215, 28),
            };
            _btnImportVendorPack.Click += (_, __) => OnImportVendorPackClicked();
            _btnExportVendorTemplate = new Button
            {
                Name = "btnMcuExportVendorTemplate",
                Text = T("McuAssist.BtnVendorTemplate", "Save Vendor Pack Template..."),
                AutoSize = true,
                MinimumSize = new Size(195, 28),
            };
            _btnExportVendorTemplate.Click += (_, __) => OnExportVendorTemplateClicked();
            vendorBtnBar.Controls.Add(_btnImportVendorPack);
            vendorBtnBar.Controls.Add(_btnExportVendorTemplate);

            AddGridRow(s1Grid, 0, T("McuAssist.McuProfile", "MCU Clock Profile:"), _cmbMcuProfile);
            AddGridRow(s1Grid, 1, T("McuWizard.ChipSpecs", "Vendor & HAL Details:"), _lblVendorDetails);
            AddGridRow(s1Grid, 2, T("McuWizard.ExternalPacks", "Manufacturer Packs:"), vendorBtnBar);
            grpStep1.Controls.Add(s1Grid);
            p1.Controls.Add(grpStep1);

            // ============================================================
            // Step 2: Use Case Cards
            // ============================================================
            var p2 = new Panel { Name = "pnlWizardStep2", Dock = DockStyle.Fill, Visible = false };
            _cmbPreset = new ComboBox { Name = "cmbMcuPreset", Visible = false, DropDownStyle = ComboBoxStyle.DropDownList };
            _cmbPreset.Items.AddRange(new object[]
            {
                "ARM/RX TIM Compare / PWM (TimeBase + CompareMatch + Optional BKIN / IRQ)",
                "TIM Input Capture (Multi-Overflow / Timeout / Overcapture)",
                "Simple Periodic ADC (Interval Sampling -> EOC IRQ)",
                "TIM TRGO -> ADC Synchronous Trigger + RCR Decimation",
                "Simple Periodic Timer / SysTick (Interval -> IRQ)",
                "Full MCU Timing Combo (TIM + PWM + IC + TRGO->ADC + SysTick + EXTI)",
                "Advanced Timer 4-Ch (ARM TIM SMCR / RX MTU CCLR + Sync/One-Pulse/Cascade)",
                "3-Phase Complementary PWM (ARM TIM1/8 / RX MTU3-4 + Dead-Time + Offset ADC + BKIN)",
            });
            _cmbPreset.SelectedIndex = 0;
            p2.Controls.Add(_cmbPreset);

            var grpStep2 = new GroupBox
            {
                Text = T("McuWizard.Step2Group", "Choose What Peripheral Logic You Want to Assemble"),
                Dock = DockStyle.Fill,
                Padding = new Padding(12),
            };
            var cardStack = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 9,
                AutoScroll = true,
            };
            string[] cardLabels =
            {
                T("McuWizard.Card0", "Compare Match / PWM Output — Carrier PWM, shadow preload (OCxPE), symmetric dead-time & BKIN"),
                T("McuWizard.Card1", "Input Capture — Pulse period/freq with multi-overflow wrap, overcapture & stall timeout"),
                T("McuWizard.Card2", "Simple Periodic ADC — Set sampling interval (ms) -> quantized adc_raw/volt + eoc_irq"),
                T("McuWizard.Card3Trgo", "TIM TRGO -> ADC Trigger + RCR — Synchronize ADC conversion to TIM update/compare event"),
                T("McuWizard.Card4SysTick", "Simple Periodic Timer (SysTick) — Set interval (ms) -> fixed-rate tick_irq"),
                T("McuWizard.Card5Combo", "Full Combo — Place TimeBase, PWM, Capture, TRGO->ADC, SysTick & EXTI (1.0V edge)"),
                T("McuWizard.Card6Custom", "Specialized Custom Logic — Scaffold an editable Python block & open AI Prompt Assistant"),
                T("McuWizard.Card7Adv4Ch", "Advanced Timer 4-Ch (ARM TIM SMCR / RX MTU TGRA-D) — Sync Reset / CCLR / One-Pulse / BFA / Cascade"),
                T("McuWizard.Card8CompPwm", "Complementary 3-Ph PWM (TIM1/8 / RX MTU3-4) — Dead-time, Peak/Valley transfer, Offset ADC & BKIN"),
            };
            for (int i = 0; i < 9; i++)
            {
                int ucIdx = i;
                cardStack.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
                var rb = new RadioButton
                {
                    Name = $"rbMcuUseCase{i}",
                    Text = cardLabels[i],
                    Dock = DockStyle.Fill,
                    Font = new Font("Yu Gothic UI", 9F, i == 0 ? FontStyle.Bold : FontStyle.Regular),
                    Padding = new Padding(8, 2, 8, 2),
                    Checked = (i == 0),
                };
                rb.CheckedChanged += (_, __) =>
                {
                    if (!rb.Checked) return;
                    for (int k = 0; k < _rbUseCases.Length; k++)
                        if (_rbUseCases[k] != null)
                            _rbUseCases[k].Font = new Font("Yu Gothic UI", 9F, k == ucIdx ? FontStyle.Bold : FontStyle.Regular);
                    if (ucIdx != 6)
                    {
                        _cmbPreset.SelectedIndex = ucIdx < 6 ? ucIdx : (ucIdx - 1);
                        _rbFinishGui.Checked = true;
                        if (ucIdx == 3)
                            _cmbAdcTriggerMode.SelectedItem = "ext_trigger";
                        else if (ucIdx == 2)
                            _cmbAdcTriggerMode.SelectedItem = "periodic";
                    }
                    else
                    {
                        _rbFinishCustom.Checked = true;
                    }
                    UpdateStep3Relevance();
                    UpdateTimingPreview();
                };
                _rbUseCases[i] = rb;
                cardStack.Controls.Add(rb, 0, i);
            }
            grpStep2.Controls.Add(cardStack);
            p2.Controls.Add(grpStep2);

            // ============================================================
            // Step 3: Timing & Peripherals
            // ============================================================
            var p3 = new Panel { Name = "pnlWizardStep3", Dock = DockStyle.Fill, Visible = false };
            var step3Grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
            };
            step3Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            step3Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));

            _grpMtu = new GroupBox
            {
                Text = T("McuAssist.GrpMtu", "ARM TIM TimeBase & Compare/PWM (PSC / ARR / CCR)"),
                Dock = DockStyle.Fill,
                Padding = new Padding(8),
            };
            var mtuGrid = CreateFormGrid();
            _txtPclkHz = new TextBox { Name = "txtMtuPclk", Text = "72000000", Dock = DockStyle.Fill };
            _numPrescaler = new NumericUpDown
            {
                Name = "numMtuPrescaler",
                Minimum = 1,
                Maximum = 65536,
                Value = 72,
                Dock = DockStyle.Fill,
            };
            _cmbCountMode = new ComboBox { Name = "cmbMtuCountMode", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbCountMode.Items.AddRange(new object[] { "up", "up_down" });
            _cmbCountMode.SelectedIndex = 0;
            _numTopTicks = new NumericUpDown { Name = "numMtuTopTicks", Minimum = 1, Maximum = 1_000_000, Value = 1000, Dock = DockStyle.Fill };
            _numTgrTicks = new NumericUpDown { Name = "numMtuTgrTicks", Minimum = 0, Maximum = 1_000_000, Value = 500, Dock = DockStyle.Fill };
            _cmbOutputAction = new ComboBox { Name = "cmbMtuOutputAction", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbOutputAction.Items.AddRange(new object[] { "pwm_active_high", "pwm_active_low", "toggle", "high_on_match", "low_on_match", "one_shot_pulse" });
            _cmbOutputAction.SelectedIndex = 0;
            _numRcr = new NumericUpDown { Name = "numMtuRcr", Minimum = 0, Maximum = 255, Value = 0, Dock = DockStyle.Fill };
            _cmbTrgoSource = new ComboBox { Name = "cmbMtuTrgoSource", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbTrgoSource.Items.AddRange(new object[] { "update", "overflow", "valley", "reset" });
            _cmbTrgoSource.SelectedIndex = 0;
            _chkBreakEnable = new CheckBox
            {
                Name = "chkMtuBreakEnable",
                Text = T("McuAssist.BreakEnable", "Enable BKIN Break Fault Shutoff"),
                AutoSize = true,
                Checked = false,
            };
            _numDeadTimeTicks = new NumericUpDown
            {
                Name = "numMtuDeadTimeTicks",
                Minimum = 0,
                Maximum = 1000,
                Value = 0,
                Dock = DockStyle.Fill,
            };
            _chkPreloadEnable = new CheckBox
            {
                Name = "chkMtuPreloadEnable",
                Text = T("McuAssist.PreloadEnable", "Shadow Register Preload (OCxPE)"),
                AutoSize = true,
                Checked = false,
            };

            AddGridRow(mtuGrid, 0, T("McuAssist.PclkHz", "TIM Clock (Hz):"), _txtPclkHz);
            AddGridRow(mtuGrid, 1, T("McuAssist.Prescaler", "Prescaler (PSC+1):"), _numPrescaler);
            AddGridRow(mtuGrid, 2, T("McuAssist.CountMode", "Count Mode (CMS):"), _cmbCountMode);
            AddGridRow(mtuGrid, 3, T("McuAssist.TopTicks", "ARR Period (Top Ticks):"), _numTopTicks);
            AddGridRow(mtuGrid, 4, T("McuAssist.TgrTicks", "CCR Compare (TGR Ticks):"), _numTgrTicks);
            AddGridRow(mtuGrid, 5, T("McuAssist.OutputAction", "Compare Action:"), _cmbOutputAction);
            AddGridRow(mtuGrid, 6, T("McuAssist.Rcr", "RCR (Repeat Decimation):"), _numRcr);
            AddGridRow(mtuGrid, 7, T("McuAssist.TrgoSource", "TIM TRGO Source:"), _cmbTrgoSource);
            AddGridRow(mtuGrid, 8, T("McuAssist.DeadTime", "Dead-Time (ticks):"), _numDeadTimeTicks);
            mtuGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            mtuGrid.Controls.Add(_chkBreakEnable, 1, 9);
            mtuGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            mtuGrid.Controls.Add(_chkPreloadEnable, 1, 10);
            _grpMtu.Controls.Add(mtuGrid);

            _grpOther = new GroupBox
            {
                Text = T("McuAssist.GrpPeripherals", "InputCapture / ADC Trigger / SysTick / EXTI"),
                Dock = DockStyle.Fill,
                Padding = new Padding(8),
            };
            var otherGrid = CreateFormGrid();
            _cmbCaptureEdge = new ComboBox { Name = "cmbMtuCaptureEdge", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbCaptureEdge.Items.AddRange(new object[] { "rising", "falling", "both" });
            _cmbCaptureEdge.SelectedIndex = 0;
            _numNoiseFilter = new NumericUpDown { Name = "numMtuNoiseFilter", Minimum = 0, Maximum = 100, Value = 0, Dock = DockStyle.Fill };
            _txtCaptureTimeoutMs = new TextBox { Name = "txtMtuCaptureTimeout", Text = "0.0", Dock = DockStyle.Fill };
            _numAdcPeriodMs = new NumericUpDown { Name = "numAdcPeriodMs", DecimalPlaces = 2, Increment = 0.5M, Minimum = 0.01M, Maximum = 10000M, Value = 1.00M, Dock = DockStyle.Fill };
            _cmbAdcBits = new ComboBox { Name = "cmbAdcBits", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbAdcBits.Items.AddRange(new object[] { "8", "10", "12", "16" });
            _cmbAdcBits.SelectedItem = "12";
            _cmbAdcTriggerMode = new ComboBox { Name = "cmbAdcTriggerMode", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbAdcTriggerMode.Items.AddRange(new object[] { "periodic", "ext_trigger", "both" });
            _cmbAdcTriggerMode.SelectedIndex = 0;
            _numSysTickPeriodMs = new NumericUpDown { Name = "numSysTickPeriodMs", DecimalPlaces = 2, Increment = 0.5M, Minimum = 0.05M, Maximum = 200M, Value = 1.00M, Dock = DockStyle.Fill };
            _cmbExtEdge = new ComboBox { Name = "cmbExtIrqEdge", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbExtEdge.Items.AddRange(new object[] { "rising", "falling", "both" });
            _cmbExtEdge.SelectedIndex = 0;
            _txtExtThreshold = new TextBox { Name = "txtExtIrqThreshold", Text = "0.5", Dock = DockStyle.Fill };
            _txtExtBlankingMs = new TextBox { Name = "txtExtIrqBlanking", Text = "0.0", Dock = DockStyle.Fill };
            _txtExtDebounceMs = new TextBox { Name = "txtExtIrqDebounce", Text = "0.0", Dock = DockStyle.Fill };

            AddGridRow(otherGrid, 0, T("McuAssist.CaptureEdge", "IC Edge:"), _cmbCaptureEdge);
            AddGridRow(otherGrid, 1, T("McuAssist.NoiseFilter", "IC Noise Filter steps:"), _numNoiseFilter);
            AddGridRow(otherGrid, 2, T("McuAssist.CaptureTimeout", "IC Timeout (ms):"), _txtCaptureTimeoutMs);
            AddGridRow(otherGrid, 3, T("McuAssist.AdcTriggerMode", "ADC Trigger Mode:"), _cmbAdcTriggerMode);
            AddGridRow(otherGrid, 4, T("McuAssist.AdcPeriodMs", "ADC Sample Period (ms):"), _numAdcPeriodMs);
            AddGridRow(otherGrid, 5, T("McuAssist.AdcBits", "ADC Resolution (bits):"), _cmbAdcBits);
            AddGridRow(otherGrid, 6, T("McuAssist.SysTickPeriodMs", "SysTick Interval (ms):"), _numSysTickPeriodMs);
            AddGridRow(otherGrid, 7, T("McuAssist.ExtEdge", "EXTI Edge:"), _cmbExtEdge);
            AddGridRow(otherGrid, 8, T("McuAssist.ExtThreshold", "EXTI Threshold:"), _txtExtThreshold);
            AddGridRow(otherGrid, 9, T("McuAssist.ExtBlanking", "EXTI Blanking (ms):"), _txtExtBlankingMs);
            AddGridRow(otherGrid, 10, T("McuAssist.ExtDebounce", "EXTI Debounce (ms):"), _txtExtDebounceMs);
            _grpOther.Controls.Add(otherGrid);

            step3Grid.Controls.Add(_grpMtu, 0, 0);
            step3Grid.Controls.Add(_grpOther, 1, 0);
            p3.Controls.Add(step3Grid);

            // ============================================================
            // Step 4: StaTable ControllerBox IRQ Binding
            // ============================================================
            var p4 = new Panel { Name = "pnlWizardStep4", Dock = DockStyle.Fill, Visible = false };
            var grpCb = new GroupBox
            {
                Text = T("McuAssist.GrpControllerIrq", "StaTable ControllerBox IRQ Binding (Optional)"),
                Dock = DockStyle.Top,
                Height = 200,
                Padding = new Padding(12),
            };
            var cbFlow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 5,
            };
            cbFlow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165F));
            cbFlow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            _chkBindController = new CheckBox
            {
                Name = "chkMcuBindController",
                Text = T("McuAssist.ChkBindController", "Connect IRQ output to ControllerBox irq_bindings & inject StaTable event"),
                AutoSize = true,
                Checked = true,
            };
            cbFlow.Controls.Add(_chkBindController, 0, 0);
            cbFlow.SetColumnSpan(_chkBindController, 2);

            _cmbControllerTarget = new ComboBox { Name = "cmbMcuControllerTarget", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _txtIrqPort = new TextBox { Name = "txtMcuIrqPort", Text = "irq_mtu_match", Dock = DockStyle.Fill };
            var layerEvtPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            layerEvtPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F));
            layerEvtPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55F));
            _txtIrqLayer = new TextBox { Name = "txtMcuIrqLayer", Text = "MwOven", Dock = DockStyle.Fill };
            _txtIrqEvent = new TextBox { Name = "txtMcuIrqEvent", Text = "EV_MTU_MATCH", Dock = DockStyle.Fill };
            layerEvtPanel.Controls.Add(_txtIrqLayer, 0, 0);
            layerEvtPanel.Controls.Add(_txtIrqEvent, 1, 0);
            _cmbIrqMode = new ComboBox { Name = "cmbMcuIrqMode", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbIrqMode.Items.AddRange(new object[] { "queue", "direct" });
            _cmbIrqMode.SelectedIndex = 0;

            AddGridRow(cbFlow, 1, T("McuAssist.TargetController", "ControllerBox:"), _cmbControllerTarget);
            AddGridRow(cbFlow, 2, T("McuAssist.IrqPort", "IRQ Input Port:"), _txtIrqPort);
            AddGridRow(cbFlow, 3, T("McuAssist.IrqLayerEvent", "Layer : Event:"), layerEvtPanel);
            AddGridRow(cbFlow, 4, T("McuAssist.IrqMode", "Dispatch Mode:"), _cmbIrqMode);
            grpCb.Controls.Add(cbFlow);
            p4.Controls.Add(grpCb);

            // ============================================================
            // Step 5: Review & Finish (GUI Blocks OR Custom Python / AI)
            // ============================================================
            var p5 = new Panel { Name = "pnlWizardStep5", Dock = DockStyle.Fill, Visible = false };
            var modeSwitchBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 34,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(0, 2, 0, 2),
            };
            _rbFinishGui = new RadioButton
            {
                Name = "rbFinishGuiMode",
                Text = T("McuWizard.FinishModeGui", "Place Standard GUI Blocks on Canvas"),
                AutoSize = true,
                Checked = true,
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
            };
            _rbFinishCustom = new RadioButton
            {
                Name = "rbFinishCustomMode",
                Text = T("McuWizard.FinishModeCustom", "Custom Python Block & AI Prompt Assistant"),
                AutoSize = true,
                Margin = new Padding(18, 3, 0, 0),
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
            };
            _rbFinishGui.CheckedChanged += (_, __) => UpdateStep5Panels();
            _rbFinishCustom.CheckedChanged += (_, __) => UpdateStep5Panels();
            modeSwitchBar.Controls.Add(_rbFinishGui);
            modeSwitchBar.Controls.Add(_rbFinishCustom);

            _pnlGuiFinish = new Panel { Dock = DockStyle.Fill };
            var grpPreview = new GroupBox
            {
                Text = T("McuAssist.GrpSummary", "Calculated Timing & Auto-Wiring Summary"),
                Dock = DockStyle.Fill,
                Padding = new Padding(10),
            };
            _lblTimingPreview = new Label
            {
                Name = "lblMcuTimingPreview",
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9.5F),
                TextAlign = ContentAlignment.TopLeft,
            };
            grpPreview.Controls.Add(_lblTimingPreview);
            var placeBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 42,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 6, 0, 0),
            };
            _btnPlaceOnCanvas = new Button
            {
                Name = "btnMcuPlaceOnCanvas",
                Text = _canvasManager != null
                    ? T("McuAssist.BtnPlace", "Finish: Place && Wire Blocks on Canvas")
                    : T("McuAssist.BtnAttachImport", "Finish: Attach MCU Plan to StaTable Import"),
                UseMnemonic = false,
                AutoSize = true,
                MinimumSize = new Size(275, 32),
                Font = new Font("Yu Gothic UI", 9.5F, FontStyle.Bold),
            };
            _btnPlaceOnCanvas.Click += (_, __) => OnPlaceBlocksClicked();
            placeBar.Controls.Add(_btnPlaceOnCanvas);
            _pnlGuiFinish.Controls.Add(grpPreview);
            _pnlGuiFinish.Controls.Add(placeBar);

            _pnlCustomFinish = new Panel { Dock = DockStyle.Fill, Visible = false };
            var customLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
            };
            customLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            customLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            customLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var grpCustomSpec = new GroupBox
            {
                Text = T("McuAssist.GrpCustomSpec", "Custom MCU / Interrupt Python Component (user_components/<Name>/subsystem.py)"),
                Dock = DockStyle.Top,
                Height = 180,
                Padding = new Padding(8),
            };
            var customGrid = CreateFormGrid();
            _txtCustomName = new TextBox { Name = "txtMcuCustomName", Text = "CustomArmTimIrqBlock", Dock = DockStyle.Fill };
            _cmbCustomTemplate = new ComboBox { Name = "cmbMcuCustomTemplate", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbCustomTemplate.Items.AddRange(new object[]
            {
                "ARM TIM Compare/Capture + EXTI Edge IRQ Block (STM32/GD32/AT32)",
                "Advanced TIM1/TIM8 Complementary Dead-Time PWM",
                "Fixed-Period ADC Oversampling + Moving Average EOC IRQ",
                "Minimal Custom ARM MCU / NVIC ISR Skeleton",
            });
            _cmbCustomTemplate.SelectedIndex = 0;
            _txtCustomInputs = new TextBox { Name = "txtMcuCustomInputs", Text = "vin, pin_in, enable, reset", Dock = DockStyle.Fill };
            _txtCustomOutputs = new TextBox { Name = "txtMcuCustomOutputs", Text = "pwm_out, irq_pulse, period_ms", Dock = DockStyle.Fill };
            _txtCustomParams = new TextBox { Name = "txtMcuCustomParams", Text = "sample_period_ms=1.0, top_ticks=1000, tgr_ticks=500, threshold=0.5", Dock = DockStyle.Fill };
            _chkPlaceScaffolded = new CheckBox
            {
                Name = "chkMcuPlaceScaffolded",
                Text = T("McuAssist.ChkPlaceScaffolded", "Also place custom block onto Canvas after scaffolding"),
                AutoSize = true,
                Checked = true,
            };

            AddGridRow(customGrid, 0, T("McuAssist.CustomName", "Component Class Name:"), _txtCustomName);
            AddGridRow(customGrid, 1, T("McuAssist.CustomTemplate", "Python Template:"), _cmbCustomTemplate);
            AddGridRow(customGrid, 2, T("McuAssist.CustomInputs", "Input Ports (comma):"), _txtCustomInputs);
            AddGridRow(customGrid, 3, T("McuAssist.CustomOutputs", "Output Ports (comma):"), _txtCustomOutputs);
            AddGridRow(customGrid, 4, T("McuAssist.CustomParams", "Parameters (k=v, ...):"), _txtCustomParams);
            customGrid.Controls.Add(_chkPlaceScaffolded, 1, 5);
            grpCustomSpec.Controls.Add(customGrid);
            customLayout.Controls.Add(grpCustomSpec, 0, 0);

            var grpCodePreview = new GroupBox
            {
                Text = T("McuAssist.GrpCodePreview", "Generated Python Skeleton Preview (Editable & AI-Ready)"),
                Dock = DockStyle.Fill,
                Padding = new Padding(8),
            };
            _txtPythonPreview = new TextBox
            {
                Name = "txtMcuPythonPreview",
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font("Consolas", 9F),
            };
            grpCodePreview.Controls.Add(_txtPythonPreview);
            customLayout.Controls.Add(grpCodePreview, 0, 1);

            var customActions = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 40,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 4, 0, 0),
            };
            _btnOpenAiPrompt = new Button
            {
                Name = "btnMcuOpenAiPrompt",
                Text = T("McuAssist.BtnOpenAi", "Ask AI Prompt Assistant (MCU/ISR Mode)..."),
                AutoSize = true,
                MinimumSize = new Size(255, 30),
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
            };
            _btnOpenPythonEditor = new Button
            {
                Name = "btnMcuOpenPythonEditor",
                Text = T("McuAssist.BtnOpenEditor", "Open in Python Editor..."),
                AutoSize = true,
                MinimumSize = new Size(175, 30),
            };
            _btnScaffoldOnly = new Button
            {
                Name = "btnMcuScaffoldPython",
                Text = T("McuAssist.BtnScaffold", "Scaffold && Add to Palette"),
                UseMnemonic = false,
                AutoSize = true,
                MinimumSize = new Size(180, 30),
            };
            _btnOpenAiPrompt.Click += (_, __) => OnOpenAiPromptClicked();
            _btnOpenPythonEditor.Click += (_, __) => OnOpenPythonEditorClicked();
            _btnScaffoldOnly.Click += (_, __) => OnScaffoldClicked();
            customActions.Controls.Add(_btnOpenAiPrompt);
            customActions.Controls.Add(_btnOpenPythonEditor);
            customActions.Controls.Add(_btnScaffoldOnly);
            customLayout.Controls.Add(customActions, 0, 2);
            _pnlCustomFinish.Controls.Add(customLayout);

            p5.Controls.Add(_pnlGuiFinish);
            p5.Controls.Add(_pnlCustomFinish);
            p5.Controls.Add(modeSwitchBar);

            _stepPanels[0] = p1;
            _stepPanels[1] = p2;
            _stepPanels[2] = p3;
            _stepPanels[3] = p4;
            _stepPanels[4] = p5;
            foreach (var sp in _stepPanels)
                _wizardHost.Controls.Add(sp);

            // Bottom Wizard navigation bar + status
            var bottomBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 46,
                Padding = new Padding(10, 8, 10, 8),
                BackColor = Color.FromArgb(238, 242, 248),
            };
            _lblStatus = new Label
            {
                Name = "lblMcuStatus",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Text = T("McuAssist.Ready", "Ready."),
            };
            _btnBack = new Button
            {
                Name = "btnMcuBack",
                Text = T("McuWizard.BtnBack", "< Back"),
                Dock = DockStyle.Right,
                Width = 90,
                Margin = new Padding(4, 0, 4, 0),
            };
            _btnBack.Click += (_, __) => GoToStep(_currentStep - 1);
            _btnNext = new Button
            {
                Name = "btnMcuNext",
                Text = T("McuWizard.BtnNext", "Next >"),
                Dock = DockStyle.Right,
                Width = 100,
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
            };
            _btnNext.Click += (_, __) => OnWizardNextClicked();
            _btnClose = new Button
            {
                Name = "btnMcuClose",
                Text = T("McuAssist.BtnClose", "Close"),
                Dock = DockStyle.Right,
                Width = 85,
            };
            _btnClose.Click += (_, __) => Close();

            bottomBar.Controls.Add(_lblStatus);
            bottomBar.Controls.Add(_btnBack);
            bottomBar.Controls.Add(_btnNext);
            bottomBar.Controls.Add(_btnClose);

            Controls.Add(_wizardHost);
            Controls.Add(wizardHeader);
            Controls.Add(bottomBar);

            // Reactive updates
            ReloadVendorProfiles();
            PopulateControllerTargets(preferredController);
            HookPreviewEvents();
            ApplyVendorProfileAtIndex(0);
            ApplyPresetDefaultsToFields();
            if (!string.IsNullOrWhiteSpace(initialIrqLayer))
                _txtIrqLayer.Text = initialIrqLayer.Trim();
            if (!string.IsNullOrWhiteSpace(initialIrqEvent))
                _txtIrqEvent.Text = initialIrqEvent.Trim();
            UpdateStep3Relevance();
            UpdateTimingPreview();
            UpdatePythonPreview();
            GoToStep(0);
        }

        public void GoToStep(int zeroBasedStep)
        {
            int target = Math.Max(0, Math.Min(4, zeroBasedStep));
            _currentStep = target;
            for (int i = 0; i < 5; i++)
            {
                _stepPanels[i].Visible = (i == target);
                if (i == target) _stepPanels[i].BringToFront();

                bool active = (i == target);
                _stepNavButtons[i].BackColor = active ? Color.FromArgb(30, 90, 170) : SystemColors.ControlLight;
                _stepNavButtons[i].ForeColor = active ? Color.White : Color.FromArgb(40, 50, 70);
                _stepNavButtons[i].Font = new Font("Yu Gothic UI", 9F, active ? FontStyle.Bold : FontStyle.Regular);
            }

            string[] headlines =
            {
                T("McuWizard.Head1", "Step 1 of 5: Choose your target MCU family & vendor pack (STM32 / GD32 / AT32 or imported RA/RZ)."),
                T("McuWizard.Head2", "Step 2 of 5: Choose the timer / ADC / interrupt pattern (or branch to custom Python & AI)."),
                T("McuWizard.Head3", "Step 3 of 5: Tune clock prescaler (PSC+1), ARR period, compare duty, ADC sample period, and EXTI thresholds."),
                T("McuWizard.Head4", "Step 4 of 5: Optionally bind hardware IRQ pulses to a StaTable ControllerBox state-machine event."),
                T("McuWizard.Head5", "Step 5 of 5: Review timing & auto-wiring, place blocks on Canvas, or generate Custom Python / AI code."),
            };
            _lblStepHeadline.Text = headlines[target];
            _btnBack.Enabled = target > 0;
            _btnNext.Enabled = target < 4;
            if (target == 4)
            {
                UpdateTimingPreview();
                UpdateStep5Panels();
            }
        }

        private void OnWizardNextClicked()
        {
            if (_currentStep == 1 && _rbUseCases[6] != null && _rbUseCases[6].Checked)
            {
                // Specialized Custom Python / AI use case jumps straight to Step 5 Custom mode
                _rbFinishCustom.Checked = true;
                GoToStep(4);
                return;
            }
            GoToStep(_currentStep + 1);
        }

        private void UpdateStep3Relevance()
        {
            string key = GetSelectedPresetKey();
            bool needTim = key == "mtu_compare_match" || key == "mtu_input_capture" || key == "tim_trgo_adc" || key == "full_rx_combo";
            bool needOther = key == "mtu_input_capture" || key == "periodic_adc" || key == "tim_trgo_adc" || key == "systick_timer" || key == "full_rx_combo";
            if (_grpMtu != null) _grpMtu.Enabled = needTim;
            if (_grpOther != null) _grpOther.Enabled = needOther;
        }

        private void UpdateStep5Panels()
        {
            bool custom = _rbFinishCustom != null && _rbFinishCustom.Checked;
            if (_pnlGuiFinish != null) _pnlGuiFinish.Visible = !custom;
            if (_pnlCustomFinish != null) _pnlCustomFinish.Visible = custom;
        }

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            if (string.IsNullOrEmpty(s) || s == key || (s.StartsWith("[") && s.EndsWith("]")))
                return fallback;
            return s;
        }

        private static TableLayoutPanel CreateFormGrid()
        {
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                AutoScroll = true,
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48F));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52F));
            return grid;
        }

        private static void AddGridRow(TableLayoutPanel grid, int row, string labelText, Control input)
        {
            while (grid.RowStyles.Count <= row)
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var lbl = new Label
            {
                Text = labelText,
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(2, 4, 4, 4),
            };
            input.Margin = new Padding(2, 2, 2, 2);
            grid.Controls.Add(lbl, 0, row);
            grid.Controls.Add(input, 1, row);
        }

        private void PopulateControllerTargets(ComponentControl preferredController = null)
        {
            _cmbControllerTarget.Items.Clear();
            var controllers = GetCanvasControllerBoxes();
            if (controllers.Count == 0)
            {
                if (_canvasManager == null)
                {
                    _cmbControllerTarget.Items.Add(T("McuAssist.PendingStaTableController", "(Imported StaTable ControllerBox)"));
                    _cmbControllerTarget.SelectedIndex = 0;
                    _chkBindController.Checked = true;
                    _chkBindController.Enabled = true;
                    _cmbControllerTarget.Enabled = false;
                }
                else
                {
                    _cmbControllerTarget.Items.Add(T("McuAssist.NoControllerBox", "(No ControllerBox on Canvas)"));
                    _cmbControllerTarget.SelectedIndex = 0;
                    _chkBindController.Checked = false;
                    _chkBindController.Enabled = false;
                    _cmbControllerTarget.Enabled = false;
                }
                return;
            }

            int preferredIdx = 0;
            for (int i = 0; i < controllers.Count; i++)
            {
                _cmbControllerTarget.Items.Add(controllers[i].InstanceName);
                if (preferredController != null && ReferenceEquals(controllers[i], preferredController))
                    preferredIdx = i;
            }
            _cmbControllerTarget.SelectedIndex = preferredIdx;
            _chkBindController.Enabled = true;
            _cmbControllerTarget.Enabled = true;
        }

        private List<ComponentControl> GetCanvasControllerBoxes()
        {
            if (_canvasManager == null) return new List<ComponentControl>();
            return _canvasManager.GetAllComponents()
                .Where(c => c?.Descriptor != null && string.Equals(c.Descriptor.Type, "ControllerBox", StringComparison.Ordinal))
                .ToList();
        }

        private void HookPreviewEvents()
        {
            _cmbPreset.SelectedIndexChanged += (_, __) =>
            {
                ApplyPresetDefaultsToFields();
                UpdateTimingPreview();
            };
            _cmbMcuProfile.SelectedIndexChanged += (_, __) =>
            {
                if (!_applyingVendorProfile)
                    ApplyVendorProfileAtIndex(_cmbMcuProfile.SelectedIndex);
            };
            EventHandler onMtuChanged = (_, __) => UpdateTimingPreview();
            _txtPclkHz.TextChanged += onMtuChanged;
            _numPrescaler.ValueChanged += onMtuChanged;
            _cmbCountMode.SelectedIndexChanged += onMtuChanged;
            _numTopTicks.ValueChanged += onMtuChanged;
            _numTgrTicks.ValueChanged += onMtuChanged;
            _cmbOutputAction.SelectedIndexChanged += onMtuChanged;
            _numRcr.ValueChanged += onMtuChanged;
            _cmbTrgoSource.SelectedIndexChanged += onMtuChanged;
            _chkBreakEnable.CheckedChanged += onMtuChanged;
            _numDeadTimeTicks.ValueChanged += onMtuChanged;
            _chkPreloadEnable.CheckedChanged += onMtuChanged;
            _txtCaptureTimeoutMs.TextChanged += onMtuChanged;
            _txtExtDebounceMs.TextChanged += onMtuChanged;
            _cmbCaptureEdge.SelectedIndexChanged += onMtuChanged;
            _cmbAdcTriggerMode.SelectedIndexChanged += onMtuChanged;
            _numAdcPeriodMs.ValueChanged += onMtuChanged;
            _cmbAdcBits.SelectedIndexChanged += onMtuChanged;
            _numSysTickPeriodMs.ValueChanged += onMtuChanged;
            _cmbExtEdge.SelectedIndexChanged += onMtuChanged;
            _chkBindController.CheckedChanged += onMtuChanged;
            _txtIrqPort.TextChanged += onMtuChanged;
            _txtIrqLayer.TextChanged += onMtuChanged;
            _txtIrqEvent.TextChanged += onMtuChanged;
            _cmbIrqMode.SelectedIndexChanged += onMtuChanged;

            EventHandler onCustomChanged = (_, __) => UpdatePythonPreview();
            _txtCustomName.TextChanged += onCustomChanged;
            _cmbCustomTemplate.SelectedIndexChanged += onCustomChanged;
            _txtCustomInputs.TextChanged += onCustomChanged;
            _txtCustomOutputs.TextChanged += onCustomChanged;
            _txtCustomParams.TextChanged += onCustomChanged;
        }

        private string GetSelectedPresetKey()
        {
            switch (_cmbPreset.SelectedIndex)
            {
                case 0: return "mtu_compare_match";
                case 1: return "mtu_input_capture";
                case 2: return "periodic_adc";
                case 3: return "tim_trgo_adc";
                case 4: return "systick_timer";
                case 5: return "full_rx_combo";
                case 6: return "adv_timer_4ch";
                case 7: return "comp_pwm_3ch";
                default: return "full_rx_combo";
            }
        }

        private void ApplyPresetDefaultsToFields()
        {
            switch (GetSelectedPresetKey())
            {
                case "mtu_compare_match":
                    _txtIrqPort.Text = "irq_mtu_match";
                    _txtIrqEvent.Text = "EV_MTU_MATCH";
                    break;
                case "mtu_input_capture":
                    _txtIrqPort.Text = "irq_mtu_ic";
                    _txtIrqEvent.Text = "EV_MTU_IC";
                    break;
                case "periodic_adc":
                    _txtIrqPort.Text = "irq_adc_eoc";
                    _txtIrqEvent.Text = "EV_ADC_EOC";
                    break;
                case "tim_trgo_adc":
                    _txtIrqPort.Text = "irq_adc_eoc";
                    _txtIrqEvent.Text = "EV_ADC_SYNC_EOC";
                    break;
                case "systick_timer":
                    _txtIrqPort.Text = "irq_systick";
                    _txtIrqEvent.Text = "EV_SYSTICK";
                    break;
                case "full_rx_combo":
                    _txtIrqPort.Text = "irq_mtu_match";
                    _txtIrqEvent.Text = "EV_MTU_MATCH";
                    break;
            }
        }

        public void ReloadVendorProfiles(string selectProfileId = null)
        {
            _applyingVendorProfile = true;
            try
            {
                var packs = McuVendorPackLoader.LoadAllPacks(_projectDir);
                _loadedProfiles = McuVendorPackLoader.GetAllProfiles(packs);
                _cmbMcuProfile.Items.Clear();
                int targetIdx = 0;
                for (int i = 0; i < _loadedProfiles.Count; i++)
                {
                    var p = _loadedProfiles[i];
                    _cmbMcuProfile.Items.Add(p.DisplayName);
                    if (!string.IsNullOrWhiteSpace(selectProfileId) &&
                        string.Equals(p.Id, selectProfileId, StringComparison.OrdinalIgnoreCase))
                    {
                        targetIdx = i;
                    }
                }
                _cmbMcuProfile.Items.Add(T("McuAssist.CustomClockOption", "Custom TIM Clock / PSC..."));
                _cmbMcuProfile.SelectedIndex = _cmbMcuProfile.Items.Count > 0 ? targetIdx : -1;
            }
            finally
            {
                _applyingVendorProfile = false;
            }
            UpdateVendorDetailsLabel();
        }

        private void UpdateVendorDetailsLabel()
        {
            if (_lblVendorDetails == null) return;
            var p = GetSelectedVendorProfile();
            if (p == null)
            {
                _lblVendorDetails.Text = "Mode     : Custom manual clock & prescaler (editable in Step 3)\r\nTimer    : TIM / Generic Counter\r\nHAL Hint : Custom firmware or AI Prompt Assistant";
                return;
            }
            double tickHz = p.ClockHz / Math.Max(1, p.DefaultPrescaler);
            _lblVendorDetails.Text =
                $"Vendor   : {p.Vendor} ({p.PackId})\r\n" +
                $"Chip/Tim : {p.Family}  |  {p.TimerLabel}  |  IRQ: {p.ExtIrqLabel}\r\n" +
                $"Default  : {p.ClockHz / 1e6:0.#} MHz / PSC={p.DefaultPrescaler} -> {tickHz / 1e6:0.###} MHz tick\r\n" +
                $"HAL/SDK  : {p.HalHint}";
        }

        public McuChipProfile GetSelectedVendorProfile()
        {
            int idx = _cmbMcuProfile.SelectedIndex;
            if (idx >= 0 && idx < _loadedProfiles.Count)
                return _loadedProfiles[idx];
            return null;
        }

        public static (double ClockHz, int Prescaler) GetArmClockPreset(int index)
        {
            var packs = McuVendorPackLoader.LoadAllPacks(Directory.GetCurrentDirectory());
            var profiles = McuVendorPackLoader.GetAllProfiles(packs);
            if (index >= 0 && index < profiles.Count)
                return (profiles[index].ClockHz, profiles[index].DefaultPrescaler);
            return (72_000_000.0, 72);
        }

        private void ApplyVendorProfileAtIndex(int index)
        {
            if (index < 0 || index >= _loadedProfiles.Count)
            {
                UpdateVendorDetailsLabel();
                return;
            }
            var p = _loadedProfiles[index];
            _applyingVendorProfile = true;
            try
            {
                _txtPclkHz.Text = ((long)p.ClockHz).ToString(CultureInfo.InvariantCulture);
                _numPrescaler.Value = Math.Max(_numPrescaler.Minimum, Math.Min(_numPrescaler.Maximum, p.DefaultPrescaler));
                _numTopTicks.Value = Math.Max(_numTopTicks.Minimum, Math.Min(_numTopTicks.Maximum, p.DefaultTopTicks));
                _numTgrTicks.Value = Math.Max(_numTgrTicks.Minimum, Math.Min(_numTgrTicks.Maximum, p.DefaultTgrTicks));
                if (p.DefaultAdcPeriodMs > 0)
                    _numAdcPeriodMs.Value = Math.Max(_numAdcPeriodMs.Minimum, Math.Min(_numAdcPeriodMs.Maximum, (decimal)p.DefaultAdcPeriodMs));
            }
            finally
            {
                _applyingVendorProfile = false;
            }
            UpdateVendorDetailsLabel();
            UpdateTimingPreview();
        }

        private McuPresetSpec CollectSpecFromUi()
        {
            double pclk = ParseDouble(_txtPclkHz.Text, 72_000_000.0);
            int pre = Math.Max(1, (int)_numPrescaler.Value);
            int bits = int.TryParse(_cmbAdcBits.SelectedItem?.ToString(), out var b) ? b : 12;
            return new McuPresetSpec
            {
                PresetKey = GetSelectedPresetKey(),
                PclkHz = Math.Max(1.0, pclk),
                Prescaler = pre,
                CountMode = _cmbCountMode.SelectedItem?.ToString() ?? "up",
                TopTicks = (int)_numTopTicks.Value,
                TgrTicks = (int)_numTgrTicks.Value,
                OutputAction = _cmbOutputAction.SelectedItem?.ToString() ?? "pwm_active_high",
                CaptureEdge = _cmbCaptureEdge.SelectedItem?.ToString() ?? "rising",
                NoiseFilterSteps = (int)_numNoiseFilter.Value,
                AdcSamplePeriodMs = (double)_numAdcPeriodMs.Value,
                AdcBits = bits,
                ExtIrqEdge = _cmbExtEdge.SelectedItem?.ToString() ?? "rising",
                ExtIrqThreshold = ParseDouble(_txtExtThreshold.Text, 0.5),
                ExtIrqBlankingMs = Math.Max(0.0, ParseDouble(_txtExtBlankingMs.Text, 0.0)),
                Rcr = (int)_numRcr.Value,
                TrgoSource = _cmbTrgoSource.SelectedItem?.ToString() ?? "update",
                BreakEnable = _chkBreakEnable.Checked,
                DeadTimeTicks = (int)_numDeadTimeTicks.Value,
                PreloadEnable = _chkPreloadEnable.Checked,
                CaptureTimeoutMs = Math.Max(0.0, ParseDouble(_txtCaptureTimeoutMs.Text, 0.0)),
                ExtIrqDebounceMs = Math.Max(0.0, ParseDouble(_txtExtDebounceMs.Text, 0.0)),
                AdcTriggerMode = _cmbAdcTriggerMode.SelectedItem?.ToString() ?? "periodic",
                SysTickPeriodMs = (double)_numSysTickPeriodMs.Value,
                BindToControllerBox = _chkBindController.Checked && _chkBindController.Enabled,
                IrqPortName = (_txtIrqPort.Text ?? "").Trim(),
                IrqLayer = (_txtIrqLayer.Text ?? "").Trim(),
                IrqEvent = (_txtIrqEvent.Text ?? "").Trim(),
                IrqMode = _cmbIrqMode.SelectedItem?.ToString() ?? "queue",
            };
        }

        private void UpdateTimingPreview()
        {
            var spec = CollectSpecFromUi();
            double tickHz = spec.PclkHz / spec.Prescaler;
            double cycleDenom = spec.CountMode == "up_down" ? Math.Max(1, spec.TopTicks * 2) : Math.Max(1, spec.TopTicks);
            double timerFreqHz = tickHz / cycleDenom;
            double periodMs = timerFreqHz > 0 ? (1000.0 / timerFreqHz) : 0.0;
            double dutyPct = spec.TopTicks > 0 ? Math.Min(100.0, Math.Max(0.0, (spec.TgrTicks * 100.0) / spec.TopTicks)) : 0.0;
            double adcFreqHz = spec.AdcSamplePeriodMs > 0 ? 1000.0 / spec.AdcSamplePeriodMs : 0.0;

            var activeProfile = GetSelectedVendorProfile();
            var sb = new StringBuilder();
            if (activeProfile != null)
            {
                sb.AppendLine($"Vendor / HAL    = {activeProfile.Vendor} | {activeProfile.TimerLabel} ({activeProfile.HalHint})");
            }
            double uevFreqHz = timerFreqHz / Math.Max(1, spec.Rcr + 1);
            sb.AppendLine($"TIM tick_hz     = {tickHz:N1} Hz (Clock={spec.PclkHz:N0} / PSC={spec.Prescaler})");
            sb.AppendLine($"TIM carrier/ARR = {timerFreqHz:F2} Hz (period={periodMs:F4} ms, mode={spec.CountMode}, ARR+1={spec.TopTicks}, RCR={spec.Rcr} -> UEV={uevFreqHz:F2} Hz)");
            sb.AppendLine($"Compare duty    = {dutyPct:F1}% (CCR={spec.TgrTicks}, action={spec.OutputAction}, preload={(spec.PreloadEnable ? "OCxPE" : "OFF")}, dead={spec.DeadTimeTicks}, BKIN={(spec.BreakEnable ? "ON" : "OFF")})");
            sb.AppendLine($"ADC / SysTick   = mode={spec.AdcTriggerMode}, {spec.AdcSamplePeriodMs:F2} ms ({adcFreqHz:F1} Hz, {spec.AdcBits}-bit) | SysTick={spec.SysTickPeriodMs:F2} ms");
            if (spec.PresetKey == "mtu_compare_match")
                sb.AppendLine("Auto-place/wire : MtuTimeBase.tcnt -> MtuCompareMatch.tcnt (TIM ARR/CCR + optional BKIN)");
            else if (spec.PresetKey == "mtu_input_capture")
                sb.AppendLine("Auto-place/wire : MtuTimeBase.tcnt -> MtuInputCapture.tcnt (TIM Input Capture)");
            else if (spec.PresetKey == "periodic_adc")
                sb.AppendLine("Auto-place/wire : McuAdc (fixed-period eoc_irq + quantized adc_raw/adc_volt)");
            else if (spec.PresetKey == "tim_trgo_adc")
                sb.AppendLine($"Auto-place/wire : MtuTimeBase.trgo ({spec.TrgoSource}) -> McuAdc.trig_in (sync ADC + RCR={spec.Rcr})");
            else if (spec.PresetKey == "systick_timer")
                sb.AppendLine($"Auto-place/wire : McuSysTick (interval={spec.SysTickPeriodMs:F2} ms, tick_irq -> ControllerBox)");
            else if (spec.PresetKey == "adv_timer_4ch")
                sb.AppendLine("Auto-place/wire : AdvancedTimer4Ch (4-ch CCR1-4/TGRA-D + CCLR/SMCR sync reset/cascade/one-pulse)");
            else if (spec.PresetKey == "comp_pwm_3ch")
                sb.AppendLine($"Auto-place/wire : ComplementaryPwm3Ch.trgo_adc -> McuAdc.trig_in (6-pin dead-time PWM + BKIN/POE)");
            else
                sb.AppendLine("Auto-place/wire : MtuTimeBase + MtuCompareMatch + MtuInputCapture + McuAdc (TRGO) + McuSysTick + McuExtIrq");

            if (spec.BindToControllerBox && !string.IsNullOrEmpty(spec.IrqPortName) && !string.IsNullOrEmpty(spec.IrqLayer) && !string.IsNullOrEmpty(spec.IrqEvent))
            {
                sb.AppendLine($"Controller IRQ  : {spec.IrqPortName} -> {spec.IrqLayer}:{spec.IrqEvent}:{spec.IrqMode}");
            }

            _lblTimingPreview.Text = sb.ToString();
        }

        private void OnImportVendorPackClicked()
        {
            using var dlg = new OpenFileDialog
            {
                Title = T("McuAssist.ImportVendorTitle", "Import MCU Vendor Pack (.json or .zip)"),
                Filter = "MCU Vendor Packs (*.json;*.zip)|*.json;*.zip|JSON Pack (*.json)|*.json|ZIP Bundle (*.zip)|*.zip",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            string targetVendorsDir = McuVendorPackLoader.ResolveEffectiveVendorsRoot();
            string targetUcDir = Path.Combine(_projectDir, "user_components");
            var res = McuVendorPackLoader.ImportVendorPack(dlg.FileName, targetVendorsDir, targetUcDir, overwrite: true);
            if (!res.Ok)
            {
                MessageBox.Show(this, res.ErrorMessage, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            foreach (var compName in res.InstalledComponentNames)
                _onSubsystemCreated?.Invoke(compName);

            ReloadVendorProfiles();
            if (_loadedProfiles.Count > 0)
            {
                int newIdx = _loadedProfiles.FindIndex(p => res.InstalledPackIds.Contains(p.PackId, StringComparer.OrdinalIgnoreCase));
                if (newIdx >= 0)
                {
                    _cmbMcuProfile.SelectedIndex = newIdx;
                    ApplyVendorProfileAtIndex(newIdx);
                }
            }
            _lblStatus.Text = $"Imported {res.PacksInstalled} vendor pack(s), {res.CustomComponentsInstalled} custom component(s).";
            MessageBox.Show(
                this,
                $"Installed vendor pack(s): {string.Join(", ", res.InstalledPackIds)}\nLocation: {targetVendorsDir}",
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void OnExportVendorTemplateClicked()
        {
            using var dlg = new SaveFileDialog
            {
                Title = T("McuAssist.ExportTemplateTitle", "Save Standalone MCU Vendor Pack Template (.json)"),
                Filter = "MCU Vendor Pack JSON (*.json)|*.json",
                FileName = "renesas_ra_rz_template.json",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllText(dlg.FileName, McuVendorPackLoader.BuildTemplatePackJson(), new UTF8Encoding(false));
            _lblStatus.Text = $"Saved vendor pack template -> {dlg.FileName}";
            MessageBox.Show(
                this,
                $"Saved vendor pack template:\n{dlg.FileName}\n\nManufacturers or users can customize clock_hz, allowed_prescalers, hal_hint, and import it without rebuilding PowerSimBuilder.",
                Text,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        private void OnPlaceBlocksClicked()
        {
            var spec = CollectSpecFromUi();
            if (_canvasManager == null)
            {
                ConfirmedPresetSpec = spec;
                _lblStatus.Text = "MCU plan attached to StaTable Import.";
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

            var targetName = _cmbControllerTarget.SelectedItem?.ToString();
            var targetController = GetCanvasControllerBoxes()
                .FirstOrDefault(c => string.Equals(c.InstanceName, targetName, StringComparison.Ordinal));

            var res = BuildAndPlacePreset(_canvasManager, spec, targetController);
            LastPlacementResult = res;
            ConfirmedPresetSpec = spec;
            _lblStatus.Text = res.Summary;
            MessageBox.Show(this, res.Summary, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static AssemblyPlacementResult BuildAndPlacePreset(
            CanvasManager canvasManager,
            McuPresetSpec spec,
            ComponentControl targetController = null)
        {
            if (canvasManager == null) throw new ArgumentNullException(nameof(canvasManager));
            if (spec == null) throw new ArgumentNullException(nameof(spec));

            var result = new AssemblyPlacementResult();
            double tickHz = Math.Max(1.0, spec.PclkHz / Math.Max(1, spec.Prescaler));

            // Pick a clean region below or right of existing components
            var existing = canvasManager.GetAllComponents();
            int baseX = 80;
            int baseY = existing.Count == 0
                ? 80
                : existing.Max(c => c.Bottom) + 60;

            ComponentControl AddTypedBlock(string dictKey, int col, int row, Action<Dictionary<string, object>> configure)
            {
                if (!ComponentDescriptorDictionary.Descriptors.TryGetValue(dictKey, out var desc))
                    throw new InvalidOperationException($"Descriptor '{dictKey}' not found.");

                int x = baseX + col * 240;
                int y = baseY + row * 150;
                canvasManager.AddComponent(desc, new Point(x, y));
                var placed = canvasManager.GetAllComponents().Last();
                configure?.Invoke(placed.Parameters);
                result.PlacedComponents.Add(placed);
                return placed;
            }

            void ConfigureTimeBase(Dictionary<string, object> p)
            {
                p["pclk_hz"] = spec.PclkHz;
                p["prescaler"] = spec.Prescaler;
                p["count_mode"] = spec.CountMode;
                p["top_ticks"] = spec.TopTicks;
                p["auto_clear"] = true;
                p["rcr"] = spec.Rcr;
                p["trgo_source"] = spec.TrgoSource ?? "update";
            }

            void ConfigureCompare(Dictionary<string, object> p)
            {
                p["tgr_ticks"] = spec.TgrTicks;
                p["top_ticks"] = spec.TopTicks;
                p["output_action"] = spec.OutputAction;
                p["tick_hz"] = tickHz;
                p["dead_time_ticks"] = spec.DeadTimeTicks;
                p["preload_enable"] = spec.PreloadEnable;
                p["break_enable"] = spec.BreakEnable;
            }

            void ConfigureCapture(Dictionary<string, object> p)
            {
                p["edge"] = spec.CaptureEdge;
                p["threshold"] = spec.ExtIrqThreshold;
                p["tick_hz"] = tickHz;
                p["top_ticks"] = spec.TopTicks;
                p["noise_filter_steps"] = spec.NoiseFilterSteps;
                p["timeout_ms"] = spec.CaptureTimeoutMs;
            }

            void ConfigureAdc(Dictionary<string, object> p)
            {
                p["sample_period_ms"] = spec.AdcSamplePeriodMs;
                p["bits"] = spec.AdcBits;
                p["trigger_mode"] = spec.AdcTriggerMode ?? "periodic";
            }

            void ConfigureSysTick(Dictionary<string, object> p)
            {
                p["core_clk_hz"] = spec.PclkHz;
                int reload = Math.Max(1, Math.Min(0xFFFFFF, (int)Math.Round(spec.PclkHz * (spec.SysTickPeriodMs / 1000.0))));
                p["reload_ticks"] = reload;
                p["tickint_enable"] = true;
            }

            void ConfigureExtIrq(Dictionary<string, object> p)
            {
                p["edge"] = spec.ExtIrqEdge;
                p["threshold"] = spec.ExtIrqThreshold;
                p["blanking_ms"] = spec.ExtIrqBlankingMs;
                p["debounce_ms"] = spec.ExtIrqDebounceMs;
            }

            ComponentControl primaryIrqSource = null;
            string primaryIrqOutPort = null;

            switch (spec.PresetKey)
            {
                case "mtu_compare_match":
                {
                    var tb = AddTypedBlock("MTU TimeBase", 0, 0, ConfigureTimeBase);
                    var cm = AddTypedBlock("MTU CompareMatch", 1, 0, ConfigureCompare);
                    canvasManager.AddConnection(tb, "tcnt", cm, "tcnt");
                    result.ConnectionsAdded++;
                    if (spec.PreloadEnable)
                    {
                        canvasManager.AddConnection(tb, "uev_irq", cm, "update_in");
                        result.ConnectionsAdded++;
                    }
                    primaryIrqSource = cm;
                    primaryIrqOutPort = "match_irq";
                    break;
                }
                case "mtu_input_capture":
                {
                    var tb = AddTypedBlock("MTU TimeBase", 0, 0, ConfigureTimeBase);
                    var ic = AddTypedBlock("MTU InputCapture", 1, 0, ConfigureCapture);
                    canvasManager.AddConnection(tb, "tcnt", ic, "tcnt");
                    canvasManager.AddConnection(tb, "overflow_irq", ic, "overflow_in");
                    result.ConnectionsAdded += 2;
                    primaryIrqSource = ic;
                    primaryIrqOutPort = "ic_irq";
                    break;
                }
                case "periodic_adc":
                {
                    var adc = AddTypedBlock("MCU ADC", 0, 0, ConfigureAdc);
                    primaryIrqSource = adc;
                    primaryIrqOutPort = "eoc_irq";
                    break;
                }
                case "tim_trgo_adc":
                {
                    var tb = AddTypedBlock("MTU TimeBase", 0, 0, ConfigureTimeBase);
                    var adc = AddTypedBlock("MCU ADC", 1, 0, p =>
                    {
                        ConfigureAdc(p);
                        p["trigger_mode"] = string.IsNullOrWhiteSpace(spec.AdcTriggerMode) || spec.AdcTriggerMode == "periodic"
                            ? "ext_trigger"
                            : spec.AdcTriggerMode;
                    });
                    canvasManager.AddConnection(tb, "trgo", adc, "trig_in");
                    result.ConnectionsAdded++;
                    primaryIrqSource = adc;
                    primaryIrqOutPort = "eoc_irq";
                    break;
                }
                case "systick_timer":
                {
                    var st = AddTypedBlock("MCU SysTick", 0, 0, ConfigureSysTick);
                    primaryIrqSource = st;
                    primaryIrqOutPort = "tick_irq";
                    break;
                }
                case "adv_timer_4ch":
                {
                    var adv = AddTypedBlock("Advanced Timer 4Ch", 0, 0, p =>
                    {
                        p["pclk_hz"] = spec.PclkHz;
                        p["prescaler"] = spec.Prescaler;
                        p["count_mode"] = spec.CountMode;
                        p["top_ticks"] = spec.TopTicks;
                        p["rcr"] = spec.Rcr;
                        p["preload_enable"] = spec.PreloadEnable;
                        p["trgo_source"] = spec.TrgoSource ?? "update";
                    });
                    primaryIrqSource = adv;
                    primaryIrqOutPort = "uev_irq";
                    break;
                }
                case "comp_pwm_3ch":
                {
                    var cpwm = AddTypedBlock("Complementary PWM 3Ch", 0, 0, p =>
                    {
                        p["pclk_hz"] = spec.PclkHz;
                        p["prescaler"] = spec.Prescaler;
                        p["count_mode"] = spec.CountMode == "up" ? "up" : "up_down";
                        p["top_ticks"] = spec.TopTicks;
                        p["dead_time_ticks"] = spec.DeadTimeTicks;
                        p["rcr"] = spec.Rcr;
                        p["break_enable"] = spec.BreakEnable;
                    });
                    var adc = AddTypedBlock("MCU ADC", 1, 0, p =>
                    {
                        ConfigureAdc(p);
                        p["trigger_mode"] = "ext_trigger";
                    });
                    canvasManager.AddConnection(cpwm, "trgo_adc", adc, "trig_in");
                    result.ConnectionsAdded++;
                    primaryIrqSource = adc;
                    primaryIrqOutPort = "eoc_irq";
                    break;
                }
                default:
                {
                    var tb = AddTypedBlock("MTU TimeBase", 0, 0, ConfigureTimeBase);
                    var cm = AddTypedBlock("MTU CompareMatch", 1, 0, ConfigureCompare);
                    var ic = AddTypedBlock("MTU InputCapture", 1, 1, ConfigureCapture);
                    var adc = AddTypedBlock("MCU ADC", 2, 0, p =>
                    {
                        ConfigureAdc(p);
                        if (string.Equals(spec.AdcTriggerMode, "periodic", StringComparison.Ordinal))
                            p["trigger_mode"] = "ext_trigger";
                    });
                    var st = AddTypedBlock("MCU SysTick", 0, 1, ConfigureSysTick);
                    var ext = AddTypedBlock("MCU ExtIRQ", 2, 1, ConfigureExtIrq);
                    canvasManager.AddConnection(tb, "tcnt", cm, "tcnt");
                    canvasManager.AddConnection(tb, "tcnt", ic, "tcnt");
                    canvasManager.AddConnection(tb, "overflow_irq", ic, "overflow_in");
                    canvasManager.AddConnection(tb, "trgo", adc, "trig_in");
                    result.ConnectionsAdded += 4;
                    if (spec.PreloadEnable)
                    {
                        canvasManager.AddConnection(tb, "uev_irq", cm, "update_in");
                        result.ConnectionsAdded++;
                    }
                    _ = st;
                    _ = ext;
                    primaryIrqSource = cm;
                    primaryIrqOutPort = "match_irq";
                    break;
                }
            }

            if (spec.BindToControllerBox && targetController != null && primaryIrqSource != null)
            {
                string portName = string.IsNullOrWhiteSpace(spec.IrqPortName) ? "irq_mcu" : spec.IrqPortName.Trim();
                if (ValidIdentifierRegex.IsMatch(portName)
                    && !string.IsNullOrWhiteSpace(spec.IrqLayer)
                    && !string.IsNullOrWhiteSpace(spec.IrqEvent))
                {
                    AppendIrqBindingToControllerBox(
                        targetController,
                        portName,
                        spec.IrqLayer.Trim(),
                        spec.IrqEvent.Trim(),
                        string.IsNullOrWhiteSpace(spec.IrqMode) ? "queue" : spec.IrqMode.Trim());
                    canvasManager.AddConnection(primaryIrqSource, primaryIrqOutPort, targetController, portName);
                    result.ConnectionsAdded++;
                    result.BoundControllerIrq = true;
                }
            }

            result.Summary = $"Placed {result.PlacedComponents.Count} block(s), added {result.ConnectionsAdded} connection(s)"
                + (result.BoundControllerIrq ? $", bound IRQ -> {targetController.InstanceName}.{spec.IrqPortName}." : ".");
            return result;
        }

        public static void AppendIrqBindingToControllerBox(
            ComponentControl controller,
            string portName,
            string layer,
            string eventName,
            string mode = "queue")
        {
            if (controller == null) throw new ArgumentNullException(nameof(controller));
            if (string.IsNullOrWhiteSpace(portName)) throw new ArgumentException("portName required", nameof(portName));

            var cur = controller.Descriptor;
            var currentInputs = (cur.InputPorts ?? Array.Empty<string>()).ToList();
            if (!currentInputs.Contains(portName, StringComparer.Ordinal))
            {
                currentInputs.Add(portName);
            }

            var clonedParams = new List<ParameterDescriptor>();
            if (cur.Parameters != null)
            {
                foreach (var p in cur.Parameters)
                {
                    clonedParams.Add(new ParameterDescriptor
                    {
                        Name = p.Name,
                        Type = p.Type,
                        DefaultValue = p.DefaultValue,
                    });
                }
            }
            if (!clonedParams.Any(p => string.Equals(p.Name, "irq_bindings", StringComparison.Ordinal)))
            {
                clonedParams.Add(new ParameterDescriptor
                {
                    Name = "irq_bindings",
                    Type = "string",
                    DefaultValue = "",
                });
            }

            var updated = new ComponentDescriptor
            {
                Name = cur.Name,
                Type = cur.Type,
                Icon = cur.Icon,
                Category = cur.Category,
                Description = cur.Description,
                Version = cur.Version,
                SubsystemDir = cur.SubsystemDir,
                Vendor = cur.Vendor,
                License = cur.License,
                PackageId = cur.PackageId,
                Homepage = cur.Homepage,
                IpMode = cur.IpMode,
                PortMetadataList = cur.PortMetadataList ?? new List<PortMetadata>(),
                Parameters = clonedParams,
                InputPorts = currentInputs.ToArray(),
                OutputPorts = cur.OutputPorts ?? Array.Empty<string>(),
                PhysicsModelPath = cur.PhysicsModelPath,
                FmiType = cur.FmiType,
            };
            controller.ApplyUpdatedDescriptor(updated);

            string existingBindings = controller.Parameters.TryGetValue("irq_bindings", out var raw)
                ? (raw?.ToString() ?? "")
                : "";
            var entries = existingBindings
                .Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0 && !s.StartsWith(portName + "->", StringComparison.Ordinal))
                .ToList();
            entries.Add($"{portName}->{layer}:{eventName}:{mode}");
            controller.Parameters["irq_bindings"] = string.Join(", ", entries);
        }

        // ============================================================
        // Tab 2: Custom Python & AI Fallback helpers
        // ============================================================

        private static List<string> ParsePortList(string csv, IEnumerable<string> fallback)
        {
            var items = (csv ?? "")
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => ValidIdentifierRegex.IsMatch(s))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return items.Count > 0 ? items : fallback.ToList();
        }

        private static List<(string Key, string Type, string RawDefault)> ParseParamSpecs(string text)
        {
            var result = new List<(string, string, string)>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            foreach (var token in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = token.Split(new[] { '=' }, 2);
                var key = parts[0].Trim();
                if (!ValidIdentifierRegex.IsMatch(key)) continue;
                var val = parts.Length > 1 ? parts[1].Trim() : "0.0";
                string ptype = "string";
                if (bool.TryParse(val, out _)) ptype = "bool";
                else if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) ptype = "int";
                else if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) ptype = "double";
                result.Add((key, ptype, val));
            }
            return result;
        }

        public static string BuildCustomPythonCode(
            string className,
            int templateIdx,
            IEnumerable<string> inputs,
            IEnumerable<string> outputs,
            IEnumerable<(string Key, string Type, string RawDefault)> paramSpecs)
        {
            var inList = inputs.ToList();
            var outList = outputs.ToList();
            var pList = paramSpecs.ToList();

            var sb = new StringBuilder();
            sb.AppendLine($"\"\"\"Custom MCU / Interrupt helper component: {className}.\"\"\"");
            sb.AppendLine("from __future__ import annotations");
            sb.AppendLine();
            sb.AppendLine("from typing import Any");
            sb.AppendLine("from python_runtime.component_base import Component");
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine($"class {className}(Component):");
            sb.AppendLine($"    def __init__(self, comp_id: str, comp_type: str = \"Subsystem\") -> None:");
            sb.AppendLine("        super().__init__(comp_id, comp_type)");
            sb.AppendLine("        self.parameters = {");
            foreach (var (key, ptype, raw) in pList)
            {
                string pyVal = (ptype == "bool")
                    ? (raw.Equals("true", StringComparison.OrdinalIgnoreCase) ? "True" : "False")
                    : (ptype == "int" || ptype == "double") ? raw : $"\"{raw}\"";
                sb.AppendLine($"            \"{key}\": {pyVal},");
            }
            sb.AppendLine("        }");
            sb.AppendLine("        self.inputs = {");
            foreach (var inp in inList)
                sb.AppendLine($"            \"{inp}\": 0.0,");
            sb.AppendLine("        }");
            sb.AppendLine("        self.outputs = {");
            foreach (var outp in outList)
                sb.AppendLine($"            \"{outp}\": 0.0,");
            sb.AppendLine("        }");
            sb.AppendLine("        self._tick_pos = 0.0");
            sb.AppendLine("        self._prev_pin = 0.0");
            sb.AppendLine("        self._last_irq_t = -1.0");
            sb.AppendLine();
            sb.AppendLine("    def update(self, t: float, dt: float, sim_data: Any) -> None:");
            if (inList.Contains("reset"))
            {
                sb.AppendLine("        if float(self.inputs.get(\"reset\", 0.0)) >= 0.5:");
                sb.AppendLine("            self._tick_pos = 0.0");
                foreach (var outp in outList)
                    sb.AppendLine($"            self.outputs[\"{outp}\"] = 0.0");
                sb.AppendLine("            return");
            }
            if (inList.Contains("enable"))
            {
                sb.AppendLine("        if float(self.inputs.get(\"enable\", 1.0)) < 0.5:");
                sb.AppendLine("            return");
            }

            if (templateIdx == 1)
            {
                sb.AppendLine("        # Complementary dead-time PWM template");
                sb.AppendLine("        top = max(1.0, float(self.parameters.get(\"top_ticks\", 1000)))");
                sb.AppendLine("        tgr = max(0.0, min(top, float(self.parameters.get(\"tgr_ticks\", 500))))");
                sb.AppendLine("        self._tick_pos = (self._tick_pos + dt * 937500.0) % top");
                string outPrimary = outList.FirstOrDefault() ?? "pwm_out";
                sb.AppendLine($"        self.outputs[\"{outPrimary}\"] = 1 if self._tick_pos < tgr else 0");
            }
            else if (templateIdx == 2)
            {
                sb.AppendLine("        # Fixed-period ADC sampling & moving-average IRQ template");
                sb.AppendLine("        period_s = max(1e-5, float(self.parameters.get(\"sample_period_ms\", 1.0)) / 1000.0)");
                string inPin = inList.FirstOrDefault() ?? "vin";
                string outVal = outList.FirstOrDefault() ?? "adc_avg";
                string irqOut = outList.FirstOrDefault(o => o.Contains("irq")) ?? (outList.Count > 1 ? outList[1] : outVal);
                sb.AppendLine($"        self.outputs[\"{irqOut}\"] = 0");
                sb.AppendLine("        if t - self._last_irq_t >= period_s - 1e-12:");
                sb.AppendLine("            self._last_irq_t = t");
                sb.AppendLine($"            val = float(self.inputs.get(\"{inPin}\", 0.0))");
                sb.AppendLine($"            self.outputs[\"{outVal}\"] = 0.25 * val + 0.75 * float(self.outputs.get(\"{outVal}\", 0.0))");
                sb.AppendLine($"            self.outputs[\"{irqOut}\"] = 1");
            }
            else if (templateIdx == 3)
            {
                sb.AppendLine("        # Minimal custom MCU/ISR helper — edit directly or via AI Prompt Assistant");
                string outPrimary = outList.FirstOrDefault() ?? "out";
                sb.AppendLine($"        self.outputs[\"{outPrimary}\"] = self.outputs.get(\"{outPrimary}\", 0.0)");
            }
            else
            {
                sb.AppendLine("        # Custom MTU Compare / Input-Capture + ISR Edge template");
                sb.AppendLine("        top = max(1.0, float(self.parameters.get(\"top_ticks\", 1000)))");
                sb.AppendLine("        tgr = max(0.0, min(top, float(self.parameters.get(\"tgr_ticks\", 500))))");
                sb.AppendLine("        thr = float(self.parameters.get(\"threshold\", 0.5))");
                sb.AppendLine("        prev_pos = self._tick_pos");
                sb.AppendLine("        self._tick_pos = (self._tick_pos + dt * 937500.0) % top");
                string outPrimary = outList.FirstOrDefault() ?? "pwm_out";
                sb.AppendLine($"        self.outputs[\"{outPrimary}\"] = 1 if self._tick_pos < tgr else 0");
                string irqOut = outList.FirstOrDefault(o => o.Contains("irq"));
                if (!string.IsNullOrEmpty(irqOut))
                {
                    sb.AppendLine($"        pin_now = float(self.inputs.get(\"{(inList.Contains("pin_in") ? "pin_in" : inList[0])}\", 0.0))");
                    sb.AppendLine("        rising = self._prev_pin < thr <= pin_now");
                    sb.AppendLine("        self._prev_pin = pin_now");
                    sb.AppendLine($"        self.outputs[\"{irqOut}\"] = 1 if (rising or (self._tick_pos < prev_pos)) else 0");
                }
            }
            return sb.ToString();
        }

        public static string ScaffoldCustomMcuSubsystem(
            string projectDir,
            string rawClassName,
            int templateIdx,
            string inputsCsv,
            string outputsCsv,
            string paramsCsv)
        {
            if (string.IsNullOrWhiteSpace(projectDir)) throw new ArgumentException("projectDir required", nameof(projectDir));
            string className = string.IsNullOrWhiteSpace(rawClassName) ? "CustomMtuIrqBlock" : rawClassName.Trim();
            if (!ValidIdentifierRegex.IsMatch(className))
                throw new ArgumentException($"Invalid Python class name '{className}'. Use letters, digits, and '_' only.");

            var inputs = ParsePortList(inputsCsv, new[] { "vin", "enable" });
            var outputs = ParsePortList(outputsCsv, new[] { "out", "irq_pulse" });
            var pSpecs = ParseParamSpecs(paramsCsv);

            string pyCode = BuildCustomPythonCode(className, templateIdx, inputs, outputs, pSpecs);
            string subDir = Path.Combine(projectDir, "user_components", className);
            Directory.CreateDirectory(subDir);

            string pyPath = Path.Combine(subDir, "subsystem.py");
            File.WriteAllText(pyPath, pyCode, new UTF8Encoding(false));

            var yaml = new StringBuilder();
            yaml.AppendLine($"name: {className}");
            yaml.AppendLine("version: 1.0.0");
            yaml.AppendLine("description: \"Custom MCU / Interrupt Python helper block\"");
            if (pSpecs.Count > 0)
            {
                yaml.AppendLine("parameters:");
                foreach (var (key, ptype, raw) in pSpecs)
                {
                    yaml.AppendLine($"  {key}:");
                    yaml.AppendLine($"    type: {ptype}");
                    yaml.AppendLine($"    default: {raw}");
                }
            }
            File.WriteAllText(Path.Combine(subDir, "subsystem.yaml"), yaml.ToString(), new UTF8Encoding(false));
            return pyPath;
        }

        private void UpdatePythonPreview()
        {
            string cls = string.IsNullOrWhiteSpace(_txtCustomName.Text) ? "CustomArmTimIrqBlock" : _txtCustomName.Text.Trim();
            if (!ValidIdentifierRegex.IsMatch(cls)) cls = "CustomArmTimIrqBlock";
            var inputs = ParsePortList(_txtCustomInputs.Text, new[] { "vin", "enable" });
            var outputs = ParsePortList(_txtCustomOutputs.Text, new[] { "out", "irq_pulse" });
            var pSpecs = ParseParamSpecs(_txtCustomParams.Text);
            _txtPythonPreview.Text = BuildCustomPythonCode(cls, _cmbCustomTemplate.SelectedIndex, inputs, outputs, pSpecs);
        }

        private string EnsureScaffolded(out string className)
        {
            string nameCopy = (_txtCustomName.Text ?? "").Trim();
            className = nameCopy;
            if (!ValidIdentifierRegex.IsMatch(nameCopy))
                throw new ArgumentException("Invalid component class name. Use ASCII letters, digits, and '_' only.");

            string pyPath = ScaffoldCustomMcuSubsystem(
                _projectDir,
                nameCopy,
                _cmbCustomTemplate.SelectedIndex,
                _txtCustomInputs.Text,
                _txtCustomOutputs.Text,
                _txtCustomParams.Text);

            LastScaffoldedPyPath = pyPath;
            _onSubsystemCreated?.Invoke(nameCopy);

            if (_chkPlaceScaffolded.Checked && _canvasManager != null)
            {
                var descs = SubsystemComponentScanner.LoadAllSubsystemDescriptors(_projectDir, AppSettings.SharedSubsystemsRoot);
                var createdDesc = descs.FirstOrDefault(d => string.Equals(d.Name, nameCopy, StringComparison.Ordinal));
                if (createdDesc != null)
                {
                    var existing = _canvasManager.GetAllComponents();
                    int y = existing.Count == 0 ? 80 : existing.Max(c => c.Bottom) + 60;
                    _canvasManager.AddComponent(createdDesc, new Point(80, y));
                }
            }

            _lblStatus.Text = $"Scaffolded custom MCU block '{nameCopy}' -> {pyPath}";
            return pyPath;
        }

        private void OnScaffoldClicked()
        {
            try
            {
                string pyPath = EnsureScaffolded(out string cls);
                MessageBox.Show(this, $"Created custom MCU component '{cls}':\n{pyPath}", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnOpenPythonEditorClicked()
        {
            try
            {
                string pyPath = EnsureScaffolded(out string cls);
                using var editor = new PythonEditorForm(pyPath, enableRunButtons: false);
                editor.ComponentType = "Subsystem";
                editor.ProjectDir = _projectDir;
                editor.ShowDialog(this);
                _onSubsystemCreated?.Invoke(cls);
                if (File.Exists(pyPath))
                    _txtPythonPreview.Text = File.ReadAllText(pyPath);
                _lblStatus.Text = $"Edited '{cls}' in PythonEditorForm.";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnOpenAiPromptClicked()
        {
            try
            {
                string pyPath = EnsureScaffolded(out string cls);
                var profile = GetSelectedVendorProfile();
                string vendorCtx = profile != null
                    ? $" Target MCU: {profile.DisplayName} ({profile.Vendor}, HAL: {profile.HalHint})."
                    : "";
                string defaultGoal =
                    $"Implement custom MCU/interrupt component '{cls}' (inputs: {_txtCustomInputs.Text}; outputs: {_txtCustomOutputs.Text}; params: {_txtCustomParams.Text}).{vendorCtx} Keep Component contract update(self, t, dt, sim_data).";

                using var aiDlg = new AiPromptAssistantForm(
                    () => File.Exists(pyPath) ? File.ReadAllText(pyPath) : _txtPythonPreview.Text,
                    () => 1,
                    pyPath,
                    5.0,
                    "",
                    "",
                    "",
                    initialMode: "mcu_interrupt",
                    initialGoal: defaultGoal);

                aiDlg.ApplyCodeRequested += (code, replaceAll) =>
                {
                    if (string.IsNullOrEmpty(code)) return;
                    string nextCode = replaceAll
                        ? code
                        : File.ReadAllText(pyPath) + Environment.NewLine + code + Environment.NewLine;
                    File.WriteAllText(pyPath, nextCode, new UTF8Encoding(false));
                    _txtPythonPreview.Text = nextCode;
                    _onSubsystemCreated?.Invoke(cls);
                    _lblStatus.Text = $"Applied AI code to custom MCU block '{cls}'.";
                };
                aiDlg.ShowDialog(this);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static double ParseDouble(string s, double fallback)
        {
            return double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        }
    }
}
