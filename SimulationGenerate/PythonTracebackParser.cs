using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    public sealed class PythonTracebackFrame
    {
        public string FilePath { get; init; } = "";
        public string FileName => string.IsNullOrEmpty(FilePath) ? "" : Path.GetFileName(FilePath);
        public int LineNumber { get; init; }
        public string FunctionName { get; init; } = "";
    }

    public sealed class PythonErrorInfo
    {
        public int ExitCode { get; init; }
        public string ExceptionType { get; init; } = "";
        public string ExceptionMessage { get; init; } = "";
        public string FilePath { get; init; } = "";
        public string FileName => string.IsNullOrEmpty(FilePath) ? "" : Path.GetFileName(FilePath);
        public int LineNumber { get; init; }
        public string FunctionName { get; init; } = "";
        public List<PythonTracebackFrame> Frames { get; init; } = new List<PythonTracebackFrame>();
        public string RawStderr { get; init; } = "";

        public string Hint
        {
            get
            {
                if (string.Equals(ExceptionType, "KeyError", StringComparison.Ordinal) &&
                    (RawStderr.Contains("outputs[src_port]", StringComparison.Ordinal) ||
                     RawStderr.Contains("inputs[dst_port]", StringComparison.Ordinal)))
                {
                    return $"ヒント: ポート {ExceptionMessage} がコンポーネント/サブシステム側に見つかりません。" +
                           "サブシステムを再保存・再エクスポートした後にポート名が変わった可能性があります。メインキャンバスの接続線またはサブシステムのポート定義を確認してください。";
                }
                return "";
            }
        }

        public string Summary
        {
            get
            {
                string err = !string.IsNullOrEmpty(ExceptionType)
                    ? (string.IsNullOrEmpty(ExceptionMessage) ? ExceptionType : $"{ExceptionType}: {ExceptionMessage}")
                    : (!string.IsNullOrEmpty(ExceptionMessage) ? ExceptionMessage : $"Exited with code {ExitCode}");

                if (!string.IsNullOrEmpty(FileName) && LineNumber > 0)
                {
                    string fn = string.IsNullOrEmpty(FunctionName) ? "" : $" ({FunctionName})";
                    return $"{err} — {FileName}:{LineNumber}{fn}";
                }
                return err;
            }
        }
    }

    /// <summary>
    /// Parses Python stderr tracebacks (runtime exceptions, SyntaxError, generic errors)
    /// into structured file/line/function/exception information.
    /// </summary>
    public static class PythonTracebackParser
    {
        private static readonly Regex FrameRegex = new Regex(
            @"^\s*File\s+""(?<file>[^""]+)"",\s*line\s+(?<line>\d+)(?:,\s*in\s+(?<func>.+))?$",
            RegexOptions.Compiled);

        private static readonly Regex ExceptionRegex = new Regex(
            @"^(?<type>[A-Za-z_][A-Za-z0-9_\.]*(?:Error|Exception|Warning|Interrupt|Exit))(?::\s*(?<msg>.*))?$",
            RegexOptions.Compiled);

        public static PythonErrorInfo Parse(string stderr, int exitCode)
        {
            string raw = stderr ?? "";
            var lines = raw.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');

            var frames = new List<PythonTracebackFrame>();
            foreach (var rawLine in lines)
            {
                var m = FrameRegex.Match(rawLine);
                if (m.Success)
                {
                    int.TryParse(m.Groups["line"].Value, out int lineNum);
                    frames.Add(new PythonTracebackFrame
                    {
                        FilePath = m.Groups["file"].Value.Trim(),
                        LineNumber = lineNum,
                        FunctionName = m.Groups["func"].Success ? m.Groups["func"].Value.Trim() : "",
                    });
                }
            }

            string exType = "";
            string exMsg = "";
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string trimmed = lines[i].Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;

                var em = ExceptionRegex.Match(trimmed);
                if (em.Success)
                {
                    exType = em.Groups["type"].Value.Trim();
                    exMsg = em.Groups["msg"].Success ? em.Groups["msg"].Value.Trim() : "";
                    break;
                }
                if (string.IsNullOrEmpty(exMsg))
                {
                    exMsg = trimmed;
                }
            }

            var lastFrame = frames.LastOrDefault();
            return new PythonErrorInfo
            {
                ExitCode = exitCode,
                ExceptionType = exType,
                ExceptionMessage = exMsg,
                FilePath = lastFrame?.FilePath ?? "",
                LineNumber = lastFrame?.LineNumber ?? 0,
                FunctionName = lastFrame?.FunctionName ?? "",
                Frames = frames,
                RawStderr = raw,
            };
        }
    }

    /// <summary>
    /// Dialog displaying parsed Python simulation failure location, call stack, and full traceback.
    /// </summary>
    public sealed class SimulationErrorDialog : Form
    {
        public SimulationErrorDialog(PythonErrorInfo info)
        {
            Text = $"Simulation Failed (Exit Code {info.ExitCode})";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(800, 520);
            MinimumSize = new Size(620, 380);
            FormBorderStyle = FormBorderStyle.Sizable;
            ShowInTaskbar = false;

            var lblSummary = new Label
            {
                Dock = DockStyle.Top,
                Height = string.IsNullOrEmpty(info.Hint) ? 52 : 84,
                Padding = new Padding(12, 10, 12, 6),
                BackColor = Color.FromArgb(255, 240, 240),
                ForeColor = Color.FromArgb(160, 20, 20),
                Font = new Font(Font.FontFamily, 9.5f, FontStyle.Bold),
                Text = string.IsNullOrEmpty(info.Hint)
                    ? info.Summary
                    : info.Summary + Environment.NewLine + info.Hint,
            };

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterDistance = 150,
            };

            var lvFrames = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
            };
            lvFrames.Columns.Add("File", 260);
            lvFrames.Columns.Add("Line", 65);
            lvFrames.Columns.Add("Function", 160);
            lvFrames.Columns.Add("Full Path", 280);

            foreach (var f in info.Frames)
            {
                var item = new ListViewItem(f.FileName);
                item.SubItems.Add(f.LineNumber > 0 ? f.LineNumber.ToString() : "");
                item.SubItems.Add(f.FunctionName);
                item.SubItems.Add(f.FilePath);
                lvFrames.Items.Add(item);
            }

            var txtRaw = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font("Consolas", 9.5f),
                Text = string.IsNullOrWhiteSpace(info.RawStderr)
                    ? $"(No stderr output — process exited with code {info.ExitCode})"
                    : info.RawStderr,
            };

            split.Panel1.Controls.Add(lvFrames);
            split.Panel2.Controls.Add(txtRaw);

            var btnPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(10, 8, 10, 8),
            };

            var btnClose = new Button
            {
                Text = "Close",
                DialogResult = DialogResult.OK,
                Width = 100,
                Height = 28,
            };
            var btnCopy = new Button
            {
                Text = "Copy Error",
                Width = 110,
                Height = 28,
            };
            btnCopy.Click += (_, __) =>
            {
                try { Clipboard.SetText(info.Summary + Environment.NewLine + Environment.NewLine + info.RawStderr); } catch { }
            };

            btnPanel.Controls.Add(btnClose);
            btnPanel.Controls.Add(btnCopy);

            Controls.Add(split);
            Controls.Add(btnPanel);
            Controls.Add(lblSummary);

            AcceptButton = btnClose;
            CancelButton = btnClose;
        }
    }
}
