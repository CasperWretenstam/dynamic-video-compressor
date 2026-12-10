using Dvc.Core.Compression;
using Dvc.Core.Definitions;
using Microsoft.Extensions.Logging;

namespace Dvc.Desktop.Services;

/// <summary>
/// Compresses one video into the output folder its settings name, never
/// overwriting a file. The source is left untouched, unless the settings ask
/// for it to go to the Recycle Bin once it's compressed.
/// </summary>
public sealed class CompressionRunner(
    IVideoCompressionService compressionService, IRecycleBin recycleBin, ILogger<CompressionRunner> logger)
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
    /// How a probed video would be encoded with the given settings: its
    /// output size and framerate, and the CRF or bitrate. Pure: nothing is
    /// encoded or written.
    /// </summary>
    /// <remarks>
    /// Throws <c>CompressionFailedException</c> for settings the video can't
    /// be encoded with, such as a file size too small for its length.
    /// </remarks>
    public static CompressionPlan Plan(SourceVideo source, CompressionSettings settings)
    {
        var request = settings.CreateRequest(source.Path);
        var output = CompressionPlanner.PlanOutput(request, source.Info);
        return CompressionPlanner.PlanEncode(request, source.Info, output);
    }

    /// <summary>
    /// Compresses a probed video with the given settings, planned with
    /// <c>Plan</c>. See the overload taking a plan.
    /// </summary>
    /// <remarks>
    /// Throws <c>CompressionFailedException</c> for a failure whose message
    /// can be shown to the user, such as a file size too small for the
    /// video's length, or an output folder that can't be created or written
    /// to.
    /// </remarks>
    public Task<CompressedVideo> CompressAsync(
        SourceVideo source, CompressionSettings settings, IProgress<EncodeProgress>? progress,
        CancellationToken cancellationToken) =>
        CompressAsync(source, Plan(source, settings), settings, progress, cancellationToken);

    /// <summary>
    /// Compresses a probed video by a plan made for it (<c>Plan</c>), into the output
    /// folder they name (<c>CompressionSettings.ResolvedOutputFolder</c>),
    /// which is created if it doesn't exist. The encode is written to a
    /// temporary file there and only given its final name once it's
    /// finished, so a half-written file never looks done. On failure or
    /// cancellation the temporary file is deleted. Once the compressed video
    /// is saved, the source goes to the Recycle Bin if the settings ask for
    /// that (<c>CompressionSettings.RecycleOriginals</c>) and the compressed
    /// video is smaller; when it's kept instead, the warnings say why.
    /// </summary>
    /// <param name="progress">
    /// Receives how far along the encode is, several times a second, on a
    /// background thread. Null for no reports.
    /// </param>
    /// <param name="settings">
    /// The settings the plan was made with, for where the video is saved and
    /// whether its original goes to the Recycle Bin.
    /// </param>
    /// <remarks>
    /// Throws <c>CompressionFailedException</c> for a failure whose message
    /// can be shown to the user, such as an output folder that can't be
    /// created or written to.
    /// </remarks>
    public async Task<CompressedVideo> CompressAsync(
        SourceVideo source, CompressionPlan plan, CompressionSettings settings, IProgress<EncodeProgress>? progress,
        CancellationToken cancellationToken)
    {
        var inputPath = source.Path;
        var outputFolder = settings.ResolvedOutputFolder;

        var temporaryFile = CreateTemporaryFile(outputFolder, inputPath);
        var temporaryPath = temporaryFile.Name;

        CompressionResult result;
        string outputPath;
        try
        {
            result = await compressionService.EncodeAsync(plan, temporaryPath, progress, cancellationToken);

            // Lets go of the file so it can be moved.
            temporaryFile.Dispose();
            outputPath = OutputNaming.MoveToFreeName(temporaryPath, outputFolder, inputPath);
        }
        catch
        {
            // Whatever ffmpeg wrote before stopping is incomplete.
            temporaryFile.Dispose();
            await TryDeleteAsync(temporaryPath);
            throw;
        }

        logger.LogInformation("Compressed {InputPath} to {OutputPath}", inputPath, outputPath);

        List<string> warnings = [.. plan.Warnings, .. result.Warnings];
        var originalRecycled = settings.RecycleOriginals && RecycleOriginal(source, result.OutputSizeBytes, warnings);
        return new CompressedVideo(outputPath, result.OutputSizeBytes, warnings, originalRecycled, result.VideoBitrateBps);
    }

    /// <summary>
    /// Deletes the temporary files (named by
    /// <c>OutputNaming.TemporaryFileName</c>) left in a folder by compressions
    /// that never finished, because the app was killed or the computer shut
    /// down mid-encode. A file still open is skipped, since another copy of
    /// the app may be compressing to it. Never throws: a folder that doesn't
    /// exist or can't be read is left alone, and a failure is only logged.
    /// </summary>
    /// <returns>How many files were deleted.</returns>
    /// <remarks>
    /// Telling a file in use apart relies on Windows refusing to delete a
    /// file that's still open. Elsewhere, a running compression's file would
    /// be deleted too.
    /// </remarks>
    public int DeleteLeftoverFiles(string folder)
    {
        string[] paths;
        try
        {
            paths = Directory.GetFiles(folder, "*.partial.mp4");
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing has been saved there yet.
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not look for unfinished outputs in {Folder}", folder);
            return 0;
        }

        var deleted = 0;
        foreach (var path in paths.Where(path => OutputNaming.IsTemporaryFileName(Path.GetFileName(path))))
        {
            try
            {
                File.Delete(path);
                deleted++;
                logger.LogInformation("Deleted {Path}, left by a compression that never finished", path);
            }
            catch (IOException ex)
            {
                // Still open, most likely by another copy of the app that's
                // compressing to it.
                logger.LogInformation(ex, "Left {Path} alone, since it's in use", path);
            }
            catch (UnauthorizedAccessException ex)
            {
                logger.LogWarning(ex, "Could not delete the unfinished output {Path}", path);
            }
        }

        return deleted;
    }

    // Creates the output folder if needed, and the empty file the encode is
    // written to, returned open. Creating the file up front means a folder
    // that can't be written to fails here, with a reason the user can act on,
    // rather than as ffmpeg's raw output. It's held open until the encode is
    // done, sharing reading and writing but not deleting: ffmpeg can still
    // overwrite it, but another copy of the app clearing out leftover files
    // (DeleteLeftoverFiles) can't delete it, even while ffmpeg doesn't have
    // it open, such as during the first of two passes.
    private static FileStream CreateTemporaryFile(string outputFolder, string inputPath)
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
            // Read access is enough to hold it, and it doesn't stand in the
            // way of a writer that only shares reading.
            return new FileStream(temporaryPath, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CompressionFailedException(
                $"The video couldn't be saved to the output folder {outputFolder}. Check that you can save files " +
                "there, or choose another output folder in the settings.", ex);
        }
    }

    // Moves the source to the Recycle Bin now that its compressed copy is
    // saved, and returns whether it did. A copy that isn't smaller saves
    // nothing, so the source is kept, as it is when it can't be recycled;
    // either way the warnings say why.
    private bool RecycleOriginal(SourceVideo source, long outputSizeBytes, List<string> warnings)
    {
        if (outputSizeBytes >= source.SizeBytes)
        {
            warnings.Add("Kept the original, since the compressed video isn't smaller than it.");
            return false;
        }

        // Moved or deleted since it was added, so there's nothing to recycle.
        if (!File.Exists(source.Path))
        {
            return false;
        }

        switch (recycleBin.MoveToRecycleBin(source.Path))
        {
            case RecycleOutcome.Recycled:
                return true;
            case RecycleOutcome.NoRecycleBin:
                warnings.Add("Kept the original, since its drive has no Recycle Bin. Only the computer's own drives have one.");
                return false;
            default:
                warnings.Add("Kept the original, since it couldn't be moved to the Recycle Bin. It may be open in another program.");
                return false;
        }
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
/// the user, such as an original kept despite the settings asking for it to
/// go to the Recycle Bin. Usually empty.
/// </param>
/// <param name="OriginalRecycled">Whether the original video was moved to the Recycle Bin.</param>
/// <param name="VideoBitrateBps">
/// The video bitrate, in bps, an encode aiming for a file size finally used,
/// lower than planned if it had to be redone to fit. Null for an encode at a
/// constant quality.
/// </param>
public sealed record CompressedVideo(
    string OutputPath, long SizeBytes, IReadOnlyList<string> Warnings, bool OriginalRecycled,
    long? VideoBitrateBps = null);
