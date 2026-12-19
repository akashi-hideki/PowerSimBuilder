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
        public string Kind { get; set; } = "input"; // "input" (HW port), "global" (SW var), "event" (SW event)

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

        [JsonIgnore]
        public string UnifiedTarget
        {
            get
            {
                string k = (Kind ?? "input").ToLowerInvariant();
                if (k == "global")
                {
                    string v = !string.IsNullOrWhiteSpace(PortName) ? PortName : EventName;
                    return $"[VAR] {v}";
                }
                if (k == "event")
                {
                    return string.IsNullOrWhiteSpace(Layer)
                        ? $"[SW] {EventName}"
                        : $"[SW] {Layer}:{EventName}";
                }
                if (!string.IsNullOrWhiteSpace(TargetComponent) && !string.IsNullOrWhiteSpace(PortName))
                    return $"{TargetComponent}.{PortName}";
                return PortName ?? "";
            }
        }

        [JsonIgnore]
        public string ButtonLabel
        {
            get
            {
                string k = (Kind ?? "input").ToLowerInvariant();
                if (k == "global")
                {
                    string v = !string.IsNullOrWhiteSpace(PortName) ? PortName : EventName;
                    return $"{v}={Value:G}";
                }
                if (k == "event")
                    return string.IsNullOrWhiteSpace(EventName) ? "Event" : EventName;
                return $"{PortName}={Value:G}";
            }
        }

        public static EventScheduleEntry FromUnifiedTarget(
            string rawTarget,
            double value,
            double timeSeconds,
            bool enabled,
            bool liveButton)
        {
            string t = (rawTarget ?? "").Trim();
            if (t.StartsWith("[VAR]", StringComparison.OrdinalIgnoreCase))
            {
                string varName = t.Substring(5).Trim();
                return new EventScheduleEntry
                {
                    TimeSeconds = timeSeconds,
                    Kind = "global",
                    PortName = varName,
                    EventName = varName,
                    Value = value,
                    Enabled = enabled,
                    LiveButton = liveButton,
                };
            }
            if (t.StartsWith("[SW]", StringComparison.OrdinalIgnoreCase))
            {
                string rest = t.Substring(4).Trim();
                int colon = rest.IndexOf(':');
                string layer = colon > 0 ? rest.Substring(0, colon).Trim() : "";
                string ev = colon > 0 ? rest.Substring(colon + 1).Trim() : rest;
                return new EventScheduleEntry
                {
                    TimeSeconds = timeSeconds,
                    Kind = "event",
                    Layer = layer,
                    EventName = ev,
                    Value = value,
                    Enabled = enabled,
                    LiveButton = liveButton,
                };
            }
            int dot = t.IndexOf('.');
            if (dot > 0)
            {
                return new EventScheduleEntry
                {
                    TimeSeconds = timeSeconds,
                    Kind = "input",
                    TargetComponent = t.Substring(0, dot).Trim(),
                    PortName = t.Substring(dot + 1).Trim(),
                    Value = value,
                    Enabled = enabled,
                    LiveButton = liveButton,
                };
            }
            // Fallback: treat bare identifier with colon as SW event, else HW port
            int c2 = t.IndexOf(':');
            if (c2 > 0)
            {
                return new EventScheduleEntry
                {
                    TimeSeconds = timeSeconds,
                    Kind = "event",
                    Layer = t.Substring(0, c2).Trim(),
                    EventName = t.Substring(c2 + 1).Trim(),
                    Value = value,
                    Enabled = enabled,
                    LiveButton = liveButton,
                };
            }
            return new EventScheduleEntry
            {
                TimeSeconds = timeSeconds,
                Kind = "input",
                PortName = t,
                Value = value,
                Enabled = enabled,
                LiveButton = liveButton,
            };
        }

        public static string[] SuggestValuesForTarget(string unifiedTarget)
        {
            string s = (unifiedTarget ?? "").ToLowerInvariant();
            if (s.StartsWith("[sw]"))
                return new[] { "1" };
            if (s.Contains("pin") || s.Contains("irq") || s.Contains("enable") || s.Contains("bkin") || s.Contains("door") || s.Contains("switch"))
                return new[] { "0", "1" };
            if (s.Contains("duty") || s.Contains("command") || s.Contains("control"))
                return new[] { "0", "0.25", "0.5", "0.75", "1" };
            if (s.Contains("temp") || s.Contains("setpoint"))
                return new[] { "25", "100", "150", "180", "200" };
            if (s.Contains("mode") || s.Contains("stage"))
                return new[] { "0", "1", "2", "3" };
            return new[] { "0", "1", "0.5", "100" };
        }
    }

    /// <summary>
    /// Graphical timeline + unified 5-column editor for HW port / SW global / SW event schedules
    /// and Live Monitor buttons. Both Target and Value columns support prefix-match ComboBox editing.
    /// </summary>
    public sealed class EventScheduleForm : Form
    {
        private readonly DataGridView _grid;
        private readonly Panel _timelinePanel;
        private readonly double _tEnd;
        private readonly List<string> _targetCandidates;
        private int _dragRowIndex = -1;

        public List<EventScheduleEntry> ResultEntries { get; private set; }

        public EventScheduleForm(
            IEnumerable<EventScheduleEntry> initialEntries,
            IEnumerable<string> targetCandidates = null,
            double tEnd = 300.0)
        {
            _tEnd = tEnd > 0 ? tEnd : 300.0;
            _targetCandidates = BuildCandidateList(initialEntries, targetCandidates);

            Text = $"Simulation Event Schedule & Live Buttons (0 .. {_tEnd:G} s)";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(880, 540);
            MinimumSize = new Size(700, 420);
            ShowInTaskbar = false;

            ResultEntries = (initialEntries ?? Enumerable.Empty<EventScheduleEntry>())
                .Select(e => new EventScheduleEntry
                {
                    TimeSeconds = Math.Max(0.0, Math.Min(_tEnd, e.TimeSeconds)),
                    Kind = e.Kind ?? "input",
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
                Text = $"Timeline [0 .. {_tEnd:G} s]: Drag pins to adjust time, double-click to add. Select HW Port (Comp.port), SW Global ([VAR] name), or SW Event ([SW] Layer:Event).",
            };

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

            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Enabled", HeaderText = "On", FillWeight = 35 });
            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "LiveButton", HeaderText = "Live Btn", FillWeight = 55 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Time", HeaderText = "Time (s)", FillWeight = 65 });

            var colTarget = new DataGridViewComboBoxColumn
            {
                Name = "Target",
                HeaderText = "Event Source / Target (HW Port / [VAR] / [SW])",
                FillWeight = 260,
                FlatStyle = FlatStyle.Flat,
            };
            foreach (var c in _targetCandidates)
                colTarget.Items.Add(c);
            _grid.Columns.Add(colTarget);

            var colVal = new DataGridViewComboBoxColumn
            {
                Name = "Value",
                HeaderText = "Value",
                FillWeight = 85,
                FlatStyle = FlatStyle.Flat,
            };
            colVal.Items.AddRange("0", "1", "0.25", "0.5", "0.75", "25", "100", "150", "180", "200");
            _grid.Columns.Add(colVal);

            // Enable prefix-match editable ComboBox on both Target and Value columns
            _grid.EditingControlShowing += Grid_EditingControlShowing;
            _grid.CellValidating += Grid_CellValidating;
            _grid.DataError += (_, __) => { };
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
            var btnAdd = new Button { Text = "+ Add Row", Width = 100, Height = 26 };
            btnAdd.Click += (_, __) =>
            {
                string defTarget = _targetCandidates.FirstOrDefault() ?? "OvenMcuUnit.door_pin";
                AddRow(EventScheduleEntry.FromUnifiedTarget(defTarget, 1.0, Math.Round(_tEnd * 0.25, 2), true, true));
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
            var btnSample = new Button { Text = "Load Door Switch Sample", Width = 175, Height = 26 };
            btnSample.Click += (_, __) =>
            {
                _grid.Rows.Clear();
                string doorTarget = _targetCandidates.FirstOrDefault(c =>
                        c.IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0
                        && c.EndsWith(".value", StringComparison.OrdinalIgnoreCase))
                    ?? _targetCandidates.FirstOrDefault(c => c.EndsWith(".door_pin", StringComparison.OrdinalIgnoreCase))
                    ?? "Door Open Switch.value";
                AddRow(EventScheduleEntry.FromUnifiedTarget(doorTarget, 1.0, Math.Round(_tEnd * 0.25, 2), true, true));
                AddRow(EventScheduleEntry.FromUnifiedTarget(doorTarget, 0.0, Math.Round(_tEnd * 0.65, 2), true, true));
                _timelinePanel.Invalidate();
            };

            topBtns.Controls.AddRange(new Control[] { btnAdd, btnRemove, btnSample });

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

        private static List<string> BuildCandidateList(
            IEnumerable<EventScheduleEntry> initialEntries,
            IEnumerable<string> provided)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            void Add(string s)
            {
                if (!string.IsNullOrWhiteSpace(s) && set.Add(s.Trim()))
                    list.Add(s.Trim());
            }

            if (provided != null)
            {
                foreach (var p in provided) Add(p);
            }
            if (initialEntries != null)
            {
                foreach (var e in initialEntries) Add(e.UnifiedTarget);
            }
            if (list.Count == 0)
            {
                Add("OvenMcuUnit.door_pin");
                Add("OvenMcuUnit.heater_command");
                Add("[VAR] stage_mode");
                Add("[VAR] oven_target_temp");
                Add("[SW] DriverInput:DOOR_OPEN");
                Add("[SW] DriverInput:DOOR_CLOSE");
                Add("[SW] MwOven:OV_STOP");
            }
            return list;
        }

        private void Grid_EditingControlShowing(object sender, DataGridViewEditingControlShowingEventArgs e)
        {
            if (e.Control is ComboBox cb)
            {
                cb.DropDownStyle = ComboBoxStyle.DropDown;
                cb.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
                cb.AutoCompleteSource = AutoCompleteSource.ListItems;

                if (_grid.CurrentCell?.OwningColumn?.Name == "Value" && _grid.CurrentRow != null)
                {
                    string target = _grid.CurrentRow.Cells["Target"].Value?.ToString() ?? "";
                    var suggested = EventScheduleEntry.SuggestValuesForTarget(target);
                    string curText = cb.Text;
                    cb.Items.Clear();
                    foreach (var v in suggested) cb.Items.Add(v);
                    if (!string.IsNullOrEmpty(curText) && !cb.Items.Contains(curText))
                        cb.Items.Add(curText);
                    cb.Text = curText;
                }
            }
        }

        private void Grid_CellValidating(object sender, DataGridViewCellValidatingEventArgs e)
        {
            string colName = _grid.Columns[e.ColumnIndex].Name;
            string formatted = e.FormattedValue?.ToString()?.Trim() ?? "";
            if ((colName == "Target" || colName == "Value") && !string.IsNullOrEmpty(formatted))
            {
                var col = _grid.Columns[e.ColumnIndex] as DataGridViewComboBoxColumn;
                if (col != null && !col.Items.Contains(formatted))
                    col.Items.Add(formatted);
                _grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value = formatted;
            }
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
                    : ent.Kind == "global"
                        ? Color.DarkOrange
                        : ent.Kind == "event"
                            ? Color.RoyalBlue
                            : Color.SeaGreen;

                using var stemPen = new Pen(c, isSelected ? 2.2f : 1.4f);
                g.DrawLine(stemPen, x, pinY + 8, x, axisY);

                using var fill = new SolidBrush(c);
                g.FillEllipse(fill, x - 6, pinY - 6, 12, 12);
                if (isSelected)
                {
                    using var selPen = new Pen(Color.OrangeRed, 2f);
                    g.DrawEllipse(selPen, x - 8, pinY - 8, 16, 16);
                }

                string text = $"{ent.ButtonLabel} ({ent.TimeSeconds:G}s)";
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
            string defTarget = _targetCandidates.FirstOrDefault() ?? "OvenMcuUnit.door_pin";
            AddRow(EventScheduleEntry.FromUnifiedTarget(defTarget, 1.0, newT, true, true));
            _timelinePanel.Invalidate();
        }

        private void AddRow(EventScheduleEntry e)
        {
            string target = e.UnifiedTarget;
            string valStr = e.Value.ToString("G");
            var colTarget = (DataGridViewComboBoxColumn)_grid.Columns["Target"];
            if (!string.IsNullOrEmpty(target) && !colTarget.Items.Contains(target))
                colTarget.Items.Add(target);
            var colVal = (DataGridViewComboBoxColumn)_grid.Columns["Value"];
            if (!colVal.Items.Contains(valStr))
                colVal.Items.Add(valStr);

            _grid.Rows.Add(e.Enabled, e.LiveButton, e.TimeSeconds.ToString("G"), target, valStr);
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
                string target = row.Cells["Target"].Value?.ToString()?.Trim() ?? "";
                double.TryParse(row.Cells["Value"].Value?.ToString(), out double val);
                list.Add(EventScheduleEntry.FromUnifiedTarget(target, val, t, enabled, liveBtn));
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
