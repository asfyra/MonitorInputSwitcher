namespace MonitorInputSwitcher;

internal sealed record MonitorState(MonitorDevice Device, IReadOnlyList<uint> Inputs, uint? Current, int? Brightness)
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
    private readonly PopupForm _popup = new();
    private readonly System.Windows.Forms.Timer _displayChangeDelay = new() { Interval = 2500 };
    private AppSettings _settings;
    private List<MonitorState> _monitors = new();
    private List<DisplayTarget> _targets = new();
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
        _window.DisplayChanged += () =>
        {
            _popup.OnDisplayChanged();
            _displayChangeDelay.Stop();
            _displayChangeDelay.Start();
        };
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
            var (states, targets) = await WithDdc(() =>
            {
                var monitors = MonitorManager.GetMonitors().Select(m =>
                {
                    var inputs = MonitorManager.GetSupportedInputs(m);
                    var current = MonitorManager.GetInput(m);
                    var brightness = current.HasValue || inputs.Count > 0 ? MonitorManager.GetBrightness(m) : null;
                    return new MonitorState(m, inputs, current, brightness);
                }).ToList();
                return (monitors, DisplayTopology.GetTargets());
            });

            var sameMonitors = states.Select(s => (s.Device.Key, s.HasDdc, s.Brightness.HasValue))
                    .SequenceEqual(_monitors.Select(s => (s.Device.Key, s.HasDdc, s.Brightness.HasValue)))
                && targets.Select(t => (t.Key, t.Active)).SequenceEqual(_targets.Select(t => (t.Key, t.Active)));
            _monitors = states;
            _targets = targets;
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
        _settings.KnownInputs = new Dictionary<string, List<uint>>(learned, StringComparer.OrdinalIgnoreCase);
        TrySave();
    }

    private void BuildMenu()
    {
        _menu.SuspendLayout();
        _menu.Items.Clear();
        _menuRefs.Clear();

        if (_monitors.Count == 0)
            _menu.Items.Add(new ToolStripMenuItem("Reading monitors…") { Enabled = false });

        var activeCount = _targets.Count(t => t.Active);
        foreach (var state in _monitors)
        {
            var target = _targets.FirstOrDefault(t => t.Key.Equals(state.Device.Key, StringComparison.OrdinalIgnoreCase));
            _menu.Items.Add(Header(state.Device.Key, DisplayName(state.Device, target), target, activeCount));
            if (!state.HasDdc)
            {
                _menu.Items.Add(new ToolStripMenuItem(target?.BuiltIn == true
                    ? "    No input or brightness control (built-in screen)"
                    : "    No DDC/CI (turn it on in the monitor's own menu)") { Enabled = false });
                continue;
            }

            var inputItems = new Dictionary<uint, ToolStripMenuItem>();
            foreach (var input in InputsToShow(state))
            {
                var item = new ToolStripMenuItem("    " + _settings.InputMenuName(state.Device.Key, input)) { Checked = state.Current == input };
                var hotkey = _settings.Bindings.FirstOrDefault(b =>
                    b.Action == HotkeyAction.SwitchInput && MonitorKeys.Same(b.MonitorKey, state.Device.Key) && b.Input == input)?.Hotkey;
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

        // Plugged in but not in use: Windows has no desktop on it, so only "Connect" is possible.
        foreach (var target in _targets.Where(t => !t.Active))
        {
            _menu.Items.Add(Header(target.Key, target.Name, target, activeCount));
        }

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Identify displays", null, (_, _) => IdentifyOverlay.Show(_targets, _settings));
        _menu.Items.Add("Display settings…", null, (_, _) => OpenWindowsDisplaySettings());
        _menu.Items.Add("Refresh monitors", null, (_, _) => { MonitorManager.ForgetCapabilities(); _ = RefreshAsync(); });
        _menu.Items.Add("Settings…", null, (_, _) => OpenSettings());
        _menu.Items.Add(new ToolStripMenuItem("Start with Windows", null, (_, _) => { Autostart.Enabled = !Autostart.Enabled; })
            { Checked = Autostart.Enabled });
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => ExitThread());
        _menu.ResumeLayout();
    }

    /// <summary>EDID name when it has one; else the Windows name ("Built-in display" instead of "Generic PnP Monitor").</summary>
    private static string DisplayName(MonitorDevice device, DisplayTarget? target) =>
        target != null && (device.Name.StartsWith("Generic", StringComparison.OrdinalIgnoreCase) || target.BuiltIn)
            ? target.Name : device.Name;

    /// <summary>
    /// "Left BenQ — BenQ SW271  (2)" with a power icon: green when the display is in use, gray when not.
    /// A click on the line connects or disconnects the display (a menu item has no separate click area for its icon).
    /// </summary>
    private ToolStripMenuItem Header(string key, string model, DisplayTarget? target, int activeCount)
    {
        var name = _settings.DisplayNameFor(key, model);
        var text = name == model ? model : $"{name} — {model}";
        if (target?.WindowsNumber is { } number) text += $"   ({number})";
        var bold = new Font(_menu.Font, FontStyle.Bold);
        if (target == null) return new ToolStripMenuItem(text) { Enabled = false, Font = bold };

        var item = new ToolStripMenuItem(text) { Font = bold, Image = StatusDots.For(target.Active) };
        if (!target.Active) item.ForeColor = SystemColors.GrayText;
        // Never offer to disconnect the last display in use: that would leave no desktop at all.
        if (target.Active && activeCount <= 1)
        {
            item.ToolTipText = "In use. This is the only display in use, so it cannot be disconnected.";
            return item;
        }

        var action = target.Active ? HotkeyAction.DisconnectDisplay : HotkeyAction.ConnectDisplay;
        item.ToolTipText = target.Active ? "In use. Click to disconnect." : "Not in use. Click to connect (extend desktop).";
        var hotkey = _settings.Bindings.FirstOrDefault(b =>
            (b.Action == action || b.Action == HotkeyAction.ToggleDisplay) && MonitorKeys.Same(b.MonitorKey, target.Key))?.Hotkey;
        if (hotkey != null) item.ShortcutKeyDisplayString = hotkey;
        item.Click += (_, _) => _ = RunAsync(new[] { new HotkeyBinding
        {
            MonitorKey = target.Key, MonitorHardwareId = target.HardwareId, MonitorName = target.Name, Action = action,
        } }, notifySuccess: true);
        return item;
    }

    private void OpenWindowsDisplaySettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:display") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowPopup("Could not open display settings", ex.Message, ToolTipIcon.Error);
        }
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

    private async Task RunAsync(IReadOnlyList<HotkeyBinding> bindings, bool notifySuccess)
    {
        if (bindings.Any(b => b.Action == HotkeyAction.OpenDisplaySettings)) OpenWindowsDisplaySettings();
        var work = bindings.Where(b => b.Action != HotkeyAction.OpenDisplaySettings).ToList();
        if (work.Count == 0) return;

        var settings = _settings;
        var results = await WithDdc(() => ShortcutRunner.Run(work, settings));

        var done = results.Where(r => r.Outcome == StepOutcome.Done).ToList();
        var failed = results.Where(r => r.Outcome == StepOutcome.Failed).ToList();
        if (failed.Count > 0)
            // Show what worked too, so a partial success does not look like a total failure.
            ShowPopup(done.Count > 0 ? "Shortcut partly done" : "Could not run the shortcut",
                string.Join("\n", failed.Select(r => "✗ " + r.Text).Concat(done.Select(r => "✓ " + r.Text))), ToolTipIcon.Warning);
        else if (done.Count == 0)
            ShowPopup("Nothing to do", "No monitor for this shortcut is in use.\n" +
                string.Join("\n", results.Select(r => r.Text)), ToolTipIcon.Warning);
        else if (notifySuccess)
            ShowPopup(PopupTitle(done), string.Join("\n", done.Select(r => r.Text)), ToolTipIcon.Info,
                done.Any(r => r.Action is HotkeyAction.ConnectDisplay or HotkeyAction.DisconnectDisplay or HotkeyAction.ToggleDisplay) ? 6000 : null);

        _ = RefreshAsync();
    }

    private static string PopupTitle(IReadOnlyList<StepResult> results) =>
        results.Any(r => r.Action == HotkeyAction.SwitchInput) ? "Input switched"
        : results.Any(r => r.Action is HotkeyAction.ConnectDisplay or HotkeyAction.DisconnectDisplay or HotkeyAction.ToggleDisplay) ? "Display"
        : "Brightness";

    private void OpenSettings()
    {
        // Registered hotkeys never reach the shortcut box, so release them while the user types.
        _window.SetHotkeys(Array.Empty<Hotkey>());
        using var form = new SettingsForm(_settings, _monitors, _targets);
        if (form.ShowDialog() != DialogResult.OK)
        {
            RegisterHotkeys(showProblems: false);
            return;
        }
        _settings.Bindings = form.Bindings;
        _settings.InputLabels = form.InputLabels;
        _settings.DisplayLabels = form.DisplayLabels;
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

    private void ShowPopup(string title, string text, ToolTipIcon icon, int? durationMs = null) =>
        _ui.Post(_ => _popup.ShowMessage(title, text, icon switch
        {
            ToolTipIcon.Error => PopupKind.Error,
            ToolTipIcon.Warning => PopupKind.Warning,
            _ => PopupKind.Info,
        }, durationMs), null);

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
