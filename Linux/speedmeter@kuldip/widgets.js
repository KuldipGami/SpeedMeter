// SpeedMeter's building blocks: motion constants, springs, colours for
// drawing, and the controls and charts the taskbar widget, menu and overlay
// are made of. Everything is plain St/Clutter, styled by stylesheet.css.
import Clutter from 'gi://Clutter';
import GLib from 'gi://GLib';
import GObject from 'gi://GObject';
import Meta from 'gi://Meta';
import St from 'gi://St';

import {heatLevel} from './meter.js';

// ------------------------------------------------------------------
// Motion: one curve for things that respond, one for things that travel
// ------------------------------------------------------------------
export const Motion = {
    Ease: Clutter.AnimationMode.EASE_OUT_QUINT, // ≈ cubic-bezier(.23, 1, .32, 1)
    Travel: Clutter.AnimationMode.EASE_IN_OUT_QUART, // ≈ cubic-bezier(.77, 0, .175, 1)
    Press: 100,
    Hover: 150,
    MenuIn: 200,
    MenuOut: 140,
    Switch: 180,
    Segment: 220,
    Sub: 200,
    Bar: 240,
};

export function animationsEnabled() {
    return St.Settings.get().enable_animations;
}

export function scaleFactor() {
    return St.ThemeContext.get_for_stage(global.stage).scale_factor;
}

// Runs fn once just before the next redraw (safe to change layout there).
export function later(fn) {
    return global.compositor.get_laters().add(Meta.LaterType.BEFORE_REDRAW, () => {
        fn();
        return GLib.SOURCE_REMOVE;
    });
}

function box(x, y, w, h) {
    return Clutter.ActorBox.new(Math.round(x), Math.round(y), Math.round(x + w), Math.round(y + h));
}

// Content box (inside padding and border) for an allocation.
function contentBox(widget, alloc) {
    return widget.get_theme_node().get_content_box(alloc);
}

// A child stretched across the content box, vertically centred at its own height.
function allocateBar(child, c) {
    const [, h] = child.get_preferred_height(c.get_width());
    const y = c.y1 + (c.get_height() - h) / 2;
    child.allocate(box(c.x1, y, c.get_width(), h));
}

// A child at the left edge of the content box, at its own width.
function allocateAtStart(child, c, fullHeight = true) {
    const [, w] = child.get_preferred_width(-1);
    if (fullHeight) {
        child.allocate(box(c.x1, c.y1, w, c.get_height()));
    } else {
        const [, h] = child.get_preferred_height(w);
        child.allocate(box(c.x1, c.y1 + (c.get_height() - h) / 2, w, h));
    }
}

function naturalSize(actor) {
    const [, w] = actor.get_preferred_width(-1);
    const [, h] = actor.get_preferred_height(w);
    return [w, h];
}

// Readings ease for 240 ms, but never longer than most of a refresh.
export function readingDuration(intervalMs) {
    return Math.round(Math.min(Motion.Bar, intervalMs * 0.8));
}

// ------------------------------------------------------------------
// Springs (response / damping), stepped once per frame while moving
// ------------------------------------------------------------------
export class Spring {
    constructor(value, epsilon = 0.05) {
        this.Value = value;
        this.Target = value;
        this.Velocity = 0;
        this.Active = false;
        this._eps = epsilon;
        this.configure(0.4, 1);
    }

    configure(response, damping) {
        this._k = (2 * Math.PI / response) ** 2;
        this._c = 4 * Math.PI * damping / response;
        return this;
    }

    to(target, {response, damping = 1, velocity, instant = false} = {}) {
        if (response)
            this.configure(response, damping);
        if (velocity !== undefined)
            this.Velocity = velocity;
        this.Target = target;
        if (instant || !animationsEnabled()) {
            this.set(target);
            return;
        }
        this.Active = true;
    }

    set(value) {
        this.Value = this.Target = value;
        this.Velocity = 0;
        this.Active = false;
    }

    step(dt) {
        const n = Math.ceil(dt * 240), h = dt / n;
        for (let i = 0; i < n; i++) {
            const a = -this._k * (this.Value - this.Target) - this._c * this.Velocity;
            this.Velocity += a * h;
            this.Value += this.Velocity * h;
        }
        if (Math.abs(this.Velocity) < this._eps * 4 && Math.abs(this.Value - this.Target) < this._eps)
            this.set(this.Target);
    }
}

// Drives a set of springs from the actor's frame clock and stops as soon as
// they've all settled, so nothing runs while the overlay is still.
export class SpringLoop {
    constructor(actor, springs, onFrame) {
        this._springs = springs;
        this._onFrame = onFrame;
        this._timeline = new Clutter.Timeline({actor, duration: 1000, repeat_count: -1});
        this._timeline.connect('new-frame', () => this._frame());
    }

    kick() {
        if (this._timeline.is_playing())
            return;
        this._last = GLib.get_monotonic_time();
        this._timeline.start();
    }

    _frame() {
        const now = GLib.get_monotonic_time();
        const dt = Math.min((now - this._last) / 1e6, 1 / 30);
        this._last = now;
        let moving = false;
        for (const s of this._springs) {
            if (s.Active) {
                s.step(dt);
                moving ||= s.Active;
            }
        }
        this._onFrame();
        if (!moving)
            this._timeline.stop();
    }

    destroy() {
        this._timeline.stop();
        this._timeline.run_dispose?.();
    }
}

// Rubber-banding past the edges, and where a throw would come to rest.
export function rubber(over, dim, c = 0.55) {
    return (over * dim * c) / (dim + c * Math.abs(over));
}

export function band(x, lo, hi, dim) {
    if (x < lo)
        return lo - rubber(lo - x, dim);
    if (x > hi)
        return hi + rubber(x - hi, dim);
    return x;
}

export function project(velocity, decay = 0.99) {
    return (velocity / 1000) * decay / (1 - decay);
}

export function clamp(v, lo, hi) {
    return Math.max(lo, Math.min(hi, v));
}

// ------------------------------------------------------------------
// Colours used for drawing (cairo) and Pango markup; the rest is CSS
// ------------------------------------------------------------------
export const Palette = {
    dark: {
        t1: [236, 236, 238], t2: [163, 163, 168], t3: [133, 133, 139],
        line2: [236, 236, 238, 0.12], track: [236, 236, 238, 0.10], tick: [236, 236, 238],
        warm: [226, 164, 70], hot: [239, 116, 72],
        ramp: [[38, [40, 41, 45]], [55, [58, 59, 64]], [70, [92, 92, 96]], [78, [176, 124, 54]],
            [86, [226, 150, 60]], [92, [236, 104, 62]], [97, [232, 72, 58]]],
    },
    light: {
        t1: [23, 23, 23], t2: [82, 82, 82], t3: [115, 115, 115],
        line2: [23, 23, 23, 0.12], track: [23, 23, 23, 0.10], tick: [23, 23, 23],
        warm: [168, 98, 15], hot: [194, 66, 28],
        ramp: [[38, [234, 234, 236]], [55, [214, 214, 218]], [70, [176, 176, 182]], [78, [222, 170, 96]],
            [86, [214, 132, 44]], [92, [208, 88, 40]], [97, [190, 52, 36]]],
    },
};

export function hex([r, g, b]) {
    return `#${[r, g, b].map(v => v.toString(16).padStart(2, '0')).join('')}`;
}

export function setSource(cr, [r, g, b, a = 1]) {
    cr.setSourceRGBA(r / 255, g / 255, b / 255, a);
}

export function heatColor(celsius, palette) {
    const ramp = palette.ramp;
    if (celsius <= ramp[0][0])
        return ramp[0][1];
    for (let i = 1; i < ramp.length; i++) {
        if (celsius <= ramp[i][0]) {
            const [t0, a] = ramp[i - 1], [t1, b] = ramp[i], k = (celsius - t0) / (t1 - t0);
            return a.map((x, j) => Math.round(x + (b[j] - x) * k));
        }
    }
    return ramp[ramp.length - 1][1];
}

// Warm / hot style class for a temperature label.
export function setHeatClass(actor, celsius) {
    const level = heatLevel(celsius);
    actor[level === 1 ? 'add_style_class_name' : 'remove_style_class_name']('sm-warm');
    actor[level === 2 ? 'add_style_class_name' : 'remove_style_class_name']('sm-hot');
}

// Pango markup span in a palette colour.
export function span(text, rgb) {
    return `<span foreground="${hex(rgb)}">${GLib.markup_escape_text(text, -1)}</span>`;
}

export function heatSpan(text, celsius, palette, base = palette.t2) {
    const level = heatLevel(celsius);
    return span(text, level === 2 ? palette.hot : level === 1 ? palette.warm : base);
}

// ------------------------------------------------------------------
// Line icons, drawn in the text colour (no icon theme involved)
// ------------------------------------------------------------------
const Glyphs = {
    down: {box: 24, width: 1.5, lines: [[[12, 5], [12, 19]], [[19, 12], [12, 19], [5, 12]]]},
    up: {box: 24, width: 1.5, lines: [[[12, 19], [12, 5]], [[5, 12], [12, 5], [19, 12]]]},
    back: {box: 24, width: 1.5, lines: [[[15, 18], [9, 12], [15, 6]]]},
    sliders: {box: 24, width: 1.5, lines: [[[20, 7], [11, 7]], [[14, 17], [5, 17]]], circles: [[17, 17, 3], [7, 7, 3]]},
    shrink: {box: 16, width: 1.6, lines: [[[9.5, 2.5], [9.5, 6.5], [13.5, 6.5]], [[6.5, 13.5], [6.5, 9.5], [2.5, 9.5]],
        [[9.5, 6.5], [14, 2]], [[6.5, 9.5], [2, 14]]]},
    grow: {box: 16, width: 1.6, lines: [[[10, 2], [14, 2], [14, 6]], [[6, 14], [2, 14], [2, 10]],
        [[14, 2], [9.5, 6.5]], [[2, 14], [6.5, 9.5]]]},
    grip: {box: 10, width: 1.4, lines: [[[9, 3], [3, 9]], [[9, 7], [7, 9]]]},
    close: {box: 16, width: 1.6, lines: [[[4, 4], [12, 12]], [[12, 4], [4, 12]]]},
};

export class Glyph extends St.DrawingArea {
    static {
        GObject.registerClass(this);
    }

    constructor(name, styleClass) {
        super({style_class: `sm-glyph ${styleClass ?? ''}`, y_align: Clutter.ActorAlign.CENTER});
        this._name = name;
    }

    set glyph(name) {
        if (name !== this._name) {
            this._name = name;
            this.queue_repaint();
        }
    }

    vfunc_repaint() {
        const g = Glyphs[this._name];
        const cr = this.get_context();
        const [w, h] = this.get_surface_size();
        const c = this.get_theme_node().get_foreground_color();
        cr.setSourceRGBA(c.red / 255, c.green / 255, c.blue / 255, c.alpha / 255);
        const k = Math.min(w, h) / g.box;
        cr.translate((w - g.box * k) / 2, (h - g.box * k) / 2);
        cr.scale(k, k);
        cr.setLineWidth(g.width);
        cr.setLineCap(1); // round
        cr.setLineJoin(1);
        for (const line of g.lines) {
            cr.moveTo(...line[0]);
            for (const p of line.slice(1))
                cr.lineTo(...p);
            cr.stroke();
        }
        for (const [x, y, r] of g.circles ?? []) {
            cr.newSubPath();
            cr.arc(x, y, r, 0, 2 * Math.PI);
            cr.stroke();
        }
        cr.$dispose();
    }
}

// ------------------------------------------------------------------
// The scale: a 0-100 % bar with the index tick on its current value
// ------------------------------------------------------------------
export class ScaleBar extends St.Widget {
    static {
        GObject.registerClass(this);
    }

    constructor(styleClass = '') {
        super({
            style_class: `sm-scale ${styleClass}`,
            x_expand: true,
            y_align: Clutter.ActorAlign.CENTER,
        });
        this._fraction = 0;
        this._track = new St.Widget({style_class: 'sm-scale-track'});
        this._fill = new St.Widget({style_class: 'sm-scale-fill'});
        this._fill.set_pivot_point(0, 0.5);
        this._fill.scale_x = 0;
        this._tick = new St.Widget({style_class: 'sm-scale-tick'});
        this.add_child(this._track);
        this.add_child(this._fill);
        this.add_child(this._tick);
        this._w = 0; // content width from the last allocation
    }

    vfunc_allocate(alloc) {
        this.set_allocation(alloc);
        const c = contentBox(this, alloc);
        allocateBar(this._track, c);
        allocateBar(this._fill, c);
        allocateAtStart(this._tick, c);
        if (c.get_width() !== this._w) {
            this._w = c.get_width();
            this._place(0);
        }
    }

    // pct: 0-100 or null; off hides the tick (a sleeping GPU)
    setValue(pct, duration = Motion.Bar, off = false) {
        this._fraction = clamp((pct ?? 0) / 100, 0, 1);
        if (this.mapped)
            this._tick.ease({opacity: off ? 0 : 255, duration: 160, mode: Motion.Ease});
        else
            this._tick.opacity = off ? 0 : 255;
        this._place(duration);
    }

    _place(duration) {
        if (!this._w)
            return; // placed once it's allocated
        const x = this._fraction * this._w - this._tick.get_preferred_width(-1)[1] / 2;
        if (!duration || !this.mapped) {
            this._fill.remove_all_transitions();
            this._tick.remove_transition('translation-x');
            this._fill.scale_x = this._fraction;
            this._tick.translation_x = x;
            return;
        }
        this._fill.ease({scale_x: this._fraction, duration, mode: Motion.Ease});
        this._tick.ease({translation_x: x, duration, mode: Motion.Ease});
    }
}

// The miniature's tiny vertical bar, tick on top of the fill.
export class MiniBar extends St.Widget {
    static {
        GObject.registerClass(this);
    }

    constructor() {
        super({style_class: 'sm-minibar', clip_to_allocation: true});
        this._fraction = 0;
        this._fill = new St.Widget({style_class: 'sm-minibar-fill'});
        this._fill.set_pivot_point(0.5, 1);
        this._cap = new St.Widget({style_class: 'sm-minibar-cap'});
        this.add_child(this._fill);
        this.add_child(this._cap);
        this._h = 0;
    }

    vfunc_allocate(alloc) {
        this.set_allocation(alloc);
        const c = contentBox(this, alloc);
        this._fill.allocate(box(c.x1, c.y1, c.get_width(), c.get_height()));
        const [, h] = this._cap.get_preferred_height(c.get_width());
        this._cap.allocate(box(c.x1, c.y1, c.get_width(), h));
        if (c.get_height() !== this._h) {
            this._h = c.get_height();
            this._place(0);
        }
    }

    setValue(pct, duration = Motion.Bar) {
        this._fraction = clamp((pct ?? 0) / 100, 0.06, 1);
        this._place(duration);
    }

    _place(duration) {
        if (!this._h)
            return;
        const y = (1 - this._fraction) * this._h;
        if (!duration || !this.mapped) {
            this._fill.scale_y = this._fraction;
            this._cap.translation_y = y;
            return;
        }
        this._fill.ease({scale_y: this._fraction, duration, mode: Motion.Ease});
        this._cap.ease({translation_y: y, duration, mode: Motion.Ease});
    }
}

// ------------------------------------------------------------------
// Controls
// ------------------------------------------------------------------
export class Switch extends St.Widget {
    static {
        GObject.registerClass(this);
    }

    constructor(accessibleName, onToggle) {
        super({
            style_class: 'sm-switch',
            reactive: true,
            can_focus: true,
            track_hover: true,
            accessible_name: accessibleName,
            accessible_role: 62, // Atk.Role.TOGGLE_BUTTON
        });
        this._onToggle = onToggle;
        this._checked = false;
        this._knob = new St.Widget({style_class: 'sm-switch-knob'});
        this.add_child(this._knob);
        this._travel = 0;
    }

    get checked() {
        return this._checked;
    }

    set checked(on) {
        this._set(on, true);
    }

    setState(on) {
        this._set(on, false);
    }

    _set(on, notify) {
        if (this._checked === on)
            return;
        this._checked = on;
        if (on)
            this.add_style_pseudo_class('checked');
        else
            this.remove_style_pseudo_class('checked');
        this._place(notify ? Motion.Switch : 0);
        if (notify)
            this._onToggle(on);
    }

    vfunc_allocate(alloc) {
        this.set_allocation(alloc);
        const c = contentBox(this, alloc);
        allocateAtStart(this._knob, c, false);
        const travel = Math.max(0, c.get_width() - this._knob.get_preferred_width(-1)[1]);
        if (travel !== this._travel) {
            this._travel = travel;
            this._place(0);
        }
    }

    vfunc_button_release_event(event) {
        if (event.get_button() !== Clutter.BUTTON_PRIMARY)
            return Clutter.EVENT_PROPAGATE;
        this.checked = !this._checked;
        return Clutter.EVENT_STOP;
    }

    vfunc_key_press_event(event) {
        const key = event.get_key_symbol();
        if (key !== Clutter.KEY_space && key !== Clutter.KEY_Return && key !== Clutter.KEY_KP_Enter)
            return Clutter.EVENT_PROPAGATE;
        this.checked = !this._checked;
        return Clutter.EVENT_STOP;
    }

    _place(duration) {
        const x = this._checked ? this._travel : 0;
        if (!duration || !this.mapped)
            this._knob.translation_x = x;
        else
            this._knob.ease({translation_x: x, duration, mode: Motion.Ease});
    }
}

// A row of choices with one indicator that travels to the chosen one.
export class Segmented extends St.Widget {
    static {
        GObject.registerClass(this);
    }

    constructor(choices, onChoose) {
        super({style_class: 'sm-seg', x_expand: true});
        this._indicator = new St.Widget({style_class: 'sm-seg-ind'});
        this._row = new St.BoxLayout({style_class: 'sm-seg-row', x_expand: true});
        this.add_child(this._indicator);
        this.add_child(this._row);
        this._buttons = choices.map(({value, label}) => {
            const b = new St.Button({label, style_class: 'sm-seg-btn', x_expand: true, can_focus: true});
            b.connect('clicked', () => onChoose(value));
            this._row.add_child(b);
            return [b, value];
        });
        this._row.connect('notify::allocation', () => {
            if (!this._laterId) {
                this._laterId = later(() => {
                    this._laterId = 0;
                    this._placeIndicator(0);
                });
            }
        });
        this.connect('destroy', () => {
            if (this._laterId)
                global.compositor.get_laters().remove(this._laterId);
        });
    }

    vfunc_get_preferred_width(forHeight) {
        const node = this.get_theme_node();
        const [min, nat] = this._row.get_preferred_width(forHeight);
        return node.adjust_preferred_width(min, nat);
    }

    vfunc_get_preferred_height(forWidth) {
        const node = this.get_theme_node();
        const [min, nat] = this._row.get_preferred_height(node.adjust_for_width(forWidth));
        return node.adjust_preferred_height(min, nat);
    }

    vfunc_allocate(alloc) {
        this.set_allocation(alloc);
        const c = contentBox(this, alloc);
        this._row.allocate(c);
        allocateAtStart(this._indicator, c);
    }

    setValue(value, animate = true) {
        this._value = value;
        for (const [b, v] of this._buttons) {
            if (v === value)
                b.add_style_pseudo_class('checked');
            else
                b.remove_style_pseudo_class('checked');
        }
        this._placeIndicator(animate ? Motion.Segment : 0);
    }

    _placeIndicator(duration) {
        if (!this.get_stage())
            return;
        const hit = this._buttons.find(([, v]) => v === this._value);
        this._indicator.visible = Boolean(hit);
        if (!hit)
            return;
        const box = hit[0].get_allocation_box();
        const width = box.x2 - box.x1;
        if (width <= 0)
            return;
        if (!duration || !this.mapped || !this._indicator.width) {
            this._indicator.remove_all_transitions();
            this._indicator.translation_x = box.x1;
            this._indicator.width = width;
            return;
        }
        this._indicator.ease({translation_x: box.x1, width, duration, mode: Motion.Travel});
    }
}

// Slider with the index tick as its thumb; value 0-1.
export class TickSlider extends St.Widget {
    static {
        GObject.registerClass(this);
    }

    constructor(accessibleName, onChange) {
        super({
            style_class: 'sm-slider',
            reactive: true,
            can_focus: true,
            track_hover: true,
            accessible_name: accessibleName,
            y_align: Clutter.ActorAlign.CENTER,
        });
        this._onChange = onChange;
        this._value = 0;
        this._track = new St.Widget({style_class: 'sm-slider-track'});
        this._fill = new St.Widget({style_class: 'sm-slider-fill'});
        this._fill.set_pivot_point(0, 0.5);
        this._thumb = new St.Widget({style_class: 'sm-slider-thumb'});
        this._thumb.set_pivot_point(0.5, 0.5);
        this.add_child(this._track);
        this.add_child(this._fill);
        this.add_child(this._thumb);
        this._travel = 0;
        this.connect('destroy', () => this._endDrag());
    }

    get value() {
        return this._value;
    }

    vfunc_allocate(alloc) {
        this.set_allocation(alloc);
        const c = contentBox(this, alloc);
        allocateBar(this._track, c);
        allocateBar(this._fill, c);
        allocateAtStart(this._thumb, c, false);
        const travel = Math.max(0, c.get_width() - this._thumb.get_preferred_width(-1)[1]);
        if (travel !== this._travel) {
            this._travel = travel;
            this._place();
        }
    }

    setValue(v) {
        this._value = clamp(v, 0, 1);
        this._place();
    }

    _place() {
        this._fill.scale_x = this._value;
        this._thumb.translation_x = this._value * this._travel;
    }

    _set(v) {
        const before = this._value;
        this.setValue(v);
        if (this._value !== before)
            this._onChange(this._value);
    }

    _fromEvent(event) {
        const [x, y] = event.get_coords();
        const [ok, lx] = this.transform_stage_point(x, y);
        if (!ok)
            return this._value;
        return (lx - this._thumb.width / 2) / Math.max(1, this._travel);
    }

    vfunc_button_press_event(event) {
        if (event.get_button() !== Clutter.BUTTON_PRIMARY)
            return Clutter.EVENT_PROPAGATE;
        this._grab = global.stage.grab(this);
        this._thumb.ease({scale_y: 1.15, duration: Motion.Press, mode: Motion.Ease});
        this._set(this._fromEvent(event));
        return Clutter.EVENT_STOP;
    }

    vfunc_motion_event(event) {
        if (!this._grab)
            return Clutter.EVENT_PROPAGATE;
        this._set(this._fromEvent(event));
        return Clutter.EVENT_STOP;
    }

    vfunc_button_release_event() {
        if (!this._grab)
            return Clutter.EVENT_PROPAGATE;
        this._endDrag();
        return Clutter.EVENT_STOP;
    }

    _endDrag() {
        if (!this._grab)
            return;
        this._grab.dismiss();
        this._grab = null;
        this._thumb.ease({scale_y: 1, duration: Motion.Press, mode: Motion.Ease});
    }

    vfunc_scroll_event(event) {
        const dir = event.get_scroll_direction();
        if (dir === Clutter.ScrollDirection.UP || dir === Clutter.ScrollDirection.RIGHT)
            this._set(this._value + 0.05);
        else if (dir === Clutter.ScrollDirection.DOWN || dir === Clutter.ScrollDirection.LEFT)
            this._set(this._value - 0.05);
        return Clutter.EVENT_STOP;
    }

    vfunc_key_press_event(event) {
        const key = event.get_key_symbol();
        if (key === Clutter.KEY_Right || key === Clutter.KEY_Up)
            this._set(this._value + 0.05);
        else if (key === Clutter.KEY_Left || key === Clutter.KEY_Down)
            this._set(this._value - 0.05);
        else
            return Clutter.EVENT_PROPAGATE;
        return Clutter.EVENT_STOP;
    }
}

// ------------------------------------------------------------------
// The menu's chart, last minute. Either the network trace (download above
// the line, upload below) or one or two lines on a fixed scale (usage in %,
// temperatures). Drawn in design units (344 × 108) scaled to the real size.
// ------------------------------------------------------------------
const TraceW = 344, TraceY0 = 70, TraceDown = 56, TraceUp = 24, TraceTop = 14, TraceBottom = 94;

// Smooth path through the points with no overshoot below the axis.
function monotonePath(cr, p) {
    const n = p.length, m = new Array(n).fill(0), d = [];
    for (let i = 0; i < n - 1; i++)
        d.push((p[i + 1][1] - p[i][1]) / (p[i + 1][0] - p[i][0]));
    m[0] = d[0];
    m[n - 1] = d[n - 2];
    for (let i = 1; i < n - 1; i++) {
        m[i] = d[i - 1] * d[i] <= 0 ? 0
            : 3 * (d[i - 1] + d[i]) / ((2 * d[i] + d[i - 1]) / d[i - 1] + (d[i] + 2 * d[i - 1]) / d[i]);
    }
    cr.moveTo(p[0][0], p[0][1]);
    for (let i = 0; i < n - 1; i++) {
        const h = (p[i + 1][0] - p[i][0]) / 3;
        cr.curveTo(p[i][0] + h, p[i][1] + m[i] * h, p[i + 1][0] - h, p[i + 1][1] - m[i + 1] * h, p[i + 1][0], p[i + 1][1]);
    }
}

// Runs of consecutive points, split where a reading is missing (null).
function segments(pts) {
    const runs = [];
    let run = [];
    for (const p of pts) {
        if (p) {
            run.push(p);
        } else if (run.length) {
            runs.push(run);
            run = [];
        }
    }
    if (run.length)
        runs.push(run);
    return runs;
}

class TraceData extends St.DrawingArea {
    static {
        GObject.registerClass(this);
    }

    constructor(chart) {
        super({style_class: 'sm-trace-data'});
        this._chart = chart;
    }

    vfunc_repaint() {
        const c = this._chart;
        const cr = this.get_context();
        const [w] = this.get_surface_size();
        const step = TraceW / (c.Count - 2);
        const k = w / (TraceW + step);
        cr.scale(k, k);
        cr.translate(step, 0); // this area starts one step left of the chart
        const pal = c.Palette;
        for (const series of c.Series) {
            const color = pal[series.color];
            for (const run of segments(series.pts)) {
                if (run.length < 2)
                    continue;
                monotonePath(cr, run);
                cr.lineTo(run[run.length - 1][0], series.base);
                cr.lineTo(run[0][0], series.base);
                cr.closePath();
                setSource(cr, [...color, series.fill]);
                cr.fill();
                monotonePath(cr, run);
                setSource(cr, color);
                cr.setLineWidth(1.5);
                cr.setLineJoin(1);
                cr.stroke();
            }
        }
        cr.$dispose();
    }
}

class TraceGuides extends St.DrawingArea {
    static {
        GObject.registerClass(this);
    }

    constructor(chart) {
        super({style_class: 'sm-trace-guides'});
        this._chart = chart;
    }

    vfunc_repaint() {
        const cr = this.get_context();
        const [w] = this.get_surface_size();
        const k = w / TraceW;
        cr.scale(k, k);
        setSource(cr, this._chart.Palette.line2);
        cr.setLineWidth(1);
        cr.setDash([2, 4], 0);
        for (const y of [TraceTop + 0.5, TraceBottom + 0.5]) {
            cr.moveTo(0, y);
            cr.lineTo(TraceW, y);
        }
        cr.stroke();
        if (this._chart.Baseline !== null) {
            cr.setDash([], 0);
            cr.moveTo(0, this._chart.Baseline + 0.5);
            cr.lineTo(TraceW, this._chart.Baseline + 0.5);
            cr.stroke();
        }
        cr.$dispose();
    }
}

export class TraceChart extends St.Widget {
    static {
        GObject.registerClass(this);
    }

    constructor() {
        super({style_class: 'sm-trace'});
        this.Palette = Palette.dark;
        this.Count = 61;
        this.Series = []; // [{pts: [[x, y] | null], color: 't1' | 't2', fill, base}]
        this.Baseline = TraceY0;
        this._key = null;

        this._guides = new TraceGuides(this);
        this._clip = new St.Widget({clip_to_allocation: true});
        this._data = new TraceData(this);
        this._clip.add_child(this._data);
        this._ticks = [
            new St.Widget({style_class: 'sm-trace-tick'}),
            new St.Widget({style_class: 'sm-trace-tick sm-trace-tick-up'}),
        ];
        this._topLabel = new St.Label({style_class: 'sm-trace-label'});
        this._bottomLabel = new St.Label({style_class: 'sm-trace-label'});
        this._now = new St.Label({style_class: 'sm-trace-label', text: 'now'});
        for (const a of [this._guides, this._clip, ...this._ticks, this._topLabel, this._bottomLabel, this._now])
            this.add_child(a);
        this.connect('destroy', () => {
            if (this._ticksLaterId)
                global.compositor.get_laters().remove(this._ticksLaterId);
            this._ticksLaterId = 0;
        });
    }

    setPalette(palette) {
        this.Palette = palette;
        this._guides.queue_repaint();
        this._data.queue_repaint();
    }

    _k() {
        return this.width / TraceW;
    }

    vfunc_allocate(alloc) {
        this.set_allocation(alloc);
        const w = alloc.get_width(), h = alloc.get_height();
        const k = w / TraceW;
        const step = TraceW / (this.Count - 2);
        this._guides.allocate(box(0, 0, w, h));
        this._clip.allocate(box(0, 0, w, h));
        this._data.allocate(box(-step * k, 0, (TraceW + step) * k, h));
        const [tw0, th0] = naturalSize(this._topLabel);
        this._topLabel.allocate(box(0, 0, tw0, th0));
        const [bw, bh] = naturalSize(this._bottomLabel);
        this._bottomLabel.allocate(box(0, h - bh, bw, bh));
        const [nw, nh] = naturalSize(this._now);
        this._now.allocate(box(w - nw, h - nh, nw, nh));
        for (const tick of this._ticks) {
            const [tw, th] = naturalSize(tick);
            tick.allocate(box(w - tw, 0, tw, th));
        }
        if (this._allocWidth !== w) {
            this._allocWidth = w;
            // Tracked so it can't run on a destroyed chart; one pending is enough.
            this._ticksLaterId ||= later(() => {
                this._ticksLaterId = 0;
                this._placeTicks(0);
            });
        }
    }

    // Network: down / up byte rates, oldest first; scales: {bytes, label}.
    showNetwork(down, up, downScale, upScale, duration) {
        const step = TraceW / (down.length - 2);
        this._commit('net', down.length, TraceY0, downScale.label, upScale.label, [
            {pts: down.map((v, i) => [(i - 1) * step, TraceY0 - Math.min(1, v / downScale.bytes) * TraceDown]), color: 't1', fill: 0.08, base: TraceY0},
            {pts: up.map((v, i) => [(i - 1) * step, TraceY0 + Math.min(1, v / upScale.bytes) * TraceUp]), color: 't2', fill: 0.10, base: TraceY0},
        ], duration);
    }

    // One or two lines (oldest first, null = no reading) between min and max.
    showLines(key, lines, min, max, topLabel, bottomLabel, duration) {
        const count = lines[0].length;
        const step = TraceW / (count - 2);
        const y = v => TraceBottom - clamp((v - min) / (max - min), 0, 1) * (TraceBottom - TraceTop);
        this._commit(key, count, null, topLabel, bottomLabel, lines.map((values, n) => ({
            pts: values.map((v, i) => (v === null || v === undefined ? null : [(i - 1) * step, y(v)])),
            color: n === 0 ? 't1' : 't2',
            fill: lines.length === 1 ? 0.08 : 0,
            base: TraceBottom,
        })), duration);
    }

    _commit(key, count, baseline, topLabel, bottomLabel, series, duration) {
        if (this.Count !== count) {
            this.Count = count;
            this.queue_relayout();
        }
        const switched = key !== this._key;
        this._key = key;
        this.Series = series;
        if (this.Baseline !== baseline) {
            this.Baseline = baseline;
            this._guides.queue_repaint();
        }
        this._topLabel.text = topLabel;
        this._bottomLabel.text = bottomLabel;
        this._data.queue_repaint();

        const k = this._k();
        this._clip.remove_transition('translation-x');
        this._clip.translation_x = 0;
        if (switched && this._clip.mapped) {
            // A different graph: fade it in rather than sliding.
            this._clip.remove_transition('opacity');
            this._clip.opacity = 0;
            this._clip.ease({opacity: 255, duration: 160, mode: Motion.Ease});
            duration = 0;
        } else if (!this._clip.get_transition('opacity')) {
            this._clip.opacity = 255; // never left half-faded
        }
        if (!switched && duration && this.mapped) {
            // Slide in from the right by one step: the newest reading arrives at "now".
            const step = TraceW / (this.Count - 2);
            this._clip.translation_x = step * k;
            this._clip.ease({translation_x: 0, duration, mode: Motion.Ease});
        }
        this._placeTicks(duration);
    }

    _placeTicks(duration) {
        const k = this._k();
        if (!k)
            return;
        this._ticks.forEach((tick, i) => {
            const pts = this.Series[i]?.pts;
            const last = pts?.[pts.length - 1];
            tick.visible = Boolean(last);
            if (!last)
                return;
            const y = last[1] * k - tick.height / 2;
            if (duration && this.mapped)
                tick.ease({translation_y: y, duration, mode: Motion.Ease});
            else
                tick.translation_y = y;
        });
    }
}

// ------------------------------------------------------------------
// Heat ribbon: CPU and GPU temperature over the last minute, one cell per
// reading; neutral below 70 °C, amber to ember above.
// ------------------------------------------------------------------
const RibbonW = 344, RibbonX = 36, RibbonCells = 263, RibbonRow = 12, RibbonGap = 4;

class RibbonCellsArea extends St.DrawingArea {
    static {
        GObject.registerClass(this);
    }

    constructor(ribbon) {
        super({style_class: 'sm-ribbon-cells'});
        this._ribbon = ribbon;
    }

    vfunc_repaint() {
        const r = this._ribbon;
        const cr = this.get_context();
        const [w] = this.get_surface_size();
        const cw = RibbonCells / (r.Count - 1);
        const k = w / (RibbonCells + cw);
        cr.scale(k, k);
        r.Rows.forEach((temps, row) => {
            const y = row * (RibbonRow + RibbonGap);
            temps.forEach((t, i) => {
                if (t === null)
                    setSource(cr, [...r.Palette.track.slice(0, 3), r.Palette.track[3] * 0.5]);
                else
                    setSource(cr, heatColor(t, r.Palette));
                cr.rectangle(i * cw, y, cw + 0.4, RibbonRow);
                cr.fill();
            });
        });
        cr.$dispose();
    }
}

export class HeatRibbon extends St.Widget {
    static {
        GObject.registerClass(this);
    }

    constructor() {
        super({style_class: 'sm-ribbon'});
        this.Palette = Palette.dark;
        this.Count = 61;
        this.Rows = [[], []];
        this._clip = new St.Widget({clip_to_allocation: true});
        this._cells = new RibbonCellsArea(this);
        this._clip.add_child(this._cells);
        this._tick = new St.Widget({style_class: 'sm-ribbon-tick'});
        this._names = ['CPU', 'GPU'].map(t => new St.Label({style_class: 'sm-ribbon-label', text: t}));
        this._values = [0, 1].map(() => new St.Label({style_class: 'sm-ribbon-label sm-ribbon-value'}));
        for (const a of [this._clip, this._tick, ...this._names, ...this._values])
            this.add_child(a);
    }

    setPalette(palette) {
        this.Palette = palette;
        this._cells.queue_repaint();
    }

    vfunc_allocate(alloc) {
        this.set_allocation(alloc);
        const w = alloc.get_width();
        const k = w / RibbonW;
        const cw = RibbonCells / (this.Count - 1);
        const rowH = RibbonRow * k, gap = RibbonGap * k;
        this._clip.allocate(box(RibbonX * k, 0, RibbonCells * k, rowH * 2 + gap));
        this._cells.allocate(box(-cw * k, 0, (RibbonCells + cw) * k, rowH * 2 + gap));
        const [tw, th] = naturalSize(this._tick);
        this._tick.allocate(box((RibbonX + RibbonCells) * k, -2 * k, tw, th));
        [0, 1].forEach(i => {
            const [nw, nh] = naturalSize(this._names[i]);
            const y = i * (rowH + gap) + (rowH - nh) / 2;
            this._names[i].allocate(box(0, y, nw, nh));
            const [vw, vh] = naturalSize(this._values[i]);
            this._values[i].allocate(box(w - vw, y, vw, vh));
        });
    }

    update(cpuTemps, gpuTemps, duration) {
        this.Count = cpuTemps.length;
        this.Rows = [cpuTemps, gpuTemps];
        this._cells.queue_repaint();
        const last = [cpuTemps[cpuTemps.length - 1], gpuTemps[gpuTemps.length - 1]];
        last.forEach((t, i) => {
            this._values[i].text = t === null ? 'off' : `${Math.round(t)}°`;
            setHeatClass(this._values[i], t);
        });
        if (this._lastCount !== this.Count) {
            this._lastCount = this.Count;
            this.queue_relayout();
        }

        const k = this.width / RibbonW;
        const cw = RibbonCells / (this.Count - 1);
        this._cells.remove_all_transitions();
        if (duration && this.mapped && k) {
            this._cells.translation_x = cw * k;
            this._cells.ease({translation_x: 0, duration, mode: Motion.Ease});
        } else {
            this._cells.translation_x = 0;
        }
    }
}
