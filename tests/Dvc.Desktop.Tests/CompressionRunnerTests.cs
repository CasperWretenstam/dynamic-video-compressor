using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Dvc.Core.Compression;
using Dvc.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dvc.Desktop.Tests;

public class CompressionRunnerTests : IDisposable
{
    private readonly TempFolder _sources = new();
    private readonly TempFolder _outputs = new();
    private readonly FakeCompressionService _compressionService = new();
    private readonly FakeRecycleBin _recycleBin = new();

    // In a subfolder, as the default folder is, so compressing has to
    // create it.
    private readonly string _outputFolder;

    public CompressionRunnerTests() => _outputFolder = Path.Combine(_outputs.Path, "Output");

    public void Dispose()
    {
        _sources.Dispose();
        _outputs.Dispose();
    }

    private CompressionRunner CreateRunner() =>
        new(_compressionService, _recycleBin, NullLogger<CompressionRunner>.Instance);

    // A source bigger than the fake encode's output, so its compressed copy
    // comes out smaller.
    private string LargeSource(string name = "clip.mov") => _sources.File(name, new string('x', 1000));

    // The default settings with recycling originals on, saving to the
    // test's output folder.
    private CompressionSettings RecyclingOriginals() =>
        TestSettings.SavingTo(_outputFolder) with { RecycleOriginals = true };

    [Fact]
    public async Task CompressAsync_SavesUnderTheSourcesNameAndLeavesTheSourceAlone()
    {
        var source = _sources.File("clip.mov", "original");
        var runner = CreateRunner();

        var video = await CompressAsync(runner, source);

        Assert.Equal(Path.Combine(_outputFolder, "clip.mp4"), video.OutputPath);
        Assert.Equal(FakeCompressionService.EncodedContent, File.ReadAllText(video.OutputPath));
        Assert.Equal(["clip.mp4"], Directory.GetFiles(_outputFolder).Select(Path.GetFileName));
        Assert.Equal("original", File.ReadAllText(source));
        Assert.False(video.OriginalRecycled);
        Assert.Empty(_recycleBin.Paths);
    }

    [Fact]
    public async Task CompressAsync_RecyclingOriginals_RecyclesTheSourceOnceTheOutputIsSaved()
    {
        var source = LargeSource();
        var runner = CreateRunner();

        var video = await CompressAsync(runner, source, RecyclingOriginals());

        Assert.True(video.OriginalRecycled);
        Assert.Empty(video.Warnings);
        Assert.Equal([source], _recycleBin.Paths);
        Assert.False(File.Exists(source));
        Assert.Equal(FakeCompressionService.EncodedContent, File.ReadAllText(video.OutputPath));
    }

    [Fact]
    public async Task CompressAsync_RecyclingOriginals_KeepsASourceTheOutputIsntSmallerThan()
    {
        // Smaller than the fake encode's output.
        var source = _sources.File("clip.mov", "tiny");
        var runner = CreateRunner();

        var video = await CompressAsync(runner, source, RecyclingOriginals());

        Assert.False(video.OriginalRecycled);
        Assert.Equal(["Kept the original, since the compressed video isn't smaller than it."], video.Warnings);
        Assert.Empty(_recycleBin.Paths);
        Assert.True(File.Exists(source));
    }

    [Theory]
    [InlineData(RecycleOutcome.NoRecycleBin,
        "Kept the original, since its drive has no Recycle Bin. Only the computer's own drives have one.")]
    [InlineData(RecycleOutcome.Failed,
        "Kept the original, since it couldn't be moved to the Recycle Bin. It may be open in another program.")]
    public async Task CompressAsync_RecyclingOriginals_SaysWhyASourceWasKept(RecycleOutcome outcome, string warning)
    {
        var source = LargeSource();
        var runner = CreateRunner();
        _recycleBin.Outcome = outcome;

        var video = await CompressAsync(runner, source, RecyclingOriginals());

        Assert.False(video.OriginalRecycled);
        Assert.Equal([warning], video.Warnings);
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(video.OutputPath));
    }

    [Fact]
    public async Task CompressAsync_RecyclingOriginals_KeepsTheSourceWhenTheEncodeFails()
    {
        var source = LargeSource();
        var runner = CreateRunner();
        _compressionService.EncodeFailure = new CompressionFailedException("The encode failed.");

        await Assert.ThrowsAsync<CompressionFailedException>(() => CompressAsync(runner, source, RecyclingOriginals()));

        Assert.Empty(_recycleBin.Paths);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task CompressAsync_RecyclingOriginals_ASourceGoneSinceItWasProbed_NeedsNoWarning()
    {
        var source = LargeSource();
        var runner = CreateRunner();

        var probed = await runner.ProbeAsync(source, CancellationToken.None);
        File.Delete(source);
        var video = await runner.CompressAsync(probed, RecyclingOriginals(), progress: null, CancellationToken.None);

        Assert.False(video.OriginalRecycled);
        Assert.Empty(video.Warnings);
        Assert.Empty(_recycleBin.Paths);
    }

    [Fact]
    public async Task CompressAsync_TheSameSourceAgain_NumbersTheSecondOutput()
    {
        var source = _sources.File("clip.mov");
        var runner = CreateRunner();

        var first = await CompressAsync(runner, source);
        var second = await CompressAsync(runner, source);

        Assert.Equal(Path.Combine(_outputFolder, "clip.mp4"), first.OutputPath);
        Assert.Equal(Path.Combine(_outputFolder, "clip (1).mp4"), second.OutputPath);
    }

    [Fact]
    public async Task CompressAsync_IntoTheSourcesOwnFolder_NeverOverwritesTheSource()
    {
        var source = _sources.File("clip.mp4", "original");
        var runner = CreateRunner();

        var video = await CompressAsync(runner, source, TestSettings.SavingTo(_sources.Path));

        Assert.Equal(Path.Combine(_sources.Path, "clip (1).mp4"), video.OutputPath);
        Assert.Equal("original", File.ReadAllText(source));
        Assert.Equal(["clip (1).mp4", "clip.mp4"], _sources.FileNames());
    }

    [Fact]
    public async Task CompressAsync_AFolderThatWasDeleted_IsCreatedAgain()
    {
        var source = _sources.File("clip.mov");
        var runner = CreateRunner();
        await CompressAsync(runner, source);
        Directory.Delete(_outputFolder, recursive: true);

        var video = await CompressAsync(runner, source);

        Assert.Equal(Path.Combine(_outputFolder, "clip.mp4"), video.OutputPath);
    }

    [Fact]
    public async Task CompressAsync_AFolderThatCantBeCreated_FailsWithTheReasonBeforeEncoding()
    {
        // A file where a folder on the path should be stops it being created.
        var blocker = _outputs.File("blocker");
        var folder = Path.Combine(blocker, "Output");
        var runner = CreateRunner();

        var ex = await Assert.ThrowsAsync<CompressionFailedException>(
            () => CompressAsync(runner, _sources.File("clip.mov"), TestSettings.SavingTo(folder)));

        Assert.StartsWith($"The output folder {folder} couldn't be created.", ex.Message);
        Assert.Empty(_compressionService.EncodedInputs);
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public async Task CompressAsync_AFolderThatCantBeWrittenTo_FailsWithTheReasonBeforeEncoding()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_outputs.Path, "Locked"));
        var security = folder.GetAccessControl();
        var denyCreatingFiles = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles, AccessControlType.Deny);
        security.AddAccessRule(denyCreatingFiles);
        folder.SetAccessControl(security);
        var runner = CreateRunner();

        try
        {
            var ex = await Assert.ThrowsAsync<CompressionFailedException>(
                () => CompressAsync(runner, _sources.File("clip.mov"), TestSettings.SavingTo(folder.FullName)));

            Assert.StartsWith($"The video couldn't be saved to the output folder {folder.FullName}.", ex.Message);
            Assert.Empty(_compressionService.EncodedInputs);
        }
        finally
        {
            security.RemoveAccessRule(denyCreatingFiles);
            folder.SetAccessControl(security);
        }
    }

    [Fact]
    public async Task CompressAsync_WhenTheEncodeFails_RethrowsAndLeavesNoOutput()
    {
        var source = _sources.File("clip.mov");
        var runner = CreateRunner();
        _compressionService.EncodeFailure = new CompressionFailedException("The encode failed.");

        var ex = await Assert.ThrowsAsync<CompressionFailedException>(
            () => CompressAsync(runner, source));

        Assert.Equal("The encode failed.", ex.Message);
        Assert.Empty(Directory.GetFiles(_outputFolder));
    }

    [Fact]
    public async Task CompressAsync_WhenCancelled_LeavesNoOutput()
    {
        var source = _sources.File("clip.mov");
        var runner = CreateRunner();
        _compressionService.HoldEncodes = true;
        using var cancellation = new CancellationTokenSource();

        var probed = await runner.ProbeAsync(source, CancellationToken.None);
        var compression = runner.CompressAsync(
            probed, TestSettings.SavingTo(_outputFolder), progress: null, cancellation.Token);
        await WaitForFileAsync(_outputFolder);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => compression);
        Assert.Empty(Directory.GetFiles(_outputFolder));
    }

    [Fact]
    public async Task ProbeAsync_WithAnUnsupportedExtension_FailsBeforeProbing()
    {
        var source = _sources.File("notes.txt");
        var runner = CreateRunner();

        await Assert.ThrowsAsync<CompressionFailedException>(() => runner.ProbeAsync(source, CancellationToken.None));

        Assert.Equal(0, _compressionService.ProbeCount);
    }

    [Fact]
    public async Task ProbeAsync_ReturnsWhatFfprobeFoundAndTheFilesSize()
    {
        var source = _sources.File("clip.mov", new string('x', 2048));
        var runner = CreateRunner();

        var probed = await runner.ProbeAsync(source, CancellationToken.None);

        Assert.Equal(source, probed.Path);
        Assert.Equal(FakeCompressionService.Source, probed.Info);
        Assert.Equal(2048, probed.SizeBytes);
    }

    [Fact]
    public async Task CompressAsync_ReturnsTheOutputsSizeAndPassesProgressOn()
    {
        var source = _sources.File("clip.mov");
        var runner = CreateRunner();
        var report = EncodeProgress.At(TimeSpan.FromSeconds(5), 10, EncodePass.Single, attempt: 1);
        _compressionService.ProgressReports.Add(report);
        var received = new List<EncodeProgress>();

        var probed = await runner.ProbeAsync(source, CancellationToken.None);
        var video = await runner.CompressAsync(
            probed, TestSettings.SavingTo(_outputFolder), new ListProgress(received), CancellationToken.None);

        Assert.Equal(FakeCompressionService.EncodedContent.Length, video.SizeBytes);
        Assert.Equal([report], received);
    }

    [Fact]
    public void DeleteLeftoverFiles_DeletesOnlyTheAppsTemporaryFiles()
    {
        var leftovers = new[] { OutputNaming.TemporaryFileName("clip.mov"), OutputNaming.TemporaryFileName("other.mkv") };
        foreach (var name in leftovers)
        {
            _outputs.File(name, "unfinished");
        }

        string[] kept =
        [
            "clip.mp4",
            "clip.partial.mp4",
            "notes.partial.mp4",
            "clip.0123456789abcdef0123456789abcdef.mp4",
            "clip.0123456789ABCDEF0123456789ABCDEF.partial.mp4",
            "clip.0123456789abcdef0123456789abcdef.partial.mp4.txt",
        ];
        foreach (var name in kept)
        {
            _outputs.File(name);
        }

        var deleted = CreateRunner().DeleteLeftoverFiles(_outputs.Path);

        Assert.Equal(2, deleted);
        Assert.Equal(kept.Order(), _outputs.FileNames());
    }

    [Fact]
    public void DeleteLeftoverFiles_InAFolderThatDoesntExist_DeletesNothing()
    {
        Assert.Equal(0, CreateRunner().DeleteLeftoverFiles(_outputFolder));
    }

    [WindowsFact]
    public void DeleteLeftoverFiles_LeavesAFileThatsStillOpen()
    {
        var open = _outputs.File(OutputNaming.TemporaryFileName("clip.mov"));
        var closed = _outputs.File(OutputNaming.TemporaryFileName("other.mov"));

        // Opened the way ffmpeg opens its output, sharing reading and writing.
        using (new FileStream(open, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            Assert.Equal(1, CreateRunner().DeleteLeftoverFiles(_outputs.Path));
        }

        Assert.True(File.Exists(open));
        Assert.False(File.Exists(closed));
    }

    [WindowsFact]
    public async Task DeleteLeftoverFiles_DuringAnotherCompression_LeavesItsFileAndItFinishes()
    {
        var source = _sources.File("clip.mov");
        _compressionService.HoldEncodes = true;

        // The held encode has written its output and closed it, as ffmpeg
        // has between two passes, so only the runner still has it open.
        var probed = await CreateRunner().ProbeAsync(source, CancellationToken.None);
        var compression = CreateRunner().CompressAsync(
            probed, TestSettings.SavingTo(_outputFolder), progress: null, CancellationToken.None);
        await WaitForFileAsync(_outputFolder);

        var deleted = CreateRunner().DeleteLeftoverFiles(_outputFolder);
        _compressionService.ReleaseEncode();
        var video = await compression;

        Assert.Equal(0, deleted);
        Assert.Equal(FakeCompressionService.EncodedContent, File.ReadAllText(video.OutputPath));
        Assert.Equal(["clip.mp4"], Directory.GetFiles(_outputFolder).Select(Path.GetFileName));
    }

    // Compresses with the default settings, saving to the test's output
    // folder unless the settings given say otherwise.
    private async Task<CompressedVideo> CompressAsync(
        CompressionRunner runner, string source, CompressionSettings? settings = null)
    {
        var probed = await runner.ProbeAsync(source, CancellationToken.None);
        return await runner.CompressAsync(
            probed, settings ?? TestSettings.SavingTo(_outputFolder), progress: null, CancellationToken.None);
    }

    // Collects reports as they're made, on the reporting thread.
    private sealed class ListProgress(List<EncodeProgress> reports) : IProgress<EncodeProgress>
    {
        public void Report(EncodeProgress value) => reports.Add(value);
    }

    // The temporary file is created just before the encode starts, so a
    // file appearing means the encode is under way.
    private static async Task WaitForFileAsync(string folder)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!(Directory.Exists(folder) && Directory.GetFiles(folder).Length > 0))
        {
            Assert.True(DateTime.UtcNow < deadline, "The encode never started.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task CompressAsync_ReportsTheBitrateTheEncodeFinallyUsed()
    {
        var source = _sources.File("clip.mov");
        _compressionService.ResultVideoBitrateBps = 1_234_000;

        var video = await CompressAsync(CreateRunner(), source);

        Assert.Equal(1_234_000, video.VideoBitrateBps);
    }
}
