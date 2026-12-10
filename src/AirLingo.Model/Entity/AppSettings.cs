namespace AirLingo.Model.Entity
{
    public sealed record AppSettings
    {
        public string ModelID { get; init; } = "opus-mt";
        public int HistoryLimit { get; init; } = 10;
        public int ChunkSize { get; init; } = 400;
        public string Theme { get; init; } = "System";
        public string SourceLanguage { get; init; } = "auto";
        public string TargetLanguage { get; init; } = "zh-Hans";
        public string ScreenshotShortcut { get; init; } = OperatingSystem.IsMacOS() ? "Meta+F3" : "Control+F3";
        public string MinimizeShortcut { get; init; } = "Escape";
        public string ShowShortcut { get; init; } = OperatingSystem.IsMacOS() ? "Meta+L" : "Control+L";
    }
}
