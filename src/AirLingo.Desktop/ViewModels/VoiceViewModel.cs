using AirLingo.Interface;
using AirLingo.Model.Entity;

namespace AirLingo.Desktop.ViewModels
{
    public sealed class VoiceViewModel(ISpeechRuntime? runtime) : ObservableObject, IDisposable
    {
        private CancellationTokenSource? _operation;
        private string _text = "", _status = "", _source = "";
        private bool _busy, _recording, _stopping;
        private SpeechLanguage _language = SpeechLanguage.All[0];
        private int _generation;
        public event Action<FeedbackRequest>? NotificationRequested;
        public IReadOnlyList<SpeechLanguage> Languages => SpeechLanguage.All;
        public SpeechLanguage Language { get => _language; set => Set(ref _language, value); }
        public string Text { get => _text; set { if (Set(ref _text, value)) { Changed(nameof(HasText)); Changed(nameof(CanUseText)); Changed(nameof(CharacterCount)); } } }
        public string Status { get => _status; private set => Set(ref _status, value); }
        public string Source { get => _source; private set => Set(ref _source, value); }
        public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) { Changed(nameof(IsIdle)); Changed(nameof(CanUseText)); Changed(nameof(ActionIcon)); Changed(nameof(ActionLabel)); Changed(nameof(CanAct)); } } }
        public bool IsIdle => !Busy;
        public bool HasText => !string.IsNullOrWhiteSpace(Text);
        public bool CanUseText => HasText && !Busy;
        public string CharacterCount => $"{Text.Length:N0} 字符";
        public string ActionIcon => Busy ? "Stop" : "Microphone";
        public string ActionLabel => Busy ? "停止" : "录音";
        public bool CanAct => !_stopping;
        public void Notify(string message, FeedbackKind kind = FeedbackKind.Success) => NotificationRequested?.Invoke(new(message, kind, true));

        public async Task RunAsync(string? file)
        {
            if (Busy) return;
            if (runtime == null) { Notify("语音识别尚未初始化", FeedbackKind.Error); return; }
            using var operation = new CancellationTokenSource();
            _operation = operation;
            int generation = ++_generation;
            _recording = file == null; _stopping = false; Busy = true;
            Status = "正在加载识别模型";
            string previousText = Text;
            bool received = false;
            Source = file == null ? "麦克风" : Path.GetFileName(file);
            try
            {
                await foreach (var update in runtime.RecognizeAsync(file, Language.Code, operation.Token))
                {
                    if (generation != _generation) break;
                    if (update.Kind == "segment" && !string.IsNullOrWhiteSpace(update.Text))
                    {
                        string next = received ? Text + Environment.NewLine + update.Text : update.Text;
                        if (next.Length > 100000) throw new IOException("识别内容达到 100,000 字符，请导出后分段处理。");
                        Text = next; received = true;
                    }
                    else if (update.Kind == "ready")
                    {
                        if (!_stopping) Status = _recording ? "正在录音" : "正在识别";
                        if (_recording && !string.IsNullOrWhiteSpace(update.Text)) Source = update.Text;
                    }
                    else if (update.Kind == "progress" && !_stopping) Status = $"{(_recording ? "正在录音" : "已解析")} {TimeSpan.FromSeconds(update.Seconds):hh\\:mm\\:ss}";
                }
                if (generation == _generation)
                {
                    Status = "";
                    Notify(received ? "识别完成" : "未识别到语音", received ? FeedbackKind.Success : FeedbackKind.Notice);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (generation == _generation) { Status = ""; Notify(error.Message, FeedbackKind.Error); } }
            finally
            {
                // The runtime has already exited before the page becomes available again.
                _operation = null; _stopping = false; Busy = false; Changed(nameof(CanAct));
                if (!received && generation == _generation) Text = previousText;
            }
        }

        public async Task StopAsync()
        {
            if (!Busy || _stopping || runtime == null) return;
            _stopping = true; Changed(nameof(CanAct)); Status = "正在完成识别";
            await runtime.StopAsync();
        }
        public void Clear() { if (!Busy) { Text = ""; Source = ""; Status = ""; Notify("已清空"); } }
        public void Reset() { _generation++; _operation?.Cancel(); Text = ""; Source = ""; Status = ""; Language = SpeechLanguage.All[0]; }
        public void Dispose() { _generation++; _operation?.Cancel(); }
    }
}
