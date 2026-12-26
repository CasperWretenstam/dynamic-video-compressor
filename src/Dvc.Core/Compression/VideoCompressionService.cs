using System.Globalization;
using FFMpegCore;
using FFMpegCore.Enums;
using FFMpegCore.Exceptions;
using Microsoft.Extensions.Logging;

namespace Dvc.Core.Compression;

public class VideoCompressionService(ILogger<VideoCompressionService> logger) : IVideoCompressionService
{
    // VBV rate control: -maxrate/-bufsize limit how far the encoder can
    // spike above the average bitrate, reducing (not eliminating) overshoot.
    // Conventional libx264 starting values, not tuned by measurement.
    private const double MaxRateMultiplier = 1.5;
    private const double BufSizeMultiplier = 2.0;

    // Neither ABR mode guarantees an exact size, and an oversized file
    // defeats a size target (e.g. a strict upload limit). An overshoot is
    // re-encoded at a lower bitrate, at most this many times before the
    // compression fails.
    private const int MaxSizeCorrectionAttempts = 2;

    // ffmpeg's null muxer needs an OS-specific discard target.
    private static readonly string NullOutputPath = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";

    public async Task<SourceInfo> ProbeAsync(string inputPath, CancellationToken cancellationToken)
    {
        IMediaAnalysis mediaInfo;
        try
        {
            mediaInfo = await FFProbe.AnalyseAsync(inputPath, cancellationToken: cancellationToken);
        }
        // FFMpegCore reports a non-zero ffprobe exit as FFMpegException, and
        // unparseable ffprobe output as FFProbeException.
        catch (Exception ex) when (ex is FFMpegException or FFProbeException)
        {
            throw new CompressionFailedException(
                "The file could not be read as a video. It may be corrupt or in an unsupported format.", ex);
        }

        var videoStream = mediaInfo.PrimaryVideoStream
            ?? throw new CompressionFailedException("The file has no video stream.");
        var audioStream = mediaInfo.PrimaryAudioStream;

        var (width, height) = VideoEncodingCalculator.DisplayDimensions(
            videoStream.Width, videoStream.Height, videoStream.Rotation);

        double? fps = videoStream.AvgFrameRate > 0 ? videoStream.AvgFrameRate
            : videoStream.FrameRate > 0 ? videoStream.FrameRate
            : null;

        // The stream's own bitrate, which ffprobe omits for some containers;
        // otherwise the container total minus the audio it'll be encoded at.
        // Null if neither is usable, rather than risk a wrong value capping
        // the bitrate.
        long? videoBitrateBps;
        if (videoStream.BitRate > 0)
        {
            videoBitrateBps = videoStream.BitRate;
        }
        else
        {
            var audioBitrateBps = VideoEncodingCalculator.ResolveAudioBitrateBps(audioStream is not null, audioStream?.BitRate);
            var estimatedBps = (long)mediaInfo.Format.BitRate - audioBitrateBps;
            videoBitrateBps = estimatedBps > 0 ? estimatedBps : null;
        }

        return new SourceInfo
        {
            DurationSeconds = mediaInfo.Duration.TotalSeconds,
            Width = width,
            Height = height,
            Fps = fps,
            HasAudio = audioStream is not null,
            AudioBitrateBps = audioStream is { BitRate: > 0 } ? audioStream.BitRate : null,
            VideoBitrateBps = videoBitrateBps,
        };
    }

    public async Task<CompressionResult> EncodeAsync(
        CompressionPlan plan, string outputPath, IProgress<EncodeProgress>? progress, CancellationToken cancellationToken)
    {
        foreach (var warning in plan.Warnings)
        {
            logger.LogWarning("{Warning}", warning);
        }

        CompressionResult result;
        switch (plan.Mode)
        {
            case ConstantQualityEncode mode:
                await EncodeConstantQualityAsync(plan, mode, outputPath, progress, cancellationToken);
                result = new CompressionResult([], new FileInfo(outputPath).Length);
                break;

            case TargetSizeEncode mode:
                result = await EncodeToTargetSizeAsync(plan, mode, outputPath, progress, cancellationToken);
                break;

            default:
                throw new ArgumentException($"Unknown encode mode {plan.Mode.GetType().Name}.", nameof(plan));
        }

        if (plan.Trim is not null)
        {
            await EnsureHasVideoAsync(outputPath, cancellationToken);
        }

        return result;
    }

    // When no frame falls between the start and end time, ffmpeg still exits
    // normally and writes a file, without any video in it. Reported as a
    // success, that could lead to the original being thrown away.
    private static async Task EnsureHasVideoAsync(string outputPath, CancellationToken cancellationToken)
    {
        var output = await FFProbe.AnalyseAsync(outputPath, cancellationToken: cancellationToken);
        if (output.PrimaryVideoStream is null)
        {
            throw NoFramesInTrim();
        }
    }

    private static CompressionFailedException NoFramesInTrim() =>
        new("There are no frames between the start and end time. Choose a longer part of the video.");

    private async Task EncodeConstantQualityAsync(
        CompressionPlan plan, ConstantQualityEncode mode, string outputPath, IProgress<EncodeProgress>? progress,
        CancellationToken cancellationToken)
    {
        var source = plan.Source;
        var output = plan.Output;
        long? bufSizeBps = mode.MaxRateBps is { } maxRateBps ? (long)(maxRateBps * BufSizeMultiplier) : null;

        logger.LogInformation(
            "Compressing: {DurationSeconds}s of a {SourceWidth}x{SourceHeight} {SourceFps}fps source -> {QualityPreference} (CRF {Crf}) @ {Width}x{Height}, {Fps} ({EncoderPreset}, {RateLimit})",
            plan.DurationSeconds, source.Width, source.Height, source.Fps, mode.QualityPreference ?? "CRF set directly",
            mode.Crf, output.Width, output.Height,
            output.ForceFps ? $"{output.Fps!.Value.ToString(CultureInfo.InvariantCulture)}fps" : "source fps",
            output.EncoderPreset,
            mode.MaxRateBps is { } rate ? $"maxrate {rate}bps, bufsize {bufSizeBps}bps" : "no bitrate ceiling");

        var reporter = new ProgressReporter(progress, plan.DurationSeconds, Attempt: 1);
        await EncodeCrfAsync(plan, outputPath, mode.Crf, mode.MaxRateBps, bufSizeBps, reporter, cancellationToken);
    }

    private async Task<CompressionResult> EncodeToTargetSizeAsync(
        CompressionPlan plan, TargetSizeEncode mode, string outputPath, IProgress<EncodeProgress>? progress,
        CancellationToken cancellationToken)
    {
        var output = plan.Output;
        var durationSeconds = plan.DurationSeconds;
        var requestedSizeBytes = mode.TargetSizeBytes;
        var requestedSize = ByteFormatting.Format(requestedSizeBytes);
        var targetBitrateBps = mode.VideoBitrateBps;

        var effectiveFps = output.Fps ?? CompressionPlanner.FallbackFps;
        var outputDescription = $"{output.Width}x{output.Height}@{effectiveFps:0.##}fps";

        long actualSizeBytes;
        var attempt = 0;
        while (true)
        {
            attempt++;

            var maxRateBps = (long)(targetBitrateBps * MaxRateMultiplier);
            var bufSizeBps = (long)(maxRateBps * BufSizeMultiplier);

            logger.LogInformation(
                "Compressing (attempt {Attempt}): {DurationSeconds}s of video -> target {TargetBitrateBps}bps video @ {Output} ({PassMode}, {EncoderPreset}, maxrate {MaxRateBps}bps, bufsize {BufSizeBps}bps)",
                attempt, durationSeconds, targetBitrateBps, outputDescription, mode.TwoPass ? "two-pass" : "one-pass",
                output.EncoderPreset, maxRateBps, bufSizeBps);

            var reporter = new ProgressReporter(progress, durationSeconds, attempt);
            if (mode.TwoPass)
            {
                await EncodeTwoPassAsync(plan, outputPath, targetBitrateBps, maxRateBps, bufSizeBps, reporter, cancellationToken);
            }
            else
            {
                await EncodeOnePassAsync(plan, outputPath, targetBitrateBps, maxRateBps, bufSizeBps, reporter, cancellationToken);
            }

            actualSizeBytes = new FileInfo(outputPath).Length;

            if (actualSizeBytes <= requestedSizeBytes)
            {
                break;
            }

            if (attempt > MaxSizeCorrectionAttempts)
            {
                throw new CompressionFailedException(
                    $"Could not encode the video within the requested target of {requestedSize} after " +
                    $"{attempt} attempts (last attempt produced {ByteFormatting.Format(actualSizeBytes)}). Try a lower " +
                    "resolution, fps, or a larger target size.");
            }

            // Lower the bitrate by the measured overshoot plus a margin. It
            // only goes down, so the source cap still holds. If nothing is
            // left, the encoder can't get small enough at this resolution/fps.
            targetBitrateBps = VideoEncodingCalculator.CorrectedBitrateBps(
                targetBitrateBps, actualSizeBytes, requestedSizeBytes, durationSeconds);

            if (targetBitrateBps < CompressionPlanner.MinEncodableVideoBitrateBps)
            {
                throw new CompressionFailedException(
                    $"Could not encode the video within the requested target of {requestedSize} at " +
                    $"{outputDescription}: even the lowest bitrate the encoder can manage there came out at " +
                    $"{ByteFormatting.Format(actualSizeBytes)}. Try a lower resolution, fps, or a larger target size.");
            }

            logger.LogWarning(
                "Output size ({ActualSizeBytes} bytes) exceeded the requested target ({RequestedSizeBytes} bytes); " +
                "retrying at a reduced bitrate (attempt {NextAttempt}/{TotalAttempts})",
                actualSizeBytes, requestedSizeBytes, attempt + 1, MaxSizeCorrectionAttempts + 1);
        }

        // Reported only on success, since a warning means "completed, but
        // not exactly as requested". Individual retries stay in the log.
        if (attempt == 1)
        {
            return new CompressionResult([], actualSizeBytes, targetBitrateBps);
        }

        var correctionWarning =
            $"Output size initially exceeded the requested target of {requestedSize}; corrected after " +
            $"{attempt - 1} additional encode(s) to {ByteFormatting.Format(actualSizeBytes)}.";
        logger.LogWarning("{Warning}", correctionWarning);

        return new CompressionResult([correctionWarning], actualSizeBytes, targetBitrateBps);
    }

    // Single constant-quality pass: the encoder holds a perceived quality
    // level and spends whatever bitrate each scene needs to reach it.
    // maxrate/bufsize, when given, only cap the worst case on unusually
    // complex content.
    private static async Task EncodeCrfAsync(
        CompressionPlan plan, string outputPath, int crf, long? maxRateBps, long? bufSizeBps,
        ProgressReporter reporter, CancellationToken cancellationToken)
    {
        await FromInput(plan)
            .OutputToFile(outputPath, overwrite: true, options =>
            {
                ApplyAudioSettings(ApplyVideoSettings(options, plan), plan.Output).WithConstantRateFactor(crf);
                if (maxRateBps is not null && bufSizeBps is not null)
                {
                    options
                        .WithCustomArgument($"-maxrate {maxRateBps}")
                        .WithCustomArgument($"-bufsize {bufSizeBps}");
                }

                options.WithFastStart();
            })
            .CancellableThrough(cancellationToken)
            .WithProgress(reporter, EncodePass.Single)
            .ProcessAsynchronously();
    }

    // Pass 1 measures per-frame complexity (video only, output discarded);
    // pass 2 uses it, via the passlog file, to spread the bit budget while
    // averaging to the target bitrate.
    private static async Task EncodeTwoPassAsync(
        CompressionPlan plan, string outputPath, long targetBitrateBps, long maxRateBps, long bufSizeBps,
        ProgressReporter reporter, CancellationToken cancellationToken)
    {
        // Unique per encode, so concurrent encodes never share a passlog.
        var passLogPrefix = Path.Combine(Path.GetTempPath(), $"dvc-2pass-{Guid.NewGuid()}");

        try
        {
            await FromInput(plan)
                .OutputToFile(NullOutputPath, overwrite: true, options => ApplyVideoSettings(options, plan)
                    .WithVideoBitrate((int)(targetBitrateBps / 1000))
                    .WithCustomArgument("-an")
                    .WithCustomArgument("-pass 1")
                    .WithCustomArgument($"-passlogfile \"{passLogPrefix}\"")
                    .WithCustomArgument($"-maxrate {maxRateBps}")
                    .WithCustomArgument($"-bufsize {bufSizeBps}")
                    .ForceFormat("null"))
                .CancellableThrough(cancellationToken)
                .WithProgress(reporter, EncodePass.First)
                .ProcessAsynchronously();

            // Without a single frame to measure, x264 never finishes its log,
            // and the second pass would fail on that with ffmpeg's own error.
            if (plan.Trim is not null && !File.Exists($"{passLogPrefix}-0.log"))
            {
                throw NoFramesInTrim();
            }

            await FromInput(plan)
                .OutputToFile(outputPath, overwrite: true, options => ApplyAudioSettings(ApplyVideoSettings(options, plan), plan.Output)
                    .WithVideoBitrate((int)(targetBitrateBps / 1000))
                    .WithCustomArgument("-pass 2")
                    .WithCustomArgument($"-passlogfile \"{passLogPrefix}\"")
                    .WithCustomArgument($"-maxrate {maxRateBps}")
                    .WithCustomArgument($"-bufsize {bufSizeBps}")
                    .WithFastStart())
                .CancellableThrough(cancellationToken)
                .WithProgress(reporter, EncodePass.Second)
                .ProcessAsynchronously();
        }
        finally
        {
            File.Delete($"{passLogPrefix}-0.log");
            File.Delete($"{passLogPrefix}-0.log.mbtree");

            // The names x264 writes under until a first pass completes.
            File.Delete($"{passLogPrefix}-0.log.temp");
            File.Delete($"{passLogPrefix}-0.log.mbtree.temp");
        }
    }

    // Single ABR pass: the encoder spreads bits using only a running average,
    // without seeing the whole clip first. Faster than two-pass, but more
    // prone to misallocating bits between simple and complex scenes.
    private static async Task EncodeOnePassAsync(
        CompressionPlan plan, string outputPath, long targetBitrateBps, long maxRateBps, long bufSizeBps,
        ProgressReporter reporter, CancellationToken cancellationToken)
    {
        await FromInput(plan)
            .OutputToFile(outputPath, overwrite: true, options => ApplyAudioSettings(ApplyVideoSettings(options, plan), plan.Output)
                .WithVideoBitrate((int)(targetBitrateBps / 1000))
                .WithCustomArgument($"-maxrate {maxRateBps}")
                .WithCustomArgument($"-bufsize {bufSizeBps}")
                .WithFastStart())
            .CancellableThrough(cancellationToken)
            .WithProgress(reporter, EncodePass.Single)
            .ProcessAsynchronously();
    }

    // The source file, with ffmpeg seeking in it first when only a part
    // that starts further in is compressed.
    private static FFMpegArguments FromInput(CompressionPlan plan) =>
        FFMpegArguments.FromFileInput(plan.InputPath, verifyExists: true, options =>
        {
            if (plan.Trim?.InputArguments is { } seek)
            {
                options.WithCustomArgument(seek);
            }
        });

    // The part of the source to keep, codec, pixel format, preset, size and
    // framerate, shared by every encode.
    //
    // The output is always 8-bit 4:2:0. Otherwise ffmpeg keeps the source's
    // pixel format whenever libx264 can encode it, so a 10-bit, 4:2:2, 4:4:4
    // or RGB source would give a High 10, High 4:2:2 or High 4:4:4 stream,
    // which browsers, phones and most players can't decode.
    //
    // Framerate is only forced when it changes, so variable-framerate
    // sources keep their timing otherwise.
    private static FFMpegArgumentOptions ApplyVideoSettings(FFMpegArgumentOptions options, CompressionPlan plan)
    {
        var settings = plan.Output;
        if (plan.Trim?.OutputArguments is { } trim)
        {
            options.WithCustomArgument(trim);
        }

        options
            .WithVideoCodec(VideoCodec.LibX264)
            .ForcePixelFormat("yuv420p")
            .WithCustomArgument($"-preset {settings.EncoderPreset}")
            .Resize(settings.Width, settings.Height);

        if (settings.ForceFps && settings.Fps is { } fps)
        {
            options.WithCustomArgument($"-r {fps.ToString(CultureInfo.InvariantCulture)}");
        }

        return options;
    }

    // AAC at the resolved bitrate, or no audio track for a silent source.
    private static FFMpegArgumentOptions ApplyAudioSettings(FFMpegArgumentOptions options, OutputSettings settings) =>
        settings.AudioBitrateBps > 0
            ? options.WithAudioCodec(AudioCodec.Aac).WithAudioBitrate((int)(settings.AudioBitrateBps / 1000))
            : options.WithCustomArgument("-an");
}

// One attempt's progress target: where reports go, if anywhere, and what
// they're measured against.
internal sealed record ProgressReporter(IProgress<EncodeProgress>? Progress, double DurationSeconds, int Attempt);

internal static class ProgressReporterExtensions
{
    // Turns ffmpeg's position updates during one run into progress reports,
    // if the caller asked for them. The run's starting point is reported
    // straight away, so a change of run shows without waiting for ffmpeg's
    // first update.
    public static FFMpegArgumentProcessor WithProgress(
        this FFMpegArgumentProcessor processor, ProgressReporter reporter, EncodePass pass)
    {
        if (reporter.Progress is not { } progress)
        {
            return processor;
        }

        var (duration, attempt) = (reporter.DurationSeconds, reporter.Attempt);
        progress.Report(EncodeProgress.At(TimeSpan.Zero, duration, pass, attempt));
        return processor.NotifyOnProgress(position =>
            progress.Report(EncodeProgress.At(position, duration, pass, attempt)));
    }
}
