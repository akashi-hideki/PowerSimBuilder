using System;
using System.Collections.Generic;
using System.Drawing;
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
        private readonly List<string> _busVariables = new();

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
            var leftBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9f),
                Text = BuildComponentPortsText(),
                BackColor = SystemColors.Window,
            };
            leftPane.Controls.Add(leftBox);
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
                        Location = new Point(150, y),
                        Width = 200,
                        DropDownStyle = ComboBoxStyle.DropDownList,
                    };
                    PopulateComboItems(combo, _componentInputs);
                    combo.SelectedIndexChanged += (s, e) =>
                        HandleNewBusSelection(combo);

                    scrollPanel.Controls.Add(combo);
                    _inputCombos.Add(combo);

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
                        Location = new Point(150, y),
                        Width = 200,
                        DropDownStyle = ComboBoxStyle.DropDownList,
                    };
                    PopulateComboItems(combo, _componentOutputs);
                    combo.SelectedIndexChanged += (s, e) =>
                        HandleNewBusSelection(combo);

                    scrollPanel.Controls.Add(combo);
                    _outputCombos.Add(combo);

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
            var busList = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false,
            };
            foreach (var v in _busVariables)
                busList.Items.Add("\u26a1 " + v);
            rightPane.Controls.Add(busList);
            mainLayout.Controls.Add(rightPane, 2, 0);

            // ---- Bottom: Connection Detail (placeholder for 1c-3) ----
            var detailPane = new GroupBox
            {
                Text = "Connection Detail (Phase 1c-3)",
                Dock = DockStyle.Fill,
            };
            var detailLabel = new Label
            {
                Text = "Select an FMU port above to configure its destination.",
                Location = new Point(10, 20),
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
            };
            detailPane.Controls.Add(detailLabel);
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
        private static string? ShowInputDialog(string prompt, string title, string defaultValue)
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
            return form.ShowDialog() == DialogResult.OK ? txt.Text : null;
        }

        private void RefreshBusItemsInAllCombos()
        {
            foreach (var c in _inputCombos) RefreshBusItemsInCombo(c);
            foreach (var c in _outputCombos) RefreshBusItemsInCombo(c);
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
        internal void Test_BuildResultMapping() => BuildResultMapping();
        internal void Test_LoadCurrentMapping() => LoadCurrentMapping();
        internal void Test_AutoSuggest() => AutoSuggest();

    }
}
