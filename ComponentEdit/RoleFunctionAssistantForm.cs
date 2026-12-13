// ComponentEdit/RoleFunctionAssistantForm.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PowerSimBuilder.ComponentEdit
{
    /// <summary>
    /// Interactive authoring assistant for StaTable role functions (# STABLE_USER_CODE_START..END).
    /// Supports relocated/missing XML & C source resolution, C stub vs implemented detection,
    /// offline heuristic synthesis, pasted C snippet conversion, batch stub scaffolding,
    /// and optional Gemini API generation via tools/role_function_assistant.py.
    /// </summary>
    public sealed class RoleFunctionAssistantForm : Form
    {
        public sealed class RoleFunctionItem
        {
            public string Layer { get; set; } = "";
            public string Func { get; set; } = "";
            public string Status { get; set; } = "stub";
            public string Description { get; set; } = "";
            public string CurrentBody { get; set; } = "";
            public string CStatus { get; set; } = "missing_in_c";
            public string CReason { get; set; } = "";
            public string CFile { get; set; } = "";
            public int CLine { get; set; }
            public string CBody { get; set; } = "";
            public string CandidatePython { get; set; } = "";
            public List<string> CalledBy { get; set; } = new List<string>();
        }

        private static readonly Regex MarkerStartRe = new Regex(
            @"^\s*#\s*STABLE_USER_CODE_START:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\s*$",
            RegexOptions.Compiled);

        private static readonly Regex MarkerEndRe = new Regex(
            @"^\s*#\s*STABLE_USER_CODE_END:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\s*$",
            RegexOptions.Compiled);

        private readonly Func<string> _codeProvider;
        private readonly string _codeFilePath;
        private readonly string _repoRoot;

        private readonly CheckBox _chkStubsOnly;
        private readonly CheckBox _chkUseTempWindow;
        private readonly TextBox _txtSearchRole;
        private readonly ComboBox _cmbLayerFilter;
        private readonly Label _lblProgress;
        private readonly Label _lblXmlStatus;
        private readonly Button _btnLocateXml;
        private readonly Label _lblCStatus;
        private readonly Button _btnLocateC;
        private readonly ListView _lvFunctions;
        private readonly ListBox _lbGlobals;
        private readonly Label _lblSelected;
        private readonly Label _lblDescription;
        private readonly Label _lblCalledBy;
        private readonly TextBox _txtTestInputs;
        private readonly Button _btnTestBody;
        private readonly Button _btnRolePack;
        private readonly ComboBox _cmbMode;
        private readonly TextBox _txtHint;
        private readonly TextBox _txtPreview;
        private readonly Label _lblStatus;
        private readonly Button _btnGenerate;
        private readonly Button _btnConvertFromC;
        private readonly Button _btnBatchStubs;
        private readonly Button _btnOpenTempSingle;
        private readonly Button _btnApply;

        private List<RoleFunctionItem> _allItems = new List<RoleFunctionItem>();
        private List<string> _globals = new List<string>();
        private string _initialLayer;
        private string _initialFunc;
        private string _overrideXmlPath = "";
        private string _overrideCDir = "";
        private string _xmlResolvedStatus = "missing";
        private string _cResolvedStatus = "missing";
        private Dictionary<string, string> _varMetaTooltips = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly bool _initialPromptImportC;

        public event Action<string, string, string> ApplyBodyRequested;

        public string XmlResolvedStatus => _xmlResolvedStatus;
        public string CResolvedStatus => _cResolvedStatus;
        public IReadOnlyList<RoleFunctionItem> Items => _allItems;

        public RoleFunctionAssistantForm(
            Func<string> codeProvider,
            string codeFilePath,
            string initialLayer = "",
            string initialFunc = "",
            bool initialPromptImportC = false)
        {
            _codeProvider = codeProvider ?? (() => "");
            _codeFilePath = codeFilePath ?? "";
            _initialLayer = initialLayer ?? "";
            _initialFunc = initialFunc ?? "";
            _initialPromptImportC = initialPromptImportC;
            _repoRoot = LocateRepoRoot();

            Text = T("RoleAssist.Title", "Role Function Assistant (StaTable)");
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1080, 690);
            MinimumSize = new Size(860, 540);
            ShowInTaskbar = false;
            Font = new Font("Yu Gothic UI", 9F);

            var topBar = new Panel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(10, 6, 10, 6) };
            _chkStubsOnly = new CheckBox
            {
                Text = T("RoleAssist.StubsOnly", "Show unimplemented stubs only"),
                AutoSize = true,
                Dock = DockStyle.Left,
                Padding = new Padding(0, 4, 0, 0),
                Checked = false,
            };
            _chkStubsOnly.CheckedChanged += (_, __) => PopulateFunctionList();

            var chkGap = new Panel { Dock = DockStyle.Left, Width = 14 };
            _chkUseTempWindow = new CheckBox
            {
                Name = "chkUseTempWindow",
                Text = T("RoleAssist.UseTempWindow", "Temp Window on Auto-Convert"),
                AutoSize = true,
                Dock = DockStyle.Left,
                Padding = new Padding(0, 4, 0, 0),
                Checked = true,
            };

            _btnConvertFromC = new Button
            {
                Name = "btnConvertFromC",
                Text = T("RoleAssist.BtnConvertFromC", "Convert from C..."),
                Width = 150,
                Dock = DockStyle.Right,
            };
            _btnConvertFromC.Click += async (_, __) => await RunBatchConvertCAsync(promptIfMissing: true);

            var topBtnGap0 = new Panel { Dock = DockStyle.Right, Width = 8 };
            _btnRolePack = new Button
            {
                Name = "btnRolePack",
                Text = T("RoleAssist.BtnRolePack", "Role Pack..."),
                Width = 104,
                Dock = DockStyle.Right,
            };
            var packMenu = new ContextMenuStrip();
            packMenu.Items.Add(T("RoleAssist.MenuExportPack", "Export .psbrole.json..."), null, (_, __) => RunExportRolePack());
            packMenu.Items.Add(T("RoleAssist.MenuImportPack", "Import .psbrole.json (Temp Window)..."), null, (_, __) => RunImportRolePack());
            _btnRolePack.Click += (_, __) => packMenu.Show(_btnRolePack, new Point(0, _btnRolePack.Height));

            var topBtnGap = new Panel { Dock = DockStyle.Right, Width = 8 };
            _btnBatchStubs = new Button
            {
                Name = "btnBatchStubs",
                Text = T("RoleAssist.BtnBatchStubs", "Auto-Fill Core Stubs..."),
                Width = 175,
                Dock = DockStyle.Right,
            };
            _btnBatchStubs.Click += async (_, __) => await RunBatchDraftAsync();

            topBar.Controls.Add(_chkUseTempWindow);
            topBar.Controls.Add(chkGap);
            topBar.Controls.Add(_chkStubsOnly);
            topBar.Controls.Add(_btnRolePack);
            topBar.Controls.Add(topBtnGap0);
            topBar.Controls.Add(_btnConvertFromC);
            topBar.Controls.Add(topBtnGap);
            topBar.Controls.Add(_btnBatchStubs);

            // Source Location Status Bar (XML & C Sources — handles moved / missing files)
            var sourceBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 32,
                Padding = new Padding(10, 3, 10, 3),
                BackColor = Color.FromArgb(245, 247, 250),
            };
            _lblXmlStatus = new Label
            {
                Name = "lblXmlSourceStatus",
                Text = "XML: checking...",
                Width = 285,
                Dock = DockStyle.Left,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
            };
            _btnLocateXml = new Button
            {
                Name = "btnLocateXml",
                Text = T("RoleAssist.BtnLocateXml", "Locate XML..."),
                Width = 104,
                Dock = DockStyle.Left,
            };
            _btnLocateXml.Click += (_, __) => LocateXmlSource();

            var srcGap = new Panel { Dock = DockStyle.Left, Width = 14 };

            _lblCStatus = new Label
            {
                Name = "lblCSourceStatus",
                Text = "C Src: checking...",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
            };
            _btnLocateC = new Button
            {
                Name = "btnLocateC",
                Text = T("RoleAssist.BtnLocateCDir", "Locate C Folder..."),
                Width = 132,
                Dock = DockStyle.Right,
            };
            _btnLocateC.Click += (_, __) => LocateCSourceFolder();

            // WinForms dock order for Left/Fill/Right cleanly
            sourceBar.Controls.Add(_lblCStatus);
            sourceBar.Controls.Add(_btnLocateC);
            sourceBar.Controls.Add(srcGap);
            sourceBar.Controls.Add(_btnLocateXml);
            sourceBar.Controls.Add(_lblXmlStatus);

            var splitMain = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Size = new Size(1060, 560),
                SplitterDistance = 425,
                FixedPanel = FixedPanel.Panel1,
            };
            Shown += (_, __) => { try { splitMain.SplitterDistance = 425; } catch { } };

            _lvFunctions = new ListView
            {
                Name = "lvRoleFunctions",
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false,
                HideSelection = false,
            };
            _lvFunctions.Columns.Add("Function", 168);
            _lvFunctions.Columns.Add("Layer", 88);
            _lvFunctions.Columns.Add("Py", 56);
            _lvFunctions.Columns.Add("C", 66);
            _lvFunctions.SelectedIndexChanged += (_, __) => OnFunctionSelected();
            var filterBar = new Panel { Dock = DockStyle.Top, Height = 30, Padding = new Padding(4, 3, 4, 3) };
            _cmbLayerFilter = new ComboBox
            {
                Name = "cmbLayerFilter",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 128,
                Dock = DockStyle.Right,
            };
            _cmbLayerFilter.Items.Add("(All Layers)");
            _cmbLayerFilter.SelectedIndex = 0;
            _cmbLayerFilter.SelectedIndexChanged += (_, __) => PopulateFunctionList();

            var filterGap = new Panel { Dock = DockStyle.Right, Width = 6 };
            _txtSearchRole = new TextBox
            {
                Name = "txtSearchRole",
                Dock = DockStyle.Fill,
                PlaceholderText = "Filter function / desc...",
            };
            _txtSearchRole.TextChanged += (_, __) => PopulateFunctionList();
            filterBar.Controls.Add(_txtSearchRole);
            filterBar.Controls.Add(filterGap);
            filterBar.Controls.Add(_cmbLayerFilter);

            _lblProgress = new Label
            {
                Name = "lblRoleProgress",
                Dock = DockStyle.Bottom,
                Height = 22,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(6, 0, 6, 0),
                ForeColor = Color.DimGray,
                BackColor = Color.FromArgb(245, 247, 250),
                Text = "Py: 0/0",
            };
            splitMain.Panel1.Controls.Add(_lvFunctions);
            splitMain.Panel1.Controls.Add(_lblProgress);
            splitMain.Panel1.Controls.Add(filterBar);

            var rightPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(8),
            };
            rightPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            rightPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
            rightPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));
            rightPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rightPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

            // Row 0: Selected function & description
            var headerPanel = new Panel { Dock = DockStyle.Fill };
            _lblSelected = new Label
            {
                Text = "Select a role function on the left.",
                Font = new Font("Yu Gothic UI", 10F, FontStyle.Bold),
                Location = new Point(0, 0),
                AutoSize = true,
            };
            _lblDescription = new Label
            {
                Text = "",
                ForeColor = Color.DimGray,
                Location = new Point(0, 24),
                Width = 640,
                Height = 22,
                AutoEllipsis = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            _lblCalledBy = new Label
            {
                Text = "",
                ForeColor = Color.DarkSlateGray,
                Location = new Point(0, 46),
                Width = 640,
                Height = 20,
                AutoEllipsis = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            headerPanel.Controls.Add(_lblSelected);
            headerPanel.Controls.Add(_lblDescription);
            headerPanel.Controls.Add(_lblCalledBy);
            rightPanel.Controls.Add(headerPanel, 0, 0);

            // Row 1: Available globals (double click to insert into hint)
            var globGroup = new GroupBox
            {
                Text = T("RoleAssist.GlobalsGroup", "GLOBAL_VARIABLES (double-click to insert into Hint)"),
                Dock = DockStyle.Fill,
                Padding = new Padding(6),
            };
            _lbGlobals = new ListBox
            {
                Name = "lbGlobals",
                Dock = DockStyle.Fill,
                MultiColumn = true,
                ColumnWidth = 170,
            };
            _lbGlobals.SelectedIndexChanged += (_, __) =>
            {
                if (_lbGlobals.SelectedItem is string v && _varMetaTooltips.TryGetValue(v, out var metaDesc))
                    _lblStatus.Text = metaDesc;
            };
            _lbGlobals.DoubleClick += (_, __) =>
            {
                if (_lbGlobals.SelectedItem is string v && !string.IsNullOrEmpty(v))
                {
                    _txtHint.Paste(v);
                    _txtHint.Focus();
                }
            };
            globGroup.Controls.Add(_lbGlobals);
            rightPanel.Controls.Add(globGroup, 0, 1);

            // Row 2: Hint / C snippet + Mode + Generate button (dock-based so never clipped)
            var hintPanel = new Panel { Dock = DockStyle.Fill };
            var lblHint = new Label
            {
                Text = T("RoleAssist.HintLabel", "Specification (JP/EN) or C snippet (e.g. if (ctx->data.thermistor_top > 250) ctx->data.heater_top_duty = 0;):"),
                Dock = DockStyle.Top,
                Height = 20,
            };
            var hintBody = new Panel { Dock = DockStyle.Fill };
            var hintActions = new Panel { Dock = DockStyle.Right, Width = 195, Padding = new Padding(8, 0, 0, 0) };
            _cmbMode = new ComboBox
            {
                Name = "cmbMode",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Top,
            };
            _cmbMode.Items.AddRange(new object[]
            {
                "auto (Gemini -> Offline)",
                "heuristic (Offline / C-Convert)",
                "gemini (Gemini AI)",
            });
            _cmbMode.SelectedIndex = 0;

            var spacer = new Panel { Dock = DockStyle.Top, Height = 8 };
            _btnGenerate = new Button
            {
                Name = "btnGenerateDraft",
                Text = T("RoleAssist.BtnGenerate", "Generate Draft"),
                Dock = DockStyle.Top,
                Height = 32,
            };
            _btnGenerate.Click += async (_, __) => await RunSingleDraftAsync();

            hintActions.Controls.Add(_btnGenerate);
            hintActions.Controls.Add(spacer);
            hintActions.Controls.Add(_cmbMode);

            _txtHint = new TextBox
            {
                Name = "txtHint",
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9F),
            };
            hintBody.Controls.Add(_txtHint);
            hintBody.Controls.Add(hintActions);

            hintPanel.Controls.Add(hintBody);
            hintPanel.Controls.Add(lblHint);
            rightPanel.Controls.Add(hintPanel, 0, 2);

            // Row 3: Python body preview
            var prevGroup = new GroupBox
            {
                Text = T("RoleAssist.PreviewGroup", "Python Implementation Preview (inside # STABLE_USER_CODE_START..END)"),
                Dock = DockStyle.Fill,
                Padding = new Padding(6),
            };
            _txtPreview = new TextBox
            {
                Name = "txtPreview",
                Multiline = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9.5F),
            };
            var sandboxBar = new Panel { Dock = DockStyle.Top, Height = 28, Padding = new Padding(0, 0, 0, 4) };
            var lblTestIn = new Label
            {
                Text = "Test Inputs (k=v):",
                AutoSize = true,
                Dock = DockStyle.Left,
                Padding = new Padding(0, 4, 6, 0),
            };
            _txtTestInputs = new TextBox
            {
                Name = "txtTestInputs",
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 8.5F),
                PlaceholderText = "e.g. thermistor_top=270, heater_top_on=1",
            };
            var testGap = new Panel { Dock = DockStyle.Right, Width = 6 };
            _btnTestBody = new Button
            {
                Name = "btnTestBody",
                Text = T("RoleAssist.BtnTestBody", "Test Body"),
                Width = 92,
                Dock = DockStyle.Right,
            };
            _btnTestBody.Click += (_, __) => RunSandboxTestOnPreview();
            sandboxBar.Controls.Add(_txtTestInputs);
            sandboxBar.Controls.Add(testGap);
            sandboxBar.Controls.Add(_btnTestBody);
            sandboxBar.Controls.Add(lblTestIn);
            prevGroup.Controls.Add(_txtPreview);
            prevGroup.Controls.Add(sandboxBar);
            rightPanel.Controls.Add(prevGroup, 0, 3);

            // Row 4: Status & Apply/Close (dock-based so never clipped)
            var bottomPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0) };
            _lblStatus = new Label
            {
                Text = "Ready.",
                ForeColor = Color.DimGray,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
            };
            _btnOpenTempSingle = new Button
            {
                Name = "btnOpenTempSingle",
                Text = T("RoleAssist.BtnOpenTempSingle", "Temp Window..."),
                Width = 122,
                Dock = DockStyle.Right,
            };
            _btnOpenTempSingle.Click += (_, __) => OpenSelectedInTempWindow();

            var btnSpacer0 = new Panel { Dock = DockStyle.Right, Width = 8 };
            _btnApply = new Button
            {
                Name = "btnApplyRoleBody",
                Text = T("RoleAssist.BtnApply", "Apply to Editor"),
                Width = 126,
                Dock = DockStyle.Right,
            };
            _btnApply.Click += (_, __) => ApplyCurrentPreview();

            var btnSpacer = new Panel { Dock = DockStyle.Right, Width = 8 };
            var btnClose = new Button
            {
                Name = "btnCloseRoleAssist",
                Text = T("RoleAssist.BtnClose", "Close"),
                DialogResult = DialogResult.Cancel,
                Width = 86,
                Dock = DockStyle.Right,
            };

            bottomPanel.Controls.Add(_lblStatus);
            bottomPanel.Controls.Add(_btnOpenTempSingle);
            bottomPanel.Controls.Add(btnSpacer0);
            bottomPanel.Controls.Add(_btnApply);
            bottomPanel.Controls.Add(btnSpacer);
            bottomPanel.Controls.Add(btnClose);
            rightPanel.Controls.Add(bottomPanel, 0, 4);

            splitMain.Panel2.Controls.Add(rightPanel);
            Controls.Add(splitMain);
            Controls.Add(sourceBar);
            Controls.Add(topBar);
            CancelButton = btnClose;

            LoadMetadataFromSource();
            if (_initialPromptImportC)
                Shown += async (_, __) => await RunBatchConvertCAsync(promptIfMissing: true);
        }

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            if (string.IsNullOrEmpty(s) || s == key || (s.StartsWith("[") && s.EndsWith("]")))
                return fallback;
            return s;
        }

        private static string LocateRepoRoot()
        {
            foreach (var start in new[] { Directory.GetCurrentDirectory(), AppDomain.CurrentDomain.BaseDirectory })
            {
                var dir = start;
                while (!string.IsNullOrEmpty(dir))
                {
                    if (File.Exists(Path.Combine(dir, "tools", "role_function_assistant.py")))
                        return dir;
                    var p = Path.GetDirectoryName(dir);
                    if (p == dir) break;
                    dir = p;
                }
            }
            return Directory.GetCurrentDirectory();
        }

        public static string FormatSourceBadge(string prefix, string status, string detail)
        {
            string tag;
            switch ((status ?? "missing").ToLowerInvariant())
            {
                case "found":
                    tag = "Found";
                    break;
                case "relocated":
                    tag = "Relocated";
                    break;
                default:
                    tag = "Missing";
                    break;
            }
            return string.IsNullOrWhiteSpace(detail)
                ? $"{prefix}: [{tag}]"
                : $"{prefix}: [{tag}] {detail}";
        }

        public static string ShortCStatusLabel(string cStatus)
        {
            switch ((cStatus ?? "").ToLowerInvariant())
            {
                case "c_implemented":
                    return "c_impl";
                case "c_stub":
                    return "c_stub";
                default:
                    return "missing";
            }
        }

        public static (List<RoleFunctionItem> functions, List<string> globals) ParseRoleFunctionsFromSource(string code)
        {
            var list = new List<RoleFunctionItem>();
            var globals = new List<string>();
            if (string.IsNullOrEmpty(code)) return (list, globals);

            var gm = Regex.Match(code, @"GLOBAL_VARIABLES\s*=\s*\{(.*?)\}", RegexOptions.Singleline);
            if (gm.Success)
            {
                foreach (Match km in Regex.Matches(gm.Groups[1].Value, @"""([A-Za-z_][A-Za-z0-9_]*)""\s*:"))
                {
                    if (!globals.Contains(km.Groups[1].Value))
                        globals.Add(km.Groups[1].Value);
                }
            }

            var lines = code.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var ms = MarkerStartRe.Match(lines[i]);
                if (!ms.Success) continue;
                var layer = ms.Groups[1].Value;
                var func = ms.Groups[2].Value;
                var bodyLines = new List<string>();
                int j = i + 1;
                for (; j < lines.Length; j++)
                {
                    var me = MarkerEndRe.Match(lines[j]);
                    if (me.Success && me.Groups[1].Value == layer && me.Groups[2].Value == func)
                        break;
                    bodyLines.Add(lines[j].TrimStart());
                }
                var body = string.Join(Environment.NewLine, bodyLines).Trim();
                bool isStub = string.IsNullOrWhiteSpace(body)
                    || body == "return 0"
                    || body == "pass";
                list.Add(new RoleFunctionItem
                {
                    Layer = layer,
                    Func = func,
                    Status = isStub ? "stub" : "implemented",
                    CurrentBody = body,
                });
                i = j;
            }
            return (list, globals);
        }

        public void ApplyScanJsonResult(string jsonText)
        {
            if (string.IsNullOrWhiteSpace(jsonText)) return;
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;

            if (root.TryGetProperty("xml", out var xmlObj))
            {
                _xmlResolvedStatus = xmlObj.TryGetProperty("status", out var sp) ? (sp.GetString() ?? "missing") : "missing";
                var resolved = xmlObj.TryGetProperty("resolved_path", out var rp) ? (rp.GetString() ?? "") : "";
                var expected = xmlObj.TryGetProperty("expected_path", out var ep) ? (ep.GetString() ?? "") : "";
                var disp = !string.IsNullOrEmpty(resolved)
                    ? Path.GetFileName(resolved)
                    : (!string.IsNullOrEmpty(expected) ? Path.GetFileName(expected) : "not specified");
                _lblXmlStatus.Text = FormatSourceBadge("XML", _xmlResolvedStatus, disp);
                _lblXmlStatus.ForeColor = _xmlResolvedStatus == "missing" ? Color.Firebrick : Color.DarkSlateGray;
            }

            if (root.TryGetProperty("c_sources", out var cObj))
            {
                _cResolvedStatus = cObj.TryGetProperty("status", out var csp) ? (csp.GetString() ?? "missing") : "missing";
                int cCount = cObj.TryGetProperty("c_file_count", out var cfp) ? cfp.GetInt32() : 0;
                int allCount = cObj.TryGetProperty("file_count", out var afp) ? afp.GetInt32() : 0;
                string cDetail = allCount > 0 ? $"{cCount} .c / {allCount} files" : "no C files located";
                _lblCStatus.Text = FormatSourceBadge("C Src", _cResolvedStatus, cDetail);
                _lblCStatus.ForeColor = _cResolvedStatus == "missing" ? Color.DarkGoldenrod : Color.DarkSlateGray;
            }

            _varMetaTooltips.Clear();
            if (root.TryGetProperty("var_meta", out var vmObj) && vmObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in vmObj.EnumerateObject())
                {
                    var tp = prop.Value.TryGetProperty("type", out var tEl) ? (tEl.GetString() ?? "") : "";
                    var un = prop.Value.TryGetProperty("unit", out var uEl) ? (uEl.GetString() ?? "") : "";
                    var ds = prop.Value.TryGetProperty("description", out var dEl) ? (dEl.GetString() ?? "") : "";
                    var unitPart = string.IsNullOrEmpty(un) ? "" : $" [{un}]";
                    _varMetaTooltips[prop.Name] = $"{prop.Name} ({tp}{unitPart}): {ds}";
                }
            }

            if (root.TryGetProperty("functions", out var arr))
            {
                var byKey = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var el in arr.EnumerateArray())
                {
                    var k = (el.GetProperty("layer").GetString() ?? "") + "." + (el.GetProperty("func").GetString() ?? "");
                    byKey[k] = el;
                }
                foreach (var item in _allItems)
                {
                    if (!byKey.TryGetValue(item.Layer + "." + item.Func, out var el)) continue;
                    item.Status = el.TryGetProperty("py_status", out var ps) ? (ps.GetString() ?? item.Status) : item.Status;
                    var ds = el.TryGetProperty("description", out var dp) ? (dp.GetString() ?? "") : "";
                    if (string.IsNullOrEmpty(ds) && el.TryGetProperty("title", out var tp))
                        ds = tp.GetString() ?? "";
                    item.Description = ds;
                    if (el.TryGetProperty("current_body", out var bp))
                        item.CurrentBody = bp.GetString() ?? item.CurrentBody;
                    item.CStatus = el.TryGetProperty("c_status", out var cs) ? (cs.GetString() ?? "missing_in_c") : "missing_in_c";
                    item.CReason = el.TryGetProperty("c_reason", out var cr) ? (cr.GetString() ?? "") : "";
                    item.CFile = el.TryGetProperty("c_file", out var cf) ? (cf.GetString() ?? "") : "";
                    item.CLine = el.TryGetProperty("c_line", out var cl) ? cl.GetInt32() : 0;
                    item.CBody = el.TryGetProperty("c_body", out var cb) ? (cb.GetString() ?? "") : "";
                    item.CandidatePython = el.TryGetProperty("candidate_python", out var cp) ? (cp.GetString() ?? "") : "";
                    item.CalledBy = new List<string>();
                    if (el.TryGetProperty("called_by", out var cba) && cba.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var cbe in cba.EnumerateArray())
                        {
                            var s = cbe.GetString();
                            if (!string.IsNullOrEmpty(s)) item.CalledBy.Add(s);
                        }
                    }
                }
            }
        }

        private string BuildSourceArgs(bool savePaths = false)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(_codeFilePath))
                sb.Append($" --code-path \"{_codeFilePath}\"");
            if (!string.IsNullOrWhiteSpace(_overrideXmlPath))
                sb.Append($" --xml \"{_overrideXmlPath}\"");
            if (!string.IsNullOrWhiteSpace(_overrideCDir))
                sb.Append($" --c-dir \"{_overrideCDir}\"");
            if (savePaths)
                sb.Append(" --save-paths");
            return sb.ToString();
        }

        private void LoadMetadataFromSource(bool savePaths = false)
        {
            var code = _codeProvider();
            var parsed = ParseRoleFunctionsFromSource(code);
            _allItems = parsed.functions;
            _globals = parsed.globals;

            try
            {
                var script = Path.Combine(_repoRoot, "tools", "role_function_assistant.py");
                if (File.Exists(script))
                {
                    var (ok, outJson, _) = RunPythonAssistant("--scan-c --code-stdin" + BuildSourceArgs(savePaths), code);
                    if (ok && !string.IsNullOrWhiteSpace(outJson))
                        ApplyScanJsonResult(outJson);
                }
            }
            catch
            {
                _lblXmlStatus.Text = FormatSourceBadge("XML", "missing", "offline");
                _lblCStatus.Text = FormatSourceBadge("C Src", "missing", "offline");
            }

            _lbGlobals.Items.Clear();
            foreach (var g in _globals) _lbGlobals.Items.Add(g);

            var prevLayer = _cmbLayerFilter.SelectedItem as string ?? "(All Layers)";
            _cmbLayerFilter.Items.Clear();
            _cmbLayerFilter.Items.Add("(All Layers)");
            foreach (var lyr in _allItems.Select(x => x.Layer).Where(x => !string.IsNullOrEmpty(x)).Distinct().OrderBy(x => x))
                _cmbLayerFilter.Items.Add(lyr);
            int idx = _cmbLayerFilter.Items.IndexOf(prevLayer);
            _cmbLayerFilter.SelectedIndex = idx >= 0 ? idx : 0;

            PopulateFunctionList();
        }

        private void LocateXmlSource()
        {
            using var dlg = new OpenFileDialog
            {
                Title = T("RoleAssist.LocateXmlTitle", "Locate StaTable XML File"),
                Filter = "StaTable XML (*.xml)|*.xml|All files (*.*)|*.*",
                CheckFileExists = true,
            };
            if (!string.IsNullOrWhiteSpace(_overrideXmlPath) && File.Exists(_overrideXmlPath))
                dlg.InitialDirectory = Path.GetDirectoryName(_overrideXmlPath);
            else if (!string.IsNullOrWhiteSpace(_codeFilePath))
                dlg.InitialDirectory = Path.GetDirectoryName(_codeFilePath);

            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _overrideXmlPath = dlg.FileName;
            LoadMetadataFromSource(savePaths: true);
            _lblStatus.Text = $"Resolved StaTable XML: {Path.GetFileName(_overrideXmlPath)}";
        }

        private void LocateCSourceFolder()
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = T("RoleAssist.LocateCDirTitle", "Select C source folder containing StaTable Role Functions (*.c / *.h)"),
                UseDescriptionForTitle = true,
            };
            if (!string.IsNullOrWhiteSpace(_overrideCDir) && Directory.Exists(_overrideCDir))
                dlg.SelectedPath = _overrideCDir;
            else if (!string.IsNullOrWhiteSpace(_codeFilePath))
                dlg.SelectedPath = Path.GetDirectoryName(_codeFilePath) ?? "";

            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _overrideCDir = dlg.SelectedPath;
            LoadMetadataFromSource(savePaths: true);
            _lblStatus.Text = $"Scanned C folder: {_overrideCDir}";
        }

        public static bool MatchesFilter(RoleFunctionItem item, bool stubsOnly, string layerFilter, string searchText)
        {
            if (item == null) return false;
            if (stubsOnly && item.Status != "stub") return false;
            if (!string.IsNullOrEmpty(layerFilter) && layerFilter != "(All Layers)"
                && !string.Equals(item.Layer, layerFilter, StringComparison.Ordinal))
                return false;
            if (!string.IsNullOrWhiteSpace(searchText))
            {
                var q = searchText.Trim();
                bool hit = (item.Func ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || (item.Layer ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || (item.Description ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                if (!hit) return false;
            }
            return true;
        }

        private void PopulateFunctionList()
        {
            _lvFunctions.Items.Clear();
            bool stubsOnly = _chkStubsOnly.Checked;
            string layerFilter = _cmbLayerFilter?.SelectedItem as string ?? "(All Layers)";
            string search = _txtSearchRole?.Text ?? "";
            ListViewItem toSelect = null;

            foreach (var item in _allItems)
            {
                if (!MatchesFilter(item, stubsOnly, layerFilter, search)) continue;
                var lvi = new ListViewItem(item.Func);
                lvi.SubItems.Add(item.Layer);
                lvi.SubItems.Add(item.Status);
                lvi.SubItems.Add(ShortCStatusLabel(item.CStatus));
                lvi.Tag = item;
                if (item.Status == "implemented")
                    lvi.ForeColor = Color.DarkGreen;
                else if (item.CStatus == "c_implemented")
                    lvi.ForeColor = Color.Teal;
                else if (item.CStatus == "c_stub")
                    lvi.ForeColor = Color.SaddleBrown;
                else
                    lvi.ForeColor = Color.DarkSlateBlue;

                _lvFunctions.Items.Add(lvi);
                if (string.Equals(item.Layer, _initialLayer, StringComparison.Ordinal)
                    && string.Equals(item.Func, _initialFunc, StringComparison.Ordinal))
                {
                    toSelect = lvi;
                }
            }

            if (toSelect == null && _lvFunctions.Items.Count > 0)
                toSelect = _lvFunctions.Items[0];
            if (toSelect != null)
            {
                toSelect.Selected = true;
                toSelect.EnsureVisible();
            }
            int pyImpl = _allItems.Count(x => x.Status == "implemented");
            int cImpl = _allItems.Count(x => x.CStatus == "c_implemented");
            _lblProgress.Text = $"Shown: {_lvFunctions.Items.Count}/{_allItems.Count}  |  Py Impl: {pyImpl}/{_allItems.Count}  |  C Impl: {cImpl}";
        }

        private RoleFunctionItem GetSelectedItem()
            => _lvFunctions.SelectedItems.Count > 0 ? _lvFunctions.SelectedItems[0].Tag as RoleFunctionItem : null;

        private void OnFunctionSelected()
        {
            var item = GetSelectedItem();
            if (item == null) return;
            _initialLayer = item.Layer;
            _initialFunc = item.Func;
            _lblSelected.Text = $"{item.Layer}.{item.Func}  [Py: {item.Status} | C: {ShortCStatusLabel(item.CStatus)}]";
            _lblDescription.Text = string.IsNullOrWhiteSpace(item.Description)
                ? "(No StaTable description)"
                : item.Description;
            _lblCalledBy.Text = (item.CalledBy != null && item.CalledBy.Count > 0)
                ? "Called by: " + string.Join("  |  ", item.CalledBy.Take(3))
                : "Called by: (no direct transition call found in XML)";
            _txtPreview.Text = item.CurrentBody.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            if (item.CStatus == "c_stub")
                _lblStatus.Text = $"C side is still a stub ({item.CReason}). Keep existing Python or synthesize with Hint/Heuristic.";
            else if (item.CStatus == "c_implemented")
                _lblStatus.Text = $"C implementation found in {Path.GetFileName(item.CFile)}:{item.CLine}.";
            else
                _lblStatus.Text = item.Status == "stub"
                    ? "Unimplemented stub (no matching C source). Click 'Generate Draft' to synthesize Python."
                    : "Already implemented in Python. You can refine or regenerate it.";
        }

        private string SelectedModeArg()
        {
            switch (_cmbMode.SelectedIndex)
            {
                case 1: return "heuristic";
                case 2: return "gemini";
                default: return "auto";
            }
        }

        private (bool ok, string stdout, string stderr) RunPythonAssistant(string arguments, string stdinText)
        {
            var script = Path.Combine(_repoRoot, "tools", "role_function_assistant.py");
            var psi = new ProcessStartInfo
            {
                FileName = "python",
                Arguments = $"\"{script}\" {arguments}",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = _repoRoot,
            };

            using var proc = Process.Start(psi);
            if (proc == null) return (false, "", "Failed to start python");
            proc.StandardInput.Write(stdinText ?? "");
            proc.StandardInput.Close();
            var outStr = proc.StandardOutput.ReadToEnd();
            var errStr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(30000);
            return (proc.ExitCode == 0, outStr, errStr);
        }

        private async Task RunSingleDraftAsync()
        {
            var item = GetSelectedItem();
            if (item == null) return;

            var code = _codeProvider();
            var hint = _txtHint.Text ?? "";
            var mode = SelectedModeArg();
            string tmpHint = Path.Combine(Path.GetTempPath(), $"psb_hint_{Guid.NewGuid():N}.txt");

            _btnGenerate.Enabled = false;
            _lblStatus.Text = $"Generating draft for {item.Layer}.{item.Func} ({mode})...";
            try
            {
                File.WriteAllText(tmpHint, hint, new UTF8Encoding(false));
                var args = $"--suggest --code-stdin --layer \"{item.Layer}\" --func \"{item.Func}\" --hint-file \"{tmpHint}\" --mode {mode}"
                    + BuildSourceArgs(savePaths: false);
                var (ok, outJson, errStr) = await Task.Run(() => RunPythonAssistant(args, code));
                if (!ok)
                {
                    _lblStatus.Text = "Generation failed: " + (string.IsNullOrWhiteSpace(errStr) ? "unknown error" : errStr.Trim());
                    return;
                }

                using var doc = JsonDocument.Parse(outJson);
                var root = doc.RootElement;
                var body = root.GetProperty("body").GetString() ?? "";
                var src = root.TryGetProperty("source", out var sp) ? sp.GetString() : "";
                var expl = root.TryGetProperty("explanation", out var ep) ? ep.GetString() : "";
                var warn = root.TryGetProperty("warning", out var wp) ? wp.GetString() : "";

                _txtPreview.Text = body.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                _lblStatus.Text = $"[{src}] {expl}" + (string.IsNullOrEmpty(warn) ? "" : $" ({warn})");
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Error: " + ex.Message;
            }
            finally
            {
                _btnGenerate.Enabled = true;
                try { if (File.Exists(tmpHint)) File.Delete(tmpHint); } catch { }
            }
        }

        private (bool ok, string err) ValidateBodyViaPython(string body)
        {
            try
            {
                var reqJson = JsonSerializer.Serialize(new[]
                {
                    new { layer = "_check", func = "_f", body = body ?? "" }
                });
                var (ok, outJson, errStr) = RunPythonAssistant("--validate-batch", reqJson);
                if (!ok) return (false, string.IsNullOrWhiteSpace(errStr) ? "Validation process failed" : errStr.Trim());
                using var doc = JsonDocument.Parse(outJson);
                if (doc.RootElement.TryGetProperty("results", out var resArr) && resArr.GetArrayLength() > 0)
                {
                    var r0 = resArr[0];
                    bool synOk = r0.GetProperty("syntax_ok").GetBoolean();
                    string synErr = r0.TryGetProperty("syntax_error", out var se) ? (se.GetString() ?? "") : "";
                    return (synOk, synErr);
                }
                return (true, "");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        private (bool ok, string summary) TestBodyViaPython(RoleTempPreviewForm.TempConversionItem item)
        {
            if (item == null) return (false, "No item selected.");
            return RunSandboxTestCore(item.Layer, item.Func, item.ProposedPythonBody, _txtTestInputs?.Text ?? "");
        }

        private (bool ok, string summary) RunSandboxTestCore(string layer, string func, string body, string overridesText)
        {
            string tmpBody = Path.Combine(Path.GetTempPath(), $"psb_testbody_{Guid.NewGuid():N}.py");
            try
            {
                File.WriteAllText(tmpBody, (body ?? "").Replace("\r\n", "\n"), new UTF8Encoding(false));
                var ovArg = string.IsNullOrWhiteSpace(overridesText) ? "" : $" --overrides \"{overridesText.Replace("\"", "'")}\"";
                var args = $"--test-func --code-stdin --layer \"{layer}\" --func \"{func}\" --body-file \"{tmpBody}\"{ovArg}" + BuildSourceArgs(false);
                var (ok, outJson, errStr) = RunPythonAssistant(args, _codeProvider());
                if (!ok) return (false, "Sandbox process error: " + (errStr ?? "").Trim());
                using var doc = JsonDocument.Parse(outJson);
                var root = doc.RootElement;
                bool synOk = root.GetProperty("syntax_ok").GetBoolean();
                bool runOk = root.GetProperty("runtime_ok").GetBoolean();
                if (!synOk || !runOk)
                    return (false, "FAIL: " + (root.GetProperty("error").GetString() ?? "unknown"));
                var retStr = root.TryGetProperty("return_value", out var rv) ? rv.ToString() : "None";
                var diffs = new List<string>();
                if (root.TryGetProperty("changed_globals", out var cg))
                {
                    foreach (var d in cg.EnumerateArray())
                        diffs.Add($"{d.GetProperty("name").GetString()}: {d.GetProperty("before")} -> {d.GetProperty("after")}");
                }
                var undefs = new List<string>();
                if (root.TryGetProperty("undefined_globals", out var ug))
                {
                    foreach (var u in ug.EnumerateArray())
                        undefs.Add(u.GetString() ?? "");
                }
                string diffMsg = diffs.Count > 0 ? string.Join(", ", diffs) : "no global changes";
                string warnMsg = undefs.Count > 0 ? $"  [WARN unknown globals: {string.Join(", ", undefs)}]" : "";
                return (true, $"Test PASS (ret={retStr}): {diffMsg}{warnMsg}");
            }
            catch (Exception ex)
            {
                return (false, "Sandbox exception: " + ex.Message);
            }
            finally
            {
                try { if (File.Exists(tmpBody)) File.Delete(tmpBody); } catch { }
            }
        }

        private void RunSandboxTestOnPreview()
        {
            var item = GetSelectedItem();
            if (item == null) return;
            var (ok, summary) = RunSandboxTestCore(item.Layer, item.Func, _txtPreview.Text ?? "", _txtTestInputs?.Text ?? "");
            _lblStatus.Text = summary;
            _lblStatus.ForeColor = ok ? Color.DarkGreen : Color.Firebrick;
        }

        private void RunExportRolePack()
        {
            using var sfd = new SaveFileDialog
            {
                Title = "Export Role Implementations (.psbrole.json)",
                Filter = "Role Pack (*.psbrole.json)|*.psbrole.json|JSON (*.json)|*.json",
                FileName = "role_pack.psbrole.json",
            };
            if (!string.IsNullOrWhiteSpace(_codeFilePath))
                sfd.InitialDirectory = Path.GetDirectoryName(_codeFilePath);
            if (sfd.ShowDialog(this) != DialogResult.OK) return;

            var args = $"--export-pack \"{sfd.FileName}\" --code-stdin" + BuildSourceArgs(false);
            var (ok, outJson, errStr) = RunPythonAssistant(args, _codeProvider());
            if (!ok)
            {
                _lblStatus.Text = "Export Role Pack failed: " + errStr;
                return;
            }
            using var doc = JsonDocument.Parse(outJson);
            int cnt = doc.RootElement.GetProperty("exported_count").GetInt32();
            _lblStatus.Text = $"Exported {cnt} implemented role(s) to {Path.GetFileName(sfd.FileName)}.";
        }

        private void RunImportRolePack()
        {
            using var ofd = new OpenFileDialog
            {
                Title = "Import Role Implementations (.psbrole.json)",
                Filter = "Role Pack (*.psbrole.json;*.json)|*.psbrole.json;*.json|All files (*.*)|*.*",
                CheckFileExists = true,
            };
            if (!string.IsNullOrWhiteSpace(_codeFilePath))
                ofd.InitialDirectory = Path.GetDirectoryName(_codeFilePath);
            if (ofd.ShowDialog(this) != DialogResult.OK) return;

            var args = $"--import-pack \"{ofd.FileName}\" --code-stdin" + BuildSourceArgs(false);
            var (ok, outJson, errStr) = RunPythonAssistant(args, _codeProvider());
            if (!ok)
            {
                _lblStatus.Text = "Import Role Pack failed: " + errStr;
                return;
            }
            var items = RoleTempPreviewForm.ParseBatchJson(outJson);
            ShowTempReviewAndApply("Role Pack Import", items);
        }

        private int ShowTempReviewAndApply(string titleSuffix, List<RoleTempPreviewForm.TempConversionItem> items)
        {
            string tempDir = Path.Combine(_repoRoot, "tmp");
            using var review = new RoleTempPreviewForm(titleSuffix, items, ValidateBodyViaPython, tempDir, TestBodyViaPython);
            if (review.ShowDialog(this) != DialogResult.OK)
            {
                _lblStatus.Text = "Temporary conversion review closed without applying changes.";
                return 0;
            }
            int applied = 0;
            foreach (var chosen in review.SelectedResults)
            {
                if (!string.IsNullOrEmpty(chosen.Layer)
                    && !string.IsNullOrEmpty(chosen.Func)
                    && !string.IsNullOrWhiteSpace(chosen.ProposedPythonBody))
                {
                    ApplyBodyRequested?.Invoke(chosen.Layer, chosen.Func, chosen.ProposedPythonBody);
                    applied++;
                }
            }
            if (applied > 0)
            {
                LoadMetadataFromSource();
                _lblStatus.Text = $"Applied {applied} checked implementation(s) from Temporary Review Window.";
            }
            return applied;
        }

        private void OpenSelectedInTempWindow()
        {
            var item = GetSelectedItem();
            if (item == null) return;
            var body = _txtPreview.Text ?? "";
            var staged = new List<RoleTempPreviewForm.TempConversionItem>
            {
                new RoleTempPreviewForm.TempConversionItem
                {
                    Layer = item.Layer,
                    Func = item.Func,
                    PyStatus = item.Status,
                    CStatus = item.CStatus,
                    CReason = item.CReason,
                    CFile = item.CFile,
                    CLine = item.CLine,
                    OriginalCBody = item.CBody,
                    OriginalPythonBody = item.CurrentBody,
                    ProposedPythonBody = body.Replace("\r\n", "\n"),
                    SourceKind = item.CStatus == "c_implemented" ? "c_convert" : "heuristic",
                    Protected = false,
                    SyntaxOk = !string.IsNullOrWhiteSpace(body),
                    IsSafeDefault = !string.IsNullOrWhiteSpace(body),
                    ApplyChecked = !string.IsNullOrWhiteSpace(body),
                    Note = "Single function staging preview",
                }
            };
            ShowTempReviewAndApply($"{item.Layer}.{item.Func}", staged);
        }

        private async Task RunBatchConvertCAsync(bool promptIfMissing)
        {
            if (_cResolvedStatus == "missing" && string.IsNullOrWhiteSpace(_overrideCDir) && promptIfMissing)
            {
                var pick = MessageBox.Show(this,
                    "No StaTable C source folder is currently located.\nBrowse for C source folder (*.c / *.h) now?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (pick == DialogResult.Yes)
                {
                    LocateCSourceFolder();
                }
                if (_cResolvedStatus == "missing" && string.IsNullOrWhiteSpace(_overrideCDir))
                    return;
            }

            var code = _codeProvider();
            _btnConvertFromC.Enabled = false;
            _lblStatus.Text = "Scanning & converting C role functions (checking for stubs/missing)...";
            try
            {
                var (ok, outJson, errStr) = await Task.Run(() =>
                    RunPythonAssistant("--batch-convert-c --code-stdin" + BuildSourceArgs(savePaths: false), code));
                if (!ok)
                {
                    _lblStatus.Text = "C conversion failed: " + (string.IsNullOrWhiteSpace(errStr) ? "unknown error" : errStr.Trim());
                    return;
                }

                var items = RoleTempPreviewForm.ParseBatchJson(outJson);
                if (_chkUseTempWindow.Checked)
                {
                    ShowTempReviewAndApply("C-to-Python Conversion", items);
                    return;
                }

                var safeItems = items.Where(x => x.IsSafeDefault && !string.IsNullOrWhiteSpace(x.ProposedPythonBody)).ToList();
                int stubCnt = items.Count(x => x.CStatus == "c_stub");
                int missCnt = items.Count(x => x.CStatus == "missing_in_c");
                int protCnt = items.Count(x => x.Protected && x.CStatus == "c_implemented");
                if (safeItems.Count == 0)
                {
                    MessageBox.Show(this,
                        $"No safe C conversions ready to apply directly.\n(C stubs skipped: {stubCnt}, Not in C: {missCnt}, Existing Py protected: {protCnt})\nEnable 'Temp Window on Auto-Convert' to inspect details.",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                var ask = MessageBox.Show(this,
                    $"Ready to apply {safeItems.Count} C-converted function(s).\n(Skipped C stubs: {stubCnt}, Missing in C: {missCnt}, Py protected: {protCnt})\nApply directly now?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (ask != DialogResult.Yes) return;

                foreach (var it in safeItems)
                    ApplyBodyRequested?.Invoke(it.Layer, it.Func, it.ProposedPythonBody);
                LoadMetadataFromSource();
                _lblStatus.Text = $"Applied {safeItems.Count} C conversion(s).";
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "C conversion error: " + ex.Message;
            }
            finally
            {
                _btnConvertFromC.Enabled = true;
            }
        }

        private async Task RunBatchDraftAsync()
        {
            var code = _codeProvider();
            _btnBatchStubs.Enabled = false;
            _lblStatus.Text = "Scanning unimplemented stubs for domain auto-fill...";
            try
            {
                var (ok, outJson, errStr) = await Task.Run(() =>
                    RunPythonAssistant("--suggest-batch --code-stdin" + BuildSourceArgs(savePaths: false), code));
                if (!ok)
                {
                    _lblStatus.Text = "Batch failed: " + errStr;
                    return;
                }

                using var doc = JsonDocument.Parse(outJson);
                var root = doc.RootElement;
                int count = root.GetProperty("count").GetInt32();
                int total = root.GetProperty("total_stubs").GetInt32();
                if (count == 0)
                {
                    MessageBox.Show(this,
                        $"No standard domain stubs found to auto-fill (remaining stubs: {total}).\nUse 'Generate Draft' per function for custom specs.",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                var byKey = _allItems.ToDictionary(x => x.Layer + "." + x.Func, StringComparer.Ordinal);
                if (_chkUseTempWindow.Checked)
                {
                    var staged = new List<RoleTempPreviewForm.TempConversionItem>();
                    foreach (var el in root.GetProperty("suggestions").EnumerateArray())
                    {
                        var layer = el.GetProperty("layer").GetString() ?? "";
                        var func = el.GetProperty("func").GetString() ?? "";
                        var body = el.GetProperty("body").GetString() ?? "";
                        var expl = el.TryGetProperty("explanation", out var ep) ? (ep.GetString() ?? "") : "";
                        byKey.TryGetValue(layer + "." + func, out var meta);
                        staged.Add(new RoleTempPreviewForm.TempConversionItem
                        {
                            Layer = layer,
                            Func = func,
                            PyStatus = meta?.Status ?? "stub",
                            CStatus = meta?.CStatus ?? "missing_in_c",
                            CReason = meta?.CReason ?? "",
                            CFile = meta?.CFile ?? "",
                            CLine = meta?.CLine ?? 0,
                            OriginalCBody = meta?.CBody ?? "",
                            OriginalPythonBody = meta?.CurrentBody ?? "",
                            ProposedPythonBody = body,
                            SourceKind = "heuristic",
                            Protected = false,
                            SyntaxOk = true,
                            IsSafeDefault = true,
                            ApplyChecked = true,
                            Note = expl,
                        });
                    }
                    ShowTempReviewAndApply("Heuristic Core Stubs", staged);
                    return;
                }

                var ask = MessageBox.Show(this,
                    $"Generated ready-to-run drafts for {count} out of {total} unimplemented stub(s).\nApply all {count} implementations into the editor now?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (ask != DialogResult.Yes) return;

                foreach (var el in root.GetProperty("suggestions").EnumerateArray())
                {
                    var layer = el.GetProperty("layer").GetString() ?? "";
                    var func = el.GetProperty("func").GetString() ?? "";
                    var body = el.GetProperty("body").GetString() ?? "";
                    if (!string.IsNullOrEmpty(layer) && !string.IsNullOrEmpty(func) && !string.IsNullOrEmpty(body))
                        ApplyBodyRequested?.Invoke(layer, func, body);
                }

                LoadMetadataFromSource();
                _lblStatus.Text = $"Applied {count} role function implementations.";
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Batch error: " + ex.Message;
            }
            finally
            {
                _btnBatchStubs.Enabled = true;
            }
        }

        private void ApplyCurrentPreview()
        {
            var item = GetSelectedItem();
            if (item == null) return;
            var body = _txtPreview.Text ?? "";
            if (string.IsNullOrWhiteSpace(body)) return;

            ApplyBodyRequested?.Invoke(item.Layer, item.Func, body);
            item.Status = "implemented";
            item.CurrentBody = body;
            if (_lvFunctions.SelectedItems.Count > 0)
            {
                _lvFunctions.SelectedItems[0].SubItems[2].Text = "implemented";
                _lvFunctions.SelectedItems[0].ForeColor = Color.DarkGreen;
            }
            _lblSelected.Text = $"{item.Layer}.{item.Func}  [Py: implemented | C: {ShortCStatusLabel(item.CStatus)}]";
            _lblStatus.Text = $"Applied to {item.Layer}.{item.Func}.";
        }
    }
}
