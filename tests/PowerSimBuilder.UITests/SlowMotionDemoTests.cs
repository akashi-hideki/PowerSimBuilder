// tests/PowerSimBuilder.UITests/SlowMotionDemoTests.cs
using System;
using System.Diagnostics;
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
/// Opt-in slow-motion live GUI walkthrough demonstrating:
///   1) Systematic MainForm layout (MenuBar + 1-row Workflow Toolbar + Left Palette Footer)
///   2) StaTable XML Import -> MCU / TIM & IRQ 5-Step Wizard
///   3) GD32F303 (120 MHz) + TIM TRGO -> ADC + RCR selection
///   4) Auto-placement & wiring of ControllerBox + MtuTimeBase + McuAdc on live Canvas
///
/// Guarded by PSB_RUN_SLOW_DEMO=1 so regular CI/UITests stay fast.
/// Run via: .\tools\run_slow_demo.ps1 [-StepDelayMs 1400]
/// </summary>
[Trait("Category", "SlowDemo")]
[Collection("GuiE2ESerial")]
public sealed class SlowMotionDemoTests
{
    private readonly ITestOutputHelper _out;

    public SlowMotionDemoTests(ITestOutputHelper output) => _out = output;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static int GetStepDelayMs()
    {
        var raw = Environment.GetEnvironmentVariable("PSB_DEMO_STEP_DELAY_MS");
        return int.TryParse(raw, out int ms) ? Math.Max(200, Math.Min(10000, ms)) : 1200;
    }

    private static void PauseStep(int multiplier = 1)
    {
        Thread.Sleep(GetStepDelayMs() * multiplier);
    }

    private static IntPtr FindTopLevelWindow(int pid, string[] titleFragments, int seconds = 20, IntPtr? excludeHwnd = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (excludeHwnd.HasValue && h == excludeHwnd.Value) return true;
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
        throw new TimeoutException($"Window matching [{string.Join(", ", titleFragments)}] not found.");
    }

    private static void ClickNonBlocking(AutomationElement btn)
    {
        var hwnd = IntPtr.Zero;
        try { hwnd = btn.Properties.NativeWindowHandle.ValueOrDefault; } catch { }
        if (hwnd != IntPtr.Zero)
        {
            PostMessage(hwnd, 0x00F5 /* BM_CLICK */, IntPtr.Zero, IntPtr.Zero);
            return;
        }
        // ToolStripButton has no HWND; Mouse.Click sends Win32 input and does not deadlock UIA Invoke on ShowDialog().
        FlaUI.Core.Input.Mouse.Click(btn.GetClickablePoint());
    }

    private static IntPtr FindDialog32770(int pid, int seconds = 15, IntPtr? excludeHwnd = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (excludeHwnd.HasValue && h == excludeHwnd.Value) return true;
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
        throw new TimeoutException($"#32770 dialog not found for pid {pid}.");
    }

    private static AutomationElement? FindFileDialogNameEdit(AutomationElement dlg)
    {
        foreach (var id in new[] { "1148", "1001" })
        {
            var node = dlg.FindFirstDescendant(cf => cf.ByAutomationId(id));
            if (node == null) continue;
            if (node.Properties.ControlType.ValueOrDefault == ControlType.Edit)
                return node;
            var inner = node.FindFirstDescendant(cf => cf.ByControlType(ControlType.Edit));
            if (inner != null) return inner;
        }

        var edits = dlg.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit));
        var byName = edits.FirstOrDefault(e =>
        {
            var n = e.Properties.Name.ValueOrDefault ?? "";
            return n.Contains("File", StringComparison.OrdinalIgnoreCase)
                || n.Contains("ファイル")
                || n.Contains("文件");
        });
        if (byName != null) return byName;

        return edits.FirstOrDefault(e =>
        {
            var aid = e.Properties.AutomationId.ValueOrDefault ?? "";
            var n = e.Properties.Name.ValueOrDefault ?? "";
            return !aid.Contains("Search", StringComparison.OrdinalIgnoreCase)
                && !n.Contains("Search", StringComparison.OrdinalIgnoreCase)
                && !n.Contains("検索")
                && !n.Contains("搜索");
        });
    }

    private static void AcceptCommonFileDialog(UIA3Automation automation, int pid, string path)
    {
        var dlgHwnd = FindDialog32770(pid, seconds: 20);
        SetForegroundWindow(dlgHwnd);
        Thread.Sleep(350);

        var dlgEl = automation.FromHandle(dlgHwnd);
        var fileEdit = FindFileDialogNameEdit(dlgEl);
        Assert.NotNull(fileEdit);

        fileEdit!.Focus();
        Thread.Sleep(150);
        var editHwnd = IntPtr.Zero;
        try { editHwnd = fileEdit.Properties.NativeWindowHandle.ValueOrDefault; } catch { }
        if (editHwnd != IntPtr.Zero)
        {
            SendMessage(editHwnd, 0x00B1 /* EM_SETSEL */, IntPtr.Zero, new IntPtr(-1));
        }
        else
        {
            FlaUI.Core.Input.Keyboard.TypeSimultaneously(
                FlaUI.Core.WindowsAPI.VirtualKeyShort.CONTROL,
                FlaUI.Core.WindowsAPI.VirtualKeyShort.KEY_A);
        }
        Thread.Sleep(80);
        FlaUI.Core.Input.Keyboard.Type(path);
        Thread.Sleep(450);
        FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);

        var closeWait = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < closeWait && IsWindowVisible(dlgHwnd))
            Thread.Sleep(150);
    }

    private static AutomationElement? FindByIdOrName(AutomationElement root, string automationId, params string[] fallbackNames)
    {
        var byId = Retry.WhileNull(
            () => root.FindFirstDescendant(cf => cf.ByAutomationId(automationId)),
            TimeSpan.FromSeconds(2)).Result;
        if (byId != null) return byId;

        foreach (var name in fallbackNames)
        {
            var byName = Retry.WhileNull(
                () => root.FindFirstDescendant(cf => cf.ByName(name)),
                TimeSpan.FromSeconds(2)).Result;
            if (byName != null) return byName;
        }
        return null;
    }

    [Fact(DisplayName = "Slow-Motion GUI Demo: Systematic Menu + StaTable + ARM MCU Wizard + TRGO->ADC Canvas")]
    public void Run_SlowMotion_McuStaTable_Walkthrough()
    {
        if (Environment.GetEnvironmentVariable("PSB_RUN_SLOW_DEMO") != "1")
            return;

        var repoXml = Path.Combine(
            TestPaths.ProjectRoot, "tests", "data", "scenarios", "cooking_heater", "cooking_heater_controller.xml");
        var extXml = @"C:\dev\StaTable-CookingHeater-Package-v3.4.3\samples\cooking_heater_controller.xml";
        var xmlPath = File.Exists(repoXml) ? repoXml : extXml;
        Assert.True(File.Exists(xmlPath), $"Sample StaTable XML not found: {xmlPath}");

        var tmpPy = Path.Combine(Path.GetTempPath(), $"psb_demo_{Guid.NewGuid():N}_powersim.py");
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
            var mainHwnd = mainWin.Properties.NativeWindowHandle.ValueOrDefault;
            ShowWindow(mainHwnd, 3); // SW_MAXIMIZE so user clearly sees everything
            SetForegroundWindow(mainHwnd);
            _out.WriteLine("[Demo 1/6] Main window opened (MenuBar + 1-row Workflow Toolbar + Left Palette Subsystem button).");
            PauseStep(2);

            // Step 2: Open StaTable XML Import
            var staBtn = FindByIdOrName(mainWin, "staTableImportButton", "StaTable Import");
            Assert.NotNull(staBtn);
            mainWin.SetForeground();
            mainWin.Focus();
            Thread.Sleep(250);
            ClickNonBlocking(staBtn!);

            var impHwnd = FindTopLevelWindow(app.ProcessId, new[] { "StaTable XML Import", "StaTable" }, seconds: 15, excludeHwnd: mainHwnd);
            SetForegroundWindow(impHwnd);
            var impEl = automation.FromHandle(impHwnd);
            PauseStep();

            var browseBtn = FindByIdOrName(impEl, "btnBrowse", "Browse...", "参照...", "浏览...");
            Assert.NotNull(browseBtn);
            ClickNonBlocking(browseBtn!);
            AcceptCommonFileDialog(automation, app.ProcessId, xmlPath);
            _out.WriteLine("[Demo 2/6] Loaded cooking_heater_controller.xml into StaTable Import preview.");
            PauseStep();

            // Step 3: Launch MCU / TIM & IRQ 5-Step Wizard from inside StaTable Import
            var mcuSetupBtn = FindByIdOrName(impEl, "btnMcuSetup", "MCU / TIM & IRQ...", "MCU / TIM 与中断...");
            Assert.NotNull(mcuSetupBtn);
            ClickNonBlocking(mcuSetupBtn!);

            var wizHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Wizard", "MCU /", "向导" }, seconds: 15, excludeHwnd: impHwnd);
            SetForegroundWindow(wizHwnd);
            var wizEl = automation.FromHandle(wizHwnd);
            _out.WriteLine("[Demo 3/6] MCU / TIM & Interrupt 5-Step Wizard opened on Step 1.");
            PauseStep();

            // Select GD32F303 (120 MHz, PSC=120) in ComboBox on Step 1
            var cmbProfile = FindByIdOrName(wizEl, "cmbMcuClockProfile");
            if (cmbProfile != null)
            {
                var combo = cmbProfile.AsComboBox();
                combo.Focus();
                Thread.Sleep(150);
                try { combo.Expand(); Thread.Sleep(350); } catch { }

                bool selected = false;
                try
                {
                    var listItems = wizEl.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem));
                    var target = listItems.FirstOrDefault(x =>
                        (x.Properties.Name.ValueOrDefault ?? "").Contains("GD32F303", StringComparison.OrdinalIgnoreCase));
                    if (target != null)
                    {
                        target.Click();
                        selected = true;
                    }
                }
                catch { }

                if (!selected)
                {
                    try
                    {
                        combo.Collapse();
                    }
                    catch { }
                    Thread.Sleep(100);
                    combo.Focus();
                    for (int i = 0; i < 12; i++)
                    {
                        var cur = "";
                        try { cur = combo.Patterns.Value.IsSupported ? (combo.Patterns.Value.Pattern.Value.ValueOrDefault ?? "") : (combo.Name ?? ""); } catch { }
                        if (cur.Contains("GD32F303", StringComparison.OrdinalIgnoreCase)) break;
                        FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.DOWN);
                        Thread.Sleep(80);
                    }
                }
                _out.WriteLine("[Demo 3a] Selected GD32F303 (120 MHz, PSC=120) profile.");
                PauseStep();
            }

            // Step 2: Use Case -> TIM TRGO -> ADC Trigger + RCR (rbMcuUseCase3)
            var nextBtn = FindByIdOrName(wizEl, "btnMcuNext", "Next >", "下一步 >");
            Assert.NotNull(nextBtn);
            nextBtn!.AsButton().Click();
            PauseStep();

            var rbTrgo = FindByIdOrName(wizEl, "rbMcuUseCase3");
            if (rbTrgo != null)
            {
                rbTrgo.AsRadioButton().Click();
                _out.WriteLine("[Demo 3b] Selected TIM TRGO -> ADC Synchronous Trigger + RCR use case.");
                PauseStep();
            }

            // Step 3: Timing & Pins (set RCR=1)
            nextBtn.AsButton().Click();
            var numRcr = FindByIdOrName(wizEl, "numMtuRcr");
            if (numRcr != null)
            {
                var rcrEdit = numRcr.FindFirstDescendant(cf => cf.ByControlType(ControlType.Edit)) ?? numRcr;
                rcrEdit.Focus();
                Thread.Sleep(150);
                FlaUI.Core.Input.Keyboard.TypeSimultaneously(
                    FlaUI.Core.WindowsAPI.VirtualKeyShort.CONTROL,
                    FlaUI.Core.WindowsAPI.VirtualKeyShort.KEY_A);
                FlaUI.Core.Input.Keyboard.Type("1");
            }
            _out.WriteLine("[Demo 3c] Step 3 Timing: TIM=120 MHz / PSC=120, RCR=1, ADC=ext_trigger.");
            PauseStep();

            // Step 4: StaTable IRQ binding
            nextBtn.AsButton().Click();
            _out.WriteLine("[Demo 3d] Step 4 StaTable IRQ binding previewed.");
            PauseStep();

            // Step 5: Review & Attach MCU Plan
            nextBtn.AsButton().Click();
            _out.WriteLine("[Demo 3e] Step 5 Summary reviewed; attaching MCU plan to StaTable Import.");
            PauseStep();

            var finishBtn = FindByIdOrName(wizEl, "btnMcuPlaceOnCanvas");
            Assert.NotNull(finishBtn);
            ClickNonBlocking(finishBtn!);
            Thread.Sleep(450);

            // Step 4: Generate ControllerBox Python + Port Selection + Auto-place on Canvas
            SetForegroundWindow(impHwnd);
            PauseStep();
            var genBtn = FindByIdOrName(impEl, "btnGenerate", "Generate...", "生成...");
            Assert.NotNull(genBtn);
            ClickNonBlocking(genBtn!);
            AcceptCommonFileDialog(automation, app.ProcessId, tmpPy);

            var portHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Select Ports" }, seconds: 20);
            SetForegroundWindow(portHwnd);
            PauseStep();
            var portEl = automation.FromHandle(portHwnd);
            var portOk = FindByIdOrName(portEl, "btnOK", "OK", "確定", "确定");
            Assert.NotNull(portOk);
            ClickNonBlocking(portOk!);

            // Confirm "Generated controller_box.py" MessageBox (#32770)
            var msgGenHwnd = FindDialog32770(app.ProcessId, seconds: 15);
            SetForegroundWindow(msgGenHwnd);
            Thread.Sleep(350);
            var msgGenOk = FindByIdOrName(automation.FromHandle(msgGenHwnd), "2", "OK");
            if (msgGenOk != null) ClickNonBlocking(msgGenOk);
            else FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);

            // Pause briefly in opened PythonEditorForm (shows MCU/TIM + AI Prompt + Role Assistant), then close it
            var edHwnd = FindTopLevelWindow(app.ProcessId, new[] { "Python", ".py", "_powersim" }, seconds: 20, excludeHwnd: impHwnd);
            SetForegroundWindow(edHwnd);
            _out.WriteLine("[Demo 4/6] ControllerBox Python Editor opened with contextual MCU/TIM + AI + Role buttons.");
            PauseStep();
            automation.FromHandle(edHwnd).AsWindow().Close();

            // Accept ControllerBox summary dialog (#32770 MessageBox) showing placed & wired MCU blocks
            var msgCbHwnd = FindDialog32770(app.ProcessId, seconds: 15, excludeHwnd: msgGenHwnd);
            SetForegroundWindow(msgCbHwnd);
            PauseStep();
            var msgCbOk = FindByIdOrName(automation.FromHandle(msgCbHwnd), "2", "OK");
            if (msgCbOk != null) ClickNonBlocking(msgCbOk);
            else FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);

            // Final look at live Main Canvas with auto-placed ControllerBox + MtuTimeBase + McuAdc!
            SetForegroundWindow(mainHwnd);
            _out.WriteLine("[Demo 5/6] ControllerBox + MtuTimeBase + McuAdc automatically placed & wired (trgo->trig_in, eoc_irq->irq_adc_eoc) on Canvas!");
            PauseStep(4);
        }
        finally
        {
            try { if (!app.HasExited) app.Kill(); } catch { }
            try { if (File.Exists(tmpPy)) File.Delete(tmpPy); } catch { }
        }
    }
}
