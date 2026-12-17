// tests/PowerSimBuilder.UITests/ManualScreenshotTests.cs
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
using FlaUI.Core.Tools;
using FlaUI.UIA3;
using Xunit;
using Xunit.Abstractions;

namespace PowerSimBuilder.UITests;

/// <summary>
/// Captures operation-manual screenshots for the Subsystem registration,
/// port interface editing, library management, and canvas placement workflows.
///
/// Outputs timestamped PNGs into Screenshots/, and (if PSB_MANUAL_SCREENSHOT_DIR
/// is set) also exports fixed filenames without timestamps for documentation.
/// </summary>
[Trait("Category", "Screenshot")]
[Trait("Category", "Manual")]
[Collection("GuiE2ESerial")]
public sealed class ManualScreenshotTests
{
    private readonly ITestOutputHelper _out;

    public ManualScreenshotTests(ITestOutputHelper output) => _out = output;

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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static void ClickButtonNonBlocking(AutomationElement btn)
    {
        var hwnd = IntPtr.Zero;
        try { hwnd = btn.Properties.NativeWindowHandle.ValueOrDefault; } catch { }
        if (hwnd != IntPtr.Zero)
        {
            PostMessage(hwnd, 0x00F5 /* BM_CLICK */, IntPtr.Zero, IntPtr.Zero);
            return;
        }
        _ = Task.Run(() => { try { btn.AsButton().Click(); } catch { } });
    }

    private static IntPtr FindDialog32770(int pid, int seconds = 12)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var wp);
                if (wp != (uint)pid || !IsWindowVisible(h)) return true;
                var cls = new StringBuilder(64);
                GetClassName(h, cls, cls.Capacity);
                if (cls.ToString() == "#32770")
                {
                    found = h;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            if (found != IntPtr.Zero) return found;
            Thread.Sleep(200);
        }
        throw new TimeoutException($"#32770 file dialog not found for pid {pid}");
    }

    private void VerifyAndExportImage(string savedPath, string fixedName)
    {
        Assert.True(File.Exists(savedPath), $"Screenshot file missing: {savedPath}");
        var info = new FileInfo(savedPath);
        Assert.True(info.Length > 10_000, $"Screenshot unexpectedly small ({info.Length} bytes): {savedPath}");

        using (var bmp = new Bitmap(savedPath))
        {
            Assert.True(bmp.Width >= 400 && bmp.Height >= 200,
                $"Unexpected dimensions {bmp.Width}x{bmp.Height} for {savedPath}");

            var distinct = new HashSet<int>();
            int stepX = Math.Max(1, bmp.Width / 96);
            int stepY = Math.Max(1, bmp.Height / 96);
            for (int y = 0; y < bmp.Height && distinct.Count < 8; y += stepY)
            {
                for (int x = 0; x < bmp.Width && distinct.Count < 8; x += stepX)
                {
                    distinct.Add(bmp.GetPixel(x, y).ToArgb());
                }
            }
            Assert.True(distinct.Count >= 3,
                $"Captured image appears blank/solid ({distinct.Count} sampled colors): {savedPath}");
        }

        var manualDir = Environment.GetEnvironmentVariable("PSB_MANUAL_SCREENSHOT_DIR");
        if (!string.IsNullOrWhiteSpace(manualDir))
        {
            Directory.CreateDirectory(manualDir);
            var exportPath = Path.Combine(manualDir, $"{fixedName}.png");
            File.Copy(savedPath, exportPath, overwrite: true);
            _out.WriteLine($"Exported manual image: {exportPath}");
        }

        _out.WriteLine($"Captured manual screenshot: {savedPath}");
    }

    private static IntPtr FindTopLevelWindow(int pid, string[] titleFragments, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var wp);
                if (wp != (uint)pid || !IsWindowVisible(h)) return true;
                var sb = new StringBuilder(512);
                GetWindowText(h, sb, sb.Capacity);
                var title = sb.ToString();
                if (string.IsNullOrWhiteSpace(title)) return true;
                foreach (var frag in titleFragments)
                {
                    if (title.Contains(frag, StringComparison.OrdinalIgnoreCase))
                    {
                        found = h;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);

            if (found != IntPtr.Zero) return found;
            Thread.Sleep(200);
        }
        throw new TimeoutException(
            $"Window matching [{string.Join(", ", titleFragments)}] not found for pid {pid}");
    }

    private static IntPtr FindFirstNonMainVisibleWindow(int pid, IntPtr mainHwnd, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var wp);
                if (wp != (uint)pid || !IsWindowVisible(h) || h == mainHwnd) return true;
                var sb = new StringBuilder(512);
                GetWindowText(h, sb, sb.Capacity);
                var t = sb.ToString();
                if (string.IsNullOrWhiteSpace(t)) return true;
                if (t.Contains("GDI+") || t.Contains("IME") || t.Contains("BroadcastEvent") || t.Contains(".NET-"))
                    return true;
                found = h;
                return false;
            }, IntPtr.Zero);

            if (found != IntPtr.Zero) return found;
            Thread.Sleep(200);
        }
        return IntPtr.Zero;
    }

    private static void SetTextSafe(AutomationElement el, string value)
    {
        var tb = el.AsTextBox();
        tb.Focus();
        Thread.Sleep(80);
        tb.Text = value;
        Thread.Sleep(80);
        if (tb.Text != value)
        {
            tb.Patterns.Value.PatternOrDefault?.SetValue(value);
            Thread.Sleep(80);
        }
    }

    private static AutomationElement? FindButtonByAnyName(AutomationElement root, params string[] names)
    {
        foreach (var label in names)
        {
            var btn = Retry.WhileNull(
                () => root.FindFirstDescendant(cf => cf.ByName(label)),
                TimeSpan.FromSeconds(2)).Result;
            if (btn != null) return btn;
        }
        return null;
    }

    private string CaptureAndVerify(Window window, string fixedName, bool maximize = false)
    {
        var savedPath = ScreenshotHelper.CaptureWindow(window, fixedName, maximize);
        VerifyAndExportImage(savedPath, fixedName);
        return savedPath;
    }

    private static List<AutomationElement> GetEditsTopToBottom(AutomationElement container)
    {
        return container.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit))
            .OrderBy(e => e.BoundingRectangle.Top)
            .ThenBy(e => e.BoundingRectangle.Left)
            .ToList();
    }

    private static IntPtr OpenToolbarModal(
        int pid,
        IntPtr mainHwnd,
        Window main,
        string buttonAutomationName,
        string[] expectedTitles)
    {
        var btn = Retry.WhileNull(
            () => main.FindFirstDescendant(cf => cf.ByName(buttonAutomationName)),
            TimeSpan.FromSeconds(15)).Result;
        Assert.NotNull(btn);

        main.SetForeground();
        main.Focus();
        Thread.Sleep(250);

        btn!.AsButton().Click();
        Thread.Sleep(700);

        IntPtr dlgHwnd = IntPtr.Zero;
        try { dlgHwnd = FindTopLevelWindow(pid, expectedTitles, seconds: 6); }
        catch (TimeoutException) { }

        if (dlgHwnd == IntPtr.Zero)
            dlgHwnd = FindFirstNonMainVisibleWindow(pid, mainHwnd, seconds: 4);

        if (dlgHwnd == IntPtr.Zero)
        {
            _ = Task.Run(() => { try { btn.Patterns.Invoke.Pattern.Invoke(); } catch { } });
            Thread.Sleep(700);
            dlgHwnd = FindTopLevelWindow(pid, expectedTitles, seconds: 15);
        }

        SetForegroundWindow(dlgHwnd);
        Thread.Sleep(300);
        return dlgHwnd;
    }

    [Fact(DisplayName = "Manual Screenshots 04-06: PID canvas + Register Subsystem dialog (initial & filled)")]
    public void Capture_04_05_06_CanvasAndRegisterDialog()
    {
        var demoPath = Path.Combine(TestPaths.ProjectRoot, "examples", "demos", "pid_closed_loop.psbproj");
        Assert.True(File.Exists(demoPath), $"Demo project not found: {demoPath}");

        using var app = FlaUI.Core.Application.Launch(new ProcessStartInfo(
            TestPaths.AppExePath,
            "--test-project \"" + demoPath + "\"")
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

            // 04: PID closed-loop demo project on canvas with toolbar & palette visible
            CaptureAndVerify(mainWin, "04_manual_pid_canvas", maximize: true);

            var mainHwnd = mainWin.Properties.NativeWindowHandle.ValueOrDefault;
            var dlgHwnd = OpenToolbarModal(
                app.ProcessId,
                mainHwnd,
                mainWin,
                "subsystemRegisterButton",
                new[] { "Register as Subsystem", "サブシステムとして登録", "注册为子系统" });

            var dlgEl = automation.FromHandle(dlgHwnd);
            Assert.NotNull(dlgEl);
            var dlgWin = dlgEl!.AsWindow();

            // 05: Initial Register Subsystem dialog (boundary ports grid)
            CaptureAndVerify(dlgWin, "05_manual_register_dialog", maximize: false);

            // Fill Name, Description, Note, and shorten boundary port names
            var edits = GetEditsTopToBottom(dlgEl!);
            Assert.True(edits.Count >= 2, $"Expected >=2 Edit fields, found {edits.Count}");
            SetTextSafe(edits[0], "PidSpeedLoop");
            SetTextSafe(edits[1], "Closed-loop PID controller with FirstOrderLag plant");
            if (edits.Count >= 4)
            {
                SetTextSafe(edits[3], "Initial version for manual");
            }

            var shortenBtn = FindButtonByAnyName(dlgEl!, "Shorten Names", "简化端口名");
            if (shortenBtn != null)
            {
                shortenBtn.AsButton().Click();
                Thread.Sleep(300);
            }

            // 06: Filled Register Subsystem dialog ready to submit
            CaptureAndVerify(dlgWin, "06_manual_register_filled", maximize: false);
        }
        finally
        {
            try { if (!app.HasExited) app.Kill(); } catch { }
        }
    }

    [Fact(DisplayName = "Manual Screenshots 07-09: Registered palette, Subsystem Library & canvas placement")]
    public void Capture_07_08_09_LibraryAndPlacement()
    {
        var demoPath = Path.Combine(TestPaths.ProjectRoot, "examples", "demos", "pid_closed_loop.psbproj");
        Assert.True(File.Exists(demoPath), $"Demo project not found: {demoPath}");

        const string manualSubName = "ManualPidLoopDemo";
        var subDir = Path.Combine(TestPaths.ProjectRoot, "user_components", manualSubName);
        bool preExisted = Directory.Exists(subDir);

        FlaUI.Core.Application? app = null;
        try
        {
            app = FlaUI.Core.Application.Launch(new ProcessStartInfo(
                TestPaths.AppExePath,
                "--test-project \"" + demoPath + "\"")
            {
                WorkingDirectory = TestPaths.ProjectRoot,
            });

            using var automation = new UIA3Automation();
            var main = Retry.WhileNull(
                () => app.GetMainWindow(automation, TimeSpan.FromSeconds(5)),
                TimeSpan.FromSeconds(20)).Result;
            Assert.NotNull(main);
            var mainWin = main!;
            Thread.Sleep(1200);

            var mainHwnd = mainWin.Properties.NativeWindowHandle.ValueOrDefault;
            var dlgHwnd = OpenToolbarModal(
                app.ProcessId,
                mainHwnd,
                mainWin,
                "subsystemRegisterButton",
                new[] { "Register as Subsystem", "サブシステムとして登録", "注册为子系统" });

            var dlgEl = automation.FromHandle(dlgHwnd);
            Assert.NotNull(dlgEl);

            var edits = GetEditsTopToBottom(dlgEl!);
            Assert.True(edits.Count >= 2);
            SetTextSafe(edits[0], manualSubName);
            SetTextSafe(edits[1], "Reusable PID velocity control loop");

            var shortenBtn = FindButtonByAnyName(dlgEl!, "Shorten Names", "简化端口名");
            if (shortenBtn != null)
            {
                shortenBtn.AsButton().Click();
                Thread.Sleep(250);
            }

            var registerBtn = FindButtonByAnyName(dlgEl!, "Register", "登録", "注册", "OK");
            Assert.NotNull(registerBtn);
            SetForegroundWindow(dlgHwnd);
            Thread.Sleep(150);

            _ = Task.Run(() =>
            {
                try { registerBtn!.Patterns.Invoke.Pattern.Invoke(); } catch { }
            });

            // Handle optional Overwrite confirm or Success/Error dialogs
            IntPtr msgHwnd = IntPtr.Zero;
            string msgKind = "";
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    msgHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Confirm Overwrite", "確認" }, seconds: 1);
                    var ovWin = automation.FromHandle(msgHwnd);
                    var yesBtn = FindButtonByAnyName(ovWin, "Yes", "はい", "OK");
                    yesBtn?.AsButton().Click();
                    Thread.Sleep(400);
                    msgHwnd = IntPtr.Zero;
                }
                catch (TimeoutException) { }

                try { msgHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Success" }, seconds: 1); msgKind = "Success"; break; }
                catch (TimeoutException) { }
                try { msgHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Error" }, seconds: 1); msgKind = "Error"; break; }
                catch (TimeoutException) { }

                Thread.Sleep(200);
            }
            Assert.NotEqual(IntPtr.Zero, msgHwnd);
            var msgEl = automation.FromHandle(msgHwnd);
            FindButtonByAnyName(msgEl, "OK", "Ok", "確認")?.AsButton().Click();
            Assert.Equal("Success", msgKind);
            Thread.Sleep(600);

            // 07: Main window after registration (title & palette updated)
            CaptureAndVerify(mainWin, "07_manual_palette_updated", maximize: true);

            // Open Subsystem Library
            var libHwnd = OpenToolbarModal(
                app.ProcessId,
                mainHwnd,
                mainWin,
                "subsystemLibraryButton",
                new[] { "Subsystem Library", "子系统库", "サブシステム管理" });

            var libEl = automation.FromHandle(libHwnd);
            Assert.NotNull(libEl);
            var libWin = libEl!.AsWindow();

            // Select our registered subsystem item so Place / Open Internal / Export buttons enable
            var listItems = libEl!.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem));
            var targetItem = listItems.FirstOrDefault(
                i => (i.Properties.Name.ValueOrDefault ?? "").Contains(manualSubName, StringComparison.OrdinalIgnoreCase))
                ?? listItems.FirstOrDefault();
            if (targetItem != null)
            {
                targetItem.Patterns.SelectionItem.PatternOrDefault?.Select();
                targetItem.Click();
                Thread.Sleep(300);
            }

            // 08: Subsystem Library dialog with selected row & active action buttons
            CaptureAndVerify(libWin, "08_manual_subsystem_library", maximize: false);

            // Click Place on Canvas, then Close Library to capture canvas with placed subsystem block
            var placeBtn = FindButtonByAnyName(libEl!, "Place on Canvas");
            placeBtn?.AsButton().Click();
            Thread.Sleep(300);

            var closeBtn = FindButtonByAnyName(libEl!, "Close", "閉じる", "关闭");
            closeBtn?.AsButton().Click();
            Thread.Sleep(500);

            // 09: Main canvas after placing registered subsystem block from Library
            CaptureAndVerify(mainWin, "09_manual_subsystem_on_canvas", maximize: true);
        }
        finally
        {
            try { if (app != null && !app.HasExited) app.Kill(); } catch { }
            if (!preExisted && Directory.Exists(subDir))
            {
                try { Directory.Delete(subDir, recursive: true); } catch { }
            }
        }
    }

    private static AutomationElement? FindFileDialogNameEdit(AutomationElement dlg)
    {
        // Prefer AutomationId "1148" (Open/Save ComboBox or Edit) and "1001" (Vista+ SaveFileDialog Edit)
        foreach (var id in new[] { "1148", "1001" })
        {
            var node = dlg.FindFirstDescendant(cf => cf.ByAutomationId(id));
            if (node == null) continue;
            if (node.Properties.ControlType.ValueOrDefault == ControlType.Edit)
                return node;
            var inner = node.FindFirstDescendant(cf => cf.ByControlType(ControlType.Edit));
            if (inner != null) return inner;
        }

        // Fallback: any Edit mentioning File name / ファイル名, never Search/Address boxes
        var edits = dlg.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit));
        var byName = edits.FirstOrDefault(e =>
        {
            var n = e.Properties.Name.ValueOrDefault ?? "";
            return n.Contains("File", StringComparison.OrdinalIgnoreCase)
                || n.Contains("ファイル");
        });
        if (byName != null) return byName;

        return edits.FirstOrDefault(e =>
        {
            var aid = e.Properties.AutomationId.ValueOrDefault ?? "";
            var n = e.Properties.Name.ValueOrDefault ?? "";
            return !aid.Contains("Search", StringComparison.OrdinalIgnoreCase)
                && !n.Contains("Search", StringComparison.OrdinalIgnoreCase)
                && !n.Contains("検索");
        });
    }

    private static void AcceptCommonFileDialog(UIA3Automation automation, int pid, string filePath)
    {
        var dlgHwnd = FindDialog32770(pid, seconds: 15);
        SetForegroundWindow(dlgHwnd);
        Thread.Sleep(300);
        var dlg = automation.FromHandle(dlgHwnd);
        Assert.NotNull(dlg);

        var fileEdit = FindFileDialogNameEdit(dlg!);
        Assert.NotNull(fileEdit);

        fileEdit!.Focus();
        Thread.Sleep(150);
        var editHwnd = fileEdit.Properties.NativeWindowHandle.ValueOrDefault;
        if (editHwnd != IntPtr.Zero)
        {
            SendMessage(editHwnd, 0x00B1 /* EM_SETSEL */, IntPtr.Zero, new IntPtr(-1));
        }
        SetTextSafe(fileEdit, filePath);
        Thread.Sleep(200);

        var okBtn = dlg.FindFirstDescendant(cf => cf.ByAutomationId("1"))
            ?? FindButtonByAnyName(dlg, "Open", "Save", "開く", "保存", "OK");
        Assert.NotNull(okBtn);
        ClickButtonNonBlocking(okBtn!);

        var closedDeadline = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < closedDeadline && IsWindowVisible(dlgHwnd))
        {
            Thread.Sleep(150);
        }
        if (IsWindowVisible(dlgHwnd))
        {
            SetForegroundWindow(dlgHwnd);
            fileEdit.Focus();
            if (editHwnd != IntPtr.Zero)
            {
                SendMessage(editHwnd, 0x00B1 /* EM_SETSEL */, IntPtr.Zero, new IntPtr(-1));
            }
            Thread.Sleep(100);
            FlaUI.Core.Input.Keyboard.Type(filePath);
            Thread.Sleep(150);
            FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
            var fallbackDeadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < fallbackDeadline && IsWindowVisible(dlgHwnd))
            {
                Thread.Sleep(150);
            }
        }
        Assert.False(IsWindowVisible(dlgHwnd), $"Common file dialog remained open for path: {filePath}");
    }

    [Fact(DisplayName = "Manual Screenshots 10-11: StaTable XML Import + Port Selector")]
    public void Capture_10_11_StaTableImportAndPorts()
    {
        var extXml = @"C:\dev\StaTable-CookingHeater-Package-v3.4.3\samples\cooking_heater_controller.xml";
        var repoXml = Path.Combine(
            TestPaths.ProjectRoot, "tests", "data", "scenarios", "cooking_heater", "cooking_heater_controller.xml");
        var xmlPath = File.Exists(extXml) ? extXml : repoXml;
        Assert.True(File.Exists(xmlPath), $"StaTable XML not found: {xmlPath}");

        var tmpPy = Path.Combine(Path.GetTempPath(), $"psb_manual_{Guid.NewGuid():N}_powersim.py");
        using var app = FlaUI.Core.Application.Launch(new ProcessStartInfo(TestPaths.AppExePath)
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
            Thread.Sleep(1000);

            var mainHwnd = mainWin.Properties.NativeWindowHandle.ValueOrDefault;
            var impHwnd = OpenToolbarModal(
                app.ProcessId,
                mainHwnd,
                mainWin,
                "StaTable Import",
                new[] { "StaTable XML Import", "StaTable" });
            var impEl = automation.FromHandle(impHwnd);
            Assert.NotNull(impEl);

            var browseBtn = impEl!.FindFirstDescendant(cf => cf.ByAutomationId("btnBrowse"))
                ?? FindButtonByAnyName(impEl, "Browse...", "参照...", "浏览...");
            Assert.NotNull(browseBtn);
            ClickButtonNonBlocking(browseBtn!);

            AcceptCommonFileDialog(automation, app.ProcessId, xmlPath);

            var genBtn = Retry.WhileNull(
                () =>
                {
                    var b = impEl.FindFirstDescendant(cf => cf.ByAutomationId("btnGenerate"))
                        ?? FindButtonByAnyName(impEl, "Generate...", "生成...");
                    return (b != null && b.IsEnabled) ? b : null;
                },
                TimeSpan.FromSeconds(15)).Result;
            Assert.NotNull(genBtn);
            Thread.Sleep(500);

            // 10: StaTable XML Import dialog with 7-layer summary & Python preview
            CaptureAndVerify(impEl.AsWindow(), "10_statable_import_dialog", maximize: false);

            // Generate -> SaveFileDialog (temp path) -> PortSelectorDialog
            ClickButtonNonBlocking(genBtn!);
            AcceptCommonFileDialog(automation, app.ProcessId, tmpPy);

            var portHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Select Ports" }, seconds: 20);
            SetForegroundWindow(portHwnd);
            Thread.Sleep(400);
            var portEl = automation.FromHandle(portHwnd);
            Assert.NotNull(portEl);

            // 11: Select Ports dialog (choose input/output globals from StaTable XML)
            CaptureAndVerify(portEl!.AsWindow(), "11_statable_port_selector", maximize: false);
        }
        finally
        {
            try { if (!app.HasExited) app.Kill(); } catch { }
            try { if (File.Exists(tmpPy)) File.Delete(tmpPy); } catch { }
        }
    }

    [Fact(DisplayName = "Manual Screenshots 12-13: ControllerBox Python Editor & Role Snippets")]
    public void Capture_12_13_ControllerBoxEditorAndSnippets()
    {
        var demoPath = Path.Combine(TestPaths.ProjectRoot, "examples", "demos", "oven_control_statable.psbproj");
        Assert.True(File.Exists(demoPath), $"Demo project not found: {demoPath}");

        // 12: Controller Box Python Editor (File Structure + STABLE_USER_CODE)
        using (var app = FlaUI.Core.Application.Launch(new ProcessStartInfo(
            TestPaths.AppExePath,
            $"--test-project \"{demoPath}\" --test-open-editor \"Controller Box\"")
        {
            WorkingDirectory = TestPaths.ProjectRoot,
        }))
        {
            try
            {
                using var automation = new UIA3Automation();
                var main = Retry.WhileNull(
                    () => app.GetMainWindow(automation, TimeSpan.FromSeconds(5)),
                    TimeSpan.FromSeconds(20)).Result;
                Assert.NotNull(main);

                var edHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Python Code Editor", "CookingHeaterController" }, seconds: 20);
                var edEl = automation.FromHandle(edHwnd);
                var edWin = edEl.AsWindow();
                Thread.Sleep(1500);
                CaptureAndVerify(edWin, "12_controller_box_python_editor", maximize: true);

                // 18: Open Role Function Assistant from editor toolbar & generate a sample draft
                var assistBtn = Retry.WhileNull(
                    () => edEl.FindFirstDescendant(cf => cf.ByAutomationId("btnRoleAssistant"))
                        ?? FindButtonByAnyName(edEl, "Assist Role...", "角色函数助手..."),
                    TimeSpan.FromSeconds(5)).Result;
                Assert.NotNull(assistBtn);
                {
                    ClickButtonNonBlocking(assistBtn!);
                    var assistHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Role Function Assistant", "角色函数编写助手" }, seconds: 15);
                    SetForegroundWindow(assistHwnd);
                    var assistEl = automation.FromHandle(assistHwnd);
                    var assistWin = assistEl.AsWindow();
                    Thread.Sleep(500);

                    var lv = assistEl.FindFirstDescendant(cf => cf.ByAutomationId("lvRoleFunctions"));
                    var targetRow = lv?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
                        .FirstOrDefault(i => (i.Properties.Name.ValueOrDefault ?? "").Contains("SetTopHeaterDuty")
                                          || i.FindAllChildren().Any(c => (c.Name ?? "").Contains("SetTopHeaterDuty")));
                    if (targetRow != null)
                    {
                        targetRow.Patterns.SelectionItem.PatternOrDefault?.Select();
                        targetRow.Click();
                        Thread.Sleep(300);
                    }

                    var modeEl = assistEl.FindFirstDescendant(cf => cf.ByAutomationId("cmbMode"));
                    if (modeEl != null)
                    {
                        modeEl.Focus();
                        Thread.Sleep(100);
                        FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.DOWN);
                        Thread.Sleep(150);
                    }

                    var genDraftBtn = assistEl.FindFirstDescendant(cf => cf.ByAutomationId("btnGenerateDraft"))
                        ?? FindButtonByAnyName(assistEl, "Generate Draft", "生成草稿");
                    Assert.NotNull(genDraftBtn);
                    ClickButtonNonBlocking(genDraftBtn!);

                    var prevBox = assistEl.FindFirstDescendant(cf => cf.ByAutomationId("txtPreview"));
                    var prevDeadline = DateTime.UtcNow.AddSeconds(10);
                    while (DateTime.UtcNow < prevDeadline && prevBox != null)
                    {
                        var txt = prevBox.AsTextBox().Text ?? "";
                        if (txt.Contains("heater_top_duty")) break;
                        Thread.Sleep(200);
                    }
                    Thread.Sleep(300);

                    CaptureAndVerify(assistWin, "18_role_function_assistant", maximize: false);

                    // 19: Open Temporary Conversion Review Window from Role Function Assistant
                    var openTempBtn = assistEl.FindFirstDescendant(cf => cf.ByAutomationId("btnOpenTempSingle"))
                        ?? FindButtonByAnyName(assistEl, "Temp Window...", "临时窗口...");
                    if (openTempBtn != null)
                    {
                        ClickButtonNonBlocking(openTempBtn);
                        var tempHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Temporary Conversion Review Window", "临时转换审查窗口" }, seconds: 15);
                        SetForegroundWindow(tempHwnd);
                        var tempWin = automation.FromHandle(tempHwnd).AsWindow();
                        Thread.Sleep(500);
                        CaptureAndVerify(tempWin, "19_role_temp_preview_window", maximize: false);
                    }
                }
            }
            finally
            {
                try { if (!app.HasExited) app.Kill(); } catch { }
            }
        }

        // 13: Role Snippets dialog opened from Controller Box editor
        // Note: --test-open-role-snippets immediately launches modal RoleSnippetForm,
        // blocking MainForm's UI thread, so discover via Win32 EnumWindows instead of GetMainWindow.
        using (var app = FlaUI.Core.Application.Launch(new ProcessStartInfo(
            TestPaths.AppExePath,
            $"--test-project \"{demoPath}\" --test-open-editor \"Controller Box\" --test-open-role-snippets")
        {
            WorkingDirectory = TestPaths.ProjectRoot,
        }))
        {
            try
            {
                using var automation = new UIA3Automation();
                var snipHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Role Snippets" }, seconds: 25);
                SetForegroundWindow(snipHwnd);
                var snipWin = automation.FromHandle(snipHwnd).AsWindow();
                Thread.Sleep(800);
                CaptureAndVerify(snipWin, "13_role_snippets_dialog", maximize: false);
            }
            finally
            {
                try { if (!app.HasExited) app.Kill(); } catch { }
            }
        }
    }

    [Fact(DisplayName = "Manual Screenshots 14-16: Edit Parameters, Create Simulation + Run & Waveform")]
    public void Capture_14_15_16_ParametersSimRunAndWaveform()
    {
        var demoPath = Path.Combine(TestPaths.ProjectRoot, "examples", "demos", "oven_control_statable.psbproj");
        Assert.True(File.Exists(demoPath), $"Demo project not found: {demoPath}");

        var signalPlotPath = ProjectSimulationWorkspace.ForProjectFile(demoPath).LatestPlotPath;
        using var app = FlaUI.Core.Application.Launch(new ProcessStartInfo(
            TestPaths.AppExePath,
            $"--test-project \"{demoPath}\"")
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
            ScreenshotHelper.BringToFront(mainWin, maximize: true);
            Thread.Sleep(1200);

            // Locate canvas inside splitContainer1 (DesignCanvas replaces canvasPanel without Name)
            var split = mainWin.FindFirstDescendant(cf => cf.ByAutomationId("splitContainer1"));
            Assert.NotNull(split);
            var panel1 = split!.FindFirstChild(cf => cf.ByControlType(ControlType.Pane));
            var canvas = panel1?.FindFirstChild(cf => cf.ByControlType(ControlType.Pane))
                ?? panel1
                ?? split;
            var compPanes = canvas.FindAllDescendants(cf => cf.ByControlType(ControlType.Pane))
                .Where(p => p.BoundingRectangle.Width >= 100 && p.BoundingRectangle.Width <= 350
                         && p.BoundingRectangle.Height >= 40 && p.BoundingRectangle.Height <= 350)
                .OrderBy(p => p.BoundingRectangle.Left)
                .ToList();
            if (compPanes.Count > 0)
            {
                var r = compPanes[0].BoundingRectangle;
                FlaUI.Core.Input.Mouse.Click(new System.Drawing.Point((int)(r.Left + r.Width / 2), (int)(r.Top + 16)));
            }
            else
            {
                var cr = canvas.BoundingRectangle;
                FlaUI.Core.Input.Mouse.Click(new System.Drawing.Point((int)(cr.Left + 120), (int)(cr.Top + 95)));
            }
            Thread.Sleep(400);

            var mainHwnd = mainWin.Properties.NativeWindowHandle.ValueOrDefault;
            var paramHwnd = OpenToolbarModal(
                app.ProcessId,
                mainHwnd,
                mainWin,
                "Edit Parameters",
                new[] { "Parameters", "パラメータ", "Controller Box" });
            var paramWin = automation.FromHandle(paramHwnd).AsWindow();
            Thread.Sleep(400);

            // 14: ParametersEditorForm for Controller Box
            CaptureAndVerify(paramWin, "14_edit_parameters_dialog", maximize: false);

            FindButtonByAnyName(paramWin, "Cancel", "キャンセル", "取消")?.AsButton().Click();
            Thread.Sleep(400);

            // Click Create Simulation -> opens demo_main.py editor (non-modal)
            var createSimBtn = FindButtonByAnyName(mainWin, "Create Simulation", "runButton");
            Assert.NotNull(createSimBtn);
            createSimBtn!.AsButton().Click();

            var edHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Python Code Editor", "demo_main.py" }, seconds: 20);
            var edEl = automation.FromHandle(edHwnd);
            var edWin = edEl.AsWindow();
            Thread.Sleep(1200);

            try { if (File.Exists(signalPlotPath)) File.Delete(signalPlotPath); } catch { }

            var btnRun = edEl.FindFirstDescendant(cf => cf.ByAutomationId("btnRun"))
                ?? FindButtonByAnyName(edEl, "Run", "実行");
            Assert.NotNull(btnRun);
            btnRun!.AsButton().Click();

            var lblStatus = edEl.FindFirstDescendant(cf => cf.ByAutomationId("lblStatus"));
            var deadline = DateTime.UtcNow.AddSeconds(90);
            string status = "";
            while (DateTime.UtcNow < deadline)
            {
                if (lblStatus != null)
                {
                    try { status = lblStatus.AsLabel().Text ?? ""; } catch { }
                    if (!string.IsNullOrEmpty(status)
                        && !status.Contains("Running", StringComparison.OrdinalIgnoreCase)
                        && (status.Contains("Completed", StringComparison.OrdinalIgnoreCase)
                            || status.Contains("終了", StringComparison.OrdinalIgnoreCase)
                            || File.Exists(signalPlotPath)))
                    {
                        break;
                    }
                }
                else if (File.Exists(signalPlotPath))
                {
                    break;
                }
                Thread.Sleep(500);
            }
            Thread.Sleep(800);

            // 15: Create Simulation editor showing generated demo_main.py + Completed status
            CaptureAndVerify(edWin, "15_create_simulation_editor", maximize: true);

            // 16: Verify & export simulation_signals.png generated by Run
            Assert.True(File.Exists(signalPlotPath), $"simulation_signals.png not generated: {signalPlotPath}");
            var binCopy = Path.Combine(
                ScreenshotHelper.OutputDir,
                $"16_simulation_waveform_plot_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            File.Copy(signalPlotPath, binCopy, overwrite: true);
            VerifyAndExportImage(binCopy, "16_simulation_waveform_plot");
        }
        finally
        {
            try { if (!app.HasExited) app.Kill(); } catch { }
        }
    }

    [Fact(DisplayName = "Manual Screenshot 17: Import Signal Log (.psblog) Comparison Dialog")]
    public void Capture_17_PsblogImportDialog()
    {
        var psblogPath = Path.Combine(TestPaths.ProjectRoot, "examples", "logs", "sample_pid_tuning.psblog");
        Assert.True(File.Exists(psblogPath), $"Sample .psblog not found: {psblogPath}");

        var psi = new ProcessStartInfo(TestPaths.AppExePath)
        {
            UseShellExecute = false,
            WorkingDirectory = TestPaths.ProjectRoot,
        };
        psi.EnvironmentVariables["PSB_PSBLOG_IMPORT"] = psblogPath;
        psi.EnvironmentVariables["PSB_E2E_TEST"] = "1";

        using var app = FlaUI.Core.Application.Launch(psi);
        try
        {
            using var automation = new UIA3Automation();
            var impHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Import Signal Log" }, seconds: 20);
            var impWin = automation.FromHandle(impHwnd).AsWindow();
            Thread.Sleep(800);
            CaptureAndVerify(impWin, "17_psblog_import_dialog", maximize: false);
        }
        finally
        {
            try { if (!app.HasExited) app.Kill(); } catch { }
        }
    }

    [Fact(DisplayName = "Manual Screenshots 20-23: Canvas Plot Badges, Plot Signals Dialog, Live Monitor & Run History")]
    public void Capture_20_21_22_23_PlotSignalsLiveMonitorAndHistory()
    {
        var srcProj = Path.Combine(TestPaths.ProjectRoot, "examples", "demos", "oven_control_statable.psbproj");
        Assert.True(File.Exists(srcProj), $"Demo project not found: {srcProj}");

        var tempRoot = Path.Combine(Path.GetTempPath(), "psb_manual_v19_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(tempRoot);
        var projPath = Path.Combine(tempRoot, "oven_manual_shot.psbproj");
        File.Copy(srcProj, projPath, true);

        using var app = FlaUI.Core.Application.Launch(new ProcessStartInfo(
            TestPaths.AppExePath,
            "--open-project \"" + projPath + "\"")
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

            // 20: Main Canvas with Plot Signal Badges (G1#1..G1#3) & colored wire halos
            CaptureAndVerify(mainWin, "20_plot_signals_canvas_badges", maximize: true);

            // Click Create Simulation
            var createBtn = Retry.WhileNull(
                () => mainWin.FindFirstDescendant(cf => cf.ByAutomationId("runButton"))
                   ?? FindButtonByAnyName(mainWin, "Create Simulation", "シミュレーション作成"),
                TimeSpan.FromSeconds(10)).Result;
            Assert.NotNull(createBtn);
            mainWin.SetForeground();
            Thread.Sleep(200);
            createBtn!.AsButton().Click();

            var edHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Python Code Editor", "demo_main.py" }, seconds: 20);
            var edEl = automation.FromHandle(edHwnd);
            var edWin = edEl.AsWindow();
            Thread.Sleep(800);

            // Click Plot Signals... -> capture PlotSignalsForm
            var btnPlotSignals = Retry.WhileNull(
                () => edEl.FindFirstDescendant(cf => cf.ByAutomationId("btnPlotSignals")),
                TimeSpan.FromSeconds(10)).Result;
            Assert.NotNull(btnPlotSignals);
            edWin.SetForeground();
            Thread.Sleep(200);
            btnPlotSignals!.AsButton().Click();

            var plotHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Select Plot Signals" }, seconds: 15);
            var plotWin = automation.FromHandle(plotHwnd).AsWindow();
            Thread.Sleep(500);

            // 21: PlotSignalsForm showing Layout / Presets / Max/Graph / Balance / Y Min & Y Max
            CaptureAndVerify(plotWin, "21_plot_signals_dialog", maximize: false);

            var btnPlotOk = Retry.WhileNull(
                () => plotWin.FindFirstDescendant(cf => cf.ByAutomationId("btnPlotSignalsOk")),
                TimeSpan.FromSeconds(5)).Result;
            Assert.NotNull(btnPlotOk);
            plotWin.SetForeground();
            Thread.Sleep(150);
            FlaUI.Core.Input.Mouse.Click(btnPlotOk!.GetClickablePoint());
            Thread.Sleep(600);

            // Click Run -> capture LivePlotMonitorForm streaming waveforms
            var btnRun = Retry.WhileNull(
                () => edEl.FindFirstDescendant(cf => cf.ByAutomationId("btnRun"))
                   ?? FindButtonByAnyName(edEl, "Run", "実行"),
                TimeSpan.FromSeconds(10)).Result;
            Assert.NotNull(btnRun);
            edWin.SetForeground();
            Thread.Sleep(200);
            btnRun!.AsButton().Click();

            var monHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Live Simulation Monitor" }, seconds: 25);
            var monWin = automation.FromHandle(monHwnd).AsWindow();
            Thread.Sleep(3500); // Allow live packets & curves to draw clearly

            // 22: Real-Time Live Simulation Monitor
            CaptureAndVerify(monWin, "22_live_plot_monitor", maximize: false);

            // Wait briefly for completion or stop gracefully so snapshot + simulation_signals.png are archived
            var btnRestart = monWin.FindFirstDescendant(cf => cf.ByAutomationId("btnLiveRestart"));
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline)
            {
                if (btnRestart != null && btnRestart.IsEnabled)
                    break;
                Thread.Sleep(400);
            }
            if (btnRestart == null || !btnRestart.IsEnabled)
            {
                var btnStopEarly = monWin.FindFirstDescendant(cf => cf.ByAutomationId("btnLiveStopEarly"));
                if (btnStopEarly != null && btnStopEarly.IsEnabled)
                {
                    btnStopEarly.AsButton().Click();
                    var stopDeadline = DateTime.UtcNow.AddSeconds(10);
                    while (DateTime.UtcNow < stopDeadline)
                    {
                        if (btnRestart != null && btnRestart.IsEnabled)
                            break;
                        Thread.Sleep(300);
                    }
                }
            }

            // Close Live Monitor and PythonEditorForm
            var btnLiveClose = monWin.FindFirstDescendant(cf => cf.ByAutomationId("btnLiveClose"));
            if (btnLiveClose != null) btnLiveClose.AsButton().Click();
            else monWin.Close();
            Thread.Sleep(400);
            edWin.Close();
            Thread.Sleep(500);

            // Open Simulation Archive -> Run History & Reproduce...
            var simArchiveBtn = FindButtonByAnyName(mainWin, "simArchiveButton", "Simulation Archive");
            Assert.NotNull(simArchiveBtn);
            mainWin.SetForeground();
            Thread.Sleep(200);
            FlaUI.Core.Input.Mouse.Click(simArchiveBtn!.GetClickablePoint());
            Thread.Sleep(400);

            var histMenuItem = Retry.WhileNull(
                () => mainWin.FindFirstDescendant(cf => cf.ByName("Run History & Reproduce..."))
                   ?? automation.GetDesktop().FindFirstDescendant(cf => cf.ByName("Run History & Reproduce...")),
                TimeSpan.FromSeconds(2)).Result;
            if (histMenuItem != null)
            {
                FlaUI.Core.Input.Mouse.Click(histMenuItem.GetClickablePoint());
            }
            else
            {
                // WinForms ToolStripDropDown item #1 is "Run History & Reproduce..."
                FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.DOWN);
                Thread.Sleep(100);
                FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.DOWN);
                Thread.Sleep(100);
                FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
            }

            var histHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Project Simulation History", "Simulation History" }, seconds: 15);
            var histWin = automation.FromHandle(histHwnd).AsWindow();
            Thread.Sleep(700);

            // 23: Project Simulation History & Reproduce dialog
            CaptureAndVerify(histWin, "23_simulation_history_dialog", maximize: false);
        }
        finally
        {
            try { if (!app.HasExited) app.Kill(); } catch { }
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }
}
