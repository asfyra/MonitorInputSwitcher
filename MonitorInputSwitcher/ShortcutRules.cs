namespace MonitorInputSwitcher;

/// <summary>
/// Which rows may share one shortcut. A shortcut may hold one row of each kind per monitor, so
/// "switch the HP to the other PC and disconnect it" is allowed, but two inputs for one monitor are not.
/// </summary>
internal static class ShortcutRules
{
    private enum Kind { Input, Brightness, Display, SettingsPage }

    private static Kind KindOf(HotkeyAction action) => action switch
    {
        HotkeyAction.SwitchInput => Kind.Input,
        HotkeyAction.BrightnessUp or HotkeyAction.BrightnessDown or HotkeyAction.SetBrightness => Kind.Brightness,
        HotkeyAction.ConnectDisplay or HotkeyAction.DisconnectDisplay or HotkeyAction.ToggleDisplay => Kind.Display,
        _ => Kind.SettingsPage,
    };

    /// <summary>Returns why the candidate row conflicts with an existing row, or null when it may be added.</summary>
    /// <param name="presentKeys">Keys of monitors Windows sees now; tells two identical monitors apart.</param>
    public static string? FindConflict(IEnumerable<HotkeyBinding> existing, HotkeyBinding candidate, IReadOnlyCollection<string> presentKeys)
    {
        var kind = KindOf(candidate.Action);
        foreach (var row in existing)
        {
            if (row.Hotkey != candidate.Hotkey || KindOf(row.Action) != kind) continue;
            if (kind == Kind.SettingsPage) return $"{row.Hotkey} already opens the display settings.";

            var sameKey = MonitorKeys.Same(row.MonitorKey, candidate.MonitorKey);
            if (!sameKey && !SameModelOnAnotherPort(row, candidate, presentKeys)) continue;

            var what = kind switch
            {
                Kind.Input => $"switches {row.MonitorName} to {InputNames.ShortName(row.Input)}. One shortcut can set only one input per monitor",
                Kind.Brightness => $"changes the brightness of {row.MonitorName}. One shortcut can do only one brightness step per monitor",
                _ => $"connects or disconnects {row.MonitorName}. One shortcut can do only one display action per monitor",
            };
            var note = sameKey ? "" : " (Same model on another port: it is probably the same monitor. Remove the old row.)";
            return $"{row.Hotkey} already {what}.{note}";
        }
        return null;
    }

    // A monitor moved to another port gets a new key; old rows still reach it by model.
    // Two different keys are two monitors only when Windows sees both of them now.
    private static bool SameModelOnAnotherPort(HotkeyBinding a, HotkeyBinding b, IReadOnlyCollection<string> presentKeys) =>
        a.MonitorHardwareId.Length > 0
        && string.Equals(a.MonitorHardwareId, b.MonitorHardwareId, StringComparison.OrdinalIgnoreCase)
        && !(presentKeys.Any(k => MonitorKeys.Same(k, a.MonitorKey)) && presentKeys.Any(k => MonitorKeys.Same(k, b.MonitorKey)));
}
