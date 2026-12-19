// Owns the settings, the sampler and every window; everything that changes
// a setting comes through here.
using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using SpeedMeter.Core;
using SpeedMeter.Platform;
using Forms = System.Windows.Forms;

namespace SpeedMeter.UI;

public sealed class AppController : IDisposable
{
    public readonly Settings Settings = Settings.Load();
    public readonly DailyUsage Usage = DailyUsage.Load();
    public readonly History History = new();
    public Snapshot Latest { get; private set; } = new();
    public SystemMonitor? SystemMonitor => _sampler.System;
    public bool AutostartEnabled { get; private set; }

    readonly Application _app;
    readonly Sampler _sampler;
    readonly TaskbarStrip _strip;
    readonly MenuWindow _menu;
    OverlayWindow? _overlay;
    readonly Forms.NotifyIcon _tray;
    readonly DispatcherTimer _saveTimer, _opacitySave;
    DispatcherTimer? _trayRetry;

    public AppController(Application app)
    {
        _app = app;
        try
        {
            AutostartEnabled = Autostart.Refresh();
            Native.AllowTaskbarCreated();

            // Windows first: if Windows can't give us one yet (right after
            // sign-in), this fails before there's a tray icon or anything else
            // to clean up, and Program tries again.
            _strip = new TaskbarStrip(this);
            _strip.ApplyTheme();
            _strip.Clicked += ToggleMenu;
            _strip.ShellRestarted += OnShellRestarted;
            _menu = new MenuWindow(this);
            _menu.ApplyTheme();
            _strip.Show();
            _strip.Update(Latest, false);
            _strip.Place();
            SyncOverlay();

            _tray = new Forms.NotifyIcon { Text = "SpeedMeter", Visible = true, Icon = LoadIcon() };
            _tray.MouseUp += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left)
                    ToggleMenu();
            };
            BuildTrayMenu();

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _saveTimer.Tick += (_, _) => Usage.Save();
            _saveTimer.Start();
            _opacitySave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _opacitySave.Tick += (_, _) =>
            {
                _opacitySave.Stop();
                Settings.Save();
            };

            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            SystemEvents.SessionEnding += OnSessionEnding;
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

            _sampler = new Sampler(Settings.IntervalMs);
            _sampler.Sampled += s => _app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => OnSample(s));
        }
        catch (Exception)
        {
            // Leave nothing behind (a second tray icon, a frozen strip) for the next try.
            TearDown();
            throw;
        }

        // --show-menu: open the menu shortly after start (for screenshots and testing).
        var args = Environment.GetCommandLineArgs();
        if (args.Any(a => a.StartsWith("--show-menu")))
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                ToggleMenu();
                if (args.Contains("--show-menu=settings"))
                    _menu.ShowPage("settings", animate: false);
            };
            t.Start();
        }
    }

    // Takes down whatever exists; also used halfway through a failed start,
    // so every field may still be null here.
    void TearDown()
    {
        void Try(Action a)
        {
            try { a(); } catch (Exception) { }
        }
        Try(() => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged);
        Try(() => SystemEvents.SessionEnding -= OnSessionEnding);
        Try(() => SystemEvents.DisplaySettingsChanged -= OnDisplayChanged);
        Try(() => _saveTimer?.Stop());
        Try(() => _opacitySave?.Stop());
        Try(() => _trayRetry?.Stop());
        Try(() => _sampler?.Dispose());
        if (_tray != null)
        {
            Try(() => _tray.Visible = false);
            Try(() => _tray.Dispose());
        }
        if (_strip != null)
        {
            Try(() => _strip.StopTimer());
            Try(() => _strip.Close());
        }
        Try(() => _menu?.Close());
        Try(() => _overlay?.Close());
    }

    void OnSessionEnding(object? sender, SessionEndingEventArgs e) => SaveAll();

    void OnDisplayChanged(object? sender, EventArgs e) => _app.Dispatcher.BeginInvoke(() => _strip.Place());

    // Explorer restarted: put the tray icon back. Give the new taskbar a
    // moment to set up its notification area first.
    void OnShellRestarted()
    {
        _trayRetry?.Stop();
        _trayRetry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _trayRetry.Tick += (_, _) =>
        {
            _trayRetry.Stop();
            _tray.Visible = false;
            _tray.Visible = true;
        };
        _trayRetry.Start();
    }

    static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/speedmeter.ico"));
            if (info != null)
                return new System.Drawing.Icon(info.Stream, Forms.SystemInformation.SmallIconSize);
        }
        catch (Exception)
        {
        }
        return System.Drawing.SystemIcons.Application;
    }

    void BuildTrayMenu()
    {
        var m = new Forms.ContextMenuStrip();
        m.Items.Add("Open SpeedMeter", null, (_, _) => ToggleMenu());
        var overlay = new Forms.ToolStripMenuItem("Floating overlay") { CheckOnClick = true };
        overlay.Click += (_, _) => SetOption(s => s.ShowOverlay = overlay.Checked);
        m.Items.Add(overlay);
        var start = new Forms.ToolStripMenuItem("Start when I sign in")
        {
            CheckOnClick = true,
            ToolTipText = "Installs SpeedMeter in Program Files and starts it from there",
        };
        start.Click += (_, _) => SetAutostart(start.Checked);
        m.Items.Add(start);
        m.Items.Add(new Forms.ToolStripSeparator());
        m.Items.Add("Quit", null, (_, _) => Quit());
        m.Opening += (_, _) =>
        {
            overlay.Checked = Settings.ShowOverlay;
            start.Checked = AutostartEnabled;
        };
        _tray.ContextMenuStrip = m;
    }

    void OnPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            _app.Dispatcher.BeginInvoke(() =>
            {
                _strip.ApplyTheme();
                _menu.ApplyTheme();
                _overlay?.ApplyTheme();
            });
        }
    }

    void OnSample(Snapshot s)
    {
        Latest = s;
        Usage.Add(s.DownBytes, s.UpBytes);
        History.Push(s);
        _strip.Update(s, true);
        _overlay?.Update(s, true);
        if (_menu.IsOpen)
            _menu.Update(s);
    }

    // ---------------- menu ----------------

    void ToggleMenu()
    {
        if (_menu.IsOpen)
        {
            _menu.CloseMenu();
            return;
        }
        // A click on the strip first closes the menu (it loses focus); don't
        // reopen it straight away.
        if ((DateTime.UtcNow - _menu.ClosedAt).TotalMilliseconds < 300)
            return;
        var anchor = _strip.IsVisible ? _strip.Bounds : TrayAnchor();
        _strip.MenuOpen = true;
        _menu.OpenAt(anchor);
    }

    // With no strip (vertical or hidden taskbar): open near the cursor's corner.
    static Rect TrayAnchor()
    {
        var wa = SystemParameters.WorkArea;
        return new Rect(wa.Right - 200, wa.Bottom, 180, 0);
    }

    public void MenuClosed() => _strip.MenuOpen = false;

    // ---------------- overlay ----------------

    void SyncOverlay()
    {
        if (Settings.ShowOverlay && _overlay == null)
        {
            _overlay = new OverlayWindow(this);
            _overlay.ApplyTheme();
            _overlay.Update(Latest, false);
            var o = _overlay;
            o.Closed += (_, _) =>
            {
                if (_overlay == o)
                    _overlay = null;
            };
            o.Show();
        }
        else if (!Settings.ShowOverlay && _overlay != null)
        {
            var o = _overlay;
            _overlay = null;
            o.Dismiss();
        }
    }

    // ---------------- settings ----------------

    void Changed()
    {
        Settings.Save();
        _strip.Update(Latest, false);
        _strip.Place();
        _overlay?.Update(Latest, false);
        if (_menu.IsOpen)
        {
            _menu.SyncSettings();
            _menu.Update(Latest, false);
        }
    }

    public void SetOption(Action<Settings> change)
    {
        change(Settings);
        SyncOverlay();
        Changed();
    }

    public void SetInterval(int ms)
    {
        Settings.IntervalMs = Settings.ClampInterval(ms);
        _sampler.IntervalMs = Settings.IntervalMs;
        Changed();
    }

    public void SetGraph(GraphKind kind)
    {
        if (Settings.MenuGraph == kind)
            return;
        Settings.MenuGraph = kind;
        Settings.Save();
        if (_menu.IsOpen)
            _menu.Update(Latest, true);
    }

    public void SetOverlayMini(bool on)
    {
        if (Settings.OverlayMini == on)
            return;
        Settings.OverlayMini = on;
        _overlay?.SetMini(on);
        Changed();
    }

    // Applied live; written to disk once it settles.
    public void SetOverlayOpacity(double fraction)
    {
        Settings.OverlayOpacity = Math.Clamp(fraction, Settings.MinOpacity, 1);
        _overlay?.SyncOpacity(true);
        if (_menu.IsOpen)
            _menu.SyncSettings();
        _opacitySave.Stop();
        _opacitySave.Start();
    }

    public void SaveOverlayPosition(double x, double y)
    {
        Settings.OverlayX = Math.Round(x);
        Settings.OverlayY = Math.Round(y);
        Settings.Save();
    }

    public void SaveOverlayScale(double scale)
    {
        Settings.OverlayScale = scale;
        Settings.Save();
    }

    public void SetAutostart(bool on)
    {
        Autostart.Set(on);
        AutostartEnabled = Autostart.Enabled;
        if (_menu.IsOpen)
            _menu.SyncSettings();
    }

    // ---------------- leaving ----------------

    void SaveAll()
    {
        Usage.Save();
        Settings.Save();
    }

    public void Quit()
    {
        SaveAll();
        _app.Shutdown();
    }

    public void Dispose()
    {
        TearDown();
        SaveAll();
    }
}
