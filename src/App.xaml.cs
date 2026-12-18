using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using NotchIsland.Core;
using NotchIsland.Island;
using NotchIsland.Services;
using Forms = System.Windows.Forms;

namespace NotchIsland;

public partial class App : Application
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValue = "NotchIsland";

    Mutex _singleInstance;
    Forms.NotifyIcon _tray;
    IslandWindow _island;
    NotchSettings _settings;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 3 && e.Args[0] == "--snapshot")
        {
            RunSnapshot(e.Args);
            return;
        }
        // The new copy of an update, started from the download folder: swap the files in, start the notch, leave.
        if (e.Args.Length >= 1 && e.Args[0] == Updater.ApplyArg)
        {
            Updater.Apply(e.Args);
            Shutdown();
            return;
        }
        _singleInstance = new Mutex(true, InstanceName, out bool isFirst);
        // After a restart by the watchdog the old copy may take a moment to go away.
        if (!isFirst && Array.IndexOf(e.Args, RestartedArg) >= 0)
            isFirst = WaitForInstance(_singleInstance);
        if (!isFirst)
        {
            Shutdown();
            return;
        }
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Warn($"unhandled: {args.Exception}");
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Warn($"fatal: {args.ExceptionObject}");

        _settings = new NotchSettings();
        // Must be set before the first window exists.
        if (_settings.GetString("rendering") != "gpu")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        ApplyAccent(_settings.Accent);
        if (_settings.GetBool("startWithWindows"))
            SetStartWithWindows(true);

        _island = new IslandWindow(_settings);
        _island.Show();
        _island.StartServices();
        _island.UpdateHandedOver += Quit;
        if (Array.IndexOf(e.Args, Updater.UpdatedArg) >= 0)
        {
            Updater.CleanUp(e.Args);
            _island.ShowUpdated(UpdateService.Current.ToString());
        }
        CreateTray();
        StartWatchdog();
    }

    const string RestartedArg = "--restarted";

    static bool WaitForInstance(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(TimeSpan.FromSeconds(10));
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    // The notch must never sit frozen on screen. A background thread asks the UI thread to answer every second; if it
    // stays silent for 20 seconds (stuck in a call into another process that never returns), the app starts a fresh
    // copy of itself and leaves. Time the computer spent asleep does not count.
    void StartWatchdog()
    {
        if (Debugger.IsAttached)
            return;
        long answered = Environment.TickCount64;
        var thread = new Thread(() =>
        {
            long lastLoop = Environment.TickCount64;
            while (true)
            {
                Thread.Sleep(1000);
                long now = Environment.TickCount64;
                if (now - lastLoop > 5000)
                {
                    // The computer slept, or this thread was starved: start counting again.
                    Interlocked.Exchange(ref answered, now);
                }
                lastLoop = now;
                Dispatcher.BeginInvoke(() => Interlocked.Exchange(ref answered, Environment.TickCount64));
                if (now - Interlocked.Read(ref answered) > 20000)
                {
                    Log.Warn("the UI thread stopped answering; restarting");
                    SaveHangSnapshot();
                    Restart();
                    return;
                }
            }
        })
        { IsBackground = true, Name = "watchdog" };
        thread.Start();
    }

    // Before a restart, a small "triage" snapshot of what every thread was doing (a few hundred KB) goes to
    // %LOCALAPPDATA%\notch-island\hang.dmp, so the call that froze the notch can be found instead of guessed at. The
    // app's own runtime writes it, through its diagnostics channel, which answers while the UI thread is stuck. It
    // stays on this PC and replaces the previous one.
    static void SaveHangSnapshot()
    {
        try
        {
            string file = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "notch-island", "hang.dmp");
            var write = System.Threading.Tasks.Task.Run(() =>
                new Microsoft.Diagnostics.NETCore.Client.DiagnosticsClient(Environment.ProcessId)
                    .WriteDump(Microsoft.Diagnostics.NETCore.Client.DumpType.Triage, file));
            if (write.Wait(TimeSpan.FromSeconds(15)))
                Log.Warn($"saved what each thread was doing to {file}");
        }
        catch (Exception e)
        {
            Log.Warn($"saving the hang snapshot failed: {e.GetBaseException().Message}");
        }
    }

    // The tray icon is left alone (the UI thread owns it); Windows drops it when the dead process's icon is next drawn.
    static void Restart()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath, RestartedArg) { UseShellExecute = false });
        }
        catch (Exception e)
        {
            Log.Warn($"restarting failed: {e.Message}");
        }
        Process.GetCurrentProcess().Kill();
    }

    // NotchIsland.exe --snapshot <target> <out.png> [--light] [--wait <ms>]: renders one state offscreen and exits.
    void RunSnapshot(string[] args)
    {
        _settings = new NotchSettings();
        ApplyAccent(_settings.Accent);
        int wait = 1200;
        int waitIndex = Array.IndexOf(args, "--wait");
        if (waitIndex > 0 && waitIndex + 1 < args.Length)
            int.TryParse(args[waitIndex + 1], out wait);
        var island = new IslandWindow(_settings) { ForceLightPanel = Array.IndexOf(args, "--light") > 0 };
        island.StartServices(snapshot: true);
        island.PrepareSnapshot(args[1]);
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(50, wait)) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                island.PrepareSnapshot(args[1]);
                island.SaveSnapshot(args[2]);
            }
            catch (Exception error)
            {
                Log.Warn($"snapshot failed: {error}");
                System.IO.File.WriteAllText(args[2] + ".error.txt", error.ToString());
            }
            Shutdown();
        };
        timer.Start();
    }

    public static void ApplyAccent(string hex)
    {
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        if (Current.Resources["Accent"] is SolidColorBrush brush && !brush.IsFrozen)
            brush.Color = color;
        else
            Current.Resources["Accent"] = new SolidColorBrush(color);
    }

    // A development build runs beside the installed copy and leaves its startup entry alone.
#if DEBUG
    const string InstanceName = @"Local\NotchIsland.SingleInstance.Dev";
#else
    const string InstanceName = @"Local\NotchIsland.SingleInstance";
#endif

    public static void SetStartWithWindows(bool enabled)
    {
#if DEBUG
        return;
#endif
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
                key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
            else if (key.GetValue(RunValue) != null)
                key.DeleteValue(RunValue);
        }
        catch (Exception e)
        {
            Log.Warn($"updating the startup entry failed: {e.Message}");
        }
    }

    void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        var title = new Forms.ToolStripMenuItem("Notch Island") { Enabled = false };
        var startup = new Forms.ToolStripMenuItem("Start with Windows") { Checked = _settings.GetBool("startWithWindows"), CheckOnClick = true };
        startup.CheckedChanged += (_, _) => _settings.Set("startWithWindows", startup.Checked);
        // The Appearance tab's switch can change it too.
        _settings.Changed += key =>
        {
            if (key == "startWithWindows" && startup.Checked != _settings.GetBool("startWithWindows"))
                startup.Checked = _settings.GetBool("startWithWindows");
        };
        var settingsFolder = new Forms.ToolStripMenuItem("Open settings folder");
        settingsFolder.Click += (_, _) =>
        {
            System.IO.Directory.CreateDirectory(_settings.ConfigDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_settings.ConfigDirectory}\"") { UseShellExecute = true });
        };
        var quit = new Forms.ToolStripMenuItem("Quit");
        quit.Click += (_, _) => Quit();
        menu.Items.AddRange(new Forms.ToolStripItem[] { title, new Forms.ToolStripSeparator(), startup, settingsFolder, new Forms.ToolStripSeparator(), quit });
        _tray = new Forms.NotifyIcon
        {
            Icon = MakeTrayIcon(),
            Text = "Notch Island",
            ContextMenuStrip = menu,
            Visible = true,
        };
    }

    // A small black pill with a white edge, drawn at runtime so the app ships without image files.
    static Icon MakeTrayIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);
            using var path = new GraphicsPath();
            var rect = new RectangleF(2, 9, 28, 14);
            float r = 7;
            path.AddArc(rect.X, rect.Y, 2 * r, 2 * r, 90, 180);
            path.AddArc(rect.Right - 2 * r, rect.Y, 2 * r, 2 * r, 270, 180);
            path.CloseFigure();
            g.FillPath(System.Drawing.Brushes.Black, path);
            using var pen = new System.Drawing.Pen(System.Drawing.Color.White, 2);
            g.DrawPath(pen, path);
            g.FillEllipse(new SolidBrush(System.Drawing.Color.FromArgb(10, 132, 255)), 20, 13, 6, 6);
        }
        return Icon.FromHandle(bitmap.GetHicon());
    }

    void Quit()
    {
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        _island?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray != null)
            _tray.Visible = false;
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
