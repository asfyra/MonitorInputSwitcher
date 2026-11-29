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

    public static string DescribeBinding(HotkeyBinding b, AppSettings settings) => b.Action switch
    {
        HotkeyAction.SwitchInput => settings.InputMenuName(b.MonitorKey, b.Input),
        HotkeyAction.BrightnessUp => $"Brightness +{b.Brightness}%",
        HotkeyAction.BrightnessDown => $"Brightness −{b.Brightness}%",
        HotkeyAction.SetBrightness => $"Brightness {b.Brightness}%",
        _ => b.Action.ToString(),
    };

    /// <summary>Input lists from each monitor's capabilities, by monitor key. Reading them takes seconds.</summary>
    public Dictionary<string, List<uint>> KnownInputs { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorInputSwitcher");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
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
