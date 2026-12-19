using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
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

        [JsonPropertyName("live_button")]
        public bool LiveButton { get; set; } = true;
    }

    /// <summary>
    /// Graphical timeline + table editor for simulation event/input schedules and Live Monitor buttons.
    /// Time axis is scaled to [0, tEnd].
    /// </summary>
    public sealed class EventScheduleForm : Form
    {
        private readonly DataGridView _grid;
        private readonly Panel _timelinePanel;
        private readonly double _tEnd;
        private readonly string _defaultTarget;
        private int _dragRowIndex = -1;

        public List<EventScheduleEntry> ResultEntries { get; private set; }

        public EventScheduleForm(
            IEnumerable<EventScheduleEntry> initialEntries,
            IEnumerable<string> componentNames = null,
            double tEnd = 300.0)
        {
            _tEnd = tEnd > 0 ? tEnd : 300.0;
            _defaultTarget = (componentNames ?? Enumerable.Empty<string>()).FirstOrDefault() ?? "";

            Text = $"Simulation Event Schedule & Live Buttons (0 .. {_tEnd:G} s)";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(900, 560);
            MinimumSize = new Size(720, 440);
            ShowInTaskbar = false;

            ResultEntries = (initialEntries ?? Enumerable.Empty<EventScheduleEntry>())
                .Select(e => new EventScheduleEntry
                {
                    TimeSeconds = Math.Max(0.0, Math.Min(_tEnd, e.TimeSeconds)),
                    Kind = e.Kind ?? "event",
                    TargetComponent = e.TargetComponent ?? "",
                    Layer = e.Layer ?? "",
                    EventName = e.EventName ?? "",
                    PortName = e.PortName ?? "",
                    Value = e.Value,
                    Enabled = e.Enabled,
                    LiveButton = e.LiveButton,
                })
                .ToList();

            var lblInfo = new Label
            {
                Dock = DockStyle.Top,
                Height = 34,
                Padding = new Padding(10, 7, 10, 3),
                Text = $"Timeline [0 .. {_tEnd:G} s]: Drag pins horizontally to adjust time, double-click timeline to add event. Check 'Live Btn' to show as a clickable button in Live Monitor.",
            };

            // Graphical Timeline Panel
            _timelinePanel = new DoubleBufferedTimelinePanel
            {
                Name = "pnlEventTimeline",
                Dock = DockStyle.Top,
                Height = 128,
                BackColor = Color.White,
                Cursor = Cursors.Hand,
            };
            _timelinePanel.Paint += TimelinePanel_Paint;
            _timelinePanel.MouseDown += TimelinePanel_MouseDown;
            _timelinePanel.MouseMove += TimelinePanel_MouseMove;
            _timelinePanel.MouseUp += (_, __) => _dragRowIndex = -1;
            _timelinePanel.MouseDoubleClick += TimelinePanel_MouseDoubleClick;

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false,
            };

            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Enabled", HeaderText = "On", FillWeight = 32 });
            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "LiveButton", HeaderText = "Live Btn", FillWeight = 52 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Time", HeaderText = "Time (s)", FillWeight = 60 });
            var colKind = new DataGridViewComboBoxColumn { Name = "Kind", HeaderText = "Kind", FillWeight = 60 };
            colKind.Items.AddRange("event", "input");
            _grid.Columns.Add(colKind);
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Target", HeaderText = "Target Component", FillWeight = 105 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Layer", HeaderText = "StaTable Layer", FillWeight = 90 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Event", HeaderText = "Event Name", FillWeight = 100 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Port", HeaderText = "Input Port", FillWeight = 85 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Value", HeaderText = "Value", FillWeight = 50 });

            _grid.CellValueChanged += (_, __) => _timelinePanel.Invalidate();
            _grid.CurrentCellDirtyStateChanged += (_, __) =>
            {
                if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.SelectionChanged += (_, __) => _timelinePanel.Invalidate();

            foreach (var e in ResultEntries)
                AddRow(e);

            var topBtns = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 38,
                Padding = new Padding(8, 4, 8, 4),
            };
            var btnAddEvent = new Button { Text = "+ Add Event", Width = 105, Height = 26 };
            btnAddEvent.Click += (_, __) =>
            {
                AddRow(new EventScheduleEntry
                {
                    TimeSeconds = Math.Round(_tEnd * 0.25, 2),
                    Kind = "event",
                    TargetComponent = _defaultTarget,
                    Layer = "DriverInput",
                    EventName = "DOOR_OPEN",
                    Enabled = true,
                    LiveButton = true,
                });
                _timelinePanel.Invalidate();
            };
            var btnAddInput = new Button { Text = "+ Add Input", Width = 105, Height = 26 };
            btnAddInput.Click += (_, __) =>
            {
                AddRow(new EventScheduleEntry
                {
                    TimeSeconds = Math.Round(_tEnd * 0.5, 2),
                    Kind = "input",
                    TargetComponent = _defaultTarget,
                    PortName = "door_pin",
                    Value = 1.0,
                    Enabled = true,
                    LiveButton = false,
                });
                _timelinePanel.Invalidate();
            };
            var btnRemove = new Button { Text = "- Remove", Width = 88, Height = 26 };
            btnRemove.Click += (_, __) =>
            {
                foreach (DataGridViewRow row in _grid.SelectedRows)
                {
                    if (!row.IsNewRow) _grid.Rows.Remove(row);
                }
                _timelinePanel.Invalidate();
            };
            var btnSample = new Button { Text = "Load Door Open/Close Sample", Width = 195, Height = 26 };
            btnSample.Click += (_, __) =>
            {
                _grid.Rows.Clear();
                AddRow(new EventScheduleEntry { TimeSeconds = Math.Round(_tEnd * 0.25, 2), Kind = "event", Layer = "DriverInput", EventName = "DOOR_OPEN", Enabled = true, LiveButton = true });
                AddRow(new EventScheduleEntry { TimeSeconds = Math.Round(_tEnd * 0.65, 2), Kind = "event", Layer = "DriverInput", EventName = "DOOR_CLOSE", Enabled = true, LiveButton = true });
                _timelinePanel.Invalidate();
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
            Controls.Add(_timelinePanel);
            Controls.Add(bottomBtns);
            Controls.Add(lblInfo);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private const int PadL = 44;
        private const int PadR = 24;

        private float TimeToX(double t)
        {
            float w = Math.Max(10, _timelinePanel.ClientSize.Width - PadL - PadR);
            double ratio = Math.Max(0.0, Math.Min(1.0, t / _tEnd));
            return PadL + (float)(ratio * w);
        }

        private double XToTime(int x)
        {
            float w = Math.Max(10, _timelinePanel.ClientSize.Width - PadL - PadR);
            double ratio = Math.Max(0.0, Math.Min(1.0, (x - PadL) / (double)w));
            return Math.Round(ratio * _tEnd, 2);
        }

        private void TimelinePanel_Paint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = _timelinePanel.ClientSize.Width;
            int h = _timelinePanel.ClientSize.Height;
            int axisY = h - 28;

            using var bgBrush = new SolidBrush(Color.FromArgb(249, 251, 255));
            g.FillRectangle(bgBrush, 0, 0, w, h);

            using var axisPen = new Pen(Color.FromArgb(120, 130, 145), 1.5f);
            using var gridPen = new Pen(Color.FromArgb(228, 233, 240), 1f);
            using var tickFont = new Font("Segoe UI", 8f);
            using var labelFont = new Font("Segoe UI", 8f, FontStyle.Bold);

            g.DrawLine(axisPen, PadL, axisY, w - PadR, axisY);

            int ticks = 5;
            for (int i = 0; i <= ticks; i++)
            {
                double t = _tEnd * i / ticks;
                float x = TimeToX(t);
                g.DrawLine(gridPen, x, 14, x, axisY);
                g.DrawLine(axisPen, x, axisY - 4, x, axisY + 4);
                string lbl = $"{t:G4}s";
                var sz = g.MeasureString(lbl, tickFont);
                g.DrawString(lbl, tickFont, Brushes.DimGray, x - sz.Width / 2f, axisY + 6);
            }

            var entries = CollectEntries(sortByTime: false);
            for (int i = 0; i < entries.Count; i++)
            {
                var ent = entries[i];
                float x = TimeToX(ent.TimeSeconds);
                int pinY = 26 + (i % 3) * 22;
                bool isSelected = i < _grid.Rows.Count && _grid.Rows[i].Selected;
                Color c = !ent.Enabled
                    ? Color.Gray
                    : (string.Equals(ent.Kind, "input", StringComparison.OrdinalIgnoreCase)
                        ? Color.SeaGreen
                        : Color.RoyalBlue);

                using var stemPen = new Pen(c, isSelected ? 2.2f : 1.4f);
                g.DrawLine(stemPen, x, pinY + 8, x, axisY);

                using var fill = new SolidBrush(c);
                g.FillEllipse(fill, x - 6, pinY - 6, 12, 12);
                if (isSelected)
                {
                    using var selPen = new Pen(Color.OrangeRed, 2f);
                    g.DrawEllipse(selPen, x - 8, pinY - 8, 16, 16);
                }

                string tag = string.Equals(ent.Kind, "input", StringComparison.OrdinalIgnoreCase)
                    ? $"{ent.PortName}={ent.Value:G}"
                    : (string.IsNullOrEmpty(ent.EventName) ? "event" : ent.EventName);
                string text = $"{tag} ({ent.TimeSeconds:G}s)";
                g.DrawString(text, labelFont, fill, x + 9, pinY - 7);
            }
        }

        private void TimelinePanel_MouseDown(object sender, MouseEventArgs e)
        {
            var entries = CollectEntries(sortByTime: false);
            for (int i = 0; i < entries.Count; i++)
            {
                float x = TimeToX(entries[i].TimeSeconds);
                if (Math.Abs(e.X - x) <= 10)
                {
                    _dragRowIndex = i;
                    _grid.ClearSelection();
                    if (i < _grid.Rows.Count) _grid.Rows[i].Selected = true;
                    _timelinePanel.Invalidate();
                    return;
                }
            }
        }

        private void TimelinePanel_MouseMove(object sender, MouseEventArgs e)
        {
            if (_dragRowIndex >= 0 && _dragRowIndex < _grid.Rows.Count && e.Button == MouseButtons.Left)
            {
                double newT = XToTime(e.X);
                _grid.Rows[_dragRowIndex].Cells["Time"].Value = newT.ToString("G");
                _timelinePanel.Invalidate();
            }
        }

        private void TimelinePanel_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            double newT = XToTime(e.X);
            AddRow(new EventScheduleEntry
            {
                TimeSeconds = newT,
                Kind = "event",
                TargetComponent = _defaultTarget,
                Layer = "DriverInput",
                EventName = "DOOR_OPEN",
                Enabled = true,
                LiveButton = true,
            });
            _timelinePanel.Invalidate();
        }

        private void AddRow(EventScheduleEntry e)
        {
            _grid.Rows.Add(
                e.Enabled,
                e.LiveButton,
                e.TimeSeconds.ToString("G"),
                string.Equals(e.Kind, "input", StringComparison.OrdinalIgnoreCase) ? "input" : "event",
                e.TargetComponent ?? "",
                e.Layer ?? "",
                e.EventName ?? "",
                e.PortName ?? "",
                e.Value.ToString("G"));
        }

        private List<EventScheduleEntry> CollectEntries(bool sortByTime = true)
        {
            var list = new List<EventScheduleEntry>();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.IsNewRow) continue;
                bool enabled = row.Cells["Enabled"].Value is bool b ? b : true;
                bool liveBtn = row.Cells["LiveButton"].Value is bool lb ? lb : true;
                double.TryParse(row.Cells["Time"].Value?.ToString(), out double t);
                t = Math.Max(0.0, Math.Min(_tEnd, t));
                string kind = row.Cells["Kind"].Value?.ToString() ?? "event";
                string target = row.Cells["Target"].Value?.ToString()?.Trim() ?? "";
                string layer = row.Cells["Layer"].Value?.ToString()?.Trim() ?? "";
                string ev = row.Cells["Event"].Value?.ToString()?.Trim() ?? "";
                string port = row.Cells["Port"].Value?.ToString()?.Trim() ?? "";
                double.TryParse(row.Cells["Value"].Value?.ToString(), out double val);
                list.Add(new EventScheduleEntry
                {
                    Enabled = enabled,
                    LiveButton = liveBtn,
                    TimeSeconds = t,
                    Kind = kind,
                    TargetComponent = target,
                    Layer = layer,
                    EventName = ev,
                    PortName = port,
                    Value = val,
                });
            }
            return sortByTime ? list.OrderBy(x => x.TimeSeconds).ToList() : list;
        }

        private sealed class DoubleBufferedTimelinePanel : Panel
        {
            public DoubleBufferedTimelinePanel()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
            }
        }
    }
}
