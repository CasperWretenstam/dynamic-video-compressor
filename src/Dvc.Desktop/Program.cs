using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia;
using Dvc.Desktop.Services;
using Velopack;

namespace Dvc.Desktop;

internal sealed class Program
{
    // Nothing that needs Avalonia or a UI SynchronizationContext may run
    // before StartWithClassicDesktopLifetime: neither exists yet.
    [STAThread]
    public static void Main(string[] args)
    {
        // Velopack starts the app with arguments of its own while installing,
        // updating and uninstalling it; Run handles those and exits. It also
        // applies an update downloaded earlier but not yet installed. So it
        // comes first, before anything else starts.
        VelopackApp.Build().Run();

        if (OperatingSystem.IsWindows())
        {
            EndChildProcessesWithTheApp();
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also called by IDE XAML previewers, so it must stay public, static and
    // free of side effects.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    // Makes every process the app starts, ffmpeg included, end when the app
    // ends, even if it's killed outright. It runs before anything is started.
    // The app works without it, so a failure is only logged, to the same
    // trace output Avalonia logs to: the host's logging doesn't exist yet.
    [SupportedOSPlatform("windows")]
    private static void EndChildProcessesWithTheApp()
    {
        try
        {
            KillOnCloseJob.AddCurrentProcess();
        }
        catch (Win32Exception ex)
        {
            Trace.TraceWarning($"Processes the app starts won't be ended if the app is killed: {ex.Message}");
        }
    }
}
