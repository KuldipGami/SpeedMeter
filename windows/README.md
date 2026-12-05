# SpeedMeter for Windows

The Windows version of the Zorin/GNOME SpeedMeter: live network speed on the
taskbar, CPU / GPU / RAM / disk, a menu with the last minute (pick the graph:
Network, CPU, GPU, RAM, Disk or Temperature), and a floating overlay with a
miniature mode.

## Run it

Copy `SpeedMeter.exe` to the Windows PC (for example to
`C:\Program Files\SpeedMeter\`) and double-click it. It's one self-contained
file: nothing else to install.

- **Administrator prompt:** SpeedMeter asks for administrator rights because
  reading the CPU temperature needs a hardware driver.
- **"Windows protected your PC":** the .exe isn't code-signed, so SmartScreen
  warns the first time. Click **More info → Run anyway**.
- **Start at login:** menu → sliders icon → *Start when I sign in* (or the tray
  icon's menu). It uses a scheduled task, so there's no administrator prompt
  at every sign-in.

## Where things are

- **Taskbar strip:** next to the clock. Click it for the menu.
- **Tray icon:** left-click opens the menu; right-click for the overlay,
  start at login, and Quit.
- **Floating overlay:** drag it anywhere; pull its bottom-right corner to
  resize; scroll on it (or drag the opacity readout) to change opacity; the
  corner button folds it into a miniature that opens while hovered; × hides it.

## CPU temperature

The exact CPU sensor needs the free, signed **PawnIO** driver (used by
LibreHardwareMonitor). Install it once, in a terminal:

    winget install namazso.PawnIO

Without it SpeedMeter uses Windows' ACPI thermal zone, which is less precise,
and the menu says so. NVIDIA GPU usage and temperature work either way.

## Files

Settings and today's usage: `%APPDATA%\SpeedMeter\` (`settings.ini`,
`usage.ini`; same keys as the Linux version). If anything goes wrong, details
are written to `error.log` there.

## Build

    ./build.sh

Needs the .NET 8 SDK. Builds on Linux too. Source: `SpeedMeter/` (C# / WPF,
no XAML). Fonts: Inter and JetBrains Mono (SIL Open Font License), bundled.
Hardware sensors: LibreHardwareMonitorLib (MPL-2.0).
