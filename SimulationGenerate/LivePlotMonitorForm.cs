// SimulationGenerate/LivePlotMonitorForm.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    /// <summary>
    /// Real-time GDI+ waveform monitor and progress window driven by `PSB_LIVE:` stdout telemetry
    /// from generated simulations (`PythonExecutor.LivePacketReceived`).
    /// Eliminates waiting for a long run to finish before seeing waveform behavior or stopping early.
    /// </summary>
    public sealed class LivePlotMonitorForm : Form
    {
        public sealed class LivePacket
        {
            public double Time { get; set; }
            public double TEnd { get; set; }
            public double Percent { get; set; }
            public bool Done { get; set; }
            public bool Aborted { get; set; }
            public Dictionary<string, double> Signals { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);
            public List<LiveEventMarker> Events { get; set; } = new List<LiveEventMarker>();
        }

        public sealed class LiveEventMarker
        {
            public double Time { get; set; }
            public string Kind { get; set; } = "irq";
            public string Label { get; set; } = "";
        }

        private sealed class DoubleBufferedPlotPanel : Panel
        {
            public DoubleBufferedPlotPanel()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
            }
        }

        private static readonly Color[] Palette = new[]
        {
            Color.FromArgb(214, 39, 40),
            Color.FromArgb(31, 119, 180),
            Color.FromArgb(44, 160, 44),
            Color.FromArgb(148, 103, 189),
            Color.FromArgb(255, 127, 14),
            Color.FromArgb(23, 190, 207),
            Color.FromArgb(188, 189, 34),
            Color.FromArgb(140, 86, 75),
        };

        private const int MaxStoredPoints = 2000;
        public const int MaxSignalsPerGraph = 4;

        private readonly object _dataLock = new object();
        private readonly List<double> _times = new List<double>();
        private readonly Dictionary<string, List<double>> _series = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        private readonly List<string> _signalOrder = new List<string>();
        private readonly Dictionary<string, double> _latestValues = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly List<LiveEventMarker> _eventMarkers = new List<LiveEventMarker>();
        private readonly Dictionary<string, int> _irqLabelCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly ListBox _lstEventLog;
        private readonly CheckBox _chkEventLog;
        private RectangleF _lastPlotRect = RectangleF.Empty;
        private float? _hoverMouseX;

        private double _lastTime;
        private double _tEnd = 1.0;
        private double _lastPct;
        private int _stride = 1;
        private int _sampleCounter;
        private DateTime _lastPaintUtc = DateTime.MinValue;
        private bool _isPaused;
        private bool _isClosing;

        private readonly Label _lblTimeProgress;
        private readonly ProgressBar _progressBar;
        private readonly Button _btnPauseResume;
        private readonly Button _btnStopEarly;
        private readonly Button _btnRestart;
        private readonly Button _btnSaveImage;
        private readonly CheckBox _chkStacked;
        private readonly Button _btnClose;
        private readonly DoubleBufferedPlotPanel _plotPanel;
        private readonly Label _lblFooterValues;
        private readonly string _outputDirectory;

        private int _maxPerGraph = MaxSignalsPerGraph;
        private bool _balanceGraphs;
        private bool _showGrid = true;
        private string _layoutMode = "multiaxis";
        private string _nonStackedLayout = "multiaxis";
        private bool _suppressStackedEvent;
        private readonly Dictionary<string, PlotSignalConfig> _signalMeta = new Dictionary<string, PlotSignalConfig>(StringComparer.OrdinalIgnoreCase);

        public event Action StopRequested;
        public event Action PauseRequested;
        public event Action ResumeRequested;
        private readonly FlowLayoutPanel _liveEventButtonsHost;
        private readonly ComboBox _cmbCustomLiveEvent;
        public event Action RestartRequested;
        public event Action<string, string> LiveEventRequested;
        public event Action<EventScheduleEntry> LiveEntryRequested;

        public int SeriesCount { get { lock (_dataLock) return _signalOrder.Count; } }
        public int PointCount { get { lock (_dataLock) return _times.Count; } }
        public double LastPercent { get { lock (_dataLock) return _lastPct; } }
        internal string CurrentLayoutMode => _layoutMode;
        internal int CurrentMaxPerGraph => _maxPerGraph;
        internal bool CurrentBalanceGraphs => _balanceGraphs;
        public bool StackedAxes
        {
            get => _chkStacked.Checked;
            set => _chkStacked.Checked = value;
        }

        public static List<List<int>> SplitGroups(int count, int maxPerGraph = MaxSignalsPerGraph, bool balance = false)
        {
            var groups = new List<List<int>>();
            if (count <= 0) return groups;
            var sizes = PlotSignalCatalog.ComputeSplitSizes(count, maxPerGraph, balance);
            int pos = 0;
            foreach (int len in sizes)
            {
                var g = new List<int>(len);
                for (int j = 0; j < len && pos < count; j++, pos++)
                    g.Add(pos);
                groups.Add(g);
            }
            return groups;
        }

        public void ApplyPlotConfig(PlotSettingsConfig settings, List<PlotSignalConfig> signals)
        {
            lock (_dataLock)
            {
                _signalMeta.Clear();
                if (signals != null)
                {
                    foreach (var sig in signals)
                    {
                        if (sig == null || string.IsNullOrWhiteSpace(sig.Name)) continue;
                        _signalMeta[sig.Name.Trim()] = sig.Clone();
                    }
                }
            }

            var cfg = (settings ?? new PlotSettingsConfig()).Clone();
            _layoutMode = cfg.Layout;
            if (cfg.Layout != "stacked")
                _nonStackedLayout = cfg.Layout;
            _maxPerGraph = cfg.MaxPerGraph;
            _balanceGraphs = cfg.BalanceGraphs;
            _showGrid = cfg.ShowGrid;

            _suppressStackedEvent = true;
            try
            {
                _chkStacked.Checked = cfg.Layout == "stacked";
            }
            finally
            {
                _suppressStackedEvent = false;
            }
            _plotPanel?.Invalidate();
        }

        public LivePlotMonitorForm(string titleSuffix = "", string outputDirectory = "")
        {
            _outputDirectory = outputDirectory ?? "";
            Text = string.IsNullOrWhiteSpace(titleSuffix)
                ? T("LivePlot.Title", "Live Simulation Monitor")
                : $"{T("LivePlot.Title", "Live Simulation Monitor")} - {titleSuffix}";
            StartPosition = FormStartPosition.CenterParent;
            var wa = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(1530, Math.Max(760, wa.Width - 40)), Math.Min(680, Math.Max(440, wa.Height - 40)));
            MinimumSize = new Size(760, 440);
            Font = new Font("Yu Gothic UI", 9F);

            var topBar = new TableLayoutPanel
            {
                Name = "tblLiveTopBar",
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 1,
                Padding = new Padding(10, 8, 10, 8),
                BackColor = Color.FromArgb(245, 247, 250),
            };
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            topBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblTimeProgress = new Label
            {
                Name = "lblLiveProgress",
                AutoSize = true,
                MinimumSize = new Size(160, 28),
                TextAlign = ContentAlignment.MiddleLeft,
                Anchor = AnchorStyles.Left,
                Font = new Font("Yu Gothic UI", 9.5F, FontStyle.Bold),
                Text = T("LivePlot.Starting", "Starting simulation..."),
            };

            _progressBar = new ProgressBar
            {
                Name = "pbLiveProgress",
                Dock = DockStyle.Fill,
                Margin = new Padding(10, 6, 10, 6),
                MinimumSize = new Size(20, 18),
                Minimum = 0,
                Maximum = 1000,
                Value = 0,
            };

            var rightControls = new FlowLayoutPanel
            {
                Name = "flpLiveRightControls",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0),
            };

            _btnClose = new Button
            {
                Name = "btnLiveClose",
                Text = T("LivePlot.BtnClose", "Close"),
                AutoSize = true,
                MinimumSize = new Size(74, 28),
                Margin = new Padding(4, 2, 0, 2),
            };
            _btnClose.Click += (_, __) => Close();

            _btnStopEarly = new Button
            {
                Name = "btnLiveStopEarly",
                Text = T("LivePlot.BtnStop", "Stop Early"),
                AutoSize = true,
                MinimumSize = new Size(88, 28),
                Margin = new Padding(4, 2, 4, 2),
                BackColor = Color.FromArgb(255, 236, 236),
            };
            _btnStopEarly.Click += (_, __) =>
            {
                _isPaused = false;
                _btnPauseResume.Enabled = false;
                _btnPauseResume.Text = T("LivePlot.BtnPause", "Pause");
                _btnStopEarly.Enabled = false;
                _lblTimeProgress.ForeColor = SystemColors.ControlText;
                _lblTimeProgress.Text = T("LivePlot.Stopping", "Stopping simulation...");
                StopRequested?.Invoke();
            };

            _btnPauseResume = new Button
            {
                Name = "btnLivePauseResume",
                Text = T("LivePlot.BtnPause", "Pause"),
                AutoSize = true,
                MinimumSize = new Size(84, 28),
                Margin = new Padding(4, 2, 4, 2),
            };
            _btnPauseResume.Click += (_, __) =>
            {
                if (!_isPaused)
                {
                    _isPaused = true;
                    _btnPauseResume.Text = T("LivePlot.BtnResume", "Resume");
                    _lblTimeProgress.ForeColor = Color.DarkOrange;
                    _lblTimeProgress.Text = $"Paused (t={_lastTime:F2}/{_tEnd:G} s)";
                    PauseRequested?.Invoke();
                }
                else
                {
                    _isPaused = false;
                    _btnPauseResume.Text = T("LivePlot.BtnPause", "Pause");
                    _lblTimeProgress.ForeColor = SystemColors.ControlText;
                    _lblTimeProgress.Text = T("LivePlot.Resuming", "Resuming...");
                    ResumeRequested?.Invoke();
                }
            };

            _btnRestart = new Button
            {
                Name = "btnLiveRestart",
                Text = T("LivePlot.BtnRestart", "Restart"),
                AutoSize = true,
                MinimumSize = new Size(82, 28),
                Margin = new Padding(4, 2, 4, 2),
                Enabled = false,
            };
            _btnRestart.Click += (_, __) =>
            {
                _btnRestart.Enabled = false;
                RestartRequested?.Invoke();
            };

            _btnSaveImage = new Button
            {
                Name = "btnLiveSavePng",
                Text = T("LivePlot.BtnSavePng", "Save PNG..."),
                AutoSize = true,
                MinimumSize = new Size(92, 28),
                Margin = new Padding(4, 2, 4, 2),
            };
            _btnSaveImage.Click += OnSaveImageClicked;

            _chkStacked = new CheckBox
            {
                Name = "chkLiveStacked",
                Text = T("LivePlot.ChkStacked", "Stacked (1/graph)"),
                AutoSize = true,
                Checked = false,
                Margin = new Padding(6, 7, 8, 2),
            };
            _chkStacked.CheckedChanged += (_, __) =>
            {
                if (!_suppressStackedEvent)
                {
                    _layoutMode = _chkStacked.Checked
                        ? "stacked"
                        : (string.IsNullOrEmpty(_nonStackedLayout) || _nonStackedLayout == "stacked" ? "multiaxis" : _nonStackedLayout);
                }
                _plotPanel?.Invalidate();
            };

            _chkEventLog = new CheckBox
            {
                Name = "chkLiveEventLog",
                Text = T("LivePlot.ChkEventLog", "IRQ Log"),
                AutoSize = true,
                Checked = true,
                Margin = new Padding(6, 7, 4, 2),
            };
            _chkEventLog.CheckedChanged += (_, __) =>
            {
                if (_lstEventLog != null)
                    _lstEventLog.Visible = _chkEventLog.Checked && _lstEventLog.Items.Count > 0;
            };

            rightControls.Controls.Add(_btnClose);
            rightControls.Controls.Add(_btnSaveImage);
            rightControls.Controls.Add(_btnRestart);
            rightControls.Controls.Add(_btnStopEarly);
            rightControls.Controls.Add(_btnPauseResume);
            rightControls.Controls.Add(_chkEventLog);
            rightControls.Controls.Add(_chkStacked);

            topBar.Controls.Add(_lblTimeProgress, 0, 0);
            topBar.Controls.Add(_progressBar, 1, 0);
            topBar.Controls.Add(rightControls, 2, 0);

            var liveEventBar = new FlowLayoutPanel
            {
                Name = "pnlLiveEventControls",
                Dock = DockStyle.Bottom,
                Height = 36,
                Padding = new Padding(8, 4, 8, 4),
                BackColor = Color.FromArgb(245, 248, 252),
                WrapContents = false,
            };
            liveEventBar.Controls.Add(new Label
            {
                Text = "Live Event:",
                AutoSize = true,
                Margin = new Padding(2, 6, 6, 0),
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            });
            _liveEventButtonsHost = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0),
                Padding = new Padding(0),
            };
            liveEventBar.Controls.Add(_liveEventButtonsHost);
            SetLiveEventButtons(null);

            _cmbCustomLiveEvent = new ComboBox
            {
                Name = "cmbCustomLiveEvent",
                Width = 200,
                DropDownStyle = ComboBoxStyle.DropDown,
                Margin = new Padding(10, 2, 4, 1),
            };
            if (System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.STA)
            {
                _cmbCustomLiveEvent.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
                _cmbCustomLiveEvent.AutoCompleteSource = AutoCompleteSource.ListItems;
            }
            _cmbCustomLiveEvent.Items.AddRange(new object[]
            {
                "Door Open Switch.value",
                "OvenMcuUnit.door_pin",
                "[VAR] stage_mode",
                "[SW] DriverInput:DOOR_OPEN",
                "[SW] DriverInput:DOOR_CLOSE",
                "[SW] MwOven:OV_STOP",
            });
            _cmbCustomLiveEvent.SelectedIndex = 0;

            var cmbCustomVal = new ComboBox
            {
                Name = "cmbCustomLiveValue",
                Width = 62,
                DropDownStyle = ComboBoxStyle.DropDown,
                Margin = new Padding(0, 2, 4, 1),
            };
            if (System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.STA)
            {
                cmbCustomVal.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
                cmbCustomVal.AutoCompleteSource = AutoCompleteSource.ListItems;
            }
            cmbCustomVal.Items.AddRange(new object[] { "0", "1", "0.5", "100", "180" });
            cmbCustomVal.Text = "1";

            _cmbCustomLiveEvent.SelectedIndexChanged += (_, __) =>
            {
                var vals = EventScheduleEntry.SuggestValuesForTarget(_cmbCustomLiveEvent.Text);
                cmbCustomVal.Items.Clear();
                foreach (var v in vals) cmbCustomVal.Items.Add(v);
                if (vals.Length > 0) cmbCustomVal.Text = vals[vals.Length - 1];
            };

            var btnSendCustom = new Button
            {
                Text = "Trigger",
                Width = 68,
                Height = 25,
                Margin = new Padding(0, 1, 4, 1),
                FlatStyle = FlatStyle.System,
            };
            btnSendCustom.Click += (_, __) =>
            {
                string raw = (_cmbCustomLiveEvent.Text ?? "").Trim();
                if (string.IsNullOrEmpty(raw)) return;
                double.TryParse(cmbCustomVal.Text, out double val);
                var entry = EventScheduleEntry.FromUnifiedTarget(raw, val, _lastTime, true, true);
                LiveEntryRequested?.Invoke(entry);
                if (entry.Kind == "event")
                    LiveEventRequested?.Invoke(entry.Layer, entry.EventName);
                _lblFooterValues.Text = $"Sent live: {entry.UnifiedTarget}={entry.Value:G} at t={_lastTime:F2} s";
            };
            liveEventBar.Controls.Add(_cmbCustomLiveEvent);
            liveEventBar.Controls.Add(cmbCustomVal);
            liveEventBar.Controls.Add(btnSendCustom);

            var footerBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 32,
                Padding = new Padding(10, 4, 10, 4),
                BackColor = Color.FromArgb(236, 240, 246),
            };
            _lblFooterValues = new Label
            {
                Name = "lblLiveValues",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Font = new Font("Consolas", 9F),
                Text = T("LivePlot.WaitingPackets", "Waiting for live telemetry packets..."),
            };
            footerBar.Controls.Add(_lblFooterValues);

            _plotPanel = new DoubleBufferedPlotPanel
            {
                Name = "pnlLivePlot",
                Dock = DockStyle.Fill,
                BackColor = Color.White,
            };
            _plotPanel.Paint += OnPaintWaveforms;
            _plotPanel.MouseMove += OnPlotMouseMove;
            _plotPanel.MouseLeave += (_, __) =>
            {
                if (_hoverMouseX.HasValue)
                {
                    _hoverMouseX = null;
                    _plotPanel.Invalidate();
                }
            };

            _lstEventLog = new ListBox
            {
                Name = "lstLiveIrqEvents",
                Dock = DockStyle.Bottom,
                Height = 84,
                Font = new Font("Consolas", 8.5F),
                Visible = true,
            };

            Controls.Add(_plotPanel);
            Controls.Add(_lstEventLog);
            Controls.Add(topBar);
            Controls.Add(liveEventBar);
            Controls.Add(footerBar);
        }

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            if (string.IsNullOrEmpty(s) || s == key || (s.StartsWith("[") && s.EndsWith("]")))
                return fallback;
            return s;
        }

        public void SetLiveEventButtons(IEnumerable<EventScheduleEntry> entries)
        {
            if (_liveEventButtonsHost == null || _liveEventButtonsHost.IsDisposed) return;
            _liveEventButtonsHost.Controls.Clear();

            var items = new List<EventScheduleEntry>();
            if (entries == null)
            {
                items.Add(new EventScheduleEntry { Kind = "event", Layer = "DriverInput", EventName = "DOOR_OPEN", LiveButton = true });
                items.Add(new EventScheduleEntry { Kind = "event", Layer = "DriverInput", EventName = "DOOR_CLOSE", LiveButton = true });
                items.Add(new EventScheduleEntry { Kind = "event", Layer = "MwOven", EventName = "OV_STOP", LiveButton = true });
            }
            else
            {
                var allEntries = entries.Where(e => e != null && !string.IsNullOrWhiteSpace(e.UnifiedTarget)).ToList();
                items = allEntries
                    .Where(e => e.LiveButton)
                    .GroupBy(e => $"{e.UnifiedTarget}={e.Value:G}", StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();

                if (_cmbCustomLiveEvent != null && !_cmbCustomLiveEvent.IsDisposed)
                {
                    foreach (var ent in allEntries)
                    {
                        string key = ent.UnifiedTarget;
                        if (!_cmbCustomLiveEvent.Items.Contains(key))
                            _cmbCustomLiveEvent.Items.Add(key);
                    }
                }
            }

            foreach (var it in items)
            {
                var captured = it;
                var btn = new Button
                {
                    Text = captured.ButtonLabel,
                    AutoSize = true,
                    Height = 25,
                    Margin = new Padding(2, 1, 4, 1),
                    FlatStyle = FlatStyle.System,
                };
                btn.Click += (_, __) =>
                {
                    LiveEntryRequested?.Invoke(captured);
                    if (captured.Kind == "event")
                        LiveEventRequested?.Invoke(captured.Layer ?? "", captured.EventName ?? "");
                    _lblFooterValues.Text = $"Sent live: {captured.UnifiedTarget}={captured.Value:G} at t={_lastTime:F2} s";
                };
                _liveEventButtonsHost.Controls.Add(btn);
            }
        }

        public static LivePacket ParsePacket(string jsonText)
        {
            if (string.IsNullOrWhiteSpace(jsonText)) return null;
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;
            var pkt = new LivePacket
            {
                Time = root.TryGetProperty("t", out var tEl) ? tEl.GetDouble() : 0.0,
                TEnd = root.TryGetProperty("t_end", out var teEl) ? teEl.GetDouble() : 1.0,
                Percent = root.TryGetProperty("pct", out var pEl) ? pEl.GetDouble() : 0.0,
                Done = root.TryGetProperty("done", out var dEl) && dEl.GetBoolean(),
                Aborted = root.TryGetProperty("aborted", out var aEl) && aEl.GetBoolean(),
            };
            if (root.TryGetProperty("signals", out var sigEl) && sigEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in sigEl.EnumerateObject())
                {
                    if (prop.Value.TryGetDouble(out var v))
                        pkt.Signals[prop.Name] = v;
                }
            }
            if (root.TryGetProperty("events", out var evEl) && evEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in evEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    double et = item.TryGetProperty("t", out var etEl) && etEl.TryGetDouble(out var d) ? d : pkt.Time;
                    string kind = item.TryGetProperty("kind", out var kEl) ? (kEl.GetString() ?? "irq") : "irq";
                    string label = item.TryGetProperty("label", out var lEl) ? (lEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(label))
                        pkt.Events.Add(new LiveEventMarker { Time = et, Kind = kind, Label = label });
                }
            }
            return pkt;
        }

        public bool PushLiveJson(string jsonText, bool refreshUi = true)
        {
            if (_isClosing || IsDisposed) return false;
            try
            {
                var pkt = ParsePacket(jsonText);
                if (pkt == null) return false;
                IngestPacket(pkt, refreshUi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void IngestPacket(LivePacket pkt, bool refreshUi)
        {
            lock (_dataLock)
            {
                _lastTime = pkt.Time;
                _tEnd = pkt.TEnd > 0 ? pkt.TEnd : _tEnd;
                _lastPct = Math.Max(0.0, Math.Min(100.0, pkt.Percent));

                foreach (var kvp in pkt.Signals)
                {
                    if (!_series.ContainsKey(kvp.Key))
                    {
                        _series[kvp.Key] = new List<double>();
                        _signalOrder.Add(kvp.Key);
                        // Pad existing timestamps cleanly if signal appeared later
                        while (_series[kvp.Key].Count < _times.Count)
                            _series[kvp.Key].Add(0.0);
                    }
                    _latestValues[kvp.Key] = kvp.Value;
                }

                if (!pkt.Done)
                {
                    _sampleCounter++;
                    if (_sampleCounter % _stride == 0 || _times.Count == 0)
                    {
                        _times.Add(pkt.Time);
                        foreach (var name in _signalOrder)
                            _series[name].Add(_latestValues.TryGetValue(name, out var v) ? v : 0.0);

                        if (_times.Count > MaxStoredPoints)
                        {
                            var keptT = new List<double>(_times.Count / 2 + 1);
                            for (int i = 0; i < _times.Count; i += 2) keptT.Add(_times[i]);
                            _times.Clear();
                            _times.AddRange(keptT);
                            foreach (var name in _signalOrder)
                            {
                                var src = _series[name];
                                var keptY = new List<double>(src.Count / 2 + 1);
                                for (int i = 0; i < src.Count; i += 2) keptY.Add(src[i]);
                                src.Clear();
                                src.AddRange(keptY);
                            }
                            _stride *= 2;
                        }
                    }
                }
                if (pkt.Events != null && pkt.Events.Count > 0)
                {
                    foreach (var ev in pkt.Events)
                    {
                        bool isState = string.Equals(ev.Kind, "state", StringComparison.OrdinalIgnoreCase);
                        if (!isState)
                        {
                            _irqLabelCounts.TryGetValue(ev.Label, out int cnt);
                            _irqLabelCounts[ev.Label] = cnt + 1;
                            // Avoid solid wall of markers from high-frequency periodic IRQs (e.g. 50ms ADC EOC)
                            if (cnt >= 3) continue;
                        }
                        if (_eventMarkers.Count < 200)
                            _eventMarkers.Add(ev);
                    }
                }
            }

            if (pkt.Events != null && pkt.Events.Count > 0 && IsHandleCreated && !_isClosing && !IsDisposed)
            {
                var batch = pkt.Events.ToList();
                Action appendLog = () =>
                {
                    if (_isClosing || IsDisposed || _lstEventLog == null) return;
                    if (!_lstEventLog.Visible && (_chkEventLog == null || _chkEventLog.Checked))
                        _lstEventLog.Visible = true;
                    foreach (var ev in batch)
                    {
                        if (_lstEventLog.Items.Count < 200)
                        {
                            string tag = string.Equals(ev.Kind, "state", StringComparison.OrdinalIgnoreCase) ? "STATE" : "IRQ  ";
                            _lstEventLog.Items.Add($"[t={ev.Time:F3}s] [{tag}] {ev.Label}");
                        }
                    }
                    if (_lstEventLog.Items.Count > 0)
                        _lstEventLog.TopIndex = _lstEventLog.Items.Count - 1;
                };
                if (InvokeRequired) BeginInvoke(appendLog);
                else appendLog();
            }

            if (refreshUi && IsHandleCreated && !_isClosing && !IsDisposed)
            {
                var now = DateTime.UtcNow;
                if (pkt.Done || (now - _lastPaintUtc).TotalMilliseconds >= 60)
                {
                    _lastPaintUtc = now;
                    UpdateControlsSnapshot(pkt.Done);
                    _plotPanel.Invalidate();
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _isClosing = true;
            base.OnFormClosing(e);
        }

        public void ResetMonitor()
        {
            lock (_dataLock)
            {
                _times.Clear();
                _series.Clear();
                _signalOrder.Clear();
                _latestValues.Clear();
                _eventMarkers.Clear();
                _irqLabelCounts.Clear();
                _lastTime = 0.0;
                _lastPct = 0.0;
                _stride = 1;
                _sampleCounter = 0;
            }
            if (IsHandleCreated && !_isClosing && !IsDisposed)
            {
                Action act = () =>
                {
                    if (_isClosing || IsDisposed) return;
                    _isPaused = false;
                    _progressBar.Value = 0;
                    _btnPauseResume.Enabled = true;
                    _btnPauseResume.Text = T("LivePlot.BtnPause", "Pause");
                    _btnStopEarly.Enabled = true;
                    _btnRestart.Enabled = false;
                    _lblTimeProgress.ForeColor = SystemColors.ControlText;
                    _lblTimeProgress.Text = T("LivePlot.Starting", "Starting simulation...");
                    _lblFooterValues.Text = T("LivePlot.WaitingPackets", "Waiting for live telemetry packets...");
                    if (_lstEventLog != null) { _lstEventLog.Items.Clear(); _lstEventLog.Visible = false; }
                    _plotPanel.Invalidate();
                };
                if (InvokeRequired) BeginInvoke(act);
                else act();
            }
        }

        public void MarkCompleted(bool success, int exitCode, string errorSummary = null)
        {
            if (_isClosing || IsDisposed) return;
            Action act = () =>
            {
                if (_isClosing || IsDisposed) return;
                _isPaused = false;
                _btnPauseResume.Enabled = false;
                _btnPauseResume.Text = T("LivePlot.BtnPause", "Pause");
                _btnStopEarly.Enabled = false;
                _btnRestart.Enabled = true;
                if (success)
                {
                    _progressBar.Value = 1000;
                    _lblTimeProgress.ForeColor = Color.DarkGreen;
                    _lblTimeProgress.Text = $"Completed (t={_lastTime:F2}/{_tEnd:G} s)";
                    if (!string.IsNullOrEmpty(_outputDirectory))
                    {
                        var autoPng = Path.Combine(_outputDirectory, "simulation_signals.png");
                        if (File.Exists(autoPng) && !_lblFooterValues.Text.Contains("simulation_signals.png"))
                            _lblFooterValues.Text += $"   |   PNG: {autoPng}";
                    }
                }
                else
                {
                    _lblTimeProgress.ForeColor = Color.Firebrick;
                    _lblTimeProgress.Text = $"Exited (code={exitCode}) at t={_lastTime:F2} s";
                    if (!string.IsNullOrWhiteSpace(errorSummary))
                    {
                        _lblFooterValues.ForeColor = Color.Firebrick;
                        _lblFooterValues.Text = $"ERROR: {errorSummary}";
                    }
                }
                _plotPanel.Invalidate();
            };
            if (InvokeRequired) BeginInvoke(act);
            else act();
        }

        private void OnSaveImageClicked(object sender, EventArgs e)
        {
            using var sfd = new SaveFileDialog
            {
                Title = T("LivePlot.BtnSavePng", "Save PNG..."),
                Filter = "PNG Image (*.png)|*.png",
                DefaultExt = "png",
                FileName = "simulation_signals_live.png",
            };
            if (!string.IsNullOrEmpty(_outputDirectory) && Directory.Exists(_outputDirectory))
                sfd.InitialDirectory = _outputDirectory;
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            if (SaveWaveformPng(sfd.FileName))
            {
                MessageBox.Show(this, sfd.FileName, T("LivePlot.BtnSavePng", "Save PNG..."),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        public bool SaveWaveformPng(string filePath, int width = 2400, int height = 1000)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            try
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using var bmp = new Bitmap(Math.Max(320, width), Math.Max(240, height));
                using var g = Graphics.FromImage(bmp);
                RenderWaveforms(g, new Rectangle(0, 0, bmp.Width, bmp.Height));
                bmp.Save(filePath, ImageFormat.Png);
                return File.Exists(filePath);
            }
            catch
            {
                return false;
            }
        }

        private void UpdateControlsSnapshot(bool done)
        {
            double t, tend, pct;
            string summary;
            lock (_dataLock)
            {
                t = _lastTime;
                tend = _tEnd;
                pct = _lastPct;
                summary = string.Join("   ", _signalOrder.Take(6).Select(k =>
                    $"{k}={(_latestValues.TryGetValue(k, out var v) ? v.ToString("G4", CultureInfo.InvariantCulture) : "0")}"));
                if (_signalOrder.Count > 6) summary += "  ...";
            }
            _progressBar.Value = Math.Max(0, Math.Min(1000, (int)Math.Round(pct * 10.0)));
            _lblTimeProgress.Text = done
                ? $"Completed (t={t:F2} / {tend:G} s)"
                : $"t={t:F2} / {tend:G} s ({pct:F1}%)";
            if (done) _btnStopEarly.Enabled = false;
            if (!string.IsNullOrEmpty(summary))
                _lblFooterValues.Text = summary;
        }

        private void OnPaintWaveforms(object sender, PaintEventArgs e)
        {
            RenderWaveforms(e.Graphics, _plotPanel.ClientRectangle);
        }

        private void RenderWaveforms(Graphics g, Rectangle area)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);

            List<double> timesCopy;
            List<(string name, List<double> ys)> seriesCopy = new List<(string, List<double>)>();
            double tEnd;
            lock (_dataLock)
            {
                if (_times.Count < 1 || _signalOrder.Count == 0)
                {
                    using var msgBrush = new SolidBrush(Color.Gray);
                    g.DrawString(T("LivePlot.NoDataYet", "Waiting for live simulation samples..."), Font, msgBrush, 20, 20);
                    return;
                }
                timesCopy = new List<double>(_times);
                tEnd = _tEnd;
                foreach (var name in _signalOrder)
                {
                    seriesCopy.Add((name, new List<double>(_series[name])));
                }
            }

            int w = Math.Max(100, area.Width - 20);
            int h = Math.Max(100, area.Height - 20);
            double xMax = Math.Max(tEnd, timesCopy[timesCopy.Count - 1]);
            if (xMax <= 1e-9) xMax = 1.0;

            using var gridPen = new Pen(Color.FromArgb(232, 236, 242), 1f) { DashStyle = DashStyle.Dash };
            using var borderPen = new Pen(Color.FromArgb(195, 205, 218), 1f);
            using var axisBrush = new SolidBrush(Color.FromArgb(70, 80, 95));

            if (_layoutMode == "stacked" || _chkStacked.Checked)
            {
                int n = seriesCopy.Count;
                float slotH = Math.Max(48f, (float)h / n);
                for (int idx = 0; idx < n; idx++)
                {
                    var (name, ys) = seriesCopy[idx];
                    Color col = ResolveSignalColor(name, idx);
                    RectangleF plotRect = new RectangleF(64f, 10f + idx * slotH + 18f, Math.Max(40f, w - 74f), Math.Max(20f, slotH - 28f));
                    DrawSingleSubplot(g, plotRect, name, timesCopy, ys, 0.0, xMax, col, gridPen, borderPen, axisBrush);
                }
            }
            else if (_layoutMode == "overlay")
            {
                RectangleF groupRect = new RectangleF(10f, 10f, area.Width - 20f, Math.Max(120f, h - 6f));
                DrawOverlayGroup(g, groupRect, seriesCopy, timesCopy, 0.0, xMax, gridPen, borderPen, axisBrush);
            }
            else
            {
                var groups = SplitGroups(seriesCopy.Count, _maxPerGraph, _balanceGraphs);
                float slotH = Math.Max(120f, (float)h / Math.Max(1, groups.Count));
                for (int gi = 0; gi < groups.Count; gi++)
                {
                    RectangleF groupRect = new RectangleF(10f, 10f + gi * slotH, area.Width - 20f, slotH - 6f);
                    DrawMultiAxisGroup(g, groupRect, groups[gi], seriesCopy, timesCopy, 0.0, xMax, gridPen, borderPen, axisBrush);
                }
            }
        }

        private Color ResolveSignalColor(string name, int fallbackIdx)
        {
            PlotSignalConfig meta = null;
            lock (_dataLock)
            {
                if (!string.IsNullOrEmpty(name))
                    _signalMeta.TryGetValue(name, out meta);
            }
            if (meta != null && !string.IsNullOrWhiteSpace(meta.Color))
            {
                try
                {
                    return ColorTranslator.FromHtml(meta.Color.Trim());
                }
                catch { }
            }
            return Palette[fallbackIdx % Palette.Length];
        }

        private void ResolveYBounds(string name, List<double> ys, out double yMin, out double yMax)
        {
            PlotSignalConfig meta = null;
            lock (_dataLock)
            {
                if (!string.IsNullOrEmpty(name))
                    _signalMeta.TryGetValue(name, out meta);
            }
            if (meta != null && meta.YMin.HasValue && meta.YMax.HasValue && meta.YMin.Value < meta.YMax.Value)
            {
                yMin = meta.YMin.Value;
                yMax = meta.YMax.Value;
                return;
            }
            yMin = ys.Min();
            yMax = ys.Max();
            double span = yMax - yMin;
            if (span < 1e-9) { yMin -= 0.5; yMax += 0.5; }
            else { yMin -= span * 0.08; yMax += span * 0.08; }
        }

        private void DrawOverlayGroup(
            Graphics g,
            RectangleF bounds,
            List<(string name, List<double> ys)> allSeries,
            List<double> xs,
            double xMin,
            double xMax,
            Pen gridPen,
            Pen borderPen,
            Brush axisBrush)
        {
            int count = allSeries.Count;
            if (count == 0) return;

            float leftMargin = 62f;
            float usableWidth = Math.Max(60f, bounds.Width - leftMargin - 16f);
            float bottomMargin = 18f;
            float legendH = 22f;

            RectangleF plotRect = new RectangleF(
                bounds.Left + leftMargin,
                bounds.Top + legendH,
                usableWidth,
                Math.Max(40f, bounds.Height - legendH - bottomMargin));

            double yMin = double.MaxValue;
            double yMax = double.MinValue;
            foreach (var (_, ys) in allSeries)
            {
                if (ys.Count == 0) continue;
                yMin = Math.Min(yMin, ys.Min());
                yMax = Math.Max(yMax, ys.Max());
            }
            if (yMin > yMax) { yMin = -0.5; yMax = 0.5; }
            double span = yMax - yMin;
            if (span < 1e-9) { yMin -= 0.5; yMax += 0.5; }
            else { yMin -= span * 0.08; yMax += span * 0.08; }

            g.DrawRectangle(borderPen, plotRect.X, plotRect.Y, plotRect.Width, plotRect.Height);
            if (_showGrid)
            {
                DrawGridLines(g, plotRect, yMin, yMax, gridPen, axisBrush);
            }
            else
            {
                g.DrawString(yMax.ToString("G3", CultureInfo.InvariantCulture), Font, axisBrush, 4f, plotRect.Top - 2f);
                g.DrawString(yMin.ToString("G3", CultureInfo.InvariantCulture), Font, axisBrush, 4f, plotRect.Bottom - 14f);
            }

            float legX = plotRect.Left;
            float legY = bounds.Top + 2f;
            for (int i = 0; i < count; i++)
            {
                var (name, ys) = allSeries[i];
                Color col = ResolveSignalColor(name, i);
                DrawPolyline(g, plotRect, xs, ys, xMin, xMax, yMin, yMax, col);
                double lastVal = ys.Count > 0 ? ys[ys.Count - 1] : 0.0;
                var lbl = $"{name} [{lastVal:G4}]";
                float lw = g.MeasureString(lbl, Font).Width;
                if (legX + lw + 20f <= plotRect.Right)
                {
                    using (var legPen = new Pen(col, 2.5f))
                        g.DrawLine(legPen, legX, legY + 7f, legX + 12f, legY + 7f);
                    using (var colBrush = new SolidBrush(col))
                        g.DrawString(lbl, Font, colBrush, legX + 14f, legY);
                    legX += lw + 24f;
                }
            }

            g.DrawString("0 s", Font, axisBrush, plotRect.Left, plotRect.Bottom + 2f);
            g.DrawString($"{xMax:G4} s", Font, axisBrush, Math.Max(plotRect.Left + 40f, plotRect.Right - 48f), plotRect.Bottom + 2f);
            DrawEventMarkers(g, plotRect, xMin, xMax);
        }

        private void OnPlotMouseMove(object sender, MouseEventArgs e)
        {
            if (_lastPlotRect.Width <= 1f || e.X < _lastPlotRect.Left || e.X > _lastPlotRect.Right)
            {
                if (_hoverMouseX.HasValue)
                {
                    _hoverMouseX = null;
                    _plotPanel.Invalidate();
                }
                return;
            }
            _hoverMouseX = e.X;
            double xMax;
            lock (_dataLock)
            {
                if (_times.Count == 0) return;
                xMax = Math.Max(_tEnd, _times[_times.Count - 1]);
            }
            if (xMax <= 1e-9) return;
            double tCursor = ((e.X - _lastPlotRect.Left) / _lastPlotRect.Width) * xMax;
            string readout = FormatCrosshairReadout(tCursor);
            if (!string.IsNullOrEmpty(readout) && _lblFooterValues != null)
                _lblFooterValues.Text = readout;
            _plotPanel.Invalidate();
        }

        internal string FormatCrosshairReadout(double tCursor)
        {
            lock (_dataLock)
            {
                if (_times.Count == 0 || _signalOrder.Count == 0) return "";
                int idx = _times.BinarySearch(tCursor);
                if (idx < 0) idx = ~idx;
                if (idx >= _times.Count) idx = _times.Count - 1;
                if (idx > 0 && Math.Abs(_times[idx - 1] - tCursor) < Math.Abs(_times[idx] - tCursor))
                    idx--;
                double actualT = _times[idx];
                var parts = new List<string> { $"[Cursor t={actualT:F3}s]" };
                foreach (var name in _signalOrder.Take(6))
                {
                    if (_series.TryGetValue(name, out var ys) && idx < ys.Count)
                        parts.Add($"{name}={ys[idx].ToString("G4", CultureInfo.InvariantCulture)}");
                }
                return string.Join("   ", parts);
            }
        }

        private void DrawEventMarkers(Graphics g, RectangleF rect, double xMin, double xMax)
        {
            if (xMax <= xMin) return;
            _lastPlotRect = rect;
            if (_hoverMouseX.HasValue && _hoverMouseX.Value >= rect.Left && _hoverMouseX.Value <= rect.Right)
            {
                using var crossPen = new Pen(Color.FromArgb(170, 60, 60, 60), 1.0f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
                g.DrawLine(crossPen, _hoverMouseX.Value, rect.Top, _hoverMouseX.Value, rect.Bottom);
            }
            List<LiveEventMarker> snapshot;
            lock (_dataLock)
            {
                if (_eventMarkers.Count == 0) return;
                snapshot = _eventMarkers.ToList();
            }

            using var irqPen = new Pen(Color.FromArgb(180, 220, 80, 20), 1.2f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            using var statePen = new Pen(Color.FromArgb(180, 20, 140, 110), 1.2f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
            using var irqBrush = new SolidBrush(Color.FromArgb(200, 190, 50, 10));
            using var stateBrush = new SolidBrush(Color.FromArgb(200, 15, 110, 85));

            float lastLabelX = -1000f;
            foreach (var ev in snapshot)
            {
                if (ev.Time < xMin || ev.Time > xMax) continue;
                float x = rect.Left + (float)((ev.Time - xMin) / (xMax - xMin)) * rect.Width;
                bool isState = string.Equals(ev.Kind, "state", StringComparison.OrdinalIgnoreCase);
                g.DrawLine(isState ? statePen : irqPen, x, rect.Top, x, rect.Bottom);
                if (x - lastLabelX >= 75f)
                {
                    string shortLabel = ev.Label.Length > 26 ? ev.Label.Substring(0, 26) + ".." : ev.Label;
                    g.DrawString(shortLabel, Font, isState ? stateBrush : irqBrush, x + 2f, rect.Top + (isState ? 14f : 2f));
                    lastLabelX = x;
                }
            }
        }

        private void DrawMultiAxisGroup(
            Graphics g,
            RectangleF bounds,
            List<int> indices,
            List<(string name, List<double> ys)> allSeries,
            List<double> xs,
            double xMin,
            double xMax,
            Pen gridPen,
            Pen borderPen,
            Brush axisBrush)
        {
            int count = indices.Count;
            if (count == 0) return;

            int nLeft = (count + 1) / 2;
            int nRight = count / 2;
            const float axisStep = 50f;
            float leftMargin = Math.Max(56f, nLeft * axisStep + 6f);
            float rightMargin = nRight > 0 ? (nRight * axisStep + 6f) : 14f;
            float usableWidth = Math.Max(60f, bounds.Width - leftMargin - rightMargin);

            var legLabels = new string[count];
            var legWidths = new float[count];
            int legendRows = 1;
            float simX = 0f;
            for (int j = 0; j < count; j++)
            {
                int sigIdx = indices[j];
                var (name, ys) = allSeries[sigIdx];
                double lastVal = ys[ys.Count - 1];
                legLabels[j] = $"{name} [{lastVal:G4}]";
                legWidths[j] = g.MeasureString(legLabels[j], Font).Width;
                if (simX > 0f && simX + legWidths[j] + 18f > usableWidth)
                {
                    legendRows++;
                    simX = 0f;
                }
                simX += legWidths[j] + 24f;
            }
            float legendH = legendRows * 17f + 6f;
            float bottomMargin = 18f;

            RectangleF plotRect = new RectangleF(
                bounds.Left + leftMargin,
                bounds.Top + legendH,
                usableWidth,
                Math.Max(40f, bounds.Height - legendH - bottomMargin));

            g.DrawRectangle(borderPen, plotRect.X, plotRect.Y, plotRect.Width, plotRect.Height);
            if (_showGrid)
            {
                for (int k = 1; k <= 3; k++)
                {
                    float py = plotRect.Top + plotRect.Height * k / 4f;
                    g.DrawLine(gridPen, plotRect.Left, py, plotRect.Right, py);
                }
                for (int k = 1; k <= 4; k++)
                {
                    float px = plotRect.Left + plotRect.Width * k / 5f;
                    g.DrawLine(gridPen, px, plotRect.Top, px, plotRect.Bottom);
                }
            }

            float legX = plotRect.Left;
            float legY = bounds.Top + 2f;
            float maxLegX = plotRect.Right;

            for (int j = 0; j < count; j++)
            {
                int sigIdx = indices[j];
                var (name, ys) = allSeries[sigIdx];
                Color col = ResolveSignalColor(name, sigIdx);

                ResolveYBounds(name, ys, out double yMin, out double yMax);

                DrawPolyline(g, plotRect, xs, ys, xMin, xMax, yMin, yMax, col);

                bool isLeft = (j % 2) == 0;
                int band = j / 2;
                float axisX = isLeft
                    ? (plotRect.Left - 2f - band * axisStep)
                    : (plotRect.Right + 2f + band * axisStep);
                float midY = plotRect.Top + plotRect.Height * 0.5f;

                using (var axisPen = new Pen(col, 1.4f))
                {
                    g.DrawLine(axisPen, axisX, plotRect.Top, axisX, plotRect.Bottom);
                    float tickDir = isLeft ? -4f : 4f;
                    g.DrawLine(axisPen, axisX, plotRect.Top, axisX + tickDir, plotRect.Top);
                    g.DrawLine(axisPen, axisX, midY, axisX + tickDir, midY);
                    g.DrawLine(axisPen, axisX, plotRect.Bottom, axisX + tickDir, plotRect.Bottom);
                }

                using (var colBrush = new SolidBrush(col))
                {
                    float textX = isLeft ? (axisX - axisStep + 4f) : (axisX + 4f);
                    string maxLbl = yMax.ToString("G3", CultureInfo.InvariantCulture);
                    string midLbl = (0.5 * (yMin + yMax)).ToString("G3", CultureInfo.InvariantCulture);
                    string minLbl = yMin.ToString("G3", CultureInfo.InvariantCulture);
                    g.DrawString(maxLbl, Font, colBrush, textX, plotRect.Top - 2f);
                    if (plotRect.Height >= 90f)
                        g.DrawString(midLbl, Font, colBrush, textX, midY - 7f);
                    g.DrawString(minLbl, Font, colBrush, textX, plotRect.Bottom - 13f);

                    if (legX > plotRect.Left && legX + legWidths[j] + 18f > maxLegX)
                    {
                        legX = plotRect.Left;
                        legY += 17f;
                    }
                    using (var legPen = new Pen(col, 2.5f))
                        g.DrawLine(legPen, legX, legY + 7f, legX + 12f, legY + 7f);
                    g.DrawString(legLabels[j], Font, colBrush, legX + 14f, legY);
                    legX += legWidths[j] + 24f;
                }
            }

            g.DrawString("0 s", Font, axisBrush, plotRect.Left, plotRect.Bottom + 2f);
            g.DrawString($"{xMax:G4} s", Font, axisBrush, Math.Max(plotRect.Left + 40f, plotRect.Right - 48f), plotRect.Bottom + 2f);
            DrawEventMarkers(g, plotRect, xMin, xMax);
        }

        private void DrawSingleSubplot(
            Graphics g, RectangleF rect, string title, List<double> xs, List<double> ys,
            double xMin, double xMax, Color color, Pen gridPen, Pen borderPen, Brush axisBrush)
        {
            ResolveYBounds(title, ys, out double yMin, out double yMax);

            g.DrawRectangle(borderPen, rect.X, rect.Y, rect.Width, rect.Height);
            if (_showGrid)
            {
                DrawGridLines(g, rect, yMin, yMax, gridPen, axisBrush);
            }
            else
            {
                g.DrawString(yMax.ToString("G3", CultureInfo.InvariantCulture), Font, axisBrush, 4f, rect.Top - 2f);
                g.DrawString(yMin.ToString("G3", CultureInfo.InvariantCulture), Font, axisBrush, 4f, rect.Bottom - 14f);
            }

            using var titleBrush = new SolidBrush(color);
            double lastVal = ys[ys.Count - 1];
            g.DrawString($"{title}  [{lastVal:G4}]", Font, titleBrush, rect.X, rect.Y - 16f);

            DrawPolyline(g, rect, xs, ys, xMin, xMax, yMin, yMax, color);
        }

        private void DrawGridLines(Graphics g, RectangleF rect, double yMin, double yMax, Pen gridPen, Brush axisBrush)
        {
            for (int k = 1; k <= 3; k++)
            {
                float py = rect.Top + rect.Height * k / 4f;
                g.DrawLine(gridPen, rect.Left, py, rect.Right, py);
            }
            for (int k = 1; k <= 4; k++)
            {
                float px = rect.Left + rect.Width * k / 5f;
                g.DrawLine(gridPen, px, rect.Top, px, rect.Bottom);
            }
            g.DrawString(yMax.ToString("G3", CultureInfo.InvariantCulture), Font, axisBrush, 4f, rect.Top - 2f);
            g.DrawString(yMin.ToString("G3", CultureInfo.InvariantCulture), Font, axisBrush, 4f, rect.Bottom - 14f);
        }

        private static void DrawPolyline(
            Graphics g, RectangleF rect, List<double> xs, List<double> ys,
            double xMin, double xMax, double yMin, double yMax, Color color)
        {
            int count = Math.Min(xs.Count, ys.Count);
            if (count < 2) return;
            double dx = Math.Max(1e-12, xMax - xMin);
            double dy = Math.Max(1e-12, yMax - yMin);
            var pts = new PointF[count];
            for (int i = 0; i < count; i++)
            {
                float px = (float)(rect.Left + ((xs[i] - xMin) / dx) * rect.Width);
                float py = (float)(rect.Bottom - ((ys[i] - yMin) / dy) * rect.Height);
                pts[i] = new PointF(px, Math.Max(rect.Top, Math.Min(rect.Bottom, py)));
            }
            using var pen = new Pen(color, 1.8f);
            g.DrawLines(pen, pts);
        }
    }
}
