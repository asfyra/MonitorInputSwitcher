namespace MonitorInputSwitcher;

internal sealed record MonitorState(MonitorDevice Device, IReadOnlyList<uint> Inputs, uint? Current)
{
    public bool HasDdc => Current.HasValue || Inputs.Count > 0;
}

internal sealed class TrayApp : ApplicationContext
{
    // DDC/CI calls to one monitor must not overlap; the monitor drops or mixes the replies.
    private static readonly SemaphoreSlim DdcGate = new(1, 1);

    private readonly SynchronizationContext _ui;
    private readonly MessageWindow _window = new();
    private readonly NotifyIcon _notify;
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _displayChangeDelay = new() { Interval = 2500 };
    private AppSettings _settings;
    private List<MonitorState> _monitors = new();
    private bool _refreshing;

    public TrayApp()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _settings = AppSettings.Load();
        MonitorManager.SeedCapabilities(_settings.KnownInputs);

        _notify = new NotifyIcon
        {
            Icon = AppIcon.CreateIcon(32),
            Text = "Monitor Input Switcher",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notify.MouseUp += (_, e) =>
        {
            // Left click opens the same menu as right click.
            if (e.Button == MouseButtons.Left)
                typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(_notify, null);
        };
        _menu.Opening += (_, _) => { BuildMenu(); _ = RefreshAsync(); };

        _window.HotkeyPressed += OnHotkey;
        _window.DisplayChanged += () => { _displayChangeDelay.Stop(); _displayChangeDelay.Start(); };
        _displayChangeDelay.Tick += (_, _) => { _displayChangeDelay.Stop(); _ = RefreshAsync(); };

        RegisterHotkeys(showProblems: true);
        BuildMenu();
        _ = RefreshAsync();
    }

    private void RegisterHotkeys(bool showProblems)
    {
        var hotkeys = _settings.Bindings
            .Select(b => Hotkey.TryParse(b.Hotkey, out var hk) ? hk : (Hotkey?)null)
            .Where(h => h.HasValue).Select(h => h!.Value);
        var failed = _window.SetHotkeys(hotkeys);
        if (failed.Count > 0 && showProblems)
            ShowBalloon("Some shortcuts are not available",
                $"Another program already uses: {string.Join(", ", failed)}. Choose other keys in Settings.", ToolTipIcon.Warning);
    }

    private async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var states = await Task.Run(async () =>
            {
                await DdcGate.WaitAsync();
                try
                {
                    return MonitorManager.GetMonitors().Select(m =>
                    {
                        var inputs = MonitorManager.GetSupportedInputs(m);
                        var current = MonitorManager.GetInput(m);
                        return new MonitorState(m, inputs, current);
                    }).ToList();
                }
                finally { DdcGate.Release(); }
            });
            _monitors = states;
            SaveLearnedCapabilities();
            if (_menu.Visible) BuildMenu();
        }
        catch (Exception ex)
        {
            ShowBalloon("Could not read the monitors", ex.Message, ToolTipIcon.Error);
        }
        finally { _refreshing = false; }
    }

    private void SaveLearnedCapabilities()
    {
        var learned = MonitorManager.ExportCapabilities();
        if (learned.Count == _settings.KnownInputs.Count && learned.All(kv =>
                _settings.KnownInputs.TryGetValue(kv.Key, out var v) && v.SequenceEqual(kv.Value))) return;
        _settings.KnownInputs = learned;
        TrySave();
    }

    private void BuildMenu()
    {
        _menu.SuspendLayout();
        _menu.Items.Clear();

        if (_monitors.Count == 0)
            _menu.Items.Add(new ToolStripMenuItem("Reading monitors…") { Enabled = false });

        foreach (var state in _monitors)
        {
            _menu.Items.Add(new ToolStripMenuItem(state.Device.Name) { Enabled = false, Font = new Font(_menu.Font, FontStyle.Bold) });
            if (!state.HasDdc)
            {
                _menu.Items.Add(new ToolStripMenuItem("    No DDC/CI (built-in screen, or DDC/CI is off in the monitor menu)") { Enabled = false });
                continue;
            }
            foreach (var input in InputsToShow(state))
            {
                var item = new ToolStripMenuItem("    " + InputNames.Describe(input)) { Checked = state.Current == input };
                var hotkey = _settings.Bindings.FirstOrDefault(b => b.MonitorKey == state.Device.Key && b.Input == input)?.Hotkey;
                if (hotkey != null) item.ShortcutKeyDisplayString = hotkey;
                var device = state.Device;
                item.Click += (_, _) => _ = SwitchAsync(new[] { (device.Key, device.HardwareId, device.Name, input) }, notifySuccess: false);
                _menu.Items.Add(item);
            }
        }

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Refresh monitors", null, (_, _) => { MonitorManager.ForgetCapabilities(); _ = RefreshAsync(); });
        _menu.Items.Add("Shortcuts…", null, (_, _) => OpenSettings());
        _menu.Items.Add(new ToolStripMenuItem("Start with Windows", null, (_, _) => { Autostart.Enabled = !Autostart.Enabled; })
            { Checked = Autostart.Enabled });
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => ExitThread());
        _menu.ResumeLayout();
    }

    internal static IEnumerable<uint> InputsToShow(MonitorState state)
    {
        if (state.Inputs.Count > 0) return state.Inputs;
        // Monitor answers but does not list its inputs: offer the usual DisplayPort and HDMI values.
        var fallback = new List<uint> { 0x0F, 0x10, 0x11, 0x12 };
        if (state.Current is { } c && !fallback.Contains(c)) fallback.Add(c);
        return fallback;
    }

    private void OnHotkey(Hotkey hotkey)
    {
        var text = hotkey.ToString();
        var targets = _settings.Bindings
            .Where(b => Hotkey.TryParse(b.Hotkey, out var hk) && hk == hotkey)
            .Select(b => (b.MonitorKey, b.MonitorHardwareId, b.MonitorName, b.Input))
            .ToList();
        if (targets.Count > 0) _ = SwitchAsync(targets, notifySuccess: _settings.ShowNotifications);
    }

    private async Task SwitchAsync(IReadOnlyList<(string Key, string HardwareId, string Name, uint Input)> targets, bool notifySuccess)
    {
        var results = await Task.Run(async () =>
        {
            await DdcGate.WaitAsync();
            try
            {
                return targets.Select(t =>
                {
                    var device = MonitorManager.Find(t.Key, t.HardwareId);
                    if (device == null) return (t.Name, t.Input, ok: false, error: "monitor not found");
                    return MonitorManager.SetInput(device, t.Input)
                        ? (device.Name, t.Input, ok: true, error: "")
                        : (device.Name, t.Input, ok: false, error: "the monitor did not accept the command");
                }).ToList();
            }
            finally { DdcGate.Release(); }
        });

        var failed = results.Where(r => !r.ok).ToList();
        if (failed.Count > 0)
            ShowBalloon("Could not switch input",
                string.Join("\n", failed.Select(r => $"{r.Name} → {InputNames.Describe(r.Input)}: {r.error}")), ToolTipIcon.Warning);
        else if (notifySuccess)
            ShowBalloon("Input switched", string.Join("\n", results.Select(r => $"{r.Name} → {InputNames.Describe(r.Input)}")), ToolTipIcon.Info);

        _ = RefreshAsync();
    }

    private void OpenSettings()
    {
        // Registered hotkeys never reach the shortcut box, so release them while the user types.
        _window.SetHotkeys(Array.Empty<Hotkey>());
        using var form = new SettingsForm(_settings, _monitors);
        if (form.ShowDialog() != DialogResult.OK)
        {
            RegisterHotkeys(showProblems: false);
            return;
        }
        _settings.Bindings = form.Bindings;
        _settings.ShowNotifications = form.ShowNotifications;
        TrySave();
        RegisterHotkeys(showProblems: true);
        BuildMenu();
    }

    private void TrySave()
    {
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowBalloon("Could not save settings", ex.Message, ToolTipIcon.Error);
        }
    }

    private void ShowBalloon(string title, string text, ToolTipIcon icon) =>
        _ui.Post(_ => _notify.ShowBalloonTip(3000, title, text, icon), null);

    protected override void ExitThreadCore()
    {
        _notify.Visible = false;
        _notify.Dispose();
        _window.Dispose();
        _displayChangeDelay.Dispose();
        base.ExitThreadCore();
    }
}
