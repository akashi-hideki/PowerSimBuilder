using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    public partial class MainForm
    {
        private TabControl _canvasTabControl;
        private readonly List<CanvasTabSession> _tabs = new List<CanvasTabSession>();
        private CanvasTabSession _rootTab;
        private CanvasTabSession _activeTab;
        private bool _switchingTabs;
        private ContextMenuStrip _tabStripContextMenu;
        private CanvasTabSession _contextMenuTargetTab;

        private void InitializeTabbedCanvasHost(Panel placeholder, DesignCanvas rootCanvas)
        {
            _canvasTabControl = new TabControl
            {
                Name = "canvasTabControl",
                AccessibleName = "canvasTabControl",
                Dock = placeholder.Dock,
                Location = placeholder.Location,
                Size = placeholder.Size,
                Anchor = placeholder.Anchor,
                Margin = placeholder.Margin,
                Visible = placeholder.Visible,
            };

            var rootPage = new TabPage(T("SubsystemTab.RootTitle", "Main Project"))
            {
                Name = "tabPageMain",
                UseVisualStyleBackColor = true,
            };
            rootCanvas.Dock = DockStyle.Fill;
            rootPage.Controls.Add(rootCanvas);
            _canvasTabControl.TabPages.Add(rootPage);

            var parent = placeholder.Parent;
            int index = parent.Controls.IndexOf(placeholder);
            parent.Controls.Remove(placeholder);
            parent.Controls.Add(_canvasTabControl);
            parent.Controls.SetChildIndex(_canvasTabControl, index);
            placeholder.Dispose();

            _tabStripContextMenu = new ContextMenuStrip();
            var closeTabItem = new ToolStripMenuItem(T("SubsystemTab.MenuCloseTab", "Close Subsystem Tab"))
            {
                Name = "menuCloseSubsystemTab",
            };
            closeTabItem.Click += (_, __) =>
            {
                if (_contextMenuTargetTab != null && !_contextMenuTargetTab.IsRoot)
                    CloseSubsystemTab(_contextMenuTargetTab);
            };
            var closeOthersItem = new ToolStripMenuItem(T("SubsystemTab.MenuCloseAllSubsystems", "Close All Subsystem Tabs"))
            {
                Name = "menuCloseAllSubsystemTabs",
            };
            closeOthersItem.Click += (_, __) => CloseAllSubsystemTabs(forceDiscard: false);
            _tabStripContextMenu.Items.Add(closeTabItem);
            _tabStripContextMenu.Items.Add(closeOthersItem);

            _canvasTabControl.SelectedIndexChanged += (_, __) =>
            {
                if (_switchingTabs || _canvasTabControl.SelectedTab == null) return;
                var next = _tabs.FirstOrDefault(t => ReferenceEquals(t.TabPage, _canvasTabControl.SelectedTab));
                if (next != null && !ReferenceEquals(next, _activeTab))
                {
                    SwitchToTab(next);
                }
            };

            _canvasTabControl.MouseDown += CanvasTabControl_MouseDown;
        }

        private void RegisterRootTabSession()
        {
            _tabs.Clear();
            _rootTab = new CanvasTabSession
            {
                TabPage = _canvasTabControl.TabPages[0],
                Canvas = designCanvas1,
                Manager = _canvasManager,
                Workspace = ActiveWorkspace,
                ProjectPath = _currentProjectPath ?? "",
                CurrentTEnd = _currentTEnd,
                LastExternalGeneratedDir = _lastExternalGeneratedDir ?? "",
                IsRoot = true,
            };
            _rootTab.TabPage.Tag = _rootTab;
            _tabs.Add(_rootTab);
            _activeTab = _rootTab;
            WireTabSessionEvents(_rootTab);
            RefreshTabTitle(_rootTab);
        }

        private void WireTabSessionEvents(CanvasTabSession session)
        {
            if (session?.Canvas == null || session.Manager == null) return;

            session.Canvas.ConnectionRenderer = new BezierConnectionRenderer();
            session.Canvas.BorderStyle = BorderStyle.FixedSingle;
            session.Canvas.BackColor = Color.White;

            session.Manager.CanvasModified += (_, __) => OnTabCanvasModified(session);
            session.Manager.SelectionChanged += (_, __) =>
            {
                if (ReferenceEquals(_activeTab, session))
                    CanvasManager_SelectionChanged(this, EventArgs.Empty);
            };
            session.Canvas.ConnectionSelected += (_, args) =>
            {
                if (ReferenceEquals(_activeTab, session))
                    DesignCanvas_ConnectionSelected(this, args);
            };
            session.Canvas.PlotSignalToggleRequested += (_, args) =>
            {
                if (ReferenceEquals(_activeTab, session))
                    ToggleCanvasPlotSignal(args);
            };
            session.Canvas.OpenSubsystemComponentRequested += (_, comp) =>
            {
                OpenSubsystemTab(comp?.Descriptor?.Name, comp, session);
            };
            session.Canvas.McuInterruptSetupRequested += (_, ctrl) =>
            {
                if (ReferenceEquals(_activeTab, session))
                    ShowMcuInterruptAssistantDialog(ctrl);
            };
            session.Canvas.ConnectIrqIsrRequested += (_, ctrl) =>
            {
                if (ReferenceEquals(_activeTab, session))
                    ShowConnectIrqIsrDialog(ctrl);
            };
            session.Canvas.QuickIrqConnectRequested += (_, args) =>
            {
                if (ReferenceEquals(_activeTab, session))
                    ShowConnectIrqIsrDialog(args.TargetController, args.Source, args.SourcePort);
            };
            session.Canvas.PortsChanged += (_, __) => OnTabCanvasModified(session);
        }

        private void OnTabCanvasModified(CanvasTabSession session)
        {
            if (session == null) return;
            RefreshTabTitle(session);
            if (!session.IsRoot)
                RefreshSubsystemBoundaryBadges(session);
            if (ReferenceEquals(_activeTab, session))
            {
                CanvasManager_CanvasModified(this, EventArgs.Empty);
            }
        }

        private void SaveCurrentActiveTabState()
        {
            if (_activeTab == null) return;
            _activeTab.Canvas = designCanvas1;
            _activeTab.Manager = _canvasManager;
            _activeTab.Workspace = _projectWorkspace;
            _activeTab.ProjectPath = _currentProjectPath ?? "";
            _activeTab.CurrentTEnd = _currentTEnd;
            _activeTab.LastExternalGeneratedDir = _lastExternalGeneratedDir ?? "";
            _activeTab.LastMissingExternalFmus = Test_LastMissingExternalFmus ?? new List<ExternalFmu>();
        }

        private void SwitchToTab(CanvasTabSession target)
        {
            if (target == null) return;
            _switchingTabs = true;
            try
            {
                SaveCurrentActiveTabState();
                _activeTab = target;
                designCanvas1 = target.Canvas;
                _canvasManager = target.Manager;
                _projectWorkspace = target.Workspace;
                _currentProjectPath = target.ProjectPath ?? "";
                _currentTEnd = target.CurrentTEnd > 0 ? target.CurrentTEnd : 5.0;
                _lastExternalGeneratedDir = target.LastExternalGeneratedDir ?? "";
                _editingSubsystemName = target.IsRoot ? "" : (target.SubsystemName ?? "");
                Test_LastMissingExternalFmus = target.LastMissingExternalFmus ?? new List<ExternalFmu>();

                if (_canvasTabControl != null && !ReferenceEquals(_canvasTabControl.SelectedTab, target.TabPage))
                {
                    _canvasTabControl.SelectedTab = target.TabPage;
                }

                if (propertyGrid1 != null)
                {
                    propertyGrid1.SelectedObject = _canvasManager?.SelectedComponent?.Parameters;
                }
                UpdateSaveStatus();
                UpdateUndoRedoButtons();
                UpdateDeleteButton();
                UpdateEditingTitle(_editingSubsystemName);
                RefreshTabTitle(target);
                RefreshCanvasPlotBadges();
                if (!target.IsRoot)
                {
                    RebuildBreadcrumb(target);
                    RefreshSubsystemBoundaryBadges(target);
                    if (target.BtnSyncFromParent != null)
                        target.BtnSyncFromParent.Enabled = ResolveParentSourceComponent(target) != null;
                }
                SyncPaletteTabForCanvasSession(target);
            }
            finally
            {
                _switchingTabs = false;
            }
        }

        private void SyncPaletteTabForCanvasSession(CanvasTabSession session)
        {
            if (_paletteTabStrip == null || _paletteTabStrip.TabCount < 2 || session == null) return;
            if (session.IsRoot)
            {
                if (_paletteTabStrip.SelectedIndex != 0)
                    _paletteTabStrip.SelectedIndex = 0;
                return;
            }

            bool isMcuTab =
                (session.SubsystemName ?? "").IndexOf("mcu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (session.Manager?.GetAllComponents()?.Any(c =>
                    c?.Descriptor != null &&
                    (string.Equals(c.Descriptor.Type, "ControllerBox", StringComparison.Ordinal) ||
                     string.Equals(c.Descriptor.Category, ComponentPalette.McuCategoryName, StringComparison.OrdinalIgnoreCase))) == true);

            if (isMcuTab && _paletteTabStrip.SelectedIndex != 1)
                _paletteTabStrip.SelectedIndex = 1;
        }

        public void CreateNewMcuSubsystemTab(string initialName = null, ComponentDescriptor importedControllerDescriptor = null)
        {
            if (_canvasTabControl == null || componentPalette1 == null) return;

            string baseName = string.IsNullOrWhiteSpace(initialName) ? "McuSubsystem" : initialName.Trim();
            string subName = baseName;
            int suffix = 2;
            while (_tabs.Any(t => !t.IsRoot && string.Equals(t.SubsystemName, subName, StringComparison.OrdinalIgnoreCase)))
            {
                subName = $"{baseName}_{suffix++}";
            }

            var subCanvas = new DesignCanvas
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
            };
            var subManager = new CanvasManager(subCanvas, componentPalette1);

            var page = new TabPage($"[Sub] {subName}  ×")
            {
                Name = $"tabPageSub_{subName}",
                UseVisualStyleBackColor = true,
            };

            var banner = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = Color.FromArgb(232, 244, 236),
                Padding = new Padding(8, 5, 8, 5),
            };
            var lblHint = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
                ForeColor = Color.FromArgb(24, 92, 48),
                Text = T("McuSubsystem.BannerHint", "MCU Subsystem: 1) Import StaTable -> 2) Wire Peripherals/IRQ -> 3) Register Subsystem."),
            };
            var btnImportStaTable = new Button
            {
                Name = "btnBannerImportStaTable",
                Text = I18n.T("MainForm.BtnStaTableImport"),
                Dock = DockStyle.Right,
                Width = 145,
                Margin = new Padding(0, 0, 6, 0),
                Font = new Font("Yu Gothic UI", 8.5F, FontStyle.Bold),
                UseVisualStyleBackColor = true,
            };
            btnImportStaTable.Click += staTableImportButton_Click;
            var btnTestHarness = new Button
            {
                Name = "btnBannerAddTestHarness",
                Text = T("McuSubsystem.BtnTestHarness", "Add Test Inputs"),
                Dock = DockStyle.Right,
                Width = 125,
                Margin = new Padding(0, 0, 6, 0),
                Font = new Font("Yu Gothic UI", 8.5F, FontStyle.Regular),
                UseVisualStyleBackColor = true,
            };
            btnTestHarness.Click += (_, __) => AttachStandaloneMcuTestInputs(subManager);
            var btnRegister = new Button
            {
                Name = "btnBannerRegisterMcuSubsystem",
                Text = T("Subsystem.ToolbarButton", "Register Subsystem"),
                Dock = DockStyle.Right,
                Width = 150,
                Font = new Font("Yu Gothic UI", 8.5F, FontStyle.Bold),
                UseVisualStyleBackColor = true,
            };
            btnRegister.Click += registerSubsystemMenuItem_Click;
            banner.Controls.Add(lblHint);
            banner.Controls.Add(btnTestHarness);
            banner.Controls.Add(btnImportStaTable);
            banner.Controls.Add(btnRegister);

            page.Controls.Add(subCanvas);
            page.Controls.Add(banner);
            _canvasTabControl.TabPages.Add(page);

            var session = new CanvasTabSession
            {
                TabPage = page,
                Canvas = subCanvas,
                Manager = subManager,
                Workspace = null,
                ProjectPath = "",
                CurrentTEnd = 10.0,
                IsRoot = false,
                SubsystemName = subName,
                SubsystemDir = "",
                ParentSession = _rootTab,
            };
            page.Tag = session;
            _tabs.Add(session);
            WireTabSessionEvents(session);

            // Place the imported StaTable ControllerBox centered on the canvas if provided
            if (importedControllerDescriptor != null)
            {
                int cx = subCanvas.ClientSize.Width > 260 ? (subCanvas.ClientSize.Width - 180) / 2 : 360;
                int cy = subCanvas.ClientSize.Height > 200 ? (subCanvas.ClientSize.Height - 160) / 2 : 130;
                subManager.AddComponent(importedControllerDescriptor, new Point(Math.Max(220, cx), Math.Max(80, cy)));
            }

            SwitchToTab(session);
        }

        private static void CenterControllerBoxIfPresent(CanvasTabSession session)
        {
            if (session?.Manager == null || session.Canvas == null) return;
            var comps = session.Manager.GetAllComponents();
            var cb = comps.FirstOrDefault(c => c?.Descriptor != null &&
                string.Equals(c.Descriptor.Type, "ControllerBox", StringComparison.Ordinal));
            if (cb == null) return;

            int cw = session.Canvas.ClientSize.Width > 300 ? session.Canvas.ClientSize.Width : 900;
            int ch = session.Canvas.ClientSize.Height > 220 ? session.Canvas.ClientSize.Height : 480;
            int centerX = Math.Max(260, (cw - cb.Width) / 2);
            int centerY = Math.Max(80, (ch - cb.Height) / 2);
            cb.Location = new Point(centerX, centerY);

            int leftY = 60;
            int rightY = 60;
            var conns = session.Manager.Connections;
            foreach (var c in comps)
            {
                if (c == null || ReferenceEquals(c, cb)) continue;
                bool feedsCb = conns.Any(cn => ReferenceEquals(cn.StartComponent, c) && ReferenceEquals(cn.EndComponent, cb));
                bool fromCb = conns.Any(cn => ReferenceEquals(cn.StartComponent, cb) && ReferenceEquals(cn.EndComponent, c));
                if (fromCb && !feedsCb)
                {
                    c.Location = new Point(centerX + cb.Width + 100, rightY);
                    rightY += c.Height + 45;
                }
                else
                {
                    c.Location = new Point(Math.Max(40, centerX - c.Width - 100), leftY);
                    leftY += c.Height + 45;
                }
            }
            session.Canvas.Invalidate();
        }

        internal void OpenAllSubsystemTabsForRoot(CanvasTabSession rootSession)
        {
            if (rootSession?.Manager == null || !rootSession.IsRoot) return;
            var subComps = rootSession.Manager.GetAllComponents()
                .Where(c => c?.Descriptor != null &&
                            string.Equals(c.Descriptor.Type, "Subsystem", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(c.Descriptor.Name))
                .ToList();
            if (subComps.Count == 0) return;

            var openedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var comp in subComps)
            {
                if (!openedNames.Add(comp.Descriptor.Name)) continue;
                try
                {
                    OpenSubsystemTab(comp.Descriptor.Name, comp, rootSession);
                }
                catch
                {
                    // Best-effort: never block project load if a subsystem dir is unavailable
                }
            }
            SwitchToTab(rootSession);
        }

        internal int AttachStandaloneMcuTestInputs(CanvasManager manager)
        {
            if (manager == null) return 0;
            if (!ComponentDescriptorDictionary.Descriptors.TryGetValue("Step / Pulse", out var stepDesc))
                return 0;

            var existingConns = manager.Connections;
            int added = 0;
            int offsetY = 40;
            foreach (var comp in manager.GetAllComponents().ToList())
            {
                if (comp?.Descriptor == null) continue;
                string targetPort = null;
                if (string.Equals(comp.Descriptor.Type, "McuExtIrq", StringComparison.Ordinal))
                    targetPort = "pin";
                else if (string.Equals(comp.Descriptor.Type, "McuAdc", StringComparison.Ordinal))
                    targetPort = "vin";
                else if (string.Equals(comp.Descriptor.Type, "MtuInputCapture", StringComparison.Ordinal))
                    targetPort = "pin_in";

                if (targetPort == null) continue;
                bool alreadyWired = existingConns.Any(c =>
                    ReferenceEquals(c.EndComponent, comp) &&
                    string.Equals(c.EndPort, targetPort, StringComparison.Ordinal));
                if (alreadyWired) continue;

                int x = Math.Max(20, comp.Left - 220);
                int y = Math.Max(20, comp.Top + (added * 30));
                manager.AddComponent(stepDesc, new Point(x, y));
                var src = manager.GetAllComponents().Last();
                src.Parameters["step_time_s"] = 2.0 + added * 1.0;
                src.Parameters["duration_s"] = 0.0;
                src.Parameters["initial_value"] = 0.0;
                src.Parameters["high_value"] = targetPort == "vin" ? 2.5 : 1.0;
                manager.AddConnection(src, "value", comp, targetPort);
                added++;
                offsetY += 60;
            }
            return added;
        }

        private void RefreshTabTitle(CanvasTabSession session)
        {
            if (session?.TabPage == null) return;
            string star = session.Manager != null && session.Manager.IsModified ? "*" : "";
            if (session.IsRoot)
            {
                string rootLabel = !string.IsNullOrEmpty(session.ProjectPath)
                    ? Path.GetFileNameWithoutExtension(session.ProjectPath)
                    : T("SubsystemTab.RootTitle", "Main Project");
                session.TabPage.Text = rootLabel + star;
            }
            else
            {
                session.TabPage.Text = $"[Sub] {session.SubsystemName}{star}  ×";
                session.TabPage.ToolTipText = string.IsNullOrEmpty(session.InstanceLabel)
                    ? session.SubsystemDir
                    : $"{session.SubsystemName} (instance: {session.InstanceLabel})\n{session.SubsystemDir}";
            }
        }

        private void CanvasTabControl_MouseDown(object sender, MouseEventArgs e)
        {
            if (_canvasTabControl == null) return;
            for (int i = 0; i < _canvasTabControl.TabPages.Count; i++)
            {
                var rect = _canvasTabControl.GetTabRect(i);
                if (!rect.Contains(e.Location)) continue;

                var page = _canvasTabControl.TabPages[i];
                var session = _tabs.FirstOrDefault(t => ReferenceEquals(t.TabPage, page));
                if (session == null || session.IsRoot) return;

                if (e.Button == MouseButtons.Middle)
                {
                    CloseSubsystemTab(session);
                    return;
                }

                if (e.Button == MouseButtons.Right)
                {
                    _contextMenuTargetTab = session;
                    _tabStripContextMenu?.Show(_canvasTabControl, e.Location);
                    return;
                }

                if (e.Button == MouseButtons.Left)
                {
                    var closeZone = new Rectangle(rect.Right - 22, rect.Top, 22, rect.Height);
                    if (closeZone.Contains(e.Location))
                    {
                        CloseSubsystemTab(session);
                        return;
                    }
                }
            }
        }

        private void OpenSubsystemTab(
            string subsystemName,
            ComponentControl sourceComponent = null,
            CanvasTabSession parentSession = null)
        {
            if (string.IsNullOrWhiteSpace(subsystemName)) return;

            var parent = parentSession ?? _activeTab ?? _rootTab;
            var cwd = Directory.GetCurrentDirectory();
            var resolution = SubsystemSourceResolver.Resolve(
                subsystemName,
                sourceComponent?.Descriptor?.SubsystemDir,
                parent?.Workspace,
                cwd);

            // Reuse already-open tab for this subsystem
            var existing = _tabs.FirstOrDefault(t =>
                !t.IsRoot &&
                string.Equals(t.SubsystemName, subsystemName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                if (sourceComponent != null)
                {
                    existing.SourceComponent = sourceComponent;
                    if (!string.IsNullOrWhiteSpace(sourceComponent.InstanceName))
                        existing.InstanceLabel = sourceComponent.InstanceName;
                    if (parent != null) existing.ParentSession = parent;
                    UpdateSubsystemBannerText(existing);
                    RebuildBreadcrumb(existing);
                }
                SwitchToTab(existing);
                return;
            }

            if (!resolution.CanOpen)
            {
                MessageBox.Show(this,
                    $"Editable source_project.psbproj was not found for '{subsystemName}'.\n" +
                    "Re-register this subsystem once to enable internal editing.",
                    I18n.T("Common.MsgTitleInfo"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var subCanvas = new DesignCanvas();
            var subManager = new CanvasManager(subCanvas, componentPalette1);
            var canonicalDir = SubsystemSourceResolver.ResolvePrimaryUserSubsystemDir(subsystemName, resolution.SubsystemDir, cwd);
            var subProjPath = resolution.HasSourceProject
                ? resolution.SourceProjectPath
                : Path.Combine(canonicalDir, "source_project.psbproj");
            var subWorkspace = ProjectSimulationWorkspace.ForSubsystem(subsystemName, subProjPath);

            var subPage = new TabPage($"[Sub] {subsystemName}  ×")
            {
                Name = "tabPageSub_" + subsystemName,
                UseVisualStyleBackColor = true,
            };

            var banner = new Panel
            {
                Dock = DockStyle.Top,
                Height = 40,
                BackColor = Color.FromArgb(236, 243, 252),
                Padding = new Padding(8, 6, 8, 6),
            };
            var breadcrumbPanel = new FlowLayoutPanel
            {
                Name = "pnlSubsystemBreadcrumb",
                Dock = DockStyle.Left,
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(0, 4, 4, 0),
                Margin = new Padding(0),
            };
            var lblInfo = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Font = new Font(this.Font.FontFamily, this.Font.Size, FontStyle.Bold),
                ForeColor = Color.FromArgb(24, 62, 110),
            };
            var btnClose = new Button
            {
                Name = "btnCloseSubsystemTab",
                AccessibleName = "btnCloseSubsystemTab",
                Text = T("SubsystemTab.BtnClose", "Close Tab"),
                Dock = DockStyle.Right,
                Width = 86,
                UseVisualStyleBackColor = true,
                Margin = new Padding(4, 0, 0, 0),
            };
            var btnApply = new Button
            {
                Name = "btnApplySubsystemTab",
                AccessibleName = "btnApplySubsystemTab",
                Text = T("SubsystemTab.BtnApply", "Save & Update Subsystem"),
                Dock = DockStyle.Right,
                Width = 172,
                BackColor = Color.FromArgb(30, 102, 185),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font(this.Font.FontFamily, this.Font.Size, FontStyle.Bold),
            };
            var btnSyncParent = new Button
            {
                Name = "btnSyncSubsystemParams",
                AccessibleName = "btnSyncSubsystemParams",
                Text = T("SubsystemTab.BtnSyncParams", "Sync"),
                Dock = DockStyle.Right,
                Width = 76,
                UseVisualStyleBackColor = true,
                Enabled = sourceComponent != null,
            };
            var btnTestInputs = new Button
            {
                Name = "btnBoundaryTestInputs",
                AccessibleName = "btnBoundaryTestInputs",
                Text = T("SubsystemTab.BtnTestInputs", "Test Inputs..."),
                Dock = DockStyle.Right,
                Width = 94,
                UseVisualStyleBackColor = true,
            };

            var btnSubImportStaTable = new Button
            {
                Name = "btnSubImportStaTable",
                AccessibleName = "btnSubImportStaTable",
                Text = "StaTable...",
                Dock = DockStyle.Right,
                Width = 86,
                Font = new Font(this.Font.FontFamily, this.Font.Size, FontStyle.Bold),
                UseVisualStyleBackColor = true,
            };
            btnSubImportStaTable.Click += staTableImportButton_Click;

            banner.Controls.Add(lblInfo);
            banner.Controls.Add(breadcrumbPanel);
            banner.Controls.Add(btnSubImportStaTable);
            banner.Controls.Add(btnTestInputs);
            banner.Controls.Add(btnSyncParent);
            banner.Controls.Add(btnApply);
            banner.Controls.Add(btnClose);

            subCanvas.Dock = DockStyle.Fill;
            subPage.Controls.Add(subCanvas);
            subPage.Controls.Add(banner);

            var session = new CanvasTabSession
            {
                TabPage = subPage,
                Canvas = subCanvas,
                Manager = subManager,
                Workspace = subWorkspace,
                ProjectPath = subProjPath,
                IsRoot = false,
                SubsystemName = subsystemName,
                SubsystemDir = canonicalDir,
                InstanceLabel = sourceComponent?.InstanceName ?? "",
                OpenedFromReconstruction = !resolution.HasSourceProject,
                ParentSession = parent,
                SourceComponent = sourceComponent,
                HeaderBanner = banner,
                BreadcrumbPanel = breadcrumbPanel,
                HeaderInfoLabel = lblInfo,
                BtnBoundaryInputs = btnTestInputs,
                BtnSyncFromParent = btnSyncParent,
                BtnApplySubsystem = btnApply,
                BtnCloseTab = btnClose,
            };
            subPage.Tag = session;

            btnTestInputs.Click += (_, __) => ShowBoundaryTestInputsDialog(session);
            btnSyncParent.Click += (_, __) => SyncParamsFromParentInstance(session, showToast: true);
            btnApply.Click += (_, __) => ApplySubsystemTab(session, showSuccessToast: true);
            btnClose.Click += (_, __) => CloseSubsystemTab(session);

            WireTabSessionEvents(session);

            _tabs.Add(session);
            _canvasTabControl.TabPages.Add(subPage);
            SwitchToTab(session);

            if (resolution.HasSourceProject)
            {
                LoadProjectIntoSession(session, resolution.SourceProjectPath);
                session.ProjectPath = Path.Combine(canonicalDir, "source_project.psbproj");
                _currentProjectPath = session.ProjectPath;
            }
            else
            {
                if (!LoadReconstructedDemoIntoSession(session, resolution.DemoMainPath))
                {
                    CloseSubsystemTab(session, forceDiscard: true);
                    return;
                }
            }

            session.Manager.IsModified = false;
            RebuildBreadcrumb(session);
            UpdateSubsystemBannerText(session);
            RefreshSubsystemBoundaryBadges(session);
            RefreshTabTitle(session);
            UpdateSaveStatus();
            UpdateEditingTitle(session.SubsystemName);
        }

        private void RebuildBreadcrumb(CanvasTabSession session)
        {
            if (session == null || session.IsRoot || session.BreadcrumbPanel == null) return;
            var chain = new List<CanvasTabSession>();
            var visited = new HashSet<CanvasTabSession>();
            var cur = session;
            while (cur != null && visited.Add(cur))
            {
                chain.Add(cur);
                if (cur.IsRoot) break;
                cur = cur.ParentSession;
                if (cur != null && !_tabs.Contains(cur))
                    cur = _rootTab;
            }
            chain.Reverse();

            session.BreadcrumbPanel.SuspendLayout();
            try
            {
                session.BreadcrumbPanel.Controls.Clear();
                for (int i = 0; i < chain.Count; i++)
                {
                    var node = chain[i];
                    var label = node.IsRoot
                        ? T("SubsystemTab.RootTitle", "Main Project")
                        : node.SubsystemName;
                    bool isCurrent = ReferenceEquals(node, session);

                    if (isCurrent)
                    {
                        var curLbl = new Label
                        {
                            AutoSize = true,
                            Text = label,
                            Font = new Font(this.Font.FontFamily, this.Font.Size, FontStyle.Bold),
                            ForeColor = Color.FromArgb(24, 62, 110),
                            Margin = new Padding(0, 2, 2, 0),
                        };
                        session.BreadcrumbPanel.Controls.Add(curLbl);
                    }
                    else
                    {
                        var targetNode = node;
                        var link = new LinkLabel
                        {
                            AutoSize = true,
                            Text = label,
                            LinkColor = Color.FromArgb(25, 92, 175),
                            Margin = new Padding(0, 2, 2, 0),
                        };
                        link.LinkClicked += (_, __) => SwitchToTab(targetNode);
                        session.BreadcrumbPanel.Controls.Add(link);
                    }

                    var sep = new Label
                    {
                        AutoSize = true,
                        Text = isCurrent ? " |" : " > ",
                        ForeColor = Color.DimGray,
                        Margin = new Padding(1, 2, 1, 0),
                    };
                    session.BreadcrumbPanel.Controls.Add(sep);
                }
            }
            finally
            {
                session.BreadcrumbPanel.ResumeLayout(true);
            }
        }

        private void RefreshSubsystemBoundaryBadges(CanvasTabSession session)
        {
            if (session == null || session.IsRoot || session.Canvas == null || session.Manager == null)
                return;

            var ports = CollectBoundaryPorts(session.Manager);
            var activeTests = new Dictionary<string, BoundaryTestInputConfig>(StringComparer.OrdinalIgnoreCase);
            if (session.BoundaryTestInputs != null)
            {
                foreach (var b in session.BoundaryTestInputs)
                {
                    if (b == null || !b.Enabled || string.IsNullOrEmpty(b.InternalComponent) || string.IsNullOrEmpty(b.Port))
                        continue;
                    activeTests[$"{b.InternalComponent}.{b.Port}"] = b;
                }
            }

            var badges = new List<BoundaryPortBadgeInfo>();
            foreach (var p in ports)
            {
                if (string.IsNullOrEmpty(p.InternalPort)) continue;
                int dot = p.InternalPort.IndexOf('.');
                if (dot <= 0 || dot >= p.InternalPort.Length - 1) continue;
                var compName = p.InternalPort.Substring(0, dot);
                var portName = p.InternalPort.Substring(dot + 1);
                bool isInput = string.Equals(p.Direction, "input", StringComparison.OrdinalIgnoreCase);
                string testSummary = "";
                if (isInput && activeTests.TryGetValue(p.InternalPort, out var cfg))
                    testSummary = cfg.FormatShortSummary();

                badges.Add(new BoundaryPortBadgeInfo
                {
                    Component = compName,
                    Port = portName,
                    IsInput = isInput,
                    ExternalPort = p.ExternalPort ?? p.InternalPort,
                    TestSummary = testSummary,
                });
            }
            session.Canvas.SetBoundaryPortBadges(badges);
        }

        private ComponentControl ResolveParentSourceComponent(CanvasTabSession session)
        {
            if (session == null || session.IsRoot) return null;
            var parent = session.ParentSession != null && _tabs.Contains(session.ParentSession)
                ? session.ParentSession
                : _rootTab;
            if (parent?.Manager == null) return null;
            var comps = parent.Manager.GetAllComponents();
            if (session.SourceComponent != null && comps.Contains(session.SourceComponent))
                return session.SourceComponent;
            return comps.FirstOrDefault(c =>
                c?.Descriptor != null &&
                string.Equals(c.Descriptor.Type, "Subsystem", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(c.Descriptor.Name, session.SubsystemName, StringComparison.OrdinalIgnoreCase));
        }

        private bool SyncParamsFromParentInstance(CanvasTabSession session, bool showToast)
        {
            if (session == null || session.IsRoot || session.Manager == null) return false;
            var srcComp = ResolveParentSourceComponent(session);
            if (srcComp?.Parameters == null || srcComp.Parameters.Count == 0)
            {
                if (showToast && !Test_IsTestMode())
                {
                    MessageBox.Show(this,
                        T("SubsystemTab.MsgNoParentParams", "No parent instance parameters were found to synchronize."),
                        I18n.T("Common.MsgTitleInfo"),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return false;
            }

            int updated = 0;
            var children = session.Manager.GetAllComponents();
            foreach (var kv in srcComp.Parameters)
            {
                var pKey = kv.Key ?? "";
                foreach (var child in children)
                {
                    if (child?.Parameters == null) continue;
                    string targetKey = null;
                    if (child.Parameters.ContainsKey(pKey))
                    {
                        targetKey = pKey;
                    }
                    else
                    {
                        var normPrefix = NormalizeParamPrefix(child.InstanceName) + "_";
                        if (pKey.StartsWith(normPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            var stripped = pKey.Substring(normPrefix.Length);
                            if (child.Parameters.ContainsKey(stripped))
                                targetKey = stripped;
                        }
                    }

                    if (targetKey != null)
                    {
                        child.Parameters[targetKey] = kv.Value;
                        updated++;
                    }
                }
            }

            if (updated > 0)
            {
                session.Manager.IsModified = true;
                RefreshTabTitle(session);
                if (ReferenceEquals(_activeTab, session))
                {
                    UpdateSaveStatus();
                    propertyGrid1?.Refresh();
                }
            }

            if (showToast && !Test_IsTestMode())
            {
                MessageBox.Show(this,
                    string.Format(T("SubsystemTab.MsgSyncedParams", "Applied {0} parameter value(s) from parent instance '{1}'."),
                        updated, srcComp.InstanceName),
                    T("Common.MsgTitleSuccess", "Success"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return updated > 0;
        }

        private static string NormalizeParamPrefix(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            var chars = name.ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray();
            return new string(chars).Trim('_');
        }

        private void ShowBoundaryTestInputsDialog(CanvasTabSession session)
        {
            if (session == null || session.IsRoot || session.Manager == null) return;
            var ports = CollectBoundaryPorts(session.Manager);
            using var dlg = new BoundaryTestInputsForm(session.SubsystemName, ports, session.BoundaryTestInputs);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            session.BoundaryTestInputs = dlg.ResultInputs ?? new List<BoundaryTestInputConfig>();
            RefreshSubsystemBoundaryBadges(session);
            UpdateSubsystemBannerText(session);
        }

        private void UpdateSubsystemBannerText(CanvasTabSession session)
        {
            if (session == null || session.IsRoot || session.HeaderInfoLabel == null) return;
            var meta = Directory.Exists(session.SubsystemDir)
                ? SubsystemExporter.LoadSavedMetadata(session.SubsystemDir)
                : new SubsystemExporter.SavedSubsystemMetadata();
            var ver = string.IsNullOrWhiteSpace(meta.Version) ? "1.0.0" : meta.Version;
            var instNote = string.IsNullOrWhiteSpace(session.InstanceLabel)
                ? ""
                : $" [{session.InstanceLabel}]";
            int activeTestCount = session.BoundaryTestInputs?.Count(b => b != null && b.Enabled) ?? 0;
            var testNote = activeTestCount > 0 ? $"  [TestIn:{activeTestCount}]" : "";

            if (session.OpenedFromReconstruction)
            {
                session.HeaderInfoLabel.Text = string.Format(
                    T("SubsystemTab.BannerReconstructed", "v{1}{0}{2} (reconstructed from demo_main.py)"),
                    instNote, ver, testNote);
            }
            else
            {
                session.HeaderInfoLabel.Text = string.Format(
                    T("SubsystemTab.BannerTitle", "v{1}{0}{2}"),
                    instNote, ver, testNote);
            }
        }

        private bool LoadReconstructedDemoIntoSession(CanvasTabSession session, string demoMainPath)
        {
            if (!SubsystemSourceResolver.TryReconstructCanvasModelFromDemoMain(
                demoMainPath,
                componentPalette1?.AvailableComponents,
                out var model,
                out var tEnd,
                out var err))
            {
                MessageBox.Show(this,
                    $"Could not reconstruct '{session.SubsystemName}' from demo_main.py:\n{err}",
                    I18n.T("Common.MsgTitleError"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            session.CurrentTEnd = tEnd;
            session.Workspace.EnsureDirectories();
            session.Manager.LoadModel(model);
            RepairGeneratedPaths(session.Manager, session.Workspace);
            session.Workspace.LocalizeProjectDependencies(session.Manager);
            session.Canvas.ArrangeComponents();
            CenterControllerBoxIfPresent(session);
            session.Manager.IsModified = false;

            if (ReferenceEquals(_activeTab, session))
            {
                _currentTEnd = session.CurrentTEnd;
                RefreshCanvasPlotBadges();
            }
            return true;
        }

        private bool ApplySubsystemTab(CanvasTabSession session, bool showSuccessToast)
        {
            if (session == null || session.IsRoot) return false;
            if (ReferenceEquals(_activeTab, session))
                SaveCurrentActiveTabState();

            var cwd = Directory.GetCurrentDirectory();
            var targetDir = SubsystemSourceResolver.ResolvePrimaryUserSubsystemDir(session.SubsystemName, session.SubsystemDir, cwd);
            Directory.CreateDirectory(targetDir);

            var tmpProj = Path.Combine(Path.GetTempPath(), $"psb_subtab_{Guid.NewGuid():N}.psbproj");
            try
            {
                WriteSessionProjectToPath(session, tmpProj);

                var savedMeta = SubsystemExporter.LoadSavedMetadata(targetDir);
                var boundaryPorts = MergeSavedPortMappings(
                    CollectBoundaryPorts(session.Manager),
                    savedMeta.SavedPortMappings);
                var nextVer = Directory.Exists(targetDir) && File.Exists(Path.Combine(targetDir, "subsystem.yaml"))
                    ? SubsystemExporter.SuggestNextPatchVersion(savedMeta.Version)
                    : "1.0.0";
                var descText = string.IsNullOrWhiteSpace(savedMeta.Description)
                    ? "Exported subsystem"
                    : savedMeta.Description;

                SubsystemExporter.Export(
                    tmpProj,
                    session.SubsystemName,
                    targetDir,
                    description: descText,
                    portMappings: boundaryPorts,
                    version: nextVer,
                    changelog: "Updated from subsystem editor tab");

                session.SubsystemDir = targetDir;
                session.ProjectPath = Path.Combine(targetDir, "source_project.psbproj");
                session.OpenedFromReconstruction = false;
                session.Manager.IsModified = false;

                RefreshSubsystemInPalette(cwd, session.SubsystemName);
                var refreshedDesc = componentPalette1?.AvailableComponents
                    .FirstOrDefault(d => string.Equals(d.Name, session.SubsystemName, StringComparison.Ordinal));
                int syncedInstances = refreshedDesc != null
                    ? SyncSubsystemDescriptorAcrossTabs(refreshedDesc, targetDir)
                    : 0;

                if (ReferenceEquals(_activeTab, session))
                {
                    _currentProjectPath = session.ProjectPath;
                    UpdateSaveStatus();
                }
                UpdateSubsystemBannerText(session);
                RefreshTabTitle(session);

                if (showSuccessToast && !Test_IsTestMode())
                {
                    MessageBox.Show(this,
                        string.Format(
                            T("SubsystemTab.MsgUpdatedSuccess", "Updated subsystem '{0}' (v{1}), refreshed palette, and synced {2} instance(s) across open tabs."),
                            session.SubsystemName, nextVer, syncedInstances),
                        T("Common.MsgTitleSuccess", "Success"),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return true;
            }
            catch (Exception ex)
            {
                if (!Test_IsTestMode())
                {
                    MessageBox.Show(this,
                        string.Format(T("Dialog.RegisterSubsystem.Error", "Registration failed:\n{0}"), ex.Message),
                        I18n.T("Common.MsgTitleError"),
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return false;
            }
            finally
            {
                try { if (File.Exists(tmpProj)) File.Delete(tmpProj); } catch { }
            }
        }

        private int SyncSubsystemDescriptorAcrossTabs(ComponentDescriptor updatedDescriptor, string updatedSourceDir = null)
        {
            if (updatedDescriptor == null) return 0;
            int updatedCount = 0;
            foreach (var tab in _tabs)
            {
                if (tab?.Manager == null || tab.Canvas == null) continue;
                bool touched = false;
                foreach (var comp in tab.Manager.GetAllComponents())
                {
                    if (comp?.Descriptor == null) continue;
                    if (string.Equals(comp.Descriptor.Type, "Subsystem", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(comp.Descriptor.Name, updatedDescriptor.Name, StringComparison.Ordinal))
                    {
                        comp.ApplyUpdatedDescriptor(updatedDescriptor);
                        tab.Canvas.RemoveInvalidConnectionsForComponent(comp);
                        updatedCount++;
                        touched = true;
                    }
                }
                if (touched)
                {
                    if (!string.IsNullOrWhiteSpace(updatedSourceDir))
                        tab.Workspace?.RefreshLocalizedSubsystem(updatedDescriptor.Name, updatedSourceDir);
                    else
                        tab.Workspace?.LocalizeProjectDependencies(tab.Manager);
                    tab.Canvas.UpdateAllConnectionVisuals();
                    tab.Canvas.Invalidate();
                    if (ReferenceEquals(tab, _activeTab) && propertyGrid1 != null)
                        propertyGrid1.Refresh();
                }
            }
            return updatedCount;
        }

        private bool CloseSubsystemTab(CanvasTabSession session, bool forceDiscard = false)
        {
            if (session == null || session.IsRoot) return true;

            if (!forceDiscard && session.Manager != null && session.Manager.IsModified && !Test_IsTestMode())
            {
                SwitchToTab(session);
                var ans = MessageBox.Show(
                    this,
                    string.Format(
                        T("SubsystemTab.MsgUnsavedClose",
                            "Subsystem '{0}' has unsaved changes.\n\nYes: Save & Update Subsystem before closing\nNo: Discard changes\nCancel: Stay on tab"),
                        session.SubsystemName),
                    I18n.T("Common.MsgTitleConfirm"),
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question);
                if (ans == DialogResult.Cancel) return false;
                if (ans == DialogResult.Yes && !ApplySubsystemTab(session, showSuccessToast: false))
                    return false;
            }

            var fallbackTarget = session.ParentSession != null && _tabs.Contains(session.ParentSession)
                ? session.ParentSession
                : _rootTab;

            _tabs.Remove(session);
            if (ReferenceEquals(_activeTab, session))
            {
                SwitchToTab(fallbackTarget);
            }
            if (_canvasTabControl != null && _canvasTabControl.TabPages.Contains(session.TabPage))
            {
                _canvasTabControl.TabPages.Remove(session.TabPage);
            }
            try { session.Canvas?.Dispose(); } catch { }
            try { session.TabPage?.Dispose(); } catch { }
            return true;
        }

        private bool CloseAllSubsystemTabs(bool forceDiscard)
        {
            var subTabs = _tabs.Where(t => !t.IsRoot).ToList();
            for (int i = subTabs.Count - 1; i >= 0; i--)
            {
                if (!CloseSubsystemTab(subTabs[i], forceDiscard))
                    return false;
            }
            if (_rootTab != null)
                SwitchToTab(_rootTab);
            return true;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!e.Cancel && Visible && !Test_IsTestMode() && !CloseAllSubsystemTabs(forceDiscard: false))
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        // ---- Test hooks for subsystem tabs ----
        internal int Test_GetOpenTabCount() => _tabs.Count;
        internal string Test_GetActiveTabTitle() => _activeTab?.TabPage?.Text ?? "";
        internal bool Test_IsActiveTabRoot() => _activeTab?.IsRoot ?? true;
        internal void Test_OpenSubsystemTab(string subsystemName, ComponentControl sourceComponent = null)
            => OpenSubsystemTab(subsystemName, sourceComponent, _activeTab);
        internal bool Test_ApplyActiveSubsystemTab()
            => _activeTab != null && !_activeTab.IsRoot && ApplySubsystemTab(_activeTab, showSuccessToast: false);
        internal bool Test_CloseActiveSubsystemTab(bool forceDiscard = false)
            => _activeTab != null && !_activeTab.IsRoot && CloseSubsystemTab(_activeTab, forceDiscard);
        internal void Test_SwitchToRootTab() => SwitchToTab(_rootTab);
        internal void Test_SetBoundaryTestInputs(List<BoundaryTestInputConfig> inputs)
        {
            if (_activeTab == null || _activeTab.IsRoot) return;
            _activeTab.BoundaryTestInputs = inputs ?? new List<BoundaryTestInputConfig>();
            RefreshSubsystemBoundaryBadges(_activeTab);
            UpdateSubsystemBannerText(_activeTab);
        }
        internal bool Test_SyncParamsFromParent()
            => _activeTab != null && !_activeTab.IsRoot && SyncParamsFromParentInstance(_activeTab, showToast: false);
        internal IReadOnlyList<string> Test_GetActiveBreadcrumbLabels()
        {
            if (_activeTab?.BreadcrumbPanel == null) return Array.Empty<string>();
            var list = new List<string>();
            foreach (Control c in _activeTab.BreadcrumbPanel.Controls)
            {
                if ((c is LinkLabel || c is Label) && !string.IsNullOrWhiteSpace(c.Text) && c.Text.Trim() != ">" && c.Text.Trim() != "|")
                    list.Add(c.Text.Trim());
            }
            return list;
        }
        internal void Test_DoubleClickComponent(ComponentControl comp)
        {
            if (comp == null) return;
            var m = typeof(DesignCanvas).GetMethod(
                "ComponentControl_DoubleClicked",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            m?.Invoke(designCanvas1, new object[] { comp, EventArgs.Empty });
        }
    }
}
