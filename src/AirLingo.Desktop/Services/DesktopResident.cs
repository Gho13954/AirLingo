using AirLingo.Desktop.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AirLingo.Desktop.Services
{
    public sealed class DesktopResident : IDisposable
    {
        private readonly Application _app;
        private readonly MainWindow _window;
        private readonly IActivatableLifetime? _activation;
        private readonly TrayIcon _tray;
        private bool _disposed;

        public DesktopResident(Application app, MainWindow window, Action exit)
        {
            _app = app; _window = window;
            var menu = new NativeMenu();
            var show = new NativeMenuItem("显示窗口");
            var capture = new NativeMenuItem("截图");
            var quit = new NativeMenuItem("退出 AirLingo");
            show.Click += (_, _) => window.ShowInForeground();
            capture.Click += (_, _) => window.CaptureFromMenu();
            quit.Click += (_, _) => exit();
            menu.Items.Add(show); menu.Items.Add(capture);
            menu.Items.Add(new NativeMenuItemSeparator()); menu.Items.Add(quit);
            _tray = new TrayIcon { Icon = CreateIcon(), ToolTipText = "AirLingo", Menu = menu, IsVisible = true };
            if (OperatingSystem.IsMacOS()) MacOSProperties.SetIsTemplateIcon(_tray, true);
            _tray.Clicked += ShowWindow;
            TrayIcon.SetIcons(app, new TrayIcons { _tray });
            window.Closing += WindowClosing;
            _activation = app.TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime;
            if (_activation != null) _activation.Activated += Activated;
        }

        private void ShowWindow(object? sender, EventArgs e) => _window.ShowInForeground();
        private void Activated(object? sender, ActivatedEventArgs e)
        {
            if (e.Kind == ActivationKind.Reopen) _window.ShowInForeground();
        }

        private void WindowClosing(object? sender, WindowClosingEventArgs e)
        {
            // Explicit Quit and OS shutdown must still release workers and registrations.
            if (e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown) return;
            e.Cancel = true;
            _window.HideToBackground();
        }

        private static WindowIcon CreateIcon()
        {
            if (!OperatingSystem.IsMacOS())
            {
                using var asset = AssetLoader.Open(new Uri("avares://AirLingo/Assets/airlingo.ico"));
                return new WindowIcon(asset);
            }
            // A transparent, monochrome version of the two speech bubbles. macOS
            // applies the correct menu-bar color through its template-image support.
            using var bitmap = new RenderTargetBitmap(new PixelSize(44, 44), new Vector(96, 96));
            using (var context = bitmap.CreateDrawingContext())
            using (context.PushTransform(Matrix.CreateScale(2, 2)))
            {
                var pen = new Pen(Brushes.Black, 1.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                context.DrawGeometry(null, pen, Geometry.Parse("M15 10 H18 Q20 10 20 12 V17 Q20 19 18 19 H17 V21 L14 19 H11 Q9 19 9 17 M4 2 H13 Q15 2 15 4 V11 Q15 13 13 13 H8 L4 16 V13 Q2 13 2 11 V4 Q2 2 4 2 M5 6 H12 M5 9 H10"));
            }
            using var stream = new MemoryStream();
            bitmap.Save(stream, new PngBitmapEncoderOptions()); stream.Position = 0;
            return new WindowIcon(stream);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _window.Closing -= WindowClosing;
            _tray.Clicked -= ShowWindow;
            if (_activation != null) _activation.Activated -= Activated;
            TrayIcon.SetIcons(_app, null); // Disposes the old icon and its native menu.
        }
    }
}
