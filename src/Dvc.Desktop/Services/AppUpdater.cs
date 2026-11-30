using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Velopack;
using Velopack.Sources;

namespace Dvc.Desktop.Services;

/// <summary>Finds, downloads and installs newer releases of the app.</summary>
public interface IAppUpdater
{
    /// <summary>
    /// Whether this copy of the app was installed by its installer, and so
    /// can update itself. False when running from source.
    /// </summary>
    bool IsInstalled { get; }

    /// <summary>
    /// Checks for a newer release and downloads it. Returns its version once
    /// it's ready to install, or null if there's none, the app isn't
    /// installed, or the check or download failed. Never throws for a
    /// failure, which is only logged, except for a cancellation.
    /// </summary>
    Task<string?> DownloadNewerVersionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Ends the app straight away, installs the release
    /// <c>DownloadNewerVersionAsync</c> downloaded, and starts the app again.
    /// Nothing after the call runs, so anything to stop or save has to be
    /// done first.
    /// </summary>
    void InstallAndRestart();
}

/// <summary>
/// Updates the app with Velopack from the repository's GitHub Releases, or,
/// when the environment variable <c>DVC_UPDATE_SOURCE</c> is set, from the
/// folder or URL it names, for trying an update without publishing it.
/// </summary>
public sealed class VelopackUpdater : IAppUpdater
{
    /// <summary>The repository whose GitHub Releases hold the app's releases.</summary>
    public const string RepositoryUrl = "https://github.com/CasperWretenstam/dynamic-video-compressor";

    /// <summary>
    /// The environment variable that, when set, names a folder or URL to take
    /// releases from instead of GitHub.
    /// </summary>
    public const string SourceVariable = "DVC_UPDATE_SOURCE";

    private readonly ILogger<VelopackUpdater> _logger;
    private readonly UpdateManager _manager;
    private UpdateInfo? _downloaded;

    public VelopackUpdater(ILogger<VelopackUpdater> logger)
    {
        _logger = logger;

        // Pre-releases are skipped: the repository's ffmpeg builds are
        // published as pre-releases and aren't versions of the app. The
        // repository is public, so no token is needed.
        _manager = Environment.GetEnvironmentVariable(SourceVariable) is { Length: > 0 } source
            ? new UpdateManager(source)
            : new UpdateManager(new GithubSource(RepositoryUrl, accessToken: null, prerelease: false));
    }

    public bool IsInstalled => _manager.IsInstalled;

    public async Task<string?> DownloadNewerVersionAsync(CancellationToken cancellationToken)
    {
        if (!IsInstalled)
        {
            return null;
        }

        try
        {
            var update = await _manager.CheckForUpdatesAsync();
            if (update is null)
            {
                _logger.LogInformation("No newer release than {Version}", _manager.CurrentVersion);
                return null;
            }

            var version = update.TargetFullRelease.Version.ToString();
            _logger.LogInformation("Downloading version {Version}", version);
            await _manager.DownloadUpdatesAsync(update, progress: null, cancellationToken);
            _downloaded = update;
            return version;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Offline, rate-limited by GitHub, or a broken download: the app
            // works as it is, and the next start tries again.
            _logger.LogWarning(ex, "Couldn't check for or download a newer release");
            return null;
        }
    }

    public void InstallAndRestart()
    {
        if (_downloaded is null)
        {
            throw new InvalidOperationException("No release has been downloaded to install.");
        }

        // Velopack's updater has to outlive the app, but every process the
        // app starts is in a job that kills them all when the app ends, so
        // the updater would die with the app before installing anything.
        // If the job can't be changed, the update is still downloaded, and
        // Velopack installs it at the next start, before the job exists.
        if (OperatingSystem.IsWindows())
        {
            try
            {
                KillOnCloseJob.LetNewProcessesOutliveTheApp();
            }
            catch (Win32Exception ex)
            {
                _logger.LogWarning(ex, "Couldn't let the updater outlive the app");
            }
        }

        _manager.ApplyUpdatesAndRestart(_downloaded.TargetFullRelease);
    }
}
