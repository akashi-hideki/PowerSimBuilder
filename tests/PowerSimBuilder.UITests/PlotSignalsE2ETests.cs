using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.UIA3;
using Xunit;
using Xunit.Abstractions;

namespace PowerSimBuilder.UITests;

[Collection("GuiE2ESerial")]
public sealed class PlotSignalsE2ETests
{
    private readonly ITestOutputHelper _out;

    public PlotSignalsE2ETests(ITestOutputHelper output) => _out = output;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static List<(IntPtr hwnd, string title)> GetVisibleWindows(int pid)
    {
        var list = new List<(IntPtr, string)>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var wp);
            if (wp != (uint)pid || !IsWindowVisible(h)) return true;
            var sb = new StringBuilder(512);
            GetWindowText(h, sb, sb.Capacity);
            var t = sb.ToString();
            if (!string.IsNullOrWhiteSpace(t) &&
                !t.Contains("GDI+", StringComparison.Ordinal) &&
                !t.Contains("IME", StringComparison.Ordinal) &&
                !t.Contains("BroadcastEvent", StringComparison.Ordinal) &&
                !t.Contains(".NET-", StringComparison.Ordinal))
            {
                list.Add((h, t));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static AutomationElement? WaitForDescendantInAnyWindow(
        UIA3Automation automation,
        int pid,
        string automationId,
        int seconds,
        out AutomationElement? hostWindow)
    {
        hostWindow = null;
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            foreach (var (hwnd, _) in GetVisibleWindows(pid))
            {
                try
                {
                    var win = automation.FromHandle(hwnd);
                    if (win == null) continue;
                    var el = win.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
                    if (el != null)
                    {
                        AutomationElement? cur = el;
                        while (cur != null)
                        {
                            if (cur.Properties.ControlType.TryGetValue(out var ct) && ct == ControlType.Window)
                            {
                                hostWindow = cur;
                                break;
                            }
                            cur = cur.Parent;
                        }
                        hostWindow ??= win;
                        return el;
                    }
                }
                catch { }
            }
            Thread.Sleep(200);
        }
        return null;
    }

    private static AutomationElement? FindByTextOrId(AutomationElement root, params string[] keys)
    {
        foreach (var k in keys)
        {
            var el = Retry.WhileNull(
                () => root.FindFirstDescendant(cf => cf.ByAutomationId(k))
                   ?? root.FindFirstDescendant(cf => cf.ByName(k)),
                TimeSpan.FromSeconds(2)).Result;
            if (el != null) return el;
        }
        return null;
    }

    [Fact(DisplayName = "E2E: Plot Signals changes inside Create Simulation persist across OK, reopen, Save, and Create Simulation reopen")]
    public void PlotSignals_ChangesPersist_AcrossReopenAndSave()
    {
        var srcProj = Path.Combine(TestPaths.ProjectRoot, "examples", "demos", "oven_control_statable.psbproj");
        Assert.True(File.Exists(srcProj), $"Missing fixture: {srcProj}");

        var tempRoot = Path.Combine(Path.GetTempPath(), "psb_plotsig_e2e_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(tempRoot);
        var projPath = Path.Combine(tempRoot, "oven_plot_e2e.psbproj");
        File.Copy(srcProj, projPath, true);

        using var app = FlaUI.Core.Application.Launch(new ProcessStartInfo(
            TestPaths.AppExePath,
            "--test-project \"" + projPath + "\"")
        {
            WorkingDirectory = TestPaths.ProjectRoot,
        });

        try
        {
            using var automation = new UIA3Automation();
            var main = Retry.WhileNull(
                () => app.GetMainWindow(automation, TimeSpan.FromSeconds(5)),
                TimeSpan.FromSeconds(20)).Result;
            Assert.NotNull(main);
            var mainWin = main!;
            Thread.Sleep(1500);

            // 1. Open Create Simulation (PythonEditorForm)
            var createBtn = FindByTextOrId(mainWin, "Create Simulation", "シミュレーション作成", "runButton");
            Assert.NotNull(createBtn);
            mainWin.SetForeground();
            Thread.Sleep(200);
            createBtn!.AsButton().Click();

            var btnPlotSignals = WaitForDescendantInAnyWindow(automation, app.ProcessId, "btnPlotSignals", 15, out var editorWin);
            Assert.NotNull(btnPlotSignals);
            Assert.NotNull(editorWin);
            _out.WriteLine($"Editor window: '{editorWin!.Name}', btnPlotSignals bounds={btnPlotSignals!.BoundingRectangle}");

            // Dump initial text in editor or find Plot Signals button and click it
            editorWin.AsWindow().SetForeground();
            Thread.Sleep(250);
            var ptPlot = btnPlotSignals.GetClickablePoint();
            Mouse.Click(ptPlot);

            var btnOk = WaitForDescendantInAnyWindow(automation, app.ProcessId, "btnPlotSignalsOk", 10, out var plotWin);
            Assert.NotNull(btnOk);
            Assert.NotNull(plotWin);
            _out.WriteLine($"PlotSignals window: '{plotWin!.Name}'");
            var plotRect = plotWin.BoundingRectangle;
            var okRect = btnOk!.BoundingRectangle;
            var btnCancel = plotWin.FindFirstDescendant(cf => cf.ByAutomationId("btnPlotSignalsCancel"));
            Assert.NotNull(btnCancel);
            var cancelRect = btnCancel!.BoundingRectangle;
            _out.WriteLine($"PlotSignals bounds={plotRect}, btnOk bounds={okRect}, btnCancel bounds={cancelRect}");
            Assert.True(plotRect.Contains(okRect), $"OK button {okRect} is outside PlotSignalsForm {plotRect}!");
            Assert.True(plotRect.Contains(cancelRect), $"Cancel button {cancelRect} is outside PlotSignalsForm {plotRect}!");

            var grid = plotWin.FindFirstDescendant(cf => cf.ByAutomationId("gridSignals"));
            Assert.NotNull(grid);

            // Print all labels/texts in PlotSignalsForm to find summary before edit
            string ReadSummary(AutomationElement win)
            {
                var texts = win.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                    .Select(t => t.Name ?? "")
                    .Where(s => s.Contains("/") || s.Contains("Selected") || s.Contains("選択") || s.Contains("graph"))
                    .ToList();
                return string.Join(" | ", texts);
            }

            string beforeSummary = ReadSummary(plotWin);
            _out.WriteLine($"Summary BEFORE change: {beforeSummary}");

            // Safely inspect DataGridView descendants & find row 0 checkbox cell
            Rectangle firstRowRect = Rectangle.Empty;
            var allGridDesc = grid!.FindAllDescendants();
            for (int i = 0; i < Math.Min(35, allGridDesc.Length); i++)
            {
                var d = allGridDesc[i];
                string ctStr = d.Properties.ControlType.TryGetValue(out var ct) ? ct.ToString() : "?";
                string idStr = d.Properties.AutomationId.TryGetValue(out var aid) ? (aid ?? "") : "";
                string nameStr = d.Properties.Name.TryGetValue(out var nm) ? (nm ?? "") : "";
                Rectangle rect = d.Properties.BoundingRectangle.TryGetValue(out var r) ? r : Rectangle.Empty;
                _out.WriteLine($"  gridDesc[{i}]: type={ctStr} id='{idStr}' name='{nameStr}' rect={rect}");
                if (firstRowRect.IsEmpty && ctStr == "DataItem" && rect.Height > 12 && rect.Height < 40)
                {
                    firstRowRect = rect;
                }
            }
            if (firstRowRect.IsEmpty)
            {
                var gr = grid.BoundingRectangle;
                firstRowRect = new Rectangle(gr.Left, gr.Top + 26, gr.Width, 22);
            }
            // RowHeadersVisible=false, colEnabled Width=56 -> click at Left+28
            var checkPt = new Point(
                grid.BoundingRectangle.Left + 28,
                firstRowRect.Top + (firstRowRect.Height / 2));
            _out.WriteLine($"Clicking checkbox at {checkPt} (firstRowRect={firstRowRect})");
            plotWin.AsWindow().SetForeground();
            Thread.Sleep(150);
            Mouse.Click(checkPt);
            Thread.Sleep(300);

            string afterToggleSummary = ReadSummary(plotWin);
            _out.WriteLine($"Summary AFTER click row 0 checkbox: {afterToggleSummary}");

            // Also click OK button and ASSERT dialog #1 actually closes
            plotWin.AsWindow().SetForeground();
            Thread.Sleep(150);
            var okPt = btnOk!.GetClickablePoint();
            _out.WriteLine($"Clicking OK1 at {okPt}");
            Mouse.Click(okPt);
            Retry.WhileTrue(
                () => GetVisibleWindows(app.ProcessId).Any(w => w.title.Contains("Plot Signals", StringComparison.OrdinalIgnoreCase)),
                TimeSpan.FromSeconds(5));
            var winsAfterOk1 = GetVisibleWindows(app.ProcessId);
            _out.WriteLine($"After OK1, visible windows: {string.Join(", ", winsAfterOk1.Select(w => w.title))}");
            Assert.DoesNotContain(winsAfterOk1, w => w.title.Contains("Plot Signals", StringComparison.OrdinalIgnoreCase));

            // Reopen Plot Signals... from PythonEditorForm WITHOUT closing editor
            var btnPlotSignals2 = Retry.WhileNull(
                () => editorWin.FindFirstDescendant(cf => cf.ByAutomationId("btnPlotSignals")),
                TimeSpan.FromSeconds(5)).Result;
            Assert.NotNull(btnPlotSignals2);
            editorWin.AsWindow().SetForeground();
            Thread.Sleep(200);
            Mouse.Click(btnPlotSignals2!.GetClickablePoint());

            var btnOk2 = WaitForDescendantInAnyWindow(automation, app.ProcessId, "btnPlotSignalsOk", 10, out var plotWin2);
            Assert.NotNull(btnOk2);
            Assert.NotNull(plotWin2);
            string reopenSummary = ReadSummary(plotWin2!);
            _out.WriteLine($"Summary AFTER OK + REOPEN: {reopenSummary}");

            Assert.NotEqual(beforeSummary, afterToggleSummary);
            Assert.Equal(afterToggleSummary, reopenSummary);

            // Click OK button on dialog #2 and ASSERT it closes
            plotWin2!.AsWindow().SetForeground();
            Thread.Sleep(200);
            Mouse.Click(btnOk2!.GetClickablePoint());
            Retry.WhileTrue(
                () => GetVisibleWindows(app.ProcessId).Any(w => w.title.Contains("Plot Signals", StringComparison.OrdinalIgnoreCase)),
                TimeSpan.FromSeconds(5));
            var winsAfterOk2 = GetVisibleWindows(app.ProcessId);
            _out.WriteLine($"After clicking OK2, visible windows: {string.Join(", ", winsAfterOk2.Select(w => w.title))}");
            Assert.DoesNotContain(winsAfterOk2, w => w.title.Contains("Plot Signals", StringComparison.OrdinalIgnoreCase));

            // Click Save in PythonEditorForm (closes editorWin), then reopen Create Simulation
            var btnSave = Retry.WhileNull(
                () => editorWin.FindFirstDescendant(cf => cf.ByAutomationId("btnSave")),
                TimeSpan.FromSeconds(5)).Result;
            Assert.NotNull(btnSave);
            editorWin.AsWindow().SetForeground();
            Thread.Sleep(200);
            Mouse.Click(btnSave!.GetClickablePoint());
            Retry.WhileTrue(
                () => GetVisibleWindows(app.ProcessId).Any(w => w.title.Contains("Python Code Editor", StringComparison.OrdinalIgnoreCase)),
                TimeSpan.FromSeconds(5));
            var winsAfterSave = GetVisibleWindows(app.ProcessId);
            _out.WriteLine($"After Save, visible windows: {string.Join(", ", winsAfterSave.Select(w => w.title))}");
            Assert.DoesNotContain(winsAfterSave, w => w.title.Contains("Python Code Editor", StringComparison.OrdinalIgnoreCase));

            // Verify generated demo_main.py on disk was actually updated with 2 enabled signals (out of 16)
            var mainPyPath = Path.Combine(tempRoot, "oven_plot_e2e", "generated", "demo_main.py");
            Assert.True(File.Exists(mainPyPath), $"Expected demo_main.py at {mainPyPath}");
            var mainPyText = File.ReadAllText(mainPyPath);
            int enabledInScript = System.Text.RegularExpressions.Regex.Matches(mainPyText, @"'enabled'\s*:\s*True").Count;
            int totalInScript = System.Text.RegularExpressions.Regex.Matches(mainPyText, @"'enabled'\s*:\s*(?:True|False)").Count;
            _out.WriteLine($"On-disk demo_main.py plot signals: enabled={enabledInScript}, total={totalInScript}");
            Assert.Equal(2, enabledInScript);
            Assert.Equal(16, totalInScript);

            mainWin.SetForeground();
            Thread.Sleep(200);
            createBtn.AsButton().Click();
            Thread.Sleep(600);

            var btnPlotSignals3 = WaitForDescendantInAnyWindow(automation, app.ProcessId, "btnPlotSignals", 10, out var editorWin3);
            Assert.NotNull(btnPlotSignals3);
            editorWin3!.AsWindow().SetForeground();
            Thread.Sleep(200);
            Mouse.Click(btnPlotSignals3!.GetClickablePoint());

            var btnOk3 = WaitForDescendantInAnyWindow(automation, app.ProcessId, "btnPlotSignalsOk", 10, out var plotWin3);
            Assert.NotNull(btnOk3);
            string afterReopenSimSummary = ReadSummary(plotWin3!);
            _out.WriteLine($"Summary AFTER CLOSE+REOPEN Create Simulation: {afterReopenSimSummary}");
            Assert.Equal(afterToggleSummary, afterReopenSimSummary);

            // Verify Layout ComboBox (cmbPlotLayout) -> switch to "stacked", verify live summary + OK -> demo_main.py persistence
            var cmbLayout3 = plotWin3!.FindFirstDescendant(cf => cf.ByAutomationId("cmbPlotLayout"));
            Assert.NotNull(cmbLayout3);
            plotWin3.AsWindow().SetForeground();
            Thread.Sleep(100);
            cmbLayout3!.Focus();
            Thread.Sleep(100);
            Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.DOWN);
            Thread.Sleep(250);
            string stackedSummary = ReadSummary(plotWin3);
            _out.WriteLine($"Summary AFTER switching layout to stacked: {stackedSummary}");
            Assert.Contains("stacked", stackedSummary, StringComparison.OrdinalIgnoreCase);

            plotWin3.AsWindow().SetForeground();
            Thread.Sleep(150);
            _out.WriteLine($"plotWin3 rect={plotWin3.BoundingRectangle}, btnOk3 rect={btnOk3!.BoundingRectangle}");
            Mouse.Click(btnOk3!.GetClickablePoint());
            Retry.WhileTrue(
                () => GetVisibleWindows(app.ProcessId).Any(w => w.title.Contains("Plot Signals", StringComparison.OrdinalIgnoreCase)),
                TimeSpan.FromSeconds(5));
            var winsAfterOk3 = GetVisibleWindows(app.ProcessId);
            _out.WriteLine($"After OK3, visible windows: {string.Join(", ", winsAfterOk3.Select(w => w.title))}");
            Assert.DoesNotContain(winsAfterOk3, w => w.title.Contains("Plot Signals", StringComparison.OrdinalIgnoreCase));

            var lblStatusEl = editorWin3!.FindFirstDescendant(cf => cf.ByAutomationId("lblStatus"));
            var statusTxt = lblStatusEl?.Name ?? "(null)";
            var updatedPyText = File.ReadAllText(mainPyPath);
            int gsIdx = updatedPyText.IndexOf("'global_settings':", StringComparison.Ordinal);
            _out.WriteLine($"Editor3 title='{editorWin3.Name}', lblStatus='{statusTxt}' | global_settings snippet:\n{(gsIdx >= 0 ? updatedPyText.Substring(gsIdx, Math.Min(700, updatedPyText.Length - gsIdx)) : "NOT FOUND")}");
            Assert.Contains("'layout': 'stacked'", updatedPyText);

            // Reopen Plot Signals... again and confirm layout stays "stacked"
            editorWin3.AsWindow().SetForeground();
            Thread.Sleep(200);
            Mouse.Click(btnPlotSignals3.GetClickablePoint());
            var btnOk4 = WaitForDescendantInAnyWindow(automation, app.ProcessId, "btnPlotSignalsOk", 10, out var plotWin4);
            Assert.NotNull(btnOk4);
            Assert.Contains("stacked", ReadSummary(plotWin4!), StringComparison.OrdinalIgnoreCase);
            plotWin4!.AsWindow().SetForeground();
            Mouse.Click(btnOk4!.GetClickablePoint());
        }
        finally
        {
            try { if (!app.HasExited) app.Kill(); } catch { }
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }
}
