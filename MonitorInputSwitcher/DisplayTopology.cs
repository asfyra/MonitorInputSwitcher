using System.Runtime.InteropServices;

namespace MonitorInputSwitcher;

/// <summary>A display Windows can drive, in use or not.</summary>
/// <param name="Key">Device path; same format as <see cref="MonitorDevice.Key"/>.</param>
/// <param name="GdiName">Windows desktop name such as \\.\DISPLAY2; null when not in use.</param>
internal sealed record DisplayTarget(string Key, string HardwareId, string Name, bool Active, bool BuiltIn, LUID AdapterId, uint TargetId,
    string? GdiName = null)
{
    /// <summary>
    /// The number in \\.\DISPLAYn. Windows has no public API for the number on the Settings page;
    /// this one usually matches it, but not always.
    /// </summary>
    public int? WindowsNumber => GdiName != null && int.TryParse(GdiName.AsSpan(GdiName.LastIndexOf("DISPLAY", StringComparison.OrdinalIgnoreCase) + 7), out var n) ? n : null;
}

[StructLayout(LayoutKind.Sequential)]
internal struct LUID
{
    public uint LowPart;
    public int HighPart;
}

/// <summary>
/// Connects and disconnects displays with the Windows display configuration (CCD) API,
/// the same thing as "Extend desktop to this display" / "Disconnect this display" in Settings.
/// </summary>
internal static class DisplayTopology
{
    private const uint QDC_ALL_PATHS = 0x1;
    private const uint QDC_ONLY_ACTIVE_PATHS = 0x2;
    private const uint DISPLAYCONFIG_PATH_ACTIVE = 0x1;
    private const uint DISPLAYCONFIG_PATH_MODE_IDX_INVALID = 0xFFFFFFFF;
    private const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL = 0x80000000;
    private const uint SDC_APPLY = 0x80;
    private const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x20;
    private const uint SDC_SAVE_TO_DATABASE = 0x200;
    private const uint SDC_ALLOW_CHANGES = 0x400;
    private const int ERROR_SUCCESS = 0;

    public static List<DisplayTarget> GetTargets()
    {
        var (paths, _) = Query(QDC_ALL_PATHS);
        var result = new Dictionary<(uint, int, uint), DisplayTarget>();
        foreach (var p in paths)
        {
            if (p.targetInfo.targetAvailable == 0) continue;
            var id = (p.targetInfo.adapterId.LowPart, p.targetInfo.adapterId.HighPart, p.targetInfo.id);
            var active = (p.flags & DISPLAYCONFIG_PATH_ACTIVE) != 0;
            var gdiName = active ? GetSourceGdiName(p.sourceInfo.adapterId, p.sourceInfo.id) : null;
            if (result.TryGetValue(id, out var known))
            {
                if (active && !known.Active) result[id] = known with { Active = true, GdiName = gdiName };
                continue;
            }
            var name = GetTargetName(p.targetInfo.adapterId, p.targetInfo.id);
            if (string.IsNullOrEmpty(name.monitorDevicePath)) continue;
            var builtIn = p.targetInfo.outputTechnology == DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL;
            var parts = name.monitorDevicePath.Split('#');
            var friendly = !string.IsNullOrWhiteSpace(name.monitorFriendlyDeviceName) ? name.monitorFriendlyDeviceName
                : builtIn ? "Built-in display" : "Display";
            result[id] = new DisplayTarget(name.monitorDevicePath, parts.Length >= 3 ? parts[1] : "", friendly, active, builtIn,
                p.targetInfo.adapterId, p.targetInfo.id, gdiName);
        }
        return result.Values.OrderBy(t => !t.Active).ThenBy(t => t.WindowsNumber ?? int.MaxValue).ThenBy(t => t.Name).ToList();
    }

    public static DisplayTarget? Find(string key, string? hardwareId)
    {
        var targets = GetTargets();
        var exact = targets.FirstOrDefault(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (exact != null || string.IsNullOrEmpty(hardwareId)) return exact;
        var sameModel = targets.Where(t => t.HardwareId.Equals(hardwareId, StringComparison.OrdinalIgnoreCase)).ToList();
        return sameModel.Count == 1 ? sameModel[0] : null;
    }

    /// <summary>Stops using the display. Returns an error text, or null on success.</summary>
    public static string? Disconnect(DisplayTarget target)
    {
        var (paths, modes) = Query(QDC_ONLY_ACTIVE_PATHS);
        var keep = paths.Where(p => !IsTarget(p, target)).ToList();
        if (keep.Count == paths.Length) return null; // already disconnected
        if (keep.Count == 0) return "It is the only display in use. Windows needs at least one.";
        return Apply(keep, modes);
    }

    /// <summary>Starts using the display, extending the desktop. Returns an error text, or null on success.</summary>
    public static string? Connect(DisplayTarget target)
    {
        var (active, modes) = Query(QDC_ONLY_ACTIVE_PATHS);
        if (active.Any(p => IsTarget(p, target))) return null; // already connected

        // A new path needs a source (a desktop) the adapter is not using yet.
        var (all, _) = Query(QDC_ALL_PATHS);
        var usedSources = active.Select(p => (p.sourceInfo.adapterId.LowPart, p.sourceInfo.adapterId.HighPart, p.sourceInfo.id)).ToHashSet();
        var candidate = all.Where(p => IsTarget(p, target) && p.targetInfo.targetAvailable != 0)
            .Cast<PATH?>()
            .FirstOrDefault(p => !usedSources.Contains((p!.Value.sourceInfo.adapterId.LowPart, p.Value.sourceInfo.adapterId.HighPart, p.Value.sourceInfo.id)));
        if (candidate is not { } path) return "The graphics adapter has no free output for another display.";

        path.flags |= DISPLAYCONFIG_PATH_ACTIVE;
        // Invalid mode indexes plus SDC_ALLOW_CHANGES let Windows choose resolution and position.
        path.sourceInfo.modeInfoIdx = DISPLAYCONFIG_PATH_MODE_IDX_INVALID;
        path.targetInfo.modeInfoIdx = DISPLAYCONFIG_PATH_MODE_IDX_INVALID;
        var newPaths = active.ToList();
        newPaths.Add(path);
        return Apply(newPaths, modes);
    }

    private static bool IsTarget(PATH p, DisplayTarget t) =>
        p.targetInfo.id == t.TargetId &&
        p.targetInfo.adapterId.LowPart == t.AdapterId.LowPart &&
        p.targetInfo.adapterId.HighPart == t.AdapterId.HighPart;

    /// <summary>Applies the paths with only the modes they use, re-indexed.</summary>
    private static string? Apply(List<PATH> paths, MODE[] modes)
    {
        var usedModes = new List<MODE>();
        var remap = new Dictionary<uint, uint>();
        uint Map(uint index)
        {
            if (index == DISPLAYCONFIG_PATH_MODE_IDX_INVALID || index >= modes.Length) return DISPLAYCONFIG_PATH_MODE_IDX_INVALID;
            if (!remap.TryGetValue(index, out var mapped))
            {
                mapped = (uint)usedModes.Count;
                usedModes.Add(modes[index]);
                remap[index] = mapped;
            }
            return mapped;
        }

        var final = paths.Select(p =>
        {
            p.sourceInfo.modeInfoIdx = Map(p.sourceInfo.modeInfoIdx);
            p.targetInfo.modeInfoIdx = Map(p.targetInfo.modeInfoIdx);
            return p;
        }).ToArray();
        var modeArray = usedModes.ToArray();

        var rc = SetDisplayConfig((uint)final.Length, final, (uint)modeArray.Length, modeArray,
            SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_ALLOW_CHANGES | SDC_SAVE_TO_DATABASE);
        return rc == ERROR_SUCCESS ? null : rc switch
        {
            1610 or 31 => "Windows refused this layout. The laptop, dock or graphics card may not support this many displays at once. Disconnect another display first.",
            _ => $"Windows refused the change (error {rc}).",
        };
    }

    private static (PATH[] Paths, MODE[] Modes) Query(uint flags)
    {
        // The layout can change between the size call and the query call; retry once in that case.
        for (var attempt = 0; ; attempt++)
        {
            var rc = GetDisplayConfigBufferSizes(flags, out var pathCount, out var modeCount);
            if (rc != ERROR_SUCCESS) throw new InvalidOperationException($"GetDisplayConfigBufferSizes failed ({rc}).");
            var paths = new PATH[pathCount];
            var modes = new MODE[modeCount];
            rc = QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            const int ERROR_INSUFFICIENT_BUFFER = 122;
            if (rc == ERROR_INSUFFICIENT_BUFFER && attempt < 2) continue;
            if (rc != ERROR_SUCCESS) throw new InvalidOperationException($"QueryDisplayConfig failed ({rc}).");
            return (paths[..(int)pathCount], modes[..(int)modeCount]);
        }
    }

    private static string? GetSourceGdiName(LUID adapter, uint id)
    {
        var name = new SOURCE_NAME();
        name.header.type = 1; // DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME
        name.header.size = (uint)Marshal.SizeOf<SOURCE_NAME>();
        name.header.adapterId = adapter;
        name.header.id = id;
        return DisplayConfigGetSourceName(ref name) == ERROR_SUCCESS && !string.IsNullOrEmpty(name.viewGdiDeviceName) ? name.viewGdiDeviceName : null;
    }

    private static TARGET_NAME GetTargetName(LUID adapter, uint id)
    {
        var name = new TARGET_NAME();
        name.header.type = 2; // DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME
        name.header.size = (uint)Marshal.SizeOf<TARGET_NAME>();
        name.header.adapterId = adapter;
        name.header.id = id;
        DisplayConfigGetDeviceInfo(ref name);
        return name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SOURCE { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RATIONAL { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TARGET
    {
        public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation;
        public uint scaling; public RATIONAL refreshRate; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PATH { public SOURCE sourceInfo; public TARGET targetInfo; public uint flags; }

    // DISPLAYCONFIG_MODE_INFO is a 64-byte struct with a union; it is only copied through, never read.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct MODE { public uint infoType; public uint id; public LUID adapterId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TARGET_NAME
    {
        public HEADER header; public uint flags; public uint outputTechnology; public ushort edidManufactureId;
        public ushort edidProductCodeId; public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SOURCE_NAME
    {
        public HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int DisplayConfigGetSourceName(ref SOURCE_NAME requestPacket);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] PATH[] pathArray,
        ref uint numModeInfoArrayElements, [Out] MODE[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(uint numPathArrayElements, [In] PATH[] pathArray,
        uint numModeInfoArrayElements, [In] MODE[] modeInfoArray, uint flags);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref TARGET_NAME requestPacket);
}
