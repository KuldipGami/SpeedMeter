// The Windows calls WPF doesn't cover: window styles, the taskbar's
// position, staying above it, full-screen detection and start-at-login.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Xml.Linq;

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
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilter(uint msg, uint flag);

    // Explorer announces a restart with "TaskbarCreated" so tray icons can come
    // back. We run elevated, so Windows drops that message from the (normal)
    // Explorer unless we let it through.
    public static void AllowTaskbarCreated()
    {
        try
        {
            uint msg = RegisterWindowMessage("TaskbarCreated");
            if (msg != 0)
                ChangeWindowMessageFilter(msg, 1); // MSGFLT_ADD
        }
        catch (Exception)
        {
        }
    }

    // The taskbar's window; a new one means Explorer restarted.
    public static IntPtr ShellTray() => FindWindow("Shell_TrayWnd", null);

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
//
// The task starts SpeedMeter as administrator without asking, so the .exe it
// points at must not be replaceable by a normal program: if this copy isn't
// already in Program Files, a copy goes to Program Files\SpeedMeter first.
public static class Autostart
{
    const string TaskName = "SpeedMeter";
    const string TaskNs = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    static string InstalledExe =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SpeedMeter", "SpeedMeter.exe");

    static (int code, string output) Run(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args)
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null)
                return (-1, "");
            // Read while it runs, or a long answer fills the pipe and it never exits.
            var output = new MemoryStream();
            var copy = p.StandardOutput.BaseStream.CopyToAsync(output);
            var errors = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(8000))
            {
                try { p.Kill(); } catch (Exception) { }
                return (-1, "");
            }
            copy.Wait(2000);
            errors.Wait(2000);
            return (p.ExitCode, Decode(output.ToArray()));
        }
        catch (Exception)
        {
            return (-1, "");
        }
    }

    // schtasks' XML says UTF-16 but may come out in the console's code page.
    // Only the path matters, and Program Files paths are plain ASCII.
    static string Decode(byte[] b)
    {
        if (b.Length >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || b[1] == 0))
            return Encoding.Unicode.GetString(b).TrimStart('\uFEFF');
        return Encoding.Latin1.GetString(b);
    }

    static string Full(string path)
    {
        try { return Path.GetFullPath(path.Trim().Trim('"')); } catch (Exception) { return path; }
    }

    static bool Under(string path, Environment.SpecialFolder folder)
    {
        string root = Environment.GetFolderPath(folder);
        return root.Length > 0 && Full(path).StartsWith(Path.TrimEndingDirectorySeparator(root) + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // The .exe the task should start: this one if it's already somewhere only
    // administrators can change, otherwise the Program Files copy.
    static string? Target()
    {
        string exe = Environment.ProcessPath ?? "";
        if (exe.Length == 0)
            return null;
        return Under(exe, Environment.SpecialFolder.ProgramFiles) || Under(exe, Environment.SpecialFolder.ProgramFilesX86) ? Full(exe) : InstalledExe;
    }

    enum State { Missing, Current, Stale }

    // Current: the task exists, starts the right .exe and has this version's
    // settings. Stale: an older task (2.1 and earlier ran from wherever the
    // .exe was and stopped on battery), or one pointing somewhere else.
    static State Query(string target)
    {
        var (code, xml) = Run("/Query", "/TN", TaskName, "/XML");
        if (code != 0)
            return State.Missing;
        try
        {
            var doc = XDocument.Parse(xml.Trim('\0', ' ', '\r', '\n'));
            XNamespace ns = TaskNs;
            var commands = doc.Descendants(ns + "Exec").Select(e => (string?)e.Element(ns + "Command") ?? "").ToList();
            bool points = commands.Count == 1 && string.Equals(Full(commands[0]), target, StringComparison.OrdinalIgnoreCase);
            bool battery = (string?)doc.Descendants(ns + "DisallowStartIfOnBatteries").FirstOrDefault() == "false";
            return points && battery ? State.Current : State.Stale;
        }
        catch (Exception)
        {
            return State.Stale;
        }
    }

    // Starts at sign-in, with the right .exe and settings.
    public static bool Enabled => Target() is string target && Query(target) == State.Current;

    // At startup: true if SpeedMeter starts at sign-in. An outdated task is
    // replaced, and the Program Files copy is brought up to this version.
    public static bool Refresh()
    {
        string? target = Target();
        if (target == null)
            return false;
        switch (Query(target))
        {
            case State.Missing:
                return false;
            case State.Stale:
                return Set(true);
            default:
                Install(target);
                return true;
        }
    }

    // Copies this .exe to the target if it's not already there. A failed copy
    // (the target running in another session, say) keeps the existing one.
    static bool Install(string target)
    {
        string exe = Full(Environment.ProcessPath ?? "");
        if (exe.Length == 0 || string.Equals(exe, target, StringComparison.OrdinalIgnoreCase))
            return File.Exists(target);
        try
        {
            var src = new FileInfo(exe);
            var dst = new FileInfo(target);
            if (!dst.Exists || dst.Length != src.Length || dst.LastWriteTimeUtc != src.LastWriteTimeUtc)
            {
                Directory.CreateDirectory(dst.DirectoryName!);
                File.Copy(exe, target, true);
            }
        }
        catch (Exception)
        {
        }
        return File.Exists(target);
    }

    public static bool Set(bool on)
    {
        if (!on)
            return Run("/Delete", "/TN", TaskName, "/F").code == 0;
        string? target = Target();
        if (target == null || !Install(target))
            return false;

        // Ten seconds after sign-in, once the desktop and taskbar are up. Runs
        // on battery, isn't stopped after three days, and never starts twice.
        string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
        string command = SecurityElement.Escape($"\"{target}\"");
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="{TaskNs}">
              <RegistrationInfo>
                <Description>Starts SpeedMeter when you sign in.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{user}</UserId>
                  <Delay>PT10S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{command}</Command>
                </Exec>
              </Actions>
            </Task>
            """;
        // The definition goes next to the .exe (only administrators can write
        // there), so nothing can swap it before schtasks reads it.
        string file = Path.Combine(Path.GetDirectoryName(target)!, $"task-{Path.GetRandomFileName()}.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            return Run("/Create", "/TN", TaskName, "/XML", file, "/F").code == 0;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            try { File.Delete(file); } catch (Exception) { }
        }
    }
}
