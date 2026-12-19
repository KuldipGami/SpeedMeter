// The floating overlay: CPU / GPU / RAM / disk above all windows. It behaves
// like an object: drag it (it rubber-bands at the screen edges), throw it,
// pull its bottom-right corner to resize it, fold it into a miniature that
// opens while hovered. The button sits in the corner nearest the screen
// corner, so the miniature always unfolds into the screen.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using SpeedMeter.Core;
using SpeedMeter.Platform;

namespace SpeedMeter.UI;

public sealed class OverlayWindow : Window
{
    const double M = 18;      // room for the shadow around the box
    const double Em = 13;     // design font size; everything scales with it
    const double EdgeGap = 8; // from the screen edges

    static readonly (double response, double damping) Expand = (0.30, 0.86), Collapse = (0.26, 1);

    sealed record OvRow(TextBlock Value, TextBlock Extra, ScaleBar Bar);

    readonly AppController _app;
    readonly Canvas _root = new();
    readonly Border _shadow, _surface;
    readonly Canvas _content = new();
    readonly StackPanel _full, _mini;
    readonly Grid _head;
    readonly StackPanel _rowsBox;
    readonly Dictionary<string, OvRow> _rows = new();
    readonly Dictionary<string, MiniBar> _miniBars = new();
    readonly TextBlock _miniName, _miniValue, _miniTemp, _opLabel;
    readonly Border _button, _grip, _close, _opButton;
    readonly Glyph _buttonGlyph;
    readonly ScaleTransform _scaleFull = new(1, 1), _scaleMini = new(1, 1), _show = new(1, 1);
    readonly Spring _fx = new(0), _fy = new(0), _s, _p;
    readonly SpringLoop _loop;
    readonly DispatcherTimer _leaveTimer;
    Size _F = new(1, 1), _M = new(1, 1);
    char _h = 'r', _v = 't';
    string _busiest = "cpu";
    bool _hover, _holdClosed, _dismissing;
    string? _grab; // move / resize / scrub
    Point _grabStart;
    double _grabFx, _grabFy, _grabS, _grabOpacity;
    Size _grabF;
    readonly List<(long t, Point p)> _hist = new();
    bool _moved;

    public OverlayWindow(AppController app)
    {
        _app = app;
        var cfg = app.Settings;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        Title = "SpeedMeter overlay";
        UseLayoutRounding = true;
        FontFamily = Fonts.Sans;
        Content = _root;
        _root.RenderTransform = _show;

        _shadow = new Border { CornerRadius = new CornerRadius(Em * 0.8), Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Direction = 270, Opacity = 0.4, Color = Colors.Black } };
        _shadow.SetResourceReference(Border.BackgroundProperty, "Surf");
        _surface = new Border { CornerRadius = new CornerRadius(Em * 0.8), BorderThickness = new Thickness(1), Child = _content, ClipToBounds = true, Background = Brushes.Transparent };
        _surface.SetResourceReference(Border.BorderBrushProperty, "Line2");
        _root.Children.Add(_shadow);
        _root.Children.Add(_surface);

        // ---- full view: header + four rows ----
        _full = new StackPanel { Width = 16.5 * Em, LayoutTransform = _scaleFull };
        _head = new Grid { Height = 2.2 * Em };
        _head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _head.Children.Add(Ui.Text("System", 0.85 * Em, "T2", weight: FontWeights.SemiBold));
        _opLabel = Ui.Text("", 0.85 * Em, "T3", mono: true);
        var opIcon = new Glyph("opacity", 0.85 * Em, "T3") { Margin = new Thickness(0, 0, 0.3 * Em, 0) };
        _opButton = Chip(new StackPanel { Orientation = Orientation.Horizontal, Children = { opIcon, _opLabel } }, new Thickness(0.4 * Em, 0.2 * Em, 0.4 * Em, 0.2 * Em));
        _opButton.Cursor = Cursors.SizeWE;
        _opButton.ToolTip = "Drag sideways or scroll to change opacity";
        Grid.SetColumn(_opButton, 1);
        _head.Children.Add(_opButton);
        _close = Chip(new Glyph("close", 0.95 * Em, "T3"), new Thickness(0.35 * Em));
        _close.Margin = new Thickness(0.2 * Em, 0, 0, 0);
        _close.ToolTip = "Hide the overlay";
        _close.MouseLeftButtonUp += (_, e) =>
        {
            _app.SetOption(s => s.ShowOverlay = false);
            e.Handled = true;
        };
        Grid.SetColumn(_close, 2);
        _head.Children.Add(_close);
        _full.Children.Add(_head);

        _rowsBox = new StackPanel();
        foreach (var (key, name) in new[] { ("cpu", "CPU"), ("gpu", "GPU"), ("ram", "RAM"), ("disk", "DISK") })
        {
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.4 * 0.8 * Em) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5 * 0.95 * Em) });
            line.Children.Add(Ui.Text(name, 0.8 * Em, "T3", weight: FontWeights.SemiBold));
            var value = Ui.Text("–", 1.08 * Em, "T1", mono: true);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(value, 1);
            var extra = Ui.Text("", 0.95 * Em, "T2", mono: true);
            extra.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(extra, 2);
            line.Children.Add(value);
            line.Children.Add(extra);
            var bar = new ScaleBar(0.6 * Em, 0.2 * Em) { Margin = new Thickness(0, 0.35 * Em, 0, 0) };
            var row = new StackPanel { Margin = new Thickness(0, 0.3 * Em, 0, 0.35 * Em) };
            row.Children.Add(line);
            row.Children.Add(bar);
            _rowsBox.Children.Add(row);
            _rows[key] = new OvRow(value, extra, bar);
        }
        _full.Children.Add(_rowsBox);

        // ---- miniature: four bars + the busiest metric ----
        _mini = new StackPanel { Orientation = Orientation.Horizontal, Height = 2.2 * Em, LayoutTransform = _scaleMini };
        var bars = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0.5 * Em, 0) };
        foreach (var key in new[] { "cpu", "gpu", "ram", "disk" })
        {
            var b = new MiniBar { Margin = new Thickness(0, 0, 0.2 * Em, 0) };
            _miniBars[key] = b;
            bars.Children.Add(b);
        }
        _mini.Children.Add(bars);
        _miniName = Ui.Text("CPU", 0.85 * Em, "T3", mono: true);
        _miniName.MinWidth = 2.6 * Em;
        _miniName.TextAlignment = TextAlignment.Right;
        _miniValue = Ui.Text("", Em, "T1", mono: true);
        _miniValue.MinWidth = 2.6 * Em;
        _miniValue.TextAlignment = TextAlignment.Right;
        _miniTemp = Ui.Text("", 0.92 * Em, "T2", mono: true);
        _miniTemp.Margin = new Thickness(0.4 * Em, 0, 0, 0);
        _mini.Children.Add(_miniName);
        _mini.Children.Add(_miniValue);
        _mini.Children.Add(_miniTemp);

        // ---- the miniature button and the resize grip ----
        _buttonGlyph = new Glyph(cfg.OverlayMini ? "grow" : "shrink", 0.95 * Em, "T2");
        _button = Chip(_buttonGlyph, new Thickness(0.37 * Em));
        _button.ToolTip = "Miniature (opens while you hover it)";
        _button.MouseLeftButtonUp += (_, e) =>
        {
            _app.SetOverlayMini(!_app.Settings.OverlayMini);
            e.Handled = true;
        };
        _grip = new Border { Width = 1.4 * Em, Height = 1.4 * Em, Background = Brushes.Transparent, Cursor = Cursors.SizeNWSE, Opacity = 0, Child = new Glyph("grip", 0.65 * Em, "T3") { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0.3 * Em, 0.3 * Em) } };
        _content.Children.Add(_full);
        _content.Children.Add(_mini);
        _content.Children.Add(_button);
        _content.Children.Add(_grip);

        _s = new Spring(Math.Clamp(cfg.OverlayScale, Settings.MinScale, Settings.MaxScale), 0.0005);
        _p = new Spring(cfg.OverlayMini ? 0 : 1, 0.001);
        _loop = new SpringLoop(Frame, _fx, _fy, _s, _p);
        _leaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _leaveTimer.Tick += (_, _) =>
        {
            _leaveTimer.Stop();
            if (_app.Settings.OverlayMini && !_hover && _grab == null)
            {
                _p.To(0, Collapse.response, Collapse.damping);
                _loop.Kick();
            }
        };

        // ---- input ----
        _surface.MouseEnter += (_, _) => OnHover(true);
        _surface.MouseLeave += (_, _) =>
        {
            if (_grab == null)
                OnHover(false);
        };
        _surface.MouseLeftButtonDown += OnPress;
        _surface.MouseMove += OnMove;
        _surface.MouseLeftButtonUp += OnRelease;
        _surface.LostMouseCapture += (_, _) => EndGrab();
        _surface.MouseWheel += (_, e) =>
        {
            _app.SetOverlayOpacity(Math.Clamp(_app.Settings.OverlayOpacity + (e.Delta > 0 ? 0.05 : -0.05), Settings.MinOpacity, 1));
            e.Handled = true;
        };
        _grip.MouseLeftButtonDown += (_, e) => { StartGrab("resize", _grip, e); e.Handled = true; };
        _opButton.MouseLeftButtonDown += (_, e) => { StartGrab("scrub", _opButton, e); e.Handled = true; };
        _button.MouseLeftButtonDown += (_, e) => e.Handled = true;
        _close.MouseLeftButtonDown += (_, e) => e.Handled = true;

        SourceInitialized += (_, _) => Native.MakeToolWindow(this, noActivate: true);
        Loaded += (_, _) => Arrive();
    }

    static Border Chip(UIElement child, Thickness padding)
    {
        var b = new Border { Child = child, Padding = padding, CornerRadius = new CornerRadius(0.45 * Em), Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "Hover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        return b;
    }

    public void ApplyTheme()
    {
        (Palette.AppsLight() ? Palette.LightPalette : Palette.Dark).ApplyTo(Resources);
        Ui.Repaint(this);
    }

    // ---------------- readings ----------------

    public void Update(Snapshot s, bool animate)
    {
        var cfg = _app.Settings;
        int ms = animate ? Motion.Reading(cfg.IntervalMs) : 0;
        var r = _rows;
        r["cpu"].Value.Text = Format.Pct(s.CpuPct);
        r["cpu"].Extra.Text = s.CpuTemp is double ct ? $"{Math.Round(ct)}°C" : "";
        r["cpu"].Extra.HeatFg(s.CpuTemp);
        r["cpu"].Bar.Set(s.CpuPct, ms);
        r["gpu"].Value.Text = s.GpuPct == null ? "–" : s.GpuAsleep ? "asleep" : Format.Pct(s.GpuPct);
        r["gpu"].Value.Fg(s.GpuAsleep ? "T3" : "T1");
        r["gpu"].Extra.Text = !s.GpuAsleep && s.GpuTemp is double gt ? $"{Math.Round(gt)}°C" : "";
        r["gpu"].Extra.HeatFg(s.GpuTemp);
        r["gpu"].Bar.Set(s.GpuPct, ms, s.GpuAsleep);
        r["ram"].Value.Text = Format.Pct(s.RamPct);
        r["ram"].Extra.Text = $"{Format.Gb(s.RamUsed)} GB";
        r["ram"].Bar.Set(s.RamPct, ms);
        r["disk"].Value.Text = Format.Pct(s.DiskPct);
        r["disk"].Extra.Text = s.DiskFree is double f ? $"{Math.Round(f / (1024.0 * 1024 * 1024))} GB" : "";
        r["disk"].Bar.Set(s.DiskPct, ms);
        r["cpu"].Extra.Visibility = r["gpu"].Extra.Visibility = cfg.ShowTemps ? Visibility.Visible : Visibility.Hidden;
        foreach (var row in r.Values)
            row.Bar.Visibility = cfg.ShowBars ? Visibility.Visible : Visibility.Collapsed;

        // Miniature: a challenger must lead by 12 points, so the readout
        // doesn't flicker between near-equal metrics.
        var usage = new Dictionary<string, double>
        {
            ["cpu"] = s.CpuPct, ["gpu"] = s.GpuAsleep || s.GpuPct == null ? -1 : s.GpuPct.Value, ["ram"] = s.RamPct, ["disk"] = s.DiskPct,
        };
        if (usage[_busiest] < 0)
            _busiest = "cpu";
        foreach (var (k, v) in usage)
        {
            if (v > usage[_busiest] + 12)
                _busiest = k;
        }
        foreach (var (k, v) in usage)
            _miniBars[k].Set(Math.Max(v, 0), ms);
        _miniName.Text = _busiest.ToUpperInvariant();
        _miniValue.Text = $"{Math.Round(Math.Max(usage[_busiest], 0))}%";
        double? temp = _busiest == "cpu" ? s.CpuTemp : _busiest == "gpu" ? s.GpuTemp : null;
        _miniTemp.Text = temp is double t && cfg.ShowTemps ? $"{Math.Round(t)}°" : "";
        _miniTemp.Visibility = _miniTemp.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _miniTemp.HeatFg(temp);
        _opLabel.Text = $"{Math.Round(cfg.OverlayOpacity * 100)}%";
        Remeasure();
    }

    // ---------------- geometry ----------------

    void Remeasure()
    {
        _scaleFull.ScaleX = _scaleFull.ScaleY = _s.Value;
        _scaleMini.ScaleX = _scaleMini.ScaleY = _s.Value;
        _full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _mini.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var F = _full.DesiredSize;
        var Mi = _mini.DesiredSize;
        bool changed = F != _F || Mi != _M;
        _F = F;
        _M = Mi;
        if (changed && IsLoaded)
            Frame();
    }

    double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;

    // The work area (screen minus taskbar) under a point, in device-independent px.
    Rect WorkArea(double x, double y)
    {
        double d = Dpi;
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)(x * d), (int)(y * d)));
        var wa = screen.WorkingArea;
        return new Rect(wa.Left / d, wa.Top / d, wa.Width / d, wa.Height / d);
    }

    // Is the middle of the full view at x, y on some monitor?
    bool OnAScreen(double x, double y)
    {
        double d = Dpi;
        var p = new System.Drawing.Point((int)((x + _F.Width / 2) * d), (int)((y + _F.Height / 2) * d));
        return System.Windows.Forms.Screen.AllScreens.Any(sc => sc.Bounds.Contains(p));
    }

    (double x0, double y0, double x1, double y1) Bounds(double x, double y)
    {
        var wa = WorkArea(x + _F.Width / 2, y + _F.Height / 2);
        return (wa.Left + EdgeGap, wa.Top + EdgeGap, Math.Max(wa.Left + EdgeGap, wa.Right - EdgeGap - _F.Width), Math.Max(wa.Top + EdgeGap, wa.Bottom - EdgeGap - _F.Height));
    }

    // Puts the full-view rectangle at x, y (kept on screen) without motion.
    public void Settle(double x, double y)
    {
        var b = Bounds(x, y);
        _fx.Set(Math.Clamp(x, b.x0, b.x1));
        _fy.Set(Math.Clamp(y, b.y0, b.y1));
        UpdateCorner(_fx.Value, _fy.Value, force: true);
        Frame();
    }

    void Frame()
    {
        if (Math.Abs(_scaleFull.ScaleX - _s.Value) > 1e-4)
            Remeasure();
        double P = Math.Clamp(_p.Value, 0, 1.04), Pc = Math.Clamp(_p.Value, 0, 1);
        double w = _M.Width + (_F.Width - _M.Width) * P, h = _M.Height + (_F.Height - _M.Height) * P;
        double winW = _F.Width + 2 * M, winH = _F.Height + 2 * M;
        if (Math.Abs(Width - winW) > 0.5 || Math.Abs(Height - winH) > 0.5)
        {
            Width = winW;
            Height = winH;
            _root.Width = winW;
            _root.Height = winH;
        }
        Left = _fx.Value - M;
        Top = _fy.Value - M;

        bool right = _h == 'r', bottom = _v == 'b';
        double sx = right ? M + _F.Width - w : M, sy = bottom ? M + _F.Height - h : M;
        foreach (var b in new[] { _shadow, _surface })
        {
            Canvas.SetLeft(b, sx);
            Canvas.SetTop(b, sy);
            b.Width = Math.Max(2, w);
            b.Height = Math.Max(2, h);
            b.CornerRadius = new CornerRadius(0.8 * Em * _s.Value);
        }
        _show.CenterX = right ? M + _F.Width : M;
        _show.CenterY = bottom ? M + _F.Height : M;

        double iw = w - 2, ih = h - 2; // inside the 1 px border
        Canvas.SetLeft(_full, right ? iw - _F.Width : 0);
        Canvas.SetTop(_full, bottom ? ih - _F.Height : 0);
        Canvas.SetLeft(_mini, right ? iw - _M.Width : 0);
        Canvas.SetTop(_mini, bottom ? ih - _M.Height : 0);

        // The miniature leaves early and the full view arrives late, so the
        // two never read as a double image.
        _mini.Opacity = Math.Clamp(1 - Pc / 0.4, 0, 1);
        _full.Opacity = Math.Clamp((Pc - 0.35) / 0.55, 0, 1);
        _mini.Visibility = Pc <= 0.45 ? Visibility.Visible : Visibility.Hidden;
        _full.Visibility = Pc >= 0.3 ? Visibility.Visible : Visibility.Hidden;

        double em = Em * _s.Value, bs = 1.7 * em;
        _button.Width = _button.Height = bs;
        _button.Padding = new Thickness((bs - 0.95 * em) / 2);
        _buttonGlyph.Width = _buttonGlyph.Height = 0.95 * em;
        double inset = right && bottom ? 1.55 * em : 0.3 * em;
        Canvas.SetLeft(_button, right ? iw - bs - inset : 0.3 * em);
        Canvas.SetTop(_button, bottom ? ih - bs - 0.25 * em : 0.25 * em);
        double gs = 1.4 * em;
        _grip.Width = _grip.Height = gs;
        Canvas.SetLeft(_grip, iw - gs);
        Canvas.SetTop(_grip, ih - gs);
        _grip.Visibility = Pc >= 0.98 ? Visibility.Visible : Visibility.Collapsed;
        _grip.Opacity = _hover || _grab == "resize" ? 1 : 0;
    }

    // The button faces the nearest screen corner; the header follows it.
    void UpdateCorner(double x, double y, bool force = false)
    {
        if (!force && _p.Value < 0.98 && _p.Target < 1)
            return;
        var wa = WorkArea(x + _F.Width / 2, y + _F.Height / 2);
        char h = x + _F.Width / 2 > wa.Left + wa.Width / 2 ? 'r' : 'l';
        char v = y + _F.Height / 2 > wa.Top + wa.Height / 2 ? 'b' : 't';
        if (h == _h && v == _v && !force)
            return;
        _h = h;
        _v = v;
        // Header at the edge the button is on, with room for the button.
        _full.Children.Clear();
        if (v == 'b')
        {
            _full.Children.Add(_rowsBox);
            _full.Children.Add(_head);
        }
        else
        {
            _full.Children.Add(_head);
            _full.Children.Add(_rowsBox);
        }
        _head.Margin = h == 'r'
            ? new Thickness(0.9 * Em, 0, v == 'b' ? 3.6 * Em : 2.4 * Em, 0)
            : new Thickness(2.3 * Em, 0, 0.9 * Em, 0);
        _rowsBox.Margin = v == 'b' ? new Thickness(0.9 * Em, 0.75 * Em, 0.9 * Em, 0) : new Thickness(0.9 * Em, 0, 0.9 * Em, 0.75 * Em);
        _mini.Margin = h == 'r'
            ? new Thickness(0.8 * Em, 0, v == 'b' ? 3.8 * Em : 2.5 * Em, 0)
            : new Thickness(2.6 * Em, 0, 0.8 * Em, 0);
        Remeasure();
    }

    // ---------------- miniature ----------------

    public void SetMini(bool on)
    {
        _buttonGlyph.Shape = on ? "grow" : "shrink";
        if (on)
        {
            // The pointer is on the button, which stays put: fold now and
            // don't reopen until the pointer has left once.
            if (_hover)
                _holdClosed = true;
            _p.To(0, Collapse.response, Collapse.damping);
        }
        else
        {
            _p.To(1, Expand.response, Expand.damping);
        }
        _loop.Kick();
    }

    void OnHover(bool hover)
    {
        _hover = hover;
        SyncOpacity(true);
        Frame();
        _leaveTimer.Stop();
        if (hover)
        {
            if (_app.Settings.OverlayMini && !_holdClosed)
            {
                _p.To(1, Expand.response, Expand.damping);
                _loop.Kick();
            }
            return;
        }
        _holdClosed = false;
        _leaveTimer.Start(); // a short grace period, so crossing a gap doesn't fold it
    }

    // Fully opaque while you're touching it, the chosen opacity otherwise.
    public void SyncOpacity(bool animate)
    {
        double target = _hover || _grab != null ? 1 : _app.Settings.OverlayOpacity;
        _root.To(OpacityProperty, target, animate ? Motion.Hover : 0);
        _opLabel.Text = $"{Math.Round(_app.Settings.OverlayOpacity * 100)}%";
    }

    // ---------------- drag, throw, resize, scrub ----------------

    Point ScreenDip(MouseEventArgs e)
    {
        var p = PointToScreen(e.GetPosition(this));
        double d = Dpi;
        return new Point(p.X / d, p.Y / d);
    }

    void StartGrab(string kind, UIElement capture, MouseButtonEventArgs e)
    {
        if (_grab != null)
            return;
        _grab = kind;
        _grabStart = ScreenDip(e);
        _grabFx = _fx.Value;
        _grabFy = _fy.Value;
        _grabS = _s.Value;
        _grabF = _F;
        _grabOpacity = _app.Settings.OverlayOpacity;
        _fx.Set(_fx.Value); // catch it mid-flight
        _fy.Set(_fy.Value);
        _s.Set(_s.Value);
        _moved = false;
        _hist.Clear();
        _hist.Add((Environment.TickCount64, _grabStart));
        capture.CaptureMouse();
        SyncOpacity(true);
        if (kind == "resize")
            Frame();
    }

    void OnPress(object sender, MouseButtonEventArgs e)
    {
        StartGrab("move", _surface, e);
        e.Handled = true;
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (_grab == null)
            return;
        var p = ScreenDip(e);
        double dx = p.X - _grabStart.X, dy = p.Y - _grabStart.Y;
        switch (_grab)
        {
            case "move":
                if (!_moved && Math.Sqrt(dx * dx + dy * dy) < 3)
                    return;
                _moved = true;
                var b = Bounds(_grabFx + dx, _grabFy + dy);
                _fx.Set(Spring.Band(_grabFx + dx, b.x0, b.x1, 160));
                _fy.Set(Spring.Band(_grabFy + dy, b.y0, b.y1, 160));
                _hist.Add((Environment.TickCount64, p));
                if (_hist.Count > 8)
                    _hist.RemoveAt(0);
                Frame();
                break;
            case "resize":
                double raw = _grabS * (((_grabF.Width + dx) * _grabF.Width + (_grabF.Height + dy) * _grabF.Height)
                    / (_grabF.Width * _grabF.Width + _grabF.Height * _grabF.Height));
                _s.Set(Spring.Band(raw, Settings.MinScale, MaxScale(), 0.5));
                _fx.Set(_grabFx);
                _fy.Set(_grabFy);
                Frame();
                break;
            case "scrub":
                _app.SetOverlayOpacity(Math.Clamp(Math.Round(_grabOpacity * 100 + dx / 1.5) / 100, Settings.MinOpacity, 1));
                break;
        }
    }

    // Largest scale that still fits on screen from the current top-left.
    double MaxScale()
    {
        var wa = WorkArea(_grabFx, _grabFy);
        double fit = Math.Min((wa.Right - EdgeGap - _grabFx) / _grabF.Width, (wa.Bottom - EdgeGap - _grabFy) / _grabF.Height);
        return Math.Max(Settings.MinScale, Math.Min(Settings.MaxScale, _grabS * fit));
    }

    void OnRelease(object sender, MouseButtonEventArgs e)
    {
        if (_grab == "move" && _moved)
        {
            // Velocity over the last 100 ms, projected to where it would come to rest.
            long now = Environment.TickCount64;
            var recent = _hist.FindAll(h => now - h.t < 100);
            double vx = 0, vy = 0;
            if (recent.Count > 1)
            {
                var (t0, p0) = recent[0];
                var (t1, p1) = recent[^1];
                double dt = Math.Max(16, t1 - t0) / 1000.0;
                vx = Math.Clamp((p1.X - p0.X) / dt, -5000, 5000);
                vy = Math.Clamp((p1.Y - p0.Y) / dt, -5000, 5000);
            }
            double px = _fx.Value + Spring.Project(vx), py = _fy.Value + Spring.Project(vy);
            var b = Bounds(px, py);
            double tx = Math.Clamp(px, b.x0, b.x1), ty = Math.Clamp(py, b.y0, b.y1);
            _fx.To(tx, 0.42, px != tx ? 0.8 : 1, vx);
            _fy.To(ty, 0.42, py != ty ? 0.8 : 1, vy);
            _loop.Kick();
            UpdateCorner(tx, ty);
            _app.SaveOverlayPosition(tx, ty);
        }
        else if (_grab == "resize")
        {
            double target = Math.Clamp(_s.Value, Settings.MinScale, MaxScale());
            _s.To(target, 0.3, 1);
            _loop.Kick();
            _app.SaveOverlayScale(target);
            var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
            settle.Tick += (_, _) =>
            {
                settle.Stop();
                Remeasure();
                UpdateCorner(_fx.Value, _fy.Value);
            };
            settle.Start();
        }
        Mouse.Capture(null);
        EndGrab();
        e.Handled = true;
    }

    void EndGrab()
    {
        if (_grab == null)
            return;
        _grab = null;
        _hover = _surface.IsMouseOver;
        SyncOpacity(true);
        if (!_hover)
            OnHover(false);
        Frame();
    }

    // ---------------- arriving and leaving ----------------

    void Arrive()
    {
        var cfg = _app.Settings;
        Remeasure();
        // Any monitor, including ones left of or above the main one; if that
        // monitor is gone, back to the default corner.
        if (double.IsFinite(cfg.OverlayX) && double.IsFinite(cfg.OverlayY) && OnAScreen(cfg.OverlayX, cfg.OverlayY))
        {
            Settle(cfg.OverlayX, cfg.OverlayY);
        }
        else
        {
            var wa = SystemParameters.WorkArea;
            Settle(wa.Right - _F.Width - 24, wa.Top + 24);
        }
        SyncOpacity(false);
        if (Motion.Enabled)
        {
            double target = _root.Opacity;
            _root.Opacity = 0;
            _show.ScaleX = _show.ScaleY = 0.96;
            _root.To(OpacityProperty, target, 220);
            _show.To(ScaleTransform.ScaleXProperty, 1, 220);
            _show.To(ScaleTransform.ScaleYProperty, 1, 220);
        }
    }

    // Fade and shrink toward its corner, then go.
    public void Dismiss()
    {
        if (_dismissing)
            return;
        _dismissing = true;
        _loop.Stop();
        IsHitTestVisible = false;
        if (!Motion.Enabled)
        {
            Close();
            return;
        }
        _root.To(OpacityProperty, 0, 150);
        _show.To(ScaleTransform.ScaleXProperty, 0.96, 150);
        _show.To(ScaleTransform.ScaleYProperty, 0.96, 150, done: Close);
    }

    protected override void OnClosed(EventArgs e)
    {
        _loop.Stop();
        _leaveTimer.Stop();
        base.OnClosed(e);
    }
}
