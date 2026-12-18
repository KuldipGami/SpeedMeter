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
                if (!args.Contains("--relaunched") && Environment.ProcessPath is string exe)
                {
                    single.ReleaseMutex();
                    single.Dispose();
                    Process.Start(new ProcessStartInfo(exe, string.Join(' ', args.Append("--relaunched"))) { UseShellExecute = false });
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

    // %APPDATA%\SpeedMeter\error.log, for when something goes wrong.
    static void Log(Exception? e)
    {
        if (e == null)
            return;
        try
        {
            Directory.CreateDirectory(Core.Ini.DataDir);
            File.AppendAllText(Path.Combine(Core.Ini.DataDir, "error.log"), $"{DateTime.Now:u} {e}\n\n");
        }
        catch (Exception)
        {
        }
    }
}
