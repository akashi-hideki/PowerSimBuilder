// ComponentEdit/RoleTempPreviewForm.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PowerSimBuilder.ComponentEdit
{
    /// <summary>
    /// Temporary Conversion Review Window (unapplied staging area) for StaTable Role Functions.
    /// Lets users inspect C original vs converted Python, edit candidates, skip unimplemented C stubs
    /// and existing Python bodies safely, export a temp .py review file, or apply only checked items.
    /// </summary>
    public sealed class RoleTempPreviewForm : Form
    {
        public sealed class TempConversionItem
        {
            public string Layer { get; set; } = "";
            public string Func { get; set; } = "";
            public string PyStatus { get; set; } = "stub";
            public string CStatus { get; set; } = "missing_in_c";
            public string CReason { get; set; } = "";
            public string CFile { get; set; } = "";
            public int CLine { get; set; }
            public string OriginalCBody { get; set; } = "";
            public string OriginalPythonBody { get; set; } = "";
            public string ProposedPythonBody { get; set; } = "";
            public string SourceKind { get; set; } = "";
            public bool Protected { get; set; }
            public bool SyntaxOk { get; set; }
            public string SyntaxError { get; set; } = "";
            public bool IsSafeDefault { get; set; }
            public bool ApplyChecked { get; set; }
            public string Note { get; set; } = "";
        }

        private readonly List<TempConversionItem> _items;
        private readonly Func<string, (bool ok, string err)> _validator;
        private readonly Func<TempConversionItem, (bool ok, string summary)> _tester;
        private readonly string _defaultTempDir;

        private readonly Label _lblSummary;
        private readonly Button _btnCheckSafe;
        private readonly Button _btnUncheckAll;
        private readonly ListView _lvTempItems;
        private readonly Label _lblOrigHeader;
        private readonly TextBox _txtOrigSource;
        private readonly TextBox _txtTempPython;
        private readonly Label _lblSyntaxStatus;
        private readonly Button _btnValidate;
        private readonly Button _btnTestBody;
        private readonly Button _btnSaveTempPy;
        private readonly Button _btnApplyChecked;
        private readonly Button _btnDiscard;

        private bool _suppressItemCheck;
        private bool _suppressTextSync;
        private TempConversionItem _currentItem;

        public IReadOnlyList<TempConversionItem> AllItems => _items;
        public List<TempConversionItem> SelectedResults { get; private set; } = new List<TempConversionItem>();

        public RoleTempPreviewForm(
            string titleSuffix,
            List<TempConversionItem> items,
            Func<string, (bool ok, string err)> validator = null,
            string defaultTempDir = "",
            Func<TempConversionItem, (bool ok, string summary)> tester = null)
        {
            _items = items ?? new List<TempConversionItem>();
            _validator = validator;
            _tester = tester;
            _defaultTempDir = defaultTempDir ?? "";

            Text = string.IsNullOrWhiteSpace(titleSuffix)
                ? T("RoleTemp.Title", "Temporary Conversion Review Window (Unapplied)")
                : $"{T("RoleTemp.Title", "Temporary Conversion Review Window (Unapplied)")} - {titleSuffix}";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1120, 720);
            MinimumSize = new Size(880, 560);
            ShowInTaskbar = false;
            Font = new Font("Yu Gothic UI", 9F);

            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 40,
                Padding = new Padding(10, 6, 10, 6),
                BackColor = Color.FromArgb(245, 247, 250),
            };
            _lblSummary = new Label
            {
                Name = "lblTempSummary",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
            };
            _btnCheckSafe = new Button
            {
                Name = "btnCheckAllSafe",
                Text = T("RoleTemp.BtnCheckSafe", "Check Safe Defaults"),
                Width = 140,
                Dock = DockStyle.Right,
            };
            _btnCheckSafe.Click += (_, __) => CheckAllSafe();

            var topSpacer = new Panel { Dock = DockStyle.Right, Width = 8 };
            _btnUncheckAll = new Button
            {
                Name = "btnUncheckAll",
                Text = T("RoleTemp.BtnUncheckAll", "Uncheck All"),
                Width = 105,
                Dock = DockStyle.Right,
            };
            _btnUncheckAll.Click += (_, __) => UncheckAll();

            topBar.Controls.Add(_lblSummary);
            topBar.Controls.Add(_btnCheckSafe);
            topBar.Controls.Add(topSpacer);
            topBar.Controls.Add(_btnUncheckAll);

            var splitMain = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Size = new Size(1100, 620),
                SplitterDistance = 465,
                FixedPanel = FixedPanel.Panel1,
            };

            _lvTempItems = new ListView
            {
                Name = "lvTempItems",
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                CheckBoxes = true,
                MultiSelect = false,
                HideSelection = false,
            };
            _lvTempItems.Columns.Add("Apply", 48);
            _lvTempItems.Columns.Add("Function", 155);
            _lvTempItems.Columns.Add("Layer", 86);
            _lvTempItems.Columns.Add("Source", 88);
            _lvTempItems.Columns.Add("Py", 58);
            _lvTempItems.SelectedIndexChanged += (_, __) => OnSelectedChanged();
            _lvTempItems.ItemChecked += (_, e) => OnItemCheckedChanged(e.Item);
            splitMain.Panel1.Controls.Add(_lvTempItems);

            var rightSplit = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                Size = new Size(640, 600),
                SplitterDistance = 220,
                Padding = new Padding(6),
            };
            Shown += (_, __) => { try { splitMain.SplitterDistance = 465; rightSplit.SplitterDistance = 220; } catch { } };

            // Right Top: Original C / Existing Python (read-only)
            var origGroup = new GroupBox
            {
                Text = T("RoleTemp.OrigGroup", "Original C Implementation / Existing Python Body (Reference)"),
                Dock = DockStyle.Fill,
                Padding = new Padding(6),
            };
            _lblOrigHeader = new Label
            {
                Dock = DockStyle.Top,
                Height = 20,
                ForeColor = Color.DimGray,
                AutoEllipsis = true,
                Text = "Select an item on the left.",
            };
            _txtOrigSource = new TextBox
            {
                Name = "txtTempOriginalSource",
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9.5F),
                BackColor = Color.FromArgb(248, 248, 248),
            };
            origGroup.Controls.Add(_txtOrigSource);
            origGroup.Controls.Add(_lblOrigHeader);
            rightSplit.Panel1.Controls.Add(origGroup);

            // Right Bottom: Proposed Temporary Python (editable)
            var propGroup = new GroupBox
            {
                Text = T("RoleTemp.PropGroup", "Temporary Converted Python (Editable before Apply)"),
                Dock = DockStyle.Fill,
                Padding = new Padding(6),
            };
            _txtTempPython = new TextBox
            {
                Name = "txtTempPython",
                Multiline = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9.5F),
            };
            _txtTempPython.TextChanged += (_, __) => OnTempPythonEdited();
            _lblSyntaxStatus = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 22,
                ForeColor = Color.DimGray,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Text = "Ready.",
            };
            propGroup.Controls.Add(_txtTempPython);
            propGroup.Controls.Add(_lblSyntaxStatus);
            rightSplit.Panel2.Controls.Add(propGroup);

            splitMain.Panel2.Controls.Add(rightSplit);

            var bottomBar = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 46,
                Padding = new Padding(10, 8, 10, 8),
            };
            _btnValidate = new Button
            {
                Name = "btnValidateTemp",
                Text = T("RoleTemp.BtnValidate", "Validate Syntax"),
                Width = 128,
                Dock = DockStyle.Left,
            };
            _btnValidate.Click += (_, __) => ValidateCurrentItem();

            var bTestGap = new Panel { Dock = DockStyle.Left, Width = 8 };
            _btnTestBody = new Button
            {
                Name = "btnTestTempBody",
                Text = T("RoleTemp.BtnTestBody", "Test Body"),
                Width = 104,
                Dock = DockStyle.Left,
                Visible = _tester != null,
            };
            _btnTestBody.Click += (_, __) => TestCurrentItem();

            var bLeftGap = new Panel { Dock = DockStyle.Left, Width = 8 };
            _btnSaveTempPy = new Button
            {
                Name = "btnSaveTempPy",
                Text = T("RoleTemp.BtnSaveTempPy", "Save Temp .py..."),
                Width = 136,
                Dock = DockStyle.Left,
            };
            _btnSaveTempPy.Click += (_, __) => SaveAsTempFile();

            _btnApplyChecked = new Button
            {
                Name = "btnApplyChecked",
                Text = T("RoleTemp.BtnApplyChecked", "Apply Checked (0)"),
                Width = 175,
                Dock = DockStyle.Right,
            };
            _btnApplyChecked.Click += (_, __) => ApplyCheckedAndClose();

            var bRightGap = new Panel { Dock = DockStyle.Right, Width = 8 };
            _btnDiscard = new Button
            {
                Name = "btnDiscardTemp",
                Text = T("RoleTemp.BtnDiscard", "Discard / Close"),
                DialogResult = DialogResult.Cancel,
                Width = 120,
                Dock = DockStyle.Right,
            };

            bottomBar.Controls.Add(_btnSaveTempPy);
            bottomBar.Controls.Add(bLeftGap);
            bottomBar.Controls.Add(_btnTestBody);
            bottomBar.Controls.Add(bTestGap);
            bottomBar.Controls.Add(_btnValidate);
            bottomBar.Controls.Add(_btnApplyChecked);
            bottomBar.Controls.Add(bRightGap);
            bottomBar.Controls.Add(_btnDiscard);

            Controls.Add(splitMain);
            Controls.Add(topBar);
            Controls.Add(bottomBar);
            CancelButton = _btnDiscard;

            PopulateItems();
        }

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            if (string.IsNullOrEmpty(s) || s == key || (s.StartsWith("[") && s.EndsWith("]")))
                return fallback;
            return s;
        }

        public static List<TempConversionItem> ParseBatchJson(string jsonText)
        {
            var items = new List<TempConversionItem>();
            if (string.IsNullOrWhiteSpace(jsonText)) return items;
            using var doc = JsonDocument.Parse(jsonText);
            if (!doc.RootElement.TryGetProperty("items", out var arr))
                return items;

            foreach (var el in arr.EnumerateArray())
            {
                bool applyDef = el.TryGetProperty("apply_default", out var ad) && ad.GetBoolean();
                items.Add(new TempConversionItem
                {
                    Layer = el.TryGetProperty("layer", out var lp) ? (lp.GetString() ?? "") : "",
                    Func = el.TryGetProperty("func", out var fp) ? (fp.GetString() ?? "") : "",
                    PyStatus = el.TryGetProperty("py_status", out var ps) ? (ps.GetString() ?? "stub") : "stub",
                    CStatus = el.TryGetProperty("c_status", out var cs) ? (cs.GetString() ?? "missing_in_c") : "missing_in_c",
                    CReason = el.TryGetProperty("c_reason", out var cr) ? (cr.GetString() ?? "") : "",
                    CFile = el.TryGetProperty("c_file", out var cf) ? (cf.GetString() ?? "") : "",
                    CLine = el.TryGetProperty("c_line", out var cl) ? cl.GetInt32() : 0,
                    OriginalCBody = el.TryGetProperty("c_body", out var cb) ? (cb.GetString() ?? "") : "",
                    OriginalPythonBody = el.TryGetProperty("original_python", out var op) ? (op.GetString() ?? "") : "",
                    ProposedPythonBody = el.TryGetProperty("proposed_python", out var pp) ? (pp.GetString() ?? "") : "",
                    SourceKind = el.TryGetProperty("source_kind", out var sk) ? (sk.GetString() ?? "") : "",
                    Protected = el.TryGetProperty("protected", out var pr) && pr.GetBoolean(),
                    SyntaxOk = el.TryGetProperty("syntax_ok", out var so) && so.GetBoolean(),
                    SyntaxError = el.TryGetProperty("syntax_error", out var se) ? (se.GetString() ?? "") : "",
                    IsSafeDefault = applyDef,
                    ApplyChecked = applyDef,
                    Note = el.TryGetProperty("note", out var nt) ? (nt.GetString() ?? "") : "",
                });
            }
            return items;
        }

        public static string BuildTempPyFileText(IEnumerable<TempConversionItem> items, string headerHint = "")
        {
            var sb = new StringBuilder();
            sb.AppendLine("\"\"\"Temporary Role Function Conversion Preview (NOT applied).");
            if (!string.IsNullOrWhiteSpace(headerHint))
                sb.AppendLine("Source: " + headerHint.Replace("\\", "/"));
            sb.AppendLine("\"\"\"");
            sb.AppendLine();

            foreach (var grp in (items ?? Array.Empty<TempConversionItem>()).GroupBy(x => x.Layer))
            {
                var safeCls = Regex.Replace(grp.Key ?? "Layer", @"[^A-Za-z0-9_]", "_");
                sb.AppendLine($"class Preview_{safeCls}:");
                foreach (var it in grp)
                {
                    var fn = Regex.Replace(it.Func ?? "func", @"[^A-Za-z0-9_]", "_");
                    sb.AppendLine($"    # checked={it.ApplyChecked} | py={it.PyStatus} | c={it.CStatus} | kind={it.SourceKind}");
                    sb.AppendLine($"    def {fn}(self):");
                    sb.AppendLine($"        # STABLE_USER_CODE_START:{it.Layer}.{fn}");
                    var body = (it.ProposedPythonBody ?? "").Replace("\r\n", "\n").Trim('\n');
                    if (string.IsNullOrWhiteSpace(body))
                    {
                        sb.AppendLine($"        return 0  # {it.Note}");
                    }
                    else
                    {
                        foreach (var ln in body.Split('\n'))
                            sb.AppendLine("        " + ln);
                    }
                    sb.AppendLine($"        # STABLE_USER_CODE_END:{it.Layer}.{fn}");
                    sb.AppendLine();
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private void PopulateItems()
        {
            _suppressItemCheck = true;
            _lvTempItems.Items.Clear();
            foreach (var item in _items)
            {
                var lvi = new ListViewItem("");
                lvi.SubItems.Add(item.Func);
                lvi.SubItems.Add(item.Layer);
                lvi.SubItems.Add(FormatSourceKindBadge(item));
                lvi.SubItems.Add(item.PyStatus);
                lvi.Checked = item.ApplyChecked;
                lvi.Tag = item;

                if (item.Protected && item.CStatus == "c_implemented")
                    lvi.ForeColor = Color.Navy;
                else if (item.ApplyChecked)
                    lvi.ForeColor = Color.DarkGreen;
                else if (item.CStatus == "c_stub")
                    lvi.ForeColor = Color.SaddleBrown;
                else
                    lvi.ForeColor = Color.DimGray;

                _lvTempItems.Items.Add(lvi);
            }
            _suppressItemCheck = false;

            UpdateSummaryAndButtons();
            if (_lvTempItems.Items.Count > 0)
            {
                var firstChecked = _lvTempItems.Items.Cast<ListViewItem>().FirstOrDefault(x => x.Checked)
                    ?? _lvTempItems.Items[0];
                firstChecked.Selected = true;
                firstChecked.EnsureVisible();
            }
        }

        private static string FormatSourceKindBadge(TempConversionItem item)
        {
            switch (item.SourceKind)
            {
                case "c_convert": return "C->Py Ready";
                case "c_protected": return "C->Py (Prot)";
                case "heuristic": return "Heuristic";
                case "heuristic_for_c_stub": return "C Stub/Heur";
                case "heuristic_for_missing": return "Miss/Heur";
                case "c_stub_skipped": return "C Stub (Skip)";
                case "missing_in_c": return "Not in C";
                default: return item.CStatus;
            }
        }

        public void CheckAllSafe()
        {
            _suppressItemCheck = true;
            for (int i = 0; i < _items.Count; i++)
            {
                bool safe = _items[i].IsSafeDefault && !string.IsNullOrWhiteSpace(_items[i].ProposedPythonBody);
                _items[i].ApplyChecked = safe;
                if (i < _lvTempItems.Items.Count)
                    _lvTempItems.Items[i].Checked = safe;
            }
            _suppressItemCheck = false;
            UpdateSummaryAndButtons();
        }

        public void UncheckAll()
        {
            _suppressItemCheck = true;
            for (int i = 0; i < _items.Count; i++)
            {
                _items[i].ApplyChecked = false;
                if (i < _lvTempItems.Items.Count)
                    _lvTempItems.Items[i].Checked = false;
            }
            _suppressItemCheck = false;
            UpdateSummaryAndButtons();
        }

        public List<TempConversionItem> GetCheckedItems()
            => _items.Where(x => x.ApplyChecked && !string.IsNullOrWhiteSpace(x.ProposedPythonBody)).ToList();

        private void OnItemCheckedChanged(ListViewItem lvi)
        {
            if (_suppressItemCheck || lvi == null) return;
            if (lvi.Tag is TempConversionItem item)
            {
                if (lvi.Checked && string.IsNullOrWhiteSpace(item.ProposedPythonBody))
                {
                    _suppressItemCheck = true;
                    lvi.Checked = false;
                    _suppressItemCheck = false;
                    _lblSyntaxStatus.Text = $"{item.Layer}.{item.Func} has no proposed Python code yet. Write code below first.";
                    _lblSyntaxStatus.ForeColor = Color.DarkOrange;
                    return;
                }
                item.ApplyChecked = lvi.Checked;
                UpdateSummaryAndButtons();
            }
        }

        private void OnSelectedChanged()
        {
            if (_lvTempItems.SelectedItems.Count == 0) return;
            var item = _lvTempItems.SelectedItems[0].Tag as TempConversionItem;
            if (item == null) return;
            _currentItem = item;

            string loc = string.IsNullOrWhiteSpace(item.CFile)
                ? item.Note
                : $"{Path.GetFileName(item.CFile)}:{item.CLine} — {item.Note}";
            _lblOrigHeader.Text = $"{item.Layer}.{item.Func}  |  {loc}";

            var origSb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(item.OriginalCBody))
            {
                origSb.AppendLine("// --- C Source ---");
                origSb.AppendLine(item.OriginalCBody.Replace("\r\n", "\n").Replace("\n", Environment.NewLine));
            }
            else
            {
                origSb.AppendLine($"// --- C Source: {item.CStatus} ({item.CReason}) ---");
            }
            if (!string.IsNullOrWhiteSpace(item.OriginalPythonBody))
            {
                origSb.AppendLine();
                origSb.AppendLine("# --- Existing Python in Editor ---");
                origSb.AppendLine(item.OriginalPythonBody.Replace("\r\n", "\n").Replace("\n", Environment.NewLine));
            }
            _txtOrigSource.Text = origSb.ToString();

            _suppressTextSync = true;
            _txtTempPython.Text = (item.ProposedPythonBody ?? "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            _suppressTextSync = false;

            if (string.IsNullOrWhiteSpace(item.ProposedPythonBody))
            {
                _lblSyntaxStatus.Text = string.IsNullOrWhiteSpace(item.Note) ? "Skipped / empty." : item.Note;
                _lblSyntaxStatus.ForeColor = Color.DimGray;
            }
            else if (item.SyntaxOk)
            {
                _lblSyntaxStatus.Text = "[OK] Python syntax valid.";
                _lblSyntaxStatus.ForeColor = Color.DarkGreen;
            }
            else
            {
                _lblSyntaxStatus.Text = string.IsNullOrWhiteSpace(item.SyntaxError) ? "Not validated yet." : item.SyntaxError;
                _lblSyntaxStatus.ForeColor = Color.Firebrick;
            }
        }

        private void OnTempPythonEdited()
        {
            if (_suppressTextSync || _currentItem == null) return;
            _currentItem.ProposedPythonBody = _txtTempPython.Text.Replace("\r\n", "\n");
            _lblSyntaxStatus.Text = "Edited in temp window (click 'Validate Syntax' or 'Apply Checked').";
            _lblSyntaxStatus.ForeColor = Color.DarkSlateBlue;
        }

        private bool ValidateItem(TempConversionItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.ProposedPythonBody)) return false;
            if (_validator == null)
            {
                item.SyntaxOk = true;
                item.SyntaxError = "";
                return true;
            }
            var (ok, err) = _validator(item.ProposedPythonBody);
            item.SyntaxOk = ok;
            item.SyntaxError = err;
            return ok;
        }

        private void TestCurrentItem()
        {
            if (_currentItem == null || _tester == null) return;
            if (string.IsNullOrWhiteSpace(_currentItem.ProposedPythonBody))
            {
                _lblSyntaxStatus.Text = "Nothing to test (empty body).";
                _lblSyntaxStatus.ForeColor = Color.DimGray;
                return;
            }
            var (ok, summary) = _tester(_currentItem);
            _lblSyntaxStatus.Text = summary;
            _lblSyntaxStatus.ForeColor = ok ? Color.DarkGreen : Color.Firebrick;
        }

        private void ValidateCurrentItem()
        {
            if (_currentItem == null) return;
            if (string.IsNullOrWhiteSpace(_currentItem.ProposedPythonBody))
            {
                _lblSyntaxStatus.Text = "Nothing to validate (empty body).";
                _lblSyntaxStatus.ForeColor = Color.DimGray;
                return;
            }
            if (ValidateItem(_currentItem))
            {
                _lblSyntaxStatus.Text = "[OK] Python syntax valid (ast.parse).";
                _lblSyntaxStatus.ForeColor = Color.DarkGreen;
            }
            else
            {
                _lblSyntaxStatus.Text = "[ERROR] " + _currentItem.SyntaxError;
                _lblSyntaxStatus.ForeColor = Color.Firebrick;
            }
        }

        private void SaveAsTempFile()
        {
            using var sfd = new SaveFileDialog
            {
                Title = T("RoleTemp.SaveTempTitle", "Save Temporary Conversion Review Script"),
                Filter = "Python files (*.py)|*.py|All files (*.*)|*.*",
                FileName = $"role_convert_temp_{DateTime.Now:yyyyMMdd_HHmmss}.py",
            };
            if (!string.IsNullOrWhiteSpace(_defaultTempDir) && Directory.Exists(_defaultTempDir))
                sfd.InitialDirectory = _defaultTempDir;

            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllText(sfd.FileName, BuildTempPyFileText(_items), new UTF8Encoding(false));
            _lblSyntaxStatus.Text = $"Saved temp preview file: {Path.GetFileName(sfd.FileName)}";
            _lblSyntaxStatus.ForeColor = Color.DarkGreen;
        }

        private void ApplyCheckedAndClose()
        {
            var chosen = GetCheckedItems();
            if (chosen.Count == 0)
            {
                MessageBox.Show(this,
                    T("RoleTemp.MsgNothingChecked", "No valid items are checked for applying."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            foreach (var item in chosen)
            {
                if (!ValidateItem(item))
                {
                    MessageBox.Show(this,
                        $"Syntax error in {item.Layer}.{item.Func}:\n{item.SyntaxError}",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }

            SelectedResults = chosen;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void UpdateSummaryAndButtons()
        {
            int ready = _items.Count(x => !string.IsNullOrWhiteSpace(x.ProposedPythonBody) && x.CStatus == "c_implemented");
            int cStub = _items.Count(x => x.CStatus == "c_stub");
            int missing = _items.Count(x => x.CStatus == "missing_in_c");
            int prot = _items.Count(x => x.Protected);
            int chk = GetCheckedItems().Count;

            _lblSummary.Text = $"Converted: {ready}  |  C Stubs (skip): {cStub}  |  Missing in C: {missing}  |  Py Protected: {prot}  |  Checked: {chk}";
            _btnApplyChecked.Text = string.Format(T("RoleTemp.BtnApplyCheckedFmt", "Apply Checked ({0})"), chk);
            _btnApplyChecked.Enabled = chk > 0;
        }
    }
}
