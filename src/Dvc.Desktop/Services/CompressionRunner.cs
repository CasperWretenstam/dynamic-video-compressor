using Dvc.Core.Compression;
using Dvc.Core.Definitions;
using Microsoft.Extensions.Logging;

namespace Dvc.Desktop.Services;

/// <summary>
/// Compresses one video into the output folder its settings name, leaving
/// the source untouched and never overwriting a file.
/// </summary>
public sealed class CompressionRunner(IVideoCompressionService compressionService, ILogger<CompressionRunner> logger)
{
    // Up to five seconds in all for ffmpeg to release a file it was writing.
    private const int DeleteAttempts = 50;
    private static readonly TimeSpan DeleteRetryDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// What ffprobe finds about the video at <c>inputPath</c>, and its size
    /// on disk, ready to compress with <c>CompressAsync</c>.
    /// </summary>
    /// <remarks>
    /// Throws <c>CompressionFailedException</c> for a file that isn't a
    /// supported video type or can't be read as a video.
    /// </remarks>
    public async Task<SourceVideo> ProbeAsync(string inputPath, CancellationToken cancellationToken)
    {
        EnsureSupportedExtension(inputPath);

        var info = await compressionService.ProbeAsync(inputPath, cancellationToken);
        return new SourceVideo(inputPath, info, new FileInfo(inputPath).Length);
    }

    /// <summary>
    /// Compresses a probed video with the given settings, into the output
    /// folder they name (<c>CompressionSettings.ResolvedOutputFolder</c>),
    /// which is created if it doesn't exist. The encode is written to a
    /// temporary file there and only given its final name once it's
    /// finished, so a half-written file never looks done. On failure or
    /// cancellation the temporary file is deleted.
    /// </summary>
    /// <param name="progress">
    /// Receives how far along the encode is, several times a second, on a
    /// background thread. Null for no reports.
    /// </param>
    /// <remarks>
    /// Throws <c>CompressionFailedException</c> for a failure whose message
    /// can be shown to the user, such as a file size too small for the
    /// video's length, or an output folder that can't be created or written
    /// to.
    /// </remarks>
    public async Task<CompressedVideo> CompressAsync(
        SourceVideo source, CompressionSettings settings, IProgress<EncodeProgress>? progress,
        CancellationToken cancellationToken)
    {
        var inputPath = source.Path;
        var outputFolder = settings.ResolvedOutputFolder;

        var request = settings.CreateRequest(inputPath);
        var output = CompressionPlanner.PlanOutput(request, source.Info);
        var plan = CompressionPlanner.PlanEncode(request, source.Info, output);

        var temporaryPath = CreateTemporaryFile(outputFolder, inputPath);

        try
        {
            var result = await compressionService.EncodeAsync(plan, temporaryPath, progress, cancellationToken);
            var outputPath = OutputNaming.MoveToFreeName(temporaryPath, outputFolder, inputPath);

            logger.LogInformation("Compressed {InputPath} to {OutputPath}", inputPath, outputPath);
            return new CompressedVideo(outputPath, result.OutputSizeBytes, [.. plan.Warnings, .. result.Warnings]);
        }
        catch
        {
            // Whatever ffmpeg wrote before stopping is incomplete.
            await TryDeleteAsync(temporaryPath);
            throw;
        }
    }

    // Creates the output folder if needed, and the empty file the encode is
    // written to. Creating the file up front means a folder that can't be
    // written to fails here, with a reason the user can act on, rather than
    // as ffmpeg's raw output; ffmpeg then overwrites the file.
    private static string CreateTemporaryFile(string outputFolder, string inputPath)
    {
        try
        {
            Directory.CreateDirectory(outputFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CompressionFailedException(
                $"The output folder {outputFolder} couldn't be created. Check that its drive is connected and " +
                "that you can save files there, or choose another output folder in the settings.", ex);
        }

        var temporaryPath = Path.Combine(outputFolder, OutputNaming.TemporaryFileName(inputPath));
        try
        {
            File.Create(temporaryPath).Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CompressionFailedException(
                $"The video couldn't be saved to the output folder {outputFolder}. Check that you can save files " +
                "there, or choose another output folder in the settings.", ex);
        }

        return temporaryPath;
    }

    // The file picker filters by extension, but a name can still be typed
    // into it, so the extension is checked before probing as well.
    private static void EnsureSupportedExtension(string inputPath)
    {
        if (!VideoFileDefinitions.SupportedExtensions.Contains(Path.GetExtension(inputPath)))
        {
            throw new CompressionFailedException(
                $"The file isn't a supported video type. Supported: {string.Join(", ", VideoFileDefinitions.SupportedExtensions)}.");
        }
    }

    private async Task TryDeleteAsync(string path)
    {
        // A cancelled encode returns as soon as ffmpeg is told to die, which
        // can be a moment before it lets go of the file, so a locked file is
        // retried for a while.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == DeleteAttempts)
                {
                    logger.LogWarning(ex, "Could not delete the unfinished output {Path}", path);
                    return;
                }
            }

            await Task.Delay(DeleteRetryDelay);
        }
    }
}

/// <summary>A video ready to compress, as probed by <c>CompressionRunner.ProbeAsync</c>.</summary>
/// <param name="Path">The video's full path.</param>
/// <param name="Info">What ffprobe found: duration, dimensions, framerate, audio and bitrates.</param>
/// <param name="SizeBytes">The file's size on disk, in bytes.</param>
public sealed record SourceVideo(string Path, SourceInfo Info, long SizeBytes);

/// <summary>A video the app finished compressing (<c>CompressionRunner.CompressAsync</c>).</summary>
/// <param name="OutputPath">Where the compressed video was saved.</param>
/// <param name="SizeBytes">The compressed video's size, in bytes.</param>
/// <param name="Warnings">
/// Where the compression departed from its settings, written to be shown to
/// the user. Usually empty.
/// </param>
public sealed record CompressedVideo(string OutputPath, long SizeBytes, IReadOnlyList<string> Warnings);
