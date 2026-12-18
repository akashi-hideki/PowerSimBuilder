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
        }

        private void OnTabCanvasModified(CanvasTabSession session)
        {
            if (session == null) return;
            RefreshTabTitle(session);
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
            }
            finally
            {
                _switchingTabs = false;
            }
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
                    // Trailing close glyph ('×') hit area in tab header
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
                if (sourceComponent != null && !string.IsNullOrWhiteSpace(sourceComponent.InstanceName))
                {
                    existing.InstanceLabel = sourceComponent.InstanceName;
                    UpdateSubsystemBannerText(existing);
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
                Height = 36,
                BackColor = Color.FromArgb(236, 243, 252),
                Padding = new Padding(8, 5, 8, 5),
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
                Width = 96,
                UseVisualStyleBackColor = true,
                Margin = new Padding(6, 0, 0, 0),
            };
            var btnApply = new Button
            {
                Name = "btnApplySubsystemTab",
                AccessibleName = "btnApplySubsystemTab",
                Text = T("SubsystemTab.BtnApply", "Save & Update Subsystem"),
                Dock = DockStyle.Right,
                Width = 178,
                BackColor = Color.FromArgb(30, 102, 185),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font(this.Font.FontFamily, this.Font.Size, FontStyle.Bold),
            };

            banner.Controls.Add(lblInfo);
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
                HeaderBanner = banner,
                HeaderInfoLabel = lblInfo,
                BtnApplySubsystem = btnApply,
                BtnCloseTab = btnClose,
            };
            subPage.Tag = session;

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
            UpdateSubsystemBannerText(session);
            RefreshTabTitle(session);
            UpdateSaveStatus();
            UpdateEditingTitle(session.SubsystemName);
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
            if (session.OpenedFromReconstruction)
            {
                session.HeaderInfoLabel.Text = string.Format(
                    T("SubsystemTab.BannerReconstructed", "Subsystem: {0}{1} (reconstructed from demo_main.py — Save & Update to enable full source_project)"),
                    session.SubsystemName, instNote);
            }
            else
            {
                session.HeaderInfoLabel.Text = string.Format(
                    T("SubsystemTab.BannerTitle", "Subsystem: {0}{1}  (v{2}) — Edit blocks/wires or Create Simulation directly"),
                    session.SubsystemName, instNote, ver);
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
                    ? SyncSubsystemDescriptorAcrossTabs(refreshedDesc)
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

        private int SyncSubsystemDescriptorAcrossTabs(ComponentDescriptor updatedDescriptor)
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
