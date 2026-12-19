using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json.Serialization;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    public sealed class EventScheduleEntry
    {
        [JsonPropertyName("time")]
        public double TimeSeconds { get; set; }

        [JsonPropertyName("kind")]
        public string Kind { get; set; } = "event"; // "event" or "input"

        [JsonPropertyName("target")]
        public string TargetComponent { get; set; } = "";

        [JsonPropertyName("layer")]
        public string Layer { get; set; } = "";

        [JsonPropertyName("event")]
        public string EventName { get; set; } = "";

        [JsonPropertyName("port")]
        public string PortName { get; set; } = "";

        [JsonPropertyName("value")]
        public double Value { get; set; } = 1.0;

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;
    }

    /// <summary>
    /// Modal dialog for editing time-based simulation event/input schedules.
    /// </summary>
    public sealed class EventScheduleForm : Form
    {
        private readonly DataGridView _grid;
        public List<EventScheduleEntry> ResultEntries { get; private set; }

        public EventScheduleForm(
            IEnumerable<EventScheduleEntry> initialEntries,
            IEnumerable<string> componentNames = null)
        {
            Text = "Simulation Event Schedule";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(820, 460);
            MinimumSize = new Size(680, 360);
            ShowInTaskbar = false;

            ResultEntries = (initialEntries ?? Enumerable.Empty<EventScheduleEntry>())
                .Select(e => new EventScheduleEntry
                {
                    TimeSeconds = e.TimeSeconds,
                    Kind = e.Kind ?? "event",
                    TargetComponent = e.TargetComponent ?? "",
                    Layer = e.Layer ?? "",
                    EventName = e.EventName ?? "",
                    PortName = e.PortName ?? "",
                    Value = e.Value,
                    Enabled = e.Enabled,
                })
                .ToList();

            var lblInfo = new Label
            {
                Dock = DockStyle.Top,
                Height = 36,
                Padding = new Padding(10, 8, 10, 4),
                Text = "Schedule StaTable events (kind=event: Layer + Event) or component input overrides (kind=input: Target + Port + Value) at specific simulation times.",
            };

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false,
            };

            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Enabled", HeaderText = "On", FillWeight = 35 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Time", HeaderText = "Time (s)", FillWeight = 60 });
            var colKind = new DataGridViewComboBoxColumn { Name = "Kind", HeaderText = "Kind", FillWeight = 65 };
            colKind.Items.AddRange("event", "input");
            _grid.Columns.Add(colKind);
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Target", HeaderText = "Target Component", FillWeight = 110 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Layer", HeaderText = "StaTable Layer", FillWeight = 95 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Event", HeaderText = "Event Name", FillWeight = 105 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Port", HeaderText = "Input Port", FillWeight = 90 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Value", HeaderText = "Value", FillWeight = 55 });

            foreach (var e in ResultEntries)
                AddRow(e);

            var topBtns = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 40,
                Padding = new Padding(8, 4, 8, 4),
            };
            var btnAddEvent = new Button { Text = "+ Add Event", Width = 105, Height = 28 };
            btnAddEvent.Click += (_, __) => AddRow(new EventScheduleEntry
            {
                TimeSeconds = 10.0,
                Kind = "event",
                TargetComponent = (componentNames ?? Enumerable.Empty<string>()).FirstOrDefault() ?? "",
                Layer = "DriverInput",
                EventName = "DOOR_OPEN",
                Enabled = true,
            });
            var btnAddInput = new Button { Text = "+ Add Input", Width = 105, Height = 28 };
            btnAddInput.Click += (_, __) => AddRow(new EventScheduleEntry
            {
                TimeSeconds = 20.0,
                Kind = "input",
                TargetComponent = (componentNames ?? Enumerable.Empty<string>()).FirstOrDefault() ?? "",
                PortName = "door_pin",
                Value = 1.0,
                Enabled = true,
            });
            var btnRemove = new Button { Text = "- Remove", Width = 90, Height = 28 };
            btnRemove.Click += (_, __) =>
            {
                foreach (DataGridViewRow row in _grid.SelectedRows)
                {
                    if (!row.IsNewRow) _grid.Rows.Remove(row);
                }
            };
            var btnSample = new Button { Text = "Load Door Open/Close Sample", Width = 195, Height = 28 };
            btnSample.Click += (_, __) =>
            {
                _grid.Rows.Clear();
                AddRow(new EventScheduleEntry { TimeSeconds = 50.0, Kind = "event", Layer = "DriverInput", EventName = "DOOR_OPEN", Enabled = true });
                AddRow(new EventScheduleEntry { TimeSeconds = 120.0, Kind = "event", Layer = "DriverInput", EventName = "DOOR_CLOSE", Enabled = true });
            };

            topBtns.Controls.AddRange(new Control[] { btnAddEvent, btnAddInput, btnRemove, btnSample });

            var bottomBtns = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(10, 6, 10, 6),
            };
            var btnCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 95, Height = 28 };
            var btnOk = new Button { Text = "OK", Width = 95, Height = 28 };
            btnOk.Click += (_, __) =>
            {
                ResultEntries = CollectEntries();
                DialogResult = DialogResult.OK;
                Close();
            };
            bottomBtns.Controls.Add(btnCancel);
            bottomBtns.Controls.Add(btnOk);

            Controls.Add(_grid);
            Controls.Add(topBtns);
            Controls.Add(bottomBtns);
            Controls.Add(lblInfo);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private void AddRow(EventScheduleEntry e)
        {
            _grid.Rows.Add(
                e.Enabled,
                e.TimeSeconds.ToString("G"),
                string.Equals(e.Kind, "input", StringComparison.OrdinalIgnoreCase) ? "input" : "event",
                e.TargetComponent ?? "",
                e.Layer ?? "",
                e.EventName ?? "",
                e.PortName ?? "",
                e.Value.ToString("G"));
        }

        private List<EventScheduleEntry> CollectEntries()
        {
            var list = new List<EventScheduleEntry>();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.IsNewRow) continue;
                bool enabled = row.Cells["Enabled"].Value is bool b ? b : true;
                double.TryParse(row.Cells["Time"].Value?.ToString(), out double t);
                string kind = row.Cells["Kind"].Value?.ToString() ?? "event";
                string target = row.Cells["Target"].Value?.ToString()?.Trim() ?? "";
                string layer = row.Cells["Layer"].Value?.ToString()?.Trim() ?? "";
                string ev = row.Cells["Event"].Value?.ToString()?.Trim() ?? "";
                string port = row.Cells["Port"].Value?.ToString()?.Trim() ?? "";
                double.TryParse(row.Cells["Value"].Value?.ToString(), out double val);
                list.Add(new EventScheduleEntry
                {
                    Enabled = enabled,
                    TimeSeconds = t,
                    Kind = kind,
                    TargetComponent = target,
                    Layer = layer,
                    EventName = ev,
                    PortName = port,
                    Value = val,
                });
            }
            return list.OrderBy(x => x.TimeSeconds).ToList();
        }
    }
}
