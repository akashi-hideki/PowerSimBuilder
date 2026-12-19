// ComponentEdit/AiPromptAssistantForm.cs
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
    /// AI Prompt Assistant (Free Plan Web Chat + Gemini Free Tier API Hybrid) for PythonEditorForm.
    /// Builds slimmed, PowerSimBuilder-contract-aware prompts for copy-paste into Gemini / ChatGPT / Claude Free Plans,
    /// parses and validates pasted replies (fenced Python, PSB_APPLY markers, or StaTable STABLE_USER_CODE blocks),
    /// and applies them safely into the editor or RoleTempPreviewForm.
    /// </summary>
    public sealed class AiPromptAssistantForm : Form
    {
        public sealed class OfflinePromptResult
        {
            public string ModeUsed { get; set; } = "component_logic";
            public string PromptText { get; set; } = "";
            public int CharCount { get; set; }
            public int ApproxTokens { get; set; }
            public string FreePlanTier { get; set; } = "compact";
            public bool SlimmingApplied { get; set; }
        }

        public sealed class ParsedReplyResult
        {
            public bool Ok { get; set; }
            public string ApplyKind { get; set; } = "empty"; // role_blocks | full_file | snippet | empty
            public string ExtractedCode { get; set; } = "";
            public bool SyntaxOk { get; set; }
            public string SyntaxError { get; set; } = "";
            public List<string> Warnings { get; set; } = new List<string>();
            public List<RoleTempPreviewForm.TempConversionItem> RoleItems { get; set; } = new List<RoleTempPreviewForm.TempConversionItem>();
        }

        private readonly Func<string> _codeProvider;
        private readonly Func<int> _caretLineProvider;
        private readonly string _filePath;
        private readonly double _simTime;
        private readonly string _lastStderr;
        private readonly string _initialLayer;
        private readonly string _initialFunc;
        private readonly string _repoRoot;

        private readonly ComboBox _cmbMode;
        private readonly ComboBox _cmbLang;
        private readonly CheckBox _chkSlim;
        private readonly CheckBox _chkIncludeStderr;
        private readonly Label _lblPromptStats;
        private readonly TextBox _txtGoal;
        private readonly Button _btnEditGoal;
        private readonly ComboBox _cmbPresets;
        private readonly Button _btnBuildPrompt;
        private readonly ToolTip _goalToolTip;
        private string _fullGoalText = "";
        private bool _syncingGoalPreview;
        private bool _hasRoleMarkers;

        private readonly SplitContainer _split;
        private readonly TextBox _txtPrompt;
        private readonly Button _btnCopyPrompt;
        private readonly Button _btnCopyOpenGemini;
        private readonly Button _btnCopyOpenChatGpt;
        private readonly Button _btnAskGeminiApi;

        private readonly Button _btnPasteReply;
        private readonly Button _btnValidateReply;
        private readonly Label _lblValidation;
        private readonly SplitContainer _replySplit;
        private readonly TextBox _txtReply;
        private readonly TextBox _txtExtracted;
        private readonly Label _lblApplyStep;

        private readonly Label _lblStatus;
        private readonly Button _btnOpenTempWindow;
        private readonly Button _btnApplyCaret;
        private readonly Button _btnApplyPrimary;
        private readonly Button _btnClose;

        private ParsedReplyResult _lastParsed;

        public event Action<string, string, string> ApplyRoleBodyRequested;
        public event Action<string, bool> ApplyCodeRequested;

        public string SelectedPromptLanguage => _cmbLang.SelectedItem?.ToString() ?? ResolveDefaultPromptLanguage();
        public string CurrentGoalText => _fullGoalText;
        public string GoalPreviewText => _txtGoal.Text ?? "";
        public string ExtractedPreviewText => _txtExtracted.Text ?? "";

        public AiPromptAssistantForm(
            Func<string> codeProvider,
            Func<int> caretLineProvider,
            string filePath,
            double simTime,
            string lastStderr,
            string initialLayer,
            string initialFunc,
            string initialMode = "auto",
            string initialGoal = "")
        {
            _codeProvider = codeProvider ?? (() => "");
            _caretLineProvider = caretLineProvider ?? (() => 1);
            _filePath = filePath ?? "";
            _simTime = simTime > 0 ? simTime : 5.0;
            _lastStderr = lastStderr ?? "";
            _initialLayer = initialLayer ?? "";
            _initialFunc = initialFunc ?? "";
            _hasRoleMarkers = (_codeProvider() ?? "").Contains("STABLE_USER_CODE_START:", StringComparison.Ordinal);
            _repoRoot = LocateRepoRoot();
            _goalToolTip = new ToolTip();

            Text = T("AiPrompt.Title", "AI Prompt Assistant (Free Plan & API)");
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1040, 740);
            MinimumSize = new Size(860, 560);
            ShowInTaskbar = false;
            Font = new Font("Yu Gothic UI", 9F);

            // Top controls panel (2 clean rows)
            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 82,
                Padding = new Padding(10, 8, 10, 6),
                BackColor = Color.FromArgb(245, 247, 250),
            };

            var row1 = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 32,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
            };
            row1.Controls.Add(new Label { Text = T("AiPrompt.LblMode", "Mode:"), AutoSize = true, Margin = new Padding(0, 5, 4, 0) });
            _cmbMode = new ComboBox
            {
                Name = "cmbAiMode",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 175,
                Margin = new Padding(0, 2, 10, 0),
            };
            _cmbMode.Items.AddRange(new object[]
            {
                "auto",
                "component_logic",
                "role_function",
                "mcu_interrupt",
                "debug_error",
                "tune_sim",
                "custom",
            });
            int modeIdx = !string.IsNullOrWhiteSpace(initialMode) ? _cmbMode.Items.IndexOf(initialMode) : 0;
            _cmbMode.SelectedIndex = modeIdx >= 0 ? modeIdx : 0;

            row1.Controls.Add(_cmbMode);
            row1.Controls.Add(new Label { Text = T("AiPrompt.LblLang", "Prompt Lang:"), AutoSize = true, Margin = new Padding(0, 5, 4, 0) });
            _cmbLang = new ComboBox
            {
                Name = "cmbAiLang",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 72,
                Margin = new Padding(0, 2, 10, 0),
            };
            _cmbLang.Items.AddRange(new object[] { "en", "zh", "ja" });
            _cmbLang.SelectedItem = ResolveDefaultPromptLanguage();
            row1.Controls.Add(_cmbLang);

            _chkSlim = new CheckBox
            {
                Name = "chkAiSlim",
                Text = T("AiPrompt.ChkSlim", "Slim long context for Free Plan"),
                AutoSize = true,
                Checked = true,
                Margin = new Padding(2, 4, 12, 0),
            };
            row1.Controls.Add(_chkSlim);

            _chkIncludeStderr = new CheckBox
            {
                Name = "chkAiIncludeStderr",
                Text = T("AiPrompt.ChkStderr", "Attach last stderr"),
                AutoSize = true,
                Checked = !string.IsNullOrWhiteSpace(_lastStderr),
                Enabled = !string.IsNullOrWhiteSpace(_lastStderr),
                Margin = new Padding(0, 4, 12, 0),
            };
            row1.Controls.Add(_chkIncludeStderr);

            _lblPromptStats = new Label
            {
                Name = "lblAiPromptStats",
                AutoSize = true,
                ForeColor = Color.DarkGreen,
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
                Margin = new Padding(6, 5, 0, 0),
                Text = "~0 chars (~0 tokens)",
            };
            row1.Controls.Add(_lblPromptStats);

            var row2 = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0) };
            var lblGoal = new Label
            {
                Text = T("AiPrompt.LblGoal", "Goal:"),
                Dock = DockStyle.Left,
                Width = 42,
                TextAlign = ContentAlignment.MiddleLeft,
            };
            _btnBuildPrompt = new Button
            {
                Name = "btnAiBuildPrompt",
                Text = T("AiPrompt.BtnRebuild", "Rebuild Prompt"),
                Dock = DockStyle.Right,
                Width = 115,
            };
            _btnBuildPrompt.Click += async (_, __) => await RebuildPromptAsync();

            var spPreset = new Panel { Dock = DockStyle.Right, Width = 6 };
            _cmbPresets = new ComboBox
            {
                Name = "cmbAiPresets",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Right,
                Width = 220,
            };
            var defaultLang = ResolveDefaultPromptLanguage();
            _cmbPresets.Items.Add(T("AiPrompt.PresetSelect", "(Quick Preset Goal...)"));
            if (defaultLang == "zh")
            {
                _cmbPresets.Items.AddRange(new object[]
                {
                    "使用 numpy 清晰实现当前角色函数/控制逻辑",
                    "实现 STM32 / GD32 / AT32 定时器比较匹配、输入捕获与 EXTI/ADC 中断组件",
                    "排查本次仿真报错堆栈并给出简明修复原因与代码",
                    "优化 PID 阶跃响应收敛时间并抑制超调",
                    "添加过温保护联锁及安全占空比限幅 (0..100%)",
                    "重构为标准的 inputs / outputs / parameters / update(t, dt, sim_data) 结构",
                });
            }
            else
            {
                _cmbPresets.Items.AddRange(new object[]
                {
                    "Implement role/control logic cleanly with numpy",
                    "Implement STM32 / GD32 / AT32 TIM compare-match / input-capture / EXTI / ADC IRQ component",
                    "Fix the simulation traceback and explain root cause briefly",
                    "Improve PID step response settling time & prevent overshoot",
                    "Add thermal overheat protection & safe duty clamp (0..100%)",
                    "Refactor code to inputs / outputs / parameters / update(t, dt, sim_data)",
                });
            }
            _cmbPresets.SelectedIndex = 0;
            _cmbPresets.SelectedIndexChanged += (_, __) =>
            {
                if (_cmbPresets.SelectedIndex > 0)
                {
                    SetGoalText(_cmbPresets.SelectedItem?.ToString() ?? "");
                    _ = RebuildPromptAsync();
                }
            };

            var spEditGoal = new Panel { Dock = DockStyle.Right, Width = 6 };
            _btnEditGoal = new Button
            {
                Name = "btnAiEditGoal",
                Text = T("AiPrompt.BtnEditGoal", "Edit..."),
                Dock = DockStyle.Right,
                Width = 68,
            };
            _btnEditGoal.Click += (_, __) => OpenGoalEditorDialog();

            var spGoal = new Panel { Dock = DockStyle.Right, Width = 6 };
            _txtGoal = new TextBox
            {
                Name = "txtAiGoal",
                Dock = DockStyle.Fill,
                PlaceholderText = T("AiPrompt.GoalPlaceholder", "Optional 1-line summary (double-click or click Edit... for multi-line details)"),
            };
            _txtGoal.TextChanged += (_, __) =>
            {
                if (_syncingGoalPreview || _txtGoal.ReadOnly) return;
                _fullGoalText = _txtGoal.Text ?? "";
                _goalToolTip.SetToolTip(_txtGoal, _fullGoalText);
            };
            _txtGoal.DoubleClick += (_, __) => OpenGoalEditorDialog();
            _goalToolTip.SetToolTip(_txtGoal, T("AiPrompt.GoalTip", "Double-click to open the multi-line Goal editor."));

            row2.Controls.Add(_txtGoal);
            row2.Controls.Add(spEditGoal);
            row2.Controls.Add(_btnEditGoal);
            row2.Controls.Add(spGoal);
            row2.Controls.Add(_cmbPresets);
            row2.Controls.Add(spPreset);
            row2.Controls.Add(_btnBuildPrompt);
            row2.Controls.Add(lblGoal);

            topPanel.Controls.Add(row2);
            topPanel.Controls.Add(row1);

            // SplitContainer (Horizontal): Panel1 = Prompt Preview + Copy, Panel2 = Paste Reply + Validate
            _split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                Size = new Size(1000, 560),
                Panel1MinSize = 180,
                Panel2MinSize = 180,
                SplitterDistance = 285,
            };

            var grpPrompt = new GroupBox
            {
                Dock = DockStyle.Fill,
                Text = T("AiPrompt.PromptGroup", "1. Generated Prompt (Copy to Gemini / ChatGPT / Claude Free Plan)"),
                Padding = new Padding(8),
            };
            var promptBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 34,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
            };
            _btnCopyPrompt = new Button
            {
                Name = "btnAiCopyPrompt",
                Text = T("AiPrompt.BtnCopyPrompt", "Copy Prompt"),
                AutoSize = true,
                MinimumSize = new Size(115, 26),
            };
            _btnCopyPrompt.Click += (_, __) => CopyPromptToClipboard(openUrl: null);

            _btnCopyOpenGemini = new Button
            {
                Name = "btnAiCopyOpenGemini",
                Text = T("AiPrompt.BtnOpenGemini", "Copy && Open Gemini Web"),
                AutoSize = true,
                MinimumSize = new Size(165, 26),
            };
            _btnCopyOpenGemini.Click += (_, __) => CopyPromptToClipboard("https://gemini.google.com/");

            _btnCopyOpenChatGpt = new Button
            {
                Name = "btnAiCopyOpenChatGpt",
                Text = T("AiPrompt.BtnOpenChatGpt", "Copy && Open ChatGPT"),
                AutoSize = true,
                MinimumSize = new Size(155, 26),
            };
            _btnCopyOpenChatGpt.Click += (_, __) => CopyPromptToClipboard("https://chatgpt.com/");

            _btnAskGeminiApi = new Button
            {
                Name = "btnAiAskGeminiApi",
                Text = T("AiPrompt.BtnCallGeminiApi", "Run Gemini API (if key set)"),
                AutoSize = true,
                MinimumSize = new Size(180, 26),
            };
            _btnAskGeminiApi.Click += async (_, __) => await CallGeminiApiAsync();

            promptBar.Controls.Add(_btnCopyPrompt);
            promptBar.Controls.Add(_btnCopyOpenGemini);
            promptBar.Controls.Add(_btnCopyOpenChatGpt);
            promptBar.Controls.Add(_btnAskGeminiApi);

            _txtPrompt = new TextBox
            {
                Name = "txtAiPromptPreview",
                Dock = DockStyle.Fill,
                Multiline = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = true,
                Font = new Font("Consolas", 9.5F),
            };
            grpPrompt.Controls.Add(_txtPrompt);
            grpPrompt.Controls.Add(promptBar);
            _split.Panel1.Controls.Add(grpPrompt);

            var grpReply = new GroupBox
            {
                Dock = DockStyle.Fill,
                Text = T("AiPrompt.ReplyGroup", "2. AI Reply -> Clean Python Extraction (Left: Paste AI chat | Right: Exact code to insert)"),
                Padding = new Padding(8),
            };
            var replyTopBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 34,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
            };
            _btnPasteReply = new Button
            {
                Name = "btnAiPasteReply",
                Text = T("AiPrompt.BtnPasteCheck", "Paste Clipboard && Extract"),
                AutoSize = true,
                MinimumSize = new Size(175, 26),
            };
            _btnPasteReply.Click += async (_, __) => await PasteClipboardAndValidateAsync();

            _btnValidateReply = new Button
            {
                Name = "btnAiValidateReply",
                Text = T("AiPrompt.BtnValidate", "Re-Extract && Check Syntax"),
                AutoSize = true,
                MinimumSize = new Size(165, 26),
            };
            _btnValidateReply.Click += async (_, __) => await ValidateReplyAsync();

            _lblValidation = new Label
            {
                Name = "lblAiValidation",
                AutoSize = true,
                Margin = new Padding(10, 6, 0, 0),
                ForeColor = Color.DimGray,
                Text = T("AiPrompt.MsgWaitingReply", "Paste AI reply on the left -> extracted valid Python lines appear on the right."),
            };

            replyTopBar.Controls.Add(_btnPasteReply);
            replyTopBar.Controls.Add(_btnValidateReply);
            replyTopBar.Controls.Add(_lblValidation);

            _replySplit = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                Size = new Size(980, 220),
                Panel1MinSize = 220,
                Panel2MinSize = 220,
                SplitterDistance = 480,
            };

            var grpRaw = new GroupBox
            {
                Dock = DockStyle.Fill,
                Text = T("AiPrompt.RawReplyPane", "2a. Raw AI Reply (Prose / Markdown OK)"),
                Padding = new Padding(6),
            };
            _txtReply = new TextBox
            {
                Name = "txtAiReply",
                Dock = DockStyle.Fill,
                Multiline = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font("Consolas", 9.5F),
                PlaceholderText = T("AiPrompt.RawReplyPlaceholder", "Paste full ChatGPT / Gemini / Claude answer here..."),
            };
            grpRaw.Controls.Add(_txtReply);
            _replySplit.Panel1.Controls.Add(grpRaw);

            var grpExtracted = new GroupBox
            {
                Dock = DockStyle.Fill,
                Text = T("AiPrompt.ExtractedPane", "2b. Extracted Valid Python (Will be inserted — editable)"),
                Padding = new Padding(6),
            };
            _txtExtracted = new TextBox
            {
                Name = "txtAiExtractedPreview",
                Dock = DockStyle.Fill,
                Multiline = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font("Consolas", 9.5F),
                BackColor = Color.FromArgb(247, 252, 248),
                PlaceholderText = T("AiPrompt.ExtractedPlaceholder", "Clean Python lines extracted from the AI reply appear here before inserting."),
            };
            _txtExtracted.TextChanged += (_, __) =>
            {
                if (_lastParsed == null || _lastParsed.ApplyKind == "empty") return;
                bool hasEditedCode = !string.IsNullOrWhiteSpace(_txtExtracted.Text);
                _btnApplyCaret.Enabled = hasEditedCode && _lastParsed.SyntaxOk;
            };
            grpExtracted.Controls.Add(_txtExtracted);
            _replySplit.Panel2.Controls.Add(grpExtracted);

            grpReply.Controls.Add(_replySplit);
            grpReply.Controls.Add(replyTopBar);
            _split.Panel2.Controls.Add(grpReply);

            // Step 3: Explicit Apply Actions Bar + Dedicated Footer Status Bar
            var bottomContainer = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 72,
            };

            var applyBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 46,
                Padding = new Padding(10, 8, 10, 6),
                BackColor = Color.FromArgb(245, 247, 250),
            };

            var applyLeftFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
            };
            int initCaretLine = _caretLineProvider();
            _lblApplyStep = new Label
            {
                Name = "lblAiApplyStep",
                Text = string.Format(T("AiPrompt.LblApplyTargetLine", "3. Insert 2b -> Line {0}:"), initCaretLine),
                AutoSize = true,
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
                Margin = new Padding(0, 6, 8, 0),
            };

            _btnApplyCaret = new Button
            {
                Name = "btnAiApplyCaret",
                Text = string.Format(T("AiPrompt.BtnInsertLine", "Insert at Cursor (Line {0})"), initCaretLine),
                AutoSize = true,
                MinimumSize = new Size(165, 28),
                Enabled = false,
            };
            _btnApplyCaret.Click += (_, __) => ApplyParsedAtCaret();

            _btnApplyPrimary = new Button
            {
                Name = "btnAiApplyPrimary",
                Text = T("AiPrompt.BtnApplyRole", "Apply Role Block(s)"),
                AutoSize = true,
                MinimumSize = new Size(155, 28),
                Enabled = false,
                Visible = _hasRoleMarkers,
            };
            _btnApplyPrimary.Click += (_, __) => ApplyParsedPrimary();

            _btnOpenTempWindow = new Button
            {
                Name = "btnAiOpenTempWindow",
                Text = T("AiPrompt.BtnOpenTempWindow", "Temp Review Window..."),
                AutoSize = true,
                MinimumSize = new Size(170, 28),
                Enabled = false,
                Visible = _hasRoleMarkers,
            };
            _btnOpenTempWindow.Click += (_, __) => OpenRoleTempPreview();

            applyLeftFlow.Controls.Add(_lblApplyStep);
            applyLeftFlow.Controls.Add(_btnApplyCaret);
            applyLeftFlow.Controls.Add(_btnApplyPrimary);
            applyLeftFlow.Controls.Add(_btnOpenTempWindow);

            _btnClose = new Button
            {
                Name = "btnAiClose",
                Text = T("AiPrompt.BtnClose", "Close"),
                Dock = DockStyle.Right,
                Width = 90,
            };
            _btnClose.Click += (_, __) => Close();

            applyBar.Controls.Add(applyLeftFlow);
            applyBar.Controls.Add(_btnClose);

            var statusBar = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(10, 3, 10, 3),
                BackColor = Color.FromArgb(234, 238, 244),
            };
            _lblStatus = new Label
            {
                Name = "lblAiStatus",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                ForeColor = Color.FromArgb(45, 55, 72),
                Text = T("AiPrompt.Ready", "Ready. Step 1: Copy prompt -> Step 2: Paste & validate AI reply -> Step 3: Apply to editor."),
            };
            statusBar.Controls.Add(_lblStatus);

            bottomContainer.Controls.Add(statusBar);
            bottomContainer.Controls.Add(applyBar);

            Controls.Add(_split);
            Controls.Add(topPanel);
            Controls.Add(bottomContainer);

            if (!string.IsNullOrWhiteSpace(initialGoal))
            {
                SetGoalText(initialGoal);
            }

            _cmbMode.SelectedIndexChanged += async (_, __) => await RebuildPromptAsync();
            _cmbLang.SelectedIndexChanged += async (_, __) => await RebuildPromptAsync();
            _chkSlim.CheckedChanged += async (_, __) => await RebuildPromptAsync();
            _chkIncludeStderr.CheckedChanged += async (_, __) => await RebuildPromptAsync();

            Shown += async (_, __) =>
            {
                try
                {
                    int target = Math.Max(180, Math.Min(_split.Height - 190, (int)(_split.Height * 0.45)));
                    if (target > 180) _split.SplitterDistance = target;
                    int rTarget = Math.Max(220, Math.Min(_replySplit.Width - 220, _replySplit.Width / 2));
                    if (rTarget > 220) _replySplit.SplitterDistance = rTarget;
                }
                catch { }
                await RebuildPromptAsync();
            };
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
                    if (File.Exists(Path.Combine(dir, "tools", "ai_prompt_assistant.py")))
                        return dir;
                    var p = Path.GetDirectoryName(dir);
                    if (p == dir) break;
                    dir = p;
                }
            }
            return Directory.GetCurrentDirectory();
        }

        public static string FormatGoalPreview(string fullGoal)
        {
            var norm = (fullGoal ?? "").Replace("\r\n", "\n");
            if (string.IsNullOrEmpty(norm)) return "";
            var lines = norm.Split('\n');
            if (lines.Length <= 1) return lines[0];
            string first = lines[0].Trim();
            if (string.IsNullOrEmpty(first)) first = "(multi-line goal)";
            if (first.Length > 80) first = first.Substring(0, 77) + "...";
            return $"{first}  (+{lines.Length - 1} lines)";
        }

        public void SetGoalText(string fullGoal)
        {
            _fullGoalText = (fullGoal ?? "").Replace("\r\n", "\n");
            bool multiLine = _fullGoalText.Contains('\n');
            _syncingGoalPreview = true;
            try
            {
                _txtGoal.Text = FormatGoalPreview(_fullGoalText);
                _txtGoal.ReadOnly = multiLine;
                _txtGoal.BackColor = multiLine ? Color.FromArgb(255, 253, 240) : SystemColors.Window;
                _goalToolTip.SetToolTip(
                    _txtGoal,
                    string.IsNullOrWhiteSpace(_fullGoalText)
                        ? T("AiPrompt.GoalTip", "Double-click to open the multi-line Goal editor.")
                        : _fullGoalText);
            }
            finally
            {
                _syncingGoalPreview = false;
            }
        }

        private void OpenGoalEditorDialog()
        {
            using var dlg = new Form
            {
                Text = T("AiPrompt.GoalDialogTitle", "Edit AI Goal / Detailed Instructions"),
                StartPosition = FormStartPosition.CenterParent,
                Size = new Size(700, 440),
                MinimumSize = new Size(520, 320),
                ShowInTaskbar = false,
                Font = Font,
            };
            var lblHint = new Label
            {
                Dock = DockStyle.Top,
                Height = 30,
                Padding = new Padding(10, 8, 10, 2),
                Text = T("AiPrompt.GoalDialogHint", "Enter your multi-line goal, thresholds, state rules, or constraints (first line shows in the summary box):"),
            };
            var txtMulti = new TextBox
            {
                Name = "txtAiGoalMultiline",
                Dock = DockStyle.Fill,
                Multiline = true,
                AcceptsReturn = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = true,
                Font = new Font("Consolas", 10F),
                Text = _fullGoalText.Replace("\n", Environment.NewLine),
            };
            var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 6) };
            pad.Controls.Add(txtMulti);

            var bar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                Padding = new Padding(10, 8, 10, 8),
                BackColor = Color.FromArgb(245, 247, 250),
            };
            var lblCount = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
            };
            void UpdateCnt()
            {
                var t = (txtMulti.Text ?? "").Replace("\r\n", "\n");
                int lns = string.IsNullOrEmpty(t) ? 0 : t.Split('\n').Length;
                lblCount.Text = $"{t.Length} chars | {lns} line(s)";
            }
            UpdateCnt();
            txtMulti.TextChanged += (_, __) => UpdateCnt();

            var btnClear = new Button
            {
                Text = T("AiPrompt.BtnClearGoal", "Clear"),
                Dock = DockStyle.Right,
                Width = 80,
            };
            btnClear.Click += (_, __) => { txtMulti.Text = ""; txtMulti.Focus(); };

            var sp1 = new Panel { Dock = DockStyle.Right, Width = 8 };
            var btnOk = new Button
            {
                Text = T("Common.BtnOK", "OK"),
                DialogResult = DialogResult.OK,
                Dock = DockStyle.Right,
                Width = 90,
            };
            var sp2 = new Panel { Dock = DockStyle.Right, Width = 8 };
            var btnCancel = new Button
            {
                Text = T("Common.BtnCancel", "Cancel"),
                DialogResult = DialogResult.Cancel,
                Dock = DockStyle.Right,
                Width = 90,
            };

            bar.Controls.Add(lblCount);
            bar.Controls.Add(btnClear);
            bar.Controls.Add(sp1);
            bar.Controls.Add(btnOk);
            bar.Controls.Add(sp2);
            bar.Controls.Add(btnCancel);

            dlg.Controls.Add(pad);
            dlg.Controls.Add(lblHint);
            dlg.Controls.Add(bar);
            dlg.AcceptButton = btnOk;
            dlg.CancelButton = btnCancel;
            txtMulti.KeyDown += (_, e) =>
            {
                if (e.Control && e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    dlg.DialogResult = DialogResult.OK;
                    dlg.Close();
                }
            };
            dlg.Shown += (_, __) =>
            {
                txtMulti.Focus();
                txtMulti.SelectionStart = txtMulti.Text.Length;
            };

            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            SetGoalText(txtMulti.Text ?? "");
            _ = RebuildPromptAsync();
        }

        public static string ResolveDefaultPromptLanguage(string uiLang = null)
        {
            var lang = (uiLang ?? I18n.CurrentLanguage ?? I18n.DefaultLanguage).Trim().ToLowerInvariant();
            if (lang.StartsWith("zh", StringComparison.Ordinal)) return "zh";
            if (lang.StartsWith("ja", StringComparison.Ordinal)) return "ja";
            return "en";
        }

        public static string ComputePromptStatsLabel(int charCount, string tier = null)
        {
            int approxTokens = Math.Max(1, (charCount + 3) / 4);
            string resolvedTier = string.IsNullOrWhiteSpace(tier)
                ? (charCount <= 4500 ? "compact" : (charCount <= 12000 ? "medium" : "large"))
                : tier;
            return $"~{charCount:N0} chars (~{approxTokens:N0} tokens)  [Free Plan: {resolvedTier}]";
        }

        /// <summary>
        /// Pure C# offline prompt builder used when Python CLI is unavailable or in headless tests.
        /// </summary>
        public static OfflinePromptResult BuildPromptOffline(
            string code,
            string mode = "auto",
            string goal = "",
            int caretLine = 1,
            double simTime = 5.0,
            string lastStderr = "",
            string filePath = "",
            string lang = "en",
            bool slim = true)
        {
            var norm = (code ?? "").Replace("\r\n", "\n");
            var lines = norm.Length == 0 ? new string[0] : norm.Split('\n');
            bool hasMarkers = norm.Contains("STABLE_USER_CODE_START:", StringComparison.Ordinal);
            string chosen = string.IsNullOrWhiteSpace(mode) || mode == "auto"
                ? (!string.IsNullOrWhiteSpace(lastStderr) ? "debug_error" : (hasMarkers ? "role_function" : "component_logic"))
                : mode;

            bool slimmed = false;
            string bodyCode = norm;
            if (slim && lines.Length > 120)
            {
                slimmed = true;
                int safeCaret = Math.Max(1, Math.Min(caretLine, lines.Length));
                int headEnd = Math.Min(30, lines.Length);
                int winStart = Math.Max(headEnd, safeCaret - 40);
                int winEnd = Math.Min(lines.Length, safeCaret + 45);
                var partLines = new List<string>();
                partLines.AddRange(lines.Take(headEnd));
                if (winStart > headEnd)
                    partLines.Add($"# ... [{winStart - headEnd} lines omitted for Free Plan compactness] ...");
                partLines.AddRange(lines.Skip(winStart).Take(winEnd - winStart));
                if (winEnd < lines.Length)
                    partLines.Add($"# ... [{lines.Length - winEnd} trailing lines omitted] ...");
                bodyCode = string.Join("\n", partLines);
            }

            var sb = new StringBuilder();
            sb.AppendLine($"# PowerSimBuilder AI Assistant ({chosen})");
            if (!string.IsNullOrWhiteSpace(goal))
            {
                sb.AppendLine();
                sb.AppendLine("## Goal");
                sb.AppendLine(goal.Trim());
            }
            sb.AppendLine();
            sb.AppendLine("## Runtime Contract");
            sb.AppendLine("- Standard library + numpy only; preserve inputs / outputs / parameters / update(self, t, dt, sim_data).");
            sb.AppendLine($"- Simulation t_end = {simTime:g} s.");
            if (chosen == "mcu_interrupt")
            {
                sb.AppendLine();
                sb.AppendLine("## ARM MCU (STM32 / GD32 / AT32) TIM / EXTI / ADC Guidelines");
                sb.AppendLine("- Built-in composable helpers: McuAdc, MtuTimeBase (TIM PSC/ARR), MtuCompareMatch (TIM CCR/PWM), MtuInputCapture, McuExtIrq (EXTI).");
                sb.AppendLine("- Model STM32 HAL / GD32 timer_* / AT32 tmr_* logic with wrap-safe crossing across dt steps and 1-step IRQ pulses.");
                sb.AppendLine("- Connect IRQ outputs to ControllerBox irq_bindings (port->Layer:EVENT[:queue|direct]).");
            }
            if (!string.IsNullOrWhiteSpace(lastStderr))
            {
                sb.AppendLine();
                sb.AppendLine("## Last Execution Stderr");
                sb.AppendLine("```text");
                sb.AppendLine(lastStderr.Trim());
                sb.AppendLine("```");
            }
            sb.AppendLine();
            var label = string.IsNullOrWhiteSpace(filePath) ? $"line {caretLine}" : $"{Path.GetFileName(filePath)} line {caretLine}";
            sb.AppendLine($"## Code Context ({label})");
            sb.AppendLine("```python");
            sb.AppendLine(bodyCode);
            sb.AppendLine("```");
            sb.AppendLine();
            sb.AppendLine("## Output Contract");
            sb.AppendLine(chosen == "role_function"
                ? "- Return one ```python block wrapped with # STABLE_USER_CODE_START:<Layer>.<Func> and # STABLE_USER_CODE_END:<Layer>.<Func>, ending with `return 0`."
                : "- Return one clean ```python block (wrap partial snippets in `# === PSB_APPLY_START ===` .. `# === PSB_APPLY_END ===`).");

            var text = sb.ToString();
            return new OfflinePromptResult
            {
                ModeUsed = chosen,
                PromptText = text,
                CharCount = text.Length,
                ApproxTokens = Math.Max(1, (text.Length + 3) / 4),
                FreePlanTier = text.Length <= 4500 ? "compact" : (text.Length <= 12000 ? "medium" : "large"),
                SlimmingApplied = slimmed,
            };
        }

        /// <summary>
        /// Pure C# reply extractor fallback matching Python extract_code_blocks / parse_ai_reply conventions.
        /// </summary>
        public static ParsedReplyResult ExtractReplyOffline(string replyText, string targetLayer = "", string targetFunc = "")
        {
            var raw = (replyText ?? "").Replace("\r\n", "\n");
            if (string.IsNullOrWhiteSpace(raw))
                return new ParsedReplyResult { Ok = false, ApplyKind = "empty", SyntaxError = "Reply is empty." };

            string code = "";
            var markerMatch = Regex.Match(raw, @"#\s*===\s*PSB_APPLY_START\s*===\s*\n(.*?)\n\s*#\s*===\s*PSB_APPLY_END\s*===", RegexOptions.Singleline);
            if (markerMatch.Success)
            {
                code = markerMatch.Groups[1].Value.Trim('\n');
            }
            else
            {
                var fences = Regex.Matches(raw, @"```(?:python|py)?[ \t]*\n(.*?)(?:\n```|$)", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                foreach (Match m in fences)
                {
                    var candidate = m.Groups[1].Value.Trim('\n');
                    if (candidate.Length > code.Length)
                        code = candidate;
                }
                if (string.IsNullOrWhiteSpace(code))
                    code = raw.Trim('\n');
            }

            var roleItems = new List<RoleTempPreviewForm.TempConversionItem>();
            if (code.Contains("STABLE_USER_CODE_START:", StringComparison.Ordinal))
            {
                var lines = code.Split('\n');
                var msRe = new Regex(@"^\s*#\s*STABLE_USER_CODE_START:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\s*$");
                var meRe = new Regex(@"^\s*#\s*STABLE_USER_CODE_END:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\s*$");
                for (int i = 0; i < lines.Length; i++)
                {
                    var ms = msRe.Match(lines[i]);
                    if (!ms.Success) continue;
                    string lyr = ms.Groups[1].Value;
                    string fn = ms.Groups[2].Value;
                    var bodyLines = new List<string>();
                    int j = i + 1;
                    for (; j < lines.Length; j++)
                    {
                        var me = meRe.Match(lines[j]);
                        if (me.Success && me.Groups[1].Value == lyr && me.Groups[2].Value == fn)
                            break;
                        bodyLines.Add(lines[j].TrimStart());
                    }
                    var body = string.Join("\n", bodyLines).Trim();
                    roleItems.Add(new RoleTempPreviewForm.TempConversionItem
                    {
                        Layer = lyr,
                        Func = fn,
                        ProposedPythonBody = body,
                        SyntaxOk = !string.IsNullOrWhiteSpace(body),
                        SourceKind = "ai_reply",
                        IsSafeDefault = !string.IsNullOrWhiteSpace(body),
                        ApplyChecked = !string.IsNullOrWhiteSpace(body),
                    });
                    i = j;
                }
                if (roleItems.Count > 0)
                {
                    return new ParsedReplyResult
                    {
                        Ok = true,
                        ApplyKind = "role_blocks",
                        ExtractedCode = roleItems[0].ProposedPythonBody,
                        SyntaxOk = true,
                        RoleItems = roleItems,
                    };
                }
            }

            bool isFull = code.Contains("class ") && code.Contains("def update(");
            return new ParsedReplyResult
            {
                Ok = !string.IsNullOrWhiteSpace(code),
                ApplyKind = isFull ? "full_file" : "snippet",
                ExtractedCode = code,
                SyntaxOk = !string.IsNullOrWhiteSpace(code),
            };
        }

        private async Task RebuildPromptAsync()
        {
            string code = _codeProvider();
            int caret = _caretLineProvider();
            string mode = _cmbMode.SelectedItem?.ToString() ?? "auto";
            string lang = _cmbLang.SelectedItem?.ToString() ?? ResolveDefaultPromptLanguage();
            string goal = _fullGoalText ?? "";
            bool slim = _chkSlim.Checked;
            string stderr = _chkIncludeStderr.Checked ? _lastStderr : "";

            string script = Path.Combine(_repoRoot, "tools", "ai_prompt_assistant.py");
            if (File.Exists(script))
            {
                string tmpErr = "";
                string tmpGoal = "";
                try
                {
                    var args = new StringBuilder($"--build-prompt --code-stdin --mode {mode} --lang {lang} --caret-line {caret} --sim-time {_simTime.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                    if (!slim) args.Append(" --no-slim");
                    if (!string.IsNullOrWhiteSpace(goal))
                    {
                        tmpGoal = Path.Combine(Path.GetTempPath(), $"psb_goal_{Guid.NewGuid():N}.txt");
                        File.WriteAllText(tmpGoal, goal, Encoding.UTF8);
                        args.Append($" --goal-file \"{tmpGoal}\"");
                    }
                    if (!string.IsNullOrWhiteSpace(_filePath)) args.Append($" --file-path \"{_filePath}\"");
                    if (!string.IsNullOrWhiteSpace(stderr))
                    {
                        tmpErr = Path.Combine(Path.GetTempPath(), $"psb_err_{Guid.NewGuid():N}.txt");
                        File.WriteAllText(tmpErr, stderr, Encoding.UTF8);
                        args.Append($" --stderr-file \"{tmpErr}\"");
                    }
                    var (ok, stdout, errStr) = await Task.Run(() => RunPythonTool(script, args.ToString(), code));
                    if (ok && !string.IsNullOrWhiteSpace(stdout))
                    {
                        using var doc = JsonDocument.Parse(stdout);
                        var root = doc.RootElement;
                        _txtPrompt.Text = (root.GetProperty("prompt_text").GetString() ?? "").Replace("\n", Environment.NewLine);
                        int chars = root.GetProperty("char_count").GetInt32();
                        string tier = root.GetProperty("free_plan_tier").GetString() ?? "compact";
                        string modeUsed = root.GetProperty("mode_used").GetString() ?? mode;
                        _lblPromptStats.Text = ComputePromptStatsLabel(chars, tier);
                        _lblPromptStats.ForeColor = tier == "compact" ? Color.DarkGreen : (tier == "medium" ? Color.DarkGoldenrod : Color.Firebrick);
                        _lblStatus.Text = $"Prompt built (mode={modeUsed}, slim={root.GetProperty("slimming_applied").GetBoolean()}).";
                        return;
                    }
                }
                catch
                {
                    // Fall back cleanly to offline C# prompt builder
                }
                finally
                {
                    try { if (!string.IsNullOrEmpty(tmpErr) && File.Exists(tmpErr)) File.Delete(tmpErr); } catch { }
                    try { if (!string.IsNullOrEmpty(tmpGoal) && File.Exists(tmpGoal)) File.Delete(tmpGoal); } catch { }
                }
            }

            var off = BuildPromptOffline(code, mode, goal, caret, _simTime, stderr, _filePath, lang, slim);
            _txtPrompt.Text = off.PromptText.Replace("\n", Environment.NewLine);
            _lblPromptStats.Text = ComputePromptStatsLabel(off.CharCount, off.FreePlanTier);
            _lblPromptStats.ForeColor = off.FreePlanTier == "compact" ? Color.DarkGreen : Color.DarkGoldenrod;
            _lblStatus.Text = $"Prompt built offline (mode={off.ModeUsed}).";
        }

        private void CopyPromptToClipboard(string openUrl)
        {
            var txt = _txtPrompt.Text ?? "";
            if (string.IsNullOrWhiteSpace(txt)) return;
            try
            {
                Clipboard.SetText(txt);
                _lblStatus.Text = string.IsNullOrEmpty(openUrl)
                    ? T("AiPrompt.MsgCopied", "Prompt copied to clipboard. Paste into Gemini / ChatGPT / Claude Free Plan.")
                    : $"Prompt copied! Opening {openUrl}...";
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Clipboard error: " + ex.Message;
            }
            if (!string.IsNullOrEmpty(openUrl))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(openUrl) { UseShellExecute = true });
                }
                catch { }
            }
        }

        private async Task CallGeminiApiAsync()
        {
            string script = Path.Combine(_repoRoot, "tools", "ai_prompt_assistant.py");
            if (!File.Exists(script))
            {
                _lblStatus.Text = "tools/ai_prompt_assistant.py not found; copy the prompt above to a Web AI Free Plan instead.";
                return;
            }
            _btnAskGeminiApi.Enabled = false;
            _lblStatus.Text = "Calling Gemini API (Free Tier if GEMINI_API_KEY is configured)...";
            try
            {
                var (ok, stdout, errStr) = await Task.Run(() => RunPythonTool(script, "--call-gemini --prompt-stdin", _txtPrompt.Text ?? ""));
                if (ok && !string.IsNullOrWhiteSpace(stdout))
                {
                    using var doc = JsonDocument.Parse(stdout);
                    var root = doc.RootElement;
                    if (root.GetProperty("ok").GetBoolean())
                    {
                        _txtReply.Text = (root.GetProperty("reply_text").GetString() ?? "").Replace("\n", Environment.NewLine);
                        _lblStatus.Text = "Gemini API response received. Validating...";
                        await ValidateReplyAsync();
                        return;
                    }
                    var reason = root.TryGetProperty("error", out var ep) ? (ep.GetString() ?? "") : "";
                    _lblStatus.Text = string.IsNullOrWhiteSpace(reason)
                        ? "Gemini API unavailable; copied? Click 'Copy Prompt' for Free Plan web chat."
                        : reason;
                }
                else
                {
                    _lblStatus.Text = "Gemini call failed (" + errStr + "). Use 'Copy Prompt' for Free Plan.";
                }
            }
            finally
            {
                _btnAskGeminiApi.Enabled = true;
            }
        }

        private async Task PasteClipboardAndValidateAsync()
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    _txtReply.Text = Clipboard.GetText();
                }
                else
                {
                    _lblStatus.Text = "Clipboard does not contain text.";
                    return;
                }
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Clipboard read failed: " + ex.Message;
                return;
            }
            await ValidateReplyAsync();
        }

        private async Task ValidateReplyAsync()
        {
            string reply = _txtReply.Text ?? "";
            if (string.IsNullOrWhiteSpace(reply))
            {
                _lastParsed = new ParsedReplyResult { Ok = false, ApplyKind = "empty", SyntaxError = "Reply is empty." };
                UpdateValidationUi(_lastParsed);
                return;
            }

            string script = Path.Combine(_repoRoot, "tools", "ai_prompt_assistant.py");
            if (File.Exists(script))
            {
                string tmpCode = "";
                try
                {
                    var args = new StringBuilder("--parse-reply --reply-stdin");
                    if (!string.IsNullOrWhiteSpace(_initialLayer)) args.Append($" --target-layer \"{_initialLayer}\"");
                    if (!string.IsNullOrWhiteSpace(_initialFunc)) args.Append($" --target-func \"{_initialFunc}\"");
                    string curCode = _codeProvider();
                    if (!string.IsNullOrWhiteSpace(curCode))
                    {
                        tmpCode = Path.Combine(Path.GetTempPath(), $"psb_cur_{Guid.NewGuid():N}.py");
                        File.WriteAllText(tmpCode, curCode, Encoding.UTF8);
                        args.Append($" --code-file \"{tmpCode}\"");
                    }
                    var (ok, stdout, _) = await Task.Run(() => RunPythonTool(script, args.ToString(), reply));
                    if (ok && !string.IsNullOrWhiteSpace(stdout))
                    {
                        _lastParsed = ParseReplyJson(stdout);
                        UpdateValidationUi(_lastParsed);
                        return;
                    }
                }
                catch { }
                finally
                {
                    try { if (!string.IsNullOrEmpty(tmpCode) && File.Exists(tmpCode)) File.Delete(tmpCode); } catch { }
                }
            }

            _lastParsed = ExtractReplyOffline(reply, _initialLayer, _initialFunc);
            UpdateValidationUi(_lastParsed);
        }

        private ParsedReplyResult ParseReplyJson(string jsonText)
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;
            var res = new ParsedReplyResult
            {
                Ok = root.GetProperty("ok").GetBoolean(),
                ApplyKind = root.GetProperty("apply_kind").GetString() ?? "empty",
                ExtractedCode = root.GetProperty("extracted_code").GetString() ?? "",
                SyntaxOk = root.GetProperty("syntax_ok").GetBoolean(),
                SyntaxError = root.TryGetProperty("syntax_error", out var se) ? (se.GetString() ?? "") : "",
            };
            if (root.TryGetProperty("warnings", out var wa))
            {
                foreach (var w in wa.EnumerateArray())
                    res.Warnings.Add(w.GetString() ?? "");
            }
            if (root.TryGetProperty("role_items", out var ra))
            {
                foreach (var item in ra.EnumerateArray())
                {
                    string body = item.GetProperty("body").GetString() ?? "";
                    bool sOk = item.GetProperty("syntax_ok").GetBoolean();
                    bool isStub = item.TryGetProperty("is_stub", out var st) && st.GetBoolean();
                    res.RoleItems.Add(new RoleTempPreviewForm.TempConversionItem
                    {
                        Layer = item.GetProperty("layer").GetString() ?? "",
                        Func = item.GetProperty("func").GetString() ?? "",
                        ProposedPythonBody = body,
                        SyntaxOk = sOk,
                        SyntaxError = item.TryGetProperty("syntax_error", out var rse) ? (rse.GetString() ?? "") : "",
                        SourceKind = "ai_reply",
                        IsSafeDefault = sOk && !isStub,
                        ApplyChecked = sOk && !isStub,
                        Note = isStub ? "AI reply contains stub-like body" : "AI generated role implementation",
                    });
                }
            }
            return res;
        }

        public ParsedReplyResult ApplyOfflineValidationForTest(string rawReply)
        {
            _txtReply.Text = rawReply ?? "";
            _lastParsed = ExtractReplyOffline(rawReply, _initialLayer, _initialFunc);
            UpdateValidationUi(_lastParsed);
            return _lastParsed;
        }

        private void UpdateValidationUi(ParsedReplyResult res)
        {
            bool hasCode = res != null && !string.IsNullOrWhiteSpace(res.ExtractedCode);
            bool canRole = res != null && res.RoleItems.Count > 0;
            int caretLine = _caretLineProvider();

            _txtExtracted.Text = hasCode ? res.ExtractedCode.Replace("\n", Environment.NewLine) : "";
            _btnOpenTempWindow.Visible = _hasRoleMarkers || canRole;
            _btnOpenTempWindow.Enabled = canRole;
            _btnApplyCaret.Enabled = hasCode && res.SyntaxOk;
            _btnApplyCaret.Text = string.Format(T("AiPrompt.BtnInsertLine", "Insert at Cursor (Line {0})"), caretLine);

            if (res == null || !hasCode)
            {
                _btnApplyPrimary.Visible = false;
                _btnApplyPrimary.Enabled = false;
                _lblApplyStep.Text = string.Format(T("AiPrompt.LblApplyTargetLine", "3. Insert 2b -> Line {0}:"), caretLine);
                _lblValidation.ForeColor = Color.Firebrick;
                _lblValidation.Text = $"[Invalid] {res?.SyntaxError ?? "No code extracted."}";
                return;
            }
            if (!res.SyntaxOk)
            {
                _btnApplyPrimary.Visible = false;
                _btnApplyPrimary.Enabled = false;
                _lblApplyStep.Text = string.Format(T("AiPrompt.LblApplyTargetLine", "3. Insert 2b -> Line {0}:"), caretLine);
                _lblValidation.ForeColor = Color.Firebrick;
                _lblValidation.Text = $"[Syntax Error] {res.SyntaxError}";
                return;
            }

            int extractedLines = res.ExtractedCode.Replace("\r\n", "\n").Split('\n').Length;
            string kindTag = canRole
                ? $"{res.RoleItems.Count} StaTable role block(s) ({extractedLines} lines)"
                : (res.ApplyKind == "full_file"
                    ? $"Full module candidate ({extractedLines} lines)"
                    : $"{extractedLines} clean Python line(s) extracted");
            string warnTag = res.Warnings.Count > 0 ? $" | WARN: {res.Warnings[0]}" : "";
            _lblValidation.ForeColor = res.Warnings.Count > 0 ? Color.DarkGoldenrod : Color.DarkGreen;
            _lblValidation.Text = $"[OK] AST valid - {kindTag}{warnTag}";

            if (canRole)
            {
                string targets = string.Join(", ", res.RoleItems.Select(r => $"{r.Layer}.{r.Func}").Take(2));
                if (res.RoleItems.Count > 2) targets += ", ...";
                _lblApplyStep.Text = string.Format(T("AiPrompt.LblApplyRoleTarget", "3. Apply 2b -> {0}:"), targets);
                _btnApplyPrimary.Text = T("AiPrompt.BtnApplyRole", $"Apply Role Block(s) ({res.RoleItems.Count})");
                _btnApplyPrimary.Visible = true;
                _btnApplyPrimary.Enabled = true;
            }
            else if (res.ApplyKind == "full_file")
            {
                _lblApplyStep.Text = string.Format(T("AiPrompt.LblApplyTargetLine", "3. Insert 2b -> Line {0}:"), caretLine);
                _btnApplyPrimary.Text = T("AiPrompt.BtnReplaceEditor", "Replace Whole File");
                _btnApplyPrimary.Visible = true;
                _btnApplyPrimary.Enabled = true;
            }
            else
            {
                _lblApplyStep.Text = string.Format(T("AiPrompt.LblApplyTargetLine", "3. Insert 2b -> Line {0}:"), caretLine);
                _btnApplyPrimary.Visible = false;
                _btnApplyPrimary.Enabled = false;
            }
        }

        private void OpenRoleTempPreview()
        {
            if (_lastParsed == null || _lastParsed.RoleItems.Count == 0) return;
            string tempDir = Path.Combine(_repoRoot, "tmp");
            using var preview = new RoleTempPreviewForm("AI Reply Review", _lastParsed.RoleItems, null, tempDir, null);
            if (preview.ShowDialog(this) != DialogResult.OK) return;

            int applied = 0;
            foreach (var item in preview.SelectedResults)
            {
                if (!string.IsNullOrEmpty(item.Layer) && !string.IsNullOrEmpty(item.Func) && !string.IsNullOrWhiteSpace(item.ProposedPythonBody))
                {
                    ApplyRoleBodyRequested?.Invoke(item.Layer, item.Func, item.ProposedPythonBody);
                    applied++;
                }
            }
            if (applied > 0)
                _lblStatus.Text = $"Applied {applied} AI role block(s) from Temporary Review Window.";
        }

        private void ApplyParsedAtCaret()
        {
            string codeToInsert = !string.IsNullOrWhiteSpace(_txtExtracted.Text)
                ? _txtExtracted.Text
                : (_lastParsed?.ExtractedCode ?? "");
            if (string.IsNullOrWhiteSpace(codeToInsert) || (_lastParsed != null && !_lastParsed.SyntaxOk)) return;
            ApplyCodeRequested?.Invoke(codeToInsert, false);
            _lblStatus.Text = $"Inserted {codeToInsert.Replace("\r\n", "\n").Split('\n').Length} extracted line(s) at cursor.";
        }

        private void ApplyParsedPrimary()
        {
            if (_lastParsed == null || !_lastParsed.SyntaxOk) return;
            if (_lastParsed.RoleItems.Count > 0)
            {
                // When there's a single role item, honor any inline user edits in 2b (_txtExtracted)
                if (_lastParsed.RoleItems.Count == 1 && !string.IsNullOrWhiteSpace(_txtExtracted.Text))
                {
                    var only = _lastParsed.RoleItems[0];
                    ApplyRoleBodyRequested?.Invoke(only.Layer, only.Func, _txtExtracted.Text);
                }
                else
                {
                    foreach (var item in _lastParsed.RoleItems)
                    {
                        if (!string.IsNullOrEmpty(item.Layer) && !string.IsNullOrEmpty(item.Func))
                            ApplyRoleBodyRequested?.Invoke(item.Layer, item.Func, item.ProposedPythonBody);
                    }
                }
                _lblStatus.Text = $"Applied {_lastParsed.RoleItems.Count} role block(s) to markers.";
                return;
            }
            if (_lastParsed.ApplyKind == "full_file")
            {
                string fullCode = !string.IsNullOrWhiteSpace(_txtExtracted.Text)
                    ? _txtExtracted.Text
                    : _lastParsed.ExtractedCode;
                var confirm = MessageBox.Show(
                    this,
                    T("AiPrompt.MsgConfirmReplaceAll", "Replace the entire Python editor text with the validated AI code?"),
                    Text,
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (confirm != DialogResult.Yes) return;
                ApplyCodeRequested?.Invoke(fullCode, true);
                _lblStatus.Text = "Replaced entire editor content with AI code.";
                return;
            }
            ApplyParsedAtCaret();
        }

        private static (bool ok, string stdout, string stderr) RunPythonTool(string scriptPath, string args, string stdinText)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "python",
                    Arguments = $"\"{scriptPath}\" {args}",
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardInputEncoding = Encoding.UTF8,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                psi.Environment["PYTHONIOENCODING"] = "utf-8";
                using var proc = Process.Start(psi);
                if (proc == null) return (false, "", "Failed to start python.");
                if (stdinText != null)
                {
                    proc.StandardInput.Write(stdinText);
                }
                proc.StandardInput.Close();
                string outStr = proc.StandardOutput.ReadToEnd();
                string errStr = proc.StandardError.ReadToEnd();
                proc.WaitForExit(15000);
                return (proc.ExitCode == 0, outStr, errStr);
            }
            catch (Exception ex)
            {
                return (false, "", ex.Message);
            }
        }
    }
}
