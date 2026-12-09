namespace AirLingo.Model.Entity
{
    public sealed record Language(string Code, string Name, string EnglishName)
    {
        public override string ToString() => Name;
        public static IReadOnlyList<Language> All { get; } =
        [
            new("auto", "自动识别", "Auto"), new("zh-Hans", "简体中文", "Simplified Chinese"),
            new("en", "英语", "English"), new("ja", "日语", "Japanese"),
            new("zh-Hant", "繁體中文", "Traditional Chinese")
        ];

        public static Language Find(string code) => All.FirstOrDefault(x => x.Code == code) ?? All[0];
    }
}
