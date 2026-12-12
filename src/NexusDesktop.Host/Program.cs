using NexusDesktop.Core;
using NexusDesktop.Core.Logging;
using NexusDesktop.Windows.Desktop;

namespace NexusDesktop.Host;

/// <summary>
/// Entry point. Arguments:
///   --dev            enables the diagnostics control pipe and debug logging
///   --data &lt;dir&gt;     keeps config, logs and WebView2 data under &lt;dir&gt; instead of %APPDATA% / %LOCALAPPDATA%
///   --no-command-start  do not open command mode at start-up even if the config asks for it
///   --autostart      set by the start-with-Windows entry; only logged
/// </summary>
internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        bool dev = args.Contains("--dev");
        int di = Array.IndexOf(args, "--data");
        // an installed copy (tools\install.ps1) has its assets beside the exe; settings and data stay per user
        var installedAssets = Path.Combine(AppContext.BaseDirectory, "assets");
        var paths = di >= 0 && di + 1 < args.Length ? AppPaths.Portable(Path.GetFullPath(args[di + 1]))
            : AppPaths.ForCurrentUser(Directory.Exists(installedAssets) ? installedAssets : null);

        using var single = new Mutex(true, @"Local\NexusDesktop", out bool first);
        if (!first) return 1; // already running

        Log.MinLevel = dev ? LogLevel.Debug : LogLevel.Info;
        Log.Open(paths.LogDir);

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("unhandled UI exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error($"fatal exception (terminating={e.IsTerminating})", e.ExceptionObject as Exception);
            // Our child windows die with the process, so the normal wallpaper returns; ask Explorer to repaint it.
            try { DesktopAttachment.Repaint(); } catch { }
            Log.Close();
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("unobserved task exception", e.Exception); e.SetObserved(); };

        ApplicationConfiguration.Initialize();
        var host = new AppHost(new HostOptions(paths, dev, args.Contains("--no-command-start"),
            PerUserData: di < 0, Autostart: args.Contains(StartupRules.Argument)));
        host.Start();
        Application.Run();
        Log.Info("message loop ended");
        Log.Close();
        return 0;
    }
}
