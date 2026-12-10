using Dvc.Desktop.Services;
using Dvc.Desktop.ViewModels;

namespace Dvc.Desktop.Tests;

public class SettingsViewModelTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeFolderPicker _folderPicker = new();
    private readonly FakeFileManager _fileManager = new();

    public void Dispose() => _folder.Dispose();

    private SettingsViewModel CreateViewModel(SettingsStore store) => new(store, _folderPicker, _fileManager);

    [Fact]
    public void OffersEachChoiceWithReadableLabels()
    {
        var viewModel = CreateViewModel(TestSettings.Store(_folder));

        Assert.Equal(
            ["Smaller size · CRF 26 at 1080p", "Balanced · CRF 23 at 1080p", "Higher quality · CRF 20 at 1080p", "Custom CRF"],
            viewModel.QualityOptions.Select(option => option.Label));
        Assert.Equal(
            ["Original", "4K", "1440p", "1080p", "720p", "480p", "360p"],
            viewModel.ResolutionOptions.Select(option => option.Label));
        Assert.Equal(
            ["Original", "60 fps", "30 fps", "24 fps"],
            viewModel.FramerateOptions.Select(option => option.Label));
        Assert.Equal("ultrafast", viewModel.PresetOptions[0].Label);
    }

    [Fact]
    public void DescribesEachTierPresetAndOriginal_ButNotThePlainCaps()
    {
        var viewModel = CreateViewModel(TestSettings.Store(_folder));

        Assert.All(viewModel.QualityOptions, option => Assert.False(string.IsNullOrEmpty(option.Description)));
        Assert.All(viewModel.PresetOptions, option => Assert.False(string.IsNullOrEmpty(option.Description)));
        Assert.Equal("Looks like the source at normal viewing. Recommended.",
            viewModel.QualityOptions.Single(option => option.Value == "Balanced").Description);
        Assert.Equal("Slower, smaller files. Recommended.",
            viewModel.PresetOptions.Single(option => option.Value == "slow").Description);
        Assert.Equal("Keeps each video's own resolution.", viewModel.ResolutionOptions[0].Description);
        Assert.Equal("Keeps each video's own framerate.", viewModel.FramerateOptions[0].Description);
        Assert.All(viewModel.ResolutionOptions.Skip(1), option => Assert.Null(option.Description));
        Assert.All(viewModel.FramerateOptions.Skip(1), option => Assert.Null(option.Description));
    }

    [Fact]
    public void ACap_IsMarkedAsALimit_AndOriginalIsNot()
    {
        var viewModel = CreateViewModel(TestSettings.Store(_folder));

        Assert.True(viewModel.IsResolutionLimited);
        Assert.True(viewModel.IsFramerateLimited);

        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        viewModel.SelectedResolution = viewModel.ResolutionOptions[0];
        viewModel.SelectedFramerate = viewModel.FramerateOptions[0];

        Assert.False(viewModel.IsResolutionLimited);
        Assert.False(viewModel.IsFramerateLimited);
        Assert.Contains(nameof(SettingsViewModel.IsResolutionLimited), changed);
        Assert.Contains(nameof(SettingsViewModel.IsFramerateLimited), changed);
    }

    [Fact]
    public void ShowsTheSavedSettings()
    {
        var store = TestSettings.Store(_folder);
        store.Update(new CompressionSettings
        {
            Quality = "SmallerSize",
            MaxShortSide = null,
            MaxFps = 24,
            EncoderPreset = "medium",
            Method = CompressionMethod.Quality,
            TargetSizeMb = 50,
            OutputFolder = _folder.Path,
            RecycleOriginals = true,
        });

        var viewModel = CreateViewModel(store);

        Assert.Equal("SmallerSize", viewModel.SelectedQuality?.Value);
        Assert.Equal("Original", viewModel.SelectedResolution?.Label);
        Assert.Equal(24, viewModel.SelectedFramerate?.Value);
        Assert.Equal("medium", viewModel.SelectedPreset?.Value);
        Assert.Equal(CompressionMethod.Quality, viewModel.Method);
        Assert.True(viewModel.IsQualityMethod);
        Assert.False(viewModel.IsFileSizeMethod);
        Assert.Equal(50, viewModel.TargetSizeMb);
        Assert.Equal(_folder.Path, viewModel.OutputFolder);
        Assert.True(viewModel.RecycleOriginals);
    }

    [Fact]
    public void ChangingAChoice_SavesItStraightAway()
    {
        var store = TestSettings.Store(_folder);
        var viewModel = CreateViewModel(store);

        viewModel.SelectedQuality = viewModel.QualityOptions.Single(option => option.Value == "HigherQuality");
        viewModel.SelectedResolution = viewModel.ResolutionOptions.Single(option => option.Value == 720);
        viewModel.SelectedFramerate = viewModel.FramerateOptions.Single(option => option.Value is null);
        viewModel.SelectedPreset = viewModel.PresetOptions.Single(option => option.Value == "fast");
        viewModel.RecycleOriginals = true;

        var expected = new CompressionSettings
        {
            Method = CompressionMethod.FileSize,
            Quality = "HigherQuality",
            MaxShortSide = 720,
            MaxFps = null,
            EncoderPreset = "fast",
            RecycleOriginals = true,
        };
        Assert.Equal(expected, store.Current);
        Assert.Equal(expected, TestSettings.Store(_folder).Current);
    }

    [Fact]
    public void ByDefault_AimsForAFileSizeAndShowsOnlyThatMethodsSetting()
    {
        var viewModel = CreateViewModel(TestSettings.Store(_folder));

        Assert.Equal(CompressionMethod.FileSize, viewModel.Method);
        Assert.True(viewModel.IsFileSizeMethod);
        Assert.False(viewModel.IsQualityMethod);
        Assert.Equal(10, viewModel.TargetSizeMb);
    }

    [Fact]
    public void SwitchingToQuality_SavesTheMethodAndShowsOnlyTheQualitySetting()
    {
        var store = TestSettings.Store(_folder);
        var viewModel = CreateViewModel(store);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        viewModel.IsQualityMethod = true;

        Assert.False(viewModel.IsFileSizeMethod);
        Assert.True(viewModel.IsQualityMethod);
        Assert.Contains(nameof(SettingsViewModel.IsFileSizeMethod), changed);
        Assert.Contains(nameof(SettingsViewModel.IsQualityMethod), changed);
        Assert.Equal(CompressionMethod.Quality, store.Current.Method);
        Assert.Null(store.Current.CreateRequest("clip.mov").TargetSizeBytes);
    }

    [Fact]
    public void UnpickingAMethod_KeepsIt()
    {
        var store = TestSettings.Store(_folder);
        var viewModel = CreateViewModel(store);

        // What an option button reports for the one being switched away from.
        viewModel.IsFileSizeMethod = false;

        Assert.Equal(CompressionMethod.FileSize, store.Current.Method);
    }

    [Fact]
    public void EachMethodsSetting_SurvivesSwitchingBackAndForthAndRestarting()
    {
        var store = TestSettings.Store(_folder);
        var viewModel = CreateViewModel(store);

        viewModel.TargetSizeMb = 9.5m;
        viewModel.IsQualityMethod = true;
        viewModel.SelectedQuality = viewModel.QualityOptions.Single(option => option.Value == "SmallerSize");
        viewModel.IsFileSizeMethod = true;

        var reopened = CreateViewModel(TestSettings.Store(_folder));
        Assert.Equal(9.5m, reopened.TargetSizeMb);
        Assert.Equal("SmallerSize", reopened.SelectedQuality?.Value);
        Assert.True(reopened.IsFileSizeMethod);

        reopened.IsQualityMethod = true;
        Assert.Equal("SmallerSize", TestSettings.Store(_folder).Current.Quality);
        Assert.Equal(9.5m, TestSettings.Store(_folder).Current.TargetSizeMb);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void AnEmptyOrInvalidFileSize_KeepsTheLastValidOne(int? size)
    {
        var store = TestSettings.Store(_folder);
        var viewModel = CreateViewModel(store);
        viewModel.TargetSizeMb = 40;

        viewModel.TargetSizeMb = size;

        Assert.Equal(40, store.Current.TargetSizeMb);
    }

    [Fact]
    public void ResetToDefaults_RestoresAndSavesTheDefaults()
    {
        var store = TestSettings.Store(_folder);
        var viewModel = CreateViewModel(store);
        Assert.False(viewModel.ResetToDefaultsCommand.CanExecute(null));

        viewModel.SelectedPreset = viewModel.PresetOptions.Single(option => option.Value == "ultrafast");
        viewModel.IsQualityMethod = true;
        viewModel.RecycleOriginals = true;
        Assert.True(viewModel.ResetToDefaultsCommand.CanExecute(null));

        viewModel.ResetToDefaultsCommand.Execute(null);

        Assert.Equal(CompressionSettings.Default, store.Current);
        Assert.Equal(CompressionSettings.Default, TestSettings.Store(_folder).Current);
        Assert.Equal("slow", viewModel.SelectedPreset?.Value);
        Assert.True(viewModel.IsFileSizeMethod);
        Assert.False(viewModel.RecycleOriginals);
        Assert.False(viewModel.ResetToDefaultsCommand.CanExecute(null));
    }

    [Fact]
    public void ResetToDefaults_AlsoGoesBackToTheDefaultOutputFolder()
    {
        var store = TestSettings.Store(_folder);
        store.Update(TestSettings.SavingTo(_folder.Path));
        var viewModel = CreateViewModel(store);

        viewModel.ResetToDefaultsCommand.Execute(null);

        Assert.Null(store.Current.OutputFolder);
        Assert.Equal(CompressionSettings.DefaultOutputFolder, viewModel.OutputFolder);
    }

    [Fact]
    public void TheOutputFolder_StartsAtTheDefault()
    {
        var viewModel = CreateViewModel(TestSettings.Store(_folder));

        Assert.Equal(CompressionSettings.DefaultOutputFolder, viewModel.OutputFolder);
        Assert.False(viewModel.ResetOutputFolderCommand.CanExecute(null));
    }

    [Fact]
    public async Task ChangeOutputFolder_SavesTheChosenFolder()
    {
        var store = TestSettings.Store(_folder);
        var viewModel = CreateViewModel(store);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var chosen = Path.Combine(_folder.Path, "Compressed");
        _folderPicker.Folder = chosen;

        await viewModel.ChangeOutputFolderCommand.ExecuteAsync(null);

        Assert.Equal(CompressionSettings.DefaultOutputFolder, _folderPicker.StartFolder);
        Assert.Equal(chosen, store.Current.OutputFolder);
        Assert.Equal(chosen, TestSettings.Store(_folder).Current.OutputFolder);
        Assert.Equal(chosen, viewModel.OutputFolder);
        Assert.Contains(nameof(SettingsViewModel.OutputFolder), changed);
        Assert.True(viewModel.ResetOutputFolderCommand.CanExecute(null));
        Assert.True(viewModel.ResetToDefaultsCommand.CanExecute(null));
    }

    [Fact]
    public async Task ChangeOutputFolder_WhenCancelled_KeepsTheFolder()
    {
        var store = TestSettings.Store(_folder);
        store.Update(TestSettings.SavingTo(_folder.Path));
        var viewModel = CreateViewModel(store);

        await viewModel.ChangeOutputFolderCommand.ExecuteAsync(null);

        Assert.Equal(_folder.Path, store.Current.OutputFolder);
        Assert.Equal(_folder.Path, _folderPicker.StartFolder);
    }

    [Fact]
    public async Task ChangeOutputFolder_ToTheDefaultFolder_StoresItAsTheDefault()
    {
        var store = TestSettings.Store(_folder);
        store.Update(TestSettings.SavingTo(_folder.Path));
        var viewModel = CreateViewModel(store);
        _folderPicker.Folder = CompressionSettings.DefaultOutputFolder + Path.DirectorySeparatorChar;

        await viewModel.ChangeOutputFolderCommand.ExecuteAsync(null);

        Assert.Null(store.Current.OutputFolder);
        Assert.False(viewModel.ResetOutputFolderCommand.CanExecute(null));
    }

    [Fact]
    public void ResetOutputFolder_GoesBackToTheDefaultAndKeepsTheOtherSettings()
    {
        var store = TestSettings.Store(_folder);
        store.Update(TestSettings.SavingTo(_folder.Path) with { EncoderPreset = "fast" });
        var viewModel = CreateViewModel(store);

        viewModel.ResetOutputFolderCommand.Execute(null);

        Assert.Equal(CompressionSettings.Default with { EncoderPreset = "fast" }, store.Current);
        Assert.Equal(CompressionSettings.DefaultOutputFolder, viewModel.OutputFolder);
        Assert.False(viewModel.ResetOutputFolderCommand.CanExecute(null));
    }

    [Fact]
    public async Task OpenOutputFolder_CreatesTheFolderIfNeededAndOpensIt()
    {
        var folder = Path.Combine(_folder.Path, "Not yet created");
        var store = TestSettings.Store(_folder);
        store.Update(TestSettings.SavingTo(folder));
        var viewModel = CreateViewModel(store);

        await viewModel.OpenOutputFolderCommand.ExecuteAsync(null);

        Assert.True(Directory.Exists(folder));
        Assert.Equal([folder], _fileManager.OpenedFolders);
        Assert.Null(viewModel.OutputFolderMessage);
    }

    [Fact]
    public async Task OpenOutputFolder_ThatCantBeCreated_SaysSo()
    {
        var folder = Path.Combine(_folder.File("blocker"), "Output");
        var store = TestSettings.Store(_folder);
        store.Update(TestSettings.SavingTo(folder));
        var viewModel = CreateViewModel(store);

        await viewModel.OpenOutputFolderCommand.ExecuteAsync(null);

        Assert.Empty(_fileManager.OpenedFolders);
        Assert.Equal(
            "The folder doesn't exist and couldn't be created. Check that its drive is connected.",
            viewModel.OutputFolderMessage);

        // Choosing another folder clears the message.
        _folderPicker.Folder = _folder.Path;
        await viewModel.ChangeOutputFolderCommand.ExecuteAsync(null);
        Assert.Null(viewModel.OutputFolderMessage);
    }

    [Fact]
    public async Task OpenOutputFolder_WhenTheFileManagerCantOpen_SaysSo()
    {
        var store = TestSettings.Store(_folder);
        store.Update(TestSettings.SavingTo(_folder.Path));
        var viewModel = CreateViewModel(store);
        _fileManager.Fails = true;

        await viewModel.OpenOutputFolderCommand.ExecuteAsync(null);

        Assert.Equal("The folder couldn't be opened.", viewModel.OutputFolderMessage);
    }

    [Fact]
    public void PickingCustom_ShowsTheCrfBoxAndSavesTheCrf()
    {
        var store = TestSettings.Store(_folder);
        var viewModel = CreateViewModel(store);
        viewModel.IsQualityMethod = true;
        Assert.False(viewModel.IsCustomQuality);
        Assert.Equal(23, viewModel.CustomCrf);

        viewModel.SelectedQuality = viewModel.QualityOptions.Single(option => option.Value == CompressionSettings.CustomQuality);
        viewModel.CustomCrf = 30;

        Assert.True(viewModel.IsCustomQuality);
        Assert.Equal(CompressionSettings.CustomQuality, store.Current.Quality);
        Assert.Equal(30, store.Current.CustomCrf);
        Assert.Equal(30, store.Current.CreateRequest("clip.mov").Crf);

        var reopened = CreateViewModel(TestSettings.Store(_folder));
        Assert.True(reopened.IsCustomQuality);
        Assert.Equal(30, reopened.CustomCrf);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1.0)]
    [InlineData(52.0)]
    [InlineData(22.5)]
    public void AnEmptyOrInvalidCrf_KeepsTheLastValidOne(double? crf)
    {
        var store = TestSettings.Store(_folder);
        var viewModel = CreateViewModel(store);
        viewModel.CustomCrf = 18;

        viewModel.CustomCrf = (decimal?)crf;

        Assert.Equal(18, store.Current.CustomCrf);
    }
}
