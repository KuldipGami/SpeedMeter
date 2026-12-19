// The floating overlay: CPU / GPU / RAM / disk in a small box above all
// windows. It behaves like an object: drag it (it rubber-bands at the
// screen edges), throw it, pull its bottom-right corner to resize it, fold
// it into a miniature that opens while hovered. The button sits in the
// corner nearest the screen corner, so the miniature always unfolds into the
// screen and never jumps away from the pointer.
import Clutter from 'gi://Clutter';
import GLib from 'gi://GLib';
import GObject from 'gi://GObject';
import Meta from 'gi://Meta';
import Mtk from 'gi://Mtk';
import St from 'gi://St';

import * as Main from 'resource:///org/gnome/shell/ui/main.js';

import {OverlayLimits} from './meter.js';
import {
    Glyph, MiniBar, Motion, ScaleBar, Spring, SpringLoop,
    band, clamp, project, readingDuration, scaleFactor, setHeatClass,
} from './widgets.js';

const Margin = 8; // from the screen edges
const BaseFontPx = 13;
const Expand = {response: 0.30, damping: 0.86};
const Collapse = {response: 0.26, damping: 1};
const Labels = {cpu: 'CPU', gpu: 'GPU', ram: 'RAM', disk: 'DISK'};

function setCursor(name) {
    const cursor = {
        move: Meta.Cursor.MOVE_OR_RESIZE_WINDOW ?? Meta.Cursor.MOVE,
        resize: Meta.Cursor.SE_RESIZE,
        scrub: Meta.Cursor.EAST_RESIZE ?? Meta.Cursor.E_RESIZE,
        default: Meta.Cursor.DEFAULT,
    }[name];
    if (cursor !== undefined)
        global.display.set_cursor(cursor);
}

function actorBox(x, y, w, h) {
    return Clutter.ActorBox.new(Math.round(x), Math.round(y), Math.round(x + w), Math.round(y + h));
}

export class StatsOverlay extends St.Widget {
    static {
        GObject.registerClass(this);
    }

    constructor(ext) {
        super({style_class: 'sm-ov', reactive: true, track_hover: true, clip_to_allocation: true});
        this._ext = ext;
        this._h = 'r'; // corner the button lives in: r / l
        this._v = 't'; // t / b
        this._F = {w: 1, h: 1}; // full view size
        this._M = {w: 1, h: 1}; // miniature size
        this._busiest = 'cpu';
        this._cursor = 'default';

        this._buildFull();
        this._buildMini();
        this._button = new St.Button({style_class: 'sm-ov-btn', child: new Glyph('shrink', 'sm-ov-btn-glyph'), can_focus: false});
        this._button.connect('clicked', () => ext.setOverlayMini(!ext.config.OverlayMini));
        this.add_child(this._button);
        this._grip = new St.Widget({style_class: 'sm-ov-grip', reactive: true, track_hover: true, layout_manager: new Clutter.BinLayout()});
        this._grip.add_child(new Glyph('grip', 'sm-ov-grip-glyph'));
        this.add_child(this._grip);

        const cfg = ext.config;
        this._fx = new Spring(0, 0.05);
        this._fy = new Spring(0, 0.05);
        this._s = new Spring(clamp(cfg.OverlayScale, OverlayLimits.MinScale, OverlayLimits.MaxScale), 0.0005);
        this._p = new Spring(cfg.OverlayMini ? 0 : 1, 0.001); // 0 miniature, 1 full
        this._loop = new SpringLoop(this, [this._fx, this._fy, this._s, this._p], () => this._frame());

        this.connect('notify::hover', () => this._onHover());
        this._grip.connect('notify::hover', () => this._syncCursor());
        this._opButton.connect('notify::hover', () => this._syncCursor());
        this._close.connect('notify::hover', () => this._syncCursor());
        this._button.connect('notify::hover', () => this._syncCursor());
        this.connect('button-press-event', (a, e) => this._onPress(e));
        this.connect('motion-event', (a, e) => this._onMotion(e));
        this.connect('button-release-event', (a, e) => this._onRelease(e));
        this.connect('scroll-event', (a, e) => this._onScroll(e));
        this._grip.connect('button-press-event', (a, e) => this._onGripPress(e));
        this._grip.connect('motion-event', (a, e) => this._onGripMotion(e));
        this._grip.connect('button-release-event', (a, e) => this._onGripRelease(e));
        this._opButton.connect('button-press-event', (a, e) => this._onScrubPress(e));
        this._opButton.connect('motion-event', (a, e) => this._onScrubMotion(e));
        this._opButton.connect('button-release-event', () => this._endGrab());
        this.connect('destroy', () => this._onDestroy());
        this.connect('style-changed', () => this._remeasure());

        Main.layoutManager.addTopChrome(this, {affectsInputRegion: true, trackFullscreen: false});
        Main.layoutManager.connectObject('monitors-changed', () => this._settle(this._fx.Value, this._fy.Value, true), this);

        this._applyScale(this._s.Value);
        this._button.child.glyph = cfg.OverlayMini ? 'grow' : 'shrink';
        this.update(false);

        // Where it was, or the top-right corner of the main screen the first time.
        if (cfg.OverlayX >= 0 && cfg.OverlayY >= 0) {
            this._settle(cfg.OverlayX, cfg.OverlayY, true);
        } else {
            const wa = Main.layoutManager.getWorkAreaForMonitor(Main.layoutManager.primaryIndex);
            this._settle(wa.x + wa.width - this._F.w - 24 * scaleFactor(), wa.y + 24 * scaleFactor(), true);
        }
        this._syncOpacity(false);

        // Arrive: fade and grow from its corner.
        this.opacity = 0;
        this.scale_x = this.scale_y = 0.96;
        this.ease({scale_x: 1, scale_y: 1, duration: 220, mode: Motion.Ease});
        this._syncOpacity(true, 220);
    }

    // ---------------- views ----------------

    _buildFull() {
        this._full = new St.BoxLayout({style_class: 'sm-ov-full', vertical: true});
        this._head = new St.BoxLayout({style_class: 'sm-ov-head'});
        this._head.add_child(new St.Label({text: 'System', style_class: 'sm-ov-title', y_align: Clutter.ActorAlign.CENTER}));
        this._head.add_child(new St.Widget({x_expand: true}));
        this._opButton = new St.Button({style_class: 'sm-ov-op', reactive: true, track_hover: true, can_focus: false, y_align: Clutter.ActorAlign.CENTER});
        this._opLabel = new St.Label({style_class: 'sm-ov-op-label'});
        this._opButton.set_child(this._opLabel);
        this._head.add_child(this._opButton);
        // Turns the overlay off (the same as its switch in the menu).
        this._close = new St.Button({
            style_class: 'sm-ov-close',
            child: new Glyph('close', 'sm-ov-btn-glyph'),
            can_focus: false,
            accessible_name: 'Hide overlay',
            y_align: Clutter.ActorAlign.CENTER,
        });
        this._close.connect('clicked', () => this._ext.setOption('ShowOverlay', false));
        this._head.add_child(this._close);
        this._full.add_child(this._head);

        this._rowsBox = new St.BoxLayout({style_class: 'sm-ov-rows', vertical: true});
        this._rows = {};
        for (const key of ['cpu', 'gpu', 'ram', 'disk']) {
            const row = new St.BoxLayout({style_class: 'sm-ov-row', vertical: true});
            const line = new St.BoxLayout({style_class: 'sm-ov-line'});
            line.add_child(new St.Label({text: Labels[key], style_class: 'sm-ov-key', y_align: Clutter.ActorAlign.CENTER}));
            const value = new St.Label({style_class: 'sm-ov-value', x_expand: true, x_align: Clutter.ActorAlign.END, y_align: Clutter.ActorAlign.CENTER});
            const extra = new St.Label({style_class: 'sm-ov-extra', x_align: Clutter.ActorAlign.END, y_align: Clutter.ActorAlign.CENTER});
            line.add_child(value);
            line.add_child(extra);
            row.add_child(line);
            const bar = new ScaleBar('sm-scale-ov');
            row.add_child(bar);
            this._rowsBox.add_child(row);
            this._rows[key] = {value, extra, bar};
        }
        this._full.add_child(this._rowsBox);
        this.add_child(this._full);
    }

    _buildMini() {
        this._mini = new St.BoxLayout({style_class: 'sm-ov-mini'});
        const bars = new St.BoxLayout({style_class: 'sm-ov-minibars', y_align: Clutter.ActorAlign.CENTER});
        this._miniBars = {};
        for (const key of ['cpu', 'gpu', 'ram', 'disk']) {
            this._miniBars[key] = new MiniBar();
            bars.add_child(this._miniBars[key]);
        }
        this._mini.add_child(bars);
        this._miniName = new St.Label({style_class: 'sm-ov-mini-name', y_align: Clutter.ActorAlign.CENTER});
        this._miniValue = new St.Label({style_class: 'sm-ov-mini-value', y_align: Clutter.ActorAlign.CENTER});
        this._miniTemp = new St.Label({style_class: 'sm-ov-mini-temp', y_align: Clutter.ActorAlign.CENTER});
        for (const a of [this._miniName, this._miniValue, this._miniTemp])
            this._mini.add_child(a);
        this.add_child(this._mini);
    }

    // ---------------- readings ----------------

    update(animate = true) {
        const ext = this._ext, sys = ext.sys, cfg = ext.config;
        if (!sys)
            return;
        const dur = animate ? readingDuration(cfg.IntervalMs) : 0;
        const main = sys.Gpus.find(g => g.kind !== 'intel') ?? sys.Gpus[0];
        const asleep = Boolean(main?.Asleep);
        const r = this._rows;

        r.cpu.value.text = `${Math.round(sys.CpuPct)}%`;
        r.cpu.extra.text = sys.CpuTemp === null ? '' : `${Math.round(sys.CpuTemp)}°C`;
        setHeatClass(r.cpu.extra, sys.CpuTemp);
        r.cpu.bar.setValue(sys.CpuPct, dur);

        r.gpu.value.text = sys.GpuPct === null ? '–' : asleep ? 'asleep' : `${Math.round(sys.GpuPct)}%`;
        r.gpu.value[asleep ? 'add_style_class_name' : 'remove_style_class_name']('sm-ov-muted');
        r.gpu.extra.text = asleep || sys.GpuTemp === null ? '' : `${Math.round(sys.GpuTemp)}°C`;
        setHeatClass(r.gpu.extra, sys.GpuTemp);
        r.gpu.bar.setValue(sys.GpuPct, dur, asleep);

        r.ram.value.text = `${Math.round(sys.RamPct)}%`;
        r.ram.extra.text = `${(sys.RamUsed / 1024 ** 3).toFixed(1)} GB`;
        r.ram.bar.setValue(sys.RamPct, dur);

        const space = ext.diskSpace();
        r.disk.value.text = `${Math.round(sys.DiskPct)}%`;
        r.disk.extra.text = space ? `${Math.round(space.Free / 1024 ** 3)} GB` : '';
        r.disk.bar.setValue(sys.DiskPct, dur);

        for (const key of ['cpu', 'gpu']) {
            r[key].extra.opacity = cfg.ShowTemps ? 255 : 0;
        }
        for (const key of Object.keys(r))
            r[key].bar.visible = cfg.ShowBars;

        // Miniature: four bars and the busiest metric. A challenger must lead
        // by 12 points, so the readout doesn't flicker between near-equal ones.
        const usage = {cpu: sys.CpuPct, gpu: asleep || sys.GpuPct === null ? -1 : sys.GpuPct, ram: sys.RamPct, disk: sys.DiskPct};
        if (usage[this._busiest] < 0)
            this._busiest = 'cpu';
        for (const k of Object.keys(usage)) {
            if (usage[k] > usage[this._busiest] + 12)
                this._busiest = k;
        }
        for (const k of Object.keys(usage))
            this._miniBars[k].setValue(Math.max(usage[k], 0), dur);
        this._miniName.text = Labels[this._busiest];
        this._miniValue.text = `${Math.round(Math.max(usage[this._busiest], 0))}%`;
        const temp = this._busiest === 'cpu' ? sys.CpuTemp : this._busiest === 'gpu' ? sys.GpuTemp : null;
        this._miniTemp.text = temp === null || !cfg.ShowTemps ? '' : `${Math.round(temp)}°`;
        this._miniTemp.visible = this._miniTemp.text !== '';
        setHeatClass(this._miniTemp, temp);

        this._opLabel.text = `◐ ${Math.round(cfg.OverlayOpacity * 100)}%`;
        this._remeasure();
    }

    // ---------------- geometry ----------------

    _em() {
        return BaseFontPx * this._s.Value * scaleFactor();
    }

    _applyScale(scale) {
        this._appliedScale = scale;
        this.set_style(`font-size: ${(BaseFontPx * scale).toFixed(2)}px;`);
        this._remeasure();
    }

    _remeasure() {
        const size = a => {
            const [, w] = a.get_preferred_width(-1);
            const [, h] = a.get_preferred_height(w);
            return {w, h};
        };
        const F = size(this._full), M = size(this._mini);
        const changed = F.w !== this._F.w || F.h !== this._F.h || M.w !== this._M.w || M.h !== this._M.h;
        this._F = F;
        this._M = M;
        // Content grew or shrank (readings, fonts, theme): resize to fit.
        if (changed && this._fx)
            this._frame();
    }

    _workArea(x, y) {
        const rect = new Mtk.Rectangle({x: Math.round(x), y: Math.round(y), width: Math.round(this._F.w), height: Math.round(this._F.h)});
        let index = global.display.get_monitor_index_for_rect(rect);
        if (!Main.layoutManager.monitors[index])
            index = Main.layoutManager.primaryIndex;
        return Main.layoutManager.getWorkAreaForMonitor(index);
    }

    _bounds(x, y) {
        const wa = this._workArea(x, y), m = Margin * scaleFactor();
        return {x0: wa.x + m, y0: wa.y + m, x1: wa.x + wa.width - m - this._F.w, y1: wa.y + wa.height - m - this._F.h};
    }

    // Puts the full-view rectangle at x, y (kept on screen) without motion.
    _settle(x, y, updateCorner) {
        const b = this._bounds(x, y);
        this._fx.set(clamp(x, b.x0, Math.max(b.x0, b.x1)));
        this._fy.set(clamp(y, b.y0, Math.max(b.y0, b.y1)));
        if (updateCorner)
            this._updateCorner(this._fx.Value, this._fy.Value);
        this._frame();
    }

    _frame() {
        if (this._s.Value !== this._appliedScale)
            this._applyScale(this._s.Value);
        const P = clamp(this._p.Value, 0, 1.04), Pc = clamp(this._p.Value, 0, 1);
        const F = this._F, M = this._M;
        const w = M.w + (F.w - M.w) * P, h = M.h + (F.h - M.h) * P;
        const ax = this._h === 'r' ? this._fx.Value + F.w : this._fx.Value;
        const ay = this._v === 'b' ? this._fy.Value + F.h : this._fy.Value;
        this.set_position(Math.round(this._h === 'r' ? ax - w : ax), Math.round(this._v === 'b' ? ay - h : ay));
        this.set_size(Math.round(w), Math.round(h));
        this.set_pivot_point(this._h === 'r' ? 1 : 0, this._v === 'b' ? 1 : 0);

        // The miniature leaves early and the full view arrives late, so the
        // two never read as a double image.
        this._mini.opacity = Math.round(255 * clamp(1 - Pc / 0.4, 0, 1));
        this._full.opacity = Math.round(255 * clamp((Pc - 0.35) / 0.55, 0, 1));
        this._mini.visible = Pc <= 0.45;
        this._full.visible = Pc >= 0.3;
        const open = Pc >= 0.98;
        this._grip.visible = open;
        this._grip.opacity = this.hover || this._grab === 'resize' ? 255 : 0;
    }

    vfunc_allocate(box) {
        this.set_allocation(box);
        const w = box.get_width(), h = box.get_height(), em = this._em();
        const F = this._F, M = this._M;
        const right = this._h === 'r', bottom = this._v === 'b';
        this._full.allocate(actorBox(right ? w - F.w : 0, bottom ? h - F.h : 0, F.w, F.h));
        this._mini.allocate(actorBox(right ? w - M.w : 0, bottom ? h - M.h : 0, M.w, M.h));

        const bs = 1.7 * em;
        const inset = right && bottom ? 1.55 * em : 0.3 * em;
        const bx = right ? w - bs - inset : 0.3 * em;
        const by = bottom ? h - bs - 0.25 * em : 0.25 * em;
        this._button.allocate(actorBox(bx, by, bs, bs));
        const gs = 1.4 * em;
        this._grip.allocate(actorBox(w - gs, h - gs, gs, gs));
    }

    // The button faces the nearest screen corner; the header follows it.
    _updateCorner(x, y) {
        if (this._p.Value < 0.98 && this._p.Target < 1)
            return;
        const wa = this._workArea(x, y);
        const h = x + this._F.w / 2 > wa.x + wa.width / 2 ? 'r' : 'l';
        const v = y + this._F.h / 2 > wa.y + wa.height / 2 ? 'b' : 't';
        if (h === this._h && v === this._v)
            return;
        this._h = h;
        this._v = v;
        for (const c of ['h-r', 'h-l', 'v-t', 'v-b'])
            this.remove_style_class_name(`sm-ov-${c}`);
        this.add_style_class_name(`sm-ov-h-${h}`);
        this.add_style_class_name(`sm-ov-v-${v}`);
        // Header at the edge the button is on.
        if (v === 'b')
            this._full.set_child_above_sibling(this._head, this._rowsBox);
        else
            this._full.set_child_below_sibling(this._head, this._rowsBox);
        this._remeasure();
        this.queue_relayout();
        if (Motion.Travel && this.mapped) {
            this._full.opacity = 120;
            this._full.ease({opacity: 255, duration: 240, mode: Motion.Travel});
        }
    }

    // ---------------- miniature ----------------

    setMini(on) {
        this._button.child.glyph = on ? 'grow' : 'shrink';
        if (on) {
            // The pointer is on the button, which stays put: fold now and
            // don't reopen until the pointer has left once.
            if (this.hover)
                this._holdClosed = true;
            this._p.to(0, Collapse);
        } else {
            this._p.to(1, Expand);
        }
        this._loop.kick();
    }

    _onHover() {
        this._syncOpacity(true);
        this._syncCursor();
        this._frame();
        if (this._leaveId) {
            GLib.source_remove(this._leaveId);
            this._leaveId = 0;
        }
        const mini = this._ext.config.OverlayMini;
        if (this.hover) {
            if (mini && !this._holdClosed) {
                this._p.to(1, Expand);
                this._loop.kick();
            }
            return;
        }
        if (this._grab)
            return;
        this._holdClosed = false;
        // A short grace period, so crossing a gap doesn't fold it away.
        this._leaveId = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 140, () => {
            this._leaveId = 0;
            if (this._ext.config.OverlayMini && !this.hover && !this._grab) {
                this._p.to(0, Collapse);
                this._loop.kick();
            }
            return GLib.SOURCE_REMOVE;
        });
    }

    // Fully opaque while you're touching it, the chosen opacity otherwise.
    _syncOpacity(animate, duration = Motion.Hover) {
        const busy = this.hover || this._grab;
        const target = busy ? 255 : Math.round(255 * this._ext.config.OverlayOpacity);
        if (animate)
            this.ease({opacity: target, duration, mode: Motion.Ease});
        else
            this.opacity = target;
    }

    setOpacity() {
        this._opLabel.text = `◐ ${Math.round(this._ext.config.OverlayOpacity * 100)}%`;
        this._syncOpacity(true);
    }

    _syncCursor() {
        let cursor = 'default';
        if (this._grab === 'resize' || (this._grip.hover && this._grip.visible))
            cursor = 'resize';
        else if (this._grab === 'scrub' || this._opButton.hover)
            cursor = 'scrub';
        else if (this._grab === 'move' || (this.hover && !this._button.hover && !this._close.hover))
            cursor = 'move';
        if (cursor !== this._cursor) {
            this._cursor = cursor;
            setCursor(cursor);
        }
    }

    // ---------------- drag and throw ----------------

    _startGrab(kind, actor) {
        this._grabHandle = global.stage.grab(actor);
        this._grab = kind;
        this._syncCursor();
        this._syncOpacity(true);
    }

    _endGrab() {
        if (!this._grab)
            return;
        this._grabHandle?.dismiss();
        this._grabHandle = null;
        this._grab = null;
        this._syncCursor();
        this._syncOpacity(true);
        if (!this.hover)
            this._onHover();
    }

    _onPress(event) {
        if (event.get_button() !== Clutter.BUTTON_PRIMARY || this._grab)
            return Clutter.EVENT_PROPAGATE;
        const [x, y] = event.get_coords();
        // Catch it mid-flight.
        this._fx.set(this._fx.Value);
        this._fy.set(this._fy.Value);
        this._drag = {sx: x, sy: y, fx: this._fx.Value, fy: this._fy.Value, moved: false, hist: [[GLib.get_monotonic_time(), x, y]]};
        this._startGrab('move', this);
        return Clutter.EVENT_STOP;
    }

    _onMotion(event) {
        if (this._grab !== 'move' || !this._drag)
            return Clutter.EVENT_PROPAGATE;
        const d = this._drag;
        const [x, y] = event.get_coords();
        if (!d.moved && Math.hypot(x - d.sx, y - d.sy) < 3 * scaleFactor())
            return Clutter.EVENT_STOP;
        d.moved = true;
        const b = this._bounds(d.fx + x - d.sx, d.fy + y - d.sy);
        const dim = 160 * scaleFactor();
        this._fx.set(band(d.fx + x - d.sx, b.x0, b.x1, dim));
        this._fy.set(band(d.fy + y - d.sy, b.y0, b.y1, dim));
        d.hist.push([GLib.get_monotonic_time(), x, y]);
        if (d.hist.length > 8)
            d.hist.shift();
        this._frame();
        return Clutter.EVENT_STOP;
    }

    _onRelease(event) {
        if (this._grab !== 'move' || event.get_button() !== Clutter.BUTTON_PRIMARY)
            return Clutter.EVENT_PROPAGATE;
        const d = this._drag;
        this._drag = null;
        this._endGrab();
        if (!d?.moved)
            return Clutter.EVENT_STOP;

        // Velocity over the last 100 ms, projected to where it would come to rest.
        const now = GLib.get_monotonic_time();
        const recent = d.hist.filter(([t]) => now - t < 100000);
        let vx = 0, vy = 0;
        if (recent.length > 1) {
            const [t0, x0, y0] = recent[0], [t1, x1, y1] = recent[recent.length - 1];
            const dt = Math.max(16000, t1 - t0) / 1e6;
            vx = clamp((x1 - x0) / dt, -5000, 5000);
            vy = clamp((y1 - y0) / dt, -5000, 5000);
        }
        const px = this._fx.Value + project(vx), py = this._fy.Value + project(vy);
        const b = this._bounds(px, py);
        const tx = clamp(px, b.x0, Math.max(b.x0, b.x1)), ty = clamp(py, b.y0, Math.max(b.y0, b.y1));
        this._fx.to(tx, {response: 0.42, damping: px !== tx ? 0.8 : 1, velocity: vx});
        this._fy.to(ty, {response: 0.42, damping: py !== ty ? 0.8 : 1, velocity: vy});
        this._loop.kick();
        this._updateCorner(tx, ty);
        this._ext.saveOverlayPosition(tx, ty);
        return Clutter.EVENT_STOP;
    }

    // ---------------- resize from the corner ----------------

    _onGripPress(event) {
        if (event.get_button() !== Clutter.BUTTON_PRIMARY || this._grab)
            return Clutter.EVENT_PROPAGATE;
        const [x, y] = event.get_coords();
        this._s.set(this._s.Value);
        this._resize = {sx: x, sy: y, s0: this._s.Value, F0: {...this._F}, fx: this._fx.Value, fy: this._fy.Value};
        this._startGrab('resize', this._grip);
        return Clutter.EVENT_STOP;
    }

    // Largest scale that still fits on screen from the current top-left.
    _maxScale(r) {
        const wa = this._workArea(r.fx, r.fy), m = Margin * scaleFactor();
        const fit = Math.min((wa.x + wa.width - m - r.fx) / r.F0.w, (wa.y + wa.height - m - r.fy) / r.F0.h);
        return Math.max(OverlayLimits.MinScale, Math.min(OverlayLimits.MaxScale, r.s0 * fit));
    }

    _onGripMotion(event) {
        if (this._grab !== 'resize' || !this._resize)
            return Clutter.EVENT_PROPAGATE;
        const r = this._resize;
        const [x, y] = event.get_coords();
        const raw = r.s0 * (((r.F0.w + x - r.sx) / r.F0.w) + ((r.F0.h + y - r.sy) / r.F0.h)) / 2;
        this._s.set(band(raw, OverlayLimits.MinScale, this._maxScale(r), 0.5));
        this._fx.set(r.fx);
        this._fy.set(r.fy);
        this._frame();
        return Clutter.EVENT_STOP;
    }

    _onGripRelease(event) {
        if (this._grab !== 'resize' || event.get_button() !== Clutter.BUTTON_PRIMARY)
            return Clutter.EVENT_PROPAGATE;
        const r = this._resize;
        this._resize = null;
        const target = clamp(this._s.Value, OverlayLimits.MinScale, this._maxScale(r));
        this._s.to(target, {response: 0.3, damping: 1});
        this._loop.kick();
        this._endGrab();
        this._ext.saveOverlayScale(target);
        // A quick second resize must not leave the first timeout running untracked.
        if (this._settleId)
            GLib.source_remove(this._settleId);
        this._settleId = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 360, () => {
            this._settleId = 0;
            this._remeasure();
            this._updateCorner(this._fx.Value, this._fy.Value);
            return GLib.SOURCE_REMOVE;
        });
        return Clutter.EVENT_STOP;
    }

    // ---------------- opacity: drag sideways or scroll on "◐ 85%" ----------------

    _onScrubPress(event) {
        if (event.get_button() !== Clutter.BUTTON_PRIMARY || this._grab)
            return Clutter.EVENT_PROPAGATE;
        const [x] = event.get_coords();
        this._scrub = {x, o: this._ext.config.OverlayOpacity};
        this._startGrab('scrub', this._opButton);
        return Clutter.EVENT_STOP;
    }

    _onScrubMotion(event) {
        if (this._grab !== 'scrub' || !this._scrub)
            return Clutter.EVENT_PROPAGATE;
        const [x] = event.get_coords();
        const percent = this._scrub.o * 100 + (x - this._scrub.x) / scaleFactor() / 1.5;
        this._ext.setOverlayOpacity(clamp(Math.round(percent), 20, 100) / 100);
        return Clutter.EVENT_STOP;
    }

    _onScroll(event) {
        const dir = event.get_scroll_direction();
        let delta = 0;
        if (dir === Clutter.ScrollDirection.UP)
            delta = 0.05;
        else if (dir === Clutter.ScrollDirection.DOWN)
            delta = -0.05;
        if (!delta)
            return Clutter.EVENT_PROPAGATE;
        this._ext.setOverlayOpacity(clamp(this._ext.config.OverlayOpacity + delta, 0.2, 1));
        return Clutter.EVENT_STOP;
    }

    // ---------------- leaving ----------------

    // Fade and shrink toward its corner, then go.
    dismiss() {
        if (this._dismissing)
            return;
        this._dismissing = true;
        this._endGrab();
        this.reactive = false;
        this.ease({
            opacity: 0,
            scale_x: 0.96,
            scale_y: 0.96,
            duration: 150,
            mode: Motion.Ease,
            onComplete: () => this.destroy(),
        });
    }

    _onDestroy() {
        this._endGrab();
        this._loop.destroy();
        for (const id of [this._leaveId, this._settleId]) {
            if (id)
                GLib.source_remove(id);
        }
        this._leaveId = this._settleId = 0;
        if (this._cursor !== 'default')
            setCursor('default');
    }
}
