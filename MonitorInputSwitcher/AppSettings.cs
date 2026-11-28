using System.Text.Json;

namespace MonitorInputSwitcher;

/// <summary>One hotkey action. Several bindings with the same hotkey run together.</summary>
internal sealed class HotkeyBinding
{
    public string Hotkey { get; set; } = "";
    public string MonitorKey { get; set; } = "";
    public string MonitorHardwareId { get; set; } = "";
    public string MonitorName { get; set; } = "";
    public uint Input { get; set; }
}

internal sealed class AppSettings
{
    public List<HotkeyBinding> Bindings { get; set; } = new();
    public bool ShowNotifications { get; set; } = true;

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
