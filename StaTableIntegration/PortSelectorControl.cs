using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    /// <summary>
    /// ControllerBox の Data Input / IRQ Input / Output ポートを横 3 列で選択する UserControl。
    /// SPEC: docs/SPEC_PORT_SELECTION.md & docs/SPEC_MCU_SUBSYSTEM_WIZARD_AND_IRQ_WIRING.ja.md
    /// </summary>
    public class PortSelectorControl : UserControl
    {
        private TextBox _txtSearch;
        private CheckBox _chkSelectedOnly;
        private CheckedListBox _lstInputs;
        private CheckedListBox _lstIrqInputs;
        private CheckedListBox _lstOutputs;
        private Label _lblInputsHeader;
        private Label _lblIrqHeader;
        private Label _lblOutputsHeader;

        private List<string> _dataCandidates = new List<string>();
        private List<string> _irqCandidates = new List<string>();
        private readonly HashSet<string> _checkedInputs = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _checkedIrqInputs = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _checkedOutputs = new HashSet<string>(StringComparer.Ordinal);
        private bool _rebuilding;

        public event EventHandler SelectionChanged;

        public PortSelectorControl()
        {
            InitializeLayout();
        }

        private void InitializeLayout()
        {
            SuspendLayout();

            // Top search & filter bar
            var filterBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                Padding = new Padding(8, 6, 8, 4),
                BackColor = Color.FromArgb(242, 246, 252),
            };
            _chkSelectedOnly = new CheckBox
            {
                Name = "chkPortSelectedOnly",
                Text = "Selected only",
                AutoSize = true,
                Dock = DockStyle.Right,
                Padding = new Padding(10, 3, 0, 0),
            };
            _chkSelectedOnly.CheckedChanged += (_, __) => RebuildLists();

            _txtSearch = new TextBox
            {
                Name = "txtPortSearch",
                PlaceholderText = "Filter ports (e.g. heater, ADC, DOOR)...",
                Dock = DockStyle.Fill,
            };
            _txtSearch.TextChanged += (_, __) => RebuildLists();

            filterBar.Controls.Add(_txtSearch);
            filterBar.Controls.Add(_chkSelectedOnly);

            // 3-column layout: Data Inputs | IRQ Inputs | Outputs
            var columns = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                Padding = new Padding(6, 4, 6, 4),
            };
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34F));
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32F));
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34F));
            columns.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            // Col 0: Data Inputs
            var pnlIn = BuildColumnPanel(
                "Data Inputs",
                "lstDataInputs",
                includeAuto: true,
                onAuto: () => ApplyAutoSuggestToInputs(),
                onAll: () => SetCategoryChecked(_dataCandidates, _checkedInputs, true),
                onNone: () => SetCategoryChecked(_dataCandidates, _checkedInputs, false),
                out _lblInputsHeader,
                out _lstInputs);
            _lstInputs.ItemCheck += (_, e) => OnListItemCheck(_lstInputs, _checkedInputs, e);

            // Col 1: IRQ Inputs (irq_*)
            var pnlIrq = BuildColumnPanel(
                "IRQ Inputs (ISR)",
                "lstIrqInputs",
                includeAuto: false,
                onAuto: null,
                onAll: () => SetCategoryChecked(_irqCandidates, _checkedIrqInputs, true),
                onNone: () => SetCategoryChecked(_irqCandidates, _checkedIrqInputs, false),
                out _lblIrqHeader,
                out _lstIrqInputs);
            _lblIrqHeader.ForeColor = Color.FromArgb(165, 55, 15);
            _lstIrqInputs.ItemCheck += (_, e) => OnListItemCheck(_lstIrqInputs, _checkedIrqInputs, e);

            // Col 2: Outputs
            var pnlOut = BuildColumnPanel(
                "Outputs",
                "lstOutputs",
                includeAuto: true,
                onAuto: () => ApplyAutoSuggestToOutputs(),
                onAll: () => SetCategoryChecked(_dataCandidates, _checkedOutputs, true),
                onNone: () => SetCategoryChecked(_dataCandidates, _checkedOutputs, false),
                out _lblOutputsHeader,
                out _lstOutputs);
            _lstOutputs.ItemCheck += (_, e) => OnListItemCheck(_lstOutputs, _checkedOutputs, e);

            columns.Controls.Add(pnlIn, 0, 0);
            columns.Controls.Add(pnlIrq, 1, 0);
            columns.Controls.Add(pnlOut, 2, 0);

            Controls.Add(columns);
            Controls.Add(filterBar);

            ResumeLayout(false);
        }

        private Panel BuildColumnPanel(
            string title,
            string listName,
            bool includeAuto,
            Action onAuto,
            Action onAll,
            Action onNone,
            out Label headerLabel,
            out CheckedListBox listBox)
        {
            var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4, 2, 4, 2) };

            var btnRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 30,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(0, 2, 0, 2),
            };
            if (includeAuto && onAuto != null)
            {
                var btnAuto = new Button { Text = "Auto", AutoSize = true, Margin = new Padding(0, 0, 4, 0) };
                btnAuto.Click += (_, __) => onAuto();
                btnRow.Controls.Add(btnAuto);
            }
            var btnAll = new Button { Text = "All", AutoSize = true, Margin = new Padding(0, 0, 4, 0) };
            btnAll.Click += (_, __) => onAll();
            var btnNone = new Button { Text = "None", AutoSize = true, Margin = new Padding(0, 0, 0, 0) };
            btnNone.Click += (_, __) => onNone();
            btnRow.Controls.Add(btnAll);
            btnRow.Controls.Add(btnNone);

            headerLabel = new Label
            {
                Dock = DockStyle.Top,
                Height = 22,
                Text = title,
                Font = new Font(Font, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
            };

            listBox = new CheckedListBox
            {
                Name = listName,
                Dock = DockStyle.Fill,
                CheckOnClick = true,
                IntegralHeight = false,
                SelectionMode = SelectionMode.One,
            };

            panel.Controls.Add(listBox);
            panel.Controls.Add(btnRow);
            panel.Controls.Add(headerLabel);
            return panel;
        }

        private void OnListItemCheck(CheckedListBox list, HashSet<string> targetSet, ItemCheckEventArgs e)
        {
            if (_rebuilding) return;
            var name = list.Items[e.Index] as string;
            if (string.IsNullOrEmpty(name)) return;
            if (e.NewValue == CheckState.Checked)
                targetSet.Add(name);
            else
                targetSet.Remove(name);

            UpdateHeaderCounts();
            if (IsHandleCreated)
                BeginInvoke((Action)(() => RaiseSelectionChanged()));
            else
                RaiseSelectionChanged();
        }

        // -----------------------------------------------------------------
        // Public API
        // -----------------------------------------------------------------

        /// <summary>globals 抽出結果を候補として渡す。</summary>
        public void SetCandidates(IEnumerable<string> allGlobals)
        {
            var unique = (allGlobals ?? Enumerable.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _dataCandidates = unique.Where(s => !IsIrqInputOnlyPort(s)).ToList();
            _irqCandidates = unique.Where(IsIrqInputOnlyPort).ToList();

            _checkedInputs.Clear();
            _checkedIrqInputs.Clear();
            _checkedOutputs.Clear();

            ApplyAutoSuggestToInputs();
            ApplyAutoSuggestToOutputs();
            RebuildLists();
        }

        /// <summary>既存選択を復元 (ControllerBox 編集時)。</summary>
        public void SetSelection(IEnumerable<string> selectedInputs, IEnumerable<string> selectedOutputs)
        {
            var inSet = new HashSet<string>(selectedInputs ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var outSet = new HashSet<string>(selectedOutputs ?? Enumerable.Empty<string>(), StringComparer.Ordinal);

            _checkedInputs.Clear();
            foreach (var s in _dataCandidates)
                if (inSet.Contains(s)) _checkedInputs.Add(s);

            _checkedIrqInputs.Clear();
            foreach (var s in _irqCandidates)
                if (inSet.Contains(s)) _checkedIrqInputs.Add(s);

            _checkedOutputs.Clear();
            foreach (var s in _dataCandidates)
                if (outSet.Contains(s)) _checkedOutputs.Add(s);

            RebuildLists();
            RaiseSelectionChanged();
        }

        public IReadOnlyList<string> GetSelectedInputs()
        {
            var result = new List<string>();
            foreach (var s in _dataCandidates)
                if (_checkedInputs.Contains(s)) result.Add(s);
            foreach (var s in _irqCandidates)
                if (_checkedIrqInputs.Contains(s)) result.Add(s);
            return result;
        }

        public IReadOnlyList<string> GetSelectedOutputs()
        {
            var result = new List<string>();
            foreach (var s in _dataCandidates)
                if (_checkedOutputs.Contains(s)) result.Add(s);
            return result;
        }

        // -----------------------------------------------------------------
        // Internal helpers
        // -----------------------------------------------------------------

        private void RebuildLists()
        {
            _rebuilding = true;
            try
            {
                string query = (_txtSearch?.Text ?? "").Trim();
                bool selectedOnly = _chkSelectedOnly != null && _chkSelectedOnly.Checked;

                PopulateList(_lstInputs, _dataCandidates, _checkedInputs, query, selectedOnly);
                PopulateList(_lstIrqInputs, _irqCandidates, _checkedIrqInputs, query, selectedOnly);
                PopulateList(_lstOutputs, _dataCandidates, _checkedOutputs, query, selectedOnly);
                UpdateHeaderCounts();
            }
            finally
            {
                _rebuilding = false;
            }
        }

        private static void PopulateList(
            CheckedListBox list,
            List<string> candidates,
            HashSet<string> checkedSet,
            string query,
            bool selectedOnly)
        {
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var name in candidates)
            {
                bool isChecked = checkedSet.Contains(name);
                if (selectedOnly && !isChecked) continue;
                if (!string.IsNullOrEmpty(query) &&
                    name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                list.Items.Add(name, isChecked);
            }
            list.EndUpdate();
        }

        private void UpdateHeaderCounts()
        {
            if (_lblInputsHeader != null)
                _lblInputsHeader.Text = $"Data Inputs ({_checkedInputs.Count}/{_dataCandidates.Count})";
            if (_lblIrqHeader != null)
                _lblIrqHeader.Text = $"IRQ Inputs ({_checkedIrqInputs.Count}/{_irqCandidates.Count})";
            if (_lblOutputsHeader != null)
                _lblOutputsHeader.Text = $"Outputs ({_checkedOutputs.Count}/{_dataCandidates.Count})";
        }

        private void ApplyAutoSuggestToInputs()
        {
            _checkedInputs.Clear();
            foreach (var name in _dataCandidates)
                if (SuggestAsInput(name)) _checkedInputs.Add(name);
            RebuildLists();
            RaiseSelectionChanged();
        }

        private void ApplyAutoSuggestToOutputs()
        {
            _checkedOutputs.Clear();
            foreach (var name in _dataCandidates)
                if (SuggestAsOutput(name)) _checkedOutputs.Add(name);
            RebuildLists();
            RaiseSelectionChanged();
        }

        private void SetCategoryChecked(List<string> candidates, HashSet<string> targetSet, bool @checked)
        {
            targetSet.Clear();
            if (@checked)
            {
                foreach (var name in candidates)
                    targetSet.Add(name);
            }
            RebuildLists();
            RaiseSelectionChanged();
        }

        private void RaiseSelectionChanged()
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        internal static bool IsIrqInputOnlyPort(string name)
        {
            return !string.IsNullOrEmpty(name) &&
                   name.StartsWith("irq_", StringComparison.OrdinalIgnoreCase);
        }

        // -----------------------------------------------------------------
        // ヒューリスティック (SPEC §4)
        // -----------------------------------------------------------------

        /// <summary>除外パターン: g_system_tick, *_count, seq_*, stage_*, rx_buf</summary>
        internal static bool IsExcluded(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            if (name == "g_system_tick") return true;
            if (name == "rx_buf") return true;
            if (name.EndsWith("_count", StringComparison.Ordinal)) return true;
            if (name.StartsWith("seq_", StringComparison.Ordinal)) return true;
            if (name.StartsWith("stage_", StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>Input ヒューリスティック。</summary>
        internal static bool SuggestAsInput(string name)
        {
            if (IsExcluded(name)) return false;
            if (name.StartsWith("thermistor_", StringComparison.Ordinal)) return true;
            if (name.EndsWith("_sensor", StringComparison.Ordinal)) return true;
            if (name.Contains("_current_") ||
                name.EndsWith("_current", StringComparison.Ordinal)) return true;
            if (name.StartsWith("door_", StringComparison.Ordinal)) return true;
            if (name.EndsWith("_command", StringComparison.Ordinal)) return true;
            if (name.EndsWith("_setpoint", StringComparison.Ordinal)) return true;
            if (name.Contains("_target_")) return true;
            return false;
        }

        /// <summary>Output ヒューリスティック。</summary>
        internal static bool SuggestAsOutput(string name)
        {
            if (IsExcluded(name)) return false;
            if (name.EndsWith("_duty", StringComparison.Ordinal)) return true;
            if (name.EndsWith("_on", StringComparison.Ordinal)) return true;
            if (name.EndsWith("_off", StringComparison.Ordinal)) return true;
            if (name.EndsWith("_power", StringComparison.Ordinal)) return true;
            if (name == "error_code") return true;
            if (name.EndsWith("_fault", StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
