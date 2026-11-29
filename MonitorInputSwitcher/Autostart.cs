using Microsoft.Win32;

namespace MonitorInputSwitcher;

internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MonitorInputSwitcher";

    /// <summary>True when Windows starts this exe (not another copy) at sign-in.</summary>
    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string command &&
                   command.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            if (value) Enable(Environment.ProcessPath!, portable: !Installer.IsRunningInstalledCopy);
            else Remove();
        }
    }

    /// <param name="portable">A copy outside the install folder needs --portable, or it asks to install at each start.</param>
    public static void Enable(string exePath, bool portable = false)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, portable ? $"\"{exePath}\" --portable" : $"\"{exePath}\"");
    }

    public static void Remove()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
