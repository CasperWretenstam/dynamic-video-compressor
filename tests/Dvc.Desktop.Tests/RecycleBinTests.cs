using Dvc.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dvc.Desktop.Tests;

// Nothing here sends a file to the real Recycle Bin, which would fill the
// Recycle Bin of whoever runs the tests; that's checked by hand.
public class RecycleBinTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static RecycleBin CreateRecycleBin() => new(NullLogger<RecycleBin>.Instance);

    [WindowsFact]
    public void AFileThatDoesntExist_Fails()
    {
        var path = Path.Combine(_folder.Path, "missing.mp4");

        Assert.Equal(RecycleOutcome.Failed, CreateRecycleBin().MoveToRecycleBin(path));
    }

    [WindowsFact]
    public void AFileOnANetworkShare_IsLeftAlone()
    {
        Assert.Equal(RecycleOutcome.NoRecycleBin, CreateRecycleBin().MoveToRecycleBin(@"\\server\share\clip.mp4"));
    }

    [Fact]
    public void OnAnotherSystem_LeavesTheFileAlone()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var path = _folder.File("clip.mp4");

        Assert.Equal(RecycleOutcome.NoRecycleBin, CreateRecycleBin().MoveToRecycleBin(path));
        Assert.True(File.Exists(path));
    }
}
