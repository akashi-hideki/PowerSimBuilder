
from pathlib import Path

path = Path("tests/PowerSimBuilder.UITests/ScreenshotHelper.cs")

raw = path.read_bytes()
bom = raw.startswith(b"\xef\xbb\xbf")
text = raw.decode("utf-8-sig")

newline = "\r\n" if "\r\n" in text else "\n"
text = text.replace("\r\n", "\n").replace("\r", "\n")

# Ensure expected original implementation.
if "Capture.Element(element).ToFile(path);" not in text:
    raise SystemExit("Original Capture.Element call not found. No changes made.")

if "private static extern bool PrintWindow(" in text:
    raise SystemExit("PrintWindow is already implemented. No changes made.")

# Add System.Drawing namespaces.
text = text.replace(
    "using System;\n",
    "using System;\nusing System.Drawing;\nusing System.Drawing.Imaging;\n",
    1,
)

# Add actual Win32 capture APIs.
anchor = "        private const int SW_MAXIMIZE = 3;\n"

native_api = """        private const int SW_MAXIMIZE = 3;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(
            IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PrintWindow(
            IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll")]
        private static extern bool UpdateWindow(IntPtr hWnd);
"""

if text.count(anchor) != 1:
    raise SystemExit("SW_MAXIMIZE insertion point not unique.")

text = text.replace(anchor, native_api, 1)

# Ensure the window has been repainted before capturing.
old_foreground = """                SetForegroundWindow(hwnd);
                System.Threading.Thread.Sleep(700);
"""

new_foreground = """                SetForegroundWindow(hwnd);
                UpdateWindow(hwnd);
                System.Threading.Thread.Sleep(maximize ? 1200 : 700);
"""

if text.count(old_foreground) != 1:
    raise SystemExit("BringToFront insertion point not unique.")

text = text.replace(old_foreground, new_foreground, 1)

# Replace the actual capture implementation.
old_capture = """        public static string CaptureElement(AutomationElement element, string name)
        {
            var path = Path.Combine(OutputDir, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            Capture.Element(element).ToFile(path);
            Console.WriteLine($"[Screenshot] {path}");
            return path;
        }
"""

new_capture = """        public static string CaptureElement(AutomationElement element, string name)
        {
            IntPtr hwnd = element.Properties.NativeWindowHandle.ValueOrDefault;

            if (hwnd == IntPtr.Zero)
                throw new InvalidOperationException(
                    "Screenshot target has no native window handle.");

            if (!GetWindowRect(hwnd, out RECT rect))
                throw new InvalidOperationException(
                    $"GetWindowRect failed. Win32 error={Marshal.GetLastWin32Error()}");

            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;

            if (width <= 0 || height <= 0)
                throw new InvalidOperationException(
                    $"Invalid window size: {width} x {height}");

            var path = Path.Combine(
                OutputDir,
                $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.png");

            using (var bitmap = new Bitmap(
                width, height, PixelFormat.Format32bppArgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.Black);

                    IntPtr hdc = graphics.GetHdc();
                    bool success;

                    try
                    {
                        // nFlags = 0 captures the entire target window.
                        // It does not copy the desktop rectangle.
                        success = PrintWindow(hwnd, hdc, 0);
                    }
                    finally
                    {
                        graphics.ReleaseHdc(hdc);
                    }

                    if (!success)
                        throw new InvalidOperationException(
                            $"PrintWindow failed. Win32 error={Marshal.GetLastWin32Error()}");
                }

                bitmap.Save(path, ImageFormat.Png);
            }

            Console.WriteLine(
                $"[Screenshot] PrintWindow: {path} ({width} x {height})");

            return path;
        }
"""

if text.count(old_capture) != 1:
    raise SystemExit("CaptureElement implementation not unique.")

text = text.replace(old_capture, new_capture, 1)

# Correct the old misleading documentation.
text = text.replace(
    "PrintWindow API でウィンドウ内容を直接キャプチャ（他ウィンドウに隠れていてもOK）。",
    "Win32 PrintWindow API で対象ウィンドウ自体をキャプチャ。",
    1,
)

text = text.replace(
    "PrintWindow キャプチャ（推奨）",
    "PrintWindow キャプチャ（推奨）",
    1,
)

# Preserve original encoding and line endings.
output = text.replace("\n", newline).encode("utf-8")
if bom:
    output = b"\xef\xbb\xbf" + output

path.write_bytes(output)

print("[OK] ScreenshotHelper.cs now uses actual Win32 PrintWindow.")
print("[OK] Desktop-region Capture.Element is no longer used.")
