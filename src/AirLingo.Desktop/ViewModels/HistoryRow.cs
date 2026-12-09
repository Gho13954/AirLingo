using AirLingo.Model.Entity;

namespace AirLingo.Desktop.ViewModels
{
    public sealed class HistoryRow(TranslationRecord record) : ObservableObject
    {
        private bool _isSelected;
        public TranslationRecord Record { get; } = record;
        public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
        public string TimeLabel => Record.TimeLabel;
        public string SourceLanguageLabel => Language.Find(Record.SourceLanguage).Name;
        public string TargetLanguageLabel => Language.Find(Record.TargetLanguage).Name;
        public string Preview => Record.Preview;
        public string TranslationPreview => Record.TranslationPreview;
        public string DurationLabel => Record.DurationLabel;
        public string StatusLabel => Record.StatusLabel;
        public static implicit operator HistoryRow(TranslationRecord record) => new(record);
    }
}
