# Monitor Input Switcher

Tray app for Windows. It switches the input source of external monitors (HDMI, DisplayPort, USB-C) and sets their brightness, with global keyboard shortcuts. It talks to the monitor over DDC/CI (VCP codes 0x60 and 0x10).

## Why

Many desks share the same monitors between two computers, for example a work laptop and a home PC. To move a monitor from one computer to the other, you normally reach behind the screen and click through its on-screen menu to change the input, once for each monitor. Windows has no setting for this. When a monitor was disconnected in Windows, you also have to open Display settings to bring it back.

Monitor Input Switcher does all of that with one key press:

- **Switch inputs from the keyboard.** One shortcut can move several monitors to the same computer at once.
- **Connect and disconnect displays** in Windows, without Display settings. A shortcut can connect a disconnected monitor first and then switch it, so it always works.
- **Change brightness** of external monitors, which Windows does not do for most desktop monitors.
- **Tell identical monitors apart** with your own names, the Windows display number and an "Identify" overlay.
- **No agent, no account, no cloud.** It is a small tray app that talks to the monitors over the video cable (DDC/CI) and stores its settings in one local file.

## Screenshots

| Tray menu | Shortcut popup |
|---|---|
| ![Tray menu: each display with a power icon, its inputs and a brightness slider](docs/screenshots/tray-menu.png) | ![Popup after a shortcut: both monitors switched to the work laptop](docs/screenshots/popup.png)<br><br>![Identify displays: a large number and name on each screen](docs/screenshots/identify.png) |

**Shortcuts.** `Ctrl+Shift+1` switches both monitors to the work laptop and connects the right monitor first if it was disconnected. `Ctrl+Shift+2` switches both to the home PC and disconnects the right monitor from the laptop.

![Settings, Shortcuts tab](docs/screenshots/settings-shortcuts.png)

**Display names** tell two identical models apart. **Input names** say what is plugged into each port.

| Displays | Input names |
|---|---|
| ![Settings, Displays tab](docs/screenshots/settings-displays.png) | ![Settings, Input names tab](docs/screenshots/settings-input-names.png) |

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
- **Settings… > Shortcuts**: click **New**, press a key combination, choose monitor and action, click **Add shortcut**, then **Save**. To change a shortcut, click it in the list, edit it, and click **Update shortcut** (the same button: it says Add or Update). If the editor has changes that are not added or updated yet, **Save** asks what to do with them. Actions:
  - **Switch input** to one input.
  - **Brightness up / down** by a step in percent (default 10).
  - **Set brightness** to a fixed level in percent.
  - **Toggle display (connect / disconnect)**: connects the display when it is not in use and disconnects it when it is, so it also works on a disconnected display. **Connect display** and **Disconnect display** do only one direction. All three are the same as "Extend desktop to this display" / "Disconnect this display" in Windows Settings.
  - **Open Windows display settings**: the page where you arrange monitors.
- The same shortcut on several rows acts on several monitors at once. **Input and brightness** rows for monitors that are not in use are skipped quietly (unless "connect first" is ticked); the popup warns only when nothing could run. **Display** rows (toggle, connect, disconnect) always run, also on displays that are not in use.
- **Connect this display first if it is not in use** (input and brightness rows): the shortcut connects the display, waits until it answers, then switches it. Example: `Ctrl+Shift+1` switches the BenQ and the HP to this laptop, and connects the HP if it was disconnected.
- Order inside one shortcut: connect displays, then inputs and brightness, then disconnect displays.
- One shortcut may hold one row of each kind per monitor: one input, one brightness and one display action. Example: switch the HP to the other PC **and** disconnect it. Two inputs, or connect and disconnect, for the same monitor are refused. A row for the same model on another port counts as the same monitor.
- **Add** checks at once that no other program or Windows already uses the shortcut.
- Tray menu: each display name line has a power icon, green when the display is in use and gray (with a gray name) when not. Click the line to connect or disconnect the display. The app never disconnects the last display in use. A **Display settings…** item opens Windows Settings > Display.
- **Settings… > Displays**: give each display your own name, for example "Desk left". It tells two identical models apart and shows in the menu, the shortcut list and popups. The **No.** column is the Windows display number (`\\.\DISPLAYn`); it usually matches Settings > Display, but Windows has no public API for that exact number.
- Each display line also shows the Windows display number. **Identify displays** shows a large number and name on each screen for a few seconds.
- **Settings… > Input names**: give each input your own name, for example "Work laptop". Alerts show your name with the port in brackets, for example "Work laptop (HDMI 1)".

## Limits

- The monitor must have DDC/CI turned on in its own menu. Built-in laptop screens do not support it.
- Input and brightness control need a display that is in use. Connect it first.
- Some laptops and docks cannot drive many displays at once. Then Windows refuses to connect one more, and the app says so.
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
