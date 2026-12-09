namespace AirLingo.Common
{
    public sealed class AppPaths
    {
        public string Root { get; }
        public string Settings => Path.Combine(Root, "settings.json");
        public string History => Path.Combine(Root, "history.json");
        public string Models => Path.Combine(Root, "models");
        public string Runtime => Path.Combine(Root, "runtime");
        public string BundledAssets
        {
            get
            {
                string resources = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../Resources/offline"));
                return OperatingSystem.IsMacOS() && Directory.Exists(resources) ? resources : Path.Combine(AppContext.BaseDirectory, "offline");
            }
        }

        public AppPaths(string? root = null)
        {
            Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirLingo");
            Directory.CreateDirectory(Root);
        }
    }
}
