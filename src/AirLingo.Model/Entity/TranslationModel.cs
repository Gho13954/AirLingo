namespace AirLingo.Model.Entity
{
    public sealed record TranslationModel(string ID, string Name, string Summary)
    {
        public static IReadOnlyList<TranslationModel> All { get; } =
        [
            new("opus-mt", "OPUS-MT", "响应快 · 占用低"),
            new("hunyuan", "HY-MT1.5-1.8B", "精度优 · 占用高")
        ];

        public static TranslationModel Find(string id) => All.FirstOrDefault(x => x.ID == id) ?? All[0];
        public override string ToString() => Name;
    }
}
