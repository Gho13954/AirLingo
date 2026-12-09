using AirLingo.Desktop.ViewModels;
using AirLingo.Desktop.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AirLingo.Desktop.Views
{
    public sealed partial class MainWindow : Window
    {
        private MainViewModel ViewModel => (MainViewModel)DataContext!;
        private MainViewModel? _subscribed;
        private bool _syncSelection;
        public MainWindow()
        {
            InitializeComponent();
            DataContextChanged += (_, _) =>
            {
                if (_subscribed != null)
                {
                    _subscribed.NotificationRequested -= ShowNotification;
                    _subscribed.DeleteConfirmationRequested -= ConfirmDeleteAsync;
                }
                _subscribed = DataContext as MainViewModel;
                if (_subscribed != null)
                {
                    _subscribed.NotificationRequested += ShowNotification;
                    _subscribed.DeleteConfirmationRequested += ConfirmDeleteAsync;
                }
            };
            Opened += (_, _) => UpdateThemeIcon();
            Feedback.DialogVisibilityChanged += open => MainShell.IsEnabled = !open;
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (!Feedback.IsDialogOpen) return;
                if (e.Key == Key.Escape) Feedback.CloseDialog();
                else if (e.Key == Key.Enter && !Feedback.IsConfirmationOpen) { Feedback.CloseDialog(); e.Handled = true; }
                if (e.Key == Key.Escape || e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)) e.Handled = true;
            }, RoutingStrategies.Tunnel);
            Closed += (_, _) =>
            {
                Feedback.CloseDialog();
                if (_subscribed != null)
                {
                    _subscribed.NotificationRequested -= ShowNotification;
                    _subscribed.DeleteConfirmationRequested -= ConfirmDeleteAsync;
                }
            };
            ActualThemeVariantChanged += (_, _) => UpdateThemeIcon();
            AddHandler(Button.ClickEvent, AnimateButton, RoutingStrategies.Bubble, handledEventsToo: true);
            HistoryGrid.SelectionChanged += (_, _) =>
            {
                if (_syncSelection || DataContext is not MainViewModel vm) return;
                foreach (var row in vm.History) row.IsSelected = HistoryGrid.SelectedItems.Contains(row);
            };
            HistoryGrid.AddHandler(PointerPressedEvent, HistoryPointerPressed, RoutingStrategies.Tunnel);
        }

        private void ShowNotification(FeedbackRequest request)
        {
            if (request.IsToast && !ViewModel.IsTranslator) return;
            Feedback.Show(request);
        }

        private Task<bool> ConfirmDeleteAsync(int count) => Feedback.ConfirmDeleteAsync(count);

        private void UpdateThemeIcon() => ThemeIcon.Kind = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? "Sun" : "Moon";

        private static void AnimateButton(object? sender, RoutedEventArgs e)
        {
            if (e.Source is Button button)
                foreach (var icon in button.GetVisualDescendants().OfType<ActionIcon>()) icon.Animate();
        }

        private void HistoryPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Source is not Avalonia.Visual visual || !e.GetCurrentPoint(HistoryGrid).Properties.IsLeftButtonPressed) return;
            var checkBox = visual as CheckBox ?? visual.GetVisualAncestors().OfType<CheckBox>().FirstOrDefault();
            var gridRow = visual as DataGridRow ?? visual.GetVisualAncestors().OfType<DataGridRow>().FirstOrDefault();
            if (gridRow?.DataContext is not HistoryRow row) return;
            row.IsSelected = !row.IsSelected;
            SyncGridSelection();
            if (checkBox != null) checkBox.Focus();
            else HistoryGrid.Focus();
            e.Handled = true;
        }

        private void SyncGridSelection()
        {
            _syncSelection = true;
            try
            {
                HistoryGrid.SelectedItems.Clear();
                foreach (var row in ViewModel.History.Where(x => x.IsSelected)) HistoryGrid.SelectedItems.Add(row);
            }
            finally { _syncSelection = false; }
        }

        private void SelectAllHistory(object? sender, RoutedEventArgs e) { ViewModel.SelectAllHistory(); SyncGridSelection(); }
        private void SelectHistoryRow(object? sender, RoutedEventArgs e) => SyncGridSelection();
        private void ShowTranslator(object? sender, RoutedEventArgs e) => ViewModel.Page = 0;
        private void GoToTranslator(object? sender, RoutedEventArgs e)
        {
            Feedback.CloseToast();
            ViewModel.RefreshPagesCommand.Execute(null);
        }
        private void ShowHistory(object? sender, RoutedEventArgs e) { Feedback.CloseToast(); ViewModel.Page = 1; }
        private void ShowSettings(object? sender, RoutedEventArgs e) { Feedback.CloseToast(); ViewModel.Page = 2; }
        private async void ToggleTheme(object? sender, RoutedEventArgs e)
        {
            ViewModel.ThemeIndex = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? 1 : 2;
            try { await ViewModel.SaveAppearanceAsync(); }
            catch (Exception error) { ViewModel.ReportError(error); }
        }

        private async void PasteText(object? sender, RoutedEventArgs e)
        {
            try
            {
                string? text = Clipboard == null ? null : await Clipboard.TryGetTextAsync();
                if (string.IsNullOrWhiteSpace(text))
                {
                    ViewModel.NotifyNotice("无内容粘贴");
                    return;
                }
                if (!ViewModel.Busy)
                {
                    if (text.Length > 100000) throw new IOException("单次最多支持 100,000 个字符。");
                    ViewModel.SourceText = text;
                    ViewModel.Notify("已粘贴");
                }
            }
            catch (Exception error) { ViewModel.ReportError(error); }
        }

        private async void CopyTranslation(object? sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard == null) return;
                await Clipboard.SetTextAsync(ViewModel.TranslatedText);
                ViewModel.Notify("已复制");
            }
            catch (Exception error) { ViewModel.ReportError(error); }
        }

        private async void ImportText(object? sender, RoutedEventArgs e)
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "导入", AllowMultiple = false, FileTypeFilter = [new("文本文件") { Patterns = ["*.txt", "*.md"] }] });
                if (files.Count == 0) { ViewModel.NotifyNotice("取消导入"); return; }
                if (ViewModel.Busy) return;
                await using var stream = await files[0].OpenReadAsync();
                using var reader = new StreamReader(stream);
                char[] buffer = new char[100001];
                int count = await reader.ReadBlockAsync(buffer);
                if (count > 100000) throw new IOException("单次最多支持 100,000 个字符，请拆分文本后导入。");
                ViewModel.SourceText = new string(buffer, 0, count); ViewModel.Page = 0;
                ViewModel.Notify("导入成功");
            }
            catch (Exception error) { ViewModel.ReportError(error); }
        }

        private async void ExportTranslation(object? sender, RoutedEventArgs e)
        {
            try
            {
                string snapshot = ViewModel.TranslatedText;
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "导出", SuggestedFileName = $"AirLingo-{DateTime.Now:yyyyMMdd-HHmmss}.txt", DefaultExtension = "txt", FileTypeChoices = [new("文本文件") { Patterns = ["*.txt"] }] });
                if (file == null) { ViewModel.NotifyNotice("取消导出"); return; }
                await using var stream = await file.OpenWriteAsync();
                stream.SetLength(0);
                await using var writer = new StreamWriter(stream);
                await writer.WriteAsync(snapshot);
                ViewModel.Notify("导出成功");
            }
            catch (Exception error) { ViewModel.ReportError(error); }
        }

    }
}
