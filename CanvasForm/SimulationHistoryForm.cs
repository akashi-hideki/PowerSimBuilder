using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    /// <summary>
    /// Dialog for viewing a project's saved simulation script status,
    /// browsing immutable run snapshots under runs/, previewing waveforms,
    /// restoring/reproducing past runs, or exporting a portable simulation ZIP.
    /// </summary>
    public sealed class SimulationHistoryForm : Form
    {
        private readonly ProjectSimulationWorkspace _workspace;
        private readonly CanvasManager _canvasManager;
        private readonly double _currentTEnd;

        private readonly Label _lblWorkspacePath;
        private readonly Label _lblStatusSummary;
        private readonly DataGridView _grid;
        private readonly PictureBox _previewBox;
        private readonly Label _lblNoPreview;
        private readonly TextBox _txtDetails;
        private readonly Button _btnReproduce;
        private readonly Button _btnExportZip;
        private readonly Button _btnRebuild;
        private readonly Button _btnOpenFolder;
        private readonly Button _btnClose;

        private List<RunSnapshotInfo> _snapshots = new List<RunSnapshotInfo>();

        public event Action<string, double> OpenScriptRequested;
        public event Action RebuildRequested;

        public SimulationHistoryForm(
            ProjectSimulationWorkspace workspace,
            CanvasManager canvasManager,
            double currentTEnd)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _canvasManager = canvasManager;
            _currentTEnd = currentTEnd;

            Text = T("SimHistory.Title", "Project Simulation History & Reproduce");
            Size = new Size(920, 620);
            MinimumSize = new Size(760, 480);
            StartPosition = FormStartPosition.CenterParent;

            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 62,
                Padding = new Padding(10, 8, 10, 4),
            };
            _lblWorkspacePath = new Label
            {
                Dock = DockStyle.Top,
                Height = 22,
                AutoEllipsis = true,
                Font = new Font(Font, FontStyle.Bold),
            };
            _lblStatusSummary = new Label
            {
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
            };
            topPanel.Controls.Add(_lblStatusSummary);
            topPanel.Controls.Add(_lblWorkspacePath);

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                SplitterDistance = 500,
            };

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                RowHeadersVisible = false,
                BackgroundColor = SystemColors.Window,
            };
            _grid.Columns.Add("colTime", T("SimHistory.ColTimestamp", "Snapshot ID"));
            _grid.Columns.Add("colTEnd", T("SimHistory.ColTEnd", "t_end (s)"));
            _grid.Columns.Add("colStatus", T("SimHistory.ColStatus", "Status"));
            _grid.Columns.Add("colPlot", T("SimHistory.ColPlot", "Plot"));
            _grid.Columns["colTime"].FillWeight = 42;
            _grid.Columns["colTEnd"].FillWeight = 16;
            _grid.Columns["colStatus"].FillWeight = 26;
            _grid.Columns["colPlot"].FillWeight = 16;
            _grid.SelectionChanged += (_, __) => UpdatePreviewForSelection();
            _grid.CellDoubleClick += (_, __) => ReproduceSelected();
            split.Panel1.Controls.Add(_grid);

            var rightSplit = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterDistance = 260,
            };
            _previewBox = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
            };
            _lblNoPreview = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = SystemColors.GrayText,
                Text = T("SimHistory.NoPreview", "No waveform PNG recorded for this item."),
                Visible = false,
            };
            rightSplit.Panel1.Controls.Add(_lblNoPreview);
            rightSplit.Panel1.Controls.Add(_previewBox);

            _txtDetails = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 9f),
            };
            rightSplit.Panel2.Controls.Add(_txtDetails);
            split.Panel2.Controls.Add(rightSplit);

            var bottomPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 46,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(8, 8, 8, 6),
            };

            _btnReproduce = new Button
            {
                Text = T("SimHistory.BtnReproduce", "Reproduce / Open Selected"),
                Width = 175,
                Height = 28,
            };
            _btnReproduce.Click += (_, __) => ReproduceSelected();

            _btnExportZip = new Button
            {
                Text = T("SimHistory.BtnExportZip", "Export ZIP..."),
                Width = 125,
                Height = 28,
            };
            _btnExportZip.Click += (_, __) => ExportSelectedAsZip();

            _btnRebuild = new Button
            {
                Text = T("SimHistory.BtnRebuild", "Rebuild from Canvas"),
                Width = 155,
                Height = 28,
            };
            _btnRebuild.Click += (_, __) =>
            {
                RebuildRequested?.Invoke();
                Close();
            };

            _btnOpenFolder = new Button
            {
                Text = T("Common.BtnOpenFolder", "Open Folder"),
                Width = 110,
                Height = 28,
            };
            _btnOpenFolder.Click += (_, __) => OpenFolder();

            _btnClose = new Button
            {
                Text = T("Common.BtnClose", "Close"),
                Width = 90,
                Height = 28,
            };
            _btnClose.Click += (_, __) => Close();

            bottomPanel.Controls.AddRange(new Control[]
            {
                _btnReproduce,
                _btnExportZip,
                _btnRebuild,
                _btnOpenFolder,
                _btnClose,
            });

            Controls.Add(split);
            Controls.Add(topPanel);
            Controls.Add(bottomPanel);

            RefreshData();
        }

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            return string.IsNullOrEmpty(s) || s == key || (s.StartsWith("[") && s.EndsWith("]")) ? fallback : s;
        }

        private void RefreshData()
        {
            _lblWorkspacePath.Text = string.Format(
                CultureInfo.InvariantCulture,
                T("SimHistory.FolderLabel", "Project Folder: {0}"),
                _workspace.RootDir);

            var manifest = _workspace.LoadManifest();
            bool hasMain = File.Exists(_workspace.MainScriptPath);
            if (!hasMain)
            {
                _lblStatusSummary.Text = T("SimHistory.StatusNotGenerated",
                    "Status: No simulation script generated yet for this project.");
            }
            else
            {
                bool canvasChanged = _canvasManager != null && _workspace.HasCanvasChanged(_canvasManager, _currentTEnd);
                bool localEdits = _workspace.HasScriptLocalEdits(_workspace.MainScriptPath);
                string editTag = localEdits
                    ? T("SimHistory.TagEdited", "Modified locally")
                    : T("SimHistory.TagClean", "Matches generator");
                string canvasTag = canvasChanged
                    ? T("SimHistory.TagCanvasChanged", "Canvas updated since generation")
                    : T("SimHistory.TagCanvasSynced", "Synced with canvas");
                _lblStatusSummary.Text = $"demo_main.py: {editTag} | {canvasTag}";
            }

            _grid.Rows.Clear();
            _snapshots = _workspace.ListRunSnapshots();

            // Row 0: Current Active script (if exists)
            if (hasMain)
            {
                var st = manifest?.LastRunSuccess == true ? "OK" :
                         manifest?.LastRunSuccess == false ? $"ERR({manifest?.LastRunExitCode})" : "Ready";
                _grid.Rows.Add(
                    T("SimHistory.CurrentActive", "(Active) generated/demo_main.py"),
                    (manifest?.TEnd ?? _currentTEnd).ToString("0.###", CultureInfo.InvariantCulture),
                    st,
                    File.Exists(_workspace.LatestPlotPath) ? "PNG" : "-");
            }

            foreach (var snap in _snapshots)
            {
                var st = snap.Manifest?.LastRunSuccess == true ? "OK" :
                         snap.Manifest?.LastRunSuccess == false ? $"ERR({snap.Manifest?.LastRunExitCode})" : "Saved";
                var te = (snap.Manifest?.TEnd ?? _currentTEnd).ToString("0.###", CultureInfo.InvariantCulture);
                _grid.Rows.Add(snap.SnapshotId, te, st, snap.HasPlot ? "PNG" : "-");
            }

            if (_grid.Rows.Count > 0)
                _grid.Rows[0].Selected = true;

            UpdatePreviewForSelection();
        }

        private RunSnapshotInfo GetSelectedSnapshot(out bool isActiveRow)
        {
            isActiveRow = false;
            if (_grid.SelectedRows.Count == 0) return null;
            int idx = _grid.SelectedRows[0].Index;
            bool hasMain = File.Exists(_workspace.MainScriptPath);
            if (hasMain)
            {
                if (idx == 0)
                {
                    isActiveRow = true;
                    return null;
                }
                idx -= 1;
            }
            if (idx >= 0 && idx < _snapshots.Count)
                return _snapshots[idx];
            return null;
        }

        private void UpdatePreviewForSelection()
        {
            var snap = GetSelectedSnapshot(out bool isActiveRow);
            string plotPath = "";
            RunManifest manifest = null;
            string scriptPath = "";

            if (isActiveRow)
            {
                plotPath = _workspace.LatestPlotPath;
                manifest = _workspace.LoadManifest();
                scriptPath = _workspace.MainScriptPath;
            }
            else if (snap != null)
            {
                plotPath = snap.HasPlot ? snap.PlotPath : "";
                manifest = snap.Manifest;
                scriptPath = snap.ScriptPath;
            }

            _btnReproduce.Enabled = isActiveRow || (snap != null && snap.HasScript);
            _btnExportZip.Enabled = isActiveRow || (snap != null && snap.HasScript);

            if (!string.IsNullOrEmpty(plotPath) && File.Exists(plotPath))
            {
                try
                {
                    using var fs = new FileStream(plotPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    var img = Image.FromStream(fs);
                    var old = _previewBox.Image;
                    _previewBox.Image = new Bitmap(img);
                    old?.Dispose();
                    img.Dispose();
                    _previewBox.Visible = true;
                    _lblNoPreview.Visible = false;
                }
                catch
                {
                    _previewBox.Visible = false;
                    _lblNoPreview.Visible = true;
                }
            }
            else
            {
                var old = _previewBox.Image;
                _previewBox.Image = null;
                old?.Dispose();
                _previewBox.Visible = false;
                _lblNoPreview.Visible = true;
            }

            if (manifest != null)
            {
                _txtDetails.Text =
                    $"Script      : {scriptPath}\r\n" +
                    $"t_end (s)   : {manifest.TEnd.ToString(CultureInfo.InvariantCulture)}\r\n" +
                    $"Generated   : {manifest.GeneratedAtUtc}\r\n" +
                    $"Last Run    : {manifest.LastRunAtUtc}\r\n" +
                    $"Exit Code   : {manifest.LastRunExitCode}\r\n" +
                    $"Canvas Hash : {manifest.CanvasHash}\r\n" +
                    $"Script SHA  : {manifest.CurrentScriptSha256}\r\n" +
                    $"Controllers : {string.Join(", ", manifest.ControllerFiles ?? new List<string>())}\r\n" +
                    $"Notes       : {manifest.Notes}";
            }
            else
            {
                _txtDetails.Text = "";
            }
        }

        private void ReproduceSelected()
        {
            var snap = GetSelectedSnapshot(out bool isActiveRow);
            if (isActiveRow)
            {
                if (File.Exists(_workspace.MainScriptPath))
                {
                    var tEnd = _workspace.LoadManifest()?.TEnd ?? _currentTEnd;
                    OpenScriptRequested?.Invoke(_workspace.MainScriptPath, tEnd);
                    Close();
                }
                return;
            }
            if (snap == null || !snap.HasScript) return;

            if (_workspace.RestoreRunSnapshot(snap.SnapshotDir))
            {
                var tEnd = snap.Manifest?.TEnd ?? _currentTEnd;
                OpenScriptRequested?.Invoke(_workspace.MainScriptPath, tEnd);
                Close();
            }
        }

        private void ExportSelectedAsZip()
        {
            var snap = GetSelectedSnapshot(out bool isActiveRow);
            string customScript = "";
            string suffix = "";
            if (!isActiveRow && snap != null && snap.HasScript)
            {
                customScript = snap.ScriptPath;
                suffix = "_" + snap.SnapshotId;
            }
            else if (!File.Exists(_workspace.MainScriptPath))
            {
                return;
            }

            using var dlg = new SaveFileDialog
            {
                Title = T("SimArchive.ExportZipTitle", "Export Portable Simulation ZIP"),
                Filter = "ZIP Archive (*.zip)|*.zip",
                DefaultExt = ".zip",
                AddExtension = true,
                FileName = $"{_workspace.ProjectName}_simulation{suffix}.zip",
                InitialDirectory = _workspace.RootDir,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                var res = SimulationZipExporter.Export(dlg.FileName, _workspace, _canvasManager, new SimulationZipOptions
                {
                    IncludePythonRuntime = true,
                    IncludeRunHistory = isActiveRow,
                    IncludePlots = true,
                    IncludeProjectArchive = true,
                    CustomMainScriptPath = customScript,
                });
                MessageBox.Show(
                    this,
                    string.Format(
                        CultureInfo.InvariantCulture,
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

        private void OpenFolder()
        {
            _workspace.EnsureDirectories();
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = _workspace.RootDir,
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, T("Common.MsgTitleError", "Error"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
