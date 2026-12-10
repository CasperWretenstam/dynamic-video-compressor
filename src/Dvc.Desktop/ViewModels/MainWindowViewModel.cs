using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dvc.Desktop.Services;

namespace Dvc.Desktop.ViewModels;

/// <summary>
/// The main window's state: whether ffmpeg is usable, the message explaining
/// what's missing if it isn't, the compression queue, the settings panel, a
/// newer release ready to install, and the licences window it opens.
/// </summary>
public partial class MainWindowViewModel(
    FfmpegCheck ffmpegCheck,
    QueueViewModel queue,
    SettingsViewModel settings,
    IFileManager fileManager,
    IAppUpdater updater)
    : ObservableObject
{
    /// <summary>The compression queue the window shows.</summary>
    public QueueViewModel Queue { get; } = queue;

    /// <summary>The settings panel beside the queue.</summary>
    public SettingsViewModel Settings { get; } = settings;

    /// <summary>
    /// The app's version (<c>AppVersion.Current</c>), shown in the status bar
    /// so testers can say which build they're running.
    /// </summary>
    public string Version { get; } = AppVersion.Current;

    /// <summary>Whether the settings panel is showing. It starts open.</summary>
    [ObservableProperty]
    public partial bool IsSettingsOpen { get; set; } = true;

    [RelayCommand]
    private void ShowSettings() => IsSettingsOpen = true;

    [RelayCommand]
    private void HideSettings() => IsSettingsOpen = false;

    /// <summary>
    /// The message the window shows until ffmpeg is ready: that the check is
    /// running, or what's wrong and what to do: install ffmpeg when running
    /// without the copies installed with the app, or reinstall the app when
    /// those are damaged.
    /// </summary>
    [ObservableProperty]
    public partial string Status { get; set; } = "Checking for ffmpeg…";

    /// <summary>
    /// Whether ffmpeg and ffprobe passed the startup check
    /// (<c>CheckFfmpegAsync</c>). False until it has run.
    /// </summary>
    [ObservableProperty]
    public partial bool IsFfmpegReady { get; set; }

    /// <summary>
    /// Checks the ffmpeg setup, updating whether it's ready
    /// (<c>IsFfmpegReady</c>) and the status message (<c>Status</c>), which
    /// says what to do if something's wrong.
    /// </summary>
    public async Task CheckFfmpegAsync()
    {
        var result = await ffmpegCheck.CheckAsync(CancellationToken.None);

        Status = result switch
        {
            { IsUsable: true } => "ffmpeg is ready.",
            // The app's own copies are broken or missing, so installing
            // ffmpeg separately wouldn't help: they'd still be used.
            { IsBundled: true } => string.Join(Environment.NewLine,
            [
                "The ffmpeg installed with Dynamic Video Compressor isn't working:",
                .. result.Problems.Select(problem => $"• {problem}"),
                "",
                "The installation looks damaged. Reinstall the app to repair it.",
            ]),
            _ => string.Join(Environment.NewLine,
            [
                "Dynamic Video Compressor needs ffmpeg to compress videos:",
                .. result.Problems.Select(problem => $"• {problem}"),
                "",
                "Install an ffmpeg build that includes ffprobe and libx264, such as the essentials build from " +
                "gyan.dev (winget install Gyan.FFmpeg.Essentials). Make sure its bin folder is on PATH, then " +
                "restart the app.",
            ]),
        };
        IsFfmpegReady = result.IsUsable;
    }

    /// <summary>
    /// The version of a newer release that's been downloaded and is ready to
    /// install (<c>InstallUpdateAndRestart</c>), or null if there's none.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateMessage))]
    public partial string? UpdateVersion { get; set; }

    /// <summary>
    /// The banner offering the newer release (<c>UpdateVersion</c>), or null
    /// while there's none.
    /// </summary>
    public string? UpdateMessage => UpdateVersion is { } version
        ? $"Version {version} is ready. Restart to update now, or it's installed the next time the app starts."
        : null;

    /// <summary>
    /// Checks for a newer release and downloads it in the background,
    /// setting <c>UpdateVersion</c> once it's ready. Does nothing when
    /// running from source, and never throws: a failed check is only logged.
    /// </summary>
    public async Task CheckForUpdateAsync() =>
        UpdateVersion = await updater.DownloadNewerVersionAsync(CancellationToken.None) ?? UpdateVersion;

    /// <summary>
    /// Ends the app, installs the downloaded release (<c>UpdateVersion</c>)
    /// and starts it again. Whatever's compressing has to be stopped first.
    /// </summary>
    public void InstallUpdateAndRestart() => updater.InstallAndRestart();

    /// <summary>
    /// The state for a new licences window, read from the licence files
    /// installed next to the app's exe.
    /// </summary>
    /// <param name="appFolder">The folder holding the app's own exe.</param>
    public LicencesViewModel CreateLicences(string appFolder) =>
        new(LicenceFiles.Load(appFolder), LicenceFiles.Folder(appFolder), fileManager);

    partial void OnIsFfmpegReadyChanged(bool value) => Queue.IsFfmpegReady = value;
}
