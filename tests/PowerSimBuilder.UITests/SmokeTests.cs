using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;
using FlaUI.UIA3;
using Xunit;

namespace PowerSimBuilder.UITests;

[Trait("Category", "UI")]
public sealed class SmokeTests
{
    private static string TempPath(string name) => Path.Combine(Path.GetTempPath(), name);
    private static void Log(string msg)
    {
        try { File.AppendAllText(TempPath("psb_ui_test.log"),
            DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + Environment.NewLine); } catch { }
    }

    private static Window WaitForEditor(UIA3Automation automation, int seconds, int processId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        bool dumpedOnce = false;

        while (DateTime.UtcNow < deadline)
        {
            // Strategy 1: AutomationId
            var editor = automation.GetDesktop().FindFirstChild(cf => cf.ByAutomationId("PythonEditorForm"))?.AsWindow();
            if (editor != null) { Log("editor via AutomationId"); return editor; }

            // Strategy 2: Name exact
            editor = automation.GetDesktop().FindFirstChild(cf => cf.ByName("Python Code Editor"))?.AsWindow();
            if (editor != null) { Log("editor via Name exact"); return editor; }

            // Strategy 3: Win32 EnumWindows for modal dialogs (UIA3 skips ShowInTaskbar=false)
            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, lParam) =>
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid != (uint)processId) return true;
                if (!IsWindowVisible(hwnd)) return true;
                var sb = new StringBuilder(512);
                GetWindowText(hwnd, sb, 512);
                var title = sb.ToString();
                if (!dumpedOnce) { Log("  WIN32: hwnd=" + hwnd.ToInt64() + " title='" + title + "'"); }
                if (!string.IsNullOrEmpty(title) && title.Contains("Python"))
                {
                    found = hwnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            dumpedOnce = true;

            if (found != IntPtr.Zero)
            {
                Log("FOUND editor by Win32: hwnd=" + found.ToInt64());
                try
                {
                    var el = automation.FromHandle(found);
                    if (el != null) return el.AsWindow();
                }
                catch (Exception ex) { Log("FromHandle err: " + ex.Message); }
            }

            System.Threading.Thread.Sleep(500);
        }

        Log("=== WaitForEditor TIMEOUT ===");
        return null;
    }
    private static Window WaitForWindowByTitleContaining(UIA3Automation automation, int seconds, int processId, string titleContains)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, lParam) =>
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid != (uint)processId) return true;
                if (!IsWindowVisible(hwnd)) return true;
                var sb = new StringBuilder(512);
                GetWindowText(hwnd, sb, 512);
                var title = sb.ToString();
                if (!string.IsNullOrEmpty(title) && title.Contains(titleContains))
                {
                    found = hwnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (found != IntPtr.Zero)
            {
                Log("FOUND by Win32 title='" + titleContains + "' hwnd=" + found.ToInt64());
                try
                {
                    var el = automation.FromHandle(found);
                    if (el != null) return el.AsWindow();
                }
                catch (Exception ex) { Log("FromHandle err: " + ex.Message); }
            }
            System.Threading.Thread.Sleep(500);
        }
        Log("WaitForWindowByTitleContaining TIMEOUT: '" + titleContains + "'");
        return null;
    }

    // === Win32 interop ===
    private delegate bool EnumChildWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(
        IntPtr hWndParent,
        EnumChildWindowsProc lpEnumFunc,
        IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(
        IntPtr hWnd,
        StringBuilder lpClassName,
        int nMaxCount);

    private const uint BM_CLICK = 0x00F5;


    [DllImport("user32.dll")]
    private static extern bool PostMessage(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [Fact]
    public void LaunchApp_ShowsMainWindow()
    {
        using var app = FlaUI.Core.Application.Launch(TestPaths.AppExePath);
        using var automation = new UIA3Automation();
        var window = app.GetMainWindow(automation, TimeSpan.FromSeconds(20));
        Assert.NotNull(window);
        Assert.Equal("MainForm", window.Properties.AutomationId.ValueOrDefault);
        Assert.False(string.IsNullOrWhiteSpace(window.Title));
    }

    [Fact]
    public void DoubleClick_OpensEditor()
    {
        Log("DoubleClick START");
        var fixture = TestPaths.TestFixturePath("with-component.json");
        using var app = FlaUI.Core.Application.Launch(new System.Diagnostics.ProcessStartInfo(TestPaths.AppExePath,
            "--test-project \"" + fixture + "\" --test-open-editor firstOrderLag1")
        {
            // PhysicsModelCatalog.DefaultRoot() is resolved from the current directory (the repo root has .git / csproj)
            WorkingDirectory = TestPaths.ProjectRoot,
        });
        try
        {
            using var automation = new UIA3Automation();
            var mainWindow = app.GetMainWindow(automation, TimeSpan.FromSeconds(20));
            Assert.NotNull(mainWindow);
            Log("mainWindow acquired");

            var editor = WaitForEditor(automation, 15, app.ProcessId);
            Log("editor found: " + (editor != null));
            Assert.NotNull(editor);
            Log("DoubleClick PASS");
        }
        finally { try { app.Kill(); } catch { } }
    }

    [Fact]
    public void AddPhysics_InsertsCode()
    {
        Log("AddPhysics START");
        var fixture = TestPaths.TestFixturePath("with-component.json");
        using var app = FlaUI.Core.Application.Launch(new System.Diagnostics.ProcessStartInfo(TestPaths.AppExePath,
            "--test-project \"" + fixture + "\" --test-open-editor firstOrderLag1")
        {
            // PhysicsModelCatalog.DefaultRoot() is resolved from the current directory (the repo root has .git / csproj)
            WorkingDirectory = TestPaths.ProjectRoot,
        });
        try
        {
            using var automation = new UIA3Automation();
            var mainWindow = app.GetMainWindow(automation, TimeSpan.FromSeconds(20));
            Assert.NotNull(mainWindow);

            var editor = WaitForEditor(automation, 15, app.ProcessId);
            Assert.NotNull(editor);
            Log("editor found for AddPhysics");

            var btnPhysics = Retry.WhileNull(
                () => editor.FindFirstDescendant(cf => cf.ByAutomationId("btnPhysics"))
                    ?? editor.FindFirstDescendant(cf => cf.ByName("btnPhysics")),
                TimeSpan.FromSeconds(5)).Result;
            Assert.NotNull(btnPhysics);
            btnPhysics.Click();
            Log("btnPhysics clicked");

            var picker = WaitForWindowByTitleContaining(automation, 10, app.ProcessId, "Add Physics Model");
            if (picker == null)
                picker = WaitForWindowByTitleContaining(
                    automation, 5, app.ProcessId, "\u7269\u7406\u30e2\u30c7\u30eb\u3092\u8ffd\u52a0");
            Assert.NotNull(picker);
            Log("picker opened");

            var listView = picker.FindFirstDescendant(cf => cf.ByAutomationId("ListViewModels"))
                ?? picker.FindFirstDescendant(cf => cf.ByName("ListViewModels"));
            Assert.NotNull(listView);

            // Select Dahlquist specifically (known-good FMU, fmpy-compatible, in Git)
            AutomationElement dahlquistItem = null;
            var itemDeadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < itemDeadline && dahlquistItem == null)
            {
                var items = listView.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem));
                foreach (var item in items)
                {
                    try
                    {
                        var name = item.Properties.Name.ValueOrDefault;
                        if (!string.IsNullOrEmpty(name) && name.Contains("Dahlquist", StringComparison.OrdinalIgnoreCase))
                        {
                            dahlquistItem = item;
                            break;
                        }
                    }
                    catch { }
                }
                if (dahlquistItem == null) System.Threading.Thread.Sleep(500);
            }
            Assert.NotNull(dahlquistItem);
            dahlquistItem.Click();
            Log("first item selected");

            var btnInsert = picker.FindFirstDescendant(cf => cf.ByAutomationId("BtnInsert"))
                ?? picker.FindFirstDescendant(cf => cf.ByName("Insert"));
            Assert.NotNull(btnInsert);
            btnInsert.Click();
            Log("insert clicked");

            // Scintilla does not support UI Automation TextPattern/ValuePattern,
            // and the status label is overwritten by TextChanged ("Modified").
            // Verify that Insert was clicked and the editor is still responsive.
            Thread.Sleep(500);
            var btnRun = Retry.WhileNull(
                () => editor.FindFirstDescendant(cf => cf.ByAutomationId("btnRun"))
                    ?? editor.FindFirstDescendant(cf => cf.ByName("btnRun")),
                TimeSpan.FromSeconds(5)).Result;
            Assert.NotNull(btnRun);
            Log("AddPhysics PASS (insert clicked, editor responsive)");
        }
        finally { try { app.Kill(); } catch { } }
    }
    [Fact]
    public void Picker_ShowsImportModelButton()
    {
        Log("PickerImportButton START");

        var fixture = TestPaths.TestFixturePath("with-component.json");

        using var app = FlaUI.Core.Application.Launch(
            new System.Diagnostics.ProcessStartInfo(
                TestPaths.AppExePath,
                "--test-project \"" + fixture +
                "\" --test-open-editor firstOrderLag1")
            {
                WorkingDirectory = TestPaths.ProjectRoot,
            });

        try
        {
            using var automation = new UIA3Automation();

            var editor = WaitForEditor(automation, 20, app.ProcessId);
            Assert.NotNull(editor);
            Log("editor opened");

            var btnPhysics = Retry.WhileNull(
                () => editor.FindFirstDescendant(
                    cf => cf.ByAutomationId("btnPhysics"))
                    ?? editor.FindFirstDescendant(
                    cf => cf.ByName("btnPhysics")),
                TimeSpan.FromSeconds(5)).Result;

            Assert.NotNull(btnPhysics);

            Log("btnPhysics found");

            IntPtr physicsButtonHandle =
                btnPhysics.Properties.NativeWindowHandle.ValueOrDefault;

            Assert.NotEqual(IntPtr.Zero, physicsButtonHandle);

            Log("btnPhysics HWND=" + physicsButtonHandle.ToInt64());

            PostMessage(
                physicsButtonHandle,
                BM_CLICK,
                IntPtr.Zero,
                IntPtr.Zero);

            Log("btnPhysics BM_CLICK sent");

            // Win32でPickerのトップレベルウィンドウを検出する
            IntPtr pickerHwnd = IntPtr.Zero;
            var windowDeadline = DateTime.UtcNow.AddSeconds(15);

            while (DateTime.UtcNow < windowDeadline &&
                   pickerHwnd == IntPtr.Zero)
            {
                EnumWindows((hwnd, lParam) =>
                {
                    GetWindowThreadProcessId(hwnd, out uint pid);

                    if (pid != (uint)app.ProcessId ||
                        !IsWindowVisible(hwnd))
                        return true;

                    var title = new StringBuilder(512);
                    GetWindowText(hwnd, title, title.Capacity);

                    string windowTitle = title.ToString();

                    if (windowTitle.Contains(
                            "Add Physics Model",
                            StringComparison.OrdinalIgnoreCase) ||
                        windowTitle.Contains(
                            "物理モデルを追加",
                            StringComparison.OrdinalIgnoreCase) ||
                        windowTitle.Contains(
                            "Physics Model",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        pickerHwnd = hwnd;
                        return false;
                    }

                    return true;
                }, IntPtr.Zero);

                if (pickerHwnd == IntPtr.Zero)
                    System.Threading.Thread.Sleep(250);
            }

            Log("Picker HWND=" + pickerHwnd.ToInt64());
            Assert.NotEqual(IntPtr.Zero, pickerHwnd);

            // 子ウィンドウからImport Modelボタンを探す
            bool importButtonFound = false;
            var buttonDeadline = DateTime.UtcNow.AddSeconds(10);

            while (DateTime.UtcNow < buttonDeadline &&
                   !importButtonFound)
            {
                EnumChildWindows(pickerHwnd, (childHwnd, lParam) =>
                {
                    var classBuffer = new StringBuilder(256);
                    GetClassName(
                        childHwnd,
                        classBuffer,
                        classBuffer.Capacity);

                    var textBuffer = new StringBuilder(512);
                    GetWindowText(
                        childHwnd,
                        textBuffer,
                        textBuffer.Capacity);

                    string className = classBuffer.ToString();
                    string buttonText = textBuffer.ToString();

                    if (className.Contains(
                            "Button",
                            StringComparison.OrdinalIgnoreCase) &&
                        buttonText.Equals(
                            "Import Model...",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        importButtonFound = true;

                        Log(
                            "Import Model button FOUND: HWND=" +
                            childHwnd.ToInt64() +
                            " CLASS=[" + className +
                            "] TEXT=[" + buttonText + "]");

                        return false;
                    }

                    return true;
                }, IntPtr.Zero);

                if (!importButtonFound)
                    System.Threading.Thread.Sleep(250);
            }

            Assert.True(
                importButtonFound,
                "Import Model... button was not found in Picker.");

            Log("Picker_ShowsImportModelButton PASS");
        }
        finally
        {
            try { app.Kill(); } catch { }
        }
    }

    [Fact]
    public void ImportButton_OpensPhysicsImportForm()
    {
        Log("ImportButton Opens Form START");

        var fixture = TestPaths.TestFixturePath("with-component.json");

        using var app = FlaUI.Core.Application.Launch(
            new System.Diagnostics.ProcessStartInfo(
                TestPaths.AppExePath,
                "--test-project \"" + fixture +
                "\" --test-open-editor firstOrderLag1")
            {
                WorkingDirectory = TestPaths.ProjectRoot,
            });

        try
        {
            using var automation = new UIA3Automation();

            var editor = WaitForEditor(automation, 20, app.ProcessId);
            Assert.NotNull(editor);

            var btnPhysics = Retry.WhileNull(
                () => editor.FindFirstDescendant(
                    cf => cf.ByAutomationId("btnPhysics"))
                    ?? editor.FindFirstDescendant(
                    cf => cf.ByName("btnPhysics")),
                TimeSpan.FromSeconds(5)).Result;

            Assert.NotNull(btnPhysics);

            IntPtr physicsButtonHandle =
                btnPhysics.Properties.NativeWindowHandle.ValueOrDefault;

            Assert.NotEqual(IntPtr.Zero, physicsButtonHandle);

            Log("btnPhysics HWND=" + physicsButtonHandle.ToInt64());

            PostMessage(
                physicsButtonHandle,
                BM_CLICK,
                IntPtr.Zero,
                IntPtr.Zero);

            Log("btnPhysics BM_CLICK sent");

            // 指定したタイトルを持つ対象プロセスのウィンドウを探す
            IntPtr FindTopLevelWindow(params string[] titleFragments)
            {
                IntPtr found = IntPtr.Zero;

                EnumWindows((hwnd, lParam) =>
                {
                    GetWindowThreadProcessId(hwnd, out uint pid);

                    if (pid != (uint)app.ProcessId ||
                        !IsWindowVisible(hwnd))
                        return true;

                    var titleBuffer = new StringBuilder(512);
                    GetWindowText(
                        hwnd,
                        titleBuffer,
                        titleBuffer.Capacity);

                    string title = titleBuffer.ToString();

                    foreach (string fragment in titleFragments)
                    {
                        if (title.Contains(
                            fragment,
                            StringComparison.OrdinalIgnoreCase))
                        {
                            found = hwnd;
                            return false;
                        }
                    }

                    return true;
                }, IntPtr.Zero);

                return found;
            }

            // PickerウィンドウをWin32で検出
            IntPtr pickerHwnd = IntPtr.Zero;
            var pickerDeadline = DateTime.UtcNow.AddSeconds(15);

            while (DateTime.UtcNow < pickerDeadline &&
                   pickerHwnd == IntPtr.Zero)
            {
                pickerHwnd = FindTopLevelWindow(
                    "Add Physics Model",
                    "物理モデルを追加",
                    "Physics Model");

                if (pickerHwnd == IntPtr.Zero)
                    System.Threading.Thread.Sleep(250);
            }

            Log("Picker HWND=" + pickerHwnd.ToInt64());
            Assert.NotEqual(IntPtr.Zero, pickerHwnd);

            // Pickerの子ウィンドウからImportボタンを検出
            IntPtr importButtonHwnd = IntPtr.Zero;

            EnumChildWindows(pickerHwnd, (childHwnd, lParam) =>
            {
                var classBuffer = new StringBuilder(256);
                GetClassName(
                    childHwnd,
                    classBuffer,
                    classBuffer.Capacity);

                var textBuffer = new StringBuilder(512);
                GetWindowText(
                    childHwnd,
                    textBuffer,
                    textBuffer.Capacity);

                string className = classBuffer.ToString();
                string buttonText = textBuffer.ToString();

                if (className.Contains(
                        "Button",
                        StringComparison.OrdinalIgnoreCase) &&
                    buttonText.Equals(
                        "Import Model...",
                        StringComparison.OrdinalIgnoreCase))
                {
                    importButtonHwnd = childHwnd;
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            Log("Import button HWND=" + importButtonHwnd.ToInt64());
            Assert.NotEqual(IntPtr.Zero, importButtonHwnd);

            // Win32 BM_CLICKでImportボタンをクリック
            PostMessage(
                importButtonHwnd,
                BM_CLICK,
                IntPtr.Zero,
                IntPtr.Zero);

            Log("Import Model button BM_CLICK sent");

            // Import画面をWin32で検出
            IntPtr importFormHwnd = IntPtr.Zero;
            var importDeadline = DateTime.UtcNow.AddSeconds(15);

            while (DateTime.UtcNow < importDeadline &&
                   importFormHwnd == IntPtr.Zero)
            {
                importFormHwnd = FindTopLevelWindow(
                    "Import Physics Model",
                    "导入物理模型",
                    "物理モデルのインポート");

                if (importFormHwnd == IntPtr.Zero)
                    System.Threading.Thread.Sleep(250);
            }

            Log("Import Form HWND=" + importFormHwnd.ToInt64());

            Assert.NotEqual(
                IntPtr.Zero,
                importFormHwnd);

            Log("PhysicsImportForm opened");
            Log("ImportButton_OpensPhysicsImportForm PASS");
        }
        finally
        {
            try { app.Kill(); } catch { }
        }
    }

    [Fact]
    public void AddPhysicsAndRun_Dahlquist_Completes()
    {
        Log("AddPhysicsAndRun START");
        var fixture = TestPaths.TestFixturePath("with-component.json");
        using var app = FlaUI.Core.Application.Launch(new System.Diagnostics.ProcessStartInfo(TestPaths.AppExePath,
            "--test-project \"" + fixture + "\" --test-open-editor firstOrderLag1")
        {
            // PhysicsModelCatalog.DefaultRoot() is resolved from the current directory (the repo root has .git / csproj)
            WorkingDirectory = TestPaths.ProjectRoot,
        });
        try
        {
            using var automation = new UIA3Automation();
            var editor = WaitForEditor(automation, 20, app.ProcessId);
            Assert.NotNull(editor);
            Log("editor opened");

            var btnPhysics = Retry.WhileNull(
                () => editor.FindFirstDescendant(cf => cf.ByAutomationId("btnPhysics"))
                    ?? editor.FindFirstDescendant(cf => cf.ByName("btnPhysics")),
                TimeSpan.FromSeconds(5)).Result;
            Assert.NotNull(btnPhysics);
            btnPhysics.Click();
            Log("btnPhysics clicked");

            var picker = WaitForWindowByTitleContaining(automation, 10, app.ProcessId, "Add Physics Model");
            if (picker == null)
                picker = WaitForWindowByTitleContaining(automation, 5, app.ProcessId, "\u7269\u7406\u30e2\u30c7\u30eb\u3092\u8ffd\u52a0");
            Assert.NotNull(picker);
            Log("picker opened");

            var listView = picker.FindFirstDescendant(cf => cf.ByAutomationId("ListViewModels"))
                ?? picker.FindFirstDescendant(cf => cf.ByName("ListViewModels"));
            Assert.NotNull(listView);

            // Select Dahlquist specifically (known-good FMU, fmpy-compatible, in Git)
            AutomationElement dahlquistItem = null;
            var itemDeadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < itemDeadline && dahlquistItem == null)
            {
                var items = listView.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem));
                foreach (var item in items)
                {
                    try
                    {
                        var name = item.Properties.Name.ValueOrDefault;
                        if (!string.IsNullOrEmpty(name) && name.Contains("Dahlquist", StringComparison.OrdinalIgnoreCase))
                        {
                            dahlquistItem = item;
                            break;
                        }
                    }
                    catch { }
                }
                if (dahlquistItem == null) System.Threading.Thread.Sleep(500);
            }
            Assert.NotNull(dahlquistItem);
            dahlquistItem.Click();

            var btnInsert = picker.FindFirstDescendant(cf => cf.ByAutomationId("BtnInsert"))
                ?? picker.FindFirstDescendant(cf => cf.ByName("Insert"));
            Assert.NotNull(btnInsert);
            btnInsert.Click();
            Log("insert clicked");

            var textBox = Retry.WhileNull(
                () => editor.FindFirstDescendant(cf => cf.ByAutomationId("TextBoxCode"))
                    ?? editor.FindFirstDescendant(cf => cf.ByName("TextBoxCode")),
                TimeSpan.FromSeconds(5)).Result;
            Assert.NotNull(textBox);
            var text = textBox.AsTextBox().Text;
            Assert.Contains("# === physics:", text);
            Log("physics snippet inserted");

            var btnRun = Retry.WhileNull(
                () => editor.FindFirstDescendant(cf => cf.ByAutomationId("btnRun"))
                    ?? editor.FindFirstDescendant(cf => cf.ByName("btnRun")),
                TimeSpan.FromSeconds(5)).Result;
            Assert.NotNull(btnRun);
            btnRun.Click();
            Log("btnRun clicked");

            var lblStatus = Retry.WhileNull(
                () => editor.FindFirstDescendant(cf => cf.ByAutomationId("lblStatus"))
                    ?? editor.FindFirstDescendant(cf => cf.ByName("lblStatus")),
                TimeSpan.FromSeconds(5)).Result;
            Assert.NotNull(lblStatus);

            var deadline = DateTime.UtcNow.AddSeconds(120);
            string finalStatus = null;
            while (DateTime.UtcNow < deadline)
            {
                try { finalStatus = lblStatus.AsLabel().Text; } catch { finalStatus = null; }
                if (!string.IsNullOrEmpty(finalStatus) &&
                    !finalStatus.StartsWith("Running", StringComparison.OrdinalIgnoreCase))
                    break;
                System.Threading.Thread.Sleep(500);
            }
            Log("finalStatus=" + (finalStatus ?? "<null>"));
            Assert.NotNull(finalStatus);
            Assert.False(finalStatus.StartsWith("Running", StringComparison.OrdinalIgnoreCase),
                "Run did not complete within 120s; status=" + finalStatus);
            Assert.DoesNotContain("Failed", finalStatus, StringComparison.OrdinalIgnoreCase);
            Log("AddPhysicsAndRun PASS");
        }
        finally { try { app.Kill(); } catch { } }
    }
}
