namespace MonitorInputSwitcher;

/// <summary>Names for VCP 0x60 (Input Source) values from the MCCS standard.</summary>
internal static class InputNames
{
    private static readonly Dictionary<uint, string> Names = new()
    {
        [0x01] = "VGA 1",
        [0x02] = "VGA 2",
        [0x03] = "DVI 1",
        [0x04] = "DVI 2",
        [0x05] = "Composite 1",
        [0x06] = "Composite 2",
        [0x07] = "S-Video 1",
        [0x08] = "S-Video 2",
        [0x09] = "Tuner 1",
        [0x0A] = "Tuner 2",
        [0x0B] = "Tuner 3",
        [0x0C] = "Component 1",
        [0x0D] = "Component 2",
        [0x0E] = "Component 3",
        [0x0F] = "DisplayPort 1",
        [0x10] = "DisplayPort 2",
        [0x11] = "HDMI 1",
        [0x12] = "HDMI 2",
        // Not in MCCS, but Dell and several other vendors use it for USB-C.
        [0x1B] = "USB-C",
    };

    public static string ShortName(uint value) =>
        Names.TryGetValue(value, out var name) ? name : $"0x{value:X2}";

    public static string Describe(uint value) =>
        Names.TryGetValue(value, out var name) ? $"{name} (0x{value:X2})" : $"Input 0x{value:X2}";

    public static IEnumerable<uint> CommonValues => Names.Keys;
}
