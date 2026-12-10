namespace AirLingo.Model.Entity
{
    public sealed record SpeechLanguage(string Code, string Name)
    {
        public static IReadOnlyList<SpeechLanguage> All { get; } = [new("zh", "简体中文"), new("en", "英语"), new("ja", "日语"), new("ko", "韩语"), new("yue", "粤语"), new("auto", "自动识别")];
        public override string ToString() => Name;
    }
}
