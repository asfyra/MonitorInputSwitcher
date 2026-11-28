namespace MonitorInputSwitcher;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        if (args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase))
        {
            Installer.Uninstall();
            return;
        }

        if (!Installer.IsRunningInstalledCopy && !args.Contains("--portable", StringComparer.OrdinalIgnoreCase))
        {
            var answer = MessageBox.Show(
                $"Install {Installer.AppName} for your user account?\n\n" +
                $"It goes to {Installer.InstallDir}, gets a Start menu entry and starts with Windows.\n" +
                "No administrator rights are needed.\n\n" +
                "Yes = install    No = only run it this time",
                Installer.AppName, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) return;
            if (answer == DialogResult.Yes)
            {
                try { Installer.Install(); }
                catch (Exception ex)
                {
                    MessageBox.Show($"Install failed: {ex.Message}", Installer.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return;
            }
        }

        using var single = new Mutex(true, @"Local\MonitorInputSwitcher.Running", out var first);
        if (!first)
        {
            MessageBox.Show($"{Installer.AppName} is already running. Look for its icon in the notification area.",
                Installer.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Installer.ExitEventName);
        using var app = new TrayApp();
        // The installer and uninstaller set this event to stop the running copy before they replace it.
        var ui = SynchronizationContext.Current!;
        ThreadPool.RegisterWaitForSingleObject(exitEvent, (_, _) => ui.Post(_ => app.ExitThread(), null), null, Timeout.Infinite, executeOnlyOnce: true);
        Application.Run(app);
    }
}
