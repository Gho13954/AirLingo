namespace AirLingo.Model.Entity
{
    public sealed record TranslationModel(string ID, string Name, string Summary)
    {
        public static TranslationModel OpusMt { get; } = new("opus-mt", "OPUS-MT", "响应快 · 占用低");
        public static TranslationModel Hunyuan { get; } = new("hunyuan", "HY-MT1.5-1.8B", "精度优 · 占用高");

        // Keep both backend definitions; this release only distributes HY assets.
        public static IReadOnlyList<TranslationModel> All { get; } =
        [
            Hunyuan
        ];

        public static TranslationModel Find(string id) => All.FirstOrDefault(x => x.ID == id) ?? All[0];
        public override string ToString() => Name;
    }
}
