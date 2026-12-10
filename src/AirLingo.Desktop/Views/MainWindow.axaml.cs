using AirLingo.Desktop.ViewModels;
using AirLingo.Desktop.Controls;
using Avalonia;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AirLingo.Desktop.Services;
using AirLingo.Interface;
using AirLingo.Service;

namespace AirLingo.Desktop.Views
{
    public sealed partial class MainWindow : Window
    {
        private MainViewModel ViewModel => (MainViewModel)DataContext!;
        private MainViewModel? _subscribed;
        private bool _syncSelection;
        private readonly CancellationTokenSource _captureLifetime = new();
        private CancellationTokenSource? _captureOperation;
        private OcrRuntime? _ocr;
        private IGlobalShortcut? _shortcut;
        private IGlobalShortcut? _showShortcut;
        private bool _applyingCapture;
        private bool _importingText;
        private bool _requestingMicrophone;
        public MainWindow()
        {
            InitializeComponent();
            TranslatorPanel.AddHandler(DragDrop.DragOverEvent, TextDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
            TranslatorPanel.AddHandler(DragDrop.DragLeaveEvent, (_, _) => TextDropHint.IsVisible = false);
            TranslatorPanel.AddHandler(DragDrop.DropEvent, TextDrop, RoutingStrategies.Bubble, handledEventsToo: true);
            VoicePanel.AddHandler(DragDrop.DragOverEvent, VoiceDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
            VoicePanel.AddHandler(DragDrop.DragLeaveEvent, (_, _) => VoiceDropHint.IsVisible = false);
            VoicePanel.AddHandler(DragDrop.DropEvent, VoiceDrop, RoutingStrategies.Bubble, handledEventsToo: true);
            PageTheme.RequestedThemeVariant = ActualThemeVariant;
            DataContextChanged += (_, _) =>
            {
                if (_subscribed != null)
                {
                    _subscribed.NotificationRequested -= ShowNotification;
                    _subscribed.DeleteConfirmationRequested -= ConfirmDeleteAsync;
                    _subscribed.PropertyChanged -= CaptureStateChanged;
                }
                _subscribed = DataContext as MainViewModel;
                if (_subscribed != null)
                {
                    _subscribed.NotificationRequested += ShowNotification;
                    _subscribed.DeleteConfirmationRequested += ConfirmDeleteAsync;
                    _subscribed.PropertyChanged += CaptureStateChanged;
                }
            };
            Opened += (_, _) => UpdateThemeIcon(false);
            Deactivated += (_, _) => EndShortcutRecording();
            Feedback.DialogVisibilityChanged += open => MainShell.IsEnabled = !open;
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (DataContext is not MainViewModel vm) return;
                if (vm.RecordingShortcut || vm.RecordingMinimizeShortcut || vm.RecordingShowShortcut)
                {
                    e.Handled = true;
                    if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
                    if (e.Key == Key.Escape && !vm.RecordingMinimizeShortcut) { EndShortcutRecording(); return; }
                    try
                    {
                        var binding = ShortcutBinding.Create(e.Key, e.KeyModifiers, allowEscape: vm.RecordingMinimizeShortcut);
                        if (vm.RecordingMinimizeShortcut) vm.MinimizeShortcut = binding.Value;
                        else if (vm.RecordingShowShortcut) vm.ShowShortcut = binding.Value;
                        else vm.ScreenshotShortcut = binding.Value;
                        EndShortcutRecording();
                    }
                    catch (ArgumentException error) { EndShortcutRecording(); ViewModel.ReportError(error); }
                    return;
                }
                if (e.Key == Key.Escape && _captureOperation != null) { _captureOperation.Cancel(); e.Handled = true; return; }
                if (!Feedback.IsDialogOpen) return;
                if (e.Key == Key.Escape) Feedback.CloseDialog();
                else if (e.Key == Key.Enter && !Feedback.IsConfirmationOpen) { Feedback.CloseDialog(); e.Handled = true; }
                if (e.Key == Key.Escape || e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)) e.Handled = true;
            }, RoutingStrategies.Tunnel);
            // Bubble after controls: Escape closes an open dropdown before minimizing.
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (DataContext is not MainViewModel vm || vm.RecordingShortcut || vm.RecordingMinimizeShortcut || vm.RecordingShowShortcut ||
                    Feedback.IsDialogOpen || _captureOperation != null) return;
                var binding = vm.AppliedMinimizeShortcut;
                if (binding == null || e.Key != binding.Key || e.KeyModifiers != binding.Modifiers) return;
                HideToBackground();
                e.Handled = true;
            }, RoutingStrategies.Bubble);
            Closed += (_, _) =>
            {
                ThemeTransition.Clear();
                _captureLifetime.Cancel(); _captureOperation?.Cancel();
                if (_shortcut != null) _shortcut.Pressed -= CaptureFromShortcut;
                if (_showShortcut != null) _showShortcut.Pressed -= ShowInForeground;
                Feedback.CloseDialog();
                if (_subscribed != null)
                {
                    _subscribed.NotificationRequested -= ShowNotification;
                    _subscribed.DeleteConfirmationRequested -= ConfirmDeleteAsync;
                    _subscribed.PropertyChanged -= CaptureStateChanged;
                }
            };
            ActualThemeVariantChanged += (_, _) => ChangePageTheme();
            PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty && !IsVisible) ThemeTransition.Clear();
            };
            AddHandler(Button.ClickEvent, AnimateButton, RoutingStrategies.Bubble, handledEventsToo: true);
            HistoryGrid.SelectionChanged += (_, _) =>
            {
                if (_syncSelection || DataContext is not MainViewModel vm) return;
                foreach (var row in vm.History) row.IsSelected = HistoryGrid.SelectedItems.Contains(row);
            };
            HistoryGrid.AddHandler(PointerPressedEvent, HistoryPointerPressed, RoutingStrategies.Tunnel);
        }

        public void AttachCapture(OcrRuntime ocr, IGlobalShortcut shortcut, IGlobalShortcut? showShortcut = null)
        {
            _ocr = ocr; _shortcut = shortcut; _showShortcut = showShortcut;
            shortcut.Pressed += CaptureFromShortcut;
            if (showShortcut != null) showShortcut.Pressed += ShowInForeground;
        }

        public void HideToBackground()
        {
            EndShortcutRecording();
            Feedback.CloseToast();
            foreach (var control in this.GetVisualDescendants().OfType<Control>())
                if (ToolTip.GetIsOpen(control)) ToolTip.SetIsOpen(control, false);
            Hide();
        }

        public void ShowInForeground()
        {
            // Do not cover the region selector or a system capture permission dialog.
            if (_captureOperation != null || _captureLifetime.IsCancellationRequested) return;
            ScreenCapture.RestoreOwner(this, activate: true);
        }

        public void CaptureFromMenu() => CaptureFromShortcut();

        private void CaptureStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!_applyingCapture && e.PropertyName is nameof(MainViewModel.SourceText) or nameof(MainViewModel.SourceLanguage) or nameof(MainViewModel.TargetLanguage))
                _captureOperation?.Cancel();
            if (e.PropertyName == nameof(MainViewModel.Page) && !ViewModel.IsSettings) EndShortcutRecording();
        }

        private void CaptureFromShortcut() => CaptureText(null, new RoutedEventArgs());
        private async void CaptureText(object? sender, RoutedEventArgs e)
        {
            if (_ocr == null || _captureLifetime.IsCancellationRequested || Feedback.IsDialogOpen || !ViewModel.CanCapture) return;
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(_captureLifetime.Token);
            _captureOperation = pending;
            ViewModel.ScreenshotBusy = true;
            long revision = ViewModel.InputRevision;
            try
            {
                Feedback.CloseToast();
                byte[]? png = await ScreenCapture.CaptureAsync(this, pending.Token);
                ViewModel.Page = 0;
                if (png == null || png.Length == 0) { ViewModel.NotifyNotice("取消截图"); return; }
                string text = await _ocr.RecognizeAsync(png, pending.Token);
                if (pending.IsCancellationRequested || revision != ViewModel.InputRevision) return;
                if (string.IsNullOrWhiteSpace(text)) { ViewModel.NotifyNotice("未识别到文字"); return; }
                _applyingCapture = true;
                try { ViewModel.ApplyRecognizedText(text, revision); }
                finally { _applyingCapture = false; }
            }
            catch (OperationCanceledException)
            {
                if (!_captureLifetime.IsCancellationRequested && revision == ViewModel.InputRevision)
                { ScreenCapture.RestoreOwner(this, activate: true); ViewModel.Page = 0; ViewModel.NotifyNotice(pending.IsCancellationRequested ? "取消截图" : "识字超时，请缩小截图范围"); }
            }
            catch (Exception error)
            {
                if (!_captureLifetime.IsCancellationRequested)
                {
                    if (!IsVisible) ScreenCapture.RestoreOwner(this, activate: false);
                    ViewModel.Page = 0;
                    ViewModel.ReportError(error);
                }
            }
            finally { _captureOperation = null; ViewModel.ScreenshotBusy = false; }
        }

        private void BeginShortcutRecording(object? sender, RoutedEventArgs e)
        {
            if (ViewModel.RecordingShortcut || ViewModel.RecordingMinimizeShortcut || ViewModel.RecordingShowShortcut) return;
            _shortcut?.Suspend(); _showShortcut?.Suspend();
            if (ReferenceEquals(sender, MinimizeShortcutRecorder)) ViewModel.RecordingMinimizeShortcut = true;
            else if (ReferenceEquals(sender, ShowShortcutRecorder)) ViewModel.RecordingShowShortcut = true;
            else ViewModel.RecordingShortcut = true;
        }
        private void ShortcutLostFocus(object? sender, RoutedEventArgs e) => EndShortcutRecording();
        private void EndShortcutRecording()
        {
            if (DataContext is not MainViewModel vm || (!vm.RecordingShortcut && !vm.RecordingMinimizeShortcut && !vm.RecordingShowShortcut)) return;
            vm.RecordingShortcut = false; vm.RecordingMinimizeShortcut = false; vm.RecordingShowShortcut = false;
            try { _shortcut?.Resume(); }
            catch (Exception error) { vm.ReportError(error); }
            try { _showShortcut?.Resume(); }
            catch (Exception error) { vm.ReportError(error); }
        }

        private void ClearShortcut(object? sender, RoutedEventArgs e)
        {
            EndShortcutRecording();
            switch ((sender as Button)?.Tag)
            {
                case "Screenshot": ViewModel.ScreenshotShortcut = ""; break;
                case "Hide": ViewModel.MinimizeShortcut = ""; break;
                case "Show": ViewModel.ShowShortcut = ""; break;
            }
        }

        private void ShowNotification(FeedbackRequest request)
        {
            if (request.IsToast && !ViewModel.IsTranslator && !ViewModel.IsVoice) return;
            Feedback.Show(request);
        }

        private Task<bool> ConfirmDeleteAsync(int count) => Feedback.ConfirmDeleteAsync(count);

        private void UpdateThemeIcon(bool animate) => ThemeIcon.ChangeTheme(ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? "Sun" : "Moon", animate);

        private void ChangePageTheme()
        {
            if (PageTheme.RequestedThemeVariant == ActualThemeVariant) return;
            if (IsVisible && PageSurface.Bounds.Width > 0)
            {
                var origin = ThemeIcon.TranslatePoint(new Point(ThemeIcon.Bounds.Width / 2, ThemeIcon.Bounds.Height / 2), PageSurface)
                    ?? new Point(PageSurface.Bounds.Width, 0);
                try { ThemeTransition.Prepare(PageRoot, origin, RenderScaling); }
                catch (Exception) { ThemeTransition.Clear(); } // Rendering effects must never prevent applying saved settings.
            }
            PageTheme.RequestedThemeVariant = ActualThemeVariant;
            UpdateThemeIcon(IsVisible);
            ThemeTransition.Start();
        }

        private static void AnimateButton(object? sender, RoutedEventArgs e)
        {
            if (e.Source is Button button)
                foreach (var icon in button.GetVisualDescendants().OfType<ActionIcon>())
                    if (icon.Kind is not ("Sun" or "Moon")) icon.Animate();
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
                await ImportTextFileAsync(files[0]);
            }
            catch (Exception error) { ViewModel.ReportError(error); }
        }

        private void ShowVoice(object? sender, RoutedEventArgs e) => ViewModel.Page = 3;
        private async void ToggleVoiceRecording(object? sender, RoutedEventArgs e)
        {
            if (ViewModel.Voice.Busy) { await ViewModel.Voice.StopAsync(); return; }
            if (_requestingMicrophone) return;
            _requestingMicrophone = true;
            try
            {
                if (!await MicrophonePermission.EnsureAsync())
                {
                    ViewModel.Voice.Notify("请在系统设置的隐私与安全性中允许 AirLingo 使用麦克风。", FeedbackKind.Error);
                    return;
                }
                if (_captureLifetime.IsCancellationRequested || !ViewModel.IsVoice) return;
                await ViewModel.Voice.RunAsync(null);
            }
            catch (Exception error) { ViewModel.Voice.Notify(error.Message, FeedbackKind.Error); }
            finally { _requestingMicrophone = false; }
        }

        private async void ImportVoice(object? sender, RoutedEventArgs e)
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "导入音频或视频", AllowMultiple = false, FileTypeFilter = [new("音频和视频") { Patterns = SpeechRuntime.Extensions.Select(x => "*" + x).ToArray() }] });
                if (files.Count == 0) { ViewModel.Voice.Notify("取消导入", FeedbackKind.Notice); return; }
                await ImportVoiceFileAsync(files[0]);
            }
            catch (Exception error) { ViewModel.Voice.Notify(error.Message, FeedbackKind.Error); }
        }
        private async Task ImportVoiceFileAsync(IStorageFile file)
        {
            if (ViewModel.Voice.Busy || _requestingMicrophone) return;
            if (!SpeechRuntime.Supports(file.Name)) { ViewModel.Voice.Notify("请选择音频或视频文件", FeedbackKind.Notice); return; }
            string? path = file.TryGetLocalPath();
            if (path == null) { ViewModel.Voice.Notify("请先将文件保存到本机后再导入", FeedbackKind.Notice); return; }
            await ViewModel.Voice.RunAsync(path);
        }
        private string? VoiceDropError(IStorageItem[] files)
        {
            if (files.Length != 1) return "请一次拖入一个音频或视频文件";
            if (files[0] is not IStorageFile || !SpeechRuntime.Supports(files[0].Name)) return "请拖入音频或视频文件";
            return ViewModel.Voice.Busy || _requestingMicrophone ? "请等待当前语音任务完成" : null;
        }
        private void VoiceDragOver(object? sender, DragEventArgs e)
        {
            var files = e.DataTransfer.TryGetFiles()?.Take(2).ToArray();
            if (files == null || files.Length == 0) return;
            string? error = VoiceDropError(files);
            e.Handled = true; e.DragEffects = error == null ? DragDropEffects.Copy : DragDropEffects.None;
            VoiceDropLabel.Text = error ?? "松开以识别音频或视频"; VoiceDropHint.IsVisible = true;
        }
        private async void VoiceDrop(object? sender, DragEventArgs e)
        {
            VoiceDropHint.IsVisible = false;
            var files = e.DataTransfer.TryGetFiles()?.Take(2).ToArray();
            if (files == null || files.Length == 0) return;
            e.Handled = true;
            string? error = VoiceDropError(files);
            if (error != null) { ViewModel.Voice.Notify(error, FeedbackKind.Notice); return; }
            await ImportVoiceFileAsync((IStorageFile)files[0]);
        }
        private void ClearVoice(object? sender, RoutedEventArgs e) => ViewModel.Voice.Clear();
        private void TranslateVoice(object? sender, RoutedEventArgs e) { ViewModel.TranslateVoice(); SourceEditor.Focus(); }
        private async void CopyVoice(object? sender, RoutedEventArgs e)
        {
            try { if (Clipboard != null) { await Clipboard.SetTextAsync(ViewModel.Voice.Text); ViewModel.Voice.Notify("已复制"); } }
            catch (Exception error) { ViewModel.Voice.Notify(error.Message, FeedbackKind.Error); }
        }
        private async void ExportVoice(object? sender, RoutedEventArgs e)
        {
            try
            {
                string text = ViewModel.Voice.Text;
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "导出", SuggestedFileName = $"AirLingo-语音-{DateTime.Now:yyyyMMdd-HHmmss}.txt", DefaultExtension = "txt", FileTypeChoices = [new("文本文件") { Patterns = ["*.txt"] }] });
                if (file == null) { ViewModel.Voice.Notify("取消导出", FeedbackKind.Notice); return; }
                await using var stream = await file.OpenWriteAsync(); stream.SetLength(0);
                await using var writer = new StreamWriter(stream); await writer.WriteAsync(text); await writer.FlushAsync();
                ViewModel.Voice.Notify("导出成功");
            }
            catch (Exception error) { ViewModel.Voice.Notify(error.Message, FeedbackKind.Error); }
        }

        private string? TextDropError(IStorageItem[] files)
        {
            if (files.Length != 1) return "请一次拖入一个文本文件";
            if (files[0] is not IStorageFile || !TextFileImport.Supports(files[0].Name)) return "仅支持 TXT、Markdown 文本文件";
            if (ViewModel.Busy || ViewModel.ScreenshotBusy || _importingText) return "请等待当前任务完成后导入";
            return null;
        }

        private void TextDragOver(object? sender, DragEventArgs e)
        {
            var files = e.DataTransfer.TryGetFiles()?.Take(2).ToArray();
            if (files == null || files.Length == 0) return;
            string? error = TextDropError(files);
            e.DragEffects = error == null ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            TextDropLabel.Text = error ?? "松开以导入文本";
            TextDropHint.IsVisible = true;
        }

        private async void TextDrop(object? sender, DragEventArgs e)
        {
            TextDropHint.IsVisible = false;
            var files = e.DataTransfer.TryGetFiles()?.Take(2).ToArray();
            if (files == null || files.Length == 0) return;
            e.Handled = true;
            string? error = TextDropError(files);
            if (error != null) { ViewModel.NotifyNotice(error); return; }
            await ImportTextFileAsync((IStorageFile)files[0]);
        }

        private async Task ImportTextFileAsync(IStorageFile file)
        {
            if (_importingText || ViewModel.Busy || ViewModel.ScreenshotBusy) return;
            _importingText = true;
            long revision = ViewModel.InputRevision;
            try
            {
                if (!TextFileImport.Supports(file.Name)) { ViewModel.NotifyNotice("仅支持 TXT、Markdown 文本文件"); return; }
                await using var stream = await file.OpenReadAsync();
                string text = await TextFileImport.ReadAsync(file.Name, stream, _captureLifetime.Token);
                if (revision != ViewModel.InputRevision) { ViewModel.NotifyNotice("输入已更改，取消导入"); return; }
                if (string.IsNullOrWhiteSpace(text)) { ViewModel.NotifyNotice("文件中没有可导入的文本"); return; }
                ViewModel.SourceText = text;
                ViewModel.Notify("导入成功");
            }
            catch (OperationCanceledException) { }
            catch (InvalidDataException error) { ViewModel.NotifyNotice(error.Message); }
            catch (Exception error) { ViewModel.ReportError(error); }
            finally { _importingText = false; }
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
