using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using PowerSimBuilder.SimPartsManege;

namespace PowerSimBuilder.ComponentEdit
{
    /// <summary>
    /// Metadata for a single StaTable event discovered from a generated *_powersim.py file.
    /// </summary>
    public sealed class StaTableEventInfo
    {
        public string Name { get; set; } = "";
        public string Delivery { get; set; } = "queue";
    }

    /// <summary>
    /// Discovered StaTable layers and events for a ControllerBox.
    /// </summary>
    public sealed class StaTableIrqSchema
    {
        public string SourcePath { get; set; } = "";
        public Dictionary<string, List<StaTableEventInfo>> Layers { get; } =
            new Dictionary<string, List<StaTableEventInfo>>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Candidate peripheral IRQ output on the canvas that can be wired to a ControllerBox.
    /// </summary>
    public sealed class IrqSourceCandidate
    {
        public ComponentControl Component { get; set; }
        public string PortName { get; set; } = "";
        public string DisplayText => $"{Component?.InstanceName}.{PortName}";
        public override string ToString() => DisplayText;
    }

    /// <summary>
    /// Extracts StaTable layer/event definitions and canvas IRQ source candidates
    /// so users can wire peripheral interrupts to ControllerBox ISR events without typing raw syntax.
    /// </summary>
    public static class StaTableIrqCatalog
    {
        private static readonly Regex LayerNameRegex = new Regex(
            @"^\s*LAYER_NAME\s*=\s*[""']([^""']+)[""']",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex EventEntryRegex = new Regex(
            @"[""']([A-Za-z_][A-Za-z0-9_]*)[""']\s*:\s*\{([^}]*)\}",
            RegexOptions.Compiled);

        private static readonly Regex DeliveryRegex = new Regex(
            @"[""']delivery[""']\s*:\s*[""'](direct|queue)[""']",
            RegexOptions.Compiled);

        private static readonly Regex TransitionEventRegex = new Regex(
            @"\(\s*[""'][^""']+[""']\s*,\s*[""']([A-Za-z_][A-Za-z0-9_]*)[""']\s*,",
            RegexOptions.Compiled);

        public static StaTableIrqSchema ParsePythonSource(string pythonSource, string sourcePath = "")
        {
            var schema = new StaTableIrqSchema { SourcePath = sourcePath ?? "" };
            if (string.IsNullOrWhiteSpace(pythonSource))
                return schema;

            var layerMatches = LayerNameRegex.Matches(pythonSource);
            for (int i = 0; i < layerMatches.Count; i++)
            {
                string layerName = layerMatches[i].Groups[1].Value.Trim();
                if (string.IsNullOrEmpty(layerName)) continue;

                int startIdx = layerMatches[i].Index;
                int endIdx = (i + 1 < layerMatches.Count) ? layerMatches[i + 1].Index : pythonSource.Length;
                string block = pythonSource.Substring(startIdx, endIdx - startIdx);

                if (!schema.Layers.TryGetValue(layerName, out var events))
                {
                    events = new List<StaTableEventInfo>();
                    schema.Layers[layerName] = events;
                }

                var seen = new HashSet<string>(events.Select(e => e.Name), StringComparer.Ordinal);

                // Prefer EVENTS = { ... } dictionary because it includes delivery mode ("queue" / "direct")
                int eventsIdx = block.IndexOf("EVENTS", StringComparison.Ordinal);
                if (eventsIdx >= 0)
                {
                    int openBrace = block.IndexOf('{', eventsIdx);
                    if (openBrace >= 0)
                    {
                        int depth = 0;
                        int closeBrace = -1;
                        for (int k = openBrace; k < block.Length; k++)
                        {
                            if (block[k] == '{') depth++;
                            else if (block[k] == '}')
                            {
                                depth--;
                                if (depth == 0)
                                {
                                    closeBrace = k;
                                    break;
                                }
                            }
                        }

                        if (closeBrace > openBrace)
                        {
                            string eventsBody = block.Substring(openBrace + 1, closeBrace - openBrace - 1);
                            foreach (Match em in EventEntryRegex.Matches(eventsBody))
                            {
                                string evName = em.Groups[1].Value.Trim();
                                if (string.IsNullOrEmpty(evName) || !seen.Add(evName)) continue;
                                string delivery = "queue";
                                var dm = DeliveryRegex.Match(em.Groups[2].Value);
                                if (dm.Success)
                                    delivery = dm.Groups[1].Value;
                                events.Add(new StaTableEventInfo { Name = evName, Delivery = delivery });
                            }
                        }
                    }
                }

                // Fallback: extract any additional event names from TRANSITIONS = [...]
                int transIdx = block.IndexOf("TRANSITIONS", StringComparison.Ordinal);
                if (transIdx >= 0)
                {
                    int openBracket = block.IndexOf('[', transIdx);
                    int closeBracket = openBracket >= 0 ? block.IndexOf(']', openBracket) : -1;
                    if (openBracket >= 0 && closeBracket > openBracket)
                    {
                        string transBody = block.Substring(openBracket + 1, closeBracket - openBracket - 1);
                        foreach (Match tm in TransitionEventRegex.Matches(transBody))
                        {
                            string evName = tm.Groups[1].Value.Trim();
                            if (string.IsNullOrEmpty(evName) || !seen.Add(evName)) continue;
                            events.Add(new StaTableEventInfo { Name = evName, Delivery = "queue" });
                        }
                    }
                }
            }

            return schema;
        }

        public static string ResolveGeneratedPythonPath(ComponentControl controller)
        {
            var candidates = new List<string>();
            if (controller?.Parameters != null &&
                controller.Parameters.TryGetValue("generated_path", out var raw) &&
                raw != null)
            {
                string rawPath = raw.ToString().Trim();
                if (!string.IsNullOrEmpty(rawPath))
                {
                    candidates.Add(rawPath);
                    if (!Path.IsPathRooted(rawPath))
                    {
                        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), rawPath));
                        candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, rawPath));
                    }
                }
            }

            // Default fallback matching ControllerBox._load_runtime
            string[] defaults =
            {
                Path.Combine("generated", "CookingHeaterController_powersim.py"),
                Path.Combine("generated", "design_powersim.py"),
            };
            foreach (var rel in defaults)
            {
                candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), rel));
                candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, rel));
            }

            foreach (var c in candidates)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(c) && File.Exists(c))
                        return Path.GetFullPath(c);
                }
                catch
                {
                    // Ignore malformed path strings
                }
            }

            return "";
        }

        public static StaTableIrqSchema DiscoverFromController(ComponentControl controller)
        {
            string pyPath = ResolveGeneratedPythonPath(controller);
            StaTableIrqSchema schema;
            if (!string.IsNullOrEmpty(pyPath) && File.Exists(pyPath))
            {
                try
                {
                    schema = ParsePythonSource(File.ReadAllText(pyPath), pyPath);
                }
                catch
                {
                    schema = new StaTableIrqSchema();
                }
            }
            else
            {
                schema = new StaTableIrqSchema();
            }

            // Also ensure gate_layer and existing irq_bindings entries are included
            if (controller?.Parameters != null)
            {
                if (controller.Parameters.TryGetValue("gate_layer", out var glRaw) && glRaw != null)
                {
                    string gl = glRaw.ToString().Trim();
                    if (!string.IsNullOrEmpty(gl) && !schema.Layers.ContainsKey(gl))
                        schema.Layers[gl] = new List<StaTableEventInfo>();
                }

                if (controller.Parameters.TryGetValue("irq_bindings", out var bindRaw) && bindRaw != null)
                {
                    foreach (var entry in ParseIrqBindings(bindRaw.ToString()))
                    {
                        if (!schema.Layers.TryGetValue(entry.Layer, out var list))
                        {
                            list = new List<StaTableEventInfo>();
                            schema.Layers[entry.Layer] = list;
                        }
                        if (!list.Any(e => string.Equals(e.Name, entry.EventName, StringComparison.Ordinal)))
                        {
                            list.Add(new StaTableEventInfo { Name = entry.EventName, Delivery = entry.Mode });
                        }
                    }
                }
            }

            return schema;
        }

        public sealed class IrqBindingEntry
        {
            public string PortName { get; set; } = "";
            public string Layer { get; set; } = "";
            public string EventName { get; set; } = "";
            public string Mode { get; set; } = "queue";
            public string RawText => $"{PortName}->{Layer}:{EventName}:{Mode}";
            public override string ToString() => $"{PortName}  ->  {Layer} : {EventName}  ({Mode})";
        }

        public static List<IrqBindingEntry> ParseIrqBindings(string raw)
        {
            var result = new List<IrqBindingEntry>();
            if (string.IsNullOrWhiteSpace(raw))
                return result;

            var parts = raw.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in parts)
            {
                string item = p.Trim();
                int arrow = item.IndexOf("->", StringComparison.Ordinal);
                if (arrow <= 0) continue;
                string port = item.Substring(0, arrow).Trim();
                string rhs = item.Substring(arrow + 2).Trim();
                var rhsParts = rhs.Split(':');
                if (rhsParts.Length < 2) continue;
                string layer = rhsParts[0].Trim();
                string ev = rhsParts[1].Trim();
                string mode = rhsParts.Length >= 3 && !string.IsNullOrWhiteSpace(rhsParts[2])
                    ? rhsParts[2].Trim()
                    : "queue";
                if (!string.IsNullOrEmpty(port) && !string.IsNullOrEmpty(layer) && !string.IsNullOrEmpty(ev))
                {
                    result.Add(new IrqBindingEntry
                    {
                        PortName = port,
                        Layer = layer,
                        EventName = ev,
                        Mode = mode,
                    });
                }
            }
            return result;
        }

        public static List<IrqSourceCandidate> FindIrqSourceCandidates(CanvasManager canvasManager, ComponentControl excludeController = null)
        {
            var preferred = new List<IrqSourceCandidate>();
            var secondary = new List<IrqSourceCandidate>();
            if (canvasManager == null)
                return preferred;

            foreach (var comp in canvasManager.GetAllComponents())
            {
                if (comp == null || comp == excludeController || comp.Descriptor == null)
                    continue;
                if (string.Equals(comp.Descriptor.Type, "ControllerBox", StringComparison.Ordinal))
                    continue;

                var outputs = comp.Descriptor.OutputPorts ?? Array.Empty<string>();
                bool isMcuCategory = string.Equals(comp.Descriptor.Category, ComponentPalette.McuCategoryName, StringComparison.OrdinalIgnoreCase);

                foreach (var port in outputs)
                {
                    if (string.IsNullOrWhiteSpace(port)) continue;
                    bool looksLikeIrq =
                        port.IndexOf("irq", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        port.IndexOf("pulse", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        port.IndexOf("trgo", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (looksLikeIrq)
                    {
                        preferred.Add(new IrqSourceCandidate { Component = comp, PortName = port });
                    }
                    else if (isMcuCategory)
                    {
                        secondary.Add(new IrqSourceCandidate { Component = comp, PortName = port });
                    }
                }
            }

            preferred.AddRange(secondary);
            return preferred;
        }

        public static string SuggestIrqInputPortName(IrqSourceCandidate candidate)
        {
            if (candidate == null || string.IsNullOrWhiteSpace(candidate.PortName))
                return "irq_mcu";
            string p = candidate.PortName.Trim().ToLowerInvariant();
            if (p.StartsWith("irq_", StringComparison.Ordinal))
                return p;
            if (p.EndsWith("_irq", StringComparison.Ordinal))
                return "irq_" + p.Substring(0, p.Length - 4);
            return "irq_" + Regex.Replace(p, @"[^a-z0-9_]", "_");
        }
    }

    /// <summary>
    /// Interactive dialog opened from ControllerBox right-click menu ("Connect IRQ / ISR...")
    /// to wire existing peripheral IRQ outputs on the canvas directly to StaTable ISR events.
    /// </summary>
    public sealed class StaTableIrqConnectorForm : Form
    {
        private readonly CanvasManager _canvasManager;
        private readonly ComponentControl _controller;
        private readonly Action _openWizardCallback;
        private readonly StaTableIrqSchema _schema;

        private ListBox _lstBindings;
        private Button _btnRemoveBinding;
        private ComboBox _cmbIrqSource;
        private TextBox _txtIrqPort;
        private ComboBox _cmbIrqLayer;
        private ComboBox _cmbIrqEvent;
        private ComboBox _cmbIrqMode;
        private Label _lblStatus;
        private Button _btnConnect;
        private Button _btnOpenWizard;

        private static string T(string key, string fallback)
        {
            string val = I18n.T(key);
            return string.IsNullOrEmpty(val) || val == key ? fallback : val;
        }

        public StaTableIrqConnectorForm(
            CanvasManager canvasManager,
            ComponentControl controller,
            Action openWizardCallback = null,
            ComponentControl initialSourceComponent = null,
            string initialSourcePort = null)
        {
            _canvasManager = canvasManager ?? throw new ArgumentNullException(nameof(canvasManager));
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
            _openWizardCallback = openWizardCallback;
            _schema = StaTableIrqCatalog.DiscoverFromController(_controller);

            Text = T("IrqConnector.Title", "Connect Peripheral IRQ to StaTable ISR");
            Name = "StaTableIrqConnectorForm";
            Size = new Size(640, 500);
            MinimumSize = new Size(560, 440);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            Font = new Font("Yu Gothic UI", 9F);

            BuildUi();
            RefreshExistingBindings();
            PopulateSources(initialSourceComponent, initialSourcePort);
            PopulateLayers();
        }

        private void BuildUi()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(12),
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 40F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // Header
            string srcLabel = string.IsNullOrEmpty(_schema.SourcePath)
                ? T("IrqConnector.NoSourceFile", "(StaTable .py not found; you can still type Layer/Event manually)")
                : Path.GetFileName(_schema.SourcePath);
            var lblHeader = new Label
            {
                Text = $"{T("IrqConnector.Target", "Target ControllerBox:")} {_controller.InstanceName}   |   StaTable: {srcLabel}",
                Dock = DockStyle.Top,
                AutoSize = true,
                Font = new Font("Yu Gothic UI", 9.5F, FontStyle.Bold),
                Padding = new Padding(0, 0, 0, 6),
            };
            root.Controls.Add(lblHeader, 0, 0);

            // Existing IRQ bindings
            var grpExisting = new GroupBox
            {
                Text = T("IrqConnector.GrpExisting", "Current IRQ -> StaTable ISR Bindings"),
                Dock = DockStyle.Fill,
                Padding = new Padding(8),
            };
            var existingLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            existingLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            existingLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lstBindings = new ListBox
            {
                Name = "lstExistingIrqBindings",
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9F),
            };
            existingLayout.Controls.Add(_lstBindings, 0, 0);

            var existingBtnBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Margin = new Padding(0, 4, 0, 0),
            };
            _btnRemoveBinding = new Button
            {
                Name = "btnRemoveIrqBinding",
                Text = T("IrqConnector.BtnRemove", "Remove Selected"),
                AutoSize = true,
                MinimumSize = new Size(120, 26),
            };
            _btnRemoveBinding.Click += (_, __) => OnRemoveBindingClicked();
            existingBtnBar.Controls.Add(_btnRemoveBinding);
            existingLayout.Controls.Add(existingBtnBar, 0, 1);
            grpExisting.Controls.Add(existingLayout);
            root.Controls.Add(grpExisting, 0, 1);

            // Add new connection
            var grpNew = new GroupBox
            {
                Text = T("IrqConnector.GrpAdd", "Connect Peripheral IRQ Output -> ControllerBox ISR Event"),
                Dock = DockStyle.Fill,
                AutoSize = true,
                Padding = new Padding(10),
            };
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 5,
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 185F));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            _cmbIrqSource = new ComboBox { Name = "cmbConnectIrqSource", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbIrqSource.SelectedIndexChanged += (_, __) =>
            {
                if (_cmbIrqSource.SelectedItem is IrqSourceCandidate cand)
                    _txtIrqPort.Text = StaTableIrqCatalog.SuggestIrqInputPortName(cand);
            };

            _txtIrqPort = new TextBox { Name = "txtConnectIrqPort", Text = "irq_mcu", Dock = DockStyle.Fill };

            _cmbIrqLayer = new ComboBox { Name = "cmbConnectIrqLayer", DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
            _cmbIrqLayer.SelectedIndexChanged += (_, __) => PopulateEventsForSelectedLayer();
            _cmbIrqLayer.TextChanged += (_, __) => PopulateEventsForSelectedLayer();

            _cmbIrqEvent = new ComboBox { Name = "cmbConnectIrqEvent", DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
            _cmbIrqEvent.SelectedIndexChanged += (_, __) => ApplyDefaultDeliveryForSelectedEvent();

            _cmbIrqMode = new ComboBox { Name = "cmbConnectIrqMode", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            _cmbIrqMode.Items.AddRange(new object[] { "direct", "queue" });
            _cmbIrqMode.SelectedIndex = 0;

            AddRow(grid, 0, T("IrqConnector.Source", "Peripheral IRQ Output:"), _cmbIrqSource);
            AddRow(grid, 1, T("IrqConnector.Port", "ControllerBox Input Port:"), _txtIrqPort);
            AddRow(grid, 2, T("IrqConnector.Layer", "StaTable Layer:"), _cmbIrqLayer);
            AddRow(grid, 3, T("IrqConnector.Event", "StaTable Event (ISR):"), _cmbIrqEvent);
            AddRow(grid, 4, T("IrqConnector.Mode", "Dispatch Mode:"), _cmbIrqMode);

            grpNew.Controls.Add(grid);
            root.Controls.Add(grpNew, 0, 2);

            // Footer
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 8, 0, 0),
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _lblStatus = new Label
            {
                Name = "lblConnectIrqStatus",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.FromArgb(40, 80, 140),
            };
            footer.Controls.Add(_lblStatus, 0, 0);

            var btnBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
            };
            var btnClose = new Button
            {
                Text = T("Common.Close", "Close"),
                DialogResult = DialogResult.OK,
                AutoSize = true,
                MinimumSize = new Size(80, 30),
            };
            _btnConnect = new Button
            {
                Name = "btnConnectIrqBind",
                Text = T("IrqConnector.BtnConnect", "Connect && Bind IRQ"),
                UseMnemonic = false,
                AutoSize = true,
                MinimumSize = new Size(145, 30),
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
            };
            _btnConnect.Click += (_, __) => OnConnectClicked();

            _btnOpenWizard = new Button
            {
                Name = "btnOpenMcuWizardFromConnector",
                Text = T("IrqConnector.BtnWizard", "Peripheral Wizard..."),
                AutoSize = true,
                MinimumSize = new Size(135, 30),
                Visible = _openWizardCallback != null,
            };
            _btnOpenWizard.Click += (_, __) =>
            {
                DialogResult = DialogResult.Cancel;
                Close();
                _openWizardCallback?.Invoke();
            };

            btnBar.Controls.Add(btnClose);
            btnBar.Controls.Add(_btnConnect);
            btnBar.Controls.Add(_btnOpenWizard);
            footer.Controls.Add(btnBar, 1, 0);

            root.Controls.Add(footer, 0, 3);
            Controls.Add(root);
        }

        private static void AddRow(TableLayoutPanel grid, int row, string label, Control ctrl)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var lbl = new Label
            {
                Text = label,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 4, 8, 4),
            };
            ctrl.Margin = new Padding(0, 4, 0, 4);
            grid.Controls.Add(lbl, 0, row);
            grid.Controls.Add(ctrl, 1, row);
        }

        private void RefreshExistingBindings()
        {
            _lstBindings.Items.Clear();
            string raw = _controller.Parameters.TryGetValue("irq_bindings", out var v) ? (v?.ToString() ?? "") : "";
            foreach (var entry in StaTableIrqCatalog.ParseIrqBindings(raw))
                _lstBindings.Items.Add(entry);
            _btnRemoveBinding.Enabled = _lstBindings.Items.Count > 0;
        }

        private void PopulateSources(ComponentControl initialComp = null, string initialPort = null)
        {
            _cmbIrqSource.Items.Clear();
            var candidates = StaTableIrqCatalog.FindIrqSourceCandidates(_canvasManager, _controller);
            int preferredIdx = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                _cmbIrqSource.Items.Add(candidates[i]);
                if (initialComp != null && ReferenceEquals(candidates[i].Component, initialComp) &&
                    (string.IsNullOrEmpty(initialPort) || string.Equals(candidates[i].PortName, initialPort, StringComparison.Ordinal)))
                {
                    preferredIdx = i;
                }
            }

            if (_cmbIrqSource.Items.Count > 0)
            {
                _cmbIrqSource.SelectedIndex = preferredIdx;
            }
            else
            {
                _lblStatus.Text = T(
                    "IrqConnector.NoSourcesHint",
                    "No peripheral IRQ block on canvas yet. Place one from the MCU Peripherals tab or click Peripheral Wizard.");
            }
        }

        private void PopulateLayers()
        {
            _cmbIrqLayer.Items.Clear();
            foreach (var layer in _schema.Layers.Keys)
                _cmbIrqLayer.Items.Add(layer);

            if (_cmbIrqLayer.Items.Count > 0)
            {
                _cmbIrqLayer.SelectedIndex = 0;
            }
            else
            {
                _cmbIrqLayer.Text = "DriverInput";
                _cmbIrqEvent.Text = "ADC_DONE";
            }
        }

        private void PopulateEventsForSelectedLayer()
        {
            string layer = _cmbIrqLayer.Text?.Trim() ?? "";
            string prevEvent = _cmbIrqEvent.Text;
            _cmbIrqEvent.Items.Clear();
            if (_schema.Layers.TryGetValue(layer, out var events) && events.Count > 0)
            {
                foreach (var ev in events)
                    _cmbIrqEvent.Items.Add(ev.Name);

                int idx = _cmbIrqEvent.Items.IndexOf(prevEvent);
                _cmbIrqEvent.SelectedIndex = idx >= 0 ? idx : 0;
            }
        }

        private void ApplyDefaultDeliveryForSelectedEvent()
        {
            string layer = _cmbIrqLayer.Text?.Trim() ?? "";
            string evName = _cmbIrqEvent.Text?.Trim() ?? "";
            if (_schema.Layers.TryGetValue(layer, out var events))
            {
                var found = events.FirstOrDefault(e => string.Equals(e.Name, evName, StringComparison.Ordinal));
                if (found != null && _cmbIrqMode.Items.Contains(found.Delivery))
                    _cmbIrqMode.SelectedItem = found.Delivery;
            }
        }

        private void OnConnectClicked()
        {
            string portName = _txtIrqPort.Text?.Trim() ?? "";
            string layer = _cmbIrqLayer.Text?.Trim() ?? "";
            string evName = _cmbIrqEvent.Text?.Trim() ?? "";
            string mode = _cmbIrqMode.SelectedItem?.ToString() ?? "direct";

            if (!Regex.IsMatch(portName, @"^[A-Za-z_][A-Za-z0-9_]*$"))
            {
                _lblStatus.Text = T("IrqConnector.InvalidPort", "Input port name must be a valid identifier (e.g. irq_adc).");
                return;
            }
            if (string.IsNullOrEmpty(layer) || string.IsNullOrEmpty(evName))
            {
                _lblStatus.Text = T("IrqConnector.NeedLayerEvent", "Please select or enter both StaTable Layer and Event.");
                return;
            }

            McuInterruptAssistantForm.AppendIrqBindingToControllerBox(_controller, portName, layer, evName, mode);

            bool wired = false;
            string wiredDisplay = "";
            if (_cmbIrqSource.SelectedItem is IrqSourceCandidate cand && cand.Component != null)
            {
                _canvasManager.AddConnection(cand.Component, cand.PortName, _controller, portName);
                wired = true;
                wiredDisplay = cand.DisplayText;
            }

            RefreshExistingBindings();
            _lblStatus.Text = wired
                ? $"Connected {wiredDisplay} -> {_controller.InstanceName}.{portName} ({layer}:{evName}:{mode})"
                : $"Bound {_controller.InstanceName}.{portName} -> {layer}:{evName}:{mode}";
        }

        private void OnRemoveBindingClicked()
        {
            if (!(_lstBindings.SelectedItem is StaTableIrqCatalog.IrqBindingEntry selected))
                return;

            string raw = _controller.Parameters.TryGetValue("irq_bindings", out var v) ? (v?.ToString() ?? "") : "";
            var remaining = StaTableIrqCatalog.ParseIrqBindings(raw)
                .Where(e => !string.Equals(e.PortName, selected.PortName, StringComparison.Ordinal))
                .Select(e => e.RawText)
                .ToList();
            _controller.Parameters["irq_bindings"] = string.Join(", ", remaining);
            RefreshExistingBindings();
            _lblStatus.Text = $"Removed binding for {selected.PortName}.";
        }
    }
}
