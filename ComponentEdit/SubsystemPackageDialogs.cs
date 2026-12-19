// ComponentEdit/SubsystemPackageDialogs.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    /// <summary>
    /// Dialog for configuring portable subsystem distribution metadata (.psbsubsystem / .zip):
    /// vendor/author, license, homepage, tags, dependency bundling, and IP protection (runtime-only).
    /// </summary>
    public sealed class SubsystemPackageExportForm : Form
    {
        private readonly TextBox _txtVendor;
        private readonly ComboBox _cmbLicense;
        private readonly TextBox _txtHomepage;
        private readonly TextBox _txtTags;
        private readonly CheckBox _chkIncludeSource;
        private readonly CheckBox _chkIncludeDeps;
        private readonly RadioButton _rbFormatPkg;
        private readonly RadioButton _rbFormatZip;

        public SubsystemExporter.SubsystemPackageExportOptions ResultOptions { get; private set; }
            = new SubsystemExporter.SubsystemPackageExportOptions();
        public string PreferredExtension => _rbFormatZip.Checked ? ".zip" : ".psbsubsystem";

        public SubsystemPackageExportForm(
            string subsystemName,
            string version = "1.0.0",
            string initialVendor = "",
            string initialLicense = "",
            string initialHomepage = "",
            string initialTags = "")
        {
            Text = T("SubPkg.ExportTitle", "Export Subsystem Package (.psbsubsystem / .zip)");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(520, 345);
            Font = new Font("Yu Gothic UI", 9F);

            var lblHeader = new Label
            {
                Location = new Point(16, 14),
                Size = new Size(488, 22),
                Font = new Font("Yu Gothic UI", 10F, FontStyle.Bold),
                Text = $"{subsystemName}  (v{(string.IsNullOrWhiteSpace(version) ? "1.0.0" : version)})",
            };

            var lblVendor = new Label { Location = new Point(16, 48), Size = new Size(130, 22), Text = T("SubPkg.Vendor", "Vendor / Author:") };
            _txtVendor = new TextBox
            {
                Name = "txtSubPkgVendor",
                AccessibleName = "txtSubPkgVendor",
                Location = new Point(152, 45),
                Size = new Size(348, 24),
                Text = initialVendor ?? "",
                PlaceholderText = "e.g. Acme Controls / Your Name",
            };

            var lblLicense = new Label { Location = new Point(16, 82), Size = new Size(130, 22), Text = T("SubPkg.License", "License:") };
            _cmbLicense = new ComboBox
            {
                Name = "cmbSubPkgLicense",
                AccessibleName = "cmbSubPkgLicense",
                Location = new Point(152, 79),
                Size = new Size(348, 24),
                DropDownStyle = ComboBoxStyle.DropDown,
            };
            _cmbLicense.Items.AddRange(new object[] { "MIT", "Apache-2.0", "BSD-3-Clause", "Proprietary", "Internal Use Only" });
            _cmbLicense.Text = string.IsNullOrWhiteSpace(initialLicense) ? "MIT" : initialLicense;

            var lblHomepage = new Label { Location = new Point(16, 116), Size = new Size(130, 22), Text = T("SubPkg.Homepage", "Homepage / Contact:") };
            _txtHomepage = new TextBox
            {
                Name = "txtSubPkgHomepage",
                AccessibleName = "txtSubPkgHomepage",
                Location = new Point(152, 113),
                Size = new Size(348, 24),
                Text = initialHomepage ?? "",
                PlaceholderText = "Optional URL, docs link, or email",
            };

            var lblTags = new Label { Location = new Point(16, 150), Size = new Size(130, 22), Text = T("SubPkg.Tags", "Tags (comma):") };
            _txtTags = new TextBox
            {
                Name = "txtSubPkgTags",
                AccessibleName = "txtSubPkgTags",
                Location = new Point(152, 147),
                Size = new Size(348, 24),
                Text = initialTags ?? "",
                PlaceholderText = "e.g. thermal, pid, controller",
            };

            _chkIncludeSource = new CheckBox
            {
                Name = "chkSubPkgIncludeSource",
                AccessibleName = "chkSubPkgIncludeSource",
                Location = new Point(18, 186),
                Size = new Size(482, 24),
                Checked = true,
                Text = T("SubPkg.IncludeSource", "Include editable circuit source (.psbproj) — uncheck for black-box / runtime-only"),
            };

            _chkIncludeDeps = new CheckBox
            {
                Name = "chkSubPkgIncludeDeps",
                AccessibleName = "chkSubPkgIncludeDeps",
                Location = new Point(18, 214),
                Size = new Size(482, 24),
                Checked = true,
                Text = T("SubPkg.IncludeDeps", "Bundle child subsystem dependencies and controller scripts"),
            };

            var grpFormat = new GroupBox
            {
                Location = new Point(16, 244),
                Size = new Size(484, 50),
                Text = T("SubPkg.FormatGroup", "Archive Format"),
            };
            _rbFormatPkg = new RadioButton
            {
                Name = "rbSubPkgFormatPsb",
                Location = new Point(16, 19),
                AutoSize = true,
                Checked = true,
                Text = ".psbsubsystem (PowerSimBuilder Package)",
            };
            _rbFormatZip = new RadioButton
            {
                Name = "rbSubPkgFormatZip",
                Location = new Point(280, 19),
                AutoSize = true,
                Text = ".zip (Standard ZIP)",
            };
            grpFormat.Controls.Add(_rbFormatPkg);
            grpFormat.Controls.Add(_rbFormatZip);

            var btnOk = new Button
            {
                Name = "btnSubPkgExportOk",
                AccessibleName = "btnSubPkgExportOk",
                Text = T("SubPkg.BtnSaveArchive", "Save Package..."),
                Location = new Point(284, 305),
                Size = new Size(124, 28),
            };
            btnOk.Click += (_, __) =>
            {
                ResultOptions = new SubsystemExporter.SubsystemPackageExportOptions
                {
                    Vendor = _txtVendor.Text.Trim(),
                    License = _cmbLicense.Text.Trim(),
                    Homepage = _txtHomepage.Text.Trim(),
                    Tags = _txtTags.Text.Trim(),
                    IncludeSourceProject = _chkIncludeSource.Checked,
                    IncludeDependencies = _chkIncludeDeps.Checked,
                };
                DialogResult = DialogResult.OK;
                Close();
            };

            var btnCancel = new Button
            {
                Name = "btnSubPkgExportCancel",
                Text = T("Common.BtnCancel", "Cancel"),
                DialogResult = DialogResult.Cancel,
                Location = new Point(416, 305),
                Size = new Size(84, 28),
            };

            Controls.AddRange(new Control[]
            {
                lblHeader,
                lblVendor, _txtVendor,
                lblLicense, _cmbLicense,
                lblHomepage, _txtHomepage,
                lblTags, _txtTags,
                _chkIncludeSource, _chkIncludeDeps,
                grpFormat,
                btnOk, btnCancel,
            });
            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            return string.IsNullOrEmpty(s) || s == key || (s.StartsWith("[") && s.EndsWith("]")) ? fallback : s;
        }
    }

    /// <summary>
    /// Pre-install security & metadata inspection dialog for user-shared and 3rd-party
    /// .psbsubsystem / .zip archives. Displays SHA-256 checksum status, Python AST
    /// safety scan results, vendor/license info, destination scope, and collision options.
    /// </summary>
    public sealed class SubsystemPackageImportForm : Form
    {
        private static readonly Regex ValidAliasRegex = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

        private readonly SubsystemExporter.SubsystemPackageInspection _report;
        private readonly string _projectUserComponentsDir;
        private readonly string _sharedSubsystemsDir;

        private readonly RadioButton _rbDestShared;
        private readonly RadioButton _rbDestProject;
        private readonly CheckBox _chkOverwrite;
        private readonly CheckBox _chkUseAlias;
        private readonly TextBox _txtAlias;
        private readonly Label _lblCollision;
        private readonly CheckBox _chkAllowUnverified;
        private readonly Button _btnInstall;

        public bool InstallToSharedLibrary => _rbDestShared.Checked;
        public SubsystemExporter.SubsystemPackageImportOptions ResultOptions { get; private set; }
            = new SubsystemExporter.SubsystemPackageImportOptions();

        public SubsystemPackageImportForm(
            SubsystemExporter.SubsystemPackageInspection report,
            string projectUserComponentsDir,
            string sharedSubsystemsDir)
        {
            _report = report ?? throw new ArgumentNullException(nameof(report));
            _projectUserComponentsDir = projectUserComponentsDir ?? "";
            _sharedSubsystemsDir = sharedSubsystemsDir ?? "";

            Text = T("SubPkg.ImportTitle", "Review & Import Subsystem Package (.psbsubsystem / .zip)");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(640, 560);
            ClientSize = new Size(700, 610);
            Font = new Font("Yu Gothic UI", 9F);

            var lblHeader = new Label
            {
                Location = new Point(16, 12),
                Size = new Size(668, 26),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Yu Gothic UI", 11F, FontStyle.Bold),
                Text = $"{report.Name}  (v{report.Version})  —  {Path.GetFileName(report.PackagePath)}",
            };

            // Integrity & AST Safety Banner
            bool checksumOk = string.Equals(report.ChecksumStatus, "verified", StringComparison.OrdinalIgnoreCase);
            bool checksumBad = string.Equals(report.ChecksumStatus, "mismatch", StringComparison.OrdinalIgnoreCase);
            bool safetyCaution = string.Equals(report.SafetyLevel, "caution", StringComparison.OrdinalIgnoreCase);

            var safetyPanel = new Panel
            {
                Location = new Point(16, 42),
                Size = new Size(668, safetyCaution ? 114 : 52),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = checksumBad
                    ? Color.FromArgb(255, 232, 232)
                    : (safetyCaution ? Color.FromArgb(255, 248, 224) : Color.FromArgb(236, 250, 238)),
            };

            string chkText = checksumOk
                ? T("SubPkg.ChecksumVerified", "SHA-256: Verified")
                : (checksumBad
                    ? T("SubPkg.ChecksumMismatch", "SHA-256: CHECKSUM MISMATCH (tampered!)")
                    : T("SubPkg.ChecksumLegacy", "SHA-256: Legacy package (no manifest checksums)"));
            string safeText = safetyCaution
                ? string.Format(T("SubPkg.SafetyCaution", "Python AST Safety: Caution ({0} call/import warning(s))"), report.SafetyWarnings.Count)
                : T("SubPkg.SafetyClean", "Python AST Safety: Clean (no system/network execution calls detected)");

            var lblSafetySummary = new Label
            {
                Name = "lblSubPkgSafetySummary",
                Location = new Point(10, 6),
                Size = new Size(646, 38),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
                ForeColor = checksumBad
                    ? Color.DarkRed
                    : (safetyCaution ? Color.DarkGoldenrod : Color.DarkGreen),
                Text = $"{chkText}   |   {safeText}\n" +
                       $"Vendor: {(string.IsNullOrWhiteSpace(report.Vendor) ? "(Unspecified)" : report.Vendor)}   " +
                       $"License: {(string.IsNullOrWhiteSpace(report.License) ? "(Unspecified)" : report.License)}   " +
                       $"IP Mode: {(report.HasSourceProject ? "Open (.psbproj included)" : "Runtime-only (Black-box)")}",
            };
            safetyPanel.Controls.Add(lblSafetySummary);

            if (safetyCaution)
            {
                var txtWarn = new TextBox
                {
                    Name = "txtSubPkgSafetyWarnings",
                    Location = new Point(10, 48),
                    Size = new Size(646, 58),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical,
                    Font = new Font("Consolas", 8.5F),
                    Text = string.Join(Environment.NewLine, report.SafetyWarnings.Select(w =>
                        $"{w.File}:{w.Line} [{w.Symbol}] - {w.Reason}")),
                };
                safetyPanel.Controls.Add(txtWarn);
            }

            int nextY = safetyPanel.Bottom + 10;

            var txtDetails = new TextBox
            {
                Name = "txtSubPkgDetails",
                Location = new Point(16, nextY),
                Size = new Size(668, 220 - (safetyCaution ? 62 : 0)),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 8.75F),
                Text = BuildInspectionText(report),
            };

            var grpDest = new GroupBox
            {
                Location = new Point(16, 280),
                Size = new Size(668, 80),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Text = T("SubPkg.DestGroup", "Install Destination"),
            };
            _rbDestShared = new RadioButton
            {
                Name = "rbSubPkgDestShared",
                AccessibleName = "rbSubPkgDestShared",
                Location = new Point(14, 22),
                Size = new Size(640, 22),
                Checked = !string.IsNullOrWhiteSpace(_sharedSubsystemsDir),
                Enabled = !string.IsNullOrWhiteSpace(_sharedSubsystemsDir),
                Text = $"{T("SubPkg.DestShared", "Shared Library (available in all projects)")}: {_sharedSubsystemsDir}",
            };
            _rbDestProject = new RadioButton
            {
                Name = "rbSubPkgDestProject",
                AccessibleName = "rbSubPkgDestProject",
                Location = new Point(14, 48),
                Size = new Size(640, 22),
                Checked = string.IsNullOrWhiteSpace(_sharedSubsystemsDir),
                Text = $"{T("SubPkg.DestProject", "Current Project Only (user_components)")}: {_projectUserComponentsDir}",
            };
            grpDest.Controls.Add(_rbDestShared);
            grpDest.Controls.Add(_rbDestProject);

            var grpCollision = new GroupBox
            {
                Location = new Point(16, 368),
                Size = new Size(668, 128),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Text = T("SubPkg.OptionsGroup", "Install Name & Collision Handling"),
            };

            _lblCollision = new Label
            {
                Name = "lblSubPkgCollision",
                Location = new Point(14, 20),
                Size = new Size(640, 20),
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
            };
            _chkOverwrite = new CheckBox
            {
                Name = "chkSubPkgOverwrite",
                AccessibleName = "chkSubPkgOverwrite",
                Location = new Point(14, 46),
                Size = new Size(310, 22),
                Text = T("SubPkg.OverwriteExisting", "Overwrite existing subsystem with same name"),
            };
            _chkUseAlias = new CheckBox
            {
                Name = "chkSubPkgUseAlias",
                AccessibleName = "chkSubPkgUseAlias",
                Location = new Point(14, 72),
                Size = new Size(215, 22),
                Text = T("SubPkg.ImportAsAlias", "Install under alias / prefix:"),
            };
            _txtAlias = new TextBox
            {
                Name = "txtSubPkgAlias",
                AccessibleName = "txtSubPkgAlias",
                Location = new Point(236, 70),
                Size = new Size(260, 24),
                Enabled = false,
                Text = SuggestAlias(report),
            };
            _chkAllowUnverified = new CheckBox
            {
                Name = "chkSubPkgAllowUnverified",
                Location = new Point(14, 98),
                Size = new Size(640, 22),
                Visible = checksumBad,
                ForeColor = Color.DarkRed,
                Text = T("SubPkg.AllowUnverified", "I understand checksum verification failed and still want to install"),
            };
            grpCollision.Controls.AddRange(new Control[]
            {
                _lblCollision, _chkOverwrite, _chkUseAlias, _txtAlias, _chkAllowUnverified,
            });

            _btnInstall = new Button
            {
                Name = "btnSubPkgImportOk",
                AccessibleName = "btnSubPkgImportOk",
                Location = new Point(448, 566),
                Size = new Size(140, 30),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                Text = T("SubPkg.BtnTrustInstall", "Trust & Install"),
            };
            var btnCancel = new Button
            {
                Name = "btnSubPkgImportCancel",
                Location = new Point(596, 566),
                Size = new Size(88, 30),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                DialogResult = DialogResult.Cancel,
                Text = T("Common.BtnCancel", "Cancel"),
            };

            // Position grpDest / grpCollision cleanly above bottom buttons
            grpCollision.Location = new Point(16, ClientSize.Height - 44 - 134);
            grpDest.Location = new Point(16, grpCollision.Top - 86);
            txtDetails.Height = Math.Max(90, grpDest.Top - txtDetails.Top - 10);

            _rbDestShared.CheckedChanged += (_, __) => RefreshCollisionState();
            _rbDestProject.CheckedChanged += (_, __) => RefreshCollisionState();
            _chkOverwrite.CheckedChanged += (_, __) =>
            {
                if (_chkOverwrite.Checked) _chkUseAlias.Checked = false;
                RefreshCollisionState();
            };
            _chkUseAlias.CheckedChanged += (_, __) =>
            {
                _txtAlias.Enabled = _chkUseAlias.Checked;
                if (_chkUseAlias.Checked) _chkOverwrite.Checked = false;
                RefreshCollisionState();
            };
            _txtAlias.TextChanged += (_, __) => RefreshCollisionState();
            _chkAllowUnverified.CheckedChanged += (_, __) => RefreshCollisionState();

            _btnInstall.Click += (_, __) =>
            {
                string alias = _chkUseAlias.Checked ? _txtAlias.Text.Trim() : "";
                if (!string.IsNullOrEmpty(alias) && !ValidAliasRegex.IsMatch(alias))
                {
                    MessageBox.Show(this,
                        "Alias must be a valid Python identifier ([A-Za-z_][A-Za-z0-9_]*).",
                        I18n.T("Common.MsgTitleError"),
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }
                ResultOptions = new SubsystemExporter.SubsystemPackageImportOptions
                {
                    Overwrite = _chkOverwrite.Checked,
                    Alias = alias,
                    AllowUnverified = _chkAllowUnverified.Checked,
                };
                DialogResult = DialogResult.OK;
                Close();
            };

            Controls.AddRange(new Control[]
            {
                lblHeader, safetyPanel, txtDetails, grpDest, grpCollision, _btnInstall, btnCancel,
            });
            AcceptButton = _btnInstall;
            CancelButton = btnCancel;
            RefreshCollisionState();
        }

        private void RefreshCollisionState()
        {
            string targetRoot = InstallToSharedLibrary ? _sharedSubsystemsDir : _projectUserComponentsDir;
            string effectiveName = _chkUseAlias.Checked && !string.IsNullOrWhiteSpace(_txtAlias.Text)
                ? _txtAlias.Text.Trim()
                : (_report.ClassName ?? _report.Name);

            bool validAlias = !_chkUseAlias.Checked ||
                              (!string.IsNullOrWhiteSpace(effectiveName) && ValidAliasRegex.IsMatch(effectiveName));

            string targetSubDir = string.IsNullOrWhiteSpace(targetRoot) || string.IsNullOrWhiteSpace(effectiveName)
                ? ""
                : Path.Combine(targetRoot, effectiveName);
            bool exists = !string.IsNullOrEmpty(targetSubDir) && Directory.Exists(targetSubDir);

            bool checksumBad = string.Equals(_report.ChecksumStatus, "mismatch", StringComparison.OrdinalIgnoreCase);

            if (!validAlias)
            {
                _lblCollision.ForeColor = Color.Firebrick;
                _lblCollision.Text = T("SubPkg.InvalidAlias", "Invalid alias: use letters, digits, and '_' only (cannot start with digit).");
            }
            else if (exists && !_chkOverwrite.Checked)
            {
                _lblCollision.ForeColor = Color.DarkOrange;
                _lblCollision.Text = string.Format(
                    T("SubPkg.CollisionExists", "'{0}' already exists here — check 'Overwrite' or use an alias."),
                    effectiveName);
            }
            else if (exists && _chkOverwrite.Checked)
            {
                _lblCollision.ForeColor = Color.DarkOrange;
                _lblCollision.Text = string.Format(
                    T("SubPkg.WillOverwrite", "Ready to overwrite existing '{0}'."),
                    effectiveName);
            }
            else
            {
                _lblCollision.ForeColor = Color.DarkGreen;
                _lblCollision.Text = string.Format(
                    T("SubPkg.ReadyInstall", "Ready to install as '{0}'."),
                    effectiveName);
            }

            _btnInstall.Enabled = validAlias &&
                                  (!exists || _chkOverwrite.Checked) &&
                                  (!checksumBad || _chkAllowUnverified.Checked);
        }

        private static string SuggestAlias(SubsystemExporter.SubsystemPackageInspection report)
        {
            string baseName = string.IsNullOrWhiteSpace(report.ClassName) ? report.Name : report.ClassName;
            string cleanVendor = Regex.Replace(report.Vendor ?? "", @"[^A-Za-z0-9_]", "");
            if (!string.IsNullOrEmpty(cleanVendor))
            {
                if (char.IsDigit(cleanVendor[0])) cleanVendor = "V_" + cleanVendor;
                return $"{cleanVendor}_{baseName}";
            }
            return $"{baseName}_v{Regex.Replace(report.Version ?? "1", @"[^0-9A-Za-z]", "_")}";
        }

        private static string BuildInspectionText(SubsystemExporter.SubsystemPackageInspection r)
        {
            var lines = new List<string>
            {
                $"Package ID   : {r.PackageId}",
                $"Class / Name : {r.ClassName} (v{r.Version})",
                $"Description  : {r.Description}",
                $"Homepage     : {(string.IsNullOrWhiteSpace(r.Homepage) ? "-" : r.Homepage)}",
                $"Tags         : {(r.Tags != null && r.Tags.Count > 0 ? string.Join(", ", r.Tags) : "-")}",
                $"Files in ZIP : {r.FileCount}",
                $"Inputs  ({r.Inputs.Count}): {string.Join(", ", r.Inputs)}",
                $"Outputs ({r.Outputs.Count}): {string.Join(", ", r.Outputs)}",
                $"Child Deps   : {(r.Dependencies.Count > 0 ? string.Join(", ", r.Dependencies) : "-")}",
                $"Controllers  : {(r.BundledControllers.Count > 0 ? string.Join(", ", r.BundledControllers) : "-")}",
            };
            if (!string.IsNullOrWhiteSpace(r.Readme))
            {
                lines.Add("");
                lines.Add("--- README.md ---");
                lines.Add(r.Readme.TrimEnd());
            }
            return string.Join(Environment.NewLine, lines);
        }

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            return string.IsNullOrEmpty(s) || s == key || (s.StartsWith("[") && s.EndsWith("]")) ? fallback : s;
        }
    }
}
