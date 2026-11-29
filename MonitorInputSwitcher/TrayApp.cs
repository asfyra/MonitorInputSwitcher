namespace MonitorInputSwitcher;

internal sealed record MonitorState(MonitorDevice Device, IReadOnlyList<uint> Inputs, uint? Current, int? Brightness)
{
    public bool HasDdc => Current.HasValue || Inputs.Count > 0;
}

internal sealed class TrayApp : ApplicationContext
{
    // DDC/CI calls to one monitor must not overlap; the monitor drops or mixes the replies.
    private static readonly SemaphoreSlim DdcGate = new(1, 1);
    private const int DefaultBrightnessStep = 10;

    private readonly SynchronizationContext _ui;
    private readonly MessageWindow _window = new();
    private readonly NotifyIcon _notify;
    private readonly ContextMenuStrip _menu = new();
    private readonly PopupForm _popup = new();
    private readonly System.Windows.Forms.Timer _displayChangeDelay = new() { Interval = 2500 };
    private AppSettings _settings;
    private List<MonitorState> _monitors = new();
    private bool _refreshing;

    // Menu items per monitor key, so a refresh can update the open menu without rebuilding it
    // (a rebuild would drop a brightness slider while the user drags it).
    private readonly Dictionary<string, MenuRefs> _menuRefs = new();
    private bool _sliderTouched;

    private sealed record MenuRefs(Dictionary<uint, ToolStripMenuItem> Inputs, TrackBar? Slider, ToolStripMenuItem? SliderLabel);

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
        _menu.Opening += (_, _) => { _sliderTouched = false; BuildMenu(); _ = RefreshAsync(); };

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
            ShowPopup("Some shortcuts are not available",
                $"Another program already uses: {string.Join(", ", failed)}. Choose other keys in Settings.", ToolTipIcon.Warning);
    }

    private static Task<T> WithDdc<T>(Func<T> work) => Task.Run(async () =>
    {
        await DdcGate.WaitAsync();
        try { return work(); }
        finally { DdcGate.Release(); }
    });

    private async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var states = await WithDdc(() => MonitorManager.GetMonitors().Select(m =>
            {
                var inputs = MonitorManager.GetSupportedInputs(m);
                var current = MonitorManager.GetInput(m);
                var brightness = current.HasValue || inputs.Count > 0 ? MonitorManager.GetBrightness(m) : null;
                return new MonitorState(m, inputs, current, brightness);
            }).ToList());

            var sameMonitors = states.Select(s => (s.Device.Key, s.HasDdc, s.Brightness.HasValue))
                .SequenceEqual(_monitors.Select(s => (s.Device.Key, s.HasDdc, s.Brightness.HasValue)));
            _monitors = states;
            SaveLearnedCapabilities();
            if (_menu.Visible)
            {
                if (sameMonitors) UpdateMenuInPlace();
                else if (!_sliderTouched) BuildMenu();
            }
        }
        catch (Exception ex)
        {
            ShowPopup("Could not read the monitors", ex.Message, ToolTipIcon.Error);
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
        _menuRefs.Clear();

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

            var inputItems = new Dictionary<uint, ToolStripMenuItem>();
            foreach (var input in InputsToShow(state))
            {
                var item = new ToolStripMenuItem("    " + _settings.InputMenuName(state.Device.Key, input)) { Checked = state.Current == input };
                var hotkey = _settings.Bindings.FirstOrDefault(b =>
                    b.Action == HotkeyAction.SwitchInput && b.MonitorKey == state.Device.Key && b.Input == input)?.Hotkey;
                if (hotkey != null) item.ShortcutKeyDisplayString = hotkey;
                var device = state.Device;
                item.Click += (_, _) => _ = RunAsync(new[] { new HotkeyBinding
                {
                    MonitorKey = device.Key, MonitorHardwareId = device.HardwareId, MonitorName = device.Name,
                    Action = HotkeyAction.SwitchInput, Input = input,
                } }, notifySuccess: false);
                inputItems[input] = item;
                _menu.Items.Add(item);
            }

            TrackBar? slider = null;
            ToolStripMenuItem? sliderLabel = null;
            if (state.Brightness is { } brightness)
            {
                sliderLabel = new ToolStripMenuItem($"    Brightness: {brightness}%") { Enabled = false };
                _menu.Items.Add(sliderLabel);
                slider = CreateBrightnessSlider(state.Device, brightness, sliderLabel);
                _menu.Items.Add(new ToolStripControlHost(slider) { Margin = new Padding(24, 0, 8, 4), AutoSize = false, Size = new Size(240, 32) });
            }
            _menuRefs[state.Device.Key] = new MenuRefs(inputItems, slider, sliderLabel);
        }

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Refresh monitors", null, (_, _) => { MonitorManager.ForgetCapabilities(); _ = RefreshAsync(); });
        _menu.Items.Add("Settings…", null, (_, _) => OpenSettings());
        _menu.Items.Add(new ToolStripMenuItem("Start with Windows", null, (_, _) => { Autostart.Enabled = !Autostart.Enabled; })
            { Checked = Autostart.Enabled });
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => ExitThread());
        _menu.ResumeLayout();
    }

    private TrackBar CreateBrightnessSlider(MonitorDevice device, int brightness, ToolStripMenuItem label)
    {
        var slider = new TrackBar
        {
            Minimum = 0, Maximum = 100, TickFrequency = 10, SmallChange = 5, LargeChange = 10,
            Value = Math.Clamp(brightness, 0, 100), AutoSize = false, Size = new Size(240, 32),
            TickStyle = TickStyle.None, BackColor = SystemColors.Menu,
        };
        // DDC/CI is slow (about 50 ms per write), so send only the last value after the user pauses.
        var debounce = new System.Windows.Forms.Timer { Interval = 200 };
        debounce.Tick += (_, _) =>
        {
            debounce.Stop();
            var value = slider.Value;
            _ = WithDdc(() => MonitorManager.SetBrightness(device, value));
        };
        slider.ValueChanged += (_, _) =>
        {
            _sliderTouched = true;
            label.Text = $"    Brightness: {slider.Value}%";
            debounce.Stop();
            debounce.Start();
        };
        slider.Disposed += (_, _) => debounce.Dispose();
        return slider;
    }

    private void UpdateMenuInPlace()
    {
        foreach (var state in _monitors)
        {
            if (!_menuRefs.TryGetValue(state.Device.Key, out var refs)) continue;
            foreach (var (input, item) in refs.Inputs) item.Checked = state.Current == input;
            if (refs.Slider != null && refs.SliderLabel != null && state.Brightness is { } b && !_sliderTouched)
            {
                refs.Slider.Value = Math.Clamp(b, 0, 100);
                refs.SliderLabel.Text = $"    Brightness: {b}%";
                _sliderTouched = false;
            }
        }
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
        var bindings = _settings.Bindings
            .Where(b => Hotkey.TryParse(b.Hotkey, out var hk) && hk == hotkey)
            .ToList();
        if (bindings.Count > 0) _ = RunAsync(bindings, notifySuccess: _settings.ShowNotifications);
    }

    private sealed record ActionResult(HotkeyAction Action, string Text, bool Ok);

    private async Task RunAsync(IReadOnlyList<HotkeyBinding> bindings, bool notifySuccess)
    {
        var settings = _settings;
        var results = await WithDdc(() => bindings.Select(b => Execute(b, settings)).ToList());

        var failed = results.Where(r => !r.Ok).ToList();
        if (failed.Count > 0)
            ShowPopup("Could not run the shortcut", string.Join("\n", failed.Select(r => r.Text)), ToolTipIcon.Warning);
        else if (notifySuccess)
            ShowPopup(results.Any(r => r.Action == HotkeyAction.SwitchInput) ? "Input switched" : "Brightness",
                string.Join("\n", results.Select(r => r.Text)), ToolTipIcon.Info);

        _ = RefreshAsync();
    }

    private static ActionResult Execute(HotkeyBinding b, AppSettings settings)
    {
        var device = MonitorManager.Find(b.MonitorKey, b.MonitorHardwareId);
        if (device == null) return new ActionResult(b.Action, $"{b.MonitorName}: monitor not found", false);

        var step = b.Brightness > 0 ? b.Brightness : DefaultBrightnessStep;
        switch (b.Action)
        {
            case HotkeyAction.SwitchInput:
                var name = settings.InputDisplayName(b.MonitorKey, b.Input);
                return MonitorManager.SetInput(device, b.Input)
                    ? new ActionResult(b.Action, $"{device.Name} → {name}", true)
                    : new ActionResult(b.Action, $"{device.Name} → {name}: the monitor did not accept the command", false);
            case HotkeyAction.BrightnessUp:
            case HotkeyAction.BrightnessDown:
                var now = MonitorManager.ChangeBrightness(device, b.Action == HotkeyAction.BrightnessUp ? step : -step);
                return now is { } v
                    ? new ActionResult(b.Action, $"{device.Name}: brightness {v}%", true)
                    : new ActionResult(b.Action, $"{device.Name}: could not change brightness", false);
            case HotkeyAction.SetBrightness:
                return MonitorManager.SetBrightness(device, b.Brightness)
                    ? new ActionResult(b.Action, $"{device.Name}: brightness {b.Brightness}%", true)
                    : new ActionResult(b.Action, $"{device.Name}: could not set brightness", false);
            default:
                return new ActionResult(b.Action, $"Unknown action {b.Action}", false);
        }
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
        _settings.InputLabels = form.InputLabels;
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
            ShowPopup("Could not save settings", ex.Message, ToolTipIcon.Error);
        }
    }

    private void ShowPopup(string title, string text, ToolTipIcon icon) =>
        _ui.Post(_ => _popup.ShowMessage(title, text, icon switch
        {
            ToolTipIcon.Error => PopupKind.Error,
            ToolTipIcon.Warning => PopupKind.Warning,
            _ => PopupKind.Info,
        }), null);

    protected override void ExitThreadCore()
    {
        _popup.Dispose();
        _notify.Visible = false;
        _notify.Dispose();
        _window.Dispose();
        _displayChangeDelay.Dispose();
        base.ExitThreadCore();
    }
}
