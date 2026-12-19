// SpeedMeter for GNOME Shell: live network speed in the taskbar, with CPU /
// GPU / RAM / disk, a menu that shows the last minute, and a floating overlay.
import Clutter from 'gi://Clutter';
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import GObject from 'gi://GObject';
import St from 'gi://St';

import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';
import * as BoxPointer from 'resource:///org/gnome/shell/ui/boxpointer.js';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import * as PanelMenu from 'resource:///org/gnome/shell/ui/panelMenu.js';

import {
    AppInfo, DailyUsage, History, NetMonitor, OverlayLimits, Placement, Settings, SystemMonitor,
    diskSpace, speedParts, widestSpeedNumber,
} from './meter.js';
import {MenuView} from './menu.js';
import {StatsOverlay} from './overlay.js';
import {Motion, Palette, ScaleBar, animationsEnabled, clamp, later, readingDuration, scaleFactor, setHeatClass} from './widgets.js';

const ActiveBytesPerSec = 100 * 1024; // the arrow lights up above this

// A box the Zorin taskbar can't re-orient (it flips every St.BoxLayout in
// the panel to match the panel's direction).
function fixedBox(styleClass, vertical, spacing) {
    return new St.Widget({
        style_class: styleClass,
        layout_manager: new Clutter.BoxLayout({
            orientation: vertical ? Clutter.Orientation.VERTICAL : Clutter.Orientation.HORIZONTAL,
            spacing: Math.round(spacing * scaleFactor()),
        }),
        y_align: Clutter.ActorAlign.CENTER,
    });
}

// A label over an invisible "widest" twin, so its column never changes width.
function fixedLabel(styleClass, widest, align = Clutter.ActorAlign.END) {
    const cell = new St.Widget({layout_manager: new Clutter.BinLayout(), y_align: Clutter.ActorAlign.CENTER});
    const ghost = new St.Label({text: widest, style_class: styleClass, opacity: 0});
    const label = new St.Label({style_class: styleClass, x_align: align, x_expand: true, y_align: Clutter.ActorAlign.CENTER});
    cell.add_child(ghost);
    cell.add_child(label);
    return {cell, label, ghost};
}

// ------------------------------------------------------------------
// The taskbar widget: up / down speeds, then CPU, GPU, RAM, disk cells
// ------------------------------------------------------------------
class MeterIndicator extends PanelMenu.Button {
    static {
        GObject.registerClass(this);
    }

    constructor(ext) {
        super(0.5, AppInfo.Name);
        this._ext = ext;
        this.add_style_class_name('sm-button');

        this._box = fixedBox('sm-widget', false, 10);
        this.add_child(this._box);

        const net = new St.Widget({style_class: 'sm-net', layout_manager: new Clutter.GridLayout(), y_align: Clutter.ActorAlign.CENTER});
        const grid = net.layout_manager;
        this._lines = ['up', 'down'].map((dir, row) => {
            const arrow = new St.Label({text: dir === 'up' ? '↑' : '↓', style_class: 'sm-net-arrow', y_align: Clutter.ActorAlign.CENTER});
            const value = fixedLabel('sm-net-value', '888.8');
            const unit = fixedLabel('sm-net-unit', 'Kbps', Clutter.ActorAlign.START);
            grid.attach(arrow, 0, row, 1, 1);
            grid.attach(value.cell, 1, row, 1, 1);
            grid.attach(unit.cell, 2, row, 1, 1);
            return {arrow, value, unit};
        });
        this._box.add_child(net);

        this._divider = new St.Widget({style_class: 'sm-wdiv', y_align: Clutter.ActorAlign.CENTER});
        this._box.add_child(this._divider);
        this._stats = fixedBox('sm-stats', false, 12);
        this._cells = {};
        for (const [key, name, withTemp] of [['cpu', 'CPU', true], ['gpu', 'GPU', true], ['ram', 'RAM', false], ['disk', 'DISK', false]]) {
            // Label over value over bar; must stay vertical inside the taskbar.
            const cell = fixedBox('sm-cell', true, 1);
            cell.add_child(new St.Label({text: name, style_class: 'sm-cell-label'}));
            const row = fixedBox('sm-cell-row', false, 0);
            const value = fixedLabel('sm-cell-value', '100%', Clutter.ActorAlign.START);
            row.add_child(value.cell);
            const temp = withTemp ? fixedLabel('sm-cell-temp', '100°') : null;
            if (temp)
                row.add_child(temp.cell);
            cell.add_child(row);
            const bar = new ScaleBar('sm-scale-cell');
            cell.add_child(bar);
            this._stats.add_child(cell);
            this._cells[key] = {value: value.label, temp, bar};
        }
        this._box.add_child(this._stats);

        // Text colours follow the taskbar: light on a dark bar, dark on a light one.
        this.connect('style-changed', () => this._syncPanelTheme());

        this._setupMenu();
    }

    _syncPanelTheme() {
        const c = this.get_theme_node().get_foreground_color(); // the panel's text colour, not ours
        const darkText = 0.299 * c.red + 0.587 * c.green + 0.114 * c.blue < 128;
        if (darkText !== this._darkText) {
            this._darkText = darkText;
            this._box[darkText ? 'add_style_class_name' : 'remove_style_class_name']('sm-tb-light');
        }
    }

    // Called every tick: numbers snap, bars ease.
    update(animate = true) {
        const ext = this._ext, cfg = ext.config, sys = ext.sys;
        const dur = animate ? readingDuration(cfg.IntervalMs) : 0;
        const widest = widestSpeedNumber(cfg.Unit);
        [[this._lines[0], ext.net.UpBps], [this._lines[1], ext.net.DownBps]].forEach(([line, bps]) => {
            if (line.value.ghost.text !== widest)
                line.value.ghost.text = widest;
            [line.value.label.text, line.unit.label.text] = speedParts(bps, cfg.Unit);
            line.arrow[bps > ActiveBytesPerSec ? 'add_style_class_name' : 'remove_style_class_name']('sm-active');
        });

        const show = cfg.ShowSystem && sys !== null;
        this._stats.visible = this._divider.visible = show;
        if (!show)
            return;
        const main = sys.Gpus.find(g => g.kind !== 'intel') ?? sys.Gpus[0];
        const asleep = Boolean(main?.Asleep);
        const c = this._cells;
        c.cpu.value.text = `${Math.round(sys.CpuPct)}%`;
        c.gpu.value.text = sys.GpuPct === null ? '–' : asleep ? 'off' : `${Math.round(sys.GpuPct)}%`;
        c.gpu.value[asleep ? 'add_style_class_name' : 'remove_style_class_name']('sm-muted');
        c.ram.value.text = `${Math.round(sys.RamPct)}%`;
        c.disk.value.text = `${Math.round(sys.DiskPct)}%`;
        for (const [cell, t] of [[c.cpu, sys.CpuTemp], [c.gpu, asleep ? null : sys.GpuTemp]]) {
            cell.temp.cell.visible = cfg.ShowTemps;
            cell.temp.label.text = t === null ? '' : `${Math.round(t)}°`;
            setHeatClass(cell.temp.label, t);
        }
        for (const [cell, pct, off] of [[c.cpu, sys.CpuPct], [c.gpu, sys.GpuPct, asleep], [c.ram, sys.RamPct], [c.disk, sys.DiskPct]]) {
            cell.bar.opacity = cfg.ShowBars ? 255 : 0;
            cell.bar.setValue(pct, dur, off);
        }
    }

    // ---------------- menu ----------------

    _setupMenu() {
        const menu = this.menu;
        menu.actor.add_style_class_name('sm-menu-pointer');
        menu.box.add_style_class_name('sm-menu-box');
        this._view = new MenuView(this._ext);
        menu.box.add_child(this._view);
        this.syncTheme();

        // Our own motion: the menu grows out of the widget (scale .96 → 1,
        // 4 px rise, 200 ms) and leaves in 140 ms.
        const open = menu.open.bind(menu);
        const close = menu.close.bind(menu);
        const box = menu.box;
        const reset = () => {
            box.remove_all_transitions();
            box.opacity = 255;
            box.scale_x = box.scale_y = 1;
            box.translation_y = 0;
        };
        menu.open = () => {
            if (menu.isOpen)
                return;
            this._closing = false;
            reset();
            this._view.reset();
            this._view.syncSettings();
            this._view.update(false);
            open(BoxPointer.PopupAnimation.NONE);
            this.add_style_pseudo_class('checked');
            if (!animationsEnabled())
                return;
            box.opacity = 0;
            this._openLaterId ||= later(() => {
                this._openLaterId = 0;
                if (!menu.isOpen || this._closing)
                    return;
                // Grow from the point under the widget, not from the menu's centre.
                const above = menu._boxPointer.arrowSide === St.Side.BOTTOM;
                const [wx] = this.get_transformed_position();
                let px = (wx + this.width / 2 - menu.actor.x) / (box.width || 1);
                if (!Number.isFinite(px))
                    px = 0.5;
                box.set_pivot_point(clamp(px, 0, 1), above ? 1 : 0);
                box.scale_x = box.scale_y = 0.96;
                box.translation_y = (above ? 4 : -4) * scaleFactor();
                box.ease({opacity: 255, scale_x: 1, scale_y: 1, translation_y: 0, duration: Motion.MenuIn, mode: Motion.Ease});
            });
        };
        menu.close = animate => {
            if (!menu.isOpen) {
                close(BoxPointer.PopupAnimation.NONE);
                return;
            }
            this.remove_style_pseudo_class('checked');
            if (this._destroying || this._closing || animate === BoxPointer.PopupAnimation.NONE || !animationsEnabled()) {
                this._closing = false;
                reset();
                close(BoxPointer.PopupAnimation.NONE);
                return;
            }
            this._closing = true;
            const above = menu._boxPointer.arrowSide === St.Side.BOTTOM;
            box.ease({
                opacity: 0,
                scale_x: 0.96,
                scale_y: 0.96,
                translation_y: (above ? 4 : -4) * scaleFactor(),
                duration: Motion.MenuOut,
                mode: Motion.Ease,
                onComplete: () => {
                    if (!this._closing || this._destroying)
                        return;
                    this._closing = false;
                    close(BoxPointer.PopupAnimation.NONE);
                    reset();
                },
            });
        };
        this.connect('destroy', () => {
            this._destroying = true;
            if (this._openLaterId)
                global.compositor.get_laters().remove(this._openLaterId);
            this._openLaterId = 0;
        });
    }

    syncTheme() {
        const light = this._ext.palette === Palette.light;
        this.menu.box[light ? 'add_style_class_name' : 'remove_style_class_name']('sm-light');
    }

    get view() {
        return this._view;
    }
}

// ------------------------------------------------------------------
// The extension: sampling, settings, the indicator and the overlay.
// Sampling keeps running on the lock screen (so today's totals stay
// right); only the widgets go away while locked.
// ------------------------------------------------------------------
export default class SpeedMeterExtension extends Extension {
    enable() {
        this.config = Settings.load();
        this.net = new NetMonitor();
        this.sys = new SystemMonitor();
        this.usage = DailyUsage.load();
        this.history = new History(History.lengthFor(this.config.IntervalMs));
        this._lastUsageSave = GLib.get_monotonic_time();

        this._interface = new Gio.Settings({schema_id: 'org.gnome.desktop.interface'});
        this._interface.connectObject('changed::color-scheme', () => this._syncTheme(), this);
        this.palette = this._schemePalette();

        this.net.sample();
        this.sys.sample();

        Main.sessionMode.connectObject('updated', () => this._syncIndicator(), this);
        global.connectObject('shutdown', () => this.usage.save(), this);
        this._syncIndicator();
        // Last, so a failure above doesn't leave a timer running on a half-enabled extension.
        this._startTimer();
    }

    disable() {
        this._stopTimer();
        for (const id of [this._rebuildId, this._opacitySaveId]) {
            if (id)
                GLib.source_remove(id);
        }
        this._rebuildId = this._opacitySaveId = 0;
        Main.sessionMode.disconnectObject(this);
        global.disconnectObject(this);
        this._interface.disconnectObject(this);
        this._interface = null;

        this._destroyIndicator();
        this._overlay?.destroy();
        this._overlay = null;

        this.usage.save();
        this.config.save();
        this.sys.destroy();
        this.config = this.net = this.sys = this.usage = this.history = null;
    }

    // ---------------- theme ----------------

    _schemePalette() {
        return this._interface.get_string('color-scheme') === 'prefer-dark' ? Palette.dark : Palette.light;
    }

    _syncTheme() {
        this.palette = this._schemePalette();
        this._indicator?.syncTheme();
        this._overlay?.[this.palette === Palette.light ? 'add_style_class_name' : 'remove_style_class_name']('sm-light');
        if (this._indicator?.menu.isOpen)
            this._indicator.view.update(false);
    }

    // ---------------- widgets ----------------

    _syncIndicator() {
        const show = !Main.sessionMode.isLocked;
        if (show && !this._indicator) {
            this._indicator = new MeterIndicator(this);
            const box = {[Placement.Left]: 'left', [Placement.Center]: 'center'}[this.config.Placement] ?? 'right';
            // Right: before the other status icons. Center: just after the clock. Left: at the end.
            const position = {left: -1, center: 1, right: 0}[box];
            Main.panel.addToStatusArea(this.uuid, this._indicator, position, box);
            this._indicator.update(false);
        } else if (!show && this._indicator) {
            this._destroyIndicator();
        }
        this._syncOverlay();
    }

    _destroyIndicator() {
        this._indicator?.destroy();
        this._indicator = null;
    }

    _syncOverlay() {
        const show = !Main.sessionMode.isLocked && this.config.ShowOverlay;
        if (show && !this._overlay) {
            this._overlay = new StatsOverlay(this);
            if (this.palette === Palette.light)
                this._overlay.add_style_class_name('sm-light');
            this._overlay.connect('destroy', o => {
                if (this._overlay === o)
                    this._overlay = null;
            });
        } else if (!show && this._overlay) {
            const o = this._overlay;
            this._overlay = null;
            if (Main.sessionMode.isLocked)
                o.destroy();
            else
                o.dismiss();
        }
    }

    // Free space changes slowly; look it up at most every 5 s.
    diskSpace() {
        const now = GLib.get_monotonic_time();
        if (!this._space || now - this._spaceTime > 5 * GLib.USEC_PER_SEC) {
            this._space = diskSpace('/');
            this._spaceTime = now;
        }
        return this._space;
    }

    // ---------------- sampling ----------------

    _startTimer() {
        this._timerId = GLib.timeout_add(GLib.PRIORITY_DEFAULT, this.config.IntervalMs, () => {
            // An exception here would make GJS drop the source and freeze the
            // widget for good; log it (not every tick) and keep going.
            try {
                this._onTick();
            } catch (e) {
                const now = GLib.get_monotonic_time();
                if (!this._lastTickError || now - this._lastTickError >= 60 * GLib.USEC_PER_SEC) {
                    this._lastTickError = now;
                    console.error(`${AppInfo.Name}: update failed: ${e}\n${e?.stack ?? ''}`);
                }
            }
            return GLib.SOURCE_CONTINUE;
        });
    }

    _stopTimer() {
        if (this._timerId) {
            GLib.source_remove(this._timerId);
            this._timerId = 0;
        }
    }

    _onTick() {
        this.net.sample();
        this.sys.sample();
        this.usage.add(this.net.LastDownBytes, this.net.LastUpBytes);
        const main = this.sys.Gpus.find(g => g.kind !== 'intel') ?? this.sys.Gpus[0];
        const awake = main && !main.Asleep;
        this.history.push({
            Down: this.net.DownBps,
            Up: this.net.UpBps,
            CpuTemp: this.sys.CpuTemp,
            GpuTemp: awake ? main.Temp : null,
            Cpu: this.sys.CpuPct,
            Gpu: awake ? main.Pct : null,
            Ram: this.sys.RamPct,
            Disk: this.sys.DiskPct,
        });

        this._indicator?.update();
        this._overlay?.update();
        if (this._indicator?.menu.isOpen)
            this._indicator.view.update();

        const now = GLib.get_monotonic_time();
        if (now - this._lastUsageSave >= 30 * GLib.USEC_PER_SEC) {
            this.usage.save();
            this._lastUsageSave = now;
        }
    }

    // ---------------- settings (from the menu and the overlay) ----------------

    _changed() {
        this.config.save();
        this._indicator?.update(false);
        this._overlay?.update(false);
        if (this._indicator?.menu.isOpen) {
            this._indicator.view.syncSettings();
            this._indicator.view.update(false);
        }
    }

    setUnit(unit) {
        this.config.Unit = unit;
        this._changed();
    }

    // Which graph the menu shows.
    setGraph(kind) {
        if (this.config.MenuGraph === kind)
            return;
        this.config.MenuGraph = kind;
        this.config.save();
        if (this._indicator?.menu.isOpen)
            this._indicator.view.update(true);
    }

    setInterval(ms) {
        this.config.IntervalMs = Settings.clampInterval(ms);
        // Keep the chart and heat ribbon at one minute of readings.
        this.history.resize(History.lengthFor(this.config.IntervalMs));
        this._stopTimer();
        this._startTimer();
        this._changed();
    }

    setShowSystem(on) {
        this.config.ShowSystem = on;
        this._syncOverlay();
        this._changed();
    }

    // ShowTemps / ShowBars / ShowOverlay
    setOption(name, on) {
        this.config[name] = on;
        this._syncOverlay();
        this._changed();
    }

    setOverlayMini(on) {
        if (this.config.OverlayMini === on)
            return;
        this.config.OverlayMini = on;
        this._overlay?.setMini(on);
        this._changed();
    }

    // Applied live; written to disk once it settles.
    setOverlayOpacity(fraction) {
        this.config.OverlayOpacity = clamp(fraction, OverlayLimits.MinOpacity, 1);
        this._overlay?.setOpacity();
        if (this._indicator?.menu.isOpen)
            this._indicator.view.syncSettings();
        if (this._opacitySaveId)
            GLib.source_remove(this._opacitySaveId);
        this._opacitySaveId = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 500, () => {
            this._opacitySaveId = 0;
            this.config.save();
            return GLib.SOURCE_REMOVE;
        });
    }

    saveOverlayPosition(x, y) {
        this.config.OverlayX = Math.round(x);
        this.config.OverlayY = Math.round(y);
        this.config.save();
    }

    saveOverlayScale(scale) {
        this.config.OverlayScale = scale;
        this.config.save();
    }

    setPlacement(placement) {
        if (this.config.Placement === placement)
            return;
        this.config.Placement = placement;
        this.config.save();
        // Re-add the widget once its menu has closed.
        this._indicator?.menu.close(BoxPointer.PopupAnimation.NONE);
        this._rebuildId ||= GLib.idle_add(GLib.PRIORITY_DEFAULT_IDLE, () => {
            this._rebuildId = 0;
            this._destroyIndicator();
            this._syncIndicator();
            return GLib.SOURCE_REMOVE;
        });
    }
}
