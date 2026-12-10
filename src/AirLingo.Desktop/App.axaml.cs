using AirLingo.Common;
using AirLingo.Desktop.ViewModels;
using AirLingo.Desktop.Views;
using AirLingo.Service;
using AirLingo.Desktop.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace AirLingo.Desktop
{
    public sealed partial class App : Application
    {
        private string _themePreference = "System";

        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
            if (PlatformSettings is { } settings) settings.ColorValuesChanged += SystemColorsChanged;
            ApplyThemePreference("System");
        }

        public void ApplyThemePreference(string preference)
        {
            _themePreference = preference;
            // Resolve System immediately. Returning to Default in Avalonia 12.1.1
            // clears the actual theme until the next system color notification.
            RequestedThemeVariant = preference switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark ? ThemeVariant.Dark : ThemeVariant.Light
            };
        }

        private void SystemColorsChanged(object? sender, PlatformColorValues e)
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(RefreshSystemTheme); return; }
            RefreshSystemTheme();
        }

        private void RefreshSystemTheme()
        {
            if (_themePreference == "System") ApplyThemePreference("System");
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var paths = new AppPaths();
                var runtime = new TranslationRuntime(paths);
                var window = new MainWindow();
                var shortcut = new GlobalShortcut(window);
                var showShortcut = new GlobalShortcut(window, "显示窗口");
                var ocr = new OcrRuntime(paths);
                var speech = new SpeechRuntime(paths);
                var viewModel = new MainViewModel(new LocalStore(paths), new TranslationService(runtime), runtime, shortcut, speech, showShortcut);
                runtime.StatusChanged += status => Avalonia.Threading.Dispatcher.UIThread.Post(() => viewModel.ModelStatus = status);
                window.DataContext = viewModel;
                window.AttachCapture(ocr, shortcut, showShortcut);
                desktop.MainWindow = window;
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var resident = new DesktopResident(this, window, () => desktop.Shutdown());
                var memoryTimer = Avalonia.Threading.DispatcherTimer.Run(() =>
                {
                    if (!window.IsVisible) return true;
                    long application = runtime.ApplicationWorkingSetBytes;
                    long model = runtime.ModelWorkingSetBytes;
                    long recognition = ocr.WorkingSetBytes;
                    long voice = speech.WorkingSetBytes;
                    viewModel.MemoryUsage = $"界面 {application / 1048576d:F0} MB · 模型 {model / 1048576d:F0} MB" + (recognition > 0 ? $" · 识字 {recognition / 1048576d:F0} MB" : "") + (voice > 0 ? $" · 语音 {voice / 1048576d:F0} MB" : "");
                    viewModel.MemoryTotal = $"{(application + model + recognition + voice) / 1048576d:F0} MB";
                    return true;
                }, TimeSpan.FromSeconds(2));
                window.Opened += async (_, _) => await viewModel.InitializeAsync();
                desktop.Exit += (_, _) =>
                {
                    if (PlatformSettings is { } settings) settings.ColorValuesChanged -= SystemColorsChanged;
                    resident.Dispose(); memoryTimer.Dispose(); shortcut.Dispose(); showShortcut.Dispose(); ocr.Dispose(); viewModel.Dispose(); speech.Dispose(); runtime.Dispose();
                };
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
