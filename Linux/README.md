# SpeedMeter for Linux (GNOME Shell)

A GNOME Shell extension (GNOME 46–50; made on Zorin OS 17). Works with the
Zorin taskbar / Dash to Panel and the standard GNOME top bar.

## Install

From a release: download `SpeedMeterSetup.sh` and run

    bash SpeedMeterSetup.sh

No administrator rights needed. Then log out and back in (on X11 you can
press Alt+F2, type `r`, Enter instead). It starts at every sign-in from then on.

From source:

    ./build.sh          # makes dist/SpeedMeterSetup.sh and the extension zip
    bash setup.sh       # installs from this folder

Remove: `bash SpeedMeterSetup.sh --uninstall` (or the Extensions app).

## Files

- `speedmeter@kuldip/` — the extension: `extension.js` (taskbar widget, wiring),
  `menu.js`, `overlay.js`, `widgets.js` (controls, charts, springs),
  `meter.js` (sampling, settings), `stylesheet.css`.
- Settings and today's usage: `~/.config/SpeedMeter/`.

Sensors: network from `/proc/net/dev` (physical adapters only), CPU from
`/proc/stat`, RAM from `/proc/meminfo`, disk activity from `/proc/diskstats`,
temperatures from hwmon (coretemp / k10temp), NVIDIA through `nvidia-smi`
(never wakes a sleeping laptop GPU), Intel GPU active time from RC6 residency.
