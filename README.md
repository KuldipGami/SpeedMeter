# SpeedMeter

Live network speed in your taskbar, with CPU, GPU, RAM and disk — for
**Linux (GNOME Shell)** and **Windows 10/11**. Click it for the last minute of
any metric; keep a floating overlay anywhere on screen.

<p>
  <img src="docs/screenshots/menu.png" alt="The menu: network trace for the last minute, today's totals, system and graphics usage, heat ribbon" width="400">
  <img src="docs/screenshots/overlay.png" alt="The floating overlay: CPU, GPU, RAM and disk with temperatures and usage bars" width="300">
</p>

<p><img src="docs/screenshots/taskbar.png" alt="The taskbar widget: upload and download speed, then CPU, GPU, RAM and disk" width="500"></p>

## Features

- **Taskbar widget** — ↑↓ speed, plus CPU / GPU / RAM / disk with temperatures
  and 0–100 % bars (each optional). Numbers never jump around.
- **Menu** — pick the graph: *Network* (download above the line, upload below),
  *CPU*, *GPU*, *RAM*, *Disk* or *Temp*; today's totals (reset at midnight);
  per-GPU usage; **every disk** (internal NVMe, USB sticks, external SSDs) with
  live read/write speed, free space and how busy it is; a heat ribbon of
  CPU/GPU temperature over the last minute.
- **Floating overlay** — drag or throw it anywhere (it rubber-bands at screen
  edges), resize from its corner, set its opacity, fold it into a **miniature**
  that opens while you hover it, close it with ×. Independent of the taskbar.
- **Settings** — speed unit (auto bytes/bits, Kbps, Mbps, KB/s, MB/s), refresh
  rate (0.25–10 s or custom), position in the bar, light/dark following the
  system.
- Colour only appears when something runs hot: amber from 70 °C, red from 88 °C.

<p>
  <img src="docs/screenshots/menu-temp.png" alt="The menu showing the temperature graph" width="380">
  <img src="docs/screenshots/settings.png" alt="The settings page" width="380">
  <img src="docs/screenshots/mini.png" alt="The overlay folded into a miniature" width="200">
</p>

## Download

See [Releases](../../releases):

| | |
|---|---|
| **Windows** | [**Download SpeedMeter.exe**](https://github.com/KuldipGami/SpeedMeter/releases/latest/download/SpeedMeter.exe) — one self-contained file, no install needed: just run it. [More](windows/README.md) |
| **Linux** | [**Download SpeedMeterSetup.sh**](https://github.com/KuldipGami/SpeedMeter/releases/latest/download/SpeedMeterSetup.sh) → `bash SpeedMeterSetup.sh`, then log out and back in. GNOME 46–50. [More](Linux/README.md) |

On Windows the exact CPU temperature needs the free PawnIO driver
(`winget install namazso.PawnIO`); everything else works without it.

## Project layout

```
Linux/     GNOME Shell extension (JavaScript, St/Clutter) + installer scripts
windows/   Windows app (C# / .NET 8 WPF, no XAML) + build script
design/    the interactive design mockups the UI was chosen from
docs/      screenshots
```

Build: `Linux/build.sh` and `windows/build.sh` (needs the .NET 8 SDK; builds
on Linux too).

## Design

The interface was picked from four interactive concepts, each made with a
different design skill, then merged: Trace's menu (made with
[unslop](https://github.com/heydamir/unslop) by Damir Sokolovsky, CC BY 4.0) at
Vernier's size, with Vernier's taskbar widget, overlay and motion (made with
[Emil Kowalski's skills](https://github.com/emilkowalski/skills)). Open
`design/index.html` to try them all.

## Credits

- Fonts: [Inter](https://rsms.me/inter/) and [JetBrains Mono](https://www.jetbrains.com/lp/mono/), SIL Open Font License (bundled in the Windows app).
- Windows sensors: [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0).
