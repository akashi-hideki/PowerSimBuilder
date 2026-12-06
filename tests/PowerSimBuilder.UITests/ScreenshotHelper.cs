using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;

namespace PowerSimBuilder.UITests
{
    /// <summary>
    /// スクリーンショット撮影ヘルパー（ローカル専用）。
    /// - BringToFront: SetForegroundWindow でウィンドウを前面化
    /// - CaptureElement: PrintWindow で他ウィンドウに隠れていても内容を取得
    /// </summary>
    public static class ScreenshotHelper
    {
        public static readonly string OutputDir =
            Path.Combine(AppContext.BaseDirectory, "Screenshots");

        static ScreenshotHelper()
        {
            Directory.CreateDirectory(OutputDir);
        }

        // Win32: ウィンドウを前面化
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        private const int SW_RESTORE = 9;
        private const int SW_MAXIMIZE = 3;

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

        /// <summary>ウィンドウを前面に持ってくる（他ウィンドウを押し退ける）</summary>
        public static void BringToFront(Window window, bool maximize = false)
        {
            try
            {
                var hwnd = window.Properties.NativeWindowHandle.ValueOrDefault;
                if (hwnd == IntPtr.Zero)
                {
                    Console.WriteLine("[Screenshot] WARN: hwnd == 0, focus may fail");
                    return;
                }

                ShowWindow(hwnd, maximize ? SW_MAXIMIZE : SW_RESTORE);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                UpdateWindow(hwnd);
                System.Threading.Thread.Sleep(maximize ? 1200 : 700);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Screenshot] BringToFront failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Win32 PrintWindow API で対象ウィンドウ自体をキャプチャ。
        /// これが最も確実。BitBlt ベースの Capture.Screen / Capture.Rectangle は使わない。
        /// </summary>
        public static string CaptureElement(AutomationElement element, string name)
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

        /// <summary>ウィンドウを前面化 → PrintWindow キャプチャ（推奨）</summary>
        public static string CaptureWindow(Window window, string name, bool maximize = false)
        {
            BringToFront(window, maximize);
            return CaptureElement(window, name);
        }

        // ────────────────────────────────────────────────────────────
        // 以下は後方互換（使わない方が良い: BitBlt ベース）
        // ────────────────────────────────────────────────────────────
        public static string CaptureScreen(string name)
        {
            var path = Path.Combine(OutputDir, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            Capture.Screen().ToFile(path);
            Console.WriteLine($"[Screenshot] {path}  (Screen/BitBlt)");
            return path;
        }

        public static string CaptureElementWithBorder(
            AutomationElement element, string name, int padding = 8)
        {
            // 旧 API: 互換のため維持。中身は CaptureElement と同じ PrintWindow に変更
            return CaptureElement(element, name);
        }

        /// <summary>ウィンドウを最大化してから待機</summary>
        public static void MaximizeAndWait(Window window, int delayMs = 500)
        {
            window.Patterns.Window.PatternOrDefault?.SetWindowVisualState(
                FlaUI.Core.Definitions.WindowVisualState.Maximized);
            System.Threading.Thread.Sleep(delayMs);
        }
    }
}