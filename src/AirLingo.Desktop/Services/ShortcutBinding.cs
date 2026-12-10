using Avalonia.Input;

namespace AirLingo.Desktop.Services
{
    public sealed record ShortcutBinding(Key Key, KeyModifiers Modifiers)
    {
        public string Value => string.Join("+", new[]
        {
            Modifiers.HasFlag(KeyModifiers.Meta) ? "Meta" : null,
            Modifiers.HasFlag(KeyModifiers.Control) ? "Control" : null,
            Modifiers.HasFlag(KeyModifiers.Alt) ? "Alt" : null,
            Modifiers.HasFlag(KeyModifiers.Shift) ? "Shift" : null, Key.ToString()
        }.Where(x => x != null));
        public string Label => Value.Replace("Meta", "Command").Replace("Control", "Ctrl").Replace("Escape", "Esc").Replace("+", " + ");

        public static ShortcutBinding Parse(string value, bool allowEscape = false)
        {
            var parts = value.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            KeyModifiers modifiers = KeyModifiers.None;
            foreach (string part in parts.SkipLast(1))
                modifiers |= part switch
                {
                    "Meta" or "Command" => KeyModifiers.Meta, "Control" or "Ctrl" => KeyModifiers.Control,
                    "Alt" or "Option" => KeyModifiers.Alt, "Shift" => KeyModifiers.Shift,
                    _ => throw new ArgumentException("快捷键格式无效，请重新录入。")
                };
            if (parts.Length == 0 || !Enum.TryParse<Key>(parts[^1], out var key)) throw new ArgumentException("请按下有效的快捷键。");
            return Create(key, modifiers, allowEscape);
        }

        public static ShortcutBinding Create(Key key, KeyModifiers modifiers, bool allowEscape = false)
        {
            bool function = key >= Key.F1 && key <= (OperatingSystem.IsMacOS() ? Key.F20 : Key.F24);
            bool character = key >= Key.A && key <= Key.Z || key >= Key.D0 && key <= Key.D9;
            if (!(allowEscape && key == Key.Escape) && !function && (!character || (modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0))
                throw new ArgumentException(allowEscape
                    ? "请使用 Esc、功能键，或 Command / Ctrl / Alt 与字母、数字的组合。"
                    : "请使用功能键，或 Command / Ctrl / Alt 与字母、数字的组合。");
            if (!OperatingSystem.IsMacOS() && modifiers.HasFlag(KeyModifiers.Meta))
                throw new ArgumentException("请使用 Ctrl 或 Alt 组合，避免占用 Windows 系统快捷键。");
            return new ShortcutBinding(key, modifiers);
        }
    }
}
