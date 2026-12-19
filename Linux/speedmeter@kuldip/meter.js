// Shell-independent parts of SpeedMeter: sampling, formatting, settings and
// today's usage. Only uses GLib/Gio so it can also be run under plain gjs.
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';

export const AppInfo = {
    Name: 'SpeedMeter',
    Version: '2.2.0',
};

// ~/.config/SpeedMeter - settings and today's usage
export function dataDir() {
    return GLib.build_filenamev([GLib.get_user_config_dir(), AppInfo.Name]);
}

export const SpeedUnit = {
    AutoBytes: 'AutoBytes',
    AutoBits: 'AutoBits',
    Kbps: 'Kbps',
    Mbps: 'Mbps',
    KBps: 'KBps',
    MBps: 'MBps',
};

// Where the widget sits in the top bar.
export const Placement = {
    Right: 'Right',   // next to the status icons (like the Windows tray)
    Center: 'Center', // next to the clock
    Left: 'Left',     // after Activities
};

// ------------------------------------------------------------------
// Network speed sampling (from /proc/net/dev)
// ------------------------------------------------------------------
export class NetMonitor {
    constructor() {
        this._last = new Map(); // interface -> [rx, tx]
        this._physical = new Map(); // interface -> bool (cached)
        this._lastTime = GLib.get_monotonic_time() / 1e6;

        this.DownBps = 0; // bytes per second
        this.UpBps = 0;
        this.LastDownBytes = 0; // bytes transferred since the previous sample
        this.LastUpBytes = 0;
    }

    // Real hardware (Ethernet, Wi-Fi, USB tethering) has a "device" link in
    // sysfs. Loopback, VPN tunnels, bridges, Docker/VM interfaces don't - and
    // VPN traffic would otherwise be counted twice (tunnel + Wi-Fi).
    _isPhysical(name) {
        let p = this._physical.get(name);
        if (p === undefined) {
            p = GLib.file_test(`/sys/class/net/${name}/device`, GLib.FileTest.EXISTS);
            this._physical.set(name, p);
        }
        return p;
    }

    static readCounters() {
        const counters = new Map();
        let text;
        try {
            const [ok, bytes] = GLib.file_get_contents('/proc/net/dev');
            if (!ok)
                return counters;
            text = new TextDecoder().decode(bytes);
        } catch {
            return counters;
        }
        // "  wlan0: rxBytes rxPackets ... (8 fields) txBytes ..."
        for (const line of text.split('\n').slice(2)) {
            const colon = line.indexOf(':');
            if (colon < 0)
                continue;
            const name = line.substring(0, colon).trim();
            const f = line.substring(colon + 1).trim().split(/\s+/);
            if (f.length < 9)
                continue;
            counters.set(name, [Number(f[0]), Number(f[8])]);
        }
        return counters;
    }

    sample(counters = NetMonitor.readCounters()) {
        const now = GLib.get_monotonic_time() / 1e6;
        const dt = now - this._lastTime;
        this._lastTime = now;

        const names = [...counters.keys()].filter(n => n !== 'lo');
        let counted = names.filter(n => this._isPhysical(n));
        if (counted.length === 0)
            counted = names; // e.g. inside a container: no physical NICs at all

        let dDown = 0, dUp = 0;
        const seen = new Set();
        for (const name of counted) {
            const [rx, tx] = counters.get(name);
            seen.add(name);
            const prev = this._last.get(name);
            if (prev) {
                const a = rx - prev[0], b = tx - prev[1];
                if (a > 0)
                    dDown += a; // counters can reset; ignore negatives
                if (b > 0)
                    dUp += b;
            }
            this._last.set(name, [rx, tx]);
        }

        for (const k of [...this._last.keys()]) {
            if (!seen.has(k)) {
                this._last.delete(k);
                this._physical.delete(k);
            }
        }

        this.LastDownBytes = dDown;
        this.LastUpBytes = dUp;
        if (dt > 0.05) {
            this.DownBps = dDown / dt;
            this.UpBps = dUp / dt;
        }
    }

    static format(bytesPerSec, unit) {
        switch (unit) {
        case SpeedUnit.Kbps: return `${fixed(bytesPerSec * 8 / 1000)} Kbps`;
        case SpeedUnit.Mbps: return `${fixed(bytesPerSec * 8 / 1000000)} Mbps`;
        case SpeedUnit.KBps: return `${fixed(bytesPerSec / 1024)} KB/s`;
        case SpeedUnit.MBps: return `${fixed(bytesPerSec / (1024 * 1024))} MB/s`;
        }

        const bits = unit === SpeedUnit.AutoBits;
        let v = bits ? bytesPerSec * 8 : bytesPerSec;
        const units = bits
            ? ['bps', 'Kbps', 'Mbps', 'Gbps']
            : ['B/s', 'KB/s', 'MB/s', 'GB/s'];
        const step = bits ? 1000 : 1024;
        let i = 0;
        while (v >= 1000 && i < units.length - 1) {
            v /= step;
            i++;
        }
        const num = i === 0 || v >= 100 ? v.toFixed(0) : v.toFixed(1);
        return `${num} ${units[i]}`;
    }

    // Widest text a unit can produce, used to keep the widget a fixed width.
    static widestSample(unit) {
        switch (unit) {
        case SpeedUnit.Kbps: return '888888 Kbps'; // up to ~1 Gbps
        case SpeedUnit.Mbps: return '8888 Mbps';
        case SpeedUnit.KBps: return '888888 KB/s';
        case SpeedUnit.MBps: return '8888 MB/s';
        default: return '888.8 Kbps';
        }
    }
}

// Value and unit separately (the widget lays them out in columns).
const KB = 1024, MB = KB * 1024, GB = MB * 1024;
const UnitScales = {
    [SpeedUnit.AutoBytes]: b => (b < 1000 ? [b, 'B/s', 1] : b < 1000 * KB ? [b / KB, 'KB/s', KB]
        : b < 1000 * MB ? [b / MB, 'MB/s', MB] : [b / GB, 'GB/s', GB]),
    [SpeedUnit.AutoBits]: b => {
        const x = b * 8;
        return x < 1e3 ? [x, 'bps', 1 / 8] : x < 1e6 ? [x / 1e3, 'Kbps', 1e3 / 8]
            : x < 1e9 ? [x / 1e6, 'Mbps', 1e6 / 8] : [x / 1e9, 'Gbps', 1e9 / 8];
    },
    [SpeedUnit.Kbps]: b => [b * 8 / 1e3, 'Kbps', 1e3 / 8],
    [SpeedUnit.Mbps]: b => [b * 8 / 1e6, 'Mbps', 1e6 / 8],
    [SpeedUnit.KBps]: b => [b / KB, 'KB/s', KB],
    [SpeedUnit.MBps]: b => [b / MB, 'MB/s', MB],
};

function speedNumber(v, u) {
    if (u === 'B/s' || u === 'bps')
        return String(Math.round(v));
    if (v < 10 && ['MB/s', 'Mbps', 'GB/s', 'Gbps'].includes(u))
        return v.toFixed(2);
    return v < 100 ? v.toFixed(1) : String(Math.round(v));
}

// [number, unit], e.g. ['15.3', 'MB/s']
export function speedParts(bytesPerSec, unit) {
    const [v, u] = (UnitScales[unit] ?? UnitScales[SpeedUnit.AutoBytes])(bytesPerSec);
    return [speedNumber(v, u), u];
}

// Widest number a unit shows, to keep columns from jumping.
export function widestSpeedNumber(unit) {
    return unit === SpeedUnit.Kbps ? '888888' : unit === SpeedUnit.KBps ? '88888' : '888.8';
}

// A round chart ceiling at or above `bytesPerSec`: {bytes, label}.
export function niceScale(bytesPerSec, unit) {
    const [v, u, f] = (UnitScales[unit] ?? UnitScales[SpeedUnit.AutoBytes])(bytesPerSec);
    const e = Math.pow(10, Math.floor(Math.log10(Math.max(v, 1e-9))));
    const step = [1, 2, 4, 5, 8, 10].find(m => m * e >= v * 0.999) * e;
    return {bytes: step * f, label: `${Number(step.toPrecision(3))} ${u}`};
}

// Today's totals: "6.41 GB" / "661 MB"
export function formatSize(bytes) {
    if (bytes >= GB)
        return `${(bytes / GB).toFixed(bytes >= 100 * GB ? 1 : 2)} GB`;
    if (bytes >= MB)
        return `${Math.round(bytes / MB)} MB`;
    return `${Math.round(bytes / KB)} KB`;
}

// One rule everywhere: 0 normal, 1 warm from 70 °C, 2 hot from 88 °C.
export function heatLevel(celsius) {
    if (celsius === null || celsius === undefined)
        return 0;
    return celsius >= 88 ? 2 : celsius >= 70 ? 1 : 0;
}

// The last minute of readings, for the menu's chart and the heat ribbon.
// null means no reading (no sensor, or the GPU asleep).
export const HistoryKeys = ['Down', 'Up', 'CpuTemp', 'GpuTemp', 'Cpu', 'Gpu', 'Ram', 'Disk'];

const historyBlank = key => (key === 'Down' || key === 'Up' ? 0 : null);

export class History {
    constructor(length = 61) {
        this.Length = length;
        for (const key of HistoryKeys)
            this[key] = new Array(length).fill(historyBlank(key));
    }

    // Samples that cover a minute at this refresh interval (61 at 1 s). The
    // chart needs at least 3: one hidden to slide in from, plus a line.
    static lengthFor(intervalMs) {
        return Math.max(3, Math.ceil(60000 / intervalMs) + 1);
    }

    // Changes the length, keeping the newest readings (padded with blanks at
    // the old end when it grows).
    resize(length) {
        if (length === this.Length)
            return;
        for (const key of HistoryKeys) {
            const kept = this[key].slice(-length);
            this[key] = new Array(length - kept.length).fill(historyBlank(key)).concat(kept);
        }
        this.Length = length;
    }

    // values: {Down, Up, CpuTemp, GpuTemp, Cpu, Gpu, Ram, Disk}
    push(values) {
        for (const key of HistoryKeys) {
            this[key].push(values[key] ?? null);
            this[key].shift();
        }
    }
}

// Which graph the menu shows.
export const GraphKind = {
    Network: 'Network',
    Cpu: 'Cpu',
    Gpu: 'Gpu',
    Ram: 'Ram',
    Disk: 'Disk',
    Temp: 'Temp',
};

// Fixed units: more decimals for small values so slow traffic doesn't read as 0.
function fixed(v) {
    if (v === 0)
        return '0';
    if (v < 10)
        return v.toFixed(2);
    if (v < 100)
        return v.toFixed(1);
    return v.toFixed(0);
}

// ------------------------------------------------------------------
// CPU / GPU / RAM / disk sampling (optional, off by default)
// ------------------------------------------------------------------
function readText(path) {
    try {
        const [ok, bytes] = GLib.file_get_contents(path);
        return ok ? new TextDecoder().decode(bytes) : null;
    } catch {
        return null;
    }
}

function readNumber(path) {
    const t = readText(path);
    const n = t === null ? NaN : Number(t.trim());
    return Number.isFinite(n) ? n : null;
}

function clampPct(v) {
    return Math.max(0, Math.min(100, v));
}

function listDir(path) {
    const names = [];
    try {
        const dir = GLib.Dir.open(path, 0);
        for (let name; (name = dir.read_name()) !== null;)
            names.push(name);
        dir.close();
    } catch {
        // missing: no entries
    }
    return names.sort();
}

// First tempN_input in a hwmon folder whose label is one of `labels`
// (in order of preference), else temp1_input.
function hwmonTemp(dir, labels = []) {
    const inputs = listDir(dir).filter(n => /^temp\d+_input$/.test(n));
    const labelOf = n => readText(`${dir}/${n.replace('_input', '_label')}`)?.trim();
    for (const want of labels) {
        const hit = inputs.find(n => labelOf(n) === want);
        if (hit)
            return `${dir}/${hit}`;
    }
    return inputs.includes('temp1_input') ? `${dir}/temp1_input` : null;
}

// CPU package temperature: Intel coretemp, AMD k10temp/zenpower, ARM
// cpu_thermal; falls back to the matching thermal zone.
function findCpuTempFile() {
    const drivers = {
        coretemp: ['Package id 0'],
        k10temp: ['Tdie', 'Tctl'],
        zenpower: ['Tdie', 'Tctl'],
        cpu_thermal: [],
    };
    for (const h of listDir('/sys/class/hwmon')) {
        const dir = `/sys/class/hwmon/${h}`;
        const labels = drivers[readText(`${dir}/name`)?.trim()];
        const file = labels && hwmonTemp(dir, labels);
        if (file)
            return file;
    }
    for (const z of listDir('/sys/class/thermal')) {
        const type = readText(`/sys/class/thermal/${z}/type`)?.trim();
        if (['x86_pkg_temp', 'TCPU', 'cpu-thermal'].includes(type))
            return `/sys/class/thermal/${z}/temp`;
    }
    return null;
}

// Millidegrees in sysfs -> °C
function readTemp(file) {
    const v = file ? readNumber(file) : null;
    return v === null || v <= 0 ? null : v / 1000;
}

// Runtime power management: "suspended" (or "suspending") means the card is
// powered down. No file (no runtime PM) counts as awake.
function isAsleep(g) {
    const status = readText(g.powerFile)?.trim();
    g.Asleep = status !== undefined && status !== 'active';
    return g.Asleep;
}

// GPUs whose load can be read cheaply: AMD and Intel from sysfs, NVIDIA
// through nvidia-smi (only while the card is awake, so we never wake it).
function findGpus() {
    const gpus = [];
    const cards = listDir('/sys/class/drm').filter(n => /^card\d+$/.test(n));

    const hasNvidiaSmi = GLib.find_program_in_path('nvidia-smi') !== null;
    for (const card of cards) {
        const dev = `/sys/class/drm/${card}/device`;
        const vendor = readText(`${dev}/vendor`)?.trim();
        if (vendor === '0x1002' && GLib.file_test(`${dev}/gpu_busy_percent`, GLib.FileTest.EXISTS)) {
            const hwmon = listDir(`${dev}/hwmon`)[0];
            gpus.push({
                kind: 'amd', name: 'AMD GPU', busyFile: `${dev}/gpu_busy_percent`, powerFile: `${dev}/power/runtime_status`,
                Pct: 0, tempFile: hwmon ? hwmonTemp(`${dev}/hwmon/${hwmon}`, ['edge']) : null, Temp: null, Asleep: false,
            });
        } else if (vendor === '0x8086') {
            // Busy = time not spent in the RC6 power-saving state (i915 or xe driver).
            const idleFile = [`/sys/class/drm/${card}/gt/gt0/rc6_residency_ms`, `${dev}/tile0/gt0/gtidle/idle_residency_ms`]
                .find(f => GLib.file_test(f, GLib.FileTest.EXISTS));
            if (idleFile)
                gpus.push({kind: 'intel', name: 'Intel GPU', idleFile, history: [], Pct: 0, Temp: null}); // no sensor of its own
        } else if (vendor === '0x10de' && hasNvidiaSmi) {
            // "device" links to ../../../0000:01:00.0 - the PCI address nvidia-smi takes.
            let busId;
            try {
                busId = GLib.path_get_basename(Gio.File.new_for_path(dev)
                    .query_info('standard::symlink-target', Gio.FileQueryInfoFlags.NOFOLLOW_SYMLINKS, null)
                    .get_symlink_target());
            } catch {
                continue;
            }
            gpus.push({
                kind: 'nvidia', name: 'NVIDIA GPU', busId, powerFile: `${dev}/power/runtime_status`,
                running: false, proc: null, timeoutId: 0, lastQuery: 0, Pct: 0, Temp: null, Asleep: false,
            });
        }
    }
    return gpus;
}

const NvidiaSmiTimeoutMs = 3000;

export class SystemMonitor {
    constructor() {
        this.CpuPct = 0;
        this.RamPct = 0;
        this.RamUsed = 0; // bytes
        this.RamTotal = 0;
        this.DiskPct = 0; // busiest physical disk, % of time doing I/O
        this.Disks = []; // per disk: {Id, Name, Usb, ReadBps, WriteBps, BusyPct, Free, Total, System}
        this.GpuPct = null; // the discrete GPU if there is one; null if none can be read
        this.CpuTemp = null; // °C, null if there's no sensor
        this.GpuTemp = null; // same GPU as GpuPct
        this.Gpus = findGpus(); // [{kind, name, Pct, Temp, Asleep}]
        this._cpuTempFile = findCpuTempFile();

        this._cpu = null; // [busy, total] jiffies
        this._disks = new Map(); // disk -> [io_ticks (ms), sectors read, sectors written]
        this._diskInfo = new Map(); // disk -> {Name, Usb}
        this._diskSpace = new Map(); // disk -> {Free, Total, System}
        this._diskSpaceTime = 0;
        this._diskTime = 0;
        this._physicalDisk = new Map();
        this._cancellable = new Gio.Cancellable();
    }

    destroy() {
        this._cancellable.cancel();
        for (const g of this.Gpus) {
            if (g.timeoutId)
                GLib.source_remove(g.timeoutId);
            g.timeoutId = 0;
            g.proc?.force_exit();
            g.proc = null;
        }
    }

    sample() {
        this._sampleCpu();
        this._sampleRam();
        this._sampleDisks();
        for (const g of this.Gpus)
            this._sampleGpu(g);
        // Intel's number is "time awake" rather than real load, so a discrete card wins.
        const main = this.Gpus.find(g => g.kind !== 'intel') ?? this.Gpus[0];
        this.GpuPct = main ? main.Pct : null;
        this.GpuTemp = main ? main.Temp : null;
        this.CpuTemp = readTemp(this._cpuTempFile);
    }

    _sampleCpu() {
        // "cpu  user nice system idle iowait irq softirq steal ..."
        const line = readText('/proc/stat')?.split('\n', 1)[0];
        if (!line?.startsWith('cpu '))
            return;
        const f = line.trim().split(/\s+/).slice(1, 9).map(Number);
        const total = f.reduce((a, b) => a + b, 0);
        const busy = total - f[3] - (f[4] ?? 0);
        if (this._cpu && total > this._cpu[1])
            this.CpuPct = clampPct(100 * (busy - this._cpu[0]) / (total - this._cpu[1]));
        this._cpu = [busy, total];
    }

    _sampleRam() {
        const text = readText('/proc/meminfo');
        if (!text)
            return;
        const kb = key => Number(new RegExp(`^${key}:\\s+(\\d+)`, 'm').exec(text)?.[1] ?? NaN) * 1024;
        const total = kb('MemTotal'), avail = kb('MemAvailable');
        if (!(total > 0) || !Number.isFinite(avail))
            return;
        this.RamTotal = total;
        this.RamUsed = total - avail;
        this.RamPct = clampPct(100 * this.RamUsed / total);
    }

    _isPhysicalDisk(name) {
        let p = this._physicalDisk.get(name);
        if (p === undefined) {
            p = isPhysicalDisk(name);
            this._physicalDisk.set(name, p);
        }
        return p;
    }

    _sampleDisks() {
        const text = readText('/proc/diskstats');
        if (!text)
            return;
        const now = GLib.get_monotonic_time() / 1000;
        const dt = now - this._diskTime;
        this._diskTime = now;

        // "major minor name reads merged sectors-read ms writes merged sectors-written ms in-flight io-ticks ..."
        const rows = [];
        for (const line of text.split('\n')) {
            const f = line.trim().split(/\s+/);
            if (f.length < 13 || !this._isPhysicalDisk(f[2]))
                continue;
            if (Number(readText(`/sys/block/${f[2]}/size`)) === 0)
                continue; // an empty card reader slot
            rows.push(f);
        }
        // Free space every 5 s, or at once when a drive is plugged in.
        const ids = rows.map(f => f[2]);
        if (now - this._diskSpaceTime > 5000 || ids.some(id => !this._disks.has(id))) {
            this._diskSpaceTime = now;
            this._diskSpace = diskSpaceByDisk(ids);
        }

        let busiest = 0;
        const disks = [];
        const seen = new Set();
        for (const f of rows) {
            const id = f[2];
            seen.add(id);
            const cur = [Number(f[12]), Number(f[5]), Number(f[9])];
            const prev = this._disks.get(id);
            let busy = 0, read = 0, write = 0;
            if (prev && dt > 0) {
                const sec = dt / 1000;
                if (cur[0] >= prev[0])
                    busy = clampPct(100 * (cur[0] - prev[0]) / dt);
                // diskstats counts 512-byte sectors whatever the hardware uses
                if (cur[1] >= prev[1])
                    read = (cur[1] - prev[1]) * 512 / sec;
                if (cur[2] >= prev[2])
                    write = (cur[2] - prev[2]) * 512 / sec;
            }
            this._disks.set(id, cur);
            busiest = Math.max(busiest, busy);
            let info = this._diskInfo.get(id);
            if (!info) {
                info = diskInfo(id);
                this._diskInfo.set(id, info);
            }
            const space = this._diskSpace.get(id);
            disks.push({
                Id: id, Name: info.Name, Usb: info.Usb, ReadBps: read, WriteBps: write, BusyPct: busy,
                Free: space?.Free ?? null, Total: space?.Total ?? null, System: Boolean(space?.System),
            });
        }
        for (const id of [...this._disks.keys()]) {
            if (!seen.has(id)) {
                this._disks.delete(id);
                this._diskInfo.delete(id); // a different drive may come back under this name
            }
        }
        // The disk with / first, then internal before USB, then by name.
        disks.sort((a, b) => (b.System - a.System) || (a.Usb - b.Usb) || a.Id.localeCompare(b.Id));
        this.Disks = disks;
        this.DiskPct = busiest;
    }

    _sampleGpu(g) {
        if (g.kind === 'amd') {
            // Reading the load or the sensor of a runtime-suspended card can wake
            // it (dGPU on hybrid laptops, older kernels), so leave a sleeping one be.
            if (isAsleep(g)) {
                g.Pct = 0;
                g.Temp = null;
                return;
            }
            g.Pct = clampPct(readNumber(g.busyFile) ?? 0);
            g.Temp = readTemp(g.tempFile);
        } else if (g.kind === 'intel') {
            // The counter advances in bursts, so measure over the last ~2 s.
            const idle = readNumber(g.idleFile);
            const now = GLib.get_monotonic_time() / 1000;
            if (idle === null)
                return;
            g.history.push([idle, now]);
            while (g.history.length > 2 && now - g.history[1][1] >= 2000)
                g.history.shift();
            const [idle0, t0] = g.history[0];
            if (now > t0 && idle >= idle0)
                g.Pct = clampPct(100 - 100 * (idle - idle0) / (now - t0));
        } else if (g.kind === 'nvidia') {
            this._sampleNvidia(g);
        }
    }

    // nvidia-smi is too slow to call every tick, so it runs in the background
    // at most every 2 s; a sleeping card (hybrid laptops) is left asleep.
    _sampleNvidia(g) {
        if (isAsleep(g)) {
            g.Pct = 0;
            g.Temp = null;
            return;
        }
        const now = GLib.get_monotonic_time();
        if (g.running || now - g.lastQuery < 2 * GLib.USEC_PER_SEC)
            return;
        g.running = true;
        g.lastQuery = now;
        try {
            const proc = Gio.Subprocess.new(
                ['nvidia-smi', `--id=${g.busId}`, '--query-gpu=utilization.gpu,temperature.gpu,name', '--format=csv,noheader,nounits'],
                Gio.SubprocessFlags.STDOUT_PIPE | Gio.SubprocessFlags.STDERR_SILENCE);
            g.proc = proc;
            // A hung nvidia-smi would otherwise keep g.running set forever.
            g.timeoutId = GLib.timeout_add(GLib.PRIORITY_DEFAULT, NvidiaSmiTimeoutMs, () => {
                g.timeoutId = 0;
                g.proc = null;
                g.running = false;
                proc.force_exit();
                return GLib.SOURCE_REMOVE;
            });
            proc.communicate_utf8_async(null, this._cancellable, (p, res) => {
                // Killed by the timeout: a newer query may be running by now.
                if (g.proc !== proc)
                    return;
                g.proc = null;
                if (g.timeoutId) {
                    GLib.source_remove(g.timeoutId);
                    g.timeoutId = 0;
                }
                g.running = false;
                try {
                    const [, out] = p.communicate_utf8_finish(res);
                    const [pct, temp, ...name] = (out ?? '').trim().split(',');
                    const num = v => (v === undefined || v.trim() === '' ? NaN : Number(v));
                    if (Number.isFinite(num(pct)))
                        g.Pct = clampPct(num(pct));
                    g.Temp = num(temp) > 0 ? num(temp) : null;
                    if (name.length)
                        g.name = name.join(',').trim();
                } catch {
                    // cancelled, or nvidia-smi failed: keep the last value
                }
            });
        } catch {
            g.running = false;
        }
    }

    static formatPct(v) {
        return v === null ? '–' : `${Math.round(v)}%`;
    }

    static formatTemp(c, unit = '°C') {
        return c === null ? '–' : `${Math.round(c)}${unit}`;
    }
}

// A disk's display name (model, with the vendor for USB drives) and whether
// it's connected over USB.
function diskInfo(id) {
    const clean = t => (t ?? '').replace(/\s+/g, ' ').trim();
    const model = clean(readText(`/sys/block/${id}/device/model`));
    const vendor = clean(readText(`/sys/block/${id}/device/vendor`));
    let usb = false;
    try {
        const target = Gio.File.new_for_path(`/sys/block/${id}`)
            .query_info('standard::symlink-target', Gio.FileQueryInfoFlags.NOFOLLOW_SYMLINKS, null)
            .get_symlink_target() ?? '';
        usb = /\/usb\d*\//.test(target);
    } catch {
        // not a link: treat as internal
    }
    let name = model || id;
    if (vendor && model && !model.toLowerCase().startsWith(vendor.toLowerCase()) && vendor !== 'ATA')
        name = `${vendor} ${model}`;
    return {Name: name, Usb: usb};
}

// Real disks have a "device" link in /sys/block; loop, zram and device-mapper
// don't. eMMC boot / RPMB areas and optical drives have one but aren't
// storage anyone picks.
export function isPhysicalDisk(name) {
    if (/boot\d+$|rpmb$/.test(name) || /^sr\d/.test(name))
        return false;
    return GLib.file_test(`/sys/block/${name}/device`, GLib.FileTest.EXISTS);
}

// Kernel name of a mount source: "/dev/mapper/vgubuntu-root" -> "dm-1",
// "/dev/nvme0n1p2" -> "nvme0n1p2". null if it isn't a block device.
function blockName(source) {
    let path = source;
    for (let i = 0; i < 8; i++) { // udev links ("/dev/mapper/x -> ../dm-1"), at most a few deep
        let target;
        try {
            target = GLib.file_read_link(path);
        } catch {
            break; // not a link
        }
        path = GLib.canonicalize_filename(target, GLib.path_get_dirname(path));
    }
    const name = GLib.path_get_basename(path);
    if (GLib.file_test(`/sys/class/block/${name}`, GLib.FileTest.EXISTS))
        return name;
    // /dev/mapper/<x> as a plain device node: find the dm device by its name.
    if (source.startsWith('/dev/mapper/')) {
        const want = source.slice(12);
        return listDir('/sys/block').find(d => d.startsWith('dm-') && readText(`/sys/block/${d}/dm/name`)?.trim() === want) ?? null;
    }
    return null;
}

// The partitions or whole disks a block device sits on: itself, or for
// device-mapper (LVM, LUKS, both stacked) the devices under it, recursively.
export function baseDevices(name, depth = 0) {
    const slaves = listDir(`/sys/class/block/${name}/slaves`);
    if (slaves.length === 0 || depth >= 8)
        return [name];
    return [...new Set(slaves.flatMap(s => baseDevices(s, depth + 1)))];
}

// Free / total space of each disk's mounted filesystems, and whether it holds /.
// disks: the disk ids the sampler shows (others, like loop devices, are skipped).
function diskSpaceByDisk(disks) {
    const byDisk = new Map();
    const text = readText('/proc/mounts');
    if (!text || disks.length === 0)
        return byDisk;
    // "nvme0n1p2" belongs to the disk that lists it under /sys/block/<disk>/
    const diskOf = dev => disks.find(d => dev === d || GLib.file_test(`/sys/block/${d}/${dev}`, GLib.FileTest.EXISTS));
    const seenMounts = new Set();
    for (const line of text.split('\n')) {
        const [source, rawMount] = line.split(' ');
        if (!source?.startsWith('/dev/') || !rawMount)
            continue;
        if (/^\/dev\/(loop|ram|zram)\d/.test(source))
            continue; // snap squashfs and the like: never one of our disks
        const name = blockName(source);
        if (!name)
            continue;
        const owners = [...new Set(baseDevices(name).map(diskOf).filter(Boolean))];
        if (owners.length === 0)
            continue;
        const mount = rawMount.replace(/\\([0-7]{3})/g, (m, o) => String.fromCharCode(parseInt(o, 8)));
        let space;
        for (const disk of owners) {
            // The same filesystem mounted twice (bind mounts, btrfs subvolumes) counts once.
            const key = `${disk}:${name}`;
            if (!seenMounts.has(key)) {
                seenMounts.add(key);
                space ??= diskSpace(mount);
                if (space) {
                    const entry = byDisk.get(disk) ?? {Free: 0, Total: 0, System: false};
                    entry.Free += space.Free;
                    entry.Total += space.Total;
                    byDisk.set(disk, entry);
                }
            }
            if (mount === '/' && byDisk.has(disk))
                byDisk.get(disk).System = true;
        }
    }
    return byDisk;
}

// Free / total space of the filesystem holding `path`, in bytes.
export function diskSpace(path = '/') {
    try {
        const info = Gio.File.new_for_path(path).query_filesystem_info('filesystem::size,filesystem::free', null);
        return {
            Total: info.get_attribute_uint64('filesystem::size'),
            Free: info.get_attribute_uint64('filesystem::free'),
        };
    } catch {
        return null;
    }
}

// ------------------------------------------------------------------
// Simple "Key=Value" files, same format as the Windows version
// ------------------------------------------------------------------
function readIni(name) {
    const values = new Map();
    try {
        const [ok, bytes] = GLib.file_get_contents(GLib.build_filenamev([dataDir(), name]));
        if (!ok)
            return values;
        for (const line of new TextDecoder().decode(bytes).split('\n')) {
            const eq = line.indexOf('=');
            if (eq <= 0)
                continue;
            values.set(line.substring(0, eq).trim(), line.substring(eq + 1).trim());
        }
    } catch {
        // missing or unreadable: use defaults
    }
    return values;
}

function writeIni(name, lines) {
    try {
        GLib.mkdir_with_parents(dataDir(), 0o755);
        GLib.file_set_contents(GLib.build_filenamev([dataDir(), name]), `${lines.join('\n')}\n`);
    } catch (e) {
        console.warn(`${AppInfo.Name}: could not write ${name}: ${e.message}`);
    }
}

function today() {
    return GLib.DateTime.new_now_local().format('%Y-%m-%d');
}

// ------------------------------------------------------------------
// Today's totals (counted while the extension runs, persisted across restarts)
// ------------------------------------------------------------------
export class DailyUsage {
    constructor() {
        this.Date = '';
        this.Down = 0;
        this.Up = 0;
    }

    static load() {
        const u = new DailyUsage();
        const v = readIni('usage.ini');
        u.Date = v.get('Date') ?? '';
        u.Down = parseCount(v.get('Down'));
        u.Up = parseCount(v.get('Up'));
        u._roll();
        return u;
    }

    // Starts a fresh count when the date changes.
    _roll() {
        const d = today();
        if (this.Date !== d) {
            this.Date = d;
            this.Down = 0;
            this.Up = 0;
        }
    }

    add(down, up) {
        this._roll();
        this.Down += down;
        this.Up += up;
    }

    save() {
        writeIni('usage.ini', [`Date=${this.Date}`, `Down=${this.Down}`, `Up=${this.Up}`]);
    }

    static formatBytes(bytes) {
        const units = ['B', 'KB', 'MB', 'GB', 'TB'];
        let v = bytes;
        let i = 0;
        while (v >= 1024 && i < units.length - 1) {
            v /= 1024;
            i++;
        }
        return `${i === 0 ? v.toFixed(0) : v.toFixed(2)} ${units[i]}`;
    }
}

function parseCount(s) {
    const n = Number(s);
    return Number.isSafeInteger(n) && n >= 0 ? n : 0;
}

// Ranges for the overlay's opacity (fraction) and size (scale).
export const OverlayLimits = {
    MinOpacity: 0.2,
    MinScale: 0.8,
    MaxScale: 1.8,
};

// ------------------------------------------------------------------
// Settings (~/.config/SpeedMeter/settings.ini)
// ------------------------------------------------------------------
export class Settings {
    constructor() {
        this.Unit = SpeedUnit.AutoBytes;
        this.IntervalMs = 1000;
        this.Placement = Placement.Right;
        this.ShowSystem = false; // CPU / GPU / RAM / disk next to the speeds
        this.ShowTemps = false; // ...with CPU and GPU temperatures
        this.ShowBars = false; // ...with a 0-100% bar for each
        this.ShowOverlay = false; // the same in a floating box on screen (independent of the taskbar)
        this.OverlayX = -1; // its position on screen; -1 = not placed yet
        this.OverlayY = -1;
        this.OverlayOpacity = 0.85;
        this.OverlayScale = 1; // size, dragged from its corner
        this.OverlayMini = false; // tiny bars that open up on hover
        this.MenuGraph = GraphKind.Network; // the menu's chart
    }

    static clampInterval(ms) {
        return Math.max(100, Math.min(60000, Math.round(ms)));
    }

    static load() {
        const s = new Settings();
        const v = readIni('settings.ini');
        if (Object.hasOwn(SpeedUnit, v.get('Unit') ?? ''))
            s.Unit = v.get('Unit');
        const n = parseInt(v.get('IntervalMs'), 10);
        if (!Number.isNaN(n))
            s.IntervalMs = Settings.clampInterval(n);
        if (Object.hasOwn(Placement, v.get('Placement') ?? ''))
            s.Placement = v.get('Placement');
        s.ShowSystem = v.get('ShowSystem') === 'true';
        s.ShowTemps = v.get('ShowTemps') === 'true';
        s.ShowBars = v.get('ShowBars') === 'true';
        s.ShowOverlay = v.get('ShowOverlay') === 'true';
        for (const key of ['OverlayX', 'OverlayY']) {
            const pos = parseInt(v.get(key), 10);
            if (pos >= 0)
                s[key] = pos;
        }
        const clamp = (v, min, max, fallback) => (Number.isFinite(v) ? Math.max(min, Math.min(max, v)) : fallback);
        s.OverlayOpacity = clamp(parseFloat(v.get('OverlayOpacity')), OverlayLimits.MinOpacity, 1, s.OverlayOpacity);
        s.OverlayScale = clamp(parseFloat(v.get('OverlayScale')), OverlayLimits.MinScale, OverlayLimits.MaxScale, s.OverlayScale);
        s.OverlayMini = v.get('OverlayMini') === 'true';
        if (Object.hasOwn(GraphKind, v.get('MenuGraph') ?? ''))
            s.MenuGraph = v.get('MenuGraph');
        return s;
    }

    save() {
        writeIni('settings.ini', [
            `Unit=${this.Unit}`,
            `IntervalMs=${this.IntervalMs}`,
            `Placement=${this.Placement}`,
            `ShowSystem=${this.ShowSystem}`,
            `ShowTemps=${this.ShowTemps}`,
            `ShowBars=${this.ShowBars}`,
            `ShowOverlay=${this.ShowOverlay}`,
            `OverlayX=${this.OverlayX}`,
            `OverlayY=${this.OverlayY}`,
            `OverlayOpacity=${this.OverlayOpacity.toFixed(2)}`,
            `OverlayScale=${this.OverlayScale.toFixed(2)}`,
            `OverlayMini=${this.OverlayMini}`,
            `MenuGraph=${this.MenuGraph}`,
        ]);
    }
}
