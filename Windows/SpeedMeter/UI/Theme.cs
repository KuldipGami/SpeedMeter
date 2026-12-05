// Colours, fonts and motion. Graphite surfaces, colour only when something
// runs hot (warm from 70 °C, hot from 88 °C). Brushes live in each window's
// resources under these keys, so switching dark/light restyles everything.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace SpeedMeter.UI;

public sealed class Palette
{
    public readonly bool Light;
    public readonly Color Surf, Raised, SegOn, Line, Line2, T1, T2, T3, Hover, Press, Track, Fill, Tick, SwOff, Warm, Hot, Shadow;
    public readonly (double t, Color c)[] Ramp;

    Palette(bool light)
    {
        Light = light;
        if (!light)
        {
            Surf = Rgb(0x18, 0x19, 0x1c); Raised = Rgb(0x22, 0x23, 0x27); SegOn = Rgb(0x30, 0x31, 0x36);
            Line = Rgba(236, 236, 238, 0.08); Line2 = Rgba(236, 236, 238, 0.12);
            T1 = Rgb(0xec, 0xec, 0xee); T2 = Rgb(0xa3, 0xa3, 0xa8); T3 = Rgb(0x85, 0x85, 0x8b);
            Hover = Rgba(236, 236, 238, 0.06); Press = Rgba(236, 236, 238, 0.10);
            Track = Rgba(236, 236, 238, 0.10); Fill = Rgba(236, 236, 238, 0.34); Tick = T1;
            SwOff = Rgb(0x2a, 0x2b, 0x2f); Warm = Rgb(0xe2, 0xa4, 0x46); Hot = Rgb(0xef, 0x74, 0x48);
            Shadow = Rgba(0, 0, 0, 0.42);
            Ramp = new[] { (38.0, Rgb(40, 41, 45)), (55, Rgb(58, 59, 64)), (70, Rgb(92, 92, 96)), (78, Rgb(176, 124, 54)),
                (86, Rgb(226, 150, 60)), (92, Rgb(236, 104, 62)), (97, Rgb(232, 72, 58)) };
        }
        else
        {
            Surf = Rgb(0xff, 0xff, 0xff); Raised = Rgb(0xf1, 0xf1, 0xf3); SegOn = Rgb(0xff, 0xff, 0xff);
            Line = Rgba(23, 23, 23, 0.08); Line2 = Rgba(23, 23, 23, 0.12);
            T1 = Rgb(0x17, 0x17, 0x17); T2 = Rgb(0x52, 0x52, 0x52); T3 = Rgb(0x73, 0x73, 0x73);
            Hover = Rgba(23, 23, 23, 0.05); Press = Rgba(23, 23, 23, 0.08);
            Track = Rgba(23, 23, 23, 0.10); Fill = Rgba(23, 23, 23, 0.30); Tick = T1;
            SwOff = Rgb(0xe4, 0xe4, 0xe7); Warm = Rgb(0xa8, 0x62, 0x0f); Hot = Rgb(0xc2, 0x42, 0x1c);
            Shadow = Rgba(0, 0, 0, 0.20);
            Ramp = new[] { (38.0, Rgb(234, 234, 236)), (55, Rgb(214, 214, 218)), (70, Rgb(176, 176, 182)), (78, Rgb(222, 170, 96)),
                (86, Rgb(214, 132, 44)), (92, Rgb(208, 88, 40)), (97, Rgb(190, 52, 36)) };
        }
    }

    public static readonly Palette Dark = new(false);
    public static readonly Palette LightPalette = new(true);

    static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
    static Color Rgba(byte r, byte g, byte b, double a) => Color.FromArgb((byte)Math.Round(a * 255), r, g, b);

    public Color HeatColor(double c)
    {
        if (c <= Ramp[0].t)
            return Ramp[0].c;
        for (int i = 1; i < Ramp.Length; i++)
        {
            if (c <= Ramp[i].t)
            {
                var (t0, a) = Ramp[i - 1];
                var (t1, b) = Ramp[i];
                double k = (c - t0) / (t1 - t0);
                byte L(byte x, byte y) => (byte)Math.Round(x + (y - x) * k);
                return Color.FromRgb(L(a.R, b.R), L(a.G, b.G), L(a.B, b.B));
            }
        }
        return Ramp[^1].c;
    }

    // Text colour for a temperature: normal, warm or hot.
    public Color HeatText(double? c, Color normal) => Core.Format.Heat(c) switch { 2 => Hot, 1 => Warm, _ => normal };

    static SolidColorBrush B(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    // Puts this palette's brushes into a window's resources.
    public void ApplyTo(ResourceDictionary r)
    {
        foreach (var (key, c) in new (string, Color)[]
        {
            ("Surf", Surf), ("Raised", Raised), ("SegOn", SegOn), ("Line", Line), ("Line2", Line2),
            ("T1", T1), ("T2", T2), ("T3", T3), ("Hover", Hover), ("Press", Press),
            ("Track", Track), ("Fill", Fill), ("Tick", Tick), ("SwOff", SwOff), ("Warm", Warm), ("Hot", Hot),
        })
            r[key] = B(c);
        r["Palette"] = this;
    }

    // Windows' own dark/light choices: apps (menu, overlay) and system (taskbar).
    public static bool AppsLight() => ReadPersonalize("AppsUseLightTheme", 0) == 1;
    public static bool TaskbarLight() => ReadPersonalize("SystemUsesLightTheme", 0) == 1;

    static int ReadPersonalize(string name, int fallback)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue(name) is int v ? v : fallback;
        }
        catch (Exception)
        {
            return fallback;
        }
    }
}

public static class Fonts
{
    static readonly Uri Base = new("pack://application:,,,/");
    public static readonly FontFamily Sans = new(Base, "./Fonts/#Inter, Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily Mono = new(Base, "./Fonts/#JetBrains Mono, Cascadia Mono, Consolas");
}

// One curve for things that respond, one for things that travel.
public static class Motion
{
    public static readonly IEasingFunction Ease = new QuinticEase { EasingMode = EasingMode.EaseOut };   // ≈ (.23, 1, .32, 1)
    public static readonly IEasingFunction Travel = new QuarticEase { EasingMode = EasingMode.EaseInOut }; // ≈ (.77, 0, .175, 1)
    public const int Press = 100, Hover = 150, MenuIn = 200, MenuOut = 140, Switch = 180, Segment = 220, Sub = 200, Bar = 240;

    public static bool Enabled => SystemParameters.ClientAreaAnimation;

    static Motion()
    {
        ((Freezable)Ease).Freeze();
        ((Freezable)Travel).Freeze();
    }

    public static int Reading(int intervalMs) => (int)Math.Round(Math.Min(Bar, intervalMs * 0.8));

    // Animates a property from where it is now (interruptible); 0 ms sets it.
    public static void To(this Animatable target, DependencyProperty p, double to, int ms, IEasingFunction? ease = null, Action? done = null)
    {
        if (ms <= 0 || !Enabled)
        {
            target.BeginAnimation(p, null);
            target.SetValue(p, to);
            done?.Invoke();
            return;
        }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? Ease };
        if (done != null)
            a.Completed += (_, _) => done();
        target.BeginAnimation(p, a);
    }

    public static void To(this UIElement target, DependencyProperty p, double to, int ms, IEasingFunction? ease = null, Action? done = null)
    {
        if (ms <= 0 || !Enabled)
        {
            target.BeginAnimation(p, null);
            target.SetValue(p, to);
            done?.Invoke();
            return;
        }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? Ease };
        if (done != null)
            a.Completed += (_, _) => done();
        target.BeginAnimation(p, a);
    }
}

// A damped spring (response / damping), stepped once per frame while moving.
public sealed class Spring
{
    public double Value, Target, Velocity;
    public bool Active;
    double _k, _c;
    readonly double _eps;

    public Spring(double value, double epsilon = 0.05)
    {
        Value = Target = value;
        _eps = epsilon;
        Configure(0.4, 1);
    }

    public Spring Configure(double response, double damping)
    {
        _k = Math.Pow(2 * Math.PI / response, 2);
        _c = 4 * Math.PI * damping / response;
        return this;
    }

    public void To(double target, double response = 0, double damping = 1, double? velocity = null, bool instant = false)
    {
        if (response > 0)
            Configure(response, damping);
        if (velocity is double v)
            Velocity = v;
        Target = target;
        if (instant || !Motion.Enabled)
        {
            Set(target);
            return;
        }
        Active = true;
    }

    public void Set(double v)
    {
        Value = Target = v;
        Velocity = 0;
        Active = false;
    }

    public void Step(double dt)
    {
        int n = (int)Math.Ceiling(dt * 240);
        double h = dt / Math.Max(1, n);
        for (int i = 0; i < n; i++)
        {
            double a = -_k * (Value - Target) - _c * Velocity;
            Velocity += a * h;
            Value += Velocity * h;
        }
        if (Math.Abs(Velocity) < _eps * 4 && Math.Abs(Value - Target) < _eps)
            Set(Target);
    }

    public static double Rubber(double over, double dim, double c = 0.55) => over * dim * c / (dim + c * Math.Abs(over));

    public static double Band(double x, double lo, double hi, double dim) =>
        x < lo ? lo - Rubber(lo - x, dim) : x > hi ? hi + Rubber(x - hi, dim) : x;

    public static double Project(double velocity, double decay = 0.99) => velocity / 1000 * decay / (1 - decay);
}

// Steps springs from WPF's frame clock and stops when they've all settled.
public sealed class SpringLoop
{
    readonly List<Spring> _springs;
    readonly Action _onFrame;
    TimeSpan _last;
    bool _running;

    public SpringLoop(Action onFrame, params Spring[] springs)
    {
        _springs = new List<Spring>(springs);
        _onFrame = onFrame;
    }

    public void Kick()
    {
        if (_running)
            return;
        _running = true;
        _last = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    void OnRendering(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double dt = _last == TimeSpan.Zero ? 1 / 60.0 : Math.Min((now - _last).TotalSeconds, 1 / 30.0);
        if (dt <= 0)
            return; // same frame reported twice
        _last = now;
        bool moving = false;
        foreach (var s in _springs)
        {
            if (s.Active)
            {
                s.Step(dt);
                moving |= s.Active;
            }
        }
        _onFrame();
        if (!moving)
            Stop();
    }

    public void Stop()
    {
        if (!_running)
            return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }
}
