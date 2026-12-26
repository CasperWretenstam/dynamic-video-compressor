using Dvc.Core.Compression;
using Dvc.Desktop.Services;

namespace Dvc.Desktop.Tests;

public class SizeEstimateTests
{
    // A 10s 1080p30 source with 128kbps audio and 8Mbps video.
    private static readonly SourceInfo Source = FakeCompressionService.Source;

    private static CompressionPlan Plan(CompressionSettings settings, SourceInfo? source = null) =>
        CompressionRunner.Plan(new SourceVideo("clip.mov", source ?? Source, 50_000_000), settings);

    [Fact]
    public void AFileSize_IsTheTarget()
    {
        var estimate = SizeEstimate.For(Plan(CompressionSettings.Default with { TargetSizeMb = 5 }));

        Assert.Equal(new SizeEstimate(5 * 1024 * 1024, SizeEstimateKind.UnderTarget), estimate);
    }

    [Fact]
    public void AFileSizeCappedAtTheSourcesBitrate_IsWhatTheSourcesBitrateComesTo()
    {
        // 50 MB over 10 seconds would allow ~37 Mbps of video; the source
        // has 8 Mbps, plus 128 kbps of audio.
        var estimate = SizeEstimate.For(Plan(CompressionSettings.Default with { TargetSizeMb = 50 }));

        Assert.Equal(new SizeEstimate(10_160_000, SizeEstimateKind.AtSourceBitrate), estimate);
    }

    [Fact]
    public void AQualityTier_IsALimitFromItsBitrateCeiling()
    {
        var settings = CompressionSettings.Default with { Method = CompressionMethod.Quality };

        var estimate = SizeEstimate.For(Plan(settings));

        // The ceiling at 1080p30 is 12 Mbps, lowered to the source's 8 Mbps.
        Assert.Equal(new SizeEstimate(10_160_000, SizeEstimateKind.AtMost), estimate);
    }

    [Fact]
    public void AQualityTierWithoutAudio_LeavesTheAudioOut()
    {
        var settings = CompressionSettings.Default with { Method = CompressionMethod.Quality };

        var estimate = SizeEstimate.For(Plan(settings, Source with { HasAudio = false, AudioBitrateBps = null }));

        Assert.Equal(10_000_000, estimate?.SizeBytes);
    }

    [Fact]
    public void ACustomCrf_HasNoEstimate()
    {
        var settings = CompressionSettings.Default with
        {
            Method = CompressionMethod.Quality, Quality = CompressionSettings.CustomQuality,
        };

        Assert.Null(SizeEstimate.For(Plan(settings)));
    }

    [Fact]
    public void ATrimmedVideo_IsEstimatedFromTheTrimmedLength()
    {
        // Half of the 10s source, with every setting the same.
        var settings = CompressionSettings.Default with { Method = CompressionMethod.Quality };
        var whole = Plan(settings);

        var trimmed = SizeEstimate.For(whole with { Trim = new TrimRange(2, 7) });

        Assert.Equal(SizeEstimate.For(whole)!.SizeBytes / 2, trimmed!.SizeBytes);
    }

    [Fact]
    public void AQualityTierOfUnknownDuration_HasNoEstimate()
    {
        var settings = CompressionSettings.Default with { Method = CompressionMethod.Quality };

        Assert.Null(SizeEstimate.For(Plan(settings, Source with { DurationSeconds = 0 })));
    }
}
