## Download

- **Windows:** download **SpeedMeter.exe** below and run it. Nothing to install: it's one self-contained file. Windows may show a SmartScreen warning because the file isn't signed: click **More info → Run anyway**.
- **Linux (GNOME 46–50):** download **SpeedMeterSetup.sh**, run `bash SpeedMeterSetup.sh`, then log out and back in.

## What's new

**Windows**

- **Start at login works on laptops.** SpeedMeter now starts when you sign in even on battery, keeps running when you unplug, and is no longer stopped after three days.
- **Safer start at login.** Turning on *Start when I sign in* installs SpeedMeter into Program Files and starts it from there, so no other program can swap the file that runs with administrator rights. If you used start at login before, it's updated automatically the next time you open SpeedMeter.
- The tray icon comes back after Windows Explorer restarts.
- No more duplicate tray icons or a frozen speed strip after a slow sign-in.
- The menu fits on small screens: it stays below the top of the screen and scrolls.
- The floating overlay remembers where you put it on any monitor, including ones to the left of or above the main one.
- Internet speeds over PPPoE (common for DSL and fibre) are no longer counted twice.

**Linux**

- **Disks** now shows the system disk on encrypted (LUKS) and LVM installs.
- AMD laptop graphics are left asleep instead of being woken up to read them.
- Graphs really show the last minute at every refresh rate.
- More robust updates.
