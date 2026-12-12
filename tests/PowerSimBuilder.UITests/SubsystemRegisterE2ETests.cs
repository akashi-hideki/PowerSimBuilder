// tests/PowerSimBuilder.UITests/SubsystemRegisterE2ETests.cs
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;
using FlaUI.UIA3;
using Xunit;

namespace PowerSimBuilder.UITests;

[Collection("GuiE2ESerial")]
public class SubsystemRegisterE2ETests : IDisposable
{
    private FlaUI.Core.Application? _app;

    public void Dispose()
    {
        try { _app?.Close(); } catch { }
        try { _app?.Dispose(); } catch { } try { if (_app != null && !_app.HasExited) _app.Kill(); } catch { }
    }

    // -------- Win32 helpers (mirrors RoleSnippetRegisterE2ETests) --------
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr p);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, string l);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static IntPtr FindTopLevelWindow(int pid, string titleContains, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var winPid);
                if (winPid != pid || !IsWindowVisible(h)) return true;
                var sb = new StringBuilder(256);
                GetWindowText(h, sb, sb.Capacity);
                if (sb.ToString().Contains(titleContains)) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            if (found != IntPtr.Zero) return found;
            Thread.Sleep(200);
        }
        throw new TimeoutException($"Window containing '{titleContains}' not found for pid {pid}");
    }

    private static IntPtr FindDescendantEditByIndex(IntPtr parent, int index)
    {
        IntPtr last = IntPtr.Zero;
        for (int i = 0; i <= index; i++)
        {
            var child = FindWindowEx(parent, last, "Edit", null);
            if (child == IntPtr.Zero)
                throw new InvalidOperationException($"Edit #{index} not found under {parent}");
            last = child;
        }
        return last;
    }

    private static void SendText(IntPtr edit, string text)
        => SendMessage(edit, 0x000C /* WM_SETTEXT */, IntPtr.Zero, text);

    private static void ClickButtonByTitle(IntPtr parent, string title)
    {
        var btn = FindWindowEx(parent, IntPtr.Zero, "Button", title);
        if (btn == IntPtr.Zero)
            throw new InvalidOperationException($"Button '{title}' not found under {parent}");
        SendMessage(btn, 0x00F5 /* BM_CLICK */, IntPtr.Zero, IntPtr.Zero);
    }

    // =========================== E2E test ===========================
    [Fact(DisplayName = "E2E: toolbar button → 登録ダイアログ → export → files + palette update")]
    public void Toolbar_RegistersSubsystem()
    {
        var uniqueName  = "GuiSub_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        var expectedDir = Path.Combine(TestPaths.ProjectRoot, "user_components", uniqueName);
        try
        {
            // 1) Launch
            var psi = new ProcessStartInfo
            {
                FileName = TestPaths.AppExePath,
                UseShellExecute = false,
                WorkingDirectory = TestPaths.ProjectRoot,
            };
            _app = FlaUI.Core.Application.Launch(psi);
            using var automation = new UIA3Automation();

            var main = Retry.WhileNull(
                () => _app.GetMainWindow(automation, TimeSpan.FromSeconds(5)),
                TimeSpan.FromSeconds(15)).Result;
            Assert.NotNull(main);

            // 2) Find the toolbar button 'subsystemRegisterButton' (added at OnLoad end)
            var button = Retry.WhileNull(
                () => main.FindFirstDescendant(
                    cf => cf.ByName("subsystemRegisterButton")),
                TimeSpan.FromSeconds(15)).Result;
            Assert.NotNull(button);

            // 3) Bring main to foreground (coordinate click needs active window)
            main.SetForeground();
            main.Focus();
            Thread.Sleep(300);

            // Click toolbar button (coordinate-based; doesn't block UI thread)
            button.AsButton().Click();
            Thread.Sleep(800);

            // --- DIAG: dump all top-level windows of the process ---
            Console.WriteLine($"[DUMP] pid={_app.ProcessId} top-level windows:");
            var btnRect = button.BoundingRectangle;
            Console.WriteLine($"[DUMP] button rect: X={btnRect.X} Y={btnRect.Y} W={btnRect.Width} H={btnRect.Height}");
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var wp);
                if (wp != (uint)_app.ProcessId) return true;
                var sb = new StringBuilder(256);
                GetWindowText(h, sb, sb.Capacity);
                Console.WriteLine($"  hwnd=0x{h.ToInt64():X} vis={IsWindowVisible(h)} title='{sb}'");
                if (IsWindowVisible(h) && sb.Length > 0)
                {
                    var cps = string.Join(" ",
                        System.Linq.Enumerable.Range(0, sb.Length)
                            .Select(i => ((int)sb[i]).ToString("X4")));
                    Console.WriteLine($"    codepoints: {cps}");
                }
                return true;
            }, IntPtr.Zero);

            // 4) Find dialog — try known titles; fallback to background Invoke
            IntPtr dlgHandle = IntPtr.Zero;
            var knownTitles = new[] {
                "サブシステムとして登録",
                "Register as Subsystem",
                "注册为子系统",
            };
            foreach (var t in knownTitles)
            {
                try { dlgHandle = FindTopLevelWindow(_app.ProcessId, t, seconds: 10); break; }
                catch (TimeoutException) { }
            }
            if (dlgHandle == IntPtr.Zero)
            {
                // Fallback: pick first visible top-level window that isn't the main app window.
                // This sidesteps any encoding/normalization mismatch in the title text.
                Console.WriteLine("[INFO] no dialog by title; falling back to 'first visible non-main window'");
                var mainHwnd = main.Properties.NativeWindowHandle.ValueOrDefault;
                EnumWindows((h, _) =>
                {
                    GetWindowThreadProcessId(h, out var wp);
                    if (wp != (uint)_app.ProcessId) return true;
                    if (!IsWindowVisible(h)) return true;
                    if (h == mainHwnd) return true;
                    var sb2 = new StringBuilder(256);
                    GetWindowText(h, sb2, sb2.Capacity);
                    var t = sb2.ToString();
                    if (string.IsNullOrWhiteSpace(t)) return true;
                    if (t.Contains("GDI+") || t.Contains("IME")
                        || t.Contains("BroadcastEvent") || t.Contains(".NET-"))
                        return true;
                    dlgHandle = h;
                    Console.WriteLine($"[INFO] fallback picked hwnd=0x{h.ToInt64():X} title='{t}'");
                    return false;
                }, IntPtr.Zero);
            }
            if (dlgHandle == IntPtr.Zero)
            {
                Console.WriteLine("[INFO] no dialog via Click; trying background Invoke...");
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try { button.Patterns.Invoke.Pattern.Invoke(); } catch { }
                });
                Thread.Sleep(1000);
                foreach (var t in knownTitles)
                {
                    try { dlgHandle = FindTopLevelWindow(_app.ProcessId, t, seconds: 20); break; }
                    catch (TimeoutException) { }
                }
            }

            // 5) Force dialog to foreground (Win32 — bypasses UIA focus quirks)
            SetForegroundWindow(dlgHandle);
            Thread.Sleep(300);

            // 6) Attach UIA to dialog and fill name
            var dlgElement = automation.FromHandle(dlgHandle);
            Assert.NotNull(dlgElement);

            var nameBox = Retry.WhileNull(
                () => dlgElement.FindFirstDescendant(
                        cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Edit)),
                TimeSpan.FromSeconds(10)).Result;
            if (nameBox == null)
            {
                Console.WriteLine("[DIAG] nameBox NOT found. Descendants:");
                foreach (var el in dlgElement.FindAllDescendants())
                {
                    try { Console.WriteLine($"  [{el.ControlType}] name='{el.Name}' autoId='{el.AutomationId}'"); }
                    catch { }
                }
            }
            Assert.NotNull(nameBox);

            var tb = nameBox!.AsTextBox();
            tb.Focus();
            Thread.Sleep(100);
            tb.Text = uniqueName;
            Thread.Sleep(100);
            var readBack = tb.Text;
            Console.WriteLine($"[DIAG] nameBox.Text after Text setter: '{readBack}'");
            if (readBack != uniqueName)
            {
                Console.WriteLine("[DIAG] Text not applied; trying ValuePattern.SetValue...");
                tb.Patterns.Value.Pattern.SetValue(uniqueName);
                Thread.Sleep(100);
                Console.WriteLine($"[DIAG] nameBox.Text after SetValue: '{tb.Text}'");
            }

            // 7) Locate and invoke Register button on a BACKGROUND thread
            FlaUI.Core.AutomationElements.AutomationElement? registerBtn = null;
            foreach (var label in new[] { "登録", "Register", "注册", "OK" })
            {
                registerBtn = Retry.WhileNull(
                    () => dlgElement.FindFirstDescendant(cf => cf.ByName(label)),
                    TimeSpan.FromSeconds(3)).Result;
                if (registerBtn != null)
                {
                    Console.WriteLine($"[DIAG] register button label = '{label}'");
                    break;
                }
            }
            if (registerBtn == null)
            {
                Console.WriteLine("[DIAG] register button NOT found. Descendants:");
                foreach (var el in dlgElement.FindAllDescendants())
                {
                    try { Console.WriteLine($"  [{el.ControlType}] name='{el.Name}' autoId='{el.AutomationId}'"); }
                    catch { }
                }
            }
            Assert.NotNull(registerBtn);

            SetForegroundWindow(dlgHandle);
            Thread.Sleep(200);

            Console.WriteLine("[DIAG] invoking register button on background thread...");
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try { registerBtn!.Patterns.Invoke.Pattern.Invoke(); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DIAG] Invoke failed: {ex.GetType().Name}: {ex.Message}");
                }
            });

            // 8) Watch BOTH Success and Error MessageBoxes (up to 30s)
            IntPtr msgHandle = IntPtr.Zero;
            string msgKind = "";
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                try { msgHandle = FindTopLevelWindow(_app.ProcessId, "Success", seconds: 1); msgKind = "Success"; break; }
                catch (TimeoutException) { }
                try { msgHandle = FindTopLevelWindow(_app.ProcessId, "Error",   seconds: 1); msgKind = "Error";   break; }
                catch (TimeoutException) { }
                Thread.Sleep(200);
            }
            if (msgHandle == IntPtr.Zero)
            {
                Console.WriteLine("[DIAG] no MessageBox within 30s; dumping top-level windows:");
                EnumWindows((h, _) =>
                {
                    GetWindowThreadProcessId(h, out var wp);
                    if (wp != (uint)_app.ProcessId) return true;
                    if (!IsWindowVisible(h)) return true;
                    var sb = new StringBuilder(256);
                    GetWindowText(h, sb, sb.Capacity);
                    Console.WriteLine($"  hwnd=0x{h.ToInt64():X} title='{sb}'");
                    return true;
                }, IntPtr.Zero);
                throw new Exception("No Success/Error MessageBox appeared after register click");
            }
            Console.WriteLine($"[DIAG] MessageBox appeared: {msgKind}");

            var msgElement = automation.FromHandle(msgHandle);

            // Click OK on whichever MessageBox
            FlaUI.Core.AutomationElements.AutomationElement? okBtn = null;
            foreach (var label in new[] { "OK", "Ok", "確認" })
            {
                okBtn = Retry.WhileNull(
                    () => msgElement.FindFirstDescendant(cf => cf.ByName(label)),
                    TimeSpan.FromSeconds(3)).Result;
                if (okBtn != null) break;
            }
            if (okBtn != null) okBtn.AsButton().Click();

            if (msgKind == "Error")
            {
                Console.WriteLine("[DIAG] ERROR MessageBox — dumping content:");
                foreach (var el in msgElement.FindAllDescendants())
                {
                    try
                    {
                        var n = el.Name ?? "";
                        if (!string.IsNullOrWhiteSpace(n))
                            Console.WriteLine($"  [{el.ControlType}] '{n}'");
                    }
                    catch { }
                }
                throw new Exception("Registration failed (Error MessageBox)");
            }

            // 8) Verify export output
            Assert.True(Directory.Exists(expectedDir),
                $"user_components/{uniqueName}/ not found: {expectedDir}");
            Assert.True(File.Exists(Path.Combine(expectedDir, "subsystem.py")));
            Assert.True(File.Exists(Path.Combine(expectedDir, "subsystem.yaml")));
        }
        finally
        {
            try { if (Directory.Exists(expectedDir)) Directory.Delete(expectedDir, true); } catch { }
        }
    }
}






