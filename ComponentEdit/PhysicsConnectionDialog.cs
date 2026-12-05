using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using PowerSimBuilder.Physics;

namespace PowerSimBuilder.ComponentEdit
{
    /// <summary>
    /// Dialog for configuring FMU-to-component port mappings before insertion.
    /// Shows FMU inputs/outputs with dropdowns for component port selection.
    /// Auto-suggests connections based on name similarity.
    /// </summary>
    public class PhysicsConnectionDialog : Form
    {
        public PhysicsPortMapping ResultMapping { get; private set; }

        private readonly List<string> _fmuInputs;
        private readonly List<string> _fmuOutputs;
        private readonly List<string> _componentInputs;
        private readonly List<string> _componentOutputs;
        private readonly List<ComboBox> _inputCombos = new();
        private readonly List<ComboBox> _outputCombos = new();
        // Phase 1c-2b fix: Panels wrapping the ComboBoxes so BackColor is visible
        // (native DropDownList ComboBox ignores BackColor).
        private readonly List<Panel> _inputComboPanels = new();
        private readonly List<Panel> _outputComboPanels = new();
        private readonly List<string> _busVariables = new();
        // Phase 1c-2b: interactive left ListView + right ListBox
        private ListView _componentPortsView;
        private ListBox _busVarsView;

        // Phase 1c-3: Connection Detail pane
        private Label _detailLabel;
        private RadioButton _detailRbNone;
        private RadioButton _detailRbPort;
        private RadioButton _detailRbBus;
        private ComboBox _detailPortCombo;
        private ComboBox _detailBusCombo;
        private Button _detailApply;
        private (bool isInput, int index) _detailTarget = (true, -1);

        private const string NONE_LABEL = "(none)";
        private const string NEW_BUS_LABEL = "+ New bus var...";

        // -------- Phase 1c-1: typed ComboBox items --------
        private abstract class ComboItem
        {
            public abstract string Display { get; }
            public override string ToString() => Display;
        }
        private sealed class NoneItem : ComboItem
        {
            public static readonly NoneItem Instance = new NoneItem();
            public override string Display => NONE_LABEL;
        }
        private sealed class PortItem : ComboItem
        {
            public string Port { get; }
            public PortItem(string port) { Port = port; }
            public override string Display => Port;
        }
        private sealed class BusItem : ComboItem
        {
            public string Variable { get; }
            public BusItem(string variable) { Variable = variable; }
            public override string Display => "\u26a1 " + Variable; // ⚡
        }
        private sealed class NewBusItem : ComboItem
        {
            public static readonly NewBusItem Instance = new NewBusItem();
            public override string Display => NEW_BUS_LABEL;
        }

        /// <summary>
        /// Phase 1c-2b fix: strongly-typed tag (avoids ValueTuple pattern-match issues).
        /// </summary>
        private sealed class PortTag
        {
            public string Kind { get; }
            public string Name { get; }
            public PortTag(string kind, string name) { Kind = kind; Name = name; }
        }

        public PhysicsConnectionDialog(
            string modelName,
            List<string> fmuInputs,
            List<string> fmuOutputs,
            List<string> componentInputs,
            List<string> componentOutputs,
            PhysicsPortMapping currentMapping)
        {
            _fmuInputs = fmuInputs ?? new List<string>();
            _fmuOutputs = fmuOutputs ?? new List<string>();
            _componentInputs = componentInputs ?? new List<string>();
            _componentOutputs = componentOutputs ?? new List<string>();
            ResultMapping = currentMapping ?? PhysicsPortMapping.Identity;

            // Phase 1c-1: seed bus variable list from current mapping
            foreach (var v in ResultMapping.AllBusVariables)
                if (!_busVariables.Contains(v)) _busVariables.Add(v);

            Text = "Connect Physics: " + modelName;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            Width = 900;
            FormBorderStyle = FormBorderStyle.FixedDialog;

            // Calculate the required content height, but keep the dialog
            // within the available screen working area.
            var contentHeight = 20;
            if (_fmuInputs.Count > 0)
                contentHeight += 25 + _fmuInputs.Count * 35 + 5;
            if (_fmuOutputs.Count > 0)
                contentHeight += 25 + _fmuOutputs.Count * 35 + 5;

            var workingAreaHeight =
                Screen.PrimaryScreen?.WorkingArea.Height ?? 768;
            var maxHeight = Math.Max(240, workingAreaHeight - 80);

            // Phase 1c-2a: 3-pane layout needs at least 500px
            // (footer 48 + detail 130 + middle ~322)
            Height = Math.Min(
                Math.Max(500, contentHeight + 105),
                maxHeight);

            BuildUI();
            LoadCurrentMapping();
        }

                private void BuildUI()
        {
            // Phase 1c-2a: 3-column TableLayoutPanel + bottom detail + footer
            var mainLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 2,
                Padding = new Padding(8),
            };
            mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26f));
            mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48f));
            mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26f));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 130f));
            Controls.Add(mainLayout);

            // ---- Left: Component Ports ----
            var leftPane = new GroupBox
            {
                Text = "Component Ports",
                Dock = DockStyle.Fill,
            };
            // Phase 1c-2b: ListView with 3 groups (Inputs / Outputs / Bus Vars)
            _componentPortsView = BuildComponentPortsView();
            leftPane.Controls.Add(_componentPortsView);
            mainLayout.Controls.Add(leftPane, 0, 0);

            // ---- Middle: FMU Connections (existing ComboBoxes) ----
            var middlePane = new GroupBox
            {
                Text = "FMU Connections",
                Dock = DockStyle.Fill,
            };
            var scrollPanel = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
            };
            middlePane.Controls.Add(scrollPanel);

            var y = 5;

            if (_fmuInputs.Count > 0)
            {
                var lblSection = new Label
                {
                    Text = "FMU Inputs:",
                    Location = new Point(10, y),
                    AutoSize = true,
                    Font = new Font(Font, FontStyle.Bold),
                };
                scrollPanel.Controls.Add(lblSection);
                y += 25;

                foreach (var fmuPort in _fmuInputs)
                {
                    var lbl = new Label
                    {
                        Text = fmuPort + ":",
                        Location = new Point(20, y + 3),
                        AutoSize = true,
                    };
                    scrollPanel.Controls.Add(lbl);

                    var combo = new ComboBox
                    {
                        Location = new Point(2, 2),
                        Width = 196,
                        DropDownStyle = ComboBoxStyle.DropDownList,
                        FlatStyle = FlatStyle.Flat,
                        // Phase 1c-2b fix: OwnerDraw so BackColor is honored
                        DrawMode = DrawMode.OwnerDrawFixed,
                        ItemHeight = 20,
                    };
                    AttachOwnerDrawHandler(combo);
                    PopulateComboItems(combo, _componentInputs);
                    combo.SelectedIndexChanged += (s, e) =>
                        HandleNewBusSelection(combo);

                    var comboPanel = new Panel
                    {
                        Location = new Point(150, y),
                        Size = new Size(204, 28),
                        BackColor = SystemColors.Window,
                        BorderStyle = BorderStyle.FixedSingle,
                    };
                    comboPanel.Controls.Add(combo);
                    scrollPanel.Controls.Add(comboPanel);
                    int inputIdx = _inputCombos.Count;
                    combo.Enter += (s, e) => ShowInDetail(true, inputIdx);
                    combo.DropDown += (s, e) => ShowInDetail(true, inputIdx);
                    _inputCombos.Add(combo);
                    _inputComboPanels.Add(comboPanel);

                    y += 35;
                }
                y += 5;
            }
            else
            {
                var lblNone = new Label
                {
                    Text = "FMU Inputs: (none)",
                    Location = new Point(10, y),
                    AutoSize = true,
                    ForeColor = SystemColors.GrayText,
                };
                scrollPanel.Controls.Add(lblNone);
                y += 30;
            }

            if (_fmuOutputs.Count > 0)
            {
                var lblSection = new Label
                {
                    Text = "FMU Outputs:",
                    Location = new Point(10, y),
                    AutoSize = true,
                    Font = new Font(Font, FontStyle.Bold),
                };
                scrollPanel.Controls.Add(lblSection);
                y += 25;

                foreach (var fmuPort in _fmuOutputs)
                {
                    var lbl = new Label
                    {
                        Text = fmuPort + ":",
                        Location = new Point(20, y + 3),
                        AutoSize = true,
                    };
                    scrollPanel.Controls.Add(lbl);

                    var combo = new ComboBox
                    {
                        Location = new Point(2, 2),
                        Width = 196,
                        DropDownStyle = ComboBoxStyle.DropDownList,
                        FlatStyle = FlatStyle.Flat,
                        DrawMode = DrawMode.OwnerDrawFixed,
                        ItemHeight = 20,
                    };
                    AttachOwnerDrawHandler(combo);
                    PopulateComboItems(combo, _componentOutputs);
                    combo.SelectedIndexChanged += (s, e) =>
                        HandleNewBusSelection(combo);

                    var comboPanel = new Panel
                    {
                        Location = new Point(150, y),
                        Size = new Size(204, 28),
                        BackColor = SystemColors.Window,
                        BorderStyle = BorderStyle.FixedSingle,
                    };
                    comboPanel.Controls.Add(combo);
                    scrollPanel.Controls.Add(comboPanel);
                    int outputIdx = _outputCombos.Count;
                    combo.Enter += (s, e) => ShowInDetail(false, outputIdx);
                    combo.DropDown += (s, e) => ShowInDetail(false, outputIdx);
                    _outputCombos.Add(combo);
                    _outputComboPanels.Add(comboPanel);

                    y += 35;
                }
                y += 5;
            }
            else
            {
                var lblNone = new Label
                {
                    Text = "FMU Outputs: (none)",
                    Location = new Point(10, y),
                    AutoSize = true,
                    ForeColor = SystemColors.GrayText,
                };
                scrollPanel.Controls.Add(lblNone);
                y += 30;
            }

            mainLayout.Controls.Add(middlePane, 1, 0);

            // ---- Right: Bus Vars (placeholder for chips; 1c-2c will upgrade) ----
            var rightPane = new GroupBox
            {
                Text = "Bus Vars",
                Dock = DockStyle.Fill,
            };
            _busVarsView = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false,
            };
            RefreshBusVarsView();
            rightPane.Controls.Add(_busVarsView);
            mainLayout.Controls.Add(rightPane, 2, 0);

            // ---- Bottom: Connection Detail (Phase 1c-3) ----
            var detailPane = new GroupBox
            {
                Text = "Connection Detail",
                Dock = DockStyle.Fill,
            };
            _detailLabel = new Label
            {
                Text = "Focus an FMU ComboBox above to configure it here.",
                Location = new Point(10, 20),
                AutoSize = true,
                Font = new Font(Font, FontStyle.Bold),
                ForeColor = SystemColors.GrayText,
            };
            detailPane.Controls.Add(_detailLabel);

            _detailRbNone = new RadioButton
            {
                Text = "(none)",
                Location = new Point(10, 44),
                AutoSize = true,
                Checked = true,
                Enabled = false,
            };
            _detailRbPort = new RadioButton
            {
                Text = "Port:",
                Location = new Point(80, 44),
                AutoSize = true,
                Enabled = false,
            };
            _detailRbBus = new RadioButton
            {
                Text = "Bus:",
                Location = new Point(350, 44),
                AutoSize = true,
                Enabled = false,
            };
            detailPane.Controls.AddRange(new Control[] {
                _detailRbNone, _detailRbPort, _detailRbBus });

            _detailPortCombo = new ComboBox
            {
                Location = new Point(130, 42),
                Width = 210,
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 18,
                Enabled = false,
            };
            AttachOwnerDrawHandler(_detailPortCombo);
            detailPane.Controls.Add(_detailPortCombo);

            _detailBusCombo = new ComboBox
            {
                Location = new Point(395, 42),
                Width = 210,
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 18,
                Enabled = false,
            };
            AttachOwnerDrawHandler(_detailBusCombo);
            detailPane.Controls.Add(_detailBusCombo);

            _detailApply = new Button
            {
                Text = "Apply",
                Location = new Point(620, 40),
                Width = 100,
                Height = 26,
                Enabled = false,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };
            _detailApply.Click += (s, e) => ApplyDetail();
            detailPane.Controls.Add(_detailApply);

            // Enable/disable dropdowns based on radio
            _detailRbPort.CheckedChanged += (s, e) =>
            {
                if (_detailRbPort.Checked)
                {
                    _detailPortCombo.Enabled = true;
                    _detailBusCombo.Enabled = false;
                }
            };
            _detailRbBus.CheckedChanged += (s, e) =>
            {
                if (_detailRbBus.Checked)
                {
                    _detailBusCombo.Enabled = true;
                    _detailPortCombo.Enabled = false;
                    // Phase 1c-3 fix: repopulate from current _busVariables
                    // (ShowInDetail may have populated before buses were added)
                    if (_detailBusCombo.Items.Count - 1 != _busVariables.Count)
                    {
                        _detailBusCombo.BeginUpdate();
                        try
                        {
                            var prev = (_detailBusCombo.SelectedItem is BusItem pi) ? pi.Variable : null;
                            _detailBusCombo.Items.Clear();
                            _detailBusCombo.Items.Add(NoneItem.Instance);
                            foreach (var v in _busVariables) _detailBusCombo.Items.Add(new BusItem(v));
                            if (prev != null)
                            {
                                bool found = false;
                                for (int j = 0; j < _detailBusCombo.Items.Count; j++)
                                    if (_detailBusCombo.Items[j] is BusItem bi && bi.Variable == prev)
                                    { _detailBusCombo.SelectedIndex = j; found = true; break; }
                                if (!found) _detailBusCombo.SelectedIndex = 0;
                            }
                            else if (_detailBusCombo.Items.Count > 0)
                            {
                                _detailBusCombo.SelectedIndex = 0;
                            }
                        }
                        finally
                        {
                            _detailBusCombo.EndUpdate();
                        }
                    }
                }
            };
            _detailRbNone.CheckedChanged += (s, e) =>
            {
                if (_detailRbNone.Checked)
                {
                    _detailPortCombo.Enabled = false;
                    _detailBusCombo.Enabled = false;
                }
            };

            mainLayout.SetColumnSpan(detailPane, 3);
            mainLayout.Controls.Add(detailPane, 0, 1);

            // ---- Footer ----
            var footer = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 48,
                Padding = new Padding(8),
            };
            Controls.Add(footer);

            var btnAuto = new Button
            {
                Text = "Auto-suggest",
                Location = new Point(8, 8),
                Width = 100,
            };
            btnAuto.Click += (s, e) => AutoSuggest();
            footer.Controls.Add(btnAuto);

            var btnOk = new Button
            {
                Text = "Insert",
                Location = new Point(footer.ClientSize.Width - 180, 8),
                Width = 80,
                DialogResult = DialogResult.OK,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };
            btnOk.Click += (s, e) => BuildResultMapping();
            footer.Controls.Add(btnOk);

            var btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(footer.ClientSize.Width - 90, 8),
                Width = 80,
                DialogResult = DialogResult.Cancel,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };
            footer.Controls.Add(btnCancel);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        /// <summary>
        /// Phase 1c-2a: formatted text for the left pane (Component Ports).
        /// </summary>
        /// <summary>
        /// Phase 1c-2b: grouped ListView for the left pane.
        /// Item.Tag is (kind, name) where kind is "port" or "bus".
        /// </summary>
        private ListView BuildComponentPortsView()
        {
            var lv = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HeaderStyle = ColumnHeaderStyle.None,
                ShowGroups = true,
                Font = new Font("Consolas", 9f),
            };
            lv.Columns.Add("", -2, HorizontalAlignment.Left);

            var gIn = new ListViewGroup("Inputs", HorizontalAlignment.Left);
            var gOut = new ListViewGroup("Outputs", HorizontalAlignment.Left);
            var gBus = new ListViewGroup("Bus Vars", HorizontalAlignment.Left);
            lv.Groups.Add(gIn);
            lv.Groups.Add(gOut);
            lv.Groups.Add(gBus);

            foreach (var p in _componentInputs)
                lv.Items.Add(new ListViewItem("\u25b8 " + p, gIn) { Tag = new PortTag("port", p) });
            foreach (var p in _componentOutputs)
                lv.Items.Add(new ListViewItem("\u25b8 " + p, gOut) { Tag = new PortTag("port", p) });
            foreach (var v in _busVariables)
                lv.Items.Add(new ListViewItem("\u26a1 " + v, gBus) { Tag = new PortTag("bus", v) });

            // Phase 1c-2b fix: ItemSelectionChanged is more reliable than
            // SelectedIndexChanged in some WinForms paths.
            lv.ItemSelectionChanged += (s, e) => OnComponentPortsSelected(lv);
            return lv;
        }

        /// <summary>
        /// Highlight matching ComboBoxes in the middle pane when the user
        /// selects an item in the left ListView.
        /// </summary>
                private void OnComponentPortsSelected(ListView lv)
        {
            if (lv == null) return;

            // Robust selection lookup (SelectedItems requires handle creation)
            ListViewItem item = null;
            if (lv.SelectedItems.Count > 0)
            {
                item = lv.SelectedItems[0];
            }
            else
            {
                for (int i = 0; i < lv.Items.Count; i++)
                {
                    if (lv.Items[i].Selected) { item = lv.Items[i]; break; }
                }
            }
            if (item == null) return;
            if (item.Tag is not PortTag tag)
            {
                System.Diagnostics.Debug.WriteLine(
                    "[PhysicsDialog] Tag is not PortTag: " +
                    (item.Tag?.GetType().FullName ?? "<null>"));
                return;
            }

            var kind = tag.Kind;
            var name = tag.Name;
            var targetPort = name;
            var targetBus = "\u26a1 " + name;

            // Phase 1c-2b fix: reset combos + wrapping panels
            foreach (var c in _inputCombos)
            {
                c.BackColor = SystemColors.Window;
                c.Font = new Font(c.Font, FontStyle.Regular);
            }
            foreach (var c in _outputCombos)
            {
                c.BackColor = SystemColors.Window;
                c.Font = new Font(c.Font, FontStyle.Regular);
            }
            foreach (var p in _inputComboPanels) p.BackColor = SystemColors.Window;
            foreach (var p in _outputComboPanels) p.BackColor = SystemColors.Window;

            int hl = 0;
            for (int i = 0; i < _inputCombos.Count; i++)
            {
                var c = _inputCombos[i];
                var sel = c.SelectedItem?.ToString() ?? "";
                var isMatch = kind == "bus" ? sel == targetBus : sel == targetPort;
                if (!isMatch) continue;
                c.BackColor = Color.LightYellow;
                c.Font = new Font(c.Font, FontStyle.Bold);
                if (i < _inputComboPanels.Count)
                    _inputComboPanels[i].BackColor = Color.LightYellow;
                hl++;
            }
            for (int i = 0; i < _outputCombos.Count; i++)
            {
                var c = _outputCombos[i];
                var sel = c.SelectedItem?.ToString() ?? "";
                var isMatch = kind == "bus" ? sel == targetBus : sel == targetPort;
                if (!isMatch) continue;
                c.BackColor = Color.LightYellow;
                c.Font = new Font(c.Font, FontStyle.Bold);
                if (i < _outputComboPanels.Count)
                    _outputComboPanels[i].BackColor = Color.LightYellow;
                hl++;
            }
            System.Diagnostics.Debug.WriteLine($"[PhysicsDialog] highlighted {hl} combo(s)");
        }


        /// <summary>Rebuild the left ListView (after bus vars change).</summary>
        private void RefreshComponentPortsView()
        {
            if (_componentPortsView == null) return;
            var groups = _componentPortsView.Groups;
            if (groups.Count < 3)
            {
                System.Diagnostics.Debug.WriteLine(
                    "[PhysicsDialog] groups not initialized; skip refresh");
                return;
            }
            var gIn = groups[0];
            var gOut = groups[1];
            var gBus = groups[2];

            _componentPortsView.BeginUpdate();
            try
            {
                _componentPortsView.Items.Clear();
                foreach (var p in _componentInputs)
                    _componentPortsView.Items.Add(
                        new ListViewItem("\u25b8 " + p, gIn) { Tag = new PortTag("port", p) });
                foreach (var p in _componentOutputs)
                    _componentPortsView.Items.Add(
                        new ListViewItem("\u25b8 " + p, gOut) { Tag = new PortTag("port", p) });
                foreach (var v in _busVariables)
                    _componentPortsView.Items.Add(
                        new ListViewItem("\u26a1 " + v, gBus) { Tag = new PortTag("bus", v) });
            }
            finally
            {
                _componentPortsView.EndUpdate();
            }
        }

        /// <summary>Rebuild the right ListBox (after bus vars change).</summary>
        private void RefreshBusVarsView()
        {
            if (_busVarsView == null) return;
            _busVarsView.BeginUpdate();
            try
            {
                _busVarsView.Items.Clear();
                foreach (var v in _busVariables)
                    _busVarsView.Items.Add("\u26a1 " + v);
            }
            finally
            {
                _busVarsView.EndUpdate();
            }
        }

        private string BuildComponentPortsText()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Inputs:");
            if (_componentInputs.Count == 0)
                sb.AppendLine("  (none)");
            else
                foreach (var p in _componentInputs)
                    sb.AppendLine("  \u25b8 " + p);

            sb.AppendLine();
            sb.AppendLine("Outputs:");
            if (_componentOutputs.Count == 0)
                sb.AppendLine("  (none)");
            else
                foreach (var p in _componentOutputs)
                    sb.AppendLine("  \u25b8 " + p);

            return sb.ToString();
        }



        private void LoadCurrentMapping()
        {
            // Phase 1c-1: restore bus / port / none per item type
            for (int i = 0; i < _fmuInputs.Count; i++)
            {
                var fmuPort = _fmuInputs[i];
                var combo = _inputCombos[i];
                var busVar = ResultMapping.BusForInput(fmuPort);
                if (busVar != null)
                {
                    SelectByBus(combo, busVar);
                }
                else if (ResultMapping.Inputs.TryGetValue(fmuPort, out var port))
                {
                    SelectByPort(combo, port);
                }
                else
                {
                    combo.SelectedIndex = 0; // none
                }
            }

            for (int i = 0; i < _fmuOutputs.Count; i++)
            {
                var fmuPort = _fmuOutputs[i];
                var combo = _outputCombos[i];
                var busVar = ResultMapping.BusForOutput(fmuPort);
                if (busVar != null)
                {
                    SelectByBus(combo, busVar);
                }
                else if (ResultMapping.Outputs.TryGetValue(fmuPort, out var port))
                {
                    SelectByPort(combo, port);
                }
                else
                {
                    combo.SelectedIndex = 0; // none
                }
            }
        }

        /// <summary>
        /// Phase 1c-2b: OwnerDraw handler so the ComboBox honors BackColor
        /// (DropDownList style is natively rendered and ignores BackColor).
        /// </summary>
        private static void AttachOwnerDrawHandler(ComboBox combo)
        {
            combo.DrawItem += (s, e) =>
            {
                if (e.Index < 0)
                {
                    e.DrawBackground();
                    return;
                }
                var bg = combo.BackColor;
                using (var brush = new SolidBrush(bg))
                    e.Graphics.FillRectangle(brush, e.Bounds);
                var text = combo.Items[e.Index]?.ToString() ?? "";
                var fg = combo.ForeColor;
                using (var textBrush = new SolidBrush(fg))
                {
                    var rect = new Rectangle(e.Bounds.X + 2, e.Bounds.Y,
                                             e.Bounds.Width - 2, e.Bounds.Height);
                    e.Graphics.DrawString(text, e.Font ?? combo.Font, textBrush, rect);
                }
                if ((e.State & DrawItemState.Focus) != 0)
                    e.DrawFocusRectangle();
            };
        }

        private static void SelectByPort(ComboBox combo, string port)
        {
            for (int j = 0; j < combo.Items.Count; j++)
                if (combo.Items[j] is PortItem p && p.Port == port)
                { combo.SelectedIndex = j; return; }
            combo.SelectedIndex = 0;
        }

        private static void SelectByBus(ComboBox combo, string variable)
        {
            for (int j = 0; j < combo.Items.Count; j++)
                if (combo.Items[j] is BusItem b && b.Variable == variable)
                { combo.SelectedIndex = j; return; }
            combo.SelectedIndex = 0;
        }

        private void AutoSuggest()
        {
            // Phase 1c-1: auto-suggest only when no bus is currently selected
            for (int i = 0; i < _fmuInputs.Count; i++)
            {
                var fmuPort = _fmuInputs[i];
                var combo = _inputCombos[i];
                if (combo.SelectedItem is BusItem) continue;  // preserve bus choice
                var match = FindBestMatch(fmuPort, _componentInputs);
                if (match != null) SelectByPort(combo, match);
            }

            for (int i = 0; i < _fmuOutputs.Count; i++)
            {
                var fmuPort = _fmuOutputs[i];
                var combo = _outputCombos[i];
                if (combo.SelectedItem is BusItem) continue;
                var match = FindBestMatch(fmuPort, _componentOutputs);
                if (match != null) SelectByPort(combo, match);
            }

            // Phase 1c-4: bus-aware suggestions (only for combo still on NoneItem)
            AutoSuggestBusForInputs();
            AutoSuggestBusForOutputs();
        }

        private string FindBestMatch(string fmuPort, List<string> componentPorts)
        {
            if (componentPorts.Count == 0) return null;

            // 1. Exact match
            foreach (var cp in componentPorts)
                if (cp == fmuPort) return cp;

            // 2. Case-insensitive match
            foreach (var cp in componentPorts)
                if (string.Equals(cp, fmuPort, StringComparison.OrdinalIgnoreCase))
                    return cp;

            // 3. Contains match (fmuPort is substring of componentPort or vice versa)
            foreach (var cp in componentPorts)
                if (cp.Contains(fmuPort, StringComparison.OrdinalIgnoreCase) ||
                    fmuPort.Contains(cp, StringComparison.OrdinalIgnoreCase))
                    return cp;

            // 4. If only one component port, auto-assign
            if (componentPorts.Count == 1)
                return componentPorts[0];

            return null;
        }

        // ============================================================
        // Phase 1c-3: Connection Detail
        // ============================================================

        private void ShowInDetail(bool isInput, int index)
        {
            var combos = isInput ? _inputCombos : _outputCombos;
            var ports = isInput ? _fmuInputs : _fmuOutputs;
            if (index < 0 || index >= combos.Count || index >= ports.Count) return;
            _detailTarget = (isInput, index);

            var port = ports[index];
            _detailLabel.Text = (isInput ? "FMU Input: " : "FMU Output: ") + port;
            _detailLabel.ForeColor = SystemColors.ControlText;

            _detailRbNone.Enabled = true;
            _detailRbPort.Enabled = true;
            _detailRbBus.Enabled = true;
            _detailApply.Enabled = true;

            // Populate port combo
            _detailPortCombo.Items.Clear();
            _detailPortCombo.Items.Add(NoneItem.Instance);
            var sourcePorts = isInput ? _componentInputs : _componentOutputs;
            foreach (var p in sourcePorts) _detailPortCombo.Items.Add(new PortItem(p));

            // Populate bus combo
            _detailBusCombo.Items.Clear();
            _detailBusCombo.Items.Add(NoneItem.Instance);
            foreach (var v in _busVariables) _detailBusCombo.Items.Add(new BusItem(v));

            // Reflect current selection
            var combo = combos[index];
            var item = combo.SelectedItem;
            if (item is PortItem pi)
            {
                _detailRbPort.Checked = true;
                SelectByPort(_detailPortCombo, pi.Port);
                _detailPortCombo.Enabled = true;
                _detailBusCombo.Enabled = false;
            }
            else if (item is BusItem bi)
            {
                _detailRbBus.Checked = true;
                SelectByBus(_detailBusCombo, bi.Variable);
                _detailBusCombo.Enabled = true;
                _detailPortCombo.Enabled = false;
            }
            else
            {
                _detailRbNone.Checked = true;
                _detailPortCombo.Enabled = false;
                _detailBusCombo.Enabled = false;
            }
        }

        private void ApplyDetail()
        {
            if (_detailTarget.index < 0) return;
            var (isInput, index) = _detailTarget;
            var combos = isInput ? _inputCombos : _outputCombos;
            if (index < 0 || index >= combos.Count) return;

            var combo = combos[index];
            if (_detailRbPort.Checked)
            {
                if (_detailPortCombo.SelectedItem is PortItem pi)
                    SelectByPort(combo, pi.Port);
                else
                    combo.SelectedIndex = 0;
            }
            else if (_detailRbBus.Checked)
            {
                if (_detailBusCombo.SelectedItem is BusItem bi)
                    SelectByBus(combo, bi.Variable);
                else
                    combo.SelectedIndex = 0;
            }
            else
            {
                combo.SelectedIndex = 0;  // None
            }

            // Re-trigger highlight / refresh
            OnComponentPortsSelected(_componentPortsView);
        }

        // ============================================================
        // Phase 1c-4: AutoSuggest bus extension
        // ============================================================

        private static string StripPortSuffix(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            foreach (var sfx in new[] { "_in", "_out", "_input", "_output",
                                        "_cmd", "_set", "_val", "_value" })
            {
                if (name.EndsWith(sfx, StringComparison.OrdinalIgnoreCase))
                    return name.Substring(0, name.Length - sfx.Length);
            }
            return name;
        }

        private static string FindBestBusMatch(string fmuPort, List<string> busVars)
        {
            if (busVars == null || busVars.Count == 0) return null;

            // 1. Exact
            foreach (var v in busVars) if (v == fmuPort) return v;
            // 2. Case-insensitive
            foreach (var v in busVars)
                if (string.Equals(v, fmuPort, StringComparison.OrdinalIgnoreCase)) return v;
            // 3. Strip suffix
            var stripped = StripPortSuffix(fmuPort);
            if (stripped != fmuPort)
            {
                foreach (var v in busVars)
                    if (string.Equals(v, stripped, StringComparison.OrdinalIgnoreCase)) return v;
                foreach (var v in busVars)
                    if (v.IndexOf(stripped, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        stripped.IndexOf(v, StringComparison.OrdinalIgnoreCase) >= 0)
                        return v;
            }
            // 4. Contains
            foreach (var v in busVars)
                if (v.IndexOf(fmuPort, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fmuPort.IndexOf(v, StringComparison.OrdinalIgnoreCase) >= 0)
                    return v;
            return null;
        }

        private void AutoSuggestBusForInputs()
        {
            for (int i = 0; i < _inputCombos.Count && i < _fmuInputs.Count; i++)
            {
                var c = _inputCombos[i];
                if (c.SelectedItem is BusItem) continue;  // preserve manual
                if (c.SelectedItem is PortItem) continue; // already matched port
                var busName = FindBestBusMatch(_fmuInputs[i], _busVariables);
                if (busName != null) SelectByBus(c, busName);
            }
        }

        private void AutoSuggestBusForOutputs()
        {
            for (int i = 0; i < _outputCombos.Count && i < _fmuOutputs.Count; i++)
            {
                var c = _outputCombos[i];
                if (c.SelectedItem is BusItem) continue;
                if (c.SelectedItem is PortItem) continue;
                var busName = FindBestBusMatch(_fmuOutputs[i], _busVariables);
                if (busName != null) SelectByBus(c, busName);
            }
        }

        private void BuildResultMapping()
        {
            var inputDict = new Dictionary<string, string>(StringComparer.Ordinal);
            var outputDict = new Dictionary<string, string>(StringComparer.Ordinal);
            var inputBus = new Dictionary<string, string>(StringComparer.Ordinal);
            var outputBus = new Dictionary<string, string>(StringComparer.Ordinal);

            for (int i = 0; i < _fmuInputs.Count; i++)
            {
                var fmuPort = _fmuInputs[i];
                switch (_inputCombos[i].SelectedItem)
                {
                    case PortItem p: inputDict[fmuPort] = p.Port; break;
                    case BusItem b:  inputBus[fmuPort]  = b.Variable; break;
                }
            }

            for (int i = 0; i < _fmuOutputs.Count; i++)
            {
                var fmuPort = _fmuOutputs[i];
                switch (_outputCombos[i].SelectedItem)
                {
                    case PortItem p: outputDict[fmuPort] = p.Port; break;
                    case BusItem b:  outputBus[fmuPort]  = b.Variable; break;
                }
            }

            ResultMapping = new PhysicsPortMapping(
                inputDict, outputDict,
                inputBus.Count  > 0 ? inputBus  : null,
                outputBus.Count > 0 ? outputBus : null);
        }

        // -------- Phase 1c-1 helpers --------
        private void PopulateComboItems(ComboBox combo, List<string> ports)
        {
            combo.Items.Clear();
            combo.Items.Add(NoneItem.Instance);
            foreach (var p in ports) combo.Items.Add(new PortItem(p));
            foreach (var v in _busVariables) combo.Items.Add(new BusItem(v));
            combo.Items.Add(NewBusItem.Instance);
            combo.SelectedIndex = 0;
        }

        private void HandleNewBusSelection(ComboBox combo)
        {
            if (!(combo.SelectedItem is NewBusItem)) return;
            // Reset to none so the dialog does not stay on the sentinel
            combo.SelectedIndex = 0;
            var name = ShowInputDialog(
                "New bus variable name:",
                "New Bus Variable",
                "bus_" + (_busVariables.Count + 1));
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            if (name.Length == 0) return;
            if (!_busVariables.Contains(name)) _busVariables.Add(name);
            // Refresh all combos to include the new bus var
            RefreshBusItemsInAllCombos();
            SelectByBus(combo, name);
        }


        /// <summary>
        /// Minimal modal input dialog (avoids InputBox&lt;T&gt; generics).
        /// Returns null on cancel.
        /// </summary>
        /// <summary>
        /// Minimal modal input dialog with owner (Phase 1c-2b fix B:
        /// pass owner so the prompt appears on top of the parent dialog).
        /// </summary>
        private string? ShowInputDialog(string prompt, string title, string defaultValue)
        {
            using var form = new Form
            {
                Text = title,
                StartPosition = FormStartPosition.CenterParent,
                Width = 420,
                Height = 150,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                TopMost = true,  // ensures it appears above the parent
            };
            var lbl = new Label
            {
                Text = prompt,
                Location = new Point(10, 15),
                AutoSize = true,
            };
            var txt = new TextBox
            {
                Text = defaultValue ?? "",
                Location = new Point(10, 42),
                Width = 380,
            };
            var ok = new Button
            {
                Text = "OK",
                DialogResult = DialogResult.OK,
                Location = new Point(235, 78),
                Width = 75,
            };
            var cancel = new Button
            {
                Text = "Cancel",
                DialogResult = DialogResult.Cancel,
                Location = new Point(315, 78),
                Width = 75,
            };
            form.Controls.AddRange(new Control[] { lbl, txt, ok, cancel });
            form.AcceptButton = ok;
            form.CancelButton = cancel;
            // Owner = this (the connection dialog) so modal behavior is correct
            return form.ShowDialog(this) == DialogResult.OK ? txt.Text : null;
        }

        private void RefreshBusItemsInAllCombos()
        {
            foreach (var c in _inputCombos) RefreshBusItemsInCombo(c);
            foreach (var c in _outputCombos) RefreshBusItemsInCombo(c);

            // Phase 1c-3 fix: also refresh the detail pane's Bus ComboBox
            if (_detailBusCombo != null)
            {
                var prev = (_detailBusCombo.SelectedItem is BusItem pi) ? pi.Variable : null;
                _detailBusCombo.BeginUpdate();
                try
                {
                    _detailBusCombo.Items.Clear();
                    _detailBusCombo.Items.Add(NoneItem.Instance);
                    foreach (var v in _busVariables) _detailBusCombo.Items.Add(new BusItem(v));
                    if (prev != null)
                    {
                        bool found = false;
                        for (int j = 0; j < _detailBusCombo.Items.Count; j++)
                            if (_detailBusCombo.Items[j] is BusItem bi && bi.Variable == prev)
                            { _detailBusCombo.SelectedIndex = j; found = true; break; }
                        if (!found) _detailBusCombo.SelectedIndex = 0;
                    }
                    else if (_detailBusCombo.Items.Count > 0)
                    {
                        _detailBusCombo.SelectedIndex = 0;
                    }
                }
                finally
                {
                    _detailBusCombo.EndUpdate();
                }
            }

            // Phase 1c-2b: keep left/right views in sync
            RefreshComponentPortsView();
            RefreshBusVarsView();
        }

        private void RefreshBusItemsInCombo(ComboBox combo)
        {
            // Remove existing BusItem entries, keep None/Port/NewBus
            for (int i = combo.Items.Count - 1; i >= 0; i--)
                if (combo.Items[i] is BusItem) combo.Items.RemoveAt(i);
            // Insert BusItem entries before the NewBusItem sentinel
            int newIdx = combo.Items.IndexOf(NewBusItem.Instance);
            if (newIdx < 0) newIdx = combo.Items.Count;
            foreach (var v in _busVariables)
                combo.Items.Insert(newIdx++, new BusItem(v));
        }

        // -------- Test hooks --------
        internal List<ComboBox> Test_InputCombos => _inputCombos;
        internal List<ComboBox> Test_OutputCombos => _outputCombos;
        internal List<string> Test_BusVariables => _busVariables;
        internal ListView Test_ComponentPortsView => _componentPortsView;
        internal ListBox Test_BusVarsView => _busVarsView;
        internal void Test_RefreshComponentPortsView() => RefreshComponentPortsView();
        internal void Test_RefreshBusVarsView() => RefreshBusVarsView();

        // ---- Phase 1c-2b diagnostic hooks ----
        /// <summary>
        /// Add a bus variable and refresh combos + views (skip modal dialog).
        /// </summary>
        internal void Test_AddBusVariableAndRefresh(string name)
        {
            if (!_busVariables.Contains(name)) _busVariables.Add(name);
            RefreshBusItemsInAllCombos();
        }

        /// <summary>
        /// Directly call the selection handler (tests the handler logic,
        /// bypassing WinForms event wiring).
        /// </summary>
        internal void Test_TriggerSelection()
        {
            OnComponentPortsSelected(_componentPortsView);
        }

        /// <summary>
        /// Get the BackColor of the i-th input ComboBox (for highlight verification).
        /// </summary>
        internal System.Drawing.Color Test_GetInputComboBackColor(int index)
            => _inputCombos[index].BackColor;

        internal System.Drawing.Color Test_GetOutputComboBackColor(int index)
            => _outputCombos[index].BackColor;

        internal System.Drawing.Color Test_GetInputComboPanelBackColor(int index)
            => _inputComboPanels[index].BackColor;

        internal System.Drawing.Color Test_GetOutputComboPanelBackColor(int index)
            => _outputComboPanels[index].BackColor;

        // Phase 1c-3 test hooks
        internal void Test_ShowInDetail(bool isInput, int index) => ShowInDetail(isInput, index);
        internal void Test_ApplyDetail() => ApplyDetail();
        internal string Test_DetailLabelText => _detailLabel?.Text ?? "";
        internal (bool isInput, int index) Test_DetailTarget => _detailTarget;
        internal void Test_SelectDetailPort(string port) => SelectByPort(_detailPortCombo, port);
        internal void Test_SelectDetailBus(string var) => SelectByBus(_detailBusCombo, var);
        internal void Test_CheckRbPort() { _detailRbPort.Checked = true; }
        internal void Test_CheckRbBus()  { _detailRbBus.Checked  = true; }
        internal void Test_CheckRbNone() { _detailRbNone.Checked = true; }

        // Phase 1c-4 test hooks
        internal static string Test_StripPortSuffix(string name) => StripPortSuffix(name);
        internal static string Test_FindBestBusMatch(string fmuPort, List<string> busVars)
            => FindBestBusMatch(fmuPort, busVars);
        internal void Test_AddBusVariable(string name)
        {
            if (!_busVariables.Contains(name)) _busVariables.Add(name);
            RefreshBusItemsInAllCombos();
        }

        internal void Test_BuildResultMapping() => BuildResultMapping();
        internal void Test_LoadCurrentMapping() => LoadCurrentMapping();
        internal void Test_AutoSuggest() => AutoSuggest();

    }
}
