using System.Diagnostics;
using Microsoft.Win32;

namespace MonitorInputSwitcher;

/// <summary>
/// Per-user install without an MSI: the exe copies itself to %LOCALAPPDATA%\Programs and registers
/// in "Installed apps". Chosen so the build needs no WiX or Inno Setup and no admin rights.
/// </summary>
internal static class Installer
{
    public const string AppName = "Monitor Input Switcher";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MonitorInputSwitcher";
    public const string ExitEventName = @"Local\MonitorInputSwitcher.Exit";

    public static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MonitorInputSwitcher");

    public static string InstalledExe => Path.Combine(InstallDir, "MonitorInputSwitcher.exe");

    private static string ShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");

    public static bool IsRunningInstalledCopy =>
        string.Equals(Path.GetFullPath(Environment.ProcessPath!), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    public static void Install()
    {
        StopRunningInstance();
        Directory.CreateDirectory(InstallDir);
        CopyWithRetry(Environment.ProcessPath!, InstalledExe);

        CreateShortcut(ShortcutPath, InstalledExe);
        Autostart.Enable(InstalledExe);

        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", AppName);
            key.SetValue("DisplayVersion", Application.ProductVersion.Split('+')[0]);
            key.SetValue("Publisher", "Local build");
            key.SetValue("DisplayIcon", InstalledExe);
            key.SetValue("InstallLocation", InstallDir);
            key.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
        }

        Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = true });
    }

    public static void Uninstall()
    {
        if (MessageBox.Show($"Remove {AppName} from this computer?\n\nYour shortcuts in {AppSettings.Folder} are kept.",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        StopRunningInstance();
        Autostart.Remove();
        TryDelete(ShortcutPath);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);

        // A running exe cannot delete itself, so a short-lived cmd removes the folder after we exit.
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{InstallDir}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });
        MessageBox.Show($"{AppName} was removed.", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void StopRunningInstance()
    {
        if (!EventWaitHandle.TryOpenExisting(ExitEventName, out var exitEvent)) return;
        using (exitEvent) exitEvent.Set();
        foreach (var p in Process.GetProcessesByName("MonitorInputSwitcher").Where(p => p.Id != Environment.ProcessId))
        {
            using (p) p.WaitForExit(5000);
        }
    }

    private static void CopyWithRetry(string source, string target)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { File.Copy(source, target, overwrite: true); return; }
            catch (IOException) when (attempt < 10) { Thread.Sleep(300); }
        }
    }

    private static void CreateShortcut(string linkPath, string target)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell is not available.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            var link = shell.CreateShortcut(linkPath);
            link.TargetPath = target;
            link.WorkingDirectory = Path.GetDirectoryName(target);
            link.IconLocation = target + ",0";
            link.Description = "Switch monitor inputs with keyboard shortcuts";
            link.Save();
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
