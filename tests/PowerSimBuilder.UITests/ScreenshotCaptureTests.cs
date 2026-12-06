using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Xunit;
using Xunit.Abstractions;

namespace PowerSimBuilder.UITests
{
    /// <summary>
    /// 告知用スクリーンショット撮影（ローカル専用）。
    ///
    /// Usage:
    ///   dotnet test tests/PowerSimBuilder.UITests `
    ///     --filter "Category=Screenshot" `
    ///     --logger "console;verbosity=normal"
    ///
    /// 出力: tests/PowerSimBuilder.UITests/bin/Debug/net10.0-windows/Screenshots/
    /// </summary>
    [Trait("Category", "Screenshot")]
    [Collection("WinForms")]
    public class ScreenshotCaptureTests
    {
        private readonly ITestOutputHelper _out;
        public ScreenshotCaptureTests(ITestOutputHelper output) => _out = output;

        // Reuse the proven editor discovery strategy from SmokeTests.
        private static Window? WaitForEditor(
            UIA3Automation automation, int seconds, int processId)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);

            while (DateTime.UtcNow < deadline)
            {
                var desktop = automation.GetDesktop();

                // Strategy 1: AutomationId
                var editor = desktop.FindFirstChild(
                    cf => cf.ByAutomationId("PythonEditorForm"))?.AsWindow();

                if (editor != null)
                    return editor;

                // Strategy 2: Exact accessible name
                editor = desktop.FindFirstChild(
                    cf => cf.ByName("Python Code Editor"))?.AsWindow();

                if (editor != null)
                    return editor;

                // Strategy 3: Win32 enumeration.
                // ShowInTaskbar=false windows may be missed by UIA desktop search.
                IntPtr found = IntPtr.Zero;

                EnumWindows((hwnd, lParam) =>
                {
                    GetWindowThreadProcessId(hwnd, out uint pid);

                    if (pid != (uint)processId || !IsWindowVisible(hwnd))
                        return true;

                    var title = new StringBuilder(512);
                    GetWindowText(hwnd, title, title.Capacity);

                    if (title.ToString().Contains(
                        "Python", StringComparison.OrdinalIgnoreCase))
                    {
                        found = hwnd;
                        return false;
                    }

                    return true;
                }, IntPtr.Zero);

                if (found != IntPtr.Zero)
                {
                    try
                    {
                        var element = automation.FromHandle(found);
                        if (element != null)
                            return element.AsWindow();
                    }
                    catch
                    {
                        // Retry until timeout.
                    }
                }

                System.Threading.Thread.Sleep(500);
            }

            return null;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(
            EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(
            IntPtr hWnd, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(
            IntPtr hWnd, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        // ────────────────────────────────────────────────────────────
        // Snap 1: アプリ起動直後（動作確認 + ベースライン）
        // ────────────────────────────────────────────────────────────
        [Fact]
        public void Snap_1_AppInitialState()
        {
            using var app = FlaUI.Core.Application.Launch(
                new System.Diagnostics.ProcessStartInfo(TestPaths.AppExePath)
                {
                    WorkingDirectory = TestPaths.ProjectRoot,
                });
            using var automation = new UIA3Automation();
            var win = app.GetMainWindow(automation, TimeSpan.FromSeconds(20));
            Assert.NotNull(win);
            System.Threading.Thread.Sleep(1500);

            var path = ScreenshotHelper.CaptureWindow(win, "01_app_initial", maximize: true);
            _out.WriteLine($"Saved: {path}");
            app.Close();
        }

        // ────────────────────────────────────────────────────────────
        // Snap 2: Python エディタを開いた状態
        //   --test-open-editor で FirstOrderLag のエディタを自動表示
        // ────────────────────────────────────────────────────────────
        [Fact]
        public void Snap_2_PythonEditor()
        {
            var fixture = TestPaths.TestFixturePath("with-component.json");
            using var app = FlaUI.Core.Application.Launch(
                new System.Diagnostics.ProcessStartInfo(
                    TestPaths.AppExePath,
                    "--test-project \"" + fixture + "\" --test-open-editor firstOrderLag1")
                {
                    WorkingDirectory = TestPaths.ProjectRoot,
                });
            using var automation = new UIA3Automation();
            // GetMainWindow returns the main canvas, not the separate Python Editor.
            var mainWindow = app.GetMainWindow(
                automation, TimeSpan.FromSeconds(20));
            Assert.NotNull(mainWindow);

            var win = WaitForEditor(automation, 20, app.ProcessId);
            Assert.NotNull(win);
            System.Threading.Thread.Sleep(3000);

            var path = ScreenshotHelper.CaptureWindow(
                win, "02_python_editor", maximize: true);
            _out.WriteLine($"Saved: {path}");
            app.Close();
        }

        // ────────────────────────────────────────────────────────────
        // Snap 3: デモプロジェクトを開いたキャンバス
        // ────────────────────────────────────────────────────────────
        [Fact]
        public void Snap_3_DemoCanvas()
        {
            var demoPath = Path.Combine(
                TestPaths.ProjectRoot,
                "examples", "demos", "oven_control_statable.psbproj");
            Assert.True(File.Exists(demoPath), $"Demo not found: {demoPath}");

            using var app = FlaUI.Core.Application.Launch(
                new System.Diagnostics.ProcessStartInfo(
                    TestPaths.AppExePath,
                    "--test-project \"" + demoPath + "\"")
                {
                    WorkingDirectory = TestPaths.ProjectRoot,
                });
            using var automation = new UIA3Automation();
            var win = app.GetMainWindow(automation, TimeSpan.FromSeconds(20));
            Assert.NotNull(win);
            System.Threading.Thread.Sleep(3000);

            var path = ScreenshotHelper.CaptureWindow(win, "03_demo_canvas", maximize: true);
            _out.WriteLine($"Saved: {path}");
            app.Close();
        }
    }
}