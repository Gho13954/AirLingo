namespace AirLingo.Model.Entity
{
    public sealed record TranslationRecord
    {
        public Guid ID { get; init; } = Guid.NewGuid();
        public DateTimeOffset CreateTime { get; init; } = DateTimeOffset.UtcNow;
        public string SourceLanguage { get; init; } = "auto";
        public string TargetLanguage { get; init; } = "en";
        public string SourceText { get; init; } = "";
        public string TranslatedText { get; init; } = "";
        public double ElapsedSeconds { get; init; }
        public double? FirstTokenSeconds { get; init; }
        public int ChunkCount { get; init; }
        public string Status { get; init; } = "Completed";
        public string TimeLabel => CreateTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        public string LanguageLabel => $"{Language.Find(SourceLanguage).Name} → {Language.Find(TargetLanguage).Name}";
        public string TranslationPreview => TranslatedText.Replace("\r", " ").Replace("\n", " ");
        public string Preview => SourceText.ReplaceLineEndings(" ");
        public string StatusLabel => Status == "Completed" ? "已完成" : Status == "Cancelled" ? "已停止" : "未完成";
        public string DurationLabel => $"{ElapsedSeconds:F1} 秒";
    }
}
