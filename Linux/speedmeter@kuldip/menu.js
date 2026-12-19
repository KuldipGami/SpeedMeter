// The menu's content: a monitor page (network trace, today's totals, system,
// heat ribbon) and a settings page. It lives inside the panel button's
// PopupMenu, which handles opening, closing and the keyboard grab.
import Clutter from 'gi://Clutter';
import GObject from 'gi://GObject';
import St from 'gi://St';

import {GraphKind, Placement, SpeedUnit, formatSize, niceScale, speedParts} from './meter.js';
import {
    Glyph, HeatRibbon, Motion, ScaleBar, Segmented, Switch, TickSlider, TraceChart,
    clamp, heatSpan, later, readingDuration, setHeatClass, span,
} from './widgets.js';

const GraphTitles = {
    [GraphKind.Network]: 'Network',
    [GraphKind.Cpu]: 'CPU',
    [GraphKind.Gpu]: 'GPU',
    [GraphKind.Ram]: 'Memory',
    [GraphKind.Disk]: 'Disk activity',
    [GraphKind.Temp]: 'Temperature',
};

const RefreshChoices = [250, 500, 1000, 2000, 5000, 10000];

const hbox = (style, props = {}) => new St.BoxLayout({style_class: style, ...props});
const vbox = (style, props = {}) => new St.BoxLayout({style_class: style, vertical: true, ...props});
const label = (text, style, props = {}) => new St.Label({text, style_class: style, y_align: Clutter.ActorAlign.CENTER, ...props});
const spacer = () => new St.Widget({x_expand: true});

function seconds(ms) {
    return String(Number((ms / 1000).toFixed(2)));
}

export class MenuView extends St.Widget {
    static {
        GObject.registerClass(this);
    }

    constructor(ext) {
        super({style_class: 'sm-menu-view', layout_manager: new Clutter.BinLayout(), clip_to_allocation: true});
        this._ext = ext;
        this._page = 'monitor';
        this._monitor = this._buildMonitor();
        this._settings = this._buildSettings();
        this.add_child(this._monitor);
        this.add_child(this._settings);
        this._settings.hide();
        this.connect('destroy', () => {
            if (this._syncLaterId)
                global.compositor.get_laters().remove(this._syncLaterId);
            this._syncLaterId = 0;
        });
    }

    // ---------------- monitor page ----------------

    _buildMonitor() {
        const page = vbox('sm-page', {y_align: Clutter.ActorAlign.START, x_expand: true});

        const head = hbox('sm-mhead');
        this._title = label('', 'sm-mtitle');
        head.add_child(this._title);
        head.add_child(spacer());
        this._rate = label('', 'sm-meta sm-rate');
        head.add_child(this._rate);
        const toSettings = new St.Button({style_class: 'sm-icon-btn', child: new Glyph('sliders', 'sm-glyph-16'), can_focus: true, accessible_name: 'Settings'});
        toSettings.connect('clicked', () => this.showPage('settings'));
        head.add_child(toSettings);
        page.add_child(head);

        // Which graph to show; remembered.
        this._graphSeg = new Segmented([
            {value: GraphKind.Network, label: 'Network'},
            {value: GraphKind.Cpu, label: 'CPU'},
            {value: GraphKind.Gpu, label: 'GPU'},
            {value: GraphKind.Ram, label: 'RAM'},
            {value: GraphKind.Disk, label: 'Disk'},
            {value: GraphKind.Temp, label: 'Temp'},
        ], v => this._ext.setGraph(v));
        this._graphSeg.add_style_class_name('sm-graph-seg');
        page.add_child(this._graphSeg);

        const figs = hbox('sm-figs');
        const fig = (glyph, numStyle) => {
            const box = hbox('sm-fig');
            const g = new Glyph(glyph, 'sm-glyph-16 sm-dim');
            box.add_child(g);
            const num = label('0', numStyle);
            const unit = label('', 'sm-fig-unit');
            box.add_child(num);
            box.add_child(unit);
            return [box, num, unit, g];
        };
        let downBox, upBox;
        [downBox, this._downNum, this._downUnit, this._downGlyph] = fig('down', 'sm-fig-big');
        [upBox, this._upNum, this._upUnit, this._upGlyph] = fig('up', 'sm-fig-mid');
        figs.add_child(downBox);
        figs.add_child(spacer());
        figs.add_child(upBox);
        page.add_child(figs);

        this._trace = new TraceChart();
        page.add_child(this._trace);

        page.add_child(new St.Widget({style_class: 'sm-sep'}));
        const today = hbox('sm-today');
        today.add_child(label('Today', 'sm-today-title'));
        const total = glyph => {
            const box = hbox('sm-today-value');
            box.add_child(new Glyph(glyph, 'sm-glyph-12 sm-dim'));
            const value = label('', 'sm-strong');
            box.add_child(value);
            today.add_child(box);
            return value;
        };
        this._todayDown = total('down');
        this._todayUp = total('up');
        today.add_child(label('resets at midnight', 'sm-meta', {x_expand: true, x_align: Clutter.ActorAlign.END}));
        page.add_child(today);

        page.add_child(new St.Widget({style_class: 'sm-sep'}));
        page.add_child(this._sectionHead('System'));
        const rows = vbox('sm-rows');
        this._cpuRow = this._row(rows, 'CPU');
        this._ramRow = this._row(rows, 'Memory');
        page.add_child(rows);
        page.add_child(this._sectionHead('Graphics', 'sm-shead-sub'));
        this._gpuRows = vbox('sm-rows');
        this._gpuRowList = [];
        page.add_child(this._gpuRows);
        // One row per physical disk (internal, USB sticks, external SSDs), live.
        page.add_child(this._sectionHead('Disks', 'sm-shead-sub'));
        this._diskRows = vbox('sm-rows');
        this._diskRowList = [];
        this._diskKey = null;
        page.add_child(this._diskRows);

        page.add_child(new St.Widget({style_class: 'sm-sep'}));
        page.add_child(this._sectionHead('Heat, last minute', '', 'colour starts at 70 °C'));
        this._ribbon = new HeatRibbon();
        page.add_child(this._ribbon);
        return page;
    }

    _sectionHead(text, extra = '', meta = null) {
        const head = hbox(`sm-shead ${extra}`);
        head.add_child(label(text, 'sm-shead-title'));
        if (meta) {
            head.add_child(spacer());
            head.add_child(label(meta, 'sm-meta'));
        }
        return head;
    }

    // One line (name left, values right) over a full-width scale.
    // withMeta: a small second line under the name (a disk's free space).
    _row(parent, name, withMeta = false) {
        const row = vbox('sm-row');
        const line = hbox('sm-row-line');
        const nameLabel = label(name, 'sm-row-name', {x_expand: true});
        nameLabel.clutter_text.ellipsize = 3; // end
        const value = label('', 'sm-row-value');
        line.add_child(nameLabel);
        line.add_child(value);
        row.add_child(line);
        const meta = withMeta ? label('', 'sm-row-meta', {x_expand: true}) : null;
        if (meta)
            row.add_child(meta);
        const bar = new ScaleBar('sm-scale-menu');
        row.add_child(bar);
        parent.add_child(row);
        return {row, name: nameLabel, value, meta, bar};
    }

    // ---------------- settings page ----------------

    _buildSettings() {
        const page = vbox('sm-page', {y_align: Clutter.ActorAlign.START, x_expand: true});
        const head = hbox('sm-mhead');
        const back = new St.Button({style_class: 'sm-back', can_focus: true, accessible_name: 'Back'});
        const backBox = hbox('sm-back-box');
        backBox.add_child(new Glyph('back', 'sm-glyph-16 sm-dim'));
        backBox.add_child(label('Settings', 'sm-back-label'));
        back.set_child(backBox);
        back.connect('clicked', () => this.showPage('monitor'));
        head.add_child(back);
        page.add_child(head);

        page.add_child(label('In the taskbar', 'sm-glabel sm-glabel-first', {x_expand: true}));
        const ext = this._ext;
        this._switches = {};
        const switchRow = (key, text, depth, onToggle) => {
            const sw = new Switch(text, onToggle);
            const row = this._settingRow(text, sw, depth);
            this._switches[key] = {row, sw};
            page.add_child(row);
        };
        switchRow('ShowSystem', 'CPU, GPU, RAM and disk', 0, on => ext.setShowSystem(on));

        // The overlay stands on its own: it can show while the taskbar shows only speeds.
        page.add_child(label('Floating overlay', 'sm-glabel', {x_expand: true}));
        switchRow('ShowOverlay', 'CPU, GPU, RAM and disk on screen', 0, on => ext.setOption('ShowOverlay', on));
        switchRow('OverlayMini', 'Miniature', 1, on => ext.setOverlayMini(on));

        const rng = hbox('sm-range');
        this._opacity = new TickSlider('Overlay opacity', v => {
            const fraction = 0.2 + 0.8 * v;
            this._opacityValue.text = `${Math.round(fraction * 100)}%`;
            ext.setOverlayOpacity(fraction);
        });
        this._opacityValue = label('', 'sm-range-value');
        rng.add_child(this._opacity);
        rng.add_child(this._opacityValue);
        this._opacityRow = this._settingRow('Opacity', rng, 1);
        page.add_child(this._opacityRow);

        // Shared by the taskbar and the overlay.
        page.add_child(label('Details', 'sm-glabel', {x_expand: true}));
        switchRow('ShowTemps', 'Temperatures', 0, on => ext.setOption('ShowTemps', on));
        switchRow('ShowBars', 'Usage bars', 0, on => ext.setOption('ShowBars', on));

        page.add_child(label('Speed unit', 'sm-glabel', {x_expand: true}));
        this._unitSeg = new Segmented([
            {value: SpeedUnit.AutoBytes, label: 'Auto, bytes'},
            {value: SpeedUnit.AutoBits, label: 'Auto, bits'},
            {value: SpeedUnit.Kbps, label: 'Kbps'},
            {value: SpeedUnit.Mbps, label: 'Mbps'},
            {value: SpeedUnit.KBps, label: 'KB/s'},
            {value: SpeedUnit.MBps, label: 'MB/s'},
        ], v => ext.setUnit(v));
        page.add_child(this._unitSeg);

        const refreshHead = hbox('sm-glabel');
        refreshHead.add_child(label('Refresh every, seconds', 'sm-glabel-text'));
        refreshHead.add_child(spacer());
        this._customBox = hbox('sm-custom');
        this._customEntry = new St.Entry({style_class: 'sm-custom-entry', can_focus: true, input_purpose: Clutter.InputContentPurpose.NUMBER});
        this._customEntry.clutter_text.connect('activate', () => this._applyCustom());
        this._customEntry.clutter_text.connect('key-focus-out', () => this._applyCustom());
        this._customBox.add_child(this._customEntry);
        this._customBox.add_child(label('s', 'sm-meta'));
        refreshHead.add_child(this._customBox);
        page.add_child(refreshHead);
        this._refreshSeg = new Segmented([
            ...RefreshChoices.map(ms => ({value: ms, label: seconds(ms)})),
            {value: 'custom', label: 'Custom'},
        ], v => {
            if (v === 'custom') {
                this._customMode = true;
                this.syncSettings();
                this._customEntry.grab_key_focus();
            } else {
                this._customMode = false;
                ext.setInterval(v);
            }
        });
        page.add_child(this._refreshSeg);

        page.add_child(label('Position in the bar', 'sm-glabel', {x_expand: true}));
        this._placeSeg = new Segmented([
            {value: Placement.Left, label: 'Left'},
            {value: Placement.Center, label: 'Center'},
            {value: Placement.Right, label: 'Right'},
        ], v => ext.setPlacement(v));
        page.add_child(this._placeSeg);
        return page;
    }

    // Label on the left, control on the right; nested rows get guide lines.
    _settingRow(text, control, depth) {
        const row = hbox('sm-srow', {x_expand: true});
        for (let i = 0; i < depth; i++)
            row.add_child(new St.Widget({style_class: 'sm-guide', y_expand: true}));
        row.add_child(label(text, 'sm-srow-label', {x_expand: true}));
        control.y_align = Clutter.ActorAlign.CENTER;
        row.add_child(control);
        return row;
    }

    _applyCustom() {
        const s = Number(this._customEntry.text.trim().replace(',', '.'));
        if (!Number.isFinite(s) || s <= 0) {
            this._customEntry.text = seconds(this._ext.config.IntervalMs);
            return;
        }
        const ms = Math.round(clamp(s, 0.1, 60) * 1000);
        this._customEntry.text = seconds(ms);
        this._ext.setInterval(ms);
    }

    // ---------------- state ----------------

    syncSettings() {
        const cfg = this._ext.config;
        for (const [key, {sw}] of Object.entries(this._switches))
            sw.setState(cfg[key]);

        // Sub-options stay visible but go quiet while their parent is off.
        const enable = (row, control, on) => {
            row.ease({opacity: on ? 255 : 102, duration: Motion.Sub, mode: Motion.Ease});
            control.reactive = on;
            control.can_focus = on;
        };
        const shown = cfg.ShowSystem || cfg.ShowOverlay; // details apply to either
        for (const key of ['ShowTemps', 'ShowBars'])
            enable(this._switches[key].row, this._switches[key].sw, shown);
        enable(this._switches.OverlayMini.row, this._switches.OverlayMini.sw, cfg.ShowOverlay);
        enable(this._opacityRow, this._opacity, cfg.ShowOverlay);
        this._opacity.setValue((cfg.OverlayOpacity - 0.2) / 0.8);
        this._opacityValue.text = `${Math.round(cfg.OverlayOpacity * 100)}%`;

        this._unitSeg.setValue(cfg.Unit);
        const custom = this._customMode || !RefreshChoices.includes(cfg.IntervalMs);
        this._refreshSeg.setValue(custom ? 'custom' : cfg.IntervalMs);
        this._customBox.ease({opacity: custom ? 255 : 0, duration: 160, mode: Motion.Ease});
        this._customBox.reactive = custom;
        this._customEntry.reactive = custom;
        if (!this._customEntry.clutter_text.has_key_focus())
            this._customEntry.text = seconds(cfg.IntervalMs);
        this._placeSeg.setValue(cfg.Placement);
        this._rate.text = `every ${seconds(cfg.IntervalMs)} s`;
    }

    // Opening always starts on the monitor page.
    reset() {
        this._customMode = false;
        this.showPage('monitor', false);
    }

    // Height eases by distance, pages cross-fade and slide 8 px in reading direction.
    showPage(page, animate = true) {
        if (page === 'settings')
            this.syncSettings();
        const incoming = page === 'monitor' ? this._monitor : this._settings;
        const outgoing = page === 'monitor' ? this._settings : this._monitor;
        const dir = page === 'settings' ? 1 : -1;
        const from = this.height;
        this._page = page;

        incoming.remove_all_transitions();
        outgoing.remove_all_transitions();
        this.remove_transition('height');
        const [, to] = incoming.get_preferred_height(this.width || -1);

        if (!animate || !this.mapped) {
            outgoing.hide();
            incoming.show();
            incoming.opacity = 255;
            incoming.translation_x = 0;
            this.height = -1;
            return;
        }

        incoming.show();
        incoming.opacity = 0;
        incoming.translation_x = 8 * dir;
        incoming.ease({opacity: 255, translation_x: 0, duration: 220, mode: Motion.Ease});
        outgoing.ease({
            opacity: 0,
            translation_x: -8 * dir,
            duration: 160,
            mode: Motion.Ease,
            onComplete: () => {
                if (this._page !== (outgoing === this._monitor ? 'monitor' : 'settings'))
                    outgoing.hide();
                outgoing.translation_x = 0;
            },
        });
        const duration = Math.round(clamp(Math.abs(to - from) * 0.9, 160, 260));
        this.height = from;
        this.ease({
            height: to,
            duration,
            mode: Motion.Ease,
            onComplete: () => {
                this.height = -1;
            },
        });
        if (page === 'settings') {
            this._syncLaterId ||= later(() => {
                this._syncLaterId = 0;
                this.syncSettings();
            });
        }
    }

    // The chart and the two figures above it, for the chosen graph.
    _updateGraph(animate, dur) {
        const ext = this._ext, sys = ext.sys, h = ext.history, unit = ext.config.Unit;
        const kind = ext.config.MenuGraph;
        this._title.text = `${GraphTitles[kind] ?? 'Network'}, last minute`;
        this._graphSeg.setValue(kind, animate);
        this._downGlyph.visible = this._upGlyph.visible = kind === GraphKind.Network;

        const pct = v => (v === null ? ['–', ''] : [String(Math.round(v)), '%']);
        const temp = t => (t === null ? ['', ''] : [String(Math.round(t)), '°C']);
        let left, right, leftHeat = null, rightHeat = null;
        const main = sys.Gpus.find(g => g.kind !== 'intel') ?? sys.Gpus[0];
        const gb = b => (b / 1024 ** 3).toFixed(1);

        switch (kind) {
        case GraphKind.Cpu:
            left = pct(sys.CpuPct);
            right = temp(sys.CpuTemp);
            rightHeat = sys.CpuTemp;
            this._trace.showLines(kind, [h.Cpu], 0, 100, '100%', '0%', dur);
            break;
        case GraphKind.Gpu:
            left = main?.Asleep ? ['Asleep', ''] : pct(sys.GpuPct);
            right = main?.Asleep ? ['', ''] : temp(sys.GpuTemp);
            rightHeat = main?.Asleep ? null : sys.GpuTemp;
            this._trace.showLines(kind, [h.Gpu], 0, 100, '100%', '0%', dur);
            break;
        case GraphKind.Ram:
            left = pct(sys.RamPct);
            right = [gb(sys.RamUsed), `of ${gb(sys.RamTotal)} GB`];
            this._trace.showLines(kind, [h.Ram], 0, 100, '100%', '0%', dur);
            break;
        case GraphKind.Disk: {
            const space = ext.diskSpace();
            left = pct(sys.DiskPct);
            right = space ? [gb(space.Free), 'GB free'] : ['', ''];
            this._trace.showLines(kind, [h.Disk], 0, 100, '100%', '0%', dur);
            break;
        }
        case GraphKind.Temp:
            left = sys.CpuTemp === null ? ['–', ''] : [String(Math.round(sys.CpuTemp)), '°C CPU'];
            // "off" only for a GPU that is asleep; no GPU or no sensor is just no reading.
            if (main?.Asleep)
                right = ['off', 'GPU'];
            else if (sys.GpuTemp === null)
                right = ['–', 'GPU'];
            else
                right = [String(Math.round(sys.GpuTemp)), '°C GPU'];
            leftHeat = sys.CpuTemp;
            rightHeat = main?.Asleep ? null : sys.GpuTemp;
            this._trace.showLines(kind, [h.CpuTemp, h.GpuTemp], 30, 100, '100 °C', '30 °C', dur);
            break;
        default: {
            left = speedParts(ext.net.DownBps, unit);
            right = speedParts(ext.net.UpBps, unit);
            const floor = 16 * 1024;
            this._trace.showNetwork(h.Down, h.Up, niceScale(Math.max(...h.Down, floor), unit),
                niceScale(Math.max(...h.Up, floor), unit), dur);
        }
        }
        [this._downNum.text, this._downUnit.text] = left;
        [this._upNum.text, this._upUnit.text] = right;
        setHeatClass(this._downNum, leftHeat);
        setHeatClass(this._upNum, rightHeat);
    }

    // Disks: name, read and write speed, free space, and how busy each one is.
    _updateDisks(disks, dur, pal) {
        const key = disks.map(d => d.Id).join(',') || 'none';
        if (key !== this._diskKey) {
            this._diskKey = key;
            this._diskRows.destroy_all_children();
            this._diskRowList = [];
            for (let i = 0; i < Math.max(1, disks.length); i++)
                this._diskRowList.push(this._row(this._diskRows, '', true));
        }
        if (disks.length === 0) {
            const r = this._diskRowList[0];
            r.name.text = 'Disk';
            r.value.clutter_text.set_markup(span('not available', pal.t3));
            r.meta.text = '';
            r.meta.visible = false;
            r.bar.setValue(0, 0, true);
            return;
        }
        const speed = bps => speedParts(bps, SpeedUnit.AutoBytes).join(' ');
        const gb = b => (b / 1024 ** 3).toFixed(1);
        disks.forEach((d, i) => {
            const r = this._diskRowList[i];
            r.name.text = d.Name;
            r.value.clutter_text.set_markup(
                `${span('R ', pal.t3)}${speed(d.ReadBps)}${span('  ·  ', pal.t2)}${span('W ', pal.t3)}${speed(d.WriteBps)}`);
            const meta = [];
            if (d.Free !== null)
                meta.push(`${gb(d.Free)} GB free of ${gb(d.Total)} GB`);
            else
                meta.push('not mounted');
            if (d.Usb)
                meta.push('USB');
            if (d.System)
                meta.push('system');
            r.meta.text = meta.join(' · ');
            r.meta.visible = true;
            r.bar.setValue(d.BusyPct, dur);
        });
    }

    // Called every tick while the menu is open, and once when it opens.
    update(animate = true) {
        const ext = this._ext;
        const {Unit, IntervalMs} = ext.config;
        const dur = animate ? readingDuration(IntervalMs) : 0;
        const pal = ext.palette;
        const net = ext.net, h = ext.history;

        if (this._trace.Palette !== pal)
            this._trace.setPalette(pal);
        this._updateGraph(animate, dur);

        this._todayDown.text = formatSize(ext.usage.Down);
        this._todayUp.text = formatSize(ext.usage.Up);

        const sys = ext.sys;
        const sep = span(' · ', pal.t2);
        const pct = v => `${Math.round(v)}%`;
        this._cpuRow.value.clutter_text.set_markup(sys.CpuTemp === null ? pct(sys.CpuPct)
            : `${pct(sys.CpuPct)}${sep}${heatSpan(`${Math.round(sys.CpuTemp)} °C`, sys.CpuTemp, pal)}`);
        this._cpuRow.bar.setValue(sys.CpuPct, dur);
        const gb = b => (b / 1024 ** 3).toFixed(1);
        this._ramRow.value.clutter_text.set_markup(
            `${gb(sys.RamUsed)} GB${span(` of ${gb(sys.RamTotal)} GB · `, pal.t2)}${pct(sys.RamPct)}`);
        this._ramRow.bar.setValue(sys.RamPct, dur);
        this._updateDisks(sys.Disks, dur, pal);

        if (this._gpuRowList.length !== Math.max(1, sys.Gpus.length)) {
            this._gpuRows.destroy_all_children();
            this._gpuRowList = [];
            for (let i = 0; i < Math.max(1, sys.Gpus.length); i++)
                this._gpuRowList.push(this._row(this._gpuRows, ''));
        }
        if (sys.Gpus.length === 0) {
            const r = this._gpuRowList[0];
            r.name.text = 'GPU';
            r.value.clutter_text.set_markup(span('not available', pal.t3));
            r.bar.setValue(0, 0, true);
        }
        sys.Gpus.forEach((g, i) => {
            const r = this._gpuRowList[i];
            r.name.text = g.name;
            if (g.Asleep)
                r.value.clutter_text.set_markup(span('Asleep', pal.t3));
            else if (g.kind === 'intel')
                r.value.clutter_text.set_markup(`${pct(g.Pct)}${span(' active', pal.t2)}`);
            else if (g.Temp === null)
                r.value.clutter_text.set_markup(pct(g.Pct));
            else
                r.value.clutter_text.set_markup(`${pct(g.Pct)}${sep}${heatSpan(`${Math.round(g.Temp)} °C`, g.Temp, pal)}`);
            r.bar.setValue(g.Pct, dur, g.Asleep);
        });

        if (this._ribbon.Palette !== pal)
            this._ribbon.setPalette(pal);
        this._ribbon.update(h.CpuTemp, h.GpuTemp, dur);
    }
}
