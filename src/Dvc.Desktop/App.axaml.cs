using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Dvc.Core.Compression;
using Dvc.Desktop.Services;
using Dvc.Desktop.ViewModels;
using Dvc.Desktop.Views;
using FFMpegCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dvc.Desktop;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // XAML previewers run this too, without a desktop lifetime; they get
        // no window and no host.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var host = BuildHost();
            desktop.Exit += (_, _) => host.Dispose();

            var window = host.Services.GetRequiredService<MainWindow>();
            var viewModel = host.Services.GetRequiredService<MainWindowViewModel>();
            window.DataContext = viewModel;
            desktop.MainWindow = window;

            // The check reports every failure as a status message rather than
            // throwing, so nothing is lost by not awaiting it.
            _ = viewModel.CheckFfmpegAsync();

            // An installed copy looks for a newer release once per start and
            // downloads it in the background. Failures are only logged.
            _ = viewModel.CheckForUpdateAsync();

            // A compression cut short by the app being killed leaves its
            // unfinished file in the output folder. Only on Windows, which
            // refuses to delete a file that's still open: that keeps a file
            // another running copy of the app is compressing to safe. In the
            // background, since a slow or unplugged drive mustn't hold up the
            // window, and the sweep never throws.
            if (OperatingSystem.IsWindows())
            {
                var runner = host.Services.GetRequiredService<CompressionRunner>();
                var outputFolder = host.Services.GetRequiredService<SettingsStore>().Current.ResolvedOutputFolder;
                _ = Task.Run(() => runner.DeleteLeftoverFiles(outputFolder));
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static IHost BuildHost()
    {
        var builder = Host.CreateApplicationBuilder();

        // A windowed app has no console, so its logs go to the debugger's
        // output instead.
        builder.Logging.ClearProviders();
        builder.Logging.AddDebug();

        // An installed copy of the app runs the ffmpeg and ffprobe installed
        // with it, and one run from source those on PATH. FFMpegCore, which
        // the compression engine calls ffmpeg through, reads its folder from
        // process-wide options, so it's set before anything can encode.
        var ffmpeg = FfmpegLocation.Find(AppContext.BaseDirectory);
        if (ffmpeg.BundledFolder is { } folder)
        {
            GlobalFFOptions.Configure(new FFOptions { BinaryFolder = folder });
        }
        builder.Services.AddSingleton(ffmpeg);

        builder.Services.AddSingleton<IVideoCompressionService, VideoCompressionService>();
        builder.Services.AddSingleton<FfmpegCheck>();
        builder.Services.AddSingleton<IRecycleBin, RecycleBin>();
        builder.Services.AddSingleton<CompressionRunner>();
        builder.Services.AddSingleton<IAppUpdater, VelopackUpdater>();
        builder.Services.AddSingleton<SettingsStore>();
        builder.Services.AddSingleton<MainWindow>();
        // The pickers open over the main window, and its launcher opens
        // folders.
        builder.Services.AddSingleton<IVideoFilePicker>(services =>
            new VideoFilePicker(services.GetRequiredService<MainWindow>()));
        builder.Services.AddSingleton<IFolderPicker>(services =>
            new FolderPicker(services.GetRequiredService<MainWindow>()));
        builder.Services.AddSingleton<IFileManager>(services =>
            new FileManager(services.GetRequiredService<MainWindow>(), services.GetRequiredService<ILogger<FileManager>>()));
        builder.Services.AddSingleton<QueueViewModel>();
        builder.Services.AddSingleton<SettingsViewModel>();
        builder.Services.AddSingleton<MainWindowViewModel>();

        return builder.Build();
    }
}
