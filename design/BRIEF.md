# SpeedMeter redesign — shared brief for the four concepts

SpeedMeter is a GNOME Shell extension (Zorin OS 17, GNOME 46, X11) by and for one
person: a developer/student on an ASUS laptop (Intel i9 Raptor Lake + RTX 4070
Laptop GPU, 32 GB RAM, two NVMe SSDs). It lives in the **bottom taskbar** (Zorin
taskbar, dark theme "ZorinBlue-Dark", system font **Inter**, monospace
**JetBrains Mono**). The user wants the whole UI/UX and its animations rebuilt
from scratch. Four concepts are made, each guided by a different design skill;
the user will pick one, and it will then be implemented for real in the extension.

## What every concept must show (same features, same data, fair comparison)

One self-contained `index.html` (no build step, no external network requests;
Inter / JetBrains Mono are installed locally, use them by name with
system-ui / monospace fallbacks). Vanilla HTML/CSS/JS only.

1. **A desktop scene**, about 1440×900, scaled to fit the browser window
   (letterboxed, never scrolls): a calm wallpaper (CSS gradients / SVG only —
   no photos), and a Zorin-like **bottom taskbar** (dark by default; a
   light/dark toggle must switch the taskbar + menu between dark and light,
   and the design must work on both). The taskbar has a start button, a few
   app icons (simple SVG shapes), the SpeedMeter **taskbar widget**, wifi /
   volume / battery glyphs and a clock at the right.

2. **The taskbar widget.** Live upload ↑ and download ↓ speed (it is first a
   network speed meter). Optionally (setting) also CPU / GPU / RAM / DISK
   usage, CPU and GPU temperatures and small 0–100 % bars. Must fit the
   taskbar height (~48 px) and must not change width as numbers change
   (tabular numerals, reserved width).

3. **The menu** that opens from the widget (it opens **upward**, the taskbar
   is at the bottom). Content, organised however the concept wants:
   - Today's data usage: downloaded / uploaded totals (resets at midnight).
   - System details: CPU % + temp; RAM used of total (e.g. "13.6 GB of
     31.0 GB"); disk activity % + free space ("60.8 GB free of 456.9 GB");
     GPUs: "NVIDIA GeForce RTX 4070 Laptop GPU" (usage %, temp, can be
     "asleep" when the laptop powers it down) and "Intel GPU" (only
     "active time" %, no temperature).
   - Settings: show CPU/GPU/RAM/disk (on/off) and its sub-options:
     temperatures, usage bars, floating overlay, overlay miniature mode,
     overlay opacity (20–100 % slider); speed unit (Auto bytes, Auto bits,
     Kbps, Mbps, KB/s, MB/s); refresh rate (0.25 s … 10 s + custom);
     position in the bar (left / center / right).
   Sub-options are only shown/enabled when their parent is on.

4. **The floating overlay** (a small always-on-top box the user places
   anywhere on screen), showing CPU, GPU, RAM, DISK (+ temps, + bars when on):
   - **Drag** anywhere to move (it stays inside the screen, above the taskbar).
   - **Resize** by dragging the **bottom-right corner**; content scales
     (text stays crisp — scale by font-size/em, not CSS transform on text).
   - **Opacity** control (the menu slider; the overlay may also offer one).
   - **Miniature mode** via a button on the overlay: it becomes very small;
     **hovering expands it to the full view**, leaving shrinks it back. The
     corner where the button lives must stay put so it doesn't jump away from
     the cursor (and it must not flicker open/closed at screen edges).
   - Remembers state within the page (no persistence needed).

5. **Live fake data**, ticking at the refresh rate (default 1 s): plausible
   random walks — network 0–40 MB/s bursts with idle periods, CPU 5–100 %,
   CPU temp 45–97 °C correlated with CPU, NVIDIA 0–100 % with temp 38–80 °C
   and sometimes "asleep", RAM 40–60 % of 31 GB, disk 0–100 % bursts.
   Units/format follow the unit setting.

6. **Motion.** Every animation is part of the concept: menu open/close,
   overlay show/hide, miniature ⇄ full, hover states, value changes, bar
   fills, switches. Respect `prefers-reduced-motion`. Animations must be
   interruptible (hovering in and out quickly must not glitch).

7. **A concept card** (small, collapsible, pinned at the top-left of the page,
   outside the desktop scene or as a dismissible panel) with: the concept
   name, the skill used, the design direction in 3–5 lines, the motion specs
   (durations + easing curves), and a "Try:" list (hover the miniature, drag
   the corner, open the menu…). Also a small control strip there to jump to
   states: open menu, toggle overlay, toggle miniature, toggle stats in
   taskbar, theme light/dark.

## GNOME Shell constraints (the winner gets rebuilt in St/Clutter, so stay buildable)

- Styling = St CSS: background colours, linear/radial gradients, borders,
  border-radius, box-shadow, text-shadow, padding/margin, fonts, colours.
  No `backdrop-filter` (but a real background blur IS possible with
  Shell.BlurEffect — fine to use frosted glass, note it). No CSS grid tricks
  that rely on browser layout; think boxes, grids and absolute positions.
- Custom graphics (rings, sparklines, gauges, graphs) are fine — they become
  cairo drawing in St.DrawingArea.
- Motion = Clutter `actor.ease()` on opacity, scale, translation, position,
  size, with easing modes (ease-out-quad/cubic/quart/expo, ease-in-out,
  ease-out-back…) or a hand-written spring on a timeline. Keep durations and
  curves explicit so they can be ported 1:1.
- Fonts: Inter and JetBrains Mono only (installed on the machine).
- It runs inside the desktop shell: it must be light (no constant heavy
  animation loops), legible over any wallpaper/window, and never steal focus.

## Verifying your work

Render with headless Chrome and look at the PNGs (use your own throwaway
profile dir in the scratchpad, never the user's profile):

    google-chrome --headless=new --disable-gpu --user-data-dir=<scratch>/chrome-<concept> \
      --window-size=1440,900 --virtual-time-budget=3000 \
      --screenshot=<scratch>/<concept>-1.png "file://$PWD/design/<folder>/index.html#menu"

Support URL hashes so each state can be screenshotted: `#menu` (menu open),
`#overlay` (overlay full), `#mini` (overlay miniature), `#light` (light
theme), combinable like `#menu,light`. Check: no console errors, nothing
overflows or overlaps, text is legible, the widget fits the taskbar.
