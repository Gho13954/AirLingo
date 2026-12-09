using AirLingo.Common;
using AirLingo.Desktop.ViewModels;
using AirLingo.Desktop.Views;
using AirLingo.Service;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AirLingo.Desktop
{
    public sealed partial class App : Application
    {
        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var paths = new AppPaths();
                var runtime = new TranslationRuntime(paths);
                var viewModel = new MainViewModel(new LocalStore(paths), new TranslationService(runtime), runtime);
                runtime.StatusChanged += status => Avalonia.Threading.Dispatcher.UIThread.Post(() => viewModel.ModelStatus = status);
                var window = new MainWindow { DataContext = viewModel };
                desktop.MainWindow = window;
                var memoryTimer = Avalonia.Threading.DispatcherTimer.Run(() =>
                {
                    long application = runtime.ApplicationWorkingSetBytes;
                    long model = runtime.ModelWorkingSetBytes;
                    viewModel.MemoryUsage = $"界面 {application / 1048576d:F0} MB · 模型 {model / 1048576d:F0} MB";
                    viewModel.MemoryTotal = $"{(application + model) / 1048576d:F0} MB";
                    return true;
                }, TimeSpan.FromSeconds(2));
                window.Opened += async (_, _) => await viewModel.InitializeAsync();
                desktop.Exit += (_, _) => { memoryTimer.Dispose(); viewModel.Dispose(); runtime.Dispose(); };
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
