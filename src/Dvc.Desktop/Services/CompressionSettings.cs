using System.Text.Json.Serialization;
using Dvc.Core.Compression;
using Dvc.Core.Definitions;

namespace Dvc.Desktop.Services;

/// <summary>How a video's compression is driven: by a file size to land under, or by a quality to hold.</summary>
public enum CompressionMethod
{
    /// <summary>Aims for a file size (<c>CompressionSettings.TargetSizeMb</c>), encoded in two passes.</summary>
    FileSize,

    /// <summary>Holds a quality tier (<c>CompressionSettings.Quality</c>), letting the size follow the video.</summary>
    Quality,
}

/// <summary>
/// The settings the user chose for compressing videos, applied to every
/// video in the queue as it starts: how each is encoded, where it's saved,
/// and whether its original is kept. By default a video aims for 10 MB,
/// with the source's resolution and framerate capped at a 1080-pixel short
/// side and 30fps, and the slow encoder preset.
/// </summary>
public sealed record CompressionSettings
{
    /// <summary>The settings a first run uses, and what Reset to defaults restores.</summary>
    public static CompressionSettings Default { get; } = new();

    /// <summary>
    /// The folder compressed videos go to unless the user chooses another:
    /// <c>Dynamic Video Compressor</c> in the user's Videos folder.
    /// </summary>
    public static string DefaultOutputFolder { get; } = Path.Combine(VideosFolder(), "Dynamic Video Compressor");

    /// <summary>The short sides, in pixels, the resolution can be capped at, largest first.</summary>
    public static IReadOnlyList<int> ShortSideCaps { get; } =
        [.. ResolutionDefinitions.ShortSides.Values.OrderDescending()];

    /// <summary>The framerates the framerate can be capped at, highest first.</summary>
    public static IReadOnlyList<double> FpsCaps { get; } = [60, 30, 24];

    /// <summary>
    /// The quality (<c>Quality</c>) that encodes at a CRF the user picks
    /// (<c>CustomCrf</c>) instead of at a quality tier.
    /// </summary>
    public const string CustomQuality = "Custom";

    /// <summary>The lowest Custom CRF (<c>CustomCrf</c>) on offer, as the CRF box takes it.</summary>
    public const decimal MinCustomCrf = EncoderPresetDefinitions.MinCrf;

    /// <summary>The highest Custom CRF (<c>CustomCrf</c>) on offer, as the CRF box takes it.</summary>
    public const decimal MaxCustomCrf = EncoderPresetDefinitions.MaxCrf;

    /// <summary>The smallest file size, in MB, an encode can aim for.</summary>
    public const decimal MinTargetSizeMb = 0.1m;

    /// <summary>The largest file size, in MB, an encode can aim for.</summary>
    public const decimal MaxTargetSizeMb = 1_000_000m;

    /// <summary>
    /// Bytes in a megabyte, as 1024 × 1024, matching how the app and Windows
    /// Explorer show file sizes.
    /// </summary>
    public const long BytesPerMb = 1024 * 1024;

    /// <summary>
    /// Whether to aim for a file size (<c>TargetSizeMb</c>) or encode at a
    /// quality tier (<c>Quality</c>).
    /// </summary>
    public CompressionMethod Method { get; init; } = CompressionMethod.FileSize;

    /// <summary>
    /// The quality to encode at when the method (<c>Method</c>) is Quality:
    /// one of the accepted tiers (<c>QualityPreferenceDefinitions.Tiers</c>),
    /// or Custom (<c>CustomQuality</c>) for the CRF the user picked
    /// (<c>CustomCrf</c>). Kept while aiming for a file size, so switching
    /// back brings it back.
    /// </summary>
    public string Quality { get; init; } = QualityPreferenceDefinitions.Default;

    /// <summary>
    /// The libx264 CRF to encode at when the quality (<c>Quality</c>) is
    /// Custom, from <c>EncoderPresetDefinitions.MinCrf</c> to
    /// <c>EncoderPresetDefinitions.MaxCrf</c>. Used exactly as set: unlike a
    /// tier's CRF, it isn't shifted to suit the output resolution, and it
    /// gets no bitrate ceiling. Kept while
    /// a tier is picked.
    /// </summary>
    public int CustomCrf { get; init; } = QualityPreferenceDefinitions.Tiers[QualityPreferenceDefinitions.Default].Crf;

    /// <summary>
    /// The largest output short side, in pixels, one of the caps on offer
    /// (<c>ShortSideCaps</c>). A smaller source keeps its own, so nothing is
    /// upscaled. Null keeps the source's resolution whatever it is.
    /// </summary>
    public int? MaxShortSide { get; init; } = 1080;

    /// <summary>
    /// The highest output framerate, one of the caps on offer
    /// (<c>FpsCaps</c>). A slower source keeps its own, so the framerate is
    /// never raised. Null keeps the source's framerate whatever it is.
    /// </summary>
    public double? MaxFps { get; init; } = 30;

    /// <summary>
    /// The libx264 preset, one of the accepted presets
    /// (<c>EncoderPresetDefinitions.Presets</c>).
    /// </summary>
    public string EncoderPreset { get; init; } = EncoderPresetDefinitions.Default;

    /// <summary>
    /// The file size to aim for, in MB of 1024 × 1024 bytes, when the method
    /// (<c>Method</c>) is File size. Kept while encoding at a quality tier, so
    /// switching back brings back the last size.
    /// </summary>
    public decimal TargetSizeMb { get; init; } = 10;

    /// <summary>The file size to aim for (<c>TargetSizeMb</c>), in bytes.</summary>
    [JsonIgnore]
    public long TargetSizeBytes => (long)Math.Round(TargetSizeMb * BytesPerMb);

    /// <summary>
    /// The folder the user chose to save compressed videos in, as a full
    /// path. Null uses the default folder (<c>DefaultOutputFolder</c>).
    /// </summary>
    public string? OutputFolder { get; init; }

    /// <summary>
    /// Where compressed videos are saved: the folder the user chose
    /// (<c>OutputFolder</c>), or the default folder if they haven't chosen one.
    /// </summary>
    [JsonIgnore]
    public string ResolvedOutputFolder => OutputFolder ?? DefaultOutputFolder;

    /// <summary>
    /// Whether to move each original video to the Recycle Bin once its
    /// compressed copy is saved. An original is kept if its compression
    /// fails or is stopped, or if the compressed copy isn't smaller.
    /// </summary>
    public bool RecycleOriginals { get; init; }

    /// <summary>The compression request for the video at <c>inputPath</c>, with these settings filled in.</summary>
    public CompressionRequest CreateRequest(string inputPath) => new()
    {
        InputPath = inputPath,
        QualityPreference = Method == CompressionMethod.Quality && !IsCustomQuality ? Quality : null,
        Crf = Method == CompressionMethod.Quality && IsCustomQuality ? CustomCrf : null,
        TargetSizeBytes = Method == CompressionMethod.FileSize ? TargetSizeBytes : null,
        EncoderPreset = EncoderPreset,
        // Two passes land closer to the size; it only affects encodes aiming
        // for a file size.
        TwoPass = true,
        DefaultMaxShortSide = MaxShortSide,
        DefaultMaxFps = MaxFps,
    };

    /// <summary>Whether the quality (<c>Quality</c>) is Custom, a CRF the user picked, rather than a tier.</summary>
    [JsonIgnore]
    public bool IsCustomQuality => string.Equals(Quality, CustomQuality, StringComparison.OrdinalIgnoreCase);

    /// <summary>The qualities on offer: each accepted tier, then Custom (<c>CustomQuality</c>).</summary>
    public static IReadOnlyList<string> Qualities { get; } = [.. QualityPreferenceDefinitions.Tiers.Keys, CustomQuality];

    /// <summary>Whether <c>value</c> is a resolution cap on offer, or null for the source's own.</summary>
    public static bool IsValidMaxShortSide(int? value) => value is null || ShortSideCaps.Contains(value.Value);

    /// <summary>Whether <c>value</c> is a framerate cap on offer, or null for the source's own.</summary>
    public static bool IsValidMaxFps(double? value) => value is null || FpsCaps.Contains(value.Value);

    /// <summary>Whether <c>value</c> is a file size, in MB, an encode can aim for.</summary>
    public static bool IsValidTargetSizeMb(decimal value) => value is >= MinTargetSizeMb and <= MaxTargetSizeMb;

    /// <summary>
    /// Whether <c>value</c> can be an output folder: a full path, or null for
    /// the default folder. Whether the folder exists isn't checked, since a
    /// drive that's unplugged now may be back later.
    /// </summary>
    public static bool IsValidOutputFolder(string? value) => value is null || Path.IsPathFullyQualified(value);

    // MyVideos is empty on systems without a known Videos folder, such as a
    // Linux desktop without XDG user directories.
    private static string VideosFolder()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return videos.Length > 0
            ? videos
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
    }
}
