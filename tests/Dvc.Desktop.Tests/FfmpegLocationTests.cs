using Dvc.Desktop.Services;

namespace Dvc.Desktop.Tests;

public class FfmpegLocationTests : IDisposable
{
    private readonly TempFolder _appFolder = new();

    public void Dispose() => _appFolder.Dispose();

    private static string Executable(string name) => OperatingSystem.IsWindows() ? $"{name}.exe" : name;

    [Fact]
    public void Find_WithAnFfmpegFolder_UsesTheExecutablesInIt()
    {
        var bundled = Directory.CreateDirectory(Path.Combine(_appFolder.Path, "ffmpeg")).FullName;
        File.WriteAllText(Path.Combine(bundled, Executable("ffmpeg")), "");
        File.WriteAllText(Path.Combine(bundled, Executable("ffprobe")), "");

        var location = FfmpegLocation.Find(_appFolder.Path);

        Assert.True(location.IsBundled);
        Assert.Equal(bundled, location.BundledFolder);
        Assert.Equal(Path.Combine(bundled, Executable("ffmpeg")), location.FfmpegPath);
        Assert.Equal(Path.Combine(bundled, Executable("ffprobe")), location.FfprobePath);
    }

    [Fact]
    public void Find_WithAnEmptyFfmpegFolder_StillUsesIt()
    {
        // A damaged installation is reported by the check, rather than
        // quietly replaced by whatever is on PATH.
        var bundled = Directory.CreateDirectory(Path.Combine(_appFolder.Path, "ffmpeg")).FullName;

        var location = FfmpegLocation.Find(_appFolder.Path);

        Assert.True(location.IsBundled);
        Assert.Equal(Path.Combine(bundled, Executable("ffmpeg")), location.FfmpegPath);
    }

    [Fact]
    public void Find_WithoutAnFfmpegFolder_UsesPath()
    {
        var location = FfmpegLocation.Find(_appFolder.Path);

        Assert.Same(FfmpegLocation.OnPath, location);
        Assert.False(location.IsBundled);
        Assert.Null(location.BundledFolder);
        Assert.Equal("ffmpeg", location.FfmpegPath);
        Assert.Equal("ffprobe", location.FfprobePath);
    }

    [Fact]
    public void Find_WithAFileNamedFfmpeg_UsesPath()
    {
        _appFolder.File("ffmpeg");

        Assert.Same(FfmpegLocation.OnPath, FfmpegLocation.Find(_appFolder.Path));
    }
}
