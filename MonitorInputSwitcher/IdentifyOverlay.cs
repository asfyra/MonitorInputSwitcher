namespace MonitorInputSwitcher;

/// <summary>
/// Shows a large number and name in the middle of each display in use for a few seconds,
/// like "Identify" in Windows Settings. The number is the one the app shows in its menu.
/// </summary>
internal static class IdentifyOverlay
{
    private static readonly List<Form> Open = new();

    public static void Show(IReadOnlyList<DisplayTarget> targets, AppSettings settings, int durationMs = 3500)
    {
        CloseAll();
        foreach (var target in targets.Where(t => t.Active && t.GdiName != null))
        {
            var screen = Screen.AllScreens.FirstOrDefault(s => string.Equals(s.DeviceName, target.GdiName, StringComparison.OrdinalIgnoreCase));
            if (screen == null) continue;
            var label = settings.DisplayNameFor(target.Key, target.Name);
            var form = CreateForm(target.WindowsNumber?.ToString() ?? "?", label == target.Name ? label : $"{label}\n{target.Name}", screen);
            Open.Add(form);
            form.Show();
        }
        var timer = new System.Windows.Forms.Timer { Interval = durationMs };
        timer.Tick += (_, _) => { timer.Dispose(); CloseAll(); };
        timer.Start();
    }

    private static Form CreateForm(string number, string name, Screen screen)
    {
        var form = new Form
        {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true, StartPosition = FormStartPosition.Manual,
            BackColor = Color.FromArgb(24, 24, 24), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(36, 18, 36, 24),
        };
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Color.Transparent };
        var numberLabel = new Label
        {
            Text = number, AutoSize = true, ForeColor = Color.White, Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 72, FontStyle.Bold),
            Anchor = AnchorStyles.None,
        };
        var nameLabel = new Label
        {
            Text = name, AutoSize = true, ForeColor = Color.FromArgb(220, 220, 220), Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 16),
            TextAlign = ContentAlignment.MiddleCenter, Anchor = AnchorStyles.None,
        };
        layout.Controls.Add(numberLabel);
        layout.Controls.Add(nameLabel);
        form.Controls.Add(layout);
        form.Click += (_, _) => CloseAll();
        foreach (Control c in new Control[] { layout, numberLabel, nameLabel }) c.Click += (_, _) => CloseAll();

        // Place it on its screen first, so WinForms scales it for that screen's DPI; then center it.
        form.Location = screen.Bounds.Location;
        void Center()
        {
            var b = screen.Bounds;
            form.Location = new Point(b.Left + (b.Width - form.Width) / 2, b.Top + (b.Height - form.Height) / 2);
        }
        form.Shown += (_, _) => Center();
        form.DpiChanged += (_, _) => form.BeginInvoke(Center);
        return form;
    }

    private static void CloseAll()
    {
        foreach (var f in Open.ToList()) f.Close();
        Open.Clear();
    }
}
