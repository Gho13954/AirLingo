using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using AirLingo.Interface;
using AirLingo.Desktop.Services;
using AirLingo.Model.Dto;
using AirLingo.Model.Entity;
using Avalonia;

namespace AirLingo.Desktop.ViewModels
{
    public sealed class MainViewModel : ObservableObject, IDisposable
    {
        private readonly ILocalStore _store;
        private readonly ITranslationService _translator;
        private readonly IModelRuntime _runtime;
        private readonly IGlobalShortcut? _shortcut;
        private readonly IGlobalShortcut? _showShortcut;
        private readonly CancellationTokenSource _lifetime = new();
        private CancellationTokenSource? _operation;
        private CancellationTokenSource? _debounce;
        private Task? _initialization;
        private bool _initialized;
        private bool _suppressAuto;
        private bool _translating;
        private long _inputRevision;
        private AppSettings _settings = new();
        private IReadOnlyList<TranslationRecord> _allHistory = [];
        private int _page;
        private string _sourceText = "";
        private string _translatedText = "";
        private Language _sourceLanguage = Language.Find("auto");
        private Language _targetLanguage = Language.Find("zh-Hans");
        private bool _busy;
        private string _status = "就绪";
        private string _memoryUsage = "";
        private string _memoryTotal = "";
        private bool _settingsRefreshing;
        private int _settingsVisit;
        private string _modelStatus = "等待检查";
        private string _error = "";
        private double _progress;
        private string _metrics = "";
        private int _historyLimit = 10;
        private int _chunkSize = 400;
        private int _themeIndex;
        private string _sourceQuery = "";
        private string _translationQuery = "";
        private Language? _filterLanguage;
        private TranslationRecord? _selectedHistory;
        private IReadOnlyList<TranslationRecord> _selectedRows = [];
        private TranslationModel _selectedModel = TranslationModel.All[0];
        private int _historyPage = 1;
        private int _sortOrder = 2;
        private bool _sidebarCollapsed;
        private string _screenshotShortcut = new AppSettings().ScreenshotShortcut;
        private bool _screenshotBusy;
        private bool _recordingShortcut;
        private string _minimizeShortcut = "Escape";
        private bool _recordingMinimizeShortcut;
        private string _showShortcutValue = new AppSettings().ShowShortcut;
        private bool _recordingShowShortcut;
        public ShortcutBinding? AppliedMinimizeShortcut { get; private set; } = ShortcutBinding.Parse("Escape", allowEscape: true);

        public MainViewModel(ILocalStore store, ITranslationService translator, IModelRuntime runtime, IGlobalShortcut? shortcut = null, ISpeechRuntime? speech = null, IGlobalShortcut? showShortcut = null)
        {
            _store = store; _translator = translator; _runtime = runtime;
            _shortcut = shortcut;
            _showShortcut = showShortcut;
            Voice = new VoiceViewModel(speech);
            Voice.NotificationRequested += request => { if (IsVoice) NotificationRequested?.Invoke(request); };
            ToggleSidebarCommand = new(() => SidebarCollapsed = !SidebarCollapsed);
            TranslateCommand = new(() => TranslateAsync(true), ReportError, () => !Busy && !string.IsNullOrWhiteSpace(SourceText));
            TranslationActionCommand = new(() =>
            {
                if (Busy) CancelCommand!.Execute(null);
                else TranslateCommand.Execute(null);
            }, () => Busy || !string.IsNullOrWhiteSpace(SourceText));
            CancelCommand = new(() => { _debounce?.Cancel(); _operation?.Cancel(); }, () => Busy);
            SwapCommand = new(Swap, () => !Busy && SourceLanguage.Code != "auto");
            ClearCommand = new(() => { ClearTranslation(); ShowTranslationNotice("已清空"); });
            RefreshPagesCommand = new(RefreshPagesAsync, ReportError);
            SaveCommand = new(SaveExclusiveAsync, ReportError, () => SettingsEditable);
            SearchCommand = new(() => { _historyPage = 1; ApplyHistoryQuery(); });
            ResetSearchCommand = new(() => { ResetHistoryQuery(); ApplyHistoryQuery(); });
            SortCommand = new(() => { _sortOrder = _sortOrder == 2 ? 1 : 2; _historyPage = 1; ApplyHistoryQuery(); });
            PreviousCommand = new(() => { _historyPage--; ApplyHistoryQuery(); }, () => _historyPage > 1);
            NextCommand = new(() => { _historyPage++; ApplyHistoryQuery(); }, () => _historyPage < PageCount);
            RestoreCommand = new(RestoreHistory, () => !Busy && _selectedRows.Count == 1);
            DeleteCommand = new(DeleteAsync, ReportError, () => !Busy && _selectedRows.Count > 0);
            ClearLanguageCommand = new(() => FilterLanguage = null);
        }

        public AsyncCommand TranslateCommand { get; }
        public VoiceViewModel Voice { get; }
        public void TranslateVoice()
        {
            if (!Voice.CanUseText) return;
            _suppressAuto = true;
            SourceLanguage = Language.Find("auto"); SourceText = Voice.Text; Page = 0;
            _suppressAuto = false;
            ScheduleTranslation();
        }
        public ActionCommand TranslationActionCommand { get; }
        public string TranslationActionIcon => Busy ? "Stop" : "Search";
        public string TranslationActionLabel => Busy ? "中止" : "翻译";
        public ActionCommand ToggleSidebarCommand { get; }
        public bool SidebarCollapsed
        {
            get => _sidebarCollapsed;
            set
            {
                if (!Set(ref _sidebarCollapsed, value)) return;
                Changed(nameof(SidebarWidth)); Changed(nameof(SidebarPadding)); Changed(nameof(SidebarToggleLabel)); Changed(nameof(SidebarIcon));
            }
        }
        public double SidebarWidth => SidebarCollapsed ? 72 : 196;
        public Thickness SidebarPadding => SidebarCollapsed ? new Thickness(8, 30, 8, 20) : new Thickness(18, 30, 18, 20);
        public string SidebarIcon => SidebarCollapsed ? "Expand" : "Collapse";
        public string SidebarToggleLabel => SidebarCollapsed ? "展开" : "收起";
        public event Action<FeedbackRequest>? NotificationRequested;
        public event Func<int, Task<bool>>? DeleteConfirmationRequested;
        public void Notify(string message, bool error = false) => NotificationRequested?.Invoke(new(message, error ? FeedbackKind.Error : FeedbackKind.Success, IsTranslator));
        public void NotifyNotice(string message) => NotificationRequested?.Invoke(new(message, FeedbackKind.Notice, IsTranslator));
        private void ShowTranslationNotice(string message, bool error = false) => NotificationRequested?.Invoke(new(message, error ? FeedbackKind.Error : FeedbackKind.Success, true));
        public void ClearTranslation() { _inputRevision++; SourceText = ""; TranslatedText = ""; Metrics = ""; }
        public long InputRevision => _inputRevision;
        public string ScreenshotShortcut
        {
            get => _screenshotShortcut;
            set { if (Set(ref _screenshotShortcut, value)) { Changed(nameof(ScreenshotShortcutLabel)); Changed(nameof(HasScreenshotShortcut)); } }
        }
        public bool RecordingShortcut { get => _recordingShortcut; set { if (Set(ref _recordingShortcut, value)) Changed(nameof(ScreenshotShortcutLabel)); } }
        public string ScreenshotShortcutLabel => ShortcutLabel(ScreenshotShortcut, RecordingShortcut);
        public bool HasScreenshotShortcut => !string.IsNullOrWhiteSpace(ScreenshotShortcut);
        public string MinimizeShortcut
        {
            get => _minimizeShortcut;
            set { if (Set(ref _minimizeShortcut, value)) { Changed(nameof(MinimizeShortcutLabel)); Changed(nameof(HasMinimizeShortcut)); } }
        }
        public bool RecordingMinimizeShortcut { get => _recordingMinimizeShortcut; set { if (Set(ref _recordingMinimizeShortcut, value)) Changed(nameof(MinimizeShortcutLabel)); } }
        public string MinimizeShortcutLabel => ShortcutLabel(MinimizeShortcut, RecordingMinimizeShortcut);
        public bool HasMinimizeShortcut => !string.IsNullOrWhiteSpace(MinimizeShortcut);
        public string ShowShortcut
        {
            get => _showShortcutValue;
            set { if (Set(ref _showShortcutValue, value)) { Changed(nameof(ShowShortcutLabel)); Changed(nameof(HasShowShortcut)); } }
        }
        public bool RecordingShowShortcut { get => _recordingShowShortcut; set { if (Set(ref _recordingShowShortcut, value)) Changed(nameof(ShowShortcutLabel)); } }
        public string ShowShortcutLabel => ShortcutLabel(ShowShortcut, RecordingShowShortcut);
        public bool HasShowShortcut => !string.IsNullOrWhiteSpace(ShowShortcut);
        private static string ShortcutLabel(string value, bool recording) => recording ? "请按快捷键" : string.IsNullOrWhiteSpace(value) ? "未设置" :
            value.Replace("Meta", "Command").Replace("Control", "Ctrl").Replace("Escape", "Esc").Replace("+", " + ");
        private static ShortcutBinding? OptionalShortcut(string value, bool allowEscape = false) =>
            string.IsNullOrWhiteSpace(value) ? null : ShortcutBinding.Parse(value, allowEscape);
        public bool ScreenshotBusy
        {
            get => _screenshotBusy;
            set { if (Set(ref _screenshotBusy, value)) Changed(nameof(CanCapture)); }
        }
        public bool CanCapture => !ScreenshotBusy && (!Busy || _translating);
        public bool ApplyRecognizedText(string text, long revision)
        {
            if (revision != _inputRevision || string.IsNullOrWhiteSpace(text)) return false;
            _suppressAuto = true;
            SourceLanguage = Language.Find("auto"); SourceText = text; Page = 0;
            _suppressAuto = false;
            ScheduleTranslation();
            Notify("已识别文字");
            return true;
        }
        public ActionCommand ClearLanguageCommand { get; }
        public IReadOnlyList<TranslationModel> Models => TranslationModel.All;
        public TranslationModel AppliedModel => TranslationModel.Find(_settings.ModelID);
        public TranslationModel SelectedModel
        {
            get => _selectedModel;
            set
            {
                if (value != null) Set(ref _selectedModel, value);
            }
        }
        public bool SettingsRefreshing => _settingsRefreshing;
        public bool SettingsEditable => !Busy && !SettingsRefreshing;
        private void SetSettingsRefreshing(bool value)
        {
            if (!Set(ref _settingsRefreshing, value, nameof(SettingsRefreshing))) return;
            Changed(nameof(SettingsEditable)); SaveCommand.Refresh();
        }
        private void PopulateSettings(AppSettings settings)
        {
            SelectedModel = TranslationModel.Find(settings.ModelID);
            HistoryLimit = settings.HistoryLimit;
            ScreenshotShortcut = settings.ScreenshotShortcut;
            MinimizeShortcut = settings.MinimizeShortcut;
            ShowShortcut = settings.ShowShortcut;
            ThemeIndex = settings.Theme == "Light" ? 1 : settings.Theme == "Dark" ? 2 : 0;
        }
        private async Task RefreshSettingsAsync(int visit)
        {
            SetSettingsRefreshing(true);
            try
            {
                var settings = await _store.GetSettingsAsync(_lifetime.Token);
                if (visit == _settingsVisit && IsSettings) PopulateSettings(settings);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { if (visit == _settingsVisit) ReportError(e); }
            finally { if (visit == _settingsVisit) SetSettingsRefreshing(false); }
        }
        public ActionCommand CancelCommand { get; }
        public ActionCommand SwapCommand { get; }
        public ActionCommand ClearCommand { get; }
        public AsyncCommand RefreshPagesCommand { get; }
        public AsyncCommand SaveCommand { get; }
        public ActionCommand SearchCommand { get; }
        public ActionCommand ResetSearchCommand { get; }
        public ActionCommand SortCommand { get; }
        public ActionCommand PreviousCommand { get; }
        public ActionCommand NextCommand { get; }
        public ActionCommand RestoreCommand { get; }
        public AsyncCommand DeleteCommand { get; }
        public IReadOnlyList<Language> SourceLanguages => Language.All;
        public IReadOnlyList<Language> TargetLanguages { get; } = Language.All.Where(x => x.Code != "auto").ToArray();
        public string[] Themes { get; } = ["跟随系统", "浅色", "深色"];
        public ObservableCollection<HistoryRow> History { get; } = [];
        public int Page
        {
            get => _page;
            set
            {
                if (!Set(ref _page, value)) return;
                Changed(nameof(IsTranslator)); Changed(nameof(IsHistory)); Changed(nameof(IsSettings)); Changed(nameof(IsVoice)); Changed(nameof(PageTitle));
                int visit = ++_settingsVisit;
                if (IsSettings && _initialized) _ = RefreshSettingsAsync(visit);
                else SetSettingsRefreshing(false);
            }
        }
        public string PageTitle => Page == 0 ? "翻译" : Page == 1 ? "记录" : Page == 2 ? "设置" : "语音";
        public string AppVersion => typeof(MainViewModel).Assembly.GetName().Version!.ToString(3);
        public bool IsTranslator => Page == 0;
        public bool IsHistory => Page == 1;
        public bool IsSettings => Page == 2;
        public bool IsVoice => Page == 3;
        public string SourceText { get => _sourceText; set { if (Set(ref _sourceText, value)) { Changed(nameof(CharacterCount)); TranslateCommand.Refresh(); TranslationActionCommand.Refresh(); ScheduleTranslation(); } } }
        public string TranslatedText { get => _translatedText; set { if (Set(ref _translatedText, value)) Changed(nameof(HasTranslation)); } }
        public bool HasTranslation => !string.IsNullOrEmpty(TranslatedText);
        public string CharacterCount => $"{SourceText.EnumerateRunes().Count():N0} 字符";
        public Language SourceLanguage { get => _sourceLanguage; set { if (value != null && Set(ref _sourceLanguage, value)) { SwapCommand.Refresh(); ScheduleTranslation(); } } }
        public Language TargetLanguage { get => _targetLanguage; set { if (value != null && Set(ref _targetLanguage, value)) ScheduleTranslation(); } }
        public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) { Changed(nameof(IsIdle)); Changed(nameof(CanCapture)); Changed(nameof(SettingsEditable)); Changed(nameof(TranslationActionIcon)); Changed(nameof(TranslationActionLabel)); RefreshCommands(); } } }
        public bool IsIdle => !Busy;
        public string MemoryTotal { get => _memoryTotal; set => Set(ref _memoryTotal, value); }
        public string MemoryUsage { get => _memoryUsage; set => Set(ref _memoryUsage, value); }
        public string Status { get => _status; set => Set(ref _status, value); }
        public string ModelStatus { get => _modelStatus; set => Set(ref _modelStatus, value); }
        public string Error { get => _error; set { if (Set(ref _error, value)) Changed(nameof(HasError)); } }
        public bool HasError => Error.Length > 0;
        public double Progress { get => _progress; set => Set(ref _progress, value); }
        public string Metrics { get => _metrics; set => Set(ref _metrics, value); }
        public int HistoryLimit { get => _historyLimit; set => Set(ref _historyLimit, value); }
        public int ChunkSize { get => _chunkSize; set => Set(ref _chunkSize, value); }
        public int ThemeIndex { get => _themeIndex; set => Set(ref _themeIndex, value); }
        public string SourceQuery { get => _sourceQuery; set => Set(ref _sourceQuery, value); }
        public string TranslationQuery { get => _translationQuery; set => Set(ref _translationQuery, value); }
        public Language? FilterLanguage { get => _filterLanguage; set { if (Set(ref _filterLanguage, value)) Changed(nameof(HasFilterLanguage)); } }
        public bool HasFilterLanguage => FilterLanguage != null;
        public TranslationRecord? SelectedHistory { get => _selectedHistory; set { if (Set(ref _selectedHistory, value)) { RestoreCommand.Refresh(); DeleteCommand.Refresh(); } } }
        public bool? AllHistorySelected => _selectedRows.Count == 0 ? false : _selectedRows.Count == History.Count ? true : null;
        public void SetHistorySelection(IReadOnlyList<TranslationRecord> rows)
        {
            _selectedRows = rows;
            SelectedHistory = rows.Count == 1 ? rows[0] : null;
            Changed(nameof(AllHistorySelected));
            RestoreCommand.Refresh(); DeleteCommand.Refresh();
        }
        public int FilteredCount { get; private set; }
        public int PageCount => Math.Max(1, (FilteredCount + 9) / 10);
        public string PageLabel => $"共 {FilteredCount} 条 · 第 {_historyPage} / {PageCount} 页";
        public string SortLabel => _sortOrder == 1 ? "升序" : "降序";
        public string NextSortLabel => _sortOrder == 1 ? "降序" : "升序";
        public string SortIcon => _sortOrder == 1 ? "SortAscending" : "SortDescending";
        public bool HasHistory => History.Count > 0;

        public Task InitializeAsync() => _initialization ??= InitializeCoreAsync();

        private async Task InitializeCoreAsync()
        {
            try
            {
                _settings = (await _store.GetSettingsAsync(_lifetime.Token)) with { ChunkSize = 400 };
                try { AppliedMinimizeShortcut = OptionalShortcut(_settings.MinimizeShortcut, allowEscape: true); }
                catch (ArgumentException) { _settings = _settings with { MinimizeShortcut = "Escape" }; }
                PopulateSettings(_settings);
                try { using var registration = _shortcut?.Prepare(_settings.ScreenshotShortcut); registration?.Commit(); }
                catch (Exception error) { ReportError(error); }
                try { using var registration = _showShortcut?.Prepare(_settings.ShowShortcut); registration?.Commit(); }
                catch (Exception error) { ReportError(error); }
                ApplyTheme();
                ChunkSize = _settings.ChunkSize;
                Changed(nameof(AppliedModel));
                ResetTranslationLanguages();
                await ReloadHistoryAsync();
                await ConnectAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { ReportError(e); ModelStatus = "模型不可用"; }
            finally
            {
                _initialized = true;
                if (!string.IsNullOrWhiteSpace(SourceText)) ScheduleTranslation();
            }
        }

        private AppSettings ReadSettings() => _settings with
        {
            ModelID = SelectedModel.ID, HistoryLimit = HistoryLimit, ChunkSize = 400, Theme = Themes.ElementAtOrDefault(ThemeIndex) == "浅色" ? "Light" : ThemeIndex == 2 ? "Dark" : "System",
            SourceLanguage = SourceLanguage.Code, TargetLanguage = TargetLanguage.Code, ScreenshotShortcut = ScreenshotShortcut,
            MinimizeShortcut = MinimizeShortcut, ShowShortcut = ShowShortcut
        };

        private async Task SaveExclusiveAsync()
        {
            _debounce?.Cancel();
            var previous = _settings;
            var settings = ReadSettings();
            var minimizeBinding = OptionalShortcut(settings.MinimizeShortcut, allowEscape: true);
            var bindings = new[] { minimizeBinding, OptionalShortcut(settings.ScreenshotShortcut), OptionalShortcut(settings.ShowShortcut) }.Where(x => x != null).ToArray();
            if (bindings.Distinct().Count() != bindings.Length)
                throw new ArgumentException("截图、隐藏窗口和显示窗口不能使用相同的组合，请重新设置。");
            bool modelChanged = previous.ModelID != settings.ModelID;
            BeginOperation();
            try
            {
                using var shortcutChange = GlobalShortcut.PreparePair(_shortcut, settings.ScreenshotShortcut, _showShortcut, settings.ShowShortcut);
                // Validation/switching happens only after an explicit save. Neither backend
                // loads weights here; the chosen backend starts on the next translation.
                await _runtime.EnsureReadyAsync(settings, _operation!.Token);
                try { await _store.SaveSettingsAsync(settings, _lifetime.Token); }
                catch
                {
                    if (modelChanged) await _runtime.EnsureReadyAsync(previous, _lifetime.Token);
                    throw;
                }
                _settings = settings;
                AppliedMinimizeShortcut = minimizeBinding;
                shortcutChange.Commit();
                ApplyTheme();
                Changed(nameof(AppliedModel));
                if (modelChanged) ModelStatus = "待机";
                if (previous.HistoryLimit != settings.HistoryLimit) await ReloadHistoryAsync();
                Error = "";
                NotificationRequested?.Invoke(new("设置已保存", FeedbackKind.Success, false, FeedbackOperation.Save));
            }
            finally { EndOperation(); }
        }

        private async Task SaveLanguagePairAsync()
        {
            // Automatic translation must never save pending settings-page edits.
            var settings = _settings with { SourceLanguage = SourceLanguage.Code, TargetLanguage = TargetLanguage.Code };
            await _store.SaveSettingsAsync(settings, _lifetime.Token);
            _settings = settings;
        }

        private async Task ConnectAsync()
        {
            BeginOperation();
            ModelStatus = "检查资源中…";
            try
            {
                await _runtime.EnsureReadyAsync(_settings, _operation!.Token);
                ModelStatus = "待机"; Status = "就绪";
            }
            catch { ModelStatus = "模型未就绪"; throw; }
            finally { EndOperation(); }
        }

        private async Task TranslateAsync(bool manual)
        {
            _debounce?.Cancel();
            long revision = _inputRevision;
            var request = new TranslationRequest(SourceText, SourceLanguage.Code, TargetLanguage.Code, ChunkSize);
            _translating = true;
            BeginOperation();
            try { await SaveLanguagePairAsync(); }
            catch { _translating = false; EndOperation(); throw; }
            TranslatedText = ""; Metrics = "等待首字…";
            var text = new StringBuilder();
            var watch = Stopwatch.StartNew();
            double? firstToken = null;
            int chunks = 0;
            string outcome = "Completed";
            var channel = Channel.CreateBounded<TranslationUpdate>(new BoundedChannelOptions(64) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
            CancellationToken token = _operation!.Token;
            Task producer = Task.Run(async () =>
            {
                try
                {
                    await foreach (var update in _translator.TranslateAsync(request, _settings, token))
                        await channel.Writer.WriteAsync(update, token);
                    channel.Writer.TryComplete();
                }
                catch (Exception e) { channel.Writer.TryComplete(e); }
            }, CancellationToken.None);
            long renderedAt = 0;
            try
            {
                // Drain queued output even on cancellation so no already-received text is lost.
                await foreach (var update in channel.Reader.ReadAllAsync())
                {
                    text.Append(update.Text);
                    firstToken = update.FirstTokenSeconds; chunks = update.TotalChunks;
                    if (revision != _inputRevision) continue;
                    Progress = (update.ChunkIndex + (update.ChunkCompleted ? 1 : 0)) * 100d / update.TotalChunks;
                    Status = $"正在翻译第 {update.ChunkIndex + 1} / {update.TotalChunks} 段";
                    if (TranslatedText.Length == 0 || update.ChunkCompleted || watch.ElapsedMilliseconds - renderedAt >= 33)
                    {
                        TranslatedText = text.ToString();
                        renderedAt = watch.ElapsedMilliseconds;
                        Metrics = firstToken.HasValue ? $"首字 {firstToken:F2} 秒 · 已用时 {watch.Elapsed.TotalSeconds:F1} 秒" : "等待首字…";
                    }
                }
                if (revision == _inputRevision)
                {
                    Status = "翻译完成";
                    if (manual) ShowTranslationNotice("翻译成功");
                }
                ModelStatus = "就绪";
            }
            catch (OperationCanceledException)
            {
                outcome = token.IsCancellationRequested ? "Cancelled" : "Failed";
                if (revision == _inputRevision)
                {
                    Status = outcome == "Cancelled" ? "已停止" : "模型响应超时";
                    if (outcome == "Failed") { Error = Status; ShowTranslationNotice(Error, true); }
                }
            }
            catch (Exception e) { outcome = "Failed"; if (revision == _inputRevision) { Error = e.Message; ShowTranslationNotice(Error, true); Status = "翻译未完成"; ModelStatus = "请检查模型状态"; } }
            finally
            {
                await producer;
                if (revision == _inputRevision) TranslatedText = text.ToString();
                Metrics = "";
                try
                {
                    if (text.Length > 0 && revision == _inputRevision)
                    {
                        await _store.AddHistoryAsync(new TranslationRecord
                        {
                            SourceText = request.Text, TranslatedText = text.ToString(), SourceLanguage = request.SourceLanguage, TargetLanguage = request.TargetLanguage,
                            ElapsedSeconds = watch.Elapsed.TotalSeconds, FirstTokenSeconds = firstToken, ChunkCount = chunks, Status = outcome
                        });
                        await ReloadHistoryAsync();
                    }
                }
                catch (Exception e) { ReportError(new IOException("翻译已保留，但记录写入失败：" + e.Message)); }
                _translating = false;
                EndOperation();
            }
        }

        private void BeginOperation()
        {
            _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            Error = ""; Progress = 0; Busy = true;
        }

        private void EndOperation() { Busy = false; _operation?.Dispose(); _operation = null; }
        private void Swap()
        {
            _suppressAuto = true;
            (SourceLanguage, TargetLanguage) = (TargetLanguage, SourceLanguage);
            if (HasTranslation) (SourceText, TranslatedText) = (TranslatedText, SourceText);
            _suppressAuto = false;
            ScheduleTranslation();
        }

        private void ScheduleTranslation()
        {
            _inputRevision++;
            if (!_initialized || _suppressAuto) return;
            _debounce?.Cancel();
            if (_translating) _operation?.Cancel();
            TranslatedText = "";
            Error = "";
            if (string.IsNullOrWhiteSpace(SourceText)) { Status = "就绪"; return; }
            var pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _debounce = pending;
            _ = DebouncedTranslationAsync(pending);
        }

        private async Task DebouncedTranslationAsync(CancellationTokenSource pending)
        {
            try
            {
                await Task.Delay(600, pending.Token);
                while (Busy) await Task.Delay(50, pending.Token);
                pending.Token.ThrowIfCancellationRequested();
                if (TranslateCommand.CanExecute(null)) await TranslateAsync(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { ReportError(e); }
            finally
            {
                if (ReferenceEquals(_debounce, pending)) _debounce = null;
                pending.Dispose();
            }
        }

        private async Task RefreshPagesAsync()
        {
            Page = 0;
            Voice.Reset();
            ClearTranslation();
            ResetTranslationLanguages();
            Error = ""; Progress = 0; Status = "就绪";
            ResetHistoryQuery();
            ApplyHistoryQuery();
            PopulateSettings(_settings);
            await ReloadHistoryAsync();
        }

        private void ResetTranslationLanguages()
        {
            SourceLanguage = Language.Find("auto");
            TargetLanguage = Language.Find("zh-Hans");
        }

        private void ResetHistoryQuery()
        {
            SourceQuery = ""; TranslationQuery = ""; FilterLanguage = null;
            _sortOrder = 2; _historyPage = 1;
        }

        private async Task ReloadHistoryAsync()
        {
            _allHistory = await _store.GetHistoryAsync(_lifetime.Token);
            ApplyHistoryQuery();
        }

        private void ApplyHistoryQuery()
        {
            var query = _allHistory.Where(x => (FilterLanguage == null || x.TargetLanguage == FilterLanguage.Code) &&
                (string.IsNullOrWhiteSpace(SourceQuery) || x.SourceText.Contains(SourceQuery.Trim(), StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(TranslationQuery) || x.TranslatedText.Contains(TranslationQuery.Trim(), StringComparison.OrdinalIgnoreCase)));
            var sorted = _sortOrder == 1 ? query.OrderBy(x => x.CreateTime).ThenBy(x => x.ID) : query.OrderByDescending(x => x.CreateTime).ThenByDescending(x => x.ID);
            var rows = sorted.ToArray();
            FilteredCount = rows.Length; _historyPage = Math.Clamp(_historyPage, 1, PageCount);
            foreach (var row in History) row.PropertyChanged -= OnRowSelection;
            History.Clear();
            foreach (var record in rows.Skip((_historyPage - 1) * 10).Take(10))
            {
                var row = new HistoryRow(record);
                row.PropertyChanged += OnRowSelection;
                History.Add(row);
            }
            SetHistorySelection([]);
            PreviousCommand.Refresh(); NextCommand.Refresh();
            Changed(nameof(PageLabel)); Changed(nameof(SortLabel)); Changed(nameof(NextSortLabel)); Changed(nameof(SortIcon)); Changed(nameof(HasHistory));
        }

        private void OnRowSelection(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(HistoryRow.IsSelected))
                SetHistorySelection(History.Where(x => x.IsSelected).Select(x => x.Record).ToArray());
        }
        public void SelectAllHistory()
        {
            bool select = AllHistorySelected != true;
            foreach (var row in History) row.IsSelected = select;
        }

        private void RestoreHistory()
        {
            if (SelectedHistory == null) return;
            _debounce?.Cancel();
            _suppressAuto = true;
            SourceText = SelectedHistory.SourceText; TranslatedText = SelectedHistory.TranslatedText;
            SourceLanguage = Language.Find(SelectedHistory.SourceLanguage); TargetLanguage = Language.Find(SelectedHistory.TargetLanguage);
            _suppressAuto = false;
            Status = $"已打开历史记录 · {SelectedHistory.StatusLabel}"; Metrics = SelectedHistory.DurationLabel; Page = 0;
        }

        private async Task DeleteAsync()
        {
            var ids = _selectedRows.Select(x => x.ID).ToArray();
            var confirm = DeleteConfirmationRequested;
            if (ids.Length == 0 || confirm == null || !await confirm(ids.Length)) return;
            await _store.DeleteHistoryAsync(ids, _lifetime.Token);
            await ReloadHistoryAsync();
            NotificationRequested?.Invoke(new($"已删除 {ids.Length} 条翻译记录。", FeedbackKind.Success, false, FeedbackOperation.Delete));
        }

        public async Task SaveAppearanceAsync()
        {
            var settings = _settings with { Theme = ThemeIndex == 1 ? "Light" : ThemeIndex == 2 ? "Dark" : "System" };
            await _store.SaveSettingsAsync(settings, _lifetime.Token);
            _settings = settings;
            ApplyTheme();
        }

        private void ApplyTheme()
        {
            if (Application.Current is App app) app.ApplyThemePreference(_settings.Theme);
        }

        public void ReportError(Exception e) { Error = e is OperationCanceledException ? "操作已取消或超时。" : e.Message; Notify(Error, true); }
        private void RefreshCommands()
        {
            TranslationActionCommand.Refresh(); TranslateCommand.Refresh(); CancelCommand.Refresh(); SwapCommand.Refresh(); ClearCommand.Refresh();
            SaveCommand.Refresh(); RestoreCommand.Refresh(); DeleteCommand.Refresh();
        }
        public void Dispose() { Voice.Dispose(); _lifetime.Cancel(); _debounce?.Cancel(); _operation?.Cancel(); }
    }
}
