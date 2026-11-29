using System.Runtime.InteropServices;

namespace MonitorInputSwitcher;

internal enum PopupKind { Info, Warning, Error }

/// <summary>
/// Small on-screen message above the tray. A new message replaces the one on screen at once.
/// Windows tray balloons were dropped because Windows queues them and an app cannot replace one.
/// </summary>
internal sealed class PopupForm : Form
{
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    private readonly Label _title = new() { AutoSize = true, ForeColor = Color.White, Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _body = new() { AutoSize = true, ForeColor = Color.FromArgb(215, 215, 215), Margin = Padding.Empty };
    private readonly Panel _accent = new() { Width = 4, Dock = DockStyle.Left };
    private readonly System.Windows.Forms.Timer _hideTimer = new();
    private readonly System.Windows.Forms.Timer _fadeTimer = new() { Interval = 25 };

    public PopupForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(36, 36, 36);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = SystemFonts.MessageBoxFont;
        _title.Font = new Font(Font.FontFamily, Font.Size + 1.5f, FontStyle.Bold);
        _body.Font = new Font(Font.FontFamily, Font.Size + 0.5f);

        var text = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(14, 10, 18, 12), Dock = DockStyle.Fill, WrapContents = false,
        };
        text.Controls.Add(_title);
        text.Controls.Add(_body);
        Controls.Add(text);
        Controls.Add(_accent);

        foreach (Control c in new Control[] { this, text, _title, _body, _accent })
        {
            c.Click += (_, _) => HideNow();
            // Stay while the mouse is on the popup, so a long message can be read.
            c.MouseEnter += (_, _) => { _hideTimer.Stop(); _fadeTimer.Stop(); Opacity = 1; };
            c.MouseLeave += (_, _) =>
            {
                if (Visible && !Bounds.Contains(Cursor.Position)) RestartHideTimer();
            };
        }
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); _fadeTimer.Start(); };
        _fadeTimer.Tick += (_, _) =>
        {
            Opacity -= 0.08;
            if (Opacity <= 0.05) HideNow();
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Rounded corners on Windows 11; Windows 10 ignores the call and keeps square corners.
        var pref = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
    }

    /// <param name="durationMs">How long the message stays. Default: 2.5 s for info plus 0.8 s per extra line, 6 s for warnings and errors.</param>
    public void ShowMessage(string title, string body, PopupKind kind, int? durationMs = null)
    {
        _fadeTimer.Stop();
        _hideTimer.Stop();

        var maxWidth = LogicalToDeviceUnits(380);
        _title.MaximumSize = new Size(maxWidth, 0);
        _body.MaximumSize = new Size(maxWidth, 0);
        _title.Text = title;
        _body.Text = body;
        _body.Visible = body.Length > 0;
        _accent.BackColor = kind switch
        {
            PopupKind.Error => Color.FromArgb(232, 72, 85),
            PopupKind.Warning => Color.FromArgb(255, 185, 0),
            _ => Color.FromArgb(0, 150, 255),
        };

        Opacity = 1;
        if (!Visible) Show();
        PerformLayout();
        PlaceAboveTray();
        Refresh();

        var extraLines = Math.Max(0, body.Split('\n').Length - 1);
        _hideTimer.Interval = durationMs ?? (kind == PopupKind.Info ? 2500 + 800 * extraLines : 6000);
        _hideTimer.Start();
    }

    /// <summary>
    /// Connecting or disconnecting a display rebuilds the desktop, and the screens can stay dark for
    /// 1-2 s. Move to the new working area and start the time again, so the message is still readable.
    /// </summary>
    public void OnDisplayChanged()
    {
        if (!Visible) return;
        PlaceAboveTray();
        RestartHideTimer();
    }

    private void RestartHideTimer()
    {
        _fadeTimer.Stop();
        _hideTimer.Stop();
        Opacity = 1;
        _hideTimer.Start();
    }

    private void PlaceAboveTray()
    {
        var area = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
        var margin = LogicalToDeviceUnits(12);
        Location = new Point(area.Right - Width - margin, area.Bottom - Height - margin);
    }

    private void HideNow()
    {
        _hideTimer.Stop();
        _fadeTimer.Stop();
        Hide();
        Opacity = 1;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hideTimer.Dispose();
            _fadeTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
