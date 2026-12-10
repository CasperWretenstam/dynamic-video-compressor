using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dvc.Core.Definitions;
using Dvc.Desktop.Services;

namespace Dvc.Desktop.ViewModels;

/// <summary>
/// One choice in a settings list as a list shows it, whatever the type of
/// the value it sets.
/// </summary>
public interface ISettingOption
{
    /// <summary>The choice's name as shown in the list.</summary>
    string Label { get; }

    /// <summary>
    /// What picking the choice does, in a sentence or two, shown as its
    /// tooltip. Null when the label says it all.
    /// </summary>
    string? Description { get; }

    /// <summary>
    /// The choice's name as the closed list shows it once picked, which can
    /// say more than the list's own entry ("Up to 1080p" for "1080p").
    /// </summary>
    string SelectedLabel { get; }
}

/// <summary>One choice in a settings list: the value it sets, and how it's shown.</summary>
/// <param name="Value">The setting's value when this choice is picked.</param>
/// <param name="Label">The choice's name as shown in the list.</param>
/// <param name="Description">What picking this choice does, shown as its tooltip. Null when the label says it all.</param>
/// <param name="PickedLabel">The name the closed list shows once this choice is picked. Null shows the label.</param>
public sealed record SettingOption<T>(T Value, string Label, string? Description = null, string? PickedLabel = null)
    : ISettingOption
{
    /// <summary>
    /// The choice's name as the closed list shows it once picked: the
    /// picked label (<c>PickedLabel</c>), or else the label.
    /// </summary>
    public string SelectedLabel => PickedLabel ?? Label;

    /// <summary>The label, which a list shows when it has no template for the choice.</summary>
    public override string ToString() => Label;
}

/// <summary>
/// The settings panel: the choices on offer for each compression setting,
/// the ones picked, the output folder, and saving them to the settings store
/// (<c>SettingsStore</c>) as soon as one changes.
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    // Windows and macOS file systems ignore case by default, so the same
    // folder can come back from the picker under a differently cased path.
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private readonly SettingsStore _store;
    private readonly IFolderPicker _folderPicker;
    private readonly IFileManager _fileManager;

    // Set while the choices are being set from saved settings, so doing
    // that doesn't save them straight back.
    private bool _applying;

    public SettingsViewModel(SettingsStore store, IFolderPicker folderPicker, IFileManager fileManager)
    {
        _store = store;
        _folderPicker = folderPicker;
        _fileManager = fileManager;
        Apply(store.Current);
    }

    // What each tier and preset gives, in a few words for the choice's
    // tooltip. The engine's own descriptions explain more than a tooltip
    // needs, and are used for any tier or preset missing here.
    private static readonly Dictionary<string, string> TierDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        [QualityPreferenceDefinitions.SmallerSize] = "Smallest files. Fine detail softens.",
        [QualityPreferenceDefinitions.Balanced] = "Looks like the source at normal viewing. Recommended.",
        [QualityPreferenceDefinitions.HigherQuality] = "Hard to tell from the source. Larger files.",
    };

    private static readonly Dictionary<string, string> PresetDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ultrafast"] = "Fastest, by far the largest files.",
        ["superfast"] = "Very fast, much larger files.",
        ["veryfast"] = "Fast, large files.",
        ["faster"] = "Quicker than medium, larger files.",
        ["fast"] = "A little quicker than medium, a little larger files.",
        ["medium"] = "The middle ground between speed and size.",
        ["slow"] = "Slower, smaller files. Recommended.",
        ["slower"] = "Much slower, a little smaller.",
        ["veryslow"] = "Very slow, slightly smaller.",
        ["placebo"] = "Extremely slow, almost no gain.",
    };

    /// <summary>
    /// The quality tiers, each labelled with its CRF at 1080p ("Balanced ·
    /// CRF 23 at 1080p") and described, then Custom, for a CRF the user
    /// picks (<c>CustomCrf</c>).
    /// </summary>
    public IReadOnlyList<SettingOption<string>> QualityOptions { get; } =
    [
        .. QualityPreferenceDefinitions.Tiers.Select(tier =>
            new SettingOption<string>(
                tier.Key,
                $"{SplitWords(tier.Key)} · CRF {tier.Value.Crf} at 1080p",
                TierDescriptions.GetValueOrDefault(tier.Key, tier.Value.Description))),
        new(CompressionSettings.CustomQuality, "Custom CRF", "Pick the quality number yourself."),
    ];

    /// <summary>
    /// The source's own resolution, then each cap on offer, largest first.
    /// A cap is listed as the resolution alone ("1080p") and shown as a
    /// limit once picked ("Up to 1080p").
    /// </summary>
    public IReadOnlyList<SettingOption<int?>> ResolutionOptions { get; } =
    [
        new(null, "Original", "Keeps each video's own resolution."),
        .. CompressionSettings.ShortSideCaps.Select(shortSide =>
            new SettingOption<int?>(
                shortSide, ResolutionLabel(shortSide), PickedLabel: $"Up to {ResolutionLabel(shortSide)}")),
    ];

    /// <summary>
    /// The source's own framerate, then each cap on offer, highest first.
    /// A cap is listed as the framerate alone ("30 fps") and shown as a
    /// limit once picked ("Up to 30 fps").
    /// </summary>
    public IReadOnlyList<SettingOption<double?>> FramerateOptions { get; } =
    [
        new(null, "Original", "Keeps each video's own framerate."),
        .. CompressionSettings.FpsCaps.Select(fps =>
            new SettingOption<double?>(
                fps,
                $"{fps.ToString(CultureInfo.InvariantCulture)} fps",
                PickedLabel: $"Up to {fps.ToString(CultureInfo.InvariantCulture)} fps")),
    ];

    /// <summary>The encoder presets, fastest first, each with what it gives.</summary>
    public IReadOnlyList<SettingOption<string>> PresetOptions { get; } =
    [
        .. EncoderPresetDefinitions.Presets.Select(preset =>
            new SettingOption<string>(
                preset.Key, preset.Key, PresetDescriptions.GetValueOrDefault(preset.Key, preset.Value))),
    ];

    /// <summary>
    /// The quality picked, a tier or Custom, used when the method
    /// (<c>Method</c>) is Quality.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomQuality))]
    public partial SettingOption<string>? SelectedQuality { get; set; }

    /// <summary>
    /// Whether the quality picked (<c>SelectedQuality</c>) is Custom, which
    /// shows the CRF box (<c>CustomCrf</c>).
    /// </summary>
    public bool IsCustomQuality => SelectedQuality?.Value == CompressionSettings.CustomQuality;

    /// <summary>
    /// The CRF to encode at with the Custom quality. Null while the box is
    /// empty; the last valid CRF, a whole number from
    /// <c>EncoderPresetDefinitions.MinCrf</c> to
    /// <c>EncoderPresetDefinitions.MaxCrf</c>, stays in effect until a new
    /// one is entered.
    /// </summary>
    [ObservableProperty]
    public partial decimal? CustomCrf { get; set; }

    /// <summary>The resolution cap picked, or the choice to keep the source's resolution.</summary>
    [ObservableProperty]
    public partial SettingOption<int?>? SelectedResolution { get; set; }

    /// <summary>The framerate cap picked, or the choice to keep the source's framerate.</summary>
    [ObservableProperty]
    public partial SettingOption<double?>? SelectedFramerate { get; set; }

    /// <summary>The encoder preset picked.</summary>
    [ObservableProperty]
    public partial SettingOption<string>? SelectedPreset { get; set; }

    /// <summary>
    /// Whether to aim for a file size (<c>TargetSizeMb</c>) or encode at a
    /// quality tier (<c>SelectedQuality</c>). Only that method's settings are
    /// shown; the other's are kept for switching back.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFileSizeMethod), nameof(IsQualityMethod))]
    public partial CompressionMethod Method { get; set; }

    /// <summary>
    /// Whether the method (<c>Method</c>) is File size. Setting it to true
    /// switches to that method; setting it to false does nothing, so a pair
    /// of option buttons can bind to this and <c>IsQualityMethod</c>.
    /// </summary>
    public bool IsFileSizeMethod
    {
        get => Method == CompressionMethod.FileSize;
        set
        {
            if (value)
            {
                Method = CompressionMethod.FileSize;
            }
        }
    }

    /// <summary>
    /// Whether the method (<c>Method</c>) is Quality. Setting it to true
    /// switches to that method; setting it to false does nothing.
    /// </summary>
    public bool IsQualityMethod
    {
        get => Method == CompressionMethod.Quality;
        set
        {
            if (value)
            {
                Method = CompressionMethod.Quality;
            }
        }
    }

    /// <summary>
    /// The file size to aim for, in MB, used when the method (<c>Method</c>)
    /// is File size. Null while the box is empty; the last valid size stays
    /// in effect until a new one is entered.
    /// </summary>
    [ObservableProperty]
    public partial decimal? TargetSizeMb { get; set; }

    /// <summary>
    /// Whether to move each original video to the Recycle Bin once its
    /// compressed copy is saved.
    /// </summary>
    [ObservableProperty]
    public partial bool RecycleOriginals { get; set; }

    /// <summary>
    /// The full path of the folder compressed videos are saved in: the one
    /// the user chose, or the default folder.
    /// </summary>
    public string OutputFolder => _store.Current.ResolvedOutputFolder;

    /// <summary>
    /// Why the output folder couldn't be opened (<c>OpenOutputFolderCommand</c>),
    /// such as a drive that isn't connected. Null when there's nothing to say.
    /// </summary>
    [ObservableProperty]
    public partial string? OutputFolderMessage { get; set; }

    private bool CanResetToDefaults() => _store.Current != CompressionSettings.Default;

    [RelayCommand(CanExecute = nameof(CanResetToDefaults))]
    private void ResetToDefaults()
    {
        _store.Update(CompressionSettings.Default);
        Apply(CompressionSettings.Default);
        OnSettingsChanged();
    }

    // The picker opens in the current folder. Choosing the default folder
    // stores it as the default, so the reset button doesn't stay enabled for
    // a folder that's already the default.
    [RelayCommand]
    private async Task ChangeOutputFolderAsync()
    {
        var folder = await _folderPicker.PickFolderAsync("Choose where to save compressed videos", OutputFolder);
        if (folder is null)
        {
            return;
        }

        var isDefault = PathComparer.Equals(
            Path.TrimEndingDirectorySeparator(folder), CompressionSettings.DefaultOutputFolder);
        SetOutputFolder(isDefault ? null : folder);
    }

    private bool CanResetOutputFolder() => _store.Current.OutputFolder is not null;

    [RelayCommand(CanExecute = nameof(CanResetOutputFolder))]
    private void ResetOutputFolder() => SetOutputFolder(null);

    // The folder is created first if it doesn't exist yet, as it would be
    // for the first video saved there, since only an existing folder opens.
    [RelayCommand]
    private async Task OpenOutputFolderAsync()
    {
        var folder = OutputFolder;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            OutputFolderMessage = "The folder doesn't exist and couldn't be created. Check that its drive is connected.";
            return;
        }

        OutputFolderMessage = await _fileManager.OpenFolderAsync(folder) ? null : "The folder couldn't be opened.";
    }

    private void SetOutputFolder(string? folder)
    {
        _store.Update(_store.Current with { OutputFolder = folder });
        OnSettingsChanged();
    }

    // Refreshes everything worked out from the saved settings rather than
    // from the choices picked.
    private void OnSettingsChanged()
    {
        OutputFolderMessage = null;
        OnPropertyChanged(nameof(OutputFolder));
        ResetOutputFolderCommand.NotifyCanExecuteChanged();
        ResetToDefaultsCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedQualityChanged(SettingOption<string>? value) => Save();

    partial void OnSelectedResolutionChanged(SettingOption<int?>? value) => Save();

    partial void OnSelectedFramerateChanged(SettingOption<double?>? value) => Save();

    partial void OnSelectedPresetChanged(SettingOption<string>? value) => Save();

    partial void OnMethodChanged(CompressionMethod value) => Save();

    partial void OnTargetSizeMbChanged(decimal? value) => Save();

    partial void OnCustomCrfChanged(decimal? value) => Save();

    partial void OnRecycleOriginalsChanged(bool value) => Save();

    // Picks the choices matching the given settings.
    private void Apply(CompressionSettings settings)
    {
        _applying = true;
        try
        {
            var defaults = CompressionSettings.Default;
            SelectedQuality = Find(QualityOptions, settings.Quality, defaults.Quality);
            SelectedResolution = Find(ResolutionOptions, settings.MaxShortSide, defaults.MaxShortSide);
            SelectedFramerate = Find(FramerateOptions, settings.MaxFps, defaults.MaxFps);
            SelectedPreset = Find(PresetOptions, settings.EncoderPreset, defaults.EncoderPreset);
            Method = settings.Method;
            TargetSizeMb = settings.TargetSizeMb;
            CustomCrf = settings.CustomCrf;
            RecycleOriginals = settings.RecycleOriginals;
        }
        finally
        {
            _applying = false;
        }
    }

    // Saves the choices as they stand. A list with nothing picked, which a
    // list can briefly report while it's being rebuilt, or a file size or
    // CRF that's empty or out of range keeps that setting as it was.
    private void Save()
    {
        if (_applying)
        {
            return;
        }

        var current = _store.Current;
        _store.Update(current with
        {
            Quality = SelectedQuality?.Value ?? current.Quality,
            MaxShortSide = SelectedResolution is { } resolution ? resolution.Value : current.MaxShortSide,
            MaxFps = SelectedFramerate is { } framerate ? framerate.Value : current.MaxFps,
            EncoderPreset = SelectedPreset?.Value ?? current.EncoderPreset,
            Method = Method,
            TargetSizeMb = TargetSizeMb is { } size && CompressionSettings.IsValidTargetSizeMb(size)
                ? size
                : current.TargetSizeMb,
            CustomCrf = CustomCrf is { } crf && crf == decimal.Truncate(crf)
                && crf >= EncoderPresetDefinitions.MinCrf && crf <= EncoderPresetDefinitions.MaxCrf
                    ? (int)crf
                    : current.CustomCrf,
            RecycleOriginals = RecycleOriginals,
        });
        ResetToDefaultsCommand.NotifyCanExecuteChanged();
    }

    // The choice for a value, or for the default if no choice has that
    // value. Names are compared ignoring case, as the definitions do.
    private static SettingOption<T> Find<T>(IReadOnlyList<SettingOption<T>> options, T value, T fallback)
    {
        var comparer = typeof(T) == typeof(string)
            ? (IEqualityComparer<T>)StringComparer.OrdinalIgnoreCase
            : EqualityComparer<T>.Default;
        return options.FirstOrDefault(option => comparer.Equals(option.Value, value))
            ?? options.First(option => comparer.Equals(option.Value, fallback));
    }

    // "SmallerSize" becomes "Smaller size".
    private static string SplitWords(string name) =>
        string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? $" {char.ToLowerInvariant(c)}" : c.ToString()));

    // The resolution's own label, such as "1080p" or "4K".
    private static string ResolutionLabel(int shortSide) =>
        ResolutionDefinitions.ShortSides.First(entry => entry.Value == shortSide).Key;
}
