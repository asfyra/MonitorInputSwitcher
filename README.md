# Monitor Input Switcher

Tray app for Windows. It switches the input source of external monitors (HDMI, DisplayPort, USB-C) and sets their brightness, with global keyboard shortcuts. It talks to the monitor over DDC/CI (VCP codes 0x60 and 0x10).

## Install

Download an exe from the [latest release](https://github.com/asfyra/MonitorInputSwitcher/releases/latest):

- `MonitorInputSwitcher.exe` (small): needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
- `MonitorInputSwitcher-standalone.exe` (about 50 MB): includes its own .NET, runs on any 64-bit Windows 10/11.

Run it and answer **Yes**. It installs for your user only (no admin):

- Program: `%LOCALAPPDATA%\Programs\MonitorInputSwitcher\MonitorInputSwitcher.exe`
- Start menu entry, start with Windows, entry in **Settings > Apps > Installed apps** (use it to uninstall).
- Settings: `%APPDATA%\MonitorInputSwitcher\settings.json`

Answer **No** to run it once without installing.

To keep the exe in a folder of your own instead, start it with `--portable`, for example from a startup entry: `"C:\Utils\MonitorInputSwitcher.exe" --portable`. The tray menu's **Start with Windows** adds that flag for you.

## Use

- Click the tray icon: the menu lists each monitor, its inputs and a brightness slider. Click an input to switch.
- **Settings… > Shortcuts**: press a key combination, choose monitor and action, click **Add**, then **Save**. Actions:
  - **Switch input** to one input.
  - **Brightness up / down** by a step in percent (default 10).
  - **Set brightness** to a fixed level in percent.
- The same shortcut on several rows acts on several monitors at once.
- **Settings… > Input names**: give each input your own name, for example "Work laptop". Alerts show your name with the port in brackets, for example "Work laptop (HDMI 1)".

## Limits

- The monitor must have DDC/CI turned on in its own menu. Built-in laptop screens do not support it.
- After you switch away, some monitors disconnect from this PC. Then this PC cannot switch back; use the other computer or the monitor buttons.

## Build

```
dotnet publish MonitorInputSwitcher -c Release -o publish
```

## Releases

Each push to `main` that changes more than docs builds both exes on GitHub Actions and publishes a release (`.github/workflows/release.yml`).

- Version: `<major>.<minor>` from the csproj, plus the number of commits on `main`. To start 1.1, change `<Version>` in the csproj.
- Release notes: the full message of each commit since the previous release, plus downloads and SHA-256 checksums. Write commit messages for the reader of the release page.
- Same build on your PC: `pwsh .github/scripts/build-release.ps1 -OutDir dist`
