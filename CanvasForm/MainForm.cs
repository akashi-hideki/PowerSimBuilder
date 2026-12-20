using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;


namespace PowerSimBuilder
{
    /// <summary>
    /// アプリケーションのメインフォームクラス
    /// 作成日: 2025-08-12
    /// 注意点: ユーザーインターフェイスと主要ロジックを統合
    /// </summary>
    public partial class MainForm : Form
    {
        private CanvasManager _canvasManager;
        private List<ComponentDescriptor> _components;
        private DesignCanvas designCanvas1;
        private ComponentPalette componentPalette1;
        private string _currentProjectPath = "";
        private List<EventScheduleEntry> _eventSchedule = new List<EventScheduleEntry>();
        private StatusStrip _projectStatusStrip;
        private ToolStripStatusLabel _lblProjectNameStatus;
        private ToolStripButton _btnCopyProjectPath;
        private ToolStripStatusLabel _lblProjectPathCopied;
        private ProjectSimulationWorkspace _projectWorkspace;
        private string _lastExternalGeneratedDir = "";

        private ProjectSimulationWorkspace ActiveWorkspace
        {
            get
            {
                if (_projectWorkspace == null)
                    _projectWorkspace = ProjectSimulationWorkspace.CreateDraft();
                return _projectWorkspace;
            }
        }

        /// <summary>
        /// メインフォームのコンストラクタ
        /// 注意点: UIコンポーネントとイベントハンドラを初期化
        /// </summary>
        public MainForm()
        {
            InitializeComponent();
            EnsureSystematicMenuBar();
            SetupLanguageMenu();
            InitProjectPathStatusStrip();
        }

        private void InitProjectPathStatusStrip()
        {
            _lblProjectNameStatus = new ToolStripStatusLabel
            {
                Name = "lblProjectNameStatus",
                IsLink = true,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Alignment = ToolStripItemAlignment.Right,
            };
            _lblProjectNameStatus.Click += (_, __) => CopyCurrentProjectPathToClipboard();

            _btnCopyProjectPath = new ToolStripButton
            {
                Name = "btnCopyProjectPath",
                Text = I18n.T("ProjectPath.BtnCopy"),
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                Alignment = ToolStripItemAlignment.Right,
            };
            _btnCopyProjectPath.Click += (_, __) => CopyCurrentProjectPathToClipboard();

            _lblProjectPathCopied = new ToolStripStatusLabel
            {
                Name = "lblProjectPathCopied",
                ForeColor = Color.DarkGreen,
                Alignment = ToolStripItemAlignment.Right,
                Text = "",
            };

            if (MainMenuStrip != null)
            {
                MainMenuStrip.ShowItemToolTips = true;
                // Right-aligned items are laid out right-to-left in MenuStrip
                MainMenuStrip.Items.Add(_btnCopyProjectPath);
                MainMenuStrip.Items.Add(_lblProjectNameStatus);
                MainMenuStrip.Items.Add(_lblProjectPathCopied);
            }
            else
            {
                _projectStatusStrip = new StatusStrip
                {
                    Name = "projectPathStatusStrip",
                    Dock = DockStyle.Bottom,
                    SizingGrip = false,
                    ShowItemToolTips = true,
                };
                _projectStatusStrip.Items.Add(_lblProjectNameStatus);
                _projectStatusStrip.Items.Add(new ToolStripSeparator());
                _projectStatusStrip.Items.Add(_btnCopyProjectPath);
                _projectStatusStrip.Items.Add(_lblProjectPathCopied);
                Controls.Add(_projectStatusStrip);
            }

            UpdateProjectPathStatus();
        }

        private void UpdateProjectPathStatus()
        {
            if (_lblProjectNameStatus == null) return;
            string fullPath = _currentProjectPath ?? "";
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                _lblProjectNameStatus.Text = I18n.T("ProjectPath.Label", I18n.T("ProjectPath.Unsaved"));
                _lblProjectNameStatus.ToolTipText = "";
                if (_btnCopyProjectPath != null) _btnCopyProjectPath.Enabled = false;
            }
            else
            {
                string displayName = Path.GetFileName(fullPath);
                _lblProjectNameStatus.Text = I18n.T("ProjectPath.Label", displayName);
                _lblProjectNameStatus.ToolTipText = fullPath;
                if (_btnCopyProjectPath != null) _btnCopyProjectPath.Enabled = true;
            }
            if (_lblProjectPathCopied != null) _lblProjectPathCopied.Text = "";
        }

        internal string CopyCurrentProjectPathToClipboard()
        {
            string fullPath = _currentProjectPath ?? "";
            if (string.IsNullOrWhiteSpace(fullPath)) return "";
            try { Clipboard.SetText(fullPath); } catch { }
            if (_lblProjectPathCopied != null)
                _lblProjectPathCopied.Text = I18n.T("ProjectPath.Copied", fullPath);
            return fullPath;
        }
        /// <summary>
        /// Adds the language selector to the Language menu on the MenuStrip (or toolbar fallback).
        /// Changing the language writes settings.json and asks the user to
        /// restart (real-time refresh is out of scope; matches StaTable).
        /// </summary>
        private void SetupLanguageMenu()
        {
            var enItem = new ToolStripMenuItem(I18n.T("I18n.LangEnglish"))
            {
                Checked = I18n.CurrentLanguage == "en"
            };
            enItem.Click += (s, e) => OnChangeLanguage("en");

            var zhItem = new ToolStripMenuItem(I18n.T("I18n.LangChinese"))
            {
                Checked = I18n.CurrentLanguage == "zh"
            };
            zhItem.Click += (s, e) => OnChangeLanguage("zh");

            if (_menuLanguage != null)
            {
                _menuLanguage.DropDownItems.Clear();
                _menuLanguage.DropDownItems.Add(enItem);
                _menuLanguage.DropDownItems.Add(zhItem);
                return;
            }

            if (toolStrip1 == null) return;
            var langMenu = new ToolStripDropDownButton
            {
                Name = "languageButton",
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                Text = I18n.T("I18n.LangMenu"),
                ToolTipText = "Language / 语言"
            };
            langMenu.DropDownItems.Add(enItem);
            langMenu.DropDownItems.Add(zhItem);
            toolStrip1.Items.Add(langMenu);
        }

        /// <summary>
        /// Shows a small modal dialog with "Restart" and "Cancel" buttons.
        /// MessageBox cannot rename its OK button, so we build a tiny Form.
        /// </summary>
        private bool ShowRestartConfirmDialog()
        {
            using var form = new Form
            {
                Text = I18n.T("I18n.MsgRestartTitle"),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                ClientSize = new Size(440, 170),
                Font = this.Font,
                AutoScaleMode = AutoScaleMode.Font
            };

            var label = new Label
            {
                Text = I18n.T("I18n.MsgRestartToApply"),
                AutoSize = false,
                Dock = DockStyle.Fill,
                Padding = new Padding(12),
                TextAlign = ContentAlignment.MiddleLeft
            };

            var btnRestart = new Button
            {
                Text = I18n.T("I18n.BtnRestart"),
                DialogResult = DialogResult.OK,
                Size = new Size(110, 30),
                Margin = new Padding(6)
            };

            var btnCancel = new Button
            {
                Text = I18n.T("Common.BtnCancel"),
                DialogResult = DialogResult.Cancel,
                Size = new Size(110, 30),
                Margin = new Padding(6)
            };

            var buttonPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                Height = 50,
                Padding = new Padding(8)
            };
            buttonPanel.Controls.Add(btnCancel);
            buttonPanel.Controls.Add(btnRestart);

            form.Controls.Add(label);
            form.Controls.Add(buttonPanel);
            form.AcceptButton = btnRestart;
            form.CancelButton = btnCancel;

            return form.ShowDialog(this) == DialogResult.OK;
        }

        private void OnChangeLanguage(string lang)
        {
            if (I18n.CurrentLanguage == lang) return;

            if (_canvasManager != null && _canvasManager.IsModified)
            {
                var warn = MessageBox.Show(
                    I18n.T("I18n.MsgRestartWithUnsaved"),
                    I18n.T("I18n.MsgRestartTitle"),
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning);
                if (warn != DialogResult.OK) return;
            }

            if (ShowRestartConfirmDialog())
            {
                AppSettings.Language = lang;
                AppSettings.Save();
                Application.Restart();
                Environment.Exit(0);
            }
        }

        /// <summary>
        /// Load Event Override
        /// </summary>
        /// <param name="e"></param>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // v1.15.0: scan user_components/*/subsystem.py BEFORE palette init
            // so exported subsystems (OvenController, etc.) appear in the palette.

            // デザインキャンバスとコンポーネントパレットの初期化
            designCanvas1 = new DesignCanvas();
            componentPalette1 = new ComponentPalette();

            // v1.15.0: load exported subsystems into the palette
            try
            {
                var cwd = Directory.GetCurrentDirectory();
                var ucDir = System.IO.Path.Combine(cwd, "user_components");

                int pyCount = 0;
                try
                {
                    pyCount = Directory.GetFiles(ucDir, "subsystem.py",
                        SearchOption.AllDirectories).Length;
                }
                catch (Exception) { /* user_components may not exist */ }

                var subsystemDescs = SubsystemComponentScanner.LoadAllSubsystemDescriptors(cwd, AppSettings.SharedSubsystemsRoot);

                int paletteBefore = componentPalette1.AvailableComponents.Count;
                int addOk = 0, addFail = 0;
                string failMsg = "";
                foreach (var sd in subsystemDescs)
                {
                    try
                    {
                        componentPalette1.AddComponent(sd);
                        addOk++;
                    }
                    catch (Exception ex2)
                    {
                        addFail++;
                        failMsg += ex2.GetType().Name + ": " + ex2.Message + "\n";
                    }
                }
                int paletteAfter = componentPalette1.AvailableComponents.Count;

                var dbgPath = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(), "subsystem_debug.log");
                System.IO.File.AppendAllText(dbgPath,
                    $"[{DateTime.Now:HH:mm:ss}] cwd={cwd}\n" +
                    $"  subsystem.py count={pyCount}\n" +
                    $"  descriptors count={subsystemDescs.Count}\n" +
                    $"  AddComponent ok={addOk} fail={addFail}\n");

            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "LoadSubsystemDescriptors failed: " + ex.Message);
            }

// コントロールの置換前にサイズを設定
            designCanvas1.Size = canvasPanel.Size;
            componentPalette1.Size = palettePanel.Size;

            // ダブルバッファリングを有効化（ちらつき防止）
            // designCanvas1.DoubleBuffered = true;
            SetDoubleBuffered(componentPalette1);

            // コントロールの置換
            InitializeTabbedCanvasHost(canvasPanel, designCanvas1);
            InitializePaletteHost(palettePanel, componentPalette1);

            InitializeRuntimeComponents();
            RegisterRootTabSession();
            CheckPythonAtStartup();

            // 境界線の設定
            designCanvas1.BorderStyle = BorderStyle.FixedSingle;
            designCanvas1.BackColor = Color.White;

            // レイアウトを一時的に停止
            this.SuspendLayout();

            // コンポーネントの初期配置
            designCanvas1.ArrangeComponents();

            // レイアウトを再開
            this.ResumeLayout(true);
            this.PerformLayout();
            Test_HandleCommandLineProject();
        }

        // ダブルバッファリングを設定するヘルパーメソッド
        private void SetDoubleBuffered(Control control)
        {
            if (SystemInformation.TerminalServerSession) return;

            System.Reflection.PropertyInfo prop =
                typeof(Control).GetProperty(
                    "DoubleBuffered",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance);

            if (prop != null)
            {
                prop.SetValue(control, true, null);
            }
        }
        private void ReplaceControl(Panel placeholder, Control realControl)
        {
            // 基本プロパティのコピー
            realControl.Dock = placeholder.Dock;
            realControl.Location = placeholder.Location;
            realControl.Size = placeholder.Size;
            realControl.Anchor = placeholder.Anchor;
            realControl.Margin = placeholder.Margin;
            realControl.Visible = placeholder.Visible;

            // 背景色のコピー
            realControl.BackColor = placeholder.BackColor;

            // Panel の場合のみ BorderStyle をコピー
            if (realControl is Panel panel)
            {
                panel.BorderStyle = placeholder.BorderStyle;
            }
            // FlowLayoutPanel の場合は独自の方法で境界線を処理（後述）

            var parent = placeholder.Parent;
            int index = parent.Controls.IndexOf(placeholder);

            parent.Controls.Remove(placeholder);
            parent.Controls.Add(realControl);
            parent.Controls.SetChildIndex(realControl, index);

            placeholder.Dispose();
        }
        private void InitializeRuntimeComponents()
        {
            InitializeEventHandlers();

            _components = ComponentPaletteStorage.LoadOrCreateDefault();
            var existingPaletteItems = componentPalette1.AvailableComponents;
            if (existingPaletteItems == null || existingPaletteItems.Count == 0)
            {
                componentPalette1.AvailableComponents = _components;
            }
            else
            {
                var merged = new List<ComponentDescriptor>(_components);
                foreach (var c in existingPaletteItems)
                {
                    if (!merged.Any(x => x.Name == c.Name))
                        merged.Add(c);
                }
                componentPalette1.AvailableComponents = merged;
            }

            _canvasManager = new CanvasManager(designCanvas1, componentPalette1);
            SubscribeToEvents();
            componentPalette1.EditSubsystemRequested += (_, subName) => OpenSubsystemTab(subName, null, _activeTab);
            componentPalette1.ReregisterSubsystemRequested += (_, subName) => ReregisterSubsystem(subName);
            componentPalette1.VersionHistoryRequested += (_, subName) => ShowSubsystemVersionHistory(subName);
            componentPalette1.ExportPackageRequested += (_, subName) => ExportSubsystemPackage(subName);
            designCanvas1.PackageFileDropped += (_, filePath) => ImportDroppedSubsystemPackage(filePath);
            this.Shown += OnPsblogImportTestShown;
            EnsureSubsystemMenu();
            RefreshPaletteCategoryFilterItems();
            ApplyActivePaletteTabView();
            SyncPaletteBottomReserve();
        }
        /// <summary>
        /// イベントハンドラを初期化
        /// 注意点: ツールバーボタンとプロパティグリッドのイベントを登録
        /// </summary>

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // [v1.10.2] Ctrl+N: New Project
            if (keyData == (Keys.Control | Keys.N))
            {
                newProjectButton_Click(this, EventArgs.Empty);
                return true;
            }
            if (keyData == (Keys.Control | Keys.W) && _activeTab != null && !_activeTab.IsRoot)
            {
                CloseSubsystemTab(_activeTab);
                return true;
            }
            if (keyData == (Keys.Control | Keys.Shift | Keys.D))
            {
                I18nDumpUi.DumpAllForms();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void InitializeEventHandlers()
        {
            addButton.Click += addComponentButton_Click; // 追加: イベントハンドラ登録
            saveButton.Click += saveButton_Click;
            saveAsButton.Click += saveAsButton_Click;
            loadButton.Click += loadButton_Click;
            undoButton.Click += undoButton_Click;
            redoButton.Click += redoButton_Click;
            createSimButton.Click += createSimButton_Click;
            arrangeButton.Click += arrangeButton_Click;
            staTableImportButton.Click += staTableImportButton_Click;
            editButton.Click += editPaletteButton_Click;
            removePalletButton.Click += deletePaletteButton_Click;
            propertyGrid1.PropertyValueChanged += propertyGrid1_PropertyValueChanged;

            // Organize Quick-Access Toolbar (toolStrip1) in systematic left-to-right workflow order:
            //   1) Project (New / Load / Save)
            //   2) Edit & Canvas (Undo / Redo / Edit Parameters / Arrange)
            //   3) Controller & Subsystems (StaTable Import / Register Subsystem appended in EnsureSubsystemMenu)
            //   4) Simulate & Archive (Create Simulation / Simulation Archive dropdown appended in EnsureSubsystemMenu)
            var newProjectButton = new ToolStripButton
            {
                Name = "newProjectButton",
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                Text = I18n.T("MainForm.BtnNewProject"),
            };
            newProjectButton.Click += newProjectButton_Click;

            var paramsEditButton = new ToolStripButton
            {
                Name = "paramsEditButton",
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                Text = I18n.T("MainForm.BtnParametersEdit"),
            };
            paramsEditButton.Click += paramsEditButton_Click;

            toolStrip1.SuspendLayout();
            toolStrip1.GripStyle = ToolStripGripStyle.Hidden;
            toolStrip1.Items.Clear();
            toolStrip1.Items.AddRange(new ToolStripItem[]
            {
                newProjectButton,
                loadButton,
                saveButton,
                new ToolStripSeparator(),
                undoButton,
                redoButton,
                paramsEditButton,
                arrangeButton,
                new ToolStripSeparator(),
                createSimButton,
            });
            staTableImportButton.Visible = false;
            toolStrip1.ResumeLayout(true);
        }

        private static void TraceDiag(string msg)
        {
            // [v1.10.1] TraceDiag: no-op in Release
#if DEBUG

            var path = System.Environment.GetEnvironmentVariable("PSB_TRACE_LOG");
            if (string.IsNullOrEmpty(path)) return;
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] [tid={System.Threading.Thread.CurrentThread.ManagedThreadId}] [MainForm] {msg}\n";
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    using var fs = new System.IO.FileStream(
                        path, System.IO.FileMode.Append, System.IO.FileAccess.Write,
                        System.IO.FileShare.ReadWrite);
                    var bytes = System.Text.Encoding.UTF8.GetBytes(line);
                    fs.Write(bytes, 0, bytes.Length);
                    return;
                }
                catch (System.IO.IOException)
                {
                    System.Threading.Thread.Sleep(5);
                }
                catch { return; }
            }
                    #endif
        }

        /// <summary>
        /// [v1.10.2] Start a fresh project: clear Canvas / connections / state.
        /// Prompts to discard unsaved changes when IsModified is true.
        /// </summary>
        private void newProjectButton_Click(object? sender, EventArgs e)
        {
            bool anyModified = _tabs.Count > 0
                ? _tabs.Any(t => t.Manager != null && t.Manager.IsModified)
                : _canvasManager.IsModified;
            if (anyModified)
            {
                var result = MessageBox.Show(this,
                    I18n.T("MainForm.MsgConfirmNewProject"),
                    I18n.T("MainForm.NewProjectTitle"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (result != DialogResult.Yes) return;
            }

            CloseAllSubsystemTabs(forceDiscard: true);
            _currentProjectPath = "";
            UpdateProjectPathStatus();
            _projectWorkspace = ProjectSimulationWorkspace.CreateDraft();
            _lastExternalGeneratedDir = "";
            _currentTEnd = 5.0;
            _canvasManager.Clear();  // clears _components, _connections, Canvas, IsModified=false
            _editingSubsystemName = "";
            SaveCurrentActiveTabState();
            RefreshTabTitle(_rootTab);
            UpdateEditingTitle("");
            UpdateSaveStatus();
        }

        private void importPsblogButton_Click(object? sender, EventArgs e)
        {
            using var dlg = new PsblogImportForm();
            var _dlgResult = dlg.ShowDialog(this);
            TraceDiag($"[import] ShowDialog returned {_dlgResult}, Result null? {dlg.Result == null}");
            if (_dlgResult != DialogResult.OK || dlg.Result == null) return;

            var result = dlg.Result;
            var baseDescriptor = ComponentDescriptorDictionary.Descriptors["Recorded Signal"];
            int x = 200, y = 200, added = 0;
            var addedVarNames = new System.Collections.Generic.List<string>();

            // U1: capture the ComponentControl that AddComponent just created,
            // so we can give it a descriptive name like 'RecordedSignal [g_system_tick]'.
            ComponentControl? lastAdded = null;
            void CaptureAdded(object? s, ComponentEventArgs args) => lastAdded = args.Component;

            designCanvas1.ComponentAdded += CaptureAdded;
            try
            {
                foreach (var varName in result.SelectedVariables)
                {
                    var clonedParams = new System.Collections.Generic.List<ParameterDescriptor>();
                    foreach (var p in baseDescriptor.Parameters)
                    {
                        clonedParams.Add(new ParameterDescriptor
                        {
                            Name = p.Name,
                            Type = p.Type,
                            DefaultValue = p.Name == "psblog_path" ? result.PsblogPath
                                         : p.Name == "var_name" ? (object)varName
                                         : p.DefaultValue,
                        });
                    }

                    var descriptor = new ComponentDescriptor
                    {
                        Name = baseDescriptor.Name,
                        Type = baseDescriptor.Type,
                        Category = baseDescriptor.Category,
                        Parameters = clonedParams,
                        InputPorts = baseDescriptor.InputPorts,
                        OutputPorts = baseDescriptor.OutputPorts,
                    };

                    lastAdded = null;
                    designCanvas1.AddComponent(descriptor, new Point(x, y));
                    if (lastAdded != null)
                    {
                        lastAdded.InstanceName = "RecordedSignal [" + varName + "]";
                    }
                    addedVarNames.Add(varName);
                    added++;
                    x += 180;
                    if (x > 800) { x = 200; y += 120; }

                    if (result.PlaceInferredComponents
                        && result.ProposedComponents.TryGetValue(varName, out var proposedType)
                        && !string.IsNullOrEmpty(proposedType))
                    {
                        ComponentDescriptor? propDesc = null;
                        foreach (var d in ComponentDescriptorDictionary.Descriptors.Values)
                        {
                            if (string.Equals(d.Type, proposedType, StringComparison.OrdinalIgnoreCase))
                            {
                                propDesc = d;
                                break;
                            }
                        }
                        if (propDesc != null)
                            designCanvas1.AddComponent(propDesc, new Point(x, y + 100));
                    }
                }
            }
            finally
            {
                designCanvas1.ComponentAdded -= CaptureAdded;
            }

            // Pattern A diagnostics: log the state right before ArrangeComponents.
            var _traceLog = System.Environment.GetEnvironmentVariable("PSB_TRACE_LOG");
            if (!string.IsNullOrEmpty(_traceLog))
            {
                try
                {
                    var _canvasCount = designCanvas1.Controls.Count;
                    var _first = designCanvas1.Controls.Count > 0 ? designCanvas1.Controls[0].GetType().Name : "(none)";
                    System.IO.File.AppendAllText(_traceLog,
                        $"[{DateTime.Now:HH:mm:ss.fff}] psblogImport: added={added} "
                        + $"vars={addedVarNames.Count} canvasControls={_canvasCount} first={_first} "
                        + $"canvasSize={designCanvas1.Width}x{designCanvas1.Height} "
                        + $"visible={designCanvas1.Visible}\n");
                }
                catch { /* diagnostics must not break the flow */ }
            }

            // === [v1.10.x] パレットへの一括登録 ===
            if (result.AddToPalette && addedVarNames.Count > 0)
            {
                int paletteAdded = 0;
                foreach (var varName in addedVarNames)
                {
                    var palParams = new System.Collections.Generic.List<ParameterDescriptor>();
                    foreach (var p in baseDescriptor.Parameters)
                    {
                        palParams.Add(new ParameterDescriptor
                        {
                            Name = p.Name,
                            Type = p.Type,
                            DefaultValue = p.Name == "psblog_path" ? (object)result.PsblogPath
                                         : p.Name == "var_name" ? (object)varName
                                         : p.DefaultValue,
                        });
                    }
                    string baseName = "RecordedSignal [" + varName + "]";
                    string uniqueName = baseName;
                    int suffix = 2;
                    while (componentPalette1.AvailableComponents.Any(d =>
                        string.Equals(d.Name, uniqueName, StringComparison.OrdinalIgnoreCase)))
                    {
                        uniqueName = baseName + " (" + suffix + ")";
                        suffix++;
                    }
                    var palDescriptor = new ComponentDescriptor
                    {
                        Name = uniqueName,
                        Type = baseDescriptor.Type,
                        Category = "Signal Log",
                        Parameters = palParams,
                        InputPorts = baseDescriptor.InputPorts,
                        OutputPorts = baseDescriptor.OutputPorts,
                    };
                    componentPalette1.AddComponent(palDescriptor);
                    paletteAdded++;
                }
                ComponentPaletteStorage.SaveDescriptors(componentPalette1.AvailableComponents);
                TraceDiag($"[import] palette added: {paletteAdded}");
            }
            
            designCanvas1.ArrangeComponents();

            // U3: include variable names in the completion message.
            var varList = string.Join(", ", addedVarNames);
            MessageBox.Show(this,
                I18n.T("PsblogImport.CompleteWithVars", added, varList),
                I18n.T("PsblogImport.Title"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OnPsblogImportTestShown(object? sender, EventArgs e)
        {
            var path = Environment.GetEnvironmentVariable("PSB_PSBLOG_IMPORT");
            if (string.IsNullOrEmpty(path)) return;
            // [v1.10.1] Require explicit E2E flag to avoid accidental auto-open
            // when a developer forgot to unset PSB_PSBLOG_IMPORT.
            var e2eFlag = Environment.GetEnvironmentVariable("PSB_E2E_TEST");
            if (e2eFlag != "1")
            {
                Test_Log("PSB_PSBLOG_IMPORT set but PSB_E2E_TEST != 1; skipping auto-open");
                return;
            }
            Test_Log("PSB_PSBLOG_IMPORT: " + path);
            BeginInvoke(new Action(() =>
            {
                using var dlg = new PsblogImportForm();
                dlg.Test_LoadLog(path);
                dlg.ShowDialog(this);
                Test_Log("PsblogImportForm closed: vars=" + dlg.Test_VariableCount);
            }));
        }

        private void saveGroupButton_Click(object sender, EventArgs e)
        {
            var selected = designCanvas1.SelectedComponents;
            if (selected == null || selected.Count == 0)
            {
                MessageBox.Show(this, I18n.T("MainForm.MsgSaveGroupNoSelection"),
                    I18n.T("MainForm.SaveGroupDialogTitle"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using var dlg = new SaveFileDialog
            {
                Title = I18n.T("MainForm.SaveGroupDialogTitle"),
                Filter = "PowerSimBuilder Group (*.psbgroup)|*.psbgroup",
                DefaultExt = GroupManager.Extension,
                AddExtension = true,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var groupName = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
                var group = GroupManager.Extract(groupName, selected, _canvasManager.GetAllConnections());
                GroupManager.Save(dlg.FileName, group);
                MessageBox.Show(this, I18n.T("MainForm.MsgSaveGroupOk", dlg.FileName),
                    I18n.T("MainForm.SaveGroupDialogTitle"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message,
                    I18n.T("Common.MsgTitleError"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void loadGroupButton_Click(object sender, EventArgs e)
        {
            using var dlg = new OpenFileDialog
            {
                Title = I18n.T("MainForm.LoadGroupDialogTitle"),
                Filter = "PowerSimBuilder Group (*.psbgroup)|*.psbgroup",
                DefaultExt = GroupManager.Extension,
                CheckFileExists = true,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                // Offset: place group 50px to the right/down from canvas origin.
                var offset = new System.Drawing.Point(50, 50);
                var (comps, conns) = GroupManager.LoadAndAppend(
                    dlg.FileName, _canvasManager, offset);
                MessageBox.Show(this,
                    I18n.T("MainForm.MsgLoadGroupOk",
                        string.Format("{0} ({1} components, {2} connections)",
                            System.IO.Path.GetFileName(dlg.FileName), comps, conns)),
                    I18n.T("MainForm.LoadGroupDialogTitle"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message,
                    I18n.T("Common.MsgTitleError"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        /// <summary>
        /// イベント購読を設定
        /// 注意点: キャンバス管理クラスのイベントを購読
        /// </summary>
        private void SubscribeToEvents()
        {
            componentPalette1.ComponentSelected += ComponentPalette_ComponentSelected;
        }

        /// <summary>
        /// コンポーネントパレット選択イベント
        /// 注意点: 追加ボタンの有効状態を更新
        /// </summary>
        private void ComponentPalette_ComponentSelected(object sender, EventArgs e)
        {
            editButton.Enabled = (componentPalette1.SelectedComponent != null);
            LogcatTraceHelper.Instance.SimpleMessage("Pallet Event", "pallet Selected ");
        }

        /// <summary>
        /// コンポーネント追加ボタンクリック
        /// 注意点: カスタムコンポーネント追加フォームを表示
        /// </summary>
        private void addComponentButton_Click(object sender, EventArgs e)
        {
            using (var form = new AddComponentForm())
            {
                if (form.ShowDialog() == DialogResult.OK && form.ResultComponent != null)
                {
                    componentPalette1.AddComponent(form.ResultComponent);
                    ComponentPaletteStorage.SaveDescriptors(componentPalette1.AvailableComponents);
                }
            }
        }

        /// <summary>
        /// キャンバス変更イベント
        /// 注意点: 保存状態とUNDO/REDOボタンを更新
        /// </summary>
        private void CanvasManager_CanvasModified(object sender, EventArgs e)
        {
            UpdateSaveStatus();
            UpdateUndoRedoButtons();
            RefreshCanvasPlotBadges();
        }

        /// <summary>
        /// 選択変更イベント
        /// 注意点: プロパティグリッドに選択オブジェクトを表示
        /// </summary>
        private void CanvasManager_SelectionChanged(object sender, EventArgs e)
        {
            propertyGrid1.SelectedObject = _canvasManager.SelectedComponent?.Parameters;
            UpdateDeleteButton();
        }
        /// <summary>
        /// コンポーネント編集ボタンクリック
        /// 注意点: パレットで選択中のコンポーネントをキャンバスに追加
        /// </summary>

        private void editPaletteButton_Click(object sender, EventArgs e)
        {
            if (componentPalette1.SelectedComponent == null)
            {
                MessageBox.Show(I18n.T("MainForm.MsgSelectToEdit"), I18n.T("Common.MsgTitleInfo"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // キャンバスで使用中のコンポーネントがあるかチェック（開いている全タブを対象）
            bool isUsedInCanvas = _tabs.Count > 0
                ? _tabs.Any(t => t.Manager != null && t.Manager.GetAllComponents().Any(c => c.Descriptor == componentPalette1.SelectedComponent))
                : _canvasManager.GetAllComponents().Any(c => c.Descriptor == componentPalette1.SelectedComponent);

            if (isUsedInCanvas)
            {
                MessageBox.Show(I18n.T("MainForm.MsgInUseEdit"), I18n.T("Common.MsgTitleError"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            using (var form = new AddComponentForm(componentPalette1.SelectedComponent))
            {
                if (form.ShowDialog() == DialogResult.OK && form.ResultComponent != null)
                {
                    // パレットを更新
                    componentPalette1.UpdateComponent(componentPalette1.SelectedComponent, form.ResultComponent);

                    // 変更を保存
                    ComponentPaletteStorage.SaveDescriptors(componentPalette1.AvailableComponents);

                    MessageBox.Show(I18n.T("MainForm.MsgUpdated"), I18n.T("Common.MsgTitleSuccess"),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        // パレットアイテム削除
        private void deletePaletteButton_Click(object sender, EventArgs e)
        {
            if (componentPalette1.SelectedComponent == null)
            {
                MessageBox.Show(I18n.T("MainForm.MsgSelectToDelete"), I18n.T("Common.MsgTitleInfo"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // キャンバスで使用中のコンポーネントがあるかチェック（開いている全タブを対象）
            bool isUsedInCanvas = _tabs.Count > 0
                ? _tabs.Any(t => t.Manager != null && t.Manager.GetAllComponents().Any(c => c.Descriptor == componentPalette1.SelectedComponent))
                : _canvasManager.GetAllComponents().Any(c => c.Descriptor == componentPalette1.SelectedComponent);

            if (isUsedInCanvas)
            {
                MessageBox.Show(I18n.T("MainForm.MsgInUseDelete"), I18n.T("Common.MsgTitleError"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var result = MessageBox.Show(
                I18n.T("MainForm.MsgDeleteConfirm", componentPalette1.SelectedComponent.Name),
                I18n.T("Common.MsgTitleConfirm"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (result == DialogResult.Yes)
            {
                componentPalette1.RemoveComponent(componentPalette1.SelectedComponent);

                // 変更を保存
                ComponentPaletteStorage.SaveDescriptors(componentPalette1.AvailableComponents);

                MessageBox.Show(I18n.T("MainForm.MsgDeleted"), I18n.T("Common.MsgTitleSuccess"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        /// <summary>
        /// 保存ボタンクリック
        /// 注意点: JSON形式でシステム構成を保存
        /// </summary>
        private void saveButton_Click(object sender, EventArgs e)
        {
            if (_activeTab != null && !_activeTab.IsRoot)
            {
                ApplySubsystemTab(_activeTab, showSuccessToast: true);
                return;
            }

            // Ensure MainForm is active before opening modal dialog.
            this.BringToFront();
            this.Activate();

            using (var dialog = new SaveFileDialog())
            {
                dialog.Title = I18n.T("MainForm.SaveDialogTitle");
                dialog.Filter = "PowerSimBuilder Project (*.psbproj)|*.psbproj|JSON (legacy) (*.json)|*.json";
                dialog.DefaultExt = ProjectArchive.Extension;
                dialog.FileName = "project" + ProjectArchive.Extension;
                var workspaceProjects = Path.Combine(AppSettings.WorkspaceRoot, "projects");
                try { Directory.CreateDirectory(workspaceProjects); } catch { }
                dialog.InitialDirectory = Directory.Exists(workspaceProjects)
                    ? workspaceProjects
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                try
                {
                    SaveProjectToPath(dialog.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(I18n.T("MainForm.MsgSaveFail", ex.Message), I18n.T("Common.MsgTitleError"),
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void saveAsButton_Click(object sender, EventArgs e)
        {
            // Save As: always enabled, ignores IsModified.
            this.BringToFront();
            this.Activate();
            using (var dialog = new SaveFileDialog())
            {
                dialog.Title = I18n.T("MainForm.SaveAsDialogTitle");
                dialog.Filter = "PowerSimBuilder Project (*.psbproj)|*.psbproj|JSON (legacy) (*.json)|*.json";
                dialog.DefaultExt = ProjectArchive.Extension;
                dialog.FileName = "project" + ProjectArchive.Extension;
                var workspaceProjects = Path.Combine(AppSettings.WorkspaceRoot, "projects");
                try { Directory.CreateDirectory(workspaceProjects); } catch { }
                dialog.InitialDirectory = Directory.Exists(workspaceProjects)
                    ? workspaceProjects
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    SaveProjectToPath(dialog.FileName);
                    this.Activate();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(I18n.T("MainForm.MsgSaveFail", ex.Message), I18n.T("Common.MsgTitleError"),
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        /// <summary>
        /// Save current canvas to path (ZIP if .psbproj, JSON otherwise).
        /// Extracted from saveButton_Click for headless automation.
        /// </summary>
        private MenuStrip _mainMenuStrip;
        private ToolStripMenuItem _menuSave;
        private ToolStripMenuItem _menuUndo;
        private ToolStripMenuItem _menuRedo;
        private ToolStripMenuItem _menuLanguage;
        private Button _subsystemLibraryPaletteButton;
        private Panel _paletteHostPanel;
        private Panel _paletteBottomReserve;
        private Panel _paletteCategoryBar;
        private Panel _mcuWizardBanner;
        private TabControl _paletteTabStrip;
        private ComboBox _cmbPaletteCategory;
        private bool _updatingPaletteCategories;
        private double _currentTEnd = 5.0;

        private void InitializePaletteHost(Panel placeholder, ComponentPalette palette)
        {
            var host = new Panel
            {
                Name = "paletteHostPanel",
                Dock = placeholder.Dock,
                Location = placeholder.Location,
                Size = placeholder.Size,
                Anchor = placeholder.Anchor,
                Margin = placeholder.Margin,
                BackColor = placeholder.BackColor,
                BorderStyle = placeholder.BorderStyle,
            };
            ReplaceControl(placeholder, host);
            _paletteHostPanel = host;

            _paletteTabStrip = new TabControl
            {
                Name = "tabPaletteMode",
                Dock = DockStyle.Top,
                Height = 27,
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
            };
            var tpStd = new TabPage(T("Palette.TabComponents", "Standard / Plant")) { Name = "tabPageStandard" };
            var tpMcu = new TabPage(T("Palette.TabMcuPeripherals", "MCU Peripherals")) { Name = "tabPageMcu" };
            _paletteTabStrip.TabPages.Add(tpStd);
            _paletteTabStrip.TabPages.Add(tpMcu);

            _paletteCategoryBar = new Panel
            {
                Name = "pnlPaletteCategoryBar",
                Dock = DockStyle.Top,
                Height = 32,
                Padding = new Padding(6, 4, 6, 4),
                BackColor = SystemColors.ControlLight,
                Visible = true,
            };
            _paletteCategoryBar.Height = 56;
            var searchBox = new TextBox
            {
                Name = "txtPaletteSearch",
                AccessibleName = "txtPaletteSearch",
                PlaceholderText = T("Palette.SearchPlaceholder", "Filter components..."),
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 4),
            };
            searchBox.TextChanged += (_, __) => componentPalette1?.SetSearchQuery(searchBox.Text);

            var catRow = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0) };
            var catLbl = new Label
            {
                Text = T("Palette.Category", "Category:"),
                AutoSize = false,
                Width = 68,
                Dock = DockStyle.Left,
                TextAlign = ContentAlignment.MiddleLeft,
            };
            _cmbPaletteCategory = new ComboBox
            {
                Name = "cmbPaletteCategory",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Fill,
            };
            _cmbPaletteCategory.SelectedIndexChanged += (_, __) =>
            {
                if (_updatingPaletteCategories) return;
                ApplyActivePaletteTabView();
            };
            catRow.Controls.Add(_cmbPaletteCategory);
            catRow.Controls.Add(catLbl);
            _paletteCategoryBar.Controls.Add(catRow);
            _paletteCategoryBar.Controls.Add(searchBox);

            _mcuWizardBanner = new Panel
            {
                Name = "pnlMcuWizardBanner",
                Dock = DockStyle.Top,
                Height = 104,
                Padding = new Padding(6, 5, 6, 5),
                BackColor = Color.FromArgb(236, 243, 252),
                Visible = false,
            };
            var mcuBannerGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Margin = new Padding(0),
            };
            mcuBannerGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
            mcuBannerGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            mcuBannerGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));

            var mcuProfileRow = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 3) };
            var mcuProfileLbl = new Label
            {
                Text = T("Palette.McuProfile", "MCU:"),
                AutoSize = false,
                Width = 42,
                Dock = DockStyle.Left,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Yu Gothic UI", 8.5F, FontStyle.Bold),
            };
            var cmbMcuProfile = new ComboBox
            {
                Name = "cmbPaletteMcuProfile",
                AccessibleName = "cmbPaletteMcuProfile",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Fill,
            };
            var mcuProfiles = new List<(string Label, string[] Types)>
            {
                (T("Palette.McuProfileAll", "All MCU Peripherals"), null),
                ("GD32F3 / GD32F4 (China - GigaDevice)", new[] { "AdvancedTimer4Ch", "ComplementaryPwm3Ch", "McuAdc", "McuExtIrq", "McuSysTick" }),
                ("AT32F4 (China - Artery)", new[] { "AdvancedTimer4Ch", "ComplementaryPwm3Ch", "McuAdc", "McuExtIrq", "McuSysTick" }),
                ("CH32V3 / CH32F2 (China - WCH)", new[] { "AdvancedTimer4Ch", "ComplementaryPwm3Ch", "McuAdc", "McuExtIrq", "McuSysTick" }),
                ("STM32F4 / STM32G4 (Europe - STMicro)", new[] { "AdvancedTimer4Ch", "ComplementaryPwm3Ch", "McuAdc", "McuExtIrq", "McuSysTick" }),
                ("LPC / i.MX RT (Europe - NXP)", new[] { "AdvancedTimer4Ch", "ComplementaryPwm3Ch", "McuAdc", "McuExtIrq", "McuSysTick" }),
                ("XMC4000 (Europe - Infineon)", new[] { "AdvancedTimer4Ch", "ComplementaryPwm3Ch", "McuAdc", "McuExtIrq", "McuSysTick" }),
                ("TI C2000 / MSPM0 (USA - TI)", new[] { "AdvancedTimer4Ch", "ComplementaryPwm3Ch", "McuAdc", "McuExtIrq", "McuSysTick" }),
                ("SAM / PIC32 (USA - Microchip)", new[] { "AdvancedTimer4Ch", "ComplementaryPwm3Ch", "McuAdc", "McuExtIrq", "McuSysTick" }),
                ("Simple Timer / ADC / INT", new[] { "McuSysTick", "McuAdc", "McuExtIrq" }),
            };
            // Dynamically append any external Vendor Pack profiles
            try
            {
                var vendorProfiles = McuVendorPackLoader.GetAllProfiles(
                    McuVendorPackLoader.LoadAllPacks(Directory.GetCurrentDirectory()));
                foreach (var vp in vendorProfiles)
                {
                    if (vp == null || string.IsNullOrWhiteSpace(vp.DisplayName)) continue;
                    if (mcuProfiles.Any(m => string.Equals(m.Label, vp.DisplayName, StringComparison.OrdinalIgnoreCase))) continue;
                    mcuProfiles.Add((vp.DisplayName + " [Pack]", new[] { "AdvancedTimer4Ch", "ComplementaryPwm3Ch", "McuAdc", "McuExtIrq", "McuSysTick" }));
                }
            }
            catch { }

            foreach (var mp in mcuProfiles)
                cmbMcuProfile.Items.Add(mp.Label);
            cmbMcuProfile.SelectedIndex = 0;
            cmbMcuProfile.SelectedIndexChanged += (_, __) =>
            {
                int idx = cmbMcuProfile.SelectedIndex;
                if (idx >= 0 && idx < mcuProfiles.Count)
                    componentPalette1?.SetMcuProfileFilter(mcuProfiles[idx].Types);
            };
            mcuProfileRow.Controls.Add(cmbMcuProfile);
            mcuProfileRow.Controls.Add(mcuProfileLbl);

            var btnNewMcuSub = new Button
            {
                Name = "btnPaletteCreateMcuSubsystem",
                AccessibleName = "btnPaletteCreateMcuSubsystem",
                Text = T("Palette.BtnCreateMcuSubsystem", "New MCU Subsystem Tab..."),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 0, 2),
                Font = new Font("Yu Gothic UI", 8.5F, FontStyle.Bold),
                BackColor = Color.FromArgb(230, 245, 235),
                UseVisualStyleBackColor = true,
            };
            btnNewMcuSub.Click += (_, __) => CreateNewMcuSubsystemTab();

            var btnWiz = new Button
            {
                Name = "btnPaletteMcuWizard",
                AccessibleName = "btnPaletteMcuWizard",
                Text = T("Palette.BtnMcuWizard", "Peripheral / TIM / MTU Wizard..."),
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 0, 0),
                Font = new Font("Yu Gothic UI", 8.5F, FontStyle.Regular),
                BackColor = Color.FromArgb(245, 249, 255),
                UseVisualStyleBackColor = true,
            };
            btnWiz.Click += (_, __) =>
            {
                var cb = _canvasManager?.GetAllComponents()
                    ?.FirstOrDefault(c => c?.Descriptor != null && string.Equals(c.Descriptor.Type, "ControllerBox", StringComparison.Ordinal));
                ShowMcuInterruptAssistantDialog(cb);
            };
            mcuBannerGrid.Controls.Add(mcuProfileRow, 0, 0);
            mcuBannerGrid.Controls.Add(btnNewMcuSub, 0, 1);
            mcuBannerGrid.Controls.Add(btnWiz, 0, 2);
            _mcuWizardBanner.Controls.Add(mcuBannerGrid);

            _paletteTabStrip.SelectedIndexChanged += (_, __) => ApplyActivePaletteTabView();

            _paletteBottomReserve = new Panel
            {
                Name = "pnlPaletteBottomReserve",
                Dock = DockStyle.Bottom,
                Height = 84,
                BackColor = SystemColors.ControlLight,
            };

            palette.Dock = DockStyle.Fill;
            palette.BorderStyle = BorderStyle.None;
            palette.Padding = new Padding(0, 0, 0, 8);

            // Add Fill first then bring to front; add Top bands bottom-to-top so _paletteTabStrip sits at y=0.
            host.Controls.Add(palette);
            host.Controls.Add(_paletteBottomReserve);
            host.Controls.Add(_mcuWizardBanner);
            host.Controls.Add(_paletteCategoryBar);
            host.Controls.Add(_paletteTabStrip);
            palette.BringToFront();

            palette.PaletteItemsChanged += (_, __) => RefreshPaletteCategoryFilterItems();
            this.Resize += (_, __) => SyncPaletteBottomReserve();
            this.Shown += (_, __) =>
            {
                SyncPaletteBottomReserve();
                RefreshPaletteCategoryFilterItems();
                ApplyActivePaletteTabView();
            };
        }

        private void ApplyActivePaletteTabView()
        {
            if (componentPalette1 == null || _paletteTabStrip == null) return;
            bool mcuTab = _paletteTabStrip.SelectedIndex == 1;
            if (_paletteCategoryBar != null) _paletteCategoryBar.Visible = !mcuTab;
            if (_mcuWizardBanner != null) _mcuWizardBanner.Visible = mcuTab;

            if (mcuTab)
            {
                componentPalette1.SetTabFilter(mcuOnly: true, excludeMcu: false, category: "");
            }
            else
            {
                string cat = (_cmbPaletteCategory != null && _cmbPaletteCategory.SelectedIndex > 0)
                    ? (_cmbPaletteCategory.SelectedItem?.ToString() ?? "")
                    : "";
                componentPalette1.SetTabFilter(mcuOnly: false, excludeMcu: true, category: cat);
            }
        }

        private void SyncPaletteBottomReserve()
        {
            if (_paletteHostPanel == null || _paletteBottomReserve == null || addButton == null)
                return;
            int hostBottomInClient = _paletteHostPanel.Bottom;
            int needed = hostBottomInClient - addButton.Top + 6;
            if (_subsystemLibraryPaletteButton != null && addButton.Bottom + 4 > _subsystemLibraryPaletteButton.Top)
            {
                _subsystemLibraryPaletteButton.Top = addButton.Bottom + 6;
            }
            if (needed > 40 && needed < _paletteHostPanel.ClientSize.Height - 80)
            {
                _paletteBottomReserve.Height = needed;
            }
            addButton.BringToFront();
            editButton?.BringToFront();
            removePalletButton?.BringToFront();
            _subsystemLibraryPaletteButton?.BringToFront();
        }

        private void RefreshPaletteCategoryFilterItems()
        {
            if (_cmbPaletteCategory == null || componentPalette1?.AvailableComponents == null)
                return;
            string current = _cmbPaletteCategory.SelectedIndex > 0
                ? (_cmbPaletteCategory.SelectedItem?.ToString() ?? "")
                : "";
            var cats = componentPalette1.AvailableComponents
                .Select(c => (c?.Category ?? "").Trim())
                .Where(s => !string.IsNullOrEmpty(s) && !string.Equals(s, ComponentPalette.McuCategoryName, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _updatingPaletteCategories = true;
            try
            {
                _cmbPaletteCategory.Items.Clear();
                _cmbPaletteCategory.Items.Add(T("Palette.CategoryAll", "All Standard / Plant"));
                foreach (var c in cats)
                    _cmbPaletteCategory.Items.Add(c);

                int restoreIdx = 0;
                if (!string.IsNullOrEmpty(current))
                {
                    int found = cats.FindIndex(c => string.Equals(c, current, StringComparison.OrdinalIgnoreCase));
                    if (found >= 0) restoreIdx = found + 1;
                }
                _cmbPaletteCategory.SelectedIndex = restoreIdx;
            }
            finally
            {
                _updatingPaletteCategories = false;
            }
        }
        // ===== v1.15.x: サブシステム登録機能 =====

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            return string.IsNullOrEmpty(s) || s == key ? fallback : s;
        }

        private void EnsureSystematicMenuBar()
        {
            if (_mainMenuStrip != null) return;

            _mainMenuStrip = new MenuStrip
            {
                Name = "menuStripMain",
                Dock = DockStyle.Top,
                GripStyle = ToolStripGripStyle.Hidden,
            };

            // 1. File
            var mFile = new ToolStripMenuItem(T("Menu.File", "File")) { Name = "menuFile" };
            var mNew = new ToolStripMenuItem(I18n.T("MainForm.BtnNewProject")) { Name = "menuFileNew", ShortcutKeys = Keys.Control | Keys.N };
            mNew.Click += newProjectButton_Click;
            var mLoad = new ToolStripMenuItem(I18n.T("Common.BtnLoad")) { Name = "menuFileOpen" };
            mLoad.Click += loadButton_Click;
            _menuSave = new ToolStripMenuItem(I18n.T("Common.BtnSave")) { Name = "menuFileSave", ShortcutKeys = Keys.Control | Keys.S, Enabled = false };
            _menuSave.Click += saveButton_Click;
            var mSaveAs = new ToolStripMenuItem(I18n.T("MainForm.BtnSaveAs")) { Name = "menuFileSaveAs" };
            mSaveAs.Click += saveAsButton_Click;
            var mExit = new ToolStripMenuItem(T("Menu.FileExit", "Exit")) { Name = "menuFileExit" };
            mExit.Click += (_, __) => Close();
            mFile.DropDownItems.AddRange(new ToolStripItem[] { mNew, mLoad, _menuSave, mSaveAs, new ToolStripSeparator(), mExit });

            // 2. Edit
            var mEdit = new ToolStripMenuItem(T("Menu.Edit", "Edit")) { Name = "menuEdit" };
            _menuUndo = new ToolStripMenuItem(I18n.T("Common.BtnUndo")) { Name = "menuEditUndo", Enabled = false };
            _menuUndo.Click += undoButton_Click;
            _menuRedo = new ToolStripMenuItem(I18n.T("Common.BtnRedo")) { Name = "menuEditRedo", Enabled = false };
            _menuRedo.Click += redoButton_Click;
            var mParams = new ToolStripMenuItem(I18n.T("MainForm.BtnParametersEdit")) { Name = "menuEditParams" };
            mParams.Click += paramsEditButton_Click;
            var mArrange = new ToolStripMenuItem(I18n.T("MainForm.BtnArrange")) { Name = "menuEditArrange" };
            mArrange.Click += arrangeButton_Click;
            var mSaveGroup = new ToolStripMenuItem(I18n.T("MainForm.BtnSaveGroup")) { Name = "menuEditSaveGroup" };
            mSaveGroup.Click += saveGroupButton_Click;
            var mLoadGroup = new ToolStripMenuItem(I18n.T("MainForm.BtnLoadGroup")) { Name = "menuEditLoadGroup" };
            mLoadGroup.Click += loadGroupButton_Click;
            mEdit.DropDownItems.AddRange(new ToolStripItem[] { _menuUndo, _menuRedo, new ToolStripSeparator(), mParams, mArrange, new ToolStripSeparator(), mSaveGroup, mLoadGroup });

            // 3. Controller / StaTable
            // 3. MCU Subsystem (unified MCU + StaTable + Peripherals + IRQ workflow)
            var mCtrl = new ToolStripMenuItem(T("Menu.McuSubsystem", "MCU Subsystem")) { Name = "menuMcuSubsystem" };
            var mNewMcuSub = new ToolStripMenuItem(T("Palette.BtnCreateMcuSubsystem", "New MCU Subsystem Tab...")) { Name = "menuMcuNewSubsystem" };
            mNewMcuSub.Click += (_, __) => CreateNewMcuSubsystemTab();
            var mImportStaSub = new ToolStripMenuItem(I18n.T("MainForm.BtnStaTableImport")) { Name = "menuMcuImportStaTable" };
            mImportStaSub.Click += staTableImportButton_Click;
            var mMcuWiz = new ToolStripMenuItem(T("Palette.BtnMcuWizard", "Peripheral / TIM / MTU Wizard...")) { Name = "menuCtrlMcuWizard" };
            mMcuWiz.Click += (_, __) =>
            {
                var cb = _canvasManager?.GetAllComponents()
                    ?.FirstOrDefault(c => c?.Descriptor != null && string.Equals(c.Descriptor.Type, "ControllerBox", StringComparison.Ordinal));
                ShowMcuInterruptAssistantDialog(cb);
            };
            var mConnectIrq = new ToolStripMenuItem(T("DesignCanvas.MenuConnectIrqIsr", "Connect Peripheral IRQ -> ISR...")) { Name = "menuMcuConnectIrq" };
            mConnectIrq.Click += (_, __) =>
            {
                var cb = _canvasManager?.GetAllComponents()
                    ?.FirstOrDefault(c => c?.Descriptor != null && string.Equals(c.Descriptor.Type, "ControllerBox", StringComparison.Ordinal));
                if (cb != null) ShowConnectIrqIsrDialog(cb);
                else MessageBox.Show(this, T("McuSubsystem.NoControllerBoxHint", "No ControllerBox on this tab. Use New MCU Subsystem (Import StaTable)... first."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            var mRegMcuSub = new ToolStripMenuItem(T("Subsystem.ToolbarButton", "Register Subsystem")) { Name = "menuMcuRegisterSubsystem" };
            mRegMcuSub.Click += registerSubsystemMenuItem_Click;
            mCtrl.DropDownItems.AddRange(new ToolStripItem[] { mNewMcuSub, mImportStaSub, new ToolStripSeparator(), mMcuWiz, mConnectIrq, new ToolStripSeparator(), mRegMcuSub });

            // 4. Subsystems
            var mSub = new ToolStripMenuItem(T("Menu.Subsystems", "Subsystems")) { Name = "menuSubsystems" };
            var mRegSub = new ToolStripMenuItem(T("Subsystem.ToolbarButton", "Register Subsystem")) { Name = "menuSubRegister" };
            mRegSub.Click += registerSubsystemMenuItem_Click;
            var mSubLib = new ToolStripMenuItem(T("Subsystem.LibraryButton", "Subsystem Library")) { Name = "menuSubLibrary" };
            mSubLib.Click += (_, __) => ShowSubsystemLibraryDialog();
            mSub.DropDownItems.AddRange(new ToolStripItem[] { mRegSub, mSubLib });

            // 5. Simulation
            var mSim = new ToolStripMenuItem(T("Menu.Simulation", "Simulation")) { Name = "menuSimulation" };
            var mCreateSim = new ToolStripMenuItem(I18n.T("MainForm.BtnCreateSim")) { Name = "menuSimCreateRun" };
            mCreateSim.Click += createSimButton_Click;
            var mPlotSig = new ToolStripMenuItem(T("PlotSignals.ToolbarButton", "Plot Signals...")) { Name = "menuSimPlotSignals" };
            mPlotSig.Click += (_, __) => ShowPlotSignalsDialog();
            var mEventSched = new ToolStripMenuItem("Event Schedule...") { Name = "menuSimEventSchedule" };
            mEventSched.Click += (_, __) => ShowEventScheduleDialog();
            var mRebuild = new ToolStripMenuItem(T("SimArchive.MenuRebuild", "Rebuild Simulation Script from Canvas")) { Name = "menuSimRebuildTop" };
            mRebuild.Click += (_, __) => RebuildSimulationFromCanvas();
            var mHistory = new ToolStripMenuItem(T("SimArchive.MenuHistory", "Run History & Reproduce...")) { Name = "menuSimHistoryTop" };
            mHistory.Click += (_, __) => ShowSimulationHistoryDialog();
            var mPsblog = new ToolStripMenuItem(I18n.T("MainForm.BtnImportPsblog")) { Name = "menuSimImportPsblog" };
            mPsblog.Click += importPsblogButton_Click;
            var mExportZip = new ToolStripMenuItem(T("SimArchive.MenuExportZip", "Export Simulation ZIP...")) { Name = "menuSimExportZipTop" };
            mExportZip.Click += (_, __) => ExportCurrentSimulationZip();
            var mOpenFolder = new ToolStripMenuItem(T("SimArchive.MenuOpenFolder", "Open Project Simulation Folder")) { Name = "menuSimOpenFolderTop" };
            mOpenFolder.Click += (_, __) => OpenProjectSimulationFolder();
            mSim.DropDownItems.AddRange(new ToolStripItem[]
            {
                mCreateSim,
                mPlotSig,
                mEventSched,
                new ToolStripSeparator(),
                mRebuild,
                mHistory,
                mPsblog,
                new ToolStripSeparator(),
                mExportZip,
                mOpenFolder,
            });

            // 6. Language
            _menuLanguage = new ToolStripMenuItem(I18n.T("I18n.LangMenu")) { Name = "menuLanguage" };

            _mainMenuStrip.Items.AddRange(new ToolStripItem[] { mFile, mEdit, mCtrl, mSub, mSim, _menuLanguage });

            // Add LAST to Controls (highest child index among Dock=Top controls) so MenuStrip docks
            // at y=0 (Row 1), while toolStrip1 remains at a lower index so toolStrip1 docks below it (y=24)
            // and Controls.OfType<ToolStrip>().FirstOrDefault() continues returning toolStrip1.
            this.MainMenuStrip = _mainMenuStrip;
            this.Controls.Add(_mainMenuStrip);
        }

        private void EnsureSubsystemMenu()
        {
            EnsureSystematicMenuBar();
            var ts = toolStrip1;
            if (ts == null) return;

            var existing = System.Linq.Enumerable.FirstOrDefault(
                ts.Items.OfType<ToolStripButton>(),
                b => b.Name == "subsystemRegisterButton");
            if (existing == null)
            {
                var btn = new ToolStripButton
                {
                    Name = "subsystemRegisterButton",
                    AccessibleName = "subsystemRegisterButton",   // for UIA / FlaUI
                    Text = T("Subsystem.ToolbarButton", "サブシステム登録"),
                    DisplayStyle = ToolStripItemDisplayStyle.Text,
                    ToolTipText = T("Subsystem.ToolbarTooltip",
                        "現在のキャンバスをサブシステムとして登録"),
                };
                btn.Click += registerSubsystemMenuItem_Click;
                int simIdx = ts.Items.IndexOf(createSimButton);
                if (simIdx >= 0)
                {
                    ts.Items.Insert(simIdx, btn);
                    ts.Items.Insert(simIdx + 1, new ToolStripSeparator());
                }
                else
                {
                    ts.Items.Add(btn);
                }
            }

            EnsureSubsystemPaletteButton();
            EnsureSimulationMenu(ts);
        }

        private void EnsureSubsystemPaletteButton()
        {
            if (_subsystemLibraryPaletteButton != null) return;

            int y = removePalletButton != null ? removePalletButton.Bottom + 6 : 636;
            int x = addButton != null ? addButton.Left : 12;
            int w = (removePalletButton != null && addButton != null)
                ? (removePalletButton.Right - addButton.Left)
                : 256;

            _subsystemLibraryPaletteButton = new Button
            {
                Name = "subsystemLibraryButton",
                AccessibleName = "subsystemLibraryButton",
                Text = T("Subsystem.LibraryButton", "Subsystems & Packs (.psbsubsystem)..."),
                Location = new Point(x, y),
                Size = new Size(Math.Max(220, w), 28),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
                UseVisualStyleBackColor = true,
            };
            var tip = new ToolTip();
            tip.SetToolTip(
                _subsystemLibraryPaletteButton,
                T("Subsystem.LibraryTooltip", "Manage subsystems and import/export .psbsubsystem packs"));
            _subsystemLibraryPaletteButton.Click += (_, __) => ShowSubsystemLibraryDialog();
            this.Controls.Add(_subsystemLibraryPaletteButton);
            this.Controls.SetChildIndex(_subsystemLibraryPaletteButton, 0);
            _subsystemLibraryPaletteButton.BringToFront();
        }

        private void EnsureSimulationMenu(ToolStrip ts)
        {
            if (ts == null) return;
            var existing = System.Linq.Enumerable.FirstOrDefault(
                ts.Items.OfType<ToolStripDropDownButton>(),
                b => b.Name == "simArchiveButton");
            if (existing != null) return;

            var drop = new ToolStripDropDownButton
            {
                Name = "simArchiveButton",
                AccessibleName = "simArchiveButton",
                Text = T("SimArchive.ToolbarButton", "Simulation Archive"),
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                ToolTipText = T("SimArchive.ToolbarTooltip",
                    "Manage per-project simulation scripts, run history, and export ZIP"),
            };

            var itemHistory = new ToolStripMenuItem(
                T("SimArchive.MenuHistory", "Run History & Reproduce..."))
            { Name = "menuSimHistory" };
            itemHistory.Click += (_, __) => ShowSimulationHistoryDialog();

            var itemPlotSignals = new ToolStripMenuItem(
                T("PlotSignals.ToolbarButton", "Plot Signals..."))
            { Name = "menuPlotSignals" };
            itemPlotSignals.Click += (_, __) => ShowPlotSignalsDialog();

            var itemRebuild = new ToolStripMenuItem(
                T("SimArchive.MenuRebuild", "Rebuild Simulation Script from Canvas"))
            { Name = "menuSimRebuild" };
            itemRebuild.Click += (_, __) => RebuildSimulationFromCanvas();

            var itemExportZip = new ToolStripMenuItem(
                T("SimArchive.MenuExportZip", "Export Simulation ZIP..."))
            { Name = "menuSimExportZip" };
            itemExportZip.Click += (_, __) => ExportCurrentSimulationZip();

            var itemImportLog = new ToolStripMenuItem(
                I18n.T("MainForm.BtnImportPsblog"))
            { Name = "menuSimImportPsblogDrop" };
            itemImportLog.Click += importPsblogButton_Click;

            var itemOpenFolder = new ToolStripMenuItem(
                T("SimArchive.MenuOpenFolder", "Open Project Simulation Folder"))
            { Name = "menuSimOpenFolder" };
            itemOpenFolder.Click += (_, __) => OpenProjectSimulationFolder();

            drop.DropDownItems.AddRange(new ToolStripItem[]
            {
                itemPlotSignals,
                itemHistory,
                itemRebuild,
                itemImportLog,
                new ToolStripSeparator(),
                itemExportZip,
                itemOpenFolder,
            });
            ts.Items.Add(drop);
        }

        private void RefreshCanvasPlotBadges()
        {
            try
            {
                if (_canvasManager == null || designCanvas1 == null) return;
                designCanvas1.SetActivePlotBadges(PlotSignalCatalog.BuildCanvasBadges(_canvasManager));
            }
            catch { }
        }

        private void SyncPlotConfigToEditorsAndDisk(List<PlotSignalConfig> signalsForScript, PlotSettingsConfig settingsForScript)
        {
            foreach (Form f in Application.OpenForms)
            {
                if (f is PythonEditorForm ed && ReferenceEquals(ed.CanvasManager, _canvasManager))
                    ed.ApplyPlotConfigToEditor(signalsForScript, settingsForScript);
            }
            var ws = ActiveWorkspace;
            if (File.Exists(ws.MainScriptPath) && ProjectSimulationWorkspace.ScriptSupportsLivePlot(ws.MainScriptPath))
            {
                try
                {
                    var cur = File.ReadAllText(ws.MainScriptPath);
                    var next = PlotSignalCatalog.ReplacePlotConfigInScript(cur, signalsForScript, settingsForScript);
                    if (!string.Equals(cur, next, StringComparison.Ordinal))
                    {
                        File.WriteAllText(ws.MainScriptPath, next);
                        ws.UpdateGenerationManifest(_canvasManager, _currentTEnd, ws.MainScriptPath);
                    }
                }
                catch { }
            }
        }

        private void ToggleCanvasPlotSignal(DesignCanvas.PlotSignalToggleEventArgs args)
        {
            if (_canvasManager == null || args?.Component == null || string.IsNullOrWhiteSpace(args.Port))
                return;

            PlotSignalCatalog.ToggleSignalSelection(
                _canvasManager,
                args.Component.InstanceName,
                args.Port,
                args.Section);
            _canvasManager.IsModified = true;
            UpdateSaveStatus();
            RefreshCanvasPlotBadges();
            SyncPlotConfigToEditorsAndDisk(
                _canvasManager.PlotSignals,
                _canvasManager.PlotSettings ?? new PlotSettingsConfig());
        }

        private List<string> BuildEventTargetCandidates()
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string s) { if (!string.IsNullOrWhiteSpace(s) && seen.Add(s)) list.Add(s); }

            foreach (var comp in _canvasManager?.GetAllComponents() ?? new List<ComponentControl>())
            {
                string cname = comp?.Descriptor?.Name ?? "";
                if (string.IsNullOrWhiteSpace(cname)) continue;
                var inPorts = comp.Descriptor.InputPorts ?? Array.Empty<string>();
                var outPorts = comp.Descriptor.OutputPorts ?? Array.Empty<string>();
                // Include source output ports (e.g. Door Open Switch.value) first so plotted signals move directly
                if (inPorts.Length == 0)
                {
                    foreach (var p in outPorts)
                        Add($"{cname}.{p}");
                }
                foreach (var p in inPorts)
                    Add($"{cname}.{p}");
            }
            Add("[VAR] stage_mode");
            Add("[VAR] oven_target_temp");
            Add("[VAR] error_code");
            Add("[SW] DriverInput:DOOR_OPEN");
            Add("[SW] DriverInput:DOOR_CLOSE");
            Add("[SW] MwOven:OV_STOP");
            return list;
        }

        private void ShowEventScheduleDialog()
        {
            using var dlg = new EventScheduleForm(_eventSchedule, BuildEventTargetCandidates(), _currentTEnd > 0 ? _currentTEnd : 300.0);
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                _eventSchedule = dlg.ResultEntries ?? new List<EventScheduleEntry>();
            }
        }

        private void ShowPlotSignalsDialog()
        {
            if (_canvasManager == null) return;
            using var dlg = new PlotSignalsForm(_canvasManager, _canvasManager.PlotSignals, _canvasManager.PlotSettings);
            dlg.SignalRowFocused += sig =>
            {
                if (sig != null)
                {
                    designCanvas1?.SetFocusedPlotSignal(
                        sig.Component,
                        sig.Port,
                        sig.Section,
                        PlotSignalCatalog.ParseColorOrDefault(sig.Color, Color.Gold));
                }
            };
            dlg.LivePreviewChanged += (sigs, st) =>
            {
                designCanvas1?.SetActivePlotBadges(PlotSignalCatalog.BuildCanvasBadges(_canvasManager, sigs, st));
            };

            try
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _canvasManager.PlotSignals = dlg.ResetToAuto ? null : dlg.ResultSignals;
                _canvasManager.PlotSettings = dlg.ResetToAuto ? null : dlg.ResultSettings;
                _canvasManager.IsModified = true;
                UpdateSaveStatus();

                var signalsForScript = dlg.ResetToAuto
                    ? PlotSignalCatalog.BuildAutoSignals(
                        _canvasManager.GetAllComponents(),
                        _canvasManager.Connections,
                        _canvasManager.UsedComponentDescriptors)
                    : dlg.ResultSignals;
                var settingsForScript = (dlg.ResetToAuto || dlg.ResultSettings == null)
                    ? new PlotSettingsConfig()
                    : dlg.ResultSettings;

                SyncPlotConfigToEditorsAndDisk(signalsForScript, settingsForScript);
            }
            finally
            {
                designCanvas1?.ClearFocusedPlotSignal();
                RefreshCanvasPlotBadges();
            }
        }

        private static List<SubsystemExporter.SubsystemPortSpec> CollectBoundaryPorts(CanvasManager manager)
        {
            var result = new List<SubsystemExporter.SubsystemPortSpec>();
            if (manager == null) return result;

            var connectedIn = new HashSet<string>(StringComparer.Ordinal);
            var connectedOut = new HashSet<string>(StringComparer.Ordinal);
            foreach (var conn in manager.Connections)
            {
                if (conn.EndComponent != null && !string.IsNullOrEmpty(conn.EndPort))
                    connectedIn.Add(conn.EndComponent.InstanceName + "." + conn.EndPort);
                if (conn.StartComponent != null && !string.IsNullOrEmpty(conn.StartPort))
                    connectedOut.Add(conn.StartComponent.InstanceName + "." + conn.StartPort);
            }

            foreach (var comp in manager.GetAllComponents())
            {
                if (comp?.Descriptor == null || string.IsNullOrEmpty(comp.InstanceName)) continue;
                if (comp.Descriptor.InputPorts != null)
                {
                    foreach (var p in comp.Descriptor.InputPorts)
                    {
                        var full = comp.InstanceName + "." + p;
                        if (!connectedIn.Contains(full))
                        {
                            result.Add(new SubsystemExporter.SubsystemPortSpec
                            {
                                Direction = "input",
                                InternalPort = full,
                                ExternalPort = full,
                            });
                        }
                    }
                }
                if (comp.Descriptor.OutputPorts != null)
                {
                    foreach (var p in comp.Descriptor.OutputPorts)
                    {
                        var full = comp.InstanceName + "." + p;
                        if (!connectedOut.Contains(full))
                        {
                            result.Add(new SubsystemExporter.SubsystemPortSpec
                            {
                                Direction = "output",
                                InternalPort = full,
                                ExternalPort = full,
                            });
                        }
                    }
                }
            }
            return result;
        }

        private string _editingSubsystemName = "";
        private string _baseWindowTitle = "";

        private void UpdateEditingTitle(string subsystemName)
        {
            if (string.IsNullOrEmpty(_baseWindowTitle))
                _baseWindowTitle = this.Text;
            this.Text = string.IsNullOrWhiteSpace(subsystemName)
                ? _baseWindowTitle
                : $"{_baseWindowTitle} - [Editing Subsystem: {subsystemName}]";
        }

        private void OpenSubsystemForEditing(string subsystemName)
        {
            OpenSubsystemTab(subsystemName, null, _activeTab);
        }

        private void ReregisterSubsystem(string subsystemName)
        {
            OpenSubsystemTab(subsystemName, null, _activeTab);
            if (!string.Equals(_editingSubsystemName, subsystemName, StringComparison.Ordinal))
                return;
            RegisterOrReregisterSubsystem(subsystemName);
        }

        private void ShowSubsystemVersionHistory(string subsystemName)
        {
            var cwd = Directory.GetCurrentDirectory();
            var subDir = Path.Combine(cwd, "user_components", subsystemName);
            if (!Directory.Exists(subDir)) return;

            var meta = SubsystemExporter.LoadSavedMetadata(subDir);
            using var dlg = new Form
            {
                Text = $"Subsystem Version History - {subsystemName} (current v{meta.Version})",
                StartPosition = FormStartPosition.CenterParent,
                Size = new Size(640, 360),
                MinimumSize = new Size(520, 280),
                FormBorderStyle = FormBorderStyle.Sizable,
            };

            var list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false,
            };
            list.Columns.Add("Version", 90);
            list.Columns.Add("Timestamp (UTC)", 160);
            list.Columns.Add("Snapshot", 80);
            list.Columns.Add("Note", 280);

            foreach (var h in System.Linq.Enumerable.Reverse(meta.History))
            {
                var item = new ListViewItem("v" + h.Version);
                item.SubItems.Add(h.Timestamp);
                item.SubItems.Add(h.HasSnapshot ? "Available" : "-");
                item.SubItems.Add(h.Note);
                item.Tag = h;
                list.Items.Add(item);
            }

            var btnPanel = new Panel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
            var btnRestore = new Button { Text = "Restore Selected Version", Width = 180, Dock = DockStyle.Left, Enabled = false };
            var btnClose = new Button { Text = "Close", Width = 90, Dock = DockStyle.Right, DialogResult = DialogResult.Cancel };

            list.SelectedIndexChanged += (_, __) =>
            {
                var h = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as SubsystemExporter.HistoryEntry : null;
                btnRestore.Enabled = h != null && h.HasSnapshot;
            };

            btnRestore.Click += (_, __) =>
            {
                var h = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as SubsystemExporter.HistoryEntry : null;
                if (h == null || !h.HasSnapshot) return;
                try
                {
                    SubsystemExporter.RestoreVersion(subDir, h.Version);
                    RefreshSubsystemInPalette(cwd, subsystemName);
                    MessageBox.Show(dlg, $"Restored '{subsystemName}' to v{h.Version}.",
                        I18n.T("Common.MsgTitleSuccess"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    dlg.DialogResult = DialogResult.OK;
                    dlg.Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(dlg, ex.Message, I18n.T("Common.MsgTitleError"),
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };

            btnPanel.Controls.Add(btnRestore);
            btnPanel.Controls.Add(btnClose);
            dlg.Controls.Add(list);
            dlg.Controls.Add(btnPanel);
            dlg.CancelButton = btnClose;
            dlg.ShowDialog(this);
        }

        private void ExportSubsystemPackage(string subsystemName)
        {
            if (string.IsNullOrWhiteSpace(subsystemName)) return;
            var cwd = Directory.GetCurrentDirectory();
            var desc = System.Linq.Enumerable.FirstOrDefault(
                componentPalette1.AvailableComponents,
                d => string.Equals(d.Name, subsystemName, StringComparison.Ordinal));
            var ucDir = (!string.IsNullOrWhiteSpace(desc?.SubsystemDir) && Directory.Exists(desc.SubsystemDir))
                ? (Path.GetDirectoryName(desc.SubsystemDir) ?? Path.Combine(cwd, "user_components"))
                : Path.Combine(cwd, "user_components");

            using var metaDlg = new SubsystemPackageExportForm(
                subsystemName,
                desc?.Version ?? "1.0.0",
                desc?.Vendor ?? "",
                desc?.License ?? "",
                desc?.Homepage ?? "");
            if (metaDlg.ShowDialog(this) != DialogResult.OK) return;

            var ext = metaDlg.PreferredExtension;
            using var sfd = new SaveFileDialog
            {
                Title = $"Export Subsystem Package ({subsystemName})",
                Filter = "PowerSimBuilder Subsystem (*.psbsubsystem;*.zip)|*.psbsubsystem;*.zip|Subsystem Package (*.psbsubsystem)|*.psbsubsystem|ZIP Archive (*.zip)|*.zip",
                DefaultExt = ext,
                FilterIndex = ext == ".zip" ? 3 : 2,
                FileName = subsystemName + ext,
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                var outPkg = SubsystemExporter.ExportPackage(
                    subsystemName,
                    sfd.FileName,
                    ucDir,
                    metaDlg.ResultOptions);
                MessageBox.Show(this,
                    $"Exported subsystem package:\n{outPkg}\n" +
                    $"IP Mode: {(metaDlg.ResultOptions.IncludeSourceProject ? "Editable (.psbproj included)" : "Runtime-only (Black-box)")}",
                    I18n.T("Common.MsgTitleSuccess"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, I18n.T("Common.MsgTitleError"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ImportDroppedSubsystemPackage(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
            if (!SubsystemExporter.LooksLikeSubsystemPackage(filePath))
            {
                MessageBox.Show(this,
                    $"'{Path.GetFileName(filePath)}' does not contain subsystem.py and is not a valid PowerSimBuilder subsystem package.",
                    I18n.T("Common.MsgTitleInfo"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            ImportSubsystemPackage(this, filePath);
        }

        private bool ImportSubsystemPackage(Form owner = null, string preselectedPackagePath = null)
        {
            var cwd = Directory.GetCurrentDirectory();
            var projectUcDir = Path.Combine(cwd, "user_components");
            var sharedUcDir = AppSettings.SharedSubsystemsRoot;

            string pkgPath = preselectedPackagePath;
            if (string.IsNullOrWhiteSpace(pkgPath))
            {
                using var ofd = new OpenFileDialog
                {
                    Title = "Import Subsystem Package (.psbsubsystem / .zip)",
                    Filter = "Subsystem Package (*.psbsubsystem;*.zip)|*.psbsubsystem;*.zip|All files (*.*)|*.*",
                };
                if (ofd.ShowDialog(owner ?? this) != DialogResult.OK) return false;
                pkgPath = ofd.FileName;
            }

            try
            {
                var inspection = SubsystemExporter.InspectPackage(pkgPath);
                using var reviewDlg = new SubsystemPackageImportForm(inspection, projectUcDir, sharedUcDir);
                if (reviewDlg.ShowDialog(owner ?? this) != DialogResult.OK) return false;

                var destRoot = reviewDlg.InstallToSharedLibrary && !string.IsNullOrWhiteSpace(sharedUcDir)
                    ? sharedUcDir
                    : projectUcDir;
                SubsystemExporter.ImportPackage(pkgPath, destRoot, reviewDlg.ResultOptions);

                var installedName = string.IsNullOrWhiteSpace(reviewDlg.ResultOptions.Alias)
                    ? (string.IsNullOrWhiteSpace(inspection.ClassName) ? inspection.Name : inspection.ClassName)
                    : reviewDlg.ResultOptions.Alias.Trim();

                var descs = SubsystemComponentScanner.LoadAllSubsystemDescriptors(cwd, sharedUcDir);
                foreach (var d in descs)
                {
                    RefreshSubsystemInPalette(cwd, d.Name);
                }
                MessageBox.Show(owner ?? this,
                    $"Installed '{installedName}' from '{Path.GetFileName(pkgPath)}' into:\n{destRoot}",
                    I18n.T("Common.MsgTitleSuccess"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner ?? this, ex.Message, I18n.T("Common.MsgTitleError"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private void ShowSubsystemLibraryDialog()
        {
            var cwd = Directory.GetCurrentDirectory();
            var projectUcRoot = Path.GetFullPath(Path.Combine(cwd, "user_components"));
            using var dlg = new Form
            {
                Text = T("Subsystem.LibraryTitle", "Subsystem Library"),
                StartPosition = FormStartPosition.CenterParent,
                Size = new Size(940, 440),
                MinimumSize = new Size(760, 340),
                FormBorderStyle = FormBorderStyle.Sizable,
            };

            var list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false,
            };
            list.Columns.Add("Name", 130);
            list.Columns.Add("Version", 65);
            list.Columns.Add("Vendor", 110);
            list.Columns.Add("License", 80);
            list.Columns.Add("Source", 72);
            list.Columns.Add("Ports (In/Out)", 90);
            list.Columns.Add("Dependencies", 120);
            list.Columns.Add("Description", 240);

            void Populate()
            {
                list.Items.Clear();
                var descs = SubsystemComponentScanner.LoadAllSubsystemDescriptors(cwd, AppSettings.SharedSubsystemsRoot);
                foreach (var d in descs)
                {
                    var meta = !string.IsNullOrEmpty(d.SubsystemDir)
                        ? SubsystemExporter.LoadSavedMetadata(d.SubsystemDir)
                        : new SubsystemExporter.SavedSubsystemMetadata();
                    bool isProjectLocal = !string.IsNullOrEmpty(d.SubsystemDir) &&
                        Path.GetFullPath(d.SubsystemDir).StartsWith(projectUcRoot, StringComparison.OrdinalIgnoreCase);
                    var item = new ListViewItem(d.Name);
                    item.SubItems.Add("v" + (string.IsNullOrWhiteSpace(d.Version) ? "1.0.0" : d.Version));
                    item.SubItems.Add(string.IsNullOrWhiteSpace(d.Vendor) ? "-" : d.Vendor);
                    item.SubItems.Add(string.IsNullOrWhiteSpace(d.License) ? "-" : d.License);
                    item.SubItems.Add(isProjectLocal ? "Project" : "Shared");
                    item.SubItems.Add($"{d.InputPorts?.Length ?? 0} / {d.OutputPorts?.Length ?? 0}");
                    item.SubItems.Add(meta.Dependencies.Count > 0 ? string.Join(", ", meta.Dependencies) : "-");
                    item.SubItems.Add(d.Description ?? "");
                    item.Tag = d;
                    list.Items.Add(item);
                }
            }
            Populate();

            var btnPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 46,
                Padding = new Padding(8, 6, 8, 6),
                FlowDirection = FlowDirection.LeftToRight,
            };
            var btnPlace = new Button { Text = "Place on Canvas", Width = 120, Height = 30, Enabled = false };
            var btnEdit = new Button { Text = "Open Internal...", Width = 120, Height = 30, Enabled = false };
            var btnExport = new Button { Text = "Export ZIP / .psbsubsystem...", Width = 185, Height = 30, Enabled = false };
            var btnImport = new Button { Text = "Import ZIP / .psbsubsystem...", Width = 185, Height = 30 };
            var btnClose = new Button { Text = "Close", Width = 80, Height = 30, DialogResult = DialogResult.Cancel };

            list.SelectedIndexChanged += (_, __) =>
            {
                bool hasSel = list.SelectedItems.Count > 0;
                btnPlace.Enabled = hasSel;
                btnEdit.Enabled = hasSel;
                btnExport.Enabled = hasSel;
            };

            btnPlace.Click += (_, __) =>
            {
                if (list.SelectedItems.Count == 0) return;
                if (list.SelectedItems[0].Tag is ComponentDescriptor cd)
                {
                    designCanvas1.AddComponent(cd, new Point(220, 180));
                    _canvasManager.IsModified = true;
                    UpdateSaveStatus();
                }
            };
            btnEdit.Click += (_, __) =>
            {
                if (list.SelectedItems.Count == 0) return;
                if (list.SelectedItems[0].Tag is ComponentDescriptor cd)
                {
                    dlg.Close();
                    OpenSubsystemForEditing(cd.Name);
                }
            };
            btnExport.Click += (_, __) =>
            {
                if (list.SelectedItems.Count == 0) return;
                if (list.SelectedItems[0].Tag is ComponentDescriptor cd)
                    ExportSubsystemPackage(cd.Name);
            };
            btnImport.Click += (_, __) =>
            {
                if (ImportSubsystemPackage(dlg))
                    Populate();
            };

            btnPanel.Controls.AddRange(new Control[] { btnPlace, btnEdit, btnExport, btnImport, btnClose });
            dlg.Controls.Add(list);
            dlg.Controls.Add(btnPanel);
            dlg.CancelButton = btnClose;
            dlg.ShowDialog(this);
        }

        private void ShowMcuInterruptAssistantDialog(ComponentControl preferredController = null)
        {
            var manager = _activeTab?.Manager ?? _canvasManager;
            if (manager == null) return;
            string projectDir = !string.IsNullOrWhiteSpace(_currentProjectPath)
                ? (Path.GetDirectoryName(_currentProjectPath) ?? Directory.GetCurrentDirectory())
                : Directory.GetCurrentDirectory();

            using var dlg = new PowerSimBuilder.ComponentEdit.McuInterruptAssistantForm(
                manager,
                projectDir,
                className =>
                {
                    if (!string.IsNullOrWhiteSpace(className))
                        RefreshSubsystemInPalette(projectDir, className);
                },
                preferredController: preferredController);
            dlg.ShowDialog(this);
            UpdateSaveStatus();
            UpdateUndoRedoButtons();
        }

        private void ShowConnectIrqIsrDialog(
            ComponentControl controller,
            ComponentControl initialSource = null,
            string initialSourcePort = null)
        {
            var manager = _activeTab?.Manager ?? _canvasManager;
            if (manager == null || controller == null) return;

            using var dlg = new PowerSimBuilder.ComponentEdit.StaTableIrqConnectorForm(
                manager,
                controller,
                openWizardCallback: () => ShowMcuInterruptAssistantDialog(controller),
                initialSourceComponent: initialSource,
                initialSourcePort: initialSourcePort);
            dlg.ShowDialog(this);
            UpdateSaveStatus();
            UpdateUndoRedoButtons();
        }

        private bool RefreshSubsystemInPalette(string cwd, string subsystemName)
        {
            var descs = SubsystemComponentScanner.LoadAllSubsystemDescriptors(cwd, AppSettings.SharedSubsystemsRoot);
            var target = System.Linq.Enumerable.FirstOrDefault(descs, d => d.Name == subsystemName);
            if (target == null) return false;
            var existing = System.Linq.Enumerable.FirstOrDefault(
                componentPalette1.AvailableComponents,
                d => string.Equals(d.Name, target.Name, StringComparison.Ordinal));
            if (existing != null)
                componentPalette1.RemoveComponent(existing);
            componentPalette1.AddComponent(target);
            return true;
        }

        private static List<SubsystemExporter.SubsystemPortSpec> MergeSavedPortMappings(
            List<SubsystemExporter.SubsystemPortSpec> currentPorts,
            List<SubsystemExporter.SubsystemPortSpec> savedPorts)
        {
            if (savedPorts == null || savedPorts.Count == 0) return currentPorts;
            var byKey = new Dictionary<string, SubsystemExporter.SubsystemPortSpec>(StringComparer.Ordinal);
            foreach (var sp in savedPorts)
            {
                byKey[$"{sp.Direction}:{sp.InternalPort}"] = sp;
            }
            foreach (var cp in currentPorts)
            {
                if (byKey.TryGetValue($"{cp.Direction}:{cp.InternalPort}", out var prev))
                {
                    if (!string.IsNullOrWhiteSpace(prev.ExternalPort)) cp.ExternalPort = prev.ExternalPort;
                    cp.Unit = prev.Unit ?? "";
                    cp.Description = prev.Description ?? "";
                }
            }
            return currentPorts;
        }

        private void registerSubsystemMenuItem_Click(object sender, EventArgs e)
        {
            RegisterOrReregisterSubsystem(_editingSubsystemName);
        }

        private void RegisterOrReregisterSubsystem(string prefillName)
        {
            var cwd = Directory.GetCurrentDirectory();
            var userComponentsRoot = Path.Combine(cwd, "user_components");
            var boundaryPorts = CollectBoundaryPorts(_canvasManager);

            RegisterSubsystemOptions options = null;
            if (!string.IsNullOrWhiteSpace(prefillName))
            {
                var subDir = Path.Combine(userComponentsRoot, prefillName);
                var saved = SubsystemExporter.LoadSavedMetadata(subDir);
                boundaryPorts = MergeSavedPortMappings(boundaryPorts, saved.SavedPortMappings);
                options = new RegisterSubsystemOptions
                {
                    InitialName = prefillName,
                    InitialDescription = saved.Description,
                    InitialVersion = Directory.Exists(subDir)
                        ? SubsystemExporter.SuggestNextPatchVersion(saved.Version)
                        : "1.0.0",
                    IsReregister = Directory.Exists(subDir),
                };
            }

            using var dlg = new RegisterSubsystemDialog(userComponentsRoot, boundaryPorts, options);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            var tmpProj = Path.Combine(
                Path.GetTempPath(), $"psb_export_{Guid.NewGuid():N}.psbproj");

            try
            {
                WriteProjectToPath(tmpProj);

                var outDir = Path.Combine(userComponentsRoot, dlg.SubsystemName);
                var result = SubsystemExporter.Export(
                    tmpProj,
                    dlg.SubsystemName,
                    outDir,
                    description: dlg.Description,
                    portMappings: dlg.PortMappings,
                    version: dlg.Version,
                    changelog: dlg.Changelog);

                bool updatedPalette = RefreshSubsystemInPalette(cwd, dlg.SubsystemName);
                var refreshedDesc = componentPalette1?.AvailableComponents
                    .FirstOrDefault(d => string.Equals(d.Name, dlg.SubsystemName, StringComparison.Ordinal));
                if (refreshedDesc != null)
                {
                    SyncSubsystemDescriptorAcrossTabs(refreshedDesc, outDir);
                }
                if (_activeTab != null && !_activeTab.IsRoot &&
                    string.Equals(_activeTab.SubsystemName, dlg.SubsystemName, StringComparison.Ordinal))
                {
                    _activeTab.SubsystemDir = outDir;
                    _activeTab.ProjectPath = Path.Combine(outDir, "source_project.psbproj");
                    _activeTab.OpenedFromReconstruction = false;
                    _activeTab.Manager.IsModified = false;
                    _currentProjectPath = _activeTab.ProjectPath;
                    UpdateProjectPathStatus();
                    UpdateSaveStatus();
                    UpdateSubsystemBannerText(_activeTab);
                    RefreshTabTitle(_activeTab);
                }
                string note = updatedPalette
                    ? T("Dialog.RegisterSubsystem.PaletteUpdated", "パレットに追加しました。")
                    : T("Dialog.RegisterSubsystem.PaletteDeferred", "エクスポート成功。パレット反映は次回起動時になります。");

                _editingSubsystemName = dlg.SubsystemName;
                UpdateEditingTitle(_editingSubsystemName);

                MessageBox.Show(this,
                    string.Format(
                        T("Dialog.RegisterSubsystem.Success", "登録完了: {0}\n{1}\n\n{2}"),
                        dlg.SubsystemName, result.OutputDir, note),
                    T("Dialog.RegisterSubsystem.SuccessTitle", "Success"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    string.Format(
                        T("Dialog.RegisterSubsystem.Error", "登録失敗:\n{0}"),
                        ex.Message),
                    T("Dialog.RegisterSubsystem.ErrorTitle", "Error"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                try { if (File.Exists(tmpProj)) File.Delete(tmpProj); } catch { }
            }
        }



        private void WriteProjectToPath(string filePath)
        {
            WriteSessionProjectToPath(_activeTab, filePath);
        }

        private void WriteSessionProjectToPath(CanvasTabSession session, string filePath)
        {
            var manager = session?.Manager ?? _canvasManager;
            var ws = session?.Workspace ?? ActiveWorkspace;
            double tEnd = session != null && session.CurrentTEnd > 0 ? session.CurrentTEnd : _currentTEnd;
            string extGenDir = session != null ? session.LastExternalGeneratedDir : _lastExternalGeneratedDir;

            var model = manager.SaveModel();
            var projectName = Path.GetFileNameWithoutExtension(filePath);

            if (filePath.EndsWith(ProjectArchive.Extension, StringComparison.OrdinalIgnoreCase))
            {
                var v2 = model.FromCanvasModel(projectName);
                v2.Metadata.TEnd = tEnd;

                string genDir = Path.Combine(Directory.GetCurrentDirectory(), "generated");
                if (File.Exists(ws.MainScriptPath) || Directory.Exists(ws.GeneratedDir))
                {
                    // Prefer project-specific generated/ if it holds scripts or plots
                    if (Directory.Exists(ws.GeneratedDir) &&
                        Directory.GetFiles(ws.GeneratedDir).Length > 0)
                    {
                        genDir = ws.GeneratedDir;
                    }
                }
                if (!string.IsNullOrEmpty(extGenDir) &&
                    File.Exists(Path.Combine(extGenDir, "demo_main.py")) &&
                    !File.Exists(ws.MainScriptPath))
                {
                    genDir = extGenDir;
                }

                var archiveOptions = new ProjectArchive.ArchiveOptions
                {
                    IncludeComponents = true,
                    IncludeGenerated = true,
                    IncludeFmu = false,
                    IncludeRunHistory = true,
                    GeneratedSourceDir = genDir,
                    ComponentsSourceDir = Directory.Exists(ws.ComponentsDir) && Directory.GetFiles(ws.ComponentsDir).Length > 0
                        ? ws.ComponentsDir
                        : null,
                    UserComponentsSourceDir = Directory.Exists(ws.UserComponentsDir)
                        ? ws.UserComponentsDir
                        : null,
                    RunsSourceDir = Directory.Exists(ws.RunsDir)
                        ? ws.RunsDir
                        : null,
                };
                ProjectArchive.SaveAndExpand(filePath, v2, archiveOptions);
            }
            else
            {
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    Converters = { new PointJsonConverter() }
                };
                var json = JsonSerializer.Serialize(model, options);
                File.WriteAllText(filePath, json);
            }
        }

        private void SaveProjectToPath(string filePath)
        {
            var prevWs = ActiveWorkspace;
            var targetWs = (_activeTab != null && !_activeTab.IsRoot)
                ? ProjectSimulationWorkspace.ForSubsystem(_activeTab.SubsystemName, filePath)
                : ProjectSimulationWorkspace.ForProjectFile(filePath);
            targetWs.MigrateFrom(prevWs, overwriteExisting: false);
            _projectWorkspace = targetWs;
            _currentProjectPath = Path.GetFullPath(filePath);
            UpdateProjectPathStatus();

            if (!string.IsNullOrEmpty(_lastExternalGeneratedDir))
            {
                _projectWorkspace.SyncGeneratedArtifactsFrom(_lastExternalGeneratedDir, overwriteExisting: true);
            }
            else if (!File.Exists(_projectWorkspace.MainScriptPath))
            {
                var cwdGen = Path.Combine(Directory.GetCurrentDirectory(), "generated");
                if (File.Exists(Path.Combine(cwdGen, "demo_main.py")))
                    _projectWorkspace.SyncGeneratedArtifactsFrom(cwdGen, overwriteExisting: false);
            }
            _projectWorkspace.LocalizeProjectDependencies(_canvasManager);

            SaveCurrentActiveTabState();
            WriteProjectToPath(filePath);
            _canvasManager.IsModified = false;
            RefreshTabTitle(_activeTab);
            UpdateSaveStatus();
        }

        /// <summary>
        /// Create a demo project programmatically: FirstOrderLag + Dahlquist FMU metadata.
        /// This validates the Canvas -> Save pipeline for FMU-attached components.
        /// Note: actual Python code generation (FMU integration) is a separate concern.
        /// </summary>
        internal void Test_CreateFmuDemoProject(string savePath)
        {
            Test_Log("Test_CreateFmuDemoProject START: " + savePath);

            // 1. Resolve Dahlquist entry via catalog (no manual FmuInfo building)
            var userPhysicsRoot = PowerSimBuilder.Physics.PhysicsModelCatalog.DefaultRoot();
            var entries = PowerSimBuilder.Physics.PhysicsModelCatalog.Scan(userPhysicsRoot);
            var dahlquist = entries.FirstOrDefault(e =>
                e.DisplayName.IndexOf("Dahlquist", StringComparison.OrdinalIgnoreCase) >= 0);
            if (dahlquist == null)
                throw new InvalidOperationException(
                    "Dahlquist not found in catalog under: " + userPhysicsRoot);
            Test_Log("Catalog: Dahlquist at " + dahlquist.FmuRelativePath
                + " / " + dahlquist.Info.FmiType);

            // 2. Clone FirstOrderLag descriptor (avoid mutating the shared dictionary)
            var original = ComponentDescriptorDictionary.Descriptors.Values
                .FirstOrDefault(d => string.Equals(d.Type, "FirstOrderLag", StringComparison.OrdinalIgnoreCase));
            if (original == null)
                throw new InvalidOperationException("FirstOrderLag descriptor not found");

            var descriptor = new ComponentDescriptor
            {
                Name = "plant",
                Type = original.Type,
                Category = original.Category,
                InputPorts = original.InputPorts,
                OutputPorts = original.OutputPorts,
                Parameters = original.Parameters,
                PhysicsModelPath = dahlquist.FmuRelativePath,
                FmiType = dahlquist.Info.FmiType,
            };
            Test_Log("Descriptor: FirstOrderLag + " + descriptor.PhysicsModelPath);

            // 3. Add to canvas
            _canvasManager.AddComponent(descriptor, new Point(200, 150));
            var component = _canvasManager.GetAllComponents().Last();
            component.InstanceName = "plant";
            component.Name = "plant";
            Test_Log("Component added: InstanceName='" + component.InstanceName + "'");

            // 4. Save to .psbproj
            SaveProjectToPath(savePath);
            Test_Log("Test_CreateFmuDemoProject OK: " + savePath);
        }

        internal void Test_SaveProjectToPath(string filePath)
        {
            Test_Log("Test_SaveProjectToPath START: " + filePath);
            SaveProjectToPath(filePath);
            Test_Log("Test_SaveProjectToPath OK: " + filePath);
        }

        /// <summary>
        /// 読み込みボタンクリック
        /// 注意点: JSONファイルからシステム構成を復元
        /// </summary>
        private void loadButton_Click(object sender, EventArgs e)
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = I18n.T("MainForm.LoadDialogTitle");
                dialog.Filter = "PowerSimBuilder Project (*.psbproj)|*.psbproj|JSON (legacy) (*.json)|*.json|All Files (*.*)|*.*";
                dialog.DefaultExt = ProjectArchive.Extension;
                var workspaceProjectsLoad = Path.Combine(AppSettings.WorkspaceRoot, "projects");
                dialog.InitialDirectory = Directory.Exists(workspaceProjectsLoad)
                    ? workspaceProjectsLoad
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (!CloseAllSubsystemTabs(forceDiscard: false)) return;
                Test_LoadProjectFromPath(dialog.FileName);

                // v1.8.0 Round 3: notify user of missing external FMUs
                if (Test_LastMissingExternalFmus.Count > 0)
                {
                    ShowMissingExternalFmuDialog(Test_LastMissingExternalFmus);
                }
            }
        }

        /// <summary>
        /// v1.8.0 Round 3: Dialog listing FMUs that were excluded from the
        /// archive (size/license) and are not present locally.
        /// </summary>
        private void ShowMissingExternalFmuDialog(
            System.Collections.Generic.List<ExternalFmu> missing)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("This project references FMU(s) that were not bundled in the archive:");
            sb.AppendLine();
            foreach (var ext in missing)
            {
                sb.AppendLine($"  \u2022 {ext.RelativePath}  ({ext.Reason})");
                if (!string.IsNullOrEmpty(ext.LicenseId))
                    sb.AppendLine($"    License: {ext.LicenseId}");
                if (ext.SizeBytes > 0)
                    sb.AppendLine($"    Size: {ext.SizeBytes / 1024} KB");
                if (!string.IsNullOrEmpty(ext.DownloadUrl))
                    sb.AppendLine($"    Download: {ext.DownloadUrl}");
                sb.AppendLine($"    Place under: user_physics_models/{ext.RelativePath}");
                sb.AppendLine();
            }
            sb.AppendLine("The project was loaded, but simulation may fail");
            sb.AppendLine("until these FMUs are available.");
            MessageBox.Show(this, sb.ToString(),
                "Missing External FMU", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        /// <summary>
        /// When true, Test_LoadProjectFromPath skips ArrangeComponents(),
        /// preserving loaded positions (used for location round-trip tests).
        /// </summary>
        internal bool Test_DisableArrangeOnLoad { get; set; } = false;

        /// <summary>
        /// v1.8.0 Round 3: Filled after Test_LoadProjectFromPath for UI to display.
        /// Contains manifest.ExternalFmus that were not found under user_physics_models/.
        /// </summary>
        internal System.Collections.Generic.List<ExternalFmu> Test_LastMissingExternalFmus
        { get; private set; } = new();

        internal void Test_LoadProjectFromPath(string path)
        {
            CloseAllSubsystemTabs(forceDiscard: true);
            if (_rootTab != null)
            {
                SwitchToTab(_rootTab);
                LoadProjectIntoSession(_rootTab, path);
            }
            else
            {
                LoadProjectIntoSession(null, path);
            }
        }

        private void LoadProjectIntoSession(CanvasTabSession session, string path)
        {
            try
            {
                bool isRoot = session == null || session.IsRoot;
                var manager = session?.Manager ?? _canvasManager;
                var canvas = session?.Canvas ?? designCanvas1;

                Test_Log("Test_LoadProjectFromPath START: " + path);
                var fullPath = Path.GetFullPath(path);
                var ws = isRoot
                    ? ProjectSimulationWorkspace.ForProjectFile(path)
                    : ProjectSimulationWorkspace.ForSubsystem(session.SubsystemName, path);
                ws.EnsureDirectories();

                if (session != null)
                {
                    session.ProjectPath = fullPath;
                    session.Workspace = ws;
                    session.LastExternalGeneratedDir = "";
                }
                if (session == null || ReferenceEquals(_activeTab, session))
                {
                    _currentProjectPath = fullPath;
                    UpdateProjectPathStatus();
                    _projectWorkspace = ws;
                    _lastExternalGeneratedDir = "";
                }

                CanvasModel model;
                double loadedTEnd = session?.CurrentTEnd ?? _currentTEnd;
                var missingExternalFmus = new List<ExternalFmu>();
                if (path.EndsWith(ProjectArchive.Extension, StringComparison.OrdinalIgnoreCase))
                {
                    // If this .psbproj predates run_manifest.json, clear any stale local manifest
                    // before extracting so its bundled demo_main.py is classified accurately.
                    try
                    {
                        using var probeZip = System.IO.Compression.ZipFile.OpenRead(path);
                        if (probeZip.GetEntry("generated/run_manifest.json") == null &&
                            File.Exists(ws.ManifestPath))
                        {
                            File.Delete(ws.ManifestPath);
                        }
                    }
                    catch { }

                    // New: ZIP archive + manifest extracted into per-project workspace
                    var (v2, extractDir, manifest) = ProjectArchive.LoadWithManifest(
                        path,
                        extractArtifacts: true,
                        extractTarget: ws.RootDir);
                    Test_Log($"ProjectArchive.LoadWithManifest OK: {v2.Components.Count} components, extract={extractDir}");
                    loadedTEnd = v2.Metadata.TEnd;
                    model = v2.ToCanvasModel();
                    Test_Log($"ToCanvasModel OK: Components={model.Components.Count}, Connections={model.Connections.Count}");

                    // v1.8.0 Round 3: check external FMUs
                    missingExternalFmus = ProjectArchive.CheckExternalFmus(manifest, extractDir);
                    Test_Log($"Missing external FMUs: {missingExternalFmus.Count}");
                    foreach (var ext in missingExternalFmus)
                        Test_Log($"  - {ext.RelativePath} ({ext.Reason}, license={ext.LicenseId})");
                }
                else
                {
                    // Legacy: single JSON file
                    var json = File.ReadAllText(path);
                    Test_Log("JSON read OK: " + json.Length + " chars");

                    var options = new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        Converters = { new PointJsonConverter() }
                    };

                    model = JsonSerializer.Deserialize<CanvasModel>(json, options);
                    Test_Log("Deserialize OK: Components=" + (model?.Components?.Count ?? -1));
                }

                if (session != null)
                {
                    session.CurrentTEnd = loadedTEnd;
                    session.LastMissingExternalFmus = missingExternalFmus;
                }
                if (session == null || ReferenceEquals(_activeTab, session))
                {
                    _currentTEnd = loadedTEnd;
                    Test_LastMissingExternalFmus = missingExternalFmus;
                }

                manager.LoadModel(model);
                Test_Log("LoadModel OK");

                RepairGeneratedPaths(manager, ws);
                ws.LocalizeProjectDependencies(manager);
                if (!Test_DisableArrangeOnLoad)
                    canvas.ArrangeComponents();
                manager.IsModified = false;
                if (session != null && session.IsRoot)
                {
                    OpenAllSubsystemTabsForRoot(session);
                }

                if (session != null)
                    RefreshTabTitle(session);
                if (session == null || ReferenceEquals(_activeTab, session))
                {
                    UpdateSaveStatus();
                    UpdateUndoRedoButtons();
                    UpdateDeleteButton();
                    RefreshCanvasPlotBadges();
                }
                Test_Log("Test_LoadProjectFromPath COMPLETE");
            }
            catch (Exception ex)
            {
                Test_Log("Test_LoadProjectFromPath FAILED: " + ex.ToString());
                if (!Test_IsTestMode())
                {
                    MessageBox.Show(I18n.T("MainForm.MsgLoadFail", ex.Message), I18n.T("Common.MsgTitleError"),
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        internal bool Test_SuppressModalDialogs { get; set; }

        private bool Test_IsTestMode()
        {
            if (Test_SuppressModalDialogs) return true;
            if (string.Equals(Environment.GetEnvironmentVariable("PSB_E2E_TEST"), "1", StringComparison.Ordinal))
                return true;
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--test-project") return true;
            }
            return false;
        }

        internal static void Test_Log(string message)
        {
            try
            {
                var logPath = System.IO.Path.Combine(
                    System.IO.Path.GetTempPath(),
                    "PowerSimBuilder_TestLoad.log");
                System.IO.File.AppendAllText(logPath,
                    DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + Environment.NewLine);
            }
            catch { }
        }

        private void Test_HandleCommandLineProject()
        {
            var cmdArgs = Environment.GetCommandLineArgs();
            string projectPath = null;
            string openEditorInstance = null;
            string openRegisterSnippetFunc = null;
            for (int i = 0; i < cmdArgs.Length - 1; i++)
            {
                if ((cmdArgs[i] == "--test-project" || cmdArgs[i] == "--open-project") && File.Exists(cmdArgs[i + 1]))
                {
                    projectPath = cmdArgs[i + 1];
                }
                else if (cmdArgs[i] == "--test-open-editor" && !string.IsNullOrEmpty(cmdArgs[i + 1]))
                {
                    openEditorInstance = cmdArgs[i + 1];
                }
                else if (cmdArgs[i] == "--test-open-register-snippet" && !string.IsNullOrEmpty(cmdArgs[i + 1]))
                {
                    openRegisterSnippetFunc = cmdArgs[i + 1];
                }
            }
            if (projectPath == null && cmdArgs.Length >= 2 &&
                !cmdArgs[1].StartsWith("-", StringComparison.Ordinal) &&
                File.Exists(cmdArgs[1]))
            {
                projectPath = cmdArgs[1];
            }
            // Phase C: --test-open-role-snippets (boolean flag, may appear anywhere)
            bool openRoleSnippets = false;
            for (int i = 0; i < cmdArgs.Length; i++)
            {
                if (cmdArgs[i] == "--test-open-role-snippets") { openRoleSnippets = true; break; }
            }
            if (projectPath != null)
            {
                Test_LoadProjectFromPath(projectPath);
            }
            if (openEditorInstance != null)
            {
                BeginInvoke(new Action(() =>
                {
                    System.Threading.Thread.Sleep(500);
                    Test_OpenEditorForInstance(openEditorInstance);
                }));
            }
            if (openRoleSnippets)
            {
                BeginInvoke(new Action(() =>
                {
                    System.Threading.Thread.Sleep(1500);
                    Test_OpenRoleSnippetsInEditor();
                }));
            }

            if (openRegisterSnippetFunc != null)
            {
                BeginInvoke(new Action(() =>
                {
                    System.Threading.Thread.Sleep(1500);
                    Test_OpenRegisterSnippetInEditor(openRegisterSnippetFunc);
                }));
            }
        }

        /// <summary>
        /// Test-only: find the PythonEditorForm that is currently open and trigger
        /// its Role Snippets dialog (bypasses flaky context-menu automation).
        /// </summary>
        internal void Test_OpenRoleSnippetsInEditor()
        {
            try
            {
                Test_Log("Test_OpenRoleSnippetsInEditor START");
                foreach (Form f in Application.OpenForms)
                {
                    if (f is PythonEditorForm editor)
                    {
                        Test_Log("  found editor: " + f.Name);
                        editor.Test_ShowRoleSnippetsDialog();
                        Test_Log("  dialog invoked");
                        return;
                    }
                }
                Test_Log("  no PythonEditorForm found");
            }
            catch (System.Exception ex)
            {
                Test_Log("  FAILED: " + ex.Message);
            }
        }

        internal void Test_OpenRegisterSnippetInEditor(string funcName)
        {
            try
            {
                Test_Log("Test_OpenRegisterSnippetInEditor START: " + funcName);
                foreach (Form f in Application.OpenForms)
                {
                    if (f is PythonEditorForm editor)
                    {
                        Test_Log("  found editor: " + f.Name);
                        editor.Test_ShowRegisterSnippetDialogAtFunc(funcName);
                        Test_Log("  dialog invoked");
                        return;
                    }
                }
                Test_Log("  no PythonEditorForm found");
            }
            catch (System.Exception ex)
            {
                Test_Log("  FAILED: " + ex.Message);
            }
        }

        /// <summary>
        /// Phase B: programmatically build a simulation on the canvas with an
        /// FMU-embedded component (FirstOrderLag + Dahlquist).
        /// </summary>
        /// <summary>
        /// Programmatic equivalent of the "Create Simulation" button.
        /// Builds demo_main.py from the current canvas without showing a dialog.
        /// </summary>
        /// <summary>
        /// Programmatic equivalent of the Run button: execute demo_main.py via Python.
        /// Expects simulation_signals.png to be produced next to the script.
        /// </summary>
        internal void Test_RunSimulation(string scriptPath)
        {
            // Test_RunSimulation v2: robust with retry + detailed diagnostics
            Test_Log("Test_RunSimulation START: " + scriptPath);
            if (!File.Exists(scriptPath))
                throw new FileNotFoundException("Script not found", scriptPath);

            var scriptDir = Path.GetDirectoryName(scriptPath) ?? ".";
            var pngPath = Path.Combine(scriptDir, "simulation_signals.png");

            // Delete existing PNG so we verify fresh production
            try { File.Delete(pngPath); Test_Log("Deleted old PNG: " + pngPath); } catch { }

            // Log resolved Python path (diagnose PATH differences)
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "where.exe",
                    Arguments = "python",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var wp = System.Diagnostics.Process.Start(psi);
                if (wp != null)
                {
                    var whereOut = wp.StandardOutput.ReadToEnd().Trim();
                    wp.WaitForExit(5000);
                    Test_Log("where python: " + whereOut.Replace("\r\n", " | ").Replace("\n", " | "));
                }
            }
            catch (Exception ex) { Test_Log("where python failed: " + ex.Message); }

            var executor = new PythonExecutor { SilentMode = true, ForceHeadlessBackend = true };
            var runSw = System.Diagnostics.Stopwatch.StartNew();
            var ok = executor.Run(scriptPath);
            Test_Log("PythonExecutor.Run returned: " + ok);
            if (ok)
            {
                // 50s timeout (xUnit outer 60s cushion)
                var exited = executor.WaitForExit(50000);
                runSw.Stop();

                Test_Log($"WaitForExit: {exited} ({runSw.ElapsedMilliseconds}ms)");
                Test_Log("Python exit code: " +
                    (executor.LastExitCode.HasValue
                        ? executor.LastExitCode.Value.ToString()
                        : "(unavailable)"));

                if (!string.IsNullOrEmpty(executor.LastOutput))
                    Test_Log("Python output:\n" + executor.LastOutput);

                if (!exited)
                {
                    if (executor.LastExitCode.HasValue)
                    {
                        throw new InvalidOperationException(
                            $"Python exited with code {executor.LastExitCode.Value}. " +
                            $"Output: {executor.LastOutput}");
                    }

                    throw new InvalidOperationException(
                        $"Python did not complete within the expected time, " +
                        $"or its exit status could not be collected ({runSw.ElapsedMilliseconds}ms). " +
                        $"Output: {executor.LastOutput}");
                }
            }

            if (!ok)
                throw new InvalidOperationException("PythonExecutor.Run returned false");

            // Retry for up to 10s (filesystem flush + slow env)
            for (int i = 0; i < 100; i++)
            {
                if (File.Exists(pngPath) && new FileInfo(pngPath).Length > 0) break;
                System.Threading.Thread.Sleep(100);
            }

            if (!File.Exists(pngPath))
            {
                var files = Directory.Exists(scriptDir)
                    ? string.Join(", ", Directory.GetFiles(scriptDir).Select(Path.GetFileName))
                    : "(dir missing)";
                throw new FileNotFoundException(
                    $"simulation_signals.png not produced. Files in {scriptDir}: {files}",
                    pngPath);
            }

            var size = new FileInfo(pngPath).Length;
            Test_Log($"Test_RunSimulation OK: png={pngPath} ({size} bytes)");
        }

        internal void Test_GenerateSimulation(string outputFilePath)
        {
            Test_Log("Test_GenerateSimulation START: " + outputFilePath);
            try
            {
                List<ComponentDescriptor> components = _canvasManager.UsedComponentDescriptors;
                List<ComponentControl> componentInstances = _canvasManager.GetAllComponents();
                List<Connection> connections = _canvasManager.Connections;
                Test_Log($"  components={components.Count}, instances={componentInstances.Count}, connections={connections.Count}");

                var builder = new PythonSimulationMainBuilder();
                builder.FilePath = outputFilePath;
                builder.TEnd = _currentTEnd;
                builder.PlotSignals = _canvasManager.PlotSignals;
                builder.PlotSettings = _canvasManager.PlotSettings;
                builder.BoundaryInputs = (_activeTab != null && !_activeTab.IsRoot)
                    ? _activeTab.BoundaryTestInputs
                    : null;
                builder.Components = components;
                builder.ComponentInstances = componentInstances;
                builder.Connections = connections;
                builder.ErrorHandler = (category, message) =>
                    Test_Log($"  GEN_ERR[{category}]: {message}");
                builder.BuildPythonSimulationFile();
                _lastExternalGeneratedDir = Path.GetDirectoryName(Path.GetFullPath(outputFilePath)) ?? "";
                ActiveWorkspace.SyncGeneratedArtifactsFrom(_lastExternalGeneratedDir, overwriteExisting: true);
                ActiveWorkspace.UpdateGenerationManifest(_canvasManager, _currentTEnd, ActiveWorkspace.MainScriptPath);
                Test_Log("Test_GenerateSimulation OK: " + outputFilePath);
            }
            catch (Exception ex)
            {
                Test_Log("Test_GenerateSimulation FAIL: " + ex.Message);
                throw;
            }
        }

        internal void Test_CreateDemoSimulation()
        {
            Test_Log("Test_CreateDemoSimulation START");
            _canvasManager.Clear();
            Test_Log("Canvas cleared");

            var descriptor = new ComponentDescriptor
            {
                Name = "FirstOrderLag",
                Type = "FirstOrderLag",
                Category = "Simulation",
                InputPorts = new[] { "input" },
                OutputPorts = new[] { "output" },
                PhysicsModelPath = "Dahlquist/source/Dahlquist.fmu",
                FmiType = "CoSimulation",
                Parameters = new List<ParameterDescriptor>
                {
                    new() { Name = "time_constant", Type = "float", DefaultValue = 1.0 },
                    new() { Name = "initial_output", Type = "float", DefaultValue = 0.0 },
                },
            };

            _canvasManager.AddComponent(descriptor, new System.Drawing.Point(200, 100));
            var components = _canvasManager.GetAllComponents();
            // Improve visibility: set a meaningful instance name so demo_main.py
            // uses "first order lag" as the dictionary key (matches demo script).
            if (components.Count > 0)
            {
                var added = components[components.Count - 1];
                added.InstanceName = "first order lag";
                added.Name = "first order lag";
            }
            Test_Log("Added component: count=" + components.Count);
            if (components.Count > 0)
            {
                var last = components[components.Count - 1];
                Test_Log("  InstanceName=" + (last.InstanceName ?? "(null)"));
                Test_Log("  PhysicsModelPath=" + (last.Descriptor.PhysicsModelPath ?? "(null)"));
                Test_Log("  FmiType=" + (last.Descriptor.FmiType ?? "(null)"));
            }

            Test_Log("Test_CreateDemoSimulation OK");
        }

        /// <summary>
        /// Phase B-2: programmatically build a 2-component project with one
        /// connection (Gain.output -> FirstOrderLag.input) to verify that
        /// name-based wiring survives round-trip.
        /// </summary>
        internal void Test_CreateTwoComponentProject()
        {
            Test_Log("Test_CreateTwoComponentProject START");
            _canvasManager.Clear();
            Test_Log("Canvas cleared");

            // Component 1: Gain (source)
            var gainDesc = new ComponentDescriptor
            {
                Name = "Gain",
                Type = "Gain",
                Category = "Math",
                InputPorts = new[] { "input" },
                OutputPorts = new[] { "output" },
                Parameters = new List<ParameterDescriptor>
                {
                    new() { Name = "gain", Type = "float", DefaultValue = 2.0 },
                },
            };
            _canvasManager.AddComponent(gainDesc, new System.Drawing.Point(100, 100));

            // Component 2: FirstOrderLag (plant) with Dahlquist FMU
            var lagDesc = new ComponentDescriptor
            {
                Name = "FirstOrderLag",
                Type = "FirstOrderLag",
                Category = "Simulation",
                InputPorts = new[] { "input" },
                OutputPorts = new[] { "output" },
                PhysicsModelPath = "Dahlquist/source/Dahlquist.fmu",
                FmiType = "CoSimulation",
                Parameters = new List<ParameterDescriptor>
                {
                    new() { Name = "time_constant", Type = "float", DefaultValue = 1.0 },
                    new() { Name = "initial_output", Type = "float", DefaultValue = 0.0 },
                },
            };
            _canvasManager.AddComponent(lagDesc, new System.Drawing.Point(350, 100));

            var comps = _canvasManager.GetAllComponents();
            Test_Log("Added components: count=" + comps.Count);
            if (comps.Count >= 2)
            {
                comps[0].InstanceName = "gain";
                comps[0].Name = "gain";
                comps[0].Parameters["gain"] = 3.7;  // B-2c: non-default
                comps[0].Location = new System.Drawing.Point(123, 456);  // B-2d

                comps[1].InstanceName = "first order lag";
                comps[1].Name = "first order lag";
                comps[1].Parameters["time_constant"] = 2.5;  // B-2c: non-default
                comps[1].Parameters["initial_output"] = 0.5;  // B-2c: non-default
                comps[1].Location = new System.Drawing.Point(789, 321);  // B-2d
            }

            // Connection: gain.output -> first order lag.input
            _canvasManager.AddConnection(comps[0], "output", comps[1], "input");
            Test_Log("Added connection: count=" + _canvasManager.Connections.Count);

            Test_Log("Test_CreateTwoComponentProject OK");
        }

        /// <summary>
        /// Phase B-2e: closed-loop project (controller + plant + 2 wires).
        /// Verifies bidirectional wiring survives round-trip.
        /// </summary>
        internal void Test_CreateClosedLoopProject()
        {
            Test_Log("Test_CreateClosedLoopProject START");
            _canvasManager.Clear();

            // Controller (PID)
            var ctrlDesc = new ComponentDescriptor
            {
                Name = "ControllerBox",
                Type = "ControllerBox",
                Category = "Control",
                InputPorts = new[] { "measurement" },
                OutputPorts = new[] { "control" },
                Parameters = new List<ParameterDescriptor>
                {
                    new() { Name = "kp", Type = "float", DefaultValue = 2.0 },
                    new() { Name = "ki", Type = "float", DefaultValue = 0.5 },
                    new() { Name = "kd", Type = "float", DefaultValue = 0.05 },
                },
            };
            _canvasManager.AddComponent(ctrlDesc, new System.Drawing.Point(100, 100));

            // Plant (FirstOrderLag + Dahlquist FMU)
            var plantDesc = new ComponentDescriptor
            {
                Name = "FirstOrderLag",
                Type = "FirstOrderLag",
                Category = "Simulation",
                InputPorts = new[] { "input" },
                OutputPorts = new[] { "output" },
                PhysicsModelPath = "Dahlquist/source/Dahlquist.fmu",
                FmiType = "CoSimulation",
                Parameters = new List<ParameterDescriptor>
                {
                    new() { Name = "time_constant", Type = "float", DefaultValue = 1.0 },
                    new() { Name = "initial_output", Type = "float", DefaultValue = 0.0 },
                },
            };
            _canvasManager.AddComponent(plantDesc, new System.Drawing.Point(400, 100));

            var comps = _canvasManager.GetAllComponents();
            Test_Log("Closed loop: components=" + comps.Count);
            if (comps.Count >= 2)
            {
                comps[0].InstanceName = "controller";
                comps[0].Name = "controller";
                comps[0].Parameters["kp"] = 2.5;
                comps[0].Parameters["ki"] = 0.75;
                comps[0].Parameters["kd"] = 0.1;
                comps[0].Location = new System.Drawing.Point(100, 200);

                comps[1].InstanceName = "plant";
                comps[1].Name = "plant";
                comps[1].Parameters["time_constant"] = 1.5;
                comps[1].Parameters["initial_output"] = 0.0;
                comps[1].Location = new System.Drawing.Point(500, 200);
            }

            // Closed loop:
            //   controller.control -> plant.input
            //   plant.output       -> controller.measurement
            _canvasManager.AddConnection(comps[0], "control", comps[1], "input");
            _canvasManager.AddConnection(comps[1], "output", comps[0], "measurement");
            Test_Log("Closed loop: connections=" + _canvasManager.Connections.Count);

            Test_Log("Test_CreateClosedLoopProject OK");
        }

        internal void Test_OpenEditorForInstance(string instanceName)
        {
            if (string.IsNullOrEmpty(instanceName)) return;
            Test_Log("Test_OpenEditorForInstance START: " + instanceName);
            try
            {
                var components = _canvasManager.GetAllComponents();
                if (components == null) { Test_Log("  components is null"); return; }
                ComponentControl target = null;
                foreach (var c in components)
                {
                    if (c != null && c.InstanceName == instanceName) { target = c; break; }
                }
                if (target == null)
                {
                    Test_Log("  instance not found: " + instanceName);
                    return;
                }
                Test_Log("  found, opening editor");
                Test_Log("  BEFORE: OpenForms count=" + System.Windows.Forms.Application.OpenForms.Count);
                foreach (System.Windows.Forms.Form f in System.Windows.Forms.Application.OpenForms)
                {
                    Test_Log("    form: name='" + f.Name + "' handle=" + f.Handle + " visible=" + f.Visible);
                }

                // Diagnostic: monitor OpenForms during ShowDialog
                var monitor = new System.Windows.Forms.Timer { Interval = 1000 };
                int tickCount = 0;
                monitor.Tick += (s, e) =>
                {
                    tickCount++;
                    try
                    {
                        var forms = System.Windows.Forms.Application.OpenForms;
                        Test_Log("  [MON " + tickCount + "] OpenForms=" + forms.Count);
                        foreach (System.Windows.Forms.Form f in forms)
                        {
                            string name = ""; string text = ""; bool vis = false; long h = 0;
                            try { name = f.Name ?? ""; } catch { }
                            try { text = f.Text ?? ""; } catch { }
                            try { vis = f.Visible; } catch { }
                            try { h = f.Handle.ToInt64(); } catch { }
                            Test_Log("    MON form: name='" + name + "' text='" + text + "' handle=" + h + " visible=" + vis);
                        }
                    }
                    catch (Exception ex) { Test_Log("  MON err: " + ex.Message); }
                    if (tickCount >= 15) { try { monitor.Stop(); monitor.Dispose(); } catch { } }
                };
                monitor.Start();

                designCanvas1.Test_OpenEditorForComponent(target);
                Test_Log("  editor closed (ticks=" + tickCount + ")");
                try { monitor.Stop(); monitor.Dispose(); } catch { }
            }
            catch (Exception ex)
            {
                Test_Log("  FAILED: " + ex.ToString());
            }
        }

        // ============================================================
        // Task 3-C-10: generated_path 自動修復（データ汚染対策）
        // ============================================================

        /// <summary>
        /// ロード時に ControllerBox の generated_path を検証し、
        /// 無効なら Descriptor.DefaultValue にフォールバックする。
        /// 過去バージョンで誤って保存された汚染データを自動修復する。
        /// </summary>
        private static void RepairGeneratedPaths(CanvasManager manager, ProjectSimulationWorkspace workspace = null)
        {
            if (manager == null) return;
            var components = manager.GetAllComponents();
            if (components == null) return;
            foreach (var comp in components)
            {
                if (comp?.Descriptor == null) continue;
                if (comp.Descriptor.Type != "ControllerBox") continue;
                if (comp.Parameters == null) continue;
                if (!comp.Parameters.ContainsKey("generated_path")) continue;

                // Read via JsonElement-aware converter (psbproj load returns JsonElement).
                var raw = comp.Parameters["generated_path"];
                var path = AsStringOrNull(raw);
                if (IsValidControllerModule(path)) continue;

                // Prefer project-local generated/<filename> if present
                string fallback = "";
                if (workspace != null && !string.IsNullOrEmpty(path))
                {
                    var localCandidate = Path.Combine(workspace.GeneratedDir, Path.GetFileName(path));
                    if (IsValidControllerModule(localCandidate))
                        fallback = localCandidate;
                }

                if (string.IsNullOrEmpty(fallback))
                {
                    var defRaw = comp.Descriptor.Parameters?
                        .FirstOrDefault(p => p.Name == "generated_path")?
                        .DefaultValue;
                    var defVal = AsStringOrNull(defRaw);
                    fallback = IsValidControllerModule(defVal) ? defVal : "";
                }
                comp.Parameters["generated_path"] = fallback;
                try
                {
                    LogcatTraceHelper.Instance.SimpleMessage(
                        "Load",
                        $"{comp.InstanceName}: generated_path repaired ({path} -> {fallback})");
                }
                catch { /* logging is best-effort */ }
            }
        }

        /// <summary>
        /// 指定パスが有効な ControllerBox モジュール（build_runtime() を持つ .py）か判定。
        /// </summary>
        /// <summary>
        /// Convert a parameter value (possibly JsonElement) to string.
        /// Mirrors DesignCanvas.AsStringOrNull, needed because psbproj load
        /// deserializes Parameters into System.Text.Json.JsonElement.
        /// </summary>
        private static string AsStringOrNull(object value)
        {
            if (value == null) return null;
            if (value is string s) return s;
            if (value is System.Text.Json.JsonElement je)
            {
                return je.ValueKind == System.Text.Json.JsonValueKind.String
                    ? je.GetString()
                    : je.ToString();
            }
            return value.ToString();
        }

        /// <summary>
        /// Resolve a possibly-relative path against CWD and the repo root
        /// (walks up to PowerSimBuilder.sln). Returns null if not found.
        /// </summary>
        private static string ResolveRelativePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                if (System.IO.File.Exists(path)) return path;
                var dir = System.IO.Directory.GetCurrentDirectory();
                var roots = new System.Collections.Generic.List<string> { dir };
                while (!string.IsNullOrEmpty(dir))
                {
                    if (System.IO.File.Exists(System.IO.Path.Combine(dir, "PowerSimBuilder.sln")))
                    {
                        if (!roots.Contains(dir)) roots.Add(dir);
                        break;
                    }
                    var parent = System.IO.Path.GetDirectoryName(dir);
                    if (parent == dir) break;
                    dir = parent;
                }
                foreach (var root in roots)
                {
                    var candidate = System.IO.Path.Combine(root, path);
                    if (System.IO.File.Exists(candidate)) return candidate;
                }
                return null;
            }
            catch { return null; }
        }

        private static bool IsValidControllerModule(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                // Resolve relative paths against CWD and repo root (Trap #78).
                var resolved = ResolveRelativePath(path);
                if (resolved == null) return false;
                var content = System.IO.File.ReadAllText(resolved, System.Text.Encoding.UTF8);
                return content.Contains("def build_runtime");
            }
            catch { return false; }
        }

        /// <summary>
        /// UNDOボタンクリック
        /// 注意点: 直前の操作を取り消し
        /// </summary>
        private void undoButton_Click(object sender, EventArgs e)
        {
            _canvasManager.Undo();
            designCanvas1.Invalidate();
        }

        /// <summary>
        /// REDOボタンクリック
        /// 注意点: 取り消した操作を再実行
        /// </summary>
        private void redoButton_Click(object sender, EventArgs e)
        {
            _canvasManager.Redo();
            designCanvas1.Invalidate();
        }

        /// <summary>
        /// 配置整理ボタンクリック
        /// 注意点: 自動レイアウトを実行
        /// </summary>
        private void arrangeButton_Click(object sender, EventArgs e)
        {
            designCanvas1.ArrangeComponents();
        }

        /// <summary>
        /// 実行ボタンクリック
        /// 注意点: Pythonシミュレーションコードを生成・実行
        /// </summary>
        // ============================================================
        // Task 3-C-9: パラメータ編集ハンドラ
        // ============================================================
        private void paramsEditButton_Click(object sender, EventArgs e)
        {
            var selected = _canvasManager.SelectedComponent;
            if (selected == null)
            {
                MessageBox.Show(this,
                    I18n.T("MainForm.MsgParamSelectFirst"),
                    I18n.T("Common.MsgTitleInfo"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using (var form = new ParametersEditorForm(selected))
            {
                if (form.ShowDialog(this) == DialogResult.OK)
                {
                    _canvasManager.IsModified = true;
                    designCanvas1.Invalidate();
                    propertyGrid1.Refresh();
                }
            }
        }
        private void staTableImportButton_Click(object sender, EventArgs e)
        {
            ActiveWorkspace.EnsureDirectories();
            if (!StaTableImportForm.TryQuickImport(
                    this,
                    ActiveWorkspace.GeneratedDir,
                    out var project,
                    out var genPath,
                    out var srcXml,
                    out var selectedInputs,
                    out var selectedOutputs))
            {
                return;
            }

            try
            {
                if (project == null || string.IsNullOrEmpty(genPath)) return;

                var descriptor = ControllerBoxDescriptorBuilder.Build(
                    project.Name, genPath, srcXml, selectedInputs, selectedOutputs, includeDirectIrqPorts: true);

                var existing = componentPalette1.AvailableComponents
                    .FirstOrDefault(d => d.Name == descriptor.Name
                                      && d.Type == "ControllerBox");
                if (existing != null)
                {
                    componentPalette1.UpdateComponent(existing, descriptor);
                }
                else
                {
                    componentPalette1.AddComponent(descriptor);
                }

                ComponentPaletteStorage.SaveDescriptors(componentPalette1.AvailableComponents);

                // Place or update the imported ControllerBox directly on the active MCU Subsystem tab
                var targetMgr = _activeTab?.Manager ?? _canvasManager;
                if (targetMgr != null)
                {
                    var existingOnCanvas = targetMgr.GetAllComponents()
                        .FirstOrDefault(c => c?.Descriptor != null && string.Equals(c.Descriptor.Type, "ControllerBox", StringComparison.Ordinal));
                    if (existingOnCanvas != null)
                    {
                        // Clear all existing connections to ControllerBox on StaTable re-import to prevent stale/ghost wires
                        var oldConns = targetMgr.Connections
                            .Where(c => ReferenceEquals(c.StartComponent, existingOnCanvas) || ReferenceEquals(c.EndComponent, existingOnCanvas))
                            .ToList();
                        foreach (var oc in oldConns)
                            targetMgr.RemoveConnection(oc);

                        existingOnCanvas.ApplyUpdatedDescriptor(descriptor);
                        existingOnCanvas.Parameters["generated_path"] = genPath;
                        var newIrqBindings = descriptor.Parameters?.FirstOrDefault(p => p.Name == "irq_bindings")?.DefaultValue?.ToString() ?? "";
                        existingOnCanvas.Parameters["irq_bindings"] = newIrqBindings;
                        if (_activeTab != null && !_activeTab.IsRoot)
                            RefreshSubsystemBoundaryBadges(_activeTab);
                    }
                    else
                    {
                        var canvas = _activeTab?.Canvas ?? designCanvas1;
                        int cx = canvas != null && canvas.ClientSize.Width > 260 ? (canvas.ClientSize.Width - 180) / 2 : 360;
                        int cy = canvas != null && canvas.ClientSize.Height > 200 ? (canvas.ClientSize.Height - 160) / 2 : 130;
                        targetMgr.AddComponent(descriptor, new Point(Math.Max(220, cx), Math.Max(80, cy)));
                    }
                }
                if (project?.PowerSimEventSchedule != null && project.PowerSimEventSchedule.Count > 0)
                {
                    _eventSchedule = project.PowerSimEventSchedule.ToList();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    I18n.T("MainForm.MsgDescriptorFail", ex.Message),
                    I18n.T("Common.MsgTitleError"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        internal static PowerSimBuilder.ComponentEdit.McuInterruptAssistantForm.AssemblyPlacementResult ApplyPendingMcuPresetOnImport(
            CanvasManager manager,
            ComponentDescriptor controllerDescriptor,
            PowerSimBuilder.ComponentEdit.McuInterruptAssistantForm.McuPresetSpec mcuPreset)
        {
            if (manager == null || controllerDescriptor == null || mcuPreset == null)
                return null;

            var existing = manager.GetAllComponents();
            int cbX = 580;
            int cbY = existing.Count == 0 ? 100 : existing.Max(c => c.Bottom) + 60;
            manager.AddComponent(controllerDescriptor, new Point(cbX, cbY));
            var placedController = manager.GetAllComponents().Last();
            return PowerSimBuilder.ComponentEdit.McuInterruptAssistantForm.BuildAndPlacePreset(
                manager, mcuPreset, placedController);
        }

        /// <summary>
        /// Warns the user at startup if Python is not on PATH.
        /// Disables the Create Simulation button. Code generation still works.
        /// </summary>
        private void CheckPythonAtStartup()
        {
            if (PythonExecutor.IsPythonAvailable())
                return;

            if (createSimButton != null)
            {
                createSimButton.Enabled = false;
                createSimButton.ToolTipText = I18n.T("MainForm.MsgPythonMissingAtStartup");
            }

            MessageBox.Show(
                I18n.T("MainForm.MsgPythonMissingAtStartup"),
                I18n.T("Common.MsgTitleWarning"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        private void createSimButton_Click(object sender, EventArgs e)
        {
            var ws = ActiveWorkspace;
            ws.EnsureDirectories();
            ws.LocalizeProjectDependencies(_canvasManager);

            bool hasActiveBoundaryTests = _activeTab != null && !_activeTab.IsRoot &&
                _activeTab.BoundaryTestInputs != null && _activeTab.BoundaryTestInputs.Any(b => b != null && b.Enabled);
            string file_path = "";
            bool reuseExisting = false;
            if (!hasActiveBoundaryTests && File.Exists(ws.MainScriptPath))
            {
                ws.ShouldReuseSavedScript(_canvasManager, _currentTEnd, out bool canvasChanged, out bool hasLocalEdits);
                if (!canvasChanged)
                {
                    // Reproduce previously saved project simulation script (including any manual edits)
                    reuseExisting = true;
                    file_path = ws.MainScriptPath;
                }
                else if (hasLocalEdits && !Test_IsTestMode())
                {
                    var ans = MessageBox.Show(
                        this,
                        T("SimArchive.MsgRegenerateEdited",
                            "This project already has a customized simulation script (demo_main.py), and the canvas has changed.\n\n" +
                            "Yes: Back up the saved script to runs/ and regenerate from the canvas.\n" +
                            "No: Open the existing saved script as-is."),
                        T("SimArchive.Title", "Project Simulation"),
                        MessageBoxButtons.YesNoCancel,
                        MessageBoxIcon.Question);
                    if (ans == DialogResult.Cancel) return;
                    if (ans == DialogResult.No)
                    {
                        reuseExisting = true;
                        file_path = ws.MainScriptPath;
                    }
                    else
                    {
                        ws.ArchiveRunSnapshot("pre_regen_backup", true, 0, _currentTEnd, ws.MainScriptPath);
                    }
                }
                else if (!ProjectSimulationWorkspace.ScriptSupportsLivePlot(ws.MainScriptPath))
                {
                    // Legacy pre-LivePlot script: back up cleanly to runs/ before upgrading
                    ws.ArchiveRunSnapshot("legacy_pre_liveplot", true, 0, _currentTEnd, ws.MainScriptPath);
                }
            }

            if (!reuseExisting)
            {
                file_path = BuildPythonSimulationAutoSave(_canvasManager);
            }
            if (string.IsNullOrEmpty(file_path) || !File.Exists(file_path))
                return;

            double openTEnd = reuseExisting
                ? (ws.LoadManifest()?.TEnd ?? _currentTEnd)
                : _currentTEnd;
            OpenSimulationInEditor(file_path, ws, openTEnd);
        }

        private void OpenSimulationInEditor(string filePath, ProjectSimulationWorkspace ws, double initialTEnd)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;
            var targetSession = _activeTab;
            var targetManager = targetSession?.Manager ?? _canvasManager;
            // Non-modal editor: MainForm stays interactive (Save always clickable).
            var editorForm = new PythonEditorForm(filePath, true, initialTEnd: initialTEnd);
            editorForm.ProjectDir = ws.RootDir;
            editorForm.Workspace = ws;
            editorForm.CanvasManager = targetManager;
            editorForm.PlotSignalsUpdated += signals =>
            {
                targetManager.PlotSignals = signals;
                targetManager.IsModified = true;
                if (targetSession != null) RefreshTabTitle(targetSession);
                if (targetSession == null || ReferenceEquals(_activeTab, targetSession))
                {
                    UpdateSaveStatus();
                    RefreshCanvasPlotBadges();
                }
            };
            editorForm.PlotSettingsUpdated += settings =>
            {
                targetManager.PlotSettings = settings;
                targetManager.IsModified = true;
                if (targetSession != null) RefreshTabTitle(targetSession);
                if (targetSession == null || ReferenceEquals(_activeTab, targetSession))
                {
                    UpdateSaveStatus();
                    RefreshCanvasPlotBadges();
                }
            };
            editorForm.SuggestedInitialDirectory = ws.GeneratedDir;
            editorForm.SimTimeChanged += (s, v) =>
            {
                if (targetSession != null) targetSession.CurrentTEnd = v;
                if (targetSession == null || ReferenceEquals(_activeTab, targetSession))
                    _currentTEnd = v;
            };
            editorForm.Executor = new PythonExecutor
            {
                SilentMode = true,
                ProjectDirectory = ws.RootDir,
            };
            if (Test_IsTestMode()) editorForm.SuppressDialogs = true;
            editorForm.EventSchedule = _eventSchedule;
            editorForm.EventTargetCandidates = BuildEventTargetCandidates();
            editorForm.FormClosed += (s, e) => this.Activate();
            editorForm.Show(this);
        }

        private void RebuildSimulationFromCanvas()
        {
            var ws = ActiveWorkspace;
            ws.EnsureDirectories();
            if (File.Exists(ws.MainScriptPath) && ws.HasScriptLocalEdits(ws.MainScriptPath))
            {
                ws.ArchiveRunSnapshot("pre_rebuild_backup", true, 0, _currentTEnd, ws.MainScriptPath);
            }
            string filePath = BuildPythonSimulationAutoSave(_canvasManager);
            if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
            {
                OpenSimulationInEditor(filePath, ws, _currentTEnd);
            }
        }

        private void ShowSimulationHistoryDialog()
        {
            var ws = ActiveWorkspace;
            ws.EnsureDirectories();
            using var dlg = new SimulationHistoryForm(ws, _canvasManager, _currentTEnd);
            dlg.OpenScriptRequested += (scriptPath, tEnd) =>
            {
                OpenSimulationInEditor(scriptPath, ws, tEnd);
            };
            dlg.RebuildRequested += () => RebuildSimulationFromCanvas();
            dlg.ShowDialog(this);
        }

        private void ExportCurrentSimulationZip()
        {
            var ws = ActiveWorkspace;
            if (!File.Exists(ws.MainScriptPath))
            {
                var built = BuildPythonSimulationAutoSave(_canvasManager);
                if (string.IsNullOrEmpty(built) || !File.Exists(built)) return;
            }

            using var dlg = new SaveFileDialog
            {
                Title = T("SimArchive.ExportZipTitle", "Export Portable Simulation ZIP"),
                Filter = "ZIP Archive (*.zip)|*.zip",
                DefaultExt = ".zip",
                AddExtension = true,
                FileName = $"{ws.ProjectName}_simulation_{DateTime.Now:yyyyMMdd}.zip",
                InitialDirectory = !string.IsNullOrEmpty(_currentProjectPath)
                    ? Path.GetDirectoryName(_currentProjectPath)
                    : Path.Combine(AppSettings.WorkspaceRoot, "projects"),
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                var res = SimulationZipExporter.Export(dlg.FileName, ws, _canvasManager, new SimulationZipOptions
                {
                    IncludePythonRuntime = true,
                    IncludeRunHistory = true,
                    IncludePlots = true,
                    IncludeProjectArchive = true,
                });
                MessageBox.Show(
                    this,
                    string.Format(
                        T("SimArchive.MsgExportSuccess", "Exported simulation ZIP ({0} files):\n{1}"),
                        res.FileCount, res.ZipPath),
                    T("Common.MsgTitleSuccess", "Success"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, T("Common.MsgTitleError", "Error"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OpenProjectSimulationFolder()
        {
            var ws = ActiveWorkspace;
            ws.EnsureDirectories();
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = ws.RootDir,
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, T("Common.MsgTitleError", "Error"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        /// <summary>
        /// Pythonシミュレーションコードの出力ディレクトリパスを取得します
        /// 処理内容:
        ///   - アプリケーションデータフォルダ下に専用ディレクトリを構成
        ///   - ディレクトリが存在しない場合は新規作成
        /// 注意点:
        ///   - 環境ごとの適切なアプリケーションデータフォルダを使用
        ///   - マルチユーザー環境でも安全に動作
        /// 出力例:
        ///   - Windows: C:\Users\[ユーザー名]\AppData\Roaming\PowerSimBuilder\PythonOutput\
        ///   - macOS: /Users/[ユーザー名]/.config/PowerSimBuilder/PythonOutput/
        ///   - Linux: /home/[ユーザー名]/.config/PowerSimBuilder/PythonOutput/
        /// </summary>
        /// <returns>Pythonコードファイルの保存先ディレクトリのフルパス</returns>
        private string GetPythonOutputDirectory()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string outputDir = Path.Combine(appData, "PowerSimBuilder", "PythonOutput");

            if (!Directory.Exists(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            return outputDir;
        }

        /// <summary>
        /// 接続選択イベントハンドラ
        /// 注意点: プロパティグリッドに接続プロパティを表示
        /// </summary>
        private void DesignCanvas_ConnectionSelected(object sender, ConnectionEventArgs e)
        {
            if (e.Connection != null)
            {
                propertyGrid1.SelectedObject = new ConnectionProperties(e.Connection);
            }
            else
            {
                propertyGrid1.SelectedObject = null;
            }
        }

        /// <summary>
        /// プロパティ値変更イベント
        /// 注意点: 故障監視システムの条件編集をトリガー
        /// </summary>
        private void propertyGrid1_PropertyValueChanged(object s, PropertyValueChangedEventArgs e)
        {
            if (_canvasManager.SelectedComponent?.Descriptor.Type == "FaultMonitor" &&
                e.ChangedItem.Label == "Conditions")
            {
                OpenFaultConditionEditor();
            }
        }

        /// <summary>
        /// 故障条件エディタを開く
        /// 注意点: 選択中の故障監視システムに対して実行
        /// </summary>
        public void OpenFaultConditionEditor()
        {
            var components = _canvasManager.GetAllComponents();
            using (var form = new FaultConditionEditorForm(components))
            {
                if (form.ShowDialog() == DialogResult.OK)
                {
                    var faultMonitor = _canvasManager.SelectedComponent;
                    if (faultMonitor != null)
                    {
                        faultMonitor.Parameters["Conditions"] = form.Conditions;
                    }
                }
            }
        }

        /// <summary>
        /// 保存状態を更新
        /// 注意点: 保存ボタンの有効状態を制御
        /// </summary>
        private void UpdateSaveStatus()
        {
            saveButton.Enabled = _canvasManager.IsModified;
            if (saveAsButton != null) saveAsButton.Enabled = true;
            if (_menuSave != null) _menuSave.Enabled = _canvasManager.IsModified;
        }

        /// <summary>
        /// UNDO/REDOボタン状態を更新
        /// </summary>
        private void UpdateUndoRedoButtons()
        {
            undoButton.Enabled = _canvasManager.CanUndo;
            redoButton.Enabled = _canvasManager.CanRedo;
            if (_menuUndo != null) _menuUndo.Enabled = _canvasManager.CanUndo;
            if (_menuRedo != null) _menuRedo.Enabled = _canvasManager.CanRedo;
        }

        /// <summary>
        /// 削除ボタン状態を更新
        /// 注意点: 選択対象がある場合のみ有効化
        /// </summary>
        private void UpdateDeleteButton()
        {
            removePalletButton.Enabled =
                _canvasManager.SelectedComponent != null ||
                _canvasManager.SelectedConnection != null;
        }
        /// <summary>
        /// CanvasManagerからコンポーネントと接続情報を取得し、SaveFileDialogを使用して
        /// Pythonシミュレーションファイルを生成します
        /// </summary>
        /// <param name="manager">コンポーネントと接続情報を含むCanvasManagerインスタンス</param>
        /// <returns>生成されたPythonファイルのパス。ユーザーがキャンセルした場合やエラーが発生した場合は空文字列を返します</returns>
        /// <summary>
        /// Auto-save Python simulation to generated/demo_main.py (no dialog).
        /// Used by Create Simulation button to avoid double-dialog UX.
        /// </summary>
        public string BuildPythonSimulationAutoSave(CanvasManager manager)
        {
            if (!Test_IsTestMode() && manager != null)
            {
                var preWarnings = PreSimulationValidator.Validate(
                    manager.GetAllComponents(),
                    manager.Connections,
                    manager.PlotSignals);
                if (preWarnings.Count > 0)
                {
                    using var warnDlg = new PreSimulationWarningDialog(preWarnings);
                    if (warnDlg.ShowDialog(this) != DialogResult.OK)
                        return string.Empty;
                }
            }

            var ws = ActiveWorkspace;
            ws.EnsureDirectories();
            ws.LocalizeProjectDependencies(manager);
            string outputPath = ws.MainScriptPath;
            string outputDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDir))
                Directory.CreateDirectory(outputDir);

            try
            {
                List<ComponentDescriptor> components = manager.UsedComponentDescriptors;
                List<ComponentControl> componentInstances = manager.GetAllComponents();
                List<Connection> connections = manager.Connections;

                var builder = new PythonSimulationMainBuilder();
                builder.FilePath = outputPath;
                builder.TEnd = _currentTEnd;
                builder.PlotSignals = manager.PlotSignals;
                builder.PlotSettings = manager.PlotSettings;
            builder.EventSchedule = _eventSchedule;
                builder.BoundaryInputs = (_activeTab != null && !_activeTab.IsRoot && ReferenceEquals(_activeTab.Manager, manager))
                    ? _activeTab.BoundaryTestInputs
                    : null;
                builder.Components = components;
                builder.ComponentInstances = componentInstances;
                builder.Connections = connections;
                builder.ErrorHandler = (category, message) =>
                {
                    MessageBox.Show(I18n.T("MainForm.MsgErrCategory", category, message),
                        I18n.T("Common.MsgTitleError"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                };
                builder.BuildPythonSimulationFile();
                ws.UpdateGenerationManifest(manager, _currentTEnd, outputPath);
                return outputPath;
            }
            catch (Exception ex)
            {
                MessageBox.Show(I18n.T("MainForm.MsgGenerateFail", ex.Message),
                    I18n.T("Common.MsgTitleError"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return string.Empty;
            }
        }

        public string BuildPythonSimulationWithFileDialog(CanvasManager manager)
        {
            List<ComponentDescriptor> components = manager.UsedComponentDescriptors;
            List<ComponentControl> componentInstances = manager.GetAllComponents();  // Task 3-C-8
            List<Connection> connections = manager.Connections;
            string pyfile = string.Empty;
            try
            {
                // SaveFileDialogのインスタンスを作成（Windows FormsではOpenFileDialogではなくSaveFileDialogを使用）
                SaveFileDialog saveFileDialog = new SaveFileDialog();

                // ダイアログの設定
                saveFileDialog.Title = I18n.T("MainForm.SimSaveTitle");
                saveFileDialog.Filter = I18n.T("Common.FilterPython");
                saveFileDialog.DefaultExt = ".py";
                saveFileDialog.AddExtension = true;

                // 初期ディレクトリを設定（オプション）
                saveFileDialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

                // ダイアログを表示し、ユーザーがOKをクリックしたか確認
                if (saveFileDialog.ShowDialog() == DialogResult.OK)
                {
                    // PythonSimulationMainBuilderのインスタンスを作成
                    PythonSimulationMainBuilder builder = new PythonSimulationMainBuilder();

                    // ファイルパスを設定
                    builder.FilePath = saveFileDialog.FileName;
                    builder.TEnd = _currentTEnd;
                    builder.PlotSignals = manager.PlotSignals;
                builder.PlotSettings = manager.PlotSettings;
            builder.EventSchedule = _eventSchedule;
                    pyfile = builder.FilePath;

                    // コンポーネントと接続を引数から設定
                    builder.Components = components;
                    builder.ComponentInstances = componentInstances;  // Task 3-C-8
                    builder.Connections = connections;

                    // エラーハンドラーを設定（オプション）
                    builder.ErrorHandler = (category, message) =>
                    {
                        MessageBox.Show(I18n.T("MainForm.MsgErrCategory", category, message), I18n.T("Common.MsgTitleError"),
                                      MessageBoxButtons.OK, MessageBoxIcon.Error);
                    };

                    // ファイルをビルド
                    builder.BuildPythonSimulationFile();

                    // Task 3-C-11: 「生成成功」MessageBox は削除（PythonEditorForm がすぐ開く）
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(I18n.T("MainForm.MsgGenerateFail", ex.Message),
                              I18n.T("Common.MsgTitleError"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return pyfile;
        }
    }
}
