using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using static MonitorInputSwitcher.NativeMethods;

namespace MonitorInputSwitcher;

/// <summary>A monitor as Windows sees it now.</summary>
/// <param name="Key">Device interface path. Stable while the monitor stays on the same port.</param>
/// <param name="HardwareId">EDID vendor + product code, for example DELA0F4. Fallback match when the port changes.</param>
internal sealed record MonitorDevice(string Key, string HardwareId, string Name, string DisplayName);

/// <summary>Reads and sets the input source (VCP 0x60) over DDC/CI.</summary>
internal static class MonitorManager
{
    private const byte VcpInputSource = 0x60;
    private const byte VcpBrightness = 0x10;

    // A capabilities request takes 1-3 seconds per monitor, so keep the result.
    private static readonly ConcurrentDictionary<string, IReadOnlyList<uint>> CapsCache = new();

    public static void SeedCapabilities(IReadOnlyDictionary<string, List<uint>> known)
    {
        foreach (var (key, inputs) in known)
            if (inputs.Count > 0) CapsCache[key] = inputs;
    }

    public static void ForgetCapabilities() => CapsCache.Clear();

    public static Dictionary<string, List<uint>> ExportCapabilities() =>
        CapsCache.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());

    public static List<MonitorDevice> GetMonitors()
    {
        var result = new List<MonitorDevice>();
        ForEachPhysicalMonitor((device, _) => { result.Add(device); return false; });
        return result;
    }

    public static MonitorDevice? Find(string key, string? hardwareId)
    {
        var monitors = GetMonitors();
        var exact = monitors.FirstOrDefault(m => m.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        if (string.IsNullOrEmpty(hardwareId)) return null;
        var sameModel = monitors.Where(m => m.HardwareId.Equals(hardwareId, StringComparison.OrdinalIgnoreCase)).ToList();
        return sameModel.Count == 1 ? sameModel[0] : null;
    }

    public static uint? GetInput(MonitorDevice monitor)
    {
        uint? value = null;
        WithHandle(monitor, h =>
        {
            if (Retry(() => GetVCPFeatureAndVCPFeatureReply(h, VcpInputSource, out _, out var current, out _) ? current : (uint?)null) is { } v)
                value = v & 0xFFFF;
        });
        return value;
    }

    public static bool SetInput(MonitorDevice monitor, uint input)
    {
        var ok = false;
        WithHandle(monitor, h => ok = Retry(() => SetVCPFeature(h, VcpInputSource, input) ? true : (bool?)null) ?? false);
        return ok;
    }

    /// <summary>Brightness in percent (0-100), or null when the monitor does not answer.</summary>
    public static int? GetBrightness(MonitorDevice monitor)
    {
        int? percent = null;
        WithHandle(monitor, h => percent = ReadBrightness(h)?.Percent);
        return percent;
    }

    /// <summary>Sets brightness in percent. The monitor's own maximum (often 100) is respected.</summary>
    public static bool SetBrightness(MonitorDevice monitor, int percent)
    {
        var ok = false;
        WithHandle(monitor, h => ok = WriteBrightness(h, percent));
        return ok;
    }

    /// <summary>Adds delta percent to the current brightness. Returns the new value, or null on failure.</summary>
    public static int? ChangeBrightness(MonitorDevice monitor, int delta)
    {
        int? result = null;
        WithHandle(monitor, h =>
        {
            if (ReadBrightness(h) is not { } now) return;
            var target = Math.Clamp(now.Percent + delta, 0, 100);
            if (WriteBrightness(h, target)) result = target;
        });
        return result;
    }

    private readonly record struct Brightness(uint Current, uint Max)
    {
        public int Percent => Max == 0 ? 0 : (int)Math.Round(Current * 100.0 / Max);
    }

    private static Brightness? ReadBrightness(IntPtr h) =>
        Retry(() => GetVCPFeatureAndVCPFeatureReply(h, VcpBrightness, out _, out var current, out var max)
            ? new Brightness(current, max) : (Brightness?)null);

    private static bool WriteBrightness(IntPtr h, int percent)
    {
        var max = ReadBrightness(h)?.Max ?? 100;
        var value = (uint)Math.Round(Math.Clamp(percent, 0, 100) * max / 100.0);
        return Retry(() => SetVCPFeature(h, VcpBrightness, value) ? true : (bool?)null) ?? false;
    }

    /// <summary>Input values the monitor reports in its capabilities string. Empty when the monitor does not report them.</summary>
    public static IReadOnlyList<uint> GetSupportedInputs(MonitorDevice monitor)
    {
        if (CapsCache.TryGetValue(monitor.Key, out var cached)) return cached;
        IReadOnlyList<uint> inputs = Array.Empty<uint>();
        WithHandle(monitor, h =>
        {
            var caps = Retry(() => ReadCapabilities(h));
            if (caps != null) inputs = ParseInputSources(caps);
        });
        if (inputs.Count > 0) CapsCache[monitor.Key] = inputs;
        return inputs;
    }

    private static string? ReadCapabilities(IntPtr handle)
    {
        if (!GetCapabilitiesStringLength(handle, out var length) || length == 0) return null;
        var sb = new StringBuilder((int)length);
        return CapabilitiesRequestAndCapabilitiesReply(handle, sb, length) ? sb.ToString() : null;
    }

    /// <summary>Finds the value list of code 60 inside vcp(...), for example "vcp(02 10 60(0F 11 12) ...)".</summary>
    internal static IReadOnlyList<uint> ParseInputSources(string caps)
    {
        var start = caps.IndexOf("vcp(", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return Array.Empty<uint>();
        var i = start + 4;
        var depth = 0;
        string? lastCode = null;
        var token = new StringBuilder();
        while (i < caps.Length)
        {
            var c = caps[i];
            if (c == '(')
            {
                if (token.Length > 0) { lastCode = token.ToString(); token.Clear(); }
                if (depth == 0 && string.Equals(lastCode, "60", StringComparison.Ordinal))
                {
                    var end = caps.IndexOf(')', i);
                    if (end < 0) break;
                    return caps[(i + 1)..end]
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : (uint?)null)
                        .Where(v => v.HasValue).Select(v => v!.Value).Distinct().ToList();
                }
                depth++;
            }
            else if (c == ')')
            {
                if (depth == 0) break;
                depth--;
                token.Clear();
            }
            else if (char.IsWhiteSpace(c))
            {
                if (token.Length > 0 && depth == 0) { lastCode = token.ToString(); }
                token.Clear();
            }
            else
            {
                token.Append(c);
            }
            i++;
        }
        return Array.Empty<uint>();
    }

    private static T? Retry<T>(Func<T?> action) where T : struct => RetryCore(() => action());
    private static string? Retry(Func<string?> action) => RetryCore(action);

    // DDC/CI over I2C drops commands now and then; a short retry fixes most of them.
    private static T RetryCore<T>(Func<T> action)
    {
        T result = action();
        for (var attempt = 1; attempt < 3 && result == null; attempt++)
        {
            Thread.Sleep(60);
            result = action();
        }
        return result;
    }

    private static void WithHandle(MonitorDevice target, Action<IntPtr> action) =>
        ForEachPhysicalMonitor((device, handle) =>
        {
            if (!device.Key.Equals(target.Key, StringComparison.OrdinalIgnoreCase)) return false;
            action(handle);
            return true;
        });

    /// <summary>Calls visit for each physical monitor until it returns true. Handles are released after the call.</summary>
    private static void ForEachPhysicalMonitor(Func<MonitorDevice, IntPtr, bool> visit)
    {
        var hMonitors = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref RECT _, IntPtr _) => { hMonitors.Add(h); return true; }, IntPtr.Zero);

        foreach (var hMonitor in hMonitors)
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hMonitor, ref info)) continue;

            var deviceIds = GetActiveMonitorDeviceIds(info.szDevice);
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count) || count == 0) continue;
            var physical = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physical)) continue;

            var stop = false;
            try
            {
                for (var i = 0; i < count && !stop; i++)
                {
                    var key = i < deviceIds.Count ? deviceIds[i] : $"{info.szDevice}#{i}";
                    var hardwareId = HardwareIdFromKey(key);
                    var name = ReadEdidName(key) ?? physical[i].szPhysicalMonitorDescription;
                    var device = new MonitorDevice(key, hardwareId, name, info.szDevice);
                    stop = visit(device, physical[i].hPhysicalMonitor);
                }
            }
            finally
            {
                foreach (var p in physical) DestroyPhysicalMonitor(p.hPhysicalMonitor);
            }
            if (stop) return;
        }
    }

    private static List<string> GetActiveMonitorDeviceIds(string adapterDevice)
    {
        var ids = new List<string>();
        for (uint i = 0; ; i++)
        {
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevices(adapterDevice, i, ref dd, EDD_GET_DEVICE_INTERFACE_NAME)) break;
            if ((dd.StateFlags & DISPLAY_DEVICE_ACTIVE) != 0) ids.Add(dd.DeviceID);
        }
        return ids;
    }

    // Key format: \\?\DISPLAY#DELA0F4#5&2b8e0a4d&0&UID4353#{e6f07b5f-...}
    private static string HardwareIdFromKey(string key)
    {
        var parts = key.Split('#');
        return parts.Length >= 3 ? parts[1] : "";
    }

    private static string? ReadEdidName(string key)
    {
        var parts = key.Split('#');
        if (parts.Length < 3) return null;
        try
        {
            using var reg = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters");
            if (reg?.GetValue("EDID") is not byte[] edid || edid.Length < 128) return null;
            for (var offset = 54; offset <= 108; offset += 18)
            {
                if (edid[offset] == 0 && edid[offset + 1] == 0 && edid[offset + 3] == 0xFC)
                {
                    var name = Encoding.ASCII.GetString(edid, offset + 5, 13);
                    var cut = name.IndexOf('\n');
                    return (cut >= 0 ? name[..cut] : name).Trim();
                }
            }
        }
        catch (Exception)
        {
            // EDID is only for a nicer name; the caller falls back to the driver description.
        }
        return null;
    }
}
