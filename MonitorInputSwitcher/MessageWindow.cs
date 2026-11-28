using static MonitorInputSwitcher.NativeMethods;

namespace MonitorInputSwitcher;

/// <summary>Hidden window that owns the global hotkeys and hears display changes.</summary>
internal sealed class MessageWindow : NativeWindow, IDisposable
{
    private readonly Dictionary<int, Hotkey> _registered = new();
    private int _nextId = 1;

    public event Action<Hotkey>? HotkeyPressed;
    public event Action? DisplayChanged;

    public MessageWindow() => CreateHandle(new CreateParams());

    /// <summary>Registers the hotkeys and returns the ones that another program already uses.</summary>
    public List<Hotkey> SetHotkeys(IEnumerable<Hotkey> hotkeys)
    {
        ClearHotkeys();
        var failed = new List<Hotkey>();
        foreach (var hk in hotkeys.Distinct())
        {
            var id = _nextId++;
            if (RegisterHotKey(Handle, id, hk.Modifiers | MOD_NOREPEAT, (uint)hk.Key)) _registered[id] = hk;
            else failed.Add(hk);
        }
        return failed;
    }

    private void ClearHotkeys()
    {
        foreach (var id in _registered.Keys) UnregisterHotKey(Handle, id);
        _registered.Clear();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && _registered.TryGetValue((int)m.WParam, out var hk)) HotkeyPressed?.Invoke(hk);
        else if (m.Msg == WM_DISPLAYCHANGE) DisplayChanged?.Invoke();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        ClearHotkeys();
        DestroyHandle();
    }
}
