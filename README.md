# Monitor Input Switcher

Tray app for Windows. It switches the input source of external monitors (HDMI, DisplayPort, USB-C) with global keyboard shortcuts. It talks to the monitor over DDC/CI (VCP code 0x60).

## Install

Run `publish\MonitorInputSwitcher.exe` and answer **Yes**. It installs for your user only (no admin):

- Program: `%LOCALAPPDATA%\Programs\MonitorInputSwitcher\MonitorInputSwitcher.exe`
- Start menu entry, start with Windows, entry in **Settings > Apps > Installed apps** (use it to uninstall).
- Settings: `%APPDATA%\MonitorInputSwitcher\settings.json`

Answer **No** to run it once without installing. Needs the .NET 10 Desktop Runtime.

## Use

- Click the tray icon: the menu lists each monitor and its inputs. Click an input to switch.
- **Shortcuts…**: press a key combination, choose monitor and input, click **Add**, then **Save**.
- The same shortcut on several rows switches several monitors at once.

## Limits

- The monitor must have DDC/CI turned on in its own menu. Built-in laptop screens do not support it.
- After you switch away, some monitors disconnect from this PC. Then this PC cannot switch back; use the other computer or the monitor buttons.

## Build

```
dotnet publish MonitorInputSwitcher -c Release -o publish
```
