
from pathlib import Path

path = Path("tests/PowerSimBuilder.UITests/ScreenshotCaptureTests.cs")

raw = path.read_bytes()
bom = raw.startswith(b"\xef\xbb\xbf")
text = raw.decode("utf-8-sig")

newline = "\r\n" if "\r\n" in text else "\n"
text = text.replace("\r\n", "\n").replace("\r", "\n")

# Add Win32 interop namespaces.
if "using System.Runtime.InteropServices;" not in text:
    text = text.replace(
        "using System.IO;\n",
        "using System.IO;\n"
        "using System.Runtime.InteropServices;\n"
        "using System.Text;\n",
        1,
    )

# Add the same editor detection strategy used by SmokeTests.WaitForEditor.
anchor = (
    "        public ScreenshotCaptureTests(ITestOutputHelper output) => _out = output;\n"
)

helper = r'''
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
'''

if text.count(anchor) != 1:
    raise SystemExit("Constructor insertion point not unique. No changes made.")

text = text.replace(anchor, anchor + helper, 1)

# Change only Snap 2 to capture the independently opened Python Editor.
old = '''            var win = app.GetMainWindow(automation, TimeSpan.FromSeconds(20));
            Assert.NotNull(win);
            System.Threading.Thread.Sleep(3000);

            var path = ScreenshotHelper.CaptureWindow(win, "02_python_editor", maximize: true);
'''

new = '''            // GetMainWindow returns the main canvas, not the separate Python Editor.
            var mainWindow = app.GetMainWindow(
                automation, TimeSpan.FromSeconds(20));
            Assert.NotNull(mainWindow);

            var win = WaitForEditor(automation, 20, app.ProcessId);
            Assert.NotNull(win);
            System.Threading.Thread.Sleep(3000);

            var path = ScreenshotHelper.CaptureWindow(
                win, "02_python_editor", maximize: true);
'''

if text.count(old) != 1:
    raise SystemExit("Snap 2 target not unique. No changes made.")

text = text.replace(old, new, 1)

output = text.replace("\n", newline).encode("utf-8")
if bom:
    output = b"\xef\xbb\xbf" + output

path.write_bytes(output)

print("[OK] Snap 2 now targets the separate Python Editor window.")
print("[OK] Snap 1 and Snap 3 remain unchanged.")
