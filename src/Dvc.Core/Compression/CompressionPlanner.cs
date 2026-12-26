using System.Globalization;
using Dvc.Core.Definitions;

namespace Dvc.Core.Compression;

/// <summary>
/// Works out what an encode produces and how, from a request and its probed
/// source, as pure functions. Planning runs in two steps, the output
/// (<c>PlanOutput</c>) and then the encode (<c>PlanEncode</c>), so the
/// output is known even when the encode can't be planned.
/// </summary>
public static class CompressionPlanner
{
    // Stands in for the output framerate in bitrate math when neither the
    // request nor the source supplies one.
    internal const double FallbackFps = 30;

    // ffmpeg takes the bitrate in whole kbps, and libx264 treats "-b:v 0k" as
    // unset, silently falling back to constant quality. Below 1kbps, a size
    // target can't be encoded at all.
    internal const long MinEncodableVideoBitrateBps = 1_000;

    // How far past the source's duration a trim may end. A player and ffprobe
    // can disagree slightly on how long a video is, so the end shown by one
    // may be just past the other's.
    internal const double TrimEndToleranceSeconds = 0.1;

    /// <summary>
    /// The output dimensions, framerate, audio bitrate and preset. An unset
    /// short side or framerate follows the source within the request's
    /// default caps; a set one is used as given.
    /// </summary>
    public static OutputSettings PlanOutput(CompressionRequest request, SourceInfo source)
    {
        var shortSide = VideoEncodingCalculator.ResolveShortSide(
            request.ShortSide, Math.Min(source.Width, source.Height), request.DefaultMaxShortSide);
        var (width, height) = VideoEncodingCalculator.CalculateOutputDimensions(source.Width, source.Height, shortSide);

        var forcedFps = VideoEncodingCalculator.ResolveFps(request.Fps, source.Fps, request.DefaultMaxFps);
        var audioBitrateBps = VideoEncodingCalculator.ResolveAudioBitrateBps(source.HasAudio, source.AudioBitrateBps);

        return new OutputSettings(
            width, height, forcedFps ?? source.Fps, forcedFps is not null, audioBitrateBps, request.EncoderPreset);
    }

    /// <summary>
    /// The full plan: a constant-quality encode for a quality tier or a CRF,
    /// or a bitrate for a target size, capped at the source's own bitrate.
    /// </summary>
    /// <remarks>
    /// Throws <c>CompressionFailedException</c> for a start and end time that
    /// don't fit the source, for a CRF out of libx264's range, and for a
    /// target size that can't be encoded: the source's duration is unknown,
    /// or the size leaves no room for video.
    /// </remarks>
    /// <param name="output">The output planned for this request and source (<c>PlanOutput</c>).</param>
    public static CompressionPlan PlanEncode(CompressionRequest request, SourceInfo source, OutputSettings output)
    {
        var modesSet = (request.TargetSizeBytes is null ? 0 : 1)
            + (request.QualityPreference is null ? 0 : 1)
            + (request.Crf is null ? 0 : 1);
        if (modesSet != 1)
        {
            throw new ArgumentException(
                "Exactly one of a target size, a quality preference and a CRF must be set.", nameof(request));
        }

        var trim = PlanTrim(request, source);

        // A CRF set directly is used as given: unlike a tier's, it isn't
        // shifted to suit the output resolution, and it gets no bitrate
        // ceiling, since neither is what was set.
        if (request.Crf is { } crf)
        {
            if (!EncoderPresetDefinitions.IsValidCrf(crf))
            {
                throw new CompressionFailedException(
                    $"The CRF must be between {EncoderPresetDefinitions.MinCrf} and {EncoderPresetDefinitions.MaxCrf}, " +
                    $"not {crf}.");
            }

            return new CompressionPlan(
                request.InputPath, source, trim, output, new ConstantQualityEncode(null, crf, null), []);
        }

        var effectiveFps = output.Fps ?? FallbackFps;

        // A quality tier is a constant-quality encode with no size to hit.
        if (request.QualityPreference is { } qualityPreference)
        {
            var tierCrf = QualityPreferenceDefinitions.ResolveCrf(qualityPreference, output.Width, output.Height);
            var maxRateBps = VideoEncodingCalculator.CrfMaxRateBps(
                output.Width, output.Height, effectiveFps, source.VideoBitrateBps);

            return new CompressionPlan(
                request.InputPath, source, trim, output, new ConstantQualityEncode(qualityPreference, tierCrf, maxRateBps), []);
        }

        var targetSizeBytes = request.TargetSizeBytes!.Value;

        // A target size needs the output's duration to become a bitrate.
        var durationSeconds = trim?.DurationSeconds(source.DurationSeconds) ?? source.DurationSeconds;
        if (durationSeconds <= 0)
        {
            throw new CompressionFailedException(
                "Could not determine the video's duration, which a target size needs. " +
                "Use a quality preference instead, or re-export the source.");
        }

        var rawBitrateBps = VideoEncodingCalculator.BitrateFromTargetSize(
            targetSizeBytes, durationSeconds, output.AudioBitrateBps);
        var requestedSize = ByteFormatting.Format(targetSizeBytes);

        if (rawBitrateBps < MinEncodableVideoBitrateBps)
        {
            var length = string.Create(CultureInfo.InvariantCulture, $"{durationSeconds:F1}s");
            throw new CompressionFailedException(output.AudioBitrateBps > 0
                ? $"The requested target of {requestedSize} is too small for {length} of video: " +
                  $"the audio track alone (~{output.AudioBitrateBps / 1000}kbps) needs nearly all of it, leaving no room " +
                  "for video. Try a larger target size."
                : $"The requested target of {requestedSize} is too small for {length} of video " +
                  "to encode at all. Try a larger target size.");
        }

        var (targetBitrateBps, cappedAtSource) = VideoEncodingCalculator.CapAtSourceBitrate(
            rawBitrateBps, source.VideoBitrateBps);

        List<string> warnings = [];
        if (cappedAtSource)
        {
            warnings.Add(
                $"The target of {requestedSize} allows ~{rawBitrateBps / 1000}kbps of video, more than the source's " +
                $"own ~{targetBitrateBps / 1000}kbps. Encoded at the source's bitrate instead - going above it can't " +
                "add quality, only inflate the file - so the output will be smaller than the target.");
        }

        return new CompressionPlan(
            request.InputPath, source, trim, output,
            new TargetSizeEncode(targetSizeBytes, targetBitrateBps, request.TwoPass), warnings);
    }

    // The part of the source to compress, or null for all of it. The end is
    // only checked against the source when its duration is known.
    private static TrimRange? PlanTrim(CompressionRequest request, SourceInfo source)
    {
        if (request.StartSeconds is null && request.EndSeconds is null)
        {
            return null;
        }

        var start = request.StartSeconds ?? 0;
        var end = request.EndSeconds;

        // Written so that NaN fails too.
        if (!(start >= 0) || double.IsInfinity(start))
        {
            throw new CompressionFailedException("The start time can't be before the beginning of the video.");
        }

        if (end is not null && !(end > start))
        {
            throw new CompressionFailedException("The end time must be after the start time.");
        }

        if (source.DurationSeconds > 0)
        {
            var length = string.Create(CultureInfo.InvariantCulture, $"{source.DurationSeconds:0.##}s");
            if (start >= source.DurationSeconds)
            {
                throw new CompressionFailedException($"The start time is past the end of the video, which is {length} long.");
            }

            if (end > source.DurationSeconds + TrimEndToleranceSeconds)
            {
                throw new CompressionFailedException($"The end time is past the end of the video, which is {length} long.");
            }
        }

        return new TrimRange(start, end);
    }
}
