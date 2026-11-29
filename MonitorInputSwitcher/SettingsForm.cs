using System.Globalization;
using static MonitorInputSwitcher.NativeMethods;

namespace MonitorInputSwitcher;

internal sealed class SettingsForm : Form
{
    private sealed record MonitorChoice(string Key, string HardwareId, string Name, IReadOnlyList<uint> Inputs, bool Connected, string? Note = null,
        string? Label = null)
    {
        public string Shown => Label is { Length: > 0 } ? $"{Label} — {Name}" : Name;
        public override string ToString() => Note != null ? $"{Shown} ({Note})" : Connected ? Shown : $"{Shown} (not connected)";
    }

    private sealed record InputChoice(uint Value, string Text)
    {
        public override string ToString() => Text;
    }

    private sealed record ActionChoice(HotkeyAction Action, string Text)
    {
        public override string ToString() => Text;
    }

    private static readonly ActionChoice[] Actions =
    {
        new(HotkeyAction.SwitchInput, "Switch input"),
        new(HotkeyAction.BrightnessUp, "Brightness up"),
        new(HotkeyAction.BrightnessDown, "Brightness down"),
        new(HotkeyAction.SetBrightness, "Set brightness"),
        new(HotkeyAction.ToggleDisplay, "Toggle display (connect / disconnect)"),
        new(HotkeyAction.ConnectDisplay, "Connect display"),
        new(HotkeyAction.DisconnectDisplay, "Disconnect display"),
        new(HotkeyAction.OpenDisplaySettings, "Open Windows display settings"),
    };

    private static bool IsBrightness(HotkeyAction a) => a is HotkeyAction.BrightnessUp or HotkeyAction.BrightnessDown or HotkeyAction.SetBrightness;

    private readonly AppSettings _settings;
    private readonly List<MonitorChoice> _monitorChoices = new();
    private readonly List<string> _presentKeys = new();

    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false, MultiSelect = false };
    private readonly HotkeyBox _hotkeyBox = new() { Width = 200 };
    private readonly ComboBox _monitorBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly ComboBox _actionBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly Label _valueLabel = new() { Text = "Input:", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly ComboBox _inputBox = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 260 };
    private readonly NumericUpDown _percentBox = new() { Minimum = 0, Maximum = 100, Width = 80, Visible = false };
    private readonly Label _valueHint = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Left, MaximumSize = new Size(300, 0) };
    private readonly DataGridView _namesGrid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.CellSelect,
        BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
    };
    private readonly DataGridView _displayGrid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.CellSelect,
        BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
    };
    private readonly IReadOnlyList<DisplayTarget> _targets;
    // One button stores the editor: "Add shortcut" after New, "Update shortcut" while a row is selected.
    private readonly Button _applyButton = new() { Text = "Add shortcut", AutoSize = true };
    private readonly Button _removeButton = new() { Text = "Remove", AutoSize = true, Enabled = false };
    // The editor holds changes that Add or Update has not put in the list yet.
    private bool _editorDirty;
    private bool _loading;
    private readonly CheckBox _notifyBox = new() { Text = "Show a popup after each shortcut", AutoSize = true };
    private readonly CheckBox _connectFirstBox = new() { Text = "Connect this display first if it is not in use", AutoSize = true };

    public List<HotkeyBinding> Bindings { get; } = new();
    public List<InputLabel> InputLabels { get; } = new();
    public List<DisplayLabel> DisplayLabels { get; } = new();
    public bool ShowNotifications => _notifyBox.Checked;

    public SettingsForm(AppSettings settings, IReadOnlyList<MonitorState> monitors, IReadOnlyList<DisplayTarget> targets)
    {
        _settings = settings;
        _targets = targets;
        Text = "Monitor Input Switcher – Settings";
        Icon = AppIcon.CreateIcon(32);
        // Sizes below are for 100% (96 DPI). Without DPI scaling, text grows at 125% but the window does not,
        // and the shortcut list shrinks to one row.
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(820, 600);
        MinimumSize = new Size(700, 500);
        Font = SystemFonts.MessageBoxFont;

        Bindings.AddRange(settings.Bindings.Select(b => new HotkeyBinding
        {
            Hotkey = b.Hotkey, MonitorKey = b.MonitorKey, MonitorHardwareId = b.MonitorHardwareId, MonitorName = b.MonitorName,
            Action = b.Action, Input = b.Input, Brightness = b.Brightness, ConnectFirst = b.ConnectFirst,
        }));
        InputLabels.AddRange(settings.InputLabels.Select(l => new InputLabel { MonitorKey = l.MonitorKey, Input = l.Input, Label = l.Label }));
        DisplayLabels.AddRange(settings.DisplayLabels.Select(l => new DisplayLabel { MonitorKey = l.MonitorKey, Label = l.Label }));
        _notifyBox.Checked = settings.ShowNotifications;
        _presentKeys.AddRange(monitors.Select(m => m.Device.Key).Concat(targets.Select(t => t.Key)));

        foreach (var m in monitors.Where(m => m.HasDdc))
            _monitorChoices.Add(new MonitorChoice(m.Device.Key, m.Device.HardwareId, m.Device.Name, TrayApp.InputsToShow(m).ToList(), true));
        // Displays without DDC/CI, or plugged in but not in use, still take connect/disconnect shortcuts.
        foreach (var t in targets.Where(t => _monitorChoices.All(c => !c.Key.Equals(t.Key, StringComparison.OrdinalIgnoreCase))))
        {
            // An active display missing from the DDC list has no DDC/CI. A display not in use may well have it:
            // offer what the app learned from it before, or the usual DisplayPort and HDMI values.
            IReadOnlyList<uint> inputs = t.Active || t.BuiltIn ? Array.Empty<uint>()
                : settings.KnownInputs.TryGetValue(t.Key, out var known) && known.Count > 0 ? known
                : new List<uint> { 0x0F, 0x10, 0x11, 0x12 };
            _monitorChoices.Add(new MonitorChoice(t.Key, t.HardwareId, t.Name, inputs, true,
                t.Active ? "connect/disconnect only" : "not in use"));
        }
        // Monitors switched to another computer drop out of Windows; keep them selectable from saved bindings.
        foreach (var b in Bindings.Where(b => b.MonitorKey.Length > 0).GroupBy(b => b.MonitorKey, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
            if (_monitorChoices.All(c => !MonitorKeys.Same(c.Key, b.MonitorKey)))
                _monitorChoices.Add(new MonitorChoice(b.MonitorKey, b.MonitorHardwareId, b.MonitorName,
                    settings.KnownInputs.TryGetValue(b.MonitorKey, out var known) ? known : new List<uint> { 0x0F, 0x10, 0x11, 0x12 }, false));

        for (var i = 0; i < _monitorChoices.Count; i++)
            _monitorChoices[i] = _monitorChoices[i] with { Label = DisplayLabelFor(_monitorChoices[i].Key) };

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildShortcutsTab());
        tabs.TabPages.Add(BuildDisplaysTab());
        tabs.TabPages.Add(BuildNamesTab());

        var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        ok.Click += (_, _) =>
        {
            // The button already set DialogResult = OK; None keeps the window open.
            if (!ResolveUnappliedEdits()) { DialogResult = DialogResult.None; return; }
            CollectDisplayNames();
            CollectNames();
        };
        CancelButton = cancel;
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
        bottom.Controls.Add(cancel);
        bottom.Controls.Add(ok);
        bottom.Controls.Add(_notifyBox);

        var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
        root.Controls.Add(tabs);
        root.Controls.Add(bottom);
        Controls.Add(root);

        FillList();
        Shown += (_, _) => { _namesGrid.ClearSelection(); _displayGrid.ClearSelection(); _editorDirty = false; };
        tabs.SelectedIndexChanged += (_, _) =>
        {
            // Names typed on the Displays tab show at once on the other tabs.
            CollectDisplayNames();
            RefreshDisplayNames();
            _namesGrid.ClearSelection();
            _displayGrid.ClearSelection();
        };
    }

    private TabPage BuildShortcutsTab()
    {
        var page = new TabPage("Shortcuts") { Padding = new Padding(8) };

        foreach (var c in _monitorChoices) _monitorBox.Items.Add(c);
        _monitorBox.SelectedIndexChanged += (_, _) => FillInputs();
        _actionBox.Items.AddRange(Actions);
        _actionBox.SelectedIndexChanged += (_, _) => UpdateValueEditor();

        _list.Columns.Add("Shortcut", 150);
        _list.Columns.Add("Monitor", 200);
        _list.Columns.Add("Action", 300);
        _list.SelectedIndexChanged += (_, _) => LoadSelected();
        // -2 makes the last column fill the rest of the width, so "(connects first)" is not cut off.
        _list.Resize += (_, _) => _list.Columns[2].Width = -2;
        _list.HandleCreated += (_, _) => _list.Columns[2].Width = -2;

        var newButton = new Button { Text = "New", AutoSize = true };
        newButton.Click += (_, _) => NewBinding();
        _applyButton.Click += (_, _) => { if (_list.SelectedItems.Count == 1) UpdateSelected(); else AddBinding(); };
        _removeButton.Click += (_, _) => RemoveSelected();

        foreach (var c in new Control[] { _hotkeyBox, _inputBox }) c.TextChanged += (_, _) => MarkEditorDirty();
        _monitorBox.SelectedIndexChanged += (_, _) => MarkEditorDirty();
        _actionBox.SelectedIndexChanged += (_, _) => MarkEditorDirty();
        _percentBox.ValueChanged += (_, _) => MarkEditorDirty();
        _connectFirstBox.CheckedChanged += (_, _) => MarkEditorDirty();

        var editor = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, 8, 0, 0) };
        editor.Controls.Add(new Label { Text = "Shortcut:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        editor.Controls.Add(_hotkeyBox, 1, 0);
        editor.Controls.Add(Hint("Click the box, then press the keys. Backspace clears it."), 2, 0);
        editor.Controls.Add(new Label { Text = "Monitor:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        editor.Controls.Add(_monitorBox, 1, 1);
        editor.SetColumnSpan(_monitorBox, 2);
        editor.Controls.Add(new Label { Text = "Action:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        editor.Controls.Add(_actionBox, 1, 2);
        editor.SetColumnSpan(_actionBox, 2);
        editor.Controls.Add(_valueLabel, 0, 3);
        var valuePanel = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        valuePanel.Controls.Add(_inputBox);
        valuePanel.Controls.Add(_percentBox);
        editor.Controls.Add(valuePanel, 1, 3);
        editor.Controls.Add(_valueHint, 2, 3);
        var editButtons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        editButtons.Controls.Add(newButton);
        editButtons.Controls.Add(_applyButton);
        editButtons.Controls.Add(_removeButton);
        editor.Controls.Add(_connectFirstBox, 1, 4);
        editor.SetColumnSpan(_connectFirstBox, 2);
        editor.Controls.Add(editButtons, 1, 5);
        editor.SetColumnSpan(editButtons, 2);

        var hint = new Label
        {
            AutoSize = true, Dock = DockStyle.Bottom, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 8, 0, 0), MaximumSize = new Size(700, 0),
            Text = _monitorChoices.Count == 0
                ? "No monitor with DDC/CI was found. Turn on DDC/CI in the monitor's own menu, then use 'Refresh monitors' in the tray menu."
                : "Give the same shortcut to several rows to act on several monitors at once. Ctrl+Alt+<key> combinations rarely clash with other programs.",
        };

        page.Controls.Add(_list);
        page.Controls.Add(editor);
        page.Controls.Add(hint);

        if (_monitorBox.Items.Count > 0) _monitorBox.SelectedIndex = 0;
        _actionBox.SelectedIndex = 0;
        return page;
    }

    private TabPage BuildNamesTab()
    {
        var page = new TabPage("Input names") { Padding = new Padding(8) };
        _namesGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Monitor", ReadOnly = true, FillWeight = 30 });
        _namesGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Input", ReadOnly = true, FillWeight = 30 });
        _namesGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Your name (click to edit)", FillWeight = 40, MaxInputLength = 40 });

        foreach (var m in _monitorChoices)
            foreach (var input in m.Inputs)
            {
                var row = _namesGrid.Rows.Add(m.ToString(), InputNames.Describe(input), _settings.LabelFor(m.Key, input) ?? "");
                _namesGrid.Rows[row].Tag = (m.Key, input);
            }
        // Keep names for monitors that are not connected now and have no shortcut.
        foreach (var l in InputLabels.Where(l => _monitorChoices.All(c => !MonitorKeys.Same(c.Key, l.MonitorKey))))
        {
            var row = _namesGrid.Rows.Add("(not connected)", InputNames.Describe(l.Input), l.Label);
            _namesGrid.Rows[row].Tag = (l.MonitorKey, l.Input);
        }

        var hint = new Label
        {
            AutoSize = true, Dock = DockStyle.Bottom, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 8, 0, 0), MaximumSize = new Size(700, 0),
            Text = "Name each input after what is plugged into it, for example \"Work laptop\" or \"Gaming PC\". " +
                   "Alerts and the menu show your name and the port. Leave a name empty to use the port name.",
        };
        page.Controls.Add(_namesGrid);
        page.Controls.Add(hint);
        return page;
    }

    private TabPage BuildDisplaysTab()
    {
        var page = new TabPage("Displays") { Padding = new Padding(8) };
        _displayGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "No.", ReadOnly = true, FillWeight = 8 });
        _displayGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Display", ReadOnly = true, FillWeight = 32 });
        _displayGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", ReadOnly = true, FillWeight = 20 });
        _displayGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Your name (click to edit)", FillWeight = 40, MaxInputLength = 40 });

        foreach (var t in _targets)
        {
            var row = _displayGrid.Rows.Add(t.WindowsNumber?.ToString() ?? "–", t.Name, t.Active ? "In use" : "Not in use", DisplayLabelFor(t.Key) ?? "");
            _displayGrid.Rows[row].Tag = t.Key;
        }
        // Keep names of displays that are not plugged in now.
        var known = Bindings.Where(b => b.MonitorKey.Length > 0).Select(b => (Key: b.MonitorKey, Name: b.MonitorName))
            .Concat(DisplayLabels.Select(l => (Key: l.MonitorKey, Name: _monitorChoices.FirstOrDefault(c => MonitorKeys.Same(c.Key, l.MonitorKey))?.Name ?? "Display")));
        foreach (var (key, name) in known.DistinctBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (_targets.Any(t => MonitorKeys.Same(t.Key, key))) continue;
            var row = _displayGrid.Rows.Add("–", name, "Not plugged in", DisplayLabelFor(key) ?? "");
            _displayGrid.Rows[row].Tag = key;
        }

        var hint = new Label
        {
            AutoSize = true, Dock = DockStyle.Bottom, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 8, 0, 0), MaximumSize = new Size(700, 0),
            Text = "Name each display after its place, for example \"Left BenQ\". This tells two identical models apart. " +
                   "No. is the Windows display number (DISPLAY1, DISPLAY2...); it usually matches Settings > Display, but not always. " +
                   "Use 'Identify displays' in the tray menu to see which screen is which.",
        };
        page.Controls.Add(_displayGrid);
        page.Controls.Add(hint);
        return page;
    }

    private string? DisplayLabelFor(string key) =>
        DisplayLabels.FirstOrDefault(l => MonitorKeys.Same(l.MonitorKey, key))?.Label is { Length: > 0 } label ? label : null;

    private void CollectDisplayNames()
    {
        _displayGrid.EndEdit();
        DisplayLabels.Clear();
        foreach (DataGridViewRow row in _displayGrid.Rows)
        {
            if (row.Tag is not string key) continue;
            var text = (row.Cells[3].Value as string)?.Trim();
            if (!string.IsNullOrEmpty(text)) DisplayLabels.Add(new DisplayLabel { MonitorKey = key, Label = text });
        }
    }

    private void RefreshDisplayNames()
    {
        var selected = _monitorBox.SelectedIndex;
        for (var i = 0; i < _monitorChoices.Count; i++)
        {
            _monitorChoices[i] = _monitorChoices[i] with { Label = DisplayLabelFor(_monitorChoices[i].Key) };
            _monitorBox.Items[i] = _monitorChoices[i];
        }
        _monitorBox.SelectedIndex = selected;
        foreach (DataGridViewRow row in _namesGrid.Rows)
            if (row.Tag is ValueTuple<string, uint> tag && _monitorChoices.FirstOrDefault(c => MonitorKeys.Same(c.Key, tag.Item1)) is { } choice)
                row.Cells[0].Value = choice.ToString();
        FillList();
    }

    private static Label Hint(string text) => new() { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Left, MaximumSize = new Size(300, 0) };

    private void CollectNames()
    {
        _namesGrid.EndEdit();
        InputLabels.Clear();
        foreach (DataGridViewRow row in _namesGrid.Rows)
        {
            if (row.Tag is not ValueTuple<string, uint> tag) continue;
            var text = (row.Cells[2].Value as string)?.Trim();
            if (!string.IsNullOrEmpty(text)) InputLabels.Add(new InputLabel { MonitorKey = tag.Item1, Input = tag.Item2, Label = text });
        }
    }

    private HotkeyAction SelectedAction => (_actionBox.SelectedItem as ActionChoice)?.Action ?? HotkeyAction.SwitchInput;

    private void UpdateValueEditor()
    {
        var action = SelectedAction;
        _inputBox.Visible = action == HotkeyAction.SwitchInput;
        _percentBox.Visible = IsBrightness(action);
        _monitorBox.Enabled = action != HotkeyAction.OpenDisplaySettings;
        _connectFirstBox.Visible = action == HotkeyAction.SwitchInput || IsBrightness(action);
        switch (action)
        {
            case HotkeyAction.ToggleDisplay:
            case HotkeyAction.ConnectDisplay:
            case HotkeyAction.DisconnectDisplay:
                _valueLabel.Text = "";
                _valueHint.Text = action == HotkeyAction.ToggleDisplay
                    ? "Connects the display when it is not in use, disconnects it when it is. Works on disconnected displays too."
                    : "Same as \"Extend desktop to this display\" / \"Disconnect this display\" in Windows Settings.";
                break;
            case HotkeyAction.OpenDisplaySettings:
                _valueLabel.Text = "";
                _valueHint.Text = "Opens the page where you arrange monitors. No monitor needed.";
                break;
            case HotkeyAction.SwitchInput:
                _valueLabel.Text = "Input:";
                _valueHint.Text = "Pick from the list, or type a hex code such as 1B.";
                break;
            case HotkeyAction.BrightnessUp:
            case HotkeyAction.BrightnessDown:
                _valueLabel.Text = "Step:";
                _valueHint.Text = "Percent per key press.";
                _percentBox.Minimum = 1;
                _percentBox.Value = 10;
                break;
            case HotkeyAction.SetBrightness:
                _valueLabel.Text = "Level:";
                _valueHint.Text = "Brightness in percent.";
                _percentBox.Minimum = 0;
                _percentBox.Value = 50;
                break;
        }
    }

    private void FillInputs()
    {
        _inputBox.Items.Clear();
        if (_monitorBox.SelectedItem is not MonitorChoice m) return;
        foreach (var input in m.Inputs) _inputBox.Items.Add(new InputChoice(input, _settings.InputMenuName(m.Key, input)));
        if (_inputBox.Items.Count > 0) _inputBox.SelectedIndex = 0;
    }

    private void FillList()
    {
        _list.Items.Clear();
        foreach (var b in Bindings.OrderBy(b => b.Hotkey).ThenBy(b => b.MonitorName))
            _list.Items.Add(new ListViewItem(new[] { b.Hotkey, b.MonitorKey.Length == 0 ? "—" : DisplayLabelFor(b.MonitorKey) ?? b.MonitorName,
                AppSettings.DescribeBinding(b, _settings) }) { Tag = b });
    }

    private void LoadSelected()
    {
        var selected = _list.SelectedItems.Count == 1;
        _applyButton.Text = selected ? "Update shortcut" : "Add shortcut";
        _removeButton.Enabled = selected;
        if (_list.SelectedItems.Count != 1 || _list.SelectedItems[0].Tag is not HotkeyBinding b) return;
        _loading = true;
        try
        {
            if (Hotkey.TryParse(b.Hotkey, out var hk)) _hotkeyBox.Hotkey = hk;
            var monitor = _monitorBox.Items.Cast<MonitorChoice>().FirstOrDefault(c => MonitorKeys.Same(c.Key, b.MonitorKey));
            if (monitor != null) _monitorBox.SelectedItem = monitor;
            _actionBox.SelectedItem = Actions.First(a => a.Action == b.Action);
            if (b.Action == HotkeyAction.SwitchInput) _inputBox.Text = _settings.InputMenuName(b.MonitorKey, b.Input);
            else if (IsBrightness(b.Action)) _percentBox.Value = Math.Clamp(b.Brightness, (int)_percentBox.Minimum, 100);
            _connectFirstBox.Checked = b.ConnectFirst;
        }
        finally { _loading = false; }
        _editorDirty = false;
    }

    private void MarkEditorDirty()
    {
        if (!_loading) _editorDirty = true;
    }

    /// <summary>Clears the editor for a new shortcut.</summary>
    private void NewBinding()
    {
        _list.SelectedItems.Clear();
        _hotkeyBox.Hotkey = null;
        _connectFirstBox.Checked = false;
        _editorDirty = false;
        _hotkeyBox.Focus();
    }

    /// <summary>Reads the editor into a new row. Returns null and shows why when something is missing.</summary>
    private (HotkeyBinding Row, Hotkey Hotkey)? ReadEditor()
    {
        if (_hotkeyBox.Hotkey is not { } hotkey)
        {
            Warn("Press a shortcut first. It needs Ctrl, Alt, Shift or Win plus one more key.");
            return null;
        }
        var noMonitor = new MonitorChoice("", "", "", Array.Empty<uint>(), true);
        var monitor = SelectedAction == HotkeyAction.OpenDisplaySettings ? noMonitor : _monitorBox.SelectedItem as MonitorChoice;
        if (monitor == null)
        {
            Warn("Choose a monitor.");
            return null;
        }
        var binding = new HotkeyBinding
        {
            Hotkey = hotkey.ToString(), MonitorKey = monitor.Key, MonitorHardwareId = monitor.HardwareId, MonitorName = monitor.Name,
            Action = SelectedAction,
        };
        if (binding.Action is HotkeyAction.SwitchInput or HotkeyAction.BrightnessUp or HotkeyAction.BrightnessDown or HotkeyAction.SetBrightness
            && monitor.Inputs.Count == 0)
        {
            Warn($"{monitor.Name} has no DDC/CI, so the app cannot change its input or brightness. Connect it first, or turn on DDC/CI in its menu.");
            return null;
        }
        if (binding.Action == HotkeyAction.SwitchInput)
        {
            if (ReadInput() is not { } input)
            {
                Warn("Choose an input, or type its hex code (for example 11 for HDMI 1).");
                return null;
            }
            binding.Input = input;
        }
        else if (IsBrightness(binding.Action))
        {
            binding.Brightness = (int)_percentBox.Value;
        }
        binding.ConnectFirst = _connectFirstBox.Visible && _connectFirstBox.Checked;
        return (binding, hotkey);
    }

    /// <summary>Checks the row against all rows except <paramref name="replacing"/>. Returns false and shows why on a problem.</summary>
    private bool CanStore(HotkeyBinding row, Hotkey hotkey, HotkeyBinding? replacing)
    {
        var others = Bindings.Where(b => !ReferenceEquals(b, replacing)).ToList();
        if (ShortcutRules.FindConflict(others, row, _presentKeys) is { } conflict)
        {
            Warn(conflict);
            return false;
        }
        // A shortcut this app already uses is free right now: the app releases its own while this window is open.
        if (!Bindings.Any(b => b.Hotkey == row.Hotkey) && !IsHotkeyFree(hotkey))
        {
            Warn($"{row.Hotkey} is already used by Windows or another program. Choose other keys.");
            return false;
        }
        return true;
    }

    private bool AddBinding()
    {
        if (ReadEditor() is not { } edited || !CanStore(edited.Row, edited.Hotkey, replacing: null)) return false;
        Bindings.Add(edited.Row);
        FillList();
        Select(edited.Row);
        return true;
    }

    private bool UpdateSelected()
    {
        if (_list.SelectedItems.Count != 1 || _list.SelectedItems[0].Tag is not HotkeyBinding old)
        {
            Warn("Select the shortcut to update in the list first.");
            return false;
        }
        if (ReadEditor() is not { } edited || !CanStore(edited.Row, edited.Hotkey, replacing: old)) return false;
        Bindings[Bindings.IndexOf(old)] = edited.Row;
        FillList();
        Select(edited.Row);
        return true;
    }

    private void Select(HotkeyBinding row)
    {
        var item = _list.Items.Cast<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, row));
        if (item == null) return;
        item.Selected = true;
        item.EnsureVisible();
    }

    /// <summary>
    /// Called by Save. Changes in the editor are not part of the list until Add or Update,
    /// so ask instead of dropping them without a word. Returns false to stay in the window.
    /// </summary>
    private bool ResolveUnappliedEdits()
    {
        if (!_editorDirty || _hotkeyBox.Hotkey == null) return true;
        var selected = _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as HotkeyBinding : null;
        var question = selected != null
            ? $"Apply your changes to the selected shortcut ({selected.Hotkey})?"
            : "Add the shortcut that is in the editor?";
        var answer = MessageBox.Show(this, question + "\n\nYes = apply and save   No = save without it   Cancel = go back",
            Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return answer switch
        {
            DialogResult.Yes => selected != null ? UpdateSelected() : AddBinding(),
            DialogResult.No => true,
            _ => false,
        };
    }

    private bool IsHotkeyFree(Hotkey hotkey)
    {
        const int probeId = 0xBFFF;
        if (!RegisterHotKey(Handle, probeId, hotkey.Modifiers | MOD_NOREPEAT, (uint)hotkey.Key)) return false;
        UnregisterHotKey(Handle, probeId);
        return true;
    }

    private uint? ReadInput()
    {
        if (_inputBox.SelectedItem is InputChoice choice && _inputBox.Text == choice.ToString()) return choice.Value;
        var text = _inputBox.Text.Trim();
        // Accept a menu name such as "Work laptop  —  HDMI 1", "HDMI 1 (0x11)", "0x11" or "11".
        var known = _inputBox.Items.Cast<InputChoice>().FirstOrDefault(c => c.Text.Equals(text, StringComparison.OrdinalIgnoreCase));
        if (known != null) return known.Value;
        var open = text.LastIndexOf("0x", StringComparison.OrdinalIgnoreCase);
        if (open >= 0) text = text[(open + 2)..].TrimEnd(')');
        return uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) && v is > 0 and <= 0xFFFF ? v : null;
    }

    private void RemoveSelected()
    {
        foreach (ListViewItem item in _list.SelectedItems)
            if (item.Tag is HotkeyBinding b) Bindings.Remove(b);
        FillList();
    }

    private void Warn(string text) => MessageBox.Show(this, text, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);

    /// <summary>Text box that shows the pressed key combination instead of typed text.</summary>
    private sealed class HotkeyBox : TextBox
    {
        private Hotkey? _hotkey;

        public HotkeyBox()
        {
            ReadOnly = true;
            BackColor = SystemColors.Window;
            ShortcutsEnabled = false;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Hotkey? Hotkey
        {
            get => _hotkey;
            set { _hotkey = value; Text = value?.ToString() ?? ""; }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            var key = e.KeyCode;
            if (e.Modifiers == Keys.None && key is Keys.Back or Keys.Delete or Keys.Escape)
            {
                Hotkey = null;
                return;
            }
            if (MonitorInputSwitcher.Hotkey.IsModifierKey(key)) return;

            uint mods = 0;
            if (e.Control) mods |= MOD_CONTROL;
            if (e.Alt) mods |= MOD_ALT;
            if (e.Shift) mods |= MOD_SHIFT;
            const int VK_LWIN = 0x5B, VK_RWIN = 0x5C;
            if (GetAsyncKeyState(VK_LWIN) < 0 || GetAsyncKeyState(VK_RWIN) < 0) mods |= MOD_WIN;
            if (mods == 0) return;
            Hotkey = new Hotkey(mods, key);
        }

        // Alt+key arrives as a system key; without this the form's menu handling eats it.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData & Keys.Alt) != 0 || (keyData & Keys.Control) != 0)
            {
                OnKeyDown(new KeyEventArgs(keyData));
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
