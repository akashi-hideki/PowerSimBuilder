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

        private const string NONE_LABEL = "(none)";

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

            Text = "Connect Physics: " + modelName;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            Width = 500;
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

            Height = Math.Min(
                Math.Max(180, contentHeight + 105),
                maxHeight);

            BuildUI();
            LoadCurrentMapping();
        }

        private void BuildUI()
        {
            // Scrollable area for FMU input/output mappings.
            var scrollPanel = new Panel
            {
                Location = new Point(10, 10),
                Size = new Size(
                    ClientSize.Width - 20,
                    Math.Max(60, ClientSize.Height - 70)),
                AutoScroll = true,
                Anchor = AnchorStyles.Top |
                         AnchorStyles.Bottom |
                         AnchorStyles.Left |
                         AnchorStyles.Right,
            };
            Controls.Add(scrollPanel);

            var y = 5;

            // FMU Inputs section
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
                    combo.Items.Add(NONE_LABEL);
                    foreach (var cp in _componentInputs)
                        combo.Items.Add(cp);
                    if (combo.Items.Count > 0)
                        combo.SelectedIndex = 0;

                    scrollPanel.Controls.Add(combo);
                    _inputCombos.Add(combo);

                    y += 35;
                }

                y += 5;
            }

            // FMU Outputs section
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
                    combo.Items.Add(NONE_LABEL);
                    foreach (var cp in _componentOutputs)
                        combo.Items.Add(cp);
                    if (combo.Items.Count > 0)
                        combo.SelectedIndex = 0;

                    scrollPanel.Controls.Add(combo);
                    _outputCombos.Add(combo);

                    y += 35;
                }

                y += 5;
            }

            // Fixed footer: buttons remain visible while scrolling.
            var footer = new Panel
            {
                Location = new Point(
                    10,
                    ClientSize.Height - 48),
                Size = new Size(
                    ClientSize.Width - 20,
                    38),
                Anchor = AnchorStyles.Bottom |
                         AnchorStyles.Left |
                         AnchorStyles.Right,
            };
            Controls.Add(footer);

            var btnAuto = new Button
            {
                Text = "Auto-suggest",
                Location = new Point(0, 5),
                Width = 100,
            };
            btnAuto.Click += (s, e) => AutoSuggest();
            footer.Controls.Add(btnAuto);

            var btnOk = new Button
            {
                Text = "Insert",
                Location = new Point(
                    footer.ClientSize.Width - 180, 5),
                Width = 80,
                DialogResult = DialogResult.OK,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };
            btnOk.Click += (s, e) => BuildResultMapping();
            footer.Controls.Add(btnOk);

            var btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(
                    footer.ClientSize.Width - 90, 5),
                Width = 80,
                DialogResult = DialogResult.Cancel,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };
            footer.Controls.Add(btnCancel);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private void LoadCurrentMapping()
        {
            // Load current mapping into combo boxes
            for (int i = 0; i < _fmuInputs.Count; i++)
            {
                var fmuPort = _fmuInputs[i];
                var componentPort = ResultMapping.ComponentPortFor(fmuPort);
                var combo = _inputCombos[i];
                var idx = combo.Items.IndexOf(componentPort);
                combo.SelectedIndex = idx >= 0 ? idx : 0;
            }

            for (int i = 0; i < _fmuOutputs.Count; i++)
            {
                var fmuPort = _fmuOutputs[i];
                var componentPort = ResultMapping.ComponentOutputFor(fmuPort);
                var combo = _outputCombos[i];
                var idx = combo.Items.IndexOf(componentPort);
                combo.SelectedIndex = idx >= 0 ? idx : 0;
            }
        }

        private void AutoSuggest()
        {
            // Auto-suggest input mappings
            for (int i = 0; i < _fmuInputs.Count; i++)
            {
                var fmuPort = _fmuInputs[i];
                var combo = _inputCombos[i];
                var match = FindBestMatch(fmuPort, _componentInputs);
                if (match != null)
                {
                    var idx = combo.Items.IndexOf(match);
                    if (idx >= 0) combo.SelectedIndex = idx;
                }
            }

            // Auto-suggest output mappings
            for (int i = 0; i < _fmuOutputs.Count; i++)
            {
                var fmuPort = _fmuOutputs[i];
                var combo = _outputCombos[i];
                var match = FindBestMatch(fmuPort, _componentOutputs);
                if (match != null)
                {
                    var idx = combo.Items.IndexOf(match);
                    if (idx >= 0) combo.SelectedIndex = idx;
                }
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

            for (int i = 0; i < _fmuInputs.Count; i++)
            {
                var fmuPort = _fmuInputs[i];
                var selected = _inputCombos[i].SelectedItem?.ToString() ?? NONE_LABEL;
                if (selected != NONE_LABEL)
                    inputDict[fmuPort] = selected;
            }

            for (int i = 0; i < _fmuOutputs.Count; i++)
            {
                var fmuPort = _fmuOutputs[i];
                var selected = _outputCombos[i].SelectedItem?.ToString() ?? NONE_LABEL;
                if (selected != NONE_LABEL)
                    outputDict[fmuPort] = selected;
            }

            ResultMapping = new PhysicsPortMapping(inputDict, outputDict);
        }
    }
}
