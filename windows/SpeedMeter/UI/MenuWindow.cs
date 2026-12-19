// The menu: a monitor page (chart of your choice, today's totals, system,
// heat ribbon) and a settings page. Opens upward out of the taskbar strip and
// closes when you click anywhere else or press Esc.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using SpeedMeter.Core;
using SpeedMeter.Platform;

namespace SpeedMeter.UI;

public sealed class MenuWindow : Window
{
    const double Shadow = 28, CardWidth = 376;

    sealed record Row(TextBlock Name, TextBlock Value, ScaleBar Bar, TextBlock? Meta = null);

    readonly AppController _app;
    readonly Border _card;
    readonly Grid _pages;
    readonly ScrollViewer _scroll;
    readonly StackPanel _monitor, _settings;
    readonly ScaleTransform _scale = new(1, 1);
    readonly TranslateTransform _rise = new();
    readonly TranslateTransform _monitorShift = new(), _settingsShift = new();
    string _page = "monitor";
    bool _closing;
    public DateTime ClosedAt { get; private set; } = DateTime.MinValue;
    public bool IsOpen { get; private set; }
    double _anchorTop;

    // monitor page
    TextBlock _title = null!, _rate = null!, _downNum = null!, _downUnit = null!, _upNum = null!, _upUnit = null!;
    Glyph _downGlyph = null!, _upGlyph = null!;
    Segmented _graphSeg = null!;
    TraceChart _trace = null!;
    TextBlock _todayDown = null!, _todayUp = null!, _heatNote = null!;
    Row _cpuRow = null!, _ramRow = null!;
    StackPanel _diskRows = null!;
    readonly List<Row> _diskRowList = new();
    string? _diskKey;
    StackPanel _gpuRows = null!;
    readonly List<Row> _gpuRowList = new();
    HeatRibbon _ribbon = null!;

    // settings page
    readonly Dictionary<string, (FrameworkElement row, ToggleSwitch sw)> _switches = new();
    FrameworkElement _opacityRow = null!;
    TickSlider _opacity = null!;
    TextBlock _opacityValue = null!;
    Segmented _unitSeg = null!, _refreshSeg = null!, _placeSeg = null!;
    TextBox _customBox = null!;
    FrameworkElement _customWrap = null!;
    bool _customMode, _syncing;

    public MenuWindow(AppController app)
    {
        _app = app;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Manual;
        Title = "SpeedMeter";
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        UseLayoutRounding = true;
        FontFamily = Fonts.Sans;

        _monitor = BuildMonitor();
        _settings = BuildSettings();
        _monitor.RenderTransform = _monitorShift;
        _settings.RenderTransform = _settingsShift;
        _settings.Visibility = Visibility.Collapsed;
        _pages = new Grid { ClipToBounds = true, VerticalAlignment = VerticalAlignment.Bottom };
        _pages.Children.Add(_monitor);
        _pages.Children.Add(_settings);
        // On a short screen the card stops at the top of the work area and
        // its pages scroll.
        _scroll = new ScrollViewer
        {
            Content = _pages,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            PanningMode = PanningMode.VerticalOnly,
            Template = ThinScrollTemplate(),
        };

        _card = new Border
        {
            Width = CardWidth,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Child = _scroll,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            RenderTransform = new TransformGroup { Children = { _scale, _rise } },
            Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 10, Direction = 270, Opacity = 0.45, Color = Colors.Black },
        };
        _card.SetResourceReference(Border.BackgroundProperty, "Surf");
        _card.SetResourceReference(Border.BorderBrushProperty, "Line2");
        Content = new Grid { Margin = new Thickness(Shadow), Children = { _card } };

        Deactivated += (_, _) => CloseMenu();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseMenu(animate: false);
                e.Handled = true;
            }
        };
        SourceInitialized += (_, _) => Native.MakeToolWindow(this, noActivate: false);
        // If the card outgrows the window, grow upward (the bottom stays on the
        // strip); the card's MaxHeight keeps it below the top of the work area.
        _card.SizeChanged += (_, _) =>
        {
            double need = _card.ActualHeight + Shadow * 2 + 4;
            if (IsOpen && need > Height)
            {
                Height = need;
                Top = _anchorTop - 8 - Height + Shadow;
            }
        };
    }

    // ---------------- building blocks ----------------

    // A ScrollViewer whose bar is a thin rounded thumb laid over the content's
    // right edge (it takes no width, so the pages keep their layout).
    sealed class ThinTrack : System.Windows.Controls.Primitives.Track
    {
        static ControlTemplate? _thumb;

        public ThinTrack()
        {
            IsDirectionReversed = true;
            Thumb = new System.Windows.Controls.Primitives.Thumb { Template = _thumb ??= ThumbTemplate() };
        }

        static ControlTemplate ThumbTemplate()
        {
            var face = new FrameworkElementFactory(typeof(Border));
            face.SetValue(Border.CornerRadiusProperty, new CornerRadius(2.5));
            face.SetResourceReference(Border.BackgroundProperty, "T3");
            face.SetValue(OpacityProperty, 0.45);
            face.Name = "face";
            var t = new ControlTemplate(typeof(System.Windows.Controls.Primitives.Thumb)) { VisualTree = face };
            foreach (var p in new[] { IsMouseOverProperty, System.Windows.Controls.Primitives.Thumb.IsDraggingProperty })
            {
                var lit = new Trigger { Property = p, Value = true };
                lit.Setters.Add(new Setter(OpacityProperty, 0.8, "face"));
                t.Triggers.Add(lit);
            }
            return t;
        }
    }

    static ControlTemplate ThinScrollTemplate()
    {
        var track = new FrameworkElementFactory(typeof(ThinTrack), "PART_Track");
        var barTemplate = new ControlTemplate(typeof(System.Windows.Controls.Primitives.ScrollBar)) { VisualTree = track };

        var bar = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.ScrollBar), "PART_VerticalScrollBar");
        bar.SetValue(System.Windows.Controls.Primitives.ScrollBar.OrientationProperty, Orientation.Vertical);
        bar.SetValue(WidthProperty, 5.0);
        bar.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Right);
        bar.SetValue(MarginProperty, new Thickness(0, 8, 3, 8));
        bar.SetValue(CursorProperty, Cursors.Arrow);
        bar.SetValue(Control.TemplateProperty, barTemplate);
        bar.SetValue(System.Windows.Controls.Primitives.RangeBase.MinimumProperty, 0.0);
        bar.SetValue(System.Windows.Controls.Primitives.RangeBase.MaximumProperty, new TemplateBindingExtension(ScrollViewer.ScrollableHeightProperty));
        bar.SetValue(System.Windows.Controls.Primitives.ScrollBar.ViewportSizeProperty, new TemplateBindingExtension(ScrollViewer.ViewportHeightProperty));
        bar.SetValue(VisibilityProperty, new TemplateBindingExtension(ScrollViewer.ComputedVerticalScrollBarVisibilityProperty));
        bar.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty, new System.Windows.Data.Binding(nameof(ScrollViewer.VerticalOffset))
        {
            RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent,
            Mode = System.Windows.Data.BindingMode.OneWay,
        });

        var presenter = new FrameworkElementFactory(typeof(ScrollContentPresenter), "PART_ScrollContentPresenter");
        presenter.SetValue(ScrollContentPresenter.CanContentScrollProperty, new TemplateBindingExtension(ScrollViewer.CanContentScrollProperty));

        var root = new FrameworkElementFactory(typeof(Grid));
        root.AppendChild(presenter);
        root.AppendChild(bar);
        return new ControlTemplate(typeof(ScrollViewer)) { VisualTree = root };
    }

    static StackPanel H(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children)
            p.Children.Add(c);
        return p;
    }

    static Grid Spread(UIElement left, UIElement right, double height = double.NaN)
    {
        var g = new Grid { Height = height };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(right, 1);
        g.Children.Add(left);
        g.Children.Add(right);
        return g;
    }

    static FrameworkElement Sep()
    {
        var b = new Border { Height = 1, Margin = new Thickness(0, 16, 0, 16) };
        b.SetResourceReference(Border.BackgroundProperty, "Line");
        return b;
    }

    static Border IconButton(UIElement child, Action onClick, double size = 28)
    {
        var b = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = child, Cursor = Cursors.Hand };
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "Hover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) =>
        {
            onClick();
            e.Handled = true;
        };
        return b;
    }

    static Run R(string text, string brush)
    {
        var r = new Run(text);
        r.SetResourceReference(TextElement.ForegroundProperty, brush);
        return r;
    }

    static void SetInlines(TextBlock t, params Run[] runs)
    {
        t.Inlines.Clear();
        t.Inlines.AddRange(runs);
    }

    static Run Heat(string text, double? c, string normal = "T2") =>
        R(text, Format.Heat(c) switch { 2 => "Hot", 1 => "Warm", _ => normal });

    // One line (name left, values right) over a full-width scale.
    // withMeta: a small second line under the name (a disk's free space).
    static Row MakeRow(Panel parent, string name, bool withMeta = false)
    {
        var n = Ui.Text(name, 13, "T1", weight: FontWeights.Medium);
        n.TextTrimming = TextTrimming.CharacterEllipsis;
        var v = Ui.Text("", 13, "T1");
        v.Margin = new Thickness(12, 0, 0, 0);
        var bar = new ScaleBar(9, 3) { Margin = new Thickness(0, 4, 0, 0) };
        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(Spread(n, v, 20));
        TextBlock? meta = null;
        if (withMeta)
        {
            meta = Ui.Text("", 11, "T3");
            meta.Margin = new Thickness(0, 1, 0, 0);
            row.Children.Add(meta);
        }
        row.Children.Add(bar);
        parent.Children.Add(row);
        return new Row(n, v, bar, meta);
    }

    static TextBlock SectionHead(string text) => Ui.Text(text, 13, "T2");

    // ---------------- monitor page ----------------

    StackPanel BuildMonitor()
    {
        var page = new StackPanel { Margin = new Thickness(16, 12, 16, 16), VerticalAlignment = VerticalAlignment.Bottom };

        _title = Ui.Text("", 13, "T2");
        _rate = Ui.Text("", 11, "T3", mono: true);
        _rate.Margin = new Thickness(0, 0, 4, 0);
        var settingsBtn = IconButton(new Glyph("sliders", 16, "T2"), () => ShowPage("settings"));
        page.Children.Add(Spread(_title, H(_rate, settingsBtn), 28));

        _graphSeg = new Segmented(new (object, string)[]
        {
            (GraphKind.Network, "Network"), (GraphKind.Cpu, "CPU"), (GraphKind.Gpu, "GPU"),
            (GraphKind.Ram, "RAM"), (GraphKind.Disk, "Disk"), (GraphKind.Temp, "Temp"),
        }, v => _app.SetGraph((GraphKind)v), 24) { Margin = new Thickness(0, 8, 0, 0) };
        page.Children.Add(_graphSeg);

        (StackPanel box, TextBlock num, TextBlock unit, Glyph glyph) Fig(string glyph, double size)
        {
            var g = new Glyph(glyph, 16, "T3") { Margin = new Thickness(0, 0, 6, 0) };
            var n = Ui.Text("0", size, "T1", weight: FontWeights.Medium);
            var u = Ui.Text("", 12, "T2");
            u.Margin = new Thickness(6, 0, 0, 0);
            u.VerticalAlignment = VerticalAlignment.Bottom;
            u.Padding = new Thickness(0, 0, 0, 3);
            return (H(g, n, u), n, u, g);
        }
        var (downBox, dn, du, dg) = Fig("down", 24);
        var (upBox, un, uu, ug) = Fig("up", 15);
        (_downNum, _downUnit, _downGlyph, _upNum, _upUnit, _upGlyph) = (dn, du, dg, un, uu, ug);
        upBox.VerticalAlignment = VerticalAlignment.Bottom;
        page.Children.Add(Spread(downBox, upBox, 32).Also(g => g.Margin = new Thickness(0, 8, 0, 0)));

        _trace = new TraceChart { Margin = new Thickness(0, 4, 0, 0) };
        page.Children.Add(_trace);

        page.Children.Add(Sep());
        _todayDown = Ui.Text("", 13, "T1", weight: FontWeights.Medium);
        _todayUp = Ui.Text("", 13, "T1", weight: FontWeights.Medium);
        var today = H(Ui.Text("Today", 13, "T2"),
            H(new Glyph("down", 12, "T3") { Margin = new Thickness(16, 0, 4, 0) }, _todayDown),
            H(new Glyph("up", 12, "T3") { Margin = new Thickness(16, 0, 4, 0) }, _todayUp));
        page.Children.Add(Spread(today, Ui.Text("resets at midnight", 11, "T3", mono: true), 20));

        page.Children.Add(Sep());
        page.Children.Add(SectionHead("System"));
        var rows = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        _cpuRow = MakeRow(rows, "CPU");
        _ramRow = MakeRow(rows, "Memory");
        page.Children.Add(rows);
        page.Children.Add(SectionHead("Graphics").Also(t => t.Margin = new Thickness(0, 4, 0, 0)));
        _gpuRows = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        page.Children.Add(_gpuRows);
        // One row per physical disk (internal, USB sticks, external SSDs), live.
        page.Children.Add(SectionHead("Disks").Also(t => t.Margin = new Thickness(0, 4, 0, 0)));
        _diskRows = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        page.Children.Add(_diskRows);

        page.Children.Add(Sep().Also(s => s.Margin = new Thickness(0, 8, 0, 16)));
        page.Children.Add(Spread(SectionHead("Heat, last minute"), Ui.Text("colour starts at 70 °C", 11, "T3", mono: true), 20));
        _ribbon = new HeatRibbon { Margin = new Thickness(0, 4, 0, 0) };
        page.Children.Add(_ribbon);
        _heatNote = Ui.Text("", 11, "T3");
        _heatNote.TextWrapping = TextWrapping.Wrap;
        _heatNote.Margin = new Thickness(0, 8, 0, 0);
        page.Children.Add(_heatNote);
        return page;
    }

    // ---------------- settings page ----------------

    StackPanel BuildSettings()
    {
        var page = new StackPanel { Margin = new Thickness(16, 12, 16, 16), VerticalAlignment = VerticalAlignment.Bottom };
        var back = IconButton(H(new Glyph("back", 16, "T2"), Ui.Text("Settings", 13, "T1").Also(t => t.Margin = new Thickness(4, 0, 0, 0))),
            () => ShowPage("monitor"), 28);
        back.Width = double.NaN;
        back.Padding = new Thickness(0, 0, 8, 0);
        back.HorizontalAlignment = HorizontalAlignment.Left;
        page.Children.Add(back);

        TextBlock Group(string text, bool first = false) =>
            Ui.Text(text, 12, "T3").Also(t => t.Margin = new Thickness(0, first ? 8 : 16, 0, 4));

        void SwitchRow(string key, string text, int depth, Action<bool> onToggle)
        {
            var sw = new ToggleSwitch();
            sw.Toggled += on =>
            {
                if (!_syncing)
                    onToggle(on);
            };
            var row = SettingRow(text, sw, depth);
            _switches[key] = (row, sw);
            page.Children.Add(row);
        }

        page.Children.Add(Group("In the taskbar", true));
        SwitchRow("ShowSystem", "CPU, GPU, RAM and disk", 0, on => _app.SetOption(s => s.ShowSystem = on));

        page.Children.Add(Group("Floating overlay"));
        SwitchRow("ShowOverlay", "CPU, GPU, RAM and disk on screen", 0, on => _app.SetOption(s => s.ShowOverlay = on));
        SwitchRow("OverlayMini", "Miniature", 1, on => _app.SetOverlayMini(on));
        _opacity = new TickSlider();
        _opacityValue = Ui.Text("", 12, "T2", mono: true);
        _opacityValue.Width = 40;
        _opacityValue.TextAlignment = TextAlignment.Right;
        _opacity.Changed += v =>
        {
            double f = Settings.MinOpacity + (1 - Settings.MinOpacity) * v;
            _opacityValue.Text = $"{Math.Round(f * 100)}%";
            _app.SetOverlayOpacity(f);
        };
        _opacityRow = SettingRow("Opacity", H(_opacity, _opacityValue), 1);
        page.Children.Add(_opacityRow);

        page.Children.Add(Group("Details"));
        SwitchRow("ShowTemps", "Temperatures", 0, on => _app.SetOption(s => s.ShowTemps = on));
        SwitchRow("ShowBars", "Usage bars", 0, on => _app.SetOption(s => s.ShowBars = on));

        page.Children.Add(Group("Speed unit"));
        _unitSeg = new Segmented(new (object, string)[]
        {
            (SpeedUnit.AutoBytes, "Auto, bytes"), (SpeedUnit.AutoBits, "Auto, bits"), (SpeedUnit.Kbps, "Kbps"),
            (SpeedUnit.Mbps, "Mbps"), (SpeedUnit.KBps, "KB/s"), (SpeedUnit.MBps, "MB/s"),
        }, v => _app.SetOption(s => s.Unit = (SpeedUnit)v));
        page.Children.Add(_unitSeg);

        _customBox = new TextBox
        {
            Width = 56,
            Height = 20,
            FontFamily = Fonts.Mono,
            FontSize = 12,
            TextAlignment = TextAlignment.Right,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 0, 4, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        _customBox.SetResourceReference(BackgroundProperty, "Raised");
        _customBox.SetResourceReference(ForegroundProperty, "T1");
        _customBox.SetResourceReference(BorderBrushProperty, "Line2");
        _customBox.SetResourceReference(TextBox.CaretBrushProperty, "T1");
        _customBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                ApplyCustom();
        };
        _customBox.LostKeyboardFocus += (_, _) => ApplyCustom();
        _customWrap = H(_customBox, Ui.Text(" s", 11, "T3", mono: true));
        page.Children.Add(Spread(Group("Refresh every, seconds").Also(t => t.Margin = new Thickness(0)), _customWrap, 20)
            .Also(g => g.Margin = new Thickness(0, 16, 0, 4)));
        _refreshSeg = new Segmented(Settings.RefreshChoices.Select(ms => ((object)ms, Format.Seconds(ms))).Append(("custom", "Custom")), v =>
        {
            if (v is string)
            {
                _customMode = true;
                SyncSettings();
                _customBox.Focus();
                _customBox.SelectAll();
            }
            else
            {
                _customMode = false;
                _app.SetInterval((int)v);
            }
        });
        page.Children.Add(_refreshSeg);

        page.Children.Add(Group("Position in the bar"));
        _placeSeg = new Segmented(new (object, string)[] { (Placement.Left, "Left"), (Placement.Center, "Center"), (Placement.Right, "Right") },
            v => _app.SetOption(s => s.Placement = (Placement)v));
        page.Children.Add(_placeSeg);

        page.Children.Add(Group("Windows"));
        SwitchRow("Autostart", "Start when I sign in", 0, on => _app.SetAutostart(on));
        var autostartNote = Ui.Text("Installs SpeedMeter in Program Files and starts it from there, so only an administrator can change what runs with admin rights.", 11, "T3");
        autostartNote.TextWrapping = TextWrapping.Wrap;
        autostartNote.Margin = new Thickness(0, -6, 48, 4);
        page.Children.Add(autostartNote);
        var quit = Ui.Text("Quit SpeedMeter", 13, "T2");
        var quitBtn = IconButton(quit, () => _app.Quit());
        quitBtn.Width = double.NaN;
        quitBtn.Padding = new Thickness(0, 0, 8, 0);
        quitBtn.HorizontalAlignment = HorizontalAlignment.Left;
        quitBtn.Margin = new Thickness(0, 4, 0, 0);
        page.Children.Add(quitBtn);
        return page;
    }

    // Label on the left, control on the right; nested rows get guide lines.
    static FrameworkElement SettingRow(string text, FrameworkElement control, int depth)
    {
        var g = new Grid { Height = 40 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(depth * 16) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < depth; i++)
        {
            var guide = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4 + i * 16, 0, 0, 0) };
            guide.SetResourceReference(Border.BackgroundProperty, "Line2");
            g.Children.Add(guide);
        }
        var label = Ui.Text(text, 13, "T1");
        Grid.SetColumn(label, 1);
        Grid.SetColumn(control, 2);
        control.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(label);
        g.Children.Add(control);
        return g;
    }

    void ApplyCustom()
    {
        if (!double.TryParse(_customBox.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) || s <= 0)
        {
            _customBox.Text = Format.Seconds(_app.Settings.IntervalMs);
            return;
        }
        int ms = (int)Math.Round(Math.Clamp(s, 0.1, 60) * 1000);
        _customBox.Text = Format.Seconds(ms);
        _app.SetInterval(ms);
    }

    // ---------------- state ----------------

    public void SyncSettings()
    {
        var cfg = _app.Settings;
        _syncing = true;
        foreach (var (key, (_, sw)) in _switches)
        {
            sw.IsChecked = key switch
            {
                "ShowSystem" => cfg.ShowSystem,
                "ShowOverlay" => cfg.ShowOverlay,
                "OverlayMini" => cfg.OverlayMini,
                "ShowTemps" => cfg.ShowTemps,
                "ShowBars" => cfg.ShowBars,
                "Autostart" => _app.AutostartEnabled,
                _ => sw.IsChecked,
            };
        }
        _syncing = false;

        // Sub-options stay visible but go quiet while their parent is off.
        void Enable(FrameworkElement row, FrameworkElement control, bool on)
        {
            row.To(OpacityProperty, on ? 1 : 0.4, Motion.Sub);
            control.IsEnabled = on;
        }
        bool shown = cfg.ShowSystem || cfg.ShowOverlay;
        Enable(_switches["ShowTemps"].row, _switches["ShowTemps"].sw, shown);
        Enable(_switches["ShowBars"].row, _switches["ShowBars"].sw, shown);
        Enable(_switches["OverlayMini"].row, _switches["OverlayMini"].sw, cfg.ShowOverlay);
        Enable(_opacityRow, _opacity, cfg.ShowOverlay);
        _opacity.Value = (cfg.OverlayOpacity - Settings.MinOpacity) / (1 - Settings.MinOpacity);
        _opacityValue.Text = $"{Math.Round(cfg.OverlayOpacity * 100)}%";

        _unitSeg.SetValue(cfg.Unit);
        bool custom = _customMode || !Settings.RefreshChoices.Contains(cfg.IntervalMs);
        _refreshSeg.SetValue(custom ? "custom" : cfg.IntervalMs);
        _customWrap.To(OpacityProperty, custom ? 1 : 0, 160);
        _customWrap.IsHitTestVisible = custom;
        if (!_customBox.IsKeyboardFocused)
            _customBox.Text = Format.Seconds(cfg.IntervalMs);
        _placeSeg.SetValue(cfg.Placement);
        _rate.Text = $"every {Format.Seconds(cfg.IntervalMs)} s";
    }

    // Height eases by distance; pages cross-fade and slide 8 px in reading direction.
    public void ShowPage(string page, bool animate = true)
    {
        if (page == _page && animate)
            return;
        if (page == "settings")
            SyncSettings();
        var incoming = page == "monitor" ? _monitor : _settings;
        var outgoing = page == "monitor" ? _settings : _monitor;
        var inShift = page == "monitor" ? _monitorShift : _settingsShift;
        var outShift = page == "monitor" ? _settingsShift : _monitorShift;
        double dir = page == "settings" ? 1 : -1;
        double from = _pages.ActualHeight;
        _page = page;
        _scroll.ScrollToTop();

        incoming.Visibility = Visibility.Visible;
        incoming.Measure(new Size(CardWidth - 2, double.PositiveInfinity));
        double to = incoming.DesiredSize.Height;

        if (!animate || !IsVisible || !Motion.Enabled)
        {
            outgoing.Visibility = Visibility.Collapsed;
            incoming.BeginAnimation(OpacityProperty, null);
            incoming.Opacity = 1;
            inShift.X = 0;
            _pages.BeginAnimation(HeightProperty, null);
            _pages.Height = double.NaN;
            return;
        }
        incoming.Opacity = 0;
        inShift.X = 8 * dir;
        incoming.To(OpacityProperty, 1, 220);
        inShift.To(TranslateTransform.XProperty, 0, 220);
        outgoing.To(OpacityProperty, 0, 160, done: () =>
        {
            if (_page != (outgoing == _monitor ? "monitor" : "settings"))
                outgoing.Visibility = Visibility.Collapsed;
            outShift.X = 0;
        });
        outShift.To(TranslateTransform.XProperty, -8 * dir, 160);
        int ms = (int)Math.Round(Math.Clamp(Math.Abs(to - from) * 0.9, 160, 260));
        _pages.Height = from;
        _pages.To(HeightProperty, to, ms, done: () => _pages.Height = double.NaN);
    }

    // ---------------- opening and closing ----------------

    public void ApplyTheme()
    {
        (Palette.AppsLight() ? Palette.LightPalette : Palette.Dark).ApplyTo(Resources);
        Ui.Repaint(this);
    }

    // anchor: the strip's bounds; the menu grows out of its centre.
    public void OpenAt(Rect anchor)
    {
        _closing = false;
        _customMode = false;
        SyncSettings();
        ShowPage("monitor", animate: false);
        Update(_app.Latest, animate: false);

        // Fixed size: tall enough for either page; the card sits at the bottom
        // and the empty space above it lets clicks through.
        Width = CardWidth + Shadow * 2;
        _monitor.Measure(new Size(CardWidth - 2, double.PositiveInfinity));
        _settings.Visibility = Visibility.Visible;
        _settings.Measure(new Size(CardWidth - 2, double.PositiveInfinity));
        _settings.Visibility = Visibility.Collapsed;
        double cardMax = Math.Max(_monitor.DesiredSize.Height, _settings.DesiredSize.Height) + 2;
        var work = SystemParameters.WorkArea;
        // The card never reaches above the work area (8 px short of it); a
        // taller page scrolls instead.
        double room = Math.Max(120, anchor.Top - 16 - work.Top);
        _card.MaxHeight = room;
        _scroll.ScrollToTop();
        // Room to spare (wrapping notes, a second GPU): the empty part lets clicks through.
        _anchorTop = anchor.Top;
        Height = Math.Min(cardMax + 120, room) + Shadow * 2;
        double cx = anchor.Left + anchor.Width / 2;
        double left = Math.Clamp(cx - Width / 2, work.Left - Shadow + 8, work.Right - Width + Shadow - 8);
        Left = left;
        // Above the strip with an 8 px gap (the strip sits on the taskbar).
        Top = anchor.Top - 8 - Height + Shadow;

        double px = Math.Clamp((cx - (left + Shadow)) / CardWidth, 0, 1);
        _card.RenderTransformOrigin = new Point(px, 1);
        IsOpen = true;
        Show();
        Activate();
        if (Motion.Enabled)
        {
            _card.Opacity = 0;
            _scale.ScaleX = _scale.ScaleY = 0.96;
            _rise.Y = 4;
            _card.To(OpacityProperty, 1, Motion.MenuIn);
            _scale.To(ScaleTransform.ScaleXProperty, 1, Motion.MenuIn);
            _scale.To(ScaleTransform.ScaleYProperty, 1, Motion.MenuIn);
            _rise.To(TranslateTransform.YProperty, 0, Motion.MenuIn);
        }
    }

    public void CloseMenu(bool animate = true)
    {
        if (!IsOpen || _closing)
            return;
        _closing = true;
        IsOpen = false;
        ClosedAt = DateTime.UtcNow;
        _app.MenuClosed();
        if (!animate || !Motion.Enabled)
        {
            Hide();
            _closing = false;
            return;
        }
        _card.To(OpacityProperty, 0, Motion.MenuOut);
        _scale.To(ScaleTransform.ScaleXProperty, 0.96, Motion.MenuOut);
        _scale.To(ScaleTransform.ScaleYProperty, 0.96, Motion.MenuOut);
        _rise.To(TranslateTransform.YProperty, 4, Motion.MenuOut, done: () =>
        {
            if (_closing)
            {
                Hide();
                _closing = false;
            }
        });
    }

    // ---------------- readings ----------------

    static readonly Dictionary<GraphKind, string> Titles = new()
    {
        [GraphKind.Network] = "Network", [GraphKind.Cpu] = "CPU", [GraphKind.Gpu] = "GPU",
        [GraphKind.Ram] = "Memory", [GraphKind.Disk] = "Disk activity", [GraphKind.Temp] = "Temperature",
    };

    void UpdateGraph(Snapshot s, bool animate, int ms)
    {
        var cfg = _app.Settings;
        var h = _app.History;
        var kind = cfg.MenuGraph;
        _title.Text = $"{Titles[kind]}, last minute";
        _graphSeg.SetValue(kind, animate);
        _downGlyph.Visibility = _upGlyph.Visibility = kind == GraphKind.Network ? Visibility.Visible : Visibility.Collapsed;

        (string, string) Pct(double? v) => v is double d ? (Math.Round(d).ToString(), "%") : ("–", "");
        (string, string) Temp(double? t) => t is double d ? (Math.Round(d).ToString(), "°C") : ("", "");
        (string, string) left, right;
        double? leftHeat = null, rightHeat = null;
        switch (kind)
        {
            case GraphKind.Cpu:
                left = Pct(s.CpuPct);
                right = Temp(s.CpuTemp);
                rightHeat = s.CpuTemp;
                _trace.ShowLines(kind, new[] { h.Cpu }, 0, 100, "100%", "0%", ms);
                break;
            case GraphKind.Gpu:
                left = s.GpuAsleep ? ("Asleep", "") : Pct(s.GpuPct);
                right = s.GpuAsleep ? ("", "") : Temp(s.GpuTemp);
                rightHeat = s.GpuAsleep ? null : s.GpuTemp;
                _trace.ShowLines(kind, new[] { h.Gpu }, 0, 100, "100%", "0%", ms);
                break;
            case GraphKind.Ram:
                left = Pct(s.RamPct);
                right = (Format.Gb(s.RamUsed), $"of {Format.Gb(s.RamTotal)} GB");
                _trace.ShowLines(kind, new[] { h.Ram }, 0, 100, "100%", "0%", ms);
                break;
            case GraphKind.Disk:
                left = Pct(s.DiskPct);
                right = s.DiskFree is double f ? (Format.Gb(f), "GB free") : ("", "");
                _trace.ShowLines(kind, new[] { h.Disk }, 0, 100, "100%", "0%", ms);
                break;
            case GraphKind.Temp:
                left = s.CpuTemp is double ct ? (Math.Round(ct).ToString(), "°C CPU") : ("–", "");
                right = s.GpuTemp is double gt && !s.GpuAsleep ? (Math.Round(gt).ToString(), "°C GPU") : ("off", "GPU");
                leftHeat = s.CpuTemp;
                rightHeat = s.GpuAsleep ? null : s.GpuTemp;
                _trace.ShowLines(kind, new[] { h.CpuTemp, h.GpuTemp }, 30, 100, "100 °C", "30 °C", ms);
                break;
            default:
                left = Format.Speed(s.DownBps, cfg.Unit);
                right = Format.Speed(s.UpBps, cfg.Unit);
                const double floor = 16 * 1024;
                _trace.ShowNetwork(h.Down, h.Up, Format.NiceScale(Math.Max(h.Down.Max() ?? 0, floor), cfg.Unit),
                    Format.NiceScale(Math.Max(h.Up.Max() ?? 0, floor), cfg.Unit), ms);
                break;
        }
        (_downNum.Text, _downUnit.Text) = left;
        (_upNum.Text, _upUnit.Text) = right;
        _downNum.HeatFg(leftHeat, "T1");
        _upNum.HeatFg(rightHeat, "T1");
    }

    // Disks: name, read and write speed, free space, and how busy each one is.
    void UpdateDisks(Snapshot s, int ms)
    {
        string key = s.Disks.Count == 0 ? "none" : string.Join(",", s.Disks.Select(d => d.Id));
        if (key != _diskKey)
        {
            _diskKey = key;
            _diskRows.Children.Clear();
            _diskRowList.Clear();
            for (int i = 0; i < Math.Max(1, s.Disks.Count); i++)
                _diskRowList.Add(MakeRow(_diskRows, "", withMeta: true));
        }
        if (s.Disks.Count == 0)
        {
            var r = _diskRowList[0];
            r.Name.Text = "Disk";
            if (s.DiskFree is double free)
            {
                SetInlines(r.Value, R($"{Math.Round(s.DiskPct)}%", "T1"), R(" busy", "T2"));
                r.Meta!.Text = $"{Format.Gb(free)} GB free of {Format.Gb(s.DiskTotal ?? 0)} GB · system";
            }
            else
            {
                SetInlines(r.Value, R("not available", "T3"));
                r.Meta!.Text = "";
            }
            r.Meta.Visibility = r.Meta.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            r.Bar.Set(s.DiskPct, ms);
            return;
        }
        string Speed(double bps)
        {
            var (num, unit) = Format.Speed(bps, SpeedUnit.AutoBytes);
            return $"{num} {unit}";
        }
        for (int i = 0; i < s.Disks.Count; i++)
        {
            var d = s.Disks[i];
            var r = _diskRowList[i];
            r.Name.Text = d.Name;
            SetInlines(r.Value, R("R ", "T3"), R(Speed(d.ReadBps), "T1"), R("  ·  ", "T2"), R("W ", "T3"), R(Speed(d.WriteBps), "T1"));
            var meta = new List<string> { d.Free is double f ? $"{Format.Gb(f)} GB free of {Format.Gb(d.Total ?? 0)} GB" : "no drive letter" };
            if (d.Usb)
                meta.Add("USB");
            if (d.System)
                meta.Add("system");
            r.Meta!.Text = string.Join(" · ", meta);
            r.Meta.Visibility = Visibility.Visible;
            r.Bar.Set(d.BusyPct, ms);
        }
    }

    // Called every tick while open, and once when it opens.
    public void Update(Snapshot s, bool animate = true)
    {
        var cfg = _app.Settings;
        int ms = animate ? Motion.Reading(cfg.IntervalMs) : 0;
        UpdateGraph(s, animate, ms);

        _todayDown.Text = Format.Size(_app.Usage.Down);
        _todayUp.Text = Format.Size(_app.Usage.Up);

        string pct(double v) => $"{Math.Round(v)}%";
        if (s.CpuTemp is double ct)
            SetInlines(_cpuRow.Value, R(pct(s.CpuPct), "T1"), R(" · ", "T2"), Heat($"{Math.Round(ct)} °C", ct));
        else
            SetInlines(_cpuRow.Value, R(pct(s.CpuPct), "T1"));
        _cpuRow.Bar.Set(s.CpuPct, ms);
        SetInlines(_ramRow.Value, R($"{Format.Gb(s.RamUsed)} GB", "T1"), R($" of {Format.Gb(s.RamTotal)} GB · ", "T2"), R(pct(s.RamPct), "T1"));
        _ramRow.Bar.Set(s.RamPct, ms);
        UpdateDisks(s, ms);

        int n = Math.Max(1, s.Gpus.Count);
        if (_gpuRowList.Count != n)
        {
            _gpuRows.Children.Clear();
            _gpuRowList.Clear();
            for (int i = 0; i < n; i++)
                _gpuRowList.Add(MakeRow(_gpuRows, ""));
        }
        if (s.Gpus.Count == 0)
        {
            _gpuRowList[0].Name.Text = "GPU";
            SetInlines(_gpuRowList[0].Value, R("not available", "T3"));
            _gpuRowList[0].Bar.Set(0, 0, true);
        }
        for (int i = 0; i < s.Gpus.Count; i++)
        {
            var g = s.Gpus[i];
            var r = _gpuRowList[i];
            r.Name.Text = g.Name;
            if (g.Asleep)
                SetInlines(r.Value, R("Asleep", "T3"));
            else if (g.Kind == "intel")
                SetInlines(r.Value, R(g.Pct is double ip ? pct(ip) : "–", "T1"), R(" active", "T2"));
            else if (g.Temp is double gt)
                SetInlines(r.Value, R(g.Pct is double gp ? pct(gp) : "–", "T1"), R(" · ", "T2"), Heat($"{Math.Round(gt)} °C", gt));
            else
                SetInlines(r.Value, R(g.Pct is double gp2 ? pct(gp2) : "–", "T1"));
            r.Bar.Set(g.Pct, ms, g.Asleep);
        }

        _ribbon.Update(_app.History.CpuTemp, _app.History.GpuTemp, ms);
        var sys = _app.SystemMonitor;
        _heatNote.Text = s.CpuTemp == null
            ? "CPU temperature needs the free PawnIO driver: winget install namazso.PawnIO"
            : s.CpuTempApprox ? "CPU temperature is approximate. For the exact sensor, install PawnIO (winget install namazso.PawnIO)." : "";
        _heatNote.Visibility = _heatNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _ = sys;
    }
}

static class FluentExtensions
{
    public static T Also<T>(this T value, Action<T> act)
    {
        act(value);
        return value;
    }
}
