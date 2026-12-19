// The taskbar strip: up / down speeds, then CPU, GPU, RAM, disk cells. A
// borderless always-on-top window laid over the taskbar next to the tray
// (Windows 11 has no real taskbar widgets). Never takes focus.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using SpeedMeter.Core;
using SpeedMeter.Platform;

namespace SpeedMeter.UI;

public sealed class TaskbarStrip : Window
{
    sealed record Cell(FixedText Value, FixedText? Temp, ScaleBar Bar);

    readonly AppController _app;
    readonly Border _root;
    readonly (TextBlock arrow, FixedText value, FixedText unit)[] _lines = new (TextBlock, FixedText, FixedText)[2];
    readonly Rectangle _divider;
    readonly StackPanel _stats;
    readonly Dictionary<string, Cell> _cells = new();
    readonly DispatcherTimer _timer;
    bool _menuOpen, _hover;
    IntPtr _shell;

    public event Action? Clicked;
    // Explorer restarted (its taskbar window was replaced): tray icons are gone.
    public event Action? ShellRestarted;

    public TaskbarStrip(AppController app)
    {
        _app = app;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        SizeToContent = SizeToContent.Width;
        Height = 48;
        Title = "SpeedMeter";
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        UseLayoutRounding = true;

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _root = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(0, 4, 0, 4),
            Background = Brushes.Transparent,
            Child = row,
            Cursor = Cursors.Hand,
        };
        Content = _root;

        // Speeds: arrow, value (right-aligned, fixed width), unit
        var net = new Grid { VerticalAlignment = VerticalAlignment.Center };
        for (int c = 0; c < 3; c++)
            net.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        net.RowDefinitions.Add(new RowDefinition());
        net.RowDefinitions.Add(new RowDefinition());
        for (int r = 0; r < 2; r++)
        {
            var arrow = Ui.Text(r == 0 ? "↑" : "↓", 11.5, "T3", mono: true);
            arrow.Margin = new Thickness(0, 0, 4, 0);
            var value = new FixedText("888.8", 11.5, "T1", true, HorizontalAlignment.Right);
            var unit = new FixedText("Kbps", 11.5, "T2", true, HorizontalAlignment.Left) { Margin = new Thickness(4, 0, 0, 0) };
            foreach (var (e, col) in new (UIElement, int)[] { (arrow, 0), (value, 1), (unit, 2) })
            {
                Grid.SetRow(e, r);
                Grid.SetColumn(e, col);
                net.Children.Add(e);
            }
            _lines[r] = (arrow, value, unit);
        }
        row.Children.Add(net);

        _divider = new Rectangle { Width = 1, Height = 24, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        _divider.SetResourceReference(Shape.FillProperty, "Line2");
        row.Children.Add(_divider);

        _stats = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (key, name, withTemp) in new[] { ("cpu", "CPU", true), ("gpu", "GPU", true), ("ram", "RAM", false), ("disk", "DISK", false) })
        {
            var cell = new StackPanel { Margin = new Thickness(0, 0, key == "disk" ? 0 : 12, 0), VerticalAlignment = VerticalAlignment.Center };
            cell.Children.Add(Ui.Text(name, 9.5, "T3", weight: FontWeights.SemiBold));
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var value = new FixedText("100%", 11.5, "T1", true, HorizontalAlignment.Left) { Margin = new Thickness(0, 0, 4, 0) };
            line.Children.Add(value);
            FixedText? temp = null;
            if (withTemp)
            {
                temp = new FixedText("100°", 11.5, "T2", true, HorizontalAlignment.Right);
                line.Children.Add(temp);
            }
            cell.Children.Add(line);
            var bar = new ScaleBar(6, 2) { Margin = new Thickness(0, 1, 0, 0) };
            cell.Children.Add(bar);
            _stats.Children.Add(cell);
            _cells[key] = new Cell(value, temp, bar);
        }
        row.Children.Add(_stats);

        _root.MouseEnter += (_, _) => { _hover = true; SyncBackground(); };
        _root.MouseLeave += (_, _) => { _hover = false; SyncBackground(); };
        _root.MouseLeftButtonUp += (_, e) =>
        {
            Clicked?.Invoke();
            e.Handled = true;
        };

        SourceInitialized += (_, _) => Native.MakeToolWindow(this, noActivate: true);
        SizeChanged += (_, _) => Place();

        // Keep our place on the taskbar: it moves, resizes and raises itself.
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(800) };
        _timer.Tick += (_, _) =>
        {
            WatchShell();
            Place();
        };
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    public void StopTimer() => _timer.Stop();

    // We run elevated, so Explorer's "TaskbarCreated" message may not reach
    // us after it restarts; a new taskbar window tells us the same thing.
    void WatchShell()
    {
        var h = Native.ShellTray();
        if (h == IntPtr.Zero)
            return;
        bool restarted = _shell != IntPtr.Zero && h != _shell;
        _shell = h;
        if (restarted)
            ShellRestarted?.Invoke();
    }

    public bool MenuOpen
    {
        set
        {
            _menuOpen = value;
            SyncBackground();
        }
    }

    void SyncBackground()
    {
        if (_menuOpen)
            _root.SetResourceReference(Border.BackgroundProperty, "Press");
        else if (_hover)
            _root.SetResourceReference(Border.BackgroundProperty, "Hover");
        else
            _root.Background = Brushes.Transparent;
    }

    // Where the strip sits on screen, for anchoring the menu (device-independent px).
    public Rect Bounds => new(Left, Top + _root.Margin.Top, ActualWidth, ActualHeight - _root.Margin.Top - _root.Margin.Bottom);

    public void Place()
    {
        if (!Native.TaskbarRects(out var bar, out var tray) || bar.Height > bar.Width || Native.FullScreenActive())
        {
            // No horizontal taskbar to sit on, or a full-screen app: stay out of sight.
            if (IsVisible)
                Hide();
            return;
        }
        if (!IsVisible)
            Show();
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double height = bar.Height / dpi;
        if (Math.Abs(Height - height) > 0.5)
            Height = height;
        // Small taskbars (Windows 10 small icons): shrink to fit, keep the layout.
        double scale = Math.Clamp((height - 4) / 42, 0.5, 1);
        if (_root.LayoutTransform is not ScaleTransform st || Math.Abs(st.ScaleX - scale) > 0.01)
        {
            _root.LayoutTransform = new ScaleTransform(scale, scale);
            _root.Margin = new Thickness(0, 4 * scale, 0, 4 * scale);
        }
        double w = ActualWidth;
        double left = _app.Settings.Placement switch
        {
            Placement.Left => bar.Left / dpi + 12,
            Placement.Center => (bar.Left + bar.Width / 2.0) / dpi - w / 2,
            _ => tray.Left / dpi - w - 4,
        };
        double top = bar.Top / dpi;
        if (Math.Abs(Left - left) > 0.5)
            Left = left;
        if (Math.Abs(Top - top) > 0.5)
            Top = top;
        Native.KeepOnTop(this);
    }

    public void ApplyTheme()
    {
        (Palette.TaskbarLight() ? Palette.LightPalette : Palette.Dark).ApplyTo(Resources);
        Ui.Repaint(this);
    }

    // Numbers snap, bars ease.
    public void Update(Snapshot s, bool animate)
    {
        var cfg = _app.Settings;
        int ms = animate ? Motion.Reading(cfg.IntervalMs) : 0;
        string widest = Format.WidestSpeed(cfg.Unit);
        foreach (var (line, bps) in new[] { (_lines[0], s.UpBps), (_lines[1], s.DownBps) })
        {
            line.value.Widest = widest;
            var (num, unit) = Format.Speed(bps, cfg.Unit);
            line.value.Label.Text = num;
            line.unit.Label.Text = unit;
            line.arrow.Fg(bps > 100 * 1024 ? "T1" : "T3");
        }

        var vis = cfg.ShowSystem ? Visibility.Visible : Visibility.Collapsed;
        _stats.Visibility = _divider.Visibility = vis;
        if (!cfg.ShowSystem)
            return;
        var c = _cells;
        c["cpu"].Value.Label.Text = Format.Pct(s.CpuPct);
        c["gpu"].Value.Label.Text = s.GpuPct == null ? "–" : s.GpuAsleep ? "off" : Format.Pct(s.GpuPct);
        c["gpu"].Value.Label.Fg(s.GpuAsleep ? "T3" : "T1");
        c["ram"].Value.Label.Text = Format.Pct(s.RamPct);
        c["disk"].Value.Label.Text = Format.Pct(s.DiskPct);
        foreach (var (cell, t) in new[] { (c["cpu"], s.CpuTemp), (c["gpu"], s.GpuAsleep ? null : s.GpuTemp) })
        {
            cell.Temp!.Visibility = cfg.ShowTemps ? Visibility.Visible : Visibility.Collapsed;
            cell.Temp.Label.Text = t is double d ? $"{Math.Round(d)}°" : "";
            cell.Temp.Label.HeatFg(t);
        }
        foreach (var (cell, pct, off) in new[] { (c["cpu"], (double?)s.CpuPct, false), (c["gpu"], s.GpuPct, s.GpuAsleep), (c["ram"], s.RamPct, false), (c["disk"], s.DiskPct, false) })
        {
            cell.Bar.Visibility = cfg.ShowBars ? Visibility.Visible : Visibility.Hidden;
            cell.Bar.Set(pct, ms, off);
        }
    }
}
