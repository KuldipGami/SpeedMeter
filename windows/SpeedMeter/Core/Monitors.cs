// Sampling: network, CPU, RAM, disk, GPUs and temperatures. Runs on a
// background thread; the UI only ever sees finished Snapshots.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using LibreHardwareMonitor.Hardware;

namespace SpeedMeter.Core;

public sealed record GpuReading(string Name, string Kind, double? Pct, double? Temp, bool Asleep);

// One physical disk: internal NVMe/SATA, a USB stick, an external SSD.
public sealed record DiskReading(string Id, string Name, bool Usb, double ReadBps, double WriteBps, double BusyPct,
    double? Free, double? Total, bool System);

// One reading of everything.
public sealed class Snapshot
{
    public double DownBps, UpBps;
    public long DownBytes, UpBytes; // since the previous snapshot
    public double CpuPct, RamPct, DiskPct;
    public double RamUsed, RamTotal; // bytes
    public double? CpuTemp;
    public bool CpuTempApprox; // ACPI zone instead of the real package sensor
    public double? GpuPct, GpuTemp; // the discrete GPU if there is one
    public bool GpuAsleep;
    public List<GpuReading> Gpus = new();
    public double? DiskFree, DiskTotal; // the system drive
    public List<DiskReading> Disks = new();
}

// The last minute of readings for the menu's chart and heat ribbon.
public sealed class History
{
    public const int Length = 61;
    public readonly double?[] Down = Fill(0), Up = Fill(0), CpuTemp = Fill(null), GpuTemp = Fill(null),
        Cpu = Fill(null), Gpu = Fill(null), Ram = Fill(null), Disk = Fill(null);

    static double?[] Fill(double? v) => Enumerable.Repeat(v, Length).ToArray();

    static void Push(double?[] a, double? v)
    {
        Array.Copy(a, 1, a, 0, a.Length - 1);
        a[^1] = v;
    }

    public void Push(Snapshot s)
    {
        Push(Down, s.DownBps);
        Push(Up, s.UpBps);
        Push(CpuTemp, s.CpuTemp);
        Push(GpuTemp, s.GpuAsleep ? null : s.GpuTemp);
        Push(Cpu, s.CpuPct);
        Push(Gpu, s.GpuAsleep ? null : s.GpuPct);
        Push(Ram, s.RamPct);
        Push(Disk, s.DiskPct);
    }
}

// Physical adapters only: VPN tunnels, Hyper-V switches and loopback would
// otherwise count the same traffic twice.
public sealed class NetMonitor
{
    readonly Dictionary<string, (long rx, long tx)> _last = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _lastTime;

    static bool Counted(NetworkInterface n)
    {
        if (n.OperationalStatus != OperationalStatus.Up)
            return false;
        if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Unknown)
            return false;
        string d = (n.Description + " " + n.Name).ToLowerInvariant();
        // WAN Miniports are the plumbing under dial-up / PPPoE / VPN links;
        // the PPP interface itself (counted) carries the same traffic.
        if (n.NetworkInterfaceType != NetworkInterfaceType.Ppp && d.Contains("wan miniport"))
            return false;
        foreach (var skip in new[] { "virtual", "hyper-v", "vpn", "tap-", "wintun", "wireguard", "loopback", "vethernet", "pseudo", "npcap", "bluetooth" })
        {
            if (d.Contains(skip))
                return false;
        }
        return true;
    }

    // PPPoE (common for DSL and fibre): the PPP interface counts the internet
    // traffic, and the Ethernet adapter under it counts the very same bytes
    // again, wrapped in PPPoE frames. The PPP interface is the one that means
    // "internet", so while one is up, Ethernet adapters with no IPv4 address of
    // their own (a PPPoE carrier has none, or only a 169.254 fallback) are left
    // out. An Ethernet adapter with a real address is a LAN in its own right
    // and still counts.
    static bool PppCarrier(NetworkInterface n)
    {
        if (n.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit))
            return false;
        try
        {
            foreach (var a in n.GetIPProperties().UnicastAddresses)
            {
                if (a.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                    continue;
                var b = a.Address.GetAddressBytes();
                if (!(b[0] == 169 && b[1] == 254))
                    return false;
            }
            return true;
        }
        catch (Exception)
        {
            return false; // can't tell: count it
        }
    }

    public void Sample(Snapshot s)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _lastTime;
        _lastTime = now;
        long dDown = 0, dUp = 0;
        var seen = new HashSet<string>();
        try
        {
            var counted = NetworkInterface.GetAllNetworkInterfaces().Where(Counted).ToList();
            bool ppp = counted.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Ppp);
            foreach (var n in counted)
            {
                if (ppp && PppCarrier(n))
                    continue;
                IPInterfaceStatistics st;
                try { st = n.GetIPStatistics(); } catch (Exception) { continue; }
                long rx = st.BytesReceived, tx = st.BytesSent;
                seen.Add(n.Id);
                if (_last.TryGetValue(n.Id, out var p))
                {
                    if (rx > p.rx) dDown += rx - p.rx; // counters can reset; ignore negatives
                    if (tx > p.tx) dUp += tx - p.tx;
                }
                _last[n.Id] = (rx, tx);
            }
        }
        catch (Exception)
        {
            // adapters changing under us: try again next tick
        }
        foreach (var k in _last.Keys.Where(k => !seen.Contains(k)).ToList())
            _last.Remove(k);

        s.DownBytes = dDown;
        s.UpBytes = dUp;
        if (dt > 0.05)
        {
            s.DownBps = dDown / dt;
            s.UpBps = dUp / dt;
        }
    }
}

public sealed class SystemMonitor : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct FileTime { public uint Low, High; public ulong Value => ((ulong)High << 32) | Low; }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx m);

    ulong _idle, _total;
    PerformanceCounter? _diskIdle;

    // Per physical disk: Windows names the counter instances "0 C:", "1 D: E:"...
    sealed class DiskCounters : IDisposable
    {
        public required string Instance;
        public required PerformanceCounter Read, Write, Idle;
        public string Name = "";
        public bool Usb;
        public string[] Letters = Array.Empty<string>();
        public void Dispose()
        {
            Read.Dispose();
            Write.Dispose();
            Idle.Dispose();
        }
    }
    List<DiskCounters> _disks = new();
    DateTime _nextDiskScan = DateTime.MinValue;
    readonly Dictionary<string, (double free, double total)> _letterSpace = new();
    Computer? _computer;
    readonly List<ISensor> _cpuTemps = new();
    readonly List<IHardware> _gpus = new();
    IHardware? _cpu;
    DateTime _nextWmi = DateTime.MinValue;
    double? _acpiTemp;

    public bool HasCpuSensor => _cpuTemps.Count > 0;
    public string? HardwareError { get; private set; }

    public SystemMonitor()
    {
        try
        {
            _diskIdle = new PerformanceCounter("PhysicalDisk", "% Idle Time", "_Total", true);
            _diskIdle.NextValue();
        }
        catch (Exception)
        {
            _diskIdle = null; // performance counters disabled on this machine
        }
        try
        {
            _computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
            _computer.Open();
            foreach (var hw in _computer.Hardware)
            {
                hw.Update();
                if (hw.HardwareType == HardwareType.Cpu)
                {
                    _cpu = hw;
                    // Prefer the package sensor; AMD calls it Tctl/Tdie.
                    var temps = hw.Sensors.Where(x => x.SensorType == SensorType.Temperature).ToList();
                    var best = temps.FirstOrDefault(x => x.Name.Contains("Package"))
                        ?? temps.FirstOrDefault(x => x.Name.Contains("Tdie") || x.Name.Contains("Tctl"))
                        ?? temps.FirstOrDefault(x => x.Name.Contains("Core (Tctl"));
                    if (best != null)
                        _cpuTemps.Add(best);
                }
                else if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
                {
                    _gpus.Add(hw);
                }
            }
        }
        catch (Exception e)
        {
            HardwareError = e.Message;
            _computer = null;
        }
    }

    public void Sample(Snapshot s)
    {
        SampleCpu(s);
        SampleRam(s);
        SampleDisk(s);
        SampleSensors(s);
    }

    void SampleCpu(Snapshot s)
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return;
        ulong i = idle.Value, t = kernel.Value + user.Value; // kernel time includes idle
        if (_total != 0 && t > _total)
            s.CpuPct = Math.Clamp(100.0 * (1 - (double)(i - _idle) / (t - _total)), 0, 100);
        _idle = i;
        _total = t;
    }

    static void SampleRam(Snapshot s)
    {
        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref m) || m.TotalPhys == 0)
            return;
        s.RamTotal = m.TotalPhys;
        s.RamUsed = m.TotalPhys - m.AvailPhys;
        s.RamPct = Math.Clamp(100.0 * s.RamUsed / s.RamTotal, 0, 100);
    }

    static string SystemLetter => (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\")[..2].ToUpperInvariant();

    void SampleDisk(Snapshot s)
    {
        // Disks come and go (USB): look for new ones every 5 s, along with free space.
        if (DateTime.UtcNow >= _nextDiskScan)
        {
            _nextDiskScan = DateTime.UtcNow.AddSeconds(5);
            ScanDisks();
            RefreshSpace();
        }

        double busiest = 0;
        foreach (var d in _disks)
        {
            try
            {
                double read = Math.Max(0, d.Read.NextValue());
                double write = Math.Max(0, d.Write.NextValue());
                double busy = Math.Clamp(100 - d.Idle.NextValue(), 0, 100);
                busiest = Math.Max(busiest, busy);
                double? free = null, total = null;
                foreach (var l in d.Letters)
                {
                    if (_letterSpace.TryGetValue(l, out var sp))
                    {
                        free = (free ?? 0) + sp.free;
                        total = (total ?? 0) + sp.total;
                    }
                }
                s.Disks.Add(new DiskReading(d.Instance, d.Name, d.Usb, read, write, busy, free, total, d.Letters.Contains(SystemLetter)));
            }
            catch (Exception)
            {
                _nextDiskScan = DateTime.MinValue; // the disk went away: rescan next time
            }
        }
        // The system disk first, internal before USB, then in Windows' order (disk 2 before disk 10).
        s.Disks.Sort((a, b) => a.System != b.System ? (a.System ? -1 : 1) : a.Usb != b.Usb ? (a.Usb ? 1 : -1) : CompareDisks(a.Id, b.Id));

        if (_disks.Count > 0)
        {
            s.DiskPct = busiest;
        }
        else
        {
            try
            {
                if (_diskIdle != null)
                    s.DiskPct = Math.Clamp(100 - _diskIdle.NextValue(), 0, 100);
            }
            catch (Exception)
            {
                _diskIdle = null;
            }
        }
        if (_letterSpace.TryGetValue(SystemLetter, out var sys))
        {
            s.DiskFree = sys.free;
            s.DiskTotal = sys.total;
        }
    }

    // Instances are "<disk number> <letters>": compare the numbers as numbers.
    static int DiskNumber(string instance) =>
        int.TryParse(instance.Split(' ', 2)[0], out int n) ? n : int.MaxValue;

    static int CompareDisks(string a, string b)
    {
        int c = DiskNumber(a).CompareTo(DiskNumber(b));
        return c != 0 ? c : string.CompareOrdinal(a, b);
    }

    void ScanDisks()
    {
        string[] instances;
        try
        {
            instances = new PerformanceCounterCategory("PhysicalDisk").GetInstanceNames()
                .Where(i => i != "_Total").OrderBy(i => i, Comparer<string>.Create(CompareDisks)).ToArray();
        }
        catch (Exception)
        {
            return; // performance counters unavailable
        }
        if (instances.SequenceEqual(_disks.Select(d => d.Instance)))
            return;

        foreach (var d in _disks)
            d.Dispose();
        _disks = new List<DiskCounters>();
        var models = DiskModels();
        foreach (var inst in instances)
        {
            try
            {
                var d = new DiskCounters
                {
                    Instance = inst,
                    Read = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", inst, true),
                    Write = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", inst, true),
                    Idle = new PerformanceCounter("PhysicalDisk", "% Idle Time", inst, true),
                };
                d.Read.NextValue();
                d.Write.NextValue();
                d.Idle.NextValue();
                var parts = inst.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                d.Letters = parts.Skip(1).Select(p => p.ToUpperInvariant()).ToArray();
                if (int.TryParse(parts[0], out int index) && models.TryGetValue(index, out var m))
                {
                    d.Name = m.model;
                    d.Usb = m.usb;
                }
                else
                {
                    d.Name = d.Letters.Length > 0 ? $"Disk {string.Join(" ", d.Letters)}" : $"Disk {inst}";
                }
                _disks.Add(d);
            }
            catch (Exception)
            {
                // skip a disk whose counters won't open
            }
        }
    }

    // Disk number → (model, connected over USB), from WMI.
    static Dictionary<int, (string model, bool usb)> DiskModels()
    {
        var map = new Dictionary<int, (string, bool)>();
        try
        {
            using var q = new ManagementObjectSearcher("SELECT Index, Model, InterfaceType, MediaType, PNPDeviceID FROM Win32_DiskDrive");
            foreach (ManagementObject o in q.Get())
            {
                int index = Convert.ToInt32(o["Index"]);
                string model = (o["Model"] as string ?? "").Trim();
                string iface = o["InterfaceType"] as string ?? "";
                string media = o["MediaType"] as string ?? "";
                string pnp = o["PNPDeviceID"] as string ?? "";
                bool usb = iface.Equals("USB", StringComparison.OrdinalIgnoreCase) || pnp.StartsWith("USBSTOR", StringComparison.OrdinalIgnoreCase)
                    || media.Contains("External", StringComparison.OrdinalIgnoreCase) || media.Contains("Removable", StringComparison.OrdinalIgnoreCase);
                // Windows adds " USB Device" / " SCSI Disk Device" to many names.
                foreach (var suffix in new[] { " USB Device", " SCSI Disk Device" })
                {
                    if (model.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        model = model[..^suffix.Length];
                }
                map[index] = (model.Length > 0 ? model : $"Disk {index}", usb);
            }
        }
        catch (Exception)
        {
            // WMI unavailable: disks keep their drive-letter names
        }
        return map;
    }

    void RefreshSpace()
    {
        _letterSpace.Clear();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady || drive.DriveType is DriveType.Network or DriveType.CDRom or DriveType.Ram)
                    continue;
                _letterSpace[drive.Name[..2].ToUpperInvariant()] = (drive.AvailableFreeSpace, drive.TotalSize);
            }
        }
        catch (Exception)
        {
        }
    }

    void SampleSensors(Snapshot s)
    {
        if (_computer != null)
        {
            try
            {
                _cpu?.Update();
                s.CpuTemp = _cpuTemps.Select(x => x.Value).FirstOrDefault(v => v is > 0) is float c ? c : null;
            }
            catch (Exception)
            {
                s.CpuTemp = null;
            }
            foreach (var hw in _gpus)
            {
                try
                {
                    hw.Update();
                    string kind = hw.HardwareType switch
                    {
                        HardwareType.GpuNvidia => "nvidia",
                        HardwareType.GpuAmd => "amd",
                        _ => "intel",
                    };
                    var load = hw.Sensors.FirstOrDefault(x => x.SensorType == SensorType.Load && x.Name is "GPU Core" or "D3D 3D")
                        ?? hw.Sensors.FirstOrDefault(x => x.SensorType == SensorType.Load);
                    var temp = hw.Sensors.FirstOrDefault(x => x.SensorType == SensorType.Temperature && x.Name.Contains("Core"))
                        ?? hw.Sensors.FirstOrDefault(x => x.SensorType == SensorType.Temperature);
                    double? pct = load?.Value is float l ? Math.Clamp(l, 0, 100) : null;
                    double? t = temp?.Value is float tv && tv > 0 ? tv : null;
                    // A powered-down laptop GPU reports no temperature and no load.
                    bool asleep = kind != "intel" && t == null && (pct == null || pct == 0);
                    s.Gpus.Add(new GpuReading(hw.Name, kind, asleep ? 0 : pct, t, asleep));
                }
                catch (Exception)
                {
                    // skip a GPU that failed this time
                }
            }
        }

        // No package sensor (no PawnIO driver): fall back to the ACPI thermal zone.
        if (s.CpuTemp == null)
        {
            if (DateTime.UtcNow >= _nextWmi)
            {
                _nextWmi = DateTime.UtcNow.AddSeconds(3);
                _acpiTemp = ReadAcpiTemp();
            }
            s.CpuTemp = _acpiTemp;
            s.CpuTempApprox = _acpiTemp != null;
        }

        var main = s.Gpus.FirstOrDefault(g => g.Kind != "intel") ?? s.Gpus.FirstOrDefault();
        if (main != null)
        {
            s.GpuPct = main.Pct;
            s.GpuTemp = main.Temp;
            s.GpuAsleep = main.Asleep;
        }
    }

    static double? ReadAcpiTemp()
    {
        try
        {
            using var q = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            double best = 0;
            foreach (ManagementObject o in q.Get())
            {
                double c = Convert.ToDouble(o["CurrentTemperature"]) / 10 - 273.15;
                if (c > best && c < 125)
                    best = c;
            }
            return best > 0 ? best : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Dispose()
    {
        try { _computer?.Close(); } catch (Exception) { }
        _diskIdle?.Dispose();
        foreach (var d in _disks)
            d.Dispose();
    }
}

// Samples on its own thread at the refresh rate and hands each Snapshot to
// the UI thread.
public sealed class Sampler : IDisposable
{
    readonly NetMonitor _net = new();
    SystemMonitor? _sys;
    readonly Thread _thread;
    readonly AutoResetEvent _wake = new(false);
    volatile bool _stop;
    volatile int _intervalMs;

    public event Action<Snapshot>? Sampled;
    public SystemMonitor? System => _sys;

    public Sampler(int intervalMs)
    {
        _intervalMs = intervalMs;
        _thread = new Thread(Run) { IsBackground = true, Name = "SpeedMeter sampler", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public int IntervalMs
    {
        get => _intervalMs;
        set
        {
            _intervalMs = value;
            _wake.Set();
        }
    }

    void Run()
    {
        _sys = new SystemMonitor(); // opening the hardware takes a moment; do it here
        var first = new Snapshot();
        _net.Sample(first);
        _sys.Sample(first);
        var clock = Stopwatch.StartNew();
        while (!_stop)
        {
            long next = clock.ElapsedMilliseconds + _intervalMs;
            while (!_stop && clock.ElapsedMilliseconds < next)
            {
                if (_wake.WaitOne((int)Math.Max(1, next - clock.ElapsedMilliseconds)))
                    next = Math.Min(next, clock.ElapsedMilliseconds + _intervalMs);
            }
            if (_stop)
                break;
            var s = new Snapshot();
            try
            {
                _net.Sample(s);
                _sys.Sample(s);
            }
            catch (Exception)
            {
                // a failed sample is skipped, never fatal
            }
            Sampled?.Invoke(s);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(2000);
        _sys?.Dispose();
    }
}
