namespace MonitorInputSwitcher;

internal enum StepOutcome { Done, Skipped, Failed }

internal sealed record StepResult(HotkeyBinding Row, StepOutcome Outcome, string Text)
{
    public HotkeyAction Action => Row.Action;
}

/// <summary>
/// Runs the rows of one shortcut in a fixed order: connect displays, wait until they answer,
/// switch inputs and brightness, then disconnect displays. A row whose monitor is not in use
/// (and is not set to connect first) is skipped, not reported as an error.
/// </summary>
internal static class ShortcutRunner
{
    private const int DefaultBrightnessStep = 10;
    // After SetDisplayConfig, Windows needs about 1-3 s before the monitor shows up and answers DDC/CI.
    private static readonly TimeSpan DdcReadyTimeout = TimeSpan.FromSeconds(8);

    public static List<StepResult> Run(IReadOnlyList<HotkeyBinding> rows, AppSettings settings)
    {
        var results = new List<StepResult>();
        var targets = DisplayTopology.GetTargets();
        DisplayTarget? TargetOf(HotkeyBinding b) =>
            targets.FirstOrDefault(t => t.Key.Equals(b.MonitorKey, StringComparison.OrdinalIgnoreCase))
            ?? (targets.Count(t => t.HardwareId.Equals(b.MonitorHardwareId, StringComparison.OrdinalIgnoreCase)) == 1
                ? targets.First(t => t.HardwareId.Equals(b.MonitorHardwareId, StringComparison.OrdinalIgnoreCase)) : null);

        // Toggle rows decide from the state before anything changes.
        var connects = new List<(HotkeyBinding Row, DisplayTarget Target)>();
        var disconnects = new List<(HotkeyBinding Row, DisplayTarget Target)>();
        var monitorRows = new List<HotkeyBinding>();
        foreach (var row in rows)
        {
            var target = TargetOf(row);
            switch (row.Action)
            {
                case HotkeyAction.ConnectDisplay or HotkeyAction.DisconnectDisplay or HotkeyAction.ToggleDisplay:
                    if (target == null) { results.Add(Skip(row, settings, "display is not plugged in")); break; }
                    var connect = row.Action == HotkeyAction.ConnectDisplay || (row.Action == HotkeyAction.ToggleDisplay && !target.Active);
                    (connect ? connects : disconnects).Add((row, target));
                    break;
                default:
                    if (row.ConnectFirst && target is { Active: false }) connects.Add((row, target));
                    monitorRows.Add(row);
                    break;
            }
        }

        // 1. Connect.
        var justConnected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (row, target) in connects.DistinctBy(c => c.Target.Key))
        {
            if (target.Active) continue;
            var error = DisplayTopology.Connect(target);
            if (error == null) justConnected.Add(target.Key);
            if (row.Action is HotkeyAction.ConnectDisplay or HotkeyAction.ToggleDisplay)
                results.Add(error == null ? Done(row, $"{settings.DisplayNameFor(target.Key, target.Name)} connected") : Fail(row, $"{settings.DisplayNameFor(target.Key, target.Name)}: {error}"));
            else
                // A row of its own, so a later failed input switch does not hide that the display was connected.
                results.Add(error == null
                    ? Done(new HotkeyBinding { MonitorKey = target.Key, MonitorName = target.Name, Action = HotkeyAction.ConnectDisplay }, $"{settings.DisplayNameFor(target.Key, target.Name)} connected")
                    : Fail(row, $"{settings.DisplayNameFor(target.Key, target.Name)}: could not connect it first. {error}"));
        }
        // Rows of explicit connect actions whose display was already in use: nothing to do.
        foreach (var (row, target) in connects.Where(c => c.Row.Action == HotkeyAction.ConnectDisplay && c.Target.Active))
            results.Add(Skip(row, settings, $"{settings.DisplayNameFor(target.Key, target.Name)} is already in use"));

        // 2 + 3. Inputs and brightness.
        foreach (var row in monitorRows)
        {
            // Its "connect first" already failed and was reported.
            if (results.Any(r => r.Outcome == StepOutcome.Failed && ReferenceEquals(r.Row, row))) continue;
            var device = justConnected.Contains(TargetOf(row)?.Key ?? "")
                ? WaitForDdc(row)
                : MonitorManager.Find(row.MonitorKey, row.MonitorHardwareId);
            if (device == null)
            {
                results.Add(justConnected.Contains(TargetOf(row)?.Key ?? "")
                    ? Fail(row, $"{settings.MonitorNameOf(row)}: connected, but it did not answer over DDC/CI in time")
                    : Skip(row, settings, "monitor is not in use"));
                continue;
            }
            results.Add(RunMonitorAction(row, device, settings));
        }

        // 4. Disconnect.
        foreach (var (row, target) in disconnects)
        {
            if (!target.Active) { results.Add(Skip(row, settings, $"{settings.DisplayNameFor(target.Key, target.Name)} is not in use")); continue; }
            var error = DisplayTopology.Disconnect(target);
            results.Add(error == null ? Done(row, $"{settings.DisplayNameFor(target.Key, target.Name)} disconnected") : Fail(row, $"{settings.DisplayNameFor(target.Key, target.Name)}: {error}"));
        }
        return results;
    }

    private static MonitorDevice? WaitForDdc(HotkeyBinding row)
    {
        var deadline = DateTime.UtcNow + DdcReadyTimeout;
        while (DateTime.UtcNow < deadline)
        {
            var device = MonitorManager.Find(row.MonitorKey, row.MonitorHardwareId);
            if (device != null && MonitorManager.GetInput(device) != null) return device;
            Thread.Sleep(300);
        }
        return null;
    }

    private static StepResult RunMonitorAction(HotkeyBinding b, MonitorDevice device, AppSettings settings)
    {
        var step = b.Brightness > 0 ? b.Brightness : DefaultBrightnessStep;
        switch (b.Action)
        {
            case HotkeyAction.SwitchInput:
                var name = settings.InputDisplayName(b.MonitorKey, b.Input);
                return MonitorManager.SetInput(device, b.Input)
                    ? Done(b, $"{settings.DisplayNameFor(device.Key, device.Name)} → {name}")
                    : Fail(b, $"{settings.DisplayNameFor(device.Key, device.Name)} → {name}: the monitor did not accept the command");
            case HotkeyAction.BrightnessUp:
            case HotkeyAction.BrightnessDown:
                var now = MonitorManager.ChangeBrightness(device, b.Action == HotkeyAction.BrightnessUp ? step : -step);
                return now is { } v ? Done(b, $"{settings.DisplayNameFor(device.Key, device.Name)}: brightness {v}%") : Fail(b, $"{settings.DisplayNameFor(device.Key, device.Name)}: could not change brightness");
            case HotkeyAction.SetBrightness:
                return MonitorManager.SetBrightness(device, b.Brightness)
                    ? Done(b, $"{settings.DisplayNameFor(device.Key, device.Name)}: brightness {b.Brightness}%")
                    : Fail(b, $"{settings.DisplayNameFor(device.Key, device.Name)}: could not set brightness");
            default:
                return Fail(b, $"Unknown action {b.Action}");
        }
    }

    private static StepResult Done(HotkeyBinding b, string text) => new(b, StepOutcome.Done, text);
    private static StepResult Fail(HotkeyBinding b, string text) => new(b, StepOutcome.Failed, text);
    private static StepResult Skip(HotkeyBinding b, AppSettings settings, string why) => new(b, StepOutcome.Skipped, $"{settings.MonitorNameOf(b)}: {why}");
}
