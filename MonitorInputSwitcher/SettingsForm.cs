using System.Globalization;
using static MonitorInputSwitcher.NativeMethods;

namespace MonitorInputSwitcher;

internal sealed class SettingsForm : Form
{
    private sealed record MonitorChoice(string Key, string HardwareId, string Name, IReadOnlyList<uint> Inputs, bool Connected)
    {
        public override string ToString() => Connected ? Name : $"{Name} (not connected)";
    }

    private sealed record InputChoice(uint Value)
    {
        public override string ToString() => InputNames.Describe(Value);
    }

    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false };
    private readonly HotkeyBox _hotkeyBox = new() { Width = 200 };
    private readonly ComboBox _monitorBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly ComboBox _inputBox = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 200 };
    private readonly CheckBox _notifyBox = new() { Text = "Show a notification after each switch", AutoSize = true };

    public List<HotkeyBinding> Bindings { get; } = new();
    public bool ShowNotifications => _notifyBox.Checked;

    public SettingsForm(AppSettings settings, IReadOnlyList<MonitorState> monitors)
    {
        Text = "Monitor Input Switcher – Shortcuts";
        Icon = AppIcon.CreateIcon(32);
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(720, 520);
        MinimumSize = new Size(620, 420);
        Font = SystemFonts.MessageBoxFont;

        Bindings.AddRange(settings.Bindings.Select(b => new HotkeyBinding
        {
            Hotkey = b.Hotkey, MonitorKey = b.MonitorKey, MonitorHardwareId = b.MonitorHardwareId, MonitorName = b.MonitorName, Input = b.Input,
        }));
        _notifyBox.Checked = settings.ShowNotifications;

        foreach (var m in monitors.Where(m => m.HasDdc))
            _monitorBox.Items.Add(new MonitorChoice(m.Device.Key, m.Device.HardwareId, m.Device.Name, TrayApp.InputsToShow(m).ToList(), true));
        // Monitors switched to another computer drop out of Windows; keep them selectable from saved bindings.
        foreach (var b in Bindings.GroupBy(b => b.MonitorKey).Select(g => g.First()))
            if (_monitorBox.Items.Cast<MonitorChoice>().All(c => c.Key != b.MonitorKey))
                _monitorBox.Items.Add(new MonitorChoice(b.MonitorKey, b.MonitorHardwareId, b.MonitorName,
                    settings.KnownInputs.TryGetValue(b.MonitorKey, out var known) ? known : new List<uint> { 0x0F, 0x10, 0x11, 0x12 }, false));
        _monitorBox.SelectedIndexChanged += (_, _) => FillInputs();
        if (_monitorBox.Items.Count > 0) _monitorBox.SelectedIndex = 0;

        _list.Columns.Add("Shortcut", 170);
        _list.Columns.Add("Monitor", 260);
        _list.Columns.Add("Input", 200);
        _list.SelectedIndexChanged += (_, _) => LoadSelected();

        var addButton = new Button { Text = "Add", AutoSize = true };
        addButton.Click += (_, _) => AddBinding();
        var removeButton = new Button { Text = "Remove selected", AutoSize = true };
        removeButton.Click += (_, _) => RemoveSelected();

        var editor = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 8, 0, 0) };
        editor.Controls.Add(new Label { Text = "Shortcut:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        editor.Controls.Add(_hotkeyBox, 1, 0);
        editor.Controls.Add(new Label { Text = "Click the box, then press the keys. Backspace clears it.", AutoSize = true, ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Left }, 2, 0);
        editor.Controls.Add(new Label { Text = "Monitor:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        editor.Controls.Add(_monitorBox, 1, 1);
        editor.SetColumnSpan(_monitorBox, 2);
        editor.Controls.Add(new Label { Text = "Input:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        editor.Controls.Add(_inputBox, 1, 2);
        editor.Controls.Add(new Label { Text = "Pick from the list, or type a hex code such as 1B.", AutoSize = true, ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Left }, 2, 2);
        var editButtons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        editButtons.Controls.Add(addButton);
        editButtons.Controls.Add(removeButton);
        editor.Controls.Add(editButtons, 1, 3);
        editor.SetColumnSpan(editButtons, 2);

        var hint = new Label
        {
            AutoSize = true, Dock = DockStyle.Top, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 8, 0, 0), MaximumSize = new Size(660, 0),
            Text = "Give the same shortcut to several rows to switch several monitors at once. " +
                   "Ctrl+Alt+<key> combinations rarely clash with other programs.",
        };

        var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        AcceptButton = ok;
        CancelButton = cancel;
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
        bottom.Controls.Add(cancel);
        bottom.Controls.Add(ok);
        bottom.Controls.Add(_notifyBox);

        var root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
        root.Controls.Add(_list);
        root.Controls.Add(hint);
        root.Controls.Add(editor);
        root.Controls.Add(bottom);
        Controls.Add(root);
        // Dock order: the last added Top control sits highest, so put the list on top of the editor.
        hint.SendToBack();
        editor.SendToBack();
        bottom.SendToBack();
        _list.BringToFront();
        _list.Dock = DockStyle.Fill;

        if (_monitorBox.Items.Count == 0)
            hint.Text = "No monitor with DDC/CI was found. Turn on DDC/CI in the monitor's own menu, then use 'Refresh monitors' in the tray menu.";

        FillList();
    }

    private void FillInputs()
    {
        _inputBox.Items.Clear();
        if (_monitorBox.SelectedItem is not MonitorChoice m) return;
        foreach (var input in m.Inputs) _inputBox.Items.Add(new InputChoice(input));
        if (_inputBox.Items.Count > 0) _inputBox.SelectedIndex = 0;
    }

    private void FillList()
    {
        _list.Items.Clear();
        foreach (var b in Bindings.OrderBy(b => b.Hotkey).ThenBy(b => b.MonitorName))
            _list.Items.Add(new ListViewItem(new[] { b.Hotkey, b.MonitorName, InputNames.Describe(b.Input) }) { Tag = b });
    }

    private void LoadSelected()
    {
        if (_list.SelectedItems.Count != 1 || _list.SelectedItems[0].Tag is not HotkeyBinding b) return;
        if (Hotkey.TryParse(b.Hotkey, out var hk)) _hotkeyBox.Hotkey = hk;
        var monitor = _monitorBox.Items.Cast<MonitorChoice>().FirstOrDefault(c => c.Key == b.MonitorKey);
        if (monitor != null) _monitorBox.SelectedItem = monitor;
        _inputBox.Text = InputNames.Describe(b.Input);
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
        if (ReadInput() is not { } input)
        {
            Warn("Choose an input, or type its hex code (for example 11 for HDMI 1).");
            return;
        }
        var text = hotkey.ToString();
        if (Bindings.Any(b => b.Hotkey == text && b.MonitorKey == monitor.Key))
        {
            Warn($"{text} already switches {monitor.Name}. Remove that row first.");
            return;
        }
        Bindings.Add(new HotkeyBinding { Hotkey = text, MonitorKey = monitor.Key, MonitorHardwareId = monitor.HardwareId, MonitorName = monitor.Name, Input = input });
        FillList();
    }

    private uint? ReadInput()
    {
        if (_inputBox.SelectedItem is InputChoice choice && _inputBox.Text == choice.ToString()) return choice.Value;
        var text = _inputBox.Text.Trim();
        // Accept "HDMI 1 (0x11)", "0x11" or "11".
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
