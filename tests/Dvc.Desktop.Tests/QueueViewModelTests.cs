using System.Diagnostics;
using Dvc.Core.Compression;
using Dvc.Desktop.Services;
using Dvc.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dvc.Desktop.Tests;

public class QueueViewModelTests : IDisposable
{
    private readonly TempFolder _sources = new();
    private readonly TempFolder _output = new();
    private readonly TempFolder _settingsFolder = new();
    private readonly FakeCompressionService _compressionService = new();
    private readonly FakeFileManager _fileManager = new();
    private readonly FakeRecycleBin _recycleBin = new();
    private readonly FakeFolderPicker _folderPicker = new();
    private readonly SettingsStore _settings;

    public QueueViewModelTests()
    {
        _settings = TestSettings.Store(_settingsFolder);
        _settings.Update(TestSettings.SavingTo(_output.Path));
    }

    public void Dispose()
    {
        _sources.Dispose();
        _output.Dispose();
        _settingsFolder.Dispose();
    }

    private QueueViewModel CreateQueue(bool ffmpegReady = true, params string[] pickedPaths) => new(
        new FakeFilePicker(pickedPaths),
        _folderPicker,
        _fileManager,
        new CompressionRunner(_compressionService, _recycleBin, NullLogger<CompressionRunner>.Instance),
        _settings,
        NullLogger<QueueViewModel>.Instance)
    {
        IsFfmpegReady = ffmpegReady,
    };

    private static QueueItemViewModel Item(QueueViewModel queue, string path) =>
        queue.Items.Single(item => item.InputPath == path);

    // A link to a folder: a junction on Windows, which needs no special
    // rights there, and a symbolic link elsewhere.
    private static void CreateFolderLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
    }

    private static void AddAndStart(QueueViewModel queue, params string[] paths)
    {
        queue.AddVideos(paths);
        queue.StartCommand.Execute(null);
    }

    [Fact]
    public void AddVideos_WaitsForStart()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mkv");
        var queue = CreateQueue();
        Assert.Equal("Add videos, then click Start to compress them.", queue.Summary);
        Assert.False(queue.StartCommand.CanExecute(null));

        queue.AddVideos([first, second]);

        Assert.All(queue.Items, item => Assert.Equal(QueueItemStatus.Waiting, item.Status));
        Assert.Empty(_compressionService.EncodedInputs);
        Assert.False(queue.IsRunning);
        Assert.True(queue.StartCommand.CanExecute(null));
        Assert.Equal("Click Start to compress 2 videos", queue.Summary);
    }

    [Fact]
    public async Task Start_CompressesTheWaitingVideosOneAfterAnotherInOrder()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mkv");
        var queue = CreateQueue();

        AddAndStart(queue, first, second);
        await queue.WhenIdleAsync();

        Assert.Equal([first, second], _compressionService.EncodedInputs);
        Assert.All(queue.Items, item => Assert.Equal(QueueItemStatus.Done, item.Status));
        Assert.Equal($"Saved to {Path.Combine(_output.Path, "first.mp4")}", Item(queue, first).Details);
        Assert.Equal(["first.mp4", "second.mp4"], _output.FileNames());
        Assert.Equal("Queue finished · 2 of 2 done", queue.Summary);
        Assert.Null(queue.CurrentItem);
        Assert.False(queue.IsRunning);
        Assert.False(queue.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task AddVideosCommand_AddsWhatThePickerReturns()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue(ffmpegReady: true, clip);

        await queue.AddVideosCommand.ExecuteAsync(null);

        Assert.Equal(QueueItemStatus.Waiting, Item(queue, clip).Status);
    }

    [Fact]
    public async Task AddFolderCommand_AddsTheVideosInTheChosenFolder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_sources.Path, "Holiday")).FullName;
        var clip = Path.Combine(folder, "clip.mov");
        File.WriteAllText(clip, "");
        _folderPicker.Folder = folder;
        var queue = CreateQueue();

        await queue.AddFolderCommand.ExecuteAsync(null);

        Assert.Equal([clip], queue.Items.Select(item => item.InputPath));
        Assert.Null(_folderPicker.StartFolder);
    }

    [Fact]
    public async Task AddFolderCommand_WhenCancelled_AddsNothing()
    {
        var queue = CreateQueue();

        await queue.AddFolderCommand.ExecuteAsync(null);

        Assert.Empty(queue.Items);
        Assert.Null(queue.Notice);
    }

    [Fact]
    public async Task Start_IsOnlyEnabledOnceFfmpegIsReady()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue(ffmpegReady: false);

        queue.AddVideos([clip]);
        Assert.False(queue.StartCommand.CanExecute(null));

        queue.IsFfmpegReady = true;
        Assert.True(queue.StartCommand.CanExecute(null));

        queue.StartCommand.Execute(null);
        await queue.WhenIdleAsync();
        Assert.Equal(QueueItemStatus.Done, Item(queue, clip).Status);
    }

    [Fact]
    public async Task VideosAddedWhileRunning_JoinTheRun()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, first);
        queue.AddVideos([second]);
        _compressionService.ReleaseEncode();
        _compressionService.ReleaseEncode();
        await Wait.UntilAsync(() => Item(queue, second).Status == QueueItemStatus.Done);
        await queue.WhenIdleAsync();

        Assert.Equal([first, second], _compressionService.EncodedInputs);
    }

    [Fact]
    public async Task VideosAddedOnceTheQueueHasFinished_WaitForStartAgain()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mov");
        var queue = CreateQueue();

        AddAndStart(queue, first);
        await queue.WhenIdleAsync();
        queue.AddVideos([second]);

        Assert.Equal(QueueItemStatus.Waiting, Item(queue, second).Status);
        Assert.Equal([first], _compressionService.EncodedInputs);
        Assert.True(queue.StartCommand.CanExecute(null));
        Assert.Equal("Click Start to compress 1 video · 1 of 2 done", queue.Summary);
    }

    [Fact]
    public void AddVideos_SkipsUnsupportedFilesAndFoldersWithNoVideos()
    {
        var notes = _sources.File("notes.txt");
        var folder = Directory.CreateDirectory(Path.Combine(_sources.Path, "Holiday")).FullName;
        File.WriteAllText(Path.Combine(folder, "photo.jpg"), "");
        var queue = CreateQueue();

        queue.AddVideos([notes, folder]);

        Assert.Empty(queue.Items);
        Assert.Equal(
            "Skipped 2 files: notes.txt (not a supported video type), Holiday (no videos in it).", queue.Notice);
    }

    [Fact]
    public void AddVideos_AFolder_AddsTheVideosInItAndItsSubfoldersInOrderOfTheirPaths()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_sources.Path, "Holiday")).FullName;
        var day2 = Directory.CreateDirectory(Path.Combine(folder, "Day 2")).FullName;
        var paths = new[]
        {
            Path.Combine(folder, "b.mkv"),
            Path.Combine(day2, "c.mov"),
            Path.Combine(folder, "a.MP4"),
            Path.Combine(folder, "notes.txt"),
        };
        foreach (var path in paths)
        {
            File.WriteAllText(path, "");
        }
        var queue = CreateQueue();

        queue.AddVideos([folder]);

        Assert.Equal([paths[2], paths[0], paths[1]], queue.Items.Select(item => item.InputPath));
        Assert.All(queue.Items, item => Assert.Equal(QueueItemStatus.Waiting, item.Status));
        Assert.Null(queue.Notice);
    }

    [Fact]
    public void AddVideos_AFolder_LeavesOutTheAppsUnfinishedOutputs()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_sources.Path, "Holiday")).FullName;
        var clip = Path.Combine(folder, "clip.mov");
        File.WriteAllText(clip, "");
        File.WriteAllText(Path.Combine(folder, OutputNaming.TemporaryFileName(clip)), "");
        var queue = CreateQueue();

        queue.AddVideos([folder]);

        Assert.Equal([clip], queue.Items.Select(item => item.InputPath));
    }

    [Fact]
    public void AddVideos_AFolder_DoesntFollowALinkBackUpTheTree()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_sources.Path, "Holiday")).FullName;
        var day2 = Directory.CreateDirectory(Path.Combine(folder, "Day 2")).FullName;
        var clip = Path.Combine(day2, "clip.mov");
        File.WriteAllText(clip, "");
        var link = Path.Combine(day2, "Back up");
        CreateFolderLink(link, folder);
        var queue = CreateQueue();

        try
        {
            queue.AddVideos([folder]);
        }
        finally
        {
            // Removes the link alone; deleting the sources recursively
            // can't get past a junction.
            Directory.Delete(link);
        }

        Assert.Equal([clip], queue.Items.Select(item => item.InputPath));
        Assert.Null(queue.Notice);
    }

    [Fact]
    public void AddVideos_AFolderHoldingTheOutputFolder_LeavesOutTheVideosInIt()
    {
        var clip = _sources.File("clip.mov");
        var output = Directory.CreateDirectory(Path.Combine(_sources.Path, "Compressed")).FullName;
        File.WriteAllText(Path.Combine(output, "earlier.mp4"), "");
        _settings.Update(_settings.Current with { OutputFolder = output });
        var queue = CreateQueue();

        queue.AddVideos([_sources.Path]);

        Assert.Equal([clip], queue.Items.Select(item => item.InputPath));
    }

    [Fact]
    public void AddVideos_TheOutputFolderItself_AddsTheVideosInIt()
    {
        var earlier = Path.Combine(_output.Path, "earlier.mp4");
        File.WriteAllText(earlier, "");
        var queue = CreateQueue();

        queue.AddVideos([_output.Path]);

        Assert.Equal([earlier], queue.Items.Select(item => item.InputPath));
    }

    [Fact]
    public void AddVideos_AFolderAgain_SkipsTheVideosAlreadyWaiting()
    {
        var first = _sources.File("first.mov");
        var queue = CreateQueue();
        queue.AddVideos([first]);
        var second = _sources.File("second.mov");

        queue.AddVideos([_sources.Path]);

        Assert.Equal([first, second], queue.Items.Select(item => item.InputPath));
        Assert.Equal("Skipped first.mov (already in the queue).", queue.Notice);
    }

    [Fact]
    public void AddVideos_SkippingMany_NamesTheFirstTenAndCountsTheRest()
    {
        var notes = Enumerable.Range(1, 12).Select(i => _sources.File($"notes{i:00}.txt")).ToList();
        var queue = CreateQueue();

        queue.AddVideos(notes);

        var named = string.Join(", ", Enumerable.Range(1, 10).Select(i => $"notes{i:00}.txt (not a supported video type)"));
        Assert.Equal($"Skipped 12 files: {named} and 2 more.", queue.Notice);
    }

    [Fact]
    public async Task AddVideos_SkipsAVideoAlreadyWaitingOrBeingCompressed()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, first, second);
        queue.AddVideos([first.ToUpperInvariant(), second]);

        Assert.Equal(2, queue.Items.Count);
        Assert.Equal(
            "Skipped 2 files: FIRST.MOV (already in the queue), second.mov (already in the queue).", queue.Notice);

        await queue.StopAsync();
    }

    [Fact]
    public async Task AddVideos_TakesAVideoThatAlreadyFinished()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();
        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        Assert.Equal(2, queue.Items.Count);
        Assert.Null(queue.Notice);
        Assert.Equal(["clip (1).mp4", "clip.mp4"], _output.FileNames());
    }

    [Fact]
    public async Task TheCommands_FollowTheQueuesState()
    {
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;
        queue.AddVideos([_sources.File("first.mov"), _sources.File("second.mov")]);

        // Not started: only Start.
        Assert.Equal((true, false, false), CommandStates(queue));

        // Running: only Pause.
        queue.StartCommand.Execute(null);
        Assert.Equal((false, true, false), CommandStates(queue));

        // Pausing after the current video: only Resume.
        queue.PauseCommand.Execute(null);
        Assert.Equal((false, false, true), CommandStates(queue));

        // Resumed: back to Pause.
        queue.ResumeCommand.Execute(null);
        Assert.Equal((false, true, false), CommandStates(queue));

        // Stopped: only Start again.
        await queue.StopAsync();
        await queue.WhenIdleAsync();
        Assert.Equal((true, false, false), CommandStates(queue));
        Assert.False(queue.IsPausing);

        static (bool Start, bool Pause, bool Resume) CommandStates(QueueViewModel queue) => (
            queue.StartCommand.CanExecute(null),
            queue.PauseCommand.CanExecute(null),
            queue.ResumeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Pause_LetsTheCurrentVideoFinishThenStartsNoOther()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, first, second);
        queue.PauseCommand.Execute(null);
        Assert.Equal("Compressing first.mov · 0 of 2 done · Pausing after this video", queue.Summary);

        _compressionService.ReleaseEncode();
        await queue.WhenIdleAsync();

        Assert.Equal(QueueItemStatus.Done, Item(queue, first).Status);
        Assert.Equal(QueueItemStatus.Waiting, Item(queue, second).Status);
        Assert.Equal([first], _compressionService.EncodedInputs);
        Assert.False(queue.IsRunning);
        Assert.Equal("Paused · 1 of 2 done", queue.Summary);
    }

    [Fact]
    public async Task Start_AfterAPause_CarriesOnWithTheNextWaitingVideo()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, first, second);
        queue.PauseCommand.Execute(null);
        _compressionService.ReleaseEncode();
        await queue.WhenIdleAsync();

        _compressionService.HoldEncodes = false;
        queue.StartCommand.Execute(null);
        await queue.WhenIdleAsync();

        Assert.Equal([first, second], _compressionService.EncodedInputs);
        Assert.Equal("Queue finished · 2 of 2 done", queue.Summary);
    }

    [Fact]
    public async Task Resume_BeforeThePauseTakesEffect_KeepsTheQueueRunning()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, first, second);
        queue.PauseCommand.Execute(null);
        queue.ResumeCommand.Execute(null);
        Assert.Equal("Compressing first.mov · 0 of 2 done", queue.Summary);

        _compressionService.ReleaseEncode();
        _compressionService.ReleaseEncode();
        await Wait.UntilAsync(() => Item(queue, second).Status == QueueItemStatus.Done);
        await queue.WhenIdleAsync();

        Assert.Equal([first, second], _compressionService.EncodedInputs);
    }

    [Fact]
    public async Task StopNow_PutsTheCurrentVideoBackFirstAndStopsTheQueue()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, first, second);
        Assert.True(queue.StopNowCommand.CanExecute(null));
        await queue.StopNowCommand.ExecuteAsync(null);
        await queue.WhenIdleAsync();

        Assert.False(queue.IsRunning);
        Assert.Null(queue.CurrentItem);
        Assert.Equal([first, second], queue.Items.Select(item => item.InputPath));
        Assert.All(queue.Items, item => Assert.Equal(QueueItemStatus.Waiting, item.Status));
        Assert.Empty(_output.FileNames());
        Assert.Equal("Paused · 0 of 2 done", queue.Summary);

        _compressionService.HoldEncodes = false;
        queue.StartCommand.Execute(null);
        await queue.WhenIdleAsync();

        Assert.Equal([first, first, second], _compressionService.EncodedInputs);
        Assert.All(queue.Items, item => Assert.Equal(QueueItemStatus.Done, item.Status));
    }

    [Fact]
    public void StopNow_WithNothingCompressing_IsDisabled()
    {
        var queue = CreateQueue();

        Assert.False(queue.StopNowCommand.CanExecute(null));
    }

    [Fact]
    public async Task Remove_OnTheCurrentVideo_StopsItAndMovesOn()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, first, second);
        var current = Item(queue, first);
        var next = Item(queue, second);
        queue.RemoveCommand.Execute(current);

        await Wait.UntilAsync(() => next.Status == QueueItemStatus.Compressing);
        Assert.Equal([next], queue.Items);
        Assert.True(queue.IsRunning);

        _compressionService.ReleaseEncode();
        await Wait.UntilAsync(() => next.Status == QueueItemStatus.Done);
        await queue.WhenIdleAsync();
        Assert.Equal(["second.mp4"], _output.FileNames());
    }

    [Fact]
    public async Task Remove_OnAWaitingVideo_LeavesTheCurrentOneRunning()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, first, second);
        queue.RemoveCommand.Execute(Item(queue, second));

        Assert.Equal([first], queue.Items.Select(item => item.InputPath));
        Assert.Equal(QueueItemStatus.Compressing, Item(queue, first).Status);

        _compressionService.ReleaseEncode();
        await queue.WhenIdleAsync();
        Assert.Equal([first], _compressionService.EncodedInputs);
    }

    [Fact]
    public async Task AnExplainedFailure_ShowsItsMessageAndTheQueueCarriesOn()
    {
        var broken = _sources.File("broken.mov");
        var fine = _sources.File("fine.mov");
        var queue = CreateQueue();
        _compressionService.FailingInputs.Add(broken);

        AddAndStart(queue, broken, fine);
        await queue.WhenIdleAsync();

        Assert.Equal(QueueItemStatus.Failed, Item(queue, broken).Status);
        Assert.Equal("The file has no video stream.", Item(queue, broken).Details);
        Assert.Equal(QueueItemStatus.Done, Item(queue, fine).Status);
    }

    [Fact]
    public async Task AnyOtherFailure_ShowsAGenericMessage()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _compressionService.EncodeFailure = new InvalidOperationException("ffmpeg version 8.0 Copyright (c) ... raw output");

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        Assert.StartsWith("The video could not be compressed.", Item(queue, clip).Details);
        Assert.DoesNotContain("raw output", Item(queue, clip).Details);
    }

    [Fact]
    public async Task Retry_PutsAFailedVideoAtTheEndToWaitForStart()
    {
        var broken = _sources.File("broken.mov");
        var fine = _sources.File("fine.mov");
        var queue = CreateQueue();
        _compressionService.FailingInputs.Add(broken);

        AddAndStart(queue, broken, fine);
        await queue.WhenIdleAsync();
        _compressionService.FailingInputs.Clear();
        queue.RetryCommand.Execute(Item(queue, broken));

        Assert.Equal([fine, broken], queue.Items.Select(item => item.InputPath));
        Assert.Equal(QueueItemStatus.Waiting, Item(queue, broken).Status);
        Assert.False(queue.IsRunning);
        Assert.Equal("Click Start to compress 1 video · 1 of 2 done", queue.Summary);

        queue.StartCommand.Execute(null);
        await queue.WhenIdleAsync();
        Assert.Equal(QueueItemStatus.Done, Item(queue, broken).Status);
    }

    [Fact]
    public async Task Retry_WhileTheQueueIsRunning_CompressesTheVideoInTurn()
    {
        var broken = _sources.File("broken.mov");
        var fine = _sources.File("fine.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;
        _compressionService.FailingInputs.Add(broken);

        AddAndStart(queue, broken, fine);
        _compressionService.ReleaseEncode();
        await Wait.UntilAsync(() => Item(queue, fine).Status == QueueItemStatus.Compressing);
        _compressionService.FailingInputs.Clear();
        queue.RetryCommand.Execute(Item(queue, broken));

        _compressionService.ReleaseEncode();
        _compressionService.ReleaseEncode();
        await Wait.UntilAsync(() => Item(queue, broken).Status == QueueItemStatus.Done);
        await queue.WhenIdleAsync();

        Assert.Equal([broken, fine, broken], _compressionService.EncodedInputs);
    }

    [Fact]
    public async Task ClearFinished_RemovesDoneAndFailedVideosOnly()
    {
        var broken = _sources.File("broken.mov");
        var fine = _sources.File("fine.mov");
        var later = _sources.File("later.mov");
        var queue = CreateQueue();
        _compressionService.FailingInputs.Add(broken);

        AddAndStart(queue, broken, fine);
        await queue.WhenIdleAsync();
        queue.AddVideos([later]);
        queue.ClearFinishedCommand.Execute(null);

        Assert.Equal([later], queue.Items.Select(item => item.InputPath));
        Assert.Equal(["fine.mp4"], _output.FileNames());
        Assert.False(queue.ClearFinishedCommand.CanExecute(null));
    }

    [Fact]
    public async Task CloseWarning_IsNullWithNothingLeftToDo()
    {
        var queue = CreateQueue();
        Assert.Null(queue.CloseWarning);

        AddAndStart(queue, _sources.File("clip.mov"));
        await queue.WhenIdleAsync();
        Assert.Null(queue.CloseWarning);
    }

    [Fact]
    public void CloseWarning_WithVideosWaiting_SaysHowMany()
    {
        var queue = CreateQueue();

        queue.AddVideos([_sources.File("first.mov"), _sources.File("second.mov")]);

        Assert.Equal("2 videos are still waiting. Closing the app empties the queue.", queue.CloseWarning);
    }

    [Fact]
    public async Task CloseWarning_WhileCompressing_NamesTheVideo()
    {
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, _sources.File("first.mov"), _sources.File("second.mov"));

        Assert.Equal(
            "first.mov is still being compressed, and 1 video is waiting. " +
            "Closing the app stops the compression and empties the queue.",
            queue.CloseWarning);

        await queue.StopAsync();
    }

    [Fact]
    public async Task StopAsync_CompletesOnceTheUnfinishedOutputIsGone()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, clip);
        Assert.Single(_output.FileNames());
        await queue.StopAsync();

        Assert.Empty(_output.FileNames());
        Assert.False(queue.IsCompressing);
        Assert.Equal(QueueItemStatus.Waiting, Item(queue, clip).Status);
    }

    [Fact]
    public async Task Settings_ChangedBeforeStart_ApplyToTheFirstVideo()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();

        queue.AddVideos([clip]);
        _settings.Update(_settings.Current with { EncoderPreset = "veryfast" });
        queue.StartCommand.Execute(null);
        await queue.WhenIdleAsync();

        Assert.Equal("veryfast", _compressionService.EncodedPlans.Single().Output.EncoderPreset);
    }

    [Fact]
    public async Task Settings_AreReadAsEachVideoStarts()
    {
        var first = _sources.File("first.mov");
        var second = _sources.File("second.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, first, second);
        _settings.Update(_settings.Current with { EncoderPreset = "veryfast", MaxShortSide = 720 });
        _compressionService.ReleaseEncode();
        _compressionService.ReleaseEncode();
        await Wait.UntilAsync(() => _compressionService.EncodedPlans.Count == 2);
        await queue.WhenIdleAsync();

        var plans = _compressionService.EncodedPlans;
        Assert.Equal(("slow", 1080), (plans[0].Output.EncoderPreset, plans[0].Output.Height));
        Assert.Equal(("veryfast", 720), (plans[1].Output.EncoderPreset, plans[1].Output.Height));
    }

    [Fact]
    public async Task Settings_ChangedWhileTheStartedVideoWaitsForItsProbe_DontApplyToIt()
    {
        using var otherFolder = new TempFolder();
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _compressionService.HoldProbes = true;

        AddAndStart(queue, clip);
        _settings.Update(_settings.Current with { EncoderPreset = "veryfast", OutputFolder = otherFolder.Path });
        _compressionService.ReleaseProbe();
        await Wait.UntilAsync(() => Item(queue, clip).Status == QueueItemStatus.Done);
        await queue.WhenIdleAsync();

        Assert.Equal("slow", _compressionService.EncodedPlans.Single().Output.EncoderPreset);
        Assert.Equal(["clip.mp4"], _output.FileNames());
    }

    [Fact]
    public async Task TheOutputFolder_IsReadAsEachVideoStarts()
    {
        using var otherFolder = new TempFolder();
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, _sources.File("first.mov"), _sources.File("second.mov"));
        _settings.Update(_settings.Current with { OutputFolder = otherFolder.Path });
        _compressionService.ReleaseEncode();
        _compressionService.ReleaseEncode();
        await Wait.UntilAsync(() => queue.Items.All(item => item.Status == QueueItemStatus.Done));
        await queue.WhenIdleAsync();

        Assert.Equal(["first.mp4"], _output.FileNames());
        Assert.Equal(["second.mp4"], otherFolder.FileNames());
    }

    [Fact]
    public async Task AnOutputFolderThatCantBeCreated_FailsTheVideoWithTheReason()
    {
        var clip = _sources.File("clip.mov");
        var folder = Path.Combine(_output.File("blocker"), "Output");
        var queue = CreateQueue();
        _settings.Update(_settings.Current with { OutputFolder = folder });

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        Assert.Equal(QueueItemStatus.Failed, Item(queue, clip).Status);
        Assert.StartsWith($"The output folder {folder} couldn't be created.", Item(queue, clip).Details);
    }

    [Fact]
    public async Task ShowInFolder_ShowsTheCompressedVideo()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();
        var item = Item(queue, clip);
        await queue.ShowInFolderCommand.ExecuteAsync(item);

        var outputPath = Path.Combine(_output.Path, "clip.mp4");
        Assert.Equal(outputPath, item.OutputPath);
        Assert.Equal([outputPath], _fileManager.ShownFiles);
        Assert.Null(queue.Notice);
    }

    [Fact]
    public async Task ShowInFolder_AfterTheVideoWasMoved_SaysSo()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();
        var item = Item(queue, clip);
        File.Delete(item.OutputPath!);
        await queue.ShowInFolderCommand.ExecuteAsync(item);

        Assert.Empty(_fileManager.ShownFiles);
        Assert.Equal(
            $"clip.mp4 is no longer in {_output.Path}. It may have been moved, renamed or deleted.", queue.Notice);
    }

    [Fact]
    public async Task ShowInFolder_WhenTheFileManagerCantOpen_SaysSo()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _fileManager.Fails = true;

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();
        await queue.ShowInFolderCommand.ExecuteAsync(Item(queue, clip));

        Assert.Equal("The folder holding clip.mp4 couldn't be opened.", queue.Notice);
    }

    [Fact]
    public async Task AFileSizeTooSmallForTheVideo_FailsItWithTheReason()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _settings.Update(_settings.Current with { Method = CompressionMethod.FileSize, TargetSizeMb = 0.1m });

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        Assert.Equal(QueueItemStatus.Failed, Item(queue, clip).Status);
        Assert.Contains("too small", Item(queue, clip).Details);
    }

    [Fact]
    public void AddVideos_ShowsEachVideosDetailsOnceProbed()
    {
        var clip = _sources.File("clip.mov", new string('x', 2048));
        var queue = CreateQueue();

        queue.AddVideos([clip]);

        Assert.Equal("1920×1080 · 0:10 · 30 fps · 2.0 KB", Item(queue, clip).SourceDetails);
        Assert.Equal(QueueItemStatus.Waiting, Item(queue, clip).Status);
    }

    [Fact]
    public void AddVideos_AFileFfprobeCantRead_IsMarkedFailedStraightAway()
    {
        var broken = _sources.File("broken.mp4", "not a video");
        var fine = _sources.File("fine.mp4");
        var queue = CreateQueue();
        _compressionService.FailingProbes.Add(broken);

        queue.AddVideos([broken, fine]);

        Assert.Equal(QueueItemStatus.Failed, Item(queue, broken).Status);
        Assert.Equal(FakeCompressionService.UnreadableMessage, Item(queue, broken).Details);
        Assert.Null(Item(queue, broken).SourceDetails);
        Assert.Equal(QueueItemStatus.Waiting, Item(queue, fine).Status);
        Assert.Equal("Click Start to compress 1 video · 0 of 2 done · 1 failed", queue.Summary);
    }

    [Fact]
    public async Task Compressing_UsesTheProbeFromWhenTheVideoWasAdded()
    {
        var queue = CreateQueue();

        AddAndStart(queue, _sources.File("first.mov"), _sources.File("second.mov"));
        await queue.WhenIdleAsync();

        Assert.Equal(2, _compressionService.ProbeCount);
    }

    [Fact]
    public async Task AVideoWhoseTurnComesBeforeItsProbeFinishes_WaitsForIt()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _compressionService.HoldProbes = true;

        AddAndStart(queue, clip);

        Assert.Equal(QueueItemStatus.Compressing, Item(queue, clip).Status);
        Assert.Empty(_compressionService.EncodedInputs);

        _compressionService.ReleaseProbe();
        await Wait.UntilAsync(() => Item(queue, clip).Status == QueueItemStatus.Done);
        await queue.WhenIdleAsync();
        Assert.Equal(1, _compressionService.ProbeCount);
    }

    [Fact]
    public async Task AProbeThatFailsOnceTheVideosTurnHasCome_FailsTheVideo()
    {
        var broken = _sources.File("broken.mp4");
        var queue = CreateQueue();
        _compressionService.HoldProbes = true;
        _compressionService.FailingProbes.Add(broken);

        AddAndStart(queue, broken);
        _compressionService.ReleaseProbe();

        await Wait.UntilAsync(() => Item(queue, broken).Status == QueueItemStatus.Failed);
        await queue.WhenIdleAsync();
        Assert.Equal(FakeCompressionService.UnreadableMessage, Item(queue, broken).Details);
        Assert.Empty(_compressionService.EncodedInputs);
    }

    [Fact]
    public async Task StopNow_WhileTheVideoWaitsForItsProbe_StopsStraightAway()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _compressionService.HoldProbes = true;

        AddAndStart(queue, clip);
        await queue.StopAsync();

        Assert.Equal(QueueItemStatus.Waiting, Item(queue, clip).Status);
        Assert.Null(queue.CurrentItem);
        Assert.Empty(_compressionService.EncodedInputs);
    }

    [Fact]
    public async Task Retry_OnAVideoThatCouldntBeRead_ProbesItAgain()
    {
        var clip = _sources.File("clip.mp4");
        var queue = CreateQueue();
        _compressionService.FailingProbes.Add(clip);

        queue.AddVideos([clip]);
        Assert.Equal(QueueItemStatus.Failed, Item(queue, clip).Status);

        _compressionService.FailingProbes.Clear();
        queue.RetryCommand.Execute(Item(queue, clip));
        queue.StartCommand.Execute(null);
        await queue.WhenIdleAsync();

        Assert.Equal(QueueItemStatus.Done, Item(queue, clip).Status);
        Assert.Equal(2, _compressionService.ProbeCount);
        Assert.NotNull(Item(queue, clip).SourceDetails);
    }

    [Fact]
    public async Task Progress_ReachesTheVideoBeingCompressed()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;
        _compressionService.ProgressReports.Add(
            EncodeProgress.At(TimeSpan.FromSeconds(5), 10, EncodePass.Second, attempt: 1));

        AddAndStart(queue, clip);
        var item = Item(queue, clip);

        await Wait.UntilAsync(() => item.IsProgressKnown);
        Assert.Equal(70, item.ProgressPercent, precision: 6);
        Assert.Equal("Second pass · 70%", item.StatusText);

        _compressionService.ReleaseEncode();
        await queue.WhenIdleAsync();
        Assert.False(item.IsProgressKnown);
        Assert.Null(item.Phase);
    }

    [Fact]
    public async Task ADoneVideo_ShowsHowMuchSmallerItCameOut()
    {
        var clip = _sources.File("clip.mov", new string('x', 2048));
        var queue = CreateQueue();

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        Assert.Equal("2.0 KB → 7 bytes, 99% smaller", Item(queue, clip).SizeChange);
    }

    [Fact]
    public async Task ADoneVideo_ThatCameOutLarger_SaysSo()
    {
        var clip = _sources.File("clip.mov", "tiny");
        var queue = CreateQueue();

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        Assert.Equal("4 bytes → 7 bytes, 75% larger than the original", Item(queue, clip).SizeChange);
    }

    [Fact]
    public async Task ADoneVideo_SaysItsOriginalWasRecycled()
    {
        var clip = _sources.File("clip.mov", new string('x', 2048));
        _settings.Update(_settings.Current with { RecycleOriginals = true });
        var queue = CreateQueue();

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        Assert.Equal(
            $"Saved to {Path.Combine(_output.Path, "clip.mp4")}{Environment.NewLine}Moved the original to the Recycle Bin.",
            Item(queue, clip).Details);
        Assert.Equal([clip], _recycleBin.Paths);
    }

    [Fact]
    public async Task ADoneVideo_SaysWhyItsOriginalWasKept()
    {
        var clip = _sources.File("clip.mov", "tiny");
        _settings.Update(_settings.Current with { RecycleOriginals = true });
        var queue = CreateQueue();

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        Assert.Equal(
            $"Saved to {Path.Combine(_output.Path, "clip.mp4")}{Environment.NewLine}" +
            "Kept the original, since the compressed video isn't smaller than it.",
            Item(queue, clip).Details);
        Assert.True(File.Exists(clip));
    }

    [Fact]
    public async Task ACompressedVideo_ShowsTheBitrateItsFileSizeLedTo()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        // 10 MB over the fake source's 10 seconds, less its audio.
        Assert.Equal("≈ 7.4 Mbps (1080p)", Item(queue, clip).EncodeSettings);
    }

    [Fact]
    public async Task ACompressedVideo_ShowsTheBitrateItFinallyUsedAfterARedo()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _compressionService.ResultVideoBitrateBps = 6_100_000;

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        Assert.Equal("≈ 6.1 Mbps (1080p)", Item(queue, clip).EncodeSettings);
    }

    [Fact]
    public async Task AVideoBeingCompressed_ShowsItsEncodeSettings()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _settings.Update(_settings.Current with { Method = CompressionMethod.Quality, MaxShortSide = 720 });
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, clip);

        // Balanced is CRF 23 at 1080p, one lower at 720p.
        Assert.Equal("CRF 22 (720p)", Item(queue, clip).EncodeSettings);
        _compressionService.ReleaseEncode();
        await queue.WhenIdleAsync();
        Assert.Equal("CRF 22 (720p)", Item(queue, clip).EncodeSettings);
    }

    [Fact]
    public async Task ACustomCrf_IsEncodedAsSetAndShown()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _settings.Update(_settings.Current with
        {
            Method = CompressionMethod.Quality, Quality = CompressionSettings.CustomQuality, CustomCrf = 30, MaxShortSide = 720,
        });

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();

        var mode = Assert.IsType<ConstantQualityEncode>(Assert.Single(_compressionService.EncodedPlans).Mode);
        Assert.Equal(30, mode.Crf);
        Assert.Null(mode.MaxRateBps);
        Assert.Equal("CRF 30 (720p)", Item(queue, clip).EncodeSettings);
    }

    [Fact]
    public void AWaitingVideo_ShowsItsEncodeSettingsAndEstimateOnceProbed()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();

        queue.AddVideos([clip]);

        Assert.Equal("≈ 7.4 Mbps (1080p) · Under 10.0 MB", Item(queue, clip).PlanDetails);
        Assert.Null(Item(queue, clip).PlanProblem);
        Assert.Empty(_compressionService.EncodedInputs);
    }

    [Fact]
    public void AWaitingVideo_IsPlannedAgainWhenTheSettingsChange()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        queue.AddVideos([clip]);

        _settings.Update(_settings.Current with { Method = CompressionMethod.Quality });
        Assert.Equal("CRF 23 (1080p) · At most 9.7 MB", Item(queue, clip).PlanDetails);

        _settings.Update(_settings.Current with { Quality = CompressionSettings.CustomQuality, CustomCrf = 28 });
        Assert.Equal("CRF 28 (1080p)", Item(queue, clip).PlanDetails);

        _settings.Update(_settings.Current with { Method = CompressionMethod.FileSize, TargetSizeMb = 50 });
        Assert.Equal("≈ 8.0 Mbps (1080p) · About 9.7 MB", Item(queue, clip).PlanDetails);
    }

    [Fact]
    public void AFileSizeTooSmall_IsShownBeforeStartAndClearedOnceItFits()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        queue.AddVideos([clip]);

        _settings.Update(_settings.Current with { TargetSizeMb = 0.1m });

        Assert.Contains("too small", Item(queue, clip).PlanProblem);
        Assert.Null(Item(queue, clip).PlanDetails);
        Assert.Equal(QueueItemStatus.Waiting, Item(queue, clip).Status);

        _settings.Update(_settings.Current with { TargetSizeMb = 5 });

        Assert.Null(Item(queue, clip).PlanProblem);
        Assert.Equal("Under 5.0 MB", Item(queue, clip).Estimate);
    }

    [Fact]
    public async Task ADoneVideo_DropsItsEstimateAndIsntPlannedAgain()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();

        AddAndStart(queue, clip);
        await queue.WhenIdleAsync();
        _settings.Update(_settings.Current with { Method = CompressionMethod.Quality });

        Assert.Null(Item(queue, clip).Estimate);
        Assert.Equal("≈ 7.4 Mbps (1080p)", Item(queue, clip).PlanDetails);
    }

    [Fact]
    public async Task AVideoBeingCompressed_KeepsThePlanItStartedWith()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;

        AddAndStart(queue, clip);
        _settings.Update(_settings.Current with { Method = CompressionMethod.Quality });

        Assert.Equal("≈ 7.4 Mbps (1080p) · Under 10.0 MB", Item(queue, clip).PlanDetails);
        _compressionService.ReleaseEncode();
        await queue.WhenIdleAsync();
    }

    [Fact]
    public async Task AStoppedVideo_IsPlannedWithTheSettingsAsTheyAreNow()
    {
        var clip = _sources.File("clip.mov");
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;
        AddAndStart(queue, clip);
        _settings.Update(_settings.Current with { Method = CompressionMethod.Quality });

        await queue.StopAsync();

        Assert.Equal(QueueItemStatus.Waiting, Item(queue, clip).Status);
        Assert.Equal("CRF 23 (1080p) · At most 9.7 MB", Item(queue, clip).PlanDetails);
    }

    [Fact]
    public void RemoveSelected_RemovesTheSelectedVideoAndSelectsTheOneInItsPlace()
    {
        var (first, second, third) = (_sources.File("a.mov"), _sources.File("b.mov"), _sources.File("c.mov"));
        var queue = CreateQueue();
        queue.AddVideos([first, second, third]);
        Assert.False(queue.RemoveSelectedCommand.CanExecute(null));

        queue.SelectedItem = Item(queue, second);
        Assert.True(queue.RemoveSelectedCommand.CanExecute(null));
        queue.RemoveSelectedCommand.Execute(null);

        Assert.Equal([first, third], queue.Items.Select(item => item.InputPath));
        Assert.Equal(Item(queue, third), queue.SelectedItem);
    }

    [Fact]
    public void RemovingTheLastVideo_SelectsTheNewLastOne_AndAnEmptyQueueSelectsNothing()
    {
        var (first, second) = (_sources.File("a.mov"), _sources.File("b.mov"));
        var queue = CreateQueue();
        queue.AddVideos([first, second]);

        queue.SelectedItem = Item(queue, second);
        queue.RemoveSelectedCommand.Execute(null);
        Assert.Equal(Item(queue, first), queue.SelectedItem);

        queue.RemoveSelectedCommand.Execute(null);
        Assert.Null(queue.SelectedItem);
        Assert.False(queue.RemoveSelectedCommand.CanExecute(null));
    }

    [Fact]
    public void RemovingAnotherVideo_KeepsTheSelection()
    {
        var (first, second) = (_sources.File("a.mov"), _sources.File("b.mov"));
        var queue = CreateQueue();
        queue.AddVideos([first, second]);
        queue.SelectedItem = Item(queue, second);

        queue.RemoveCommand.Execute(Item(queue, first));

        Assert.Equal(Item(queue, second), queue.SelectedItem);
    }

    [Fact]
    public async Task RemovingTheSelectedVideoWhileItsCompressed_SelectsTheNextOnceItsStopped()
    {
        var (first, second) = (_sources.File("a.mov"), _sources.File("b.mov"));
        var queue = CreateQueue();
        _compressionService.HoldEncodes = true;
        AddAndStart(queue, first, second);
        queue.SelectedItem = Item(queue, first);

        queue.RemoveSelectedCommand.Execute(null);
        await Wait.UntilAsync(() => queue.Items.Count == 1);

        Assert.Equal(Item(queue, second), queue.SelectedItem);
        await queue.StopAsync();
    }

    [Fact]
    public async Task ClearFinished_WithAFinishedVideoSelected_SelectsOneThatsLeft()
    {
        var (first, second) = (_sources.File("a.mov"), _sources.File("b.mov"));
        var queue = CreateQueue();
        AddAndStart(queue, first);
        await queue.WhenIdleAsync();
        queue.AddVideos([second]);
        queue.SelectedItem = Item(queue, first);

        queue.ClearFinishedCommand.Execute(null);

        Assert.Equal(Item(queue, second), queue.SelectedItem);
    }
}
