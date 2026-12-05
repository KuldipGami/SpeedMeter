// SpeedMeter's controls and charts. Values animate through dependency
// properties and everything draws itself, reading brushes from the window's
// resources (see Palette.ApplyTo), so a theme switch only needs a repaint.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SpeedMeter.Core;

namespace SpeedMeter.UI;

public static class Ui
{
    public static Brush Res(this FrameworkElement e, string key) => e.TryFindResource(key) as Brush ?? Brushes.Gray;

    public static Palette Pal(this FrameworkElement e) => e.TryFindResource("Palette") as Palette ?? Palette.Dark;

    public static TextBlock Text(string text, double size, string brush, bool mono = false, FontWeight? weight = null)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontFamily = mono ? Fonts.Mono : Fonts.Sans,
            FontWeight = weight ?? FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.None,
        };
        if (mono)
            System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static void Fg(this TextBlock t, string brush) => t.SetResourceReference(TextBlock.ForegroundProperty, brush);

    // Warm / hot colour for a temperature, else the given brush.
    public static void HeatFg(this TextBlock t, double? celsius, string normal = "T2") =>
        t.Fg(Format.Heat(celsius) switch { 2 => "Hot", 1 => "Warm", _ => normal });

    // Repaints every self-drawn element (after a theme switch).
    public static void Repaint(DependencyObject root)
    {
        if (root is UIElement u)
            u.InvalidateVisual();
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            Repaint(VisualTreeHelper.GetChild(root, i));
    }

    public static FormattedText Formatted(Visual v, string text, double size, Brush brush, bool mono = true, FontWeight? weight = null) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(mono ? Fonts.Mono : Fonts.Sans, FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(v).PixelsPerDip);
}

// A label over an invisible "widest" twin, so its column never changes width.
public sealed class FixedText : Grid
{
    public readonly TextBlock Label;
    readonly TextBlock _ghost;

    public FixedText(string widest, double size, string brush, bool mono, HorizontalAlignment align, FontWeight? weight = null)
    {
        _ghost = Ui.Text(widest, size, brush, mono, weight);
        _ghost.Visibility = Visibility.Hidden;
        Label = Ui.Text("", size, brush, mono, weight);
        Label.HorizontalAlignment = align;
        Children.Add(_ghost);
        Children.Add(Label);
    }

    public string Widest
    {
        set
        {
            if (_ghost.Text != value)
                _ghost.Text = value;
        }
    }
}

// ------------------------------------------------------------------
// Line icons, drawn in the Foreground brush
// ------------------------------------------------------------------
public sealed class Glyph : FrameworkElement
{
    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(Glyph), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    static readonly Dictionary<string, (double box, double width, double[][] lines, double[][]? circles)> Shapes = new()
    {
        ["down"] = (24, 1.5, new[] { new double[] { 12, 5, 12, 19 }, new double[] { 19, 12, 12, 19, 5, 12 } }, null),
        ["up"] = (24, 1.5, new[] { new double[] { 12, 19, 12, 5 }, new double[] { 5, 12, 12, 5, 19, 12 } }, null),
        ["back"] = (24, 1.5, new[] { new double[] { 15, 18, 9, 12, 15, 6 } }, null),
        ["sliders"] = (24, 1.5, new[] { new double[] { 20, 7, 11, 7 }, new double[] { 14, 17, 5, 17 } }, new[] { new double[] { 17, 17, 3 }, new double[] { 7, 7, 3 } }),
        ["shrink"] = (16, 1.6, new[] { new double[] { 9.5, 2.5, 9.5, 6.5, 13.5, 6.5 }, new double[] { 6.5, 13.5, 6.5, 9.5, 2.5, 9.5 }, new double[] { 9.5, 6.5, 14, 2 }, new double[] { 6.5, 9.5, 2, 14 } }, null),
        ["grow"] = (16, 1.6, new[] { new double[] { 10, 2, 14, 2, 14, 6 }, new double[] { 6, 14, 2, 14, 2, 10 }, new double[] { 14, 2, 9.5, 6.5 }, new double[] { 2, 14, 6.5, 9.5 } }, null),
        ["grip"] = (10, 1.4, new[] { new double[] { 9, 3, 3, 9 }, new double[] { 9, 7, 7, 9 } }, null),
        ["close"] = (16, 1.6, new[] { new double[] { 4, 4, 12, 12 }, new double[] { 12, 4, 4, 12 } }, null),
        ["opacity"] = (16, 1.4, Array.Empty<double[]>(), new[] { new double[] { 8, 8, 5.5 } }),
    };

    string _name;

    public Glyph(string name, double size, string brush)
    {
        _name = name;
        Width = Height = size;
        SetResourceReference(ForegroundProperty, brush);
        VerticalAlignment = VerticalAlignment.Center;
    }

    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public string Shape
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                InvalidateVisual();
            }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (box, width, lines, circles) = Shapes[_name];
        double k = Math.Min(ActualWidth, ActualHeight) / box;
        var pen = new Pen(Foreground, width * k) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        double ox = (ActualWidth - box * k) / 2, oy = (ActualHeight - box * k) / 2;
        Point P(double x, double y) => new(ox + x * k, oy + y * k);
        foreach (var l in lines)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(P(l[0], l[1]), false, false);
                for (int i = 2; i < l.Length; i += 2)
                    c.LineTo(P(l[i], l[i + 1]), true, true);
            }
            dc.DrawGeometry(null, pen, g);
        }
        foreach (var c in circles ?? Array.Empty<double[]>())
            dc.DrawEllipse(null, pen, P(c[0], c[1]), c[2] * k, c[2] * k);
        if (_name == "opacity")
        {
            // ◐: the left half filled
            var half = new StreamGeometry();
            using (var g = half.Open())
            {
                g.BeginFigure(P(8, 2.5), true, true);
                g.ArcTo(P(8, 13.5), new Size(5.5 * k, 5.5 * k), 0, false, SweepDirection.Counterclockwise, true, false);
            }
            dc.DrawGeometry(Foreground, null, half);
        }
    }
}

// ------------------------------------------------------------------
// The scale: a 0-100 % bar with the index tick on its current value
// ------------------------------------------------------------------
public sealed class ScaleBar : FrameworkElement
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(ScaleBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TickOpacityProperty = DependencyProperty.Register(
        nameof(TickOpacity), typeof(double), typeof(ScaleBar), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    readonly double _track;

    public ScaleBar(double height = 9, double track = 3)
    {
        Height = height;
        _track = track;
        HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
    public double TickOpacity { get => (double)GetValue(TickOpacityProperty); set => SetValue(TickOpacityProperty, value); }

    // pct: 0-100 or null; off hides the tick (a sleeping GPU)
    public void Set(double? pct, int ms, bool off = false)
    {
        this.To(FractionProperty, Math.Clamp((pct ?? 0) / 100, 0, 1), ms);
        this.To(TickOpacityProperty, off ? 0 : 1, 160);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, y = (h - _track) / 2;
        double r = Math.Min(2, _track / 2);
        dc.DrawRoundedRectangle(this.Res("Track"), null, new Rect(0, y, w, _track), r, r);
        double f = Math.Clamp(Fraction, 0, 1);
        if (f > 0)
            dc.DrawRoundedRectangle(this.Res("Fill"), null, new Rect(0, y, w * f, _track), r, r);
        if (TickOpacity > 0.01)
        {
            dc.PushOpacity(TickOpacity);
            dc.DrawRoundedRectangle(this.Res("Tick"), null, new Rect(Math.Clamp(w * f - 1, -1, w - 1), 0, 2, h), 1, 1);
            dc.Pop();
        }
    }
}

// The miniature's tiny vertical bar: fill from the bottom, tick on top.
public sealed class MiniBar : FrameworkElement
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(MiniBar), new FrameworkPropertyMetadata(0.06, FrameworkPropertyMetadataOptions.AffectsRender));

    public MiniBar()
    {
        Width = 3.6;
        Height = 13.6;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty, value); }

    public void Set(double pct, int ms) => this.To(FractionProperty, Math.Clamp(pct / 100, 0.06, 1), ms);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, f = Fraction;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 1.5, 1.5));
        dc.DrawRectangle(this.Res("Track"), null, new Rect(0, 0, w, h));
        dc.DrawRectangle(this.Res("Fill"), null, new Rect(0, h * (1 - f), w, h * f));
        dc.DrawRectangle(this.Res("Tick"), null, new Rect(0, h * (1 - f), w, Math.Max(1.5, h * 0.12)));
        dc.Pop();
    }
}

// ------------------------------------------------------------------
// Controls
// ------------------------------------------------------------------
public sealed class ToggleSwitch : FrameworkElement
{
    public static readonly DependencyProperty KnobProperty = DependencyProperty.Register(
        nameof(Knob), typeof(double), typeof(ToggleSwitch), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    bool _checked;
    public event Action<bool>? Toggled;

    public ToggleSwitch()
    {
        Width = 32;
        Height = 20;
        Focusable = true;
        Cursor = Cursors.Hand;
        VerticalAlignment = VerticalAlignment.Center;
        MouseLeftButtonUp += (_, e) =>
        {
            if (IsEnabled)
                Toggle();
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Space or Key.Enter)
            {
                Toggle();
                e.Handled = true;
            }
        };
        IsEnabledChanged += (_, _) => InvalidateVisual();
    }

    public double Knob { get => (double)GetValue(KnobProperty); set => SetValue(KnobProperty, value); }

    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (_checked == value)
                return;
            _checked = value;
            this.To(KnobProperty, value ? 1 : 0, IsLoaded ? Motion.Switch : 0);
        }
    }

    void Toggle()
    {
        IsChecked = !_checked;
        Toggled?.Invoke(_checked);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var on = Knob > 0.5;
        var track = on ? this.Res("T1") : this.Res("SwOff");
        dc.DrawRoundedRectangle(track, on ? null : new Pen(this.Res("Line2"), 1), new Rect(0.5, 0.5, 31, 19), 9.5, 9.5);
        double x = 3 + 12 * Knob;
        dc.DrawEllipse(on ? this.Res("Surf") : this.Res("T3"), null, new Point(x + 7, 10), 7, 7);
        if (IsKeyboardFocused)
            dc.DrawRoundedRectangle(null, new Pen(this.Res("T2"), 1.5), new Rect(-2, -2, 36, 24), 12, 12);
    }
}

// Lays children out at their natural width and shares the extra space evenly.
public sealed class FlexRow : Panel
{
    public double Spacing { get; set; } = 2;

    protected override Size MeasureOverride(Size available)
    {
        double w = 0, h = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new Size(double.PositiveInfinity, available.Height));
            w += c.DesiredSize.Width;
            h = Math.Max(h, c.DesiredSize.Height);
        }
        w += Spacing * Math.Max(0, InternalChildren.Count - 1);
        return new Size(double.IsInfinity(available.Width) ? w : Math.Max(w, available.Width), h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        int n = InternalChildren.Count;
        double natural = InternalChildren.Cast<UIElement>().Sum(c => c.DesiredSize.Width) + Spacing * Math.Max(0, n - 1);
        double extra = n > 0 ? Math.Max(0, final.Width - natural) / n : 0;
        double x = 0;
        foreach (UIElement c in InternalChildren)
        {
            double w = c.DesiredSize.Width + extra;
            c.Arrange(new Rect(x, 0, w, final.Height));
            x += w + Spacing;
        }
        return final;
    }
}

// A row of choices with one indicator that travels to the chosen one.
public sealed class Segmented : Border
{
    readonly Border _indicator;
    readonly System.Windows.Media.TranslateTransform _move = new();
    readonly List<(Border btn, TextBlock text, object value)> _buttons = new();
    object? _value;

    public Segmented(IEnumerable<(object value, string label)> choices, Action<object> onChoose, double height = 28)
    {
        SetResourceReference(BackgroundProperty, "Raised");
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(2);
        var grid = new Grid();
        _indicator = new Border { CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = _move, Width = 0 };
        _indicator.SetResourceReference(BackgroundProperty, "SegOn");
        grid.Children.Add(_indicator);
        var row = new FlexRow();
        foreach (var (value, label) in choices)
        {
            var text = Ui.Text(label, 12, "T2");
            text.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new Border { Height = height, Padding = new Thickness(6, 0, 6, 0), Background = Brushes.Transparent, CornerRadius = new CornerRadius(8), Child = text, Cursor = Cursors.Hand };
            object v = value;
            b.MouseEnter += (_, _) => text.Fg("T1");
            b.MouseLeave += (_, _) => text.Fg(Equals(_value, v) ? "T1" : "T2");
            b.MouseLeftButtonUp += (_, e) =>
            {
                onChoose(v);
                e.Handled = true;
            };
            row.Children.Add(b);
            _buttons.Add((b, text, v));
        }
        grid.Children.Add(row);
        Child = grid;
        row.LayoutUpdated += (_, _) =>
        {
            if (_indicator.Width == 0 && _value != null)
                Place(false);
        };
    }

    public void SetValue(object value, bool animate = true)
    {
        bool changed = !Equals(_value, value);
        _value = value;
        foreach (var (_, text, v) in _buttons)
            text.Fg(Equals(v, value) ? "T1" : "T2");
        if (changed || _indicator.Width == 0)
            Place(animate && changed);
    }

    void Place(bool animate)
    {
        var hit = _buttons.FirstOrDefault(b => Equals(b.value, _value));
        if (hit.btn == null || hit.btn.ActualWidth <= 0)
            return;
        var p = hit.btn.TranslatePoint(new Point(0, 0), (UIElement)_indicator.Parent);
        _indicator.Height = hit.btn.ActualHeight;
        int ms = animate ? Motion.Segment : 0;
        _move.To(System.Windows.Media.TranslateTransform.XProperty, p.X, ms, Motion.Travel);
        _indicator.To(WidthProperty, hit.btn.ActualWidth, _indicator.Width == 0 ? 0 : ms, Motion.Travel);
    }
}

// Slider with the index tick as its thumb; value 0-1.
public sealed class TickSlider : FrameworkElement
{
    double _value;
    bool _dragging;
    public event Action<double>? Changed;

    public TickSlider()
    {
        Width = 136;
        Height = 16;
        Focusable = true;
        Cursor = Cursors.Hand;
        VerticalAlignment = VerticalAlignment.Center;
        MouseLeftButtonDown += (_, e) =>
        {
            _dragging = CaptureMouse();
            Set(FromX(e.GetPosition(this).X));
            e.Handled = true;
        };
        MouseMove += (_, e) =>
        {
            if (_dragging)
                Set(FromX(e.GetPosition(this).X));
        };
        MouseLeftButtonUp += (_, _) =>
        {
            _dragging = false;
            ReleaseMouseCapture();
        };
        MouseWheel += (_, e) =>
        {
            Set(_value + (e.Delta > 0 ? 0.05 : -0.05));
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Right or Key.Up) Set(_value + 0.05);
            else if (e.Key is Key.Left or Key.Down) Set(_value - 0.05);
            else return;
            e.Handled = true;
        };
    }

    public double Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, 0, 1);
            InvalidateVisual();
        }
    }

    double FromX(double x) => (x - 2) / Math.Max(1, ActualWidth - 4);

    void Set(double v)
    {
        double before = _value;
        Value = v;
        if (_value != before)
            Changed?.Invoke(_value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // whole area clickable
        dc.DrawRoundedRectangle(this.Res("Track"), null, new Rect(0, (h - 3) / 2, w, 3), 1.5, 1.5);
        dc.DrawRoundedRectangle(this.Res("Fill"), null, new Rect(0, (h - 3) / 2, w * _value, 3), 1.5, 1.5);
        double th = _dragging ? h * 1.15 : h;
        dc.DrawRoundedRectangle(this.Res("Tick"), null, new Rect(_value * (w - 4), (h - th) / 2, 4, th), 2, 2);
    }
}

// ------------------------------------------------------------------
// The menu's chart, last minute: the network trace (download above the
// line, upload below) or one or two lines on a fixed scale. Drawn in design
// units (344 × 108) scaled to the real size.
// ------------------------------------------------------------------
public sealed class TraceChart : FrameworkElement
{
    const double W = 344, Y0 = 70, HDown = 56, HUp = 24, Top = 14, Bottom = 94;

    public static readonly DependencyProperty ShiftProperty = DependencyProperty.Register(
        nameof(Shift), typeof(double), typeof(TraceChart), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty DataOpacityProperty = DependencyProperty.Register(
        nameof(DataOpacity), typeof(double), typeof(TraceChart), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty Tick0Property = DependencyProperty.Register(
        nameof(Tick0), typeof(double), typeof(TraceChart), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty Tick1Property = DependencyProperty.Register(
        nameof(Tick1), typeof(double), typeof(TraceChart), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    sealed record Series(Point?[] Pts, string Color, double FillAlpha, double Base);

    List<Series> _series = new();
    double? _baseline = Y0;
    string _top = "", _bottom = "";
    object? _key;

    public TraceChart()
    {
        Width = W;
        Height = 108;
    }

    public double Shift { get => (double)GetValue(ShiftProperty); set => SetValue(ShiftProperty, value); }
    public double DataOpacity { get => (double)GetValue(DataOpacityProperty); set => SetValue(DataOpacityProperty, value); }
    public double Tick0 { get => (double)GetValue(Tick0Property); set => SetValue(Tick0Property, value); }
    public double Tick1 { get => (double)GetValue(Tick1Property); set => SetValue(Tick1Property, value); }

    static double Step(int count) => W / (count - 2);

    public void ShowNetwork(double?[] down, double?[] up, (double bytes, string label) ds, (double bytes, string label) us, int ms)
    {
        double step = Step(down.Length);
        Commit("net", Y0, ds.label, us.label, new List<Series>
        {
            new(down.Select((v, i) => (Point?)new Point((i - 1) * step, Y0 - Math.Min(1, (v ?? 0) / ds.bytes) * HDown)).ToArray(), "T1", 0.08, Y0),
            new(up.Select((v, i) => (Point?)new Point((i - 1) * step, Y0 + Math.Min(1, (v ?? 0) / us.bytes) * HUp)).ToArray(), "T2", 0.10, Y0),
        }, ms);
    }

    public void ShowLines(object key, double?[][] lines, double min, double max, string top, string bottom, int ms)
    {
        double step = Step(lines[0].Length);
        double Y(double v) => Bottom - Math.Clamp((v - min) / (max - min), 0, 1) * (Bottom - Top);
        Commit(key, null, top, bottom, lines.Select((values, n) => new Series(
            values.Select((v, i) => v is double d ? (Point?)new Point((i - 1) * step, Y(d)) : null).ToArray(),
            n == 0 ? "T1" : "T2", lines.Length == 1 ? 0.08 : 0, Bottom)).ToList(), ms);
    }

    void Commit(object key, double? baseline, string top, string bottom, List<Series> series, int ms)
    {
        bool switched = !Equals(key, _key);
        _key = key;
        _series = series;
        _baseline = baseline;
        _top = top;
        _bottom = bottom;
        double step = Step(series[0].Pts.Length);
        if (switched && IsVisible)
        {
            // A different graph: fade it in rather than sliding.
            DataOpacity = 0;
            this.To(DataOpacityProperty, 1, 160);
            this.To(ShiftProperty, 0, 0);
            ms = 0;
        }
        else if (ms > 0 && IsVisible)
        {
            // Slide in from the right by one step: the newest reading arrives at "now".
            BeginAnimation(ShiftProperty, null);
            Shift = step;
            this.To(ShiftProperty, 0, ms);
        }
        var last0 = series.ElementAtOrDefault(0)?.Pts[^1];
        var last1 = series.ElementAtOrDefault(1)?.Pts[^1];
        SetTick(Tick0Property, last0, ms);
        SetTick(Tick1Property, last1, ms);
        InvalidateVisual();
    }

    void SetTick(DependencyProperty p, Point? last, int ms)
    {
        if (last is not Point pt)
        {
            BeginAnimation(p, null);
            SetValue(p, double.NaN);
            return;
        }
        if (double.IsNaN((double)GetValue(p)))
            ms = 0;
        this.To(p, pt.Y, ms);
    }

    // Smooth path with no overshoot below the axis.
    static void Monotone(StreamGeometryContext g, IList<Point> p)
    {
        int n = p.Count;
        var m = new double[n];
        var d = new double[n - 1];
        for (int i = 0; i < n - 1; i++)
            d[i] = (p[i + 1].Y - p[i].Y) / (p[i + 1].X - p[i].X);
        m[0] = d[0];
        m[n - 1] = d[n - 2];
        for (int i = 1; i < n - 1; i++)
            m[i] = d[i - 1] * d[i] <= 0 ? 0 : 3 * (d[i - 1] + d[i]) / ((2 * d[i] + d[i - 1]) / d[i - 1] + (d[i] + 2 * d[i - 1]) / d[i]);
        for (int i = 0; i < n - 1; i++)
        {
            double h = (p[i + 1].X - p[i].X) / 3;
            g.BezierTo(new Point(p[i].X + h, p[i].Y + m[i] * h), new Point(p[i + 1].X - h, p[i + 1].Y - m[i + 1] * h), p[i + 1], true, true);
        }
    }

    static IEnumerable<List<Point>> Runs(Point?[] pts)
    {
        var run = new List<Point>();
        foreach (var p in pts)
        {
            if (p is Point q)
                run.Add(q);
            else if (run.Count > 0)
            {
                yield return run;
                run = new List<Point>();
            }
        }
        if (run.Count > 0)
            yield return run;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double k = ActualWidth / W;
        if (k <= 0 || _series.Count == 0)
            return;
        dc.PushTransform(new ScaleTransform(k, k));
        var line2 = new Pen(this.Res("Line2"), 1 / k) { DashStyle = new DashStyle(new[] { 2.0 * k, 4.0 * k }, 0) };
        dc.DrawLine(line2, new Point(0, Top + 0.5), new Point(W, Top + 0.5));
        dc.DrawLine(line2, new Point(0, Bottom + 0.5), new Point(W, Bottom + 0.5));
        if (_baseline is double b)
            dc.DrawLine(new Pen(this.Res("Line2"), 1 / k), new Point(0, b + 0.5), new Point(W, b + 0.5));

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, W, 108)));
        dc.PushTransform(new TranslateTransform(Shift, 0));
        dc.PushOpacity(DataOpacity);
        foreach (var s in _series)
        {
            var color = ((SolidColorBrush)this.Res(s.Color)).Color;
            foreach (var run in Runs(s.Pts))
            {
                if (run.Count < 2)
                    continue;
                if (s.FillAlpha > 0)
                {
                    var area = new StreamGeometry();
                    using (var g = area.Open())
                    {
                        g.BeginFigure(run[0], true, true);
                        Monotone(g, run);
                        g.LineTo(new Point(run[^1].X, s.Base), false, false);
                        g.LineTo(new Point(run[0].X, s.Base), false, false);
                    }
                    dc.DrawGeometry(new SolidColorBrush(Color.FromArgb((byte)(s.FillAlpha * 255), color.R, color.G, color.B)), null, area);
                }
                var path = new StreamGeometry();
                using (var g = path.Open())
                {
                    g.BeginFigure(run[0], false, false);
                    Monotone(g, run);
                }
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.5) { LineJoin = PenLineJoin.Round }, path);
            }
        }
        dc.Pop();
        dc.Pop();
        dc.Pop();

        // The index tick on the newest reading of each line.
        if (!double.IsNaN(Tick0))
            dc.DrawRoundedRectangle(this.Res("Tick"), null, new Rect(W - 2, Tick0 - 7, 2, 14), 1, 1);
        if (!double.IsNaN(Tick1))
            dc.DrawRoundedRectangle(this.Res("T2"), null, new Rect(W - 2, Tick1 - 6, 2, 12), 1, 1);
        dc.Pop();

        var t3 = this.Res("T3");
        dc.DrawText(Ui.Formatted(this, _top, 11, t3), new Point(0, 0));
        var bt = Ui.Formatted(this, _bottom, 11, t3);
        dc.DrawText(bt, new Point(0, ActualHeight - bt.Height));
        var now = Ui.Formatted(this, "now", 11, t3);
        dc.DrawText(now, new Point(ActualWidth - now.Width, ActualHeight - now.Height));
    }
}

// Heat ribbon: CPU and GPU temperature over the last minute, one cell per
// reading; neutral below 70 °C, amber to ember above.
public sealed class HeatRibbon : FrameworkElement
{
    const double W = 344, X = 36, Cells = 263, Row = 12, Gap = 4;

    public static readonly DependencyProperty ShiftProperty = DependencyProperty.Register(
        nameof(Shift), typeof(double), typeof(HeatRibbon), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    double?[] _cpu = Array.Empty<double?>(), _gpu = Array.Empty<double?>();

    public HeatRibbon()
    {
        Width = W;
        Height = 28;
    }

    public double Shift { get => (double)GetValue(ShiftProperty); set => SetValue(ShiftProperty, value); }

    public void Update(double?[] cpu, double?[] gpu, int ms)
    {
        _cpu = (double?[])cpu.Clone();
        _gpu = (double?[])gpu.Clone();
        if (ms > 0 && IsVisible)
        {
            BeginAnimation(ShiftProperty, null);
            Shift = Cells / (_cpu.Length - 1);
            this.To(ShiftProperty, 0, ms);
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_cpu.Length < 2)
            return;
        double k = ActualWidth / W;
        var pal = this.Pal();
        double cw = Cells / (_cpu.Length - 1);
        dc.PushTransform(new ScaleTransform(k, k));
        dc.PushClip(new RectangleGeometry(new Rect(X, 0, Cells, Row * 2 + Gap)));
        dc.PushTransform(new TranslateTransform(Shift, 0));
        var track = (SolidColorBrush)this.Res("Track");
        var empty = new SolidColorBrush(Color.FromArgb((byte)(track.Color.A / 2), track.Color.R, track.Color.G, track.Color.B));
        for (int row = 0; row < 2; row++)
        {
            var temps = row == 0 ? _cpu : _gpu;
            for (int i = 0; i < temps.Length; i++)
            {
                var brush = temps[i] is double t ? new SolidColorBrush(pal.HeatColor(t)) : empty;
                dc.DrawRectangle(brush, null, new Rect(X + (i - 1) * cw, row * (Row + Gap), cw + 0.4, Row));
            }
        }
        dc.Pop();
        dc.Pop();
        dc.DrawRoundedRectangle(this.Res("Tick"), null, new Rect(X + Cells, -2, 2, 32), 1, 1);
        dc.Pop();

        var t3 = this.Res("T3");
        for (int row = 0; row < 2; row++)
        {
            double y = row * (Row + Gap) * k;
            var name = Ui.Formatted(this, row == 0 ? "CPU" : "GPU", 11, t3);
            dc.DrawText(name, new Point(0, y + (Row * k - name.Height) / 2));
            double? last = (row == 0 ? _cpu : _gpu)[^1];
            var c = last is double d ? new SolidColorBrush(pal.HeatText(d, pal.T2)) : this.Res("T2");
            var value = Ui.Formatted(this, last is double v ? $"{Math.Round(v)}°" : "off", 11, c);
            dc.DrawText(value, new Point(ActualWidth - value.Width, y + (Row * k - value.Height) / 2));
        }
    }
}
