using Dvc.Core.Definitions;
using Dvc.Desktop.Services;

namespace Dvc.Desktop.Tests;

public class CompressionSettingsTests
{
    [Fact]
    public void Default_AimsFor10MbCappedAt1080p30()
    {
        var request = CompressionSettings.Default.CreateRequest("Videos/clip.mov");

        Assert.Equal(CompressionMethod.FileSize, CompressionSettings.Default.Method);
        Assert.Equal("Videos/clip.mov", request.InputPath);
        Assert.Null(request.QualityPreference);
        Assert.Equal(10 * 1024 * 1024, request.TargetSizeBytes);
        Assert.Equal("Balanced", CompressionSettings.Default.Quality);
        Assert.Null(request.ShortSide);
        Assert.Null(request.Fps);
        Assert.Equal(1080, request.DefaultMaxShortSide);
        Assert.Equal(30, request.DefaultMaxFps);
        Assert.Equal("slow", request.EncoderPreset);
        Assert.True(request.TwoPass);
        Assert.False(CompressionSettings.Default.RecycleOriginals);
    }

    [Theory]
    [InlineData(QualityPreferenceDefinitions.SmallerSize)]
    [InlineData(QualityPreferenceDefinitions.HigherQuality)]
    public void CreateRequest_UsesTheQualityTier(string quality)
    {
        var settings = CompressionSettings.Default with { Method = CompressionMethod.Quality, Quality = quality };

        var request = settings.CreateRequest("clip.mov");

        Assert.Equal(quality, request.QualityPreference);
        Assert.Null(request.TargetSizeBytes);
    }

    [Theory]
    [InlineData(2160)]
    [InlineData(720)]
    [InlineData(null)]
    public void CreateRequest_CapsTheResolutionWithoutForcingIt(int? maxShortSide)
    {
        var request = (CompressionSettings.Default with { MaxShortSide = maxShortSide }).CreateRequest("clip.mov");

        Assert.Equal(maxShortSide, request.DefaultMaxShortSide);
        Assert.Null(request.ShortSide);
    }

    [Theory]
    [InlineData(60.0)]
    [InlineData(24.0)]
    [InlineData(null)]
    public void CreateRequest_CapsTheFramerateWithoutForcingIt(double? maxFps)
    {
        var request = (CompressionSettings.Default with { MaxFps = maxFps }).CreateRequest("clip.mov");

        Assert.Equal(maxFps, request.DefaultMaxFps);
        Assert.Null(request.Fps);
    }

    [Fact]
    public void CreateRequest_UsesTheEncoderPreset()
    {
        var request = (CompressionSettings.Default with { EncoderPreset = "veryfast" }).CreateRequest("clip.mov");

        Assert.Equal("veryfast", request.EncoderPreset);
    }

    [Fact]
    public void CreateRequest_AtTheCustomQuality_SendsTheCrfInsteadOfATier()
    {
        var settings = CompressionSettings.Default with
        {
            Method = CompressionMethod.Quality, Quality = CompressionSettings.CustomQuality, CustomCrf = 31,
        };

        var request = settings.CreateRequest("clip.mov");

        Assert.Equal(31, request.Crf);
        Assert.Null(request.QualityPreference);
        Assert.Null(request.TargetSizeBytes);
    }

    [Fact]
    public void CreateRequest_AimingForAFileSize_IgnoresTheCustomCrf()
    {
        var settings = CompressionSettings.Default with { Quality = CompressionSettings.CustomQuality, CustomCrf = 31 };

        var request = settings.CreateRequest("clip.mov");

        Assert.Null(request.Crf);
        Assert.NotNull(request.TargetSizeBytes);
    }

    [Fact]
    public void CreateRequest_AimingForAFileSize_SendsBytesInsteadOfAQualityTier()
    {
        var settings = CompressionSettings.Default with { Method = CompressionMethod.FileSize, TargetSizeMb = 9.5m };

        var request = settings.CreateRequest("clip.mov");

        Assert.Null(request.QualityPreference);
        Assert.Equal(9_961_472, request.TargetSizeBytes);
        Assert.True(request.TwoPass);
    }

    [Fact]
    public void CreateRequest_AtAQualityTier_IgnoresTheSize()
    {
        var settings = CompressionSettings.Default with { Method = CompressionMethod.Quality, TargetSizeMb = 9.5m };

        Assert.Null(settings.CreateRequest("clip.mov").TargetSizeBytes);
    }

    [Fact]
    public void TheCapsOnOffer_FollowTheResolutionTableLargestFirst()
    {
        Assert.Equal([2160, 1440, 1080, 720, 480, 360], CompressionSettings.ShortSideCaps);
        Assert.Equal([60.0, 30.0, 24.0], CompressionSettings.FpsCaps);
    }

    [Fact]
    public void TheOutputFolder_DefaultsToAFolderInVideos()
    {
        var defaultFolder = CompressionSettings.DefaultOutputFolder;

        Assert.Null(CompressionSettings.Default.OutputFolder);
        Assert.Equal(defaultFolder, CompressionSettings.Default.ResolvedOutputFolder);
        Assert.Equal("Dynamic Video Compressor", Path.GetFileName(defaultFolder));
        Assert.True(Path.IsPathFullyQualified(defaultFolder));
    }

    [Fact]
    public void AChosenOutputFolder_IsTheOneUsed()
    {
        var folder = Path.Combine(Path.GetTempPath(), "Compressed");

        Assert.Equal(folder, (CompressionSettings.Default with { OutputFolder = folder }).ResolvedOutputFolder);
    }

    [Theory]
    [InlineData("Compressed", false)]
    [InlineData("", false)]
    [InlineData(null, true)]
    public void IsValidOutputFolder_AcceptsOnlyFullPathsOrTheDefault(string? folder, bool expected)
    {
        Assert.Equal(expected, CompressionSettings.IsValidOutputFolder(folder));
        Assert.True(CompressionSettings.IsValidOutputFolder(Path.GetTempPath()));
    }
}
