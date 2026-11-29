using System.Globalization;
using static MonitorInputSwitcher.NativeMethods;

namespace MonitorInputSwitcher;

internal sealed class SettingsForm : Form
{
    private sealed record MonitorChoice(string Key, string HardwareId, string Name, IReadOnlyList<uint> Inputs, bool Connected)
    {
        public override string ToString() => Connected ? Name : $"{Name} (not connected)";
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
    };

    private readonly AppSettings _settings;
    private readonly List<MonitorChoice> _monitorChoices = new();

    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false };
    private readonly HotkeyBox _hotkeyBox = new() { Width = 200 };
    private readonly ComboBox _monitorBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly ComboBox _actionBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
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
    private readonly CheckBox _notifyBox = new() { Text = "Show a popup after each shortcut", AutoSize = true };

    public List<HotkeyBinding> Bindings { get; } = new();
    public List<InputLabel> InputLabels { get; } = new();
    public bool ShowNotifications => _notifyBox.Checked;

    public SettingsForm(AppSettings settings, IReadOnlyList<MonitorState> monitors)
    {
        _settings = settings;
        Text = "Monitor Input Switcher – Settings";
        Icon = AppIcon.CreateIcon(32);
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(820, 600);
        MinimumSize = new Size(700, 500);
        Font = SystemFonts.MessageBoxFont;

        Bindings.AddRange(settings.Bindings.Select(b => new HotkeyBinding
        {
            Hotkey = b.Hotkey, MonitorKey = b.MonitorKey, MonitorHardwareId = b.MonitorHardwareId, MonitorName = b.MonitorName,
            Action = b.Action, Input = b.Input, Brightness = b.Brightness,
        }));
        InputLabels.AddRange(settings.InputLabels.Select(l => new InputLabel { MonitorKey = l.MonitorKey, Input = l.Input, Label = l.Label }));
        _notifyBox.Checked = settings.ShowNotifications;

        foreach (var m in monitors.Where(m => m.HasDdc))
            _monitorChoices.Add(new MonitorChoice(m.Device.Key, m.Device.HardwareId, m.Device.Name, TrayApp.InputsToShow(m).ToList(), true));
        // Monitors switched to another computer drop out of Windows; keep them selectable from saved bindings.
        foreach (var b in Bindings.GroupBy(b => b.MonitorKey).Select(g => g.First()))
            if (_monitorChoices.All(c => c.Key != b.MonitorKey))
                _monitorChoices.Add(new MonitorChoice(b.MonitorKey, b.MonitorHardwareId, b.MonitorName,
                    settings.KnownInputs.TryGetValue(b.MonitorKey, out var known) ? known : new List<uint> { 0x0F, 0x10, 0x11, 0x12 }, false));

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildShortcutsTab());
        tabs.TabPages.Add(BuildNamesTab());

        var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        ok.Click += (_, _) => CollectNames();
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
        Shown += (_, _) => _namesGrid.ClearSelection();
        tabs.SelectedIndexChanged += (_, _) => _namesGrid.ClearSelection();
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

        var addButton = new Button { Text = "Add", AutoSize = true };
        addButton.Click += (_, _) => AddBinding();
        var removeButton = new Button { Text = "Remove selected", AutoSize = true };
        removeButton.Click += (_, _) => RemoveSelected();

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
        editButtons.Controls.Add(addButton);
        editButtons.Controls.Add(removeButton);
        editor.Controls.Add(editButtons, 1, 4);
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
        foreach (var l in InputLabels.Where(l => _monitorChoices.All(c => c.Key != l.MonitorKey)))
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
        _percentBox.Visible = !_inputBox.Visible;
        switch (action)
        {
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
            _list.Items.Add(new ListViewItem(new[] { b.Hotkey, b.MonitorName, AppSettings.DescribeBinding(b, _settings) }) { Tag = b });
    }

    private void LoadSelected()
    {
        if (_list.SelectedItems.Count != 1 || _list.SelectedItems[0].Tag is not HotkeyBinding b) return;
        if (Hotkey.TryParse(b.Hotkey, out var hk)) _hotkeyBox.Hotkey = hk;
        var monitor = _monitorBox.Items.Cast<MonitorChoice>().FirstOrDefault(c => c.Key == b.MonitorKey);
        if (monitor != null) _monitorBox.SelectedItem = monitor;
        _actionBox.SelectedItem = Actions.First(a => a.Action == b.Action);
        if (b.Action == HotkeyAction.SwitchInput) _inputBox.Text = _settings.InputMenuName(b.MonitorKey, b.Input);
        else _percentBox.Value = Math.Clamp(b.Brightness, (int)_percentBox.Minimum, 100);
    }

    private void AddBinding()
    {
        if (_hotkeyBox.Hotkey is not { } hotkey)
        {
            Warn("Press a shortcut first. It needs Ctrl, Alt, Shift or Win plus one more key.");
            return;
        }
        if (_monitorBox.SelectedItem is not MonitorChoice monitor)
        {
            Warn("Choose a monitor.");
            return;
        }
        var binding = new HotkeyBinding
        {
            Hotkey = hotkey.ToString(), MonitorKey = monitor.Key, MonitorHardwareId = monitor.HardwareId, MonitorName = monitor.Name,
            Action = SelectedAction,
        };
        if (binding.Action == HotkeyAction.SwitchInput)
        {
            if (ReadInput() is not { } input)
            {
                Warn("Choose an input, or type its hex code (for example 11 for HDMI 1).");
                return;
            }
            binding.Input = input;
        }
        else
        {
            binding.Brightness = (int)_percentBox.Value;
        }
        if (Bindings.Any(b => b.Hotkey == binding.Hotkey && b.MonitorKey == monitor.Key))
        {
            Warn($"{binding.Hotkey} already acts on {monitor.Name}. Remove that row first.");
            return;
        }
        Bindings.Add(binding);
        FillList();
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
