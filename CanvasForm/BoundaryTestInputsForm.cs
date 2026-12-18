using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    /// <summary>
    /// Dialog for configuring standalone boundary test excitations (constant / step)
    /// on unconnected input ports of a subsystem during isolated tab simulation.
    /// </summary>
    public sealed class BoundaryTestInputsForm : Form
    {
        private readonly DataGridView _grid;
        private readonly Button _btnOk;
        private readonly Button _btnCancel;

        public List<BoundaryTestInputConfig> ResultInputs { get; private set; } = new List<BoundaryTestInputConfig>();

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            return string.IsNullOrEmpty(s) || s == key ? fallback : s;
        }

        public BoundaryTestInputsForm(
            string subsystemName,
            IEnumerable<SubsystemExporter.SubsystemPortSpec> boundaryInputs,
            IEnumerable<BoundaryTestInputConfig> currentConfigs = null)
        {
            Text = string.Format(
                T("BoundaryInputs.Title", "Subsystem Test Inputs - {0}"),
                string.IsNullOrWhiteSpace(subsystemName) ? "Subsystem" : subsystemName);
            ClientSize = new Size(760, 420);
            MinimumSize = new Size(640, 320);
            StartPosition = FormStartPosition.CenterParent;

            var lblHint = new Label
            {
                Dock = DockStyle.Top,
                Height = 36,
                Padding = new Padding(10, 8, 10, 4),
                Text = T("BoundaryInputs.Hint",
                    "Configure standalone test signals injected into unconnected boundary input ports when running Create Simulation inside this subsystem tab."),
            };

            _grid = new DataGridView
            {
                Name = "gridBoundaryInputs",
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            };

            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "colEnabled", HeaderText = T("BoundaryInputs.ColEnabled", "Inject"), FillWeight = 12 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "colPort", HeaderText = T("BoundaryInputs.ColPort", "Internal Port"), ReadOnly = true, FillWeight = 28 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "colExtPort", HeaderText = T("BoundaryInputs.ColExtPort", "External Port"), ReadOnly = true, FillWeight = 24 });
            _grid.Columns.Add(new DataGridViewComboBoxColumn
            {
                Name = "colMode",
                HeaderText = T("BoundaryInputs.ColMode", "Mode"),
                FillWeight = 14,
                Items = { "constant", "step" },
            });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "colValue", HeaderText = T("BoundaryInputs.ColValue", "Value / Target"), FillWeight = 14 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "colInit", HeaderText = T("BoundaryInputs.ColInit", "Step Init"), FillWeight = 12 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "colStepTime", HeaderText = T("BoundaryInputs.ColStepTime", "Step t (s)"), FillWeight = 12 });

            var byKey = new Dictionary<string, BoundaryTestInputConfig>(StringComparer.OrdinalIgnoreCase);
            if (currentConfigs != null)
            {
                foreach (var c in currentConfigs)
                {
                    if (c == null) continue;
                    byKey[$"{c.InternalComponent}.{c.Port}"] = c;
                }
            }

            foreach (var spec in boundaryInputs ?? Enumerable.Empty<SubsystemExporter.SubsystemPortSpec>())
            {
                if (spec == null || !string.Equals(spec.Direction, "input", StringComparison.OrdinalIgnoreCase))
                    continue;
                int dot = spec.InternalPort.IndexOf('.');
                if (dot <= 0 || dot >= spec.InternalPort.Length - 1) continue;
                var compName = spec.InternalPort.Substring(0, dot);
                var portName = spec.InternalPort.Substring(dot + 1);
                var key = $"{compName}.{portName}";

                byKey.TryGetValue(key, out var existing);
                var item = existing != null
                    ? existing.Clone()
                    : new BoundaryTestInputConfig
                    {
                        InternalComponent = compName,
                        Port = portName,
                        ExternalPort = spec.ExternalPort ?? spec.InternalPort,
                        Enabled = false,
                        Mode = "constant",
                        Value = 0.0,
                        InitialValue = 0.0,
                        StepTime = 1.0,
                    };

                int rowIdx = _grid.Rows.Add(
                    item.Enabled,
                    spec.InternalPort,
                    spec.ExternalPort ?? spec.InternalPort,
                    string.Equals(item.Mode, "step", StringComparison.OrdinalIgnoreCase) ? "step" : "constant",
                    item.Value.ToString(CultureInfo.InvariantCulture),
                    item.InitialValue.ToString(CultureInfo.InvariantCulture),
                    item.StepTime.ToString(CultureInfo.InvariantCulture));
                _grid.Rows[rowIdx].Tag = item;
            }

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(10, 8, 10, 8) };
            _btnOk = new Button
            {
                Name = "btnBoundaryInputsOk",
                Text = T("Common.BtnOk", "OK"),
                Width = 90,
                Height = 28,
                Location = new Point(ClientSize.Width - 200, 9),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };
            _btnOk.Click += (_, __) => SaveAndClose();

            _btnCancel = new Button
            {
                Name = "btnBoundaryInputsCancel",
                Text = T("Common.BtnCancel", "Cancel"),
                Width = 90,
                Height = 28,
                Location = new Point(ClientSize.Width - 102, 9),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                DialogResult = DialogResult.Cancel,
            };

            bottom.Controls.AddRange(new Control[] { _btnOk, _btnCancel });
            Controls.Add(_grid);
            Controls.Add(lblHint);
            Controls.Add(bottom);
            AcceptButton = _btnOk;
            CancelButton = _btnCancel;
        }

        private void SaveAndClose()
        {
            _grid.EndEdit();
            var list = new List<BoundaryTestInputConfig>();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (!(row.Tag is BoundaryTestInputConfig cfg)) continue;
                var updated = cfg.Clone();
                updated.Enabled = Convert.ToBoolean(row.Cells["colEnabled"].Value ?? false);
                var mode = Convert.ToString(row.Cells["colMode"].Value)?.Trim() ?? "constant";
                updated.Mode = string.Equals(mode, "step", StringComparison.OrdinalIgnoreCase) ? "step" : "constant";
                if (double.TryParse(Convert.ToString(row.Cells["colValue"].Value), NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                    updated.Value = val;
                if (double.TryParse(Convert.ToString(row.Cells["colInit"].Value), NumberStyles.Float, CultureInfo.InvariantCulture, out var initVal))
                    updated.InitialValue = initVal;
                if (double.TryParse(Convert.ToString(row.Cells["colStepTime"].Value), NumberStyles.Float, CultureInfo.InvariantCulture, out var stepT) && stepT >= 0)
                    updated.StepTime = stepT;
                list.Add(updated);
            }
            ResultInputs = list;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
