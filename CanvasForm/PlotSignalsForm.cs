using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    public sealed class PlotSignalCandidate
    {
        public PlotSignalConfig Config { get; set; } = new PlotSignalConfig();
        public bool IsWired { get; set; }
    }

    /// <summary>
    /// Discovers plot signal candidates from Canvas components/connections,
    /// deduplicates branching outputs, and merges saved user selections.
    /// </summary>
    public static class PlotSignalCatalog
    {
        public static readonly string[] DefaultPalette = new[]
        {
            "#FF5733", "#33FF57", "#3357FF", "#F333FF", "#FF33F3",
            "#33FFF3", "#F3FF33", "#5733FF", "#FF8333", "#33FF83",
        };

        public static readonly string[] LineStyles = new[] { "-", "--", "-.", ":" };

        private static string MakeKey(string comp, string section, string port)
        {
            var sec = string.IsNullOrEmpty(section) ? "outputs" : section.ToLowerInvariant();
            return (comp ?? "").ToLowerInvariant() + "|" + sec + "|" + (port ?? "");
        }

        public static List<PlotSignalConfig> BuildAutoSignals(
            List<ComponentControl> componentInstances,
            List<Connection> connections,
            List<ComponentDescriptor> fallbackComponents = null)
        {
            var result = new List<PlotSignalConfig>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (connections != null && connections.Count > 0)
            {
                int colorIndex = 0;
                int lineStyleIndex = 0;
                foreach (var conn in connections)
                {
                    if (conn?.StartComponent == null || string.IsNullOrEmpty(conn.StartPort))
                        continue;

                    var compKey = (conn.StartComponent.InstanceName ?? "").ToLowerInvariant();
                    var port = conn.StartPort;
                    var key = MakeKey(compKey, "outputs", port);
                    if (!seen.Add(key))
                        continue; // deduplicate branching wires from same port

                    result.Add(new PlotSignalConfig
                    {
                        Name = $"{compKey}_{port}",
                        Component = compKey,
                        Port = port,
                        Section = "outputs",
                        Enabled = true,
                        Color = DefaultPalette[colorIndex % DefaultPalette.Length],
                        LineStyle = LineStyles[lineStyleIndex % LineStyles.Length],
                    });
                    colorIndex++;
                    if (colorIndex % 3 == 0) lineStyleIndex++;
                }
                return result;
            }

            if (componentInstances != null && componentInstances.Count > 0)
            {
                int idx = 0;
                foreach (var comp in componentInstances)
                {
                    if (comp == null || string.IsNullOrEmpty(comp.InstanceName)) continue;
                    var compKey = comp.InstanceName.ToLowerInvariant();
                    var firstOut = comp.Descriptor?.OutputPorts != null && comp.Descriptor.OutputPorts.Length > 0
                        ? comp.Descriptor.OutputPorts[0]
                        : "output";
                    var key = MakeKey(compKey, "outputs", firstOut);
                    if (!seen.Add(key)) continue;

                    result.Add(new PlotSignalConfig
                    {
                        Name = $"{compKey}_{firstOut}",
                        Component = compKey,
                        Port = firstOut,
                        Section = "outputs",
                        Enabled = true,
                        Color = DefaultPalette[idx % DefaultPalette.Length],
                        LineStyle = "-",
                    });
                    idx++;
                }
                return result;
            }

            if (fallbackComponents != null && fallbackComponents.Count > 0)
            {
                int idx = 0;
                foreach (var desc in fallbackComponents)
                {
                    if (desc == null || string.IsNullOrEmpty(desc.Name)) continue;
                    var compKey = desc.Name.ToLowerInvariant();
                    var firstOut = desc.OutputPorts != null && desc.OutputPorts.Length > 0
                        ? desc.OutputPorts[0]
                        : "output";
                    var key = MakeKey(compKey, "outputs", firstOut);
                    if (!seen.Add(key)) continue;

                    result.Add(new PlotSignalConfig
                    {
                        Name = $"{compKey}_{firstOut}",
                        Component = compKey,
                        Port = firstOut,
                        Section = "outputs",
                        Enabled = true,
                        Color = DefaultPalette[idx % DefaultPalette.Length],
                        LineStyle = "-",
                    });
                    idx++;
                }
            }

            return result;
        }

        public static List<PlotSignalCandidate> BuildSelectableCandidates(
            CanvasManager manager,
            List<PlotSignalConfig> existingSelection,
            bool includeInputs)
        {
            var candidates = new List<PlotSignalCandidate>();
            if (manager == null) return candidates;

            var wiredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var orderedConns = manager.Connections ?? new List<Connection>();
            foreach (var conn in orderedConns)
            {
                if (conn?.StartComponent != null && !string.IsNullOrEmpty(conn.StartPort))
                    wiredKeys.Add(MakeKey(conn.StartComponent.InstanceName, "outputs", conn.StartPort));
                if (conn?.EndComponent != null && !string.IsNullOrEmpty(conn.EndPort))
                    wiredKeys.Add(MakeKey(conn.EndComponent.InstanceName, "inputs", conn.EndPort));
            }

            var allPortsByKey = new Dictionary<string, PlotSignalCandidate>(StringComparer.OrdinalIgnoreCase);
            int colorIdx = 0;

            void RegisterCandidate(string compName, string section, string portName)
            {
                if (string.IsNullOrWhiteSpace(compName) || string.IsNullOrWhiteSpace(portName)) return;
                var compLower = compName.ToLowerInvariant();
                var key = MakeKey(compLower, section, portName);
                if (allPortsByKey.ContainsKey(key)) return;

                bool isWired = wiredKeys.Contains(key);
                var cfg = new PlotSignalConfig
                {
                    Name = $"{compLower}_{portName}",
                    Component = compLower,
                    Port = portName,
                    Section = section,
                    Enabled = isWired && string.Equals(section, "outputs", StringComparison.OrdinalIgnoreCase),
                    Color = DefaultPalette[colorIdx % DefaultPalette.Length],
                    LineStyle = "-",
                };
                colorIdx++;
                allPortsByKey[key] = new PlotSignalCandidate
                {
                    Config = cfg,
                    IsWired = isWired,
                };
            }

            // First register wired outputs in connection order (matching default BuildAutoSignals order)
            foreach (var conn in orderedConns)
            {
                if (conn?.StartComponent != null && !string.IsNullOrEmpty(conn.StartPort))
                    RegisterCandidate(conn.StartComponent.InstanceName, "outputs", conn.StartPort);
            }

            // Next register remaining output ports across all canvas components
            var comps = manager.GetAllComponents() ?? new List<ComponentControl>();
            foreach (var comp in comps)
            {
                if (comp == null || string.IsNullOrEmpty(comp.InstanceName)) continue;
                var outputs = comp.Descriptor?.OutputPorts;
                if (outputs != null)
                {
                    foreach (var p in outputs)
                        RegisterCandidate(comp.InstanceName, "outputs", p);
                }
            }

            // Optionally register input ports
            if (includeInputs)
            {
                foreach (var comp in comps)
                {
                    if (comp == null || string.IsNullOrEmpty(comp.InstanceName)) continue;
                    var inputs = comp.Descriptor?.InputPorts;
                    if (inputs != null)
                    {
                        foreach (var p in inputs)
                            RegisterCandidate(comp.InstanceName, "inputs", p);
                    }
                }
            }

            // If existingSelection is provided, preserve user's order and settings for matching ports
            var addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingSelection != null && existingSelection.Count > 0)
            {
                foreach (var sel in existingSelection)
                {
                    if (sel == null) continue;
                    var sec = string.IsNullOrEmpty(sel.Section) ? "outputs" : sel.Section;
                    if (!includeInputs && string.Equals(sec, "inputs", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var key = MakeKey(sel.Component, sec, sel.Port);
                    if (!allPortsByKey.ContainsKey(key)) continue;
                    if (!addedKeys.Add(key)) continue;

                    var cloned = sel.Clone();
                    candidates.Add(new PlotSignalCandidate
                    {
                        Config = cloned,
                        IsWired = wiredKeys.Contains(key),
                    });
                }
            }

            foreach (var kv in allPortsByKey)
            {
                if (addedKeys.Add(kv.Key))
                {
                    // If user already curated selection explicitly, leave newly discovered unwired/extra ports unchecked unless auto
                    if (existingSelection != null && !kv.Value.IsWired)
                        kv.Value.Config.Enabled = false;
                    candidates.Add(kv.Value);
                }
            }

            // Fallback when no connections exist on auto mode: check first output of each component
            if (existingSelection == null && wiredKeys.Count == 0 && candidates.Count > 0)
            {
                var seenComp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in candidates)
                {
                    if (string.Equals(c.Config.Section, "outputs", StringComparison.OrdinalIgnoreCase) &&
                        seenComp.Add(c.Config.Component))
                    {
                        c.Config.Enabled = true;
                    }
                }
            }

            return candidates;
        }

        private static readonly Regex SignalsBlockRegex = new Regex(
            @"(?<indent>[ \t]*)(['""]signals['""]\s*:\s*\[)(?<body>[\s\S]*?)(\r?\n[ \t]*\])",
            RegexOptions.Compiled);

        private static readonly Regex SignalDictLineRegex = new Regex(
            @"\{(?<body>[^\r\n{}]+)\}",
            RegexOptions.Compiled);

        private static string EscapePySingle(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'");
        }

        public static string FormatPlotSignalsBlock(List<PlotSignalConfig> signals, string nl = "\n")
        {
            var sb = new StringBuilder();
            sb.Append("    'signals': [").Append(nl);
            if (signals != null && signals.Count > 0)
            {
                foreach (var sig in signals)
                {
                    if (sig == null) continue;
                    var sigName = EscapePySingle(sig.Name);
                    var compName = EscapePySingle((sig.Component ?? "").ToLowerInvariant());
                    var portName = EscapePySingle(sig.Port);
                    var section = EscapePySingle(string.IsNullOrEmpty(sig.Section) ? "outputs" : sig.Section);
                    var enabled = sig.Enabled ? "True" : "False";
                    var color = EscapePySingle(string.IsNullOrEmpty(sig.Color) ? "#FF5733" : sig.Color);
                    var lineStyle = EscapePySingle(string.IsNullOrEmpty(sig.LineStyle) ? "-" : sig.LineStyle);
                    sb.Append($"        {{'name': '{sigName}', 'component': '{compName}', 'port': '{portName}', 'section': '{section}', 'enabled': {enabled}, 'color': '{color}', 'line_style': '{lineStyle}'}},")
                      .Append(nl);
                }
            }
            else
            {
                sb.Append("        # no signals selected").Append(nl);
            }
            sb.Append("    ]");
            return sb.ToString();
        }

        public static string ReplacePlotSignalsInScript(string scriptText, List<PlotSignalConfig> signals)
        {
            if (string.IsNullOrEmpty(scriptText)) return scriptText;
            var nl = scriptText.Contains("\r\n") ? "\r\n" : "\n";
            var m = SignalsBlockRegex.Match(scriptText);
            if (!m.Success) return scriptText;

            var replacement = FormatPlotSignalsBlock(signals, nl);
            return scriptText.Substring(0, m.Index) + replacement + scriptText.Substring(m.Index + m.Length);
        }

        public static List<PlotSignalConfig> ParsePlotSignalsFromScript(string scriptText)
        {
            if (string.IsNullOrEmpty(scriptText)) return null;
            var m = SignalsBlockRegex.Match(scriptText);
            if (!m.Success) return null;

            var body = m.Groups["body"].Value;
            var list = new List<PlotSignalConfig>();
            foreach (Match dm in SignalDictLineRegex.Matches(body))
            {
                var entry = dm.Groups["body"].Value;
                string GetStr(string key, string fallback = "")
                {
                    var km = Regex.Match(entry, $@"['""]{key}['""]\s*:\s*(['""])((?:\\.|(?!\1).)*)\1");
                    return km.Success ? km.Groups[2].Value.Replace("\\'", "'").Replace("\\\\", "\\") : fallback;
                }
                bool GetBool(string key, bool fallback = true)
                {
                    var bm = Regex.Match(entry, $@"['""]{key}['""]\s*:\s*(True|False)", RegexOptions.IgnoreCase);
                    return bm.Success ? string.Equals(bm.Groups[1].Value, "True", StringComparison.OrdinalIgnoreCase) : fallback;
                }

                var comp = GetStr("component");
                var port = GetStr("port");
                if (string.IsNullOrEmpty(comp) || string.IsNullOrEmpty(port)) continue;

                list.Add(new PlotSignalConfig
                {
                    Name = GetStr("name", $"{comp}_{port}"),
                    Component = comp,
                    Port = port,
                    Section = GetStr("section", "outputs"),
                    Enabled = GetBool("enabled", true),
                    Color = GetStr("color", "#FF5733"),
                    LineStyle = GetStr("line_style", "-"),
                });
            }
            return list.Count > 0 ? list : null;
        }
    }

    /// <summary>
    /// Dialog for choosing which component signals are plotted, their display
    /// order (4 signals per graph), labels, colors, and line styles.
    /// </summary>
    public sealed class PlotSignalsForm : Form
    {
        private readonly CanvasManager _manager;
        private readonly Label _lblHint;
        private readonly TextBox _txtSearch;
        private readonly CheckBox _chkIncludeInputs;
        private readonly DataGridView _grid;
        private readonly Label _lblSummary;
        private readonly Button _btnMoveUp;
        private readonly Button _btnMoveDown;
        private readonly Button _btnWiredOnly;
        private readonly Button _btnAllOutputs;
        private readonly Button _btnClearAll;
        private readonly Button _btnAutoReset;
        private readonly Button _btnOk;
        private readonly Button _btnCancel;

        private List<PlotSignalCandidate> _items = new List<PlotSignalCandidate>();
        private bool _populating;

        public List<PlotSignalConfig> ResultSignals { get; private set; }
        public bool ResetToAuto { get; private set; }

        public PlotSignalsForm(CanvasManager manager, List<PlotSignalConfig> currentSelection)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));

            bool startWithInputs = currentSelection != null &&
                currentSelection.Any(s => s != null && string.Equals(s.Section, "inputs", StringComparison.OrdinalIgnoreCase));

            Text = T("PlotSignals.Title", "Select Plot Signals");
            ClientSize = new Size(984, 560);
            MinimumSize = new Size(820, 440);
            StartPosition = FormStartPosition.CenterParent;
            int cw = ClientSize.Width;

            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Size = new Size(cw, 64),
                Padding = new Padding(10, 8, 10, 4),
            };
            _lblHint = new Label
            {
                Location = new Point(10, 8),
                Size = new Size(cw - 20, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Text = T("PlotSignals.Hint", "Check signals to plot. Checked signals are grouped in sets of 4 per graph in order (#1-4 = Graph 1, #5-8 = Graph 2)."),
            };
            var lblFilter = new Label
            {
                Location = new Point(10, 35),
                AutoSize = true,
                Text = T("PlotSignals.FilterLabel", "Filter:"),
            };
            _txtSearch = new TextBox
            {
                Location = new Point(62, 32),
                Size = new Size(240, 23),
                PlaceholderText = T("PlotSignals.FilterPlaceholder", "Component, port, or label..."),
            };
            _txtSearch.TextChanged += (_, __) => PopulateGrid();

            _chkIncludeInputs = new CheckBox
            {
                Location = new Point(320, 34),
                AutoSize = true,
                Checked = startWithInputs,
                Text = T("PlotSignals.IncludeInputs", "Include Input Ports"),
            };
            _chkIncludeInputs.CheckedChanged += (_, __) => RebuildFromCanvasKeepingEdits();

            topPanel.Controls.AddRange(new Control[] { _lblHint, lblFilter, _txtSearch, _chkIncludeInputs });

            _grid = new DataGridView
            {
                Name = "gridSignals",
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                RowHeadersVisible = false,
                EditMode = DataGridViewEditMode.EditOnEnter,
                BackgroundColor = SystemColors.Window,
            };

            var colEnabled = new DataGridViewCheckBoxColumn
            {
                Name = "colEnabled",
                HeaderText = T("PlotSignals.ColPlot", "Plot"),
                Width = 48,
            };
            var colGroup = new DataGridViewTextBoxColumn
            {
                Name = "colGroup",
                HeaderText = T("PlotSignals.ColGroup", "Graph #"),
                ReadOnly = true,
                Width = 78,
            };
            var colComp = new DataGridViewTextBoxColumn
            {
                Name = "colComp",
                HeaderText = T("PlotSignals.ColComponent", "Component"),
                ReadOnly = true,
                Width = 130,
            };
            var colPort = new DataGridViewTextBoxColumn
            {
                Name = "colPort",
                HeaderText = T("PlotSignals.ColPort", "Port"),
                ReadOnly = true,
                Width = 145,
            };
            var colSection = new DataGridViewTextBoxColumn
            {
                Name = "colSection",
                HeaderText = T("PlotSignals.ColKind", "Kind"),
                ReadOnly = true,
                Width = 70,
            };
            var colWired = new DataGridViewTextBoxColumn
            {
                Name = "colWired",
                HeaderText = T("PlotSignals.ColWiring", "Wiring"),
                ReadOnly = true,
                Width = 72,
            };
            var colLabel = new DataGridViewTextBoxColumn
            {
                Name = "colLabel",
                HeaderText = T("PlotSignals.ColLabel", "Signal Label"),
                MinimumWidth = 100,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            };
            var colColor = new DataGridViewButtonColumn
            {
                Name = "colColor",
                HeaderText = T("PlotSignals.ColColor", "Color"),
                Width = 76,
                FlatStyle = FlatStyle.Flat,
            };
            var colStyle = new DataGridViewComboBoxColumn
            {
                Name = "colStyle",
                HeaderText = T("PlotSignals.ColStyle", "Style"),
                Width = 68,
            };
            colStyle.Items.AddRange("-", "--", "-.", ":");

            _grid.Columns.AddRange(new DataGridViewColumn[]
            {
                colEnabled, colGroup, colComp, colPort, colSection, colWired, colLabel, colColor, colStyle
            });
            _grid.CurrentCellDirtyStateChanged += (_, __) =>
            {
                if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell)
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.CellContentClick += (_, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0 &&
                    _grid.Columns[e.ColumnIndex].Name == "colEnabled" &&
                    _grid.IsCurrentCellDirty)
                {
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
                }
            };
            _grid.CellValueChanged += Grid_CellValueChanged;
            _grid.CellClick += Grid_CellClick;

            var rightPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                Width = 155,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(8, 10, 8, 8),
            };
            _btnMoveUp = new Button { Text = T("PlotSignals.BtnMoveUp", "Move Up"), Width = 135, Height = 28 };
            _btnMoveDown = new Button { Text = T("PlotSignals.BtnMoveDown", "Move Down"), Width = 135, Height = 28 };
            _btnWiredOnly = new Button { Text = T("PlotSignals.BtnWiredOnly", "Wired Only"), Width = 135, Height = 28 };
            _btnAllOutputs = new Button { Text = T("PlotSignals.BtnAllOutputs", "All Outputs"), Width = 135, Height = 28 };
            _btnClearAll = new Button { Text = T("PlotSignals.BtnClearAll", "Clear All"), Width = 135, Height = 28 };
            _btnAutoReset = new Button { Text = T("PlotSignals.BtnResetAuto", "Reset to Auto"), Width = 135, Height = 28 };

            _btnMoveUp.Click += (_, __) => MoveSelected(-1);
            _btnMoveDown.Click += (_, __) => MoveSelected(+1);
            _btnWiredOnly.Click += (_, __) => ApplyBulkSelection(wiredOnly: true, enableAllOutputs: false);
            _btnAllOutputs.Click += (_, __) => ApplyBulkSelection(wiredOnly: false, enableAllOutputs: true);
            _btnClearAll.Click += (_, __) => ApplyBulkSelection(wiredOnly: false, enableAllOutputs: false);
            _btnAutoReset.Click += (_, __) =>
            {
                ResetToAuto = true;
                ResultSignals = null;
                DialogResult = DialogResult.OK;
                Close();
            };

            rightPanel.Controls.AddRange(new Control[]
            {
                _btnMoveUp, _btnMoveDown,
                new Label { Height = 8, Width = 135 },
                _btnWiredOnly, _btnAllOutputs, _btnClearAll,
                new Label { Height = 8, Width = 135 },
                _btnAutoReset,
            });

            var bottomPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Size = new Size(cw, 46),
                Padding = new Padding(10, 8, 10, 8),
            };
            _lblSummary = new Label
            {
                Name = "lblPlotSignalsSummary",
                Location = new Point(10, 14),
                Size = new Size(cw - 224, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            _btnOk = new Button
            {
                Name = "btnPlotSignalsOk",
                AccessibleName = "btnPlotSignalsOk",
                Text = T("Common.BtnOk", "OK"),
                Width = 90,
                Height = 28,
                Location = new Point(cw - 202, 9),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };
            _btnOk.Click += (_, __) =>
            {
                SyncGridValuesToItems();
                ResetToAuto = false;
                ResultSignals = _items.Select(i => i.Config.Clone()).ToList();
                DialogResult = DialogResult.OK;
                Close();
            };
            _btnCancel = new Button
            {
                Name = "btnPlotSignalsCancel",
                AccessibleName = "btnPlotSignalsCancel",
                Text = T("Common.BtnCancel", "Cancel"),
                Width = 90,
                Height = 28,
                Location = new Point(cw - 102, 9),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                DialogResult = DialogResult.Cancel,
            };
            bottomPanel.Controls.AddRange(new Control[] { _lblSummary, _btnOk, _btnCancel });
            AcceptButton = _btnOk;
            CancelButton = _btnCancel;

            Controls.Add(_grid);
            Controls.Add(rightPanel);
            Controls.Add(topPanel);
            Controls.Add(bottomPanel);

            _items = PlotSignalCatalog.BuildSelectableCandidates(_manager, currentSelection, startWithInputs);
            PopulateGrid();
        }

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            return string.IsNullOrEmpty(s) || s == key || (s.StartsWith("[") && s.EndsWith("]")) ? fallback : s;
        }

        private void RebuildFromCanvasKeepingEdits()
        {
            var snapshot = _items.Select(i => i.Config.Clone()).ToList();
            _items = PlotSignalCatalog.BuildSelectableCandidates(_manager, snapshot, _chkIncludeInputs.Checked);
            PopulateGrid();
        }

        private void PopulateGrid()
        {
            _populating = true;
            try
            {
                _grid.Rows.Clear();
                var query = (_txtSearch.Text ?? "").Trim();
                int enabledOrder = 0;

                foreach (var item in _items)
                {
                    var cfg = item.Config;
                    string groupText = "";
                    if (cfg.Enabled)
                    {
                        enabledOrder++;
                        int g = ((enabledOrder - 1) / LivePlotMonitorForm.MaxSignalsPerGraph) + 1;
                        groupText = $"#{enabledOrder} (G{g})";
                    }

                    if (!string.IsNullOrEmpty(query))
                    {
                        bool match =
                            (cfg.Component ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (cfg.Port ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (cfg.Name ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!match) continue;
                    }

                    int rowIdx = _grid.Rows.Add(
                        cfg.Enabled,
                        groupText,
                        cfg.Component,
                        cfg.Port,
                        cfg.Section,
                        item.IsWired ? T("PlotSignals.Wired", "Wired") : T("PlotSignals.Unwired", "Unwired"),
                        cfg.Name,
                        cfg.Color,
                        string.IsNullOrEmpty(cfg.LineStyle) ? "-" : cfg.LineStyle);

                    var row = _grid.Rows[rowIdx];
                    row.Tag = item;
                    ApplyColorCellStyle(row, cfg.Color);
                }

                UpdateSummary();
            }
            finally
            {
                _populating = false;
            }
        }

        private void UpdateGroupLabels()
        {
            _populating = true;
            try
            {
                var orderMap = new Dictionary<PlotSignalCandidate, string>();
                int enabledOrder = 0;
                foreach (var item in _items)
                {
                    if (item.Config.Enabled)
                    {
                        enabledOrder++;
                        int g = ((enabledOrder - 1) / LivePlotMonitorForm.MaxSignalsPerGraph) + 1;
                        orderMap[item] = $"#{enabledOrder} (G{g})";
                    }
                    else
                    {
                        orderMap[item] = "";
                    }
                }
                foreach (DataGridViewRow row in _grid.Rows)
                {
                    if (row.Tag is PlotSignalCandidate cand && orderMap.TryGetValue(cand, out var text))
                        row.Cells["colGroup"].Value = text;
                }
                UpdateSummary();
            }
            finally
            {
                _populating = false;
            }
        }

        private void UpdateSummary()
        {
            int selectedCount = _items.Count(i => i.Config.Enabled);
            int graphCount = selectedCount == 0
                ? 0
                : ((selectedCount - 1) / LivePlotMonitorForm.MaxSignalsPerGraph) + 1;
            _lblSummary.Text = string.Format(
                CultureInfo.InvariantCulture,
                T("PlotSignals.Summary", "Selected: {0} / {1} signals ({2} graph(s))"),
                selectedCount, _items.Count, graphCount);
        }

        private void Grid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_populating || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var row = _grid.Rows[e.RowIndex];
            if (!(row.Tag is PlotSignalCandidate cand)) return;

            var colName = _grid.Columns[e.ColumnIndex].Name;
            if (colName == "colEnabled")
            {
                cand.Config.Enabled = Convert.ToBoolean(row.Cells["colEnabled"].Value ?? false);
                UpdateGroupLabels();
            }
            else if (colName == "colLabel")
            {
                var label = Convert.ToString(row.Cells["colLabel"].Value) ?? "";
                cand.Config.Name = string.IsNullOrWhiteSpace(label)
                    ? $"{cand.Config.Component}_{cand.Config.Port}"
                    : label.Trim();
            }
            else if (colName == "colStyle")
            {
                cand.Config.LineStyle = Convert.ToString(row.Cells["colStyle"].Value) ?? "-";
            }
        }

        private void Grid_CellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (_grid.Columns[e.ColumnIndex].Name != "colColor") return;

            var row = _grid.Rows[e.RowIndex];
            if (!(row.Tag is PlotSignalCandidate cand)) return;

            using var dlg = new ColorDialog { Color = ParseHexColor(cand.Config.Color, Color.OrangeRed) };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            var hex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
            cand.Config.Color = hex;
            row.Cells["colColor"].Value = hex;
            ApplyColorCellStyle(row, hex);
        }

        private void SyncGridValuesToItems()
        {
            try
            {
                if (_grid.IsCurrentCellDirty)
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
                _grid.EndEdit();
            }
            catch { }

            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (!(row.Tag is PlotSignalCandidate cand)) continue;
                cand.Config.Enabled = Convert.ToBoolean(row.Cells["colEnabled"].Value ?? false);
                var label = Convert.ToString(row.Cells["colLabel"].Value) ?? "";
                cand.Config.Name = string.IsNullOrWhiteSpace(label)
                    ? $"{cand.Config.Component}_{cand.Config.Port}"
                    : label.Trim();
                cand.Config.LineStyle = Convert.ToString(row.Cells["colStyle"].Value) ?? "-";
            }
        }

        private void MoveSelected(int delta)
        {
            if (_grid.SelectedRows.Count == 0) return;
            if (!(_grid.SelectedRows[0].Tag is PlotSignalCandidate cand)) return;

            int idx = _items.IndexOf(cand);
            int target = idx + delta;
            if (idx < 0 || target < 0 || target >= _items.Count) return;

            _items.RemoveAt(idx);
            _items.Insert(target, cand);
            PopulateGrid();

            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (ReferenceEquals(row.Tag, cand))
                {
                    row.Selected = true;
                    _grid.FirstDisplayedScrollingRowIndex = Math.Max(0, row.Index - 2);
                    break;
                }
            }
        }

        private void ApplyBulkSelection(bool wiredOnly, bool enableAllOutputs)
        {
            foreach (var item in _items)
            {
                if (wiredOnly)
                {
                    item.Config.Enabled = item.IsWired &&
                        string.Equals(item.Config.Section, "outputs", StringComparison.OrdinalIgnoreCase);
                }
                else if (enableAllOutputs)
                {
                    item.Config.Enabled =
                        string.Equals(item.Config.Section, "outputs", StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    item.Config.Enabled = false;
                }
            }
            PopulateGrid();
        }

        private static Color ParseHexColor(string hex, Color fallback)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                    return ColorTranslator.FromHtml(hex.Trim());
            }
            catch { }
            return fallback;
        }

        private static void ApplyColorCellStyle(DataGridViewRow row, string hex)
        {
            var c = ParseHexColor(hex, Color.OrangeRed);
            var cell = row.Cells["colColor"];
            cell.Style.BackColor = c;
            double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
            cell.Style.ForeColor = lum > 0.55 ? Color.Black : Color.White;
        }
    }
}
