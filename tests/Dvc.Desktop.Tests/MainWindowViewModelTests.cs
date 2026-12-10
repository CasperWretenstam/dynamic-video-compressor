using Dvc.Desktop.Services;
using Dvc.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dvc.Desktop.Tests;

public class MainWindowViewModelTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private readonly FakeAppUpdater _updater = new();

    private MainWindowViewModel CreateViewModel(FfmpegCheck? ffmpegCheck = null)
    {
        var settings = TestSettings.Store(_folder);
        var fileManager = new FakeFileManager();
        return new(
            ffmpegCheck ?? new FfmpegCheck(NullLogger<FfmpegCheck>.Instance, FfmpegLocation.OnPath),
            new QueueViewModel(
                new FakeFilePicker(),
                new FakeFolderPicker(),
                fileManager,
                new CompressionRunner(new FakeCompressionService(), new FakeRecycleBin(), NullLogger<CompressionRunner>.Instance),
                settings,
                NullLogger<QueueViewModel>.Instance),
            new SettingsViewModel(settings, new FakeFolderPicker(), fileManager),
            fileManager,
            _updater);
    }

    [Fact]
    public async Task CheckFfmpegAsync_WithFfmpegMissing_SaysWhatsMissingAndWhatToInstall()
    {
        var missing = $"dvc-missing-{Guid.NewGuid():N}";
        var viewModel = CreateViewModel(
            new FfmpegCheck(NullLogger<FfmpegCheck>.Instance, new FfmpegLocation(missing, missing, IsBundled: false)));

        await viewModel.CheckFfmpegAsync();

        Assert.False(viewModel.IsFfmpegReady);
        Assert.False(viewModel.Queue.AddVideosCommand.CanExecute(null));
        Assert.False(viewModel.Queue.AddFolderCommand.CanExecute(null));
        Assert.Contains("ffmpeg wasn't found on PATH.", viewModel.Status);
        Assert.Contains("ffprobe wasn't found on PATH.", viewModel.Status);
        Assert.Contains("winget install Gyan.FFmpeg.Essentials", viewModel.Status);
        Assert.DoesNotContain("Reinstall", viewModel.Status);
    }

    [Fact]
    public async Task CheckFfmpegAsync_WithBundledFfmpegMissing_SaysToReinstallTheApp()
    {
        using var bundled = new TempFolder();
        var location = FfmpegLocation.InFolder(bundled.Path);
        var viewModel = CreateViewModel(new FfmpegCheck(NullLogger<FfmpegCheck>.Instance, location));

        await viewModel.CheckFfmpegAsync();

        Assert.False(viewModel.IsFfmpegReady);
        Assert.Contains($"{location.FfmpegPath} is missing.", viewModel.Status);
        Assert.Contains("The installation looks damaged. Reinstall the app to repair it.", viewModel.Status);
        Assert.DoesNotContain("winget", viewModel.Status);
    }

    [Fact]
    public void IsFfmpegReady_LetsTheQueueRun()
    {
        var viewModel = CreateViewModel();

        viewModel.IsFfmpegReady = true;

        Assert.True(viewModel.Queue.IsFfmpegReady);
        Assert.True(viewModel.Queue.AddVideosCommand.CanExecute(null));
        Assert.True(viewModel.Queue.AddFolderCommand.CanExecute(null));
    }

    [Fact]
    public async Task CheckForUpdateAsync_WithANewerRelease_OffersIt()
    {
        _updater.NewerVersion = "1.2.3";
        var viewModel = CreateViewModel();
        Assert.Null(viewModel.UpdateMessage);

        await viewModel.CheckForUpdateAsync();

        Assert.Equal("1.2.3", viewModel.UpdateVersion);
        Assert.Equal(
            "Version 1.2.3 is ready. Restart to update now, or it's installed the next time the app starts.",
            viewModel.UpdateMessage);
    }

    [Fact]
    public async Task CheckForUpdateAsync_WithoutANewerRelease_OffersNothing()
    {
        var viewModel = CreateViewModel();

        await viewModel.CheckForUpdateAsync();

        Assert.Null(viewModel.UpdateVersion);
        Assert.Null(viewModel.UpdateMessage);
    }

    [Fact]
    public void TheSettingsPanel_StartsOpen_AndCanBeHiddenAndShown()
    {
        var viewModel = CreateViewModel();
        Assert.True(viewModel.IsSettingsOpen);

        viewModel.HideSettingsCommand.Execute(null);
        Assert.False(viewModel.IsSettingsOpen);

        viewModel.ShowSettingsCommand.Execute(null);
        Assert.True(viewModel.IsSettingsOpen);
    }

    [Fact]
    public void InstallUpdateAndRestart_HandsOverToTheUpdater()
    {
        var viewModel = CreateViewModel();

        viewModel.InstallUpdateAndRestart();

        Assert.Equal(1, _updater.Installs);
    }

    [Fact]
    public void CreateLicences_ReadsTheLicenceFilesFromTheAppFolder()
    {
        var licences = Directory.CreateDirectory(Path.Combine(_folder.Path, "Licenses")).FullName;
        File.WriteAllText(Path.Combine(licences, "LICENSE.txt"), "the terms");

        var viewModel = CreateViewModel().CreateLicences(_folder.Path);

        Assert.Equal(["Dynamic Video Compressor", "Third-party notices"], viewModel.Documents.Select(document => document.Title));
        Assert.Equal("the terms", viewModel.Documents[0].Text);
    }
}
