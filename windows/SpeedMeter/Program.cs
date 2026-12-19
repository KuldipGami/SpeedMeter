// SpeedMeter for Windows: live network speed on the taskbar, CPU / GPU /
// RAM / disk, a menu that shows the last minute, and a floating overlay.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using SpeedMeter.UI;

namespace SpeedMeter;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        // One SpeedMeter at a time.
        var single = new Mutex(true, @"Local\SpeedMeter-7f3c", out bool first);
        if (!first)
            return;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppController? controller = null;
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log(e.Exception);
            e.Handled = true; // a monitor should keep running through a bad frame
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject as Exception);
        // If the first attempt fails (Windows can be slow to hand out window
        // handles right after sign-in), try again shortly instead of sitting empty.
        void Start(int attempt)
        {
            try
            {
                controller = new AppController(app);
            }
            catch (Exception e) when (attempt >= 3)
            {
                // Still failing: some of WPF's state is stuck in this process.
                // Start fresh once, as a new process.
                Log(e);
                var args = Environment.GetCommandLineArgs().Skip(1).ToList();
                // (The failed AppController has already taken its windows,
                // tray icon and timers down, so nothing is left behind here.)
                if (!args.Contains("--relaunched") && Environment.ProcessPath is string exe)
                {
                    single.ReleaseMutex();
                    single.Dispose();
                    var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
                    foreach (var a in args.Append("--relaunched"))
                        psi.ArgumentList.Add(a);
                    try
                    {
                        Process.Start(psi);
                    }
                    catch (Exception e2)
                    {
                        Log(e2);
                    }
                }
                app.Shutdown();
            }
            catch (Exception e)
            {
                Log(e);
                var retry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                retry.Tick += (_, _) =>
                {
                    retry.Stop();
                    Start(attempt + 1);
                };
                retry.Start();
            }
        }
        app.Startup += (_, _) => Start(1);
        app.Exit += (_, _) => controller?.Dispose();
        app.Run();
        GC.KeepAlive(single);
    }

    // %APPDATA%\SpeedMeter\error.log, for when something goes wrong. Kept
    // under 1 MB: a full log moves to error.old.log and a new one starts.
    static void Log(Exception? e)
    {
        if (e == null)
            return;
        try
        {
            if (!Core.Ini.DataDirSafe())
                return;
            string path = Path.Combine(Core.Ini.DataDir, "error.log");
            var info = new FileInfo(path);
            if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0)
                return;
            if (info.Exists && info.Length > 1024 * 1024)
                File.Move(path, Path.Combine(Core.Ini.DataDir, "error.old.log"), true);
            File.AppendAllText(path, $"{DateTime.Now:u} {e}\n\n");
        }
        catch (Exception)
        {
        }
    }
}
