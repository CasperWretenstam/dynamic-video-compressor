namespace Dvc.Desktop.Services;

/// <summary>
/// Where the app runs ffmpeg and ffprobe from: the copies installed with the
/// app, in a folder named <c>ffmpeg</c> next to its own exe, or the ones on
/// PATH when there's no such folder, as when running from source.
/// </summary>
/// <param name="FfmpegPath">The ffmpeg executable; a bare name is looked up on PATH.</param>
/// <param name="FfprobePath">The ffprobe executable; a bare name is looked up on PATH.</param>
/// <param name="IsBundled">
/// Whether these are the copies installed with the app, rather than the ones
/// on PATH.
/// </param>
public sealed record FfmpegLocation(string FfmpegPath, string FfprobePath, bool IsBundled)
{
    /// <summary>
    /// The name of the folder next to the app's exe that holds the ffmpeg and
    /// ffprobe installed with it.
    /// </summary>
    public const string BundledFolderName = "ffmpeg";

    /// <summary>The ffmpeg and ffprobe found on PATH.</summary>
    public static FfmpegLocation OnPath { get; } = new("ffmpeg", "ffprobe", IsBundled: false);

    /// <summary>
    /// The folder holding the bundled ffmpeg and ffprobe, or null when they're
    /// looked up on PATH.
    /// </summary>
    public string? BundledFolder => IsBundled ? Path.GetDirectoryName(FfmpegPath) : null;

    /// <summary>
    /// The ffmpeg and ffprobe executables in a folder, whether or not they
    /// exist there.
    /// </summary>
    public static FfmpegLocation InFolder(string folder) =>
        new(Path.Combine(folder, ExecutableName("ffmpeg")), Path.Combine(folder, ExecutableName("ffprobe")), IsBundled: true);

    /// <summary>
    /// The bundled ffmpeg and ffprobe when the app's folder has an
    /// <c>ffmpeg</c> folder in it, and the ones on PATH when it doesn't. The
    /// folder decides, not the executables in it, so a damaged installation
    /// missing one of them is reported as such rather than falling back to
    /// whatever is on PATH.
    /// </summary>
    /// <param name="appFolder">The folder holding the app's own exe.</param>
    public static FfmpegLocation Find(string appFolder)
    {
        var folder = Path.Combine(appFolder, BundledFolderName);
        return Directory.Exists(folder) ? InFolder(folder) : OnPath;
    }

    private static string ExecutableName(string name) => OperatingSystem.IsWindows() ? $"{name}.exe" : name;
}
