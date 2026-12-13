// ComponentEdit/RegisterSubsystemDialog.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    public sealed class RegisterSubsystemOptions
    {
        public string InitialName { get; set; } = "";
        public string InitialDescription { get; set; } = "";
        public string InitialVersion { get; set; } = "";
        public string InitialChangelog { get; set; } = "";
        public bool IsReregister { get; set; }
    }

    public sealed class RegisterSubsystemDialog : Form
    {
        private readonly TextBox _nameBox;
        private readonly TextBox _descBox;
        private readonly TextBox _versionBox;
        private readonly TextBox _changelogBox;
        private readonly Label   _warnLabel;
        private readonly DataGridView _portsGrid;
        private readonly string  _userComponentsRoot;
        private readonly List<SubsystemExporter.SubsystemPortSpec> _initialPorts;

        private static readonly HashSet<string> PythonKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "False", "None", "True", "and", "as", "assert", "async", "await",
            "break", "class", "continue", "def", "del", "elif", "else", "except",
            "finally", "for", "from", "global", "if", "import", "in", "is",
            "lambda", "nonlocal", "not", "or", "pass", "raise", "return", "try",
            "while", "with", "yield",
        };

        public string SubsystemName { get; private set; } = "";
        public string Description   { get; private set; } = "";
        public string Version       { get; private set; } = "";
        public string Changelog     { get; private set; } = "";
        public IReadOnlyList<SubsystemExporter.SubsystemPortSpec> PortMappings { get; private set; }
            = Array.Empty<SubsystemExporter.SubsystemPortSpec>();

        public RegisterSubsystemDialog(string userComponentsRoot)
            : this(userComponentsRoot, null, null)
        {
        }

        public RegisterSubsystemDialog(
            string userComponentsRoot,
            IReadOnlyList<SubsystemExporter.SubsystemPortSpec> boundaryPorts)
            : this(userComponentsRoot, boundaryPorts, null)
        {
        }

        public RegisterSubsystemDialog(
            string userComponentsRoot,
            IReadOnlyList<SubsystemExporter.SubsystemPortSpec> boundaryPorts,
            RegisterSubsystemOptions options)
        {
            _userComponentsRoot = userComponentsRoot;
            _initialPorts = boundaryPorts != null
                ? new List<SubsystemExporter.SubsystemPortSpec>(boundaryPorts)
                : new List<SubsystemExporter.SubsystemPortSpec>();

            bool hasPorts = _initialPorts.Count > 0;
            bool expanded = hasPorts || options != null;

            Text = I18n.T("Dialog.RegisterSubsystem.Title");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = expanded ? FormBorderStyle.Sizable : FormBorderStyle.FixedDialog;
            MinimizeBox = false; MaximizeBox = false;
            ClientSize = expanded ? new Size(700, 480) : new Size(420, 170);
            if (expanded) MinimumSize = new Size(580, 380);
            Font = new Font("Yu Gothic UI", 9F);

            var lblName = new Label { Text = I18n.T("Dialog.RegisterSubsystem.NameLabel"), Location = new Point(15, 20), AutoSize = true };
            _nameBox = new TextBox
            {
                Location = new Point(100, 18),
                Width = expanded ? 570 : 290,
                MaxLength = 64,
                Text = options?.InitialName ?? "",
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };

            var lblDesc = new Label { Text = I18n.T("Dialog.RegisterSubsystem.DescLabel"), Location = new Point(15, 55), AutoSize = true };
            _descBox = new TextBox
            {
                Location = new Point(100, 53),
                Width = expanded ? 570 : 290,
                Text = options?.InitialDescription ?? "",
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };

            if (expanded)
            {
                var lblVer = new Label
                {
                    Text = TFallback("Dialog.RegisterSubsystem.VersionLabel", "Version:"),
                    Location = new Point(15, 88),
                    AutoSize = true,
                };
                _versionBox = new TextBox
                {
                    Location = new Point(100, 85),
                    Width = 120,
                    Text = !string.IsNullOrWhiteSpace(options?.InitialVersion) ? options.InitialVersion : "1.0.0",
                };

                var lblNote = new Label
                {
                    Text = TFallback("Dialog.RegisterSubsystem.ChangelogLabel", "Note:"),
                    Location = new Point(235, 88),
                    AutoSize = true,
                };
                _changelogBox = new TextBox
                {
                    Location = new Point(285, 85),
                    Width = 385,
                    Text = options?.InitialChangelog ?? "",
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                };

                _warnLabel = new Label
                {
                    Location = new Point(100, 113),
                    Width = 570,
                    Height = 20,
                    ForeColor = Color.Firebrick,
                    AutoSize = false,
                    Text = "",
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                };

                var lblPorts = new Label
                {
                    Text = TFallback("Dialog.RegisterSubsystem.PortsLabel", "Boundary Ports (External Interface):"),
                    Location = new Point(15, 140),
                    AutoSize = true,
                };

                var btnShorten = new Button
                {
                    Text = TFallback("Dialog.RegisterSubsystem.BtnShortPortNames", "Shorten Names"),
                    Location = new Point(550, 136),
                    Width = 120,
                    Height = 24,
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                };

                _portsGrid = new DataGridView
                {
                    Location = new Point(15, 166),
                    Size = new Size(655, 250),
                    Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                    AllowUserToAddRows = false,
                    AllowUserToDeleteRows = false,
                    RowHeadersVisible = false,
                    AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                    SelectionMode = DataGridViewSelectionMode.CellSelect,
                };

                _portsGrid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    Name = "Direction",
                    HeaderText = TFallback("Dialog.RegisterSubsystem.ColDirection", "Dir"),
                    ReadOnly = true,
                    FillWeight = 12,
                });
                _portsGrid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    Name = "InternalPort",
                    HeaderText = TFallback("Dialog.RegisterSubsystem.ColInternalPort", "Internal Port"),
                    ReadOnly = true,
                    FillWeight = 28,
                });
                _portsGrid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    Name = "ExternalPort",
                    HeaderText = TFallback("Dialog.RegisterSubsystem.ColExternalPort", "External Port"),
                    ReadOnly = false,
                    FillWeight = 24,
                });
                _portsGrid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    Name = "Unit",
                    HeaderText = TFallback("Dialog.RegisterSubsystem.ColUnit", "Unit"),
                    ReadOnly = false,
                    FillWeight = 12,
                });
                _portsGrid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    Name = "Description",
                    HeaderText = TFallback("Dialog.RegisterSubsystem.ColDescription", "Description"),
                    ReadOnly = false,
                    FillWeight = 24,
                });

                foreach (var p in _initialPorts)
                {
                    var ext = string.IsNullOrWhiteSpace(p.ExternalPort) ? p.InternalPort : p.ExternalPort;
                    _portsGrid.Rows.Add(p.Direction, p.InternalPort, ext, p.Unit ?? "", p.Description ?? "");
                }

                btnShorten.Click += (_, __) => AutoShortenPortNames();

                var okP = new Button
                {
                    Text = I18n.T("Dialog.RegisterSubsystem.OkButton"),
                    DialogResult = DialogResult.None,
                    Location = new Point(500, 430),
                    Width = 80,
                    Height = 30,
                    Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                };
                var cancelP = new Button
                {
                    Text = I18n.T("Dialog.RegisterSubsystem.CancelButton"),
                    DialogResult = DialogResult.Cancel,
                    Location = new Point(590, 430),
                    Width = 80,
                    Height = 30,
                    Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                };

                okP.Click += (_, __) => OnOkClick();
                Controls.AddRange(new Control[] {
                    lblName, _nameBox, lblDesc, _descBox,
                    lblVer, _versionBox, lblNote, _changelogBox,
                    _warnLabel, lblPorts, btnShorten, _portsGrid, okP, cancelP
                });
                AcceptButton = okP;
                CancelButton = cancelP;
            }
            else
            {
                _warnLabel = new Label
                {
                    Location = new Point(100, 80),
                    Width = 290,
                    Height = 20,
                    ForeColor = Color.Firebrick,
                    AutoSize = false,
                    Text = "",
                };
                var ok = new Button
                {
                    Text = I18n.T("Dialog.RegisterSubsystem.OkButton"),
                    DialogResult = DialogResult.None,
                    Location = new Point(220, 120),
                    Width = 80,
                    Height = 30,
                };
                var cancel = new Button
                {
                    Text = I18n.T("Dialog.RegisterSubsystem.CancelButton"),
                    DialogResult = DialogResult.Cancel,
                    Location = new Point(310, 120),
                    Width = 80,
                    Height = 30,
                };
                ok.Click += (_, __) => OnOkClick();
                Controls.AddRange(new Control[] {
                    lblName, _nameBox, lblDesc, _descBox, _warnLabel, ok, cancel
                });
                AcceptButton = ok;
                CancelButton = cancel;
            }
        }

        private static string TFallback(string key, string fallback)
        {
            var val = I18n.T(key);
            return val == key ? fallback : val;
        }

        private void AutoShortenPortNames()
        {
            if (_portsGrid == null) return;
            var countsByDir = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in _portsGrid.Rows)
            {
                var dir = Convert.ToString(row.Cells["Direction"].Value) ?? "input";
                var internalPort = Convert.ToString(row.Cells["InternalPort"].Value) ?? "";
                var dot = internalPort.LastIndexOf('.');
                var shortName = dot >= 0 ? internalPort.Substring(dot + 1) : internalPort;
                if (!countsByDir.TryGetValue(dir, out var map))
                {
                    map = new Dictionary<string, int>(StringComparer.Ordinal);
                    countsByDir[dir] = map;
                }
                map[shortName] = map.TryGetValue(shortName, out var c) ? c + 1 : 1;
            }

            foreach (DataGridViewRow row in _portsGrid.Rows)
            {
                var dir = Convert.ToString(row.Cells["Direction"].Value) ?? "input";
                var internalPort = Convert.ToString(row.Cells["InternalPort"].Value) ?? "";
                var dot = internalPort.LastIndexOf('.');
                var shortName = dot >= 0 ? internalPort.Substring(dot + 1) : internalPort;
                row.Cells["ExternalPort"].Value = countsByDir[dir][shortName] == 1
                    ? shortName
                    : internalPort.Replace('.', '_');
            }
        }

        private void OnOkClick()
        {
            _portsGrid?.EndEdit();
            var name = _nameBox.Text.Trim();
            if (!Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$"))
            {
                _warnLabel.Text = I18n.T("Dialog.RegisterSubsystem.InvalidName");
                return;
            }
            if (PythonKeywords.Contains(name))
            {
                var kwMsg = I18n.T("Dialog.RegisterSubsystem.ReservedKeyword");
                _warnLabel.Text = kwMsg == "Dialog.RegisterSubsystem.ReservedKeyword"
                    ? $"'{name}' is a Python reserved keyword."
                    : string.Format(kwMsg, name);
                return;
            }

            var collected = new List<SubsystemExporter.SubsystemPortSpec>();
            if (_portsGrid != null)
            {
                var seenByDir = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (DataGridViewRow row in _portsGrid.Rows)
                {
                    var dir = (Convert.ToString(row.Cells["Direction"].Value) ?? "input").Trim();
                    var internalPort = (Convert.ToString(row.Cells["InternalPort"].Value) ?? "").Trim();
                    var externalPort = (Convert.ToString(row.Cells["ExternalPort"].Value) ?? "").Trim();
                    var unit = (Convert.ToString(row.Cells["Unit"].Value) ?? "").Trim();
                    var desc = (Convert.ToString(row.Cells["Description"].Value) ?? "").Trim();

                    if (string.IsNullOrEmpty(externalPort))
                    {
                        _warnLabel.Text = string.Format(
                            TFallback("Dialog.RegisterSubsystem.EmptyExternalPort", "External port name cannot be empty ({0})."),
                            internalPort);
                        return;
                    }
                    if (!seenByDir.TryGetValue(dir, out var seen))
                    {
                        seen = new HashSet<string>(StringComparer.Ordinal);
                        seenByDir[dir] = seen;
                    }
                    if (!seen.Add(externalPort))
                    {
                        _warnLabel.Text = string.Format(
                            TFallback("Dialog.RegisterSubsystem.DuplicateExternalPort", "Duplicate {0} external port name: '{1}'."),
                            dir, externalPort);
                        return;
                    }

                    collected.Add(new SubsystemExporter.SubsystemPortSpec
                    {
                        Direction = dir,
                        InternalPort = internalPort,
                        ExternalPort = externalPort,
                        Unit = unit,
                        Description = desc,
                    });
                }
            }

            var target = Path.Combine(_userComponentsRoot, name);
            if (Directory.Exists(target) &&
                Directory.EnumerateFileSystemEntries(target).GetEnumerator().MoveNext())
            {
                var r = MessageBox.Show(this,
                    string.Format(
                        I18n.T("Dialog.RegisterSubsystem.OverwriteConfirm"),
                        name, target),
                    I18n.T("Dialog.RegisterSubsystem.OverwriteTitle"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r != DialogResult.Yes) return;
            }

            SubsystemName = name;
            Description = _descBox.Text.Trim();
            Version = _versionBox?.Text.Trim() ?? "";
            Changelog = _changelogBox?.Text.Trim() ?? "";
            PortMappings = collected;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}