using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SkiaSharp;

namespace AirLingo.Desktop.Services
{
    public static class ScreenCapture
    {
        public static async Task<byte[]?> CaptureAsync(Window owner, CancellationToken token)
        {
            bool visible = owner.IsVisible;
            bool activateOwner = false;
            try
            {
                if (visible) owner.Hide();
                await Task.Delay(180, token);
                if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows())
                {
                    var selection = new TaskCompletionSource<PixelRect?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var overlays = new List<CaptureOverlay>();
                    try
                    {
                        foreach (var screen in owner.Screens.All)
                        {
                            // macOS desktop coordinates use Cocoa points (Scaling = 1).
                            // Windows screen bounds use physical pixels, converted here to window units.
                            var overlay = new CaptureOverlay(rect => selection.TrySetResult(rect))
                            {
                                Width = screen.Bounds.Width / screen.Scaling, Height = screen.Bounds.Height / screen.Scaling,
                                Position = screen.Bounds.Position
                            };
                            overlays.Add(overlay); overlay.Show();
                        }
                        using var cancel = token.Register(() => selection.TrySetCanceled(token));
                        PixelRect? area = await selection.Task;
                        foreach (var overlay in overlays) overlay.Close();
                        if (area == null) { activateOwner = true; return null; }
                        await Task.Delay(100, token); // Let the compositor remove the selection surface.
                        byte[] image = OperatingSystem.IsMacOS()
                            ? await MacCaptureAsync(area.Value, token)
                            : await Task.Run(() => WindowsCapture(area.Value), token);
                        activateOwner = true;
                        return image;
                    }
                    finally { foreach (var overlay in overlays) overlay.Close(); }
                }
                throw new PlatformNotSupportedException("截图暂时支持 Windows 和 macOS。");
            }
            finally
            {
                if (!token.IsCancellationRequested)
                    RestoreOwner(owner, activateOwner);
            }
        }

        internal static void RestoreOwner(Window owner, bool activate)
        {
            bool showActivated = owner.ShowActivated;
            try
            {
                owner.ShowActivated = activate;
                owner.Show();
                if (activate)
                {
                    owner.WindowState = WindowState.Normal;
                    owner.Activate();
                }
                else if (OperatingSystem.IsMacOS() && owner.TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" } handle)
                {
                    // ShowActivated=false still calls orderFront on macOS. Keep our window
                    // behind the system permission dialog, which may outlive screencapture.
                    OrderBack(handle.Handle, RegisterSelector("orderBack:"), IntPtr.Zero);
                }
            }
            finally { owner.ShowActivated = showActivated; }
        }

        [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
        private static extern IntPtr RegisterSelector(string name);
        [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
        private static extern void OrderBack(IntPtr window, IntPtr selector, IntPtr sender);

        private static async Task<byte[]> MacCaptureAsync(PixelRect area, CancellationToken token)
        {
            string directory = Path.Combine(Path.GetTempPath(), "AirLingo-capture-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string file = Path.Combine(directory, "selection.png");
            try
            {
                var info = new ProcessStartInfo("/usr/sbin/screencapture")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                // Use the selected desktop rectangle; the application draws the blue border without labels.
                string rectangle = FormattableString.Invariant($"{area.X},{area.Y},{area.Width},{area.Height}");
                foreach (string arg in new[] { "-x", "-r", "-R", rectangle, "-t", "png", file }) info.ArgumentList.Add(arg);
                using var process = Process.Start(info) ?? throw new IOException("无法打开系统截图工具。");
                Task<string> diagnostics = process.StandardError.ReadToEndAsync();
                string error;
                using var cancel = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
                try { await process.WaitForExitAsync(token); }
                finally
                {
                    if (!process.HasExited) process.Kill(true);
                    await process.WaitForExitAsync(CancellationToken.None);
                    error = await diagnostics;
                }
                token.ThrowIfCancellationRequested();
                ValidateCaptureResult(process.ExitCode, error, File.Exists(file));
                var image = new FileInfo(file);
                if (image.Length == 0) throw new IOException("截图文件为空，请重新框选。");
                if (image.Length > 32 * 1024 * 1024) throw new IOException("截图范围过大，请缩小范围。");
                return await File.ReadAllBytesAsync(file, token);
            }
            finally { Directory.Delete(directory, recursive: true); }
        }

        private static void ValidateCaptureResult(int exitCode, string error, bool hasImage)
        {
            if (exitCode == 0 && hasImage) return;
            if (error.Contains("permission", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("not authorized", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("not permitted", StringComparison.OrdinalIgnoreCase))
                throw new IOException("系统未允许截图，请在“隐私与安全性 → 屏幕与系统音频录制”中授权 AirLingo 后重新打开应用。");
            // Cancellation finishes in the overlay or through the token, before reading a capture result.
            throw new IOException("系统截图未完成，请重新框选，并确认系统设置中已允许 AirLingo 录制屏幕。");
        }

        private static byte[] WindowsCapture(PixelRect area)
        {
            if (area.Width < 3 || area.Height < 3) return [];
            if ((long)area.Width * area.Height > 32_000_000) throw new IOException("截图范围过大，请缩小范围。");
            IntPtr desktop = GetDC(IntPtr.Zero), memory = IntPtr.Zero, bitmap = IntPtr.Zero, previous = IntPtr.Zero;
            try
            {
                memory = CreateCompatibleDC(desktop);
                var header = new BitmapInfo { Size = 40, Width = area.Width, Height = -area.Height, Planes = 1, BitCount = 32 };
                bitmap = CreateDIBSection(desktop, ref header, 0, out IntPtr pixels, IntPtr.Zero, 0);
                if (desktop == IntPtr.Zero || memory == IntPtr.Zero || bitmap == IntPtr.Zero) throw new IOException("无法创建截图缓冲区。");
                previous = SelectObject(memory, bitmap);
                if (!BitBlt(memory, 0, 0, area.Width, area.Height, desktop, area.X, area.Y, 0x40CC0020)) throw new IOException("无法读取屏幕画面。");
                GdiFlush();
                using var image = new SKBitmap();
                image.InstallPixels(new SKImageInfo(area.Width, area.Height, SKColorType.Bgra8888, SKAlphaType.Opaque), pixels, area.Width * 4);
                using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
                return encoded.ToArray();
            }
            finally
            {
                if (previous != IntPtr.Zero) SelectObject(memory, previous);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (memory != IntPtr.Zero) DeleteDC(memory);
                if (desktop != IntPtr.Zero) ReleaseDC(IntPtr.Zero, desktop);
            }
        }

        private sealed class CaptureOverlay : Window
        {
            private readonly SelectionSurface _surface = new();
            private readonly Action<PixelRect?> _complete;
            private Point? _start;
            public CaptureOverlay(Action<PixelRect?> complete)
            {
                _complete = complete;
                WindowDecorations = WindowDecorations.None; CanResize = false; ShowInTaskbar = false; Topmost = true;
                TransparencyLevelHint = [WindowTransparencyLevel.Transparent]; Background = Brushes.Transparent;
                Cursor = new Cursor(StandardCursorType.Cross); Content = _surface;
                KeyDown += (_, e) => { if (e.Key == Key.Escape) { _complete(null); e.Handled = true; } };
                PointerPressed += (_, e) =>
                {
                    if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) { _complete(null); return; }
                    if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                    _start = e.GetPosition(_surface); e.Pointer.Capture(_surface);
                };
                PointerMoved += (_, e) =>
                {
                    if (_start is Point start) { _surface.Selection = new Rect(start, Clamp(e.GetPosition(_surface))).Normalize(); _surface.InvalidateVisual(); }
                };
                PointerReleased += (_, e) =>
                {
                    if (_start is not Point start || e.InitialPressMouseButton != MouseButton.Left) return;
                    e.Pointer.Capture(null); _start = null;
                    var rect = new Rect(start, Clamp(e.GetPosition(_surface))).Normalize();
                    if (rect.Width < 3 || rect.Height < 3) { _complete(null); return; }
                    var topLeft = _surface.PointToScreen(rect.TopLeft); var bottomRight = _surface.PointToScreen(rect.BottomRight);
                    _complete(new PixelRect(topLeft, bottomRight));
                };
                Opened += (_, _) => Activate();
            }
            private Point Clamp(Point point) => new(Math.Clamp(point.X, 0, _surface.Bounds.Width), Math.Clamp(point.Y, 0, _surface.Bounds.Height));
        }

        private sealed class SelectionSurface : Control
        {
            public Rect Selection { get; set; }
            public override void Render(DrawingContext context)
            {
                var size = Bounds.Size; var r = Selection;
                var dim = new SolidColorBrush(Color.FromArgb(85, 0, 0, 0));
                // A nearly transparent fill keeps pointer hit-testing active inside the selection.
                context.FillRectangle(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), new Rect(size));
                context.FillRectangle(dim, new Rect(0, 0, size.Width, r.Top));
                context.FillRectangle(dim, new Rect(0, r.Bottom, size.Width, Math.Max(0, size.Height - r.Bottom)));
                context.FillRectangle(dim, new Rect(0, r.Top, r.Left, r.Height));
                context.FillRectangle(dim, new Rect(r.Right, r.Top, Math.Max(0, size.Width - r.Right), r.Height));
                if (r.Width > 0 && r.Height > 0) context.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 2), r);
            }
        }

        [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
        {
            public uint Size; public int Width; public int Height; public ushort Planes; public ushort BitCount;
            public uint Compression; public uint SizeImage; public int XPelsPerMeter; public int YPelsPerMeter; public uint ClrUsed; public uint ClrImportant;
        }
        [DllImport("user32")] private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr pixels, IntPtr section, uint offset);
        [DllImport("gdi32")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
        [DllImport("gdi32")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, uint rop);
    }
}
