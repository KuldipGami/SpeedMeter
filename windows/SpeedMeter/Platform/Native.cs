// The Windows calls WPF doesn't cover: window styles, the taskbar's
// position, staying above it, full-screen detection and start-at-login.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SpeedMeter.Platform;

public static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_APPWINDOW = 0x40000;
    static readonly IntPtr HWND_TOPMOST = new(-1);
    const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    // No taskbar button, no Alt+Tab entry; optionally never takes focus.
    public static void MakeToolWindow(Window w, bool noActivate)
    {
        var h = new WindowInteropHelper(w).Handle;
        long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_TOOLWINDOW;
        ex &= ~WS_EX_APPWINDOW;
        if (noActivate)
            ex |= WS_EX_NOACTIVATE;
        SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex));
        // No rounded-corner or shadow frame from DWM: we draw our own.
        int none = 1; // DWMWCP_DONOTROUND
        DwmSetWindowAttribute(h, 33, ref none, sizeof(int));
    }

    // Back above the taskbar, which raises itself whenever it's clicked.
    public static void KeepOnTop(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h != IntPtr.Zero)
            SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    // The primary taskbar and its notification area (tray + clock), in device pixels.
    public static bool TaskbarRects(out RECT bar, out RECT tray)
    {
        bar = tray = default;
        var h = FindWindow("Shell_TrayWnd", null);
        if (h == IntPtr.Zero || !GetWindowRect(h, out bar) || !IsWindowVisible(h))
            return false;
        var n = FindWindowEx(h, IntPtr.Zero, "TrayNotifyWnd", null);
        if (n == IntPtr.Zero || !GetWindowRect(n, out tray) || tray.Width <= 0)
            tray = new RECT { Left = bar.Right - 260, Top = bar.Top, Right = bar.Right, Bottom = bar.Bottom };
        return bar.Width > 0 && bar.Height > 0;
    }

    // Something is full-screen (a game, a video, a presentation): get out of the way.
    public static bool FullScreenActive()
    {
        try
        {
            if (SHQueryUserNotificationState(out int s) == 0)
                return s is 2 or 3 or 4; // busy, D3D full screen, presentation mode
        }
        catch (Exception)
        {
        }
        return false;
    }
}

// Start at login with administrator rights, without a UAC prompt every time:
// a scheduled task that runs at logon with the highest privileges.
public static class Autostart
{
    const string TaskName = "SpeedMeter";

    static int Run(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p == null)
                return -1;
            p.WaitForExit(8000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    public static bool Enabled => Run($"/Query /TN \"{TaskName}\"") == 0;

    public static bool Set(bool on)
    {
        if (!on)
            return Run($"/Delete /TN \"{TaskName}\" /F") == 0;
        string exe = Environment.ProcessPath ?? "";
        if (exe.Length == 0)
            return false;
        // Ten seconds after sign-in, once the desktop and taskbar are up.
        return Run($"/Create /TN \"{TaskName}\" /TR \"\\\"{exe}\\\"\" /SC ONLOGON /DELAY 0000:10 /RL HIGHEST /IT /F") == 0;
    }
}
