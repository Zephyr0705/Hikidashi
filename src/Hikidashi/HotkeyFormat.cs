using System.Windows.Input;

namespace Hikidashi;

/// <summary>ショートカットキーの文字列（例："Ctrl+Alt+V"）と、キーの値を変換する。</summary>
public static class HotkeyFormat
{
    /// <summary>修飾キーなしでも登録してよいキー。</summary>
    public static bool CanBeStandalone(Key key) =>
        key is >= Key.F1 and <= Key.F24 or Key.Snapshot or Key.Pause or Key.Scroll;

    public static bool IsModifierKey(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    public static string Format(ModifierKeys mods, Key? key)
    {
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        if (key != null) parts.Add(KeyName(key.Value));
        return string.Join("+", parts);
    }

    public static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        Key.Snapshot => "PrintScreen",
        Key.Return => "Enter",
        Key.Next => "PageDown",
        Key.Prior => "PageUp",
        Key.Capital => "CapsLock",
        _ => key.ToString(),
    };

    /// <summary>キー1つの名前（"Enter"、"Up"、"1" など）→ Key。</summary>
    public static bool TryParseKey(string name, out Key key)
    {
        if (name.Length == 1 && char.IsAsciiDigit(name[0]))
        {
            key = Key.D0 + (name[0] - '0');
            return true;
        }
        switch (name.ToLowerInvariant())
        {
            case "printscreen":
            case "prtsc":
                key = Key.Snapshot;
                return true;
            case "enter":
                key = Key.Return;
                return true;
            case "pagedown":
                key = Key.Next;
                return true;
            case "pageup":
                key = Key.Prior;
                return true;
        }
        return Enum.TryParse(name, true, out key) && !IsModifierKey(key);
    }

    /// <summary>"Ctrl+Alt+V" → Win32 の修飾フラグと仮想キーコード。</summary>
    public static bool TryParse(string text, out uint modifiers, out uint vk) =>
        TryParseCombo(text, out modifiers, out vk, out var key) && (modifiers != 0 || CanBeStandalone(key));

    /// <summary>TryParse と同じだが、修飾キーなしのキー（"Escape" など）も受け付ける。</summary>
    public static bool TryParseCombo(string text, out uint modifiers, out uint vk) =>
        TryParseCombo(text, out modifiers, out vk, out _);

    private static bool TryParseCombo(string text, out uint modifiers, out uint vk, out Key parsedKey)
    {
        parsedKey = Key.None;
        modifiers = 0;
        vk = 0;
        Key? key = null;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= Native.MOD_CONTROL;
                    break;
                case "alt":
                    modifiers |= Native.MOD_ALT;
                    break;
                case "shift":
                    modifiers |= Native.MOD_SHIFT;
                    break;
                case "win":
                    modifiers |= Native.MOD_WIN;
                    break;
                default:
                    if (key != null || !TryParseKey(part, out var k)) return false;
                    key = k;
                    break;
            }
        }
        if (key == null) return false;
        parsedKey = key.Value;
        vk = (uint)KeyInterop.VirtualKeyFromKey(key.Value);
        return vk != 0;
    }

    /// <summary>同じキーかどうか（表記ゆれを無視して比べる）。</summary>
    public static bool SameKey(string a, string b) =>
        TryParseCombo(a, out var ma, out var va) && TryParseCombo(b, out var mb, out var vb) && ma == mb && va == vb;

    /// <summary>表示用（"Ctrl+Up" → "Ctrl + ↑"）。</summary>
    public static string Display(string text) =>
        string.Join(" + ", text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.ToLowerInvariant() switch
            {
                "up" => "↑",
                "down" => "↓",
                "left" => "←",
                "right" => "→",
                "escape" => "Esc",
                _ => p,
            }));
}
