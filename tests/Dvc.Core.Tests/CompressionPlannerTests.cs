using Dvc.Core.Compression;
using Dvc.Core.Definitions;

namespace Dvc.Core.Tests;

public class CompressionPlannerTests
{
    // A 10s 1080p30 source with 128kbps audio and 8Mbps video.
    private static readonly SourceInfo Source = new()
    {
        DurationSeconds = 10,
        Width = 1920,
        Height = 1080,
        Fps = 30,
        HasAudio = true,
        AudioBitrateBps = 128_000,
        VideoBitrateBps = 8_000_000,
    };

    private static CompressionRequest Request(
        long? targetSizeBytes = null, string? qualityPreference = null, int? crf = null) => new()
    {
        InputPath = "input.mp4",
        TargetSizeBytes = targetSizeBytes,
        QualityPreference = targetSizeBytes is null && crf is null
            ? qualityPreference ?? QualityPreferenceDefinitions.Balanced
            : qualityPreference,
        Crf = crf,
        EncoderPreset = "slow",
        TwoPass = true,
    };

    private static CompressionPlan Plan(CompressionRequest request, SourceInfo source) =>
        CompressionPlanner.PlanEncode(request, source, CompressionPlanner.PlanOutput(request, source));

    [Fact]
    public void PlanEncode_QualityPreferenceEncodesAtConstantQuality()
    {
        var plan = Plan(Request(qualityPreference: QualityPreferenceDefinitions.HigherQuality), Source);

        var mode = Assert.IsType<ConstantQualityEncode>(plan.Mode);
        Assert.Equal(QualityPreferenceDefinitions.HigherQuality, mode.QualityPreference);
        Assert.Equal(QualityPreferenceDefinitions.ResolveCrf(QualityPreferenceDefinitions.HigherQuality, 1920, 1080), mode.Crf);
        Assert.Equal(VideoEncodingCalculator.CrfMaxRateBps(1920, 1080, 30, 8_000_000), mode.MaxRateBps);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void PlanEncode_TargetSizeEncodesAtDerivedBitrate()
    {
        // 5MB over 10s leaves well under the source's 8Mbps for video.
        var plan = Plan(Request(targetSizeBytes: 5_000_000), Source);

        var mode = Assert.IsType<TargetSizeEncode>(plan.Mode);
        Assert.Equal(5_000_000, mode.TargetSizeBytes);
        Assert.Equal(VideoEncodingCalculator.BitrateFromTargetSize(5_000_000, 10, 128_000), mode.VideoBitrateBps);
        Assert.True(mode.TwoPass);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void PlanEncode_TargetAboveSourceBitrateIsCappedWithWarning()
    {
        // 50MB over 10s allows ~36Mbps of video, far above the source's 8Mbps.
        var plan = Plan(Request(targetSizeBytes: 50_000_000), Source);

        var mode = Assert.IsType<TargetSizeEncode>(plan.Mode);
        Assert.Equal(8_000_000, mode.VideoBitrateBps);
        Assert.Contains("source's bitrate", Assert.Single(plan.Warnings));
    }

    [Fact]
    public void PlanEncode_TargetTooSmallForAudioFails()
    {
        // 100KB over 10s is 80kbps, less than the audio alone needs.
        var ex = Assert.Throws<CompressionFailedException>(() => Plan(Request(targetSizeBytes: 100_000), Source));

        Assert.Contains("audio track alone", ex.Message);
    }

    [Fact]
    public void PlanEncode_TargetTooSmallWithoutAudioFails()
    {
        var silent = Source with { HasAudio = false, AudioBitrateBps = null };

        var ex = Assert.Throws<CompressionFailedException>(() => Plan(Request(targetSizeBytes: 1_000), silent));

        Assert.Contains("to encode at all", ex.Message);
    }

    [Fact]
    public void PlanEncode_TargetSizeWithUnknownDurationFails()
    {
        var noDuration = Source with { DurationSeconds = 0 };

        var ex = Assert.Throws<CompressionFailedException>(() => Plan(Request(targetSizeBytes: 5_000_000), noDuration));

        Assert.Contains("duration", ex.Message);
    }

    [Fact]
    public void PlanEncode_QualityPreferenceWithUnknownDurationSucceeds()
    {
        var noDuration = Source with { DurationSeconds = 0 };

        var plan = Plan(Request(), noDuration);

        Assert.IsType<ConstantQualityEncode>(plan.Mode);
    }

    [Fact]
    public void PlanEncode_ThrowsUnlessExactlyOneOfTargetSizeQualityPreferenceAndCrf()
    {
        var sizeAndTier = Request(targetSizeBytes: 5_000_000, qualityPreference: QualityPreferenceDefinitions.Balanced);
        var sizeAndCrf = Request(targetSizeBytes: 5_000_000, crf: 23);
        var tierAndCrf = Request(qualityPreference: QualityPreferenceDefinitions.Balanced, crf: 23);
        var all = Request(targetSizeBytes: 5_000_000, qualityPreference: QualityPreferenceDefinitions.Balanced, crf: 23);
        var neither = Request(targetSizeBytes: 5_000_000) with { TargetSizeBytes = null };

        Assert.Throws<ArgumentException>(() => Plan(sizeAndTier, Source));
        Assert.Throws<ArgumentException>(() => Plan(sizeAndCrf, Source));
        Assert.Throws<ArgumentException>(() => Plan(tierAndCrf, Source));
        Assert.Throws<ArgumentException>(() => Plan(all, Source));
        Assert.Throws<ArgumentException>(() => Plan(neither, Source));
    }

    [Fact]
    public void PlanEncode_QualityPreferenceIsNotSetDirectly()
    {
        var plan = Plan(Request(qualityPreference: QualityPreferenceDefinitions.Balanced), Source);

        Assert.False(Assert.IsType<ConstantQualityEncode>(plan.Mode).IsCrfSetDirectly);
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(3840, 2160)]
    [InlineData(1280, 720)]
    public void PlanEncode_CrfSetDirectlyIsUsedAsGivenWithoutCeiling(int width, int height)
    {
        var source = Source with { Width = width, Height = height };
        var request = Request(crf: 23) with { DefaultMaxShortSide = null };

        var plan = Plan(request, source);

        var mode = Assert.IsType<ConstantQualityEncode>(plan.Mode);
        Assert.Equal(23, mode.Crf);
        Assert.Null(mode.MaxRateBps);
        Assert.Null(mode.QualityPreference);
        Assert.True(mode.IsCrfSetDirectly);
        Assert.Empty(plan.Warnings);
    }

    [Theory]
    [InlineData(EncoderPresetDefinitions.MinCrf)]
    [InlineData(EncoderPresetDefinitions.MaxCrf)]
    public void PlanEncode_CrfAtEitherEndOfTheRangeIsAccepted(int crf)
    {
        var plan = Plan(Request(crf: crf), Source);

        Assert.Equal(crf, Assert.IsType<ConstantQualityEncode>(plan.Mode).Crf);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(52)]
    public void PlanEncode_CrfOutOfRangeFails(int crf)
    {
        var ex = Assert.Throws<CompressionFailedException>(() => Plan(Request(crf: crf), Source));

        Assert.Contains("between 0 and 51", ex.Message);
    }

    [Fact]
    public void PlanEncode_CrfWithUnknownDurationSucceeds()
    {
        var plan = Plan(Request(crf: 30), Source with { DurationSeconds = 0 });

        Assert.IsType<ConstantQualityEncode>(plan.Mode);
    }

    [Fact]
    public void PlanEncode_WithoutAStartOrEndCompressesTheWholeVideo()
    {
        var plan = Plan(Request(), Source);

        Assert.Null(plan.Trim);
        Assert.Equal(10, plan.DurationSeconds);
    }

    [Theory]
    [InlineData(2.0, 6.0, 4)]
    [InlineData(2.0, null, 8)]
    [InlineData(null, 6.0, 6)]
    [InlineData(0.0, 10.0, 10)]
    public void PlanEncode_TrimSetsTheOutputsDuration(double? start, double? end, double expected)
    {
        var plan = Plan(Request() with { StartSeconds = start, EndSeconds = end }, Source);

        Assert.Equal(new TrimRange(start ?? 0, end), plan.Trim);
        Assert.Equal(expected, plan.DurationSeconds, precision: 10);
        Assert.Equal(10, plan.Source.DurationSeconds);
    }

    [Fact]
    public void PlanEncode_TargetSizeIsSpreadOverTheTrimmedLength()
    {
        var plan = Plan(Request(targetSizeBytes: 2_000_000) with { StartSeconds = 3, EndSeconds = 7 }, Source);

        var mode = Assert.IsType<TargetSizeEncode>(plan.Mode);
        Assert.Equal(VideoEncodingCalculator.BitrateFromTargetSize(2_000_000, 4, 128_000), mode.VideoBitrateBps);
    }

    [Fact]
    public void PlanEncode_TargetTooSmallNamesTheTrimmedLength()
    {
        // 30KB over 4s is 60kbps, less than the audio alone needs.
        var request = Request(targetSizeBytes: 30_000) with { StartSeconds = 3, EndSeconds = 7 };

        var ex = Assert.Throws<CompressionFailedException>(() => Plan(request, Source));

        Assert.Contains("4.0s of video", ex.Message);
    }

    [Theory]
    [InlineData(5.0, 5.0, "after the start")]
    [InlineData(5.0, 4.0, "after the start")]
    [InlineData(null, 0.0, "after the start")]
    [InlineData(5.0, double.NaN, "after the start")]
    [InlineData(-1.0, 4.0, "before the beginning")]
    [InlineData(double.NaN, null, "before the beginning")]
    [InlineData(10.0, null, "start time is past the end")]
    [InlineData(12.0, 14.0, "start time is past the end")]
    [InlineData(5.0, 10.5, "end time is past the end")]
    public void PlanEncode_TrimThatDoesNotFitTheVideoFails(double? start, double? end, string expected)
    {
        var request = Request() with { StartSeconds = start, EndSeconds = end };

        var ex = Assert.Throws<CompressionFailedException>(() => Plan(request, Source));

        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void PlanEncode_TrimEndingJustPastTheProbedDurationIsAccepted()
    {
        // A player can report a video as slightly longer than ffprobe does.
        var plan = Plan(Request() with { StartSeconds = 5, EndSeconds = 10.05 }, Source);

        Assert.Equal(10.05, plan.Trim!.EndSeconds);
    }

    [Fact]
    public void PlanEncode_TrimWithUnknownDurationNeedsAnEndForATargetSize()
    {
        var noDuration = Source with { DurationSeconds = 0 };
        var startOnly = Request(targetSizeBytes: 2_000_000) with { StartSeconds = 3 };
        var startAndEnd = startOnly with { EndSeconds = 7 };

        var ex = Assert.Throws<CompressionFailedException>(() => Plan(startOnly, noDuration));

        Assert.Contains("duration", ex.Message);
        Assert.Equal(4, Plan(startAndEnd, noDuration).DurationSeconds);
    }

    [Fact]
    public void PlanOutput_UnsetValuesFollowSourceWithinDefaultCaps()
    {
        var request = Request() with { DefaultMaxShortSide = 720, DefaultMaxFps = 24 };

        var output = CompressionPlanner.PlanOutput(request, Source);

        Assert.Equal((1280, 720), (output.Width, output.Height));
        Assert.Equal(24, output.Fps);
        Assert.True(output.ForceFps);
    }

    [Fact]
    public void PlanOutput_UnsetValuesBelowDefaultCapsKeepSource()
    {
        var request = Request() with { DefaultMaxShortSide = 2160, DefaultMaxFps = 60 };

        var output = CompressionPlanner.PlanOutput(request, Source);

        Assert.Equal((1920, 1080), (output.Width, output.Height));
        Assert.Equal(30, output.Fps); // the source's own, reported but not forced
        Assert.False(output.ForceFps);
    }

    [Fact]
    public void PlanOutput_ExplicitValuesIgnoreDefaultCaps()
    {
        var request = Request() with { ShortSide = 1440, Fps = 60, DefaultMaxShortSide = 720, DefaultMaxFps = 24 };

        var output = CompressionPlanner.PlanOutput(request, Source);

        Assert.Equal((2560, 1440), (output.Width, output.Height));
        Assert.Equal(60, output.Fps);
        Assert.True(output.ForceFps);
    }

    [Fact]
    public void PlanOutput_UnknownSourceFpsIsLeftUnset()
    {
        var unknownFps = Source with { Fps = null };

        var output = CompressionPlanner.PlanOutput(Request() with { DefaultMaxFps = 24 }, unknownFps);

        Assert.Null(output.Fps);
        Assert.False(output.ForceFps);
    }

    [Fact]
    public void PlanOutput_SourceWithoutAudioHasNoAudioBitrate()
    {
        var silent = Source with { HasAudio = false, AudioBitrateBps = null };

        var output = CompressionPlanner.PlanOutput(Request(), silent);

        Assert.Equal(0, output.AudioBitrateBps);
    }

    [Fact]
    public void PlanEncode_SourceWithoutAudioGivesVideoTheWholeTarget()
    {
        var silent = Source with { HasAudio = false, AudioBitrateBps = null };

        var plan = Plan(Request(targetSizeBytes: 5_000_000), silent);

        var mode = Assert.IsType<TargetSizeEncode>(plan.Mode);
        Assert.Equal(VideoEncodingCalculator.BitrateFromTargetSize(5_000_000, 10, 0), mode.VideoBitrateBps);
    }
}
