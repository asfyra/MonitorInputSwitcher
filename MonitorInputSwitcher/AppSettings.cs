using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonitorInputSwitcher;

[JsonConverter(typeof(JsonStringEnumConverter<HotkeyAction>))]
internal enum HotkeyAction
{
    SwitchInput,
    BrightnessUp,
    BrightnessDown,
    SetBrightness,
    ConnectDisplay,
    DisconnectDisplay,
    ToggleDisplay,
    /// <summary>Opens Windows Settings > Display. The binding's monitor is not used.</summary>
    OpenDisplaySettings,
}

/// <summary>One hotkey action. Several bindings with the same hotkey run together.</summary>
internal sealed class HotkeyBinding
{
    public string Hotkey { get; set; } = "";
    public string MonitorKey { get; set; } = "";
    public string MonitorHardwareId { get; set; } = "";
    public string MonitorName { get; set; } = "";
    public HotkeyAction Action { get; set; } = HotkeyAction.SwitchInput;
    public uint Input { get; set; }
    /// <summary>Percent for SetBrightness, step for BrightnessUp/Down.</summary>
    public int Brightness { get; set; }
    /// <summary>Input and brightness actions: connect the display first when Windows does not use it.</summary>
    public bool ConnectFirst { get; set; }
}

internal static class MonitorKeys
{
    /// <summary>
    /// Windows returns the same device path from two APIs (EnumDisplayDevices and QueryDisplayConfig),
    /// and the case of the letters is not guaranteed to match.
    /// </summary>
    public static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>User's own name for a display, for example "Left BenQ". Tells identical models apart.</summary>
internal sealed class DisplayLabel
{
    public string MonitorKey { get; set; } = "";
    public string Label { get; set; } = "";
}

/// <summary>User's own name for one input of one monitor, for example "Work laptop".</summary>
internal sealed class InputLabel
{
    public string MonitorKey { get; set; } = "";
    public uint Input { get; set; }
    public string Label { get; set; } = "";
}

internal sealed class AppSettings
{
    public List<HotkeyBinding> Bindings { get; set; } = new();
    public List<InputLabel> InputLabels { get; set; } = new();
    public List<DisplayLabel> DisplayLabels { get; set; } = new();

    /// <summary>The user's name for the display when set, else the model name.</summary>
    public string DisplayNameFor(string monitorKey, string modelName) =>
        DisplayLabels.FirstOrDefault(l => MonitorKeys.Same(l.MonitorKey, monitorKey))?.Label is { Length: > 0 } label ? label : modelName;
    public bool ShowNotifications { get; set; } = true;

    public string? LabelFor(string monitorKey, uint input) =>
        InputLabels.FirstOrDefault(l => l.Input == input && l.MonitorKey.Equals(monitorKey, StringComparison.OrdinalIgnoreCase))?.Label is { Length: > 0 } label
            ? label : null;

    /// <summary>"Work laptop (HDMI 1)" when the user named the input, else the standard name. Used in alerts.</summary>
    public string InputDisplayName(string monitorKey, uint input) =>
        LabelFor(monitorKey, input) is { } label ? $"{label} ({InputNames.ShortName(input)})" : InputNames.Describe(input);

    /// <summary>The user's name with the standard name after it. Used in menus and lists.</summary>
    public string InputMenuName(string monitorKey, uint input) =>
        LabelFor(monitorKey, input) is { } label ? $"{label}  —  {InputNames.ShortName(input)}" : InputNames.Describe(input);

    /// <summary>Monitor name for lists and popups: the user's display name, else the name saved with the row.</summary>
    public string MonitorNameOf(HotkeyBinding b) => b.MonitorKey.Length == 0 ? "" : DisplayNameFor(b.MonitorKey, b.MonitorName);

    public static string DescribeBinding(HotkeyBinding b, AppSettings settings) =>
        DescribeAction(b, settings) + (b.ConnectFirst ? "  (connects first)" : "");

    private static string DescribeAction(HotkeyBinding b, AppSettings settings) => b.Action switch
    {
        HotkeyAction.SwitchInput => settings.InputMenuName(b.MonitorKey, b.Input),
        HotkeyAction.BrightnessUp => $"Brightness +{b.Brightness}%",
        HotkeyAction.BrightnessDown => $"Brightness −{b.Brightness}%",
        HotkeyAction.SetBrightness => $"Brightness {b.Brightness}%",
        HotkeyAction.ConnectDisplay => "Connect display",
        HotkeyAction.DisconnectDisplay => "Disconnect display",
        HotkeyAction.ToggleDisplay => "Toggle display (connect / disconnect)",
        HotkeyAction.OpenDisplaySettings => "Open Windows display settings",
        _ => b.Action.ToString(),
    };

    /// <summary>Input lists from each monitor's capabilities, by monitor key. Reading them takes seconds.</summary>
    public Dictionary<string, List<uint>> KnownInputs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorInputSwitcher");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
                // JSON gives a case-sensitive dictionary; monitor keys must match without case.
                loaded.KnownInputs = new Dictionary<string, List<uint>>(loaded.KnownInputs, StringComparer.OrdinalIgnoreCase);
                return loaded;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Keep a copy of the broken file so the user does not lose it when we save again.
            try { File.Copy(FilePath, FilePath + ".broken", overwrite: true); } catch (IOException) { }
        }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(temp, FilePath, overwrite: true);
    }
}
