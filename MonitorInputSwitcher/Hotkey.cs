using static MonitorInputSwitcher.NativeMethods;

namespace MonitorInputSwitcher;

/// <summary>A key combination in text form, for example "Ctrl+Alt+F1".</summary>
internal readonly record struct Hotkey(uint Modifiers, Keys Key)
{
    public override string ToString()
    {
        var parts = new List<string>();
        if ((Modifiers & MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((Modifiers & MOD_ALT) != 0) parts.Add("Alt");
        if ((Modifiers & MOD_SHIFT) != 0) parts.Add("Shift");
        if ((Modifiers & MOD_WIN) != 0) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    public static bool TryParse(string text, out Hotkey hotkey)
    {
        hotkey = default;
        uint mods = 0;
        Keys? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= MOD_CONTROL; break;
                case "alt": mods |= MOD_ALT; break;
                case "shift": mods |= MOD_SHIFT; break;
                case "win": mods |= MOD_WIN; break;
                default:
                    var name = raw.Length == 1 && char.IsDigit(raw[0]) ? "D" + raw : raw;
                    if (!Enum.TryParse<Keys>(name, ignoreCase: true, out var k)) return false;
                    key = k;
                    break;
            }
        }
        if (key is null || mods == 0) return false;
        hotkey = new Hotkey(mods, key.Value);
        return true;
    }

    public static bool IsModifierKey(Keys key) => key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu
        or Keys.LControlKey or Keys.RControlKey or Keys.LShiftKey or Keys.RShiftKey
        or Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin;

    private static string KeyName(Keys key) => key switch
    {
        >= Keys.D0 and <= Keys.D9 => ((int)(key - Keys.D0)).ToString(),
        _ => key.ToString(),
    };
}
