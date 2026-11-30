using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Dvc.Desktop.Services;

/// <summary>
/// Checks that the ffmpeg and ffprobe the compression engine will call are
/// usable: both start, and ffmpeg has the libx264 encoder every encode uses.
/// </summary>
/// <param name="location">
/// The ffmpeg and ffprobe to check: the copies installed with the app, or the
/// ones on PATH.
/// </param>
public sealed class FfmpegCheck(ILogger<FfmpegCheck> logger, FfmpegLocation location)
{
    // Windows' and Unix's error code for a file that doesn't exist (ENOENT).
    private const int FileNotFound = 2;

    // Windows' error code for a folder that doesn't exist.
    private const int PathNotFound = 3;

    private const string RequiredEncoder = "libx264";

    // Both commands return in well under a second; one that hangs is treated
    // as broken rather than left to block the check.
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// What's wrong with the ffmpeg setup, if anything. Never throws for a
    /// missing or broken ffmpeg; that's reported in the result.
    /// </summary>
    public async Task<FfmpegCheckResult> CheckAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Checking {Ffmpeg} and {Ffprobe} ({Source})",
            location.FfmpegPath, location.FfprobePath, location.IsBundled ? "installed with the app" : "on PATH");

        var ffmpegRun = RunAsync(location.FfmpegPath, "-hide_banner -encoders", cancellationToken);
        var ffprobeRun = RunAsync(location.FfprobePath, "-version", cancellationToken);
        await Task.WhenAll(ffmpegRun, ffprobeRun);

        List<string> problems = [];

        var ffmpegProblem = ffmpegRun.Result switch
        {
            { Outcome: RunOutcome.Ran, Output: var encoders } when HasEncoder(encoders, RequiredEncoder) => null,
            { Outcome: RunOutcome.Ran } => location.IsBundled
                ? $"{location.FfmpegPath} was built without {RequiredEncoder}, the H.264 encoder this app uses."
                : $"ffmpeg was found, but it was built without {RequiredEncoder}, the H.264 encoder this app uses.",
            var run => Describe(run.Outcome, "ffmpeg", location.FfmpegPath),
        };
        if (ffmpegProblem is not null)
        {
            problems.Add(ffmpegProblem);
        }

        if (ffprobeRun.Result.Outcome != RunOutcome.Ran)
        {
            problems.Add(Describe(ffprobeRun.Result.Outcome, "ffprobe", location.FfprobePath));
        }

        return new FfmpegCheckResult(problems, location.IsBundled);
    }

    // The sentence for an executable that's missing or didn't run correctly.
    // The bundled copies are named by their full path, so a tester can say
    // which file is affected.
    private string Describe(RunOutcome outcome, string name, string path) => (outcome, location.IsBundled) switch
    {
        (RunOutcome.NotFound, true) => $"{path} is missing.",
        (RunOutcome.NotFound, false) => $"{name} wasn't found on PATH.",
        (_, true) => $"{path} didn't run correctly.",
        (_, false) => $"{name} was found, but didn't run correctly.",
    };

    /// <summary>
    /// Whether the output of <c>ffmpeg -encoders</c> lists the named encoder.
    /// </summary>
    /// <param name="encodersOutput">The command's standard output.</param>
    /// <param name="encoder">The encoder's exact name, e.g. <c>libx264</c>.</param>
    public static bool HasEncoder(string encodersOutput, string encoder)
    {
        // Each encoder line is a flags column, the encoder's name, then its
        // description, e.g. " V....D libx264   libx264 H.264 / AVC ...". The
        // name is compared whole, so libx264rgb doesn't count as libx264.
        return encodersOutput
            .Split('\n')
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Any(columns => columns.Length >= 2 && columns[1] == encoder);
    }

    private async Task<RunResult> RunAsync(string fileName, string arguments, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };

        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            // A file that exists but can't be started (not a valid program,
            // access denied) is broken rather than missing.
            logger.LogWarning(ex, "Could not start {FileName}", fileName);
            var missing = ex.NativeErrorCode is FileNotFound or PathNotFound;
            return new RunResult(missing ? RunOutcome.NotFound : RunOutcome.Failed, "");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RunTimeout);

        try
        {
            // Standard error is drained too, so a chatty process can't fill
            // its buffer and stall waiting for a reader.
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(output, errors);

            if (process.ExitCode != 0)
            {
                logger.LogWarning(
                    "{FileName} {Arguments} exited with code {ExitCode}: {Errors}",
                    fileName, arguments, process.ExitCode, errors.Result);
                return new RunResult(RunOutcome.Failed, "");
            }

            return new RunResult(RunOutcome.Ran, output.Result);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("{FileName} {Arguments} didn't finish within {Timeout}", fileName, arguments, RunTimeout);
            return new RunResult(RunOutcome.Failed, "");
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // It exited between the check and the kill.
                }
            }
        }
    }

    private enum RunOutcome { Ran, NotFound, Failed }

    private sealed record RunResult(RunOutcome Outcome, string Output);
}

/// <summary>
/// The outcome of checking the ffmpeg setup (<c>FfmpegCheck.CheckAsync</c>).
/// </summary>
/// <param name="Problems">
/// One sentence per problem found, e.g. that ffmpeg isn't on PATH. Empty when
/// ffmpeg is usable.
/// </param>
/// <param name="IsBundled">
/// Whether the copies checked were the ones installed with the app, rather
/// than the ones on PATH. A problem with those means the installation is
/// damaged, not that the user needs to install ffmpeg.
/// </param>
public sealed record FfmpegCheckResult(IReadOnlyList<string> Problems, bool IsBundled)
{
    /// <summary>Whether ffmpeg and ffprobe are usable for compression.</summary>
    public bool IsUsable => Problems.Count == 0;
}
