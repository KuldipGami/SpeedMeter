// Number formatting shared by the strip, menu and overlay.
using System;
using System.Globalization;

namespace SpeedMeter.Core;

public static class Format
{
    const double KB = 1024, MB = KB * 1024, GB = MB * 1024;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // (value, unit name, bytes per unit)
    static (double v, string u, double f) Scale(double b, SpeedUnit unit)
    {
        switch (unit)
        {
            case SpeedUnit.AutoBits:
                double x = b * 8;
                return x < 1e3 ? (x, "bps", 1 / 8.0) : x < 1e6 ? (x / 1e3, "Kbps", 1e3 / 8)
                    : x < 1e9 ? (x / 1e6, "Mbps", 1e6 / 8) : (x / 1e9, "Gbps", 1e9 / 8);
            case SpeedUnit.Kbps: return (b * 8 / 1e3, "Kbps", 1e3 / 8);
            case SpeedUnit.Mbps: return (b * 8 / 1e6, "Mbps", 1e6 / 8);
            case SpeedUnit.KBps: return (b / KB, "KB/s", KB);
            case SpeedUnit.MBps: return (b / MB, "MB/s", MB);
            default:
                return b < 1000 ? (b, "B/s", 1) : b < 1000 * KB ? (b / KB, "KB/s", KB)
                    : b < 1000 * MB ? (b / MB, "MB/s", MB) : (b / GB, "GB/s", GB);
        }
    }

    static string Number(double v, string u)
    {
        if (u is "B/s" or "bps")
            return Math.Round(v).ToString(Inv);
        if (v < 10 && u is "MB/s" or "Mbps" or "GB/s" or "Gbps")
            return v.ToString("0.00", Inv);
        return v < 100 ? v.ToString("0.0", Inv) : Math.Round(v).ToString(Inv);
    }

    // ("15.3", "MB/s")
    public static (string num, string unit) Speed(double bytesPerSec, SpeedUnit unit)
    {
        var (v, u, _) = Scale(bytesPerSec, unit);
        return (Number(v, u), u);
    }

    public static string WidestSpeed(SpeedUnit unit) =>
        unit == SpeedUnit.Kbps ? "888888" : unit == SpeedUnit.KBps ? "88888" : "888.8";

    // A round chart ceiling at or above bytesPerSec.
    public static (double bytes, string label) NiceScale(double bytesPerSec, SpeedUnit unit)
    {
        var (v, u, f) = Scale(bytesPerSec, unit);
        double e = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(v, 1e-9))));
        double step = e * 10;
        foreach (var m in new[] { 1.0, 2, 4, 5, 8, 10 })
        {
            if (m * e >= v * 0.999)
            {
                step = m * e;
                break;
            }
        }
        return (step * f, $"{double.Parse(step.ToString("G3", Inv), Inv).ToString(Inv)} {u}");
    }

    // Today's totals: "6.41 GB" / "661 MB"
    public static string Size(double bytes)
    {
        if (bytes >= GB)
            return (bytes / GB).ToString(bytes >= 100 * GB ? "0.0" : "0.00", Inv) + " GB";
        if (bytes >= MB)
            return Math.Round(bytes / MB).ToString(Inv) + " MB";
        return Math.Round(bytes / KB).ToString(Inv) + " KB";
    }

    public static string Gb(double bytes) => (bytes / GB).ToString("0.0", Inv);

    public static string Pct(double? v) => v is double d ? $"{Math.Round(d).ToString(Inv)}%" : "–";

    public static string Temp(double? c, string unit = "°C") => c is double d ? Math.Round(d).ToString(Inv) + unit : "–";

    public static string Seconds(int ms) => (ms / 1000.0).ToString("0.##", Inv);

    // 0 normal, 1 warm from 70 °C, 2 hot from 88 °C.
    public static int Heat(double? c) => c is double d ? (d >= 88 ? 2 : d >= 70 ? 1 : 0) : 0;
}
