// Settings and today's usage, kept as simple "Key=Value" files in
// %APPDATA%\SpeedMeter — the same keys as the Linux version.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace SpeedMeter.Core;

public enum SpeedUnit { AutoBytes, AutoBits, Kbps, Mbps, KBps, MBps }

public enum Placement { Left, Center, Right }

public enum GraphKind { Network, Cpu, Gpu, Ram, Disk, Temp }

public static class Ini
{
    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpeedMeter");

    public static Dictionary<string, string> Read(string name)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var line in File.ReadAllLines(Path.Combine(DataDir, name)))
            {
                int eq = line.IndexOf('=');
                if (eq > 0)
                    values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }
        catch (Exception)
        {
            // missing or unreadable: defaults
        }
        return values;
    }

    // We run as administrator but this folder belongs to the user. If it has
    // been turned into a link (a junction) to somewhere else, writing through
    // it could overwrite files a normal program can't touch: don't write.
    public static bool DataDirSafe()
    {
        try
        {
            var dir = new DirectoryInfo(DataDir);
            if (!dir.Exists)
            {
                dir.Create();
                dir.Refresh();
            }
            return (dir.Attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void Write(string name, IEnumerable<string> lines)
    {
        try
        {
            if (!DataDirSafe())
                return;
            string path = Path.Combine(DataDir, name);
            File.Delete(path + ".tmp"); // a leftover (or a planted link) is replaced, never written through
            using (var f = new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write))
            using (var w = new StreamWriter(f))
                w.Write(string.Join("\n", lines) + "\n");
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception)
        {
            // a settings write failing must never take the app down
        }
    }
}

public sealed class Settings
{
    public const double MinOpacity = 0.2;
    public const double MinScale = 0.8;
    public const double MaxScale = 1.8;
    public static readonly int[] RefreshChoices = { 250, 500, 1000, 2000, 5000, 10000 };

    public SpeedUnit Unit = SpeedUnit.AutoBytes;
    public int IntervalMs = 1000;
    public Placement Placement = Placement.Right;
    public bool ShowSystem = true;    // CPU / GPU / RAM / disk on the taskbar strip
    public bool ShowTemps = true;     // ...with CPU and GPU temperatures
    public bool ShowBars = true;      // ...with a 0-100 % bar for each
    public bool ShowOverlay;          // the same in a floating box (independent of the strip)
    public double OverlayX = double.NaN; // its position on screen (device-independent px); NaN = not placed yet
    public double OverlayY = double.NaN; // (negative is fine: a screen left of or above the main one)
    public double OverlayOpacity = 0.85;
    public double OverlayScale = 1;   // size, dragged from its corner
    public bool OverlayMini;          // tiny bars that open up on hover
    public GraphKind MenuGraph = GraphKind.Network;

    public static int ClampInterval(int ms) => Math.Clamp(ms, 100, 60000);

    public static Settings Load()
    {
        var s = new Settings();
        var v = Ini.Read("settings.ini");
        T Enum<T>(string key, T fallback) where T : struct =>
            v.TryGetValue(key, out var t) && System.Enum.TryParse<T>(t, out var e) && System.Enum.IsDefined(typeof(T), e) ? e : fallback;
        bool Bool(string key, bool fallback) => v.TryGetValue(key, out var t) ? t == "true" : fallback;
        double Num(string key, double fallback) =>
            v.TryGetValue(key, out var t) && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : fallback;

        s.Unit = Enum("Unit", s.Unit);
        s.IntervalMs = ClampInterval((int)Num("IntervalMs", s.IntervalMs));
        s.Placement = Enum("Placement", s.Placement);
        s.ShowSystem = Bool("ShowSystem", s.ShowSystem);
        s.ShowTemps = Bool("ShowTemps", s.ShowTemps);
        s.ShowBars = Bool("ShowBars", s.ShowBars);
        s.ShowOverlay = Bool("ShowOverlay", s.ShowOverlay);
        s.OverlayX = Num("OverlayX", s.OverlayX);
        s.OverlayY = Num("OverlayY", s.OverlayY);
        if (s.OverlayX == -1 && s.OverlayY == -1)
            s.OverlayX = s.OverlayY = double.NaN; // "not placed" before 2.2
        s.OverlayOpacity = Math.Clamp(Num("OverlayOpacity", s.OverlayOpacity), MinOpacity, 1);
        s.OverlayScale = Math.Clamp(Num("OverlayScale", s.OverlayScale), MinScale, MaxScale);
        s.OverlayMini = Bool("OverlayMini", s.OverlayMini);
        s.MenuGraph = Enum("MenuGraph", s.MenuGraph);
        return s;
    }

    public void Save()
    {
        string N(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
        string B(bool b) => b ? "true" : "false";
        Ini.Write("settings.ini", new[]
        {
            $"Unit={Unit}",
            $"IntervalMs={IntervalMs}",
            $"Placement={Placement}",
            $"ShowSystem={B(ShowSystem)}",
            $"ShowTemps={B(ShowTemps)}",
            $"ShowBars={B(ShowBars)}",
            $"ShowOverlay={B(ShowOverlay)}",
            $"OverlayX={N(OverlayX)}",
            $"OverlayY={N(OverlayY)}",
            $"OverlayOpacity={N(OverlayOpacity)}",
            $"OverlayScale={N(OverlayScale)}",
            $"OverlayMini={B(OverlayMini)}",
            $"MenuGraph={MenuGraph}",
        });
    }
}

// Today's totals, counted while the app runs and kept across restarts.
public sealed class DailyUsage
{
    public string Date = "";
    public long Down;
    public long Up;

    static string Today() => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DailyUsage Load()
    {
        var v = Ini.Read("usage.ini");
        var u = new DailyUsage
        {
            Date = v.GetValueOrDefault("Date", ""),
            Down = long.TryParse(v.GetValueOrDefault("Down"), out var d) && d >= 0 ? d : 0,
            Up = long.TryParse(v.GetValueOrDefault("Up"), out var up) && up >= 0 ? up : 0,
        };
        u.Roll();
        return u;
    }

    // A fresh count when the date changes.
    void Roll()
    {
        string d = Today();
        if (Date != d)
        {
            Date = d;
            Down = Up = 0;
        }
    }

    public void Add(long down, long up)
    {
        Roll();
        Down += down;
        Up += up;
    }

    public void Save() => Ini.Write("usage.ini", new[] { $"Date={Date}", $"Down={Down}", $"Up={Up}" });
}
