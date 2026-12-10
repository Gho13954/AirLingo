using AirLingo.Common;
using Avalonia;
using System.Runtime.InteropServices;

namespace AirLingo.Desktop
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--ocr-worker") return AirLingo.Service.OcrRuntime.RunWorker(args[1]);
            FileStream instance;
            try
            {
                // File sharing works across macOS launch/terminal sessions, unlike a
                // session-scoped named mutex. The OS releases the lock after a crash.
                instance = new FileStream(Path.Combine(new AppPaths().Root, "instance.lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) { return 0; }
            using (instance)
            {
                // Avalonia 12's macOS display-link timer cannot initialize with zero
                // active displays (for example when launching with the laptop lid shut).
                // Wait without loading the UI or models, then initialize once on wake.
                if (OperatingSystem.IsMacOS())
                {
                    while (CGGetActiveDisplayList(0, IntPtr.Zero, out uint displays) == 0 && displays == 0)
                        Thread.Sleep(1000);
                }
                return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
        }

        [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
        private static extern int CGGetActiveDisplayList(uint maxDisplays, IntPtr displays, out uint displayCount);

        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = false }).LogToTrace();
    }
}
